using System.Windows.Controls;
using System.Windows.Input;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

public partial class AdIssuesView : UserControl
{
    public AdIssuesView() => InitializeComponent();

    /// <summary>Double-click a row = open that user in Account lookup.</summary>
    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Grid.SelectedItem is IssueRow row && DataContext is IssuesViewModel vm) vm.OpenCommand.Execute(row);
    }
}
