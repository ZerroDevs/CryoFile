using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using CryoFile.Models;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace CryoFile.Services;

/// <summary>
/// Reads and updates Windows Page File configuration, drive eligibility, and live memory telemetry.
/// </summary>
public sealed class PageFileService
{
    private const string MemoryManagementKeyPath =
        @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management";

    private const string PagingFilesValueName = "PagingFiles";
    private const string ExistingPageFilesValueName = "ExistingPageFiles";
    private const string AutoManagedEntry = @"?:\pagefile.sys";

    private const ulong BytesPerMiB = 1024UL * 1024UL;
    private const ulong BytesPerGiB = 1024UL * 1024UL * 1024UL;
    private const ulong MinimumEligibleDriveBytes = 20UL * BytesPerGiB;
    private const ulong MinimumFreeHeadroomBytes = 10UL * BytesPerGiB;

    private const uint FileShareRead = 1;
    private const uint FileShareWrite = 2;
    private const uint OpenExisting = 3;
    private const uint IoctlStorageGetDeviceNumber = 0x002D1080;

    /// <summary>
    /// Reads the current Page File configuration and memory telemetry.
    /// </summary>
    public PageFileStatus GetStatus(bool includeWmiPageFileUsage = true)
    {
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? key = baseKey.OpenSubKey(MemoryManagementKeyPath, writable: false)
            ?? throw new InvalidOperationException(
                $@"Registry key HKLM\{MemoryManagementKeyPath} was not found.");

        string[] configured = NormalizeMultiString(key.GetValue(PagingFilesValueName));
        string[] activeSession = NormalizeMultiString(key.GetValue(ExistingPageFilesValueName));

        PageFileMode mode = DetermineMode(configured);
        MemoryTelemetry telemetry = GetMemoryTelemetry(includeWmiPageFileUsage);

        string driveRoot = GetSystemDriveRoot();
        int? customInitialMb = null;
        int? customMaximumMb = null;

        if (mode == PageFileMode.EnabledCustom && configured.Length > 0)
        {
            (string? parsedDrive, int? parsedInit, int? parsedMax) = ParseCustomEntry(configured[0]);
            if (!string.IsNullOrWhiteSpace(parsedDrive))
            {
                driveRoot = parsedDrive;
            }

            customInitialMb = parsedInit;
            customMaximumMb = parsedMax;
        }

        ulong driveFreeBytes = GetDriveFreeBytes(driveRoot);

        return new PageFileStatus(
            mode,
            configured,
            activeSession,
            telemetry,
            driveRoot,
            driveFreeBytes,
            customInitialMb,
            customMaximumMb);
    }

    /// <summary>
    /// Queries live RAM, commit charge, commit limit, and optionally WMI active page file usage.
    /// </summary>
    public MemoryTelemetry GetMemoryTelemetry(bool includeWmiPageFileUsage = true)
    {
        var memoryStatus = new MemoryStatusEx
        {
            dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>()
        };

        if (!GlobalMemoryStatusEx(ref memoryStatus))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to query system memory status.");
        }

        int allocatedMb = 0;
        int currentUsageMb = 0;
        int peakUsageMb = 0;

        if (includeWmiPageFileUsage)
        {
            (allocatedMb, currentUsageMb, peakUsageMb) = QueryPageFileUsageWmi();
        }

