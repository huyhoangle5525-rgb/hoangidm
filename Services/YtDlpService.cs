using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using HoangIDM.Models;

namespace HoangIDM.Services;

public class YtDlpService
{
    private static readonly Regex ProgressRegex = new(
        @"\[download\]\s+(\d+(?:\.\d+)?)%(?:\s+of\s+~?\s*([\d.]+\s*[KMGTP]?i?B))?(?:\s+at\s+([\d.]+\s*[KMGTP]?i?B/s))?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DestRegex = new(
        @"\[download\]\s+Destination:\s+(.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex MergerRegex = new(
        @"\[Merger\]\s+Merging formats into\s+""(.+)""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static async Task<bool> IsAvailableAsync(string ytDlpPath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ytDlpPath,
                Arguments = "--version",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            await proc.WaitForExitAsync();
            return proc.ExitCode == 0;
        }
        catch { return false; }
    }

    public async Task DownloadAsync(
        DownloadItem item,
        string ytDlpPath,
        Action<DownloadItem> onProgress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(item.SaveFolder);

        string formatArg = item.Quality switch
        {
            "1080p" => "-f \"bestvideo[height<=1080]+bestaudio/best[height<=1080]\" --merge-output-format mp4",
            "720p" => "-f \"bestvideo[height<=720]+bestaudio/best[height<=720]\" --merge-output-format mp4",
            "audio" => "-x --audio-format mp3",
            _ => "-f \"bestvideo+bestaudio/best\" --merge-output-format mp4"
        };

        string outTemplate = Path.Combine(item.SaveFolder, "%(title)s.%(ext)s");
        string progressTpl = "--progress-template \"download:HIDM|%(progress._percent_str)s|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s\"";
        string headerArgs = "--encoding utf-8 --print \"after_move:HIDM_FILE|%(filepath)s\" --user-agent \"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36\"";
        if (!string.IsNullOrWhiteSpace(item.Referer) && Uri.TryCreate(item.Referer, UriKind.Absolute, out _))
            headerArgs += $" --referer \"{item.Referer}\"";
        string args = $"--newline --no-playlist --continue {headerArgs} {formatArg} {progressTpl} -o \"{outTemplate}\" \"{item.Url}\"";

        var psi = new ProcessStartInfo
        {
            FileName = ytDlpPath,
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            CreateNoWindow = true
        };
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Không thể khởi chạy yt-dlp. Hãy cài đặt yt-dlp trước.");

        await using var reg = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        });

        string lastError = string.Empty;
        var lastSampleTime = DateTime.UtcNow;
        long lastSampleBytes = 0;
        double smoothedSpeed = 0;

        var stdoutTask = Task.Run(async () =>
        {
            while (await proc.StandardOutput.ReadLineAsync() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;

                // Guaranteed exact UTF-8 final filepath after yt-dlp merges video+audio
                if (line.StartsWith("HIDM_FILE|", StringComparison.Ordinal))
                {
                    var finalPath = line["HIDM_FILE|".Length..].Trim();
                    if (!string.IsNullOrWhiteSpace(finalPath))
                    {
                        var dir = Path.GetDirectoryName(finalPath);
                        if (!string.IsNullOrWhiteSpace(dir)) item.SaveFolder = dir;
                        item.FileName = Path.GetFileName(finalPath);
                        if (File.Exists(finalPath))
                        {
                            var len = new FileInfo(finalPath).Length;
                            item.TotalBytes = len;
                            item.DownloadedBytes = len;
                        }
                        onProgress(item);
                    }
                    continue;
                }

                // Preferred: exact machine-readable progress template
                if (line.StartsWith("HIDM|", StringComparison.Ordinal))
                {
                    var parts = line.Split('|');
                    if (parts.Length >= 6)
                    {
                        var pctStr = parts[1].Replace("%", "").Trim();
                        if (double.TryParse(pctStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                            item.ManualPercent = pct;

                        if (long.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var dlBytes) && dlBytes >= 0)
                            item.DownloadedBytes = dlBytes;

                        if (long.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var totBytes) && totBytes > 0)
                            item.TotalBytes = totBytes;
                        else if (long.TryParse(parts[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var estBytes) && estBytes > 0)
                            item.TotalBytes = estBytes;

                        double speed = 0;
                        if (double.TryParse(parts[5].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var rawSpeed) && rawSpeed > 0)
                        {
                            speed = rawSpeed;
                        }
                        else
                        {
                            // Fallback speed calculation from byte delta
                            var now = DateTime.UtcNow;
                            var dt = (now - lastSampleTime).TotalSeconds;
                            if (dt >= 0.3 && item.DownloadedBytes >= lastSampleBytes)
                            {
                                speed = (item.DownloadedBytes - lastSampleBytes) / dt;
                                lastSampleTime = now;
                                lastSampleBytes = item.DownloadedBytes;
                            }
                        }

                        if (speed > 0)
                        {
                            smoothedSpeed = smoothedSpeed <= 0 ? speed : smoothedSpeed * 0.55 + speed * 0.45;
                            item.SpeedBytesPerSec = smoothedSpeed;
                        }

                        item.DetailNote = item.EtaDisplay.Length > 0
                            ? $"yt-dlp • {item.EtaDisplay}"
                            : $"yt-dlp • {item.ProgressPercent:0.0}%";
                        onProgress(item);
                    }
                    continue;
                }

                var destMatch = DestRegex.Match(line);
                if (destMatch.Success)
                {
                    item.FileName = Path.GetFileName(destMatch.Groups[1].Value.Trim());
                    onProgress(item);
                    continue;
                }

                var mergeMatch = MergerRegex.Match(line);
                if (mergeMatch.Success)
                {
                    item.FileName = Path.GetFileName(mergeMatch.Groups[1].Value.Trim());
                    item.DetailNote = "Đang ghép video & âm thanh...";
                    onProgress(item);
                    continue;
                }

                // Fallback regex for any standard [download] lines
                var m = ProgressRegex.Match(line);
                if (m.Success)
                {
                    if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                        item.ManualPercent = pct;

                    if (m.Groups[2].Success)
                    {
                        var total = ParseSizeToBytes(m.Groups[2].Value);
                        if (total > 0)
                        {
                            item.TotalBytes = total;
                            item.DownloadedBytes = (long)(total * (item.ManualPercent / 100.0));
                        }
                    }

                    if (m.Groups[3].Success)
                    {
                        var sp = ParseSizeToBytes(m.Groups[3].Value.Replace("/s", ""));
                        if (sp > 0)
                        {
                            smoothedSpeed = smoothedSpeed <= 0 ? sp : smoothedSpeed * 0.55 + sp * 0.45;
                            item.SpeedBytesPerSec = smoothedSpeed;
                        }
                    }

                    item.DetailNote = $"yt-dlp • {item.ManualPercent:0.0}%";
                    onProgress(item);
                }
            }
        }, CancellationToken.None);

        var stderrTask = Task.Run(async () =>
        {
            while (await proc.StandardError.ReadLineAsync() is { } err)
            {
                if (!string.IsNullOrWhiteSpace(err)) lastError = err;
            }
        }, CancellationToken.None);

        await proc.WaitForExitAsync(ct);
        await Task.WhenAll(stdoutTask, stderrTask);
        ct.ThrowIfCancellationRequested();

        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException(HumanizeError(lastError, proc.ExitCode));
        }

        if (item.TotalBytes <= 0 && !string.IsNullOrEmpty(item.FullPath) && File.Exists(item.FullPath))
        {
            item.TotalBytes = new FileInfo(item.FullPath).Length;
            item.DownloadedBytes = item.TotalBytes;
        }

        if (item.TotalBytes <= 0 && item.DownloadedBytes <= 0 &&
            (string.IsNullOrEmpty(item.FullPath) || !File.Exists(item.FullPath)))
        {
            throw new InvalidOperationException(
                "Không tìm thấy video ở đường dẫn này — hãy mở thẳng trang phát video (ví dụ youtube.com/watch?v=...) thay vì trang chủ.");
        }

        item.DetailNote = string.Empty;
        item.SpeedBytesPerSec = 0;
        item.ManualPercent = 100;
        onProgress(item);
    }

    private static string HumanizeError(string raw, int exitCode)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return $"Tải thất bại (yt-dlp mã lỗi {exitCode}).";

        var lower = raw.ToLowerInvariant();
        if (lower.Contains("drm") || lower.Contains("widevine") || lower.Contains("protected"))
            return "Video có bảo vệ DRM/mã hóa — HoangIDM không hỗ trợ vượt DRM.";
        if (lower.Contains("unsupported url"))
            return "URL trang nhúng chưa được hỗ trợ — hãy bấm icon tiện ích HoangIDM để chọn luồng .mp4/.m3u8.";
        if (lower.Contains("logged-in") || lower.Contains("sign in") || lower.Contains("cookies"))
            return "Trang web này yêu cầu đăng nhập mới xem/tải được video.";
        if (lower.Contains("403") || lower.Contains("forbidden"))
            return "Máy chủ chặn truy cập (403 Forbidden) — link có thể đã hết hạn hoặc chặn tải trực tiếp.";
        if (lower.Contains("404") || lower.Contains("not found"))
            return "Không tìm thấy video (404) — video có thể đã bị xóa hoặc đổi đường dẫn.";
        if (lower.Contains("500") || lower.Contains("internal server error"))
            return "Máy chủ video báo lỗi 500 — luồng có thể hết hạn hoặc yêu cầu phiên/cookie riêng của trình duyệt.";
        return raw;
    }

    private static long ParseSizeToBytes(string text)
    {
        var m = Regex.Match(text.Trim(), @"([\d.]+)\s*([KMGTP]?i?B)", RegexOptions.IgnoreCase);
        if (!m.Success) return 0;
        if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
            return 0;

        return m.Groups[2].Value.ToUpperInvariant() switch
        {
            "KB" or "KIB" => (long)(val * 1024),
            "MB" or "MIB" => (long)(val * 1024 * 1024),
            "GB" or "GIB" => (long)(val * 1024 * 1024 * 1024),
            "TB" or "TIB" => (long)(val * 1024L * 1024 * 1024 * 1024),
            _ => (long)val
        };
    }
}
