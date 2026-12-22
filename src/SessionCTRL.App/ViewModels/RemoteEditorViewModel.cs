using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SessionCTRL.App.Services;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Sync;
using SessionCTRL.Core.Transfers;
using SessionCTRL.Infrastructure.Transfers;

namespace SessionCTRL.App.ViewModels;

/// <summary>
/// Built-in remote text editor tab: loads a small text/config file over SFTP/SCP, lets the user edit it
/// with AvalonEdit syntax highlighting and saves it back atomically after keeping the previous remote version
/// as <c>&lt;file&gt;.bak</c>. Closing with unsaved changes asks before discarding them.
/// </summary>
public sealed partial class RemoteEditorViewModel : TabViewModel, IDisposable
{
    private readonly Hub _hub;
    private CancellationTokenSource? _cts;
    private byte[] _originalBytes = Array.Empty<byte>();
    private string _originalText = "";
    private bool _utf8Bom;
    private bool _suppressDirty;
    private bool _loaded;
    private bool _disposed;

    public RemoteEditorViewModel(MainViewModel main, Hub hub, Session session, string remotePath)
    {
        _hub = hub;
        SessionModel = session;
        RemotePath = remotePath;
        FileName = SafeNames.RemoteFileName(remotePath);
        if (string.IsNullOrEmpty(FileName)) FileName = remotePath;
        Title = FileName;
        Subtitle = $"{session.Name}: {remotePath}";
        _ = LoadAsync();
    }

    public override string IconKey => "Icon.Edit";
    public Session SessionModel { get; }
    public string RemotePath { get; }
    public string FileName { get; }
    public string? SyntaxKey { get; private set; }

    [ObservableProperty] private string _text = "";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _status;
    [ObservableProperty] private string _syntaxLabel = "Plain text";
    [ObservableProperty] private string _encodingLabel = "UTF-8";
    [ObservableProperty] private string _sizeLabel = "";

    public bool IsLoaded => _loaded;
    public bool IsDirty => _loaded && !string.Equals(Text, _originalText, StringComparison.Ordinal);
    public bool CanSave => _loaded && !IsBusy && IsDirty;
    public bool CanReload => _loaded && !IsBusy;
    public string DirtyLabel => IsDirty ? "Unsaved changes" : "No unsaved changes";
    public string LocationText => $"{SessionModel.Name}:{RemotePath}";

    partial void OnTextChanged(string value)
    {
        if (_suppressDirty) return;
        RaiseDirty();
    }

    partial void OnIsBusyChanged(bool value) => RaiseDirty();

