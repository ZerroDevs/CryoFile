using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using CryoFile.Models;
using CryoFile.Services;

namespace CryoFile.ViewModels;

/// <summary>
/// Represents a labeled tick mark along the custom size slider scale.
/// </summary>
public sealed record ScaleTick(
    int ValueGb,
    string Label,
    bool IsDefault,
    double NormalizedPosition);

public enum PressureSeverity
{
    Normal = 0,
    High = 1,
    Critical = 2
}

/// <summary>
/// Coordinates CryoFile state: live memory telemetry, disk health, drive picker, slider sizing,
/// memory tweaks, working-set trimming, and self-updates.
/// </summary>
public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private const int PreferredMaxSliderGb = 64;
    private const int SliderStep = 2;

    private readonly PageFileService _pageFileService;
    private readonly DiskHealthService _diskHealthService;
    private readonly MemoryTweaksService _memoryTweaksService;
    private readonly PowerService _powerService;
    private readonly Func<bool> _confirmRestart;
    private readonly Func<string, bool> _confirmAction;
    private readonly DispatcherTimer _monitorTimer;

    private PageFileMode _currentMode = PageFileMode.Unknown;
    private string _statusText = "Checking...";
    private string _configuredSummaryText = "Reading system configuration...";

    private double _ramUsagePercent;
    private string _ramUsageText = "-";
    private PressureSeverity _ramPressure = PressureSeverity.Normal;

    private double _commitUsagePercent;
    private string _commitUsageText = "-";
    private PressureSeverity _commitPressure = PressureSeverity.Normal;
    private string _sessionPageFileUsageText = "-";
    private string _memoryListsText = "-";
    private string _appWorkingSetText = "-";

    private IReadOnlyList<DiskHealthInfo> _diskHealthItems = Array.Empty<DiskHealthInfo>();
    private IReadOnlyList<DriveOption> _availableDrives = Array.Empty<DriveOption>();
    private DriveOption? _selectedDrive;

    private string _configuredDriveRoot = @"C:\";
    private string _driveFreeText = "-";

    private int _maxSliderGb = PreferredMaxSliderGb;
    private int _defaultSizeGb = 12;
    private int _selectedSizeGb = 12;
    private int _selectedMaxGb = 12;
    private bool _isAllowGrowth;
    private int? _observedAutoDefaultGb;
    private int? _configuredInitialMb;
    private int? _configuredMaximumMb;
    private IReadOnlyList<ScaleTick> _scaleTicks = Array.Empty<ScaleTick>();
    private bool _hasInitializedSlider;

    private bool _clearPageFileAtShutdown;
    private bool _disablePagingExecutive;
    private bool _memoryCompressionEnabled;
    private bool _isMemoryCompressionAvailable;
    private bool _isSyncingTweaks;

    private bool _isWindowMinimized;
    private int _timerTickCount;
    private bool _isSlowRefreshRunning;
    private bool _isRestartPending;
    private string? _errorMessage;
    private bool _isDarkTheme;

    // Update state
    private ReleaseInfo? _availableRelease;
    private string _updateChannel = UpdateService.NormalizeChannel(SettingsService.Instance.Current.UpdateChannel);
    private string _updateStatusText = $"v{UpdateService.CurrentVersion}";
    private bool _isCheckingUpdates;
    private bool _isDownloadingUpdate;
    private int _updateProgressPercent;
    private bool _isRollbackReady;
    private string _rollbackButtonText = "Rollback";
    private CancellationTokenSource? _updateCts;

    public MainViewModel(
        PageFileService pageFileService,
        DiskHealthService diskHealthService,
        MemoryTweaksService memoryTweaksService,
        PowerService powerService,
        Func<bool> confirmRestart,
        Func<string, bool>? confirmAction = null,
        bool enableTimer = true)
    {
        _pageFileService = pageFileService;
        _diskHealthService = diskHealthService;
        _memoryTweaksService = memoryTweaksService;
        _powerService = powerService;
        _confirmRestart = confirmRestart;
        _confirmAction = confirmAction ?? (_ => true);

        DisablePageFileCommand = new RelayCommand(DisablePageFile, CanExecuteDisable);
        EnableAutoPageFileCommand = new RelayCommand(EnableAutoPageFile, CanExecuteEnableAuto);
        ApplyCustomSizeCommand = new RelayCommand(ApplyCustomSize, CanExecuteApplyCustom);
        ApplyPresetCommand = new RelayCommand<int>(ApplyPreset);
        SnapToDefaultCommand = new RelayCommand(SnapToDefault, () => !IsAtDefaultSize);
        RefreshDisksCommand = new RelayCommand(() => _ = RefreshSlowTelemetryAsync());
        TrimRamNowCommand = new RelayCommand(TrimAppMemoryNow);
        CheckUpdatesCommand = new RelayCommand(() => _ = CheckForUpdatesAsync(userInitiated: true), () => !IsCheckingUpdates && !IsDownloadingUpdate);
        InstallUpdateCommand = new RelayCommand(() => _ = InstallAvailableUpdateAsync(), () => HasAvailableUpdate && !IsDownloadingUpdate && !IsCheckingUpdates);
        CancelUpdateCommand = new RelayCommand(CancelUpdateDownload, () => IsDownloadingUpdate);
        RollbackUpdateCommand = new RelayCommand(TriggerRollback, () => IsRollbackReady && !IsDownloadingUpdate && !IsCheckingUpdates);
        ToggleUpdateChannelCommand = new RelayCommand(ToggleUpdateChannel, () => !IsDownloadingUpdate && !IsCheckingUpdates);
        RestartNowCommand = new RelayCommand(RestartNow, () => IsRestartPending);
        RestartLaterCommand = new RelayCommand(RestartLater, () => IsRestartPending);
        DismissErrorCommand = new RelayCommand(DismissError, () => HasError);

        _monitorTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _monitorTimer.Tick += OnMonitorTimerTick;

        if (enableTimer)
        {
            _monitorTimer.Start();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public RelayCommand DisablePageFileCommand { get; }
    public RelayCommand EnableAutoPageFileCommand { get; }
    public RelayCommand ApplyCustomSizeCommand { get; }
    public RelayCommand<int> ApplyPresetCommand { get; }
    public RelayCommand SnapToDefaultCommand { get; }
    public RelayCommand RefreshDisksCommand { get; }
    public RelayCommand TrimRamNowCommand { get; }
    public RelayCommand CheckUpdatesCommand { get; }
    public RelayCommand InstallUpdateCommand { get; }
    public RelayCommand CancelUpdateCommand { get; }
    public RelayCommand RollbackUpdateCommand { get; }
    public RelayCommand ToggleUpdateChannelCommand { get; }
    public RelayCommand RestartNowCommand { get; }
    public RelayCommand RestartLaterCommand { get; }
    public RelayCommand DismissErrorCommand { get; }

    public string AppVersionDisplay => $"v{UpdateService.CurrentVersion}";
    public int MinSliderGb => 4;
    public int SliderStepGb => SliderStep;

    public int MaxSliderGb
    {
        get => _maxSliderGb;
        private set => SetProperty(ref _maxSliderGb, value);
    }

    public int DefaultSizeGb
    {
        get => _defaultSizeGb;
        private set
        {
            if (SetProperty(ref _defaultSizeGb, value))
            {
                OnPropertyChanged(nameof(IsAtDefaultSize));
                OnPropertyChanged(nameof(SliderBadgeText));
                SnapToDefaultCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public int SelectedSizeGb
    {
        get => _selectedSizeGb;
        set
        {
            int clamped = Math.Clamp(value, MinSliderGb, MaxSliderGb);
            if (SetProperty(ref _selectedSizeGb, clamped))
            {
                MemoryTrimService.Instance.PauseForInteraction();
                if (!IsAllowGrowth || _selectedMaxGb < clamped)
                {
                    SelectedMaxGb = clamped;
                }

                OnPropertyChanged(nameof(IsAtDefaultSize));
                OnPropertyChanged(nameof(SelectedSizeLabel));
                OnPropertyChanged(nameof(SliderBadgeText));
                ApplyCustomSizeCommand.RaiseCanExecuteChanged();
                SnapToDefaultCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public int SelectedMaxGb
    {
        get => _selectedMaxGb;
        set
        {
            int clamped = Math.Clamp(value, SelectedSizeGb, MaxSliderGb);
            if (SetProperty(ref _selectedMaxGb, clamped))
            {
                MemoryTrimService.Instance.PauseForInteraction();
                OnPropertyChanged(nameof(SelectedSizeLabel));
                OnPropertyChanged(nameof(SliderBadgeText));
                ApplyCustomSizeCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsAllowGrowth
    {
        get => _isAllowGrowth;
        set
        {
            if (SetProperty(ref _isAllowGrowth, value))
            {
                if (!value)
                {
                    SelectedMaxGb = SelectedSizeGb;
                }
                else if (SelectedMaxGb == SelectedSizeGb && SelectedSizeGb + 8 <= MaxSliderGb)
                {
                    SelectedMaxGb = SelectedSizeGb + 8;
                }

                OnPropertyChanged(nameof(SelectedSizeLabel));
                OnPropertyChanged(nameof(SliderBadgeText));
                OnPropertyChanged(nameof(SizeHelpText));
                ApplyCustomSizeCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsAtDefaultSize => SelectedSizeGb == DefaultSizeGb && (!IsAllowGrowth || SelectedMaxGb == DefaultSizeGb);

    public string SelectedSizeLabel =>
        IsAllowGrowth
            ? string.Create(CultureInfo.InvariantCulture, $"{SelectedSizeGb} - {SelectedMaxGb} GB")
            : string.Create(CultureInfo.InvariantCulture, $"{SelectedSizeGb} GB");

    public string SizeHelpText =>
        IsAllowGrowth
            ? "Sets Initial (minimum) and Maximum size in GB"
            : "Sets fixed Initial and Maximum size (GB)";

    public string SliderBadgeText
    {
        get
        {
            if (IsAtDefaultSize)
            {
                return $"Default ({DefaultSizeGb} GB)";
            }

            if (IsAllowGrowth)
            {
                return $"Growth {SelectedSizeGb} to {SelectedMaxGb} GB";
            }

            int delta = SelectedSizeGb - DefaultSizeGb;
            return delta > 0
                ? $"+{delta} GB vs Default"
                : $"{delta} GB vs Default";
        }
    }

    public IReadOnlyList<ScaleTick> ScaleTicks
    {
        get => _scaleTicks;
        private set => SetProperty(ref _scaleTicks, value);
    }

    public IReadOnlyList<DriveOption> AvailableDrives
    {
        get => _availableDrives;
        private set => SetProperty(ref _availableDrives, value);
    }

    public DriveOption? SelectedDrive
    {
        get => _selectedDrive;
        set
        {
            if (SetProperty(ref _selectedDrive, value) && value is not null)
            {
                UpdateDriveBounds(value);
                ApplyCustomSizeCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string DriveFreeText
    {
        get => _driveFreeText;
        private set => SetProperty(ref _driveFreeText, value);
    }

    public PageFileMode CurrentMode
    {
        get => _currentMode;
        private set
        {
            if (SetProperty(ref _currentMode, value))
            {
                OnPropertyChanged(nameof(IsDisabledMode));
                OnPropertyChanged(nameof(IsEnabledMode));
                DisablePageFileCommand.RaiseCanExecuteChanged();
                EnableAutoPageFileCommand.RaiseCanExecuteChanged();
                ApplyCustomSizeCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsDisabledMode => CurrentMode == PageFileMode.Disabled;
    public bool IsEnabledMode => CurrentMode is PageFileMode.EnabledAuto or PageFileMode.EnabledCustom;

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string ConfiguredSummaryText
    {
        get => _configuredSummaryText;
        private set => SetProperty(ref _configuredSummaryText, value);
    }

    public double RamUsagePercent
    {
        get => _ramUsagePercent;
        private set => SetProperty(ref _ramUsagePercent, value);
    }

    public string RamUsageText
    {
        get => _ramUsageText;
        private set => SetProperty(ref _ramUsageText, value);
    }

    public PressureSeverity RamPressure
    {
        get => _ramPressure;
        private set => SetProperty(ref _ramPressure, value);
    }

    public double CommitUsagePercent
    {
        get => _commitUsagePercent;
        private set => SetProperty(ref _commitUsagePercent, value);
    }

    public string CommitUsageText
    {
        get => _commitUsageText;
        private set => SetProperty(ref _commitUsageText, value);
    }

    public PressureSeverity CommitPressure
    {
        get => _commitPressure;
        private set => SetProperty(ref _commitPressure, value);
    }

    public string SessionPageFileUsageText
    {
        get => _sessionPageFileUsageText;
        private set => SetProperty(ref _sessionPageFileUsageText, value);
    }

    public string MemoryListsText
    {
        get => _memoryListsText;
        private set => SetProperty(ref _memoryListsText, value);
    }

    public string AppWorkingSetText
    {
        get => _appWorkingSetText;
        private set => SetProperty(ref _appWorkingSetText, value);
    }

    public IReadOnlyList<DiskHealthInfo> DiskHealthItems
    {
        get => _diskHealthItems;
        private set => SetProperty(ref _diskHealthItems, value);
    }

    public bool ClearPageFileAtShutdown
    {
        get => _clearPageFileAtShutdown;
        set
        {
            if (SetProperty(ref _clearPageFileAtShutdown, value) && !_isSyncingTweaks)
            {
                ApplyClearAtShutdown(value);
            }
        }
    }

    public bool DisablePagingExecutive
    {
        get => _disablePagingExecutive;
        set
        {
            if (SetProperty(ref _disablePagingExecutive, value) && !_isSyncingTweaks)
            {
                ApplyDisablePagingExecutive(value);
            }
        }
    }

    public bool MemoryCompressionEnabled
    {
        get => _memoryCompressionEnabled;
        set
        {
            if (SetProperty(ref _memoryCompressionEnabled, value) && !_isSyncingTweaks)
            {
                ApplyMemoryCompression(value);
            }
        }
    }

    public bool IsMemoryCompressionAvailable
    {
        get => _isMemoryCompressionAvailable;
        private set => SetProperty(ref _isMemoryCompressionAvailable, value);
    }

    public bool IsRestartPending
    {
        get => _isRestartPending;
        private set
        {
            if (SetProperty(ref _isRestartPending, value))
            {
                RestartNowCommand.RaiseCanExecuteChanged();
                RestartLaterCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
                DismissErrorCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool IsDarkTheme
    {
        get => _isDarkTheme;
        set
        {
            if (SetProperty(ref _isDarkTheme, value))
            {
                OnPropertyChanged(nameof(ThemeButtonText));
                OnPropertyChanged(nameof(ThemeButtonTooltip));
            }
        }
    }

    public string ThemeButtonText => IsDarkTheme ? "Light" : "Dark";
    public string ThemeButtonTooltip => IsDarkTheme ? "Switch to Light mode" : "Switch to Dark mode";

    public string UpdateChannel
    {
        get => _updateChannel;
        private set
        {
            if (SetProperty(ref _updateChannel, value))
            {
                OnPropertyChanged(nameof(UpdateChannelDisplay));
            }
        }
    }

    public string UpdateChannelDisplay => $"Channel: {UpdateChannel}";

    public string UpdateStatusText
    {
        get => _updateStatusText;
        private set => SetProperty(ref _updateStatusText, value);
    }

    public bool IsCheckingUpdates
    {
        get => _isCheckingUpdates;
        private set
        {
            if (SetProperty(ref _isCheckingUpdates, value))
            {
                CheckUpdatesCommand.RaiseCanExecuteChanged();
                InstallUpdateCommand.RaiseCanExecuteChanged();
                RollbackUpdateCommand.RaiseCanExecuteChanged();
                ToggleUpdateChannelCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsDownloadingUpdate
    {
        get => _isDownloadingUpdate;
        private set
        {
            if (SetProperty(ref _isDownloadingUpdate, value))
            {
                CheckUpdatesCommand.RaiseCanExecuteChanged();
                InstallUpdateCommand.RaiseCanExecuteChanged();
                CancelUpdateCommand.RaiseCanExecuteChanged();
                RollbackUpdateCommand.RaiseCanExecuteChanged();
                ToggleUpdateChannelCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public int UpdateProgressPercent
    {
        get => _updateProgressPercent;
        private set => SetProperty(ref _updateProgressPercent, value);
    }

    public bool HasAvailableUpdate => _availableRelease is not null;
    public string InstallUpdateButtonText => _availableRelease is not null ? $"Install v{_availableRelease.Version}" : "Install Update";

    public bool IsRollbackReady
    {
        get => _isRollbackReady;
        private set
        {
            if (SetProperty(ref _isRollbackReady, value))
            {
                RollbackUpdateCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string RollbackButtonText
    {
        get => _rollbackButtonText;
        private set => SetProperty(ref _rollbackButtonText, value);
    }

    public void SetWindowMinimized(bool minimized)
    {
        _isWindowMinimized = minimized;
        _monitorTimer.Interval = minimized ? TimeSpan.FromSeconds(10) : TimeSpan.FromSeconds(2);
    }

    /// <summary>
    /// Loads full configuration, eligible drives, disk health, memory tweaks, and update readiness.
    /// </summary>
    public void RefreshStatus()
    {
        try
        {
            ErrorMessage = null;
            PageFileStatus status = _pageFileService.GetStatus(includeWmiPageFileUsage: true);
            IReadOnlyList<DiskHealthInfo> disks = _diskHealthService.GetDisksHealth();
            IReadOnlyList<DriveOption> drives = _pageFileService.GetEligibleDrives(disks);
            MemoryTweaksState tweaks = _memoryTweaksService.GetState();

            DiskHealthItems = disks;
            AvailableDrives = drives;

            ApplyPageFileStatus(status, drives);
            ApplyTweaksState(tweaks);
            RefreshUpdateReadiness();
        }
        catch (Exception ex)
        {
            CurrentMode = PageFileMode.Unknown;
            StatusText = "Unavailable";
            ConfiguredSummaryText = "Could not read Page File configuration.";
            ErrorMessage = FormatActionError("Failed to read system status", ex);
        }
    }

    public void RefreshLiveMemory(bool includeWmiUsage = false)
    {
        try
        {
            MemoryTelemetry telemetry = _pageFileService.GetMemoryTelemetry(includeWmiUsage);
            UpdateMemoryBindings(telemetry, includeWmiUsage);
        }
        catch
        {
        }
    }

    public async Task RefreshSlowTelemetryAsync()
    {
        if (_isSlowRefreshRunning)
        {
            return;
        }

        _isSlowRefreshRunning = true;
        try
        {
            (MemoryTelemetry telemetry, IReadOnlyList<DiskHealthInfo> disks) = await Task.Run(() =>
            {
                MemoryTelemetry t = _pageFileService.GetMemoryTelemetry(includeWmiPageFileUsage: true);
                IReadOnlyList<DiskHealthInfo> d = _diskHealthService.GetDisksHealth();
                return (t, d);
            });

            DiskHealthItems = disks;
            UpdateMemoryBindings(telemetry, includeSessionUsage: true);
        }
        catch
        {
        }
        finally
        {
            _isSlowRefreshRunning = false;
        }
    }

    public void RefreshUpdateReadiness()
    {
        try
        {
            UpdateCompletionInfo? completed = UpdateCompletionService.ReadPending(UpdateService.CurrentVersion);
            if (completed != null)
            {
                UpdateStatusText = $"Updated from v{completed.FromVersion} to v{completed.ToVersion}";
                UpdateCompletionService.Clear();
            }

            RollbackReadinessResult rollback = RollbackReadinessService.Verify();
            UpdateBackupInfo? backup = rollback.Ready ? UpdateBackupService.GetCurrent() : null;
            IsRollbackReady = rollback.Ready && backup != null;
            RollbackButtonText = backup != null ? $"Rollback v{backup.Version}" : "Rollback";
        }
        catch
        {
            IsRollbackReady = false;
        }
    }

    public async Task CheckForUpdatesAsync(bool userInitiated)
    {
        if (IsCheckingUpdates || IsDownloadingUpdate)
        {
            return;
        }

        IsCheckingUpdates = true;
        UpdateStatusText = "Checking GitHub Releases...";

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            ReleaseInfo? release = await UpdateService.Instance.GetLatestReleaseAsync(cts.Token);

            if (release == null)
            {
                _availableRelease = null;
                OnPropertyChanged(nameof(HasAvailableUpdate));
                OnPropertyChanged(nameof(InstallUpdateButtonText));
                InstallUpdateCommand.RaiseCanExecuteChanged();
                UpdateStatusService.Instance.Record(UpdateCheckOutcome.NoReleases, UpdateService.CurrentVersion);
                UpdateStatusText = $"v{UpdateService.CurrentVersion} (no releases published yet)";
                return;
            }

            if (UpdateService.IsNewer(release.Version, UpdateService.CurrentVersion))
            {
                _availableRelease = release;
                OnPropertyChanged(nameof(HasAvailableUpdate));
                OnPropertyChanged(nameof(InstallUpdateButtonText));
                InstallUpdateCommand.RaiseCanExecuteChanged();
                UpdateStatusService.Instance.Record(UpdateCheckOutcome.Available, release.Version, release.AssetName);
                UpdateStatusText = release.IsDeltaPatch
                    ? $"Update v{release.Version} ready (delta patch)"
                    : $"Update v{release.Version} available ({release.AssetName})";
            }
            else
            {
                _availableRelease = null;
                OnPropertyChanged(nameof(HasAvailableUpdate));
                OnPropertyChanged(nameof(InstallUpdateButtonText));
                InstallUpdateCommand.RaiseCanExecuteChanged();
                UpdateStatusService.Instance.Record(UpdateCheckOutcome.UpToDate, UpdateService.CurrentVersion);
                UpdateStatusText = $"Up to date (v{UpdateService.CurrentVersion})";
            }
        }
        catch (Exception ex)
        {
            UpdateStatusService.Instance.Record(UpdateCheckOutcome.Failed, UpdateService.CurrentVersion, ex.Message);
            if (userInitiated)
            {
                UpdateStatusText = $"Update check failed: {ex.Message}";
            }
            else
            {
                UpdateStatusText = $"v{UpdateService.CurrentVersion}";
            }
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    private async Task InstallAvailableUpdateAsync()
    {
        ReleaseInfo? release = _availableRelease;
        if (release == null || IsDownloadingUpdate || IsCheckingUpdates)
        {
            return;
        }

        IsDownloadingUpdate = true;
        UpdateProgressPercent = 0;
        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<UpdateDownloadProgress>(p =>
            {
                UpdateProgressPercent = p.Percent;
                double mbps = p.BytesPerSecond / (1024d * 1024d);
                UpdateStatusText = p.TotalBytes.HasValue
                    ? $"Downloading v{release.Version}: {p.Percent}% ({mbps:0.0} MB/s)"
                    : $"Downloading v{release.Version}...";
            });

            PreparedUpdate prepared = await UpdateService.Instance.DownloadAsync(release, progress, _updateCts.Token);

            UpdateStatusText = $"Creating verified rollback backup (v{UpdateService.CurrentVersion})...";
            string? backupPath = null;
            if (prepared.Kind != UpdateAssetKind.Installer)
            {
                await Task.Run(() => UpdateBackupService.CreateBackup(UpdateService.CurrentVersion));
                backupPath = UpdateBackupService.GetCurrent()?.Path;
            }

            string? updateId = UpdateCompletionService.RecordPending(UpdateService.CurrentVersion, release.Version);
            UpdateStatusText = $"Applying update v{release.Version}...";
            UpdateService.LaunchUpdater(prepared, updateId, backupPath);

            Application.Current.Shutdown();
        }
        catch (OperationCanceledException)
        {
            UpdateStatusText = $"Download canceled (v{UpdateService.CurrentVersion})";
        }
        catch (Exception ex)
        {
            UpdateStatusText = $"Update failed: {ex.Message}";
            ErrorMessage = FormatActionError("Update installation failed", ex);
        }
        finally
        {
            IsDownloadingUpdate = false;
            UpdateProgressPercent = 0;
            _updateCts?.Dispose();
            _updateCts = null;
        }
    }

    private void CancelUpdateDownload()
    {
        _updateCts?.Cancel();
    }

    private void TriggerRollback()
    {
        UpdateBackupInfo? backup = UpdateBackupService.GetCurrent();
        if (backup == null)
        {
            ErrorMessage = "No verified rollback backup is available.";
            return;
        }

        if (!_confirmAction($"Restore CryoFile back to v{backup.Version}?\n\nCryoFile will close, restore files, and relaunch."))
        {
            return;
        }

        try
        {
            UpdateService.LaunchRollback(backup.Path);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatActionError("Rollback failed", ex);
        }
    }

    private void ToggleUpdateChannel()
    {
        string next = UpdateChannel == "Stable" ? "Preview" : "Stable";
        UpdateChannel = next;
        SettingsService.Instance.Current.UpdateChannel = next;
        SettingsService.Instance.Save();
        UpdateService.Instance.ResetChannelCache();
        _ = CheckForUpdatesAsync(userInitiated: true);
    }

    private void TrimAppMemoryNow()
    {
        MemoryTrimService.Instance.ScheduleTrim(TimeSpan.FromMilliseconds(50));
        var refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        refreshTimer.Tick += (_, _) =>
        {
            refreshTimer.Stop();
            UpdateAppWorkingSet();
        };
        refreshTimer.Start();
    }

    public static IReadOnlyList<ScaleTick> BuildScaleTicks(int minGb, int maxGb, int defaultGb, int stepGb)
    {
        if (maxGb <= minGb)
        {
            return [new ScaleTick(minGb, $"{minGb}", true, 0d)];
        }

        var values = new SortedSet<int> { minGb, maxGb };

        int span = maxGb - minGb;
        int interval = Math.Max(stepGb, (int)(Math.Round((span / 5d) / stepGb) * stepGb));
        for (int v = minGb + interval; v < maxGb; v += interval)
        {
            if (Math.Abs(v - maxGb) >= interval / 2)
            {
                values.Add(v);
            }
        }

        int collisionThreshold = Math.Max(2, (int)Math.Ceiling(span * 0.06));
        values.RemoveWhere(v => v != defaultGb && v != minGb && v != maxGb && Math.Abs(v - defaultGb) < collisionThreshold);
        values.Add(defaultGb);

        var result = new List<ScaleTick>(values.Count);
        foreach (int v in values)
        {
            double normalized = (double)(v - minGb) / span;
            result.Add(new ScaleTick(
                v,
                string.Create(CultureInfo.InvariantCulture, $"{v}"),
                v == defaultGb,
                normalized));
        }

        return result;
    }

    public void Dispose()
    {
        _monitorTimer.Stop();
        _monitorTimer.Tick -= OnMonitorTimerTick;
        _updateCts?.Cancel();
        _updateCts?.Dispose();
    }

    private void OnMonitorTimerTick(object? sender, EventArgs e)
    {
        if (_isWindowMinimized)
        {
            return;
        }

        _timerTickCount++;
        RefreshLiveMemory(includeWmiUsage: false);

        if (_timerTickCount % 5 == 0)
        {
            _ = RefreshSlowTelemetryAsync();
        }
    }

    private void ApplyPageFileStatus(PageFileStatus status, IReadOnlyList<DriveOption> drives)
    {
        _configuredDriveRoot = status.TargetDriveRoot;
        _configuredInitialMb = status.CustomInitialMb;
        _configuredMaximumMb = status.CustomMaximumMb;

        DriveOption? matchedDrive = drives.FirstOrDefault(
            d => string.Equals(d.DriveRoot, status.TargetDriveRoot, StringComparison.OrdinalIgnoreCase))
            ?? drives.FirstOrDefault();

        if (matchedDrive is not null && SelectedDrive?.DriveRoot != matchedDrive.DriveRoot)
        {
            _selectedDrive = matchedDrive;
            OnPropertyChanged(nameof(SelectedDrive));
        }

        ulong effectiveFreeBytes = matchedDrive?.FreeBytes ?? status.DriveFreeBytes;
        DriveFreeText = effectiveFreeBytes > 0
            ? $"{PageFileService.FormatMemorySize(effectiveFreeBytes)} free"
            : "Drive info unavailable";

        MaxSliderGb = PageFileService.CalculateMaxSliderGb(
            effectiveFreeBytes,
            MinSliderGb,
            PreferredMaxSliderGb,
            SliderStep);

        if (status.Mode == PageFileMode.EnabledAuto && status.Telemetry.ActiveSessionPageFileBytes > 0)
        {
            _observedAutoDefaultGb = PageFileService.EstimateDefaultSizeGb(
                status.Telemetry,
                status.Mode,
                MinSliderGb,
                MaxSliderGb,
                SliderStep);
        }

        DefaultSizeGb = _observedAutoDefaultGb ?? PageFileService.EstimateDefaultSizeGb(
            status.Telemetry,
            status.Mode,
            MinSliderGb,
            MaxSliderGb,
            SliderStep);

        ScaleTicks = BuildScaleTicks(MinSliderGb, MaxSliderGb, DefaultSizeGb, SliderStep);

        CurrentMode = status.Mode;
        StatusText = status.ModeDisplayText;
        ConfiguredSummaryText = BuildConfiguredSummary(status);
        UpdateMemoryBindings(status.Telemetry, includeSessionUsage: true);

        if (!_hasInitializedSlider)
        {
            if (status.Mode == PageFileMode.EnabledCustom &&
                status.CustomInitialMb is > 0 &&
                status.CustomMaximumMb is > 0)
            {
                int initGb = RoundToStep(status.CustomInitialMb.Value / 1024d, SliderStep);
                int maxGb = RoundToStep(status.CustomMaximumMb.Value / 1024d, SliderStep);
                IsAllowGrowth = maxGb > initGb;
                SelectedSizeGb = initGb;
                SelectedMaxGb = Math.Max(initGb, maxGb);
            }
            else
            {
                IsAllowGrowth = false;
                SelectedSizeGb = DefaultSizeGb;
                SelectedMaxGb = DefaultSizeGb;
            }

            _hasInitializedSlider = true;
        }
        else
        {
            SelectedSizeGb = Math.Clamp(SelectedSizeGb, MinSliderGb, MaxSliderGb);
            SelectedMaxGb = Math.Clamp(SelectedMaxGb, SelectedSizeGb, MaxSliderGb);
        }

        ApplyCustomSizeCommand.RaiseCanExecuteChanged();
    }

    private void UpdateDriveBounds(DriveOption drive)
    {
        DriveFreeText = drive.FreeBytes > 0
            ? $"{PageFileService.FormatMemorySize(drive.FreeBytes)} free"
            : "Drive info unavailable";

        MaxSliderGb = PageFileService.CalculateMaxSliderGb(
            drive.FreeBytes,
            MinSliderGb,
            PreferredMaxSliderGb,
            SliderStep);

        DefaultSizeGb = Math.Clamp(DefaultSizeGb, MinSliderGb, MaxSliderGb);
        ScaleTicks = BuildScaleTicks(MinSliderGb, MaxSliderGb, DefaultSizeGb, SliderStep);
        SelectedSizeGb = Math.Clamp(SelectedSizeGb, MinSliderGb, MaxSliderGb);
        SelectedMaxGb = Math.Clamp(SelectedMaxGb, SelectedSizeGb, MaxSliderGb);
    }

    private void UpdateMemoryBindings(MemoryTelemetry telemetry, bool includeSessionUsage)
    {
        string usedRam = PageFileService.FormatMemorySize(telemetry.UsedPhysicalBytes);
        string totalRam = PageFileService.FormatMemorySize(telemetry.TotalPhysicalBytes);
        RamUsagePercent = telemetry.PhysicalUsedPercent;
        RamUsageText = string.Create(CultureInfo.InvariantCulture, $"{usedRam} / {totalRam} ({telemetry.PhysicalUsedPercent:0}%)");
        RamPressure = ClassifyPressure(telemetry.PhysicalUsedPercent);

        string commitUsed = PageFileService.FormatMemorySize(telemetry.CommitChargeBytes);
        string commitLimit = PageFileService.FormatMemorySize(telemetry.CommitLimitBytes);
        CommitUsagePercent = telemetry.CommitUsedPercent;
        CommitUsageText = string.Create(CultureInfo.InvariantCulture, $"{commitUsed} / {commitLimit} ({telemetry.CommitUsedPercent:0}%)");
        CommitPressure = ClassifyPressure(telemetry.CommitUsedPercent);

        MemoryListsText = $"Modified: {PageFileService.FormatMegabytes(telemetry.ModifiedRamMb)} · Standby: {PageFileService.FormatMegabytes(telemetry.StandbyRamMb)}";
        UpdateAppWorkingSet();

        if (includeSessionUsage)
        {
            SessionPageFileUsageText = telemetry.ActivePageFileAllocatedMb > 0
                ? $"Session PageFile: {telemetry.ActivePageFileUsageMb} MB used · {telemetry.ActivePageFilePeakMb} MB peak ({PageFileService.FormatMegabytes(telemetry.ActivePageFileAllocatedMb)} alloc)"
                : telemetry.IsPageFileActiveInSession
                    ? "Session PageFile: Active"
                    : "Session PageFile: None active (0 MB)";
        }
    }

    private void UpdateAppWorkingSet()
    {
        try
        {
            using Process current = Process.GetCurrentProcess();
            double wsMb = current.WorkingSet64 / (1024d * 1024d);
            AppWorkingSetText = string.Create(CultureInfo.InvariantCulture, $"CryoFile RAM: {wsMb:0.0} MB");
        }
        catch
        {
        }
    }

    private void ApplyTweaksState(MemoryTweaksState state)
    {
        _isSyncingTweaks = true;
        try
        {
            ClearPageFileAtShutdown = state.ClearPageFileAtShutdown;
            DisablePagingExecutive = state.DisablePagingExecutive;
            IsMemoryCompressionAvailable = state.MemoryCompressionEnabled.HasValue;
            MemoryCompressionEnabled = state.MemoryCompressionEnabled ?? false;
        }
        finally
        {
            _isSyncingTweaks = false;
        }
    }

    private void ApplyClearAtShutdown(bool enabled)
    {
        try
        {
            ErrorMessage = null;
            _memoryTweaksService.SetClearPageFileAtShutdown(enabled);
            IsRestartPending = true;
        }
        catch (Exception ex)
        {
            _isSyncingTweaks = true;
            ClearPageFileAtShutdown = !enabled;
            _isSyncingTweaks = false;
            ErrorMessage = FormatActionError("Failed to update ClearPageFileAtShutdown", ex);
        }
    }

    private void ApplyDisablePagingExecutive(bool enabled)
    {
        try
        {
            ErrorMessage = null;
            _memoryTweaksService.SetDisablePagingExecutive(enabled);
            IsRestartPending = true;
        }
        catch (Exception ex)
        {
            _isSyncingTweaks = true;
            DisablePagingExecutive = !enabled;
            _isSyncingTweaks = false;
            ErrorMessage = FormatActionError("Failed to update DisablePagingExecutive", ex);
        }
    }

    private void ApplyMemoryCompression(bool enabled)
    {
        try
        {
            ErrorMessage = null;
            _memoryTweaksService.SetMemoryCompression(enabled);
        }
        catch (Exception ex)
        {
            _isSyncingTweaks = true;
            MemoryCompressionEnabled = !enabled;
            _isSyncingTweaks = false;
            ErrorMessage = FormatActionError("Failed to toggle Windows Memory Compression", ex);
        }
    }

    private void DisablePageFile()
    {
        try
        {
            ErrorMessage = null;
            _pageFileService.DisablePageFile();
            RefreshStatus();
            IsRestartPending = true;
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatActionError("Could not disable Page File", ex);
        }
    }

    private void EnableAutoPageFile()
    {
        try
        {
            ErrorMessage = null;
            _pageFileService.EnableAutoPageFile();
            RefreshStatus();
            IsAllowGrowth = false;
            SelectedSizeGb = DefaultSizeGb;
            IsRestartPending = true;
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatActionError("Could not restore Windows automatic Page File", ex);
        }
    }

    private void ApplyCustomSize()
    {
        try
        {
            ErrorMessage = null;
            string driveRoot = SelectedDrive?.DriveRoot ?? _configuredDriveRoot;
            int initMb = SelectedSizeGb * 1024;
            int maxMb = (IsAllowGrowth ? SelectedMaxGb : SelectedSizeGb) * 1024;

            _pageFileService.SetCustomPageFile(driveRoot, initMb, maxMb);
            RefreshStatus();
            IsRestartPending = true;
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatActionError("Could not apply custom Page File size", ex);
        }
    }

    private void ApplyPreset(int sizeGb)
    {
        int target = Math.Clamp(sizeGb, MinSliderGb, MaxSliderGb);
        if (IsAllowGrowth)
        {
            SelectedSizeGb = Math.Min(target, SelectedMaxGb);
            SelectedMaxGb = Math.Max(target, SelectedSizeGb);
        }
        else
        {
            SelectedSizeGb = target;
        }
    }

    private void SnapToDefault()
    {
        IsAllowGrowth = false;
        SelectedSizeGb = DefaultSizeGb;
    }

    private void RestartNow()
    {
        try
        {
            if (!_confirmRestart())
            {
                return;
            }

            ErrorMessage = null;
            _powerService.RestartComputer();
        }
        catch (Exception ex)
        {
            ErrorMessage = FormatActionError("Failed to restart computer", ex);
        }
    }

    private void RestartLater() => IsRestartPending = false;
    private void DismissError() => ErrorMessage = null;

    private bool CanExecuteDisable() =>
        CurrentMode is PageFileMode.EnabledAuto or PageFileMode.EnabledCustom;

    private bool CanExecuteEnableAuto() =>
        CurrentMode is PageFileMode.Disabled or PageFileMode.EnabledCustom;

    private bool CanExecuteApplyCustom()
    {
        if (CurrentMode == PageFileMode.Unknown)
        {
            return false;
        }

        string targetDrive = SelectedDrive?.DriveRoot ?? _configuredDriveRoot;
        int initMb = SelectedSizeGb * 1024;
        int maxMb = (IsAllowGrowth ? SelectedMaxGb : SelectedSizeGb) * 1024;

        bool sameConfig = CurrentMode == PageFileMode.EnabledCustom &&
                          string.Equals(_configuredDriveRoot, targetDrive, StringComparison.OrdinalIgnoreCase) &&
                          _configuredInitialMb == initMb &&
                          _configuredMaximumMb == maxMb;

        return !sameConfig;
    }

    private static PressureSeverity ClassifyPressure(double percent) => percent switch
    {
        >= 92.0 => PressureSeverity.Critical,
        >= 80.0 => PressureSeverity.High,
        _ => PressureSeverity.Normal
    };

    private static int RoundToStep(double value, int step) =>
        (int)(Math.Round(value / step, MidpointRounding.AwayFromZero) * step);

    private static string BuildConfiguredSummary(PageFileStatus status)
    {
        if (status.Mode == PageFileMode.EnabledAuto)
        {
            return @"Next boot: Automatic (?\pagefile.sys)";
        }

        if (status.Mode == PageFileMode.Disabled)
        {
            return "Next boot: Disabled (no page file)";
        }

        if (status.Mode == PageFileMode.EnabledCustom)
        {
            string drive = status.TargetDriveRoot.TrimEnd('\\');
            if (status.CustomInitialMb is int initMb && status.CustomMaximumMb is int maxMb)
            {
                if (initMb == 0 && maxMb == 0)
                {
                    return $"Next boot: System managed on {drive}";
                }

                string initText = PageFileService.FormatMegabytes(initMb);
                string maxText = PageFileService.FormatMegabytes(maxMb);
                return initMb == maxMb
                    ? $"Next boot: Custom {initText} fixed on {drive}"
                    : $"Next boot: Custom {initText} to {maxText} on {drive}";
            }

            return $"Next boot: Custom ({string.Join(", ", status.ConfiguredEntries)})";
        }

        return "Next boot: Unknown";
    }

    private static string FormatActionError(string prefix, Exception ex)
    {
        if (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return $"{prefix}: Administrator privileges are required. ({ex.Message})";
        }

        return $"{prefix}: {ex.Message}";
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
