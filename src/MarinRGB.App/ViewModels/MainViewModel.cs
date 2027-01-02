using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MarinRGB.Abstractions.Events;
using MarinRGB.Abstractions.Models;
using MarinRGB.App.Bootstrap;

namespace MarinRGB.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly CompositionResult _comp;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _previewTimer;
    private readonly DispatcherTimer _saveDebounceTimer;
    private readonly ConcurrentDictionary<string, RenderFrame> _pendingPreviews = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IDisposable> _subscriptions = new();
    private AppProfile _activeProfile;
    private bool _syncingProfileList;
    private bool _savePending;
    private bool _disposed;

    public AppSettings Settings => _settings;
    public LightingViewModel Lighting { get; }
    public DevicesViewModel Devices { get; }
    public CoolingViewModel Cooling { get; }
    public LibraryViewModel Library { get; }
    public DiagnosticsViewModel Diagnostics { get; }
    public FirstRunViewModel FirstRun { get; }

    public ObservableCollection<string> ProfileNames { get; } = new();
    public ObservableCollection<ConflictRowViewModel> RunningConflicts { get; } = new();

    [ObservableProperty] private int _activeTabIndex;
    [ObservableProperty] private string _activeProfileName = "Default";
    [ObservableProperty] private string _statusBarText = "Initializing...";

    // Structured interactive footer properties
    [ObservableProperty] private string _footerDevicesText = "0/0 Online";
    [ObservableProperty] private bool _footerDevicesHasFault;
    [ObservableProperty] private string _footerPipelineText = "Static · 0% CPU";
    [ObservableProperty] private bool _footerPipelineActive;
    [ObservableProperty] private string _footerPipelineTooltip = "Lighting pipeline parks at 0% CPU when all zones are static or off.";
    [ObservableProperty] private string _footerCoolingText = "Cooling Standby";
    [ObservableProperty] private bool _footerCoolingActive;
    [ObservableProperty] private int _footerConflictsCount;
    [ObservableProperty] private string _footerConflictsText = "No Conflicts";
    [ObservableProperty] private bool _hasRunningConflicts;
    [ObservableProperty] private bool _isConflictsPopupOpen;

    public MainViewModel(CompositionResult comp, string? initialProfileName = null, bool startMinimized = false)
    {
        _comp = comp;
        _settings = comp.ProfileStore.LoadSettings();

        if (Application.Current is not null)
        {
            Application.Current.Resources["HelpHintVisibility"] = _settings.ShowHints ? Visibility.Visible : Visibility.Collapsed;
        }

        // Pause MarinRGBService (if installed & running) so the interactive GUI owns HID/SuperIO cleanly.
        comp.ServiceControl.TrySendCommand("PAUSE", out _);

        var targetProfile = !string.IsNullOrWhiteSpace(initialProfileName)
            ? initialProfileName
            : _settings.ActiveProfileName;
        _activeProfile = comp.ProfileStore.LoadProfile(targetProfile);
        if (string.IsNullOrWhiteSpace(_activeProfile.Name))
        {
            _activeProfile.Name = "Default";
        }
        _activeProfileName = _activeProfile.Name;

        RefreshProfileNames();

        Lighting = new LightingViewModel(comp, _activeProfile, _settings, ScheduleProfileSave);
        Devices = new DevicesViewModel(comp, Lighting, ScheduleProfileSave);
        Cooling = new CoolingViewModel(comp, _activeProfile, _settings, ScheduleProfileSave);
        Library = new LibraryViewModel(comp, () => _activeProfile, ApplyProfile, RefreshProfileNames, FlushProfileSaveNow);
        Diagnostics = new DiagnosticsViewModel(comp, _settings);
        FirstRun = new FirstRunViewModel(Lighting, Cooling, Diagnostics, () => _activeProfile.Clone(), ApplyProfile, CompleteFirstRunSetup);

        Diagnostics.RequestOpenSetupWizard = () => FirstRun.Open();
        Lighting.DevicesRebuilt += () =>
        {
            if (FirstRun.IsVisible) FirstRun.RefreshSummary();
        };
        Lighting.RequestOpenLibrary = () => ActiveTabIndex = 3;
        Lighting.RequestOpenDeviceInspector = device =>
        {
            Devices.OpenDeviceDetailCommand.Execute(device);
            ActiveTabIndex = 1;
        };

        SubscribeEvents();

        comp.LightingPipeline.SetTargetFrameRate(_settings.TargetFrameRateHz);
        comp.CoolingEngine.SetPollInterval(_settings.TelemetryPollIntervalMs);
        comp.CoolingEngine.Initialize();
        comp.CoolingEngine.ApplyConfigs(_activeProfile.FanCurves);

        comp.LightingPipeline.FrameEvaluated += OnFrameEvaluated;

        comp.LightingPipeline.Start();
        comp.CoolingEngine.Start();

        // Coalesced ~15 Hz preview flush (completely skipped while minimized to system tray).
        _previewTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(66) };
        _previewTimer.Tick += (_, _) => FlushPendingPreviews();
        _previewTimer.Start();

        // Debounced disk save so dragging sliders/color pickers/curves never thrashes disk on every pixel.
        _saveDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _saveDebounceTimer.Tick += (_, _) => FlushPendingSave();

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _uiTimer.Tick += (_, _) => UpdateStatusBarAndHealth();
        _uiTimer.Start();

        _ = Lighting.RescanAsync();
        UpdateStatusBarAndHealth();

        if (!startMinimized && !_settings.HasCompletedFirstRunSetup)
        {
            FirstRun.Open();
        }
    }

    private void OnFrameEvaluated(string deviceId, RenderFrame frame)
    {
        _pendingPreviews[deviceId] = frame;
    }

    private void FlushPendingPreviews()
    {
        if (_disposed || _pendingPreviews.IsEmpty) return;

        // Avoid WPF brush/binding churn when minimized to system tray.
        var mainWindow = Application.Current?.MainWindow;
        if (mainWindow is not null && !mainWindow.IsVisible)
        {
            _pendingPreviews.Clear();
            return;
        }

        foreach (var key in _pendingPreviews.Keys)
        {
            if (_pendingPreviews.TryRemove(key, out var frame))
            {
                Lighting.UpdatePreview(key, frame);
            }
        }
    }

    private void CompleteFirstRunSetup()
    {
        _settings.HasCompletedFirstRunSetup = true;
        _comp.ProfileStore.SaveSettings(_settings);
        FlushProfileSaveNow();
    }

    private void SubscribeEvents()
    {
        _subscriptions.Add(_comp.EventBus.Subscribe<TelemetryUpdatedEvent>(evt =>
        {
            if (_disposed) return;
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (_disposed) return;
                Cooling.UpdateTelemetry(evt.Snapshot);
            });
        }));

        _subscriptions.Add(_comp.EventBus.Subscribe<DiagnosticLogEvent>(evt =>
        {
            if (_disposed) return;
            var line = $"[{evt.TimestampUtc.ToLocalTime():HH:mm:ss}] [{evt.Severity}] {evt.Source}: {evt.Message}";
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (_disposed) return;
                Diagnostics.AppendLog(line);
            });
        }));

        _subscriptions.Add(_comp.EventBus.Subscribe<DeviceFaultedEvent>(evt =>
        {
            if (_disposed) return;
            var line = $"[{evt.TimestampUtc.ToLocalTime():HH:mm:ss}] [FAULT] {evt.DeviceId} ({evt.FailureKind}): {evt.Reason}, retry in {evt.Cooldown.TotalSeconds:0}s";
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (_disposed) return;
                Diagnostics.AppendLog(line);
            });
        }));

        _subscriptions.Add(_comp.EventBus.Subscribe<SafetyTripEvent>(evt =>
        {
            if (_disposed) return;
            var line = $"[{evt.TimestampUtc.ToLocalTime():HH:mm:ss}] [SAFETY] {evt.SourceId}: {evt.Reason} -> {evt.ActionTaken}";
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (_disposed) return;
                Diagnostics.AppendLog(line);
            });
        }));
    }

    partial void OnActiveProfileNameChanged(string value)
    {
        if (_syncingProfileList || string.IsNullOrWhiteSpace(value) || value.Equals(_activeProfile.Name, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        ApplyProfile(_comp.ProfileStore.LoadProfile(value));
    }

    public void ApplyProfile(AppProfile profile)
    {
        FlushPendingSave();
        _activeProfile = profile;
        _settings.ActiveProfileName = profile.Name;
        _comp.ProfileStore.SaveSettings(_settings);
        _comp.ProfileStore.TrySyncToSharedServiceStore(_activeProfile, _settings);

        RefreshProfileNames();

        Lighting.AttachProfile(profile);
        Cooling.AttachProfile(profile);
        Library.Reload();
        _comp.EventBus.Publish(new ProfileChangedEvent(profile.Name, DateTimeOffset.UtcNow));
    }

    private void ScheduleProfileSave()
    {
        _savePending = true;
        _saveDebounceTimer.Stop();
        _saveDebounceTimer.Start();
    }

    private void FlushPendingSave()
    {
        _saveDebounceTimer.Stop();
        if (!_savePending) return;
        _savePending = false;
        FlushProfileSaveNow();
    }

    private void FlushProfileSaveNow()
    {
        _comp.ProfileStore.SaveProfile(_activeProfile);
        _comp.ProfileStore.TrySyncToSharedServiceStore(_activeProfile, _settings);
    }

    private void RefreshProfileNames()
    {
        _syncingProfileList = true;
        try
        {
            var names = _comp.ProfileStore.ListProfileNames().ToList();
            if (!names.Any(n => n.Equals(_activeProfile.Name, StringComparison.OrdinalIgnoreCase)))
            {
                names.Insert(0, _activeProfile.Name);
            }

            ProfileNames.Clear();
            foreach (var name in names)
            {
                ProfileNames.Add(name);
            }

            var exact = ProfileNames.FirstOrDefault(n => n.Equals(_activeProfile.Name, StringComparison.OrdinalIgnoreCase))
                        ?? ProfileNames.FirstOrDefault()
                        ?? "Default";
            ActiveProfileName = exact;
            OnPropertyChanged(nameof(ActiveProfileName));
        }
        finally
        {
            _syncingProfileList = false;
        }
    }

    private void UpdateStatusBarAndHealth()
    {
        if (_disposed) return;
        var (online, total, faults) = Lighting.RefreshHealth();

        FooterDevicesHasFault = faults > 0;
        FooterDevicesText = total == 0
            ? "0 devices"
            : faults > 0
                ? $"{online}/{total} devices · {faults} fault"
                : total == 1 ? "1 device" : $"{online} devices";

        var fps = _comp.LightingPipeline.CurrentFps;
        FooterPipelineActive = fps > 0.1;
        FooterPipelineText = FooterPipelineActive ? $"Animating · {fps:0} Hz" : "Static · 0% CPU";
        FooterPipelineTooltip = FooterPipelineActive
            ? $"Lighting engine is streaming animated effects at {fps:0} frames per second."
            : "All lights are static or off, so MarinRGB pauses rendering and uses 0% CPU.";
        Lighting.UpdatePipelineReadout(FooterPipelineText, FooterPipelineActive);

        FooterCoolingActive = _comp.CoolingEngine.IsFanControlAvailable;
        FooterCoolingText = FooterCoolingActive
            ? $"Cooling · {Cooling.ActivePresetLabel}"
            : "Cooling standby";

        var activeConflicts = Diagnostics.Conflicts.Where(c => c.IsRunning).ToList();
        FooterConflictsCount = activeConflicts.Count;
        HasRunningConflicts = activeConflicts.Count > 0;
        FooterConflictsText = activeConflicts.Count switch
        {
            0 => "No conflicts",
            1 => "1 conflicting app",
            _ => $"{activeConflicts.Count} conflicting apps"
        };

        if (RunningConflicts.Count != activeConflicts.Count ||
            RunningConflicts.Zip(activeConflicts).Any(pair => !ReferenceEquals(pair.First, pair.Second)))
        {
            RunningConflicts.Clear();
            foreach (var c in activeConflicts) RunningConflicts.Add(c);
        }

        if (!HasRunningConflicts && IsConflictsPopupOpen)
        {
            IsConflictsPopupOpen = false;
        }

        StatusBarText = $"{FooterDevicesText}  ·  {FooterPipelineText}  ·  {FooterCoolingText}  ·  {FooterConflictsText}";
    }

    [RelayCommand]
    private void NavigateTab(string? tabIndexStr)
    {
        if (int.TryParse(tabIndexStr, out var idx))
        {
            IsConflictsPopupOpen = false;
            ActiveTabIndex = idx;
        }
    }

    [RelayCommand]
    private void ToggleConflictsPopup()
    {
        if (HasRunningConflicts)
        {
            IsConflictsPopupOpen = !IsConflictsPopupOpen;
        }
        else
        {
            ActiveTabIndex = 4;
        }
    }

    [RelayCommand]
    private async Task StopAllConflictsAsync()
    {
        await Diagnostics.StopAllConflictsCommand.ExecuteAsync(null);
        UpdateStatusBarAndHealth();
    }

    [RelayCommand]
    private void SwitchProfileFromTray(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        if (name.Equals(_activeProfile.Name, StringComparison.OrdinalIgnoreCase)) return;
        ApplyProfile(_comp.ProfileStore.LoadProfile(name));
    }

    [RelayCommand]
    private void ApplyPresetFromTray(LightingPreset? preset)
    {
        if (preset is null) return;
        Library.ApplyPresetCommand.Execute(preset);
    }

    [RelayCommand]
    private void ToggleRgbFromTray() => Lighting.ToggleRgb();

    [RelayCommand]
    private Task WriteAllToRomFromTrayAsync() => Lighting.SaveAllToHardwareAsync();

    [RelayCommand]
    private Task RescanFromTrayAsync() => Lighting.RescanAsync();

    [RelayCommand]
    private void RestoreBiosAuto() => _comp.CoolingEngine.RestoreAllToBiosAuto();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _uiTimer.Stop();
        _previewTimer.Stop();
        _saveDebounceTimer.Stop();
        _comp.LightingPipeline.FrameEvaluated -= OnFrameEvaluated;

        foreach (var s in _subscriptions) s.Dispose();
        _subscriptions.Clear();

        if (_savePending)
        {
            _savePending = false;
            try { _comp.ProfileStore.SaveProfile(_activeProfile); } catch { }
        }
        _comp.ProfileStore.TrySyncToSharedServiceStore(_activeProfile, _settings);

        _comp.CoolingEngine.Dispose();
        _comp.LightingPipeline.Dispose();
        // Hand hardware control seamlessly back to MarinRGBService (if installed & running).
        _comp.ServiceControl.TrySendCommand("RESUME", out _);
        _comp.Services.Dispose();
        try { _comp.BusLocks.Dispose(); } catch { }
    }
}
