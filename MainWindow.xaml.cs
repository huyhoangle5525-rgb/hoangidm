using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HoangIDM.Models;
using HoangIDM.Services;
using HoangIDM.Views;

namespace HoangIDM;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<DownloadItem> _allItems = new();
    private readonly ObservableCollection<DownloadItem> _visibleItems = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeCts = new();
    private readonly DownloadEngine _downloadEngine = new();
    private readonly YtDlpService _ytDlpService = new();
    private readonly LocalBridgeServer _bridgeServer;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _uiTimer;

    private string _statusFilter = "All";
    private FileCategory? _categoryFilter;
    private string _lastClipboardUrl = string.Empty;
    private bool _bannerDismissed;
    private int _ticksSinceStart;
    private bool _snowEnabled = true;
    private bool _isPointerDown;
    private Point _pointerTarget;
    private UpdateInfo? _availableUpdate;
    private readonly List<double> _speedHistory = new(Enumerable.Repeat(0.0, 28));
    private readonly Random _rng = new();
    private readonly List<(UIElement Flake, double X, double Y, double SpeedY, double DriftX, double Phase)> _snowflakes = new();
    private readonly List<(System.Windows.Shapes.Line Seg, double Life)> _trailSegments = new();
    private Point? _lastTrailPoint;
    private DateTime _lastFrameTime = DateTime.UtcNow;

    private static readonly string[] DirectFileExtensions =
    [
        ".zip", ".rar", ".7z", ".tar", ".gz", ".iso",
        ".mp4", ".mkv", ".mov", ".avi", ".webm",
        ".mp3", ".flac", ".wav", ".m4a",
        ".pdf", ".docx", ".xlsx", ".pptx", ".exe", ".msi"
    ];

    public MainWindow()
    {
        InitializeComponent();

        _settings = StorageService.LoadSettings();
        App.ApplyTheme(_settings.IsDarkTheme);
        ThemeBtn.Content = _settings.IsDarkTheme ? "☀" : "🌙";

        foreach (var item in StorageService.LoadDownloads())
            _allItems.Add(item);

        DownloadsList.ItemsSource = _visibleItems;
        VersionText.Text = $"Download Manager • v{UpdateService.CurrentVersion}";
        StatusFolderText.Text = $"Thư mục lưu: {_settings.DefaultDownloadFolder}";

        ApplyFilters();
        UpdateCounts();
        UpdateActionButtons();

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _uiTimer.Tick += UiTimer_Tick;
        _uiTimer.Start();

        Activated += MainWindow_Activated;
        Closing += MainWindow_Closing;

        _bridgeServer = new LocalBridgeServer(OnBridgeAddRequest);
        _bridgeServer.Start();

        foreach (var item in _allItems.Where(i => i.Status == DownloadStatus.Completed && i.Category == FileCategory.Video && !i.HasThumbnail).ToList())
            _ = GenerateThumbnailAsync(item);

        Loaded += (_, _) =>
        {
            InitSnow();
            UpdateSpeedGraph(0);
            _ = CheckUpdatesSilentlyAsync();
        };
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            _isPointerDown = true;
            _pointerTarget = e.GetPosition(SnowCanvas);
            _lastTrailPoint = _pointerTarget;
        };
        PreviewMouseMove += (_, e) =>
        {
            if (_isPointerDown)
            {
                var cur = e.GetPosition(SnowCanvas);
                if (_snowEnabled && _lastTrailPoint.HasValue)
                {
                    var prev = _lastTrailPoint.Value;
                    double dx = cur.X - prev.X;
                    double dy = cur.Y - prev.Y;
                    if (dx * dx + dy * dy >= 9)
                    {
                        var seg = new System.Windows.Shapes.Line
                        {
                            X1 = prev.X,
                            Y1 = prev.Y,
                            X2 = cur.X,
                            Y2 = cur.Y,
                            Stroke = new SolidColorBrush(Color.FromArgb(200, 125, 211, 252)),
                            StrokeThickness = 2.6,
                            StrokeStartLineCap = PenLineCap.Round,
                            StrokeEndLineCap = PenLineCap.Round
                        };
                        SnowCanvas.Children.Add(seg);
                        _trailSegments.Add((seg, 1.0));
                        if (_trailSegments.Count > 90)
                        {
                            SnowCanvas.Children.Remove(_trailSegments[0].Seg);
                            _trailSegments.RemoveAt(0);
                        }
                        _lastTrailPoint = cur;
                    }
                }
                _pointerTarget = cur;
            }
        };
        PreviewMouseLeftButtonUp += (_, _) =>
        {
            _isPointerDown = false;
            _lastTrailPoint = null;
        };
        MouseLeave += (_, _) =>
        {
            _isPointerDown = false;
            _lastTrailPoint = null;
        };
        CompositionTarget.Rendering += OnSnowFrame;
    }

    private async Task CheckUpdatesSilentlyAsync()
    {
        if (string.IsNullOrWhiteSpace(_settings.UpdateCheckUrl)) return;
        var info = await UpdateService.CheckForUpdateAsync(_settings.UpdateCheckUrl);
        if (info == null) return;
        _availableUpdate = info;
        await Dispatcher.InvokeAsync(() =>
        {
            UpdateBannerText.Text = string.IsNullOrWhiteSpace(info.Notes)
                ? $"Có bản cập nhật mới v{info.Version} (đang dùng v{UpdateService.CurrentVersion})"
                : $"Có bản cập nhật mới v{info.Version} — {info.Notes}";
            UpdateBanner.Visibility = Visibility.Visible;
        });
    }

    private void OpenUpdateUrl_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_availableUpdate?.DownloadUrl))
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = _availableUpdate.DownloadUrl, UseShellExecute = true });
            }
            catch { }
        }
    }

    private void DismissUpdateBanner_Click(object sender, RoutedEventArgs e)
    {
        UpdateBanner.Visibility = Visibility.Collapsed;
    }

    private void InitSnow()
    {
        SnowCanvas.Children.Clear();
        _snowflakes.Clear();
        double w = Math.Max(ActualWidth, 900);
        double h = Math.Max(ActualHeight, 600);

        for (int i = 0; i < 34; i++)
        {
            double size = _rng.NextDouble() * 3.8 + 1.8;
            var flake = new System.Windows.Shapes.Ellipse
            {
                Width = size,
                Height = size,
                Fill = new SolidColorBrush(Color.FromArgb(
                    (byte)_rng.Next(70, 175),
                    205, 238, 255))
            };
            double x = _rng.NextDouble() * w;
            double y = _rng.NextDouble() * h;
            double speedY = _rng.NextDouble() * 28 + 16;
            double driftX = _rng.NextDouble() * 14 + 6;
            double phase = _rng.NextDouble() * Math.PI * 2;
            Canvas.SetLeft(flake, x);
            Canvas.SetTop(flake, y);
            SnowCanvas.Children.Add(flake);
            _snowflakes.Add((flake, x, y, speedY, driftX, phase));
        }
    }

    private void OnSnowFrame(object? sender, EventArgs e)
    {
        if (!_snowEnabled || _snowflakes.Count == 0) return;
        var now = DateTime.UtcNow;
        double dt = Math.Min(0.05, (now - _lastFrameTime).TotalSeconds);
        _lastFrameTime = now;
        double w = Math.Max(ActualWidth, 900);
        double h = Math.Max(ActualHeight, 600);
        double t = now.TimeOfDay.TotalSeconds;

        for (int i = _trailSegments.Count - 1; i >= 0; i--)
        {
            var tr = _trailSegments[i];
            double life = tr.Life - dt * 2.2;
            if (life <= 0)
            {
                SnowCanvas.Children.Remove(tr.Seg);
                _trailSegments.RemoveAt(i);
            }
            else
            {
                tr.Seg.Opacity = life;
                tr.Seg.StrokeThickness = 0.6 + life * 2.4;
                _trailSegments[i] = (tr.Seg, life);
            }
        }

        for (int i = 0; i < _snowflakes.Count; i++)
        {
            var f = _snowflakes[i];
            double x = f.X;
            double y = f.Y;

            if (_isPointerDown)
            {
                // Track the held/dragged cursor instantaneously with a tight organic cluster
                double angle = t * 2.4 + f.Phase;
                double radius = 10 + (f.Phase % 26);
                double targetX = _pointerTarget.X + Math.Cos(angle) * radius;
                double targetY = _pointerTarget.Y + Math.Sin(angle) * radius;
                double follow = 1.0 - Math.Exp(-16.0 * dt);
                x += (targetX - x) * follow;
                y += (targetY - y) * follow;
            }
            else
            {
                y += f.SpeedY * dt;
                x += Math.Sin(t * 0.9 + f.Phase) * f.DriftX * dt;
                if (y > h + 8)
                {
                    y = -8;
                    x = _rng.NextDouble() * w;
                }
            }

            if (x < -8) x = w + 6;
            if (x > w + 8) x = -6;
            Canvas.SetLeft(f.Flake, x);
            Canvas.SetTop(f.Flake, y);
            _snowflakes[i] = (f.Flake, x, y, f.SpeedY, f.DriftX, f.Phase);
        }
    }

    private void UpdateSpeedGraph(double currentSpeed)
    {
        if (SpeedGraphCanvas == null || SpeedGraphLine == null || SpeedGraphArea == null) return;

        _speedHistory.Add(Math.Max(0, currentSpeed));
        if (_speedHistory.Count > 28) _speedHistory.RemoveAt(0);

        double w = SpeedGraphCanvas.ActualWidth > 10 ? SpeedGraphCanvas.ActualWidth : 184;
        double h = SpeedGraphCanvas.ActualHeight > 10 ? SpeedGraphCanvas.ActualHeight : 34;
        double max = _speedHistory.Max();
        if (max < 1024) max = 1024; // gentle floor so idle stays flat near bottom

        var linePts = new PointCollection();
        var areaPts = new PointCollection { new Point(0, h) };
        double stepX = w / Math.Max(1, _speedHistory.Count - 1);

        for (int i = 0; i < _speedHistory.Count; i++)
        {
            double x = i * stepX;
            double ratio = _speedHistory[i] / max;
            double y = h - 3 - (ratio * (h - 6));
            var pt = new Point(x, y);
            linePts.Add(pt);
            areaPts.Add(pt);
        }

        areaPts.Add(new Point(w, h));
        SpeedGraphLine.Points = linePts;
        SpeedGraphArea.Points = areaPts;
    }

    private void ToggleSnow_Click(object sender, RoutedEventArgs e)
    {
        _snowEnabled = !_snowEnabled;
        SnowCanvas.Visibility = _snowEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task GenerateThumbnailAsync(DownloadItem item)
    {
        var thumbPath = await ThumbnailService.GenerateVideoThumbnailAsync(item, _settings.FfmpegPath);
        if (!string.IsNullOrEmpty(thumbPath))
        {
            await Dispatcher.InvokeAsync(() =>
            {
                item.ThumbnailPath = thumbPath;
                StorageService.SaveDownloads(_allItems);
            });
        }
    }

    public void OpenFromExternal(string url, string? mode, string? quality, string? referer = null)
    {
        ExtBanner.Visibility = Visibility.Collapsed;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        OpenAddDialog(url, mode, quality, referer);
    }

    private void OnBridgeAddRequest(BridgeAddRequest req)
    {
        Dispatcher.BeginInvoke(() => OpenFromExternal(req.Url, req.Mode, req.Quality, req.Referer));
    }

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        _ticksSinceStart++;
        double totalSpeed = _allItems
            .Where(i => i.Status == DownloadStatus.Downloading)
            .Sum(i => i.SpeedBytesPerSec);

        TotalSpeedText.Text = $"{DownloadItem.FormatBytes((long)totalSpeed)}/s";
        UpdateSpeedGraph(totalSpeed);
        UpdateSegmentStrip();

        bool extOk = _bridgeServer.IsExtensionConnected;
        ExtStatusText.Text = extOk ? "● Extension đã kết nối" : "○ Extension chưa kết nối";
        if (extOk)
        {
            ExtBanner.Visibility = Visibility.Collapsed;
        }
        else if (_settings.RemindInstallExtension && !_bannerDismissed && _ticksSinceStart >= 15)
        {
            ExtBanner.Visibility = Visibility.Visible;
        }
    }

    private string FindExtensionFolder()
    {
        var appRoot = Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))?.FullName ?? "";
        var sibling = Path.Combine(appRoot, "TienIch");
        if (Directory.Exists(sibling)) return sibling;

        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "HoangIDM_App", "TienIch");
        return fallback;
    }

    private void InstallExtension_Click(object sender, RoutedEventArgs e)
    {
        var extDir = FindExtensionFolder();
        try
        {
            if (Directory.Exists(extDir))
            {
                Clipboard.SetText(extDir);
                Process.Start("explorer.exe", extDir);
            }

            string[] chromePaths =
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
            ];
            var chrome = chromePaths.FirstOrDefault(File.Exists);
            if (chrome != null)
                Process.Start(chrome, "chrome://extensions");
            else
                Process.Start(new ProcessStartInfo { FileName = "msedge.exe", Arguments = "edge://extensions", UseShellExecute = true });

            MessageBox.Show(
                this,
                $"Đã mở trang tiện ích và copy sẵn đường dẫn:\n{extDir}\n\n1. Bật Developer mode (góc phải trên)\n2. Bấm Load unpacked → Ctrl+V → Enter",
                "HoangIDM - Cài tiện ích trình duyệt",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch { }
    }

    private void OpenExtensionFolder_Click(object sender, RoutedEventArgs e)
    {
        var extDir = FindExtensionFolder();
        if (Directory.Exists(extDir))
            Process.Start("explorer.exe", extDir);
    }

    private void DismissExtBanner_Click(object sender, RoutedEventArgs e)
    {
        _bannerDismissed = true;
        ExtBanner.Visibility = Visibility.Collapsed;
    }

    private void MainWindow_Activated(object? sender, EventArgs e)
    {
        if (!_settings.MonitorClipboard) return;
        try
        {
            if (!Clipboard.ContainsText()) return;
            var text = Clipboard.GetText().Trim();
            if (text == _lastClipboardUrl || text.Length > 1024) return;
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
            if (_allItems.Any(i => string.Equals(i.Url, text, StringComparison.OrdinalIgnoreCase))) return;

            var ext = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
            if (!DirectFileExtensions.Contains(ext)) return;

            _lastClipboardUrl = text;
            var answer = MessageBox.Show(
                this,
                $"Phát hiện link tải trong clipboard:\n{text}\n\nBạn có muốn thêm vào HoangIDM không?",
                "HoangIDM - Phát hiện link mới",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (answer == MessageBoxResult.Yes)
                OpenAddDialog(text, null, null);
        }
        catch { }
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        CompositionTarget.Rendering -= OnSnowFrame;
        _bridgeServer.Dispose();
        foreach (var cts in _activeCts.Values)
        {
            try { cts.Cancel(); } catch { }
        }
        StorageService.SaveDownloads(_allItems);
        StorageService.SaveSettings(_settings);
    }

    private void AddLink_Click(object sender, RoutedEventArgs e) => OpenAddDialog(null, null, null, null);

    private void OpenAddDialog(string? initialUrl, string? preferredMode = null, string? preferredQuality = null, string? referer = null)
    {
        var dlg = new AddDownloadWindow(_settings, initialUrl, preferredMode, preferredQuality, referer) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.CreatedItem != null)
        {
            var item = dlg.CreatedItem;
            _allItems.Insert(0, item);
            StorageService.SaveDownloads(_allItems);
            ApplyFilters();
            UpdateCounts();
            DownloadsList.SelectedItem = item;
            if (dlg.StartImmediately) StartDownload(item);
        }
    }

    private void StartDownload(DownloadItem item)
    {
        if (_activeCts.ContainsKey(item.Id)) return;

        var cts = new CancellationTokenSource();
        _activeCts[item.Id] = cts;
        item.ErrorMessage = string.Empty;
        item.Status = DownloadStatus.Downloading;
        UpdateCounts();
        UpdateActionButtons();

        _ = Task.Run(async () =>
        {
            try
            {
                if (item.Mode == DownloadMode.YtDlpPublic)
                    await _ytDlpService.DownloadAsync(item, _settings.YtDlpPath, OnItemProgress, cts.Token);
                else
                    await _downloadEngine.DownloadAsync(item, OnItemProgress, cts.Token);

                Dispatcher.Invoke(() =>
                {
                    item.Status = DownloadStatus.Completed;
                    item.SpeedBytesPerSec = 0;
                    item.DetailNote = string.Empty;
                    item.RefreshDisplay();
                    StorageService.SaveDownloads(_allItems);
                    ApplyFilters();
                    UpdateCounts();
                    UpdateActionButtons();
                });

                if (item.Category == FileCategory.Video)
                    await GenerateThumbnailAsync(item);
            }
            catch (OperationCanceledException)
            {
                Dispatcher.Invoke(() =>
                {
                    item.Status = DownloadStatus.Paused;
                    item.SpeedBytesPerSec = 0;
                    item.DetailNote = string.Empty;
                    item.RefreshDisplay();
                    StorageService.SaveDownloads(_allItems);
                    ApplyFilters();
                    UpdateCounts();
                    UpdateActionButtons();
                });
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() =>
                {
                    item.Status = DownloadStatus.Failed;
                    item.SpeedBytesPerSec = 0;
                    item.DetailNote = string.Empty;
                    item.ErrorMessage = ex.Message;
                    item.RefreshDisplay();
                    StorageService.SaveDownloads(_allItems);
                    ApplyFilters();
                    UpdateCounts();
                    UpdateActionButtons();
                });
            }
            finally
            {
                _activeCts.TryRemove(item.Id, out _);
                cts.Dispose();
            }
        });
    }

    private void OnItemProgress(DownloadItem item) => Dispatcher.BeginInvoke(() => item.RefreshDisplay());

    private void ResumeSelected_Click(object sender, RoutedEventArgs e)
    {
        if (DownloadsList.SelectedItem is DownloadItem item && item.CanResume)
            StartDownload(item);
    }

    private void PauseSelected_Click(object sender, RoutedEventArgs e)
    {
        if (DownloadsList.SelectedItem is DownloadItem item && _activeCts.TryGetValue(item.Id, out var cts))
            cts.Cancel();
    }

    private void DeleteSelected_Click(object sender, RoutedEventArgs e)
    {
        if (DownloadsList.SelectedItem is not DownloadItem item) return;
        if (_activeCts.TryGetValue(item.Id, out var cts)) cts.Cancel();

        var confirm = MessageBox.Show(
            this, $"Xóa \"{item.FileName}\" khỏi danh sách HoangIDM?",
            "Xác nhận xóa", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        StorageService.DeleteParts(item.Id);
        ThumbnailService.DeleteThumbnail(item.Id);
        _allItems.Remove(item);
        StorageService.SaveDownloads(_allItems);
        ApplyFilters();
        UpdateCounts();
        UpdateActionButtons();
        UpdateSegmentStrip();
    }

    private void ClearCompleted_Click(object sender, RoutedEventArgs e)
    {
        var completed = _allItems.Where(i => i.Status == DownloadStatus.Completed).ToList();
        foreach (var item in completed) _allItems.Remove(item);
        StorageService.SaveDownloads(_allItems);
        ApplyFilters();
        UpdateCounts();
    }

    private void OpenDefaultFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_settings.DefaultDownloadFolder);
            Process.Start(new ProcessStartInfo { FileName = _settings.DefaultDownloadFolder, UseShellExecute = true });
        }
        catch { }
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (DownloadsList.SelectedItem is DownloadItem item && !string.IsNullOrEmpty(item.FullPath) && File.Exists(item.FullPath))
            Process.Start(new ProcessStartInfo { FileName = item.FullPath, UseShellExecute = true });
    }

    private void OpenContainingFolder_Click(object sender, RoutedEventArgs e)
    {
        if (DownloadsList.SelectedItem is not DownloadItem item) return;
        try
        {
            if (!string.IsNullOrEmpty(item.FullPath) && File.Exists(item.FullPath))
                Process.Start("explorer.exe", $"/select,\"{item.FullPath}\"");
            else if (Directory.Exists(item.SaveFolder))
                Process.Start(new ProcessStartInfo { FileName = item.SaveFolder, UseShellExecute = true });
        }
        catch { }
    }

    private void CopyUrl_Click(object sender, RoutedEventArgs e)
    {
        if (DownloadsList.SelectedItem is DownloadItem item) Clipboard.SetText(item.Url);
    }

    private void RowResume_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DownloadItem item }) return;
        if (item.Status == DownloadStatus.Completed &&
            !string.IsNullOrEmpty(item.FullPath) && File.Exists(item.FullPath))
        {
            try { Process.Start(new ProcessStartInfo { FileName = item.FullPath, UseShellExecute = true }); } catch { }
            return;
        }
        if (item.CanResume) StartDownload(item);
    }

    private void RowPause_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DownloadItem item } && _activeCts.TryGetValue(item.Id, out var cts))
            cts.Cancel();
    }

    private void RowOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DownloadItem item }) return;
        try
        {
            if (!string.IsNullOrEmpty(item.FullPath) && File.Exists(item.FullPath))
                Process.Start("explorer.exe", $"/select,\"{item.FullPath}\"");
            else if (Directory.Exists(item.SaveFolder))
                Process.Start(new ProcessStartInfo { FileName = item.SaveFolder, UseShellExecute = true });
        }
        catch { }
    }

    private void RowCopyUrl_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DownloadItem item }) Clipboard.SetText(item.Url);
    }

    private void RowDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DownloadItem item }) return;
        foreach (var other in _allItems) other.IsConfirmingDelete = false;
        item.IsConfirmingDelete = true;

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            item.IsConfirmingDelete = false;
        };
        timer.Start();
    }

    private void RowConfirmDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DownloadItem item }) return;
        item.IsConfirmingDelete = false;
        if (_activeCts.TryGetValue(item.Id, out var cts)) cts.Cancel();
        StorageService.DeleteParts(item.Id);
        ThumbnailService.DeleteThumbnail(item.Id);
        _allItems.Remove(item);
        StorageService.SaveDownloads(_allItems);
        ApplyFilters();
        UpdateCounts();
        UpdateActionButtons();
        UpdateSegmentStrip();
    }

    private void RowCancelDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DownloadItem item })
            item.IsConfirmingDelete = false;
    }

    private void DownloadsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DownloadsList.SelectedItem is DownloadItem item && item.Status == DownloadStatus.Completed)
            OpenFile_Click(sender, e);
    }

    private void DownloadsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionButtons();
        UpdateSegmentStrip();
    }

    private void UpdateActionButtons()
    {
        var sel = DownloadsList.SelectedItem as DownloadItem;
        ResumeBtn.IsEnabled = sel?.CanResume == true;
        PauseBtn.IsEnabled = sel?.CanPause == true;
        DeleteBtn.IsEnabled = sel != null;
    }

    private void UpdateSegmentStrip()
    {
        if (DownloadsList.SelectedItem is DownloadItem item &&
            item.Mode == DownloadMode.DirectHttp &&
            item.Segments.Count > 1 &&
            item.Status is DownloadStatus.Downloading or DownloadStatus.Paused)
        {
            SegmentTitle.Text = $"Tiến độ {item.Segments.Count} luồng tải — {item.FileName}";
            SegmentBars.ItemsSource = null;
            SegmentBars.ItemsSource = item.Segments;
            SegmentPanel.Visibility = Visibility.Visible;
        }
        else
        {
            SegmentPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void FilterStatus_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            _statusFilter = tag;
            _categoryFilter = null;
            ApplyFilters();
        }
    }

    private void FilterCategory_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag && Enum.TryParse<FileCategory>(tag, out var cat))
        {
            _categoryFilter = cat;
            _statusFilter = "All";
            ApplyFilters();
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        var query = SearchBox.Text.Trim().ToLowerInvariant();
        _visibleItems.Clear();

        foreach (var item in _allItems)
        {
            bool matchStatus = _statusFilter switch
            {
                "Downloading" => item.Status == DownloadStatus.Downloading,
                "Paused" => item.Status == DownloadStatus.Paused,
                "Completed" => item.Status == DownloadStatus.Completed,
                "Failed" => item.Status == DownloadStatus.Failed,
                _ => true
            };
            bool matchCat = !_categoryFilter.HasValue || item.Category == _categoryFilter.Value;
            bool matchSearch = string.IsNullOrEmpty(query) ||
                               item.FileName.ToLowerInvariant().Contains(query) ||
                               item.Url.ToLowerInvariant().Contains(query);

            if (matchStatus && matchCat && matchSearch) _visibleItems.Add(item);
        }

        EmptyState.Visibility = _visibleItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateCounts()
    {
        CountAll.Text = _allItems.Count.ToString();
        CountDownloading.Text = _allItems.Count(i => i.Status == DownloadStatus.Downloading).ToString();
        CountPaused.Text = _allItems.Count(i => i.Status == DownloadStatus.Paused).ToString();
        CountCompleted.Text = _allItems.Count(i => i.Status == DownloadStatus.Completed).ToString();
        CountFailed.Text = _allItems.Count(i => i.Status == DownloadStatus.Failed).ToString();
    }

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        _settings.IsDarkTheme = !_settings.IsDarkTheme;
        App.ApplyTheme(_settings.IsDarkTheme);
        ThemeBtn.Content = _settings.IsDarkTheme ? "☀" : "🌙";
        StorageService.SaveSettings(_settings);
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsWindow(_settings) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            App.ApplyTheme(_settings.IsDarkTheme);
            ThemeBtn.Content = _settings.IsDarkTheme ? "☀" : "🌙";
            StatusFolderText.Text = $"Thư mục lưu: {_settings.DefaultDownloadFolder}";
            StorageService.SaveSettings(_settings);
        }
    }
}
