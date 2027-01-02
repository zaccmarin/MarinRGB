using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using MarinRGB.App.Bootstrap;
using MarinRGB.Core.SystemIntegration;

namespace MarinRGB.App.ViewModels;

public sealed partial class ModuleRowViewModel : ObservableObject
{
    public string ModuleId { get; }
    public string Name { get; }
    public string Version { get; }
    public string Category { get; }
    public ModuleLifecycleMode LifecycleMode { get; }
    public ModuleLoadStatus Status { get; }
    public string Reason { get; }

    [ObservableProperty] private bool _runtimeEnabled;
    [ObservableProperty] private bool _restartPending;

    public string LifecycleLabel => LifecycleMode == ModuleLifecycleMode.RestartRequired
        ? "Requires Restart"
        : "Live Toggle";

    public string StateBadge => Status != ModuleLoadStatus.Loaded
        ? (Status == ModuleLoadStatus.SkippedDisabled ? "Disabled" : "Error")
        : (RestartPending ? "Restart Pending" : (RuntimeEnabled ? "Active" : "Muted"));

    public bool IsStateActive => Status == ModuleLoadStatus.Loaded && RuntimeEnabled && !RestartPending;
    public bool IsStateWarning => RestartPending;
    public bool IsStateError => Status is ModuleLoadStatus.Failed or ModuleLoadStatus.SkippedIncompatibleAbi;

    public event Action<ModuleRowViewModel, bool>? Toggled;

    public ModuleRowViewModel(ModuleLoadRecord record)
    {
        ModuleId = record.ModuleId;
        Name = record.Name;
        Version = record.Version;
        Category = record.Category.ToString();
        LifecycleMode = record.LifecycleMode;
        Status = record.Status;
        Reason = record.Reason;
        _runtimeEnabled = record.RuntimeEnabled;
        _restartPending = record.RestartRequiredPending;
    }

    partial void OnRuntimeEnabledChanged(bool value)
    {
        NotifyStateChanged();
        Toggled?.Invoke(this, value);
    }

    partial void OnRestartPendingChanged(bool value) => NotifyStateChanged();

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(StateBadge));
        OnPropertyChanged(nameof(IsStateActive));
        OnPropertyChanged(nameof(IsStateWarning));
        OnPropertyChanged(nameof(IsStateError));
    }
}

public sealed partial class ConflictRowViewModel : ObservableObject
{
    private readonly ConflictDetector _detector;
    private readonly Action<string> _notify;
    public string ServiceName { get; }
    public string DisplayName { get; }
    public string Impact { get; }
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isBusy;
    public string StatusLabel => IsRunning ? "Running" : "Stopped";
    public string ActionLabel => IsRunning ? "Stop" : "Start";

    public ConflictRowViewModel(ConflictingServiceInfo info, ConflictDetector detector, Action<string> notify)
    {
        ServiceName = info.ServiceName;
        DisplayName = info.DisplayName;
        Impact = info.Impact;
        _isRunning = info.IsRunning;
        _detector = detector;
        _notify = notify;
    }

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(ActionLabel));
    }

    [RelayCommand]
    private async Task ToggleServiceAsync()
    {
        if (IsBusy) return;
        var currentlyRunning = IsRunning;
        if (currentlyRunning)
        {
            var confirm = MessageBox.Show(
                $"Stop the '{DisplayName}' ({ServiceName}) Windows service?\n\n{Impact}",
                "Stop Conflicting Service",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;
        }

        IsBusy = true;
        try
        {
            var (ok, msg) = await Task.Run(() =>
            {
                var success = currentlyRunning
                    ? _detector.TryStopService(ServiceName, out var m)
                    : _detector.TryStartService(ServiceName, out m);
                return (success, m);
            });
            if (ok) IsRunning = !currentlyRunning;
            _notify(msg);
        }
        finally
        {
            IsBusy = false;
        }
    }
}

public sealed partial class DiagnosticsViewModel : ObservableObject
{
    private readonly CompositionResult _comp;
    private readonly AppSettings _settings;
    private readonly SemaphoreSlim _startupToggleGate = new(1, 1);
    private bool _syncingSystemChecks;

