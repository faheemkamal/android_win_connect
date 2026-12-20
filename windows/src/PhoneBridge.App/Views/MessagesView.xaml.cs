using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PhoneBridge.App.ViewModels;

namespace PhoneBridge.App.Views;

public partial class MessagesView : UserControl
{
    private MessagesViewModel? _viewModel;

    public MessagesView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null) _viewModel.Messages.CollectionChanged -= ScrollToEnd;
        _viewModel = DataContext as MessagesViewModel;
        if (_viewModel is not null) _viewModel.Messages.CollectionChanged += ScrollToEnd;
    }

    private void ScrollToEnd(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (MessageList.Items.Count > 0)
            Dispatcher.BeginInvoke(() => MessageList.ScrollIntoView(MessageList.Items[^1]));
    }

    /// <summary>Enter sends; Shift+Enter inserts a new line.</summary>
    private void OnComposeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Return || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        if (_viewModel?.SendCommand.CanExecute(null) == true) _viewModel.SendCommand.Execute(null);
    }
}
