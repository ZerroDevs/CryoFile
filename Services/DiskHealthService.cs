using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using CryoFile.Models;
using Microsoft.Win32.SafeHandles;

namespace CryoFile.Services;

/// <summary>
/// Reads physical disk health, wear percentage, temperature, and host bytes written.
/// </summary>
public sealed class DiskHealthService
{
    private const uint GenericRead = 0x80000000;
    private const uint FileShareRead = 1;
    private const uint FileShareWrite = 2;
    private const uint OpenExisting = 3;
    private const uint IoctlStorageQueryProperty = 0x002D1400;

    private const int StorageDeviceProtocolSpecificProperty = 49;
    private const int StorageAdapterProtocolSpecificProperty = 50;
    private const int ProtocolTypeNvme = 3;
    private const int NvmeDataTypeLogPage = 2;
    private const int NvmeSmartHealthLogPage = 2;

    /// <summary>
    /// Collects health and TBW/GB-written metrics for all local physical disks.
    /// </summary>
    public IReadOnlyList<DiskHealthInfo> GetDisksHealth()
    {
        Dictionary<int, List<string>> diskToDrives = MapDiskNumbersToDriveLetters();
        var results = new List<DiskHealthInfo>();

        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\Microsoft\Windows\Storage",
                "SELECT DeviceId, FriendlyName, MediaType, BusType, HealthStatus FROM MSFT_PhysicalDisk");

