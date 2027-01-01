using System.Text.Json;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Events;
using MarinRGB.Abstractions.Models;
using MarinRGB.Core.Profiles;
using MarinRGB.Core.Time;

namespace MarinRGB.Core.Modules;

public sealed class FeatureFlagStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;
    private readonly IEngineEventBus? _eventBus;
    private readonly IClock _clock;
    private readonly object _gate = new();
    private FeatureFlagsConfig _config = new();
    private readonly HashSet<string> _restartPendingModules = new(StringComparer.OrdinalIgnoreCase);

    public FeatureFlagStore(string filePath, IEngineEventBus? eventBus = null, IClock? clock = null)
    {
        _filePath = filePath;
        _eventBus = eventBus;
        _clock = clock ?? new SystemClock();
    }

    public FeatureFlagsConfig Load()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(_filePath))
                {
                    var json = File.ReadAllText(_filePath);
                    _config = JsonSerializer.Deserialize<FeatureFlagsConfig>(json, JsonOptions) ?? new FeatureFlagsConfig();
                }
            }
            catch
            {
                _config = new FeatureFlagsConfig();
            }
            return CreateSnapshotLocked();
        }
    }

    public void Save()
    {
        string json;
        lock (_gate)
        {
            json = JsonSerializer.Serialize(_config, JsonOptions);
        }
        ProfileStore.WriteAllTextAtomic(_filePath, json);
    }

    public bool IsModuleEnabled(string moduleId, bool defaultValue = true)
    {
        lock (_gate)
        {
            return _config.Modules.TryGetValue(moduleId, out var value) ? value : defaultValue;
        }
    }

    public bool IsFlagEnabled(string flagKey, bool defaultValue = true)
    {
        lock (_gate)
        {
            return _config.Flags.TryGetValue(flagKey, out var value) ? value : defaultValue;
        }
    }

    public bool SetModuleEnabled(string moduleId, bool enabled, ModuleLifecycleMode lifecycleMode)
    {
        var restartPending = false;
        lock (_gate)
        {
            _config.Modules[moduleId] = enabled;
            if (lifecycleMode == ModuleLifecycleMode.RestartRequired)
            {
                _restartPendingModules.Add(moduleId);
                restartPending = true;
            }
        }
        Save();
        _eventBus?.Publish(new ModuleStateChangedEvent(moduleId, enabled, restartPending, _clock.UtcNow));
        return restartPending;
    }

    public bool IsRestartPending(string moduleId)
    {
        lock (_gate)
        {
            return _restartPendingModules.Contains(moduleId);
        }
    }

    public void SetFlag(string flagKey, bool enabled)
    {
        lock (_gate)
        {
            _config.Flags[flagKey] = enabled;
        }
        Save();
    }

    public FeatureFlagsConfig Snapshot()
    {
        lock (_gate)
        {
            return CreateSnapshotLocked();
        }
    }

    private FeatureFlagsConfig CreateSnapshotLocked() => new()
    {
        Modules = new Dictionary<string, bool>(_config.Modules, StringComparer.OrdinalIgnoreCase),
        Flags = new Dictionary<string, bool>(_config.Flags, StringComparer.OrdinalIgnoreCase)
    };
}
