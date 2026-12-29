using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using HoangIDM.Models;
using HoangIDM.Services;
using Microsoft.Win32;

namespace HoangIDM.Views;

public partial class AddDownloadWindow : Window
{
    public DownloadItem? CreatedItem { get; private set; }
    public bool StartImmediately { get; private set; }
    private readonly AppSettings _settings;
    private readonly string _referer;
    private readonly string _previewTitle;
    private readonly string _previewThumbnail;
    private readonly int _previewDuration;
    private readonly string _previewResolution;
    private readonly string? _preferredMode;
    private CancellationTokenSource? _thumbCts;
    private byte[]? _resolvedThumbBytes;

    private static readonly HttpClient PreviewHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    private static readonly string PreviewLogPath = Path.Combine(StorageService.AppDataDir, "preview_debug.log");

    public AddDownloadWindow(
        AppSettings settings,
        string? initialUrl = null,
        string? preferredMode = null,
        string? preferredQuality = null,
        string? referer = null,
        string? title = null,
        string? thumbnail = null,
        int duration = 0,
        string? resolution = null)
    {
        InitializeComponent();
        _settings = settings;
        _preferredMode = preferredMode;
        _referer = referer ?? string.Empty;
        _previewTitle = (title ?? string.Empty).Trim();
        _previewThumbnail = (thumbnail ?? string.Empty).Trim();
        _previewDuration = duration > 0 ? duration : 0;
        _previewResolution = (resolution ?? string.Empty).Trim();

        FolderBox.Text = settings.DefaultDownloadFolder;

        foreach (ComboBoxItem item in SegmentsCombo.Items)
        {
            if (item.Tag is string s && int.TryParse(s, out int n) && n == settings.DefaultSegments)
            {
                item.IsSelected = true;
                break;
            }
        }

        if (!string.IsNullOrWhiteSpace(preferredQuality))
        {
            foreach (ComboBoxItem qItem in QualityCombo.Items)
            {
                if (qItem.Tag is string q && string.Equals(q, preferredQuality, StringComparison.OrdinalIgnoreCase))
                {
                    qItem.IsSelected = true;
                    break;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(initialUrl))
        {
            UrlBox.Text = initialUrl.Trim();
            if (string.Equals(preferredMode, "ytdlp", StringComparison.OrdinalIgnoreCase))
            {
                YtDlpRadio.IsChecked = true;
                FileNameBox.Text = "(Tự đặt theo tiêu đề video)";
            }
            else
            {
                AutoDetectMode(UrlBox.Text);
            }
        }

        SetupPreviewCard(initialUrl, preferredMode);
        SyncModeControls();

        SourceInitialized += (_, _) => WindowThemeHelper.ApplyTitleBarTheme(this, _settings.IsDarkTheme);
        Loaded += (_, _) => UrlBox.Focus();
        Closed += (_, _) =>
        {
            try { _thumbCts?.Cancel(); } catch { }
            _thumbCts?.Dispose();
        };
    }

    private static void LogPreview(string message)
    {
        try
        {
            Directory.CreateDirectory(StorageService.AppDataDir);
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}";
            File.AppendAllText(PreviewLogPath, line, Encoding.UTF8);
        }
        catch { }
    }

    private static string? ExtractYouTubeId(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var m = Regex.Match(url, @"(?:youtube\.com/(?:watch\?.*?v=|shorts/|embed/)|youtu\.be/)([A-Za-z0-9_-]{11})");
        return m.Success ? m.Groups[1].Value : null;
    }

    private static bool LooksLikeVideoUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        var lower = url.ToLowerInvariant();
        return lower.Contains(".mp4") || lower.Contains(".webm") || lower.Contains(".mov") ||
               lower.Contains(".mkv") || lower.Contains(".m3u8") || lower.Contains(".mpd");
    }

