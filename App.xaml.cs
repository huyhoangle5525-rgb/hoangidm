using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using HoangIDM.Services;

namespace HoangIDM;

public partial class App : Application
{
    public static ProtocolPayload? StartupPayload { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        ProtocolService.EnsureRegistered();
        StartupPayload = ProtocolService.ParseArgs(e.Args);

        // If another instance is already running, forward the link to it and exit
        if (StartupPayload != null)
        {
            bool forwarded = await TryForwardToRunningInstanceAsync(StartupPayload);
            if (forwarded)
            {
                Shutdown();
                return;
            }
        }

        base.OnStartup(e);
        var main = new MainWindow();
        MainWindow = main;
        main.Show();

        if (StartupPayload != null)
        {
            var payload = StartupPayload;
            StartupPayload = null;
            _ = main.Dispatcher.BeginInvoke(() =>
                main.OpenFromExternal(payload.Url, payload.Mode, payload.Quality, payload.Referer));
        }
    }

    private static async Task<bool> TryForwardToRunningInstanceAsync(ProtocolPayload payload)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(900) };
            var json = JsonSerializer.Serialize(new
            {
                url = payload.Url,
                title = payload.Title,
                mode = payload.Mode,
                quality = payload.Quality,
                referer = payload.Referer
            });
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            var resp = await http.PostAsync($"http://127.0.0.1:{LocalBridgeServer.Port}/add", content);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public static void ApplyTheme(bool isDark)
    {
        var res = Current.Resources;
        if (isDark)
        {
            res["BgBrush"] = Brush("#111317");
            res["SidebarBrush"] = Brush("#16181E");
            res["SurfaceBrush"] = Brush("#1C1F26");
            res["SurfaceHoverBrush"] = Brush("#242832");
            res["SurfaceElevatedBrush"] = Brush("#282C36");
            res["BorderBrushTheme"] = Brush("#262A34");
            res["BorderSubtleBrush"] = Brush("#1E222B");
            res["AccentBrush"] = Brush("#1EA1F2");
            res["AccentHoverBrush"] = Brush("#45B4F7");
            res["AccentSoftBrush"] = Brush("#1A2D3D");
            res["PurpleBrush"] = Brush("#735BF2");
            res["TextPrimaryBrush"] = Brush("#FFFFFF");
            res["TextSecondaryBrush"] = Brush("#A1A7B3");
            res["TextMutedBrush"] = Brush("#6F7685");
            res["ProgressTrackBrush"] = Brush("#252932");
        }
        else
        {
            res["BgBrush"] = Brush("#F2F2F7");
            res["SidebarBrush"] = Brush("#FFFFFF");
            res["SurfaceBrush"] = Brush("#FFFFFF");
            res["SurfaceHoverBrush"] = Brush("#E5E5EA");
            res["SurfaceElevatedBrush"] = Brush("#D1D1D6");
            res["BorderBrushTheme"] = Brush("#E5E5EA");
            res["BorderSubtleBrush"] = Brush("#EFEFF4");
            res["AccentBrush"] = Brush("#007AFF");
            res["AccentHoverBrush"] = Brush("#3395FF");
            res["AccentSoftBrush"] = Brush("#E5F1FF");
            res["TextPrimaryBrush"] = Brush("#000000");
            res["TextSecondaryBrush"] = Brush("#6C6C70");
            res["TextMutedBrush"] = Brush("#8E8E93");
            res["ProgressTrackBrush"] = Brush("#E5E5EA");
        }
    }

    private static SolidColorBrush Brush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
