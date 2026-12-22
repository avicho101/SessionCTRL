using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Tftp;

namespace SessionCTRL.App.Services;

/// <summary>One row in the TFTP transfer list (refreshed on the UI thread while it runs).</summary>
public sealed partial class TftpTransferRow : ObservableObject
{
    public TftpTransferRow(TftpTransfer t) { Transfer = t; }
    public TftpTransfer Transfer { get; }
    public string Client => Transfer.Client.Address.ToString();
    public string FileName => Transfer.FileName;
    public string DirectionText => Transfer.Direction == TftpDirection.Download ? "Download" : "Upload";
    public string IconKey => Transfer.Direction == TftpDirection.Download ? "Icon.Download" : "Icon.Upload";
    public DateTime Started => Transfer.StartedUtc.ToLocalTime();
    public bool IsRunning => Transfer.State == TftpTransferState.Running;
    public bool IsFailed => Transfer.State == TftpTransferState.Failed;
    public double Progress => Transfer.TotalBytes is > 0 and var total ? Math.Clamp(Transfer.Bytes * 100.0 / total, 0, 100) : IsRunning ? 0 : 100;
    public bool HasKnownSize => Transfer.TotalBytes is > 0;
    public string SizeText => Transfer.TotalBytes is { } total ? $"{Bytes(Transfer.Bytes)} of {Bytes(total)}" : Bytes(Transfer.Bytes);
    public string SpeedText => $"{Bytes((long)Transfer.BytesPerSecond)}/s";
    public string StateText => Transfer.State switch
    {
        TftpTransferState.Running => $"{SpeedText} · block {Transfer.BlockSize}{(Transfer.WindowSize > 1 ? $" × {Transfer.WindowSize}" : "")}",
        TftpTransferState.Completed => $"Done · {SpeedText}",
        _ => Transfer.Error ?? "Failed",
    };
    public override string ToString() => $"{DirectionText} {FileName} {Client} {StateText}";

    public void Refresh()
    {
        foreach (var p in new[] { nameof(Progress), nameof(SizeText), nameof(SpeedText), nameof(StateText), nameof(IsRunning), nameof(IsFailed), nameof(HasKnownSize) })
            OnPropertyChanged(p);
    }

    internal static string Bytes(long n) => n switch
    {
        < 1024 => $"{n} B",
        < 1024 * 1024 => $"{n / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{n / (1024.0 * 1024):0.#} MB",
        _ => $"{n / (1024.0 * 1024 * 1024):0.##} GB",
    };
}

