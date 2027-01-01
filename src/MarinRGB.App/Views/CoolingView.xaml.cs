using System.Windows.Controls;
using MarinRGB.App.ViewModels;

namespace MarinRGB.App.Views;

public partial class CoolingView : UserControl
{
    public CoolingView()
    {
        InitializeComponent();
        CurveEditor.CurveChanged += () =>
        {
            if (DataContext is CoolingViewModel vm)
            {
                vm.CommitCurvePoints();
            }
        };
    }
}
