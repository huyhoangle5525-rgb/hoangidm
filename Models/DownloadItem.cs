using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace HoangIDM.Models;

public class DownloadItem : INotifyPropertyChanged
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    private string _url = string.Empty;
    public string Url
    {
        get => _url;
        set { _url = value; OnPropertyChanged(); }
    }

    private string _fileName = string.Empty;
    public string FileName
    {
        get => _fileName;
        set
        {
            _fileName = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Category));
            OnPropertyChanged(nameof(CategoryIcon));
        }
    }

    private string _saveFolder = string.Empty;
    public string SaveFolder
    {
        get => _saveFolder;
        set { _saveFolder = value; OnPropertyChanged(); OnPropertyChanged(nameof(FullPath)); }
    }

    [JsonIgnore]
    public string FullPath => string.IsNullOrWhiteSpace(SaveFolder) || string.IsNullOrWhiteSpace(FileName)
        ? string.Empty
        : Path.Combine(SaveFolder, FileName);

    public DownloadMode Mode { get; set; } = DownloadMode.DirectHttp;
    public int SegmentCount { get; set; } = 8;
    public string Quality { get; set; } = "best";
    public string Referer { get; set; } = string.Empty;
    public bool SupportsRange { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    private DownloadStatus _status = DownloadStatus.Queued;
    public DownloadStatus Status
    {
        get => _status;
        set
        {
            _status = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusLabel));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(IsActive));
            OnPropertyChanged(nameof(CanPause));
            OnPropertyChanged(nameof(CanResume));
        }
    }

    private long _totalBytes;
    public long TotalBytes
    {
        get => _totalBytes;
        set
        {
            _totalBytes = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeDisplay));
            OnPropertyChanged(nameof(ProgressPercent));
            OnPropertyChanged(nameof(ProgressDisplay));
        }
    }

    private long _downloadedBytes;
    public long DownloadedBytes
    {
        get => _downloadedBytes;
        set
        {
            _downloadedBytes = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeDisplay));
            OnPropertyChanged(nameof(ProgressPercent));
            OnPropertyChanged(nameof(ProgressDisplay));
        }
    }

    private double _speedBytesPerSec;
    [JsonIgnore]
    public double SpeedBytesPerSec
    {
        get => _speedBytesPerSec;
        set
        {
            _speedBytesPerSec = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SpeedDisplay));
            OnPropertyChanged(nameof(EtaDisplay));
            OnPropertyChanged(nameof(StatusText));
        }
    }

    private double _manualPercent;
    [JsonIgnore]
    public double ManualPercent
    {
        get => _manualPercent;
        set
        {
            _manualPercent = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ProgressPercent));
            OnPropertyChanged(nameof(ProgressDisplay));
        }
    }

    private string _errorMessage = string.Empty;
    public string ErrorMessage
    {
        get => _errorMessage;
        set
        {
            _errorMessage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
        }
    }

    private string _detailNote = string.Empty;
    [JsonIgnore]
    public string DetailNote
    {
        get => _detailNote;
        set
        {
            _detailNote = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
        }
    }

    private string _thumbnailPath = string.Empty;
    public string ThumbnailPath
    {
        get => _thumbnailPath;
        set
        {
            _thumbnailPath = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasThumbnail));
        }
    }

    [JsonIgnore]
    public bool HasThumbnail => !string.IsNullOrEmpty(_thumbnailPath) && File.Exists(_thumbnailPath);

    private bool _isConfirmingDelete;
    [JsonIgnore]
    public bool IsConfirmingDelete
    {
        get => _isConfirmingDelete;
        set { _isConfirmingDelete = value; OnPropertyChanged(); }
    }

    public List<SegmentState> Segments { get; set; } = new();

    [JsonIgnore]
    public double ProgressPercent
    {
        get
        {
            if (Status == DownloadStatus.Completed) return 100.0;
            if (TotalBytes > 0) return Math.Clamp((double)DownloadedBytes / TotalBytes * 100.0, 0, 100);
            if (_manualPercent > 0) return Math.Clamp(_manualPercent, 0, 100);
            return 0;
        }
    }

    [JsonIgnore]
    public string ProgressDisplay => $"{ProgressPercent:0.0}%";

    [JsonIgnore]
    public string SizeDisplay
    {
        get
        {
            if (TotalBytes > 0)
                return Status == DownloadStatus.Completed
                    ? FormatBytes(TotalBytes)
                    : $"{FormatBytes(DownloadedBytes)} / {FormatBytes(TotalBytes)}";
            return DownloadedBytes > 0 ? FormatBytes(DownloadedBytes) : "Chưa rõ";
        }
    }

    [JsonIgnore]
    public string SpeedDisplay =>
        Status == DownloadStatus.Downloading && SpeedBytesPerSec > 0
            ? $"{FormatBytes((long)SpeedBytesPerSec)}/s"
            : Status == DownloadStatus.Completed ? "—" : "0 B/s";

    [JsonIgnore]
    public string EtaDisplay
    {
        get
        {
            if (Status != DownloadStatus.Downloading || SpeedBytesPerSec <= 1 || TotalBytes <= 0)
                return string.Empty;
            var remaining = Math.Max(0, TotalBytes - DownloadedBytes);
            var seconds = remaining / SpeedBytesPerSec;
            if (seconds < 60) return $"Còn ~{Math.Ceiling(seconds)} giây";
            if (seconds < 3600) return $"Còn ~{Math.Floor(seconds / 60)}p {Math.Ceiling(seconds % 60)}s";
            var ts = TimeSpan.FromSeconds(seconds);
            return $"Còn ~{(int)ts.TotalHours}g {ts.Minutes}p";
        }
    }

    [JsonIgnore]
    public string StatusLabel => Status switch
    {
        DownloadStatus.Queued => "Chờ tải",
        DownloadStatus.Downloading => "Đang tải",
        DownloadStatus.Paused => "Tạm dừng",
        DownloadStatus.Completed => "Hoàn tất",
        DownloadStatus.Failed => "Lỗi",
        _ => Status.ToString()
    };

    [JsonIgnore]
    public string StatusBadgeBg => Status switch
    {
        DownloadStatus.Downloading => "#1C2040",
        DownloadStatus.Completed => "#10281B",
        DownloadStatus.Paused => "#2D2210",
        DownloadStatus.Failed => "#311517",
        _ => "#202026"
    };

    [JsonIgnore]
    public string StatusBadgeFg => Status switch
    {
        DownloadStatus.Downloading => "#8B96F0",
        DownloadStatus.Completed => "#4ADE80",
        DownloadStatus.Paused => "#FBBF24",
        DownloadStatus.Failed => "#F87171",
        _ => "#A1A1AA"
    };

    [JsonIgnore]
    public string StatusGlyph => Status switch
    {
        DownloadStatus.Completed => "✓",
        DownloadStatus.Downloading => "↓",
        DownloadStatus.Paused => "‖",
        DownloadStatus.Failed => "!",
        _ => "·"
    };

    [JsonIgnore]
    public string StatusText => Status switch
    {
        DownloadStatus.Downloading when !string.IsNullOrEmpty(DetailNote) => DetailNote,
        DownloadStatus.Downloading => string.Join(" • ", new[]
        {
            Mode == DownloadMode.YtDlpPublic ? "yt-dlp" : $"{SegmentCount} luồng",
            EtaDisplay
        }.Where(s => !string.IsNullOrEmpty(s))),
        DownloadStatus.Paused => SupportsRange ? "Tạm dừng • Có thể tiếp tục" : "Tạm dừng",
        DownloadStatus.Completed => $"Đã lưu: {SaveFolder}",
        DownloadStatus.Failed => string.IsNullOrEmpty(ErrorMessage) ? "Tải thất bại" : $"Lỗi: {ErrorMessage}",
        DownloadStatus.Queued => Mode == DownloadMode.YtDlpPublic ? "Đang chờ (yt-dlp)" : "Đang chờ tải",
        _ => ""
    };

    [JsonIgnore]
    public bool IsActive => Status == DownloadStatus.Downloading;

    [JsonIgnore]
    public bool CanPause => Status == DownloadStatus.Downloading;

    [JsonIgnore]
    public bool CanResume => Status is DownloadStatus.Paused or DownloadStatus.Queued or DownloadStatus.Failed;

    [JsonIgnore]
    public FileCategory Category => GetCategory(FileName, Mode);

    [JsonIgnore]
    public string CategoryIcon => Category switch
    {
        FileCategory.Video => "🎬",
        FileCategory.Audio => "🎵",
        FileCategory.Document => "📄",
        FileCategory.Archive => "📦",
        _ => "📁"
    };

    public static FileCategory GetCategory(string fileName, DownloadMode mode)
    {
        if (mode == DownloadMode.YtDlpPublic && string.IsNullOrEmpty(Path.GetExtension(fileName)))
            return FileCategory.Video;

        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm" or ".flv" or ".wmv" or ".m4v" => FileCategory.Video,
            ".mp3" or ".wav" or ".flac" or ".aac" or ".ogg" or ".m4a" or ".wma" => FileCategory.Audio,
            ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" or ".csv" => FileCategory.Document,
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".iso" => FileCategory.Archive,
            _ => FileCategory.Other
        };
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        string[] units = ["KB", "MB", "GB", "TB"];
        double value = bytes;
        int i = -1;
        while (value >= 1024 && i < units.Length - 1)
        {
            value /= 1024;
            i++;
        }
        return value >= 100 ? $"{value:0.#} {units[i]}" : $"{value:0.##} {units[i]}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void RefreshDisplay()
    {
        OnPropertyChanged(nameof(SizeDisplay));
        OnPropertyChanged(nameof(SpeedDisplay));
        OnPropertyChanged(nameof(EtaDisplay));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(ProgressDisplay));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(StatusBadgeBg));
        OnPropertyChanged(nameof(StatusBadgeFg));
        OnPropertyChanged(nameof(StatusGlyph));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CategoryIcon));
        OnPropertyChanged(nameof(HasThumbnail));
        OnPropertyChanged(nameof(ThumbnailPath));
    }
}
