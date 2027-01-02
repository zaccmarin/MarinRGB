using System.Text.Json;
using System.Text.Json.Serialization;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.Core.Modules;

/// <summary>
/// Scans and validates declarative module.json manifests BEFORE any module assembly is loaded or activated.
/// </summary>
public sealed class ManifestValidator
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public Version CurrentAbstractionsVersion { get; }

    public ManifestValidator(Version? currentAbstractionsVersion = null)
    {
        CurrentAbstractionsVersion = currentAbstractionsVersion
            ?? typeof(ModuleManifest).Assembly.GetName().Version
            ?? new Version(1, 0, 0);
    }

    public IReadOnlyList<ModuleLoadRecord> ScanDirectory(string directoryPath, FeatureFlagsConfig featureFlags)
    {
        var results = new List<ModuleLoadRecord>();
        if (!Directory.Exists(directoryPath))
        {
            return results;
        }

        foreach (var manifestPath in Directory.EnumerateFiles(directoryPath, "module.json", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            results.Add(ValidateManifestFile(manifestPath, featureFlags));
        }

        return results;
    }

    public ModuleLoadRecord ValidateManifestFile(string manifestPath, FeatureFlagsConfig featureFlags)
    {
        ModuleManifest? manifest;
        try
        {
            var json = File.ReadAllText(manifestPath);
            manifest = JsonSerializer.Deserialize<ModuleManifest>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            return new ModuleLoadRecord(
                ModuleId: Path.GetFileName(Path.GetDirectoryName(manifestPath)) ?? "unknown",
                Name: Path.GetFileName(manifestPath),
                Version: "0.0.0",
                Category: ModuleCategory.RgbDevice,
                LifecycleMode: ModuleLifecycleMode.RuntimeToggleable,
                Status: ModuleLoadStatus.Failed,
                Reason: $"Invalid manifest JSON: {ex.Message}",
                ManifestPath: manifestPath);
        }

        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id) || string.IsNullOrWhiteSpace(manifest.EntryType) ||
            !IsSafeAssemblyName(manifest.AssemblyName))
        {
            return new ModuleLoadRecord(
                ModuleId: manifest?.Id ?? "unknown",
                Name: manifest?.Name ?? "Invalid Module",
                Version: manifest?.Version ?? "0.0.0",
                Category: manifest?.Category ?? ModuleCategory.RgbDevice,
                LifecycleMode: manifest?.LifecycleMode ?? ModuleLifecycleMode.RuntimeToggleable,
                Status: ModuleLoadStatus.Failed,
                Reason: "Manifest missing required fields or has an invalid assemblyName (id / entryType / assemblyName).",
                ManifestPath: manifestPath);
        }

        return ValidateManifest(manifest, manifestPath, featureFlags);
    }

    public ModuleLoadRecord ValidateManifest(ModuleManifest manifest, string manifestPath, FeatureFlagsConfig featureFlags)
    {
        if (string.IsNullOrWhiteSpace(manifest.Id) || string.IsNullOrWhiteSpace(manifest.EntryType) ||
            !IsSafeAssemblyName(manifest.AssemblyName))
        {
            return new ModuleLoadRecord(
                manifest.Id, manifest.Name, manifest.Version, manifest.Category, manifest.LifecycleMode,
                ModuleLoadStatus.Failed,
                $"Invalid manifest assemblyName '{manifest.AssemblyName}' or missing id/entryType.",
                manifestPath, manifest);
        }

        if (!Version.TryParse(manifest.MinAbstractionsVersion, out var minVersion))
        {
            return new ModuleLoadRecord(
                manifest.Id, manifest.Name, manifest.Version, manifest.Category, manifest.LifecycleMode,
                ModuleLoadStatus.SkippedIncompatibleAbi,
                $"Invalid minAbstractionsVersion '{manifest.MinAbstractionsVersion}'.",
                manifestPath, manifest);
        }

        var normMin = NormalizeVersion(minVersion);
        var normCurrent = NormalizeVersion(CurrentAbstractionsVersion);
        if (normMin.Major != normCurrent.Major || normMin > normCurrent)
        {
            return new ModuleLoadRecord(
                manifest.Id, manifest.Name, manifest.Version, manifest.Category, manifest.LifecycleMode,
                ModuleLoadStatus.SkippedIncompatibleAbi,
                $"ABI mismatch: requires Abstractions {minVersion}, host provides {CurrentAbstractionsVersion}.",
                manifestPath, manifest);
        }

        if (featureFlags.Modules.TryGetValue(manifest.Id, out var enabled) && !enabled)
        {
            return new ModuleLoadRecord(
                manifest.Id, manifest.Name, manifest.Version, manifest.Category, manifest.LifecycleMode,
                ModuleLoadStatus.SkippedDisabled,
                "Disabled by features.json",
                manifestPath, manifest, RuntimeEnabled: false);
        }

        return new ModuleLoadRecord(
            manifest.Id, manifest.Name, manifest.Version, manifest.Category, manifest.LifecycleMode,
            ModuleLoadStatus.Loaded,
            "ABI verified",
            manifestPath, manifest, RuntimeEnabled: true);
    }

    public static bool IsSafeAssemblyName(string? assemblyName)
    {
        if (string.IsNullOrWhiteSpace(assemblyName))
        {
            return false;
        }

        if (assemblyName.Contains("..", StringComparison.Ordinal) ||
            assemblyName.Contains('/') ||
            assemblyName.Contains('\\') ||
            assemblyName.Contains(':') ||
            assemblyName.EndsWith('.') ||
            Path.IsPathRooted(assemblyName))
        {
            return false;
        }

        var invalidChars = Path.GetInvalidFileNameChars();
        foreach (var ch in assemblyName)
        {
            if (char.IsControl(ch) || Array.IndexOf(invalidChars, ch) >= 0)
            {
                return false;
            }
        }

        return true;
    }

    private static Version NormalizeVersion(Version v) =>
        new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));
}
