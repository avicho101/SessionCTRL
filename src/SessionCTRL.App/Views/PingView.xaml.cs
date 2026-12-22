using System.Windows.Controls;
using System.Windows.Input;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

public partial class PingView : UserControl
{
    public PingView() { InitializeComponent(); }

    private void OnAddHostKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (DataContext is PingViewModel vm && vm.AddHostCommand.CanExecute(null))
        {
            vm.AddHostCommand.Execute(null);
            e.Handled = true;
        }
    }
}
