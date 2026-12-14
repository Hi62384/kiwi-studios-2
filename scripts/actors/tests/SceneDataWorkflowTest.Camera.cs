using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Environment = Godot.Environment;
using Settings = Godot.Collections.Dictionary;

public partial class SceneDataWorkflowTest
{
    private void CheckTypedCueMath()
    {
        using var nodes = new Settings
        {
            ["start"] = new Settings { ["kind"] = 0 },
            ["time"] = new Settings { ["kind"] = 4, ["seconds"] = .25 },
            ["number"] = new Settings { ["kind"] = ParticleCueGraph.ScalarKind, ["a"] = 2.0 },
            ["math"] = new Settings { ["kind"] = ParticleCueGraph.MathKind, ["operation"] = 2, ["b"] = 3.0 },
            ["scale"] = new Settings { ["kind"] = ParticleCueGraph.TimeScaleKind },
            ["clamp"] = new Settings { ["kind"] = ParticleCueGraph.ClampKind, ["c"] = .4 },
            ["compare"] = new Settings { ["kind"] = ParticleCueGraph.CompareKind, ["operation"] = 2, ["b"] = 5.0 },
            ["branch"] = new Settings { ["kind"] = ParticleCueGraph.BranchKind },
            ["delay"] = new Settings { ["kind"] = 1 },
            ["true"] = new Settings { ["kind"] = 3, ["emitter"] = "burst", ["seconds"] = .25 },
            ["false"] = new Settings { ["kind"] = 3, ["emitter"] = "fallback", ["seconds"] = .25 }
        };
        using var graph = new Settings { ["nodes"] = nodes };
        var wires = new System.Collections.Generic.List<ParticleCueGraph.Edge>
        {
            new("number", 0, "math", 0), new("time", 0, "scale", 0), new("math", 0, "scale", 1),
            new("math", 0, "compare", 0), new("start", 0, "branch", 0), new("compare", 0, "branch", 1),
            new("branch", 0, "delay", 0), new("scale", 0, "delay", 1),
            new("delay", 0, "true", 0), new("branch", 1, "false", 0),
            new("math", 0, "clamp", 0), new("clamp", 0, "true", 2)
        };
        ParticleEventGraphAsset.WriteEdges(graph, wires);
        Check(!ParticleCueGraph.CanConnect(nodes, new(), new("time", 0, "math", 0)) &&
            !ParticleCueGraph.CanConnect(nodes, new(), new("number", 0, "branch", 1)),
            "Event graph sockets distinguish time, unitless numbers and conditions");
        var compiled = ParticleCueGraph.Compile(graph);
        bool Active(ParticleCueGraph result, string effect, double time) =>
            result.TryWindow(effect, time, 0, out double start, out _) && double.IsFinite(start);
        Check(compiled.TryWindow("burst", 1.6, 0, null, out double delay, out _, out _, out float amount) &&
            Math.Abs(delay - 1.5) < .001 && Math.Abs(amount - .4f) < .001f && !Active(compiled, "fallback", .10),
            "Math scales the delay and comparison routes only the true branch");
        var trace = ParticleCueGraph.CompileForMonitor(graph, inspectPorts: true).InspectedPorts;
        Check(trace.Contains(new ParticleCueGraph.PortInspection("math", 0, false, 6.0)) &&
            trace.Contains(new ParticleCueGraph.PortInspection("delay", 1, true, 1.5)) &&
            trace.Contains(new ParticleCueGraph.PortInspection("compare", 0, false, true)) &&
            trace.Contains(new ParticleCueGraph.PortInspection("true", 2, true, .4)) &&
            compiled.InspectedPorts.Count == 0, "The monitor reports resolved typed port values without tracing production playback");
        using var bake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = bake;
        Check(ParticleCueGraph.HasCurrentBake(graph) &&
            ParticleCueGraph.Compile(graph).TryWindow("burst", 1.6, 0, null, out delay, out _, out _, out amount) &&
            Math.Abs(delay - 1.5) < .001 && Math.Abs(amount - .4f) < .001f,
            "Baked math and branch behavior matches live evaluation");
        using var comparison = nodes["compare"].AsGodotDictionary();
        comparison["b"] = 7.0;
        var changed = ParticleCueGraph.Compile(graph);
        Check(!ParticleCueGraph.HasCurrentBake(graph) && Active(changed, "fallback", .10) && !Active(changed, "burst", 1.6),
            "Changing math inputs invalidates the bake and routes only the false branch");
        Check(ParticleCueGraph.CompileForMonitor(graph, inspectPorts: true).InspectedPorts
                .Contains(new ParticleCueGraph.PortInspection("branch", 1, true, false)),
            "The monitor updates the branch port when the authored inputs change");
    }

    private async Task CameraAndParticles()
    {
        CheckTypedCueMath();
        var canvas = _editor.canvas!;
        ActorClip Add(string type, Settings? values = null)
        {
            Model.selected_layer = Model.clips.Count;
            return Model.create_actor(ActorType(type), 0, values ?? new Settings())!;
        }
        var cameraClip = Add("camera_3d");
        var runtime = (BasicActorRuntime)_editor._runtime_for_clip(cameraClip.id)!;
        var lens = (Camera3D)runtime.content!;
        var effect = ObjectType("canvas_shader_material").create_object();
        effect.set_value("shader_path", new Shader
        {
            Code = "shader_type canvas_item;\nvoid fragment(){ COLOR = texture(TEXTURE, UV); }"
        });
        Model.actor_for_id(cameraClip.actor_id)!.set_value("material", ActorObjectReference.from_object(effect));
        canvas.playhead = 0.5;
        _editor._evaluate_runtimes();
        await Frames();
        var gizmo = _editor.viewport_gizmo!;
        var guide = lens.GetNodeOrNull<MeshInstance3D>("EditorCameraGuide");
        Check(guide?.Layers == 2 && lens.CullMask == 1, "Camera has editor-only guide outside the render mask");
        Check(gizmo.preview_active && gizmo.preview_lens?.CullMask == 1 && gizmo.camera_preview!.FindWorld3D() == _viewport.FindWorld3D(),
            "Selected camera preview shares the rendered world and excludes guides");
        var oldProjection = lens.Projection;
        var oldAspect = lens.KeepAspect;
        var oldExposure = lens.Attributes;
        var oldEnvironment = lens.Environment;
        var oldViewport = _viewport.Size;
        lens.Projection = Camera3D.ProjectionType.Orthogonal;
        lens.Size = 7.5f;
        lens.HOffset = 0.2f;
        lens.VOffset = -0.1f;
        lens.KeepAspect = Camera3D.KeepAspectEnum.Width;
        lens.Attributes = new CameraAttributesPractical { ExposureMultiplier = 1.4f };
        lens.Environment = new Environment();
        _viewport.Size = new Vector2I(500, 700);
        gizmo._Process(0);
        var copied = gizmo.preview_lens!;
        Check(copied.Projection == lens.Projection && copied.Size == 7.5f && copied.HOffset == lens.HOffset && copied.VOffset == lens.VOffset &&
            copied.KeepAspect == lens.KeepAspect && copied.Attributes == lens.Attributes && copied.Environment == lens.Environment,
            "Selected preview copies projection, offsets, aspect policy, exposure and environment");
        var previewSize = gizmo.camera_preview!.Size;
        Check(previewSize.X <= 440 && previewSize.Y <= 320 &&
            Math.Abs((double)previewSize.X / previewSize.Y - 500.0 / 700) < .01,
            "Selected preview retains portrait aspect without an oversized render target");
        var originalGizmoSize = gizmo.Size;
        var originalPreviewPosition = gizmo.preview_position;
        gizmo.Size = new Vector2(280, 130);
        gizmo.preview_user_moved = true;
        gizmo.preview_position = new Vector2(270, 120);
        var previewCard = gizmo._preview_rect();
        Check(previewCard.HasArea() && new Rect2(Vector2.Zero, gizmo.Size).Encloses(previewCard)
            && Mathf.IsEqualApprox(previewCard.Size.X / (previewCard.Size.Y - 24), (float)previewSize.X / previewSize.Y),
            "A dragged portrait preview fits a shallow viewport without stretching");
        gizmo.Size = originalGizmoSize;
        gizmo.preview_position = originalPreviewPosition;
        gizmo.preview_user_moved = false;
        lens.Projection = oldProjection;
        lens.KeepAspect = oldAspect;
        lens.Attributes = oldExposure;
        lens.Environment = oldEnvironment;
        lens.HOffset = lens.VOffset = 0;
        _viewport.Size = oldViewport;
        gizmo._Process(0);
        Check(gizmo.preview_shader_overlay!.Visible && gizmo.preview_shader_overlay.Material == runtime.camera_shader_material &&
            runtime.camera_overlay!.Size.IsEqualApprox(_viewport.Size), "Preview and render both apply the camera's post-process");
        var fallback = _camera.GetNode<Camera3D>("Head/Camera3D");
        Check(ActorSceneExporter._render_camera_for_time(_editor, _viewport, fallback, 0.5) == lens, "Video frame rendering uses the active actor camera");
        _editor._update_camera_overlays();
        Check(runtime.camera_overlay!.Visible, "Only the rendering camera's post-process activates");
        Check(ActorSceneExporter._render_camera_for_time(_editor, _viewport, fallback, 999) == fallback, "Video rendering uses the editor camera outside camera clips");
        _editor._update_camera_overlays();
        Check(!runtime.camera_overlay.Visible, "Camera effects hide when another camera renders");
        var cameraActor = Model.actor_for_id(cameraClip.actor_id)!;
        var principal = new Vector2(.38f, .61f);
        cameraActor.set_value("lens_center", principal);
        _editor._evaluate_runtimes();
        Vector2 expectedCenter = principal * _viewport.GetVisibleRect().Size;
        Vector2 actualCenter = lens.UnprojectPosition(lens.ToGlobal(Vector3.Forward * 3));
        Check(lens.Projection == Camera3D.ProjectionType.Frustum && actualCenter.DistanceTo(expectedCenter) < 1,
            "A calibrated off-center lens reproduces its principal point in the actual scene camera");
        cameraActor.set_value("lens_center", Vector2.One / 2);
        _editor._evaluate_runtimes();
        var smoke = Add("particles_3d");
        var particles = (GpuParticles3D)((BasicActorRuntime)_editor._runtime_for_clip(smoke.id)!).content!;
        canvas.playhead = 1;
        _editor._evaluate_runtimes();
        Settings State() => _editor._particle_seek_states[smoke.id].AsGodotDictionary();
        var old = State().Duplicate();
        Check(old.Count > 0 && Mathf.IsZeroApprox(particles.SpeedScale) && particles.UseFixedSeed, "Paused 3D emitter seeks deterministically and stops simulating");
        _editor._evaluate_runtimes();
        Check(State().RecursiveEqual(old), "Repeating the same particle time avoids restarts");
        canvas.playhead += 0.25;
        _editor._evaluate_runtimes();
        Check(State()["time"].AsDouble() > old["time"].AsDouble(), "Scrubbing advances 3D particles to the new time");
        var spark = Add("particles_2d");
        var twoD = _editor._runtime_for_clip(spark.id)!.Get("particles_2d").As<GpuParticles2D>();
        canvas.playhead = 0.5;
        _editor._evaluate_runtimes();
        Check(twoD.UseFixedSeed && Mathf.IsZeroApprox(twoD.SpeedScale) && _editor._particle_seek_states.ContainsKey(spark.id), "2D particles use the same paused seek rules");
        Model.select(cameraClip.id);
        await Frames();
        Check(gizmo.preview_clones.ContainsKey(spark.id), "Camera preview composites screen-space actors");
        smoke.start_time = spark.start_time = 100;
        var shape = Add("basic_shape_2d", new Settings { [new StringName("color")] = Colors.Red });
        Model.select(cameraClip.id);
        _editor._evaluate_runtimes();
        async Task<Color> Center()
        {
            await Frames(3);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = gizmo.camera_preview!.GetTexture().GetImage();
            return image.GetPixelv(image.GetSize() / 2);
        }
        var pixel = await Center();
        Check(pixel.R > 0.7 && pixel.G < 0.3, $"Preview shows 2D content ({pixel})");
        shape.start_time = 100;
        var marker = new MeshInstance3D
        {
            Mesh = new BoxMesh(),
            MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = Colors.Green }
        };
        _viewport.AddChild(marker);
        marker.GlobalPosition = lens.GlobalPosition - lens.GlobalBasis.Z * 3;
        _editor._evaluate_runtimes();
        pixel = await Center();
        Check(pixel.G > 0.7 && pixel.G > pixel.R + 0.3, $"Selected camera sees native 3D objects ({pixel})");
        marker.QueueFree();
        var world = _viewport.FindWorld3D();
        var defaultEnvironment = world.Environment;
        world.Environment = new Environment { BackgroundMode = Environment.BGMode.Color, BackgroundColor = Colors.Blue };
        _editor._evaluate_runtimes();
        pixel = await Center();
        Check(pixel.B > pixel.R + 0.3 && pixel.B > pixel.G + 0.3, $"Preview uses the scene environment ({pixel})");
        world.Environment = defaultEnvironment;

