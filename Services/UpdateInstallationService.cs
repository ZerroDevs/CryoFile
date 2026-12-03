using System.IO;
using Microsoft.Win32;

namespace CryoFile.Services;

/// <summary>
/// Distinguishes Inno-installed CryoFile instances from portable copies.
/// </summary>
public static class UpdateInstallationService
{
    public const string UninstallGuid = "{9C4E8A21-6F3B-4A19-8D42-2E7A1B5C9014}";
    private const string UninstallKey = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{UninstallGuid}_is1";

    public static bool IsInstalled()
    {
        return IsInstalledAt(AppContext.BaseDirectory);
    }

    public static bool IsInstalledAt(string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            return false;
        }

        string normalized = Normalize(baseDirectory);

        if (MatchesUninstallLocation(RegistryHive.LocalMachine, RegistryView.Registry64, normalized) ||
            MatchesUninstallLocation(RegistryHive.LocalMachine, RegistryView.Registry32, normalized) ||
            MatchesUninstallLocation(RegistryHive.CurrentUser, RegistryView.Registry64, normalized) ||
            MatchesUninstallLocation(RegistryHive.CurrentUser, RegistryView.Registry32, normalized))
        {
            return true;
        }

        return IsUnderProgramFiles(normalized) && HasInnoUninstaller(normalized);
    }

    private static bool HasInnoUninstaller(string directory)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return false;
            }

            foreach (string file in Directory.EnumerateFiles(directory, "unins*.exe", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (name.Length == 8 &&
                    name.StartsWith("unins", StringComparison.OrdinalIgnoreCase) &&
                    char.IsDigit(name[5]) &&
                    char.IsDigit(name[6]) &&
                    char.IsDigit(name[7]))
                {
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    private static bool MatchesUninstallLocation(RegistryHive root, RegistryView view, string baseDirectory)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(root, view);
            using RegistryKey? key = baseKey.OpenSubKey(UninstallKey);
            if (key == null)
            {
                return false;
            }

            string? location = key.GetValue("InstallLocation") as string;
            return !string.IsNullOrWhiteSpace(location) &&
                   string.Equals(Normalize(location), baseDirectory, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsUnderProgramFiles(string directory)
    {
        return IsUnder(directory, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)) ||
               IsUnder(directory, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
    }

    private static bool IsUnder(string directory, string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return false;
        }

        string normalizedRoot = Normalize(root);
        return directory.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
               directory.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string path)
    {
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}
