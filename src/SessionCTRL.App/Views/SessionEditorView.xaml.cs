using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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
        // action. The credential search field keeps Enter while its match list is open (it selects the match).
        var credentialListOpen = ReferenceEquals(Keyboard.FocusedElement, QuickCredentialBox) && vm.IsQuickCredentialPopupOpen;
        if (vm.IsMinimalCreation && e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None
            && Keyboard.FocusedElement is TextBox or PasswordBox && !credentialListOpen)
        {
            CommitFocusedText();
            vm.SaveAndConnectCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Esc cancels the editor (with the existing discard confirmation when changes were made), unless a
        // drop-down is open - then Esc belongs to the drop-down.
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None
            && Keyboard.FocusedElement is not ComboBoxItem
            && !(Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true })
            && !credentialListOpen)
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

    // ------------------------------------------------------------- searchable credential field

    private void OnQuickCredentialGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(() => { if (QuickCredentialBox.IsKeyboardFocusWithin) QuickCredentialBox.SelectAll(); }, DispatcherPriority.Input);
    }

    private void OnQuickCredentialLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (QuickCredentialBox.IsKeyboardFocusWithin) return;
            if (DataContext is SessionEditorViewModel vm && vm.IsQuickCreate) vm.RestoreQuickCredentialText();
        }, DispatcherPriority.Background);
    }

    private void OnQuickCredentialTextChanged(object sender, TextChangedEventArgs e)
    {
        if (DataContext is not SessionEditorViewModel vm || !vm.IsQuickCreate || !QuickCredentialBox.IsKeyboardFocused) return;
        QuickCredentialBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (!vm.IsQuickCredentialPopupOpen) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!vm.IsQuickCredentialPopupOpen) return;
            QuickCredentialList.SelectedIndex = vm.QuickCredentials.Count > 0 ? 0 : -1;
            if (QuickCredentialList.SelectedItem != null) QuickCredentialList.ScrollIntoView(QuickCredentialList.SelectedItem);
        }, DispatcherPriority.Input);
    }

    private void OnQuickCredentialDropClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SessionEditorViewModel vm) return;
        if (vm.IsQuickCredentialPopupOpen)
        {
            vm.RestoreQuickCredentialText();
            return;
        }
        vm.OpenQuickCredentialList();
        QuickCredentialBox.Focus();
        var selected = vm.QuickCredential != null && vm.QuickCredentials.Contains(vm.QuickCredential) ? vm.QuickCredential : null;
        QuickCredentialList.SelectedItem = selected ?? vm.QuickCredentials.FirstOrDefault();
        if (QuickCredentialList.SelectedItem != null) QuickCredentialList.ScrollIntoView(QuickCredentialList.SelectedItem);
    }

    private void OnQuickCredentialKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not SessionEditorViewModel vm) return;
        if (e.Key == Key.Down && vm.IsQuickCredentialPopupOpen)
        {
            MoveQuickCredentialSelection(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && vm.IsQuickCredentialPopupOpen)
        {
            MoveQuickCredentialSelection(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            vm.OpenQuickCredentialList();
            QuickCredentialList.SelectedItem = vm.QuickCredentials.FirstOrDefault();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && vm.IsQuickCredentialPopupOpen)
        {
            var pick = QuickCredentialList.SelectedItem as QuickCredentialOption ?? vm.QuickCredentials.FirstOrDefault();
            if (pick != null) CommitQuickCredential(vm, pick);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && vm.IsQuickCredentialPopupOpen)
        {
            vm.RestoreQuickCredentialText();
            e.Handled = true;
        }
    }

    private void MoveQuickCredentialSelection(int delta)
    {
        var count = QuickCredentialList.Items.Count;
        if (count == 0) return;
        var index = QuickCredentialList.SelectedIndex + delta;
        if (index < 0) index = count - 1;
        if (index >= count) index = 0;
        QuickCredentialList.SelectedIndex = index;
        if (QuickCredentialList.SelectedItem != null) QuickCredentialList.ScrollIntoView(QuickCredentialList.SelectedItem);
    }

    private void OnQuickCredentialListMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not SessionEditorViewModel vm) return;
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is QuickCredentialOption option)
        {
            CommitQuickCredential(vm, option);
            e.Handled = true;
        }
    }

    private void CommitQuickCredential(SessionEditorViewModel vm, QuickCredentialOption option)
    {
        vm.SelectQuickCredential(option);
        QuickCredentialList.SelectedItem = option;
        if (!QuickCredentialBox.IsKeyboardFocused) QuickCredentialBox.Focus();
        QuickCredentialBox.CaretIndex = QuickCredentialBox.Text.Length;
    }

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source != null)
        {
            if (source is T match) return match;
            source = VisualTreeHelper.GetParent(source);
        }
        return null;
    }
}
