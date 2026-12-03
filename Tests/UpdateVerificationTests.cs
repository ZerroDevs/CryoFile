using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using CryoFile.Models;
using CryoFile.Services;

namespace CryoFile.Tests;

public static class UpdateVerificationTests
{
    public static int RunAll()
    {
        Console.WriteLine("==================================================");
        Console.WriteLine("        CryoFile Update Verification Tests        ");
        Console.WriteLine("==================================================");

        bool isElevated = IsCurrentProcessElevated();
        bool allPassed = true;
        allPassed &= RunTest("Update version comparison", TestVersionComparison);
        allPassed &= RunTest("Checksum file parsing", TestChecksumParsing);
        allPassed &= RunTest("Release asset & delta patch selection", TestAssetSelection);
        allPassed &= RunTest("Manifest & unsafe relative path rejection", TestManifestValidation);
        allPassed &= RunTest("Update completion state persistence", TestCompletionState);
        allPassed &= RunTest("Update status persistence", TestStatusPersistence);

        if (isElevated)
        {
            allPassed &= RunTest("Protected storage ACL & rollback verification", TestProtectedStorageAndRollback);
        }
        else
        {
            Console.WriteLine("[SKIP] Protected storage ACL & rollback verification (requires elevation)");
        }

        Console.WriteLine("==================================================");
        Console.WriteLine(allPassed ? ">>> ALL UPDATE VERIFICATION TESTS PASSED! <<<" : ">>> SOME UPDATE TESTS FAILED! <<<");
        return allPassed ? 0 : 1;
    }

    private static bool RunTest(string name, Action action)
    {
        Console.Write($"[TEST] {name}... ");
        try
        {
            action();
            Console.WriteLine("PASSED");
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAILED: {ex.Message}");
            return false;
        }
    }

    private static void TestVersionComparison()
    {
        Assert(UpdateService.IsNewer("1.2.1", "1.2.0"));
        Assert(UpdateService.IsNewer("v1.2.1", "1.2.0"));
        Assert(!UpdateService.IsNewer("1.2.0", "1.2.0"));
        Assert(!UpdateService.IsNewer("1.1.9", "1.2.0"));
        Assert(!UpdateService.IsNewer("invalid", "1.2.0"));
    }

    private static void TestChecksumParsing()
    {
        string hashA = new string('a', 64);
        string hashB = new string('b', 64);
        string multi = $"{hashA}  CryoFile-Setup-1.2.1.exe\n{hashB} *CryoFile-Update-1.2.1-win-x64.zip\n";

        Assert(UpdateService.ParseExpectedSha256(multi, "CryoFile-Update-1.2.1-win-x64.zip") == hashB);
        Assert(UpdateService.ParseExpectedSha256(multi, "CryoFile-Setup-1.2.1.exe") == hashA);
        Assert(UpdateService.ParseExpectedSha256(multi, "Missing.zip") == null);
        Assert(UpdateService.ParseExpectedSha256(hashA.ToUpperInvariant(), "Any.zip") == hashA);
        Assert(UpdateService.ParseExpectedSha256("not-a-hash", "Any.zip") == null);
    }

    private static void TestAssetSelection()
    {
        const string json = """
        {
          "assets": [
            { "name": "CryoFile-Uninstaller-1.2.1.exe", "browser_download_url": "https://github.com/ZerroDevs/CryoFile/releases/download/v1.2.1/CryoFile-Uninstaller-1.2.1.exe" },
            { "name": "CryoFile-Setup-1.2.1.exe", "browser_download_url": "https://github.com/ZerroDevs/CryoFile/releases/download/v1.2.1/CryoFile-Setup-1.2.1.exe" },
            { "name": "CryoFile-Lite-Setup-1.2.1.exe", "browser_download_url": "https://github.com/ZerroDevs/CryoFile/releases/download/v1.2.1/CryoFile-Lite-Setup-1.2.1.exe" },
            { "name": "CryoFile-1.2.1-win-x64.zip", "browser_download_url": "https://github.com/ZerroDevs/CryoFile/releases/download/v1.2.1/CryoFile-1.2.1-win-x64.zip" },
            { "name": "CryoFile-Lite-1.2.1-win-x64.zip", "browser_download_url": "https://github.com/ZerroDevs/CryoFile/releases/download/v1.2.1/CryoFile-Lite-1.2.1-win-x64.zip" },
            { "name": "CryoFile-Update-1.2.1-win-x64.zip", "browser_download_url": "https://github.com/ZerroDevs/CryoFile/releases/download/v1.2.1/CryoFile-Update-1.2.1-win-x64.zip" },
            { "name": "CryoFile-Patch-1.2.1-from-1.2.0.zip", "browser_download_url": "https://github.com/ZerroDevs/CryoFile/releases/download/v1.2.1/CryoFile-Patch-1.2.1-from-1.2.0.zip" },
            { "name": "CryoFile-Lite-Patch-1.2.1-from-1.2.0.zip", "browser_download_url": "https://github.com/ZerroDevs/CryoFile/releases/download/v1.2.1/CryoFile-Lite-Patch-1.2.1-from-1.2.0.zip" }
          ]
        }
        """;

        using JsonDocument doc = JsonDocument.Parse(json);

        UpdateService.ReleaseAsset? fullSetup = UpdateService.SelectAsset(doc.RootElement, installed: true, isSelfContained: true);
        Assert(fullSetup?.Name == "CryoFile-Setup-1.2.1.exe" && fullSetup.Kind == UpdateAssetKind.Installer);

        UpdateService.ReleaseAsset? liteSetup = UpdateService.SelectAsset(doc.RootElement, installed: true, isSelfContained: false);
        Assert(liteSetup?.Name == "CryoFile-Lite-Setup-1.2.1.exe" && liteSetup.Kind == UpdateAssetKind.Installer);

        UpdateService.ReleaseAsset? fullArchive = UpdateService.SelectAsset(doc.RootElement, installed: false, isSelfContained: true);
        Assert(fullArchive?.Name == "CryoFile-Update-1.2.1-win-x64.zip");

        UpdateService.ReleaseAsset? liteArchive = UpdateService.SelectAsset(doc.RootElement, installed: false, isSelfContained: false);
        Assert(liteArchive?.Name == "CryoFile-Lite-1.2.1-win-x64.zip");

        UpdateService.ReleaseAsset? fullPatch = UpdateService.SelectDeltaPatchAsset(doc.RootElement, "1.2.0", isSelfContainedOverride: true);
        Assert(fullPatch?.Name == "CryoFile-Patch-1.2.1-from-1.2.0.zip");

        UpdateService.ReleaseAsset? litePatch = UpdateService.SelectDeltaPatchAsset(doc.RootElement, "1.2.0", isSelfContainedOverride: false);
        Assert(litePatch?.Name == "CryoFile-Lite-Patch-1.2.1-from-1.2.0.zip");
    }

