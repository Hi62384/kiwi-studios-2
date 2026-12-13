using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static class CompositeMediaCapabilities
{
    internal sealed record Report(bool Ffmpeg, bool Ffprobe, string[] Filters, bool OnnxRuntime)
    {
        internal bool SourceDecoder => Ffmpeg && Ffprobe;
        internal string Describe()
        {
            string Available(bool value) => value ? "Available" : "Unavailable";
            var text = new StringBuilder();
            text.AppendLine("LOCAL MEDIA BACKENDS");
            text.AppendLine("FFmpeg · " + Available(Ffmpeg));
            text.AppendLine("FFprobe · " + Available(Ffprobe));
            text.AppendLine("Source-quality indexed video decoder · " + Available(SourceDecoder));
            text.AppendLine("Built-in C# feature tracking, planar/3D stabilization and classical motion repair · " +
                (SourceDecoder ? "Ready for supported video sources" : "Video decoding requires FFmpeg and FFprobe"));
            text.AppendLine("Optional FFmpeg stabilization filters (discovery only) · " +
                (Filters.Length == 0 ? "None detected" : string.Join(", ", Filters)));
            text.AppendLine("OpenCV · Not required by the built-in C# algorithms; no external OpenCV backend selected.");
            text.AppendLine("ONNX Runtime API 14 · " + Available(OnnxRuntime));
            text.AppendLine("Optional subject matte, two-image optical flow and image inpainting · " +
                (OnnxRuntime ? "Runtime available; choose a compatible local model in the corresponding tool." :
                    "Unavailable until a compatible runtime is installed."));
            text.AppendLine();
            text.AppendLine("Manual masks, image compositing, keying and non-AI image repairs remain available without optional models.");
            if (!SourceDecoder)
                text.AppendLine("Install FFmpeg and FFprobe on PATH or set kiwi/media/ffmpeg_path and kiwi/media/ffprobe_path in Project Settings.");
            if (!OnnxRuntime)
                text.AppendLine("Install a compatible ONNX Runtime library and set KIWI_ONNX_RUNTIME to its full library path.");
            text.AppendLine("A successful capability check does not validate every codec, model tensor contract or production shot.");
            return text.ToString();
        }
    }

    private const int OutputLimit = 128 * 1024;
    private static readonly string[] Stabilizers = { "deshake", "vidstabdetect", "vidstabtransform" };
    internal static string[] FilterNames(string output)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (string line in output.Split('\n'))
        {
            var columns = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length >= 3 && columns[0].Length == 3 && Stabilizers.Contains(columns[1], StringComparer.Ordinal))
                found.Add(columns[1]);
        }
        return Stabilizers.Where(found.Contains).ToArray();
    }

    internal static async Task<Report> Probe(string ffmpeg, string ffprobe, CancellationToken cancel, string? runtime = null)
    {
        cancel.ThrowIfCancellationRequested();
        var encode = await Command(ffmpeg, "-version", cancel).ConfigureAwait(false);
        var probe = await Command(ffprobe, "-version", cancel).ConfigureAwait(false);
        var filters = encode.Ok ? await Command(ffmpeg, "-filters", cancel).ConfigureAwait(false) : (Ok: false, Output: "");
        cancel.ThrowIfCancellationRequested();
        return new Report(encode.Ok, probe.Ok, filters.Ok ? FilterNames(filters.Output) : Array.Empty<string>(),
            LocalOnnxSession.RuntimeAvailable(runtime));
    }

    private static async Task<(bool Ok, string Output)> Command(string executable, string option, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(executable)) return (false, "");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var process = new Process { StartInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        }};
        process.StartInfo.ArgumentList.Add(option);
        bool started = false;
        try
        {
            started = process.Start();
            if (!started) return (false, "");
            var stdout = ReadBounded(process.StandardOutput, timeout.Token);
            var stderr = ReadBounded(process.StandardError, timeout.Token);
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            return (process.ExitCode == 0, stdout.Result + "\n" + stderr.Result);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return (false, ""); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        { return (false, ""); }
        finally
        {
            if (started)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
        }
    }

    private static async Task<string> ReadBounded(StreamReader reader, CancellationToken cancel)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancel).ConfigureAwait(false)) > 0)
        {
            int take = Math.Min(count, OutputLimit - text.Length);
            if (take > 0) text.Append(buffer, 0, take);
        }
        return text.ToString();
    }

    internal static async void Show(Control workspace)
    {
        string ffmpeg = ActorVideo.executable("ffmpeg"), ffprobe = ActorVideo.executable("ffprobe");
        var dialog = new AcceptDialog { Title = "Media Capabilities", DialogText = "Checking local backends…", MinSize = new Vector2I(620, 340) };
        workspace.AddChild(dialog);
        using var cancel = new CancellationTokenSource();
        bool finished = false;
        void Close()
        {
            if (!finished) cancel.Cancel();
            if (GodotObject.IsInstanceValid(dialog)) dialog.QueueFree();
        }
        dialog.Confirmed += Close;
        dialog.CloseRequested += Close;
        dialog.TreeExiting += () => { if (!finished) cancel.Cancel(); };
        dialog.PopupCentered();
        try
        {
            var report = await Task.Run(() => Probe(ffmpeg, ffprobe, cancel.Token), cancel.Token);
            if (!cancel.IsCancellationRequested && GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion())
                dialog.DialogText = report.Describe();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!cancel.IsCancellationRequested && GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion())
                dialog.DialogText = "Capability check failed: " + error.Message;
        }
        finally { finished = true; }
    }
}
