using System.Windows;
using System.Windows.Controls;

namespace WorkflowBoard;

public partial class SpendRingView : UserControl
{
    public static readonly DependencyProperty ShowCaptionProperty =
        DependencyProperty.Register(nameof(ShowCaption), typeof(bool), typeof(SpendRingView), new PropertyMetadata(true));

    public bool ShowCaption
    {
        get => (bool)GetValue(ShowCaptionProperty);
        set => SetValue(ShowCaptionProperty, value);
    }

    public SpendRingView()
    {
        InitializeComponent();
    }
}
