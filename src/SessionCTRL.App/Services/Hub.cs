using System.Windows;
using System.Windows.Threading;
using SessionCTRL.Infrastructure.Connections;
using SessionCTRL.Infrastructure.Networking;
using SessionCTRL.Infrastructure.Security;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Ssh;
using SessionCTRL.Infrastructure.Storage;
using SessionCTRL.Infrastructure.Transfers;
using SessionCTRL.Infrastructure.Windows;

namespace SessionCTRL.App.Services;

/// <summary>Application service container shared by view models (constructed once by the DI container).</summary>
public sealed class Hub
{
    public Hub(AppPaths paths, Database db, DataStore store, SecretVault vault, SettingsService settings, CredentialService credentials,
        HostKeyService hostKeys, SshConnector connector, ConnectionRegistry registry, TransferQueue transfers, SessionFileSystemFactory files,
        ImportExportService importExport, AuditService audit, AppLog log, ThemeService theme, DialogService dialogs, NotificationService notify,
        CommandRegistry commands, AppLockService appLock, TrayService tray, TerminalEnvironment terminals, TftpService tftp, KeepSignedInService keepSignedIn, WakeOnLanService wakeOnLan, LinkPreviewService linkPreview, WindowsServiceManager windowsServices, BrowserEnvironment browsers, EditorEnvironment editors)
    {
        Paths = paths; Db = db; Store = store; Vault = vault; Settings = settings; Credentials = credentials; HostKeys = hostKeys;
        Connector = connector; Registry = registry; Transfers = transfers; Files = files; ImportExport = importExport; Audit = audit;
        Log = log; Theme = theme; Dialogs = dialogs; Notify = notify; Commands = commands; Lock = appLock; Tray = tray; Terminals = terminals; Tftp = tftp;
        KeepSignedIn = keepSignedIn; WakeOnLan = wakeOnLan; LinkPreview = linkPreview; WindowsServices = windowsServices; Browsers = browsers; Editors = editors;
    }

    public AppPaths Paths { get; }
    public Database Db { get; }
    public DataStore Store { get; }
    public SecretVault Vault { get; }
    public SettingsService Settings { get; }
    public CredentialService Credentials { get; }
    public HostKeyService HostKeys { get; }
    public SshConnector Connector { get; }
    public ConnectionRegistry Registry { get; }
    public TransferQueue Transfers { get; }
    public SessionFileSystemFactory Files { get; }
    public ImportExportService ImportExport { get; }
    public AuditService Audit { get; }
    public AppLog Log { get; }
    public ThemeService Theme { get; }
    public DialogService Dialogs { get; }
    public NotificationService Notify { get; }
    public CommandRegistry Commands { get; }
    public AppLockService Lock { get; }
    public TrayService Tray { get; }
    public TerminalEnvironment Terminals { get; }
    public TftpService Tftp { get; }
    public KeepSignedInService KeepSignedIn { get; }
    public WakeOnLanService WakeOnLan { get; }
    public LinkPreviewService LinkPreview { get; }
    public WindowsServiceManager WindowsServices { get; }
    public BrowserEnvironment Browsers { get; }
    public EditorEnvironment Editors { get; }

    public static Dispatcher Ui => Application.Current.Dispatcher;

    public static void OnUi(Action action)
    {
        if (Ui.CheckAccess()) action();
        else Ui.BeginInvoke(action);
    }

    /// <summary>Runs an async UI action and reports unexpected exceptions as notifications instead of crashing.</summary>
    public async void Fire(Func<Task> work, string? failureTitle = null)
    {
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("ui", failureTitle ?? "Operation failed", ex);
            Notify.Error(failureTitle ?? "Something went wrong", Core.Security.Redactor.Redact(ex.Message));
        }
    }
}
