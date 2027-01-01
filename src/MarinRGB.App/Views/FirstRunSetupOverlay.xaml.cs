using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MarinRGB.App.ViewModels;

namespace MarinRGB.App.Views;

public partial class FirstRunSetupOverlay : UserControl
{
    public FirstRunSetupOverlay()
    {
        InitializeComponent();
        IsVisibleChanged += OnOverlayVisibleChanged;
        PreviewKeyDown += OnOverlayPreviewKeyDown;
    }

    private void OnOverlayVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Dispatcher.BeginInvoke(() =>
            {
                ModalDialogBorder.Focus();
                Keyboard.Focus(ModalDialogBorder);
            });
        }
    }

    private void OnOverlayPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is FirstRunViewModel vm && vm.IsVisible)
        {
            vm.SkipCommand.Execute(null);
            e.Handled = true;
        }
    }
}