        return new MemoryTelemetry(
            memoryStatus.ullTotalPhys,
            memoryStatus.ullAvailPhys,
            memoryStatus.ullTotalPageFile,
            memoryStatus.ullAvailPageFile,
            allocatedMb,
            currentUsageMb,
            peakUsageMb);
    }

    /// <summary>
    /// Enumerates eligible fixed NTFS drives (>= 20 GB) and enriches them with physical disk health.
    /// </summary>
    public IReadOnlyList<DriveOption> GetEligibleDrives(IReadOnlyList<DiskHealthInfo> diskHealth)
    {
        var diskMap = diskHealth.ToDictionary(static d => d.DiskNumber);
        var options = new List<DriveOption>();

        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady ||
                    drive.DriveType != DriveType.Fixed ||
                    !string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase) ||
                    (ulong)drive.TotalSize < MinimumEligibleDriveBytes)
                {
                    continue;
                }

                int? diskNumber = TryGetPhysicalDiskNumber(drive.Name);
                string diskName = "Fixed Drive";
                int? healthPercent = null;

                if (diskNumber is int idx && diskMap.TryGetValue(idx, out DiskHealthInfo? info))
                {
                    diskName = info.FriendlyName;
                    healthPercent = info.HealthPercent;
                }

                options.Add(new DriveOption(
                    drive.Name,
                    drive.VolumeLabel,
                    (ulong)Math.Max(0, drive.AvailableFreeSpace),
                    (ulong)Math.Max(0, drive.TotalSize),
                    diskNumber,
                    diskName,
                    healthPercent));
            }
            catch
            {
                // Skip inaccessible volumes.
            }
        }

        return options
            .OrderBy(static d => d.DriveRoot, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Disables the Windows Page File by clearing the configured PagingFiles entries.
    /// </summary>
    public void DisablePageFile()
    {
        WritePagingFiles(Array.Empty<string>());
    }

    /// <summary>
    /// Restores Windows automatic Page File management.
    /// </summary>
    public void EnableAutoPageFile()
    {
        WritePagingFiles([AutoManagedEntry]);
    }

    /// <summary>
    /// Sets a custom Page File size on the target drive (in megabytes).
    /// </summary>
    public void SetCustomPageFile(string driveRoot, int initialMb, int maximumMb)
    {
        if (string.IsNullOrWhiteSpace(driveRoot))
        {
            throw new ArgumentException("Target drive root is required.", nameof(driveRoot));
        }

        if (initialMb < 16)
        {
            throw new ArgumentOutOfRangeException(nameof(initialMb), "Initial size must be at least 16 MB.");
        }

        if (maximumMb < initialMb)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumMb), "Maximum size must be at least equal to initial size.");
        }

        ulong requestedBytes = (ulong)maximumMb * BytesPerMiB;
        ulong freeBytes = GetDriveFreeBytes(driveRoot);
        if (freeBytes > 0 && freeBytes < requestedBytes + MinimumFreeHeadroomBytes)
        {
            string maxSafe = FormatMemorySize(
                freeBytes > MinimumFreeHeadroomBytes ? freeBytes - MinimumFreeHeadroomBytes : 0);
            throw new InvalidOperationException(
                $"Insufficient free space on {driveRoot}. Leave at least 10 GB free (max safe: {maxSafe}).");
        }

        string normalizedDrive = driveRoot.TrimEnd('\\');
        string entry = string.Create(
            CultureInfo.InvariantCulture,
            $@"{normalizedDrive}\pagefile.sys {initialMb} {maximumMb}");

        WritePagingFiles([entry]);
    }

    /// <summary>
    /// Determines the effective Page File mode from normalized PagingFiles registry entries.
    /// </summary>
    public static PageFileMode DetermineMode(IReadOnlyList<string> entries)
    {
        if (entries.Count == 0)
        {
            return PageFileMode.Disabled;
        }

        if (entries.Count == 1 &&
            string.Equals(entries[0].Trim(), AutoManagedEntry, StringComparison.OrdinalIgnoreCase))
        {
            return PageFileMode.EnabledAuto;
        }

        return PageFileMode.EnabledCustom;
    }

    /// <summary>
    /// Parses drive root, initial MB, and maximum MB from a PagingFiles entry.
    /// </summary>
    public static (string? DriveRoot, int? InitialMb, int? MaximumMb) ParseCustomEntry(string entry)
    {
        if (string.IsNullOrWhiteSpace(entry))
        {
            return (null, null, null);
        }

        string trimmed = entry.Trim();
        string? driveRoot = null;
        if (trimmed.Length >= 2 && trimmed[1] == ':' && char.IsLetter(trimmed[0]))
        {
            driveRoot = $"{char.ToUpperInvariant(trimmed[0])}:\\";
        }

        string[] parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3)
        {
            return (driveRoot, null, null);
        }

        if (int.TryParse(parts[^2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int initialMb) &&
            int.TryParse(parts[^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxMb) &&
            initialMb >= 0 &&
            maxMb >= initialMb)
        {
            return (driveRoot, initialMb, maxMb);
        }

        return (driveRoot, null, null);
    }

    /// <summary>
    /// Estimates the Windows default Page File size in GiB, snapped to the slider step.
    /// </summary>
    public static int EstimateDefaultSizeGb(MemoryTelemetry telemetry, PageFileMode mode, int minGb, int maxGb, int stepGb)
    {
        double rawGb = mode == PageFileMode.EnabledAuto && telemetry.ActiveSessionPageFileBytes > 0
            ? telemetry.ActiveSessionPageFileBytes / (double)BytesPerGiB
            : (telemetry.TotalPhysicalBytes / (double)BytesPerGiB) * 0.75;

        int snapped = RoundToStep(rawGb, stepGb);
        return Math.Clamp(snapped, minGb, maxGb);
    }

    /// <summary>
    /// Calculates the safe maximum slider cap in GiB based on available drive space.
    /// </summary>
    public static int CalculateMaxSliderGb(ulong driveFreeBytes, int minGb, int preferredMaxGb, int stepGb)
    {
        if (driveFreeBytes <= MinimumFreeHeadroomBytes)
        {
            return minGb;
        }

        ulong safeBytes = driveFreeBytes - MinimumFreeHeadroomBytes;
        int safeGb = (int)(safeBytes / BytesPerGiB);
        int flooredStep = Math.Max(minGb, (safeGb / stepGb) * stepGb);
        return Math.Clamp(flooredStep, minGb, preferredMaxGb);
    }

    /// <summary>
    /// Formats a byte count into a human-readable GiB/MiB string.
    /// </summary>
    public static string FormatMemorySize(ulong bytes)
    {
        if (bytes >= BytesPerGiB)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)BytesPerGiB:0.0} GB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)BytesPerMiB:0} MB");
    }

    /// <summary>
    /// Formats megabytes into a concise GiB/MB display string.
    /// </summary>
    public static string FormatMegabytes(int megabytes)
    {
        if (megabytes == 0)
        {
            return "System managed";
        }

        if (megabytes >= 1024)
        {
            double gb = megabytes / 1024d;
            return gb % 1 == 0
                ? string.Create(CultureInfo.InvariantCulture, $"{gb:0} GB")
                : string.Create(CultureInfo.InvariantCulture, $"{gb:0.0} GB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{megabytes} MB");
    }

    public static string GetSystemDriveRoot()
    {
        return Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
    }

    public static ulong GetDriveFreeBytes(string driveRoot)
    {
        try
        {
            var info = new DriveInfo(driveRoot);
            return info.IsReady ? (ulong)Math.Max(0, info.AvailableFreeSpace) : 0;
        }
        catch
        {
            return 0;
        }
    }

    public static int? TryGetPhysicalDiskNumber(string driveRoot)
    {
        if (string.IsNullOrWhiteSpace(driveRoot))
        {
            return null;
        }

        string volumePath = $@"\\.\{driveRoot.TrimEnd('\\')}";
        using SafeFileHandle handle = CreateFile(
            volumePath,
            0,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            return null;
        }

        var deviceNumber = new StorageDeviceNumber();
        if (!DeviceIoControl(
                handle,
                IoctlStorageGetDeviceNumber,
                IntPtr.Zero,
                0,
                ref deviceNumber,
                Marshal.SizeOf<StorageDeviceNumber>(),
                out _,
                IntPtr.Zero))
        {
            return null;
        }

        return deviceNumber.DeviceNumber;
    }

    private static (int AllocatedMb, int CurrentUsageMb, int PeakUsageMb) QueryPageFileUsageWmi()
    {
        try
        {
            int allocated = 0;
            int current = 0;
            int peak = 0;

            using var searcher = new ManagementObjectSearcher(
                @"root\cimv2",
                "SELECT AllocatedBaseSize, CurrentUsage, PeakUsage FROM Win32_PageFileUsage");

            foreach (ManagementBaseObject obj in searcher.Get())
            {
                using (obj)
                {
                    allocated += Convert.ToInt32(obj["AllocatedBaseSize"] ?? 0, CultureInfo.InvariantCulture);
                    current += Convert.ToInt32(obj["CurrentUsage"] ?? 0, CultureInfo.InvariantCulture);
                    peak += Convert.ToInt32(obj["PeakUsage"] ?? 0, CultureInfo.InvariantCulture);
                }
            }

            return (allocated, current, peak);
        }
        catch
        {
            return (0, 0, 0);
        }
    }

    private static int RoundToStep(double value, int step)
    {
        return (int)(Math.Round(value / step, MidpointRounding.AwayFromZero) * step);
    }

    private static void WritePagingFiles(string[] entries)
    {
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? key = baseKey.OpenSubKey(MemoryManagementKeyPath, writable: true)
            ?? throw new InvalidOperationException(
                $@"Unable to open HKLM\{MemoryManagementKeyPath} for writing.");

        key.SetValue(PagingFilesValueName, entries, RegistryValueKind.MultiString);
    }

    private static string[] NormalizeMultiString(object? rawValue)
    {
        if (rawValue is not string[] lines)
        {
            return Array.Empty<string>();
        }

        return lines
            .Where(static line => !string.IsNullOrWhiteSpace(line))
            .Select(static line => line.Trim())
            .ToArray();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        int nInBufferSize,
        ref StorageDeviceNumber lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        IntPtr lpOverlapped);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StorageDeviceNumber
    {
        public int DeviceType;
        public int DeviceNumber;
        public int PartitionNumber;
    }
}
