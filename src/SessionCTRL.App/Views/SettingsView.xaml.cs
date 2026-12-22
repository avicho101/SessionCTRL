using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SessionCTRL.App.Services;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is SettingsViewModel o) o.PropertyChanged -= OnVmChanged;
            if (e.NewValue is SettingsViewModel n) { n.PropertyChanged += OnVmChanged; UpdateNoResults(); }
        };
    }

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.Search) or nameof(SettingsViewModel.VisibleSections)) UpdateNoResults();
        if (e.PropertyName == nameof(SettingsViewModel.SelectedSection)) Scroller.ScrollToTop();
    }

    private void UpdateNoResults()
    {
        if (DataContext is not SettingsViewModel vm) return;
        var none = vm.IsSearching && !vm.VisibleSections.Any() && !vm.Shortcuts.Any(s => s.IsVisible);
        NoResults.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Captures the next key combination while a shortcut row is recording.</summary>
    private void OnRecordKey(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ShortcutRow row } || !row.IsRecording || DataContext is not SettingsViewModel vm) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) { e.Handled = true; return; }
        e.Handled = true;
        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None) { row.IsRecording = false; return; }
        var gesture = GestureText.Format(Keyboard.Modifiers, key);
        if (gesture == null) { row.Error = "That key can't be used as a shortcut."; return; }
        vm.SetGesture(row, gesture);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; return; }
        base.OnPreviewKeyDown(e);
    }
}
