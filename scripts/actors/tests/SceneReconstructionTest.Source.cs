using Godot;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public partial class SceneReconstructionTest
{
    // Exercise native source dimensions and decode at the bounded analysis
    // raster. These are generated known-geometry clips, not real 1080p footage.
    private async Task CheckHighResolutionSources()
    {
        string folder = Path.Combine(Path.GetTempPath(), "kiwi-reconstruction-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string ffmpeg = ActorVideo.executable("ffmpeg"), ffprobe = ActorVideo.executable("ffprobe");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(110));
        var token = limit.Token;
        async Task Encode(params string[] arguments)
        {
            var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, RedirectStandardError = true };
            foreach (var arg in new[] { "-nostdin", "-v", "error", "-y" }) start.ArgumentList.Add(arg);
            foreach (var arg in arguments) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("FFmpeg did not start.");
            var diagnostic = process.StandardError.ReadToEndAsync(token);
            try
            {
                await process.WaitForExitAsync(token);
                if (process.ExitCode != 0) throw new InvalidOperationException(await diagnostic);
            }
            finally { if (!process.HasExited) process.Kill(true); }
        }
        try
        {
            var lens = new FootageCameraCalibration.Intrinsics(50, 16.0 / 9, Vector2.One * .5f);
            var analysis = new Vector2I(256, 144);
            float[] offsets = { 0, -.42f, .48f };
            foreach (int height in new[] { 720, 1080 })
            {
                int width = height * 16 / 9;
                var native = new Vector2I(width, height);
                var timer = Stopwatch.StartNew();
                for (int frame = 0; frame < offsets.Length; frame++)
                {
                    float offset = offsets[frame];
                    byte[] pixels = await Task.Run(() =>
                    {
                        var data = new byte[width * height];
                        for (int y = 0; y < height; y++)
                        {
                            token.ThrowIfCancellationRequested();
                            float wy = (float)((.5 - (y + .5) / height) * 4 / lens.Fy);
                            for (int x = 0; x < width; x++)
                            {
                                float wx = offset + (float)(((x + .5) / width - .5) * 4 / lens.Fx);
                                double value = 128 + 42 * Math.Sin(wx * 15 + wy * 11) +
                                    30 * Math.Sin(wx * 23 - wy * 17) + 18 * Math.Cos(wy * 25);
                                data[y * width + x] = (byte)Math.Clamp((int)Math.Round(value), 0, 255);
                            }
                        }
                        return data;
                    }, token);
                    using var image = Image.CreateFromData(width, height, false, Image.Format.L8, pixels);
                    if (image.SavePng(Path.Combine(folder, $"frame{frame:D2}.png")) != Error.Ok)
                        throw new InvalidOperationException("Could not write the resolution fixture.");
                }
                string video = Path.Combine(folder, $"source-{height}.mkv");
                await Encode("-framerate", "8", "-i", Path.Combine(folder, "frame%02d.png"),
                    "-frames:v", "3", "-c:v", "ffv1", "-pix_fmt", "gray", "-threads", "1", video);
                using var info = ActorVideo.info(video);
                var geometry = CompositeFootageGeometry.Read(info);
                var index = await CompositeFootageDecoder.ReadIndex(ffprobe, video, token);
                Check(geometry.Size == native && index.Times.Length == 3 &&
                    Math.Abs(index.Times[2] - .25) < .001,
                    $"{height}p source retains native dimensions and exact presentation timestamps");
                var views = new FootageDepthSweep.View[3];
                for (int frame = 0; frame < offsets.Length; frame++)
                {
                    byte[] decoded = await CompositeFootageDecoder.Decode(ffmpeg, video, index.Times[frame],
                        analysis.X, analysis.Y, token, index.Color);
                    if (index.Color.LinearDecode) decoded = MotionTrackingWorkspace.LinearProjectionBytes(decoded, analysis.X, analysis.Y, token);
                    var luma = new byte[analysis.X * analysis.Y];
                    for (int p = 0; p < luma.Length; p++) luma[p] = decoded[p * 4];
                    views[frame] = new FootageDepthSweep.View(new Transform3D(Basis.Identity, Vector3.Right * offsets[frame]), luma, decoded);
                }
                var measured = await Task.Run(() => FootageDepthSweep.Estimate(views[0], views.Skip(1).ToArray(),
                    analysis, lens, 2.5f, 6.5f, 64, token, recoverStereo: true), token);
                var errors = measured?.Depth.Where(z => z > 0 && float.IsFinite(z)).Select(z => Math.Abs(z - 4)).Order().ToArray() ?? [];
                float median = errors.Length == 0 ? float.PositiveInfinity : errors[errors.Length / 2];
                Check(errors.Length > analysis.X * analysis.Y / 8 && median < .2f,
                    $"{height}p generated source reconstructs a known plane at {analysis.X}x{analysis.Y}: {errors.Length} measured, median {median:F3}, {timer.Elapsed.TotalSeconds:F2}s");
                File.Delete(video);
                foreach (string image in Directory.GetFiles(folder, "frame*.png")) File.Delete(image);
            }

            // Verify the real decoder and ffprobe metadata on a coded
            // landscape raster displayed as portrait, with asymmetric corners.
            using var corners = Image.CreateEmpty(1280, 720, false, Image.Format.Rgb8);
            corners.Fill(new Color(.25f, .25f, .25f));
            corners.FillRect(new Rect2I(0, 0, 320, 180), Colors.Red);
            corners.FillRect(new Rect2I(960, 0, 320, 180), Colors.Lime);
            corners.FillRect(new Rect2I(0, 540, 320, 180), Colors.Blue);
            corners.FillRect(new Rect2I(960, 540, 320, 180), Colors.Yellow);
            string imagePath = Path.Combine(folder, "corners.png"), baseClip = Path.Combine(folder, "base.mp4"),
                rotated = Path.Combine(folder, "portrait.mp4");
            if (corners.SavePng(imagePath) != Error.Ok) throw new InvalidOperationException("Could not write orientation fixture.");
            await Encode("-i", imagePath, "-frames:v", "1", "-c:v", "libx264", "-crf", "12",
                "-pix_fmt", "yuv420p", "-threads", "1", baseClip);
            await Encode("-display_rotation", "90", "-i", baseClip, "-map", "0:v:0", "-c", "copy", rotated);
            using var portraitInfo = ActorVideo.info(rotated);
            var portrait = CompositeFootageGeometry.Read(portraitInfo);
            var portraitIndex = await CompositeFootageDecoder.ReadIndex(ffprobe, rotated, token);
            var raw = await CompositeFootageDecoder.Decode(ffmpeg, rotated, portraitIndex.Times[0], 90, 160, token, portraitIndex.Color);
            if (portraitIndex.Color.LinearDecode) raw = MotionTrackingWorkspace.LinearProjectionBytes(raw, 90, 160, token);
            bool Channel(int x, int y, int channel, bool high)
                => high ? raw[(y * 90 + x) * 4 + channel] > 175 : raw[(y * 90 + x) * 4 + channel] < 80;
            Check(portrait.Size == new Vector2I(720, 1280) &&
                Channel(10, 10, 1, true) && Channel(10, 10, 0, false) &&
                Channel(80, 10, 0, true) && Channel(80, 10, 1, true) &&
                Channel(10, 150, 0, true) && Channel(10, 150, 1, false) &&
                Channel(80, 150, 2, true) && Channel(80, 150, 0, false),
                "Rotation-metadata portrait source retains oriented dimensions and actual decoded corner coordinates");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
