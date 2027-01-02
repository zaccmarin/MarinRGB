using System.Collections.Immutable;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Events;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using MarinRGB.Core.Bus;
using MarinRGB.Core.Cooling;
using MarinRGB.Core.Events;
using MarinRGB.Core.Lighting;
using MarinRGB.Core.Modules;
using MarinRGB.Core.Profiles;
using MarinRGB.Module.BuiltInEffects;
using Xunit;

namespace MarinRGB.Core.Tests;

internal sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
    public long MonotonicTicks => UtcNow.Ticks;
    public Task Delay(TimeSpan delay, CancellationToken cancellationToken)
    {
        UtcNow += delay;
        return Task.CompletedTask;
    }
}

internal sealed class FakeRgbDevice : IRgbDevice
{
    public string DeviceId { get; init; } = "fake-dev";
    public string ModuleId { get; init; } = "fake-mod";
    public string DisplayName => "Fake Device";
    public string Vendor => "Test";
    public string BusPath => "fake://bus/1";
    public DeviceCategory Category => DeviceCategory.Peripheral;
    public DeviceCapabilityDescriptor Capabilities { get; init; } = new();
    public DeviceSafetyLimits SafetyLimits { get; init; } = new() { MinWriteIntervalMs = 0, MaxConsecutiveErrorsBeforeTrip = 2 };
    public bool IsConnected { get; private set; }
    public IReadOnlyList<RgbZoneInfo> Zones { get; init; } = [new("z1", "Zone 1", 1, false)];
    public IReadOnlyList<ModuleControlDescriptor> ControlDescriptors => Array.Empty<ModuleControlDescriptor>();

    public int ApplyCount { get; private set; }
    public RenderFrame? LastFrame { get; private set; }
    public Exception? ThrowOnApply { get; set; }

    public void Connect() => IsConnected = true;
    public void Disconnect() => IsConnected = false;

    public void ApplyFrame(RenderFrame frame)
    {
        if (ThrowOnApply is not null) throw ThrowOnApply;
        ApplyCount++;
        LastFrame = frame;
    }

    public bool TrySaveHardwareFallback(RgbColor staticColor, double brightness, out string statusMessage)
    {
        statusMessage = "saved";
        return Capabilities.SupportsHardwareSave;
    }

    public void UpdateModuleSetting(string key, string value) { }
    public bool ExecuteAction(string actionKey, out string statusMessage) { statusMessage = ""; return false; }
    public void Dispose() => Disconnect();
}

internal sealed class FakeFanProvider : IFanControlProvider
{
    public string ModuleId => "fake-fans";
    public string DisplayName => "Fake Fans";
    public bool IsAvailable => true;
    public DeviceFailureKind FailureKind => DeviceFailureKind.None;
    public string? StatusMessage => "OK";
    public Dictionary<string, double> LastDuty { get; } = new();
    public int RestoreAllCount { get; private set; }

    public void Initialize() { }
    public IReadOnlyList<FanChannelInfo> GetChannels() => Array.Empty<FanChannelInfo>();
    public void SetDutyPercent(string controlId, double dutyPercent) => LastDuty[controlId] = dutyPercent;
    public void RestoreDefault(string controlId) => LastDuty.Remove(controlId);
    public void RestoreAllDefaults() { RestoreAllCount++; LastDuty.Clear(); }
    public void Dispose() => RestoreAllDefaults();
}

public sealed class EngineCoreTests
{
    [Fact]
    public void ManifestValidator_RejectsIncompatibleAbiAndDisabledModulesBeforeLoad()
    {
        var validator = new ManifestValidator(new Version(1, 0, 0));
        var flags = new FeatureFlagsConfig
        {
            Modules = new() { ["disabled-mod"] = false }
        };

        var incompatible = validator.ValidateManifest(new ModuleManifest
        {
            Id = "future-mod",
            Name = "Future",
            MinAbstractionsVersion = "2.0.0",
            EntryType = "Fake.Type"
        }, "future/module.json", flags);
        Assert.Equal(ModuleLoadStatus.SkippedIncompatibleAbi, incompatible.Status);

        var disabled = validator.ValidateManifest(new ModuleManifest
        {
            Id = "disabled-mod",
            Name = "Disabled",
            MinAbstractionsVersion = "1.0.0",
            EntryType = "Fake.Type"
        }, "disabled/module.json", flags);
        Assert.Equal(ModuleLoadStatus.SkippedDisabled, disabled.Status);

        var valid = validator.ValidateManifest(new ModuleManifest
        {
            Id = "ok-mod",
            Name = "OK",
            MinAbstractionsVersion = "1.0.0",
            EntryType = "Fake.Type"
        }, "ok/module.json", flags);
        Assert.Equal(ModuleLoadStatus.Loaded, valid.Status);
    }

