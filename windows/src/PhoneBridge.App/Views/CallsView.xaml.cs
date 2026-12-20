using System.Windows.Controls;

namespace PhoneBridge.App.Views;

public partial class CallsView : UserControl
{
    public CallsView()
    {
        InitializeComponent();
        Loaded += (_, _) => NumberBox.Focus();
    }
}
