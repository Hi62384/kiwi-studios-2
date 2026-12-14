using Godot;
using System;
using System.IO;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

internal static class ParticleSpriteBakeJob
{
    internal const int MaximumFrames = 120;
    internal const long MaximumAtlasBytes = 32L * 1024 * 1024;
    internal enum OutputMode { SpriteSheet, PngSequence, ExrSequence }
    internal static bool SupportsHdrCapture => RenderingServer.GetCurrentRenderingMethod() == "forward_plus";
    internal static bool IsSequence(OutputMode mode) => mode is OutputMode.PngSequence or OutputMode.ExrSequence;
    internal static string Extension(OutputMode mode) => mode switch
    {
        OutputMode.PngSequence => "png", OutputMode.ExrSequence => "exr", _ => "res"
    };
    internal sealed record Options(double From, double To, int Rate, int Size, float View,
        KiwiSpriteSheet.Playback Playback, Vector3? Center = null, Vector2? CameraAngles = null,
        Vector2? Pivot = null, int? Height = null, int Columns = 0, int Padding = 1,
        bool ColumnMajor = false, int Supersampling = 1, float? PerspectiveFov = null,
        float? CameraDistance = null, OutputMode Output = OutputMode.SpriteSheet,
        bool UnpremultiplyAlpha = false);

    internal static Vector2I FrameSize(Options options) => new(options.Size, options.Height ?? options.Size);
    internal static int FrameCount(Options options) => (int)Math.Ceiling((options.To - options.From) * options.Rate - 1e-8);
    internal static Vector2I Grid(Options options)
    {
        int frames = FrameCount(options);
        var size = FrameSize(options);
        int columns = options.Columns == 0
            ? Math.Clamp((int)Math.Ceiling(Math.Sqrt(frames * (double)(size.Y + options.Padding) /
                (size.X + options.Padding))), 1, frames)
            : options.Columns;
        return new Vector2I(columns, (frames + columns - 1) / columns);
    }
    internal static string SequenceDirectory(string path) =>
        System.IO.Path.ChangeExtension(ProjectSettings.GlobalizePath(path), null) + "_frames";

    // Angles use yaw around world Y and elevation above the XZ plane.
    // The omitted settings retain the original capture framing.
    internal static Vector3 CaptureCenter(Options options, bool canvas) =>
        options.Center ?? (canvas ? Vector3.Zero : new Vector3(0, .4f, 0));

    internal static Vector3 CameraPosition(Options options)
    {
        Vector3 center = CaptureCenter(options, false);
        if (options.CameraAngles is not { } angles)
        {
            var offset = new Vector3(3, 1.8f, 5.6f);
            return center + (options.CameraDistance is { } distance ? offset.Normalized() * distance : offset);
        }
        float yaw = Mathf.DegToRad(angles.X), elevation = Mathf.DegToRad(angles.Y);
        float horizontal = Mathf.Cos(elevation);
        var direction = new Vector3(Mathf.Sin(yaw) * horizontal, Mathf.Sin(elevation), Mathf.Cos(yaw) * horizontal);
        return center + direction * (options.CameraDistance ?? Math.Max(6.6f, options.View * 2));
    }

    internal static Vector2 CanvasOrigin(Options options, Vector2 frameSize)
    {
        Vector3 center = CaptureCenter(options, true);
        return frameSize * .5f - new Vector2(center.X, center.Y) * options.View;
    }

