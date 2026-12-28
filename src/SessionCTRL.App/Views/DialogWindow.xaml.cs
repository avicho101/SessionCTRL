using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SessionCTRL.App.Services;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

/// <summary>
/// Owned, borderless dialog window. A real window (not an in-window overlay) so it appears above
/// embedded terminals and remote desktops, which are native child windows.
/// </summary>
public partial class DialogWindow : Window
{
    public DialogWindow()
    {
        InitializeComponent();
        AddHandler(Button.ClickEvent, new RoutedEventHandler(OnButtonClick));
        PreviewKeyDown += OnPreviewKeyDown;
        TitleBar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        Closed += (_, _) => { foreach (var b in Find<PasswordBox>(this)) b.Clear(); };
        Loaded += (_, _) => { HookCredentialPasswordFields(); MoveFocus(new TraversalRequest(FocusNavigationDirection.First)); };
    }

    private void HookCredentialPasswordFields()
    {
        if (DataContext is PingProxyDialog ping)
        {
            var pingBox = Find<PasswordBox>(this).FirstOrDefault(b => b.Name == "PingProxyPassword");
            if (pingBox != null && !string.IsNullOrEmpty(ping.InitialPassword)) pingBox.Password = ping.InitialPassword;
            return;
        }
        if (DataContext is not CredentialDialog dialog) return;
        var secret = Find<PasswordBox>(this).FirstOrDefault(b => b.Name == "Secret");
        var text = Find<TextBox>(this).FirstOrDefault(t => t.Name == "SecretText");
        if (secret != null) secret.PasswordChanged += (_, _) => dialog.UpdatePasswordStrength(secret.Password);
        if (text != null) text.TextChanged += (_, _) => { if (text.IsVisible) dialog.UpdatePasswordStrength(text.Text); };
        if (secret != null && !string.IsNullOrEmpty(dialog.InitialPassword))
        {
            secret.Password = dialog.InitialPassword;
            if (text != null) text.Text = dialog.InitialPassword;
            dialog.UpdatePasswordStrength(dialog.InitialPassword);
        }
    }

    public double MaxContentHeight => SystemParameters.WorkArea.Height * 0.8;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is DialogBase d)
        {
            d.Cancel();
            e.Handled = true;
        }
    }

    private void OnButtonClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button button) return;
        if (button.Tag is "ToggleReveal")
        {
            ToggleCredentialReveal(button);
            e.Handled = true;
            return;
        }
        if (button.Tag is "GeneratePassword" or "CopyPassword")
        {
            HandleCredentialSecretButton(button.Tag as string ?? "", button);
            e.Handled = true;
            return;
        }
        if (button.Tag is not "Accept") return;
        if (DataContext is CredentialDialog)
        {
            var visible = Find<PasswordBox>(this).FirstOrDefault(b => b.Name == "Secret");
            var text = Find<TextBox>(this).FirstOrDefault(t => t.Name == "SecretText");
            if (visible != null && text is { IsVisible: true }) visible.Password = text.Text;
        }
        var boxes = Find<PasswordBox>(this).ToList();
        string Get(string name) => boxes.FirstOrDefault(b => b.Name == name && b.IsVisible)?.Password ?? "";
        switch (DataContext)
        {
            case SecretDialog s: s.Accept(Get("Secret"), Get("Confirm")); break;
            case ExportDialog x: x.Accept(Get("Secret"), Get("Confirm")); break;
            case ExportAllDialog xa: xa.Accept(Get("Secret"), Get("Confirm")); break;
            case CredentialDialog c: c.Accept(Get("Secret")); break;
            case KeePassImportDialog k: k.Accept(Get("KeePassPassword")); break;
            case KeePassSyncDialog k: k.Accept(Get("KeePassSyncPassword")); break;
            case PingProxyDialog p: p.Accept(Get("PingProxyPassword")); break;
            case KeyboardInteractiveDialog k: k.Accept(k.Echo ? k.Text : Get("Secret")); break;
            case MultiPromptDialog m:
                m.Accept(boxes.Where(b => b.Tag is PromptField { IsSecret: true }).ToDictionary(b => (PromptField)b.Tag, b => b.Password));
                break;
        }
        e.Handled = true;
    }

    private void ToggleCredentialReveal(Button button)
    {
        if (DataContext is not CredentialDialog dialog) return;
        var secretBox = Find<PasswordBox>(this).FirstOrDefault(b => b.Name == "Secret");
        var text = Find<TextBox>(this).FirstOrDefault(t => t.Name == "SecretText");
        if (secretBox == null || text == null) return;
        if (secretBox.Visibility == Visibility.Visible)
        {
            text.Text = secretBox.Password;
            secretBox.Visibility = Visibility.Collapsed;
            text.Visibility = Visibility.Visible;
            button.Content = "Hide";
            dialog.UpdatePasswordStrength(text.Text);
            text.Focus();
            text.CaretIndex = text.Text.Length;
        }
        else
        {
            secretBox.Password = text.Text;
            text.Visibility = Visibility.Collapsed;
            secretBox.Visibility = Visibility.Visible;
            button.Content = "Show";
            dialog.UpdatePasswordStrength(secretBox.Password);
            secretBox.Focus();
        }
    }

    /// <summary>Generate/Copy buttons beside the credential editor's PasswordBox. The secret stays inside the PasswordBox or its visible twin.</summary>
    private void HandleCredentialSecretButton(string tag, Button button)
    {
        if (DataContext is not CredentialDialog dialog) return;
        var secretBox = Find<PasswordBox>(this).FirstOrDefault(b => b.Name == "Secret");
        var text = Find<TextBox>(this).FirstOrDefault(t => t.Name == "SecretText");
        string Current() => secretBox is { IsVisible: true } ? secretBox.Password : text?.Text ?? "";
        if (tag == "GeneratePassword")
        {
            var password = dialog.GenerateStrongPassword();
            if (secretBox != null) secretBox.Password = password;
            if (text != null) text.Text = password;
            dialog.UpdatePasswordStrength(password);
            if (text is { IsVisible: true }) { text.Focus(); text.CaretIndex = text.Text.Length; }
            else { secretBox?.Focus(); secretBox?.SelectAll(); }
        }
        else if (tag == "CopyPassword")
        {
            dialog.CopyPasswordForEditor(Current());
        }
    }

    internal static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        var n = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Find<T>(child)) yield return d;
        }
    }
}
