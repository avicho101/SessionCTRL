using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using SessionCTRL.App.Services;
using SessionCTRL.App.ViewModels;

namespace SessionCTRL.App.Views;

public partial class PowerShellView : UserControl
{
    private PowerShellViewModel? _vm;
    private readonly Dictionary<PowerShellSessionViewModel, TerminalControl> _terminals = new();
    private CompletionWindow? _completionWindow;
    private bool _syncingText;
    private DateTime _suppressAutoUntil;

    public PowerShellView()
    {
        InitializeComponent();
        ConfigureEditor();
        ScriptEditor.TextArea.TextEntered += OnEditorTextEntered;
        ScriptEditor.TextArea.PreviewKeyDown += OnEditorPreviewKeyDown;
        ScriptEditor.TextChanged += OnEditorTextChanged;
        DataContextChanged += OnDataContextChanged;
        IsVisibleChanged += (_, _) => { if (IsVisible && _vm?.SelectedSession is { } s) Dispatcher.BeginInvoke(() => s.Surface?.FocusTerminal(), DispatcherPriority.Input); };
    }

    private void ConfigureEditor()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("SessionCTRL.App.Resources.PowerShell.xshd");
            if (stream != null)
            {
                using var reader = XmlReader.Create(stream);
                ScriptEditor.SyntaxHighlighting = HighlightingLoader.Load(reader, HighlightingManager.Instance);
            }
        }
        catch (Exception) { }
        ScriptEditor.Options.ConvertTabsToSpaces = true;
        ScriptEditor.Options.IndentationSize = 4;
        ScriptEditor.Options.HighlightCurrentLine = true;
        ScriptEditor.Options.EnableHyperlinks = false;
        ScriptEditor.Options.EnableEmailHyperlinks = false;
        ScriptEditor.Options.ShowEndOfLine = false;
        ScriptEditor.Options.ShowSpaces = false;
        ScriptEditor.Options.ShowTabs = false;
        ApplyEditorTheme();
    }

    /// <summary>Soft blue "mist" colours shared by the script editor and the embedded console (neither dark nor white).</summary>
    private void ApplyEditorTheme()
    {
        ScriptEditor.Background = new SolidColorBrush(Color.FromRgb(0xDD, 0xE9, 0xF4));
        ScriptEditor.Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0x20, 0x2B));
        ScriptEditor.LineNumbersForeground = new SolidColorBrush(Color.FromRgb(0x6C, 0x80, 0x97));
        ScriptEditor.TextArea.SelectionBrush = new SolidColorBrush(Color.FromArgb(0x90, 0x5B, 0x9B, 0xD5));
        ScriptEditor.TextArea.SelectionForeground = null;
        ScriptEditor.TextArea.TextView.CurrentLineBackground = new SolidColorBrush(Color.FromRgb(0xCF, 0xE0, 0xF0));
        ScriptEditor.TextArea.TextView.CurrentLineBorder = new Pen(new SolidColorBrush(Color.FromRgb(0xB7, 0xCF, 0xE4)), 1);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm != null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.Sessions.CollectionChanged -= OnSessionsChanged;
        }
        CloseCompletion();
        _vm = DataContext as PowerShellViewModel;
        if (_vm != null)
        {
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.Sessions.CollectionChanged += OnSessionsChanged;
            SetEditorText(_vm.ScriptText);
        }
        else SetEditorText("");
        SyncTerminals();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PowerShellViewModel.ScriptText))
        {
            if (_vm != null && ScriptEditor.Text != (_vm.ScriptText ?? "")) SetEditorText(_vm.ScriptText);
        }
        else if (e.PropertyName == nameof(PowerShellViewModel.SelectedSession))
        {
            SyncTerminals();
        }
    }

    private void OnSessionsChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncTerminals();

    private void SetEditorText(string? text)
    {
        if (_syncingText) return;
        _syncingText = true;
        try
        {
            ScriptEditor.Text = text ?? "";
            ScriptEditor.CaretOffset = ScriptEditor.Text.Length;
            ScriptEditor.ScrollToEnd();
        }
        finally { _syncingText = false; }
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        if (_syncingText || _vm == null) return;
        _vm.ScriptText = ScriptEditor.Text;
    }

    // ---------------------------------------------------------------- terminal hosts per session

    private void SyncTerminals()
    {
        if (_vm == null) return;
        var current = _vm.Sessions.ToHashSet();
        foreach (var stale in _terminals.Keys.Where(k => !current.Contains(k)).ToList())
        {
            if (_terminals.Remove(stale, out var control)) TerminalHost.Children.Remove(control);
        }
        foreach (var session in _vm.Sessions)
        {
            if (!_terminals.TryGetValue(session, out var control))
            {
                control = new TerminalControl { DataContext = session };
                _terminals[session] = control;
                TerminalHost.Children.Add(control);
            }
            var selected = session == _vm.SelectedSession;
            control.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            session.IsFocused = selected;
        }
        if (_vm.SelectedSession is { } sel && _terminals.TryGetValue(sel, out var active))
        {
            Dispatcher.BeginInvoke(() =>
            {
                sel.IsFocused = true;
                active.FocusTerminal();
            }, DispatcherPriority.Input);
        }
    }

    // ---------------------------------------------------------------- script editor events

    private void OnRunSelection(object sender, RoutedEventArgs e) => RunSelection();

    private void RunSelection()
    {
        if (_vm == null) return;
        string text;
        if (ScriptEditor.SelectionLength > 0) text = ScriptEditor.SelectedText;
        else
        {
            var line = ScriptEditor.Document.GetLineByOffset(Math.Clamp(ScriptEditor.CaretOffset, 0, ScriptEditor.Document.TextLength));
            text = ScriptEditor.Document.GetText(line.Offset, line.Length);
        }
        _vm.RunEditorText(text);
    }

    private void OnEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm == null) return;
        if (_completionWindow is { } win)
        {
            if (e.Key == Key.Escape) { CloseCompletion(); e.Handled = true; return; }
            if (e.Key == Key.Down) { MoveCompletion(win, 1); e.Handled = true; return; }
            if (e.Key == Key.Up) { MoveCompletion(win, -1); e.Handled = true; return; }
            if (e.Key is Key.Enter or Key.Tab && Keyboard.Modifiers == ModifierKeys.None) { InsertCompletion(win); e.Handled = true; return; }
            if (e.Key == Key.Back) CloseCompletion();
        }
        if (e.Key == Key.F5) { e.Handled = true; _vm.RunWholeScriptCommand.Execute(null); }
        else if (e.Key == Key.F8) { e.Handled = true; RunSelection(); }
        else if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            _ = ShowCompletionAsync(includeAllWhenEmpty: true);
        }
        else if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None && _completionWindow == null)
        {
            var token = GetTokenAtCaret(out _, out _);
            if (token.Length >= 1) { e.Handled = true; _ = ShowCompletionAsync(includeAllWhenEmpty: false); }
        }
    }

    private static void MoveCompletion(CompletionWindow win, int delta)
    {
        var data = win.CompletionList.CompletionData;
        if (data.Count == 0) return;
        var current = win.CompletionList.SelectedItem;
        var index = -1;
        if (current != null)
            for (var i = 0; i < data.Count; i++) if (ReferenceEquals(data[i], current)) { index = i; break; }
        var next = ((index + delta) % data.Count + data.Count) % data.Count;
        win.CompletionList.SelectedItem = data[next];
        try { win.CompletionList.ListBox.ScrollIntoView(data[next]); } catch (Exception) { }
    }

    private void InsertCompletion(CompletionWindow win)
    {
        var data = win.CompletionList.CompletionData;
        if (data.Count == 0) { CloseCompletion(); return; }
        var item = win.CompletionList.SelectedItem ?? data[0];
        var start = win.StartOffset;
        var end = win.EndOffset;
        var text = item.Text;
        CloseCompletion();
        if (start < 0 || end < start || end > ScriptEditor.Document.TextLength) return;
        var doc = ScriptEditor.Document;
        doc.Replace(start, end - start, text);
        ScriptEditor.CaretOffset = Math.Min(doc.TextLength, start + text.Length);
        _suppressAutoUntil = DateTime.UtcNow.AddMilliseconds(250);
        ScriptEditor.Focus();
    }

    private void OnEditorTextEntered(object? sender, TextCompositionEventArgs e)
    {
        if (_vm == null || string.IsNullOrEmpty(e.Text)) return;
        if (_completionWindow != null) CloseCompletion();
        if (DateTime.UtcNow < _suppressAutoUntil) return;
        var ch = e.Text[^1];
        if (!IsTokenChar(ch)) return;
        var token = GetTokenAtCaret(out _, out _);
        if (token.Length < 2) return;
        _ = ShowCompletionAsync(includeAllWhenEmpty: false);
    }

    private static bool IsTokenChar(char ch) => char.IsLetterOrDigit(ch) || ch is '_' or '-' or '$' or ':' or '?';

    private string GetTokenAtCaret(out int start, out int end)
    {
        var doc = ScriptEditor.Document;
        end = Math.Clamp(ScriptEditor.CaretOffset, 0, doc.TextLength);
        start = end;
        while (start > 0 && IsTokenChar(doc.GetCharAt(start - 1))) start--;
        return doc.GetText(start, end - start);
    }

    private void CloseCompletion()
    {
        var w = _completionWindow;
        _completionWindow = null;
        try { w?.Close(); } catch (Exception) { }
    }

    private async Task ShowCompletionAsync(bool includeAllWhenEmpty)
    {
        if (_vm == null) return;
        var token = GetTokenAtCaret(out var start, out var end);
        var caret = ScriptEditor.CaretOffset;
        if (token.Length == 0 && !includeAllWhenEmpty) return;
        IReadOnlyList<PowerShellCompletion> all;
        try { all = await _vm.GetCompletionsAsync(); }
        catch (Exception) { return; }
        if (_vm == null || ScriptEditor.CaretOffset != caret) return;
        var items = PowerShellCompletionCatalog.Filter(all, token, includeAllWhenEmpty && token.Length == 0 ? 120 : 80);
        if (items.Count == 0) return;
        // If the typed token already equals the only suggestion, avoid a pointless popup.
        if (items.Count == 1 && string.Equals(items[0].Text, token, StringComparison.OrdinalIgnoreCase)) return;

        CloseCompletion();
        CompletionWindow window;
        try
        {
            window = new CompletionWindow(ScriptEditor.TextArea)
            {
                StartOffset = start,
                EndOffset = end,
                MinWidth = 330,
                MaxWidth = 520,
                MaxHeight = 270,
            };
        }
        catch (Exception) { return; }
        foreach (var item in items)
        {
            var completion = new EditorCompletionData(item);
            completion.Completed += () => { _suppressAutoUntil = DateTime.UtcNow.AddMilliseconds(220); CloseCompletion(); };
            window.CompletionList.CompletionData.Add(completion);
        }
        try
        {
            var list = window.CompletionList.ListBox;
            list.Background = new SolidColorBrush(Color.FromRgb(0xE9, 0xF2, 0xFA));
            list.Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0x20, 0x2B));
            list.BorderBrush = new SolidColorBrush(Color.FromRgb(0xAF, 0xC6, 0xDC));
        }
        catch (Exception) { }
        window.Closed += (_, _) => { if (ReferenceEquals(_completionWindow, window)) _completionWindow = null; };
        _completionWindow = window;
        window.Show();
    }

    private sealed class EditorCompletionData : ICompletionData
    {
        private readonly PowerShellCompletion _item;
        public EditorCompletionData(PowerShellCompletion item) { _item = item; }
        public event Action? Completed;
        public ImageSource? Image => null;
        public string Text => _item.Text;
        public object Content => _item.Text;
        public object Description => $"{_item.Description}  ({_item.Kind})";
        public double Priority => 0;
        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
        {
            textArea.Document.Replace(completionSegment, _item.Text);
            Completed?.Invoke();
        }
    }
}
