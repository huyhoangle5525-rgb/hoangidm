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
            res["BgBrush"] = Brush("#071819");
            res["SidebarBrush"] = Brush("#0C2224");
            res["SurfaceBrush"] = Brush("#102B2E");
            res["SurfaceHoverBrush"] = Brush("#16383C");
            res["SurfaceElevatedBrush"] = Brush("#183E42");
            res["BorderBrushTheme"] = Brush("#1F4B50");
            res["BorderSubtleBrush"] = Brush("#183B3F");
            res["AccentBrush"] = Brush("#00C4C7");
            res["AccentHoverBrush"] = Brush("#22D8DB");
            res["AccentSoftBrush"] = Brush("#103A3D");
            res["PurpleBrush"] = Brush("#009BA0");
            res["TextPrimaryBrush"] = Brush("#F2FBFB");
            res["TextSecondaryBrush"] = Brush("#9EC5C7");
            res["TextMutedBrush"] = Brush("#6F9B9E");
            res["ProgressTrackBrush"] = Brush("#16383C");
            res["ButtonBgBrush"] = Brush("#173D41");
            res["ButtonHoverBgBrush"] = Brush("#215359");
            res["ButtonBorderBrush"] = Brush("#2C666C");
            res["ButtonFgBrush"] = Brush("#F2FBFB");
        }
        else
        {
            res["BgBrush"] = Brush("#F2F8F8");
            res["SidebarBrush"] = Brush("#FFFFFF");
            res["SurfaceBrush"] = Brush("#FFFFFF");
            res["SurfaceHoverBrush"] = Brush("#E6F5F5");
            res["SurfaceElevatedBrush"] = Brush("#E0F2F2");
            res["BorderBrushTheme"] = Brush("#D4E8E8");
            res["BorderSubtleBrush"] = Brush("#E4F0F0");
            res["AccentBrush"] = Brush("#00B0B3");
            res["AccentHoverBrush"] = Brush("#00979B");
            res["AccentSoftBrush"] = Brush("#E0F7F7");
            res["PurpleBrush"] = Brush("#00A6AA");
            res["TextPrimaryBrush"] = Brush("#0B2E30");
            res["TextSecondaryBrush"] = Brush("#476668");
            res["TextMutedBrush"] = Brush("#6F8C8E");
            res["ProgressTrackBrush"] = Brush("#DCEFEF");
            res["ButtonBgBrush"] = Brush("#E6FFFFFF");
            res["ButtonHoverBgBrush"] = Brush("#FFFFFF");
            res["ButtonBorderBrush"] = Brush("#BBDADA");
            res["ButtonFgBrush"] = Brush("#0B2E30");
        }
    }

    private static SolidColorBrush Brush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
