using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Infrastructure.Tftp;

namespace SessionCTRL.App.ViewModels;

/// <summary>The TFTP server tab: one-screen setup (folder, address, port, uploads) and a live transfer list.</summary>
public sealed partial class TftpViewModel : TabViewModel
{
    private readonly Hub _hub;
    private bool _loading;

    public TftpViewModel(Hub hub)
    {
        _hub = hub;
        Title = "TFTP server & client";
        Addresses = TftpService.AddressOptions();
        Load();
        hub.Tftp.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TftpService.IsRunning) or nameof(TftpService.IsBusy))
            {
                if (e.PropertyName == nameof(TftpService.IsRunning)) _changedWhileRunning = false;
                OnPropertyChanged(nameof(NeedsRestart));
                OnPropertyChanged(nameof(IsRunning));
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(StartStopText));
                OnPropertyChanged(nameof(Hint));
                ToggleCommand.NotifyCanExecuteChanged();
            }
        };
    }

    public override string IconKey => "Icon.Server";
    public TftpService Service => _hub.Tftp;
    public IReadOnlyList<TftpAddressOption> Addresses { get; private set; }

    [ObservableProperty] private string _rootFolder = "";
    [ObservableProperty] private TftpAddressOption? _address;
    [ObservableProperty] private string _portText = "69";
    [ObservableProperty] private bool _allowUploads;
    [ObservableProperty] private bool _allowOverwrite;
    [ObservableProperty] private bool _autoStart;
    [ObservableProperty] private string? _portError;

    public bool IsRunning => _hub.Tftp.IsRunning;
    public bool IsBusy => _hub.Tftp.IsBusy;
    public string StartStopText => IsRunning ? "Stop server" : "Start server";
    public string EffectiveFolder => TftpService.ResolveRoot(RootFolder);

    /// <summary>What a client should type, e.g. "tftp -i 192.168.1.20 GET file.bin".</summary>
    public string Hint
    {
        get
        {
            var addr = Address?.Address is "0.0.0.0" or null ? Addresses.Skip(1).FirstOrDefault()?.Address ?? "this-pc" : Address.Address;
            var port = int.TryParse(PortText, out var p) && p != 69 ? $" (port {p})" : "";
            return $"From a client: tftp -i {addr} GET <file>{port}. Files come from {EffectiveFolder}.";
        }
    }

    private void Load()
    {
        _loading = true;
        var s = _hub.Settings.Current;
        RootFolder = s.TftpRootFolder;
        Address = Addresses.FirstOrDefault(a => a.Address == s.TftpBindAddress)
            ?? (s.TftpBindAddress is { Length: > 0 } custom && custom != "0.0.0.0" ? AddCustomAddress(custom) : Addresses[0]);
        PortText = s.TftpPort.ToString();
        AllowUploads = s.TftpAllowUploads;
        AllowOverwrite = s.TftpAllowOverwrite;
        AutoStart = s.TftpAutoStart;
        _loading = false;
    }

    private TftpAddressOption AddCustomAddress(string address)
    {
        var o = new TftpAddressOption(address, $"{address} — not on this PC right now");
        Addresses = Addresses.Append(o).ToList();
        return o;
    }

    partial void OnRootFolderChanged(string value) { Save(); OnPropertyChanged(nameof(EffectiveFolder)); OnPropertyChanged(nameof(Hint)); }
    partial void OnAddressChanged(TftpAddressOption? value) { Save(); OnPropertyChanged(nameof(Hint)); }
    partial void OnAllowUploadsChanged(bool value) { if (!value) AllowOverwrite = false; Save(); }
    partial void OnAllowOverwriteChanged(bool value) => Save();
    partial void OnAutoStartChanged(bool value) => Save();
    partial void OnPortTextChanged(string value)
    {
        PortError = int.TryParse(value, out var p) && p is >= 1 and <= 65535 ? null : "Enter a port from 1 to 65535.";
        if (PortError == null) Save();
        OnPropertyChanged(nameof(Hint));
    }

    private void Save()
    {
        if (_loading) return;
        var port = int.TryParse(PortText, out var p) && p is >= 1 and <= 65535 ? p : _hub.Settings.Current.TftpPort;
        _hub.Settings.Update(s =>
        {
            s.TftpRootFolder = RootFolder.Trim();
            s.TftpBindAddress = Address?.Address ?? "0.0.0.0";
            s.TftpPort = port;
            s.TftpAllowUploads = AllowUploads;
            s.TftpAllowOverwrite = AllowUploads && AllowOverwrite;
            s.TftpAutoStart = AutoStart;
        });
        if (IsRunning) _changedWhileRunning = true;
        OnPropertyChanged(nameof(NeedsRestart));
    }

    private bool _changedWhileRunning;

    /// <summary>True when settings changed while the server runs (they apply on restart).</summary>
    public bool NeedsRestart => IsRunning && _changedWhileRunning;

    [RelayCommand(CanExecute = nameof(CanToggle))]
    private void Toggle() => _hub.Fire(async () =>
    {
        if (IsRunning) { await _hub.Tftp.StopAsync(); return; }
        try
        {
            await _hub.Tftp.StartAsync();
            _hub.Notify.Success("TFTP server is running", _hub.Tftp.StatusText + ". Windows may ask whether to allow SessionCTRL through the firewall.");
        }
        catch (TftpStartException ex) { _hub.Notify.Error("TFTP server did not start", ex.Message); }
    });

    private bool CanToggle() => !IsBusy && (IsRunning || PortError == null);

    [RelayCommand]
    private void Restart() => _hub.Fire(async () =>
    {
        try { await _hub.Tftp.RestartAsync(); _changedWhileRunning = false; OnPropertyChanged(nameof(NeedsRestart)); _hub.Notify.Info("TFTP server restarted", _hub.Tftp.StatusText); }
        catch (TftpStartException ex) { _hub.Notify.Error("TFTP server did not start", ex.Message); }
    });

    [RelayCommand]
    private void BrowseFolder()
    {
        var picked = FilePicker.Folder("Choose the folder TFTP clients can read from", EffectiveFolder);
        if (picked != null) RootFolder = picked;
    }

    [RelayCommand]
    private void OpenFolder()
    {
        var folder = EffectiveFolder;
        try
        {
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _hub.Notify.Error("Could not open the folder", ex.Message); }
    }

    [RelayCommand]
    private void UseDefaultFolder() => RootFolder = "";

    [RelayCommand]
    private void RefreshAddresses()
    {
        var current = Address?.Address;
        Addresses = TftpService.AddressOptions();
        OnPropertyChanged(nameof(Addresses));
        _loading = true;
        Address = Addresses.FirstOrDefault(a => a.Address == current) ?? Addresses[0];
        _loading = false;
    }

    [RelayCommand] private void ClearFinished() => _hub.Tftp.ClearFinished();

    // ------------------------------------------------------------------ TFTP client (GET / PUT)

    private CancellationTokenSource? _clientCts;

    [ObservableProperty] private string _clientHost = "";
    [ObservableProperty] private string _clientPortText = "69";
    [ObservableProperty] private string _clientRemoteFile = "";
    [ObservableProperty] private string _clientLocalFile = "";
    [ObservableProperty] private string? _clientStatus;
    [ObservableProperty] private string? _clientError;
    [ObservableProperty] private bool _isClientBusy;

    public bool IsClientIdle => !IsClientBusy;
    public bool HasClientStatus => !string.IsNullOrEmpty(ClientStatus);
    public bool HasClientError => !string.IsNullOrEmpty(ClientError);

    partial void OnIsClientBusyChanged(bool value) => OnPropertyChanged(nameof(IsClientIdle));
    partial void OnClientStatusChanged(string? value) => OnPropertyChanged(nameof(HasClientStatus));
    partial void OnClientErrorChanged(string? value) => OnPropertyChanged(nameof(HasClientError));

    [RelayCommand]
    private void BrowseClientLocalFile()
    {
        var files = FilePicker.Open("Choose the local file to upload", "All files (*.*)|*.*", initialDir: ExistingClientFolder());
        if (files.Length == 0) return;
        ClientLocalFile = files[0];
        if (string.IsNullOrWhiteSpace(ClientRemoteFile)) ClientRemoteFile = Path.GetFileName(files[0]);
        ClientError = null;
    }

    private string? ExistingClientFolder()
    {
        var path = (ClientLocalFile ?? "").Trim();
        if (path.Length == 0) return null;
        if (Directory.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path);
        return dir != null && Directory.Exists(dir) ? dir : null;
    }

    [RelayCommand]
    private void ClientDownload() => _hub.Fire(() => RunClientAsync(upload: false), "TFTP download failed");

    [RelayCommand]
    private void ClientUpload() => _hub.Fire(() => RunClientAsync(upload: true), "TFTP upload failed");

    [RelayCommand]
    private void CancelClientTransfer() => _clientCts?.Cancel();

    private async Task RunClientAsync(bool upload)
    {
        if (IsClientBusy) return;
        ClientError = null;
        var host = (ClientHost ?? "").Trim();
        if (host.Length == 0) { ClientError = "Enter the TFTP server host name or IP address."; return; }
        if (!int.TryParse((ClientPortText ?? "").Trim(), out var port) || port is < 1 or > 65535)
        {
            ClientError = "Enter the UDP port of the TFTP server (standard: 69).";
            return;
        }
        var remote = (ClientRemoteFile ?? "").Trim().TrimStart('/');
        var local = (ClientLocalFile ?? "").Trim().Trim('"');
        if (!upload)
        {
            if (remote.Length == 0) { ClientError = "Enter the file name to download from the server."; return; }
            var suggested = local.Length > 0 ? Path.GetFileName(local) : remote;
            var picked = FilePicker.Save("Save downloaded file as", "All files (*.*)|*.*", suggested.Length > 0 ? suggested : "download.bin");
            if (picked == null) return;
            local = picked;
            ClientLocalFile = picked;
        }
        else
        {
            if (local.Length == 0) { ClientError = "Choose the local file to upload."; return; }
            if (!File.Exists(local)) { ClientError = $"The local file “{local}” does not exist."; return; }
            if (remote.Length == 0) { remote = Path.GetFileName(local); ClientRemoteFile = remote; }
        }

        IsClientBusy = true;
        ClientStatus = $"{(upload ? "Uploading" : "Downloading")} {remote} {(upload ? "to" : "from")} {host}…";
        _clientCts = new CancellationTokenSource();
        var ct = _clientCts.Token;
        try
        {
            var server = await TftpClient.ResolveAsync(host, port, ct);
            var transfer = await _hub.Tftp.RunClientTransferAsync(upload, host, port, remote, local, server, ct);
            ClientStatus = $"{remote}: {(upload ? "uploaded to" : "downloaded from")} {host} ({TftpTransferRow.Bytes(transfer.Bytes)}). The transfer is listed below.";
            _hub.Notify.Success(upload ? "TFTP upload complete" : "TFTP download complete", $"{remote} {(upload ? "to" : "from")} {host}: {TftpTransferRow.Bytes(transfer.Bytes)}.");
        }
        catch (OperationCanceledException)
        {
            ClientStatus = "Transfer cancelled.";
            _hub.Notify.Info("TFTP transfer cancelled", remote);
        }
        catch (Exception ex)
        {
            ClientError = ex.Message;
            ClientStatus = "Transfer failed.";
            _hub.Notify.Error(upload ? "TFTP upload failed" : "TFTP download failed", ex.Message);
        }
        finally
        {
            IsClientBusy = false;
            _clientCts?.Dispose();
            _clientCts = null;
        }
    }

    [RelayCommand]
    private void CopyHint()
    {
        try { System.Windows.Clipboard.SetText(Hint); } catch (System.Runtime.InteropServices.COMException) { }
    }
}
