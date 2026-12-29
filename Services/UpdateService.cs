using System.Net.Http;
using System.Text.Json;

namespace HoangIDM.Services;

public class UpdateInfo
{
    public string Version { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
}

public static class UpdateService
{
    public const string CurrentVersion = "2.0.13";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    public static async Task<UpdateInfo?> CheckForUpdateAsync(string? updateUrl)
    {
        if (string.IsNullOrWhiteSpace(updateUrl)) return null;
        if (!Uri.TryCreate(updateUrl.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;

        try
        {
            var json = await Http.GetStringAsync(uri);
            var info = JsonSerializer.Deserialize<UpdateInfo>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (info == null || string.IsNullOrWhiteSpace(info.Version)) return null;

            if (Version.TryParse(info.Version.TrimStart('v', 'V'), out var remote) &&
                Version.TryParse(CurrentVersion, out var local) &&
                remote > local)
            {
                return info;
            }
        }
        catch { }

        return null;
    }
}
