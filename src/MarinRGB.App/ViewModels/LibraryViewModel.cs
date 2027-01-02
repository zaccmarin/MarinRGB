using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MarinRGB.Abstractions.Models;
using MarinRGB.App.Bootstrap;
using MarinRGB.Core.Profiles;
using Microsoft.Win32;

namespace MarinRGB.App.ViewModels;

public sealed partial class SavedProfileRowViewModel : ObservableObject
{
    public string Name { get; }
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private bool _canDelete;

    public SavedProfileRowViewModel(string name, bool isActive, bool canDelete)
    {
        Name = name;
        _isActive = isActive;
        _canDelete = canDelete;
    }
}

public sealed partial class LibraryViewModel : ObservableObject
{
    private readonly CompositionResult _comp;
    private readonly Func<AppProfile> _getCurrentProfile;
    private readonly Action<AppProfile> _applyProfile;
    private readonly Action _refreshProfileNames;
    private readonly Action _saveAndSyncProfile;

    public ObservableCollection<LightingPreset> Presets { get; } = new();
    public ObservableCollection<SavedProfileRowViewModel> Profiles { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateProfileCommand))]
    private string _newProfileName = string.Empty;
    [ObservableProperty] private string? _selectedProfileName;
    [ObservableProperty] private string _statusNotice = string.Empty;
    [ObservableProperty] private bool _isBusy;

    public LibraryViewModel(
        CompositionResult comp,
        Func<AppProfile> getCurrentProfile,
        Action<AppProfile> applyProfile,
        Action refreshProfileNames,
        Action saveAndSyncProfile)
    {
        _comp = comp;
        _getCurrentProfile = getCurrentProfile;
        _applyProfile = applyProfile;
        _refreshProfileNames = refreshProfileNames;
        _saveAndSyncProfile = saveAndSyncProfile;

        Reload();
    }

    public void Reload()
    {
        Presets.Clear();
        foreach (var p in LocalPresetLibrary.BuiltInPresets)
        {
            Presets.Add(p);
        }
        foreach (var custom in _getCurrentProfile().CustomPresets)
        {
            Presets.Add(custom);
        }

        var currentName = _getCurrentProfile().Name;
        var names = _comp.ProfileStore.ListProfileNames().ToList();
        if (!names.Any(n => n.Equals(currentName, StringComparison.OrdinalIgnoreCase)))
        {
            names.Insert(0, currentName);
        }

        Profiles.Clear();
        foreach (var n in names)
        {
            var active = n.Equals(currentName, StringComparison.OrdinalIgnoreCase);
            Profiles.Add(new SavedProfileRowViewModel(n, active, names.Count > 1));
        }

        SelectedProfileName = currentName;
    }

    [RelayCommand]
    private void ApplyPreset(LightingPreset? preset)
    {
        if (preset is null) return;
        var profile = _getCurrentProfile();
        profile.GlobalLighting.Mode = preset.Mode;
        profile.GlobalLighting.PrimaryColorHex = preset.PrimaryColorHex;
        profile.GlobalLighting.SecondaryColorHex = preset.SecondaryColorHex;
        profile.GlobalLighting.Brightness = preset.Brightness;
        profile.GlobalLighting.SpeedHz = preset.SpeedHz;
        if (!string.IsNullOrEmpty(preset.CoolColorHex)) profile.GlobalLighting.CoolColorHex = preset.CoolColorHex;
        if (!string.IsNullOrEmpty(preset.WarmColorHex)) profile.GlobalLighting.WarmColorHex = preset.WarmColorHex;
        if (!string.IsNullOrEmpty(preset.HotColorHex)) profile.GlobalLighting.HotColorHex = preset.HotColorHex;

        foreach (var dev in profile.Devices.Values)
        {
            dev.SyncWithGlobal = true;
            foreach (var zc in dev.ZoneOverrides.Values)
            {
                zc.UseDeviceColor = true;
                zc.Enabled = true;
            }
        }

        _comp.ProfileStore.SaveProfile(profile);
        _applyProfile(profile);
        StatusNotice = $"Applied '{preset.Name}' across all synced devices.";
    }

    [RelayCommand]
    private async Task ApplyPresetAndSaveRomAsync(LightingPreset? preset)
    {
        if (preset is null || IsBusy) return;
        IsBusy = true;
        try
        {
            ApplyPreset(preset);
            StatusNotice = $"Applied '{preset.Name}'. Saving to onboard device memory...";
            var results = await Task.Run(() => _comp.LightingPipeline.SaveAllToHardwareMemory());
            var okCount = results.Count(kv => kv.Value.Success);
            StatusNotice = $"Applied '{preset.Name}' and saved startup lighting on {okCount} of {results.Count} supported device(s).";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanCreateProfile() => !string.IsNullOrWhiteSpace(NewProfileName);

    [RelayCommand(CanExecute = nameof(CanCreateProfile))]
    private void CreateProfile()
    {
        var name = NewProfileName.Trim();
        if (string.IsNullOrEmpty(name)) return;

        if (Profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            var confirm = MessageBox.Show(
                $"A profile named '{name}' already exists. Overwrite it with your current lighting and fan settings?",
                "Overwrite Profile",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;
        }

        var clone = _getCurrentProfile().Clone();
        clone.Name = name;
        _comp.ProfileStore.SaveProfile(clone);
        NewProfileName = string.Empty;
        _applyProfile(clone);
        StatusNotice = $"Saved new profile '{name}'.";
    }

    [RelayCommand]
    private void SaveActiveProfile()
    {
        var profile = _getCurrentProfile();
        _saveAndSyncProfile();
        _refreshProfileNames();
        Reload();
        StatusNotice = $"Updated active profile '{profile.Name}'.";
    }

    [RelayCommand]
    private void LoadProfile(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var loaded = _comp.ProfileStore.LoadProfile(name);
        _applyProfile(loaded);
        SelectedProfileName = name;
        StatusNotice = $"Loaded profile '{name}'.";
    }

    [RelayCommand]
    private void DeleteProfile(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || Profiles.Count <= 1) return;

        var confirm = MessageBox.Show(
            $"Delete profile '{name}' permanently? This cannot be undone.",
            "Delete Profile",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        _comp.ProfileStore.DeleteProfile(name);

        if (name.Equals(_getCurrentProfile().Name, StringComparison.OrdinalIgnoreCase))
        {
            var next = _comp.ProfileStore.ListProfileNames().FirstOrDefault() ?? "Default";
            _applyProfile(_comp.ProfileStore.LoadProfile(next));
        }
        else
        {
            _refreshProfileNames();
            Reload();
        }

        StatusNotice = $"Deleted profile '{name}'.";
    }

    [RelayCommand]
    private void ExportProfile()
    {
        var profile = _getCurrentProfile();
        var dlg = new SaveFileDialog
        {
            Filter = "JSON Files (*.json)|*.json",
            FileName = $"{profile.Name}.json"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                File.WriteAllText(dlg.FileName, _comp.ProfileStore.ExportProfileJson(profile));
                StatusNotice = $"Exported '{profile.Name}'.";
            }
            catch (Exception ex)
            {
                StatusNotice = $"Export failed: {ex.Message}";
            }
        }
    }

    [RelayCommand]
    private void ImportProfile()
    {
        var dlg = new OpenFileDialog { Filter = "JSON Files (*.json)|*.json" };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                var imported = _comp.ProfileStore.ImportProfileJson(File.ReadAllText(dlg.FileName));
                _applyProfile(imported);
                StatusNotice = $"Imported profile '{imported.Name}'.";
            }
            catch (Exception ex)
            {
                StatusNotice = $"Import failed: {ex.Message}";
            }
        }
    }
}