    [Fact]
    public void FeatureFlagStore_MarksRestartRequiredModulesPending()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"marinrgb-flags-{Guid.NewGuid():N}.json");
        try
        {
            var store = new FeatureFlagStore(tempFile);
            Assert.False(store.SetModuleEnabled("asus-aura", false, ModuleLifecycleMode.RuntimeToggleable));
            Assert.True(store.SetModuleEnabled("libre-hardware-monitor", false, ModuleLifecycleMode.RestartRequired));
            Assert.True(store.IsRestartPending("libre-hardware-monitor"));
            Assert.False(store.IsRestartPending("asus-aura"));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void LightingPipeline_ParksIdleForStatic_AndStaysAwakeForBreathing()
    {
        var clock = new FakeClock();
        var bus = new EngineEventBus();
        var effects = new BuiltInEffectsPlugin().CreateEffects();
        using var pipeline = new LightingPipeline(new BusLockProvider(), clock, bus, effects);

        var dev = new FakeRgbDevice();
        pipeline.ReplaceDevices([dev]);

        var profile = new AppProfile();
        profile.GlobalLighting.Mode = LightingMode.Static;
        pipeline.ApplyProfile(profile);

        Assert.False(pipeline.Tick(0.04));
        Assert.Equal(0.0, pipeline.CurrentFps);

        profile.GlobalLighting.Mode = LightingMode.Breathing;
        pipeline.ApplyProfile(profile);
        Assert.True(pipeline.Tick(0.04));
        Assert.True(pipeline.CurrentFps > 0);
    }

    [Fact]
    public void LightingPipeline_AppliesPerZoneColorAndDisableOverrides()
    {
        var clock = new FakeClock();
        var bus = new EngineEventBus();
        var effects = new BuiltInEffectsPlugin().CreateEffects();
        using var pipeline = new LightingPipeline(new BusLockProvider(), clock, bus, effects);

        var dev = new FakeRgbDevice
        {
            DeviceId = "multi-zone-dev",
            Zones =
            [
                new("z1", "Zone 1", 10, true),
                new("z2", "Zone 2", 10, true),
                new("z3", "Zone 3", 10, true)
            ]
        };
        pipeline.ReplaceDevices([dev]);

        RenderFrame? captured = null;
        pipeline.FrameEvaluated += (id, f) =>
        {
            if (id == "multi-zone-dev") captured = f;
        };

        var profile = new AppProfile();
        profile.Devices["multi-zone-dev"] = new DeviceLightingConfig
        {
            DeviceId = "multi-zone-dev",
            Enabled = true,
            SyncWithGlobal = false,
            Mode = LightingMode.Static,
            PrimaryColorHex = "#0000FF",
            Brightness = 1.0,
            ZoneOverrides = new(StringComparer.OrdinalIgnoreCase)
            {
                ["z1"] = new ZoneLightingConfig { ZoneId = "z1", Enabled = true, UseDeviceColor = false, ColorHex = "#FF0000" },
                ["z2"] = new ZoneLightingConfig { ZoneId = "z2", Enabled = false, UseDeviceColor = true }
            }
        };

        pipeline.ApplyProfile(profile);
        pipeline.Tick(0.04);

        Assert.NotNull(captured);
        Assert.Equal(3, captured!.Value.Colors.Length);
        Assert.Equal("#FF0000", captured.Value.Colors[0].ToHex());
        Assert.Equal("#000000", captured.Value.Colors[1].ToHex());
        Assert.Equal("#0000FF", captured.Value.Colors[2].ToHex());
    }

    [Fact]
    public void ResilientDeviceProxy_AppliesExponentialBackoffAndCoalescedKeepAlive()
    {
        var clock = new FakeClock();
        var bus = new EngineEventBus();
        var faults = new List<DeviceFaultedEvent>();
        bus.Subscribe<DeviceFaultedEvent>(faults.Add);

        var dev = new FakeRgbDevice
        {
            Capabilities = new DeviceCapabilityDescriptor { KeepAliveIntervalMs = 50 },
            SafetyLimits = new DeviceSafetyLimits { MinWriteIntervalMs = 0, MaxConsecutiveErrorsBeforeTrip = 2 }
        };

        using var proxy = new ResilientDeviceProxy(dev, new BusLockProvider(), clock, bus, autoStartWorker: false);
        var frame = new RenderFrame(1, clock.UtcNow, ImmutableArray.Create(RgbColor.Gold));

        // 1. Fail -> 1s backoff
        dev.ThrowOnApply = new HidIoException(DeviceFailureKind.IoTimeout, "Timeout 1");
        proxy.EnqueueFrame(frame);
        Assert.False(proxy.TryProcessPendingOrHeartbeat());
        Assert.Single(faults);
        Assert.Equal(TimeSpan.FromSeconds(1), faults[0].Cooldown);

        // During cooldown -> skipped
        Assert.False(proxy.TryProcessPendingOrHeartbeat());

        // 2. Advance past 1s and fail again -> 2s backoff + tripped
        clock.UtcNow += TimeSpan.FromSeconds(2);
        proxy.EnqueueFrame(frame);
        Assert.False(proxy.TryProcessPendingOrHeartbeat());
        Assert.Equal(TimeSpan.FromSeconds(2), faults[1].Cooldown);
        Assert.True(proxy.IsFaulted);

        // 3. Recover and verify coalesced keep-alive heartbeat fires after 50ms without re-enqueuing
        dev.ThrowOnApply = null;
        clock.UtcNow += TimeSpan.FromSeconds(3);
        Assert.True(proxy.TryProcessPendingOrHeartbeat());
        Assert.False(proxy.IsFaulted);
        var countBefore = dev.ApplyCount;

        clock.UtcNow += TimeSpan.FromMilliseconds(60);
        Assert.True(proxy.TryProcessPendingOrHeartbeat());
        Assert.Equal(countBefore + 1, dev.ApplyCount);
    }

    [Fact]
    public void FanCurveEvaluator_EnforcesInterpolationHysteresisRampAndPumpFloor()
    {
        var evaluator = new FanCurveEvaluator();
        var cfg = new FanCurveConfig
        {
            ControlId = "pump",
            HardwareName = "Water Pump",
            HysteresisC = 3.0,
            StepUpPercentPerSec = 10.0,
            StepDownPercentPerSec = 5.0,
            MinSafetyFloorPercent = 20.0,
            Points = [new(30, 10), new(70, 90)]
        };

        // Pump safety floor overrides 20% -> 40%.
        Assert.Equal(40.0, evaluator.EvaluateNextDuty(cfg, 30, 1.0));

        // Jump to 70C -> ramps up at max 10%/s
        Assert.Equal(50.0, evaluator.EvaluateNextDuty(cfg, 70, 1.0));

        // Small drop inside 3C hysteresis band stays latched at 70C target (still ramping up!)
        Assert.Equal(60.0, evaluator.EvaluateNextDuty(cfg, 68, 1.0));

        // Stale/missing sensor triggers pump failsafe (80%)
        Assert.Equal(80.0, evaluator.EvaluateNextDuty(cfg, null, 1.0));
    }

    [Fact]
    public void CoolingEngine_RestoresAllFansToBiosAutoOnDispose()
    {
        var fakeFans = new FakeFanProvider();
        var engine = new CoolingEngine(null, fakeFans, new FakeClock(), new EngineEventBus());
        engine.Dispose();
        Assert.True(fakeFans.RestoreAllCount >= 1);
    }

    [Fact]
    public void ProfileStore_RoundTripsJsonAccurately()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"marinrgb-prof-{Guid.NewGuid():N}");
        try
        {
            var store = new ProfileStore(dir);
            var profile = new AppProfile { Name = "Studio" };
            profile.GlobalLighting.PrimaryColorHex = "#D4A73A";
            profile.GlobalLighting.Mode = LightingMode.Breathing;
            store.SaveProfile(profile);

            var loaded = store.LoadProfile("Studio");
            Assert.Equal("Studio", loaded.Name);
            Assert.Equal("#D4A73A", loaded.GlobalLighting.PrimaryColorHex);
            Assert.Equal(LightingMode.Breathing, loaded.GlobalLighting.Mode);

            var sharedDir = Path.Combine(dir, "shared");
            var settings = new AppSettings { ActiveProfileName = "Studio", HasCompletedFirstRunSetup = true };
            Assert.True(store.TrySyncToSharedServiceStore(profile, settings, sharedDir));

            var sharedStore = new ProfileStore(sharedDir);
            Assert.True(sharedStore.LoadSettings().HasCompletedFirstRunSetup);
            Assert.Equal("#D4A73A", sharedStore.LoadProfile("Studio").GlobalLighting.PrimaryColorHex);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ServiceControlClient_FailsGracefullyWhenServicePipeAbsent()
    {
        var client = new MarinRGB.Core.SystemIntegration.ServiceControlClient();
        var status = client.GetStatus();
        Assert.NotNull(status.Summary);
        // Should never throw when pipe is unavailable (use a guaranteed non-existent pipe name even if MarinRGBService is installed).
        var ok = client.TrySendCommand("STATUS", out _, timeoutMs: 80, pipeName: $"MarinRGB.AbsentPipe.{Guid.NewGuid():N}");
        Assert.False(ok);
    }

    [Fact]
    public void AppLifecycleSignals_SignalsShutdownAndPurgesDataCleanly()
    {
        var evtName = $"Local\\MarinRGB.TestShutdown.{Guid.NewGuid():N}";
        using var signaled = new ManualResetEventSlim(false);
        using (MarinRGB.Core.SystemIntegration.AppLifecycleSignals.StartShutdownListener(() => signaled.Set(), evtName))
        {
            var sent = MarinRGB.Core.SystemIntegration.AppLifecycleSignals.SignalGracefulShutdown(
                TimeSpan.FromMilliseconds(200), evtName, waitForProcessExit: false);
            Assert.True(sent);
            Assert.True(signaled.Wait(TimeSpan.FromSeconds(2)));
        }

        var tempShared = Path.Combine(Path.GetTempPath(), $"marinrgb-purge-shared-{Guid.NewGuid():N}");
        var tempUser = Path.Combine(Path.GetTempPath(), $"marinrgb-purge-user-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempShared);
        Directory.CreateDirectory(tempUser);
        File.WriteAllText(Path.Combine(tempShared, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(tempUser, "Default.json"), "{}");

        MarinRGB.Core.SystemIntegration.AppLifecycleSignals.PurgeUserData(
            sharedDirOverride: tempShared,
            userAppDataOverride: tempUser);

        Assert.False(Directory.Exists(tempShared));
        Assert.False(Directory.Exists(tempUser));
    }

    [Fact]
    public void JsonDeserialization_PreservesOrdinalIgnoreCaseDictionaries()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"marinrgb-ci-{Guid.NewGuid():N}");
        try
        {
            var store = new ProfileStore(dir);
            var profile = new AppProfile { Name = "CaseCheck" };
            profile.Devices["ASUS-AURA-0B05"] = new DeviceLightingConfig
            {
                DeviceId = "ASUS-AURA-0B05",
                ModuleSettings = new(StringComparer.OrdinalIgnoreCase) { ["ARGB_Led_Count"] = "42" },
                ZoneOverrides = new(StringComparer.OrdinalIgnoreCase) { ["ARGB1"] = new ZoneLightingConfig { ZoneId = "ARGB1", ColorHex = "#112233" } }
            };
            profile.FanCurves["/lpc/nct6798d/Control/0"] = new FanCurveConfig { ControlId = "/lpc/nct6798d/Control/0" };
            store.SaveProfile(profile);

            var loaded = store.LoadProfile("CaseCheck");
            Assert.True(loaded.Devices.TryGetValue("asus-aura-0b05", out var dev));
            Assert.Equal("42", dev!.ModuleSettings["argb_led_count"]);
            Assert.Equal("#112233", dev.ZoneOverrides["argb1"].ColorHex);
            Assert.True(loaded.FanCurves.ContainsKey("/LPC/NCT6798D/control/0"));

            var flagStore = new FeatureFlagStore(store.FeatureFlagsPath);
            flagStore.SetModuleEnabled("Asus-Aura", false, ModuleLifecycleMode.RuntimeToggleable);
            var loadedFlags = flagStore.Load();
            Assert.True(loadedFlags.Modules.TryGetValue("asus-aura", out var enabled));
            Assert.False(enabled);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void CoolingEngine_ApplyConfigs_RestoresRemovedAndBiosAutoHeaders()
    {
        var fakeFans = new FakeFanProvider();
        var clock = new FakeClock();
        using var engine = new CoolingEngine(null, fakeFans, clock, new EngineEventBus());

        var cfg1 = new FanCurveConfig { ControlId = "fan1", Mode = FanControlMode.Fixed, FixedDutyPercent = 60, Enabled = true };
        var cfg2 = new FanCurveConfig { ControlId = "fan2", Mode = FanControlMode.Fixed, FixedDutyPercent = 70, Enabled = true };
        engine.ApplyConfigs(new Dictionary<string, FanCurveConfig> { ["fan1"] = cfg1, ["fan2"] = cfg2 });
        engine.PollAndEvaluateOnce(1.0);
        Assert.Equal(60, fakeFans.LastDuty["fan1"]);
        Assert.Equal(70, fakeFans.LastDuty["fan2"]);

        // Switch profile: fan1 switched to BiosAuto, fan2 omitted -> both must be restored to BIOS default.
        var biosCfg1 = new FanCurveConfig { ControlId = "fan1", Mode = FanControlMode.BiosAuto, Enabled = false };
        engine.ApplyConfigs(new Dictionary<string, FanCurveConfig> { ["fan1"] = biosCfg1 });
        Assert.DoesNotContain("fan1", fakeFans.LastDuty.Keys);
        Assert.DoesNotContain("fan2", fakeFans.LastDuty.Keys);
    }

    [Fact]
    public void ResilientDeviceProxy_WriteBudgetDeferral_PreservesNewerFrame()
    {
        var clock = new FakeClock();
        var bus = new EngineEventBus();
        var dev = new FakeRgbDevice
        {
            SafetyLimits = new DeviceSafetyLimits { MinWriteIntervalMs = 100, MaxConsecutiveErrorsBeforeTrip = 3 }
        };

        using var proxy = new ResilientDeviceProxy(dev, new BusLockProvider(), clock, bus, autoStartWorker: false);
        var f1 = RenderFrame.Uniform(1, clock.UtcNow, new RgbColor(10, 0, 0), 1);
        var f2 = RenderFrame.Uniform(2, clock.UtcNow, new RgbColor(20, 0, 0), 1);
        var f3 = RenderFrame.Uniform(3, clock.UtcNow, new RgbColor(30, 0, 0), 1);

        // First frame writes immediately.
        proxy.EnqueueFrame(f1);
        Assert.True(proxy.TryProcessPendingOrHeartbeat());
        Assert.Equal(f1, dev.LastFrame);

        // Within write budget: enqueue f2, tick (deferred), then enqueue f3 -> f3 must not be overwritten by f2.
        clock.UtcNow += TimeSpan.FromMilliseconds(20);
        proxy.EnqueueFrame(f2);
        Assert.False(proxy.TryProcessPendingOrHeartbeat());

        proxy.EnqueueFrame(f3);
        clock.UtcNow += TimeSpan.FromMilliseconds(100);
        Assert.True(proxy.TryProcessPendingOrHeartbeat());
        Assert.Equal(f3, dev.LastFrame);
    }

    [Fact]
    public void FanCurveEvaluator_UnsortedAndSortedPoints_ProduceIdenticalInterpolation()
    {
        CurvePoint[] sorted = [new(30, 20), new(50, 50), new(80, 100)];
        CurvePoint[] unsorted = [new(80, 100), new(30, 20), new(50, 50)];

        Assert.Equal(35.0, FanCurveEvaluator.InterpolateCurve(sorted, 40));
        Assert.Equal(35.0, FanCurveEvaluator.InterpolateCurve(unsorted, 40));
    }

    [Fact]
    public void PawnIoChecker_VerifyAuthenticodeSignature_RejectsUnsignedFile()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"marinrgb-unsigned-{Guid.NewGuid():N}.exe");
        try
        {
            File.WriteAllBytes(tempFile, [0x4D, 0x5A, 0x90, 0x00]);
            Assert.False(MarinRGB.Core.SystemIntegration.PawnIoChecker.VerifyAuthenticodeSignature(tempFile, out var detail));
            Assert.Contains("Authenticode", detail, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void CoolingPresetBuilder_PreservesSensorsAndHardwareSafeFloors()
    {
        var cpuCfg = new FanCurveConfig
        {
            ControlId = "fan-cpu",
            HardwareName = "CPU Fan",
            SensorId = "cpu:package",
            MinSafetyFloorPercent = 20
        };
        var pumpCfg = new FanCurveConfig
        {
            ControlId = "fan-pump",
            HardwareName = "AIO Water Pump",
            SensorId = "cpu:package",
            MinSafetyFloorPercent = 20
        };
        var caseCfg = new FanCurveConfig
        {
            ControlId = "fan-case",
            HardwareName = "Chassis Fan #1",
            SensorId = CoolingEngine.VirtualMaxCpuGpuId,
            MinSafetyFloorPercent = 32
        };

        CoolingPresetBuilder.ApplyPreset(cpuCfg, CoolingPresetMode.Quiet, recommendedMinFloor: 25);
        CoolingPresetBuilder.ApplyPreset(pumpCfg, CoolingPresetMode.Quiet, recommendedMinFloor: 40);
        CoolingPresetBuilder.ApplyPreset(caseCfg, CoolingPresetMode.Quiet, recommendedMinFloor: 20);

        // Sensor bindings must never be overwritten
        Assert.Equal("cpu:package", cpuCfg.SensorId);
        Assert.Equal(CoolingEngine.VirtualMaxCpuGpuId, caseCfg.SensorId);

        // Safe floors must be preserved and respected by every curve point
        Assert.True(cpuCfg.MinSafetyFloorPercent >= 25);
        Assert.True(pumpCfg.MinSafetyFloorPercent >= 40);
        Assert.True(caseCfg.MinSafetyFloorPercent >= 32);
        Assert.All(cpuCfg.Points, p => Assert.True(p.DutyPercent >= cpuCfg.MinSafetyFloorPercent));
        Assert.All(pumpCfg.Points, p => Assert.True(p.DutyPercent >= pumpCfg.MinSafetyFloorPercent));
        Assert.All(caseCfg.Points, p => Assert.True(p.DutyPercent >= caseCfg.MinSafetyFloorPercent));

        // Hardware-aware differentiation: Pump & CPU stay above standard case idle cooling curve
        var caseAt55 = FanCurveEvaluator.InterpolateCurve(caseCfg.Points, 55);
        var cpuAt55 = FanCurveEvaluator.InterpolateCurve(cpuCfg.Points, 55);
        var pumpAt55 = FanCurveEvaluator.InterpolateCurve(pumpCfg.Points, 55);
        Assert.True(cpuAt55 > caseAt55);
        Assert.True(pumpAt55 > cpuAt55);
    }

    [Fact]
    public void CoolingPresetBuilder_InferPresetMode_PreservesLegacyCustomCurves()
    {
        var emptyProfile = new AppProfile();
        Assert.Equal(CoolingPresetMode.Balanced, CoolingPresetBuilder.InferPresetMode(emptyProfile));

        var legacyCustom = new AppProfile();
        legacyCustom.FanCurves["fan1"] = new FanCurveConfig { ControlId = "fan1", Enabled = true, Mode = FanControlMode.Curve };
        Assert.Equal(CoolingPresetMode.Custom, CoolingPresetBuilder.InferPresetMode(legacyCustom));

        var legacyBios = new AppProfile();
        legacyBios.FanCurves["fan1"] = new FanCurveConfig { ControlId = "fan1", Enabled = false, Mode = FanControlMode.BiosAuto };
        Assert.Equal(CoolingPresetMode.BiosAuto, CoolingPresetBuilder.InferPresetMode(legacyBios));

        legacyCustom.CoolingPreset = CoolingPresetMode.Quiet;
        Assert.Equal(CoolingPresetMode.Quiet, CoolingPresetBuilder.InferPresetMode(legacyCustom));
    }

    [Fact]
    public void ProfileStore_PreservesZoneAliasesAndCoolingPreset()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"marinrgb-redesign-{Guid.NewGuid():N}");
        try
        {
            var store = new ProfileStore(dir);
            var profile = new AppProfile
            {
                Name = "StudioQuiet",
                CoolingPreset = CoolingPresetMode.Quiet
            };
            profile.Devices["asus-aura"] = new DeviceLightingConfig
            {
                DeviceId = "asus-aura",
                ZoneOverrides = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["argb1"] = new ZoneLightingConfig { ZoneId = "argb1", Alias = "CPU Cooler & Case Strip", ColorHex = "#D4A73A" }
                }
            };

            store.SaveProfile(profile);
            var loaded = store.LoadProfile("StudioQuiet");

            Assert.Equal(CoolingPresetMode.Quiet, loaded.CoolingPreset);
            Assert.Equal("CPU Cooler & Case Strip", loaded.Devices["asus-aura"].ZoneOverrides["argb1"].Alias);
            Assert.Equal("CPU Cooler & Case Strip", loaded.Clone().Devices["asus-aura"].ZoneOverrides["argb1"].Alias);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
