using System.Diagnostics;
using System.IO;
using System.Text;
using SessionCTRL.Infrastructure.PowerShell;

namespace SessionCTRL.App.Services;

public sealed record PowerShellCompletion(string Text, string Kind, string Description);

/// <summary>
/// Word-completion catalog for the PowerShell script editor: cmdlets, functions and aliases discovered from the
/// installed PowerShell once, plus language keywords, automatic variables and common parameters.
/// </summary>
public static class PowerShellCompletionCatalog
{
    private static readonly string[] Keywords =
    {
        "begin", "break", "catch", "class", "continue", "data", "define", "do", "dynamicparam", "else", "elseif", "end",
        "enum", "exit", "filter", "finally", "for", "foreach", "from", "function", "if", "in", "param", "process", "return",
        "switch", "throw", "trap", "try", "until", "using", "var", "while", "workflow", "yield",
    };

    private static readonly (string Name, string Description)[] Variables =
    {
        ("$_", "Current object in the pipeline ($PSItem)"), ("$PSItem", "Current object in the pipeline"),
        ("$true", "Boolean true"), ("$false", "Boolean false"), ("$null", "Null value"), ("$args", "Unbound arguments"),
        ("$input", "Pipeline input enumerator"), ("$PSVersionTable", "PowerShell version and edition"),
        ("$PWD", "Current location"), ("$HOME", "User home folder"), ("$PID", "Current process id"),
        ("$Host", "Current host object"), ("$LASTEXITCODE", "Exit code of the last native command"),
        ("$Error", "Recent errors"), ("$Matches", "Regex match results"), ("$Profile", "Profile script paths"),
        ("$env:PATH", "Executable search path"), ("$env:USERPROFILE", "User profile folder"),
        ("$env:COMPUTERNAME", "Computer name"), ("$env:TEMP", "Temporary folder"), ("$env:APPDATA", "Roaming app data folder"),
    };

    private static readonly (string Name, string Description)[] CommonParameters =
    {
        ("-ErrorAction", "How to respond to errors (Stop, Continue, SilentlyContinue, Ignore)"),
        ("-ErrorVariable", "Variable that receives error messages"), ("-WarningAction", "How to respond to warnings"),
        ("-WarningVariable", "Variable that receives warnings"), ("-InformationAction", "How to respond to information messages"),
        ("-InformationVariable", "Variable that receives information messages"), ("-OutVariable", "Variable that receives output"),
        ("-OutBuffer", "Number of objects to buffer before calling the next command"), ("-PipelineVariable", "Variable for the current pipeline object"),
        ("-Verbose", "Show verbose messages"), ("-Debug", "Show debug messages"), ("-WhatIf", "Show what would happen without doing it"),
        ("-Confirm", "Ask for confirmation before running"),
    };

    private static readonly string[] FallbackCommands =
    {
        "Get-ChildItem", "Get-Content", "Set-Content", "Add-Content", "Get-Item", "Get-Location", "Set-Location", "Get-Process",
        "Stop-Process", "Start-Process", "Get-Service", "Start-Service", "Stop-Service", "Get-Help", "Write-Host", "Write-Output",
        "Write-Error", "Write-Warning", "Write-Verbose", "Get-Command", "Get-Member", "Select-Object", "Where-Object", "ForEach-Object",
        "Sort-Object", "Group-Object", "Measure-Object", "Format-Table", "Format-List", "Out-File", "Out-String", "Invoke-Expression",
        "Invoke-WebRequest", "Test-NetConnection", "Get-NetIPConfiguration", "Get-NetTCPConnection", "Get-EventLog", "Get-WinEvent",
        "Get-CimInstance", "Get-ComputerInfo", "Get-Volume", "Get-PSDrive", "Copy-Item", "Move-Item", "Remove-Item", "New-Item",
        "Test-Path", "Join-Path", "Split-Path", "Get-Date", "ConvertTo-Json", "ConvertFrom-Json", "Import-Csv", "Export-Csv",
    };

    private static Task<IReadOnlyList<PowerShellCompletion>>? _task;

    public static Task<IReadOnlyList<PowerShellCompletion>> LoadAsync() => _task ??= Task.Run(LoadCore);

    private static IReadOnlyList<PowerShellCompletion> LoadCore()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<PowerShellCompletion>();
        void Add(string text, string kind, string description)
        {
            if (!seen.Add(text)) return;
            list.Add(new PowerShellCompletion(text, kind, description));
        }

        foreach (var keyword in Keywords) Add(keyword, "Keyword", "PowerShell keyword");
        foreach (var (name, desc) in Variables) Add(name, "Variable", desc);
        foreach (var (name, desc) in CommonParameters) Add(name, "Parameter", desc);

        var commandsFound = false;
        try
        {
            var shell = LocalPowerShellProcess.FindShell(out _);
            var psi = new ProcessStartInfo
            {
                FileName = shell,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            psi.ArgumentList.Add("-NoLogo");
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add("Get-Command -CommandType Cmdlet,Function,Alias -ErrorAction SilentlyContinue | Sort-Object Name -Unique | ForEach-Object { \"$($_.Name)`t$($_.CommandType)`t$($_.Source)\" }");
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                _ = proc.StandardError.ReadToEndAsync();
                if (proc.WaitForExit(20000))
                {
                    foreach (var raw in stdoutTask.GetAwaiter().GetResult().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var parts = raw.Split('\t');
                        if (parts.Length == 0 || string.IsNullOrWhiteSpace(parts[0])) continue;
                        var name = parts[0].Trim();
                        var type = parts.Length > 1 ? parts[1].Trim() : "Command";
                        var source = parts.Length > 2 ? parts[2].Trim() : "";
                        var desc = type switch
                        {
                            "Alias" => "Alias" + (source.Length > 0 ? " → " + source : ""),
                            "Function" => "Function" + (source.Length > 0 ? " · " + source : ""),
                            _ => "Cmdlet" + (source.Length > 0 ? " · " + source : ""),
                        };
                        Add(name, type, desc);
                        commandsFound = true;
                    }
                }
                else { try { proc.Kill(entireProcessTree: true); } catch (Exception) { } }
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException) { }

        if (!commandsFound)
            foreach (var cmd in FallbackCommands) Add(cmd, "Cmdlet", "Common PowerShell command");

        return list;
    }

    /// <summary>Returns completion candidates for the token being typed, prefix matches first.</summary>
    public static IReadOnlyList<PowerShellCompletion> Filter(IReadOnlyList<PowerShellCompletion> all, string prefix, int limit = 80)
    {
        prefix ??= "";
        if (prefix.Length == 0)
            return all.Where(c => c.Kind is "Cmdlet" or "Function" or "Alias" or "Keyword").Take(limit).ToList();
        var starts = new List<PowerShellCompletion>();
        var contains = new List<PowerShellCompletion>();
        foreach (var c in all)
        {
            if (c.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) starts.Add(c);
            else if (prefix.Length >= 2 && c.Text.Contains(prefix, StringComparison.OrdinalIgnoreCase)) contains.Add(c);
        }
        return starts.Concat(contains).Take(limit).ToList();
    }
}