        string windAsset = ProjectSettings.GlobalizePath($"user://particle_wind_{ActorData.new_id()}.tres");
        using var weather = new KiwiEnvironmentDocument
        {
            climate = new EnvironmentClimate { wind_direction = Vector3.Right, wind_speed = 4, gust_strength = 0 }
        };
        if (ResourceSaver.Save(weather, windAsset) != Error.Ok) throw new InvalidOperationException("Could not write wind fixture.");
        var sharedWind = Add("environment_asset", new Settings { [new StringName("environment_path")] = windAsset });
        foreach (string type in new[] { "particles_2d", "particles_3d" })
        {
            var particleClip = Add(type);
            var particleActor = Model.actor_for_id(particleClip.actor_id)!;
            var effectRuntime = _editor._runtime_for_clip(particleClip.id)!;
            using var amber = ParticleEmitterStack.NewEmitter(type == "particles_2d", "Amber");
            amber["color"] = Colors.Orange;
            amber["amount"] = 30;
            amber["damping"] = .3;
            amber["turbulence"] = .45;
            amber["wind_influence"] = .5;
            amber["trail"] = type == "particles_2d" ? 1 : 2;
            amber["trail_time"] = .4;
            amber["trail_sections"] = 8;
            if (type == "particles_3d")
            {
                amber["shape"] = 4;
                amber["emission_mesh"] = new BoxMesh { Size = Vector3.One * 2 };
                amber["surface_normals"] = true;
                amber["collision"] = 1;
            }
            using var delayed = ParticleEmitterStack.NewEmitter(type == "particles_2d", "Delayed");
            delayed["start"] = .75;
            delayed["end"] = 1.25;
            delayed["burst"] = true;
            using var rows = new Settings { ["one"] = amber, ["two"] = delayed };
            using var stack = new Settings { ["rows"] = rows, ["order"] = new[] { "one", "two" }, ["base_enabled"] = false };
            Model.edit_property(particleActor, ActorType(type), ParticleEmitterStack.Property, stack);
            Node[] Emitters() => effectRuntime.FindChildren("*", "", true, false)
                .Where(node => node.HasMeta(ParticleEmitterStack.ExportMarker)).ToArray();
            canvas.playhead = .5;
            _editor._evaluate_runtimes();
            var emitters = Emitters();
            Check(emitters.Length == 2 && emitters[0].Get("amount").AsInt32() == 30
                && emitters[0].Get("visible").AsBool() && !emitters[1].Get("visible").AsBool(),
                $"{type} creates independent renderable emitters and respects their start time");
            canvas.playhead = 1;
            _editor._evaluate_runtimes();
            Check(emitters[1].Get("visible").AsBool() && emitters[1].Get("one_shot").AsBool()
                && emitters[1].Get("use_fixed_seed").AsBool() && emitters[1].Get("speed_scale").AsDouble() == 0,
                $"{type} evaluates its delayed burst at a paused playhead");
            canvas.playhead = 1.5;
            _editor._evaluate_runtimes();
            Check(!emitters[1].Get("visible").AsBool(), $"{type} applies the emitter end time");
            Model.undo();
            _editor._evaluate_runtimes();
            Check(Emitters().Length == 0, $"{type} stack edits undo through scene history");
            Model.redo();
            _editor._evaluate_runtimes();
            Check(Emitters().Length == 2, $"{type} stack edits redo through scene history");
            string[] forcePath = new[] { ParticleEmitterStack.Property, "rows", "one", "force" };
            Model.playhead_time = 0;
            Model.add_keyframe(particleActor, forcePath, "Emitter force", Vector3.Zero);
            Model.playhead_time = 1;
            Model.add_keyframe(particleActor, forcePath, "Emitter force", Vector3.Right * 4);
            canvas.playhead = .5;
            _editor._evaluate_runtimes();
            var process = Emitters()[0].Get("process_material").As<ParticleProcessMaterial>();
            Check(Mathf.IsEqualApprox(process.Gravity.X, 4) && Mathf.IsEqualApprox(process.DampingMax, .3f)
                && process.TurbulenceEnabled, $"{type} combines keyed acceleration with the active scene's environment wind");
            var trail = Emitters()[0];
            Check(!ParticleEmitterStack.SupportsTrails
                ? !trail.Get("trail_enabled").AsBool()
                : trail.Get("trail_enabled").AsBool() && Mathf.IsEqualApprox(trail.Get("trail_lifetime").AsDouble(), .4)
                && (trail is GpuParticles2D canvasTrail && canvasTrail.TrailSections == 8 ||
                    trail is GpuParticles3D { DrawPass1: TubeTrailMesh { Sections: 8, Material: BaseMaterial3D { UseParticleTrails: true } } }),
                $"{type} uses authored native trail geometry and falls back when the renderer lacks trail support");
            if (type == "particles_3d")
            {
                using var positions = process.EmissionPointTexture.GetImage();
                var firstPoint = positions.GetPixel(0, 0);
                Check(process.EmissionShape == ParticleProcessMaterial.EmissionShapeEnum.DirectedPoints
                    && process.EmissionPointCount == 1024 && process.CollisionMode == ParticleProcessMaterial.CollisionModeEnum.Rigid
                    && Math.Abs(Math.Max(Math.Abs(firstPoint.R), Math.Max(Math.Abs(firstPoint.G), Math.Abs(firstPoint.B))) - 1) < .0001,
                    "Spatial mesh-surface emission samples real box faces and uses native particle collision");

                var inspector = _editor.inspector!;
                ParticleEmitterStackEditor.Open(inspector, Model, particleActor, ActorType(type));
                await Frames();
                var dialog = inspector.GetNode<AcceptDialog>("ParticleEmitterEditor");
                var list = dialog.FindChildren("*", "ItemList", true, false).OfType<ItemList>().Single();
                var emissionShape = dialog.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>()
                    .Single(option => Enumerable.Range(0, option.ItemCount).Any(index => option.GetItemText(index) == "Mesh volume"));
                emissionShape.EmitSignal(OptionButton.SignalName.ItemSelected, 6L);
                _editor._evaluate_runtimes();
                var volumeMaterial = Emitters()[0].Get("process_material").As<ParticleProcessMaterial>();
                using var volumePoints = volumeMaterial.EmissionPointTexture.GetImage();
                int interior = Enumerable.Range(0, volumeMaterial.EmissionPointCount).Count(index =>
                {
                    var point = volumePoints.GetPixel(index % 32, index / 32);
                    return Math.Max(Math.Abs(point.R), Math.Max(Math.Abs(point.G), Math.Abs(point.B))) < .995f;
                });
                using var openSurface = new QuadMesh();
                Check(volumeMaterial.EmissionShape == ParticleProcessMaterial.EmissionShapeEnum.Points &&
                    volumeMaterial.EmissionPointCount == 1024 && interior > 980 &&
                    ParticleMeshEmission.PrepareVolume(openSurface, 42) == null,
                    "Mesh volume emits from inside the closed mesh and rejects an open surface");
                Model.undo();
                _editor._evaluate_runtimes();
                Check(Emitters()[0].Get("process_material").As<ParticleProcessMaterial>().EmissionShape ==
                    ParticleProcessMaterial.EmissionShapeEnum.DirectedPoints, "Undo restores mesh surface emission and normals");
                var remove = dialog.FindChildren("*", "Button", true, false).OfType<Button>()
                    .Single(button => button.TooltipText == "Remove emitter");
                remove.EmitSignal(BaseButton.SignalName.Pressed);
                Check(list.ItemCount == 1 && particleActor.animation_track(forcePath) == null,
                    "Deleting an emitter removes its tracks in the native editor");
                Model.undo();
                Check(list.ItemCount == 2 && particleActor.animation_track(forcePath) != null,
                    "One undo restores the emitter and its tracks");
                var library = dialog.FindChildren("*", "Button", true, false).OfType<Button>()
                    .Single(button => button.Text == "Effect library…");
                library.EmitSignal(BaseButton.SignalName.Pressed);
                var browser = dialog.GetNode<ConfirmationDialog>("ParticleRecipeBrowser");
                var search = browser.FindChild("SearchRecipes", true, false) as LineEdit;
                var recipeList = (ItemList)browser.FindChild("Recipes", true, false)!;
                search!.Text = "no matching test effect";
                search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
                Check(recipeList.ItemCount == 0 && browser.GetOkButton().Disabled,
                    "The effect library responds to search and disables adding an empty result");
                search.Text = "Falling Leaves";
                search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
                Check(recipeList.ItemCount == 1 && recipeList.GetItemText(0) == "Falling Leaves",
                    "The built-in VFX library includes searchable weather and nature recipes");
                search.Text = "Fire";
                search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
                int fire = Enumerable.Range(0, recipeList.ItemCount).Single(index => recipeList.GetItemText(index) == "Fire");
                recipeList.Select(fire);
                recipeList.EmitSignal(ItemList.SignalName.ItemSelected, (long)fire);
                await Frames();
                var previewView = (SubViewport)browser.FindChild("PreviewViewport", true, false)!;
                Check(previewView.OwnWorld3D && previewView.FindChildren("*", "GPUParticles3D", true, false)
                    .OfType<GpuParticles3D>().Any(emitter => emitter.Visible && emitter.Emitting) && list.ItemCount == 2,
                    "The effect library plays a native preview without changing the scene's emitter stack");
                browser.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
                await Frames();
                _editor._evaluate_runtimes();
                var flame = Emitters().OfType<GpuParticles3D>().FirstOrDefault(emitter =>
                    emitter.DrawPass1 is QuadMesh { Material: StandardMaterial3D material } &&
                    material.BillboardMode == BaseMaterial3D.BillboardModeEnum.Particles &&
                    material.BlendMode == BaseMaterial3D.BlendModeEnum.Add);
                Check(list.ItemCount == 5 && flame?.ProcessMaterial is ParticleProcessMaterial { ColorRamp: not null },
                    "Fire preset adds three editable emitters with a live color ramp and additive billboard");
                if (flame?.DrawPass1 is QuadMesh { Material: StandardMaterial3D flameMaterial } flameMesh)
                {
                    using var appearance = particleActor.get_value(ParticleEmitterStack.Property).AsGodotDictionary().Duplicate(true);
                    using var emitterRows = appearance["rows"].AsGodotDictionary();
                    string flameId = flame.GetMeta("kiwi_particle_emitter_id").AsString();
                    using var layer = emitterRows[flameId].AsGodotDictionary();
                    layer["depth_fade"] = .3;
                    layer["lighting"] = true;
                    Model.edit_property(particleActor, ActorType(type), ParticleEmitterStack.Property, appearance);
                    _editor._evaluate_runtimes();
                    Check(flame.DrawPass1 == flameMesh && flameMaterial.ProximityFadeEnabled &&
                        Mathf.IsEqualApprox(flameMaterial.ProximityFadeDistance, .3f) &&
                        flameMaterial.ShadingMode == BaseMaterial3D.ShadingModeEnum.PerPixel,
                        "Surface fade and lighting update the native particle material in place");
                    Model.undo();
                    _editor._evaluate_runtimes();
                    Check(flame.DrawPass1 == flameMesh && !flameMaterial.ProximityFadeEnabled &&
                        flameMaterial.ShadingMode == BaseMaterial3D.ShadingModeEnum.Unshaded,
                        "Undo restores the prior appearance on the same particle geometry");
                    await VerifySurfaceFadePixels(flameMaterial);
                }
                Model.undo();
                Check(list.ItemCount == 2, "One undo removes the full effect preset");
                using var graphNodes = new Settings
                {
                    ["start"] = new Settings { ["kind"] = 0 },
                    ["delay"] = new Settings { ["kind"] = 1, ["seconds"] = .6 },
                    ["repeat"] = new Settings { ["kind"] = 2, ["seconds"] = .3, ["count"] = 3 },
                    ["emit"] = new Settings { ["kind"] = 3, ["seconds"] = .1, ["emitter"] = "one", ["amount_ratio"] = .4 },
                    ["number"] = new Settings { ["kind"] = 4, ["seconds"] = .6 }
                };
                var eventWires = new[]
                {
                    new ParticleCueGraph.Edge("start", 0, "delay", 0),
                    new ParticleCueGraph.Edge("number", 0, "delay", 1),
                    new ParticleCueGraph.Edge("delay", 0, "repeat", 0),
                    new ParticleCueGraph.Edge("repeat", 0, "emit", 0)
                };
                Check(!ParticleCueGraph.CanConnect(graphNodes, eventWires.Take(3).ToList(),
                    new ParticleCueGraph.Edge("number", 0, "emit", 0)), "The VFX graph rejects numeric output on an event port");
                using var cycleNodes = new Settings
                {
                    ["a"] = new Settings { ["kind"] = 1 }, ["b"] = new Settings { ["kind"] = 1 }
                };
                Check(!ParticleCueGraph.CanConnect(cycleNodes, new() { new("a", 0, "b", 0) },
                    new("b", 0, "a", 0)), "The VFX graph rejects event cycles");
                using var edges = new Godot.Collections.Array(eventWires.Select(edge => Variant.From(edge.ToData())));
                using var cues = new Settings { ["nodes"] = graphNodes, ["edges"] = edges };
                using var scheduled = particleActor.get_value(ParticleEmitterStack.Property).AsGodotDictionary().Duplicate(true);
                scheduled["graph"] = cues;
                Model.edit_property(particleActor, ActorType(type), ParticleEmitterStack.Property, scheduled);
                bool InWindow(double time)
                {
                    canvas.playhead = time;
                    _editor._evaluate_runtimes();
                    return Emitters().Single(node => node.GetMeta("kiwi_particle_emitter_id", "").AsString() == "one")
                        .Get("visible").AsBool();
                }
                Check(!InWindow(.55) && InWindow(.65) && !InWindow(.8) && InWindow(.94) && InWindow(.65),
                    "VFX delay and repeated windows drive actual emitter activation on rewind");
                Check(Math.Abs(Emitters().Single(node => node.GetMeta("kiwi_particle_emitter_id", "").AsString() == "one")
                    .Get("amount_ratio").AsSingle() - .4f) < .001f,
                    "The emission amount flows from the cue to the native particle emitter");
                var openGraph = dialog.FindChildren("*", "Button", true, false).OfType<Button>()
                    .Single(button => button.Text == "Event graph…");
                openGraph.EmitSignal(BaseButton.SignalName.Pressed);
                await Frames();
                var graphDialog = dialog.GetNode<AcceptDialog>("ParticleCueGraph");
                var graphView = graphDialog.FindChildren("*", "GraphEdit", true, false).OfType<GraphEdit>().Single();
                Check(graphView.GetChildren().OfType<GraphNode>().Count() == 5 && graphView.GetConnectionList().Count == 4,
                    "The event graph UI restores typed wires and all authored nodes");
                var bake = graphDialog.FindChildren("*", "Button", true, false).OfType<Button>()
                    .Single(button => button.Text == "Bake Events");
                bake.EmitSignal(BaseButton.SignalName.Pressed);
                bool CurrentBake()
                {
                    using var stack = particleActor.get_value(ParticleEmitterStack.Property).AsGodotDictionary();
                    using var data = stack["graph"].AsGodotDictionary();
                    return ParticleCueGraph.HasCurrentBake(data);
                }
                Check(CurrentBake() && InWindow(.94) && !InWindow(.8) && InWindow(.65),
                    "The saved event schedule drives live emitters when seeking backward");
                Model.undo();
                bool bakeUndone = !CurrentBake();
                Model.redo();
                Check(bakeUndone && CurrentBake(), "Event schedule baking participates in undo and redo");
                string bakePath = $"user://particle_schedule_{ActorData.new_id()}.tres";
                try
                {
                    bool saved = ResourceSaver.Save(particleActor, bakePath) == Error.Ok;
                    using var loaded = saved ? ResourceLoader.Load<ActorData>(bakePath, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
                    using var loadedStack = loaded?.get_value(ParticleEmitterStack.Property).AsGodotDictionary();
                    using var data = loadedStack == null ? null : loadedStack["graph"].AsGodotDictionary();
                    bool reopened = data != null && ParticleCueGraph.HasCurrentBake(data);
                    bool beforeMove = reopened;
                    bool invalidated = false;
                    if (data != null)
                    {
                        if (!reopened)
                        {
                            using var stored = data[ParticleCueGraph.BakeProperty].AsGodotDictionary();
                            using var fresh = ParticleCueGraph.Bake(data);
                            GD.Print($"Cue bake signatures stored={stored["signature"]} fresh={fresh["signature"]}");
                        }
                        using var nodes = ParticleCueGraph.Nodes(data);
                        using var timer = nodes["number"].AsGodotDictionary();
                        timer["position"] = new Vector2(100, 100);
                        reopened &= ParticleCueGraph.HasCurrentBake(data);
                        timer["seconds"] = .25;
                        invalidated = !ParticleCueGraph.HasCurrentBake(data) &&
                            ParticleCueGraph.Compile(data).TryWindow("one", .28, 0, out double current, out _) &&
                            Math.Abs(current - .25) < .00001;
                    }
                    Check(reopened && invalidated,
                        $"A serialized cue bake survives layout changes and falls back to live timing after edits ({saved}/{beforeMove}/{reopened}/{invalidated})");
                }
                finally { DirAccess.RemoveAbsolute(bakePath); }
                string graphPath = $"user://particle_graph_{ActorData.new_id()}.tres";
                try
                {
                    var graphMenu = (MenuButton)graphDialog.FindChild("ParticleGraphMenu", true, false);
                    graphMenu.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 1L);
                    var saveGraph = graphDialog.GetChildren().OfType<ActorProjectResourceSaveDialog>().Single();
                    saveGraph._resolve(graphPath);
                    await Frames();
                    using var graphFile = ResourceLoader.Load<ParticleEventGraphAsset>(graphPath, cacheMode: ResourceLoader.CacheMode.Ignore);
                    Check(graphFile?.IsValid() == true && ParticleCueGraph.HasCurrentBake(graphFile.graph) &&
                        graphFile.emitters.ContainsKey("one"),
                        "Standalone particle graph files preserve typed nodes, wires, emitter bindings, and event bakes");
                    using var reboundStack = new Settings { ["rows"] = new Settings
                    {
                        ["mapped"] = new Settings { ["title"] = graphFile!.emitters["one"] }
                    }};
                    using var reboundGraph = graphFile.Rebind(Model, reboundStack, out int missing);
                    Check(missing == 0 && ParticleCueGraph.HasCurrentBake(reboundGraph) &&
                        ParticleCueGraph.Compile(reboundGraph).TryWindow("mapped", .65, 0, out double startTime, out _) &&
                        Math.Abs(startTime - .6) < .00001,
                        "A saved graph rebinds a uniquely named emitter and updates its baked schedule");
                    using var previous = particleActor.get_value(ParticleEmitterStack.Property).AsGodotDictionary();
                    using var cleared = previous.Duplicate(true);
                    cleared.Remove("graph");
                    Model.edit_property(particleActor, ActorType(type), ParticleEmitterStack.Property, cleared);
                    graphMenu.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 2L);
                    var loadGraph = graphDialog.GetChildren().OfType<ActorProjectFilePicker>().Single();
                    Check(loadGraph.allowed_native_types.SequenceEqual(new[] { nameof(ParticleEventGraphAsset) }),
                        "Loading a graph uses the typed project and Super Clipboard resource picker");
                    loadGraph._resolve(graphPath);
                    await Frames();
                    Check(CurrentBake() && InWindow(.65) && !InWindow(.8) && graphView.GetConnectionList().Count == 4,
                        "Loading the graph replaces only the live event logic and restores its connections");
                    Model.undo();
                    using var undone = particleActor.get_value(ParticleEmitterStack.Property).AsGodotDictionary();
                    Check(!undone.ContainsKey("graph"), "One undo removes an imported graph without changing the emitters");
                    Model.redo();

                    string selectionPath = $"user://particle_nodes_{ActorData.new_id()}.tres";
                    try
                    {
                        foreach (var control in graphView.GetChildren().OfType<GraphNode>())
                            control.Selected = control.Name.ToString() is "start" or "delay";
                        graphMenu.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 3L);
                        var saveSubset = graphDialog.GetChildren().OfType<ActorProjectResourceSaveDialog>().Single();
                        saveSubset._resolve(selectionPath);
                        await Frames();
                        using var subset = ResourceLoader.Load<ParticleEventGraphAsset>(selectionPath, cacheMode: ResourceLoader.CacheMode.Ignore);
                        using var savedNodes = ParticleCueGraph.Nodes(subset.graph);
                        Check(savedNodes.Count == 2 && ParticleCueGraph.Edges(subset.graph).Count == 1 &&
                            !ParticleCueGraph.HasCurrentBake(subset.graph),
                            "Saving selected nodes includes their shared wire and excludes unrelated event schedules");
                        graphMenu.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 4L);
                        graphDialog.GetChildren().OfType<ActorProjectFilePicker>().Single()._resolve(selectionPath);
                        await Frames();
                        Check(graphView.GetChildren().OfType<GraphNode>().Count() == 7 &&
                            graphView.GetConnectionList().Count == 5 && InWindow(.65),
                            "Inserting saved nodes remaps identities and keeps the existing event graph live");
                        Model.undo();
                        Check(graphView.GetChildren().OfType<GraphNode>().Count() == 5 && CurrentBake(),
                            "Undo removes inserted nodes and restores the previous compiled schedule");
                    }
                    finally { DirAccess.RemoveAbsolute(selectionPath); }
                    string linkedPath = $"user://particle_linked_{ActorData.new_id()}.tres";
                    string uniquePath = $"user://particle_independent_{ActorData.new_id()}.tres";
                    string relayPath = $"user://particle_relay_{ActorData.new_id()}.tres";
                    try
                    {
                        using var linked = new ParticleEventGraphAsset
                        {
                            graph_id = ActorData.new_id(),
                            emitters = new Settings { ["spark"] = graphFile!.emitters["one"] },
                            graph = new Settings
                            {
                                ["nodes"] = new Settings
                                {
                                    ["input"] = new Settings { ["kind"] = ParticleCueGraph.GraphInputKind },
                                    ["delay"] = new Settings { ["kind"] = 1, ["seconds"] = .13 },
                                    ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "spark", ["seconds"] = .08 },
                                    ["output"] = new Settings { ["kind"] = ParticleCueGraph.GraphOutputKind },
                                    ["number_in"] = new Settings { ["kind"] = ParticleCueGraph.SecondsInputKind, ["seconds"] = .12 },
                                    ["number_out"] = new Settings { ["kind"] = ParticleCueGraph.SecondsOutputKind }
                                }
                            }
                        };
                        ParticleEventGraphAsset.WriteEdges(linked.graph,
                            new[] { new ParticleCueGraph.Edge("input", 0, "delay", 0), new ParticleCueGraph.Edge("delay", 0, "emit", 0),
                                new ParticleCueGraph.Edge("delay", 0, "output", 0),
                                new ParticleCueGraph.Edge("number_in", 0, "number_out", 0) });
                        Check(ResourceSaver.Save(linked, linkedPath) == Error.Ok, "The shared effect is saved as a separate graph");
                        graphMenu.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 7L);
                        graphDialog.GetChildren().OfType<ActorProjectFilePicker>().Single()._resolve(linkedPath);
                        await Frames();
                        var linkControl = graphView.GetChildren().OfType<GraphNode>().Single(control => control.Title == "Linked subgraph");
                        string linkId = linkControl.Name.ToString();
                        Model.undo();
                        bool removed = !graphView.GetChildren().OfType<GraphNode>().Any(control => control.Title == "Linked subgraph");
                        Model.redo();
                        graphView.EmitSignal(GraphEdit.SignalName.ConnectionRequest, "start", 0, linkId, 0);
                        Check(removed && InWindow(.15) && !InWindow(.23),
                            "The linked graph responds to the parent event, rebinds its emitter and supports undo");
                        bake.EmitSignal(BaseButton.SignalName.Pressed);
                        Check(CurrentBake(), "A linked schedule can be baked");
                        linkControl = graphView.GetNode<GraphNode>(linkId);
                        linkControl.FindChildren("*", "Button", true, false).OfType<Button>()
                            .Single(button => button.Text == "Edit Source").EmitSignal(BaseButton.SignalName.Pressed);
                        var linkedEditor = graphDialog.GetNode<AcceptDialog>("SharedParticleCueGraph");
                        var sourceDelay = linkedEditor.FindChildren("*", "GraphNode", true, false).OfType<GraphNode>()
                            .Single(node => node.Name.ToString() == "delay");
                        sourceDelay.FindChildren("*", "SpinBox", true, false).OfType<SpinBox>().Single().Value = .31;
                        var sourceMenu = (MenuButton)linkedEditor.FindChild("ParticleGraphMenu", true, false);
                        sourceMenu.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 8L);
                        using var liveSource = ParticleLinkedSubgraph.Load(linkedPath);
                        using var linkedNodes = ParticleCueGraph.Nodes(liveSource!.graph);
                        using var delay = linkedNodes["delay"].AsGodotDictionary();
                        Check(liveSource.graph_id == linked.graph_id && Math.Abs(delay["seconds"].AsDouble() - .31) < .00001,
                            "Editing the linked source writes back to the file while preserving its identity");
                        linkedEditor.QueueFree();
                        await Frames();
                        Check(!CurrentBake() && !InWindow(.15) && InWindow(.34),
                            "An edited shared source invalidates a parent's bake and updates live playback");
                        using var parentStack = particleActor.get_value(ParticleEmitterStack.Property).AsGodotDictionary();
                        using var parentGraph = parentStack["graph"].AsGodotDictionary();
                        Check(!ParticleLinkedSubgraph.Acyclic(parentGraph, linkedPath),
                            "The graph validator rejects saving a parent over one of its own linked sources");
                        using var relay = new ParticleEventGraphAsset { graph_id = ActorData.new_id(), graph = new Settings
                        {
                            ["nodes"] = new Settings
                            {
                                ["input"] = new Settings { ["kind"] = ParticleCueGraph.GraphInputKind },
                                ["linked"] = new Settings { ["kind"] = ParticleCueGraph.LinkedGraphKind, ["graph_path"] = linkedPath },
                                ["output"] = new Settings { ["kind"] = ParticleCueGraph.GraphOutputKind },
                                ["number_in"] = new Settings { ["kind"] = ParticleCueGraph.SecondsInputKind },
                                ["number_out"] = new Settings { ["kind"] = ParticleCueGraph.SecondsOutputKind }
                            }
                        }};
                        ParticleEventGraphAsset.WriteEdges(relay.graph, new[]
                        {
                            new ParticleCueGraph.Edge("input", 0, "linked", 0), new ParticleCueGraph.Edge("linked", 0, "output", 0),
                            new ParticleCueGraph.Edge("number_in", 0, "linked", 1), new ParticleCueGraph.Edge("linked", 1, "number_out", 0)
                        });
                        using var anotherParent = new Settings
                        {
                            ["nodes"] = new Settings
                            {
                                ["start"] = new Settings { ["kind"] = 0 },
                                ["relay"] = new Settings { ["kind"] = ParticleCueGraph.LinkedGraphKind, ["graph_path"] = relayPath },
                                ["delay"] = new Settings { ["kind"] = 1, ["seconds"] = .12 },
                                ["number"] = new Settings { ["kind"] = 4, ["seconds"] = .17 },
                                ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "response", ["seconds"] = .1 }
                            }
                        };
                        ParticleEventGraphAsset.WriteEdges(anotherParent, new[]
                        {
                            new ParticleCueGraph.Edge("start", 0, "relay", 0), new ParticleCueGraph.Edge("relay", 0, "delay", 0),
                            new ParticleCueGraph.Edge("delay", 0, "emit", 0),
                            new ParticleCueGraph.Edge("number", 0, "relay", 1), new ParticleCueGraph.Edge("relay", 1, "delay", 1)
                        });
                        bool relaySaved = ResourceSaver.Save(relay, relayPath) == Error.Ok;
                        var response = ParticleCueGraph.Compile(anotherParent);
                        Check(relaySaved && ParticleLinkedSubgraph.Acyclic(anotherParent) &&
                            !ParticleLinkedSubgraph.Acyclic(anotherParent, linkedPath) &&
                            response.TryWindow("response", .50, 0, out double cueTime, out _) && Math.Abs(cueTime - .48) < .00001,
                            "An edited source drives another parent through nested event and seconds ports, and indirect cycles are rejected");
                        graphView.GetNode<GraphNode>(linkId).FindChildren("*", "Button", true, false).OfType<Button>()
                            .Single(button => button.Text == "Make Unique").EmitSignal(BaseButton.SignalName.Pressed);
                        graphDialog.GetChildren().OfType<ActorProjectResourceSaveDialog>().Single()._resolve(uniquePath);
                        await Frames();
                        using var unique = ParticleLinkedSubgraph.Load(uniquePath);
                        using var uniqueStack = particleActor.get_value(ParticleEmitterStack.Property).AsGodotDictionary();
                        using var uniqueGraph = uniqueStack["graph"].AsGodotDictionary();
                        using var uniqueNodes = ParticleCueGraph.Nodes(uniqueGraph);
                        using var uniqueLink = uniqueNodes[linkId].AsGodotDictionary();
                        Check(unique != null && unique.graph_id != linked.graph_id && uniqueLink["graph_path"].AsString() == uniquePath,
                            "Make Unique writes another graph and redirects only this linked node");
                        Model.undo(); // Restore the original shared link.
                        Model.undo(); // Restore graph without the linked bake.
                        Model.undo(); // Remove the trigger connection.
                        Model.undo(); // Remove the linked node.
                    }
                    finally
                    {
                        DirAccess.RemoveAbsolute(linkedPath);
                        DirAccess.RemoveAbsolute(uniquePath);
                        DirAccess.RemoveAbsolute(relayPath);
                    }
                    string variantPath = $"user://particle_variant_{ActorData.new_id()}.tres";
                    try
                    {
                        using var stackBeforeVariant = particleActor.get_value(ParticleEmitterStack.Property).AsGodotDictionary();
                        using var revisedStack = stackBeforeVariant.Duplicate(true);
                        using var revisedGraph = revisedStack["graph"].AsGodotDictionary();
                        using var editedNodes = ParticleCueGraph.Nodes(revisedGraph);
                        using var delayValue = editedNodes["number"].AsGodotDictionary();
                        delayValue["seconds"] = .45;
                        Model.edit_property(particleActor, ActorType(type), ParticleEmitterStack.Property, revisedStack);
                        graphMenu.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 5L);
                        graphDialog.GetChildren().OfType<ActorProjectFilePicker>().Single()._resolve(graphPath);
                        await Frames();
                        graphDialog.GetChildren().OfType<ActorProjectResourceSaveDialog>().Single()._resolve(variantPath);
                        await Frames();
                        Model.undo();
                        using var shared = ResourceLoader.Load<ParticleEventGraphAsset>(graphPath, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
                        using var sourceNodes = ParticleCueGraph.Nodes(shared.graph);
                        using var sourceRepeat = sourceNodes["repeat"].AsGodotDictionary();
                        using var sourceDelayValue = sourceNodes["number"].AsGodotDictionary();
                        sourceRepeat["count"] = 2;
                        sourceDelayValue["seconds"] = .7;
                        Check(ResourceSaver.Save(shared, graphPath) == Error.Ok, "A graph's source can be updated independently after saving its variant");
                        using var savedVariant = ResourceLoader.Load<ParticleEventGraphAsset>(variantPath, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
                        using var variantResult = savedVariant?.Resolve();
                        using var variantNodes = variantResult == null ? new Settings() : ParticleCueGraph.Nodes(variantResult.graph);
                        var retained = variantNodes.GetValueOrDefault("number", new Settings()).AsGodotDictionary();
                        var inherited = variantNodes.GetValueOrDefault("repeat", new Settings()).AsGodotDictionary();
                        Check(savedVariant is { inherits_graph: true, base_graph: not null } &&
                            Math.Abs(retained.GetValueOrDefault("seconds", 0.0).AsDouble() - .45) < .00001 &&
                            inherited.GetValueOrDefault("count", 0).AsInt32() == 2,
                            "A saved variant inherits updated source fields and preserves the fields it overrides");
                        graphMenu.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 2L);
                        graphDialog.GetChildren().OfType<ActorProjectFilePicker>().Single()._resolve(variantPath);
                        await Frames();
                        Check(InWindow(.48) && InWindow(.78) && !InWindow(1.08),
                            "A graph variant's inherited and overridden settings drive the live scene");
                        graphMenu.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 6L);
                        Check(!InWindow(.48) && InWindow(.72),
                            "Reverting to the base graph applies the source values without modifying either file");
                        Model.undo();
                        Check(InWindow(.48), "Undo restores the variant's overridden values");
                        Model.undo();
                    }
                    finally { DirAccess.RemoveAbsolute(variantPath); }
                }
                finally { DirAccess.RemoveAbsolute(graphPath); }
                graphDialog.QueueFree();
                await Frames();
                await VerifyEmitterStackPreset(dialog, particleActor, forcePath, CurrentBake, InWindow);
                dialog.QueueFree();
                await Frames();

                const string collisionSource = "test_destruction_source";
                var firstTint = new Color(1, .7f, .4f, .8f);
                var lastTint = new Color(.4f, .7f, 1, 1);
                var originalProcess = (ParticleProcessMaterial)Emitters().OfType<GpuParticles3D>()
                    .Single(node => node.GetMeta("kiwi_particle_emitter_id", "").AsString() == "one").ProcessMaterial;
                var originalColor = originalProcess.Color;
                var originalDirection = originalProcess.Direction;
                using var collisionNodes = new Settings
                {
                    ["trigger"] = new Settings { ["kind"] = 6, ["source_actor"] = collisionSource,
                        ["event_kind"] = "collision", ["minimum_energy"] = 2.0, ["maximum_energy"] = 9.0 },
                    ["delay"] = new Settings { ["kind"] = 1, ["seconds"] = .1 },
                    ["energy"] = new Settings { ["kind"] = ParticleCueGraph.EventEnergyKind,
                        ["energy_from"] = 0.0, ["energy_to"] = 10.0, ["energy_curve"] = 2.0 },
                    ["first"] = new Settings { ["kind"] = ParticleCueGraph.ColorKind, ["color"] = firstTint },
                    ["last"] = new Settings { ["kind"] = ParticleCueGraph.ColorKind, ["color"] = lastTint },
                    ["tint"] = new Settings { ["kind"] = ParticleCueGraph.MixColorKind, ["mix"] = .25 },
                    ["direction"] = new Settings { ["kind"] = ParticleCueGraph.EventDirectionKind },
                    ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "one", ["seconds"] = .2 }
                };
                using var collisionEdges = new Godot.Collections.Array
                {
                    new ParticleCueGraph.Edge("trigger", 0, "delay", 0).ToData(),
                    new ParticleCueGraph.Edge("delay", 0, "emit", 0).ToData(),
                    new ParticleCueGraph.Edge("energy", 0, "emit", 4).ToData(),
                    new ParticleCueGraph.Edge("first", 0, "tint", 0).ToData(),
                    new ParticleCueGraph.Edge("last", 0, "tint", 1).ToData(),
                    new ParticleCueGraph.Edge("tint", 0, "emit", 5).ToData(),
                    new ParticleCueGraph.Edge("direction", 0, "emit", 7).ToData()
                };
                using var driven = new Settings { ["nodes"] = collisionNodes, ["edges"] = collisionEdges };
                using var destructionBake = ParticleCueGraph.Bake(driven);
                driven[ParticleCueGraph.BakeProperty] = destructionBake;
                scheduled["graph"] = driven;
                Model.edit_property(particleActor, ActorType(type), ParticleEmitterStack.Property, scheduled);
                Vector3 impact = new(2, 3, 4);
                using var recorded = new Godot.Collections.Array
                {
                    new Settings { ["time"] = .15, ["type"] = "collision", ["energy"] = 4, ["point"] = -impact,
                        ["normal"] = Vector3.Back * 2 },
                    new Settings { ["time"] = .35, ["type"] = "collision", ["energy"] = .5, ["point"] = -impact },
                    new Settings { ["time"] = .45, ["type"] = "fracture", ["energy"] = 10, ["point"] = -impact },
                    new Settings { ["time"] = .6, ["type"] = "collision", ["energy"] = 8, ["point"] = impact,
                        ["normal"] = Vector3.Right, ["velocity"] = Vector3.Forward * 7 },
                    new Settings { ["time"] = .62, ["type"] = "collision", ["energy"] = 12, ["point"] = -impact }
                };
                using var physics = new Settings { [collisionSource] = new Settings { ["destruction_events"] = recorded } };
                var burst = Emitters().OfType<GpuParticles3D>().Single(node => node.GetMeta("kiwi_particle_emitter_id", "").AsString() == "one");
                var emitterStack = ((ActorRuntime)effectRuntime).ParticleEmitters!;
                bool Sample(double time)
                {
                    emitterStack.ApplySceneCues(time, query => TimelineEditorOperations.DestructionCues(physics, particleClip, time, query.Source));
                    return burst.Visible;
                }
                Check(!Sample(.6) && Sample(.75) && burst.GlobalPosition.IsEqualApprox(impact) && !Sample(.5) && !Sample(.95),
                    "Baked destruction cues reject events outside the energy band and replay the matching delayed impact");
                Check(ParticleCueGraph.HasCurrentBake(driven) && Sample(.28) && Mathf.IsEqualApprox(burst.AmountRatio, .16f) &&
                    Sample(.75) && Mathf.IsEqualApprox(burst.AmountRatio, .64f) &&
                    Sample(.28) && Mathf.IsEqualApprox(burst.AmountRatio, .16f),
                    "Baked event energy maps two recorded impacts to different native emission amounts and rewinds deterministically");
                var burstMaterial = (ParticleProcessMaterial)burst.ProcessMaterial;
                Check(Sample(.75) && burstMaterial.Color.IsEqualApprox(originalColor * firstTint.Lerp(lastTint, .25f)) &&
                    !Sample(.5) && burstMaterial.Color.IsEqualApprox(originalColor),
                    "Baked color ports mix RGBA and tint the native particles during the active event window");
                Vector3 WorldDirection() => (burst.GlobalBasis * burstMaterial.Direction).Normalized();
                Check(Sample(.28) && WorldDirection().IsEqualApprox(Vector3.Back) &&
                    Sample(.75) && WorldDirection().IsEqualApprox(Vector3.Right) &&
                    !Sample(.5) && burstMaterial.Direction.IsEqualApprox(originalDirection),
                    "Baked impact normals direct the native emitter and release the authored direction between cues");
                using var render = new ActorSceneExportOperations();
                using var captureParticles = new Godot.Collections.Array();
                using var job = new Settings { ["viewport"] = _viewport, ["particle_states"] = captureParticles };
                bool RenderSample(double time)
                {
                    canvas.playhead = time;
                    using var states = _editor.physics.Get("display_states").AsGodotDictionary();
                    states[collisionSource] = physics[collisionSource];
                    try { render.synchronize_frame(_editor, job); }
                    finally { states.Remove(collisionSource); }
                    return burst.Visible;
                }
                _editor.exporting = true;
                try
                {
                    Check(!RenderSample(.65) && RenderSample(.73) && burst.GlobalPosition.IsEqualApprox(impact) && !RenderSample(.5),
                        "Offline frame synchronization includes delayed world-space cues and seeks them backward");
                }
                finally { _editor.exporting = false; }

                using var navigation = collisionNodes["direction"].AsGodotDictionary();
                navigation["direction_source"] = 1;
                bool staleDirection = !ParticleCueGraph.HasCurrentBake(driven);
                Model.edit_property(particleActor, ActorType(type), ParticleEmitterStack.Property, scheduled);
                Check(staleDirection && Sample(.75) && WorldDirection().IsEqualApprox(Vector3.Forward) &&
                    Sample(.28) && burstMaterial.Direction.IsEqualApprox(originalDirection),
                    "Impact velocity directs emission and a record without velocity keeps the authored direction");

                var windRuntime = (EnvironmentActorRuntime)_editor._runtime_for_clip(sharedWind.id)!;
                var windActor = Model.actor_for_id(sharedWind.actor_id)!;
                var storm = windRuntime.source_document!.climate;
                storm.weather = 3;
                storm.weather_intensity = 1;
                storm.lightning_interval = 1;
                storm.lightning_spread = 0;
                windActor.set_value("include_atmosphere", true);
                windActor.set_value("position", new Vector3(2, 0, 4));
                using var eventNode = collisionNodes["trigger"].AsGodotDictionary();
                eventNode["event_kind"] = "lightning";
                eventNode.Remove("maximum_energy");
                eventNode["source_actor"] = windActor.id;
                using var lightningBake = ParticleCueGraph.Bake(driven);
                driven[ParticleCueGraph.BakeProperty] = lightningBake;
                scheduled["graph"] = driven;
                Model.edit_property(particleActor, ActorType(type), ParticleEmitterStack.Property, scheduled);
                double strike = EnvironmentClimateOperations.RecentStrike(storm, .8)!.Value.Time;
                bool LightningSample(double time)
                {
                    canvas.playhead = time;
                    _editor._evaluate_runtimes();
                    return burst.Visible;
                }
                Check(!LightningSample(strike + .05) && LightningSample(strike + .15) &&
                    burst.GlobalPosition.IsEqualApprox(windRuntime.content!.GlobalPosition) &&
                    !LightningSample(strike - .05) && LightningSample(strike + .15) && !LightningSample(strike + .35),
                    "An environment lightning event drives its delayed graph emitter at the strike position, including rewind");
                windActor.set_value("climate_weather", 1);
                Check(!LightningSample(strike + .15), "A clear-weather override suppresses the lightning cue");
                windActor.set_value("include_atmosphere", false);
            }
            particleClip.start_time = 100;
        }
        sharedWind.start_time = 100;
        _editor._evaluate_runtimes();
        DirAccess.RemoveAbsolute(windAsset);
        var mainWindow = GetWindow();
        int addedRecipe = -1;
        ParticleRecipeBrowser.Open(mainWindow, true, recipe => addedRecipe = recipe);
        var canvasLibrary = mainWindow.GetNode<ConfirmationDialog>("ParticleRecipeBrowser");
        await Frames();
        var canvasPreview = (SubViewport)canvasLibrary.FindChild("PreviewViewport", true, false)!;
        Check(canvasPreview.TransparentBg && canvasPreview.FindChildren("*", "GPUParticles2D", true, false)
            .OfType<GpuParticles2D>().Any(emitter => emitter.Visible && emitter.Emitting),
            "The canvas effect library plays isolated 2D emitters");
        canvasLibrary.GetCancelButton().EmitSignal(BaseButton.SignalName.Pressed);
        await Frames();
        Check(addedRecipe < 0 && !GodotObject.IsInstanceValid(canvasLibrary), "Cancelling the library leaves the scene unchanged and frees its preview");
        var colliderClip = Add("basic_shape", new Settings
        {
            [new StringName("particle_collider")] = true,
            [new StringName("box_size")] = new Vector3(4, 1, 3)
        });
        var colliderRuntime = (BasicActorRuntime)_editor._runtime_for_clip(colliderClip.id)!;
        _editor._evaluate_runtimes();
        var particleCollider = colliderRuntime.content!.GetNodeOrNull<GpuParticlesCollisionBox3D>("ParticleBoundsCollider");
        Check(particleCollider?.Size == new Vector3(4, 1, 3), "Basic Shape particle collision follows the actual primitive bounds");
        colliderClip.start_time = 100;
        await VerifyParticleForceVolumes();
        await VerifyParticleCollisions2D();
        await VerifyNativeSubEmitters();
        await SceneMedia();
    }

    private async Task VerifyEmitterStackPreset(AcceptDialog dialog, ActorData actor, string[] forcePath,
        Func<bool> currentBake, Func<double, bool> inWindow)
    {
        string path = $"user://particle_stack_{ActorData.new_id()}.tres";
        string singlePath = $"user://particle_emitter_{ActorData.new_id()}.tres";
        void Press(string text) => dialog.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(button => button.Text == text).EmitSignal(BaseButton.SignalName.Pressed);

        try
        {
            Press("Save stack preset…");
            dialog.GetChildren().OfType<ActorProjectResourceSaveDialog>().Single()._resolve(path);
            await Frames();
            using var preset = ResourceLoader.Load<ParticleEmitterPreset>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(preset != null && preset.CanApply(false) && !preset.CanApply(true) && preset.tracks.Count > 0,
                "The emitter editor saves a typed spatial preset with its nested animation tracks");
            var originalTrack = actor.animation_track(forcePath)!;
            string originalKey = originalTrack.keys[0].id;
            // A healthy embedded mesh should not block normal loading; the
            // explicit review workflow must still list it and allow cancellation.
            Press("Review preset…");
            dialog.GetChildren().OfType<ActorProjectFilePicker>().Single()._resolve(path);
            await Frames();
            var review = dialog.GetNodeOrNull<ConfirmationDialog>("ParticlePresetReview");
            Check(review != null && actor.animation_track(forcePath)?.keys[0].id == originalKey &&
                review.FindChildren("*", "ItemList", true, false).OfType<ItemList>()
                    .Any(items => Enumerable.Range(0, items.ItemCount).Any(i => items.GetItemText(i).Contains("Embedded"))),
                "Explicit preset review lists embedded assets without editing the scene");
            if (review != null) review.GetCancelButton().EmitSignal(BaseButton.SignalName.Pressed);
            await Frames();
            Check(dialog.GetNodeOrNull<ConfirmationDialog>("ParticlePresetReview") == null &&
                actor.animation_track(forcePath)?.keys[0].id == originalKey && currentBake(),
                "Cancelling dependency review preserves the emitter, animation and bake");
            Press("Load preset…");
            var picker = dialog.GetChildren().OfType<ActorProjectFilePicker>().Single();
            Check(picker.allowed_native_types.SequenceEqual(new[] { nameof(ParticleEmitterPreset) }),
                "The emitter stack uses a typed project file picker");
            picker._resolve(path);
            await Frames();
            var importedTrack = actor.animation_track(forcePath);
            Check(dialog.GetNodeOrNull<ConfirmationDialog>("ParticlePresetReview") == null &&
                importedTrack?.keys[0].id != originalKey && importedTrack?.keys.Count == originalTrack.keys.Count &&
                currentBake() && inWindow(.65) && !inWindow(.8),
                "Loading an emitter preset restores animation and the compiled event schedule with independent key IDs");
            Model.undo();
            Check(actor.animation_track(forcePath)?.keys[0].id == originalKey, "Undo restores the exact pre-preset emitter state");
            Model.redo();
            Check(actor.animation_track(forcePath)?.keys[0].id == importedTrack?.keys[0].id && currentBake(),
                "Redo reapplies the preset including the saved cue bake");

            Press("Save emitter preset…");
            dialog.GetChildren().OfType<ActorProjectResourceSaveDialog>().Single()._resolve(singlePath);
            await Frames();
            using var single = ResourceLoader.Load<ParticleEmitterPreset>(singlePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(single is { single_emitter: true } && single.tracks.Count == 1, "The selected animated emitter saves independently");
            Press("Load preset…");
            dialog.GetChildren().OfType<ActorProjectFilePicker>().Single()._resolve(singlePath);
            await Frames();
            var appended = actor.animation_tracks.SingleOrDefault(track => ParticleEmitterPreset.IsEmitterTrack(track) && track.path[2] != "one");
            Check(appended != null && appended.path[3] == forcePath[3] && currentBake(),
                "Loading one emitter appends a fresh ID with remapped keys and keeps the existing event graph");
            Model.undo();
            Check(appended != null && actor.animation_track(appended.path) == null && currentBake(),
                "Undo removes the appended emitter and its animation in one action");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            DirAccess.RemoveAbsolute(singlePath);
        }
    }

    private async Task SceneMedia()
    {
        string ffmpeg = ActorVideo.executable("ffmpeg");
        if (ffmpeg.Length == 0) throw new InvalidOperationException("The media fixture requires FFmpeg.");
        var sound = ActorType("audio").create_actor();
        sound.set_value("pitch", 1.25);
        sound.set_value("fade_in", 0.1);
        using var clip = ActorClip.create(sound, 0.2, 0.5);
        clip.playback_speed = 1.5;
        string filter = ActorSceneExporter._audio_filter(sound, clip, 0, 0.5);
        var logs = new Godot.Collections.Array();
        int result = OS.Execute(ffmpeg, new[] { "-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=s=16x16:r=24:d=1",
            "-f", "lavfi", "-i", "sine=d=1", "-filter_complex", filter, "-map", "[a0]", "-f", "null", "-" }, logs, true);
        Check(result == 0, $"FFmpeg accepts trim, pitch, speed, gain and fade ({string.Join("", logs.Select(line => line.AsString()))})");
        clip.source_offset = .15;
        sound.set_value("fade_in", 0.0);
        sound.set_value("pitch", 1.0);
        AddAudioKeys(sound, "muted", (0, true), (.30, false));
        AddAudioKeys(sound, "pan", (0, -1.0), (.60, 1.0));
        AddAudioKeys(sound, "volume_db", (0, -18.0), (.60, 0.0));
        string automation = ActorSceneExporter._audio_filter(sound, clip, 0, .5);
        string samplesPath = ProjectSettings.GlobalizePath($"user://scene_gain_{ActorData.new_id()}.f32le");
        try
        {
            logs.Clear();
            result = OS.Execute(ffmpeg, new[] { "-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=s=16x16:r=24:d=1",
                "-f", "lavfi", "-i", "sine=d=1", "-filter_complex", automation, "-map", "[a0]", "-f", "f32le", samplesPath }, logs, true);
            var samples = Godot.FileAccess.GetFileAsBytes(samplesPath);
            double Rms(double time, int channel)
            {
                int start = (int)(time * 44100) * 8 + channel * 4;
                if (samples.Length < start + 4000) return double.NaN;
                return Math.Sqrt(Enumerable.Range(0, 500).Average(i => Math.Pow(
                    BinaryPrimitives.ReadSingleLittleEndian(samples.AsSpan(start + i * 8, 4)), 2)));
            }
            double early = Rms(.36, 0), late = Rms(.59, 1);
            Check(result == 0 && Rms(.27, 0) < .00001 && early > .002 && Rms(.36, 1) < .00001 &&
                Rms(.59, 0) < .00001 && late > 6 * early,
                $"Offline audio follows source-relative mute, gain and pan after trimming, retiming and timeline delay ({result}, {early:F5}, {late:F5})");
        }
        finally { DirAccess.RemoveAbsolute(samplesPath); }
        var pcm = new byte[4410 * 4];
        for (int frame = 0; frame < 4410; frame++)
        {
            short sample = (short)Math.Round(Math.Sin(frame * Math.Tau * 440 / 44100) * 10000);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(frame * 4, 2), sample);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(frame * 4 + 2, 2), sample);
        }
        using var wav = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, Stereo = true, MixRate = 44100, Data = pcm };
        Model.selected_layer = Model.clips.Count;
        var animatedClip = Model.create_actor(ActorType("audio"), 0, new Settings { [new StringName("audio")] = wav })!;
        var animatedSound = Model.actor_for_id(animatedClip.actor_id)!;
        animatedSound.set_value("muted", true);
        AddAudioKeys(animatedSound, "muted", (0, false), (.04, true));
        _editor.set_video_duration(0.08);
        string path = $"user://scene_media_{ActorData.new_id()}.mp4";
        try
        {
            string error = (await Resolve(ActorSceneExporter.render(_editor, path, 64, 64, 24))).AsString();
            Check(error.Length == 0 && Godot.FileAccess.FileExists(path), $"Scene frames render into a tiny local media fixture ({error})");
            using var media = ActorVideo.info(path);
            Check(media.TryGetValue("audio", out var audio) && audio.AsBool(), "The synthetic clip contains audio audible before its last keyed mute");
        }
        finally { DirAccess.RemoveAbsolute(path); }

        string thunderPath = $"user://scene_thunder_{ActorData.new_id()}.wav";
        string stormPath = $"user://scene_storm_{ActorData.new_id()}.tres";
        string decoded = $"user://scene_thunder_{ActorData.new_id()}.f32";
        using var climate = new EnvironmentClimate
        {
            weather = 3, weather_intensity = 1, lightning_interval = 1,
            thunder_audio = thunderPath, thunder_gain = -6, thunder_delay = .115
        };
        using var environment = new KiwiEnvironmentDocument { climate = climate };
        try
        {
            if (wav.SaveToWav(thunderPath) != Error.Ok || ResourceSaver.Save(environment, stormPath) != Error.Ok)
                throw new InvalidOperationException("Could not create the scene thunder fixture.");
            double cue = EnvironmentClimateOperations.RecentStrike(climate, .75)!.Value.Time + climate.thunder_delay;
            Model.selected_layer = Model.clips.Count;
            var stormClip = Model.create_actor(ActorType("environment_asset"), 0, new Settings
            {
                [new StringName("environment_path")] = stormPath,
                [new StringName("include_atmosphere")] = true
            })!;
            stormClip.duration = cue + .065;
            _editor.set_video_duration(cue + .18);
            using var options = new Settings { ["motion_samples"] = 2 };
            string error = (await Resolve(ActorSceneExporter.render(_editor, path, 64, 64, 24, default, options))).AsString();
            Check(error.Length == 0, $"Storm scene renders the local media fixture ({error})");
            if (error.Length == 0)
            {
                result = OS.Execute(ffmpeg, new[] { "-nostdin", "-v", "error", "-y", "-i", ProjectSettings.GlobalizePath(path),
                    "-vn", "-af", "apad=whole_dur=1", "-ac", "2", "-ar", "44100", "-f", "f32le", ProjectSettings.GlobalizePath(decoded) });
                var samples = Godot.FileAccess.GetFileAsBytes(decoded);
                double Rms(double time)
                {
                    int start = (int)(time * 44100) * 8;
                    if (samples.Length < start + 2560) return double.NaN;
                    return Math.Sqrt(Enumerable.Range(0, 320).Average(i =>
                        Math.Pow(BinaryPrimitives.ReadSingleLittleEndian(samples.AsSpan(start + i * 8, 4)), 2)));
                }
                double before = Rms(cue - .06), during = Rms(cue + .025), after = Rms(cue + .095);
                Check(result == 0 && before < .001 && during > .06 && after < .001,
                    $"Offline thunder respects the exact cue, gain and trimmed environment lifetime ({before:F5}, {during:F5}, {after:F5})");
            }
        }
        finally
        {
            foreach (string file in new[] { path, thunderPath, stormPath, decoded }) DirAccess.RemoveAbsolute(file);
        }

        static void AddAudioKeys(ActorData actor, string property, params (double Time, Variant Value)[] points)
        {
            var track = new ActorAnimationTrack { path = new[] { property } };
            foreach (var point in points)
                track.keys.Add(new ActorKeyframe { time = point.Time, value = point.Value, interpolation = ActorKeyframe.Interpolation.STEP });
            actor.animation_tracks.Add(track);
        }
    }

    private async Task DestinationAndImageTabs(string folder)
    {
        var export = _workspace.FindChildren("*", "Button", true, false).OfType<ActorSceneExportButton>().Single();
        export._open();
        Check(export.panel?.Visible == true, "Video settings open as a persistent editor panel");
        export._set_destination("res://Exports/Scene.mp4");
        Check(export.panel!.Visible && export.destination_label!.Text.Contains("Scene.mp4") && export.destination_label.Text.Contains("Exports") &&
            export.status_label!.Text.Contains("Ready to export"), "Destination keeps export settings visible and confirms path");
        async Task SelectProject(string path, bool cancelled)
        {
            export._choose_project();
            await Frames(1);
            var dialog = export.GetChildren().OfType<ActorProjectResourceSaveDialog>().Single(item => item.Visible);
            dialog._resolve(new Settings { ["cancelled"] = cancelled, ["embedded"] = false, ["path"] = path });
            await Frames();
        }
        await SelectProject("res://Exports/Chosen.mp4", false);
        bool ProjectSelected() => export.project_button!.Text.StartsWith("✓");
        bool AnywhereSelected() => export.computer_button!.Text.StartsWith("✓");
        Check(export.panel.Visible && export.destination_label!.Text.Contains("Chosen.mp4") && ProjectSelected() && !AnywhereSelected(),
            "Returning from project picker retains settings and marks Project files");
        export._set_destination("C:/Videos/Scene.mp4", "anywhere");
        Check(!ProjectSelected() && AnywhereSelected(), "Choosing Anywhere highlights Anywhere");
        await SelectProject("", true);
        Check(!ProjectSelected() && AnywhereSelected(), "Cancelling destination changes retains the prior choice");
        export._close();
        string png = folder.PathJoin("Image.png");
        using var image = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
        image.Fill(Colors.Red);
        Check(image.SavePng(png) == Error.Ok && _tabs.open_image(png), "Project image opens in its own workspace tab");
        var studio = (KiwiImageWorkspace)_tabs.image_workspace!;
        int count = _tabs.documents.Count;
        Check(studio.Visible && studio.document?.canvas_size.X == 8 && _tabs.open_image(png) && _tabs.documents.Count == count, "Opening a second time focuses the existing image tab");
        studio._action(Callable.From(() =>
        {
            image.Fill(Colors.Blue);
            studio.document!.layers[0].texture = ImageTexture.CreateFromImage(image);
        }));
        Color Pixel() => studio.document!.layers[0].texture!.GetImage().GetPixel(0, 0);
        Check(Tab["dirty"].AsBool(), "Image edits mark the image tab unsaved");
        studio.undo();
        Check(Pixel() == Colors.Red, "Undo restores image pixels");
        studio.redo();
        Check(Pixel() == Colors.Blue, "Redo restores edited pixels");
        string path = folder.PathJoin("Image Document.tres");
        Check(ResourceSaver.Save(studio.document!, path) == Error.Ok, "Native image document saves");
        _tabs._filesystem_resource_opened(path);
        Check(studio.Visible && studio.path == path, "Filesystem opens native images in Image Studio");
    }
}
