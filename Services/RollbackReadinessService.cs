using System.IO;

namespace CryoFile.Services;

public sealed record RollbackReadinessResult(
    bool Ready,
    int FileCount,
    long SizeBytes,
    string? ErrorReason,
    bool ApplicationLocationSafe = true);

/// <summary>
/// Read-only verification of the saved rollback backup copy.
/// </summary>
public static class RollbackReadinessService
{
    public static RollbackReadinessResult Verify()
    {
        return VerifyCore(verifyApplicationLocation: ShouldVerifyApplicationLocation());
    }

    internal static RollbackReadinessResult VerifyForTest()
    {
        return VerifyCore(verifyApplicationLocation: false);
    }

    private static bool ShouldVerifyApplicationLocation()
    {
#if DEBUG
        return false;
#else
        return !UpdateStorage.IsDeveloperModeEnabled;
#endif
    }

    private static RollbackReadinessResult VerifyCore(bool verifyApplicationLocation)
    {
        UpdateBackupInfo? backup = UpdateBackupService.GetCurrent();
        if (backup == null)
        {
            return Fail("No rollback backup saved yet.");
        }

        if (!UpdateStorage.IsDirectoryProtected(backup.Path))
        {
            return Fail("Rollback directory ACL check failed.");
        }

        if (!UpdateBackupService.VerifyBackup(backup))
        {
            return Fail("Rollback backup checksum verification failed.");
        }

        if (!backup.Files.ContainsKey("CryoFile.exe") || !backup.Files.ContainsKey("CryoFile.dll"))
        {
            return Fail("Rollback backup is missing CryoFile binaries.");
        }

        bool applicationLocationSafe = UpdateStorage.IsSafeApplicationLocation(AppContext.BaseDirectory);
        if (verifyApplicationLocation && !applicationLocationSafe)
        {
            return Fail("Application folder is not in an elevation-safe location.", applicationLocationSafe);
        }

        long size = UpdateBackupService.GetSizeBytes(backup);
        if (size <= 0)
        {
            return Fail("Rollback backup is empty.");
        }

        return new RollbackReadinessResult(true, backup.Files.Count, size, null, applicationLocationSafe);
    }

    private static RollbackReadinessResult Fail(string reason, bool applicationLocationSafe = true) =>
        new(false, 0, 0, reason, applicationLocationSafe);
}
