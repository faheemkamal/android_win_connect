using System.Windows;
using System.Windows.Input;

namespace PhoneBridge.App.Views;

/// <summary>Always-on-top call card in the bottom-right corner of the screen.</summary>
public partial class CallWindow : Window
{
    private bool _placed;

    public CallWindow()
    {
        InitializeComponent();
        SizeChanged += (_, _) => { if (!_placed) PlaceAtCorner(); };
    }

    public void ShowAtCorner()
    {
        if (!IsVisible)
        {
            _placed = false;
            Show();
        }
        PlaceAtCorner();
    }

    private void PlaceAtCorner()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 16;
        Top = area.Bottom - ActualHeight - 16;
        _placed = ActualHeight > 0;
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            _placed = true; // the user moved it; stop snapping back
            DragMove();
        }
    }
}
