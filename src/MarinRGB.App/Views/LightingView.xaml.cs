using System.Windows;
using System.Windows.Controls;
using MarinRGB.App.ViewModels;

namespace MarinRGB.App.Views;

public partial class LightingView : UserControl
{
    public LightingView()
    {
        InitializeComponent();
    }

    private void OnColorInputLostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is LightingViewModel vm)
        {
            vm.NormalizeColorInputs();
        }
    }
}