    internal static string Validate(Options options)
    {
        if (!double.IsFinite(options.From) || !double.IsFinite(options.To) || options.From < 0 ||
            options.To <= options.From || options.To > 60 || options.Rate is < 1 or > 30 ||
            options.Size is < 64 or > 512 || (options.Height ?? options.Size) is < 64 or > 512 ||
            !float.IsFinite(options.View) || options.View is < .1f or > 100 ||
            options.Padding is < 0 or > 16 || options.Supersampling is not (1 or 2))
            return "Choose a valid local-time interval, frame size, rate and view scale.";
        if (options.Center is { } center && (!center.IsFinite() || Math.Abs(center.X) > 10000 ||
                Math.Abs(center.Y) > 10000 || Math.Abs(center.Z) > 10000) ||
            options.CameraAngles is { } angles && (!angles.IsFinite() || Math.Abs(angles.X) > 360 ||
                Math.Abs(angles.Y) > 89) ||
            options.Pivot is { } pivot && (!pivot.IsFinite() || pivot.X is < 0 or > 1 || pivot.Y is < 0 or > 1))
            return "Choose a finite capture center, camera elevation between -89 and 89 degrees, and a normalized sprite pivot.";
        if (options.PerspectiveFov is { } fov && (!float.IsFinite(fov) || fov is < 10 or > 120) ||
            options.CameraDistance is { } distance && (!float.IsFinite(distance) || distance is < .1f or > 1000))
            return "Choose a finite camera distance and perspective FOV between 10 and 120 degrees.";
        if (!Enum.IsDefined(typeof(KiwiSpriteSheet.Playback), options.Playback) ||
            !Enum.IsDefined(typeof(OutputMode), options.Output)) return "Choose a valid playback and output mode.";
        double requested = Math.Ceiling((options.To - options.From) * options.Rate - 1e-8);
        if (requested < 1 || requested > MaximumFrames) return "Bake at most 120 frames per sprite sheet.";
        int frames = (int)requested;
        if (IsSequence(options.Output)) return "";
        if (options.Columns < 0 || options.Columns > frames) return "Atlas columns must be automatic (0) or at most the frame count.";
        var grid = Grid(options);
        var size = FrameSize(options);
        long width = grid.X * (size.X + (long)options.Padding) + options.Padding;
        long height = grid.Y * (size.Y + (long)options.Padding) + options.Padding;
        if (width > 4096 || height > 4096 || width * height * 4 > MaximumAtlasBytes)
            return "Atlas exceeds the 4096-pixel or 32 MiB limit. Reduce frame size or sample count, or choose a PNG sequence.";
        return "";
    }

    // Box-filter transparent edges in alpha-weighted RGB, avoiding dark
    // bleed from empty texels. The optional premultiplied input mode is
    // explicit because the renderer / custom shader determines alpha encoding.
    // Only one frame and a bounded output byte buffer are allocated.
    internal static Image Resample(Image source, int factor, bool premultiplied)
    {
        int width = source.GetWidth(), height = source.GetHeight();
        if (source.GetFormat() != Image.Format.Rgba8 || factor is not (1 or 2) ||
            width < 1 || height < 1 || width > 1024 || height > 1024 ||
            width % factor != 0 || height % factor != 0)
            throw new ArgumentException("Unsupported VFX capture frame.");
        int outWidth = width / factor, outHeight = height / factor, count = factor * factor;
        byte[] input = source.GetData(), output = new byte[outWidth * outHeight * 4];
        for (int y = 0; y < outHeight; y++)
        for (int x = 0; x < outWidth; x++)
        {
            int red = 0, green = 0, blue = 0, alpha = 0;
            for (int dy = 0; dy < factor; dy++)
            for (int dx = 0; dx < factor; dx++)
            {
                int i = ((y * factor + dy) * width + x * factor + dx) * 4;
                int a = input[i + 3];
                // Fully transparent premultiplied texels contain no color
                // contribution even if a custom shader wrote nonzero RGB.
                int weight = premultiplied ? (a == 0 ? 0 : 255) : a;
                red += input[i] * weight; green += input[i + 1] * weight; blue += input[i + 2] * weight;
                alpha += a;
            }
            int at = (y * outWidth + x) * 4;
            if (alpha > 0)
            {
                output[at] = (byte)Math.Min(255, (red + alpha / 2) / alpha);
                output[at + 1] = (byte)Math.Min(255, (green + alpha / 2) / alpha);
                output[at + 2] = (byte)Math.Min(255, (blue + alpha / 2) / alpha);
            }
            output[at + 3] = (byte)((alpha + count / 2) / count);
        }
        return Image.CreateFromData(outWidth, outHeight, false, Image.Format.Rgba8, output);
    }

    // HDR readback must already be floating-point RGBA. Never promote an
    // 8-bit screenshot and label it HDR. Work directly on the native float/
    // half data, without an additional full-size conversion buffer.
    internal static bool FloatingRgba(Image image) =>
        image.GetFormat() is Image.Format.Rgbaf or Image.Format.Rgbah;

