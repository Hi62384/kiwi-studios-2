using System.Collections.Generic;
using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class ParticleVfxRegressionTest : Node
{
    private int _checks, _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool ok, string message)
    {
        _checks++;
        if (!ok) _failures++;
        GD.Print(ok ? "PASS " : "FAIL ", message);
    }

    private void VerifyCpuMotion()
    {
        var options = new ParticleCpuMotion.Options
        {
            Capacity = 3, Burst = true, Seed = 11, Lifetime = 2, Speed = 12, SpeedVariation = 0,
            Direction = Vector3.Down, Gravity = Vector3.Down * 9.8f, Spread = 0, Size = .05f,
            Collision = 1, Bounce = .8f, Friction = .2f, TrailDuration = .4f, TrailSections = 8
        };
        bool Floor(Vector3 a, Vector3 b, float radius, out ParticleCpuMotion.Contact contact)
        {
            contact = default;
            if (a.Y < radius || b.Y >= radius) return false;
            float t = (a.Y - radius) / (a.Y - b.Y);
            contact = new(a.Lerp(b, t), Vector3.Up);
            return true;
        }
        var motion = new ParticleCpuMotion(options);
        void At(double t) => motion.Sample(t, double.PositiveInfinity, 1, Vector3.Up, Vector3.Down, Floor);
        At(.2);
        var first = motion.Particles[0].Position;
        Check(first.Y >= options.Size && motion.Particles[0].Velocity.Y > 0 && motion.Particles[0].TrailCount > 1,
            "Swept CPU collision prevents tunneling, bounces and records real trajectory samples");
        At(.7); At(.2);
        Check(first.IsEqualApprox(motion.Particles[0].Position), "Fixed-step CPU simulation reproduces position after backward seek");
        options.Collision = 3;
        motion.Reset(); At(.5);
        Check(motion.Particles[0].Stuck && motion.Particles[0].Velocity.IsZeroApprox(), "CPU stick response holds at contact");
        options.Collision = 2;
        motion.Reset(); At(.2);
        Check(!motion.Particles[0].Visible && motion.Particles[0].TrailCount > 0, "Collision death preserves a fading history trail");
        At(.8);
        Check(motion.Particles[0].TrailCount == 0, "Expired CPU trails release their visible history");
        options.Collision = 0; options.Burst = false; options.Rate = 1;
        motion.Reset(); motion.Sample(70000.5, double.PositiveInfinity, 1, Vector3.Zero, Vector3.Up);
        var late = motion.Particles[0].Position;
        motion.Sample(2, double.PositiveInfinity, 1, Vector3.Zero, Vector3.Up);
        motion.Sample(70000.5, double.PositiveInfinity, 1, Vector3.Zero, Vector3.Up);
        Check(motion.Particles[0].Visible && late.Length() > .1f && late.IsEqualApprox(motion.Particles[0].Position),
            "Long looping CPU seek reconstructs absolute seeded births without replaying all previous cycles");
        var colliders = new ParticleSceneColliders();
        Check(colliders.AddPolygon(new[] { new Vector2(-3, 0), new Vector2(3, 0), new Vector2(3, 1), new Vector2(-3, 1) }),
            "Authored canvas polygon is a valid CPU collider");
        Check(colliders.Sweep(true, new Vector3(0, -10, 0), new Vector3(0, 10, 0), .2f, 1, out var canvasHit) &&
            Math.Abs(canvasHit.Position.Y + .2f) < .002f && canvasHit.Normal.Y < -.9f,
            "Fast 2D particles sweep against authored shape edges at their radius");
        Check(!colliders.Sweep(true, new Vector3(0, -10, 0), new Vector3(0, 10, 0), .2f, 2, out _),
            "CPU authored canvas collision honors layer masks");
        Check(colliders.AddBox(new Transform3D(Basis.Identity, new Vector3(0, -1, 0)), new Vector3(4, 1, 4)) &&
            colliders.Sweep(false, Vector3.Up * 10, Vector3.Down * 10, .1f, 1, out var spatialHit) &&
            Math.Abs(spatialHit.Position.Y + .4f) < .002f && spatialHit.Normal.Y > .9f,
            "Fast 3D particles sweep against the existing authored bounds collider");
        var orbit = new ParticleCpuMotion(new ParticleCpuMotion.Options
        {
            Canvas = true, Burst = true, Capacity = 1, Shape = 2, Radius = 3, RingInner = .9999f,
            Speed = 0, Lifetime = 2, Orbit = 1
        });
        orbit.Sample(0, double.PositiveInfinity, 1, Vector3.Zero, Vector3.Right);
        Vector3 initial = orbit.Particles[0].Position;
        orbit.Sample(1, double.PositiveInfinity, 1, Vector3.Zero, Vector3.Right);
        Check(initial.DistanceTo(orbit.Particles[0].Position) < .0001f && orbit.Particles[0].Velocity.IsZeroApprox(),
            $"One full planar orbit preserves radius and does not inject accumulating linear velocity ({initial} -> {orbit.Particles[0].Position})");
        var world = new ParticleCpuMotion(new ParticleCpuMotion.Options
        {
            Capacity = 5, Rate = 2, Lifetime = 2, Seed = 18, Speed = 0, Size = .05f, Spread = 0,
            TrailDuration = .25f, TrailSections = 4
        });
        Transform3D Moving(double at) => new(Basis.Identity, Vector3.Right * (float)at * 10);
        world.Sample(1.1, double.PositiveInfinity, 1, Vector3.Zero, Vector3.Up, poseAtBirth: Moving);
        Check(world.Particles[0].Position.IsZeroApprox() && Math.Abs(world.Particles[1].Position.X - 5) < .001f,
            "World-space births retain historical emitter positions rather than following the current actor");
        world.Sample(3, double.PositiveInfinity, 1, Vector3.Zero, Vector3.Up, poseAtBirth: Moving);
        world.Sample(1.1, double.PositiveInfinity, 1, Vector3.Zero, Vector3.Up, poseAtBirth: Moving);
        Check(world.Particles[0].Position.IsZeroApprox() && Math.Abs(world.Particles[1].Position.X - 5) < .001f,
            "Historical birth transforms reconstruct after rewind");
        using var memory = new System.IO.MemoryStream();
        using var writer = new System.IO.BinaryWriter(memory);
        world.WriteFrame(writer);
        int middle = (int)memory.Position;
        world.Sample(1.1 + 1.0 / 30, double.PositiveInfinity, 1, Vector3.Zero, Vector3.Up, poseAtBirth: Moving);
        world.WriteFrame(writer);
        using var bake = new ParticleCpuBake { from = 0, to = 1.0 / 30, dependency = "fixture", world_space = true,
            payload = memory.ToArray(), offsets = new[] { 0, middle, (int)memory.Position } };
        world.Reset();
        Check(bake.TryApply(world, 0) && world.Particles[1].Visible && Math.Abs(world.Particles[1].Position.X - 5) < .001f &&
            world.Particles[1].TrailCount > 1, "Motion bake restores identities, positions and recorded trail history");
        string path = "user://particle_motion_bake_fixture.res";
        Check(ResourceSaver.Save(bake, path) == Error.Ok, "CPU motion bake saves as a native resource");
        using var reopened = ResourceLoader.Load<ParticleCpuBake>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
        world.Reset();
        Check(reopened != null && reopened.TryApply(world, 0) && world.Particles[1].Visible &&
            Math.Abs(world.Particles[1].Position.X - 5) < .001f, "Saved CPU motion bake restores the same state after resource reload");
        bake.offsets = new[] { 0, 3, bake.payload.Length };
        Check(!bake.TryApply(world, 0), "Invalid motion bake frame is rejected");
        var eventSource = new ParticleCpuMotion(new ParticleCpuMotion.Options
        {
            Capacity = 2, Burst = true, Lifetime = .4f, Seed = 19, Speed = 4, SpeedVariation = 0,
            Direction = Vector3.Down, Gravity = Vector3.Zero, Spread = 0, Size = .05f, Collision = 2
        });
        var query = new ParticleCpuMotion.Query(double.PositiveInfinity, 1, Vector3.Up, Vector3.Down, Floor, null, null, 1);
        var births = eventSource.CollectEvents(query, 4, .1f, 0, 1);
        var collisions = eventSource.CollectEvents(query, 3, .1f, 0, 1);
        var deaths = eventSource.CollectEvents(query, 2, .1f, 0, 1);
        var intervals = eventSource.CollectEvents(query, 1, .1f, 0, 1);
        Check(births.Count == 2 && births.All(hit => hit.Time == 0 && hit.Position.IsEqualApprox(Vector3.Up)),
            "CPU spawn events retain seeded birth identities and positions");
        Check(collisions.Count == 2 && collisions.All(hit => hit.Normal == Vector3.Up && Math.Abs(hit.Position.Y - .05f) < .001f) &&
            deaths.Count == 2 && deaths.All(hit => hit.Time < .4),
            "CPU collision and death events use swept contact and early particle death");
        Check(intervals.Count == 4 && eventSource.CollectEvents(query, 3, .1f, 0, 1).SequenceEqual(collisions),
            "CPU interval and collision event histories reproduce identically after reconstruction");
        var childMotion = new ParticleCpuMotion(new ParticleCpuMotion.Options { Capacity = 4, Lifetime = 2, Speed = 0, Seed = 40 });
        var childBirths = collisions.Select(hit => new ParticleCpuMotion.Spawn(hit.Time, hit.Id, hit.Position, Vector3.Right * 3)).ToArray();
        var childQuery = new ParticleCpuMotion.Query(double.PositiveInfinity, 1, Vector3.Zero, Vector3.Up, null, null, null, 1, childBirths);
        childMotion.SampleExternal(.8, childQuery);
        Vector3 childPosition = childMotion.Particles[0].Position;
        childMotion.SampleExternal(.1, childQuery);
        Check(childMotion.Particles.All(p => !p.Visible), "Rewinding before a CPU secondary event removes its descendants");
        childMotion.SampleExternal(.8, childQuery);
        Check(childMotion.Particles.Count(p => p.Visible) == 2 && childPosition.X > 1 &&
            childMotion.Particles[0].Position.IsEqualApprox(childPosition),
            "CPU secondary births inherit velocity and reconstruct at the same positions");
        var breakup = new ParticleCpuMotion(new ParticleCpuMotion.Options
        {
            Capacity = 3, Lifetime = 2, Burst = true, LinkedSurface = true, BurstSpan = 1, Speed = 0,
            Points = new[] { Vector3.Zero, Vector3.Up, Vector3.Up * 2 },
            BirthFractions = new[] { .1f, .5f, .9f }
        });
        breakup.Sample(.3, double.PositiveInfinity, 1, Vector3.Zero, Vector3.Up);
        Check(breakup.Particles[0].Visible && !breakup.Particles[1].Visible && !breakup.Particles[2].Visible,
            "Progressive breakup only emits fragments behind the current dissolution front");
        breakup.Sample(.7, double.PositiveInfinity, 1, Vector3.Zero, Vector3.Up);
        Check(breakup.Particles[1].Visible && breakup.Particles[1].Position.IsEqualApprox(Vector3.Up) && !breakup.Particles[2].Visible,
            "Progressive breakup releases the corresponding sampled surface point at its authored time");
        breakup.Sample(.3, double.PositiveInfinity, 1, Vector3.Zero, Vector3.Up);
        Check(!breakup.Particles[1].Visible, "Rewinding a progressive breakup restores unreleased fragments");
        using var clip = new ActorClip();
        Check(TimelineEditorOperations.NativeParticlePlayback(clip), "Ordinary 1x clips retain native playback");
        clip.playback_speed = -1;
        Check(!TimelineEditorOperations.NativeParticlePlayback(clip), "Reverse playback is timeline-sampled");
        clip.playback_speed = .5;
        Check(!TimelineEditorOperations.NativeParticlePlayback(clip), "Retimed playback is timeline-sampled");
        clip.playback_speed = 1; clip.source_offset = 2;
        Check(!TimelineEditorOperations.NativeParticlePlayback(clip), "Offset playback is timeline-sampled");
    }

    private void VerifyLinkedSurface()
    {
        var source = new ActorRuntime { active = true, Position = new Vector3(3, 2, 1) };
        using var pbrPixels = Image.CreateFromData(1, 1, false, Image.Format.Rgba8, new byte[] { 128, 192, 255, 255 });
        var pbrMap = ImageTexture.CreateFromImage(pbrPixels);
        var material = new StandardMaterial3D
        {
            AlbedoColor = Colors.Coral, Roughness = .4f, RoughnessTexture = pbrMap,
            Metallic = .6f, MetallicTexture = pbrMap, NormalEnabled = true, NormalTexture = pbrMap,
            EmissionEnabled = true, EmissionTexture = pbrMap,
            Emission = Colors.Blue, EmissionEnergyMultiplier = 1.7f
        };
        material.Set("ao_enabled", true);
        material.Set("ao_texture", pbrMap);
        var mesh = new MeshInstance3D { Mesh = new BoxMesh { Size = Vector3.One * 2 }, MaterialOverride = material };
        AddChild(source);
        source.AddChild(mesh);
        var linked = new ParticleLinkedSurface();
        var sample = linked.Read(source, false, 29, 16, 1, false, 0, 0);
        Check(sample != null && sample.Points.Length == 16 && sample.Fractions.All(f => f >= 0 && f <= 1) &&
            Math.Abs(sample.Low + 1) < .001f && Math.Abs(sample.High - 1) < .001f,
            "Linked actor emission samples actual mesh faces and normalized dissolve thresholds");
        var visual = new ParticleDissolveVisual();
        if (sample != null)
        {
            visual.Apply(source, sample, .5f, .03f, Colors.Orange);
            Check(mesh.MaterialOverride is ShaderMaterial && material.AlbedoColor == Colors.Coral,
                "Dissolve applies a temporary per-instance material without altering the original");
            Check(mesh.MaterialOverride is ShaderMaterial pbr &&
                pbr.GetShaderParameter("roughness_map").AsGodotObject() == pbrMap &&
                pbr.GetShaderParameter("metallic_map").AsGodotObject() == pbrMap &&
                pbr.GetShaderParameter("normal_map").AsGodotObject() == pbrMap &&
                pbr.GetShaderParameter("ao_map").AsGodotObject() == pbrMap &&
                pbr.GetShaderParameter("emissive_map").AsGodotObject() == pbrMap &&
                Mathf.IsEqualApprox(pbr.GetShaderParameter("emission_energy").AsSingle(), 1.7f),
                "Dissolve retains common PBR texture maps and material strength");
            visual.Apply(source, sample, 0, .03f, Colors.Orange);
            Check(mesh.MaterialOverride == material, "Rewinding the dissolve restores the original material");
        }
        var noisy = linked.Read(source, false, 29, 16, 1, false, 0, 0, mode: 1, noiseScale: 6);
        var replay = linked.Read(source, false, 29, 16, 1, false, 0, 0, mode: 1, noiseScale: 6);
        Check(sample != null && noisy != null && replay != null && noisy.Points.SequenceEqual(sample.Points) &&
            noisy.Fractions.SequenceEqual(replay.Fractions) && !noisy.Fractions.SequenceEqual(sample.Fractions),
            "Seeded spatial dissolve changes thresholds without moving mesh samples and replays deterministically");
        if (noisy != null)
        {
            visual.Apply(source, noisy, .5f, .03f, Colors.Orange);
            Check(mesh.MaterialOverride is ShaderMaterial noiseMaterial &&
                noiseMaterial.GetShaderParameter("dissolve_mode").AsInt32() == 1 &&
                noiseMaterial.GetShaderParameter("dissolve_seed").AsInt32() == 29,
                "Source shader uses the identical seeded noise pattern settings as particle births");
        }
        using var maskImage = Image.CreateFromData(2, 2, false, Image.Format.Rgba8,
            new byte[] { 0,0,0,255, 255,0,0,255, 64,0,0,255, 128,0,0,255 });
        var maskField = ParticleDissolveField.FromImage(3, 0, 8, .5f, true, false, maskImage, 1, false);
        Check(maskField.MaskTexture != null &&
            Mathf.IsEqualApprox(maskField.Threshold(new Vector3(.25f,.25f,0), Vector3.Up, 0, 1, Vector3.Zero, Vector3.One), 0) &&
            Mathf.IsEqualApprox(maskField.Threshold(new Vector3(.75f,.25f,0), Vector3.Up, 0, 1, Vector3.Zero, Vector3.One), 1) &&
            Mathf.IsEqualApprox(maskField.Threshold(new Vector3(.25f,.75f,0), Vector3.Up, 0, 1, Vector3.Zero, Vector3.One), 64f/255),
            "Image mask uses the same quantized source-local sample grid for births and shader texture");
        visual.Restore();
        if (sample != null)
        {
            const string authoredCode = "shader_type spatial; render_mode unshaded; uniform vec4 ink : source_color = vec4(1.0); uniform float gain = 1.0; float adjusted_gain(float v){ if (v<0.0) return 0.0; return v; } void vertex(){ if (gain<0.0) { VERTEX.x+=1.0; } } void fragment(){ ALBEDO=ink.rgb*adjusted_gain(gain); }";
            var authoredShader = new Shader { Code = authoredCode };
            var authoredMaterial = new ShaderMaterial { Shader = authoredShader, RenderPriority = 3 };
            authoredMaterial.SetShaderParameter("ink", Colors.Green);
            authoredMaterial.SetShaderParameter("gain", .75f);
            mesh.MaterialOverride = authoredMaterial;
            visual.Apply(source, sample, .4f, .03f, Colors.Orange);
            var wrapped = mesh.MaterialOverride as ShaderMaterial;
            string prefix = ParticleDissolveCustomShader.Prefix;
            Check(wrapped != null && wrapped != authoredMaterial && wrapped.Shader != authoredShader &&
                authoredShader.Code == authoredCode && wrapped.GetShaderParameter("ink").AsColor() == Colors.Green &&
                Mathf.IsEqualApprox(wrapped.GetShaderParameter("gain").AsSingle(), .75f) &&
                Mathf.IsEqualApprox(wrapped.GetShaderParameter(prefix + "progress").AsSingle(), .4f) && wrapped.RenderPriority == 3,
                "Custom spatial dissolve preserves authored shader, uniform values and draw priority");
            authoredMaterial.SetShaderParameter("gain", .25f);
            visual.Apply(source, sample, .6f, .03f, Colors.Orange);
            Check(mesh.MaterialOverride == wrapped && wrapped != null &&
                Mathf.IsEqualApprox(wrapped.GetShaderParameter("gain").AsSingle(), .25f),
                "Custom dissolve updates animated source uniforms without recompiling its wrapper");
            visual.Restore();
            Check(mesh.MaterialOverride == authoredMaterial && authoredShader.Code == authoredCode,
                "Restoring a custom dissolve returns the unmodified source shader material");
        }
        linked.Clear(); source.QueueFree();

        // Real indexed triangle with a relative morph target and a skin.
        var rig = new Skeleton3D { Name = "VfxSkin" };
        AddChild(rig);
        rig.AddBone("root");
        rig.SetBoneRest(0, Transform3D.Identity);
        rig.SetBonePosePosition(0, Vector3.Up * 2);
        using var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right, Vector3.Up };
        arrays[(int)Mesh.ArrayType.Bones] = new int[12];
        arrays[(int)Mesh.ArrayType.Weights] = new[] { 1f,0,0,0, 1f,0,0,0, 1f,0,0,0 };
        arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2 };
        using var target = new Godot.Collections.Array(); target.Resize((int)Mesh.ArrayType.Max);
        target[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Right, Vector3.Right, Vector3.Right };
        var shapeMesh = new ArrayMesh { BlendShapeMode = (Mesh.BlendShapeMode)1 };
        shapeMesh.AddBlendShape("morph");
        shapeMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
            new Godot.Collections.Array<Godot.Collections.Array> { target });
        var skin = new Skin();
        skin.AddBind(0, Transform3D.Identity);
        var posed = new MeshInstance3D { Mesh = shapeMesh, Skin = skin, Skeleton = new NodePath("..") };
        rig.AddChild(posed);
        posed.SetBlendShapeValue(0, .5f);
        var posedFaces = ParticleLinkedSurface.Faces(posed);
        Check(posedFaces.Length == 3 && posedFaces[0].IsEqualApprox(new Vector3(.5f, 2, 0)) &&
            posedFaces[1].IsEqualApprox(new Vector3(1.5f, 2, 0)),
            "Linked mesh emission combines relative blend shapes with the evaluated skeleton pose");
        posed.SetBlendShapeValue(0, 0);
        var restFaces = ParticleLinkedSurface.Faces(posed);
        Check(restFaces.Length == 3 && restFaces[0].IsEqualApprox(Vector3.Up * 2),
            "Rewinding a blend shape retains the skin pose and restores unmorphed positions");
        rig.QueueFree();
    }

    private async Task VerifySpriteBake()
    {
        var options = new ParticleSpriteBakeJob.Options(.1, .5, 10, 64, .7f, KiwiSpriteSheet.Playback.Once);
        Check(ParticleSpriteBakeJob.Validate(options).Length == 0 &&
            ParticleSpriteBakeJob.Validate(options with { To = 60 }).Length > 0 &&
            ParticleSpriteBakeJob.Validate(options with { To = 4.9, Rate = 24, Size = 512 }).Length > 0,
            "Sprite baking validates time and atlas memory before allocating");
        var custom = options with { Center = new Vector3(4, 2, 6), CameraAngles = new Vector2(90, 0), Pivot = new Vector2(.25f, .75f) };
        Vector3 direction = (ParticleSpriteBakeJob.CameraPosition(custom) - custom.Center!.Value).Normalized();
        Check(direction.IsEqualApprox(Vector3.Right) &&
            ParticleSpriteBakeJob.CanvasOrigin(custom, new Vector2(64, 64)).IsEqualApprox(new Vector2(29.2f, 30.6f)),
            "Orthographic capture angles and canvas framing use the same explicit capture center");
        Check(ParticleSpriteBakeJob.Validate(custom with { CameraAngles = new Vector2(0, 90) }).Length > 0 &&
            ParticleSpriteBakeJob.Validate(custom with { Pivot = new Vector2(float.NaN, .5f) }).Length > 0,
            "Invalid camera elevation and pivot are rejected before allocation");
        var rectangular = options with { Height = 96, Columns = 3, Padding = 3, ColumnMajor = true, Supersampling = 2 };
        Check(ParticleSpriteBakeJob.Validate(rectangular).Length == 0 &&
            ParticleSpriteBakeJob.Grid(rectangular) == new Vector2I(3, 2) &&
            ParticleSpriteBakeJob.Validate(rectangular with { Columns = 5 }).Length > 0 &&
            ParticleSpriteBakeJob.Validate(rectangular with { Supersampling = 3 }).Length > 0,
            "Rectangular sprite atlas controls validate before any render allocation");
        var perspective = custom with { PerspectiveFov = 50, CameraDistance = 12 };
        Check(ParticleSpriteBakeJob.Validate(perspective).Length == 0 &&
            Math.Abs((ParticleSpriteBakeJob.CameraPosition(perspective) - perspective.Center!.Value).Length() - 12) < .0001 &&
            ParticleSpriteBakeJob.Validate(perspective with { PerspectiveFov = 180 }).Length > 0,
            "Perspective framing validates field of view and explicit camera distance");
        using var edge = Image.CreateFromData(2, 2, false, Image.Format.Rgba8,
            new byte[] { 255,0,0,128, 0,0,0,0, 0,0,0,0, 0,0,0,0 });
        using var downsample = ParticleSpriteBakeJob.Resample(edge, 2, false);
        using var premultiplied = Image.CreateFromData(1, 1, false, Image.Format.Rgba8, new byte[] { 128,0,0,128 });
        using var straight = ParticleSpriteBakeJob.Resample(premultiplied, 1, true);
        Check(downsample.GetData().SequenceEqual(new byte[] { 255,0,0,32 }) &&
            straight.GetData().SequenceEqual(new byte[] { 255,0,0,128 }),
            "Alpha-aware supersampling preserves edge color and optional unpremultiplication");
        using var hdrInput = Image.CreateEmpty(2, 2, false, Image.Format.Rgbah);
        hdrInput.SetPixel(0, 0, new Color(4, .5f, .25f, .5f));
        hdrInput.SetPixel(1, 0, new Color(100, 100, 100, 0));
        using var hdrFiltered = ParticleSpriteBakeJob.ResampleHdr(hdrInput, 2, false);
        var hdrPixel = hdrFiltered.GetPixel(0, 0);
        using var hdrPremul = Image.CreateEmpty(1, 1, false, Image.Format.Rgbaf);
        hdrPremul.SetPixel(0, 0, new Color(2, .25f, .125f, .5f));
        using var hdrStraight = ParticleSpriteBakeJob.ResampleHdr(hdrPremul, 1, true);
        Check(hdrFiltered.GetFormat() == Image.Format.Rgbaf && Math.Abs(hdrPixel.R-4)<.001 &&
            Math.Abs(hdrPixel.A-.125)<.001 && Math.Abs(hdrStraight.GetPixel(0,0).R-4)<.001,
            "Float/half HDR filtering retains radiance above one and ignores fully transparent texels");
        string hdrFixture = "user://vfx_hdr_filter_" + Guid.NewGuid().ToString("N") + ".exr";
        try
        {
            Check(hdrFiltered.SaveExr(hdrFixture) == Error.Ok, "HDR filter result saves as EXR");
            using var reopenedHdr = Image.LoadFromFile(hdrFixture);
            var savedPixel = reopenedHdr.GetPixel(0, 0);
            Check(ParticleSpriteBakeJob.FloatingRgba(reopenedHdr) && Math.Abs(savedPixel.R-4)<.01 &&
                Math.Abs(savedPixel.A-.125)<.001, "EXR roundtrip retains HDR radiance and alpha");
        }
        finally { DirAccess.RemoveAbsolute(hdrFixture); }
        options = rectangular with { Center = new Vector3(2, 0, 0), Pivot = new Vector2(.25f, .75f) };
        if (DisplayServer.GetName() == "headless") return;
        using var data = new ActorData { id = "sprite_bake_test", type_id = "particles_2d" };
        using var row = ParticleEmitterStack.NewEmitter(true, "Moving sprite");
        row["amount"] = 1; row["burst"] = true; row["lifetime"] = 2.0; row["velocity"] = 50.0;
        row["speed_randomness"] = 0.0; row["spread"] = 0.0; row["direction"] = Vector3.Right;
        row["gravity"] = Vector3.Zero; row["size"] = 8.0; row["fade"] = false;
        using var rows = new Settings { ["sprite"] = row };
        using var stack = new Settings { ["order"] = new[] { "sprite" }, ["rows"] = rows, ["base_enabled"] = false };
        data.set_value(ParticleEmitterStack.Property, stack);
        string path = "user://vfx_sprite_bake_regression.res";
        string error = await ParticleSpriteBakeJob.Run(this, data, options, path, () => true, _ => { });
        Check(error.Length == 0, $"Particle sprite sheet bake saves without exporting the application ({error})");
        using var sheet = ResourceLoader.Load<KiwiSpriteSheet>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
        bool valid = sheet != null && sheet.IsUsable && sheet.FrameCount == 4 && sheet.FrameSize == new Vector2I(64, 96) &&
            sheet.Grid == new Vector2I(3,2) && sheet.Padding == 3 && sheet.ColumnMajor &&
            sheet.Region(1).Position == new Vector2I(3,102) && sheet.Region(2).Position == new Vector2I(70,3);
        Check(valid, "Baked GPU sprites reload as a reusable native sprite-sheet resource");
        Check(valid && sheet!.Pivot.IsEqualApprox(options.Pivot!.Value) && Math.Abs(sheet.SourceStart - options.From) < 1e-9,
            "Sprite bake preserves the authored pivot and nonzero source start");
        if (valid)
        {
            using var image = sheet!.Atlas!.GetImage();
            using var first = image.GetRegion(sheet.Region(0));
            using var last = image.GetRegion(sheet.Region(3));
            byte[] pixels = first.GetData();
            bool alpha = Enumerable.Range(0, pixels.Length / 4).Any(i => pixels[i * 4 + 3] > 0);
            Check(alpha && !pixels.SequenceEqual(last.GetData()),
                "Particle sprite bake captures transparent, changing rendered frames");
        }
        DirAccess.RemoveAbsolute(path);

        // Use a dedicated temporary output folder; the second attempt must
        // refuse to replace an existing valid sequence.
        var sequence = options with { To = .3, Output = ParticleSpriteBakeJob.OutputMode.PngSequence, Supersampling = 1 };
        string png = "user://vfx_sequence_" + Guid.NewGuid().ToString("N") + ".png";
        string folder = ParticleSpriteBakeJob.SequenceDirectory(png);
        try
        {
            string result = await ParticleSpriteBakeJob.Run(this, data, sequence, png, () => true, _ => { });
            string manifestPath = System.IO.Path.Combine(folder, "manifest.json");
            string firstPath = System.IO.Path.Combine(folder, "frame_0000.png");
            bool saved = result.Length == 0 && System.IO.File.Exists(manifestPath) && System.IO.File.Exists(firstPath) &&
                System.IO.Directory.GetFiles(folder, "*.png").Length == 2;
            Check(saved, $"Transparent PNG sequence publishes all frames and its manifest ({result})");
            if (saved)
            {
                using var pngFrame = Image.LoadFromFile(firstPath);
                using var manifest = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(manifestPath));
                var bytes = pngFrame.GetData();
                Check(pngFrame.GetSize() == new Vector2I(64,96) && pngFrame.GetFormat() == Image.Format.Rgba8 &&
                    Enumerable.Range(0,bytes.Length/4).Any(i=>bytes[i*4+3]>0) &&
                    Enumerable.Range(0,bytes.Length/4).Any(i=>bytes[i*4+3]==0) &&
                    manifest.RootElement.GetProperty("frame_count").GetInt32()==2,
                    "Saved sequence preserves rectangular alpha frames and timing metadata");
                string existing = await ParticleSpriteBakeJob.Run(this, data, sequence, png, () => true, _ => { });
                Check(existing.Length > 0 && System.IO.File.Exists(firstPath), "Existing PNG sequences cannot be overwritten");
            }
            bool cancelled = false;
            string cancelPath = png.Replace(".png", "_cancel.png");
            string cancelFolder = ParticleSpriteBakeJob.SequenceDirectory(cancelPath);
            string cancel = await ParticleSpriteBakeJob.Run(this, data, sequence, cancelPath, () => !cancelled, _ => cancelled = true);
            Check(cancelled && cancel.Length > 0 && !System.IO.Directory.Exists(cancelFolder),
                "Cancelled sequence never publishes incomplete output");
        }
        finally { if (System.IO.Directory.Exists(folder)) System.IO.Directory.Delete(folder, true); }

        // Real floating-point readback on the supported renderer. Verify that
        // an unsupported backend refuses to publish rather than writing LDR.
        var exr = options with { To = .2, Output = ParticleSpriteBakeJob.OutputMode.ExrSequence, Supersampling = 1 };
        string exrPath = "user://vfx_capture_" + Guid.NewGuid().ToString("N") + ".exr";
        string exrFolder = ParticleSpriteBakeJob.SequenceDirectory(exrPath);
        try
        {
            string result = await ParticleSpriteBakeJob.Run(this, data, exr, exrPath, () => true, _ => { });
            if (!ParticleSpriteBakeJob.SupportsHdrCapture)
                Check(result.Length > 0 && !System.IO.Directory.Exists(exrFolder), "Compatibility refuses unsupported HDR capture");
            else
            {
                string framePath = System.IO.Path.Combine(exrFolder, "frame_0000.exr");
                bool written = result.Length == 0 && System.IO.File.Exists(framePath);
                Check(written, $"Forward+ produces a true floating-point EXR particle frame ({result})");
                if (written)
                {
                    using var frame = Image.LoadFromFile(framePath);
                    bool visible = false, transparent = false;
                    for (int y=0;y<frame.GetHeight();y++)
                    for (int x=0;x<frame.GetWidth();x++)
                    {
                        float alpha = frame.GetPixel(x,y).A;
                        visible |= alpha>.01f;
                        transparent |= alpha<.001f;
                    }
                    Check(ParticleSpriteBakeJob.FloatingRgba(frame) && frame.GetSize()==new Vector2I(64,96) &&
                        visible && transparent, "HDR capture preserves rendered particles and transparent background");
                    using var info = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(
                        System.IO.Path.Combine(exrFolder,"manifest.json")));
                    Check(info.RootElement.GetProperty("encoding").GetString()=="linear_hdr_viewport",
                        "EXR manifest identifies linear HDR viewport encoding");
                }
            }
        }
        finally { if (System.IO.Directory.Exists(exrFolder)) System.IO.Directory.Delete(exrFolder,true); }
    }

    private void VerifyStackBakeManifest()
    {
        const double end = 1.0 / ParticleCpuBake.SampleRate;
        ParticleCpuBake Capture(float speed, out Vector3 last)
        {
            var motion = new ParticleCpuMotion(new ParticleCpuMotion.Options
            { Capacity = 1, Burst = true, Lifetime = 2, Direction = Vector3.Right, Speed = speed, Spread = 0, SpeedVariation = 0 });
            using var stream = new System.IO.MemoryStream();
            using var writer = new System.IO.BinaryWriter(stream);
            motion.Sample(0, double.PositiveInfinity, 1, Vector3.Zero, Vector3.Right);
            motion.WriteFrame(writer);
            int middle = (int)stream.Position;
            motion.Sample(end, double.PositiveInfinity, 1, Vector3.Zero, Vector3.Right);
            motion.WriteFrame(writer);
            last = motion.Particles[0].Position;
            return new ParticleCpuBake { dependency = "fixture", from = 0, to = end,
                payload = stream.ToArray(), offsets = new[] { 0, middle, (int)stream.Position } };
        }
        using var a = Capture(1, out var expectedA);
        using var b = Capture(3, out var expectedB);
        using var first = new Settings { ["title"] = "A", ["backend"] = 1 };
        using var second = new Settings { ["title"] = "B", ["backend"] = 1 };
        using var gpu = new Settings { ["title"] = "GPU", ["backend"] = 0 };
        using var historical = new Settings { ["title"] = "Physics", ["backend"] = 2 };
        using var wave = new Settings { ["title"] = "Ring", ["render_mode"] = 1 };
        using var rows = new Settings { ["a"] = first, ["b"] = second, ["gpu"] = gpu, ["physics"] = historical, ["wave"] = wave };
        using var stack = new Settings { ["order"] = new[] { "a", "b", "gpu", "physics", "wave" }, ["rows"] = rows };
        using var manifest = ParticleStackBakeManifest.Create("actor", stack, false, "fixture", 0, end,
            new Dictionary<string, ParticleCpuBake> { ["a"] = a, ["b"] = b });
        Check(manifest.layers.Count == 5 && manifest.bakes.Count == 2 &&
            ParticleStackBakeManifest.Mode(gpu, false).Contains("replay") &&
            ParticleStackBakeManifest.Mode(historical, false).Contains("physics") &&
            ParticleStackBakeManifest.Mode(wave, false).Contains("Procedural"),
            "Stack manifest distinguishes actual CPU caches from native, historical and procedural modes");
        Check(!manifest.TryAttach(stack, "actor", "stale") && !first.ContainsKey(ParticleCpuBake.Field) &&
            !manifest.TryAttach(stack, "other", "fixture"), "Stale and different-actor manifests cannot partially attach");
        string path = "user://particle_stack_bake_" + Guid.NewGuid().ToString("N") + ".res";
        try
        {
            Check(ResourceSaver.Save(manifest, path, ResourceSaver.SaverFlags.Compress) == Error.Ok, "CPU stack manifest saves as a native resource");
            using var loaded = ResourceLoader.Load<ParticleStackBakeManifest>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            bool attached = loaded != null && loaded.TryAttach(stack, "actor", "fixture");
            Check(attached && !gpu.ContainsKey(ParticleCpuBake.Field) && !historical.ContainsKey(ParticleCpuBake.Field) &&
                !wave.ContainsKey(ParticleCpuBake.Field), "Reloaded stack manifest attaches only fixed-step CPU caches");
            if (attached)
            {
                var motion = new ParticleCpuMotion(new ParticleCpuMotion.Options { Capacity = 1 });
                var ba = first[ParticleCpuBake.Field].AsGodotObject() as ParticleCpuBake;
                var bb = second[ParticleCpuBake.Field].AsGodotObject() as ParticleCpuBake;
                bool valid = ba != null && bb != null && ba.TryApply(motion, end) &&
                    motion.Particles[0].Position.IsEqualApprox(expectedA) && bb.TryApply(motion, end) &&
                    motion.Particles[0].Position.IsEqualApprox(expectedB) &&
                    ba.TryApply(motion, 0) && motion.Particles[0].Position.IsZeroApprox();
                Check(valid, "Independent CPU layers restore matching poses and rewind from a shared manifest");
            }
            b.offsets = new[] { 0, int.MaxValue, b.payload.Length };
            Check(!b.ValidLayout() && !manifest.TryAttach(stack, "actor", "fixture"), "A malformed layer rejects the complete stack manifest");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private async Task VerifyGpuReplayBudget()
    {
        var preview=ParticleTimelineReplay.Schedule(24,true,30,0,60,4);
        var capture=ParticleTimelineReplay.Schedule(24,true,30,0,60,4,true);
        Check(preview.Limited&&preview.Processed==15&&!capture.Limited&&capture.Processed==24,
            "Offline GPU capture supports long low-capacity effects beyond the interactive time budget");
        var chain=ParticleTimelineReplay.Schedule(12,true,30,0,60,4096,true);
        Check(chain.Limited&&chain.Budget*60*4096<=1000000.00001,
            "GPU replay accounts for complete chain capacity under the fixed work budget");
        var loop=ParticleTimelineReplay.Schedule(100,false,3,1,60,8);
        Check(loop.Limited&&loop.Processed<=loop.Budget&&Math.Abs(loop.Processed%3-100%3)<.00001,
            "Interactive long-loop fallback preserves emission phase and reports truncation");
        if(DisplayServer.GetName()=="headless") return;
        const string path="user://kiwi_replay_budget_fixture.res";
        try
        {
            using var data=new ActorData { id="replay_budget",type_id="particles_2d" };
            using var row=ParticleEmitterStack.NewEmitter(true,"High capacity");
            row["backend"]=0;row["burst"]=true;row["amount"]=4096;row["lifetime"]=30.0;
            using var rows=new Settings { ["root"]=row };
            using var stack=new Settings { ["rows"]=rows,["order"]=new[]{"root"},["base_enabled"]=false };
            data.set_value(ParticleEmitterStack.Property,stack);
            string destination=ProjectSettings.GlobalizePath(path);
            System.IO.File.WriteAllText(destination,"existing bake");
            var options=new ParticleSpriteBakeJob.Options(20,20.1,10,64,1,KiwiSpriteSheet.Playback.Once);
            string error=await ParticleSpriteBakeJob.Run(this,data,options,path,()=>true,_=>{});
            Check(error.Contains("GPU replay budget exceeded")&&System.IO.File.ReadAllText(destination)=="existing bake",
                "Over-budget native GPU sprite capture rejects stale frames and preserves existing output");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private void VerifySecondaryRouteRepair()
    {
        using var snapshot = ParticleEmitterStack.NewEmitter(false,"CPU parent"); snapshot["backend"]=1;
        using var random = ParticleEmitterStack.NewEmitter(false,"Random child"); random["burst"]=true;
        using var gpuA=ParticleEmitterStack.NewEmitter(false,"Healthy native parent");
        using var gpuB=ParticleEmitterStack.NewEmitter(false,"Healthy native child");
        using var unrelated=ParticleEmitterStack.NewEmitter(false,"Independent");
        using var rows=new Settings { ["cpu"]=snapshot, ["random"]=random, ["a"]=gpuA, ["b"]=gpuB, ["unrelated"]=unrelated };
        using var mixed=new Settings { ["kind"]=ParticleCueGraph.NativeSubEmitterKind, ["source_emitter"]="cpu",
            ["emitter"]="random", ["trigger"]=2, ["inherit_velocity"]=true };
        using var native=new Settings { ["kind"]=ParticleCueGraph.NativeSubEmitterKind, ["source_emitter"]="a", ["emitter"]="b", ["trigger"]=4 };
        using var nodes=new Settings { ["mixed"]=mixed, ["native"]=native };
        using var graph=new Settings { ["nodes"]=nodes };
        using var stack=new Settings { ["rows"]=rows, ["graph"]=graph, ["order"]=new[]{"cpu","random","a","b","unrelated"} };
        string signature=ParticleCueGraph.AuthoredSignature(graph);
        using var bake=ParticleCueGraph.Bake(graph); graph[ParticleCueGraph.BakeProperty]=bake;
        mixed["inherit_velocity"]=false;
        Check(ParticleCueGraph.AuthoredSignature(graph)!=signature&&!ParticleCueGraph.HasCurrentBake(graph),
            "Changing native-route velocity inheritance invalidates the shared event/motion signature");
        mixed["inherit_velocity"]=true; mixed["trigger"]=3;
        Check(ParticleCueGraph.AuthoredSignature(graph)!=signature,"Native-route trigger changes invalidate motion signatures");
        mixed["trigger"]=2; mixed["source_emitter"]="unrelated";
        Check(ParticleCueGraph.AuthoredSignature(graph)!=signature,"Native-route source edits invalidate motion signatures");
        mixed["source_emitter"]="cpu"; mixed["count"]=8;
        Check(ParticleCueGraph.AuthoredSignature(graph)!=signature,"Native-route default count cannot collide with eight explicit particles");
        mixed.Remove("count");
        Check(ParticleEmitterStack.ConvertGraphRoutesToCpu(stack,false,true,true)==1 && random["backend"].AsInt32()==1 &&
            gpuA["backend"].AsInt32()==0 && gpuB["backend"].AsInt32()==0 && unrelated["backend"].AsInt32()==0,
            "Targeted repair converts random inherited velocity to CPU but preserves unrelated supported native effects");
        Check(ParticleEmitterStack.ConvertGraphRoutesToCpu(stack,false,true,true)==0 &&
            ParticleEmitterStack.ConvertGraphRoutesToCpu(stack,false,true,false)==2 && unrelated["backend"].AsInt32()==0,
            "Route repair is idempotent and converts native-only chains when the renderer cannot execute them");
    }

    private void VerifyUnifiedEventStackBake()
    {
        using var nodes = new Settings { ["start"] = new Settings { ["kind"]=0 },
            ["emit"] = new Settings { ["kind"]=3, ["emitter"]="gpu", ["seconds"]=2.0 } };
        using var graph = new Settings { ["nodes"]=nodes };
        ParticleEventGraphAsset.WriteEdges(graph,new List<ParticleCueGraph.Edge> { new("start",0,"emit",0) });
        using var row = ParticleEmitterStack.NewEmitter(false,"GPU");
        using var rows = new Settings { ["gpu"]=row };
        using var stack = new Settings { ["rows"]=rows, ["order"]=new[]{"gpu"}, ["graph"]=graph };
        using var manifest=ParticleStackBakeManifest.Create("graph-only",stack,false,"fixture",0,1,
            new Dictionary<string,ParticleCpuBake>());
        Check(ParticleStackBakeManifest.CanCapture(stack) && manifest.version==2 && manifest.bakes.Count==0 &&
            manifest.graph_bake.Count>0 && manifest.graph_mode.Contains("Baked"),
            "Graph-only GPU stacks can save a real compiled event schedule without inventing GPU state");
        const string path="user://kiwi_unified_vfx_manifest.res";
        try
        {
            Check(ResourceSaver.Save(manifest,path,ResourceSaver.SaverFlags.Compress)==Error.Ok,"Unified event manifest saves");
            using var loaded=ResourceLoader.Load<ParticleStackBakeManifest>(path,cacheMode:ResourceLoader.CacheMode.Ignore);
            Check(loaded!=null&&loaded.TryAttach(stack,"graph-only","fixture")&&ParticleCueGraph.HasCurrentBake(graph)&&
                ParticleCueGraph.Compile(graph).TryWindow("gpu",.5,0,null,out var start,out _,out _,out var ratio)&&start==0&&ratio==1,
                "Reloaded graph-only stack attaches and evaluates the compiled schedule");
            graph.Remove(ParticleCueGraph.BakeProperty);
            using var emit=nodes["emit"].AsGodotDictionary();
            emit["seconds"]=3.0;
            Check(loaded!=null&&!loaded.TryAttach(stack,"graph-only","fixture")&&!graph.ContainsKey(ParticleCueGraph.BakeProperty),
                "A changed event graph rejects its saved schedule without modifying the authored graph");
            emit["seconds"]=2.0;
            manifest.graph_bake["version"]=-1;
            Check(!manifest.TryAttach(stack,"graph-only","fixture")&&!graph.ContainsKey(ParticleCueGraph.BakeProperty),
                "Malformed event schedules fail atomically");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private void VerifyPresetDependencies()
    {
        string source = "user://vfx_dependency_" + Guid.NewGuid().ToString("N") + ".res";
        string missing = "user://missing_vfx_" + Guid.NewGuid().ToString("N") + ".res";
        using var material = new StandardMaterial3D { AlbedoColor = Colors.Orange };
        Check(ResourceSaver.Save(material, source) == Error.Ok, "Dependency fixture saves a trail material");
        try
        {
            using var row = ParticleEmitterStack.NewEmitter(false, "Sparks");
            row["trail_material"] = missing;
            row["trail_texture"] = missing; // same path, different expected resource
            row["emission_actor"] = "missing-actor";
            row["emission_mesh"] = new BoxMesh();
            using var rows = new Settings { ["spark"] = row };
            using var stack = new Settings { ["rows"] = rows, ["order"] = new[] { "spark" } };
            using var key = new ActorKeyframe { time = 1, value = missing };
            using var track = new ActorAnimationTrack
            {
                path = new[] { ParticleEmitterStack.Property, "rows", "spark", "trail_material" },
                keys = new Godot.Collections.Array<ActorKeyframe> { key }
            };
            using var preset = new ParticleEmitterPreset { single_emitter = true, stack = stack,
                tracks = new Godot.Collections.Array<ActorAnimationTrack> { track } };
            var report = ParticlePresetDependencies.Audit(preset, _ => false);
            Check(!report.Truncated && report.References.Length == 5 && report.Warnings == 4 &&
                report.References.Any(item => item.Type == ParticlePresetDependencies.Kind.Mesh &&
                    item.Status == ParticlePresetDependencies.State.Embedded) &&
                report.References.Any(item => item.Status == ParticlePresetDependencies.State.SceneUnbound),
                "Preset audit lists authored and animated missing assets, embedded mesh and unbound actor");
            using var copy = preset.EditableCopy();
            var target = report.References.First(item => item.Type == ParticlePresetDependencies.Kind.TrailMaterial);
            Check(ParticlePresetDependencies.Relink(copy, target, missing) == 0 &&
                ParticlePresetDependencies.Relink(copy, target, source) == 2,
                "Preset relink validates replacement and updates matching keyframes");
            using var copyRows = copy.stack["rows"].AsGodotDictionary();
            using var changed = copyRows["spark"].AsGodotDictionary();
            Check(changed["trail_material"].AsString() != missing && changed["trail_texture"].AsString() == missing &&
                copy.tracks[0].keys[0].value.AsString() != missing && row["trail_material"].AsString() == missing &&
                key.value.AsString() == missing, "Dependency relink preserves source preset and unrelated reference types");
            var texture = report.References.First(item => item.Type == ParticlePresetDependencies.Kind.Texture);
            Check(ParticlePresetDependencies.Relink(copy, texture, source) == 0 && changed["trail_texture"].AsString() == missing,
                "Wrong-type replacement never destroys an authored reference");
        }
        finally { DirAccess.RemoveAbsolute(source); }
    }

    private void VerifyAppearanceLinks()
    {
        const string sourcePath = "user://kiwi_vfx_style_source.tres", variantPath = "user://kiwi_vfx_style_variant.tres";
        using var sourceStyle = new Settings { ["color"] = Colors.Red, ["trail_width"] = 2.0 };
        using var sourceRows = new Settings { ["style"] = sourceStyle };
        using var sourceStack = new Settings { ["rows"] = sourceRows, ["order"] = new[] { "style" } };
        using var source = new ParticleEmitterPreset { appearance_only = true, single_emitter = true, canvas_space = true, stack = sourceStack };
        using var variantStyle = new Settings { ["trail_width"] = 4.0 };
        using var variantRows = new Settings { ["style"] = variantStyle };
        using var variantStack = new Settings { ["rows"] = variantRows, ["order"] = new[] { "style" } };
        using var variant = new ParticleEmitterPreset { appearance_only = true, single_emitter = true, canvas_space = true,
            base_appearance_path = sourcePath, stack = variantStack };
        try
        {
            Check(ResourceSaver.Save(source, sourcePath) == Error.Ok && ResourceSaver.Save(variant, variantPath) == Error.Ok,
                "Shared appearance source and sparse variant save");
            using var actorA = ParticleEmitterStack.NewEmitter(true, "A");
            using var actorB = ParticleEmitterStack.NewEmitter(true, "B");
            actorA["backend"] = actorB["backend"] = 1;
            Check(ParticleAppearanceLinks.TryLink(actorA, variant, variantPath, true) &&
                ParticleAppearanceLinks.TryLink(actorB, variant, variantPath, true), "Two emitters link one inherited appearance");
            using var motionBefore = actorA.Duplicate();
            ParticleCpuBakeDependencies.RemoveAppearance(motionBefore);
            actorA["color"] = Colors.Green; ParticleAppearanceLinks.Override(actorA, "color");
            sourceStyle["color"] = Colors.Blue;
            Check(ResourceSaver.Save(source, sourcePath) == Error.Ok, "Shared appearance source updates");
            ParticleAppearanceLinks.Invalidate(sourcePath);
            using var a = ParticleAppearanceLinks.EffectiveRow(actorA, true);
            using var b = ParticleAppearanceLinks.EffectiveRow(actorB, true);
            using var motionAfter = a.Duplicate();
            ParticleCpuBakeDependencies.RemoveAppearance(motionAfter);
            Check(a["color"].AsColor() == Colors.Green && b["color"].AsColor() == Colors.Blue &&
                a["trail_width"].AsDouble() == 4 && b["trail_width"].AsDouble() == 4 &&
                GD.Hash(motionBefore) == GD.Hash(motionAfter), "Source update preserves sparse overrides and CPU simulation inputs");
            using var actor = new ActorData { id = "vfx_linked_appearance", type_id = "particles_2d" };
            using var rows = new Settings { ["A"] = actorA, ["B"] = actorB };
            using var stack = new Settings { ["rows"] = rows, ["order"] = new[] { "A", "B" } };
            actor.set_value(ParticleEmitterStack.Property, stack);
            using var sampled = ActorAnimation.sampled_values(actor, .5);
            using var sampledStack = sampled[ParticleEmitterStack.Property].AsGodotDictionary();
            using var sampledRows = sampledStack["rows"].AsGodotDictionary();
            using var sampledB = sampledRows["B"].AsGodotDictionary();
            Check(sampledB["color"].AsColor() == Colors.Blue && !ParticleAppearanceLinks.IsLinked(sampledB) &&
                ParticleAppearanceLinks.IsLinked(actorB), "Timeline samples linked style without modifying authored row");
            ParticleAppearanceLinks.MakeUnique(actorB, true);
            sourceStyle["color"] = Colors.Yellow;
            ResourceSaver.Save(source, sourcePath); ParticleAppearanceLinks.Invalidate(sourcePath);
            using var detached = ParticleAppearanceLinks.EffectiveRow(actorB, true);
            Check(detached["color"].AsColor() == Colors.Blue && !ParticleAppearanceLinks.IsLinked(actorB),
                "Make Unique freezes current appearance and detaches source");
            Check(ParticleAppearanceLinks.ResolveStyle(variant, true, true, sourcePath) == null,
                "Saving a variant over its own base would be rejected");
            DirAccess.RemoveAbsolute(sourcePath); ParticleAppearanceLinks.Invalidate(sourcePath);
            using var fallback = ParticleAppearanceLinks.EffectiveRow(actorA, true);
            Check(fallback["color"].AsColor() == Colors.Green && fallback["trail_width"].AsDouble() == 4,
                "Missing source uses authored fallback without damaging the link");
        }
        finally
        {
            ParticleAppearanceLinks.Invalidate(sourcePath); ParticleAppearanceLinks.Invalidate(variantPath);
            DirAccess.RemoveAbsolute(sourcePath); DirAccess.RemoveAbsolute(variantPath);
        }
    }

    private async Task VerifyCpuAppearance()
    {
        var retained = new PriorityQueue<ParticleCpuMotion.Spawn, (double Time, long Tie)>();
        for (int i = 0; i < ParticleCpuMotion.MaximumEventBirths + 30; i++)
            ParticleEmitterStack.RetainCpuBirth(retained, new ParticleCpuMotion.Spawn(i, i, Vector3.Zero, Vector3.Zero));
        ParticleEmitterStack.RetainCpuBirth(retained, new ParticleCpuMotion.Spawn(10000, 1, Vector3.Zero, Vector3.Zero));
        ParticleEmitterStack.RetainCpuBirth(retained, new ParticleCpuMotion.Spawn(double.NaN, 0, Vector3.Zero, Vector3.Zero));
        Check(retained.Count == ParticleCpuMotion.MaximumEventBirths &&
            retained.UnorderedItems.Any(x => x.Element.Time == 10000) &&
            retained.UnorderedItems.All(x => x.Element.Time >= 31),
            "Secondary-effect budget keeps newer births across routes and ignores invalid data");

        using var target = new Settings { ["velocity"] = 12.0, ["color"] = Colors.Red };
        using var style = new Settings { ["color"] = Colors.Blue, ["trail_width"] = 2.0 };
        Check(ParticleEmitterPreset.PatchAppearance(target, style) && target["color"].AsColor() == Colors.Blue &&
            target["velocity"].AsDouble() == 12, "Appearance presets preserve motion");
        using var invalid = new Settings { ["velocity"] = 99.0 };
        Check(!ParticleEmitterPreset.PatchAppearance(target, invalid) && target["velocity"].AsDouble() == 12,
            "Appearance preset rejects simulation fields without modifying target");

        Check(ParticleCpuLayer.CrossedRibbon().GetFaces().Length == 12 &&
            ParticleCpuLayer.CrossedRibbon().GetAabb().Size.IsEqualApprox(Vector3.One),
            "Crossed CPU ribbon shares one mesh containing two intersecting quads");
        const string materialPath = "user://vfx_cpu_trail_material.tres";
        using var mapImage = Image.CreateEmpty(2,2,false,Image.Format.Rgba8);
        mapImage.Fill(new Color(.3f,.5f,.8f,1));
        using var mapTexture = ImageTexture.CreateFromImage(mapImage);
        using (var authored = new StandardMaterial3D { AlbedoColor = Colors.Coral, Metallic = .4f,
            Roughness = .3f, EmissionEnabled = true, Emission = Colors.Blue, EmissionEnergyMultiplier = 2,
            RoughnessTexture = mapTexture, MetallicTexture = mapTexture, NormalEnabled = true, NormalTexture = mapTexture,
            NormalScale = .65f, EmissionTexture = mapTexture })
        {
            authored.Set("metallic_texture_channel",2);
            authored.Set("ao_enabled",true);
            authored.Set("ao_texture",mapTexture);
            authored.Set("ao_texture_channel",1);
            Check(ResourceSaver.Save(authored, materialPath) == Error.Ok, "Authored trail material saves");
            var styleAppearance = new ParticleCpuAppearance();
            styleAppearance.ConfigureTrail(1, false, false, true, .1f, "", 2, .1f, 1, Colors.White, Colors.Transparent, materialPath);
            var material = styleAppearance.TrailMaterial;
            Check(material != null && material.GetShaderParameter("material_tint").AsColor().IsEqualApprox(Colors.Coral) &&
                Math.Abs(material.GetShaderParameter("material_metallic").AsSingle() - .4f) < .0001f &&
                Math.Abs(material.GetShaderParameter("material_emission_energy").AsSingle() - 2f) < .0001f &&
                authored.AlbedoColor == Colors.Coral, "CPU trail material preserves compatible PBR and emission without modifying source");
            Check(material!=null&&material.GetShaderParameter("has_roughness_map").AsBool()&&
                material.GetShaderParameter("has_metallic_map").AsBool()&&material.GetShaderParameter("has_normal_map").AsBool()&&
                material.GetShaderParameter("has_ao_map").AsBool()&&material.GetShaderParameter("has_emissive_map").AsBool()&&
                material.GetShaderParameter("metallic_channel").AsInt32()==2&&material.GetShaderParameter("ao_channel").AsInt32()==1&&
                Math.Abs(material.GetShaderParameter("normal_strength").AsSingle()-.65f)<.0001f&&
                material.Shader!.Code.Contains("NORMAL_MAP = texture")&&material.Shader.Code.Contains("trail_channel(texture(metallic_map"),
                "Trail materials preserve packed PBR texture channels, normal strength, AO and emission maps");
            styleAppearance.ConfigureTrail(1,false,false,true,.1f,"",2,.1f,1,Colors.White,Colors.Transparent);
            Check(styleAppearance.TrailMaterial is { } reset&&!reset.GetShaderParameter("has_roughness_map").AsBool()&&
                !reset.GetShaderParameter("has_normal_map").AsBool()&&!reset.GetShaderParameter("has_emissive_map").AsBool(),
                "Removing a trail material clears its PBR texture bindings");
            DirAccess.RemoveAbsolute(materialPath);
        }

        if (DisplayServer.GetName() == "headless") return;
        const string sourcePath = "user://cpu_vfx_flipbook_source.res";
        const string outputPath = "user://cpu_vfx_flipbook_bake.res";
        using var atlas = Image.CreateEmpty(19, 27, false, Image.Format.Rgba8);
        atlas.Fill(Colors.Transparent);
        using var source = new KiwiSpriteSheet
        {
            FrameSize = new Vector2I(8, 12), Grid = new Vector2I(2, 2), Padding = 1,
            FrameCount = 3, FramesPerSecond = 10, ColumnMajor = true, PlaybackMode = KiwiSpriteSheet.Playback.PingPong
        };
        atlas.FillRect(source.Region(0), Colors.Red);
        atlas.FillRect(source.Region(1), Colors.Green);
        atlas.FillRect(source.Region(2), Colors.Blue);
        source.Atlas = ImageTexture.CreateFromImage(atlas);
        Check(source.IsUsable && ParticleCpuAppearance.TileData(source, .25).R > 0 &&
            ParticleCpuAppearance.TileData(source, .35).G > 0 &&
            ParticleCpuAppearance.TileData(source, .45).R == 0,
            "CPU flipbook selects column-major ping-pong tiles by reconstructed age");
        Check(ResourceSaver.Save(source, sourcePath) == Error.Ok, "CPU flipbook source saves");
        try
        {
            foreach (var (canvas, backend) in new[] { (true, 1), (false, 1), (false, 0) })
            {
                using var data = new ActorData { id = "cpu_appearance", type_id = canvas ? "particles_2d" : "particles_3d" };
                using var row = ParticleEmitterStack.NewEmitter(canvas, "Flipbook");
                row["backend"] = backend; row["amount"] = 1; row["burst"] = true; row["lifetime"] = 2.0;
                row["velocity"] = 0.0; row["speed_randomness"] = 0.0; row["gravity"] = Vector3.Zero;
                row["size"] = canvas ? 14.0 : .25; row["fade"] = false; row["sprite_sheet"] = sourcePath;
                using var rows = new Settings { ["sprite"] = row };
                using var stack = new Settings { ["order"] = new[] { "sprite" }, ["rows"] = rows, ["base_enabled"] = false };
                data.set_value(ParticleEmitterStack.Property, stack);
                var options = new ParticleSpriteBakeJob.Options(.05, .35, 10, 64, canvas ? .7f : 2f, KiwiSpriteSheet.Playback.Once);
                string error = await ParticleSpriteBakeJob.Run(this, data, options, outputPath, () => true, _ => { });
                Check(error.Length == 0, $"{(backend == 1 ? "CPU" : "GPU")} {(canvas ? "2D" : "3D")} flipbook renders into a sprite bake ({error})");
                if (error.Length != 0) continue;
                using var baked = ResourceLoader.Load<KiwiSpriteSheet>(outputPath, cacheMode: ResourceLoader.CacheMode.Ignore);
                if (baked?.Atlas == null) { Check(false, "CPU flipbook bake reloads"); continue; }
                using var image = baked.Atlas.GetImage();
                bool correct = baked.FrameCount >= 3;
                for (int frame = 0; correct && frame < 3; frame++)
                {
                    using var tile = image.GetRegion(baked.Region(frame));
                    bool visible = false;
                    for (int y = 0; y < tile.GetHeight() && !visible; y++)
                        for (int x = 0; x < tile.GetWidth() && !visible; x++)
                        {
                            Color c = tile.GetPixel(x, y);
                            visible = c.A > .2f && (frame == 0 ? c.R > c.G + .2f && c.R > c.B + .2f :
                                frame == 1 ? c.G > c.R + .2f && c.G > c.B + .2f : c.B > c.R + .2f && c.B > c.G + .2f);
                        }
                    correct &= visible;
                }
                Check(correct, $"{(backend == 1 ? "CPU" : "GPU")} flipbook sprite bake shows the three authored tile colors in order");
            }
        }
        finally { DirAccess.RemoveAbsolute(sourcePath); DirAccess.RemoveAbsolute(outputPath); }
    }

    private void VerifyParticleRenderOrder()
    {
        using var row = ParticleEmitterStack.NewEmitter(false, "Transparent sorting");
        using var before = row.Duplicate();
        ParticleCpuBakeDependencies.RemoveAppearance(before);
        row[ParticleRenderOrder.SortField] = ParticleRenderOrder.ViewDepth;
        row[ParticleRenderOrder.PriorityField] = 8;
        row[ParticleRenderOrder.PrepassField] = true;
        using var after = row.Duplicate();
        ParticleCpuBakeDependencies.RemoveAppearance(after);
        Check(GD.Hash(before)==GD.Hash(after) && ParticleEmitterPreset.IsStyleField(ParticleRenderOrder.SortField),
            "Transparent draw controls are appearance-only and preserve CPU cache dependencies");
        var axis = ParticleRenderOrder.DepthAxis(new Transform3D(Basis.Identity.Scaled(new Vector3(2,1,-3)), Vector3.One), Vector3.Forward);
        Check(axis.IsEqualApprox(new Vector3(0,0,3)) &&
            ParticleRenderOrder.SortKey(ParticleRenderOrder.ViewDepth,Vector3.Forward,Vector3.Forward,0,1)
                .CompareTo(ParticleRenderOrder.SortKey(ParticleRenderOrder.ViewDepth,Vector3.Zero,Vector3.Forward,0,0))<0,
            "Depth sorting handles mirrored transforms and orders the farthest particle first");
        // Nodes are not reference-counted resources. Disposing their managed
        // wrappers does not free detached render-server objects.
        var native = new GpuParticles3D();
        try
        {
            ParticleRenderOrder.ApplyNative(native,row);
            Check(native.Get("draw_order").AsInt32()==3, "Native GPU 3D exposes view-depth sorting");
        }
        finally { native.Free(); }
        var canvas = new GpuParticles2D();
        try
        {
            row[ParticleRenderOrder.SortField] = ParticleRenderOrder.ReverseLifetime;
            ParticleRenderOrder.ApplyNative(canvas,row);
            Check(canvas.Get("draw_order").AsInt32()==2 && canvas.ZIndex==8,
                "Native canvas particles expose lifetime ordering and canvas layer offset");
        }
        finally { canvas.Free(); }
        row[ParticleRenderOrder.SortField] = ParticleRenderOrder.ViewDepth;
        row["appearance_style"] = 1;
        using var style = ParticleRenderStyle.Configure(row,false,false,null);
        Check(style != null && style.RenderPriority==8 && style.Shader!.Code.Contains("depth_prepass_alpha"),
            "Stylized spatial shaders use the explicit priority and alpha-prepass variant");
        row["depth_fade"] = .2;
        using var soft = ParticleRenderStyle.Configure(row,false,false,null);
        Check(soft != null && !soft.Shader!.Code.Contains("depth_prepass_alpha"), "Soft depth fade does not sample a self-occluding prepass");
        row["depth_fade"] = 0.0; row["additive"] = true;
        Check(!ParticleRenderOrder.Prepass(row,false), "Additive effects never enable the alpha prepass");

        var view = new SubViewport { Size = new Vector2I(64,64), OwnWorld3D = true };
        AddChild(view);
        using var actor = new ActorData { id = "sort_fixture", type_id = "particles_3d" };
        var runtime = new ActorRuntime { actor = actor };
        view.AddChild(runtime);
        var camera = new Camera3D { Current = true };
        view.AddChild(camera);
        camera.LookAtFromPosition(new Vector3(0,0,5),Vector3.Zero);
        var layer = new ParticleCpuLayer(runtime,"sorted");
        try
        {
            row["backend"] = 2; row["amount"] = 2; row["trail"] = 1; row["trail_sections"] = 2;
            row["trail_time"] = 1.0; row["appearance_style"] = 0; row["additive"] = false;
            layer.Configure(row,true,2);
            var motion = new ParticleCpuMotion(new ParticleCpuMotion.Options { Capacity = 2, TrailSections = 2, TrailDuration = 1 });
            for (int i=0;i<2;i++)
            {
                var p=motion.Particles[i];
                p.Generation=0; p.Visible=true; p.Life=p.Death=2; p.Age=.5f; p.Size=.3f;
                p.Position=new Vector3(0,0,i==0?1:-1);
                p.Trail[0]=new ParticleCpuMotion.TrailPoint(p.Position+Vector3.Left,.1f);
                p.Trail[1]=new ParticleCpuMotion.TrailPoint(p.Position,.5f);
                p.TrailCount=p.TrailHead=2;
            }
            using var stream=new System.IO.MemoryStream();
            using var writer=new System.IO.BinaryWriter(stream);
            motion.WriteFrame(writer);
            byte[] frame=stream.ToArray();
            layer.RenderHistorical(frame);
            var instance=runtime.FindChildren("*","MultiMeshInstance3D",true,false).OfType<MultiMeshInstance3D>()
                .Single(n=>n.GetMeta("kiwi_particle_emitter_id","").AsString()=="sorted");
            var heads=instance.Multimesh!;
            var trails=instance.GetChildren().OfType<MultiMeshInstance3D>().Single().Multimesh!;
            Check(heads.VisibleInstanceCount==2 && trails.VisibleInstanceCount==2 &&
                heads.GetInstanceTransform(0).Origin.Z<-.9f && trails.GetInstanceTransform(0).Origin.Z<-.9f &&
                instance.MaterialOverride is StandardMaterial3D { RenderPriority:8, Transparency:BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass },
                "CPU particle and trail batches sort back-to-front and apply spatial depth controls");
            camera.LookAtFromPosition(new Vector3(0,0,-5),Vector3.Zero);
            layer.RenderHistorical(frame);
            Check(heads.GetInstanceTransform(0).Origin.Z>.9f && trails.GetInstanceTransform(0).Origin.Z>.9f,
                "Rotating the camera reverses CPU particle and independent trail depth order");
            stream.SetLength(0); stream.Position=0; layer.Capture(writer);
            Check(stream.ToArray().SequenceEqual(frame),"Camera ordering never mutates baked simulation state");
        }
        finally { layer.Remove(); view.QueueFree(); }
    }

    private async Task VerifyParticleBlending()
    {
        using var row = ParticleEmitterStack.NewEmitter(true, "Blend fixture");
        using var before = row.Duplicate();
        ParticleCpuBakeDependencies.RemoveAppearance(before);
        row["additive"] = true;
        Check(ParticleBlend.Resolve(row) == ParticleBlend.Mode.Add, "Legacy additive effects keep their authored appearance");
        row[ParticleBlend.BlendField] = (int)ParticleBlend.Mode.Alpha;
        row[ParticleBlend.CoverageField] = 1;
        row[ParticleBlend.CutoffField] = .4;
        using var after = row.Duplicate();
        ParticleCpuBakeDependencies.RemoveAppearance(after);
        Check(GD.Hash(before) == GD.Hash(after) && ParticleEmitterPreset.IsStyleField(ParticleBlend.BlendField),
            "Blend and alpha coverage are appearance-only preset fields");
        using var standard = new StandardMaterial3D();
        ParticleBlend.ApplyStandard(standard, row, false);
        Check(standard.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor && Math.Abs(standard.Get("alpha_scissor_threshold").AsSingle() - .4f) < .001f,
            "Standard spatial particles expose alpha clip threshold");
        row[ParticleBlend.CoverageField] = 2;
        ParticleBlend.ApplyStandard(standard, row, false);
        Check(standard.Transparency == BaseMaterial3D.TransparencyEnum.AlphaHash, "Standard spatial particles expose alpha hash dithering");
        row[ParticleBlend.CoverageField] = 0;
        row[ParticleBlend.BlendField] = (int)ParticleBlend.Mode.Premultiplied;
        using var spatial = ParticleBlend.SpatialHead(row, true, null, null);
        Check(spatial.Shader!.Code.Contains("PREMUL_ALPHA_FACTOR = ALPHA") && spatial.Shader.Code.Contains("blend_premul_alpha"),
            "Spatial particle shader premultiplies the final shaded color after depth fade");
        if (DisplayServer.GetName() == "headless") return;
        var view = new SubViewport { Size = new Vector2I(32,32), World2D = new World2D(), TransparentBg = false,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(view);
        var background = new ColorRect { Size = new Vector2(32,32), Color = new Color(.5f,.5f,.5f,1) };
        var foreground = new ColorRect { Size = new Vector2(32,32), Color = new Color(.2f,.8f,.4f,.5f) };
        view.AddChild(background); view.AddChild(foreground);
        try
        {
            async Task<Image> Render(ParticleBlend.Mode mode, int coverage)
            {
                row[ParticleBlend.BlendField] = (int)mode; row[ParticleBlend.CoverageField] = coverage;
                foreground.Material = ParticleBlend.CanvasHead(row, foreground.Material);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                return view.GetTexture().GetImage();
            }
            using var alpha = await Render(ParticleBlend.Mode.Alpha, 0);
            using var premul = await Render(ParticleBlend.Mode.Premultiplied, 0);
            using var multiply = await Render(ParticleBlend.Mode.Multiply, 0);
            using var subtract = await Render(ParticleBlend.Mode.Subtract, 0);
            var a = alpha.GetPixel(16,16); var p = premul.GetPixel(16,16);
            Check(Math.Abs(a.R-p.R)<.025f && Math.Abs(a.G-p.G)<.025f && Math.Abs(a.B-p.B)<.025f,
                "Rendered straight and premultiplied alpha agree on an opaque plate");
            var m = multiply.GetPixel(16,16); var sub = subtract.GetPixel(16,16);
            Check(m.R < .49f && m.G < .49f && m.G > m.R && sub.G < sub.R,
                "Rendered multiply and subtract use the existing background");
            row[ParticleBlend.CutoffField] = .75;
            using var clip = await Render(ParticleBlend.Mode.Alpha, 1);
            Check(Math.Abs(clip.GetPixel(16,16).R-.5f)<.025f, "Alpha clip removes pixels below the threshold");
            using var dither = await Render(ParticleBlend.Mode.Alpha, 2);
            int colored = 0;
            for (int y=8;y<24;y++) for (int x=8;x<24;x++) if (dither.GetPixel(x,y).G>.65f) colored++;
            Check(colored == 128, $"Half-opacity ordered dither covers exactly half the pixels ({colored}/256)");
        }
        finally { view.QueueFree(); }
    }

    private async Task VerifyCustomParticleMaterials()
    {
        const string canvasPath = "user://kiwi_custom_particle_canvas.res", spatialPath = "user://kiwi_custom_particle_spatial.res";
        const string output = "user://kiwi_custom_particle_baked.res", timePath = "user://kiwi_custom_particle_time.res";
        try
        {
            using var canvasShader = new Shader { Code = "shader_type canvas_item; uniform float strength=0.8; uniform float kiwi_clip_time=0.0; uniform float kiwi_effect_time=0.0; void fragment(){ COLOR=vec4(0.0,strength*(0.5+0.5*clamp(kiwi_effect_time,0.0,1.0)),0.0,COLOR.a); }" };
            using var spatialShader = new Shader { Code = "shader_type spatial; render_mode unshaded,cull_disabled; uniform float strength=0.8; uniform float kiwi_clip_time=0.0; uniform float kiwi_effect_time=0.0; void fragment(){ ALBEDO=vec3(0.0,strength*(0.5+0.5*clamp(kiwi_effect_time,0.0,1.0)),0.0); ALPHA=COLOR.a; }" };
            using var canvasSource = new ShaderMaterial { Shader = canvasShader };
            using var spatialSource = new ShaderMaterial { Shader = spatialShader, RenderPriority = 3 };
            canvasSource.SetShaderParameter("strength", .85f); spatialSource.SetShaderParameter("strength", .85f);
            Check(ResourceSaver.Save(canvasSource,canvasPath)==Error.Ok && ResourceSaver.Save(spatialSource,spatialPath)==Error.Ok,
                "Custom canvas and spatial particle materials save as native resources");
            var resolver = new ParticleCustomMaterial();
            var resolved = resolver.Resolve(spatialPath,false,false,4);
            Check(resolved != null && resolved.RenderPriority==7 && spatialSource.RenderPriority==3 &&
                Math.Abs(resolved.GetShaderParameter("strength").AsSingle()-.85f)<.001f &&
                resolver.Resolve(spatialPath,false,false,4)==resolved,
                "Custom material resolves to a cached independent copy with authored parameters");
            var clock=resolver.Clock;
            clock.Sample(3.5,1.25);
            var independent=clock.IndependentCopy(); independent.Sample(.5,.25);
            Check(clock.Active&&independent.Active&&clock.Material!=independent.Material&&
                Math.Abs(clock.Material!.GetShaderParameter(ParticleCustomMaterial.EffectClock).AsSingle()-1.25f)<.001f&&
                Math.Abs(independent.Material!.GetShaderParameter(ParticleCustomMaterial.ClipClock).AsSingle()-.5f)<.001f&&
                spatialSource.GetShaderParameter(ParticleCustomMaterial.EffectClock).AsSingle()==0,
                "Timeline shader clocks are independent per burst and never mutate authored materials");
            clock.Sample(.1,.05);
            Check(Math.Abs(clock.Material!.GetShaderParameter(ParticleCustomMaterial.EffectClock).AsSingle()-.05f)<.001f,
                "Timeline shader clock rewinds without accumulating elapsed wall time");
            Check(resolver.Resolve(canvasPath,false,false,0)==null && resolver.Resolve(spatialPath,false,true,0)==null,
                "Wrong-dimensional and unsupported native trail shaders fall back safely");
            using var timed = new ShaderMaterial { Shader = new Shader { Code = "shader_type canvas_item; void fragment(){ COLOR.r=sin(TIME); }" } };
            Check(ResourceSaver.Save(timed,timePath)==Error.Ok && ParticleCustomMaterial.BakeError(timePath,true).Length>0 &&
                ParticleCustomMaterial.BakeError(canvasPath,true).Length==0,
                "Deterministic isolated baking rejects wall-clock shader evaluation but accepts static shaders");
            using var row = ParticleEmitterStack.NewEmitter(true,"Custom shader");
            row[ParticleCustomMaterial.HeadField] = canvasPath;
            using var rows = new Settings { ["custom"] = row };
            using var stack = new Settings { ["order"] = new[] { "custom" }, ["rows"] = rows, ["base_enabled"] = false };
            using var preset = new ParticleEmitterPreset { stack = stack, single_emitter = true, canvas_space = true };
            Check(ParticleEmitterPreset.IsStyleField(ParticleCustomMaterial.HeadField) &&
                ParticlePresetDependencies.Audit(preset).References.Any(r=>r.Type==ParticlePresetDependencies.Kind.ShaderMaterial && r.Path==canvasPath),
                "Custom shaders are appearance-only and included in preset dependency review");
            if (DisplayServer.GetName()=="headless") return;
            foreach (bool canvas in new[] { true,false })
            foreach (int backend in new[] { 1,0 })
            {
                using var data = new ActorData { id="custom_shader_fixture", type_id=canvas?"particles_2d":"particles_3d" };
                using var emitter = ParticleEmitterStack.NewEmitter(canvas,"Custom shader");
                emitter["backend"]=backend; emitter["amount"]=1; emitter["burst"]=true; emitter["lifetime"]=2.0;
                emitter["velocity"]=0.0; emitter["gravity"]=Vector3.Zero; emitter["fade"]=false;
                emitter["size"]=canvas?18.0:.55; emitter[ParticleCustomMaterial.HeadField]=canvas?canvasPath:spatialPath;
                using var fixtureRows = new Settings { ["custom"]=emitter };
                using var fixtureStack = new Settings { ["order"]=new[] { "custom" }, ["rows"]=fixtureRows, ["base_enabled"]=false };
                data.set_value(ParticleEmitterStack.Property,fixtureStack);
                var options=new ParticleSpriteBakeJob.Options(.15,.55,10,64,canvas?.8f:2f,KiwiSpriteSheet.Playback.Once);
                string error=await ParticleSpriteBakeJob.Run(this,data,options,output,()=>true,_=>{});
                Check(error.Length==0,$"{canvas}/{backend}: custom particle shader renders ({error})");
                if (error.Length!=0) continue;
                using var sheet=ResourceLoader.Load<KiwiSpriteSheet>(output,cacheMode:ResourceLoader.CacheMode.Ignore);
                using var image=sheet?.Atlas?.GetImage();
                bool green=false;
                if (image!=null)
                    for(int y=0;y<image.GetHeight()&&!green;y++)
                    for(int x=0;x<image.GetWidth()&&!green;x++)
                    {
                        var c=image.GetPixel(x,y); green=c.A>.2f&&c.G>c.R+.2f&&c.G>c.B+.2f;
                    }
                Check(green,$"{canvas}/{backend}: actual baked pixels use the authored custom shader");
                float GreenAt(int frame)
                {
                    if (sheet==null||image==null||frame>=sheet.FrameCount) return -1;
                    var rect=sheet.Region(frame); float max=0;
                    for(int y=rect.Position.Y;y<rect.End.Y;y++)
                    for(int x=rect.Position.X;x<rect.End.X;x++)
                    { var pixel=image.GetPixel(x,y); if(pixel.A>.2f) max=Math.Max(max,pixel.G); }
                    return max;
                }
                Check(sheet!=null&&sheet.FrameCount>=3&&GreenAt(sheet.FrameCount-1)>GreenAt(0)+.015f,
                    $"{canvas}/{backend}: shader time follows isolated capture frames instead of wall time");
            }
        }
        finally { foreach(string path in new[]{canvasPath,spatialPath,output,timePath}) DirAccess.RemoveAbsolute(path); }
    }

    private async Task VerifyRenderingStyles()
    {
        Check(ParticleRenderStyle.FacetedMesh().GetFaces().Length == 24 &&
            ParticleRenderStyle.FacetedMesh().GetAabb().Size.IsEqualApprox(Vector3.One * 2),
            "Faceted rendering uses shared eight-face 3D geometry");
        using var row = ParticleEmitterStack.NewEmitter(true, "Style");
        using var motion = row.Duplicate();
        ParticleCpuBakeDependencies.RemoveAppearance(motion);
        row["appearance_style"] = 3; row["style_detail"] = .9;
        using var after = row.Duplicate();
        ParticleCpuBakeDependencies.RemoveAppearance(after);
        Check(GD.Hash(motion) == GD.Hash(after), "Stylized appearance does not invalidate CPU motion");
        if (DisplayServer.GetName() == "headless") return;

        const string path = "user://vfx_render_style_test.res";
        try
        {
            foreach (var (canvas, backend) in new[] { (true, 1), (false, 0) })
            {
                using var data = new ActorData { id = "render_style_fixture", type_id = canvas ? "particles_2d" : "particles_3d" };
                using var emitter = ParticleEmitterStack.NewEmitter(canvas, "Stylized fixture");
                emitter["backend"] = backend; emitter["amount"] = 1; emitter["burst"] = true; emitter["seed"] = 2;
                emitter["lifetime"] = 2.0; emitter["velocity"] = 0.0; emitter["gravity"] = Vector3.Zero;
                emitter["size"] = canvas ? 24.0 : .65; emitter["fade"] = false;
                emitter["color"] = Colors.Orange; emitter["style_outline_width"] = .12; emitter["style_detail"] = .8;
                using var rows = new Settings { ["style"] = emitter };
                using var stack = new Settings { ["order"] = new[] { "style" }, ["rows"] = rows, ["base_enabled"] = false };
                var masks = new List<byte[]>();
                for (int mode = 1; mode <= 5; mode++)
                {
                    emitter["appearance_style"] = mode;
                    data.set_value(ParticleEmitterStack.Property, stack);
                    var options = new ParticleSpriteBakeJob.Options(.15, .25, 10, 64, canvas ? .8f : 2f, KiwiSpriteSheet.Playback.Once);
                    string error = await ParticleSpriteBakeJob.Run(this, data, options, path, () => true, _ => { });
                    Check(error.Length == 0, $"{canvas}: style {mode} renders ({error})");
                    if (error.Length != 0) continue;
                    using var sheet = ResourceLoader.Load<KiwiSpriteSheet>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
                    if (sheet?.Atlas == null) { Check(false, "Stylized bake loads"); continue; }
                    using var image = sheet.Atlas.GetImage();
                    using var tile = image.GetRegion(sheet.Region(0));
                    var mask = new byte[64 * 64];
                    for (int y = 0; y < 64; y++)
                        for (int x = 0; x < 64; x++)
                            mask[y * 64 + x] = tile.GetPixel(x, y).A > .3f ? (byte)1 : (byte)0;
                    Check(mask.Any(x => x != 0) && mask.Any(x => x == 0), $"{canvas}: style {mode} produces visible silhouette with transparency");
                    masks.Add(mask);
                }
                Check(masks.Count == 5 && masks.Skip(1).All(m => !m.SequenceEqual(masks[0])),
                    $"{canvas}: render styles change actual silhouettes, not just tint");
            }
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private void VerifyEventNumbers()
    {
        using var nodes = new Settings
        {
            ["event"] = new Settings { ["kind"] = 6, ["event_kind"] = "destruction_impact" },
            ["energy"] = new Settings { ["kind"] = ParticleCueGraph.EventValueKind, ["event_metric"] = 1 },
            ["speed"] = new Settings { ["kind"] = ParticleCueGraph.EventValueKind, ["event_metric"] = 2 },
            ["product"] = new Settings { ["kind"] = ParticleCueGraph.EventMathKind, ["operation"] = 2 },
            ["scale"] = new Settings { ["kind"] = ParticleCueGraph.EventMathKind, ["operation"] = 2, ["b"] = .01 },
            ["threshold"] = new Settings { ["kind"] = ParticleCueGraph.EventMathKind, ["operation"] = 29, ["b"] = .25 },
            ["branch"] = new Settings { ["kind"] = ParticleCueGraph.EventBranchKind },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "effect", ["seconds"] = 3 },
            ["secondary"] = new Settings { ["kind"] = 3, ["emitter"] = "secondary", ["seconds"] = 3 }
        };
        using var edges = new Godot.Collections.Array();
        var wires = new (string From, int Output, string To, int Input)[]
        {
            ("event", 0, "branch", 0), ("energy", 0, "product", 0), ("speed", 0, "product", 1),
            ("product", 0, "scale", 0), ("scale", 0, "threshold", 0), ("threshold", 0, "branch", 1),
            ("branch", 0, "emit", 0), ("branch", 1, "secondary", 0), ("scale", 0, "emit", 10)
        };
        var accepted = new System.Collections.Generic.List<ParticleCueGraph.Edge>();
        foreach (var wire in wires)
        {
            var edge = new ParticleCueGraph.Edge(wire.From, wire.Output, wire.To, wire.Input);
            Check(ParticleCueGraph.CanConnect(nodes, accepted, edge), "Per-event typed wire validates");
            accepted.Add(edge);
            edges.Add(edge.ToData());
        }
        Check(!ParticleCueGraph.CanConnect(nodes, accepted, new("event", 0, "scale", 1)),
            "Event streams cannot connect to per-event number inputs");
        using var graph = new Settings { ["nodes"] = nodes, ["edges"] = edges };
        var events = new ParticleCueGraph.SceneCue[]
        {
            new(1, Vector3.One, 10, Speed: 5),
            new(2, Vector3.Zero, 2, Speed: 2),
            new(3, Vector3.Zero, 20) // missing speed: neither branch may fire
        };
        System.Collections.Generic.IReadOnlyList<ParticleCueGraph.SceneCue> Query(ParticleCueGraph.SceneQuery query) =>
            System.Array.FindAll(events, e => e.Time >= query.Earliest && e.Time <= query.Latest);
        bool Sample(ParticleCueGraph plan, string id, double at, double expectedStart, float expectedAmount) =>
            plan.TryWindow(id, at, 0, Query, out var start, out _, out _, out var amount) &&
            Math.Abs(start - expectedStart) < .000001 && Math.Abs(amount - expectedAmount) < .000001;
        var live = ParticleCueGraph.Compile(graph);
        Check(Sample(live, "effect", 3.1, 1, .5f) && Sample(live, "secondary", 3.1, 2, 1),
            "Per-event math and true/false routing preserve an earlier overlapping accepted event");
        var windows = new System.Collections.Generic.List<ParticleCueGraph.WaveWindow>();
        Check(live.TryWaveWindows("effect", .5, 3.1, 0, 3, Query, windows) && windows.Count == 1 &&
            Math.Abs(windows[0].Amount - .5f) < .000001, "Overlap and physical-wave evaluation share per-event calculations");
        using var baked = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = baked;
        var replay = ParticleCueGraph.Compile(graph);
        Check(ParticleCueGraph.HasCurrentBake(graph) && Sample(replay, "effect", 3.1, 1, .5f) &&
            Sample(replay, "effect", 1.1, 1, .5f) && Sample(replay, "secondary", 2.1, 2, 1),
            "Compiled event math survives bake and reverse seek");
        using var scale = nodes["scale"].AsGodotDictionary();
        scale["b"] = .02;
        Check(!ParticleCueGraph.HasCurrentBake(graph) && Sample(ParticleCueGraph.Compile(graph), "effect", 3.1, 1, 1),
            "Changing event arithmetic invalidates the schedule");
        Check(ParticleCueGraph.EventNumberProgram.Read(new double[] { 32, 0, 0, 0 }) == null,
            "Malformed bytecode referencing a future register is rejected");

        // A rejected newest repetition must not mask an earlier active one.
        using var repeatNodes = new Settings
        {
            ["start"] = new Settings { ["kind"] = 0 },
            ["repeat"] = new Settings { ["kind"] = 2, ["seconds"] = 1, ["count"] = 4 },
            ["index"] = new Settings { ["kind"] = ParticleCueGraph.EventValueKind, ["event_metric"] = 3 },
            ["even"] = new Settings { ["kind"] = ParticleCueGraph.EventMathKind, ["operation"] = 8, ["b"] = 2 },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "repeat", ["seconds"] = 4 }
        };
        using var repeatEdges = new Godot.Collections.Array
        {
            new ParticleCueGraph.Edge("start", 0, "repeat", 0).ToData(),
            new ParticleCueGraph.Edge("repeat", 0, "emit", 0).ToData(),
            new ParticleCueGraph.Edge("index", 0, "even", 0).ToData(),
            new ParticleCueGraph.Edge("even", 0, "emit", 10).ToData()
        };
        using var repeatGraph = new Settings { ["nodes"] = repeatNodes, ["edges"] = repeatEdges };
        var repeat = ParticleCueGraph.Compile(repeatGraph);
        Check(repeat.TryWindow("repeat", 2.1, 0, null, out var prior, out _, out _, out float ratio) &&
            Math.Abs(prior - 1) < .000001 && ratio == 1, "A zero-amount repetition retains the previous active repetition");
    }

    private void VerifySeededEventNoise()
    {
        const int operation = 34;
        var program = ParticleCueGraph.EventNumberProgram.Read(new double[] { 1, 0, 0, 0, 0, 0, 0, 73, 32 + operation, 0, 1, 0 });
        double Sample(double x, double at = 1) => program?.Evaluate(at, 0, new ParticleCueGraph.SceneCue(at, Vector3.Zero, x)) ?? double.NaN;
        Check(program != null && Sample(-.25) >= 0 && Sample(-.25) <= 1 && Sample(-.25) == Sample(-.25, 9) &&
            Math.Abs(Sample(-1.00001) - Sample(-.99999)) < .00001 && Math.Abs(Sample(.25) - Sample(1.25)) > .000001,
            "Seeded per-event noise is coherent across lattice boundaries, negative coordinates and arbitrary seeks");
        Check(double.IsNaN(Sample(1e30)) && double.IsNaN(program?.Evaluate(1, 0, null) ?? 0),
            "Seeded noise rejects missing or unrepresentable coordinates");
        Check(ParticleCueGraph.EventNumberProgram.Read(new double[] { 16, .2, .4, .6, 0, 0, 0, 1, 66, 0, 1, 0 }) == null,
            "Arithmetic bytecode cannot read curve table rows as scalar registers");
        using var nodes = new Settings
        {
            ["event"] = new Settings { ["kind"] = 6, ["event_kind"] = "impact" },
            ["energy"] = new Settings { ["kind"] = ParticleCueGraph.EventValueKind, ["event_metric"] = 1 },
            ["noise"] = new Settings { ["kind"] = ParticleCueGraph.EventMathKind, ["operation"] = operation, ["b"] = 73 },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "effect", ["seconds"] = .2 }
        };
        using var graph = new Settings { ["nodes"] = nodes };
        ParticleEventGraphAsset.WriteEdges(graph, new List<ParticleCueGraph.Edge>
        {
            new("event",0,"emit",0), new("energy",0,"noise",0), new("noise",0,"emit",10)
        });
        var events = new ParticleCueGraph.SceneCue[] { new(1, Vector3.Zero, .25), new(2, Vector3.Zero, .25), new(3, Vector3.Zero, 1.25) };
        IReadOnlyList<ParticleCueGraph.SceneCue> Query(ParticleCueGraph.SceneQuery q) =>
            events.Where(e => e.Time >= q.Earliest && e.Time <= q.Latest).ToArray();
        float Amount(ParticleCueGraph plan, int index) => plan.TryWindow("effect", index + 1.1, 0, Query,
            out _, out _, out _, out var amount) ? amount : -1;
        var live = ParticleCueGraph.Compile(graph);
        var samples = Enumerable.Range(0, 3).Select(i => Amount(live, i)).ToArray();
        Check(samples[0] >= 0 && samples[0] == samples[1] && samples[0] != samples[2] &&
            Math.Abs(samples[0] - Sample(.25)) < .000001, "Graph noise evaluates real event data with coordinate-stable variation");
        using var bake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = bake;
        var replay = ParticleCueGraph.Compile(graph);
        Check(ParticleCueGraph.HasCurrentBake(graph) && Enumerable.Range(0, 3).Reverse().All(i => Amount(replay,i) == samples[i]),
            "Seeded noise survives serialized graph bake and reverse seek");
        using var noise = nodes["noise"].AsGodotDictionary();
        noise["b"] = 74;
        Check(!ParticleCueGraph.HasCurrentBake(graph) && Amount(ParticleCueGraph.Compile(graph),0) != samples[0],
            "Editing the noise seed changes the pattern and invalidates the bake");
    }

    private void VerifyWeightedEventChoice()
    {
        int kind = ParticleCueGraph.EventWeightedChoiceKind;
        using var nodes = new Settings
        {
            ["event"] = new Settings { ["kind"] = 6, ["event_kind"] = "impact" },
            ["energy"] = new Settings { ["kind"] = ParticleCueGraph.EventValueKind, ["event_metric"] = 1 },
            ["choice"] = new Settings { ["kind"] = kind, ["choice_0"] = .2, ["choice_1"] = .8,
                ["choice_2"] = .6, ["choice_3"] = 1.0, ["weight_1"] = 1.0, ["weight_2"] = 0.0,
                ["weight_3"] = 0.0, ["seed"] = 27 },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "effect", ["seconds"] = .2 }
        };
        var edges = new List<ParticleCueGraph.Edge>
        {
            new("event",0,"emit",0), new("energy",0,"choice",1), new("choice",0,"emit",10)
        };
        var accepted = new List<ParticleCueGraph.Edge>();
        bool typed = true;
        foreach (var edge in edges) { typed &= ParticleCueGraph.CanConnect(nodes, accepted, edge); accepted.Add(edge); }
        Check(typed && ParticleCueGraph.InputType(kind,7)==13 && ParticleCueGraph.InputType(kind,8)==0 &&
            ParticleCueGraph.OutputType(kind,1)==0 &&
            !ParticleCueGraph.CanConnect(nodes,accepted,new("event",0,"choice",0)),
            "Weighted choice validates all eight typed value/weight inputs");
        using var graph = new Settings { ["nodes"] = nodes };
        ParticleEventGraphAsset.WriteEdges(graph, edges);
        var events = Enumerable.Range(0, 64).Select(i => new ParticleCueGraph.SceneCue(i + 1, Vector3.Zero, i == 0 ? 0 : 1)).ToArray();
        IReadOnlyList<ParticleCueGraph.SceneCue> Query(ParticleCueGraph.SceneQuery q) =>
            events.Where(e => e.Time >= q.Earliest && e.Time <= q.Latest).ToArray();
        float Amount(ParticleCueGraph plan, int i) => plan.TryWindow("effect", i + 1.1, 0, Query,
            out _,out _,out _,out var amount) ? amount : 0;
        var live = ParticleCueGraph.Compile(graph);
        var samples = Enumerable.Range(0, events.Length).Select(i => Amount(live,i)).ToArray();
        bool A(float value) => Math.Abs(value-.2f)<.00001;
        bool B(float value) => Math.Abs(value-.8f)<.00001;
        bool C(float value) => Math.Abs(value-.6f)<.00001;
        Check(B(samples[0]) && samples.All(value => A(value)||B(value)) &&
            samples.Count(A) is > 12 and < 52,
            "Dynamic weights disable zero-weight choices and sample both equal-weight outcomes");
        using var bake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = bake;
        var replay = ParticleCueGraph.Compile(graph);
        Check(ParticleCueGraph.HasCurrentBake(graph) &&
            Enumerable.Range(0,events.Length).Reverse().All(i=>Amount(replay,i)==samples[i]),
            "Weighted choices preserve exact baked reverse replay");
        using var choice = nodes["choice"].AsGodotDictionary();
        choice["seed"] = 28;
        var reseeded = ParticleCueGraph.Compile(graph);
        Check(!ParticleCueGraph.HasCurrentBake(graph) &&
            Enumerable.Range(1,events.Length-1).Any(i=>Amount(reseeded,i)!=samples[i]),
            "Changing a weighted choice seed invalidates its bake and changes its stream");
        choice["weight_1"] = -1.0;
        Check(Amount(ParticleCueGraph.Compile(graph),0)==0 &&
            A(Amount(ParticleCueGraph.Compile(graph),1)), "Negative weights disable a choice and all-zero weights suppress emission");
        choice["weight_1"] = 1e300;
        choice["weight_2"] = 1e300;
        var large = ParticleCueGraph.Compile(graph);
        Check(Enumerable.Range(0,events.Length).All(i=>B(Amount(large,i))||C(Amount(large,i))),
            "Very large relative weights are normalized without overflowing");
        using var energy = nodes["energy"].AsGodotDictionary();
        energy["event_metric"] = 2; // no impact speed in these events
        Check(Amount(ParticleCueGraph.Compile(graph),1)==0, "Missing dynamic weights fail closed");
    }

    private void VerifyLatestTimelineKeyframe()
    {
        using var actor = new ActorData();
        using var track = new ActorAnimationTrack { path = ["properties", "grid"] };
        using var first = new ActorKeyframe { id = "first", time = 1, value = new Vector2I(1, 0) };
        using var middle = new ActorKeyframe { id = "middle", time = 2, value = new Vector2I(2, 0) };
        using var highTie = new ActorKeyframe { id = "z", time = 3, value = new Vector2I(3, 0) };
        using var lowTie = new ActorKeyframe { id = "a", time = 3, value = new Vector2I(-3, 0) };
        track.keys.Add(first);
        track.keys.Add(middle);
        track.keys.Add(highTie);
        track.keys.Add(lowTie);
        actor.animation_tracks.Add(track);
        using var source = new ActorClip { id = "source", duration = 4 };
        using var effect = new ActorClip { duration = 4 };
        var query = new ParticleCueGraph.SceneQuery(
            new("", "any_keyframe", 0, true, PropertyPath: "properties/grid"), 0, 4, true);
        int samples = 0;
        Transform3D Pose(double time)
        {
            samples++;
            return new Transform3D(Basis.Identity, new Vector3((float)time, 0, 0));
        }

        var forward = TimelineEditorOperations.TimelineCues(actor, source, effect, query, Pose);
        Check(forward.Count == 1 && forward[0].Info?.Id == "source:z" &&
            forward[0].Payload?.Read(0) == 3 && samples <= 2,
            "Latest keyframe lookup preserves stable ties and skips superseded pose samples");
        effect.playback_speed = -1;
        effect.source_offset = 4;
        samples = 0;
        var reverse = TimelineEditorOperations.TimelineCues(actor, source, effect, query, Pose);
        Check(reverse.Count == 1 && reverse[0].Info?.Id == "source:first" &&
            reverse[0].Time == 3 && reverse[0].Point.X == 1 && samples == 1,
            "Reverse playback chooses the latest effect-local key and samples its historical pose once");
        var all = TimelineEditorOperations.TimelineCues(actor, source, effect, query with { LatestOnly = false }, Pose);
        Check(all.Count == 4 && all[0].Info?.Id == "source:a" && all[1].Info?.Id == "source:z" &&
            all[3].Info?.Id == "source:first",
            "Full keyframe queries preserve chronological order and stable ties under reverse playback");
    }

    private void VerifyEventPayloads()
    {
        var scalar = ParticleCueGraph.SceneEventPayload.From(.37);
        var tint = ParticleCueGraph.SceneEventPayload.From(new Color(.2f,.4f,.6f,.8f));
        Check(scalar is { } value && Math.Abs(value.Read(0)-.37)<1e-9 && double.IsNaN(value.Read(1)) &&
            value.Read(4)==1 && tint is { } color && Math.Abs(color.Read(3)-.8)<1e-6 && color.Read(4)==5,
            "Typed event payloads retain numeric and RGBA values without inventing absent components");
        Check(ParticleCueGraph.SceneEventPayload.From(new Vector3(float.NaN,1,1))==null &&
            ParticleCueGraph.SceneEventPayload.From("unsupported")==null, "Malformed and unsupported event values are rejected");
        var grid2 = ParticleCueGraph.SceneEventPayload.From(new Vector2I(-4, 7));
        var grid3 = ParticleCueGraph.SceneEventPayload.From(new Vector3I(16777217, -8, 2));
        var grid4 = ParticleCueGraph.SceneEventPayload.From(new Vector4I(1, 2, 3, -9));
        var rotation = ParticleCueGraph.SceneEventPayload.From(new Quaternion(0, .6f, 0, .8f));
        Check(grid2 is { } g2 && g2.Read(4) == 3 && g2.Read(0) == -4 && double.IsNaN(g2.Read(2)) &&
            grid3 is { } g3 && g3.Read(4) == 4 && g3.Read(0) == 16777217 && g3.Read(2) == 2 &&
            grid4 is { } g4 && g4.Read(4) == 6 && g4.Read(3) == -9,
            "Integer vector payloads preserve exact coordinates and the corresponding vector type");
        Check(rotation is { } r && r.Read(4) == 9 && Math.Abs(r.Read(1) - .6) < 1e-6 &&
            Math.Abs(r.Read(3) - .8) < 1e-6 &&
            ParticleCueGraph.SceneEventPayload.From(new Quaternion(float.NaN, 0, 0, 1)) == null,
            "Rotation payloads retain quaternion components and reject nonfinite values");
        var t2 = new Transform2D(new Vector2(2,.25f),new Vector2(.5f,3),new Vector2(.42f,.7f));
        var t3 = new Transform3D(new Basis(new Vector3(2,.1f,.2f),new Vector3(.3f,3,.4f),new Vector3(.5f,.6f,4)),
            new Vector3(.42f,.7f,.8f));
        var matrix2 = ParticleCueGraph.SceneEventPayload.From(t2);
        var matrix3 = ParticleCueGraph.SceneEventPayload.From(t3);
        Check(matrix2 is { } a2 && a2.Read(4)==7 && Math.Abs(a2.Read(5)-.42)<1e-6 &&
            a2.Read(8)==2 && a2.Read(9)==.25 && double.IsNaN(a2.Read(7)) &&
            double.IsNaN(a2.Read(10)) && double.IsNaN(a2.Read(14)) && double.IsNaN(a2.Read(0)),
            "Transform2D payload retains affine origin/basis and missing dimensions stay missing");
        Check(matrix3 is { } a3 && a3.Read(4)==8 && Math.Abs(a3.Read(5)-.42)<1e-6 &&
            Math.Abs(a3.Read(13)-.4)<1e-6 && a3.Read(16)==4 && double.IsNaN(a3.Read(3)) &&
            ParticleCueGraph.SceneEventPayload.From(new Transform3D(Basis.Identity,new Vector3(float.NaN,0,0)))==null,
            "Transform3D payload retains its full affine basis, rejects nonfinite values and is not a color");
        using var nodes = new Settings
        {
            ["event"] = new Settings { ["kind"] = 6, ["event_kind"] = "any_keyframe" },
            ["payload"] = new Settings { ["kind"] = ParticleCueGraph.EventValueKind, ["event_metric"] = 16 },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "effect", ["seconds"] = 2 }
        };
        using var edges = new Godot.Collections.Array
        {
            new ParticleCueGraph.Edge("event",0,"emit",0).ToData(),
            new ParticleCueGraph.Edge("payload",0,"emit",10).ToData()
        };
        using var graph = new Settings { ["nodes"] = nodes, ["edges"] = edges };
        var events = new ParticleCueGraph.SceneCue[]
        {
            new(1,Vector3.Zero,1,Payload:scalar),
            new(2,Vector3.One,1,Payload:ParticleCueGraph.SceneEventPayload.From(.75)),
            new(2.5,Vector3.One,1),
            new(3,Vector3.One,1,Payload:matrix3)
        };
        System.Collections.Generic.IReadOnlyList<ParticleCueGraph.SceneCue> Query(ParticleCueGraph.SceneQuery query) =>
            Array.FindAll(events,e=>e.Time>=query.Earliest&&e.Time<=query.Latest);
        bool Evaluate(ParticleCueGraph plan,double time,double start,float amount)=>
            plan.TryWindow("effect",time,0,Query,out var at,out _,out _,out var value) &&
            Math.Abs(at-start)<1e-8 && Math.Abs(value-amount)<1e-6;
        Check(Evaluate(ParticleCueGraph.Compile(graph),1.1,1,.37f) &&
            Evaluate(ParticleCueGraph.Compile(graph),2.6,2,.75f),
            "Per-event payload numbers control live emission and a missing value cannot override a valid event");
        using var baked = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty]=baked;
        var replay=ParticleCueGraph.Compile(graph);
        Check(ParticleCueGraph.HasCurrentBake(graph) && Evaluate(replay,2.6,2,.75f) &&
            Evaluate(replay,1.1,1,.37f), "Payload bytecode survives schedule baking and reverse seeks");
        Check(ParticleCueGraph.EventNumberProgram.Read(new double[]{18,0,0,17})==null &&
            ParticleCueGraph.EventNumberProgram.Read(new double[]{18,0,0,1.5})==null &&
            ParticleCueGraph.EventNumberProgram.Read(new double[]{18,1,0,5})==null,
            "Payload bytecode validates component operands before evaluation");
        using var payloadNode = nodes["payload"].AsGodotDictionary();
        payloadNode["event_metric"] = 23; // transform origin X
        Check(!ParticleCueGraph.HasCurrentBake(graph) && Evaluate(ParticleCueGraph.Compile(graph),3.1,3,.42f),
            "Transform metrics invalidate old schedules and drive live per-event calculations");
        using var transformBake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = transformBake;
        Check(ParticleCueGraph.HasCurrentBake(graph) && Evaluate(ParticleCueGraph.Compile(graph),3.1,3,.42f) &&
            double.IsNaN(ParticleCueGraph.EventNumberProgram.Read(new double[]{18,0,0,5})!.Evaluate(1,0,events[0])),
            "Baked transform metrics retain their meaning and do not fabricate scalar components");
    }

    private void VerifyEventCurves()
    {
        var curve = new Curve();
        curve.AddPoint(new Vector2(0, 0));
        curve.AddPoint(new Vector2(.5f, .2f));
        curve.AddPoint(new Vector2(1, 1));
        using var nodes = new Settings
        {
            ["trigger"] = new Settings { ["kind"] = 6, ["event_kind"] = "impact" },
            ["speed"] = new Settings { ["kind"] = ParticleCueGraph.EventValueKind, ["event_metric"] = 2 },
            ["map"] = new Settings { ["kind"] = ParticleCueGraph.EventRemapKind, ["b"] = 2.0, ["c"] = 10.0 },
            ["curve"] = new Settings { ["kind"] = ParticleCueGraph.EventCurveKind, ["curve"] = curve },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "sparks", ["seconds"] = .5 }
        };
        using var edges = new Godot.Collections.Array
        {
            new ParticleCueGraph.Edge("trigger", 0, "emit", 0).ToData(),
            new ParticleCueGraph.Edge("speed", 0, "map", 0).ToData(),
            new ParticleCueGraph.Edge("map", 0, "curve", 0).ToData(),
            new ParticleCueGraph.Edge("curve", 0, "emit", 10).ToData()
        };
        using var graph = new Settings { ["nodes"] = nodes, ["edges"] = edges };
        var events = new ParticleCueGraph.SceneCue[]
        {
            new(1, Vector3.Zero, 1, Speed: 4),
            new(2, Vector3.Zero, 1, Speed: 8),
            new(3, Vector3.Zero, 1, Speed: 20),
            new(4, Vector3.Zero, 1),
            new(5, Vector3.Zero, 1, Speed: 4.125f)
        };
        System.Collections.Generic.IReadOnlyList<ParticleCueGraph.SceneCue> Query(ParticleCueGraph.SceneQuery q) =>
            System.Array.FindAll(events, e => e.Time >= q.Earliest && e.Time <= q.Latest);
        bool Sample(ParticleCueGraph plan, double at, float expected) =>
            plan.TryWindow("sparks", at, 0, Query, out _, out _, out _, out float amount) &&
            Math.Abs(amount - expected) < .00001f;
        var live = ParticleCueGraph.Compile(graph);
        Check(Sample(live, 1.1, curve.Sample(.25f)) && Sample(live, 2.1, curve.Sample(.75f)) &&
            Sample(live, 3.1, 1) && Sample(live, 5.1, curve.Sample(.265625f)),
            "Per-event remap and nonlinear curve sample each individual impact at sub-interval positions");
        // TryWindow reports whether an emitter is connected, not whether a
        // cue survived. A rejected connected cue must suppress emission;
        // returning false would let callers fall back to authored emission.
        bool Suppressed(ParticleCueGraph plan, double at) =>
            plan.TryWindow("sparks", at, 0, Query, out var start, out _, out var position, out float amount) &&
            double.IsNegativeInfinity(start) && amount == 0 && position == null;
        Check(Suppressed(live, 4.1),
            "Missing speed does not turn into an unintended curve response");
        using var bake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = bake;
        var replay = ParticleCueGraph.Compile(graph);
        Check(ParticleCueGraph.HasCurrentBake(graph) && Sample(replay, 3.1, 1) &&
            Sample(replay, 2.1, curve.Sample(.75f)) && Sample(replay, 1.1, curve.Sample(.25f)) && Suppressed(replay, 4.1),
            "Per-event curve bytecode survives bake and out-of-order seeks");
        curve.SetPointValue(1, .8f);
        Check(!ParticleCueGraph.HasCurrentBake(graph) &&
            Sample(ParticleCueGraph.Compile(graph), 2.1, curve.Sample(.75f)),
            "In-place curve changes invalidate the event bake signature");
        using var map = nodes["map"].AsGodotDictionary();
        map["c"] = 2.0;
        Check(Suppressed(ParticleCueGraph.Compile(graph), 1.1),
            "A degenerate event remap fails closed");
        using var invalidBake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = invalidBake;
        Check(ParticleCueGraph.HasCurrentBake(graph) && Suppressed(ParticleCueGraph.Compile(graph), 1.1),
            "A baked degenerate remap stays suppressed after seeking");
        map["c"] = 10.0;
        nodes["curve2"] = new Settings { ["kind"] = ParticleCueGraph.EventCurveKind, ["curve"] = curve };
        nodes["curve3"] = new Settings { ["kind"] = ParticleCueGraph.EventCurveKind, ["curve"] = curve };
        edges.RemoveAt(edges.Count - 1);
        edges.Add(new ParticleCueGraph.Edge("curve", 0, "curve2", 0).ToData());
        edges.Add(new ParticleCueGraph.Edge("curve2", 0, "curve3", 0).ToData());
        edges.Add(new ParticleCueGraph.Edge("curve3", 0, "emit", 10).ToData());
        var chained = ParticleCueGraph.Compile(graph);
        float expected = curve.Sample(curve.Sample(curve.Sample(.25f)));
        Check(chained.TryWindow("sparks", 1.1, 0, Query, out _, out _, out _, out float chainedAmount) &&
            Math.Abs(chainedAmount - expected) < .003f,
            "Three independently authored response curves fit the bounded event program");
        using var chainedBake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = chainedBake;
        Check(ParticleCueGraph.HasCurrentBake(graph) &&
            ParticleCueGraph.Compile(graph).TryWindow("sparks", 1.1, 0, Query, out _, out _, out _, out float chainedReplay) &&
            chainedReplay == chainedAmount, "Compact curve tables replay deterministically after baking");
        Check(ParticleCueGraph.EventNumberProgram.Read(new double[] { 0, 0, 0, .5, 17, 0, 0, 65 }) == null,
            "A malformed curve table cannot read unvalidated bytecode");
    }

    private void VerifyLinkedRandomStreams()
    {
        const string path = "user://vfx_random_streams_subgraph.res";
        using var childNodes = new Settings
        {
            ["amount"] = new Settings { ["kind"] = ParticleCueGraph.RandomAmountKind, ["random_min"] = .2, ["random_max"] = 1.0 },
            ["out_amount"] = new Settings { ["kind"] = ParticleCueGraph.AmountOutputKind },
            ["tint"] = new Settings { ["kind"] = ParticleCueGraph.RandomTintKind, ["color_a"] = Colors.Red, ["color_b"] = Colors.Blue },
            ["out_tint"] = new Settings { ["kind"] = ParticleCueGraph.TintOutputKind },
            ["offset"] = new Settings { ["kind"] = ParticleCueGraph.RandomOffsetKind, ["last_x"] = 1.0, ["last_y"] = 2.0, ["last_z"] = 3.0 },
            ["out_offset"] = new Settings { ["kind"] = ParticleCueGraph.OffsetOutputKind },
            ["heading"] = new Settings { ["kind"] = ParticleCueGraph.RandomDirectionKind, ["cone_angle"] = 90.0 },
            ["out_heading"] = new Settings { ["kind"] = ParticleCueGraph.DirectionOutputKind }
        };
        using var child = new Settings { ["nodes"] = childNodes };
        ParticleEventGraphAsset.WriteEdges(child, new List<ParticleCueGraph.Edge>
        {
            new("amount", 0, "out_amount", 0), new("tint", 0, "out_tint", 0),
            new("offset", 0, "out_offset", 0), new("heading", 0, "out_heading", 0)
        });
        using var asset = new ParticleEventGraphAsset { graph_id = "random_streams", graph = child };
        if (!asset.IsValid() || ResourceSaver.Save(asset, path) != Error.Ok)
        { Check(false, "Random subgraph saves"); return; }
        try
        {
            using var nodes = new Settings
            {
                ["start"] = new Settings { ["kind"] = 0 },
                ["repeat"] = new Settings { ["kind"] = 2, ["count"] = 5, ["seconds"] = .5 },
                ["left"] = new Settings { ["kind"] = ParticleCueGraph.LinkedGraphKind, ["graph_path"] = path },
                ["right"] = new Settings { ["kind"] = ParticleCueGraph.LinkedGraphKind, ["graph_path"] = path },
                ["a"] = new Settings { ["kind"] = 3, ["emitter"] = "a", ["seconds"] = .3 },
                ["b"] = new Settings { ["kind"] = 3, ["emitter"] = "b", ["seconds"] = .3 }
            };
            using var graph = new Settings { ["nodes"] = nodes };
            ParticleEventGraphAsset.WriteEdges(graph, new List<ParticleCueGraph.Edge>
            {
                new("start", 0, "repeat", 0), new("repeat", 0, "a", 0), new("repeat", 0, "b", 0),
                new("left", 4, "a", 6), new("left", 2, "a", 8), new("left", 3, "a", 9), new("left", 9, "a", 7),
                new("right", 4, "b", 6), new("right", 2, "b", 8), new("right", 3, "b", 9), new("right", 9, "b", 7)
            });
            (float Amount, Vector3 Offset, Color Tint, Vector3 Direction)? Sample(ParticleCueGraph plan, string id, double at)
            {
                if (!plan.TryWindow(id, at, 0, null, out _, out _, out _, out var amount, out var offset, out var tint, out var direction) ||
                    !offset.HasValue || !tint.HasValue || !direction.HasValue) return null;
                return (amount, offset.Value, tint.Value, direction.Value);
            }
            var live = ParticleCueGraph.Compile(graph);
            var a = Sample(live, "a", .1);
            var b = Sample(live, "b", .1);
            Check(a.HasValue && b.HasValue && a.Value.Amount != b.Value.Amount &&
                a.Value.Offset != b.Value.Offset && a.Value.Tint != b.Value.Tint &&
                a.Value.Direction != b.Value.Direction, "Linked calls have independently seeded amount, offset, tint and direction streams");
            using var bake = ParticleCueGraph.Bake(graph);
            graph[ParticleCueGraph.BakeProperty] = bake;
            var replay = ParticleCueGraph.Compile(graph);
            bool equal = ParticleCueGraph.HasCurrentBake(graph);
            for (int i = 4; i >= 0; i--)
            {
                double at = i * .5 + .1;
                var left = Sample(live, "a", at); var right = Sample(live, "b", at);
                equal &= left.HasValue && right.HasValue && left == Sample(replay, "a", at) &&
                    right == Sample(replay, "b", at) && left != right;
            }
            Check(equal, "Each linked random stream survives baked out-of-order seeks");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private void VerifyIntegerAndVector2Ports()
    {
        const string path = "user://vfx_integer_vector2.res";
        using var childNodes = new Settings
        {
            ["integer"] = new Settings { ["kind"] = ParticleCueGraph.IntegerInputKind },
            ["integer_out"] = new Settings { ["kind"] = ParticleCueGraph.IntegerOutputKind },
            ["vector"] = new Settings { ["kind"] = ParticleCueGraph.Vector2InputKind },
            ["vector_out"] = new Settings { ["kind"] = ParticleCueGraph.Vector2OutputKind }
        };
        using var child = new Settings { ["nodes"] = childNodes };
        ParticleEventGraphAsset.WriteEdges(child, [new("integer", 0, "integer_out", 0), new("vector", 0, "vector_out", 0)]);
        using var asset = new ParticleEventGraphAsset { graph_id = "integer-vector-2", graph = child };
        Check(asset.IsValid() && ResourceSaver.Save(asset, path) == Error.Ok, "Integer and Vector2 subgraph ports save and reopen");
        try
        {
            using var nodes = new Settings
            {
                ["start"] = new Settings { ["kind"] = 0 },
                ["repeat"] = new Settings { ["kind"] = 2, ["seconds"] = 1.0 },
                ["count"] = new Settings { ["kind"] = ParticleCueGraph.NumberToIntegerKind, ["a"] = 2.9 },
                ["vector"] = new Settings { ["kind"] = ParticleCueGraph.CombineVector2Kind, ["a"] = 4.0, ["b"] = -8.0 },
                ["call"] = new Settings { ["kind"] = ParticleCueGraph.LinkedGraphKind, ["graph_path"] = path },
                ["expand"] = new Settings { ["kind"] = ParticleCueGraph.Vector2ToVector3Kind, ["c"] = 2.0 },
                ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "effect", ["seconds"] = .1 }
            };
            using var graph = new Settings { ["nodes"] = nodes };
            List<ParticleCueGraph.Edge> edges =
            [
                new("start", 0, "repeat", 0), new("count", 0, "call", 16), new("call", 15, "repeat", 2),
                new("vector", 0, "call", 17), new("call", 16, "expand", 0), new("expand", 0, "emit", 3),
                new("repeat", 0, "emit", 0)
            ];
            Check(!ParticleCueGraph.CanConnect(nodes, [], new("count", 0, "emit", 2)) &&
                !ParticleCueGraph.CanConnect(nodes, [], new("vector", 0, "emit", 3)),
                "Integer and Vector2 cannot wire directly to Number and Vector3 inputs");
            ParticleEventGraphAsset.WriteEdges(graph, edges);
            bool Valid(ParticleCueGraph plan) =>
                plan.TryWindow("effect", 1.05, 0, null, out var start, out _, out _, out var active, out var offset) &&
                start == 1 && active > 0 && offset == new Vector3(4, -8, 2) &&
                plan.TryWindow("effect", 2.05, 0, null, out _, out _, out _, out var inactive) && inactive == 0;
            Check(Valid(ParticleCueGraph.Compile(graph)), "Linked Integer controls repeat count and explicit Vector2 expansion positions the effect");
            using var baked = ParticleCueGraph.Bake(graph);
            graph[ParticleCueGraph.BakeProperty] = baked;
            Check(ParticleCueGraph.HasCurrentBake(graph) && Valid(ParticleCueGraph.Compile(graph)),
                "Baked schedules reproduce typed count and offset");
            using var vector = nodes["vector"].AsGodotDictionary();
            vector["b"] = 7;
            Check(!ParticleCueGraph.HasCurrentBake(graph), "Vector2 edits invalidate the old schedule");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private void VerifyEventReferences()
    {
        const string path = "user://vfx_reference_fixture.tres";
        const string otherPath = "user://vfx_reference_fixtur\u00e9.tres";
        using var asset = new StandardMaterial3D();
        using var other = new StandardMaterial3D();
        asset.TakeOverPath(path);
        other.TakeOverPath(otherPath);
        var payload = ParticleCueGraph.SceneEventPayload.From(asset);
        var otherPayload = ParticleCueGraph.SceneEventPayload.From(other);
        var events = new ParticleCueGraph.SceneCue[]
        {
            new(1, Vector3.Zero, 1, Info: new("1", "actor-one", "", "any_keyframe", null), Payload: payload),
            new(2, Vector3.Zero, 1, Info: new("2", "actor-two", "", "any_keyframe", null), Payload: payload),
            new(3, Vector3.Zero, 1, Info: new("3", "actor-one", "", "any_keyframe", null), Payload: otherPayload),
            new(4, Vector3.Zero, 1, Info: new("4", "actor-one", "", "any_keyframe", null))
        };
        using var nodes = new Settings
        {
            ["event"] = new Settings { ["kind"] = 6, ["event_kind"] = "any_keyframe" },
            ["actor"] = new Settings { ["kind"] = ParticleCueGraph.EventActorReferenceKind },
            ["resource"] = new Settings { ["kind"] = ParticleCueGraph.EventResourceReferenceKind },
            ["expected"] = new Settings { ["kind"] = ParticleCueGraph.ActorReferenceKind, ["source_actor"] = "actor-one" },
            ["actor_match"] = new Settings { ["kind"] = ParticleCueGraph.EventActorMatchesKind },
            ["resource_match"] = new Settings { ["kind"] = ParticleCueGraph.EventResourceMatchesKind, ["resource_path"] = path },
            ["and"] = new Settings { ["kind"] = ParticleCueGraph.EventMathKind, ["operation"] = 2 },
            ["branch"] = new Settings { ["kind"] = ParticleCueGraph.EventBranchKind },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "effect", ["seconds"] = .1 }
        };
        using var graph = new Settings { ["nodes"] = nodes };
        ParticleEventGraphAsset.WriteEdges(graph,
        [
            new("event", 0, "branch", 0), new("actor", 0, "actor_match", 0), new("expected", 0, "actor_match", 1),
            new("resource", 0, "resource_match", 0), new("actor_match", 0, "and", 0), new("resource_match", 0, "and", 1),
            new("and", 0, "branch", 1), new("branch", 0, "emit", 0)
        ]);
        IReadOnlyList<ParticleCueGraph.SceneCue> Query(ParticleCueGraph.SceneQuery q) =>
            Array.FindAll(events, e => e.Time >= q.Earliest && e.Time <= q.Latest);
        bool Emitting(ParticleCueGraph plan, double at) =>
            plan.TryWindow("effect", at, 0, Query, out _, out _, out _, out var amount) && amount > 0;
        bool Valid(ParticleCueGraph plan) =>
            !Emitting(plan, 4.05) && !Emitting(plan, 3.05) && !Emitting(plan, 2.05) && Emitting(plan, 1.05);
        Check(payload?.Read(4) == 10 && Valid(ParticleCueGraph.Compile(graph)),
            "Event references select the expected actor and exact asset, including Unicode differences and missing values");
        using var bake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = bake;
        Check(ParticleCueGraph.HasCurrentBake(graph) && Valid(ParticleCueGraph.Compile(graph)),
            "Composed reference comparisons survive bake validation and reverse seeks");
        Check(ParticleCueGraph.EventNumberProgram.Read([25, 0, 1, 0]) == null &&
            ParticleCueGraph.EventNumberProgram.Read([24, 0, 0, 0, 25, 0, 385, 1]) == null,
            "Baked reference instructions reject forward pointers and excessive lengths");
        using var match = nodes["resource_match"].AsGodotDictionary();
        match["resource_path"] = otherPath;
        Check(!ParticleCueGraph.HasCurrentBake(graph), "Changing the expected asset invalidates the schedule");
    }

    private void VerifyEventTuples()
    {
        const string path = "user://vfx_event_data_subgraph.res";
        using var childNodes = new Settings
        {
            ["input"] = new Settings { ["kind"] = ParticleCueGraph.EventNumberInputKind },
            ["math"] = new Settings { ["kind"] = ParticleCueGraph.EventMathKind, ["operation"] = 2, ["b"] = .1 },
            ["number"] = new Settings { ["kind"] = ParticleCueGraph.EventNumberOutputKind },
            ["vector"] = new Settings { ["kind"] = ParticleCueGraph.EventVectorKind, ["b"] = 2.0, ["c"] = 3.0 },
            ["out_vector"] = new Settings { ["kind"] = ParticleCueGraph.EventVectorOutputKind },
            ["color"] = new Settings { ["kind"] = ParticleCueGraph.EventColorKind, ["b"] = .2, ["c"] = .3, ["d"] = .8 },
            ["out_color"] = new Settings { ["kind"] = ParticleCueGraph.EventColorOutputKind }
        };
        var childEdges = new List<ParticleCueGraph.Edge>
        {
            new("input", 0, "math", 0), new("math", 0, "number", 0), new("math", 0, "vector", 0),
            new("vector", 0, "out_vector", 0), new("math", 0, "color", 0), new("color", 0, "out_color", 0)
        };
        using var child = new Settings { ["nodes"] = childNodes };
        ParticleEventGraphAsset.WriteEdges(child, childEdges);
        using var asset = new ParticleEventGraphAsset { graph_id = "typed_event_data_fixture", graph = child };
        Check(asset.IsValid() && ResourceSaver.Save(asset, path) == Error.Ok, "Dynamic data subgraph saves with typed output ports");
        try
        {
            using var nodes = new Settings
            {
                ["event"] = new Settings { ["kind"] = 6, ["event_kind"] = "impact" },
                ["energy"] = new Settings { ["kind"] = ParticleCueGraph.EventValueKind, ["event_metric"] = 1 },
                ["call"] = new Settings { ["kind"] = ParticleCueGraph.LinkedGraphKind, ["graph_path"] = path },
                ["split"] = new Settings { ["kind"] = ParticleCueGraph.SplitEventVectorKind },
                ["math"] = new Settings { ["kind"] = ParticleCueGraph.EventMathKind, ["operation"] = 2, ["b"] = .5 },
                ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "effect", ["seconds"] = 3 }
            };
            var edges = new List<ParticleCueGraph.Edge>
            {
                new("event", 0, "emit", 0), new("energy", 0, "call", 12),
                new("call", 13, "emit", 11), new("call", 14, "emit", 12), new("call", 13, "emit", 13),
                new("call", 13, "split", 0), new("split", 0, "math", 0), new("math", 0, "emit", 10)
            };
            var accepted = new List<ParticleCueGraph.Edge>();
            foreach (var edge in edges)
            {
                Check(ParticleCueGraph.CanConnect(nodes, accepted, edge), "Dynamic tuple and subgraph edge validates");
                accepted.Add(edge);
            }
            Check(!ParticleCueGraph.CanConnect(nodes, accepted, new("call", 14, "split", 0)), "Event color cannot feed vector port");
            using var graph = new Settings { ["nodes"] = nodes };
            ParticleEventGraphAsset.WriteEdges(graph, edges);
            var source = new ParticleCueGraph.SceneCue(1, Vector3.Zero, 5);
            IReadOnlyList<ParticleCueGraph.SceneCue> Query(ParticleCueGraph.SceneQuery query) =>
                source.Time >= query.Earliest && source.Time <= query.Latest ? new[] { source } : Array.Empty<ParticleCueGraph.SceneCue>();
            bool Valid(ParticleCueGraph plan, double at, float expected)
            {
                return plan.TryWindow("effect", at, 0, Query, out _, out _, out _, out var amount, out var offset, out var tint, out var direction) &&
                    Math.Abs(amount - expected * .5f) < .0001f &&
                    offset is { } o && o.IsEqualApprox(new Vector3(expected, 2, 3)) &&
                    tint is { } c && Math.Abs(c.R - expected) < .0001f && Math.Abs(c.A - .8f) < .0001f &&
                    direction is { } d && d.IsEqualApprox(new Vector3(expected, 2, 3).Normalized());
            }
            var live = ParticleCueGraph.Compile(graph);
            Check(Valid(live, 2, .5f), "Linked event vector, color, split, direction and arithmetic evaluate source payload");
            using var baked = ParticleCueGraph.Bake(graph);
            graph[ParticleCueGraph.BakeProperty] = baked;
            var replay = ParticleCueGraph.Compile(graph);
            Check(ParticleCueGraph.HasCurrentBake(graph) && Valid(replay, 2, .5f) && Valid(replay, 1.1, .5f),
                "Linked event tuples survive baked rewind");
            var windows = new List<ParticleCueGraph.WaveWindow>();
            Check(replay.TryWaveWindows("effect", 0, 2, 0, 3, Query, windows) && windows.Count == 1 &&
                windows[0].Offset.IsEqualApprox(new Vector3(.5f, 2, 3)) && windows[0].Tint is { } tint && Math.Abs(tint.R - .5f) < .0001f,
                "Live and baked overlap evaluation use the same dynamic tuple values");
            using var math = childNodes["math"].AsGodotDictionary();
            math["b"] = .2;
            Check(ResourceSaver.Save(asset, path) == Error.Ok && !ParticleCueGraph.HasCurrentBake(graph) &&
                Valid(ParticleCueGraph.Compile(graph), 1.2, 1), "Linked data edit invalidates bake and updates consumers");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private void VerifyEventTupleArithmetic()
    {
        using var nodes = new Settings
        {
            ["event"] = new Settings { ["kind"] = 6, ["event_kind"] = "impact" },
            ["energy"] = new Settings { ["kind"] = ParticleCueGraph.EventValueKind, ["event_metric"] = 1 },
            ["a"] = new Settings { ["kind"] = ParticleCueGraph.EventVectorKind, ["b"] = .4, ["c"] = .1 },
            ["b"] = new Settings { ["kind"] = ParticleCueGraph.EventVectorKind, ["b"] = 1.0 },
            ["cross"] = new Settings { ["kind"] = ParticleCueGraph.EventVectorMathKind, ["operation"] = 4 },
            ["scale"] = new Settings { ["kind"] = ParticleCueGraph.EventVectorMathKind, ["operation"] = 6 },
            ["length"] = new Settings { ["kind"] = ParticleCueGraph.EventVectorMeasureKind },
            ["cold"] = new Settings { ["kind"] = ParticleCueGraph.EventColorKind, ["a"] = 0.0, ["b"] = 0.0, ["c"] = 1.0, ["d"] = .5 },
            ["hot"] = new Settings { ["kind"] = ParticleCueGraph.EventColorKind, ["a"] = 2.0, ["b"] = 1.0, ["c"] = 0.0, ["d"] = 1.0 },
            ["mix"] = new Settings { ["kind"] = ParticleCueGraph.EventColorMathKind },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "effect", ["seconds"] = .2 }
        };
        var edges = new List<ParticleCueGraph.Edge>
        {
            new("event",0,"emit",0), new("energy",0,"a",0), new("a",0,"cross",0), new("b",0,"cross",1),
            new("cross",0,"scale",0), new("energy",0,"scale",2), new("scale",0,"length",0),
            new("length",0,"emit",10), new("scale",0,"emit",11),
            new("cold",0,"mix",0), new("hot",0,"mix",1), new("energy",0,"mix",2), new("mix",0,"emit",12)
        };
        var accepted = new List<ParticleCueGraph.Edge>();
        bool valid = true;
        foreach (var edge in edges) { valid &= ParticleCueGraph.CanConnect(nodes, accepted, edge); accepted.Add(edge); }
        Check(valid && !ParticleCueGraph.CanConnect(nodes, accepted, new("mix",0,"length",1)) &&
            ParticleCueGraph.OutputType(ParticleCueGraph.EventVectorMathKind, 1) == 0 &&
            ParticleCueGraph.OutputType(ParticleCueGraph.EventRandomNumberKind, 1) == 0,
            "Per-event tuple arithmetic exposes only matching typed ports");
        using var graph = new Settings { ["nodes"] = nodes };
        ParticleEventGraphAsset.WriteEdges(graph, edges);
        var events = new[] { new ParticleCueGraph.SceneCue(1,Vector3.Zero,.25), new ParticleCueGraph.SceneCue(2,Vector3.Zero,.75) };
        IReadOnlyList<ParticleCueGraph.SceneCue> Query(ParticleCueGraph.SceneQuery q) =>
            events.Where(x=>x.Time>=q.Earliest && x.Time<=q.Latest).ToArray();
        (float Amount, Vector3 Offset, Color Tint)? Sample(ParticleCueGraph plan, int i)
        {
            if (!plan.TryWindow("effect", i+1.1, 0, Query, out _, out _, out _, out var amount,
                out var offset, out var tint, out _) || offset is not { } o || tint is not { } c) return null;
            return (amount,o,c);
        }
        var live = ParticleCueGraph.Compile(graph);
        var samples = new[] { Sample(live,0), Sample(live,1) };
        bool correct = true;
        for (int i=0;i<samples.Length;i++)
        {
            float f = (float)events[i].Energy;
            var expected = new Vector3(-.1f*f,0,f*f);
            correct &= samples[i] is { } s && s.Offset.IsEqualApprox(expected) &&
                Math.Abs(s.Amount-expected.Length())<.0001f && Math.Abs(s.Tint.R-2*f)<.0001f &&
                Math.Abs(s.Tint.G-f)<.0001f && Math.Abs(s.Tint.B-(1-f))<.0001f &&
                Math.Abs(s.Tint.A-(.5f+.5f*f))<.0001f;
        }
        Check(correct, "Cross product, event-driven scale, length, and HDR RGBA mix use each impact's data");
        using var bake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = bake;
        var replay = ParticleCueGraph.Compile(graph);
        Check(ParticleCueGraph.HasCurrentBake(graph) && samples[0].HasValue && samples[1].HasValue &&
            samples[1]==Sample(replay,1) && samples[0]==Sample(replay,0), "Typed tuple arithmetic survives baked reverse seeking");
        using var mix = nodes["mix"].AsGodotDictionary();
        mix["operation"] = 1;
        var changed = Sample(ParticleCueGraph.Compile(graph),0);
        Check(!ParticleCueGraph.HasCurrentBake(graph) && changed.HasValue && changed.Value.Tint.R==0 &&
            changed.Value.Tint.G==0 && changed.Value.Tint.B==0 && Math.Abs(changed.Value.Tint.A-.5f)<.0001f,
            "Editing a color operation invalidates the bake");
        ParticleCueGraph.EventTupleProgram Tuple(float x,float y,float z) =>
            ParticleCueGraph.EventTupleProgram.Create(new[] { ParticleCueGraph.EventNumberProgram.Constant(x),
                ParticleCueGraph.EventNumberProgram.Constant(y), ParticleCueGraph.EventNumberProgram.Constant(z) })!;
        var right = Tuple(1,0,0);
        var up = Tuple(0,1,0);
        var zero = Tuple(0,0,0);
        var angle = ParticleCueGraph.EventTupleProgram.MeasureVector(right,up,5);
        var invalidAngle = ParticleCueGraph.EventTupleProgram.MeasureVector(right,zero,5);
        var normal = ParticleCueGraph.EventTupleProgram.VectorMath(zero,null,null,5);
        var reflection = ParticleCueGraph.EventTupleProgram.VectorMath(Tuple(1,-2,3),up,null,10);
        Check(angle != null && Math.Abs(angle.Evaluate(0,0,null)-90)<.0001 &&
            invalidAngle != null && double.IsNaN(invalidAngle.Evaluate(0,0,null)) &&
            normal != null && normal.VectorAt(0,0,null)==null &&
            reflection?.VectorAt(0,0,null) is { } reflected && reflected.IsEqualApprox(new Vector3(1,2,3)),
            "Vector measurement and reflection handle perpendicular, zero-length and signed inputs safely");
    }

    private void VerifyMaterialEventRouting()
    {
        using var clip = new ActorClip { start_time = 0, duration = 6, playback_speed = 1 };
        using var events = new Godot.Collections.Array();
        void Add(double time, string id, string name, int family, int surface, bool includeMetadata = true)
        {
            using var record = new Settings { ["time"] = time, ["point"] = Vector3.Right * (float)time,
                ["energy"] = 3.0, ["type"] = "impact", ["source_actor"] = "target", ["id"] = time.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            if (includeMetadata)
            {
                record["material_id"] = id;
                record["material_name"] = name;
                record["material_family"] = family;
                record["material_surface"] = surface;
            }
            events.Add(record);
        }
        Add(1, "steel", "Steel", 2, 3);
        Add(2, "wood", "Wood", 3, 3);
        Add(2.5, "", "", 0, -1, false);
        Add(3, "steel", "Steel", 2, 1);
        Add(4, "steel", "Steel", 2, 3);
        using var sourceState = new Settings { ["destruction_events"] = events };
        using var states = new Settings { ["target"] = sourceState };
        IReadOnlyList<ParticleCueGraph.SceneCue> Query(ParticleCueGraph.SceneQuery q) =>
            TimelineEditorOperations.DestructionCues(states, clip, 5, q.Source, q);
        using var nodes = new Settings
        {
            ["event"] = new Settings { ["kind"] = 6, ["source_actor"] = "target", ["event_kind"] = "impact" },
            ["metal"] = new Settings { ["kind"] = ParticleCueGraph.MaterialGateKind, ["material_family"] = 2 },
            ["surface"] = new Settings { ["kind"] = ParticleCueGraph.MaterialGateKind, ["material_surface"] = 3, ["material_name"] = "steel" },
            ["first"] = new Settings { ["kind"] = ParticleCueGraph.OnceKind },
            ["family"] = new Settings { ["kind"] = ParticleCueGraph.EventValueKind, ["event_metric"] = 21 },
            ["amount"] = new Settings { ["kind"] = ParticleCueGraph.EventMathKind, ["operation"] = 2, ["b"] = .25 },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "all", ["seconds"] = 3.0 },
            ["once"] = new Settings { ["kind"] = 3, ["emitter"] = "first", ["seconds"] = 5.0 }
        };
        var edges = new List<ParticleCueGraph.Edge>
        {
            new("event",0,"metal",0), new("metal",0,"surface",0), new("surface",0,"emit",0),
            new("surface",0,"first",0), new("first",0,"once",0),
            new("family",0,"amount",0), new("amount",0,"emit",10)
        };
        var accepted = new List<ParticleCueGraph.Edge>();
        bool valid = true;
        foreach (var edge in edges) { valid &= ParticleCueGraph.CanConnect(nodes, accepted, edge); accepted.Add(edge); }
        Check(valid && ParticleCueGraph.OutputType(ParticleCueGraph.MaterialGateKind, 1)==0,
            "Material event gate has event-only typed ports");
        using var graph = new Settings { ["nodes"] = nodes };
        ParticleEventGraphAsset.WriteEdges(graph, edges);
        bool At(ParticleCueGraph plan, string id, double time, double start, float amount) =>
            plan.TryWindow(id,time,0,Query,out var actual,out _,out _,out var level) &&
            Math.Abs(actual-start)<1e-7 && Math.Abs(level-amount)<1e-6;
        bool Windows(ParticleCueGraph plan)
        {
            var waves = new List<ParticleCueGraph.WaveWindow>();
            return plan.TryWaveWindows("all",0,4.5,0,3,Query,waves) && waves.Count==2 &&
                Math.Abs(waves[0].Start-1)<1e-7 && Math.Abs(waves[1].Start-4)<1e-7 &&
                waves.All(w=>Math.Abs(w.Amount-.5f)<1e-6);
        }
        var live = ParticleCueGraph.Compile(graph);
        Check(At(live,"all",3.2,1,.5f) && At(live,"all",4.2,4,.5f) && Windows(live),
            "Material family/name and surface filters preserve an earlier accepted impact, exclude missing data and drive event math");
        Check(At(live,"first",4.2,1,1), "Stateful Once counts matching material events");
        var filter = new ParticleCueGraph.MaterialFilter("steel","",2,3);
        var latest = Query(new ParticleCueGraph.SceneQuery(new ParticleCueGraph.Source("target","impact",0,true,Material:filter),0,3.5,true));
        Check(latest.Count==1 && latest[0].Time==1 && latest[0].Info?.Material?.Name=="Steel",
            "Scene event provider filters recorded material metadata before latest-only selection");
        using var baked = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = baked;
        var replay = ParticleCueGraph.Compile(graph);
        Check(ParticleCueGraph.HasCurrentBake(graph) && At(replay,"all",4.2,4,.5f) &&
            At(replay,"all",3.2,1,.5f) && At(replay,"first",4.2,1,1) && Windows(replay),
            "Material gates, metadata calculations and stateful routing survive baked reverse seeks");
        using var surface = nodes["surface"].AsGodotDictionary();
        surface["material_family"] = 3;
        Check(!ParticleCueGraph.HasCurrentBake(graph) && ParticleCueGraph.Compile(graph).TryWindow("all",4.2,0,Query,out _,out _,out _,out var suppressed) && suppressed==0,
            "Contradictory chained material filters suppress the route and invalidate its bake");
        using var metadata = new Settings { ["material_name"] = "Steel", ["vfx_family"] = 0 };
        Check(DestructionVfxOperations.MaterialFamily(metadata)==2 &&
            ParticleCueGraph.SceneMaterial.FromRecord(new Settings())==null,
            "Recorded metadata uses the debris recipe family and does not invent a missing material");
    }

    private void VerifyEventSelection()
    {
        var yes = ParticleCueGraph.EventNumberProgram.Constant(1);
        var no = ParticleCueGraph.EventNumberProgram.Constant(0);
        var missing = ParticleCueGraph.EventNumberProgram.Missing;
        var selected = ParticleCueGraph.EventNumberProgram.Choose(yes, ParticleCueGraph.EventNumberProgram.Constant(.75), missing);
        var reverse = ParticleCueGraph.EventNumberProgram.Choose(no, missing, ParticleCueGraph.EventNumberProgram.Constant(.25));
        var invalid = ParticleCueGraph.EventNumberProgram.Choose(missing, yes, no);
        Check(selected?.Evaluate(0,0,null)==.75 && reverse?.Evaluate(0,0,null)==.25 &&
            invalid != null && double.IsNaN(invalid.Evaluate(0,0,null)),
            "Event selection ignores a missing unselected branch but preserves a missing condition");
        var code = selected!.ToData();
        code[^1] = 9999;
        Check(ParticleCueGraph.EventNumberProgram.Read(code)==null, "Baked select rejects invalid third register");

        using var gradient = new Gradient();
        gradient.SetColor(0, new Color(0,0,0,.5f));
        gradient.SetColor(1, new Color(2,1,0,1));
        using var nodes = new Settings
        {
            ["event"] = new Settings { ["kind"] = 6, ["event_kind"] = "impact" },
            ["energy"] = new Settings { ["kind"] = ParticleCueGraph.EventValueKind, ["event_metric"] = 1 },
            ["test"] = new Settings { ["kind"] = ParticleCueGraph.EventMathKind, ["operation"] = 29, ["b"] = .5 },
            ["amount"] = new Settings { ["kind"] = ParticleCueGraph.EventSelectNumberKind, ["a"] = .75, ["b"] = .25 },
            ["offset"] = new Settings { ["kind"] = ParticleCueGraph.CombineVectorKind, ["a"] = 2.0 },
            ["convert"] = new Settings { ["kind"] = ParticleCueGraph.StaticToEventVectorKind },
            ["origin"] = new Settings { ["kind"] = ParticleCueGraph.EventVectorKind },
            ["vector"] = new Settings { ["kind"] = ParticleCueGraph.EventSelectVectorKind },
            ["gradient"] = new Settings { ["kind"] = ParticleCueGraph.EventGradientKind, ["gradient"] = gradient },
            ["static"] = new Settings { ["kind"] = ParticleCueGraph.ColorKind, ["color"] = new Color(0,0,1,1) },
            ["color"] = new Settings { ["kind"] = ParticleCueGraph.StaticToEventColorKind },
            ["tint"] = new Settings { ["kind"] = ParticleCueGraph.EventSelectColorKind },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "effect", ["seconds"] = .2 }
        };
        var edges = new List<ParticleCueGraph.Edge>
        {
            new("event",0,"emit",0), new("energy",0,"test",0), new("test",0,"amount",0),
            new("offset",0,"convert",0), new("test",0,"vector",0), new("convert",0,"vector",1),
            new("origin",0,"vector",2), new("amount",0,"gradient",0), new("static",0,"color",0),
            new("test",0,"tint",0), new("gradient",0,"tint",1), new("color",0,"tint",2),
            new("amount",0,"emit",10), new("vector",0,"emit",11), new("tint",0,"emit",12)
        };
        var accepted = new List<ParticleCueGraph.Edge>();
        bool valid = true;
        foreach (var edge in edges) { valid &= ParticleCueGraph.CanConnect(nodes, accepted, edge); accepted.Add(edge); }
        Check(valid && ParticleCueGraph.OutputType(ParticleCueGraph.EventSelectColorKind,1)==0,
            "Event selects, conversions and gradient ports connect with their declared types");
        using var graph = new Settings { ["nodes"] = nodes };
        ParticleEventGraphAsset.WriteEdges(graph, edges);
        var events = new[] { new ParticleCueGraph.SceneCue(1,Vector3.Zero,.25), new ParticleCueGraph.SceneCue(2,Vector3.Zero,.75) };
        IReadOnlyList<ParticleCueGraph.SceneCue> Query(ParticleCueGraph.SceneQuery q) =>
            events.Where(x=>x.Time>=q.Earliest && x.Time<=q.Latest).ToArray();
        (float Amount, Vector3 Offset, Color Tint)? Sample(ParticleCueGraph plan, int i)
        {
            if (!plan.TryWindow("effect", i+1.1, 0, Query, out _, out _, out _, out var amount,
                out var offset, out var tint, out _) || offset is not { } o || tint is not { } c) return null;
            return (amount,o,c);
        }
        var live = ParticleCueGraph.Compile(graph);
        var low = Sample(live,0);
        var high = Sample(live,1);
        Check(low is { } l && high is { } h && Math.Abs(l.Amount-.25)<.0001 &&
            l.Offset.IsEqualApprox(Vector3.Zero) && l.Tint.B>.99f && Math.Abs(h.Amount-.75)<.0001 &&
            h.Offset.IsEqualApprox(new Vector3(2,0,0)) && Math.Abs(h.Tint.R-1.5)<.001 &&
            Math.Abs(h.Tint.G-.75)<.001 && Math.Abs(h.Tint.A-.875)<.001,
            "Distinct impacts choose numbers, converted vectors, static colors and HDR event gradients");
        using var bake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = bake;
        var replay = ParticleCueGraph.Compile(graph);
        Check(ParticleCueGraph.HasCurrentBake(graph) && low.HasValue && high.HasValue &&
            high==Sample(replay,1) && low==Sample(replay,0), "Nested select registers and gradient tables survive baked reverse seeking");
        gradient.SetColor(1, new Color(0,1,1,1));
        Check(!ParticleCueGraph.HasCurrentBake(graph) && Sample(ParticleCueGraph.Compile(graph),1) is { } edited &&
            edited.Tint.R<.001 && Math.Abs(edited.Tint.B-.75)<.001, "Editing an event gradient invalidates the bake");
    }

    private void VerifyDynamicRandomRanges()
    {
        using var nodes = new Settings
        {
            ["event"] = new Settings { ["kind"] = 6, ["event_kind"] = "impact" },
            ["energy"] = new Settings { ["kind"] = ParticleCueGraph.EventValueKind, ["event_metric"] = 1 },
            ["number"] = new Settings { ["kind"] = ParticleCueGraph.EventRandomNumberKind, ["random_max"] = .8, ["levels"] = 2, ["seed"] = 73 },
            ["first"] = new Settings { ["kind"] = ParticleCueGraph.EventVectorKind, ["b"] = 2.0, ["c"] = 4.0 },
            ["last"] = new Settings { ["kind"] = ParticleCueGraph.EventVectorKind, ["a"] = 1.0, ["b"] = 3.0, ["c"] = 5.0 },
            ["vector"] = new Settings { ["kind"] = ParticleCueGraph.EventRandomVectorKind, ["independent_channels"] = false, ["seed"] = 21 },
            ["color"] = new Settings { ["kind"] = ParticleCueGraph.EventRandomColorKind,
                ["color_a"] = new Color(0,0,0,.5f), ["color_b"] = new Color(1,1,1,1), ["levels"] = 4, ["seed"] = 9 },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "effect", ["seconds"] = .2 }
        };
        var edges = new List<ParticleCueGraph.Edge>
        {
            new("event",0,"emit",0), new("energy",0,"number",0), new("number",0,"emit",10),
            new("energy",0,"first",0), new("first",0,"vector",0), new("last",0,"vector",1),
            new("vector",0,"emit",11), new("color",0,"emit",12)
        };
        var accepted = new List<ParticleCueGraph.Edge>();
        bool valid = true;
        foreach (var edge in edges) { valid &= ParticleCueGraph.CanConnect(nodes, accepted, edge); accepted.Add(edge); }
        Check(valid && !ParticleCueGraph.CanConnect(nodes,accepted,new("color",0,"vector",0)),
            "Dynamic random range ports accept matching per-event data and reject incompatible types");
        using var graph = new Settings { ["nodes"] = nodes };
        ParticleEventGraphAsset.WriteEdges(graph, edges);
        var events = Enumerable.Range(0, 24).Select(i => new ParticleCueGraph.SceneCue(i + 1, Vector3.Zero, .2 + i * .01)).ToArray();
        IReadOnlyList<ParticleCueGraph.SceneCue> Query(ParticleCueGraph.SceneQuery q) =>
            events.Where(x => x.Time >= q.Earliest && x.Time <= q.Latest).ToArray();
        (float Amount, Vector3 Offset, Color Tint)? Sample(ParticleCueGraph plan, int i)
        {
            if (!plan.TryWindow("effect", i + 1.1, 0, Query, out _, out _, out _, out var amount,
                out var offset, out var tint, out _) || offset is not { } o || tint is not { } c) return null;
            return (amount,o,c);
        }
        var live = ParticleCueGraph.Compile(graph);
        var samples = Enumerable.Range(0,events.Length).Select(i=>Sample(live,i)).ToArray();
        bool ranges = true, low = false, high = false;
        for (int i=0;i<samples.Length;i++)
        {
            if (samples[i] is not { } s) { ranges=false; continue; }
            float first = (float)events[i].Energy;
            bool a = Math.Abs(s.Amount-first)<.0001f, b = Math.Abs(s.Amount-.8f)<.0001f;
            low |= a; high |= b; ranges &= a || b;
            float fraction = s.Offset.Y-2;
            ranges &= fraction>=0 && fraction<=1 && Math.Abs(s.Offset.Z-4-fraction)<.0001f &&
                Math.Abs(s.Offset.X-(first+(1-first)*fraction))<.0001f;
            float channel = s.Tint.R*3;
            ranges &= Math.Abs(channel-MathF.Round(channel))<.0001f && s.Tint.R==s.Tint.G && s.Tint.G==s.Tint.B &&
                Math.Abs(s.Tint.A-(.5f+.5f*s.Tint.R))<.0001f;
        }
        Check(ranges && low && high, "Random number and tuple endpoints follow event payloads, quantization and shared factors");
        using var bake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = bake;
        var replay = ParticleCueGraph.Compile(graph);
        Check(ParticleCueGraph.HasCurrentBake(graph) && Enumerable.Range(0,events.Length).Reverse()
            .All(i=>samples[i].HasValue && samples[i]==Sample(replay,i)), "Dynamic ranges replay exactly after baked reverse seeks");
        using var vector = nodes["vector"].AsGodotDictionary();
        vector["independent_channels"] = true;
        var independent = ParticleCueGraph.Compile(graph);
        Check(!ParticleCueGraph.HasCurrentBake(graph) && Enumerable.Range(0,events.Length).Any(i=>
            Sample(independent,i) is { } s && Math.Abs(s.Offset.Y-2-(s.Offset.Z-4))>.001f),
            "Independent vector components use distinct streams and invalidate the old bake");
        using var color = nodes["color"].AsGodotDictionary();
        color["seed"] = 101;
        var reseeded = ParticleCueGraph.Compile(graph);
        Check(Enumerable.Range(0,events.Length).Any(i=>Sample(independent,i)?.Tint != Sample(reseeded,i)?.Tint),
            "Changing a color seed changes its own per-event stream");
        var absent = ParticleCueGraph.EventNumberProgram.RandomBetween(ParticleCueGraph.EventNumberProgram.Missing,
            ParticleCueGraph.EventNumberProgram.Constant(1), 10, 4);
        Check(absent != null && double.IsNaN(absent.Evaluate(1,0,null)),
            "Random ranges preserve missing endpoint data instead of inventing a value");
    }

    private void VerifyGraphResources()
    {
        const string path = "user://vfx_resource_reference.res";
        using var childNodes = new Settings
        {
            ["in"] = new Settings { ["kind"] = ParticleCueGraph.GraphInputKind },
            ["out"] = new Settings { ["kind"] = ParticleCueGraph.GraphOutputKind }
        };
        using var child = new Settings { ["nodes"] = childNodes };
        ParticleEventGraphAsset.WriteEdges(child, new List<ParticleCueGraph.Edge> { new("in", 0, "out", 0) });
        using var asset = new ParticleEventGraphAsset { graph_id = "resource-fixture", graph = child };
        Check(ResourceSaver.Save(asset, path) == Error.Ok, "VFX graph resource saves");
        try
        {
            using var nodes = new Settings
            {
                ["start"] = new Settings { ["kind"] = 0 },
                ["reference"] = new Settings { ["kind"] = ParticleCueGraph.GraphResourceReferenceKind, ["resource_path"] = path },
                ["relay"] = new Settings { ["kind"] = ParticleCueGraph.ResourceRerouteKind },
                ["call"] = new Settings { ["kind"] = ParticleCueGraph.LinkedGraphKind, ["graph_path"] = "user://missing_vfx_resource.res" },
                ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "effect" }
            };
            var edges = new List<ParticleCueGraph.Edge>
            {
                new("reference", 0, "relay", 0), new("relay", 0, "call", 15),
                new("start", 0, "call", 0), new("call", 0, "emit", 0)
            };
            using var graph = new Settings { ["nodes"] = nodes };
            ParticleEventGraphAsset.WriteEdges(graph, edges);
            bool Valid() => ParticleCueGraph.Compile(graph).TryWindow("effect", .1, 0, null, out var at, out _, out _, out var amount) &&
                Math.Abs(at) < .0001 && amount > .99f;
            Check(ParticleLinkedSubgraph.Acyclic(graph) && Valid(), "Typed resource overrides the missing authored graph");
            Check(!ParticleLinkedSubgraph.Acyclic(graph, path), "Resource wires participate in linked graph cycle validation");
            using var baked = ParticleCueGraph.Bake(graph);
            graph[ParticleCueGraph.BakeProperty] = baked;
            Check(ParticleCueGraph.HasCurrentBake(graph) && Valid(), "Resource-linked graph survives baking");
            using var reference = nodes["reference"].AsGodotDictionary();
            reference["resource_path"] = "";
            Check(!ParticleCueGraph.HasCurrentBake(graph) && !Valid(), "Missing wired resource disables its call and invalidates the bake");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private void VerifyReferenceTransforms()
    {
        using var nodes = new Settings
        {
            ["actor"] = new Settings { ["kind"] = ParticleCueGraph.ActorReferenceKind, ["source_actor"] = "impact-source" },
            ["relay"] = new Settings { ["kind"] = ParticleCueGraph.ActorRerouteKind },
            ["target"] = new Settings { ["kind"] = ParticleCueGraph.EmitterReferenceKind, ["emitter"] = "effect" },
            ["parent"] = new Settings { ["kind"] = ParticleCueGraph.EmitterReferenceKind, ["emitter"] = "parent" },
            ["event"] = new Settings { ["kind"] = 6, ["event_kind"] = "impact" },
            ["energy"] = new Settings { ["kind"] = ParticleCueGraph.EventValueKind, ["event_metric"] = 1 },
            ["vector"] = new Settings { ["kind"] = ParticleCueGraph.EventVectorKind, ["b"] = 2.0 },
            ["transform"] = new Settings { ["kind"] = ParticleCueGraph.ComposeTransformKind, ["translate_x"] = 3.0,
                ["rotation_z"] = 90.0, ["scale_x"] = 2.0 },
            ["apply"] = new Settings { ["kind"] = ParticleCueGraph.TransformEventVectorKind },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "fallback", ["seconds"] = 1.0 },
            ["native"] = new Settings { ["kind"] = ParticleCueGraph.NativeSubEmitterKind }
        };
        var edges = new List<ParticleCueGraph.Edge>
        {
            new("actor", 0, "relay", 0), new("relay", 0, "event", 0), new("target", 0, "emit", 14),
            new("event", 0, "emit", 0), new("energy", 0, "vector", 0), new("vector", 0, "apply", 0),
            new("transform", 0, "apply", 1), new("apply", 0, "emit", 11),
            new("parent", 0, "native", 0), new("target", 0, "native", 1)
        };
        var accepted = new List<ParticleCueGraph.Edge>();
        foreach (var edge in edges)
        {
            Check(ParticleCueGraph.CanConnect(nodes, accepted, edge), "Reference / event-transform typed wire validates");
            accepted.Add(edge);
        }
        Check(!ParticleCueGraph.CanConnect(nodes, [], new("actor", 0, "emit", 14)), "Actor references cannot target emitter ports");
        using var graph = new Settings { ["nodes"] = nodes };
        ParticleEventGraphAsset.WriteEdges(graph, edges);
        var links = ParticleCueGraph.NativeLinks(graph);
        Check(links.Length == 1 && links[0].Source == "parent" && links[0].Target == "effect",
            "Native and CPU secondary routes resolve typed emitter references");
        IReadOnlyList<ParticleCueGraph.SceneCue> Query(ParticleCueGraph.SceneQuery query) =>
            query.Source.Actor == "impact-source" && query.Earliest <= 1 && query.Latest >= 1 ?
                new[] { new ParticleCueGraph.SceneCue(1, Vector3.Zero, 2) } : Array.Empty<ParticleCueGraph.SceneCue>();
        bool Valid(ParticleCueGraph plan) => plan.TryWindow("effect", 1.2, 0, Query, out _, out _, out _, out _, out var offset, out _, out _) &&
            offset is { } value && value.DistanceTo(new Vector3(1, 4, 0)) < .001f;
        Check(Valid(ParticleCueGraph.Compile(graph)), "Event position uses typed source, destination, translation, rotation and scale");
        using var baked = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = baked;
        Check(ParticleCueGraph.HasCurrentBake(graph) && Valid(ParticleCueGraph.Compile(graph)), "Reference and transformed vector bytecode survive baking");
        using var actorRef = nodes["actor"].AsGodotDictionary();
        actorRef["source_actor"] = "";
        Check(!ParticleCueGraph.HasCurrentBake(graph) && !Valid(ParticleCueGraph.Compile(graph)),
            "Cleared actor reference invalidates bake and does not match a different source");
    }

    private void VerifyStateGates()
    {
        using var nodes = new Settings
        {
            ["a"] = new Settings { ["kind"] = 6, ["source_actor"] = "A", ["event_kind"] = "impact" },
            ["b"] = new Settings { ["kind"] = 6, ["source_actor"] = "B", ["event_kind"] = "impact" },
            ["merge"] = new Settings { ["kind"] = ParticleCueGraph.MergeEventsKind },
            ["once"] = new Settings { ["kind"] = ParticleCueGraph.OnceKind },
            ["cool"] = new Settings { ["kind"] = ParticleCueGraph.CooldownKind, ["seconds"] = .5 },
            ["counter"] = new Settings { ["kind"] = ParticleCueGraph.CounterKind, ["count"] = 5 },
            ["limit"] = new Settings { ["kind"] = ParticleCueGraph.RateLimitKind, ["seconds"] = .5, ["count"] = 2 },
            ["repeat"] = new Settings { ["kind"] = 2, ["count"] = 3, ["seconds"] = .1 },
            ["delay"] = new Settings { ["kind"] = 1, ["seconds"] = .5 },
            ["once_emit"] = new Settings { ["kind"] = 3, ["emitter"] = "once", ["seconds"] = .15 },
            ["cool_emit"] = new Settings { ["kind"] = 3, ["emitter"] = "cool", ["seconds"] = .15 },
            ["counter_emit"] = new Settings { ["kind"] = 3, ["emitter"] = "counter", ["seconds"] = .15 },
            ["limit_emit"] = new Settings { ["kind"] = 3, ["emitter"] = "limit", ["seconds"] = .15 }
        };
        var edges = new List<ParticleCueGraph.Edge>
        {
            new("a", 0, "merge", 0), new("b", 0, "merge", 1),
            new("merge", 0, "once", 0), new("merge", 0, "cool", 0),
            new("merge", 0, "counter", 0), new("merge", 0, "limit", 0),
            new("once", 0, "repeat", 0), new("repeat", 0, "delay", 0), new("delay", 0, "once_emit", 0),
            new("cool", 0, "cool_emit", 0), new("counter", 0, "counter_emit", 0), new("limit", 0, "limit_emit", 0)
        };
        var accepted = new List<ParticleCueGraph.Edge>();
        foreach (var edge in edges)
        {
            Check(ParticleCueGraph.CanConnect(nodes, accepted, edge), "State gate event port validates");
            accepted.Add(edge);
        }
        using var graph = new Settings { ["nodes"] = nodes };
        ParticleEventGraphAsset.WriteEdges(graph, edges);
        double[] a = [2.2, .3, 1.3, .2, 2.1, 1.0, .2], b = [2.0, 1.2, .25, .8];
        IReadOnlyList<ParticleCueGraph.SceneCue> Query(ParticleCueGraph.SceneQuery query) =>
            (query.Source.Actor == "A" ? a : b).Where(at => at >= query.Earliest && at <= query.Latest)
            .Select(at => new ParticleCueGraph.SceneCue(at, Vector3.Zero, 1, Info: new ParticleCueGraph.SceneEventInfo(
                at.ToString("R", System.Globalization.CultureInfo.InvariantCulture), query.Source.Actor, "", "impact", null))).ToArray();
        bool Sequence(ParticleCueGraph plan, string id, params double[] times)
        {
            var windows = new List<ParticleCueGraph.WaveWindow>();
            return plan.TryWaveWindows(id, -.01, 3, 0, 3, Query, windows) && windows.Count == times.Length &&
                windows.Select(w => w.Start).Zip(times).All(pair => Math.Abs(pair.First - pair.Second) < 1e-8);
        }
        bool CounterAt(ParticleCueGraph plan, double at, double expected) =>
            plan.TryWindow("counter", at, 0, Query, out var start, out _, out _, out var amount, out _, out _, out _) &&
            amount > 0 && Math.Abs(start - expected) < 1e-8;
        bool All(ParticleCueGraph plan) => Sequence(plan, "once", .7, .8, .9) &&
            Sequence(plan, "cool", .2, .8, 1.3, 2) && Sequence(plan, "counter", 1, 2.2) &&
            Sequence(plan, "limit", .2, .25, .8, 1, 1.3, 2, 2.1) &&
            CounterAt(plan, 2.25, 2.2) && CounterAt(plan, 1.05, 1) && CounterAt(plan, 2.25, 2.2);
        var live = ParticleCueGraph.Compile(graph);
        Check(Sequence(live, "once", .7, .8, .9), "Once selects first merged event before downstream delay and repeat");
        Check(Sequence(live, "cool", .2, .8, 1.3, 2), "Cooldown considers all sources in chronological order");
        Check(Sequence(live, "counter", 1, 2.2), "Counter fires every fifth distinct merged event");
        Check(Sequence(live, "limit", .2, .25, .8, 1, 1.3, 2, 2.1), "Sliding rate limiter handles merged and duplicate arrivals");
        using var baked = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = baked;
        Check(ParticleCueGraph.HasCurrentBake(graph) && All(ParticleCueGraph.Compile(graph)),
            "State gate bake reproduces live sequences and reverse seeks");
        using var counter = nodes["counter"].AsGodotDictionary();
        counter["count"] = 3;
        Check(!ParticleCueGraph.HasCurrentBake(graph) && Sequence(ParticleCueGraph.Compile(graph), "counter", .3, 1.2, 2.1),
            "State gate configuration edits invalidate baked schedules");
    }

    private async void Run()
    {
        try
        {
            VerifyEventNumbers();
            VerifySeededEventNoise();
            VerifyWeightedEventChoice();
            VerifyEventPayloads();
            VerifyLatestTimelineKeyframe();
            VerifyEventCurves();
            VerifyLinkedRandomStreams();
            VerifyEventTuples();
            VerifyIntegerAndVector2Ports();
            VerifyEventReferences();
            VerifyDynamicRandomRanges();
            VerifyEventTupleArithmetic();
            VerifyEventSelection();
            VerifyMaterialEventRouting();
            VerifyGraphResources();
            VerifyReferenceTransforms();
            VerifyStateGates();
            VerifyCpuMotion();
            VerifyLinkedSurface();
            await VerifySpriteBake();
            VerifyAppearanceLinks();
            VerifyPresetDependencies();
            VerifyStackBakeManifest();
            VerifyUnifiedEventStackBake();
            VerifySecondaryRouteRepair();
            await VerifyGpuReplayBudget();
            await VerifyCpuAppearance();
            VerifyParticleRenderOrder();
            await VerifyParticleBlending();
            await VerifyCustomParticleMaterials();
            await VerifyRenderingStyles();
            foreach (bool canvas in new[] { false, true })
            {
                var view = new SubViewport { Size = new Vector2I(96, 96), OwnWorld3D = true, World2D = new World2D() };
                AddChild(view);
                using var data = new ActorData { id = "vfx_regression", type_id = canvas ? "particles_2d" : "particles_3d" };
                ActorRuntime owner = canvas ? new ActorUIRuntime { actor = data } : new ActorRuntime { actor = data };
                view.AddChild(owner);
                Node parent = owner is ActorUIRuntime ui ? ui.anchor : owner;
                var stack = new ParticleEmitterStack(owner);
                using var row = ParticleEmitterStack.NewEmitter(canvas, "Editable emitter");
                row["amount"] = 100;
                row["lifetime"] = 2.0;
                row["rate"] = 15.0;
                row["seed"] = 42;
                row["shape"] = 3;
                row["box_extents"] = new Vector3(1, 2, 3);
                row["velocity"] = 10.0;
                row["speed_randomness"] = .5;
                row["size_randomness"] = .25;
                row["lifetime_randomness"] = .3;
                row["emission_randomness"] = .4;
                row["gravity"] = Vector3.Zero;
                row["force"] = Vector3.Zero;
                row["physical_force"] = Vector3.Right * 8;
                row["mass"] = 2.0;
                row["angle_min"] = -20.0;
                row["angle_max"] = 40.0;
                row["spin_min"] = -60.0;
                row["spin_max"] = 90.0;
                row["radial_accel"] = -2.0;
                row["tangential_accel"] = 3.0;
                using var rows = new Settings { ["test"] = row };
                using var arrangement = new Settings { ["rows"] = rows, ["order"] = new[] { "test" } };
                using var values = new Settings { [ParticleEmitterStack.Property] = arrangement };
                stack.Update(values, .25);
                Node node = parent.GetChildren().Single(n => n.HasMeta("kiwi_particle_emitter_id"));
                var material = (ParticleProcessMaterial)node.Get("process_material").AsGodotObject();
                bool Equal(double a, double b) => Math.Abs(a - b) < .001;
                Check(Equal(node.Get("amount_ratio").AsSingle(), .3f) && node.Get("seed").AsUInt32() == 42 &&
                    Equal(node.Get("randomness").AsSingle(), .4f), $"{canvas}: independent rate, seed, timing variation");
                Check(material.EmissionBoxExtents.IsEqualApprox(new Vector3(1, 2, canvas ? 0 : 3)) &&
                    Equal(material.InitialVelocityMin, 5) && Equal(material.InitialVelocityMax, 10) &&
                    Equal(material.ScaleMin / material.ScaleMax, .75f) && Equal(material.LifetimeRandomness, .3f),
                    $"{canvas}: editable shape and per-particle variations");
                Check(material.Gravity.IsEqualApprox(Vector3.Right * 4) && Equal(material.AngleMin, -20) &&
                    Equal(material.AngleMax, 40) && Equal(material.AngularVelocityMin, -60) &&
                    Equal(material.AngularVelocityMax, 90) && Equal(material.RadialAccelMin, -2) &&
                    Equal(material.TangentialAccelMax, 3), $"{canvas}: force/mass, rotation and radial/tangential forces");
                row["shape"] = canvas ? 4 : 8;
                row["line_length"] = 6.0;
                stack.Update(values, .25);
                Check(material.EmissionBoxExtents.IsEqualApprox(Vector3.Right * 3),
                    $"{canvas}: line emission shape");
                if (!canvas)
                {
                    row["shape"] = 7;
                    row["ring_axis"] = Vector3.Up;
                    row["ring_height"] = 5.0;
                    stack.Update(values, .25);
                    Check(material.EmissionShape == ParticleProcessMaterial.EmissionShapeEnum.Ring &&
                        material.EmissionRingAxis.IsEqualApprox(Vector3.Up) && Equal(material.EmissionRingHeight, 5),
                        "Cylinder shape uses native ring volume with authored axis and height");
                }
                row["velocity"] = double.NaN;
                row["gravity"] = new Vector3(float.NaN, 0, 0);
                row["direction"] = new Vector3(float.NaN, 0, 0);
                row["size"] = double.PositiveInfinity;
                row["mass"] = 0.0;
                row["lifetime"] = double.NaN;
                row["color"] = new Color(float.NaN, 1, 1, 1);
                stack.Update(values, .25);
                Check(material.Gravity.IsFinite() && material.Direction.IsFinite() &&
                    float.IsFinite(material.InitialVelocityMax) && float.IsFinite(material.ScaleMax) &&
                    double.IsFinite(node.Get("lifetime").AsDouble()) && float.IsFinite(material.Color.R),
                    $"{canvas}: malformed imported or keyframed numeric settings remain finite");
                row["burst"] = true;
                row["lifetime"] = .2;
                row["rate"] = 0.0;
                stack.Update(values, .25);
                Check(Equal(node.Get("amount_ratio").AsSingle(), 1), $"{canvas}: burst count is independent of continuous rate");
                stack.Seek(4, false);
                Check(!node.Get("visible").AsBool(), $"{canvas}: expired one-shot remains hidden on far seek");
                stack.Seek(.1, false, true);
                Check(node.Get("visible").AsBool(), $"{canvas}: rewinding reactivates burst");
                // Overlapping bursts preserve prior pulses rather than restarting
                // a single native node every time a repeat fires.
                row["overlap_bursts"] = true;
                row["lifetime"] = .5;
                row["amount"] = 8;
                using (var burstNodes = new Settings
                {
                    ["start"] = new Settings { ["kind"] = 0 },
                    ["repeat"] = new Settings { ["kind"] = 2, ["seconds"] = .1, ["count"] = 8 },
                    ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "test", ["seconds"] = .04 }
                })
                using (var burstEdges = new Godot.Collections.Array
                {
                    new ParticleCueGraph.Edge("start", 0, "repeat", 0).ToData(),
                    new ParticleCueGraph.Edge("repeat", 0, "emit", 0).ToData()
                })
                using (var burstGraph = new Settings { ["nodes"] = burstNodes, ["edges"] = burstEdges })
                {
                    arrangement["graph"] = burstGraph;
                    stack.Update(values, .45); stack.Seek(.45, false);
                    Node[] Extras() => parent.GetChildren().Where(n => n.GetMeta("kiwi_particle_burst_instance", "").AsString() == "test").ToArray();
                    var extra = Extras();
                    uint[] seeds = extra.Select(n => n.Get("seed").AsUInt32()).OrderBy(seed => seed).ToArray();
                    Check(extra.Length == 4 && extra.All(n => n.Get("visible").AsBool()) && seeds.Distinct().Count() == 4,
                        $"{canvas}: independent overlapping native pulses retain tails and stable distinct seeds");
                    stack.Update(values, .05); stack.Seek(.05, false);
                    Check(Extras().Length == 0, $"{canvas}: rewind removes bursts that have not occurred");
                    stack.Update(values, .45); stack.Seek(.45, false);
                    Check(Extras().Select(n => n.Get("seed").AsUInt32()).OrderBy(seed => seed).SequenceEqual(seeds),
                        $"{canvas}: overlapping burst identities reconstruct after rewind");
                    arrangement.Remove("graph");
                    row["overlap_bursts"] = false;
                    stack.Update(values, .25); stack.Seek(.25, false);
                    Check(Extras().Length == 0, $"{canvas}: removing graph routes releases all pooled nodes");
                }
                // All built-ins use the same editable stack; recipe indices remain stable.
                for (int index = 0; index < ParticleEffectRecipes.Titles.Length; index++)
                {
                    var recipe = ParticleEffectRecipes.Create(index, canvas);
                    Check(recipe.Length > 0 && recipe.Length <= ParticleEmitterStack.MaximumEmitters &&
                        recipe.All(r => r.ContainsKey("lifetime") && r.ContainsKey("amount") && r.ContainsKey("title")),
                        $"{canvas}: recipe {ParticleEffectRecipes.Titles[index]} has editable layers");
                    foreach (var item in recipe) item.Dispose();
                }
                // Switching backend replaces the GPU node with a single batched
                // CPU renderer. Its seek is independent of engine frame time.
                row["backend"] = 1;
                row["shape"] = 0;
                row["amount"] = 4;
                row["burst"] = true;
                row["lifetime"] = 1.0;
                row["velocity"] = 2.0;
                row["direction"] = Vector3.Right;
                row["gravity"] = Vector3.Zero;
                row["physical_force"] = Vector3.Zero;
                row["spread"] = 0.0;
                row["size"] = .1;
                row["trail"] = 1;
                row["trail_time"] = .5;
                row["collision"] = 0;
                stack.Update(values, .4);
                stack.Seek(.4, false);
                var cpuNode = parent.GetChildren().Single(n => n.HasMeta("kiwi_particle_emitter_id"));
                MultiMesh batched = cpuNode is MultiMeshInstance2D two ? two.Multimesh : ((MultiMeshInstance3D)cpuNode).Multimesh;
                Vector3 Position() => canvas
                    ? new Vector3(batched.GetInstanceTransform2D(0).Origin.X, batched.GetInstanceTransform2D(0).Origin.Y, 0)
                    : batched.GetInstanceTransform(0).Origin;
                Vector3 first = Position();
                stack.Update(values, .75); stack.Seek(.75, false);
                stack.Update(values, .4); stack.Seek(.4, false);
                Check(batched.VisibleInstanceCount > 0 && first.IsEqualApprox(Position()) && first.X > 0,
                    $"{canvas}: CPU backend uses batched geometry and reconstructs the same positions after rewind");
                row["radial_accel"] = 0.0;
                row["tangential_accel"] = 0.0;
                row["velocity"] = 0.0;
                row["wind_influence"] = 1.0;
                stack.Update(values, .4);
                Check(stack.UsesWind(), $"{canvas}: CPU emitters request weather wind");
                stack.ApplyWind(Vector3.Right * 4);
                stack.Seek(.4, false);
                Vector3 windy = Position();
                stack.ApplyWind(Vector3.Zero);
                stack.Seek(.4, false);
                Check(windy.X > .1f && Position().IsZeroApprox(), $"{canvas}: wind accelerates CPU particles and rewinds cleanly when removed");
                // Native graph routes also run on the CPU backend in both renderers.
                row["wind_influence"] = 0.0;
                row["velocity"] = 0.0;
                row["offset"] = Vector3.Right * 3;
                row["amount"] = 2;
                row["lifetime"] = .25;
                row["trail"] = 0;
                using var secondary = ParticleEmitterStack.NewEmitter(canvas, "Child");
                secondary["backend"] = 1;
                secondary["amount"] = 8;
                secondary["velocity"] = 0.0;
                secondary["gravity"] = Vector3.Zero;
                secondary["lifetime"] = 2.0;
                using var descendant = secondary.Duplicate(true);
                descendant["title"] = "Grandchild";
                rows["secondary"] = secondary; rows["descendant"] = descendant;
                arrangement["order"] = new[] { "test", "secondary", "descendant" };
                using var graphNodes = new Settings
                {
                    ["a"] = new Settings { ["kind"] = ParticleCueGraph.NativeSubEmitterKind, ["source_emitter"] = "test", ["emitter"] = "secondary", ["trigger"] = 2, ["count"] = 2 },
                    ["b"] = new Settings { ["kind"] = ParticleCueGraph.NativeSubEmitterKind, ["source_emitter"] = "secondary", ["emitter"] = "descendant", ["trigger"] = 4, ["count"] = 1 },
                    ["c"] = new Settings { ["kind"] = ParticleCueGraph.NativeSubEmitterKind, ["source_emitter"] = "descendant", ["emitter"] = "test", ["trigger"] = 4, ["count"] = 1 }
                };
                using var graph = new Settings { ["nodes"] = graphNodes };
                arrangement["graph"] = graph;
                stack.Update(values, .6); stack.Seek(.6, false);
                MultiMesh Batch(string id)
                {
                    var child = parent.GetChildren().Single(n => n.GetMeta("kiwi_particle_emitter_id", "").AsString() == id);
                    return child is MultiMeshInstance2D overlay ? overlay.Multimesh : ((MultiMeshInstance3D)child).Multimesh;
                }
                float X(MultiMesh batch) => canvas ? batch.GetInstanceTransform2D(0).Origin.X : batch.GetInstanceTransform(0).Origin.X;
                Check(Batch("secondary").VisibleInstanceCount == 4 && Batch("descendant").VisibleInstanceCount == 4 &&
                    Math.Abs(X(Batch("secondary")) - 3) < .001f && Math.Abs(X(Batch("descendant")) - 3) < .001f,
                    $"{canvas}: CPU graph chains spawn/death events even after parent particles have expired, rejecting a cycle");
                stack.Update(values, .1); stack.Seek(.1, false);
                Check(Batch("secondary").VisibleInstanceCount == 0 && Batch("descendant").VisibleInstanceCount == 0,
                    $"{canvas}: seeking before the parent death removes both generations");
                stack.Update(values, .6); stack.Seek(.6, false);
                Check(Batch("secondary").VisibleInstanceCount == 4 && Batch("descendant").VisibleInstanceCount == 4,
                    $"{canvas}: CPU secondary events replay without duplication");

                // CPU parent -> terminal native GPU burst in both renderers.
                graphNodes.Remove("b"); graphNodes.Remove("c");
                rows.Remove("descendant");
                arrangement["order"] = new[] { "test", "secondary" };
                secondary["backend"] = 0; secondary["burst"] = true;
                secondary["amount"] = 8; secondary["start"] = .1; secondary["seed"] = 10;
                stack.Update(values, .65); stack.Seek(.65, false);
                var gpu = parent.GetChildren().Single(n => n.GetMeta("kiwi_particle_emitter_id", "").AsString() == "secondary");
                Node[] MixedInstances() => parent.GetChildren().Where(n => n.GetMeta("kiwi_particle_burst_instance", "").AsString() == "secondary").ToArray();
                float GpuX(Node node) => node is GpuParticles2D canvasNode ? canvasNode.GlobalPosition.X : ((GpuParticles3D)node).GlobalPosition.X;
                Check(gpu.Get("visible").AsBool() && MixedInstances().Length == 1 &&
                    Math.Abs(GpuX(gpu) - 3) < .001f && Math.Abs(GpuX(MixedInstances()[0]) - 3) < .001f &&
                    Math.Abs(gpu.Get("amount_ratio").AsSingle() - .25f) < .0001f,
                    $"{canvas}: CPU death events position independent native GPU bursts with per-event count");
                uint firstMixedSeed = gpu.Get("seed").AsUInt32();
                stack.Update(values, .1); stack.Seek(.1, false);
                Check(!gpu.Get("visible").AsBool() && MixedInstances().Length == 0,
                    $"{canvas}: rewind before CPU event removes GPU secondary bursts");
                stack.Update(values, .65); stack.Seek(.65, false);
                Check(gpu.Get("visible").AsBool() && MixedInstances().Length == 1 && gpu.Get("seed").AsUInt32() == firstMixedSeed,
                    $"{canvas}: mixed secondary burst identity and count replay deterministically");
                using var converted = arrangement.Duplicate(true);
                Check(ParticleEmitterStack.ConvertGraphRoutesToCpu(converted, canvas) == 1 &&
                    ParticleEmitterStack.ConvertGraphRoutesToCpu(converted, canvas) == 0,
                    $"{canvas}: explicit graph conversion uses authoritative CPU backend and is idempotent");

                // Fixed-vector inheritance uses measured CPU event velocity
                // rather than multiplying the child's authored speed.
                using var route = graphNodes["a"].AsGodotDictionary();
                route["inherit_velocity"] = true;
                row["velocity"] = 2.0; row["speed_randomness"] = 0.0; row["direction"] = Vector3.Right;
                secondary["velocity"] = 1.0; secondary["speed_randomness"] = 0.0;
                secondary["direction"] = Vector3.Up; secondary["spread"] = 0.0;
                stack.Update(values, .65); stack.Seek(.65, false);
                Vector3 Initial(Node node)
                {
                    var process = (ParticleProcessMaterial)node.Get("process_material").AsGodotObject();
                    return process.Direction * process.InitialVelocityMax;
                }
                Check(gpu.Get("visible").AsBool() && MixedInstances().Length == 1 &&
                    Initial(gpu).IsEqualApprox(new Vector3(2,1,0)) &&
                    Initial(MixedInstances()[0]).IsEqualApprox(new Vector3(2,1,0)),
                    $"{canvas}: CPU event velocity adds to the fixed child GPU velocity on each independent burst");
                route["inherit_velocity"] = false; row["velocity"] = 0.0; secondary["velocity"] = 0.0;
                stack.Update(values, .65); stack.Seek(.65, false);
                Check(Initial(gpu).IsZeroApprox(), $"{canvas}: disabling inheritance restores the authored child velocity");

                if (ParticleCueGraph.SupportsSubEmitters)
                {
                    descendant["backend"] = 0; descendant["burst"] = true; descendant["amount"] = 8;
                    rows["descendant"] = descendant;
                    arrangement["order"] = new[] { "test", "secondary", "descendant" };
                    graphNodes["b"] = new Settings { ["kind"] = ParticleCueGraph.NativeSubEmitterKind,
                        ["source_emitter"] = "secondary", ["emitter"] = "descendant", ["trigger"] = 4, ["count"] = 1 };
                    stack.Update(values, .65); stack.Seek(.65, false);
                    var nativeChild = parent.GetChildren().Single(n => n.GetMeta("kiwi_particle_emitter_id", "").AsString() == "descendant");
                    var copies = MixedInstances();
                    var clonedChildren = parent.GetChildren().Where(n => n.GetMeta("kiwi_particle_burst_instance", "").AsString() == "descendant").ToArray();
                    Check(gpu.GetNodeOrNull(gpu.Get("sub_emitter").AsNodePath()) == nativeChild &&
                        copies.Length == 1 && clonedChildren.Length == 1 &&
                        copies[0].GetNodeOrNull(copies[0].Get("sub_emitter").AsNodePath()) == clonedChildren[0],
                        $"{canvas}: independent mixed CPU-to-GPU bursts own their entire native secondary chain");
                    uint childSeed = nativeChild.Get("seed").AsUInt32();
                    stack.Update(values, .1); stack.Seek(.1, false);
                    Check(!nativeChild.Get("visible").AsBool() && MixedInstances().Length == 0 &&
                        !parent.GetChildren().Any(n=>n.GetMeta("kiwi_particle_burst_instance", "").AsString()=="descendant"),
                        $"{canvas}: rewind releases every node in a pooled native chain");
                    stack.Update(values, .65); stack.Seek(.65, false);
                    Check(nativeChild.Get("visible").AsBool() && nativeChild.Get("seed").AsUInt32()==childSeed,
                        $"{canvas}: mixed native chain restores deterministic descendant seed");
                    graphNodes.Remove("b"); rows.Remove("descendant");
                    arrangement["order"] = new[] { "test", "secondary" };
                }

                // The intermediate CPU layer expires before its GPU child.
                // Direct seeking must still reconstruct the original births.
                secondary["backend"] = 1; secondary["lifetime"] = .25; secondary["start"] = .1;
                descendant["backend"] = 0; descendant["burst"] = true; descendant["start"] = .2;
                descendant["amount"] = 8; descendant["lifetime"] = 2.0; descendant["seed"] = 17;
                rows["descendant"] = descendant;
                arrangement["order"] = new[] { "test", "secondary", "descendant" };
                graphNodes["b"] = new Settings { ["kind"] = ParticleCueGraph.NativeSubEmitterKind,
                    ["source_emitter"] = "secondary", ["emitter"] = "descendant", ["trigger"] = 2, ["count"] = 1 };
                stack.Update(values, 1.4); stack.Seek(1.4, false);
                var gpuTail = parent.GetChildren().Single(n => n.GetMeta("kiwi_particle_emitter_id", "").AsString() == "descendant");
                int TailInstances() => parent.GetChildren().Count(n => n.GetMeta("kiwi_particle_burst_instance", "").AsString() == "descendant");
                uint tailSeed = gpuTail.Get("seed").AsUInt32();
                Check(Batch("secondary").VisibleInstanceCount == 0 && gpuTail.Get("visible").AsBool() && TailInstances() == 3 &&
                    Math.Abs(GpuX(gpuTail) - 3) < .001f,
                    $"{canvas}: direct seek reconstructs a long-lived GPU tail after its intermediate CPU source expires");
                stack.Update(values, .1); stack.Seek(.1, false);
                Check(!gpuTail.Get("visible").AsBool() && TailInstances() == 0,
                    $"{canvas}: rewind removes mixed multi-stage GPU tails");
                stack.Update(values, 1.4); stack.Seek(1.4, false);
                Check(gpuTail.Get("visible").AsBool() && TailInstances() == 3 && gpuTail.Get("seed").AsUInt32() == tailSeed,
                    $"{canvas}: mixed multi-stage GPU tails reconstruct with stable seeds after rewind");
                stack.Hide();
                view.QueueFree();
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
        }
        catch (Exception error) { _failures++; GD.PushError(error.ToString()); }
        GD.Print($"PARTICLE_VFX_REGRESSION checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }
}
