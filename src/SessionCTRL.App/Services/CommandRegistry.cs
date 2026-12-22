using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SessionCTRL.App.Services;

public sealed partial class AppCommand : ObservableObject
{
    public AppCommand(string id, string title, string category, string? defaultGesture, Action execute, Func<bool>? canExecute = null, string? description = null)
    {
        Id = id;
        Title = title;
        Category = category;
        DefaultGesture = defaultGesture ?? "";
        _gesture = DefaultGesture;
        Execute = execute;
        CanExecute = canExecute ?? (() => true);
        Description = description;
    }

    public string Id { get; }
    public string Title { get; }
    public string Category { get; }
    public string DefaultGesture { get; }
    public string? Description { get; }
    public Action Execute { get; }
    public Func<bool> CanExecute { get; }
    public bool ShowInPalette { get; init; } = true;
    [ObservableProperty] private string _gesture;

    public bool IsCustomized => !string.Equals(Gesture, DefaultGesture, StringComparison.OrdinalIgnoreCase);
    partial void OnGestureChanged(string value) => OnPropertyChanged(nameof(IsCustomized));
}

/// <summary>All app commands with (customizable) keyboard shortcuts. Shared by the window, terminals and the command palette.</summary>
public sealed class CommandRegistry
{
    private readonly List<AppCommand> _commands = new();

    public IReadOnlyList<AppCommand> Commands => _commands;

    public event EventHandler? GesturesChanged;

    public AppCommand Add(string id, string title, string category, string? gesture, Action execute, Func<bool>? canExecute = null, string? description = null, bool palette = true)
    {
        var c = new AppCommand(id, title, category, gesture, execute, canExecute, description) { ShowInPalette = palette };
        _commands.Add(c);
        return c;
    }

    public AppCommand? Find(string id) => _commands.FirstOrDefault(c => c.Id == id);

    public void ApplyOverrides(IReadOnlyDictionary<string, string> overrides)
    {
        foreach (var c in _commands)
            c.Gesture = overrides.TryGetValue(c.Id, out var g) ? GestureText.Normalize(g) : c.DefaultGesture;
        GesturesChanged?.Invoke(this, EventArgs.Empty);
    }

    public IEnumerable<string> AllGestures => _commands.Where(c => c.Gesture.Length > 0).SelectMany(c => c.Gesture.Split(", ")).Distinct();

    /// <summary>Executes the command bound to the gesture. Returns true when handled.</summary>
    public bool TryExecute(string gesture)
    {
        if (string.IsNullOrEmpty(gesture)) return false;
        foreach (var c in _commands)
        {
            if (c.Gesture.Length == 0) continue;
            if (!c.Gesture.Split(", ").Any(g => string.Equals(g, gesture, StringComparison.OrdinalIgnoreCase))) continue;
            if (!c.CanExecute()) continue;
            c.Execute();
            return true;
        }
        return false;
    }

