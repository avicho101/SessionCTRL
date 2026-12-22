using System.Windows.Controls;
using System.Windows.Input;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

public partial class VaultView : UserControl
{
    public VaultView() { InitializeComponent(); }

    private VaultViewModel? Vm => DataContext as VaultViewModel;

    private void OnCredentialDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Vm?.SelectedCredential is { } c) Vm.EditCredentialCommand.Execute(c);
    }

    private void OnCredentialKey(object sender, KeyEventArgs e)
    {
        if (Vm?.SelectedCredential is not { } c) return;
        if (e.Key == Key.Enter) { Vm.EditCredentialCommand.Execute(c); e.Handled = true; }
        else if (e.Key == Key.Delete) { Vm.DeleteCredentialCommand.Execute(c); e.Handled = true; }
    }
}
