using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

public partial class VaultView : UserControl
{
    private VaultViewModel? _vm;

    public VaultView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) => Attach();
    }

    private void Attach()
    {
        _vm = DataContext as VaultViewModel;
    }

    private VaultViewModel? Vm => _vm ?? DataContext as VaultViewModel;

    private void OnCredentialSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender)) return;
        if (Vm == null) return;
        Vm.SetSelectedCredentials(CredentialList.SelectedItems.OfType<CredentialRow>());
    }

    private void OnCredentialDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindAncestor<Button>(d) != null) return;
        if (Vm?.SelectedCredential is { } c) Vm.EditCredentialCommand.Execute(c);
    }

    private void OnCredentialKey(object sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (e.Key == Key.F && ctrl) { CredentialSearchBox.Focus(); CredentialSearchBox.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.C && ctrl && shift) { vm.CopyUsernameCommand.Execute(vm.SelectedCredential); e.Handled = true; }
        else if (e.Key == Key.C && ctrl) { vm.CopyPasswordCommand.Execute(vm.SelectedCredential); e.Handled = true; }
        else if (e.Key == Key.Enter && vm.SelectedCredential is { } c) { vm.EditCredentialCommand.Execute(c); e.Handled = true; }
        else if (e.Key == Key.Delete) { vm.DeleteSelectedCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.Escape && !string.IsNullOrEmpty(vm.CredentialFilter)) { vm.CredentialFilter = ""; e.Handled = true; }
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = System.Windows.Media.VisualTreeHelper.GetParent(d);
        }
        return null;
    }
}
