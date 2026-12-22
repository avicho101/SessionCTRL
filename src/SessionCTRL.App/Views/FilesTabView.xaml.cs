using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SessionCTRL.App.ViewModels;
using SessionCTRL.Core.Settings;

namespace SessionCTRL.App.Views;

public partial class FilesTabView : UserControl
{
    private const string LocalFormat = "SessionCTRL.LocalEntries";
    private const string RemoteFormat = "SessionCTRL.RemoteEntries";
    private Point _dragStart;
    private bool _maybeDrag;
    private FilesTabViewModel? _hooked;
    private FilesTabViewModel? _vm;

    public FilesTabView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachVm();
        AttachVm();
        ConflictBox.ItemsSource = new[]
        {
            new SettingOption(null, "Use default setting"),
            new SettingOption(ConflictPolicy.Ask, "Ask me"),
            new SettingOption(ConflictPolicy.Overwrite, "Overwrite"),
            new SettingOption(ConflictPolicy.OverwriteIfNewer, "Overwrite if newer"),
            new SettingOption(ConflictPolicy.Skip, "Skip"),
            new SettingOption(ConflictPolicy.Rename, "Keep both (rename)"),
        };
        ConflictBox.DisplayMemberPath = nameof(SettingOption.Label);
        ConflictBox.SelectedIndex = 0;
    }

    private FilesTabViewModel? Vm => DataContext as FilesTabViewModel;

    private void AttachVm()
    {
        var vm = DataContext as FilesTabViewModel;
        if (ReferenceEquals(vm, _hooked)) { _vm = vm; return; }
        if (_hooked != null) _hooked.PropertyChanged -= OnVmPropertyChanged;
        _hooked = vm;
        _vm = vm;
        if (_hooked != null) _hooked.PropertyChanged += OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FilesTabViewModel.IsRemoteSearchOpen) && _vm?.IsRemoteSearchOpen == true)
            Dispatcher.BeginInvoke(() => { RemoteSearchBox.Focus(); RemoteSearchBox.SelectAll(); }, DispatcherPriority.Input);
    }

    // ---- recursive remote search ----

    private void OnRemoteSearchKey(object sender, KeyEventArgs e)
    {
        if (_vm == null) return;
        if (e.Key == Key.Enter)
        {
            if (_vm.CanRunRemoteSearch) _vm.RunRemoteSearchCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.CloseRemoteSearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnRemoteSearchResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm != null && RemoteSearchResultsList.SelectedItem is RemoteSearchHit hit) _vm.OpenRemoteSearchResultCommand.Execute(hit);
    }

    private void OnRemoteSearchMenuOpen(object sender, RoutedEventArgs e)
    {
        if (_vm != null && RemoteSearchResultsList.SelectedItem is RemoteSearchHit hit) _vm.OpenRemoteSearchResultCommand.Execute(hit);
    }

    private void OnRemoteSearchResultKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && RemoteSearchResultsList.SelectedItem is RemoteSearchHit hit) { _vm?.OpenRemoteSearchResultCommand.Execute(hit); e.Handled = true; }
        else if (e.Key == Key.Escape) { _vm?.CloseRemoteSearchCommand.Execute(null); e.Handled = true; }
    }

    private void OnConflictChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Vm != null && ConflictBox.SelectedItem is SettingOption o) Vm.ConflictOverride = (ConflictPolicy?)o.Value;
    }

    private void OnLocalSelection(object sender, SelectionChangedEventArgs e) { if (Vm != null) Vm.SelectedLocal = LocalList.SelectedItems.Cast<LocalEntry>().ToList(); }
    private void OnRemoteSelection(object sender, SelectionChangedEventArgs e) { if (Vm != null) Vm.SelectedRemote = RemoteList.SelectedItems.Cast<RemoteRow>().ToList(); }

    private void OnLocalDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnder<ListViewItem>(e.OriginalSource) != null && LocalList.SelectedItem is LocalEntry le) Vm?.OpenLocal(le);
    }

    private void OnRemoteDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnder<ListViewItem>(e.OriginalSource) != null && RemoteList.SelectedItem is RemoteRow r) Vm?.OpenRemote(r);
    }

    private void OnLocalKey(object sender, KeyEventArgs e)
    {
        if (Vm == null) return;
        switch (e.Key)
        {
            case Key.Enter when LocalList.SelectedItem is LocalEntry le: Vm.OpenLocal(le); e.Handled = true; break;
            case Key.Back: Vm.LocalUpCommand.Execute(null); e.Handled = true; break;
            case Key.Delete: Vm.LocalDeleteCommand.Execute(null); e.Handled = true; break;
            case Key.F5: Vm.LocalRefreshCommand.Execute(null); e.Handled = true; break;
        }
    }

    private void OnRemoteKey(object sender, KeyEventArgs e)
    {
        if (Vm == null) return;
        switch (e.Key)
        {
            case Key.Enter when RemoteList.SelectedItem is RemoteRow r: Vm.OpenRemote(r); e.Handled = true; break;
            case Key.Back: Vm.RemoteUpCommand.Execute(null); e.Handled = true; break;
            case Key.Delete: Vm.RemoteDeleteCommand.Execute(null); e.Handled = true; break;
            case Key.F2: Vm.RemoteRenameCommand.Execute(null); e.Handled = true; break;
            case Key.F5: Vm.RemoteRefreshCommand.Execute(null); e.Handled = true; break;
        }
    }

    private void OnLocalPathKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { Vm?.LocalGoCommand.Execute(null); e.Handled = true; } }
    private void OnRemotePathKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { Vm?.RemoteGoCommand.Execute(null); e.Handled = true; } }

    // ---------------- drag and drop ----------------

    private void OnDragStart(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(null);
        _maybeDrag = ItemUnder<ListViewItem>(e.OriginalSource) != null;
    }

    private void OnDragMove(object sender, MouseEventArgs e)
    {
        if (!_maybeDrag || e.LeftButton != MouseButtonState.Pressed || Vm == null) return;
        var p = e.GetPosition(null);
        if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _maybeDrag = false;
        if (sender == LocalList)
        {
            var items = LocalList.SelectedItems.Cast<LocalEntry>().Where(x => !x.IsParent && !x.IsDrive).ToList();
            if (items.Count == 0) return;
            var data = new DataObject(LocalFormat, items);
            var files = new System.Collections.Specialized.StringCollection();
            files.AddRange(items.Select(i => i.FullPath).ToArray());
            data.SetFileDropList(files);
            DragDrop.DoDragDrop(LocalList, data, DragDropEffects.Copy);
        }
        else
        {
            var items = RemoteList.SelectedItems.Cast<RemoteRow>().Where(x => !x.IsParent).ToList();
            if (items.Count == 0) return;
            DragDrop.DoDragDrop(RemoteList, new DataObject(RemoteFormat, items), DragDropEffects.Copy);
        }
    }

    private void OnDragOverRemote(object sender, DragEventArgs e)
    {
        e.Effects = Vm?.IsConnected == true && (e.Data.GetDataPresent(LocalFormat) || e.Data.GetDataPresent(DataFormats.FileDrop)) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDragOverLocal(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(RemoteFormat) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnRemoteDrop(object sender, DragEventArgs e)
    {
        if (Vm == null) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) Vm.Upload(files);
        e.Handled = true;
    }

    private void OnLocalDrop(object sender, DragEventArgs e)
    {
        if (Vm == null) return;
        if (e.Data.GetData(RemoteFormat) is List<RemoteRow> rows) Vm.Download(rows);
        e.Handled = true;
    }

    private static T? ItemUnder<T>(object source) where T : DependencyObject
    {
        var d = source as DependencyObject;
        while (d != null && d is not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }
}
