using System.Windows;
using System.Windows.Threading;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.App.Bootstrap;
using MarinRGB.App.ViewModels;
using MarinRGB.Core.SystemIntegration;

namespace MarinRGB.App;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private IDisposable? _shutdownListener;
    private MainViewModel? _mainVm;
    private CompositionResult? _composition;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (AppCliDispatcher.TryExecuteHeadlessCommand(e.Args, out var exitCode))
        {
            Shutdown(exitCode);
            return;
        }

        // Wallpaper Engine-style High Priority trampoline:
        // If High Priority task was granted once and user launched normally without elevation,
        // silently trigger the pre-approved elevated task (zero UAC prompt) and exit this wrapper.
        var skipTrampoline = AppCliDispatcher.HasFlag(e.Args, "--elevated-task") ||
                             AppCliDispatcher.HasFlag(e.Args, "--no-elevate");

        if (!skipTrampoline && !ProcessPrivilege.IsProcessElevated())
        {
            var startup = new StartupManager();
            if (startup.TryLaunchViaHighPriorityTask(Environment.ProcessPath))
            {
                Shutdown(0);
                return;
            }
        }

        _singleInstanceMutex = new Mutex(true, @"Local\MarinRGB.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show("MarinRGB is already running in the system tray.", "MarinRGB", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        SessionEnding += (_, _) =>
        {
            if (MainWindow is MainWindow mw)
            {
                mw.PrepareForForcedExit();
                try { mw.Close(); } catch { }
            }
            try { _composition?.CoolingEngine.RestoreAllToBiosAuto(); } catch { }
            try { Shutdown(0); } catch { }
        };

        var startMinimized = AppCliDispatcher.HasFlag(e.Args, "--minimized");
        var profileArg = AppCliDispatcher.GetOptionValue(e.Args, "--profile");

        base.OnStartup(e);

        _composition = ModuleBootstrapper.Build();
        _mainVm = new MainViewModel(_composition, profileArg, startMinimized);

        // Share the live AppSettings instance from MainViewModel so toggling MinimizeToTray takes effect immediately.
        var window = new MainWindow(_mainVm, _mainVm.Settings);
        MainWindow = window;

        _shutdownListener = AppLifecycleSignals.StartShutdownListener(() =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                window.PrepareForForcedExit();
                window.Close();
                Shutdown(0);
            });
        });

        if (!startMinimized)
        {
            window.Show();
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try { _composition?.CoolingEngine.RestoreAllToBiosAuto(); } catch { }
        MessageBox.Show($"Unexpected error (fans restored to BIOS Auto):\n\n{e.Exception.Message}", "MarinRGB", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        try { _composition?.CoolingEngine.RestoreAllToBiosAuto(); } catch { }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _composition?.EventBus.Publish(new MarinRGB.Abstractions.Events.DiagnosticLogEvent(
            MarinRGB.Abstractions.Models.DiagnosticSeverity.Error,
            "TaskScheduler",
            $"Unobserved task exception: {e.Exception.GetBaseException().Message}",
            DateTimeOffset.UtcNow));
        e.SetObserved();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        try { _shutdownListener?.Dispose(); } catch { }
        try { _mainVm?.Dispose(); } catch { }
        try { _singleInstanceMutex?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
