using System.Windows.Controls;
using System.Windows.Input;
using ADUserStatus.Core.Models;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

public partial class AdLookupView : UserControl
{
    public AdLookupView()
    {
        InitializeComponent();
        Loaded += (_, _) => SearchBox.Focus();
    }

    private LookupViewModel? Vm => DataContext as LookupViewModel;

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                if (Vm?.SearchCommand.CanExecute(null) == true) Vm.SearchCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Down when Vm?.ShowSuggestions == true && SuggestionList.Items.Count > 0:
                SuggestionList.Focus();
                (SuggestionList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
                e.Handled = true;
                break;
            case Key.Escape:
                Vm?.CloseSuggestionsCommand.Execute(null);
                break;
        }
    }

    private void SuggestionList_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (SuggestionList.SelectedItem is UserSearchResult r) Vm?.PickSuggestion(r);
    }

    private void SuggestionList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (SuggestionList.SelectedItem is UserSearchResult r) Vm?.PickSuggestion(r);
            else if (SuggestionList.Items.Count > 0) Vm?.PickSuggestion((UserSearchResult)SuggestionList.Items[0]);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Vm?.CloseSuggestionsCommand.Execute(null);
            SearchBox.Focus();
        }
    }
}
