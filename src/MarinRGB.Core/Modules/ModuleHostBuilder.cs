using System.Reflection;
using MarinRGB.Abstractions.Contracts;
using MarinRGB.Abstractions.Events;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MarinRGB.Core.Modules;

/// <summary>
/// Shared manifest scanner and module activator used by both MarinRGB.App and MarinRGB.Service
/// so module discovery, ABI validation, assembly loading, and DI registration stay identical.
/// </summary>
public static class ModuleHostBuilder
{
    public static IReadOnlyList<ModuleLoadRecord> ScanAndRegisterModules(
        IServiceCollection services,
        string baseDirectory,
        FeatureFlagStore featureFlags,
        FeatureFlagsConfig flagsSnapshot,
        IClock clock,
        IEngineEventBus eventBus,
        Action<ModuleLoadRecord, Exception>? onActivationError = null)
    {
        var validator = new ManifestValidator();
        var scanRoots = new[]
        {
            Path.Combine(baseDirectory, "modules"),
            Path.Combine(baseDirectory, "plugins")
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var finalRecords = new List<ModuleLoadRecord>();

        foreach (var root in scanRoots)
        {
            foreach (var rec in validator.ScanDirectory(root, flagsSnapshot))
            {
                if (!seen.Add(rec.ModuleId))
                {
                    continue;
                }

                if (rec.Status != ModuleLoadStatus.Loaded || rec.Manifest is null)
                {
                    finalRecords.Add(rec);
                    eventBus.Publish(new DiagnosticLogEvent(
                        rec.Status == ModuleLoadStatus.SkippedDisabled ? DiagnosticSeverity.Info : DiagnosticSeverity.Warning,
                        rec.ModuleId,
                        $"Skipped module '{rec.ModuleId}': {rec.Reason}",
                        clock.UtcNow));
                    continue;
                }

                try
                {
                    var module = InstantiateModule(rec.Manifest, Path.GetDirectoryName(rec.ManifestPath)!, baseDirectory);
                    var ctx = new ModuleContextImpl(rec.Manifest, eventBus, clock, featureFlags);
                    module.Register(services, ctx);
                    finalRecords.Add(rec);
                    eventBus.Publish(new DiagnosticLogEvent(
                        DiagnosticSeverity.Info,
                        rec.ModuleId,
                        $"Loaded {rec.Name} v{rec.Version} ({rec.LifecycleMode}).",
                        clock.UtcNow));
                }
                catch (Exception ex)
                {
                    finalRecords.Add(rec with
                    {
                        Status = ModuleLoadStatus.Failed,
                        Reason = $"Activation failed: {ex.Message}"
                    });
                    onActivationError?.Invoke(rec, ex);
                    eventBus.Publish(new DiagnosticLogEvent(
                        DiagnosticSeverity.Error,
                        rec.ModuleId,
                        $"Activation failed: {ex.Message}",
                        clock.UtcNow));
                }
            }
        }

        return finalRecords;
    }

    public static IAppModule InstantiateModule(ModuleManifest manifest, string manifestDir, string baseDir)
    {
        if (!ManifestValidator.IsSafeAssemblyName(manifest.AssemblyName))
        {
            throw new InvalidOperationException($"Refusing to load module with unsafe assemblyName '{manifest.AssemblyName}'.");
        }

        var fileName = manifest.AssemblyName + ".dll";
        var rootCandidate = ResolveContainedPath(baseDir, fileName);
        var localCandidate = ResolveContainedPath(manifestDir, fileName);

        Assembly assembly;
        if (rootCandidate is not null && File.Exists(rootCandidate))
        {
            assembly = Assembly.LoadFrom(rootCandidate);
        }
        else if (localCandidate is not null && File.Exists(localCandidate))
        {
            assembly = Assembly.LoadFrom(localCandidate);
        }
        else
        {
            assembly = Assembly.Load(new AssemblyName(manifest.AssemblyName));
        }

        var type = assembly.GetType(manifest.EntryType, throwOnError: true)
            ?? throw new TypeLoadException($"Entry type '{manifest.EntryType}' not found in '{manifest.AssemblyName}'.");

        if (Activator.CreateInstance(type) is not IAppModule module)
        {
            throw new InvalidCastException($"Type '{manifest.EntryType}' does not implement IAppModule.");
        }

        return module;
    }

    private static string? ResolveContainedPath(string allowedRootDir, string fileName)
    {
        if (string.IsNullOrWhiteSpace(allowedRootDir)) return null;
        var fullRoot = Path.GetFullPath(allowedRootDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var fullCandidate = Path.GetFullPath(Path.Combine(fullRoot, fileName));
        return fullCandidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)
            ? fullCandidate
            : null;
    }

    private sealed class ModuleContextImpl(
        ModuleManifest manifest,
        IEngineEventBus eventBus,
        IClock clock,
        FeatureFlagStore flags) : IModuleContext
    {
        public ModuleManifest Manifest { get; } = manifest;
        public IEngineEventBus EventBus { get; } = eventBus;
        public IClock Clock { get; } = clock;
        public bool IsFeatureFlagEnabled(string flagKey, bool defaultValue = true)
        {
            var effectiveDefault = Manifest.DefaultFeatureFlags.TryGetValue(flagKey, out var manifestDefault)
                ? manifestDefault
                : defaultValue;
            return flags.IsFlagEnabled($"{Manifest.Id}:{flagKey}", effectiveDefault);
        }
    }
}