    internal static Image ResampleHdr(Image source, int factor, bool premultiplied)
    {
        int width = source.GetWidth(), height = source.GetHeight();
        if (!FloatingRgba(source) || factor is not (1 or 2) ||
            width < 1 || height < 1 || width > 1024 || height > 1024 ||
            width % factor != 0 || height % factor != 0)
            throw new ArgumentException("HDR capture needs a bounded floating-point RGBA frame.");
        bool half = source.GetFormat() == Image.Format.Rgbah;
        int outWidth = width / factor, outHeight = height / factor, count = factor * factor;
        byte[] input = source.GetData(), output = new byte[outWidth * outHeight * 16];
        var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(output.AsSpan());
        var floats = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(input.AsSpan());
        var halves = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(input.AsSpan());
        static float Finite(float value) => float.IsFinite(value) ? value : 0;
        for (int y = 0; y < outHeight; y++)
        for (int x = 0; x < outWidth; x++)
        {
            double red = 0, green = 0, blue = 0, alpha = 0;
            for (int dy = 0; dy < factor; dy++)
            for (int dx = 0; dx < factor; dx++)
            {
                int i = ((y * factor + dy) * width + x * factor + dx) * 4;
                float r = Finite(half ? (float)halves[i] : floats[i]);
                float g = Finite(half ? (float)halves[i + 1] : floats[i + 1]);
                float b = Finite(half ? (float)halves[i + 2] : floats[i + 2]);
                float a = Math.Clamp(Finite(half ? (float)halves[i + 3] : floats[i + 3]), 0, 1);
                double weight = a <= 0 ? 0 : premultiplied ? 1 : a;
                red += r * weight; green += g * weight; blue += b * weight;
                alpha += a;
            }
            int at = (y * outWidth + x) * 4;
            if (alpha > 1e-12)
            {
                pixels[at] = Finite((float)(red / alpha));
                pixels[at + 1] = Finite((float)(green / alpha));
                pixels[at + 2] = Finite((float)(blue / alpha));
            }
            pixels[at + 3] = (float)(alpha / count);
        }
        return Image.CreateFromData(outWidth, outHeight, false, Image.Format.Rgbaf, output);
    }

    private static string ValidateStack(Settings values, bool canvas, System.Collections.Generic.Dictionary<string,string> shaderErrors)
    {
        using var stack = values.GetValueOrDefault(ParticleEmitterStack.Property, new Settings()).AsGodotDictionary();
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        using var graphData = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        var graph = graphData.Count == 0 ? null : ParticleCueGraph.Compile(graphData);
        int count = 0;
        foreach (string id in stack.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray())
        {
            if (++count > ParticleEmitterStack.MaximumEmitters) break;
            if (!rows.TryGetValue(id, out var value) || value.VariantType != Variant.Type.Dictionary) continue;
            using var authored = value.AsGodotDictionary();
            using var row = ParticleAppearanceLinks.IsLinked(authored) ? ParticleAppearanceLinks.EffectiveRow(authored, canvas) : value.AsGodotDictionary();
            if (row.GetValueOrDefault("enabled", true).AsBool() && row.GetValueOrDefault("render_mode", 0).AsInt32() == 0 &&
                ParticleBlend.BackgroundDependent(ParticleBlend.Resolve(row)))
                return "Subtract and multiply require the scene background; transparent sprite baking cannot preserve that blend. Render the scene instead.";
            foreach (string field in new[] { ParticleCustomMaterial.HeadField, ParticleCustomMaterial.TrailField })
            {
                string path = row.GetValueOrDefault(field, "").AsString();
                if (path.Length == 0) continue;
                if (!shaderErrors.TryGetValue(path, out var error))
                {
                    if (shaderErrors.Count >= ParticlePresetDependencies.MaximumReferences)
                        return "Custom shader dependency budget exceeded; shorten the capture or reduce animated assets.";
                    shaderErrors[path] = error = ParticleCustomMaterial.BakeError(path, canvas);
                }
                if (error.Length > 0) return error;
            }
            if (row.GetValueOrDefault("backend", 0).AsInt32() == 2 ||
                row.GetValueOrDefault("emission_actor", "").AsString().Length > 0 ||
                row.GetValueOrDefault("bolt_start_actor", "").AsString().Length > 0 ||
                row.GetValueOrDefault("bolt_end_actor", "").AsString().Length > 0 ||
                row.GetValueOrDefault("bolt_targets", Array.Empty<string>()).AsStringArray().Length > 0 ||
                graph?.HasSceneSource(id) == true)
                return "This stack depends on scene actors, events or timeline physics. Bake the scene/group instead.";
        }
        return rows.Count == 0 ? "Add an emitter layer before baking." : "";
    }

