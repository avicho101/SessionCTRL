using System.ComponentModel;
using System.Runtime.CompilerServices;
using SessionCTRL.Core.Settings;
using SessionCTRL.Core.Transfers;

namespace SessionCTRL.Infrastructure.Transfers;

public enum TransferDirection { Upload, Download }

public enum TransferState { Queued, Running, Paused, Completed, Failed, Cancelled, Skipped }

/// <summary>A single file (or folder) transfer. Property changes may be raised from worker threads.</summary>
public sealed class TransferJob : INotifyPropertyChanged
{
    public override string ToString() => FileName ?? "";

    private TransferState _state;
    private long _transferred;
    private long _size;
    private string? _error;
    private double _speed;
    private int _attempts;
    private string _remotePath = "";
    private string _localPath = "";
    private DateTimeOffset? _completedUtc;

    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid BatchId { get; init; }
    public Guid SessionId { get; init; }
    public string SessionName { get; init; } = "";
    public TransferDirection Direction { get; init; }
    public bool IsDirectory { get; init; }
    public ConflictPolicy? ConflictOverride { get; set; }
    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Full local path of the source (upload) or destination (download).</summary>
    public string LocalPath { get => _localPath; set => Set(ref _localPath, value); }
    /// <summary>Full remote path of the destination (upload) or source (download).</summary>
    public string RemotePath { get => _remotePath; set => Set(ref _remotePath, value); }

    public TransferState State
    {
        get => _state;
        set
        {
            if (Set(ref _state, value))
            {
                OnPropertyChanged(nameof(IsActive));
                OnPropertyChanged(nameof(IsFinished));
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(EtaText));
            }
        }
    }

    public long Size { get => _size; set { if (Set(ref _size, value)) OnPropertyChanged(nameof(Progress)); } }

    public long Transferred
    {
        get => _transferred;
        set
        {
            if (Set(ref _transferred, value))
            {
                OnPropertyChanged(nameof(Progress));
                OnPropertyChanged(nameof(EtaText));
            }
        }
    }

    public string? Error { get => _error; set { if (Set(ref _error, value)) OnPropertyChanged(nameof(StateText)); } }
    public double BytesPerSecond { get => _speed; set { if (Set(ref _speed, value)) { OnPropertyChanged(nameof(SpeedText)); OnPropertyChanged(nameof(EtaText)); } } }
    public int Attempts { get => _attempts; set => Set(ref _attempts, value); }
    public DateTimeOffset? CompletedUtc { get => _completedUtc; set => Set(ref _completedUtc, value); }

    public string FileName => Direction == TransferDirection.Upload ? Path.GetFileName(LocalPath) : SafeNames.RemoteFileName(RemotePath);
    public string Source => Direction == TransferDirection.Upload ? LocalPath : $"{SessionName}:{RemotePath}";
    public string Destination => Direction == TransferDirection.Upload ? $"{SessionName}:{RemotePath}" : LocalPath;

    public bool IsActive => State is TransferState.Queued or TransferState.Running;
    public bool IsFinished => State is TransferState.Completed or TransferState.Failed or TransferState.Cancelled or TransferState.Skipped;
    public double Progress => Size > 0 ? Math.Clamp((double)Transferred / Size, 0, 1) : State == TransferState.Completed ? 1 : 0;

    public string SpeedText => State == TransferState.Running && BytesPerSecond > 0 ? FormatBytes((long)BytesPerSecond) + "/s" : "";

    public string EtaText
    {
        get
        {
            if (State != TransferState.Running || BytesPerSecond <= 1 || Size <= 0) return "";
            var remaining = TimeSpan.FromSeconds(Math.Max(0, (Size - Transferred) / BytesPerSecond));
            return remaining.TotalHours >= 1 ? remaining.ToString(@"h\:mm\:ss") : remaining.ToString(@"m\:ss");
        }
    }

    public string StateText => State switch
    {
        TransferState.Queued => "Queued",
        TransferState.Running => Attempts > 1 ? $"Transferring (retry {Attempts - 1})" : "Transferring",
        TransferState.Paused => Error ?? "Paused",
        TransferState.Completed => "Completed",
        TransferState.Failed => "Failed: " + Error,
        TransferState.Cancelled => "Cancelled",
        TransferState.Skipped => Error ?? "Skipped (already exists)",
        _ => State.ToString(),
    };

    public static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes;
        var u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{bytes} B" : $"{v:0.#} {units[u]}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}
