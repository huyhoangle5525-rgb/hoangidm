using System.IO;
using System.Net.Http;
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
    private readonly string _referer;
    private readonly string _previewTitle;
    private readonly string _previewThumbnail;
    private readonly int _previewDuration;
    private readonly string _previewResolution;
    private CancellationTokenSource? _thumbCts;

    private static readonly HttpClient PreviewHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(6)
    };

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

        Loaded += (_, _) => UrlBox.Focus();
        Closed += (_, _) =>
        {
            try { _thumbCts?.Cancel(); } catch { }
            _thumbCts?.Dispose();
        };
    }

    private void SetupPreviewCard(string? url, string? preferredMode)
    {
        bool hasPreview =
            !string.IsNullOrWhiteSpace(_previewThumbnail) ||
            !string.IsNullOrWhiteSpace(_previewTitle) ||
            _previewDuration > 0 ||
            !string.IsNullOrWhiteSpace(_previewResolution);

        if (!hasPreview) return;

        PreviewCard.Visibility = Visibility.Visible;
        PreviewTitleText.Text = !string.IsNullOrWhiteSpace(_previewTitle)
            ? _previewTitle
            : DownloadEngine.GuessFileNameFromUrl(url ?? string.Empty);

        var metaParts = new List<string>
        {
            string.Equals(preferredMode, "ytdlp", StringComparison.OrdinalIgnoreCase)
                ? "Stream (yt-dlp)"
                : "Video trực tiếp"
        };

        if (!string.IsNullOrWhiteSpace(_previewResolution))
            metaParts.Add(_previewResolution);

        if (_previewDuration > 0)
        {
            var durStr = FormatDuration(_previewDuration);
            metaParts.Add(durStr);
            PreviewDurationText.Text = durStr;
            PreviewDurationBadge.Visibility = Visibility.Visible;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            metaParts.Add(uri.Host.Replace("www.", ""));

        PreviewMetaText.Text = string.Join("  •  ", metaParts);

        if (!string.IsNullOrWhiteSpace(_previewThumbnail))
        {
            _thumbCts = new CancellationTokenSource();
            _ = LoadPreviewThumbnailAsync(_previewThumbnail, _thumbCts.Token);
        }
    }

    private async Task LoadPreviewThumbnailAsync(string source, CancellationToken ct)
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
                if (!resp.IsSuccessStatusCode) return;
                bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            }

            if (bytes == null || bytes.Length == 0 || ct.IsCancellationRequested) return;

            var bmp = await Task.Run(() =>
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

            if (ct.IsCancellationRequested) return;

            await Dispatcher.InvokeAsync(() =>
            {
                PreviewImage.Source = bmp;
                PreviewImage.Visibility = Visibility.Visible;
                PreviewFallback.Visibility = Visibility.Collapsed;
            });
        }
        catch
        {
            // Keep the clean vector fallback icon if preview image cannot be fetched
        }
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
        StartImmediately = startNow;
        DialogResult = true;
    }
}
