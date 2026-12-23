using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using SessionCTRL.App.ViewModels;
using SessionCTRL.Core.Transfers;

namespace SessionCTRL.App.Views;

public partial class SmbCopyView : UserControl
{
    private SmbCopyViewModel? _vm;

    public SmbCopyView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    private void Attach()
    {
        if (DataContext is not SmbCopyViewModel vm || ReferenceEquals(vm, _vm)) return;
        Detach();
        _vm = vm;
        // PasswordBox contents never go through a binding: they are handed to the view model as they are typed,
        // and the boxes are cleared when the copy ends or the view goes away.
        SourcePasswordBox.Password = vm.SourcePassword;
        DestinationPasswordBox.Password = vm.DestinationPassword;
        vm.PasswordsCleared += OnPasswordsCleared;
    }

    private void Detach()
    {
        if (_vm == null) return;
        _vm.PasswordsCleared -= OnPasswordsCleared;
        _vm.ClearSecrets();
        _vm = null;
    }

    private void OnPasswordsCleared(object? sender, EventArgs e)
    {
        if (SourcePasswordBox.Password.Length > 0) SourcePasswordBox.Clear();
        if (DestinationPasswordBox.Password.Length > 0) DestinationPasswordBox.Clear();
    }

    private void OnSourcePasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.SourcePassword = SourcePasswordBox.Password;
    }

    private void OnDestinationPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.SetDestinationPassword(DestinationPasswordBox.Password);
    }

    // ------------------------------------------------------------------ destination path suggestions

    private void OnDestinationGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _vm?.SetDestinationFocus(true);
    }

    private void OnDestinationLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _vm?.SetDestinationFocus(false);
    }

    private void OnDestinationKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm == null) return;
        if (e.Key == Key.Escape && _vm.IsDestinationSuggestionsOpen)
        {
            _vm.DismissDestinationSuggestions();
            DestinationSuggestionList.SelectedIndex = -1;
            e.Handled = true;
            return;
        }
        if (!_vm.IsDestinationSuggestionsOpen || _vm.DestinationSuggestions.Count == 0) return;
        if (e.Key == Key.Down)
        {
            MoveDestinationSuggestion(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            MoveDestinationSuggestion(-1);
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Tab)
        {
            if (DestinationSuggestionList.SelectedItem is SmbSuggestion suggestion)
            {
                AcceptDestinationSuggestion(suggestion);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && _vm.DestinationSuggestions.Count == 1)
            {
                AcceptDestinationSuggestion(_vm.DestinationSuggestions[0]);
                e.Handled = true;
            }
        }
    }

    private void MoveDestinationSuggestion(int delta)
    {
        if (_vm == null) return;
        var count = _vm.DestinationSuggestions.Count;
        if (count == 0) return;
        var current = DestinationSuggestionList.SelectedIndex;
        var next = current < 0 ? (delta > 0 ? 0 : count - 1) : Math.Clamp(current + delta, 0, count - 1);
        DestinationSuggestionList.SelectedIndex = next;
        DestinationSuggestionList.ScrollIntoView(_vm.DestinationSuggestions[next]);
    }

    private void AcceptDestinationSuggestion(SmbSuggestion suggestion)
    {
        if (_vm == null) return;
        DestinationSuggestionList.SelectedIndex = -1;
        _vm.AcceptDestinationSuggestion(suggestion);
        DestinationPathBox.Focus();
        var box = DestinationPathBox;
        box.Dispatcher.BeginInvoke(new Action(() => box.CaretIndex = box.Text.Length), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnDestinationSuggestionMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm == null) return;
        if (e.OriginalSource is not DependencyObject source) return;
        var item = ItemsControl.ContainerFromElement(DestinationSuggestionList, source) as ListBoxItem;
        if (item?.DataContext is SmbSuggestion suggestion)
        {
            AcceptDestinationSuggestion(suggestion);
            e.Handled = true;
        }
    }

    /// <summary>"Recent" button next to each path field: recently used source/destination paths persisted in app_state.</summary>
    private void OnRecentMenu(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button || DataContext is not SmbCopyViewModel vm) return;
        var isSource = (button.Tag as string) == "source";
        menu.Items.Clear();
        var list = isSource ? vm.RecentSources : vm.RecentDestinations;
        if (list.Count == 0) menu.Items.Add(new MenuItem { Header = "No recent paths yet", IsEnabled = false });
        foreach (var path in list)
        {
            var value = path;
            var item = new MenuItem { Header = value, ToolTip = value };
            item.Click += (_, _) => { if (isSource) vm.SourcePath = value; else vm.DestinationPath = value; };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var clear = new MenuItem { Header = isSource ? "Clear recent sources" : "Clear recent destinations", IsEnabled = list.Count > 0 };
        clear.Click += (_, _) => vm.ClearRecentPaths(isSource);
        menu.Items.Add(clear);
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>"This PC" button next to each path field: a menu of local drives, common folders and a folder picker.</summary>
    private void OnThisPcMenu(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button || DataContext is not SmbCopyViewModel vm) return;
        var isSource = (button.Tag as string) == "source";
        menu.Items.Clear();

        var places = SmbCopyViewModel.LocalPlaces();
        foreach (var place in places)
        {
            var path = place.Path;
            var item = new MenuItem { Header = place.Label, InputGestureText = path, ToolTip = path };
            item.Click += (_, _) => { if (isSource) vm.SourcePath = path; else vm.DestinationPath = path; };
            menu.Items.Add(item);
        }
        if (places.Count == 0) menu.Items.Add(new MenuItem { Header = "No drives found", IsEnabled = false });
        menu.Items.Add(new Separator());
        var browse = new MenuItem { Header = "Browse this PC…" };
        browse.Click += (_, _) =>
        {
            if (isSource) vm.BrowseSourceFolderCommand.Execute(null);
            else vm.BrowseDestinationFolderCommand.Execute(null);
        };
        menu.Items.Add(browse);

        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
        e.Handled = true;
    }
}
