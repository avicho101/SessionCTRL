using System.Windows;
using System.Windows.Input;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

public partial class SyncWindow : Window
{
    public SyncWindow()
    {
        InitializeComponent();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && DataContext is SyncViewModel vm && !vm.IsBusy)
            {
                vm.CloseCommand.Execute(null);
                e.Handled = true;
            }
        };
        Closed += (_, _) => (DataContext as SyncViewModel)?.CancelCommand.Execute(null);
    }
}