    private void RaiseDirty()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanReload));
        OnPropertyChanged(nameof(DirtyLabel));
    }

    private async Task LoadAsync()
    {
        if (_disposed) return;
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;
        IsLoading = true;
        IsBusy = true;
        Error = null;
        _loaded = false;
        RaiseDirty();
        try
        {
            using var fs = await _hub.Files.OpenAsync(SessionModel, cts.Token);
            var bytes = await RemoteFileOperations.ReadAllBytesAsync(fs, RemotePath, TextFileInspector.MaxEditableBytes, cts.Token);
            if (cts.IsCancellationRequested || _disposed) return;
            if (TextFileInspector.LooksBinary(bytes.AsSpan(0, Math.Min(bytes.Length, 8000))))
            {
                Error = "This file looks like binary data and cannot be edited as text. Use Download or Open with default app instead.";
                return;
            }
            var text = TextFileInspector.Decode(bytes, out var bom);
            var utf16 = bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF));
            _utf8Bom = bom || utf16;
            _originalBytes = bytes;
            _originalText = text;
            EncodingLabel = bom ? "UTF-8 with BOM" : utf16 ? "UTF-16" : "UTF-8";
            var sample = text.Length > 400 ? text[..400] : text;
            SyntaxKey = TextFileInspector.SyntaxKey(FileName, sample);
            var (_, label) = EditorSyntax.ForFile(FileName, sample);
            SyntaxLabel = label;
            SizeLabel = TransferJob.FormatBytes(bytes.Length);
            _suppressDirty = true;
            Text = text;
            _suppressDirty = false;
            _loaded = true;
            Status = $"Loaded {SizeLabel} · {EncodingLabel}";
            if (utf16) Status += " (saved as UTF-8 with BOM)";
            OnPropertyChanged(nameof(IsLoaded));
            OnPropertyChanged(nameof(SyntaxKey));
            RaiseDirty();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_disposed) Error = "Could not open the remote file: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) { IsLoading = false; IsBusy = false; }
        }
    }

    [RelayCommand]
    private void Save() => _hub.Fire(SaveAsync, "Could not save the remote file");

    private async Task SaveAsync()
    {
        if (!_loaded || IsBusy || _disposed) return;
        if (!IsDirty) { Status = "No changes to save."; return; }
        IsBusy = true;
        Error = null;
        Status = "Saving…";
        try
        {
            using var fs = await _hub.Files.OpenAsync(SessionModel, CancellationToken.None);
            var current = await fs.StatAsync(RemotePath, CancellationToken.None);
            byte[]? previous = null;
            if (current != null)
            {
                if (current.IsDirectory) throw new IOException("The path is a folder.");
                previous = await RemoteFileOperations.ReadAllBytesAsync(fs, RemotePath, TextFileInspector.MaxEditableBytes * 4, CancellationToken.None);
                if (!previous.AsSpan().SequenceEqual(_originalBytes))
                {
                    var ok = await _hub.Dialogs.ConfirmAsync("File changed on the server",
                        $"\"{FileName}\" was modified on {SessionModel.Name} since you opened it. Overwrite the server version with your edit? The current server version is kept as {FileName}.bak.",
                        "Overwrite", danger: true);
                    if (!ok) { Status = "Save cancelled."; return; }
                }
                await RemoteFileOperations.WriteAllBytesAtomicAsync(fs, RemotePath + ".bak", previous, null, CancellationToken.None);
            }
            var bytes = TextFileInspector.Encode(Text, _utf8Bom);
            await RemoteFileOperations.WriteAllBytesAtomicAsync(fs, RemotePath, bytes, DateTimeOffset.UtcNow, CancellationToken.None);
            _originalBytes = bytes;
            _originalText = Text;
            SizeLabel = TransferJob.FormatBytes(bytes.Length);
            var backup = previous != null ? $" · previous version saved as {FileName}.bak" : "";
            Status = $"Saved {DateTime.Now:HH:mm:ss}{backup}";
            _hub.Notify.Success("Remote file saved", $"{FileName} saved to {SessionModel.Name}:{RemotePath}" + (previous != null ? $" (backup: {FileName}.bak)" : ""));
            _hub.Audit.Record(AuditKind.SessionChanged, $"Saved remote file {RemotePath}" + (previous != null ? $" (backup {FileName}.bak)" : ""), SessionModel);
        }
        catch (Exception ex)
        {
            Error = "Could not save: " + ex.Message;
            Status = "Save failed.";
        }
        finally
        {
            IsBusy = false;
            RaiseDirty();
        }
    }

    [RelayCommand]
    private void Reload() => _hub.Fire(ReloadAsync, "Could not reload the remote file");

    private async Task ReloadAsync()
    {
        if (IsBusy || !_loaded && Error == null) return;
        if (IsDirty && !await _hub.Dialogs.ConfirmAsync("Discard unsaved changes?", $"Reload \"{FileName}\" from {SessionModel.Name} and discard your edits?", "Discard and reload", danger: true))
            return;
        Error = null;
        await LoadAsync();
    }

    public override async Task<bool> CloseAsync()
    {
        if (IsDirty && !await _hub.Dialogs.ConfirmAsync("Close unsaved changes?",
                $"\"{FileName}\" has unsaved changes that were not saved to {SessionModel.Name}. Close without saving?", "Discard changes", danger: true))
            return false;
        Dispose();
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts?.Cancel(); } catch (Exception) { }
        try { _cts?.Dispose(); } catch (Exception) { }
        _cts = null;
    }
}
