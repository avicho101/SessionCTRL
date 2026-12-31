using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using SessionCTRL.App.Services;
using SessionCTRL.App.ViewModels;
using SessionCTRL.App.Views;
using SessionCTRL.Core.Abstractions;
using SessionCTRL.Core.Settings;
using SessionCTRL.Infrastructure.Connections;
using SessionCTRL.Infrastructure.Networking;
using SessionCTRL.Infrastructure.Security;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Ssh;
using SessionCTRL.Infrastructure.Storage;
using SessionCTRL.Infrastructure.Transfers;
using SessionCTRL.Infrastructure.Windows;

namespace SessionCTRL.App;

public partial class App : Application
{
    public const string PendingRestoreFile = "restore-pending.db";
    private Mutex? _instanceMutex;
    private ServiceProvider? _services;

    public static ServiceProvider Services => ((App)Current)._services!;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Elevated USB helper: started with "runas" only to run one format / ISO copy / DD write behind a
        // random local named pipe for the main SessionCTRL window. It creates no window and exits when done.
        if (TryRunUsbHelper(e.Args, out var usbExit))
        {
            Shutdown(usbExit);
            return;
        }
        // Elevated embedded PowerShell: this process was started with "runas" only to host a ConPTY behind a
        // named pipe for the main SessionCTRL window. It creates no window and exits when the tab closes.
        if (TryRunElevatedPtyHost(e.Args, out var helperExit))
        {
            Shutdown(helperExit);
            return;
        }
        // File Explorer "Extract here" / "Extract to folder": finish silently in this short-lived process,
        // without a splash, main window or forwarding to a running instance.
        var earlyArchive = SessionCTRL.Core.Archives.ArchiveCommandLine.TryParse(e.Args);
        if (earlyArchive is { Kind: SessionCTRL.Core.Archives.ArchiveCommandKind.ExtractHere or SessionCTRL.Core.Archives.ArchiveCommandKind.ExtractToFolder })
        {
            Shutdown(await RunHeadlessArchiveExtractAsync(earlyArchive));
            return;
        }
        // --data-dir <folder>: run against a separate data folder (portable use, testing). Each folder is its own instance.
        _dataDirArg = ParseDataDir(e.Args);
        var instanceKey = _dataDirArg == null ? "" : "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_dataDirArg.ToUpperInvariant())))[..16];
        _instanceMutex = new Mutex(true, @"Local\SessionCTRL.SingleInstance." + Environment.UserName + instanceKey, out var first);
        var archiveArgs = SessionCTRL.Core.Archives.ArchiveCommandLine.HasArchiveCommand(e.Args) ? e.Args : null;
        // Existing files passed on the command line (for example "Open with" or a shortcut) open in the Text editor.
        var fileArgs = archiveArgs == null && e.Args.Any(a => !a.StartsWith('-') && a != _dataDirArg && File.Exists(a));
        if (!first)
        {
            // File Explorer verbs (Add to archive… / Extract…) and file paths hand their command line to the running instance.
            var forwardArgs = archiveArgs ?? (fileArgs ? e.Args : null);
            if (forwardArgs != null && SingleInstanceChannel.TrySend(instanceKey, forwardArgs))
            {
                Shutdown(0);
                return;
            }
            NativeMethods.ActivateExistingInstance();
            Shutdown(0);
            return;
        }

