using System.ComponentModel;
using System.Windows;
using MarinRGB.Abstractions.Models;
using MarinRGB.App.ViewModels;
using MarinRGB.App.Views;

namespace MarinRGB.App;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly MainViewModel _vm;
    private readonly LightingView _lightingView;
    private readonly DevicesView _devicesView;
    private readonly CoolingView _coolingView;
    private readonly LibraryView _libraryView;
    private readonly DiagnosticsView _diagnosticsView;
    private bool _exiting;
    private bool _cleanedUp;

    public MainWindow(MainViewModel vm, AppSettings settings)
    {
        InitializeComponent();
        _vm = vm;
        _settings = settings;
        DataContext = vm;

        ContentHost.Children.Clear();

        _lightingView = new LightingView { DataContext = vm.Lighting };
        _devicesView = new DevicesView { DataContext = vm.Devices };
        _coolingView = new CoolingView { DataContext = vm.Cooling };
        _libraryView = new LibraryView { DataContext = vm.Library };
        _diagnosticsView = new DiagnosticsView { DataContext = vm.Diagnostics };

        ContentHost.Children.Add(_lightingView);
        ContentHost.Children.Add(_devicesView);
        ContentHost.Children.Add(_coolingView);
        ContentHost.Children.Add(_libraryView);
        ContentHost.Children.Add(_diagnosticsView);

        _vm.PropertyChanged += OnMainViewModelPropertyChanged;
        StateChanged += (_, _) => UpdateWindowChromePadding();
        SyncTab();
        UpdateWindowChromePadding();
    }

    private void UpdateWindowChromePadding()
    {
        if (WindowState == WindowState.Maximized)
        {
            // Derive exact Win32 maximized overscan padding from SystemParameters so 100%-200% DPI & multi-monitor edges never clip.
            var frame = SystemParameters.WindowResizeBorderThickness;
            var pad = Math.Max(6.0, frame.Left + 3.0);
            RootChromeBorder.Padding = new Thickness(pad);
            RootChromeBorder.BorderThickness = new Thickness(0);
        }
        else
        {
            RootChromeBorder.Padding = new Thickness(0);
            RootChromeBorder.BorderThickness = new Thickness(1);
        }
    }

    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ActiveTabIndex))
        {
            SyncTab();
        }
    }

    private void SyncTab()
    {
        var tab = _vm.ActiveTabIndex;
        _lightingView.Visibility = tab == 0 ? Visibility.Visible : Visibility.Collapsed;
        _devicesView.Visibility = tab == 1 ? Visibility.Visible : Visibility.Collapsed;
        _coolingView.Visibility = tab == 2 ? Visibility.Visible : Visibility.Collapsed;
        _libraryView.Visibility = tab == 3 ? Visibility.Visible : Visibility.Collapsed;
        _diagnosticsView.Visibility = tab == 4 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void EnsureTrayInitialized()
    {
        try { TrayIcon.ForceCreate(enablesEfficiencyMode: false); }
        catch { }
    }

    public void PrepareForForcedExit() => _exiting = true;

    public void ShutdownCleanup()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;
        _vm.PropertyChanged -= OnMainViewModelPropertyChanged;
        try { TrayIcon.Dispose(); } catch { }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting && _settings.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        ShutdownCleanup();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        ShutdownCleanup();
        base.OnClosed(e);
    }

    private void MinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    public void BringToForeground()
    {
        if (!IsVisible)
        {
            Show();
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        // Reliable foreground activation on Windows when restored from the system tray or second launch
        Topmost = true;
        Topmost = false;
        Activate();
        Focus();
    }

    private void TrayShowClick(object sender, RoutedEventArgs e) => BringToForeground();

    private void TrayExitClick(object sender, RoutedEventArgs e)
    {
        _exiting = true;
        Close();
        Application.Current.Shutdown();
    }
}
