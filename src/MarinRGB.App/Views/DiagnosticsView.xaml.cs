using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MarinRGB.App.Views;

public partial class DiagnosticsView : UserControl
{
    public DiagnosticsView()
    {
        InitializeComponent();
    }

    private void OnLogListPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var innerScroll = FindScrollViewer(LogListBox);
        if (innerScroll is null ||
            innerScroll.ScrollableHeight <= 0 ||
            (e.Delta > 0 && innerScroll.VerticalOffset <= 0) ||
            (e.Delta < 0 && innerScroll.VerticalOffset >= innerScroll.ScrollableHeight))
        {
            e.Handled = true;
            var forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = sender
            };
            OuterScrollViewer.RaiseEvent(forwarded);
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }
        return null;
    }
}
