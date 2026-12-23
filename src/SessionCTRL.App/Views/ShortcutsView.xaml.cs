using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using SessionCTRL.App.ViewModels;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Shortcuts;

namespace SessionCTRL.App.Views;

public partial class ShortcutsView : UserControl
{
    public ShortcutsView()
    {
        InitializeComponent();
    }

    private ShortcutsViewModel? Vm => DataContext as ShortcutsViewModel;

    private void OnDragEnter(object sender, DragEventArgs e) => HandleDrag(e);

    private void OnDragOver(object sender, DragEventArgs e) => HandleDrag(e);

    private void HandleDrag(DragEventArgs e)
    {
        if (TryParseDrop(e.Data, out var candidates) && candidates.Count > 0)
        {
            e.Effects = DragDropEffects.Copy;
            if (Vm != null) Vm.IsDragOver = true;
        }
        else e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        // DragLeave also fires while moving between child controls; only hide when the pointer left the page.
        if (!IsMouseOver && Vm != null) Vm.IsDragOver = false;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (Vm != null) Vm.IsDragOver = false;
        e.Handled = true;
        if (TryParseDrop(e.Data, out var candidates) && candidates.Count > 0)
        {
            Vm?.AddFromDropCandidates(candidates);
            return;
        }
        Vm?.Hub.Notify.Warning("Nothing to add", "Drop a URL from the browser address bar, or a file or folder from Explorer.");
    }

    private static bool TryParseDrop(IDataObject? data, out List<ShortcutDropCandidate> candidates)
    {
        candidates = new List<ShortcutDropCandidate>();
        if (data == null) return false;
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop, false) || data.GetDataPresent(DataFormats.FileDrop, true))
            {
                if (data.GetData(DataFormats.FileDrop, true) is string[] { Length: > 0 } files)
                    candidates.AddRange(ShortcutRules.FromPaths(files));
            }
            var html = ReadText(data, "HTML Format") ?? ReadText(data, "text/html");
            var moz = ReadText(data, "text/x-moz-url");
            var uriList = ReadText(data, "text/uri-list") ?? ReadText(data, "UniformResourceLocatorW") ?? ReadText(data, "UniformResourceLocator");
            var text = ReadText(data, DataFormats.UnicodeText) ?? ReadText(data, DataFormats.Text) ?? ReadText(data, "text/plain;charset=utf-8") ?? ReadText(data, "text/plain");
            var url = ShortcutRules.ParseUrlDrop(text, uriList, moz, html);
            if (url == null)
            {
                // Chromium also exposes the originating address as SourceURL on some drags.
                var source = ReadText(data, "SourceURL");
                if (!string.IsNullOrWhiteSpace(source)) url = ShortcutRules.ParseUrlDrop(uriList: source);
            }
            if (url != null)
            {
                // A real dropped link wins over a temporary .url file / plain-text copy of the same address.
                for (var i = candidates.Count - 1; i >= 0; i--)
                {
                    var c = candidates[i];
                    if (c.Kind == ShortcutKind.Url && SameTarget(c.Target, url.Target)) candidates.RemoveAt(i);
                }
                candidates.Insert(0, url);
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException or NotSupportedException or IOException)
        {
            return false;
        }
        return candidates.Count > 0;
    }

    private static bool SameTarget(string a, string b)
    {
        static string Norm(string s) => s.Trim().TrimEnd('/').ToLowerInvariant();
        return Norm(a) == Norm(b) || (ShortcutRules.TryNormalizeUrl(a, out var ua) && ShortcutRules.TryNormalizeUrl(b, out var ub)
            && string.Equals(ua.ToString().TrimEnd('/'), ub.ToString().TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
    }

    private static string? ReadText(IDataObject data, string format)
    {
        try
        {
            if (!data.GetDataPresent(format, false)) return null;
            var value = data.GetData(format, false);
            return value switch
            {
                string s => Clean(s),
                string[] arr => Clean(string.Join("\n", arr)),
                MemoryStream ms => Clean(ShortcutRules.DecodeDropText(ms.ToArray(), format)),
                Stream stream => Clean(ShortcutRules.DecodeDropText(ReadAllBytes(stream), format)),
                byte[] bytes => Clean(ShortcutRules.DecodeDropText(bytes, format)),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    private static string? Clean(string? text)
    {
        if (text == null) return null;
        text = text.Replace("\0", "");
        return text.Length == 0 ? null : text;
    }

    private static byte[] ReadAllBytes(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }
}
