using System.Windows;
using System.Windows.Controls;
using HoangIDM.Models;
using HoangIDM.Services;
using Microsoft.Win32;

namespace HoangIDM.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;

        FolderBox.Text = settings.DefaultDownloadFolder;
        YtDlpBox.Text = settings.YtDlpPath;
        UpdateUrlBox.Text = settings.UpdateCheckUrl;
        ClipboardCheck.IsChecked = settings.MonitorClipboard;
        RemindExtCheck.IsChecked = settings.RemindInstallExtension;
        DarkThemeCheck.IsChecked = settings.IsDarkTheme;

        foreach (ComboBoxItem item in SegmentsCombo.Items)
        {
            if (item.Tag is string s && int.TryParse(s, out int n) && n == settings.DefaultSegments)
            {
                item.IsSelected = true;
                break;
            }
        }

        SourceInitialized += (_, _) => WindowThemeHelper.ApplyTitleBarTheme(this, _settings.IsDarkTheme);
        Loaded += async (_, _) =>
        {
            bool available = await YtDlpService.IsAvailableAsync(_settings.YtDlpPath);
            YtDlpStatusText.Text = available
                ? "✓ Đã tìm thấy yt-dlp trên máy."
                : "Chưa tìm thấy yt-dlp. Có thể cài bằng: winget install yt-dlp.yt-dlp";
        };
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Chọn thư mục tải mặc định", InitialDirectory = FolderBox.Text };
        if (dlg.ShowDialog(this) == true) FolderBox.Text = dlg.FolderName;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        var url = UpdateUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            UpdateStatusText.Text = $"Phiên bản hiện tại: v{UpdateService.CurrentVersion}. Hãy nhập link version.json để kiểm tra.";
            return;
        }
        UpdateStatusText.Text = "Đang kiểm tra...";
        var info = await UpdateService.CheckForUpdateAsync(url);
        if (info != null)
            UpdateStatusText.Text = $"Có bản cập nhật mới: v{info.Version} — {info.Notes}";
        else
            UpdateStatusText.Text = $"Bạn đang dùng bản mới nhất (v{UpdateService.CurrentVersion}) hoặc link không hợp lệ.";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        _settings.DefaultDownloadFolder = FolderBox.Text.Trim();
        _settings.YtDlpPath = string.IsNullOrWhiteSpace(YtDlpBox.Text) ? "yt-dlp" : YtDlpBox.Text.Trim();
        _settings.UpdateCheckUrl = UpdateUrlBox.Text.Trim();
        _settings.MonitorClipboard = ClipboardCheck.IsChecked == true;
        _settings.RemindInstallExtension = RemindExtCheck.IsChecked == true;
        _settings.IsDarkTheme = DarkThemeCheck.IsChecked == true;

        if (SegmentsCombo.SelectedItem is ComboBoxItem segItem &&
            segItem.Tag is string segStr && int.TryParse(segStr, out int n))
            _settings.DefaultSegments = n;

        DialogResult = true;
    }
}
