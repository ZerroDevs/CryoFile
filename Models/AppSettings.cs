namespace CryoFile.Models;

/// <summary>
/// Persisted user preferences and update status stored under %APPDATA%\CryoFile\settings.json.
/// </summary>
public sealed class AppSettings
{
    public string Theme { get; set; } = "Light";
    public string UpdateChannel { get; set; } = "Stable";
    public bool AutomaticUpdateChecks { get; set; } = true;
    public DateTime? LastUpdateCheckUtc { get; set; }
    public string LastUpdateOutcome { get; set; } = string.Empty;
    public string LastUpdateVersion { get; set; } = string.Empty;
    public string LastUpdateDetail { get; set; } = string.Empty;
}
