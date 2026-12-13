using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal static partial class FootageTrackingDecode
{
    // Leave headroom for cached half-resolution luma pyramids (at most
    // one third of the base image bytes). Base frames plus pyramids remain
    // within approximately 48 MiB, excluding fixed decoder/runtime overhead.
    public const int MemoryBudget = 36 * 1024 * 1024;
    public const int FrameLimit = 240;

    internal sealed record TimedFrame(double Seconds, FootageLumaFrame Image);
    internal sealed record TimedPixels(double Seconds, byte[] Pixels);
    [GeneratedRegex(@"pts_time:([+-]?[0-9]+(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?)")]
    private static partial Regex Timestamp();

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public static async Task<List<TimedFrame>> Read(string ffmpeg, string path, int width, int height,
        double from, double to, CancellationToken cancellation, bool lowResource = false)
    {
        var data = await ReadRaw(ffmpeg, path, width, height, from, to, false, cancellation, lowResource).ConfigureAwait(false);
        var result = new List<TimedFrame>(data.Count);
        foreach (var frame in data) result.Add(new TimedFrame(frame.Seconds, new FootageLumaFrame(width, height, frame.Pixels)));
        return result;
    }

    internal static Task<List<TimedPixels>> ReadRgb(string ffmpeg, string path, int width, int height,
        double from, double to, CancellationToken cancellation, bool lowResource = false) =>
        ReadRaw(ffmpeg, path, width, height, from, to, true, cancellation, lowResource);

    private static async Task<List<TimedPixels>> ReadRaw(string ffmpeg, string path, int width, int height,
        double from, double to, bool rgb, CancellationToken cancellation, bool lowResource = false)
    {
        if (ffmpeg.Length == 0) throw new InvalidOperationException("FFmpeg is required to track footage.");
        if (width is < 11 or > 4096 || height is < 11 or > 4096 ||
            (long)width*height*(rgb?3:1) > MemoryBudget/2 || !double.IsFinite(from) || !double.IsFinite(to) || to <= from)
            throw new ArgumentException("The tracking frame size or time range is invalid.");
        string format = rgb ? "rgb24" : "gray";
        int frameBytes = width * height * (rgb ? 3 : 1);
        int limit = Math.Clamp(MemoryBudget / frameBytes, 1, FrameLimit);
        string Seconds(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);
        var start = new ProcessStartInfo
        {
            FileName = ffmpeg, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (lowResource)
        {
            start.ArgumentList.Add("-threads");
            start.ArgumentList.Add("1");
            start.ArgumentList.Add("-filter_threads");
            start.ArgumentList.Add("1");
        }
        foreach (string argument in new[]
        {
            "-nostdin", "-hide_banner", "-loglevel", "info", "-copyts", "-start_at_zero", "-ss", Seconds(from),
            "-i", path, "-map", "0:v:0", "-an", "-sn", "-dn", "-vf",
            $"scale={width}:{height}:flags=area,format={format},showinfo",
            "-to", Seconds(to), "-fps_mode", "passthrough", "-frames:v", limit.ToString(CultureInfo.InvariantCulture),
            "-pix_fmt", format, "-threads:v", "1", "-f", "rawvideo", "pipe:1"
        }) start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new IOException("Could not start the footage decoder.");
        using var registration = cancellation.Register(() => Stop(process));
        var pts = new ConcurrentQueue<double>();
        string diagnostic = "";
        process.ErrorDataReceived += (_, args) =>
        {
            if (args.Data == null) return;
            if (args.Data.Contains("showinfo", StringComparison.Ordinal))
            {
                var stamp = Timestamp().Match(args.Data);
                if (stamp.Success && double.TryParse(stamp.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double time))
                    pts.Enqueue(time);
            }
            else if (args.Data.Contains("error", StringComparison.OrdinalIgnoreCase)) diagnostic = args.Data;
        };
        process.BeginErrorReadLine();
        var data = new List<byte[]>(limit);
        Stream pipe = process.StandardOutput.BaseStream;
        try
        {
            for (int frame = 0; frame < limit; frame++)
            {
                var bytes = new byte[frameBytes];
                int offset = 0;
                while (offset < frameBytes)
                {
                    int received = await pipe.ReadAsync(bytes.AsMemory(offset), cancellation).ConfigureAwait(false);
                    if (received == 0) break;
                    offset += received;
                }
                if (offset == 0) break;
                if (offset != frameBytes) throw new IOException("FFmpeg returned a partial tracking frame.");
                data.Add(bytes);
            }
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
            process.WaitForExit(); // Wait for the final timestamp callback as well as process exit.
            cancellation.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new IOException(diagnostic.Length > 0 ? diagnostic : "The footage could not be decoded.");
            if (pts.Count < data.Count) throw new IOException("Some footage frames do not have a usable presentation timestamp.");
            var result = new List<TimedPixels>(data.Count);
            foreach (var pixels in data)
            {
                pts.TryDequeue(out double time);
                result.Add(new TimedPixels(time, pixels));
            }
            return result;
        }
        finally { Stop(process); }
    }

    public static async Task<byte[]?> Preview(string ffmpeg, string path, int width, int height, double time,
        CancellationToken cancellation)
    {
        if (ffmpeg.Length == 0 || width is < 11 or > 960 || height is < 11 or > 960 || !double.IsFinite(time))
            return null;
        var start = new ProcessStartInfo
        {
            FileName = ffmpeg, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in new[]
        {
            "-nostdin", "-hide_banner", "-loglevel", "error", "-ss",
            Math.Max(0, time - .00001).ToString("0.#########", CultureInfo.InvariantCulture),
            "-i", path, "-map", "0:v:0", "-an", "-sn", "-dn",
            "-vf", $"scale={width}:{height}:flags=area", "-frames:v", "1",
            "-pix_fmt", "rgb24", "-threads:v", "1", "-f", "rawvideo", "pipe:1"
        }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start);
        if (process == null) return null;
        using var registration = cancellation.Register(() => Stop(process));
        var diagnostics = process.StandardError.ReadToEndAsync(cancellation);
        var pixels = new byte[width * height * 3];
        try
        {
            await process.StandardOutput.BaseStream.ReadExactlyAsync(pixels.AsMemory(), cancellation).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
            await diagnostics.ConfigureAwait(false);
            return process.ExitCode == 0 ? pixels : null;
        }
        catch (EndOfStreamException) { return null; }
        finally { Stop(process); }
    }
}
