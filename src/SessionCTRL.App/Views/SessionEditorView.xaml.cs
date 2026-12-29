using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

public partial class SessionEditorView : UserControl
{
    private SessionEditorViewModel? _vm;

    public SessionEditorView()
    {
        InitializeComponent();
        Loaded += (_, _) => FocusInitialField();
        DataContextChanged += (_, _) => Attach(DataContext as SessionEditorViewModel);
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void Attach(SessionEditorViewModel? vm)
    {
        if (_vm == vm) return;
        if (_vm != null) _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _vm = vm;
        if (vm != null) vm.PropertyChanged += OnViewModelPropertyChanged;
        if (IsLoaded) FocusInitialField();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SessionEditorViewModel.IsAdvanced)) FocusInitialField();
    }

    /// <summary>Quick create starts on the Host box (the only required field); the full editor starts on Name as before.</summary>
    private void FocusInitialField() => Dispatcher.BeginInvoke(() =>
    {
        var vm = _vm ?? DataContext as SessionEditorViewModel;
        if (vm == null || !IsVisible) return;
        if (vm.IsMinimalCreation) HostBox.Focus();
        else FullNameBox.Focus();
    }, DispatcherPriority.Input);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not SessionEditorViewModel vm) return;

        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            // Commit the focused text box before saving.
            CommitFocusedText();
            vm.SaveCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Quick create: Enter in any quick field (including the password box) is the primary "Save and connect"
        // action. Buttons and open combo boxes keep their own Enter behaviour (keyboard navigation / selecting an item).
        if (vm.IsMinimalCreation && e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None
            && Keyboard.FocusedElement is TextBox or PasswordBox)
        {
            CommitFocusedText();
            vm.SaveAndConnectCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Esc cancels the editor (with the existing discard confirmation when changes were made), unless a
        // drop-down is open — then Esc belongs to the drop-down.
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None
            && Keyboard.FocusedElement is not ComboBoxItem
            && !(Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }))
        {
            vm.CancelCommand.Execute(null);
            e.Handled = true;
        }
    }

    private static void CommitFocusedText()
    {
        if (Keyboard.FocusedElement is TextBox box) box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }

    private void OnQuickPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SessionEditorViewModel vm && sender is PasswordBox box)
            vm.SetQuickPassword(box.Password);
    }
}
