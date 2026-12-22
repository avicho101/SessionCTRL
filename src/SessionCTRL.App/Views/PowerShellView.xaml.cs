using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

public partial class PowerShellView : UserControl
{
    private PowerShellViewModel? _vm;

    public PowerShellView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => FocusInput();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm != null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = DataContext as PowerShellViewModel;
        if (_vm != null) _vm.PropertyChanged += OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PowerShellViewModel.SelectedSession)) Dispatcher.BeginInvoke(FocusInput, DispatcherPriority.Input);
    }

    private void FocusInput()
    {
        if (!IsVisible) return;
        InputBox.Focus();
        InputBox.CaretIndex = InputBox.Text?.Length ?? 0;
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not PowerShellViewModel vm) return;
        var session = vm.SelectedSession;
        if (e.Key == Key.Enter)
        {
            vm.SubmitInput();
            e.Handled = true;
        }
        else if (e.Key == Key.Up && session != null && (Keyboard.Modifiers & ModifierKeys.Shift) == 0 && (InputBox.CaretIndex == 0 || string.IsNullOrEmpty(session.Input)))
        {
            session.PreviousCommand();
            InputBox.CaretIndex = InputBox.Text?.Length ?? 0;
            e.Handled = true;
        }
        else if (e.Key == Key.Down && session != null && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            session.NextCommand();
            InputBox.CaretIndex = InputBox.Text?.Length ?? 0;
            e.Handled = true;
        }
    }

    private void OnOutputChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox box && box.IsLoaded) box.ScrollToEnd();
    }
}
