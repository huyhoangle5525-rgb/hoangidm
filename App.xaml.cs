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
                main.OpenFromExternal(payload.Url, payload.Mode, payload.Quality, payload.Referer, payload.Title, payload.Thumbnail, payload.Duration, payload.Resolution));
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
                referer = payload.Referer,
                thumbnail = payload.Thumbnail,
                duration = payload.Duration,
                resolution = payload.Resolution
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
            res["BgBrush"] = Brush("#0A0A0B");
            res["SidebarBrush"] = Brush("#101012");
            res["SurfaceBrush"] = Brush("#141417");
            res["SurfaceHoverBrush"] = Brush("#1B1B20");
            res["SurfaceElevatedBrush"] = Brush("#222228");
            res["BorderBrushTheme"] = Brush("#242429");
            res["BorderSubtleBrush"] = Brush("#1E1E23");
            res["AccentBrush"] = Brush("#5E6AD2");
            res["AccentHoverBrush"] = Brush("#6F7AE0");
            res["AccentSoftBrush"] = Brush("#1B1E33");
            res["TextPrimaryBrush"] = Brush("#F4F4F5");
            res["TextSecondaryBrush"] = Brush("#A1A1AA");
            res["TextMutedBrush"] = Brush("#808089");
            res["ProgressTrackBrush"] = Brush("#222228");
            res["ButtonBgBrush"] = Brush("#18181C");
            res["ButtonHoverBgBrush"] = Brush("#222228");
            res["ButtonBorderBrush"] = Brush("#2A2A31");
            res["ButtonFgBrush"] = Brush("#E4E4E7");
        }
        else
        {
            res["BgBrush"] = Brush("#FAFAFA");
            res["SidebarBrush"] = Brush("#F4F4F5");
            res["SurfaceBrush"] = Brush("#FFFFFF");
            res["SurfaceHoverBrush"] = Brush("#F4F4F5");
            res["SurfaceElevatedBrush"] = Brush("#EAEAEF");
            res["BorderBrushTheme"] = Brush("#E4E4E7");
            res["BorderSubtleBrush"] = Brush("#EFEFF2");
            res["AccentBrush"] = Brush("#4F46E5");
            res["AccentHoverBrush"] = Brush("#4338CA");
            res["AccentSoftBrush"] = Brush("#EEF2FF");
            res["TextPrimaryBrush"] = Brush("#09090B");
            res["TextSecondaryBrush"] = Brush("#52525B");
            res["TextMutedBrush"] = Brush("#6B6B76");
            res["ProgressTrackBrush"] = Brush("#E4E4E7");
            res["ButtonBgBrush"] = Brush("#FFFFFF");
            res["ButtonHoverBgBrush"] = Brush("#F4F4F5");
            res["ButtonBorderBrush"] = Brush("#D4D4D8");
            res["ButtonFgBrush"] = Brush("#18181B");
        }
    }

    private static SolidColorBrush Brush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