            foreach (ManagementObject disk in searcher.Get())
            {
                using (disk)
                {
                    if (!int.TryParse(disk["DeviceId"]?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int diskNumber))
                    {
                        continue;
                    }

                    string friendlyName = disk["FriendlyName"]?.ToString()?.Trim() ?? $"Disk {diskNumber}";
                    int mediaType = Convert.ToInt32(disk["MediaType"] ?? 0, CultureInfo.InvariantCulture);
                    int busType = Convert.ToInt32(disk["BusType"] ?? 0, CultureInfo.InvariantCulture);
                    int healthCode = Convert.ToInt32(disk["HealthStatus"] ?? 0, CultureInfo.InvariantCulture);

                    string busMediaLabel = FormatBusMedia(busType, mediaType);
                    string healthStatusText = FormatHealthStatus(healthCode);
                    string driveLetters = diskToDrives.TryGetValue(diskNumber, out List<string>? letters)
                        ? string.Join(", ", letters)
                        : string.Empty;

                    int? healthPercent = null;
                    int? tempC = null;
                    double? writtenGb = null;
                    double? readGb = null;
                    ulong? powerOnHours = null;
                    string source = "Windows Storage";

                    if (busType == 17 && TryReadNvmeHealthLog(diskNumber, out NvmeTelemetry nvme))
                    {
                        healthPercent = nvme.HealthPercent;
                        tempC = nvme.TemperatureCelsius;
                        writtenGb = nvme.WrittenGb;
                        readGb = nvme.ReadGb;
                        powerOnHours = nvme.PowerOnHours;
                        source = "NVMe SMART";
                    }
                    else
                    {
                        (int? relWear, int? relTemp, ulong? relPoh) = QueryReliabilityCounter(disk);
                        if (relWear is int wear)
                        {
                            healthPercent = Math.Clamp(100 - wear, 0, 100);
                        }

                        tempC = relTemp;
                        powerOnHours = relPoh;

                        if (TryReadAtaSmartFallback(diskNumber, out int? ataHealth, out int? ataTemp, out double? ataWrittenGb))
                        {
                            healthPercent ??= ataHealth;
                            tempC ??= ataTemp;
                            writtenGb ??= ataWrittenGb;
                            source = "SMART";
                        }
                    }

                    results.Add(new DiskHealthInfo(
                        diskNumber,
                        friendlyName,
                        busMediaLabel,
                        driveLetters,
                        healthPercent,
                        tempC,
                        writtenGb,
                        readGb,
                        powerOnHours,
                        healthStatusText,
                        source));
                }
            }
        }
        catch
        {
            // Fallback to direct PhysicalDrive probing if Windows Storage WMI is unavailable.
            foreach ((int diskNumber, List<string> letters) in diskToDrives.OrderBy(static kv => kv.Key))
            {
                if (TryReadNvmeHealthLog(diskNumber, out NvmeTelemetry nvme))
                {
                    results.Add(new DiskHealthInfo(
                        diskNumber,
                        $"PhysicalDrive{diskNumber}",
                        "NVMe SSD",
                        string.Join(", ", letters),
                        nvme.HealthPercent,
                        nvme.TemperatureCelsius,
                        nvme.WrittenGb,
                        nvme.ReadGb,
                        nvme.PowerOnHours,
                        "Healthy",
                        "NVMe SMART"));
                }
            }
        }

        return results.OrderBy(static d => d.DiskNumber).ToArray();
    }

    private static Dictionary<int, List<string>> MapDiskNumbersToDriveLetters()
    {
        var map = new Dictionary<int, List<string>>();

        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType != DriveType.Fixed)
            {
                continue;
            }

            int? diskNumber = PageFileService.TryGetPhysicalDiskNumber(drive.Name);
            if (diskNumber is int idx)
            {
                if (!map.TryGetValue(idx, out List<string>? list))
                {
                    list = [];
                    map[idx] = list;
                }

                list.Add(drive.Name.TrimEnd('\\'));
            }
        }

        return map;
    }

    private static bool TryReadNvmeHealthLog(int diskNumber, out NvmeTelemetry telemetry)
    {
        telemetry = default;

        using SafeFileHandle handle = CreateFile(
            $@"\\.\PhysicalDrive{diskNumber}",
            GenericRead,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            return false;
        }

        byte[] buffer = new byte[8 + 40 + 512];
        BitConverter.GetBytes(StorageAdapterProtocolSpecificProperty).CopyTo(buffer, 0);
        BitConverter.GetBytes(0).CopyTo(buffer, 4); // PropertyStandardQuery
        BitConverter.GetBytes(ProtocolTypeNvme).CopyTo(buffer, 8);
        BitConverter.GetBytes(NvmeDataTypeLogPage).CopyTo(buffer, 12);
        BitConverter.GetBytes(NvmeSmartHealthLogPage).CopyTo(buffer, 16);
        BitConverter.GetBytes(0).CopyTo(buffer, 20);
        BitConverter.GetBytes(40).CopyTo(buffer, 24); // ProtocolDataOffset
        BitConverter.GetBytes(512).CopyTo(buffer, 28); // ProtocolDataLength

        if (!DeviceIoControl(handle, IoctlStorageQueryProperty, buffer, buffer.Length, buffer, buffer.Length, out _, IntPtr.Zero))
        {
            BitConverter.GetBytes(StorageDeviceProtocolSpecificProperty).CopyTo(buffer, 0);
            if (!DeviceIoControl(handle, IoctlStorageQueryProperty, buffer, buffer.Length, buffer, buffer.Length, out _, IntPtr.Zero))
            {
                return false;
            }
        }

        int dataOffset = 8 + BitConverter.ToInt32(buffer, 24);
        if (dataOffset < 0 || dataOffset + 128 > buffer.Length)
        {
            return false;
        }

        int tempKelvin = BitConverter.ToUInt16(buffer, dataOffset + 1);
        int? tempC = tempKelvin is > 200 and < 420 ? tempKelvin - 273 : null;
        byte pctUsed = buffer[dataOffset + 5];
        int healthPercent = Math.Clamp(100 - pctUsed, 0, 100);

        UInt128 dataUnitsRead = ReadUInt128(buffer, dataOffset + 32);
        UInt128 dataUnitsWritten = ReadUInt128(buffer, dataOffset + 48);
        UInt128 powerOnHours = ReadUInt128(buffer, dataOffset + 112);

        double writtenGb = ((double)dataUnitsWritten * 512_000.0) / 1_000_000_000.0;
        double readGb = ((double)dataUnitsRead * 512_000.0) / 1_000_000_000.0;

        telemetry = new NvmeTelemetry(
            healthPercent,
            tempC,
            writtenGb,
            readGb,
            (ulong)Math.Min((double)powerOnHours, ulong.MaxValue));

        return true;
    }

    private static (int? Wear, int? Temperature, ulong? PowerOnHours) QueryReliabilityCounter(ManagementObject disk)
    {
        try
        {
            using ManagementObjectCollection counters = disk.GetRelationships("MSFT_PhysicalDiskToStorageReliabilityCounter");
            foreach (ManagementBaseObject counter in counters)
            {
                using (counter)
                {
                    int? wear = ToNullableInt(counter["Wear"]);
                    int? temp = ToNullableInt(counter["Temperature"]);
                    ulong? poh = ToNullableUlong(counter["PowerOnHours"]);
                    return (wear, temp, poh);
                }
            }
        }
        catch
        {
            // Ignore when controller doesn't implement reliability counters.
        }

        return (null, null, null);
    }

    private static bool TryReadAtaSmartFallback(
        int diskNumber,
        out int? healthPercent,
        out int? temperatureC,
        out double? writtenGb)
    {
        healthPercent = null;
        temperatureC = null;
        writtenGb = null;

        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\wmi",
                "SELECT InstanceName, VendorSpecific FROM MSStorageDriver_FailurePredictData");

            int index = 0;
            foreach (ManagementBaseObject item in searcher.Get())
            {
                using (item)
                {
                    if (index != diskNumber)
                    {
                        index++;
                        continue;
                    }

                    if (item["VendorSpecific"] is not byte[] vendor || vendor.Length < 362)
                    {
                        return false;
                    }

                    for (int offset = 2; offset + 12 <= vendor.Length; offset += 12)
                    {
                        byte attrId = vendor[offset];
                        if (attrId == 0)
                        {
                            continue;
                        }

                        byte currentVal = vendor[offset + 3];
                        ulong raw = ReadLittleEndian48(vendor, offset + 5);

                        switch (attrId)
                        {
                            case 231: // SSD Life Left
                            case 177: // Wear Leveling Count
                                healthPercent ??= Math.Clamp((int)currentVal, 0, 100);
                                break;
                            case 194: // Temperature Celsius
                                int temp = (int)(raw & 0xFF);
                                if (temp is > 0 and < 120)
                                {
                                    temperatureC ??= temp;
                                }

                                break;
                            case 241: // Total LBAs Written (standard 512B LBA)
                                writtenGb ??= (raw * 512.0) / 1_000_000_000.0;
                                break;
                        }
                    }

                    return healthPercent.HasValue || temperatureC.HasValue || writtenGb.HasValue;
                }
            }
        }
        catch
        {
            // Ignore if WMI SMART class is unavailable.
        }

        return false;
    }

    private static UInt128 ReadUInt128(byte[] buffer, int offset)
    {
        ulong lo = BitConverter.ToUInt64(buffer, offset);
        ulong hi = BitConverter.ToUInt64(buffer, offset + 8);
        return ((UInt128)hi << 64) | lo;
    }

    private static ulong ReadLittleEndian48(byte[] buffer, int offset)
    {
        ulong result = 0;
        for (int i = 5; i >= 0; i--)
        {
            result = (result << 8) | buffer[offset + i];
        }

        return result;
    }

    private static int? ToNullableInt(object? value) =>
        value is null ? null : Convert.ToInt32(value, CultureInfo.InvariantCulture);

    private static ulong? ToNullableUlong(object? value) =>
        value is null ? null : Convert.ToUInt64(value, CultureInfo.InvariantCulture);

    private static string FormatBusMedia(int busType, int mediaType)
    {
        string media = mediaType switch
        {
            3 => "HDD",
            4 => "SSD",
            5 => "SCM",
            _ => "Drive"
        };

        return busType switch
        {
            17 => $"NVMe {media}",
            11 => $"SATA {media}",
            7 => $"USB {media}",
            _ => media
        };
    }

    private static string FormatHealthStatus(int healthCode) => healthCode switch
    {
        0 => "Healthy",
        1 => "Warning",
        2 => "Unhealthy",
        _ => "Unknown"
    };

    private readonly record struct NvmeTelemetry(
        int HealthPercent,
        int? TemperatureCelsius,
        double WrittenGb,
        double ReadGb,
        ulong PowerOnHours);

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
        byte[] lpInBuffer,
        int nInBufferSize,
        byte[] lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        IntPtr lpOverlapped);
}
