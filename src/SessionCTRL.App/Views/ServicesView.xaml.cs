using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

public partial class ServicesView : UserControl
{
    public ServicesView() { InitializeComponent(); }

    private ServicesViewModel? Vm => DataContext as ServicesViewModel;

    /// <summary>Right-clicking a row selects it first so the context menu's Start/Stop/Restart target that service.</summary>
    private void OnServiceRightClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        var item = FindAncestor<ListViewItem>(source);
        if (item != null) item.IsSelected = true;
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match) return match;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private void OnServiceStart(object sender, RoutedEventArgs e) { if (Vm?.StartSelectedCommand.CanExecute(null) == true) Vm.StartSelectedCommand.Execute(null); }
    private void OnServiceStop(object sender, RoutedEventArgs e) { if (Vm?.StopSelectedCommand.CanExecute(null) == true) Vm.StopSelectedCommand.Execute(null); }
    private void OnServiceRestart(object sender, RoutedEventArgs e) { if (Vm?.RestartSelectedCommand.CanExecute(null) == true) Vm.RestartSelectedCommand.Execute(null); }
    private void OnServiceRefresh(object sender, RoutedEventArgs e) { if (Vm != null) _ = Vm.Refresh(); }
}
