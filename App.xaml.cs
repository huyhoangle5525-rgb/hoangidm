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
            res["AccentBrush"] = Brush("#00A9AD");
            res["AccentBrightBrush"] = Brush("#22D8DB");
            res["AccentHoverBrush"] = Brush("#00C4C7");
            res["AccentSoftBrush"] = Brush("#103A3D");
            res["PurpleBrush"] = Brush("#008F94");
            res["TextPrimaryBrush"] = Brush("#F2FBFB");
            res["TextSecondaryBrush"] = Brush("#A8D0D2");
            res["TextMutedBrush"] = Brush("#85B2B5");
            res["ProgressTrackBrush"] = Brush("#183E42");
            res["ButtonBgBrush"] = Brush("#16383C");
            res["ButtonHoverBgBrush"] = Brush("#1E4C52");
            res["ButtonBorderBrush"] = Brush("#2B666C");
            res["ButtonFgBrush"] = Brush("#F2FBFB");
        }
        else
        {
            res["BgBrush"] = Brush("#F4F9F9");
            res["SidebarBrush"] = Brush("#FFFFFF");
            res["SurfaceBrush"] = Brush("#FFFFFF");
            res["SurfaceHoverBrush"] = Brush("#EBF6F6");
            res["SurfaceElevatedBrush"] = Brush("#E2F2F2");
            res["BorderBrushTheme"] = Brush("#D2E6E6");
            res["BorderSubtleBrush"] = Brush("#E5F1F1");
            res["AccentBrush"] = Brush("#00858A");
            res["AccentBrightBrush"] = Brush("#00B5B8");
            res["AccentHoverBrush"] = Brush("#006E73");
            res["AccentSoftBrush"] = Brush("#DFF4F4");
            res["PurpleBrush"] = Brush("#007E82");
            res["TextPrimaryBrush"] = Brush("#0A292B");
            res["TextSecondaryBrush"] = Brush("#375658");
            res["TextMutedBrush"] = Brush("#4E6D6F");
            res["ProgressTrackBrush"] = Brush("#DCEFEF");
            res["ButtonBgBrush"] = Brush("#FFFFFF");
            res["ButtonHoverBgBrush"] = Brush("#EAF5F5");
            res["ButtonBorderBrush"] = Brush("#C2DDDD");
            res["ButtonFgBrush"] = Brush("#0A292B");
        }
    }

    private static SolidColorBrush Brush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
