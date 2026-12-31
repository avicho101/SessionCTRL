using Microsoft.Win32;
using SessionCTRL.Core.Archives;

namespace SessionCTRL.Infrastructure.Archives;

/// <summary>One registry value written by the File Explorer integration.</summary>
public sealed record ShellRegistryValue(string RelativeKey, string ValueName, string Data);

/// <summary>
/// Registers SessionCTRL's Archive Manager in the Windows File Explorer right-click menu for the current user
/// (HKCU\Software\Classes, no administrator rights needed): "Add to archive with SessionCTRL…" for files and folders,
/// plus Open / Extract here / Extract to folder / Extract… for every supported archive type.
/// </summary>
public static class ArchiveShellIntegration
{
    public const string DefaultBaseKey = @"Software\Classes";
    public const string AddVerb = "SessionCTRL.AddToArchive";
    public const string OpenVerb = "SessionCTRL.OpenArchive";
    public const string ExtractVerb = "SessionCTRL.Extract";
    public const string ExtractHereVerb = "SessionCTRL.ExtractHere";
    public const string ExtractToVerb = "SessionCTRL.ExtractTo";

    public const string MenuAdd = "Add to archive with SessionCTRL…";
    public const string MenuAddFolder = "Add folder to archive with SessionCTRL…";
    public const string MenuOpen = "Open in SessionCTRL Archive Manager";
    public const string MenuExtractHere = "Extract here with SessionCTRL";
    public const string MenuExtractTo = "Extract to folder with SessionCTRL";
    public const string MenuExtract = "Extract with SessionCTRL…";

    /// <summary>The old "Add to another archive" verb; kept only so Install/Uninstall can remove it from existing installs.</summary>
    private const string LegacyAddToArchiveVerb = "SessionCTRL.AddToAnotherArchive";

    /// <summary>Archive extensions that get the extraction verbs (every readable format plus numbered split parts).</summary>
    public static IReadOnlyList<string> ArchiveExtensions { get; } = ArchiveFormats.ReadableExtensions.Append(".001").Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The exact command line used for a verb: the executable is always quoted so paths with spaces work.</summary>
    public static string CommandLine(string exePath, string verbSwitch, string argumentPlaceholder)
        => $"\"{exePath}\" {verbSwitch} \"{argumentPlaceholder}\"";

    /// <summary>Every registry key the integration owns, relative to the base Classes key.</summary>
    public static IReadOnlyList<string> OwnedKeys()
    {
        var keys = new List<string>
        {
            $@"*\shell\{AddVerb}",
            @"Directory\shell\" + AddVerb,
            @"Directory\Background\shell\" + AddVerb,
        };
        foreach (var ext in ArchiveExtensions)
        {
            keys.Add($@"SystemFileAssociations\{ext}\shell\{OpenVerb}");
            keys.Add($@"SystemFileAssociations\{ext}\shell\{ExtractHereVerb}");
            keys.Add($@"SystemFileAssociations\{ext}\shell\{ExtractToVerb}");
            keys.Add($@"SystemFileAssociations\{ext}\shell\{ExtractVerb}");
        }
        return keys;
    }

    /// <summary>Legacy verbs left behind by older versions; removed on install, repair and uninstall.</summary>
    private static IEnumerable<string> LegacyKeys()
        => ArchiveExtensions.Select(ext => $@"SystemFileAssociations\{ext}\shell\{LegacyAddToArchiveVerb}");

    /// <summary>Builds the complete list of registry values for the integration (also used by the tests and the "Repair" action).</summary>
    public static IReadOnlyList<ShellRegistryValue> BuildPlan(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) throw new ArgumentException("The SessionCTRL executable path is required.", nameof(exePath));
        exePath = Path.GetFullPath(exePath);
        var icon = $"\"{exePath}\",0";
        var list = new List<ShellRegistryValue>();

        void Verb(string key, string label, string command, string multiSelect = "Single")
        {
            list.Add(new ShellRegistryValue(key, "", label));
            list.Add(new ShellRegistryValue(key, "Icon", icon));
            list.Add(new ShellRegistryValue(key, "MultiSelectModel", multiSelect));
            list.Add(new ShellRegistryValue(key + @"\command", "", command));
        }

