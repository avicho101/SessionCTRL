using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using SessionCTRL.App.Services;
using SessionCTRL.App.ViewModels;
using SessionCTRL.App.Views;
using SessionCTRL.Core.Abstractions;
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

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Elevated embedded PowerShell: this process was started with "runas" only to host a ConPTY behind a
        // named pipe for the main SessionCTRL window. It creates no window and exits when the tab closes.
        if (TryRunElevatedPtyHost(e.Args, out var helperExit))
        {
            Shutdown(helperExit);
            return;
        }
        // --data-dir <folder>: run against a separate data folder (portable use, testing). Each folder is its own instance.
        _dataDirArg = ParseDataDir(e.Args);
        var instanceKey = _dataDirArg == null ? "" : "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_dataDirArg.ToUpperInvariant())))[..16];
        _instanceMutex = new Mutex(true, @"Local\SessionCTRL.SingleInstance." + Environment.UserName + instanceKey, out var first);
        if (!first)
        {
            NativeMethods.ActivateExistingInstance();
            Shutdown(0);
            return;
        }

        // WPF formats bound dates and numbers as en-US unless told otherwise; follow the Windows regional format.
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentCulture.IetfLanguageTag)));

        DispatcherUnhandledException += OnDispatcherUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => TryLog("Unhandled exception", a.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, a) => { TryLog("Unobserved task exception", a.Exception); a.SetObserved(); };

        AppPaths paths;
        Database db;
        try
        {
            paths = new AppPaths(_dataDirArg);
            ApplyPendingRestore(paths);
            db = new Database(paths.DatabasePath);
            db.Migrate(paths.BackupsFolder);
        }
        catch (Exception ex)
        {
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
            MessageBox.Show("SessionCTRL could not load its data.\n\n" + Core.Security.Redactor.Redact(ex.Message), "SessionCTRL", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        hub.Log.Level = hub.Settings.Current.LogLevel;
        hub.Log.Info("app", $"SessionCTRL {typeof(App).Assembly.GetName().Version} starting; data folder {paths.DataRoot}");
        hub.Settings.Changed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            hub.Log.Level = hub.Settings.Current.LogLevel;
            hub.Theme.Apply(hub.Settings.Current);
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
        window.Show();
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
