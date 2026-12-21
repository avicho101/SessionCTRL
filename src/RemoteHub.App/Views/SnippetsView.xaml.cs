using System.Windows.Controls;
using System.Windows.Input;
using RemoteHub.App.ViewModels;

namespace RemoteHub.App.Views;

public partial class SnippetsView : UserControl
{
    public SnippetsView() { InitializeComponent(); }

    private void OnListKey(object sender, KeyEventArgs e)
    {
        if (DataContext is not SnippetsViewModel vm || vm.Selected == null) return;
        if (e.Key == Key.Enter) { vm.RunCommand.Execute(vm.Selected); e.Handled = true; }
        else if (e.Key == Key.Delete) { vm.DeleteCommand.Execute(null); e.Handled = true; }
    }
}
