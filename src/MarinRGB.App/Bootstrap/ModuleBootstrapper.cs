using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Events;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Core.Bus;
using MarinRGB.Core.Cooling;
using MarinRGB.Core.Events;
using MarinRGB.Core.Lighting;
using MarinRGB.Core.Modules;
using MarinRGB.Core.Profiles;
using MarinRGB.Core.SystemIntegration;
using MarinRGB.Core.Time;
using MarinRGB.Infrastructure.Hid;
using Microsoft.Extensions.DependencyInjection;

namespace MarinRGB.App.Bootstrap;

public sealed class CompositionResult
{
    public required ServiceProvider Services { get; init; }
    public required BusLockProvider BusLocks { get; init; }
    public required IReadOnlyList<ModuleLoadRecord> LoadRecords { get; init; }
    public required LightingPipeline LightingPipeline { get; init; }
    public required CoolingEngine CoolingEngine { get; init; }
    public required IEngineEventBus EventBus { get; init; }
    public required ProfileStore ProfileStore { get; init; }
    public required FeatureFlagStore FeatureFlags { get; init; }
    public required ConflictDetector ConflictDetector { get; init; }
    public required PawnIoChecker PawnIoChecker { get; init; }
    public required StartupManager StartupManager { get; init; }
    public required ServiceControlClient ServiceControl { get; init; }
    public required IReadOnlyList<IRgbDevicePlugin> DevicePlugins { get; init; }
}

/// <summary>
/// Composition root: delegates manifest scanning and module activation to shared ModuleHostBuilder,
/// then materializes lighting, cooling, and system integration services for the WPF host.
/// </summary>
public static class ModuleBootstrapper
{
    public static CompositionResult Build(string? baseDirectory = null)
    {
        var baseDir = baseDirectory ?? AppContext.BaseDirectory;
        var profileStore = new ProfileStore();
        var clock = new SystemClock();
        var eventBus = new EngineEventBus();
        var busLocks = new BusLockProvider();
        var featureFlags = new FeatureFlagStore(profileStore.FeatureFlagsPath, eventBus, clock);
        var flagsConfig = featureFlags.Load();

        var services = new ServiceCollection();
        services.AddSingleton<IClock>(clock);
        services.AddSingleton<IEngineEventBus>(eventBus);
        services.AddSingleton<IBusLockProvider>(busLocks);
        services.AddSingleton<IHidDeviceEnumerator, HidSharpDeviceEnumerator>();
        services.AddSingleton(profileStore);
        services.AddSingleton(featureFlags);
        services.AddSingleton<ConflictDetector>();
        services.AddSingleton<PawnIoChecker>();
        services.AddSingleton<StartupManager>();
        services.AddSingleton<ServiceControlClient>();
        services.AddSingleton<IFanSafetyPolicy, DefaultFanSafetyPolicy>();

        var finalRecords = ModuleHostBuilder.ScanAndRegisterModules(
            services,
            baseDir,
            featureFlags,
            flagsConfig,
            clock,
            eventBus);

        var provider = services.BuildServiceProvider();

        // Single materialization point in the composition root.
        var effectPlugins = provider.GetServices<ILightingEffectPlugin>().ToList();
        var effects = effectPlugins.SelectMany(p => p.CreateEffects()).ToList();
        var devicePlugins = provider.GetServices<IRgbDevicePlugin>().ToList();
        var telemetryProvider = provider.GetServices<ITelemetryProvider>().FirstOrDefault();
        var fanProvider = provider.GetServices<IFanControlProvider>().FirstOrDefault();
        var safetyPolicy = provider.GetRequiredService<IFanSafetyPolicy>();

        var pipeline = new LightingPipeline(busLocks, clock, eventBus, effects);
        var cooling = new CoolingEngine(telemetryProvider, fanProvider, clock, eventBus, safetyPolicy, ownsProviders: false);

        return new CompositionResult
        {
            Services = provider,
            BusLocks = busLocks,
            LoadRecords = finalRecords,
            LightingPipeline = pipeline,
            CoolingEngine = cooling,
            EventBus = eventBus,
            ProfileStore = profileStore,
            FeatureFlags = featureFlags,
            ConflictDetector = provider.GetRequiredService<ConflictDetector>(),
            PawnIoChecker = provider.GetRequiredService<PawnIoChecker>(),
            StartupManager = provider.GetRequiredService<StartupManager>(),
            ServiceControl = provider.GetRequiredService<ServiceControlClient>(),
            DevicePlugins = devicePlugins
        };
    }
}
