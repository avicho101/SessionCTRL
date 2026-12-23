using System.Windows;
using System.Windows.Controls;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

public partial class AdSettingsView : UserControl
{
    public AdSettingsView() => InitializeComponent();

    private void Pwd_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is AdSettingsViewModel vm) vm.Password = Pwd.Password;
    }
}