    internal static async Task<string> Run(Node owner, ActorData actor, Options options, string path,
        Func<bool> current, Action<string> progress)
    {
        string invalid = Validate(options);
        if (invalid.Length > 0) return invalid;
        if (DisplayServer.GetName() == "headless" || !GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree() ||
            !GodotObject.IsInstanceValid(actor) || !current()) return "A live rendering viewport is required.";
        string destination = ProjectSettings.GlobalizePath(path);
        bool sequence = IsSequence(options.Output), hdr = options.Output == OutputMode.ExrSequence;
        if (hdr && !SupportsHdrCapture)
            return "HDR EXR capture requires Forward+. Use PNG on this renderer.";
        string extension = Extension(options.Output);
        if (System.IO.Path.GetExtension(destination).ToLowerInvariant() != "." + extension)
            return sequence ? "Choose a ." + extension + " base name for a new sequence folder." : "Choose a binary .res destination.";
        if (sequence)
        {
            destination = SequenceDirectory(path);
            if (Directory.Exists(destination) || File.Exists(destination))
                return "The sequence folder already exists. Choose a new base name; existing frames were preserved.";
        }
        int frames = FrameCount(options);
        var frameSize = FrameSize(options);
        var grid = sequence ? Vector2I.One : Grid(options);
        var atlasSize = grid * (frameSize + Vector2I.One * options.Padding) + Vector2I.One * options.Padding;
        var renderSize = frameSize * options.Supersampling;
        var view = new SubViewport
        {
            Size = renderSize, OwnWorld3D = true, World2D = new World2D(), TransparentBg = true,
            UseHdr2D = hdr, RenderTargetUpdateMode = SubViewport.UpdateMode.Always
        };
        bool canvas = actor.type_id.ToString() == "particles_2d";
        using var previewData = new ActorData { id = "particle_sprite_bake", type_id = canvas ? "particles_2d" : "particles_3d" };
        string staging = destination + "." + Guid.NewGuid().ToString("N") + (sequence ? ".tmp" : ".res");
        try
        {
            if (sequence) Directory.CreateDirectory(staging);
            owner.AddChild(view);
            ActorRuntime runtime = canvas ? new ActorUIRuntime { actor = previewData } : new ActorRuntime { actor = previewData };
            view.AddChild(runtime);
            if (runtime is ActorUIRuntime ui)
            {
                ui.anchor.Position = CanvasOrigin(options, (Vector2)frameSize) * options.Supersampling;
                ui.anchor.Scale = Vector2.One * options.View * options.Supersampling;
                if (ui.particles_2d != null) { ui.particles_2d.Emitting = false; ui.particles_2d.Visible = false; }
            }
            else
            {
                var camera = new Camera3D
                {
                    Current = true,
                    Projection = options.PerspectiveFov.HasValue ? Camera3D.ProjectionType.Perspective : Camera3D.ProjectionType.Orthogonal,
                    Size = options.View, Fov = options.PerspectiveFov ?? 75
                };
                view.AddChild(camera);
                camera.LookAtFromPosition(CameraPosition(options), CaptureCenter(options, false));
                view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-45, -30, 0), LightEnergy = 1.2f });
            }
            var particles = new ParticleEmitterStack(runtime);
            using var atlas = sequence ? null : Image.CreateEmpty(atlasSize.X, atlasSize.Y, false, Image.Format.Rgba8);
            atlas?.Fill(new Color(0, 0, 0, 0));
            using var sheet = new KiwiSpriteSheet
            {
                FrameCount = frames, FramesPerSecond = options.Rate, FrameSize = frameSize,
                Grid = grid, Padding = options.Padding, ColumnMajor = options.ColumnMajor, SourceStart = options.From,
                SourceRegion = new Rect2I(Vector2I.Zero, frameSize), PlaybackMode = options.Playback,
                Pivot = options.Pivot ?? Vector2.One * .5f
            };
            var shaderErrors = new System.Collections.Generic.Dictionary<string,string>(StringComparer.Ordinal);
            for (int index = 0; index < frames; index++)
            {
                if (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree() || !current()) return "Bake cancelled; previous file preserved.";
                double at = options.From + index / (double)options.Rate;
                using var values = ActorAnimation.sampled_values(actor, at);
                invalid = ValidateStack(values, canvas, shaderErrors);
                if (invalid.Length > 0) return invalid;
                particles.Update(values, at);
                particles.Seek(at, false, true, captureReplay: true);
                if (particles.CaptureReplayError.Length > 0) return particles.CaptureReplayError;
                // Native particle processing requests are executed by the renderer.
                await owner.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                if (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree() || !current()) return "Bake cancelled; previous file preserved.";
                await owner.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                if (!GodotObject.IsInstanceValid(view) || !view.IsInsideTree() || !current()) return "Bake cancelled; previous file preserved.";
                using var image = view.GetTexture().GetImage();
                if (image == null || image.IsEmpty() || image.GetSize() != renderSize) return "The particle renderer did not produce a frame.";
                if (hdr && !FloatingRgba(image))
                    return "The renderer did not expose floating-point RGBA; no HDR output was published.";
                if (!hdr && image.GetFormat() != Image.Format.Rgba8) image.Convert(Image.Format.Rgba8);
                using var filtered = hdr ? ResampleHdr(image, options.Supersampling, options.UnpremultiplyAlpha) :
                    options.Supersampling > 1 || options.UnpremultiplyAlpha
                    ? Resample(image, options.Supersampling, options.UnpremultiplyAlpha) : null;
                var frame = filtered ?? image;
                if (sequence)
                {
                    string framePath = System.IO.Path.Combine(staging, $"frame_{index:D4}.{extension}");
                    Error written = hdr ? frame.SaveExr(framePath) : frame.SavePng(framePath);
                    if (written != Error.Ok)
                        return "Could not save a " + extension.ToUpperInvariant() + " frame; previous outputs were preserved.";
                }
                else atlas!.BlitRect(frame, new Rect2I(Vector2I.Zero, frameSize), sheet.Region(index).Position);
                progress($"Frame {index + 1}/{frames}");
            }
            if (!current()) return "Bake cancelled; previous file preserved.";
            if (sequence)
            {
                var manifest = new
                {
                    version = 1, format = hdr ? "exr_rgba_float" : "png_rgba8", frame_count = frames, fps = options.Rate,
                    width = frameSize.X, height = frameSize.Y, source_start = options.From,
                    encoding = hdr ? "linear_hdr_viewport" : "renderer_values",
                    renderer = RenderingServer.GetCurrentRenderingMethod(),
                    playback = options.Playback.ToString(), filename_pattern = "frame_{index:D4}." + extension,
                    pivot_x = sheet.Pivot.X, pivot_y = sheet.Pivot.Y, supersampling = options.Supersampling,
                    alpha = options.UnpremultiplyAlpha ? "straight_from_premultiplied" :
                        options.Supersampling > 1 ? "alpha_weighted_straight_input" : "renderer_values"
                };
                File.WriteAllText(System.IO.Path.Combine(staging, "manifest.json"),
                    System.Text.Json.JsonSerializer.Serialize(manifest));
                if (!current()) return "Bake cancelled; previous outputs preserved.";
                // Publish the complete sequence in one directory rename.
                // Directory.Move refuses an existing destination.
                Directory.Move(staging, destination);
            }
            else
            {
                sheet.Atlas = ImageTexture.CreateFromImage(atlas!);
                if (ResourceSaver.Save(sheet, staging, ResourceSaver.SaverFlags.Compress) != Error.Ok)
                    return "Could not save the sprite sheet.";
                if (!current()) return "Bake cancelled; previous file preserved.";
                File.Move(staging, destination, true);
            }
            return "";
        }
        catch (Exception error) { return "Particle sprite bake failed: " + error.Message; }
        finally
        {
            if (GodotObject.IsInstanceValid(view)) view.QueueFree();
            try
            {
                if (sequence && Directory.Exists(staging)) Directory.Delete(staging, true);
                else if (File.Exists(staging)) File.Delete(staging);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
