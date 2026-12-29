using System.Web;
using Microsoft.Win32;

namespace HoangIDM.Services;

public class ProtocolPayload
{
    public string Url { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Mode { get; set; } = "direct";
    public string Quality { get; set; } = "best";
    public string Referer { get; set; } = string.Empty;
    public string Thumbnail { get; set; } = string.Empty;
    public int Duration { get; set; }
    public string Resolution { get; set; } = string.Empty;
}

public static class ProtocolService
{
    public const string Scheme = "hoangidm";

    /// <summary>
    /// Registers hoangidm:// under HKCU (no administrator rights required).
    /// </summary>
    public static void EnsureRegistered()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return;

            using var root = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{Scheme}");
            root.SetValue("", "URL:HoangIDM Protocol");
            root.SetValue("URL Protocol", "");

            using var iconKey = root.CreateSubKey("DefaultIcon");
            iconKey.SetValue("", $"\"{exePath}\",0");

            using var cmdKey = root.CreateSubKey(@"shell\open\command");
            cmdKey.SetValue("", $"\"{exePath}\" \"%1\"");
        }
        catch { }
    }

    public static ProtocolPayload? ParseArgs(string[] args)
    {
        foreach (var raw in args)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (!raw.StartsWith($"{Scheme}://", StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                var uri = new Uri(raw);
                var query = HttpUtility.ParseQueryString(uri.Query);
                var targetUrl = query["url"] ?? string.Empty;
                if (!Uri.TryCreate(targetUrl, UriKind.Absolute, out var validTarget) ||
                    (validTarget.Scheme != Uri.UriSchemeHttp && validTarget.Scheme != Uri.UriSchemeHttps))
                    return null;

                var thumb = query["thumbnail"] ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(thumb) &&
                    (!Uri.TryCreate(thumb, UriKind.Absolute, out var validThumb) ||
                     (validThumb.Scheme != Uri.UriSchemeHttp && validThumb.Scheme != Uri.UriSchemeHttps)))
                {
                    thumb = string.Empty;
                }

                int.TryParse(query["duration"], out var duration);

                return new ProtocolPayload
                {
                    Url = targetUrl,
                    Title = query["title"] ?? string.Empty,
                    Mode = string.IsNullOrWhiteSpace(query["mode"]) ? "direct" : query["mode"]!,
                    Quality = string.IsNullOrWhiteSpace(query["quality"]) ? "best" : query["quality"]!,
                    Referer = query["referer"] ?? string.Empty,
                    Thumbnail = thumb,
                    Duration = duration > 0 ? duration : 0,
                    Resolution = query["resolution"] ?? string.Empty
                };
            }
            catch
            {
                return null;
            }
        }
        return null;
    }
}
