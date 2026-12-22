using System.Windows;
using System.Windows.Controls;
using SessionCTRL.App.Services;

namespace SessionCTRL.App.Views;

/// <summary>Fills a button's context menu with "Full screen on Display N" entries and, with two or more displays, "All displays (extended)".</summary>
internal static class DisplayMenus
{
    public static void Fill(object sender, ContextMenuEventArgs e, Action<MonitorInfo> pick, Action? pickAll = null)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu }) return;
        menu.Items.Clear();
        foreach (var m in Monitors.All())
        {
            var monitor = m;
            var item = new MenuItem { Header = $"Full screen on {m.Label}", InputGestureText = m.Description };
            item.Click += (_, _) => pick(monitor);
            menu.Items.Add(item);
        }
        if (pickAll != null && FullScreenArea.AllDisplays() is { } all)
        {
            menu.Items.Add(new Separator());
            var item = new MenuItem { Header = "All displays (extended)", InputGestureText = all.Description };
            item.Click += (_, _) => pickAll();
            menu.Items.Add(item);
        }
    }
}
