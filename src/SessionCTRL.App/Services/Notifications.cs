using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SessionCTRL.App.Services;

public enum ToastKind { Info, Success, Warning, Error }

public sealed partial class Toast : ObservableObject
{
    public override string ToString() => Title ?? "";

    public Toast(ToastKind kind, string title, string? message, string? actionText, Action? action)
    {
        Kind = kind;
        Title = title;
        Message = message;
        ActionText = actionText;
        Action = action;
    }

    public ToastKind Kind { get; }
    public string Title { get; }
    public string? Message { get; }
    public string? ActionText { get; }
    public Action? Action { get; }
    public string IconKey => Kind switch { ToastKind.Success => "Icon.Check", ToastKind.Warning => "Icon.Warning", ToastKind.Error => "Icon.Error", _ => "Icon.Info" };
    public string BrushKey => Kind switch { ToastKind.Success => "Brush.Success", ToastKind.Warning => "Brush.Warning", ToastKind.Error => "Brush.Danger", _ => "Brush.Info" };
    public DateTimeOffset Time { get; } = DateTimeOffset.Now;
}

/// <summary>Non-blocking notifications shown in the toast overlay, plus a short history.</summary>
public sealed partial class NotificationService : ObservableObject
{
    private readonly Dispatcher _dispatcher;

    public NotificationService()
    {
        _dispatcher = Application.Current.Dispatcher;
    }

    public ObservableCollection<Toast> Visible { get; } = new();
    public ObservableCollection<Toast> History { get; } = new();

    public void Info(string title, string? message = null, string? actionText = null, Action? action = null) => Show(ToastKind.Info, title, message, actionText, action);
    public void Success(string title, string? message = null, string? actionText = null, Action? action = null) => Show(ToastKind.Success, title, message, actionText, action);
    public void Warning(string title, string? message = null, string? actionText = null, Action? action = null) => Show(ToastKind.Warning, title, message, actionText, action);
    public void Error(string title, string? message = null, string? actionText = null, Action? action = null) => Show(ToastKind.Error, title, message, actionText, action);

    public void Show(ToastKind kind, string title, string? message = null, string? actionText = null, Action? action = null)
    {
        void Do()
        {
            var t = new Toast(kind, title, message, actionText, action);
            Visible.Add(t);
            History.Insert(0, t);
            while (History.Count > 100) History.RemoveAt(History.Count - 1);
            while (Visible.Count > 4) Visible.RemoveAt(0);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(kind is ToastKind.Error or ToastKind.Warning ? 9 : 5) };
            timer.Tick += (_, _) => { timer.Stop(); Visible.Remove(t); };
            timer.Start();
        }
        if (_dispatcher.CheckAccess()) Do(); else _dispatcher.BeginInvoke(Do);
    }

    [RelayCommand]
    private void Dismiss(Toast t) => Visible.Remove(t);

    [RelayCommand]
    private void Invoke(Toast t)
    {
        Visible.Remove(t);
        t.Action?.Invoke();
    }
}