    private void SetupPreviewCard(string? url, string? preferredMode)
    {
        var ytId = ExtractYouTubeId(url) ?? ExtractYouTubeId(_referer);
        bool isYtMode = string.Equals(preferredMode, "ytdlp", StringComparison.OrdinalIgnoreCase) || YtDlpRadio.IsChecked == true;
        bool hasPreview =
            !string.IsNullOrWhiteSpace(_previewThumbnail) ||
            !string.IsNullOrWhiteSpace(_previewTitle) ||
            _previewDuration > 0 ||
            !string.IsNullOrWhiteSpace(_previewResolution) ||
            ytId != null ||
            isYtMode ||
            LooksLikeVideoUrl(url);

        if (!hasPreview || string.IsNullOrWhiteSpace(url)) return;

        PreviewCard.Visibility = Visibility.Visible;
        PreviewTitleText.Text = !string.IsNullOrWhiteSpace(_previewTitle)
            ? _previewTitle
            : DownloadEngine.GuessFileNameFromUrl(url);

        UpdatePreviewMetaText(url, preferredMode, _previewResolution, _previewDuration);

        PreviewStatusText.Visibility = Visibility.Visible;
        _thumbCts = new CancellationTokenSource();
        _ = ResolveAndLoadThumbnailAsync(url, ytId, isYtMode, _thumbCts.Token);
    }

    private void UpdatePreviewMetaText(string url, string? mode, string? resolution, int duration)
    {
        var metaParts = new List<string>
        {
            string.Equals(mode, "ytdlp", StringComparison.OrdinalIgnoreCase)
                ? "Stream (yt-dlp)"
                : "Video trực tiếp"
        };

        if (!string.IsNullOrWhiteSpace(resolution))
            metaParts.Add(resolution);

        if (duration > 0)
        {
            var durStr = FormatDuration(duration);
            metaParts.Add(durStr);
            PreviewDurationText.Text = durStr;
            PreviewDurationBadge.Visibility = Visibility.Visible;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            metaParts.Add(uri.Host.Replace("www.", ""));

        PreviewMetaText.Text = string.Join("  •  ", metaParts);
    }

    private async Task ResolveAndLoadThumbnailAsync(string url, string? ytId, bool isYtMode, CancellationToken ct)
    {
        try
        {
            // 1. Try thumbnail sent directly by extension (base64 data URI or http(s) URL)
            if (!string.IsNullOrWhiteSpace(_previewThumbnail))
            {
                if (await TryLoadThumbnailSourceAsync(_previewThumbnail, ct))
                    return;
            }

            // 2. YouTube fast direct JPEG thumbnail (always reliable & instant)
            if (!string.IsNullOrWhiteSpace(ytId) && !ct.IsCancellationRequested)
            {
                var ytThumb = $"https://i.ytimg.com/vi/{ytId}/hqdefault.jpg";
                if (await TryLoadThumbnailSourceAsync(ytThumb, ct))
                    return;
            }

            // 3. Fallback for yt-dlp mode: query real thumbnail/duration/title via yt-dlp
            if (isYtMode && !ct.IsCancellationRequested)
            {
                var info = await QueryYtDlpPreviewAsync(url, ct);
                if (info != null && !ct.IsCancellationRequested)
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (!string.IsNullOrWhiteSpace(info.Value.title) &&
                            (string.IsNullOrWhiteSpace(_previewTitle) || _previewTitle.StartsWith("http")))
                        {
                            PreviewTitleText.Text = info.Value.title;
                        }
                        if (info.Value.duration > 0 && _previewDuration <= 0)
                        {
                            UpdatePreviewMetaText(url, "ytdlp", _previewResolution, info.Value.duration);
                        }
                    });

                    if (!string.IsNullOrWhiteSpace(info.Value.thumbnail) &&
                        await TryLoadThumbnailSourceAsync(info.Value.thumbnail, ct))
                    {
                        return;
                    }
                }
            }

            // 4. Fallback for direct video / HLS stream: extract 1 frame with ffmpeg
            if (!ct.IsCancellationRequested && LooksLikeVideoUrl(url))
            {
                var frame = await ExtractRemoteFrameWithFfmpegAsync(url, ct);
                if (frame.bmp != null && !ct.IsCancellationRequested)
                {
                    await ShowPreviewBitmapAsync(frame.bmp, frame.jpgBytes);
                    return;
                }
            }

