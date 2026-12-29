using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using HoangIDM.Models;

namespace HoangIDM.Services;

public class ProbeResult
{
    public long ContentLength { get; set; }
    public bool SupportsRange { get; set; }
    public string SuggestedFileName { get; set; } = string.Empty;
}

public class DownloadEngine
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.None
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        return client;
    }

    private static void ApplyReferer(HttpRequestMessage req, string? referer)
    {
        if (!string.IsNullOrWhiteSpace(referer) && Uri.TryCreate(referer, UriKind.Absolute, out var refUri))
        {
            req.Headers.Referrer = refUri;
            req.Headers.TryAddWithoutValidation("Origin", $"{refUri.Scheme}://{refUri.Authority}");
        }
    }

    private static string EnsureExtension(string fileName, string? contentType)
    {
        if (!string.IsNullOrWhiteSpace(Path.GetExtension(fileName))) return fileName;
        var ct = (contentType ?? "").ToLowerInvariant();
        string ext = ct switch
        {
            var s when s.Contains("video/mp4") => ".mp4",
            var s when s.Contains("video/webm") => ".webm",
            var s when s.Contains("video/x-matroska") => ".mkv",
            var s when s.Contains("audio/mpeg") => ".mp3",
            var s when s.Contains("audio/mp4") => ".m4a",
            var s when s.Contains("audio/ogg") => ".ogg",
            _ => ""
        };
        return string.IsNullOrEmpty(ext) ? fileName : fileName + ext;
    }

    public async Task<ProbeResult> ProbeAsync(string url, string? referer, CancellationToken ct)
    {
        var result = new ProbeResult { SuggestedFileName = GuessFileNameFromUrl(url) };

        try
        {
            using var headReq = new HttpRequestMessage(HttpMethod.Head, url);
            ApplyReferer(headReq, referer);
            using var headResp = await Http.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, ct);
            if (headResp.IsSuccessStatusCode)
            {
                result.ContentLength = headResp.Content.Headers.ContentLength ?? 0;
                result.SupportsRange = headResp.Headers.AcceptRanges.Any(
                    r => string.Equals(r, "bytes", StringComparison.OrdinalIgnoreCase));
                var cdName = ExtractFileName(headResp.Content.Headers.ContentDisposition);
                if (!string.IsNullOrWhiteSpace(cdName))
                    result.SuggestedFileName = SanitizeFileName(cdName);
                result.SuggestedFileName = EnsureExtension(result.SuggestedFileName, headResp.Content.Headers.ContentType?.MediaType);
                return result;
            }
        }
        catch { }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            ApplyReferer(req, referer);
            req.Headers.Range = new RangeHeaderValue(0, 0);
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.StatusCode == HttpStatusCode.PartialContent)
            {
                result.SupportsRange = true;
                if (resp.Content.Headers.ContentRange?.Length is long total)
                    result.ContentLength = total;
            }
            else if (resp.IsSuccessStatusCode)
            {
                result.ContentLength = resp.Content.Headers.ContentLength ?? 0;
            }
            var cdName = ExtractFileName(resp.Content.Headers.ContentDisposition);
            if (!string.IsNullOrWhiteSpace(cdName))
                result.SuggestedFileName = SanitizeFileName(cdName);
            result.SuggestedFileName = EnsureExtension(result.SuggestedFileName, resp.Content.Headers.ContentType?.MediaType);
        }
        catch { }

        return result;
    }

    private static string StripRangeQueryParams(string url)
    {
        try
        {
            var uri = new Uri(url);
            if (!uri.Query.Contains("bytestart=", StringComparison.OrdinalIgnoreCase) &&
                !uri.Query.Contains("byteend=", StringComparison.OrdinalIgnoreCase))
                return url;

            var parts = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Where(p => !p.StartsWith("bytestart=", StringComparison.OrdinalIgnoreCase) &&
                            !p.StartsWith("byteend=", StringComparison.OrdinalIgnoreCase));
            var builder = new UriBuilder(uri) { Query = string.Join("&", parts) };
            return builder.Uri.ToString();
        }
        catch { return url; }
    }

    public async Task DownloadAsync(DownloadItem item, Action<DownloadItem> onProgress, CancellationToken ct)
    {
        Directory.CreateDirectory(item.SaveFolder);
        item.Url = StripRangeQueryParams(item.Url);

        if (item.TotalBytes <= 0 && item.Segments.Count == 0)
        {
            var probe = await ProbeAsync(item.Url, item.Referer, ct);
            item.TotalBytes = probe.ContentLength;
            item.SupportsRange = probe.SupportsRange;
            if (string.IsNullOrWhiteSpace(item.FileName))
                item.FileName = string.IsNullOrWhiteSpace(probe.SuggestedFileName)
                    ? "download.bin"
                    : probe.SuggestedFileName;
            else if (string.IsNullOrWhiteSpace(Path.GetExtension(item.FileName)) &&
                     !string.IsNullOrWhiteSpace(Path.GetExtension(probe.SuggestedFileName)))
                item.FileName += Path.GetExtension(probe.SuggestedFileName);
        }

        if (item.SupportsRange && item.TotalBytes > 1024 * 64 && item.SegmentCount > 1)
        {
            try
            {
                await DownloadSegmentedAsync(item, onProgress, ct);
            }
            catch (NotSupportedException)
            {
                // Server ignored HTTP Range header and returned 200 OK; safely fallback to single stream
                StorageService.DeleteParts(item.Id);
                item.Segments = new List<SegmentState>();
                item.DownloadedBytes = 0;
                item.SupportsRange = false;
                await DownloadSingleStreamAsync(item, onProgress, ct);
            }
        }
        else
        {
            await DownloadSingleStreamAsync(item, onProgress, ct);
        }
    }

    private async Task DownloadSegmentedAsync(DownloadItem item, Action<DownloadItem> onProgress, CancellationToken ct)
    {
        var partsDir = StorageService.GetPartsDir(item.Id);
        Directory.CreateDirectory(partsDir);

        if (item.Segments.Count == 0)
        {
            int count = Math.Clamp(item.SegmentCount, 1, 16);
            long chunkSize = item.TotalBytes / count;
            for (int i = 0; i < count; i++)
            {
                long start = i * chunkSize;
                long end = (i == count - 1) ? item.TotalBytes - 1 : start + chunkSize - 1;
                item.Segments.Add(new SegmentState { Index = i, Start = start, End = end, Downloaded = 0 });
            }
        }
        else
        {
            foreach (var seg in item.Segments)
            {
                var partPath = Path.Combine(partsDir, $"part{seg.Index}.tmp");
                seg.Downloaded = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
            }
        }

        item.DownloadedBytes = item.Segments.Sum(s => s.Downloaded);

        var lastSampleTime = DateTime.UtcNow;
        long lastSampleBytes = item.DownloadedBytes;
        double smoothedSpeed = 0;

        using var progressTimer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        var timerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var uiLoop = Task.Run(async () =>
        {
            try
            {
                while (await progressTimer.WaitForNextTickAsync(timerCts.Token))
                {
                    long totalDone = item.Segments.Sum(s => s.Downloaded);
                    var now = DateTime.UtcNow;
                    double dt = (now - lastSampleTime).TotalSeconds;
                    if (dt > 0.05)
                    {
                        double instant = Math.Max(0, (totalDone - lastSampleBytes) / dt);
                        smoothedSpeed = smoothedSpeed <= 0 ? instant : smoothedSpeed * 0.6 + instant * 0.4;
                        lastSampleTime = now;
                        lastSampleBytes = totalDone;
                    }
                    item.DownloadedBytes = totalDone;
                    item.SpeedBytesPerSec = smoothedSpeed;
                    onProgress(item);
                }
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);

        try
        {
            await Task.WhenAll(item.Segments.Select(seg => DownloadSegmentAsync(item.Url, item.Referer, partsDir, seg, ct)));
        }
        finally
        {
            timerCts.Cancel();
            try { await uiLoop; } catch { }
        }

        item.DownloadedBytes = item.Segments.Sum(s => s.Downloaded);
        item.DetailNote = "Đang ghép các mảnh tải...";
        onProgress(item);

        var tempOutput = item.FullPath + ".hidm_merging";
        await using (var outStream = new FileStream(tempOutput, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
        {
            foreach (var seg in item.Segments.OrderBy(s => s.Index))
            {
                var partPath = Path.Combine(partsDir, $"part{seg.Index}.tmp");
                await using var inStream = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
                await inStream.CopyToAsync(outStream, ct);
            }
        }

        if (File.Exists(item.FullPath)) File.Delete(item.FullPath);
        File.Move(tempOutput, item.FullPath);
        StorageService.DeleteParts(item.Id);

        item.DetailNote = string.Empty;
        item.SpeedBytesPerSec = 0;
        item.DownloadedBytes = item.TotalBytes;
        onProgress(item);
    }

    private static async Task DownloadSegmentAsync(string url, string? referer, string partsDir, SegmentState seg, CancellationToken ct)
    {
        long total = seg.End - seg.Start + 1;
        if (seg.Downloaded >= total) return;

        var partPath = Path.Combine(partsDir, $"part{seg.Index}.tmp");
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        ApplyReferer(req, referer);
        req.Headers.Range = new RangeHeaderValue(seg.Start + seg.Downloaded, seg.End);
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        if (resp.StatusCode != HttpStatusCode.PartialContent)
            throw new NotSupportedException("Server ignored HTTP Range header.");

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        await using var fs = new FileStream(
            partPath,
            seg.Downloaded > 0 ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            65536,
            true);

        var buffer = new byte[65536];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            await fs.WriteAsync(buffer.AsMemory(0, read), ct);
            seg.Downloaded += read;
        }
    }

    private async Task DownloadSingleStreamAsync(DownloadItem item, Action<DownloadItem> onProgress, CancellationToken ct)
    {
        var partPath = item.FullPath + ".part";
        long existing = (item.SupportsRange && File.Exists(partPath)) ? new FileInfo(partPath).Length : 0;

        using var req = new HttpRequestMessage(HttpMethod.Get, item.Url);
        ApplyReferer(req, item.Referer);
        if (existing > 0) req.Headers.Range = new RangeHeaderValue(existing, null);

        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        if (string.IsNullOrWhiteSpace(Path.GetExtension(item.FileName)))
            item.FileName = EnsureExtension(item.FileName, resp.Content.Headers.ContentType?.MediaType);

        bool append = existing > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
        if (!append) existing = 0;

        if (item.TotalBytes <= 0 && resp.Content.Headers.ContentLength is long cl)
            item.TotalBytes = cl + existing;

        item.DownloadedBytes = existing;
        item.Segments = new List<SegmentState>();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        await using var fs = new FileStream(
            partPath,
            append ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            65536,
            true);

        var buffer = new byte[65536];
        var lastTime = DateTime.UtcNow;
        long lastBytes = existing;
        double smoothedSpeed = 0;
        int read;

        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            await fs.WriteAsync(buffer.AsMemory(0, read), ct);
            item.DownloadedBytes += read;

            var now = DateTime.UtcNow;
            double dt = (now - lastTime).TotalSeconds;
            if (dt >= 0.25)
            {
                double instant = Math.Max(0, (item.DownloadedBytes - lastBytes) / dt);
                smoothedSpeed = smoothedSpeed <= 0 ? instant : smoothedSpeed * 0.6 + instant * 0.4;
                item.SpeedBytesPerSec = smoothedSpeed;
                lastTime = now;
                lastBytes = item.DownloadedBytes;
                onProgress(item);
            }
        }

        await fs.FlushAsync(ct);
        fs.Close();

        if (File.Exists(item.FullPath)) File.Delete(item.FullPath);
        File.Move(partPath, item.FullPath);
        item.SpeedBytesPerSec = 0;
        if (item.TotalBytes <= 0) item.TotalBytes = item.DownloadedBytes;
        onProgress(item);
    }

    private static string? ExtractFileName(ContentDispositionHeaderValue? cd)
    {
        if (cd == null) return null;
        var raw = cd.FileNameStar ?? cd.FileName;
        return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim('"', ' ');
    }

    public static string GuessFileNameFromUrl(string url)
    {
        try
        {
            var uri = new Uri(url);
            var seg = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
            if (!string.IsNullOrWhiteSpace(seg))
                return SanitizeFileName(seg);
        }
        catch { }
        return $"download_{DateTime.Now:yyyyMMdd_HHmmss}.bin";
    }

    public static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "download.bin" : cleaned;
    }
}
