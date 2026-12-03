using System.Globalization;

namespace CryoFile.Models;

/// <summary>
/// Represents an eligible fixed NTFS drive where pagefile.sys can be placed.
/// </summary>
public sealed record DriveOption(
    string DriveRoot,
    string VolumeLabel,
    ulong FreeBytes,
    ulong TotalBytes,
    int? DiskNumber,
    string DiskFriendlyName,
    int? HealthPercent)
{
    public string DriveName => DriveRoot.TrimEnd('\\');

    public string DisplayLabel
    {
        get
        {
            double freeGb = FreeBytes / (1024d * 1024d * 1024d);
            string healthPart = HealthPercent is int h ? $" · {h}% health" : string.Empty;
            string labelPart = string.IsNullOrWhiteSpace(VolumeLabel) ? string.Empty : $" [{VolumeLabel}]";
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{DriveName}{labelPart} ({freeGb:0.0} GB free{healthPart})");
        }
    }
}
