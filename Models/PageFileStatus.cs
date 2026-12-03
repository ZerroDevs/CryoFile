namespace CryoFile.Models;

/// <summary>
/// Represents the configured Windows Page File management mode.
/// </summary>
public enum PageFileMode
{
    Unknown = 0,
    EnabledAuto,
    EnabledCustom,
    Disabled
}

/// <summary>
/// Live snapshot of physical RAM, commit charge, and active session page file usage.
/// </summary>
public sealed record MemoryTelemetry(
    ulong TotalPhysicalBytes,
    ulong AvailablePhysicalBytes,
    ulong CommitLimitBytes,
    ulong AvailableCommitBytes,
    int ActivePageFileAllocatedMb,
    int ActivePageFileUsageMb,
    int ActivePageFilePeakMb,
    int ModifiedRamMb = 0,
    int StandbyRamMb = 0)
{
    public ulong UsedPhysicalBytes =>
        TotalPhysicalBytes > AvailablePhysicalBytes
            ? TotalPhysicalBytes - AvailablePhysicalBytes
            : 0;

    public double PhysicalUsedPercent =>
        TotalPhysicalBytes > 0
            ? Math.Clamp((UsedPhysicalBytes / (double)TotalPhysicalBytes) * 100.0, 0.0, 100.0)
            : 0.0;

    public ulong CommitChargeBytes =>
        CommitLimitBytes > AvailableCommitBytes
            ? CommitLimitBytes - AvailableCommitBytes
            : 0;

    public double CommitUsedPercent =>
        CommitLimitBytes > 0
            ? Math.Clamp((CommitChargeBytes / (double)CommitLimitBytes) * 100.0, 0.0, 100.0)
            : 0.0;

    public ulong ActiveSessionPageFileBytes =>
        CommitLimitBytes > TotalPhysicalBytes
            ? CommitLimitBytes - TotalPhysicalBytes
            : 0;

    public bool IsPageFileActiveInSession =>
        ActivePageFileAllocatedMb > 0 || ActiveSessionPageFileBytes > 0;
}

/// <summary>
/// Snapshot of the current Page File configuration, target drive, and live memory telemetry.
/// </summary>
public sealed record PageFileStatus(
    PageFileMode Mode,
    IReadOnlyList<string> ConfiguredEntries,
    IReadOnlyList<string> ActiveSessionEntries,
    MemoryTelemetry Telemetry,
    string TargetDriveRoot,
    ulong DriveFreeBytes,
    int? CustomInitialMb,
    int? CustomMaximumMb)
{
    public string ModeDisplayText => Mode switch
    {
        PageFileMode.EnabledAuto => "Enabled (Auto)",
        PageFileMode.EnabledCustom => "Enabled (Custom)",
        PageFileMode.Disabled => "Disabled",
        _ => "Unknown"
    };
}
