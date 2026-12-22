using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SessionCTRL.App.Services;
using SessionCTRL.App.ViewModels;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Search;

namespace SessionCTRL.App.Views;

public sealed record PaletteItem(string Title, string? Subtitle, string? Gesture, string IconKey, Action Run, int Score);

/// <summary>Fuzzy launcher for commands, saved sessions, open tabs and snippets (Ctrl+K).</summary>
public partial class CommandPaletteWindow : Window
{
    private readonly MainViewModel _vm;
    private bool _closing;

    public CommandPaletteWindow(Window owner, MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        Owner = owner;
        var b = WindowBounds.Get(owner);
        Left = b.Left + (b.Width - Width) / 2;
        Top = b.Top + 56;
        Loaded += (_, _) => { Query.Focus(); Refresh(); };
        Deactivated += (_, _) => SafeClose();
    }

    private void SafeClose()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        var raw = Query.Text.Trim();
        var scope = raw.Length > 0 && raw[0] is '>' or '@' or '#' ? raw[0] : '\0';
        var q = scope == '\0' ? raw : raw[1..].Trim();
        var items = new List<PaletteItem>();

        if (scope is '\0' or '>')
        {
            foreach (var c in _vm.Hub.Commands.Commands)
            {
                if (!c.ShowInPalette || !c.CanExecute()) continue;
                var score = q.Length == 0 ? 1 : FuzzyMatcher.BestScore(q, (c.Title, 3), (c.Category, 1), (c.Description, 1));
                if (score <= 0) continue;
                var cmd = c;
                items.Add(new PaletteItem(c.Title, c.Category, GestureText.Display(c.Gesture.Split(", ")[0]), "Icon.Command", () => cmd.Execute(), score + 5));
            }
        }
        if (scope is '\0' or '@')
        {
            var sessions = _vm.Hub.Store.Sessions;
            IEnumerable<Session> pool = q.Length == 0 ? sessions.Where(s => s.LastConnectedUtc != null).OrderByDescending(s => s.LastConnectedUtc).Take(scope == '@' ? 30 : 6) : sessions;
            foreach (var s in pool)
            {
                var score = q.Length == 0 ? 2 : FuzzyMatcher.BestScore(q, (s.Name, 4), (s.Host, 3), (string.Join(" ", s.Tags), 1));
                if (score <= 0) continue;
                var session = s;
                items.Add(new PaletteItem("Connect: " + s.Name, s.Port is { } p ? $"{s.Host}:{p}" : s.Host, null,
                    s.Protocol switch { ConnectionProtocol.Rdp => "Icon.Desktop", ConnectionProtocol.Sftp => "Icon.Files", _ => "Icon.Terminal" },
                    () => _vm.Connect(_vm.Hub.Store.GetSession(session.Id) ?? session), score + 10));
            }
            foreach (var t in _vm.Tabs)
            {
                if (q.Length == 0 && scope != '@') break;
                var score = q.Length == 0 ? 1 : FuzzyMatcher.BestScore(q, (t.Title, 4), (t.Subtitle, 1));
                if (score <= 0) continue;
                var tab = t;
                items.Add(new PaletteItem("Go to tab: " + t.Title, t.Subtitle, null, t.IconKey, () => _vm.SelectedTab = tab, score + 8));
            }
        }
        if (scope is '\0' or '#')
        {
            foreach (var s in _vm.Snippets)
            {
                var score = q.Length == 0 ? (scope == '#' ? 1 : 0) : FuzzyMatcher.BestScore(q, (s.Name, 3), (s.Description, 1), (s.Body, 1));
                if (score <= 0) continue;
                var snippet = s;
                items.Add(new PaletteItem("Run snippet: " + s.Name, s.Description ?? FirstLine(s.Body), null, "Icon.Snippet", () => _vm.RunSnippetCommand.Execute(snippet), score + 3));
            }
        }

        var ordered = q.Length == 0
            ? items.OrderByDescending(i => i.Score).ThenBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase).Take(60).ToList()
            : items.OrderByDescending(i => i.Score).ThenBy(i => i.Title.Length).Take(60).ToList();
        Results.ItemsSource = ordered;
        if (ordered.Count > 0) Results.SelectedIndex = 0;
        EmptyText.Visibility = ordered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string FirstLine(string body)
    {
        var line = body.Replace("\r", "").Split('\n')[0];
        return line.Length > 70 ? line[..70] + "…" : line;
    }

    private void OnQueryKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: SafeClose(); e.Handled = true; break;
            case Key.Down: Move(1); e.Handled = true; break;
            case Key.Up: Move(-1); e.Handled = true; break;
            case Key.PageDown: Move(8); e.Handled = true; break;
            case Key.PageUp: Move(-8); e.Handled = true; break;
            case Key.Enter: RunSelected(); e.Handled = true; break;
        }
    }

    private void Move(int delta)
    {
        if (Results.Items.Count == 0) return;
        Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + delta, 0, Results.Items.Count - 1);
        Results.ScrollIntoView(Results.SelectedItem);
    }

    private void OnResultsKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { RunSelected(); e.Handled = true; }
        else if (e.Key == Key.Escape) { SafeClose(); e.Handled = true; }
    }

    private void OnResultClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) RunSelected();
    }

    private void RunSelected()
    {
        if (Results.SelectedItem is not PaletteItem item) return;
        SafeClose();
        // Run after the palette is gone so dialogs and focus changes land on the main window.
        Owner?.Activate();
        Dispatcher.BeginInvoke(() =>
        {
            try { item.Run(); }
            catch (Exception ex) { _vm.Notify.Error("Command failed", ex.Message); }
        }, System.Windows.Threading.DispatcherPriority.Background);
    }
}
