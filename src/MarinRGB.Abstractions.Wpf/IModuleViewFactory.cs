using System.Windows;

namespace MarinRGB.Abstractions.Wpf;

/// <summary>
/// Optional Tier-2 WPF UI escape hatch for future modules that need bespoke UX
/// (such as per-key matrix painters or calibration wizards) beyond declarative ModuleControlDescriptor items.
/// </summary>
public interface IModuleViewFactory
{
    string ModuleId { get; }
    bool CanCreateView(string deviceId);
    FrameworkElement? CreateSettingsView(string deviceId);
}
