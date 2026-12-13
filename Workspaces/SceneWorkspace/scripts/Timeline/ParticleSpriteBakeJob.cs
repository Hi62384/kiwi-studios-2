using Godot;
using System;
using System.IO;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

internal static class ParticleSpriteBakeJob
{
    internal const int MaximumFrames = 120;
    internal const long MaximumAtlasBytes = 32L * 1024 * 1024;
    internal sealed record Options(double From, double To, int Rate, int Size, float View,
        KiwiSpriteSheet.Playback Playback, Vector3? Center = null, Vector2? CameraAngles = null,
        Vector2? Pivot = null);

    // Angles use yaw around world Y and elevation above the XZ plane.
    // The omitted settings retain the original capture framing.
    internal static Vector3 CaptureCenter(Options options, bool canvas) =>
        options.Center ?? (canvas ? Vector3.Zero : new Vector3(0, .4f, 0));

    internal static Vector3 CameraPosition(Options options)
    {
        Vector3 center = CaptureCenter(options, false);
        if (options.CameraAngles is not { } angles) return center + new Vector3(3, 1.8f, 5.6f);
        float yaw = Mathf.DegToRad(angles.X), elevation = Mathf.DegToRad(angles.Y);
        float horizontal = Mathf.Cos(elevation);
        var direction = new Vector3(Mathf.Sin(yaw) * horizontal, Mathf.Sin(elevation), Mathf.Cos(yaw) * horizontal);
        return center + direction * Math.Max(6.6f, options.View * 2);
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
            options.Size is < 64 or > 512 || !float.IsFinite(options.View) || options.View is < .1f or > 100)
            return "Choose a valid local-time interval, frame size, rate and view scale.";
        if (options.Center is { } center && (!center.IsFinite() || Math.Abs(center.X) > 10000 ||
                Math.Abs(center.Y) > 10000 || Math.Abs(center.Z) > 10000) ||
            options.CameraAngles is { } angles && (!angles.IsFinite() || Math.Abs(angles.X) > 360 ||
                Math.Abs(angles.Y) > 89) ||
            options.Pivot is { } pivot && (!pivot.IsFinite() || pivot.X is < 0 or > 1 || pivot.Y is < 0 or > 1))
            return "Choose a finite capture center, camera elevation between -89 and 89 degrees, and a normalized sprite pivot.";
        if (!Enum.IsDefined(typeof(KiwiSpriteSheet.Playback), options.Playback)) return "Choose a valid playback mode.";
        double requested = Math.Ceiling((options.To - options.From) * options.Rate - 1e-8);
        if (requested < 1 || requested > MaximumFrames) return "Bake at most 120 frames per sprite sheet.";
        int frames = (int)requested;
        int columns = (int)Math.Ceiling(Math.Sqrt(frames)), rows = (frames + columns - 1) / columns;
        long width = columns * (options.Size + 1L) + 1, height = rows * (options.Size + 1L) + 1;
        if (width > 4096 || height > 4096 || width * height * 4 > MaximumAtlasBytes)
            return "Atlas exceeds the 4096-pixel or 32 MiB limit. Reduce frame size or sample count.";
        return "";
    }

    private static string ValidateStack(Settings values)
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
            using var row = value.AsGodotDictionary();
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
        if (System.IO.Path.GetExtension(destination).ToLowerInvariant() != ".res") return "Choose a binary .res destination.";
        int frames = (int)Math.Ceiling((options.To - options.From) * options.Rate - 1e-8);
        int columns = (int)Math.Ceiling(Math.Sqrt(frames)), rows = (frames + columns - 1) / columns;
        var frameSize = new Vector2I(options.Size, options.Size);
        var atlasSize = new Vector2I(columns, rows) * (frameSize + Vector2I.One) + Vector2I.One;
        var view = new SubViewport
        {
            Size = frameSize, OwnWorld3D = true, World2D = new World2D(), TransparentBg = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always
        };
        bool canvas = actor.type_id.ToString() == "particles_2d";
        using var previewData = new ActorData { id = "particle_sprite_bake", type_id = canvas ? "particles_2d" : "particles_3d" };
        string staging = destination + "." + Guid.NewGuid().ToString("N") + ".res";
        try
        {
            owner.AddChild(view);
            ActorRuntime runtime = canvas ? new ActorUIRuntime { actor = previewData } : new ActorRuntime { actor = previewData };
            view.AddChild(runtime);
            if (runtime is ActorUIRuntime ui)
            {
                ui.anchor.Position = CanvasOrigin(options, (Vector2)frameSize);
                ui.anchor.Scale = Vector2.One * options.View;
                if (ui.particles_2d != null) { ui.particles_2d.Emitting = false; ui.particles_2d.Visible = false; }
            }
            else
            {
                var camera = new Camera3D { Current = true, Projection = Camera3D.ProjectionType.Orthogonal, Size = options.View };
                view.AddChild(camera);
                camera.LookAtFromPosition(CameraPosition(options), CaptureCenter(options, false));
                view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-45, -30, 0), LightEnergy = 1.2f });
            }
            var particles = new ParticleEmitterStack(runtime);
            using var atlas = Image.CreateEmpty(atlasSize.X, atlasSize.Y, false, Image.Format.Rgba8);
            atlas.Fill(new Color(0, 0, 0, 0));
            using var sheet = new KiwiSpriteSheet
            {
                FrameCount = frames, FramesPerSecond = options.Rate, FrameSize = frameSize,
                Grid = new Vector2I(columns, rows), Padding = 1, SourceStart = options.From,
                SourceRegion = new Rect2I(Vector2I.Zero, frameSize), PlaybackMode = options.Playback,
                Pivot = options.Pivot ?? Vector2.One * .5f
            };
            for (int index = 0; index < frames; index++)
            {
                if (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree() || !current()) return "Bake cancelled; previous file preserved.";
                double at = options.From + index / (double)options.Rate;
                using var values = ActorAnimation.sampled_values(actor, at);
                invalid = ValidateStack(values);
                if (invalid.Length > 0) return invalid;
                particles.Update(values, at);
                particles.Seek(at, false, true);
                // Native particle processing requests are executed by the renderer.
                await owner.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                if (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree() || !current()) return "Bake cancelled; previous file preserved.";
                await owner.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                if (!GodotObject.IsInstanceValid(view) || !view.IsInsideTree() || !current()) return "Bake cancelled; previous file preserved.";
                using var image = view.GetTexture().GetImage();
                if (image == null || image.IsEmpty() || image.GetSize() != frameSize) return "The particle renderer did not produce a frame.";
                if (image.GetFormat() != Image.Format.Rgba8) image.Convert(Image.Format.Rgba8);
                atlas.BlitRect(image, new Rect2I(Vector2I.Zero, frameSize), sheet.Region(index).Position);
                progress($"Frame {index + 1}/{frames}");
            }
            if (!current()) return "Bake cancelled; previous file preserved.";
            sheet.Atlas = ImageTexture.CreateFromImage(atlas);
            if (ResourceSaver.Save(sheet, staging, ResourceSaver.SaverFlags.Compress) != Error.Ok)
                return "Could not save the sprite sheet.";
            if (!current()) return "Bake cancelled; previous file preserved.";
            File.Move(staging, destination, true);
            return "";
        }
        catch (Exception error) { return "Particle sprite bake failed: " + error.Message; }
        finally
        {
            if (GodotObject.IsInstanceValid(view)) view.QueueFree();
            try { if (File.Exists(staging)) File.Delete(staging); } catch (IOException) { }
        }
    }
}
