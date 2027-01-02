using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.App.Bootstrap;
using MarinRGB.App.ViewModels;
using MarinRGB.Core.SystemIntegration;

namespace MarinRGB.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\MarinRGB.SingleInstance";
    private Mutex? _singleInstanceMutex;
    private bool _ownsSingleInstanceMutex;
    private IDisposable? _shutdownListener;
    private IDisposable? _activateListener;
    private MainViewModel? _mainVm;
    private CompositionResult? _composition;
    private int _handlingFatalCrash;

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

        if (!TryAcquireSingleInstanceMutex())
        {
            // Bring the already-running instance to the foreground cleanly instead of showing a blocking alert.
            if (!AppLifecycleSignals.SignalActivateExistingInstance())
            {
                MessageBox.Show("MarinRGB is already running in the system tray.", "MarinRGB", MessageBoxButton.OK, MessageBoxImage.Information);
            }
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

        _activateListener = AppLifecycleSignals.StartActivateListener(() =>
        {
            Dispatcher.BeginInvoke(() => window.BringToForeground());
        });

        if (startMinimized)
        {
            window.EnsureTrayInitialized();
        }
        else
        {
            window.Show();
        }
    }

    private bool TryAcquireSingleInstanceMutex()
    {
        try
        {
            // Grant the current user (elevated and standard tokens), Administrators, and SYSTEM full control
            // so launching a second unelevated instance while elevated never throws UnauthorizedAccessException.
            var security = new MutexSecurity();
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User is not null)
            {
                security.AddAccessRule(new MutexAccessRule(identity.User, MutexRights.FullControl, AccessControlType.Allow));
            }
            security.AddAccessRule(new MutexAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                MutexRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new MutexAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                MutexRights.FullControl, AccessControlType.Allow));

            _singleInstanceMutex = MutexAcl.Create(
                initiallyOwned: true,
                name: SingleInstanceMutexName,
                createdNew: out var createdNew,
                mutexSecurity: security);

            if (createdNew)
            {
                _ownsSingleInstanceMutex = true;
                return true;
            }

            // Handle the handoff window when an exiting instance is handing off to an elevated relaunch.
            try
            {
                if (_singleInstanceMutex.WaitOne(TimeSpan.FromSeconds(3)))
                {
                    _ownsSingleInstanceMutex = true;
                    return true;
                }
            }
            catch (AbandonedMutexException)
            {
                _ownsSingleInstanceMutex = true;
                return true;
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Releases the single-instance mutex BEFORE launching an elevated replacement instance,
    /// then cleanly exits without leaving a ghost tray icon behind.
    /// </summary>
    public void ReleaseSingleInstanceForHandoff()
    {
        if (_singleInstanceMutex is not null)
        {
            if (_ownsSingleInstanceMutex)
            {
                try { _singleInstanceMutex.ReleaseMutex(); } catch { }
                _ownsSingleInstanceMutex = false;
            }
            try { _singleInstanceMutex.Dispose(); } catch { }
            _singleInstanceMutex = null;
        }

        if (MainWindow is MainWindow mw)
        {
            mw.PrepareForForcedExit();
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try { _composition?.CoolingEngine.RestoreAllToBiosAuto(); } catch { }
        e.Handled = true;

        // Guard against re-entrant timer/render crash loops; fail cleanly instead of spamming modal dialogs.
        if (Interlocked.Exchange(ref _handlingFatalCrash, 1) != 0)
        {
            return;
        }

        MessageBox.Show(
            $"MarinRGB encountered a fatal error and will now close (fans have been restored to BIOS Auto):\n\n{e.Exception.Message}",
            "MarinRGB",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        if (MainWindow is MainWindow mw)
        {
            mw.PrepareForForcedExit();
            mw.ShutdownCleanup();
        }
        Shutdown(1);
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
        if (MainWindow is MainWindow mw)
        {
            try { mw.ShutdownCleanup(); } catch { }
        }
        try { _activateListener?.Dispose(); } catch { }
        try { _shutdownListener?.Dispose(); } catch { }
        try { _mainVm?.Dispose(); } catch { }
        if (_singleInstanceMutex is not null)
        {
            if (_ownsSingleInstanceMutex)
            {
                try { _singleInstanceMutex.ReleaseMutex(); } catch { }
                _ownsSingleInstanceMutex = false;
            }
            try { _singleInstanceMutex.Dispose(); } catch { }
            _singleInstanceMutex = null;
        }
        base.OnExit(e);
    }
}