/// <summary>An address the server can listen on, for the picker.</summary>
public sealed record TftpAddressOption(string Address, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Owns SessionCTRL's built-in TFTP server: start/stop from settings, transfer list and log for the UI.</summary>
public sealed partial class TftpService : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly AppLog _log;
    private readonly AuditService _audit;
    private readonly DispatcherTimer _refresh;
    private TftpServer? _server;

    public TftpService(SettingsService settings, AppLog log, AuditService audit)
    {
        _settings = settings;
        _log = log;
        _audit = audit;
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _refresh.Tick += (_, _) => { foreach (var r in Transfers.Where(r => r.IsRunning || r.Transfer.EndedUtc > DateTime.UtcNow.AddSeconds(-2))) r.Refresh(); OnPropertyChanged(nameof(ActiveCount)); };
    }

    public ObservableCollection<TftpTransferRow> Transfers { get; } = new();
    public ObservableCollection<string> LogLines { get; } = new();

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _lastError;
    [ObservableProperty] private string _statusText = "Stopped";

    public int ActiveCount => Transfers.Count(t => t.IsRunning);
    public string RootFolder => ResolveRoot(_settings.Current.TftpRootFolder);

    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "TFTP");
    public static string ResolveRoot(string? configured) => string.IsNullOrWhiteSpace(configured) ? DefaultRoot : Environment.ExpandEnvironmentVariables(configured.Trim());

    /// <summary>"0.0.0.0" plus the IPv4 addresses of adapters that are up.</summary>
    public static IReadOnlyList<TftpAddressOption> AddressOptions()
    {
        var list = new List<TftpAddressOption> { new("0.0.0.0", "All network adapters (0.0.0.0)") };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
                foreach (var a in nic.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
                    list.Add(new(a.Address.ToString(), $"{a.Address} — {nic.Name}"));
        }
        catch (NetworkInformationException) { }
        return list.DistinctBy(o => o.Address).ToList();
    }

    public async Task StartAsync()
    {
        if (IsRunning || IsBusy) return;
        IsBusy = true;
        LastError = null;
        try
        {
            var s = _settings.Current;
            if (!IPAddress.TryParse(s.TftpBindAddress?.Trim() ?? "0.0.0.0", out var address) || address.AddressFamily != AddressFamily.InterNetwork)
                throw new TftpStartException($"“{s.TftpBindAddress}” is not an IPv4 address. Use 0.0.0.0 for all adapters.");
            var root = ResolveRoot(s.TftpRootFolder);
            if (string.IsNullOrWhiteSpace(s.TftpRootFolder) || !Directory.Exists(root)) Directory.CreateDirectory(root);
            var server = new TftpServer(new TftpServerOptions
            {
                RootFolder = root,
                BindAddress = address,
                Port = s.TftpPort,
                AllowUploads = s.TftpAllowUploads,
                AllowOverwrite = s.TftpAllowOverwrite,
            });
            server.TransferStarted += (_, t) => Hub.OnUi(() => OnStarted(t));
            server.TransferEnded += (_, t) => Hub.OnUi(() => OnEnded(t));
            server.Log += (_, line) => Hub.OnUi(() => AddLog(line));
            await Task.Run(server.Start);
            _server = server;
            IsRunning = true;
            StatusText = $"Running on {(address.Equals(IPAddress.Any) ? "all adapters" : address.ToString())}, UDP {s.TftpPort}";
            _refresh.Start();
            _log.Info("tftp", $"TFTP server started on {address}:{s.TftpPort}, folder {root}, uploads {(s.TftpAllowUploads ? "on" : "off")}");
            _audit.Record(AuditKind.Security, $"TFTP server started on {address}:{s.TftpPort} ({(s.TftpAllowUploads ? "uploads allowed" : "read-only")})");
        }
        catch (Exception ex) when (ex is TftpStartException or IOException or UnauthorizedAccessException)
        {
            LastError = ex.Message;
            StatusText = "Not running";
            AddLog("Could not start: " + ex.Message);
            throw new TftpStartException(ex.Message, ex);
        }
        finally { IsBusy = false; }
    }

    public async Task StopAsync()
    {
        if (_server == null) return;
        IsBusy = true;
        try
        {
            var s = _server;
            _server = null;
            await s.StopAsync();
            _audit.Record(AuditKind.Security, "TFTP server stopped");
        }
        finally
        {
            IsRunning = false;
            IsBusy = false;
            StatusText = "Stopped";
            _refresh.Stop();
            foreach (var r in Transfers) r.Refresh();
            OnPropertyChanged(nameof(ActiveCount));
        }
    }

    public async Task RestartAsync()
    {
        if (!IsRunning) return;
        await StopAsync();
        await StartAsync();
    }

    /// <summary>
    /// Runs a client GET (upload = false) or PUT (upload = true) transfer against a TFTP server. The transfer is
    /// added to the same Transfers list and server log as requests served by the built-in TFTP server.
    /// </summary>
    public async Task<TftpTransfer> RunClientTransferAsync(bool upload, string host, int port, string remoteFile, string localPath, System.Net.IPEndPoint server, CancellationToken ct)
    {
        var transfer = new TftpTransfer
        {
            Client = server,
            FileName = remoteFile,
            Direction = upload ? TftpDirection.Upload : TftpDirection.Download,
        };
        if (upload)
        {
            try { transfer.ReportProgress(0, new FileInfo(localPath).Length); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        var verb = upload ? "PUT" : "GET";
        Hub.OnUi(() =>
        {
            OnStarted(transfer);
            AddLog($"Client {verb} {remoteFile} {(upload ? "to" : "from")} {host} ({server.Address}) started");
        });
        var progress = new Progress<TftpClientProgress>(p => Hub.OnUi(() =>
        {
            transfer.ReportProgress(p.Bytes, p.TotalBytes);
            Transfers.FirstOrDefault(r => r.Transfer.Id == transfer.Id)?.Refresh();
        }));
        try
        {
            var client = new TftpClient();
            if (upload) await client.UploadAsync(server, remoteFile, localPath, progress, ct).ConfigureAwait(false);
            else await client.DownloadAsync(server, remoteFile, localPath, progress, ct).ConfigureAwait(false);
            Hub.OnUi(() =>
            {
                if (transfer.TotalBytes is not { } total || total == 0) transfer.ReportProgress(transfer.Bytes, upload ? transfer.Bytes : null);
                transfer.MarkCompleted();
                OnEnded(transfer);
                AddLog($"Client {verb} {remoteFile} {(upload ? "to" : "from")} {host} completed ({TftpTransferRow.Bytes(transfer.Bytes)})");
            });
        }
        catch (OperationCanceledException)
        {
            Hub.OnUi(() =>
            {
                transfer.MarkFailed("Cancelled.");
                OnEnded(transfer);
                AddLog($"Client {verb} {remoteFile} {(upload ? "to" : "from")} {host} cancelled");
            });
            throw;
        }
        catch (Exception ex)
        {
            Hub.OnUi(() =>
            {
                transfer.MarkFailed(ex.Message);
                OnEnded(transfer);
                AddLog($"Client {verb} {remoteFile} {(upload ? "to" : "from")} {host} failed: {ex.Message}");
            });
            throw;
        }
        return transfer;
    }

    public void ClearFinished()
    {
        foreach (var r in Transfers.Where(r => !r.IsRunning).ToList()) Transfers.Remove(r);
    }

    private void OnStarted(TftpTransfer t)
    {
        Transfers.Insert(0, new TftpTransferRow(t));
        while (Transfers.Count > 200)
        {
            var old = Transfers.LastOrDefault(r => !r.IsRunning);
            if (old == null) break;
            Transfers.Remove(old);
        }
        OnPropertyChanged(nameof(ActiveCount));
    }

    private void OnEnded(TftpTransfer t)
    {
        Transfers.FirstOrDefault(r => r.Transfer.Id == t.Id)?.Refresh();
        OnPropertyChanged(nameof(ActiveCount));
        var verb = t.Direction == TftpDirection.Download ? "TFTP download" : "TFTP upload";
        if (t.State == TftpTransferState.Completed)
            _audit.Record(AuditKind.TransferCompleted, $"{verb} of {t.FileName} by {t.Client.Address} ({t.Bytes:N0} bytes)", host: t.Client.Address.ToString());
        else
            _audit.Record(AuditKind.TransferFailed, $"{verb} of {t.FileName} by {t.Client.Address} failed: {t.Error}", host: t.Client.Address.ToString());
    }

    private void AddLog(string line)
    {
        LogLines.Insert(0, $"{DateTime.Now:HH:mm:ss}  {line}");
        while (LogLines.Count > 300) LogLines.RemoveAt(LogLines.Count - 1);
        _log.Debug("tftp", line);
    }
}
