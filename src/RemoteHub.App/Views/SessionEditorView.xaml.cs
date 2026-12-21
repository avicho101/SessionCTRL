using System.Windows.Controls;
using System.Windows.Input;
using RemoteHub.App.ViewModels;

namespace RemoteHub.App.Views;

public partial class SessionEditorView : UserControl
{
    public SessionEditorView()
    {
        InitializeComponent();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control && DataContext is SessionEditorViewModel vm)
            {
                // Commit the focused text box before saving.
                (Keyboard.FocusedElement as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                vm.SaveCommand.Execute(null);
                e.Handled = true;
            }
        };
    }
}