    public ObservableCollection<ModuleRowViewModel> Modules { get; } = new();
    public ObservableCollection<ConflictRowViewModel> Conflicts { get; } = new();
    public ObservableCollection<string> LogLines { get; } = new();

    [ObservableProperty] private string _pawnIoStateText = "Checking...";
    [ObservableProperty] private string _pawnIoSummary = string.Empty;
    [ObservableProperty] private bool _isPawnIoHealthy;
    [ObservableProperty] private bool _isPawnIoMissing;

    [ObservableProperty] private string _serviceStateText = "Checking...";
    [ObservableProperty] private string _serviceSummary = string.Empty;
    [ObservableProperty] private bool _isServiceInstalled;
    [ObservableProperty] private bool _isServiceRunning;
    [ObservableProperty] private string _serviceActionText = "Start Service";

    [ObservableProperty] private bool _isHighPriorityEnabled;
    [ObservableProperty] private string _highPriorityButtonText = "Enable High Priority";
    [ObservableProperty] private string _highPrioritySummary = string.Empty;

    [ObservableProperty] private int _runningConflictCount;
    [ObservableProperty] private bool _hasRunningConflicts;
    [ObservableProperty] private bool _hasInstalledConflicts;
    [ObservableProperty] private string _conflictsSummaryText = "Checking...";
    [ObservableProperty] private string _modulesHeaderText = "Modules";

    [ObservableProperty] private bool _startWithWindows;
    [ObservableProperty] private bool _minimizeToTray;
    [ObservableProperty] private bool _showHints;
    [ObservableProperty] private string _statusNotice = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isLogPaused;

    public string LogPauseButtonText => IsLogPaused ? "Resume" : "Pause";
    public bool CanToggleBackgroundService => IsServiceInstalled && !IsBusy;

