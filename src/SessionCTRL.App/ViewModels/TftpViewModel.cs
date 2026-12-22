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
        Title = "TFTP server";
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

    [RelayCommand]
    private void CopyHint()
    {
        try { System.Windows.Clipboard.SetText(Hint); } catch (System.Runtime.InteropServices.COMException) { }
    }
}
