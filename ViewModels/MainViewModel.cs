using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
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
/// Coordinates CryoFile state: live memory telemetry, disk health, drive picker, slider sizing, and memory tweaks.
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
    private readonly DispatcherTimer _monitorTimer;

    private PageFileMode _currentMode = PageFileMode.Unknown;
    private string _statusText = "Checking...";
    private string _configuredSummaryText = "Reading system configuration...";
    private string _sessionSummaryText = "Reading session state...";

    private double _ramUsagePercent;
    private string _ramUsageText = "-";
    private PressureSeverity _ramPressure = PressureSeverity.Normal;

    private double _commitUsagePercent;
    private string _commitUsageText = "-";
    private PressureSeverity _commitPressure = PressureSeverity.Normal;
    private string _sessionPageFileUsageText = "-";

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

    private int _timerTickCount;
    private bool _isSlowRefreshRunning;
    private bool _isRestartPending;
    private string? _errorMessage;
    private bool _isDarkTheme;

    public MainViewModel(
        PageFileService pageFileService,
        DiskHealthService diskHealthService,
        MemoryTweaksService memoryTweaksService,
        PowerService powerService,
        Func<bool> confirmRestart,
        bool enableTimer = true)
    {
        _pageFileService = pageFileService;
        _diskHealthService = diskHealthService;
        _memoryTweaksService = memoryTweaksService;
        _powerService = powerService;
        _confirmRestart = confirmRestart;

        DisablePageFileCommand = new RelayCommand(DisablePageFile, CanExecuteDisable);
        EnableAutoPageFileCommand = new RelayCommand(EnableAutoPageFile, CanExecuteEnableAuto);
        ApplyCustomSizeCommand = new RelayCommand(ApplyCustomSize, CanExecuteApplyCustom);
        ApplyPresetCommand = new RelayCommand<int>(ApplyPreset);
        SnapToDefaultCommand = new RelayCommand(SnapToDefault, () => !IsAtDefaultSize);
        RefreshDisksCommand = new RelayCommand(() => _ = RefreshSlowTelemetryAsync());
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
    public RelayCommand RestartNowCommand { get; }
    public RelayCommand RestartLaterCommand { get; }
    public RelayCommand DismissErrorCommand { get; }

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
            ? string.Create(CultureInfo.InvariantCulture, $"{SelectedSizeGb} – {SelectedMaxGb} GB")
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

    public string SessionSummaryText
    {
        get => _sessionSummaryText;
        private set => SetProperty(ref _sessionSummaryText, value);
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

    /// <summary>
    /// Loads full configuration, eligible drives, disk health, and memory tweaks.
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
        }
        catch (Exception ex)
        {
            CurrentMode = PageFileMode.Unknown;
            StatusText = "Unavailable";
            ConfiguredSummaryText = "Could not read Page File configuration.";
            SessionSummaryText = "Memory details unavailable.";
            ErrorMessage = FormatActionError("Failed to read system status", ex);
        }
    }

    /// <summary>
    /// Refreshes lightweight live RAM and Commit Charge telemetry.
    /// </summary>
    public void RefreshLiveMemory(bool includeWmiUsage = false)
    {
        try
        {
            MemoryTelemetry telemetry = _pageFileService.GetMemoryTelemetry(includeWmiUsage);
            UpdateMemoryBindings(telemetry, includeWmiUsage);
        }
        catch
        {
            // Avoid interrupting UI during transient timer polls.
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
            // Keep prior telemetry if background poll fails transiently.
        }
        finally
        {
            _isSlowRefreshRunning = false;
        }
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
    }

    private void OnMonitorTimerTick(object? sender, EventArgs e)
    {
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

        if (includeSessionUsage)
        {
            SessionPageFileUsageText = telemetry.ActivePageFileAllocatedMb > 0
                ? $"Session PageFile: {telemetry.ActivePageFileUsageMb} MB used · {telemetry.ActivePageFilePeakMb} MB peak ({PageFileService.FormatMegabytes(telemetry.ActivePageFileAllocatedMb)} alloc)"
                : telemetry.IsPageFileActiveInSession
                    ? "Session PageFile: Active"
                    : "Session PageFile: None active (0 MB)";

            SessionSummaryText = telemetry.IsPageFileActiveInSession
                ? $"Current session: Active (+{PageFileService.FormatMemorySize(telemetry.ActiveSessionPageFileBytes)} backing commit)"
                : "Current session: No active page file.";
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

    private void RestartLater()
    {
        IsRestartPending = false;
    }

    private void DismissError()
    {
        ErrorMessage = null;
    }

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

    private static int RoundToStep(double value, int step)
    {
        return (int)(Math.Round(value / step, MidpointRounding.AwayFromZero) * step);
    }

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