    /// <summary>Finds another command already using this gesture (for conflict warnings in Settings).</summary>
    public AppCommand? FindConflict(AppCommand command, string gesture)
        => _commands.FirstOrDefault(c => c != command && c.Gesture.Split(", ").Any(g => string.Equals(g, gesture, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>Canonical gesture strings shared between WPF and the terminal page (e.g. "Ctrl+Shift+P", "Alt+Shift+OemPlus").</summary>
public static class GestureText
{
    public static string? Format(ModifierKeys modifiers, Key key)
    {
        var name = KeyName(key);
        if (name == null) return null;
        var parts = new List<string>(4);
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        parts.Add(name);
        return string.Join('+', parts);
    }

    public static string? KeyName(Key key) => key switch
    {
        >= Key.A and <= Key.Z => key.ToString(),
        >= Key.D0 and <= Key.D9 => key.ToString(),
        >= Key.F1 and <= Key.F24 => key.ToString(),
        Key.OemPlus => "OemPlus", Key.OemMinus => "OemMinus", Key.OemComma => "OemComma", Key.OemPeriod => "OemPeriod",
        Key.OemQuestion => "OemQuestion", Key.OemTilde => "OemTilde", Key.OemOpenBrackets => "OemOpenBrackets",
        Key.OemCloseBrackets => "OemCloseBrackets", Key.OemPipe => "OemPipe", Key.OemSemicolon => "OemSemicolon", Key.OemQuotes => "OemQuotes",
        Key.Tab => "Tab", Key.Enter => "Enter", Key.Escape => "Escape", Key.Space => "Space",
        Key.PageUp => "PageUp", Key.PageDown => "PageDown", Key.Home => "Home", Key.End => "End", Key.Insert => "Insert", Key.Delete => "Delete",
        Key.Left => "Left", Key.Right => "Right", Key.Up => "Up", Key.Down => "Down", Key.Add => "Add", Key.Subtract => "Subtract",
        _ => null,
    };

    /// <summary>Human-friendly display ("Ctrl+Shift+P", "Ctrl+,", "Alt+Shift+=").</summary>
    public static string Display(string gesture) => string.IsNullOrEmpty(gesture) ? "" : gesture
        .Replace("OemPlus", "=").Replace("OemMinus", "-").Replace("OemComma", ",").Replace("OemPeriod", ".")
        .Replace("OemQuestion", "/").Replace("OemTilde", "`").Replace("PageUp", "PgUp").Replace("PageDown", "PgDn")
        .Replace("+D0", "+0").Replace("+D1", "+1").Replace("+D2", "+2").Replace("+D3", "+3").Replace("+D4", "+4")
        .Replace("+D5", "+5").Replace("+D6", "+6").Replace("+D7", "+7").Replace("+D8", "+8").Replace("+D9", "+9");

    public static string Normalize(string gesture)
    {
        if (string.IsNullOrWhiteSpace(gesture)) return "";
        return string.Join(", ", gesture.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(g =>
        {
            var parts = g.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var mods = new List<string>();
            if (parts.Any(p => p.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || p.Equals("Control", StringComparison.OrdinalIgnoreCase))) mods.Add("Ctrl");
            if (parts.Any(p => p.Equals("Alt", StringComparison.OrdinalIgnoreCase))) mods.Add("Alt");
            if (parts.Any(p => p.Equals("Shift", StringComparison.OrdinalIgnoreCase))) mods.Add("Shift");
            var key = parts.LastOrDefault(p => !p.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) && !p.Equals("Control", StringComparison.OrdinalIgnoreCase)
                                             && !p.Equals("Alt", StringComparison.OrdinalIgnoreCase) && !p.Equals("Shift", StringComparison.OrdinalIgnoreCase)) ?? "";
            if (key.Length == 1 && char.IsLetter(key[0])) key = key.ToUpperInvariant();
            if (key.Length == 1 && char.IsDigit(key[0])) key = "D" + key;
            mods.Add(key);
            return string.Join('+', mods);
        }));
    }

    /// <summary>Whether the gesture is safe to steal from a focused text box (has Ctrl/Alt or is a function key).</summary>
    public static bool IsGlobal(string gesture)
        => gesture.StartsWith("Ctrl+", StringComparison.Ordinal) || gesture.StartsWith("Alt+", StringComparison.Ordinal)
           || System.Text.RegularExpressions.Regex.IsMatch(gesture, @"(^|\+)F\d{1,2}$");

    public static readonly HashSet<string> TextEditingGestures = new(StringComparer.OrdinalIgnoreCase)
    {
        "Ctrl+A", "Ctrl+C", "Ctrl+V", "Ctrl+X", "Ctrl+Z", "Ctrl+Y", "Ctrl+Left", "Ctrl+Right", "Ctrl+Shift+Left", "Ctrl+Shift+Right",
        "Ctrl+Home", "Ctrl+End", "Ctrl+Shift+Home", "Ctrl+Shift+End", "Ctrl+Insert", "Shift+Insert", "Ctrl+Delete", "Ctrl+Back",
    };
}
