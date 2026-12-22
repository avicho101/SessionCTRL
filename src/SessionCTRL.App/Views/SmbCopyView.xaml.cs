using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using SessionCTRL.App.ViewModels;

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
        if (_vm != null) _vm.DestinationPassword = DestinationPasswordBox.Password;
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
