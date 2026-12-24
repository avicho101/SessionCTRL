using System.Collections.Specialized;
using System.Windows.Controls;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

public partial class LogsView : UserControl
{
    private LogsViewModel? _vm;

    public LogsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    private void Attach()
    {
        if (DataContext is not LogsViewModel vm || ReferenceEquals(vm, _vm)) return;
        Detach();
        _vm = vm;
        vm.Rows.CollectionChanged += OnRowsChanged;
    }

    private void Detach()
    {
        if (_vm == null) return;
        _vm.Rows.CollectionChanged -= OnRowsChanged;
        _vm = null;
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_vm == null || !_vm.AutoScroll || e.Action != NotifyCollectionChangedAction.Add || LogList.Items.Count == 0) return;
        LogList.ScrollIntoView(LogList.Items[LogList.Items.Count - 1]);
    }
}
