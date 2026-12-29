using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;

namespace HoangIDM.Services;

public class BridgeAddRequest
{
    public string Url { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string? Mode { get; set; }    // "direct" or "ytdlp"
    public string? Quality { get; set; } // "best", "1080p", "720p", "audio"
    public string? Referer { get; set; }
    public string? Thumbnail { get; set; }
    public int Duration { get; set; }
    public string? Resolution { get; set; }
}

public class LocalBridgeServer : IDisposable
{
    public const int Port = 47892;
    private const string Prefix = "http://127.0.0.1:47892/";

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly Action<BridgeAddRequest> _onAddRequest;

    public DateTime? LastExtensionSeenUtc { get; private set; }
    public bool IsExtensionConnected =>
        LastExtensionSeenUtc.HasValue && (DateTime.UtcNow - LastExtensionSeenUtc.Value).TotalMinutes < 30;

    public bool IsRunning => _listener?.IsListening == true;

    public LocalBridgeServer(Action<BridgeAddRequest> onAddRequest)
    {
        _onAddRequest = onAddRequest;
    }

    public void Start()
    {
        try
        {
            _cts = new CancellationTokenSource();
            _listener = new HttpListener();
            _listener.Prefixes.Add(Prefix);
            _listener.Start();
            _ = ListenLoopAsync(_cts.Token);
        }
        catch { }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener?.IsListening == true)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { break; }
            _ = Task.Run(() => HandleContextAsync(ctx), ct);
        }
    }

    private async Task HandleContextAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        res.Headers.Add("Access-Control-Allow-Origin", "*");
        res.Headers.Add("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
        res.Headers.Add("Access-Control-Allow-Headers", "Content-Type");

        try
        {
            if (req.HttpMethod == "OPTIONS")
            {
                res.StatusCode = 204;
                res.Close();
                return;
            }

            var path = req.Url?.AbsolutePath.TrimEnd('/').ToLowerInvariant() ?? "";
            if (req.HttpMethod == "GET" && path == "/ping")
            {
                if (string.Equals(req.QueryString["source"], "ext", StringComparison.OrdinalIgnoreCase))
                    LastExtensionSeenUtc = DateTime.UtcNow;

                await WriteJsonAsync(res, 200, new { ok = true, app = "HoangIDM", version = "3.3.1" });
                return;
            }

            if (req.HttpMethod == "POST" && path == "/add")
            {
                LastExtensionSeenUtc = DateTime.UtcNow;
                using var reader = new StreamReader(req.InputStream, Encoding.UTF8);
                var body = await reader.ReadToEndAsync();
                var payload = JsonSerializer.Deserialize<BridgeAddRequest>(body, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

                if (payload == null ||
                    !Uri.TryCreate(payload.Url, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    await WriteJsonAsync(res, 400, new { ok = false, error = "Invalid URL" });
                    return;
                }

                _onAddRequest(payload);
                await WriteJsonAsync(res, 200, new { ok = true });
                return;
            }

            await WriteJsonAsync(res, 404, new { ok = false, error = "Not found" });
        }
        catch (Exception ex)
        {
            try { await WriteJsonAsync(res, 500, new { ok = false, error = ex.Message }); } catch { }
        }
    }

    private static async Task WriteJsonAsync(HttpListenerResponse res, int status, object data)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data));
        res.StatusCode = status;
        res.ContentType = "application/json; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
        res.Close();
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _cts?.Dispose();
    }
}
