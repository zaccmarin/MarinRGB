using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MarinRGB.App.Controls;

/// <summary>
/// Unobtrusive contextual help popover explaining what a setting controls,
/// why a user might change it, and a sensible starting point.
/// </summary>
public partial class HelpHint : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(HelpHint), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SummaryProperty = DependencyProperty.Register(
        nameof(Summary), typeof(string), typeof(HelpHint), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty WhyItMattersProperty = DependencyProperty.Register(
        nameof(WhyItMatters), typeof(string), typeof(HelpHint), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty TipProperty = DependencyProperty.Register(
        nameof(Tip), typeof(string), typeof(HelpHint), new PropertyMetadata(string.Empty));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Summary
    {
        get => (string)GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }

    public string WhyItMatters
    {
        get => (string)GetValue(WhyItMattersProperty);
        set => SetValue(WhyItMattersProperty, value);
    }

    public string Tip
    {
        get => (string)GetValue(TipProperty);
        set => SetValue(TipProperty, value);
    }

    public HelpHint()
    {
        InitializeComponent();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && HelpPopup.IsOpen)
            {
                HelpPopup.IsOpen = false;
                e.Handled = true;
            }
        };
    }
}