        // Files and folders: create an archive from the clicked item (Explorer starts one process per selected item;
        // the running SessionCTRL instance coalesces the rapid requests into one multi-item archive).
        Verb($@"*\shell\{AddVerb}", MenuAdd, CommandLine(exePath, ArchiveCommandLine.CreateSwitch, "%1"), "Player");
        Verb($@"Directory\shell\{AddVerb}", MenuAdd, CommandLine(exePath, ArchiveCommandLine.CreateSwitch, "%1"), "Player");
        Verb($@"Directory\Background\shell\{AddVerb}", MenuAddFolder, CommandLine(exePath, ArchiveCommandLine.CreateSwitch, "%V"));

        foreach (var ext in ArchiveExtensions)
        {
            var root = $@"SystemFileAssociations\{ext}\shell";
            Verb($@"{root}\{OpenVerb}", MenuOpen, CommandLine(exePath, ArchiveCommandLine.OpenSwitch, "%1"));
            Verb($"{root}\\{ExtractHereVerb}", MenuExtractHere, CommandLine(exePath, ArchiveCommandLine.ExtractHereSwitch, "%1"));
            Verb($@"{root}\{ExtractToVerb}", MenuExtractTo, CommandLine(exePath, ArchiveCommandLine.ExtractToSwitch, "%1"));
            Verb($@"{root}\{ExtractVerb}", MenuExtract, CommandLine(exePath, ArchiveCommandLine.ExtractSwitch, "%1"));
        }
        return list;
    }

    /// <summary>Writes the integration into HKCU (or <paramref name="baseKeyPath"/> under HKCU for tests). Returns the number of values written.</summary>
    public static int Install(string exePath, string baseKeyPath = DefaultBaseKey)
    {
        var plan = BuildPlan(exePath);
        var written = 0;
        using var root = Registry.CurrentUser.CreateSubKey(baseKeyPath, writable: true)
            ?? throw new InvalidOperationException(@"Could not open HKCU\" + baseKeyPath);
        foreach (var key in OwnedKeys().Concat(LegacyKeys()))
        {
            // Recreate the verb key from scratch so stale values from older builds never linger.
            try { root.DeleteSubKeyTree(key, throwOnMissingSubKey: false); } catch (Exception) { }
        }
        foreach (var value in plan)
        {
            using var key = root.CreateSubKey(value.RelativeKey, writable: true)
                ?? throw new InvalidOperationException($@"Could not create HKCU\{baseKeyPath}\{value.RelativeKey}");
            key.SetValue(value.ValueName, value.Data, RegistryValueKind.String);
            written++;
        }
        return written;
    }

    /// <summary>Removes every registry key the integration created. Leaves other SessionCTRL-unrelated keys untouched.</summary>
    public static int Uninstall(string baseKeyPath = DefaultBaseKey)
    {
        var removed = 0;
        using var root = Registry.CurrentUser.OpenSubKey(baseKeyPath, writable: true);
        if (root == null) return 0;
        foreach (var key in OwnedKeys().Concat(LegacyKeys()))
        {
            if (root.OpenSubKey(key) == null) continue;
            try { root.DeleteSubKeyTree(key, throwOnMissingSubKey: false); removed++; } catch (Exception) { }
        }
        return removed;
    }

    /// <summary>True when every value of the plan is present exactly as <paramref name="exePath"/> would write it.</summary>
    public static bool IsInstalled(string exePath, string baseKeyPath = DefaultBaseKey)
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(baseKeyPath, writable: false);
            if (root == null) return false;
            // Old versions also registered "Add to another archive"; treat it as needing repair so Install cleans it up.
            if (LegacyKeys().Any(k => root.OpenSubKey(k) != null)) return false;
            foreach (var value in BuildPlan(exePath))
            {
                using var key = root.OpenSubKey(value.RelativeKey, writable: false);
                if (key == null) return false;
                if (!string.Equals(key.GetValue(value.ValueName) as string, value.Data, StringComparison.Ordinal)) return false;
            }
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>True when at least one integration verb exists (even if written by another build or install path).</summary>
    public static bool IsAnyInstalled(string baseKeyPath = DefaultBaseKey)
    {
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(baseKeyPath, writable: false);
            if (root == null) return false;
            return OwnedKeys().Concat(LegacyKeys()).Any(k => root.OpenSubKey(k) != null);
        }
        catch (Exception) { return false; }
    }

    /// <summary>Reads back the registered command line for a verb (null when the verb is not registered).</summary>
    public static string? GetRegisteredCommand(string verbKeyRelativeToClasses, string baseKeyPath = DefaultBaseKey)
    {
        using var root = Registry.CurrentUser.OpenSubKey(baseKeyPath, writable: false);
        using var cmd = root?.OpenSubKey(verbKeyRelativeToClasses + @"\command", writable: false);
        return cmd?.GetValue("") as string;
    }
}