    partial void OnIsLogPausedChanged(bool value) => OnPropertyChanged(nameof(LogPauseButtonText));
    partial void OnIsServiceInstalledChanged(bool value) => OnPropertyChanged(nameof(CanToggleBackgroundService));
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanToggleBackgroundService));

    public Action? RequestOpenSetupWizard { get; set; }

    public DiagnosticsViewModel(CompositionResult comp, AppSettings settings)
    {
        _comp = comp;
        _settings = settings;
        _minimizeToTray = settings.MinimizeToTray;
        _startWithWindows = settings.StartWithWindows;
        _showHints = settings.ShowHints;

        LoadModules();
        _ = RefreshSystemChecksAsync();
    }

    private void LoadModules()
    {
        Modules.Clear();
        foreach (var rec in _comp.LoadRecords)
        {
            var row = new ModuleRowViewModel(rec)
            {
                RestartPending = _comp.FeatureFlags.IsRestartPending(rec.ModuleId)
            };
            row.Toggled += (item, enabled) =>
            {
                var restartNeeded = _comp.FeatureFlags.SetModuleEnabled(item.ModuleId, enabled, item.LifecycleMode);
                _comp.ProfileStore.TrySyncFeatureFlagsToSharedServiceStore();
                item.RestartPending = restartNeeded;
                _comp.LightingPipeline.SetModuleMuted(item.ModuleId, !enabled);
                if (item.ModuleId.Equals("libre-hardware-monitor", StringComparison.OrdinalIgnoreCase))
                {
                    _comp.CoolingEngine.SetMuted(!enabled);
                }
                UpdateModulesHeader();
                StatusNotice = restartNeeded
                    ? $"{item.Name} muted. Restart MarinRGB to fully unload native driver."
                    : $"{item.Name} {(enabled ? "enabled" : "muted")}.";
            };
            Modules.Add(row);
        }
        UpdateModulesHeader();
    }

    private void UpdateModulesHeader()
    {
        var active = Modules.Count(m => m.IsStateActive);
        var pending = Modules.Count(m => m.RestartPending);
        ModulesHeaderText = pending > 0
            ? $"Hardware & Effect Modules  ({active}/{Modules.Count} active · {pending} restart pending)"
            : $"Hardware & Effect Modules  ({active}/{Modules.Count} active)";
    }

    [RelayCommand]
    public async Task RefreshSystemChecksAsync()
    {
        try
        {
            var result = await Task.Run(() =>
            {
                var pawn = _comp.PawnIoChecker.Check();
                var svcStatus = _comp.ServiceControl.GetStatus();
                var conflicts = _comp.ConflictDetector.Scan().Where(s => s.IsInstalled).ToList();
                var autoStart = _comp.StartupManager.IsEnabled();
                var highPriority = _comp.StartupManager.IsHighPriorityEnabled();
                return (pawn, svcStatus, conflicts, autoStart, highPriority);
            });

            _syncingSystemChecks = true;
            try
            {
                PawnIoStateText = result.pawn.State switch
                {
                    PawnIoState.Running => "Healthy",
                    PawnIoState.InstalledStopped => "Stopped",
                    PawnIoState.Missing => "Missing",
                    _ => result.pawn.State.ToString()
                };
                PawnIoSummary = result.pawn.Summary;
                IsPawnIoHealthy = result.pawn.State == PawnIoState.Running;
                IsPawnIoMissing = result.pawn.State == PawnIoState.Missing;

                ServiceStateText = result.svcStatus.State switch
                {
                    BackgroundServiceState.Running => "Running",
                    BackgroundServiceState.Stopped => "Stopped",
                    BackgroundServiceState.NotInstalled => "Not Installed",
                    _ => result.svcStatus.State.ToString()
                };
                ServiceSummary = result.svcStatus.Summary;
                IsServiceInstalled = result.svcStatus.State != BackgroundServiceState.NotInstalled;
                IsServiceRunning = result.svcStatus.State == BackgroundServiceState.Running;
                ServiceActionText = IsServiceRunning ? "Stop Service" : "Start Service";

                Conflicts.Clear();
                foreach (var svc in result.conflicts)
                {
                    var row = new ConflictRowViewModel(svc, _comp.ConflictDetector, msg =>
                    {
                        StatusNotice = msg;
                        UpdateConflictSummary();
                    });
                    Conflicts.Add(row);
                }
                HasInstalledConflicts = Conflicts.Count > 0;
                UpdateConflictSummary();

                StartWithWindows = result.autoStart;
                IsHighPriorityEnabled = result.highPriority;
                HighPriorityButtonText = IsHighPriorityEnabled ? "Remove High Priority" : "Enable High Priority";
                HighPrioritySummary = IsHighPriorityEnabled
                    ? "High Priority active: launches elevated without UAC prompts."
                    : "Enable High Priority once for elevated fan control at launch.";
            }
            finally
            {
                _syncingSystemChecks = false;
            }
        }
        catch (Exception ex)
        {
            PawnIoStateText = "Unavailable";
            ServiceStateText = "Unavailable";
            ConflictsSummaryText = "System check failed.";
            StatusNotice = $"System health check failed: {ex.Message}";
        }
    }

    private void UpdateConflictSummary()
    {
        var running = Conflicts.Count(c => c.IsRunning);
        RunningConflictCount = running;
        HasRunningConflicts = running > 0;
        ConflictsSummaryText = running == 0
            ? "No conflicting RGB or fan services running."
            : $"{running} vendor service(s) running that may override MarinRGB.";
    }

    [RelayCommand]
    private async Task StopAllConflictsAsync()
    {
        if (IsBusy) return;
        var targets = Conflicts.Where(x => x.IsRunning).ToList();
        if (targets.Count == 0) return;

        var names = string.Join(", ", targets.Select(t => t.DisplayName));
        var confirm = MessageBox.Show(
            $"Stop {targets.Count} conflicting vendor service(s)?\n\n{names}",
            "Stop Conflicting Services",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            var outcomes = await Task.Run(() =>
            {
                var list = new List<(ConflictRowViewModel Row, bool Stopped)>(targets.Count);
                foreach (var c in targets)
                {
                    var ok = _comp.ConflictDetector.TryStopService(c.ServiceName, out _);
                    list.Add((c, ok));
                }
                return list;
            });

            var stopped = 0;
            var failed = 0;
            foreach (var (row, ok) in outcomes)
            {
                if (ok)
                {
                    row.IsRunning = false;
                    stopped++;
                }
                else
                {
                    failed++;
                }
            }

            UpdateConflictSummary();
            StatusNotice = failed == 0
                ? $"Stopped {stopped} conflicting service(s)."
                : $"Stopped {stopped} service(s); {failed} require elevated permission.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ToggleHighPriorityAsync()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || IsBusy) return;

        var enable = !IsHighPriorityEnabled;
        if (!enable)
        {
            var confirm = MessageBox.Show(
                "Remove the High Priority scheduled task?\n\nMarinRGB will no longer launch elevated automatically, which may prevent PWM fan control until re-enabled.",
                "Remove High Priority",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;
        }

        IsBusy = true;
        try
        {
            var msg = await Task.Run(() =>
            {
                _comp.StartupManager.SetHighPriority(enable, exe, alsoEnableAutoStart: enable, out var m);
                return m;
            });
            StatusNotice = msg;
            await RefreshSystemChecksAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void InstallPawnIo()
    {
        _comp.PawnIoChecker.TryLaunchWingetInstall(out var msg);
        StatusNotice = msg;
    }

    [RelayCommand]
    private async Task ToggleBackgroundServiceAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var stop = IsServiceRunning;
            var msg = await Task.Run(() =>
            {
                string m;
                if (stop) _comp.ServiceControl.TryStopService(out m);
                else _comp.ServiceControl.TryStartService(out m);
                return m;
            });
            StatusNotice = msg;
            await RefreshSystemChecksAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenSetupWizard() => RequestOpenSetupWizard?.Invoke();

    [RelayCommand]
    private void ClearLogs() => LogLines.Clear();

    [RelayCommand]
    private void ToggleLogPause() => IsLogPaused = !IsLogPaused;

    [RelayCommand]
    private void CopyAllLogs()
    {
        if (LogLines.Count == 0)
        {
            StatusNotice = "No log entries to copy.";
            return;
        }

        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, LogLines));
            StatusNotice = $"Copied {LogLines.Count} log line(s) to clipboard.";
        }
        catch (Exception ex)
        {
            StatusNotice = $"Could not copy logs: {ex.Message}";
        }
    }

    public void AppendLog(string line)
    {
        if (IsLogPaused) return;
        LogLines.Insert(0, line);
        if (LogLines.Count > 250) LogLines.RemoveAt(LogLines.Count - 1);
    }

    partial void OnStartWithWindowsChanged(bool value)
    {
        if (_syncingSystemChecks) return;
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;

        _ = ApplyStartWithWindowsAsync(value, exe);
    }

    private async Task ApplyStartWithWindowsAsync(bool enabled, string exe)
    {
        await _startupToggleGate.WaitAsync();
        try
        {
            var (ok, msg) = await Task.Run(() =>
            {
                var success = _comp.StartupManager.SetEnabled(enabled, exe, out var m);
                return (success, m);
            });

            if (ok)
            {
                _settings.StartWithWindows = enabled;
                _comp.ProfileStore.SaveSettings(_settings);
            }
            else
            {
                _syncingSystemChecks = true;
                StartWithWindows = !enabled;
                _syncingSystemChecks = false;
            }
            StatusNotice = msg;
        }
        catch (Exception ex)
        {
            _syncingSystemChecks = true;
            StartWithWindows = !enabled;
            _syncingSystemChecks = false;
            StatusNotice = $"Could not update startup setting: {ex.Message}";
        }
        finally
        {
            _startupToggleGate.Release();
        }
    }

    partial void OnMinimizeToTrayChanged(bool value)
    {
        _settings.MinimizeToTray = value;
        _comp.ProfileStore.SaveSettings(_settings);
    }

    partial void OnShowHintsChanged(bool value)
    {
        _settings.ShowHints = value;
        _comp.ProfileStore.SaveSettings(_settings);
        if (System.Windows.Application.Current is not null)
        {
            System.Windows.Application.Current.Resources["HelpHintVisibility"] = value
                ? System.Windows.Visibility.Visible
                : System.Windows.Visibility.Collapsed;
        }
    }
}
