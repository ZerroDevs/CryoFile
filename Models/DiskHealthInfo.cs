using System.Globalization;

namespace CryoFile.Models;

/// <summary>
/// Physical disk health, wear, temperature, and total host bytes written/read.
/// </summary>
public sealed record DiskHealthInfo(
    int DiskNumber,
    string FriendlyName,
    string BusMediaLabel,
    string DriveLetters,
    int? HealthPercent,
    int? TemperatureCelsius,
    double? DataWrittenGb,
    double? DataReadGb,
    ulong? PowerOnHours,
    string HealthStatusText,
    string TelemetrySource)
{
    public string TitleText =>
        string.IsNullOrWhiteSpace(DriveLetters)
            ? $"Disk {DiskNumber} · {FriendlyName}"
            : $"Disk {DiskNumber} ({DriveLetters}) · {FriendlyName}";

    public string HealthDisplay =>
        HealthPercent is int h ? $"{h}%" : HealthStatusText;

    public string TemperatureDisplay =>
        TemperatureCelsius is int t ? $"{t}°C" : "N/A";

    public string DataWrittenDisplay
    {
        get
        {
            if (DataWrittenGb is not double gb)
            {
                return "N/A";
            }

            return gb >= 1000.0
                ? string.Create(CultureInfo.InvariantCulture, $"{gb / 1000.0:0.00} TB ({gb:0} GB)")
                : string.Create(CultureInfo.InvariantCulture, $"{gb:0.0} GB");
        }
    }

    public string MetricsSummaryText
    {
        get
        {
            string poh = PowerOnHours is ulong h ? $" · {h}h on" : string.Empty;
            return $"Health: {HealthDisplay} · {TemperatureDisplay} · Written: {DataWrittenDisplay}{poh}";
        }
    }
}
