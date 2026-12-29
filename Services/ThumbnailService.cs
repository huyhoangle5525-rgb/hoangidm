using System.Diagnostics;
using System.IO;
using HoangIDM.Models;

namespace HoangIDM.Services;

public static class ThumbnailService
{
    public static readonly string ThumbsDir = Path.Combine(StorageService.AppDataDir, "thumbs");

    public static string GetThumbPath(string itemId) => Path.Combine(ThumbsDir, $"{itemId}.jpg");

    public static async Task<string?> GenerateVideoThumbnailAsync(DownloadItem item, string ffmpegPath = "ffmpeg")
    {
        if (item.Category != FileCategory.Video) return null;
        if (string.IsNullOrWhiteSpace(item.FullPath) || !File.Exists(item.FullPath)) return null;

        try
        {
            Directory.CreateDirectory(ThumbsDir);
            var outPath = GetThumbPath(item.Id);
            if (File.Exists(outPath) && new FileInfo(outPath).Length > 0)
                return outPath;

            if (await RunFfmpegAsync(ffmpegPath, item.FullPath, outPath, "00:00:02"))
                return outPath;

            if (await RunFfmpegAsync(ffmpegPath, item.FullPath, outPath, "00:00:00"))
                return outPath;
        }
        catch { }

        return null;
    }

    private static async Task<bool> RunFfmpegAsync(string ffmpegPath, string inputPath, string outputPath, string seekTime)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            Arguments = $"-y -ss {seekTime} -i \"{inputPath}\" -frames:v 1 -vf \"scale=160:-1\" -q:v 4 \"{outputPath}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi);
        if (proc == null) return false;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await proc.WaitForExitAsync(cts.Token);
        }
        catch
        {
            try { if (!proc.HasExited) proc.Kill(true); } catch { }
            return false;
        }

        return proc.ExitCode == 0 && File.Exists(outputPath) && new FileInfo(outputPath).Length > 0;
    }

    public static void DeleteThumbnail(string itemId)
    {
        try
        {
            var path = GetThumbPath(itemId);
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }
}
