using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

public partial class ArchiveManagerView : UserControl
{
    private ArchiveManagerViewModel? _vm;

    public ArchiveManagerView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm != null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = DataContext as ArchiveManagerViewModel;
        if (_vm != null) _vm.PropertyChanged += OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm == null) return;
        if (e.PropertyName == nameof(ArchiveManagerViewModel.IsExtractOpen) && _vm.IsExtractOpen)
        {
            ExtractPasswordBox.Clear();
            Dispatcher.BeginInvoke(() => ExtractPasswordBox.Focus());
        }
        else if (e.PropertyName == nameof(ArchiveManagerViewModel.IsCreateOpen) && _vm.IsCreateOpen)
        {
            CreatePasswordBox.Clear();
            CreatePasswordConfirmBox.Clear();
        }
        else if (e.PropertyName == nameof(ArchiveManagerViewModel.IsPasswordOpen) && _vm.IsPasswordOpen)
        {
            PasswordPromptBox.Clear();
            Dispatcher.BeginInvoke(() => PasswordPromptBox.Focus());
        }
        else if (e.PropertyName == nameof(ArchiveManagerViewModel.Entries) || e.PropertyName == nameof(ArchiveManagerViewModel.HasArchive))
        {
            if (EntryList != null) EntryList.SelectedItems.Clear();
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _vm?.SetSelection(EntryList.SelectedItems.OfType<ArchiveEntryRow>());
    }

    private void OnEntryDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm == null) return;
        // Only react to a double-click on an actual row (not on the header or empty space).
        var source = e.OriginalSource as DependencyObject;
        while (source != null && source is not ListViewItem) source = System.Windows.Media.VisualTreeHelper.GetParent(source);
        if (source is ListViewItem { DataContext: ArchiveEntryRow row })
            _vm.OpenEntryCommand.Execute(row);
    }

    private void OnEntryKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm == null) return;
        if (e.Key == Key.Enter && EntryList.SelectedItem is ArchiveEntryRow row)
        {
            _vm.OpenEntryCommand.Execute(row);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && _vm.HasSelection)
        {
            _vm.DeleteSelectedCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.F2 && _vm.HasSelection)
        {
            _vm.RenameSelectedCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnCreatePasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.CreatePassword = CreatePasswordBox.Password;
    }

    private void OnCreatePasswordConfirmChanged(object sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.CreatePasswordConfirm = CreatePasswordConfirmBox.Password;
    }

    private void OnExtractPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.ExtractPassword = ExtractPasswordBox.Password;
    }

    private void OnPasswordPromptChanged(object sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.PasswordPromptText = PasswordPromptBox.Password;
    }

    private void OnPasswordPromptKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm != null)
        {
            _vm.SubmitPasswordCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (_vm == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            _ = _vm.HandleDropAsync(paths);
            e.Handled = true;
        }
    }
}
