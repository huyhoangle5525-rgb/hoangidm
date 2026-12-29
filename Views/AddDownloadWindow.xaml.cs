using System.Windows;
using System.Windows.Controls;
using HoangIDM.Models;
using HoangIDM.Services;
using Microsoft.Win32;

namespace HoangIDM.Views;

public partial class AddDownloadWindow : Window
{
    public DownloadItem? CreatedItem { get; private set; }
    public bool StartImmediately { get; private set; }
    private readonly string _referer;

    public AddDownloadWindow(AppSettings settings, string? initialUrl = null, string? preferredMode = null, string? preferredQuality = null, string? referer = null)
    {
        InitializeComponent();
        _referer = referer ?? string.Empty;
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

        SyncModeControls();
        Loaded += (_, _) => UrlBox.Focus();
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
