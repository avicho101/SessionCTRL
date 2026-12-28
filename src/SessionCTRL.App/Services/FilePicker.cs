using Microsoft.Win32;

namespace SessionCTRL.App.Services;

/// <summary>Thin wrapper over the Windows common file dialogs.</summary>
public static class FilePicker
{
    /// <summary>The window the user is working in (a detached window, say), else the main window.</summary>
    private static System.Windows.Window? Owner
        => System.Windows.Application.Current.Windows.OfType<System.Windows.Window>().FirstOrDefault(w => w.IsActive && w.IsVisible && w.WindowStyle != System.Windows.WindowStyle.None)
           ?? System.Windows.Application.Current.MainWindow;

    public static string[] Open(string title, string filter, bool multi = false, string? initialDir = null)
    {
        var d = new OpenFileDialog { Title = title, Filter = filter, Multiselect = multi, CheckFileExists = true };
        if (initialDir != null && System.IO.Directory.Exists(initialDir)) d.InitialDirectory = initialDir;
        return d.ShowDialog(Owner) == true ? d.FileNames : Array.Empty<string>();
    }

    /// <summary>
    /// Open dialog that also accepts a file name that does not exist yet (CheckFileExists = false): used to pick an
    /// existing target archive or type a new archive name in one step.
    /// </summary>
    public static string? OpenOrNew(string title, string filter, string? initialDir = null)
    {
        var d = new OpenFileDialog { Title = title, Filter = filter, Multiselect = false, CheckFileExists = false, CheckPathExists = true, ValidateNames = true, AddExtension = true, DefaultExt = ".zip" };
        if (initialDir != null && System.IO.Directory.Exists(initialDir)) d.InitialDirectory = initialDir;
        return d.ShowDialog(Owner) == true ? d.FileName : null;
    }

    public static string? Save(string title, string filter, string fileName)
    {
        var d = new SaveFileDialog { Title = title, Filter = filter, FileName = fileName, OverwritePrompt = true, AddExtension = true };
        return d.ShowDialog(Owner) == true ? d.FileName : null;
    }

    public static string? Folder(string title, string? initial = null)
    {
        var d = new OpenFolderDialog { Title = title };
        if (initial != null && System.IO.Directory.Exists(initial)) d.InitialDirectory = initial;
        return d.ShowDialog(Owner) == true ? d.FolderName : null;
    }
}
