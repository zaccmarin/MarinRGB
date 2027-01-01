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
        SyncTab();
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

    public void PrepareForForcedExit() => _exiting = true;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting && _settings.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        _vm.PropertyChanged -= OnMainViewModelPropertyChanged;
        TrayIcon.Dispose();
        base.OnClosing(e);
    }

    private void MinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private void TrayShowClick(object sender, RoutedEventArgs e)
    {
        if (!IsVisible)
        {
            Show();
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        // Reliable foreground activation on Windows when restored from the system tray
        Topmost = true;
        Topmost = false;
        Activate();
        Focus();
    }

    private void TrayExitClick(object sender, RoutedEventArgs e)
    {
        _exiting = true;
        Close();
        Application.Current.Shutdown();
    }
}
