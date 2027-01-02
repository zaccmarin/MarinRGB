using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MarinRGB.Abstractions.Manifests;
using MarinRGB.Abstractions.Models;

namespace MarinRGB.App.ViewModels;

public sealed partial class ModuleControlItemViewModel : ObservableObject
{
    public ModuleControlDescriptor Descriptor { get; }
    private readonly Action<string, string> _onChanged;
    private readonly Func<string, Task> _onActionAsync;

    [ObservableProperty] private string _value;
    [ObservableProperty] private double _numericValue;
    [ObservableProperty] private bool _boolValue;

    public bool IsSlider => Descriptor.Kind == ControlKind.Slider;
    public bool IsSelect => Descriptor.Kind == ControlKind.Select;
    public bool IsToggle => Descriptor.Kind == ControlKind.Toggle;
    public bool IsNumeric => Descriptor.Kind == ControlKind.Numeric;
    public bool IsAction => Descriptor.Kind == ControlKind.ActionButton;
    public bool ShowHeaderLabel => !IsAction;
    public string FormattedValue => Descriptor.Unit is { Length: > 0 } u ? $"{NumericValue:0} {u}" : $"{NumericValue:0}";

    public ModuleControlItemViewModel(
        ModuleControlDescriptor descriptor,
        string initialValue,
        Action<string, string> onChanged,
        Func<string, Task> onActionAsync)
    {
        Descriptor = descriptor;
        _onChanged = onChanged;
        _onActionAsync = onActionAsync;
        _value = initialValue ?? string.Empty;
        var parsedNum = double.TryParse(initialValue, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)
            ? Math.Clamp(d, descriptor.Min, descriptor.Max)
            : descriptor.Min;
        _numericValue = parsedNum;
        _boolValue = bool.TryParse(initialValue, out var b) && b;
    }

    partial void OnValueChanged(string value)
    {
        if (value is null) return;
        _onChanged(Descriptor.Key, value);
    }

    partial void OnNumericValueChanged(double value)
    {
        if (!double.IsFinite(value))
        {
            NumericValue = Descriptor.Min;
            return;
        }

        var clamped = Math.Clamp(value, Descriptor.Min, Descriptor.Max);
        if (Math.Abs(clamped - value) > 1e-9)
        {
            NumericValue = clamped;
            return;
        }

        OnPropertyChanged(nameof(FormattedValue));
        var formatted = Descriptor.Step >= 1.0
            ? ((int)Math.Round(clamped)).ToString(CultureInfo.InvariantCulture)
            : clamped.ToString("0.##", CultureInfo.InvariantCulture);
        _onChanged(Descriptor.Key, formatted);
    }

    partial void OnBoolValueChanged(bool value) => _onChanged(Descriptor.Key, value.ToString());

    [RelayCommand]
    private Task TriggerActionAsync() => _onActionAsync(Descriptor.Key);
}