            await Dispatcher.InvokeAsync(() => PreviewStatusText.Visibility = Visibility.Collapsed);
            LogPreview($"No thumbnail resolved for url={url} extThumbLen={_previewThumbnail.Length}");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            LogPreview($"ResolveAndLoadThumbnailAsync error: {ex.Message}");
            await Dispatcher.InvokeAsync(() => PreviewStatusText.Visibility = Visibility.Collapsed);
        }
    }

    private async Task<bool> TryLoadThumbnailSourceAsync(string source, CancellationToken ct)
    {
        try
        {
            byte[]? bytes = null;

            if (source.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                var commaIdx = source.IndexOf(',');
                if (commaIdx > 0 && source[..commaIdx].Contains(";base64", StringComparison.OrdinalIgnoreCase))
                {
                    var b64 = source[(commaIdx + 1)..];
                    bytes = Convert.FromBase64String(b64);
                }
            }
            else if (Uri.TryCreate(source, UriKind.Absolute, out var uri) &&
                     (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                req.Headers.TryAddWithoutValidation("User-Agent",
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
                if (!string.IsNullOrWhiteSpace(_referer))
                    req.Headers.TryAddWithoutValidation("Referer", _referer);

                using var resp = await PreviewHttp.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    LogPreview($"HTTP {(int)resp.StatusCode} fetching thumb: {source}");
                    return false;
                }
                bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            }

            if (bytes == null || bytes.Length == 0 || ct.IsCancellationRequested) return false;

            BitmapImage? bmp = await TryDecodeBitmapAsync(bytes, ct);
            byte[] savedBytes = bytes;
            if (bmp == null && !ct.IsCancellationRequested)
            {
                // WPF BitmapImage cannot decode WebP/AVIF natively on all Windows builds -> convert to JPEG via ffmpeg
                var converted = await ConvertBytesToBitmapWithFfmpegAsync(bytes, ct);
                bmp = converted.bmp;
                if (converted.jpgBytes != null) savedBytes = converted.jpgBytes;
            }

            if (bmp == null || ct.IsCancellationRequested) return false;

            await ShowPreviewBitmapAsync(bmp, savedBytes);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            LogPreview($"TryLoadThumbnailSourceAsync error ({source[..Math.Min(80, source.Length)]}): {ex.Message}");
            return false;
        }
    }

    private static async Task<BitmapImage?> TryDecodeBitmapAsync(byte[] bytes, CancellationToken ct)
    {
        try
        {
            return await Task.Run(() =>
            {
                using var ms = new MemoryStream(bytes);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 240;
                image.StreamSource = ms;
                image.EndInit();
                image.Freeze();
                return image;
            }, ct);
        }
        catch
        {
            return null;
        }
    }

    private async Task<(BitmapImage? bmp, byte[]? jpgBytes)> ConvertBytesToBitmapWithFfmpegAsync(byte[] bytes, CancellationToken ct)
    {
        var tmpIn = Path.Combine(Path.GetTempPath(), $"hidm_prev_in_{Guid.NewGuid():N}");
        var tmpOut = Path.Combine(Path.GetTempPath(), $"hidm_prev_out_{Guid.NewGuid():N}.jpg");
        try
        {
            await File.WriteAllBytesAsync(tmpIn, bytes, ct);
            var ffmpeg = string.IsNullOrWhiteSpace(_settings.FfmpegPath) ? "ffmpeg" : _settings.FfmpegPath;
            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = $"-y -i \"{tmpIn}\" -frames:v 1 -vf \"scale=240:-1\" -q:v 4 \"{tmpOut}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return (null, null);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));
            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token);
            }
            catch
            {
                try { if (!proc.HasExited) proc.Kill(true); } catch { }
                return (null, null);
            }

            if (proc.ExitCode != 0 || !File.Exists(tmpOut) || new FileInfo(tmpOut).Length == 0)
                return (null, null);

            var jpgBytes = await File.ReadAllBytesAsync(tmpOut, ct);
            var bmp = await TryDecodeBitmapAsync(jpgBytes, ct);
            return (bmp, bmp != null ? jpgBytes : null);
        }
        catch (Exception ex)
        {
            LogPreview($"ffmpeg convert error: {ex.Message}");
            return (null, null);
        }
        finally
        {
            try { if (File.Exists(tmpIn)) File.Delete(tmpIn); } catch { }
            try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { }
        }
    }

    private async Task<(BitmapImage? bmp, byte[]? jpgBytes)> ExtractRemoteFrameWithFfmpegAsync(string url, CancellationToken ct)
    {
        var tmpOut = Path.Combine(Path.GetTempPath(), $"hidm_prev_frame_{Guid.NewGuid():N}.jpg");
        try
        {
            var ffmpeg = string.IsNullOrWhiteSpace(_settings.FfmpegPath) ? "ffmpeg" : _settings.FfmpegPath;
            var refererArg = !string.IsNullOrWhiteSpace(_referer) ? $"-headers \"Referer: {_referer}\\r\\n\" " : "";
            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = $"-y {refererArg}-ss 00:00:01 -i \"{url}\" -frames:v 1 -vf \"scale=240:-1\" -q:v 4 \"{tmpOut}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return (null, null);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token);
            }
            catch
            {
                try { if (!proc.HasExited) proc.Kill(true); } catch { }
                return (null, null);
            }

            if (proc.ExitCode != 0 || !File.Exists(tmpOut) || new FileInfo(tmpOut).Length == 0)
                return (null, null);

            var jpgBytes = await File.ReadAllBytesAsync(tmpOut, ct);
            var bmp = await TryDecodeBitmapAsync(jpgBytes, ct);
            return (bmp, bmp != null ? jpgBytes : null);
        }
        catch
        {
            return (null, null);
        }
        finally
        {
            try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { }
        }
    }

    private async Task<(string thumbnail, int duration, string title)?> QueryYtDlpPreviewAsync(string url, CancellationToken ct)
    {
        try
        {
            var ytDlp = string.IsNullOrWhiteSpace(_settings.YtDlpPath) ? "yt-dlp" : _settings.YtDlpPath;
            var refArg = !string.IsNullOrWhiteSpace(_referer) ? $"--referer \"{_referer}\" " : "";
            var psi = new ProcessStartInfo
            {
                FileName = ytDlp,
                Arguments = $"--no-playlist --encoding utf-8 {refArg}--print \"%(thumbnail)s|%(duration)s|%(title)s\" \"{url}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true
            };
            psi.Environment["PYTHONUTF8"] = "1";

            using var proc = Process.Start(psi);
            if (proc == null) return null;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            var output = await proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            try { await proc.WaitForExitAsync(timeoutCts.Token); }
            catch
            {
                try { if (!proc.HasExited) proc.Kill(true); } catch { }
                return null;
            }

            var line = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(line)) return null;

            var parts = line.Split('|', 3);
            var thumb = parts.Length > 0 && parts[0] != "NA" ? parts[0].Trim() : string.Empty;
            int dur = 0;
            if (parts.Length > 1 && double.TryParse(parts[1].Trim(), System.Globalization.CultureInfo.InvariantCulture, out var d))
                dur = (int)Math.Round(d);
            var title = parts.Length > 2 && parts[2] != "NA" ? parts[2].Trim() : string.Empty;

            return (thumb, dur, title);
        }
        catch (Exception ex)
        {
            LogPreview($"yt-dlp preview query error: {ex.Message}");
            return null;
        }
    }

    private async Task ShowPreviewBitmapAsync(BitmapImage bmp, byte[]? rawJpegOrImageBytes = null)
    {
        if (rawJpegOrImageBytes != null && rawJpegOrImageBytes.Length > 0)
            _resolvedThumbBytes = rawJpegOrImageBytes;

        await Dispatcher.InvokeAsync(() =>
        {
            PreviewImage.Source = bmp;
            PreviewImage.Visibility = Visibility.Visible;
            PreviewFallback.Visibility = Visibility.Collapsed;
            PreviewStatusText.Visibility = Visibility.Collapsed;
        });
    }

    private static string FormatDuration(int totalSeconds)
    {
        if (totalSeconds <= 0) return string.Empty;
        var ts = TimeSpan.FromSeconds(totalSeconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    private void PasteButton_Click(object sender, RoutedEventArgs e)
    {
        if (Clipboard.ContainsText())
        {
            UrlBox.Text = Clipboard.GetText().Trim();
            AutoDetectMode(UrlBox.Text);
        }
    }

    private void UrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var url = UrlBox.Text.Trim();
        if (Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            AutoDetectMode(url);
            if (DirectRadio.IsChecked == true)
                FileNameBox.Text = DownloadEngine.GuessFileNameFromUrl(url);
        }
    }

    private void AutoDetectMode(string url)
    {
        var lower = url.ToLowerInvariant();
        bool looksLikeVideoPage =
            lower.Contains("youtube.com/watch") ||
            lower.Contains("youtu.be/") ||
            lower.Contains("vimeo.com/") ||
            lower.Contains("tiktok.com/") ||
            lower.Contains("dailymotion.com/") ||
            lower.Contains(".m3u8") ||
            lower.Contains(".mpd");

        if (looksLikeVideoPage)
        {
            YtDlpRadio.IsChecked = true;
            if (string.IsNullOrWhiteSpace(FileNameBox.Text))
                FileNameBox.Text = "(Tự đặt theo tiêu đề video)";
        }
    }

    private void ModeRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (SegmentsCombo == null || QualityCombo == null || HintText == null) return;
        SyncModeControls();
    }

    private void SyncModeControls()
    {
        bool isYt = YtDlpRadio.IsChecked == true;
        SegmentsCombo.IsEnabled = !isYt;
        QualityCombo.IsEnabled = isYt;

        if (isYt)
        {
            HintText.Text = "Chế độ yt-dlp chỉ dùng cho video công khai không có DRM.";
            HintText.Visibility = Visibility.Visible;
        }
        else
        {
            HintText.Visibility = Visibility.Collapsed;
        }
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Chọn thư mục lưu file", InitialDirectory = FolderBox.Text };
        if (dlg.ShowDialog(this) == true) FolderBox.Text = dlg.FolderName;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    private void QueueButton_Click(object sender, RoutedEventArgs e) => Confirm(startNow: false);
    private void StartNowButton_Click(object sender, RoutedEventArgs e) => Confirm(startNow: true);

    private void Confirm(bool startNow)
    {
        var url = UrlBox.Text.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            HintText.Text = "Vui lòng nhập đường dẫn HTTP hoặc HTTPS hợp lệ.";
            HintText.Visibility = Visibility.Visible;
            return;
        }

        var folder = FolderBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(folder))
        {
            HintText.Text = "Vui lòng chọn thư mục lưu file.";
            HintText.Visibility = Visibility.Visible;
            return;
        }

        bool isYt = YtDlpRadio.IsChecked == true;
        int segments = 8;
        if (SegmentsCombo.SelectedItem is ComboBoxItem segItem &&
            segItem.Tag is string segStr && int.TryParse(segStr, out int parsed))
            segments = parsed;

        string quality = "best";
        if (QualityCombo.SelectedItem is ComboBoxItem qItem && qItem.Tag is string qStr)
            quality = qStr;

        string fileName = FileNameBox.Text.Trim();
        if (isYt && (string.IsNullOrWhiteSpace(fileName) || fileName.StartsWith("(")))
            fileName = $"Video_{DateTime.Now:HHmmss}";
        else if (!isYt && string.IsNullOrWhiteSpace(fileName))
            fileName = DownloadEngine.GuessFileNameFromUrl(url);
        else
            fileName = DownloadEngine.SanitizeFileName(fileName);

        CreatedItem = new DownloadItem
        {
            Url = url,
            FileName = fileName,
            SaveFolder = folder,
            Mode = isYt ? DownloadMode.YtDlpPublic : DownloadMode.DirectHttp,
            SegmentCount = segments,
            Quality = quality,
            Referer = _referer,
            Status = startNow ? DownloadStatus.Downloading : DownloadStatus.Queued
        };

        if (_resolvedThumbBytes != null && _resolvedThumbBytes.Length > 0)
        {
            try
            {
                Directory.CreateDirectory(ThumbnailService.ThumbsDir);
                var thumbPath = ThumbnailService.GetThumbPath(CreatedItem.Id);
                File.WriteAllBytes(thumbPath, _resolvedThumbBytes);
                CreatedItem.ThumbnailPath = thumbPath;
            }
            catch { }
        }

        StartImmediately = startNow;
        DialogResult = true;
    }
}