        // WPF formats bound dates and numbers as en-US unless told otherwise; follow the Windows regional format.
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentCulture.IetfLanguageTag)));

        // Branded loading screen: the animated SessionCTRL GIF plays while the workspace loads.
        var splash = new SplashWindow();
        var splashClock = Stopwatch.StartNew();
        splash.Show();
        // Let the splash window paint and start its animation before the synchronous startup work begins.
        // (Task.Delay yields to the dispatcher without waiting for idle priority, which a looping animation can starve.)
        await Task.Delay(80);

        DispatcherUnhandledException += OnDispatcherUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => TryLog("Unhandled exception", a.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, a) => { TryLog("Unobserved task exception", a.Exception); a.SetObserved(); };

        AppPaths paths;
        Database db;
        try
        {
            paths = new AppPaths(_dataDirArg);
            ADUserStatus.Core.AppPaths.Configure(paths.DataRoot);
            ApplyPendingRestore(paths);
            db = new Database(paths.DatabasePath);
            db.Migrate(paths.BackupsFolder);
        }
        catch (Exception ex)
        {
            splash.Close();
            MessageBox.Show("SessionCTRL could not open its data folder.\n\n" + Core.Security.Redactor.Redact(ex.Message) +
                "\n\nYour data has not been changed. If you recently installed an older version, install the latest version again.",
                "SessionCTRL", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var sc = new ServiceCollection();
        sc.AddSingleton(paths);
        sc.AddSingleton(db);
        sc.AddSingleton<DataStore>();
        sc.AddSingleton<IMasterKeyStore, WindowsCredentialKeyStore>();
        sc.AddSingleton<SecretVault>();
        sc.AddSingleton<SettingsService>();
        sc.AddSingleton<CredentialService>();
        sc.AddSingleton<HostKeyService>();
        sc.AddSingleton<DialogService>();
        sc.AddSingleton<IUserPrompts, UserPrompts>();
        sc.AddSingleton(_ => new AppLog(paths.LogsFolder));
        sc.AddSingleton<AuditService>();
        sc.AddSingleton<SshConnector>();
        sc.AddSingleton<ConnectionRegistry>();
        sc.AddSingleton<SessionFileSystemFactory>();
        sc.AddSingleton(sp => new TransferQueue(sp.GetRequiredService<SessionFileSystemFactory>(), sp.GetRequiredService<IUserPrompts>(),
            () => TransferQueueOptions.From(sp.GetRequiredService<SettingsService>().Current), sp.GetRequiredService<Database>(),
            sp.GetRequiredService<AuditService>(), sp.GetRequiredService<AppLog>()));
        sc.AddSingleton<ImportExportService>();
        sc.AddSingleton<ThemeService>();
        sc.AddSingleton<NotificationService>();
        sc.AddSingleton<CommandRegistry>();
        sc.AddSingleton<AppLockService>();
        sc.AddSingleton<TrayService>();
        sc.AddSingleton<TerminalEnvironment>();
        sc.AddSingleton<BrowserEnvironment>();
        sc.AddSingleton<EditorEnvironment>();
        sc.AddSingleton<TftpService>();
        sc.AddSingleton<KeepSignedInService>();
        sc.AddSingleton<WakeOnLanService>();
        sc.AddSingleton<LinkPreviewService>();
        sc.AddSingleton<WindowsServiceManager>();
        sc.AddSingleton<Hub>();
        sc.AddSingleton<MainViewModel>();
        _services = sc.BuildServiceProvider();

        var hub = _services.GetRequiredService<Hub>();
        try
        {
            hub.Store.Load();
            hub.Settings.Load();
        }
        catch (Exception ex)
        {
            splash.Close();
            MessageBox.Show("SessionCTRL could not load its data.\n\n" + Core.Security.Redactor.Redact(ex.Message), "SessionCTRL", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        hub.Log.Level = hub.Settings.Current.LogLevel;
        hub.Log.Info("app", $"SessionCTRL {typeof(App).Assembly.GetName().Version} starting; data folder {paths.DataRoot}");
        var designVersion = hub.Settings.Current.DesignVersion ?? 0;
        if (designVersion < 3)
        {
            // One-time brand redesign migration: legacy fixed colour schemes are replaced by the SessionCTRL
            // Standard palette (Mist light / Midnight dark), and the app opens on the Start (home) page by default.
            // The other schemes and "Restore previous tabs" stay selectable in Settings.
            try
            {
                hub.Settings.Update(s =>
                {
                    if (designVersion < 2) s.ColorScheme = AppColorScheme.Standard;
                    s.Startup = StartupBehavior.ShowWelcome;
                    s.DesignVersion = 3;
                });
                hub.Log.Info("app", "Applied brand redesign defaults (Standard palette, open on the Start page)");
            }
            catch (Exception ex) { hub.Log.Warn("app", "Could not migrate appearance settings: " + ex.Message); }
        }
        if (designVersion < 4)
        {
            // Existing installations keep the full Advanced UI they already know. Only fresh installations
            // (saved with DesignVersion 4 and no settings yet) start in the new Simple UI.
            try
            {
                hub.Settings.Update(s =>
                {
                    s.UiMode = InterfaceMode.Advanced;
                    s.DesignVersion = 4;
                });
                hub.Log.Info("app", "Keeping Advanced UI for an existing installation; Simple UI is available in Settings > Appearance");
            }
            catch (Exception ex) { hub.Log.Warn("app", "Could not migrate interface mode: " + ex.Message); }
        }
        hub.Settings.Changed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            hub.Log.Level = hub.Settings.Current.LogLevel;
            hub.Theme.Apply(hub.Settings.Current);
            SyncArchiveExplorerIntegration(hub.Settings.Current.ArchiveExplorerIntegration, hub.Log);
        });
        hub.Theme.Initialize();
        hub.Theme.Apply(hub.Settings.Current);

        // Housekeeping runs in the background so startup stays fast.
        var s = hub.Settings.Current;
        _ = Task.Run(() =>
        {
            try
            {
                hub.Audit.Prune(s.AuditRetentionDays);
                SessionLogWriter.Prune(paths.SessionLogsFolder, s.SessionLogRetentionDays, (long)s.SessionLogMaxMb * 1024 * 1024);
            }
            catch (Exception ex) { hub.Log.Warn("app", "Housekeeping failed: " + ex.Message); }
        });
        hub.Transfers.LoadHistory(s.TransferHistoryDays);

        var main = _services.GetRequiredService<MainViewModel>();
        var window = new MainWindow(main);
        MainWindow = window;
        hub.Dialogs.Owner = window;
        main.RestoreWorkspace();
        window.ApplySavedBounds();
        window.Show();

        // File Explorer integration: keep the right-click menu in sync with the saved setting (and repair it if the app moved).
        SyncArchiveExplorerIntegration(hub.Settings.Current.ArchiveExplorerIntegration, hub.Log);

        // Archive commands: from this launch's command line, and forwarded later from Explorer via the named pipe.
        SingleInstanceChannel.StartServer(instanceKey, args => Dispatcher.BeginInvoke(() =>
        {
            // Only explicit --archive-* switches are archive verbs; a bare forwarded path opens in the Text editor.
            if (SessionCTRL.Core.Archives.ArchiveCommandLine.HasArchiveCommand(args) &&
                SessionCTRL.Core.Archives.ArchiveCommandLine.TryParse(args) is { } forwarded)
                _services?.GetService<MainViewModel>()?.HandleArchiveCommand(forwarded);
            else
                _services?.GetService<MainViewModel>()?.OpenCommandLineFiles(args);
        }));
        if (archiveArgs != null && SessionCTRL.Core.Archives.ArchiveCommandLine.TryParse(archiveArgs) is { } initial)
            main.HandleArchiveCommand(initial);
        else if (fileArgs)
            main.OpenCommandLineFiles(e.Args);

        // Keep the loading animation visible for about one full GIF loop (the GIF is 30 frames x 100 ms), then fade
        // it into the main window so the branded loading screen is clearly seen on every launch.
        var remaining = TimeSpan.FromMilliseconds(3800) - splashClock.Elapsed;
        if (remaining > TimeSpan.Zero) await Task.Delay(remaining);
        try
        {
            var fade = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(240));
            fade.Completed += (_, _) => { try { splash.Close(); } catch (Exception) { } };
            splash.BeginAnimation(UIElement.OpacityProperty, fade);
            await Task.Delay(270);
            if (splash.IsVisible) splash.Close();
        }
        catch (Exception) { try { splash.Close(); } catch (Exception) { } }

        hub.Lock.Start();
        if (hub.Settings.Current.TftpAutoStart)
            hub.Fire(async () =>
            {
                try { await hub.Tftp.StartAsync(); }
                catch (Infrastructure.Tftp.TftpStartException ex) { hub.Notify.Error("TFTP server did not start", ex.Message, "Open TFTP server", () => main.OpenTftp()); }
            });

        if (hub.Settings.LoadProblem is { } problem) hub.Notify.Warning("Settings were reset", problem);
        if (hub.Vault.Status != VaultStatus.Ready && hub.Vault.Count > 0)
            hub.Notify.Warning("Saved secrets are unavailable", "The vault key for this Windows account is missing. Open Settings › Advanced to reset the vault.", "Open settings", () => main.OpenSettings("Advanced"));
        if (TerminalEnvironment.RuntimeVersion == null)
            hub.Notify.Warning("WebView2 Runtime is missing", "SSH terminals need the Microsoft Edge WebView2 Runtime. Install it from Microsoft, then restart SessionCTRL.");
    }

    /// <summary>
    /// Keeps the per-user File Explorer verbs in step with the "File Explorer right-click menu" setting: installs or repairs
    /// them when the setting is on (even if the executable moved) and removes them when it is off.
    /// </summary>
    private static void SyncArchiveExplorerIntegration(bool wanted, Infrastructure.Services.AppLog? log = null)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe == null || !File.Exists(exe)) return;
            // While the app runs as a dotnet host (dotnet SessionCTRL.dll) the registry verbs must still point at the real .exe.
            if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                var candidate = typeof(App).Assembly.Location;
                if (candidate.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) exe = candidate[..^4] + ".exe";
                if (!File.Exists(exe)) return;
            }
            if (wanted)
            {
                if (!Infrastructure.Archives.ArchiveShellIntegration.IsInstalled(exe)) Infrastructure.Archives.ArchiveShellIntegration.Install(exe);
            }
            else if (Infrastructure.Archives.ArchiveShellIntegration.IsAnyInstalled())
            {
                Infrastructure.Archives.ArchiveShellIntegration.Uninstall();
            }
        }
        catch (Exception ex) { log?.Warn("archives", "Could not sync File Explorer integration: " + ex.Message); }
    }

    /// <summary>
    /// Headless File Explorer extraction: no window is shown on success. A native message box appears only if
    /// the archive is missing, damaged or password protected (which needs the Archive Manager dialog).
    /// </summary>
    private static async Task<int> RunHeadlessArchiveExtractAsync(SessionCTRL.Core.Archives.ArchiveCommandRequest request)
    {
        try
        {
            if (!File.Exists(request.ArchivePath))
            {
                MessageBox.Show("The archive file was not found.\n\n" + request.ArchivePath, "SessionCTRL", MessageBoxButton.OK, MessageBoxImage.Warning);
                return 1;
            }
            var outcome = await Infrastructure.Archives.ArchiveHeadlessExtractor.ExtractAsync(
                request.ArchivePath, request.Kind == SessionCTRL.Core.Archives.ArchiveCommandKind.ExtractToFolder);
            if (!outcome.Result.Success || outcome.Result.Failures > 0)
            {
                var detail = outcome.Result.Message;
                if (outcome.Result.Warnings.Count > 0) detail += "\n" + string.Join("\n", outcome.Result.Warnings.Take(4));
                MessageBox.Show("SessionCTRL could not extract all files.\n\n" + Core.Security.Redactor.Redact(detail), "SessionCTRL", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
            return 0;
        }
        catch (SessionCTRL.Core.Archives.ArchivePasswordException)
        {
            MessageBox.Show("This archive is password protected.\n\nOpen it from SessionCTRL's Archive Manager to enter the password and extract it.", "SessionCTRL", MessageBoxButton.OK, MessageBoxImage.Information);
            return 1;
        }
        catch (Exception ex)
        {
            MessageBox.Show("SessionCTRL could not extract the archive.\n\n" + Core.Security.Redactor.Redact(ex.Message), "SessionCTRL", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    private static bool TryRunUsbHelper(string[] args, out int exitCode)
    {
        exitCode = 1;
        var i = Array.FindIndex(args, a => string.Equals(a, "--usb-helper", StringComparison.OrdinalIgnoreCase));
        if (i < 0) return false;
        if (i + 1 >= args.Length) return true;
        try { exitCode = Infrastructure.Usb.UsbBootableHelperHost.Run(args[i + 1]); }
        catch (Exception) { exitCode = 1; }
        return true;
    }

    private static bool TryRunElevatedPtyHost(string[] args, out int exitCode)
    {
        exitCode = 0;
        var i = Array.FindIndex(args, a => string.Equals(a, "--elevated-pty", StringComparison.OrdinalIgnoreCase));
        if (i < 0) return false;
        if (i + 1 >= args.Length) return true;
        var cwd = i + 2 < args.Length ? args[i + 2] : null;
        try { exitCode = Infrastructure.PowerShell.ElevatedPtyHost.Run(args[i + 1], cwd); }
        catch (Exception) { exitCode = 1; }
        return true;
    }

    /// <summary>Swaps in a database restored from Settings › Advanced before anything opens it.</summary>
    private static void ApplyPendingRestore(AppPaths paths)
    {
        var pending = Path.Combine(paths.DataRoot, PendingRestoreFile);
        if (!File.Exists(pending)) return;
        Directory.CreateDirectory(paths.BackupsFolder);
        if (File.Exists(paths.DatabasePath))
            File.Copy(paths.DatabasePath, Path.Combine(paths.BackupsFolder, $"before-restore-{DateTime.Now:yyyyMMdd-HHmmss}.db"), overwrite: true);
        foreach (var side in new[] { "-wal", "-shm" })
            if (File.Exists(paths.DatabasePath + side)) File.Delete(paths.DatabasePath + side);
        File.Move(pending, paths.DatabasePath, overwrite: true);
    }

    private void OnDispatcherUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        TryLog("UI exception", e.Exception);
        e.Handled = true;
        try
        {
            _services?.GetService<NotificationService>()?.Error("Something went wrong", Core.Security.Redactor.Redact(e.Exception.Message) + " Details are in the log.");
        }
        catch (Exception) { }
    }

    private void TryLog(string what, Exception? ex)
    {
        try { _services?.GetService<AppLog>()?.Error("crash", what, ex); }
        catch (Exception) { }
    }

    /// <summary>Starts a fresh instance (after restore or data-folder change) and exits this one.</summary>
    private string? _dataDirArg;

    private static string? ParseDataDir(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], "--data-dir", StringComparison.OrdinalIgnoreCase) && Path.IsPathFullyQualified(args[i + 1]))
                return Path.GetFullPath(args[i + 1]);
        return null;
    }

    public void Restart()
    {
        _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
        _instanceMutex = null;
        var exe = Environment.ProcessPath;
        if (exe != null)
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            if (_dataDirArg != null) { psi.ArgumentList.Add("--data-dir"); psi.ArgumentList.Add(_dataDirArg); }
            Process.Start(psi);
        }
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            if (_services != null)
            {
                _services.GetService<TransferQueue>()?.Dispose();
                _services.GetService<TrayService>()?.Dispose();
                _services.GetService<AppLog>()?.Info("app", "SessionCTRL stopped");
                _services.GetService<AppLog>()?.Dispose();
            }
        }
        catch (Exception) { }
        base.OnExit(e);
    }
}

internal static class NativeMethods
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);

    public static void ActivateExistingInstance()
    {
        var me = Process.GetCurrentProcess();
        foreach (var p in Process.GetProcessesByName(me.ProcessName))
        {
            if (p.Id == me.Id || p.MainWindowHandle == IntPtr.Zero) continue;
            if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, 9);
            SetForegroundWindow(p.MainWindowHandle);
            return;
        }
    }
}
