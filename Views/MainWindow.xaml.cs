using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CryoFile.Services;
using CryoFile.ViewModels;

namespace CryoFile.Views;

public partial class MainWindow : Window
{
    private const double SliderThumbWidth = 16.0;

    private const string MoonIconData =
        "M12,3A9,9 0 1,0 21,12C21,11.5 20.96,11.02 20.88,10.55A7,7 0 0,1 13.45,3.12C12.98,3.04 12.5,3 12,3Z";

    private const string SunIconData =
        "M12,7A5,5 0 1,0 17,12A5,5 0 0,0 12,7M12,1L13.5,4.5H10.5L12,1M12,23L10.5,19.5H13.5L12,23M1,12L4.5,10.5V13.5L1,12M23,12L19.5,13.5V10.5L23,12M4.22,4.22L7.76,5.64L5.64,7.76L4.22,4.22M19.78,19.78L16.24,18.36L18.36,16.24L19.78,19.78M19.78,4.22L18.36,7.76L16.24,5.64L19.78,4.22M4.22,19.78L5.64,16.24L7.76,18.36L4.22,19.78Z";

    private readonly ThemeService _themeService;
    private readonly MainViewModel _viewModel;

    public MainWindow(
        PageFileService pageFileService,
        DiskHealthService diskHealthService,
        MemoryTweaksService memoryTweaksService,
        PowerService powerService,
        ThemeService themeService)
    {
        InitializeComponent();

        _themeService = themeService;
        _viewModel = new MainViewModel(
            pageFileService,
            diskHealthService,
            memoryTweaksService,
            powerService,
            ConfirmRestart,
            ConfirmAction)
        {
            IsDarkTheme = themeService.CurrentTheme == AppTheme.Dark
        };

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        DataContext = _viewModel;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Deactivated += OnDeactivated;
        StateChanged += OnStateChanged;
        Closed += OnClosed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        ThemeService.ApplyWindowTitleBarTheme(this, _themeService.CurrentTheme == AppTheme.Dark);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateThemeIcon();
        _viewModel.RefreshStatus();
        RenderScaleTicks();

        MemoryTrimService.Instance.ScheduleTrim(MemoryTrimService.LoadedDelay);

        if (SettingsService.Instance.Current.AutomaticUpdateChecks)
        {
            _ = _viewModel.CheckForUpdatesAsync(userInitiated: false);
        }
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        MemoryTrimService.Instance.ScheduleTrim(skipIfRecentlyTrimmed: true);
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        bool minimized = WindowState == WindowState.Minimized;
        _viewModel.SetWindowMinimized(minimized);
        if (minimized)
        {
            MemoryTrimService.Instance.ScheduleTrim(TimeSpan.FromMilliseconds(350));
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _viewModel.Dispose();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.ScaleTicks) or nameof(MainViewModel.DefaultSizeGb))
        {
            RenderScaleTicks();
        }
    }

    private void OnScaleCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        RenderScaleTicks();
    }

    private void OnThemeToggleClick(object sender, RoutedEventArgs e)
    {
        AppTheme next = _themeService.ToggleTheme(this);
        _viewModel.IsDarkTheme = next == AppTheme.Dark;
        SettingsService.Instance.Current.Theme = next.ToString();
        SettingsService.Instance.Save();
        UpdateThemeIcon();
    }

    private void UpdateThemeIcon()
    {
        string pathData = _viewModel.IsDarkTheme ? SunIconData : MoonIconData;
        ThemeIconPath.Data = Geometry.Parse(pathData);
    }

    /// <summary>
    /// Positions numbered scale ticks and the clickable "Default" marker directly under the slider track.
    /// </summary>
    private void RenderScaleTicks()
    {
        ScaleCanvas.Children.Clear();

        double width = ScaleCanvas.ActualWidth;
        if (width <= SliderThumbWidth || _viewModel.ScaleTicks.Count == 0)
        {
            return;
        }

        double usableWidth = width - SliderThumbWidth;
        double thumbRadius = SliderThumbWidth / 2.0;

        foreach (ScaleTick tick in _viewModel.ScaleTicks)
        {
            double x = thumbRadius + (tick.NormalizedPosition * usableWidth);

            var tickMark = new Rectangle
            {
                Width = tick.IsDefault ? 2 : 1,
                Height = tick.IsDefault ? 6 : 4
            };
            tickMark.SetResourceReference(
                Shape.FillProperty,
                tick.IsDefault ? "StatusActiveDotBrush" : "SliderTickBrush");
            Canvas.SetLeft(tickMark, x - (tickMark.Width / 2.0));
            Canvas.SetTop(tickMark, 0);
            ScaleCanvas.Children.Add(tickMark);

            var numberText = new TextBlock
            {
                Text = tick.Label,
                FontSize = 11,
                FontWeight = tick.IsDefault ? FontWeights.Bold : FontWeights.Normal
            };
            numberText.SetResourceReference(
                TextBlock.ForegroundProperty,
                tick.IsDefault ? "StatusActiveFgBrush" : "TextSecondaryBrush");
            numberText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double numberLeft = Math.Clamp(
                x - (numberText.DesiredSize.Width / 2.0),
                0,
                Math.Max(0, width - numberText.DesiredSize.Width));
            Canvas.SetLeft(numberText, numberLeft);
            Canvas.SetTop(numberText, 6);
            ScaleCanvas.Children.Add(numberText);

            if (tick.IsDefault)
            {
                var defaultButton = new Button
                {
                    Content = "Default",
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Padding = new Thickness(3, 0, 3, 0),
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Command = _viewModel.SnapToDefaultCommand,
                    ToolTip = $"Snap slider to Windows default ({tick.Label} GB)",
                    Template = CreateTextLinkButtonTemplate()
                };
                defaultButton.SetResourceReference(Control.ForegroundProperty, "StatusActiveFgBrush");
                defaultButton.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double defaultLeft = Math.Clamp(
                    x - (defaultButton.DesiredSize.Width / 2.0),
                    0,
                    Math.Max(0, width - defaultButton.DesiredSize.Width));
                Canvas.SetLeft(defaultButton, defaultLeft);
                Canvas.SetTop(defaultButton, 20);
                ScaleCanvas.Children.Add(defaultButton);
            }
        }
    }

    private static ControlTemplate CreateTextLinkButtonTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        template.VisualTree = presenter;
        return template;
    }

    private bool ConfirmRestart()
    {
        MessageBoxResult result = MessageBox.Show(
            this,
            "Windows will restart immediately to apply virtual memory changes.\n\nSave any open work before continuing. Restart now?",
            "Confirm Restart",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        return result == MessageBoxResult.Yes;
    }

    private bool ConfirmAction(string message)
    {
        MessageBoxResult result = MessageBox.Show(
            this,
            message,
            "CryoFile",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);

        return result == MessageBoxResult.Yes;
    }
}
