namespace HoangIDM.Models;

public enum DownloadStatus
{
    Queued,
    Downloading,
    Paused,
    Completed,
    Failed
}

public enum DownloadMode
{
    DirectHttp,
    YtDlpPublic
}

public enum FileCategory
{
    All,
    Video,
    Audio,
    Document,
    Archive,
    Other
}

public class SegmentState
{
    public int Index { get; set; }
    public long Start { get; set; }
    public long End { get; set; }
    public long Downloaded { get; set; }

    public double Progress
    {
        get
        {
            var total = End - Start + 1;
            if (total <= 0) return 0;
            return Math.Clamp((double)Downloaded / total * 100.0, 0, 100);
        }
    }
}

public class AppSettings
{
    public string DefaultDownloadFolder { get; set; } =
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "HoangIDM_App",
            "DaTai");

    public int DefaultSegments { get; set; } = 8;
    public bool IsDarkTheme { get; set; } = false;
    public bool MonitorClipboard { get; set; } = true;
    public bool RemindInstallExtension { get; set; } = true;
    public string UpdateCheckUrl { get; set; } =
        "https://raw.githubusercontent.com/huyhoangle5525-rgb/hoangidm/main/version.json";
    public string YtDlpPath { get; set; } = "yt-dlp";
    public string FfmpegPath { get; set; } = "ffmpeg";
}
