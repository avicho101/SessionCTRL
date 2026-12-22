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
        Loaded += (_, _) => MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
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
        if (button.Tag is "GeneratePassword" or "CopyPassword")
        {
            HandleCredentialSecretButton(button.Tag as string ?? "", button);
            e.Handled = true;
            return;
        }
        if (button.Tag is not "Accept") return;
        var boxes = Find<PasswordBox>(this).ToList();
        string Get(string name) => boxes.FirstOrDefault(b => b.Name == name && b.IsVisible)?.Password ?? "";
        switch (DataContext)
        {
            case SecretDialog s: s.Accept(Get("Secret"), Get("Confirm")); break;
            case ExportDialog x: x.Accept(Get("Secret"), Get("Confirm")); break;
            case CredentialDialog c: c.Accept(Get("Secret")); break;
            case KeePassImportDialog k: k.Accept(Get("KeePassPassword")); break;
            case KeyboardInteractiveDialog k: k.Accept(k.Echo ? k.Text : Get("Secret")); break;
            case MultiPromptDialog m:
                m.Accept(boxes.Where(b => b.Tag is PromptField { IsSecret: true }).ToDictionary(b => (PromptField)b.Tag, b => b.Password));
                break;
        }
        e.Handled = true;
    }

    /// <summary>Generate/Copy buttons beside the credential editor's PasswordBox. The secret stays inside the PasswordBox.</summary>
    private void HandleCredentialSecretButton(string tag, Button button)
    {
        if (DataContext is not CredentialDialog dialog) return;
        var secretBox = Find<PasswordBox>(this).FirstOrDefault(b => b.Name == "Secret" && b.IsVisible);
        if (secretBox == null) return;
        if (tag == "GeneratePassword")
        {
            secretBox.Password = dialog.GenerateStrongPassword();
            secretBox.Focus();
            secretBox.SelectAll();
        }
        else if (tag == "CopyPassword")
        {
            dialog.CopyPasswordForEditor(secretBox.Password);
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
