using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace CryoFile.Services;

public sealed class UpdateBackupInfo
{
    public string Version { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public Dictionary<string, string> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Creates and SHA-256-verifies rollback snapshots of the current CryoFile directory before updates.
/// </summary>
public static class UpdateBackupService
{
    private static string RollbackRoot => UpdateStorage.RollbackRoot;
    private static string ManifestPath => Path.Combine(RollbackRoot, "backup.json");

    public static void CreateBackup(string version)
    {
        UpdateStorage.EnsureRollbackRoot();

        string safeVersion = MakeSafeDirectoryName(version);
        string backupPath = Path.Combine(RollbackRoot, $"{safeVersion}-{Guid.NewGuid():N}");

        try
        {
            UpdateStorage.SecureDirectory(backupPath);
            CopyDirectory(AppContext.BaseDirectory, backupPath);

            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(backupPath, "*", SearchOption.AllDirectories))
            {
                string relative = GetRelativePath(backupPath, file);
                files[relative] = ComputeHash(file);
            }

            var info = new UpdateBackupInfo
            {
                Version = version,
                Path = backupPath,
                CreatedUtc = DateTime.UtcNow,
                Files = files
            };

            string tempManifest = ManifestPath + ".tmp";
            File.WriteAllText(tempManifest, JsonSerializer.Serialize(info));
            File.Move(tempManifest, ManifestPath, true);

            foreach (string directory in Directory.GetDirectories(RollbackRoot))
            {
                if (!string.Equals(Path.GetFullPath(directory), Path.GetFullPath(backupPath), StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteDirectory(directory);
                }
            }
        }
        catch
        {
            TryDeleteDirectory(backupPath);
            throw;
        }
    }

    public static UpdateBackupInfo? GetCurrent()
    {
        try
        {
            UpdateStorage.EnsureRollbackRoot();
            if (!File.Exists(ManifestPath))
            {
                return null;
            }

            UpdateBackupInfo? info = JsonSerializer.Deserialize<UpdateBackupInfo>(File.ReadAllText(ManifestPath));
            if (info == null ||
                string.IsNullOrWhiteSpace(info.Version) ||
                string.IsNullOrWhiteSpace(info.Path) ||
                !Directory.Exists(info.Path) ||
                !IsInsideRollbackRoot(info.Path) ||
                info.Files == null ||
                info.Files.Keys.Any(static key => !IsSafeRelativePath(key)))
            {
                return null;
            }

            return info;
        }
        catch
        {
            return null;
        }
    }

    public static bool VerifyBackup(UpdateBackupInfo info)
    {
        if (info == null || !Directory.Exists(info.Path) || !IsInsideRollbackRoot(info.Path) || info.Files == null)
        {
            return false;
        }

        try
        {
            UpdateStorage.EnsureNoReparsePoints(info.Path);
        }
        catch
        {
            return false;
        }

        if (ContainsReparsePoint(info.Path))
        {
            return false;
        }

        var actualFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(info.Path, "*", SearchOption.AllDirectories))
        {
            string relative = GetRelativePath(info.Path, file);
            actualFiles.Add(relative);

            if (!info.Files.TryGetValue(relative, out string? expectedHash) ||
                !IsSha256(expectedHash) ||
                !string.Equals(ComputeHash(file), expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return info.Files.Count == actualFiles.Count && info.Files.Keys.All(actualFiles.Contains);
    }

    public static bool VerifyCurrent()
    {
        UpdateBackupInfo? info = GetCurrent();
        return info != null && VerifyBackup(info);
    }

    public static long GetSizeBytes(UpdateBackupInfo info)
    {
        try
        {
            if (info == null || !Directory.Exists(info.Path) || !IsInsideRollbackRoot(info.Path))
            {
                return 0;
            }

            UpdateStorage.EnsureNoReparsePoints(info.Path);
            if (ContainsReparsePoint(info.Path))
            {
                return 0;
            }

            long total = 0;
            foreach (string file in Directory.EnumerateFiles(info.Path, "*", SearchOption.AllDirectories))
            {
                total += new FileInfo(file).Length;
            }

            return total;
        }
        catch
        {
            return 0;
        }
    }

    public static void DeleteCurrent()
    {
        UpdateStorage.EnsureRollbackRoot();
        UpdateBackupInfo? current = GetCurrent();
        if (current != null)
        {
            TryDeleteDirectory(current.Path);
        }

        TryDeleteFile(ManifestPath);
        foreach (string directory in Directory.GetDirectories(RollbackRoot))
        {
            TryDeleteDirectory(directory);
        }
    }

    private static bool ContainsReparsePoint(string directory)
    {
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
        {
            FileAttributes attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return true;
            }

            if ((attributes & FileAttributes.Directory) != 0 && ContainsReparsePoint(entry))
            {
                return true;
            }
        }

        return false;
    }

    private static void CopyDirectory(string sourceDirectory, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);

        foreach (string file in Directory.GetFiles(sourceDirectory))
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException("Application folder contains an unsafe reparse point.");
            }

            string target = Path.Combine(destinationDirectory, Path.GetFileName(file));
            File.Copy(file, target, true);
        }

        foreach (string directory in Directory.GetDirectories(sourceDirectory))
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException("Application folder contains an unsafe reparse point.");
            }

            string name = Path.GetFileName(directory);
            if (string.Equals(name, "Update", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Rollback", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            CopyDirectory(directory, Path.Combine(destinationDirectory, name));
        }
    }

    private static string ComputeHash(string filePath)
    {
        using FileStream stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string GetRelativePath(string root, string fullPath) =>
        Path.GetRelativePath(root, fullPath).Replace('\\', '/');

    private static bool IsInsideRollbackRoot(string path)
    {
        string root = Path.GetFullPath(RollbackRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(path);
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafeRelativePath(string path) => UpdateService.IsSafeRelativePath(path);

    private static bool IsSha256(string? hash) =>
        hash != null && hash.Length == 64 && hash.All(Uri.IsHexDigit);

    private static string MakeSafeDirectoryName(string value)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            value = value.Replace(invalid, '_');
        }

        return string.IsNullOrWhiteSpace(value) ? "backup" : value;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch
        {
        }
    }
}
