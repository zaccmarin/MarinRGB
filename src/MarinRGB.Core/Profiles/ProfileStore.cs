using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.Core.Profiles;

public sealed class ProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly SearchValues<char> InvalidFileNameChars = SearchValues.Create(Path.GetInvalidFileNameChars());

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public string RootDirectory { get; }
    public string ProfilesDirectory { get; }
    public string SettingsPath { get; }
    public string FeatureFlagsPath { get; }

    public static string SharedServiceDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "MarinRGB");

    public ProfileStore(string? rootDirectory = null)
    {
        RootDirectory = rootDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MarinRGB");
        ProfilesDirectory = Path.Combine(RootDirectory, "profiles");
        SettingsPath = Path.Combine(RootDirectory, "settings.json");
        FeatureFlagsPath = Path.Combine(RootDirectory, "features.json");
    }

    public static ProfileStore CreateSharedServiceStore() => new(SharedServiceDataDirectory);

    /// <summary>
    /// Best-effort mirror of the active profile, settings, and feature flags into %ProgramData%\MarinRGB
    /// so MarinRGBService (running as LocalSystem) applies the user's latest configuration at boot.
    /// </summary>
    public bool TrySyncToSharedServiceStore(AppProfile profile, AppSettings settings, string? sharedDirOverride = null)
    {
        try
        {
            var shared = new ProfileStore(sharedDirOverride ?? SharedServiceDataDirectory);
            shared.SaveProfile(profile);
            shared.SaveSettings(settings);
            TrySyncFeatureFlagsToSharedServiceStore(sharedDirOverride);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool TrySyncFeatureFlagsToSharedServiceStore(string? sharedDirOverride = null)
    {
        try
        {
            if (!File.Exists(FeatureFlagsPath))
            {
                return false;
            }
            var shared = new ProfileStore(sharedDirOverride ?? SharedServiceDataDirectory);
            if (string.Equals(Path.GetFullPath(FeatureFlagsPath), Path.GetFullPath(shared.FeatureFlagsPath), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            var json = File.ReadAllText(FeatureFlagsPath);
            WriteAllTextAtomic(shared.FeatureFlagsPath, json);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOptions) ?? new AppSettings();
            }
        }
        catch { }
        return new AppSettings();
    }

    public void SaveSettings(AppSettings settings)
    {
        WriteAllTextAtomic(SettingsPath, JsonSerializer.Serialize(settings, JsonOptions));
    }

    public IReadOnlyList<string> ListProfileNames()
    {
        if (!Directory.Exists(ProfilesDirectory))
        {
            return ["Default"];
        }

        var names = Directory.EnumerateFiles(ProfilesDirectory, "*.json")
            .Select(p => Path.GetFileNameWithoutExtension(p))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return names.Count > 0 ? names : ["Default"];
    }

    public AppProfile LoadProfile(string name)
    {
        var path = GetProfilePath(name);
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<AppProfile>(File.ReadAllText(path), JsonOptions);
                if (loaded is not null)
                {
                    loaded.Name = name;
                    return loaded;
                }
            }
        }
        catch { }

        return new AppProfile { Name = name };
    }

    public void SaveProfile(AppProfile profile)
    {
        profile.UpdatedAtUtc = DateTimeOffset.UtcNow;
        var path = GetProfilePath(profile.Name);
        WriteAllTextAtomic(path, JsonSerializer.Serialize(profile, JsonOptions));
    }

    public void DeleteProfile(string name)
    {
        var path = GetProfilePath(name);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public string ExportProfileJson(AppProfile profile) => JsonSerializer.Serialize(profile, JsonOptions);

    public AppProfile ImportProfileJson(string json)
    {
        var profile = JsonSerializer.Deserialize<AppProfile>(json, JsonOptions)
            ?? throw new InvalidDataException("Profile JSON was empty or invalid.");
        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            profile.Name = "Imported";
        }
        SaveProfile(profile);
        return profile;
    }

    public static void WriteAllTextAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, path, overwrite: true);
                    break;
                }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 3)
                {
                    Thread.Sleep(30 * (attempt + 1));
                }
            }
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    private string GetProfilePath(string name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        var safeChars = new char[trimmed.Length];
        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            safeChars[i] = InvalidFileNameChars.Contains(c) ? '_' : c;
        }

        var safe = new string(safeChars).Trim().TrimEnd('.');
        var stem = safe.Split('.')[0];
        if (string.IsNullOrWhiteSpace(safe) || safe is "." or ".." || ReservedDeviceNames.Contains(stem))
        {
            safe = "Default";
        }

        return Path.Combine(ProfilesDirectory, $"{safe}.json");
    }
}