    private static void TestManifestValidation()
    {
        Assert(UpdateService.IsSafeRelativePath("CryoFile.exe"));
        Assert(UpdateService.IsSafeRelativePath("Themes/DarkTheme.xaml"));
        Assert(!UpdateService.IsSafeRelativePath("../evil.exe"));
        Assert(!UpdateService.IsSafeRelativePath("C:\\Windows\\cmd.exe"));
        Assert(!UpdateService.IsSafeRelativePath("CON.txt"));

        string tempDir = Path.Combine(Path.GetTempPath(), "CryoFileManifest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string exePath = Path.Combine(tempDir, "CryoFile.exe");
            File.WriteAllBytes(exePath, [1, 2, 3, 4]);
            string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exePath))).ToLowerInvariant();

            string manifestPath = Path.Combine(tempDir, "update-manifest.json");
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(new
            {
                version = "1.2.1",
                files = new[] { "CryoFile.exe" },
                hashes = new Dictionary<string, string> { ["CryoFile.exe"] = hash },
                delete = Array.Empty<string>()
            }));

            UpdateService.ValidateUpdateManifest(manifestPath, tempDir, "1.2.1");

            // Tamper check
            File.WriteAllBytes(exePath, [9, 9, 9, 9]);
            bool threw = false;
            try
            {
                UpdateService.ValidateUpdateManifest(manifestPath, tempDir, "1.2.1");
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }

            Assert(threw, "Tampered payload must fail manifest verification.");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    private static void TestCompletionState()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "CryoFileUpdateRoot_" + Guid.NewGuid().ToString("N"));
        UpdateStorage.RootPathOverride = tempRoot;
        try
        {
            string? id = UpdateCompletionService.RecordPending("1.2.0", "1.2.1");
            Assert(!string.IsNullOrWhiteSpace(id));
            Assert(UpdateCompletionService.ReadPending("1.2.1") == null);
            Assert(UpdateCompletionService.MarkApplied(id!));

            UpdateCompletionInfo? completed = UpdateCompletionService.ReadPending("1.2.1");
            Assert(completed != null && completed.FromVersion == "1.2.0" && completed.ToVersion == "1.2.1");
            UpdateCompletionService.Clear();
        }
        finally
        {
            UpdateStorage.RootPathOverride = null;
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }

    private static void TestStatusPersistence()
    {
        var settings = new AppSettings();
        UpdateStatusService.Instance.Restore(settings);
        UpdateStatusService.Instance.Record(UpdateCheckOutcome.UpToDate, "1.2.0", "ok");
        Assert(UpdateStatusService.Instance.Outcome == UpdateCheckOutcome.UpToDate);
    }

    private static void TestProtectedStorageAndRollback()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "CryoFileAclRoot_" + Guid.NewGuid().ToString("N"));
        UpdateStorage.RootPathOverride = tempRoot;
        try
        {
            UpdateStorage.EnsureUpdateRoot();
            Assert(UpdateStorage.IsDirectoryProtected(UpdateStorage.UpdateRoot));

            UpdateBackupService.CreateBackup("1.2.0");
            UpdateBackupInfo? backup = UpdateBackupService.GetCurrent();
            Assert(backup != null && UpdateBackupService.VerifyBackup(backup));

            RollbackReadinessResult readiness = RollbackReadinessService.VerifyForTest();
            Assert(readiness.Ready && readiness.FileCount > 0 && readiness.SizeBytes > 0);

            UpdateBackupService.DeleteCurrent();
            Assert(UpdateBackupService.GetCurrent() == null);
        }
        finally
        {
            UpdateStorage.RootPathOverride = null;
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }

    private static bool IsCurrentProcessElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static void Assert(bool condition, string message = "Assertion failed.")
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
