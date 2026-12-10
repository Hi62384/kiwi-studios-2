using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using VectorSamples = System.Collections.Generic.List<Godot.Vector3[]>;

public partial class GrowthIntegrationTest : Node
{
    [Export(PropertyHint.Enum, "Separate Sources,Scene Frames,Groom Workspace,Posed Growth,Guide Physics,Surface Growth")] public int Suite { get; set; }
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async void Run()
    {
        try
        {
            switch (Suite)
            {
                case 0: await SeparateSources(); break;
                case 1: await SceneFrames(); break;
                case 2: await GroomWorkspace(); break;
                case 3: await PosedGrowth(); break;
                case 4: await GuidePhysics(); break;
                case 5: await SurfaceGrowth(); break;
                default: throw new InvalidOperationException("Unknown growth integration fixture.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        for (int frame = 0; frame < 3; frame++)
        {
            await Frames();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"GROWTH_INTEGRATION suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task Frames(int count = 1)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task<Variant> Resolve(Variant result)
    {
        if (result.VariantType != Variant.Type.Signal) return result;
        var signal = result.AsSignal();
        var args = await ToSignal(signal.Owner, signal.Name);
        return args.Length == 1 ? args[0] : default;
    }

    private static KiwiTimelinePhysics Physics(ActorTimelineEditor editor) => (KiwiTimelinePhysics)editor.physics;
    private static Vector3[] Points(ActorTimelineEditor editor, ActorData actor) =>
        Physics(editor).display_states[actor.id].AsGodotDictionary()["points"].AsVector3Array();

    private async Task Seek(ActorTimelineEditor editor, double time)
    {
        editor.canvas!.playhead = time;
        editor._evaluate_runtimes();
        ulong deadline = Time.GetTicksMsec() + 20000;
        while (Physics(editor).pending && Time.GetTicksMsec() < deadline)
        {
            await Frames();
            editor._evaluate_runtimes();
        }
        if (Physics(editor).pending) throw new TimeoutException($"Growth timeline failed to settle at {time}.");
    }

    private static KiwiModelComponent AddGroom(KiwiModelSession session, Vector3 dimensions, string title)
    {
        session.add("Plane", new Settings { ["size"] = dimensions });
        string error = KiwiSurfaceGrowth.add(session, 0);
        if (error.Length > 0) throw new InvalidOperationException(error);
        var component = session.primary()!;
        component.title = title;
        return component;
    }

    private static void Import(ActorTimelineEditor editor, string source)
    {
        using var meshPath = new StringName("mesh_path");
        editor.model.create_actor(editor.registry.get_definition("basic_mesh")!, 0, new Settings { [meshPath] = source });
    }

    private static void ConfigurePhysics(ActorData actor, Vector3 wind, int particles) =>
        actor.values["physics"] = new Settings { ["enabled"] = true, ["gravity"] = 1.0, ["wind"] = wind, ["collision"] = false,
            ["particles"] = particles, ["recovery"] = 5.0, ["radius"] = 0.01 };

    private async Task SeparateSources()
    {
        using var session = new KiwiModelSession();
        var hair = AddGroom(session, Vector3.One, "Hair test");
        hair.growth!.settings["density"] = 12.0;
        var feather = hair.copy_component(true);
        feather.id = ActorData.new_id();
        feather.title = "Feather test";
        feather.growth!.settings["type"] = 2;
        feather.growth.settings["length"] = 0.5;
        feather.growth.settings["width"] = 0.12;
        feather.growth.revision++;
        session.document.components.Add(feather);
        session.document.prepare_growth();

        const string path = "user://growth multi-source.tres";
        if (ResourceSaver.Save(session.document, path) != Error.Ok) throw new InvalidOperationException("Could not save growth source.");
        var editor = new ActorTimelineEditor();
        var viewport = new SubViewport { OwnWorld3D = true, Size = new Vector2I(640, 400) };
        AddChild(editor);
        AddChild(viewport);
        editor.runtime_holder = new Node3D();
        viewport.AddChild(editor.runtime_holder);
        try
        {
            Import(editor, path);
            editor.model.selected_layer = editor.model.clips.Max(clip => clip.layer) + 1;
            Import(editor, path);
            await Frames(2);
            var growth = editor.model.actors.Where(actor =>
                actor.values.TryGetValue("is_surface_growth", out Variant flag) && flag.AsBool()).ToArray();
            Check(growth.Length == 4, "Two source models keep separate hair and feather actor ownership");
            if (growth.Length != 4) return;
            for (int index = 0; index < growth.Length; index++)
            {
                var actor = growth[index];
                ConfigurePhysics(actor, new Vector3(index, 0, 0), 4);
                var parent = editor.model.actor_for_id(actor.parent_id)!;
                string[] key = { "position" };
                editor.model.playhead_time = 0;
                editor.model.add_keyframe(parent, key, "Source position", new Vector3(index * 2, 0, 0));
                editor.model.playhead_time = 1;
                editor.model.add_keyframe(parent, key, "Source position", new Vector3(index * 2, 0, 1 + index));
            }
            var physics = Physics(editor);
            physics.mark_dirty();
            await Seek(editor, 0.5);
            var positions = growth.ToDictionary(actor => actor.id, actor => Points(editor, actor));
            bool attached = true;
            foreach (var actor in growth)
            {
                var pins = KiwiGrowthPhysics.pins(physics, actor.id, 0.5);
                attached &= pins.Count > 0 && pins.All(pin =>
                    positions[actor.id][pin.Key.AsInt32()].IsEqualApprox(pin.Value.AsVector3()));
            }
            Check(attached, "All guide roots follow their respective animated source");
            Check(growth.Skip(1).All(actor => !positions[actor.id].SequenceEqual(positions[growth[0].id])),
                "Separate animation and forces maintain independent guide states");
            var error = await Resolve(physics.bake_group(editor, 0, 1, 30));
            Check(error.AsString().Length == 0, "All guides bake as a deterministic group");
            Check(growth.All(actor =>
            {
                var baked = actor.values["physics"].AsGodotDictionary()["bake"].AsGodotDictionary()["cache"].As<KiwiPhysicsBakeCache>();
                return baked.frame(15)[actor.id].AsGodotDictionary()["points"].AsVector3Array().SequenceEqual(positions[actor.id]);
            }), "Baking preserves each corresponding live guide trajectory");
            await Seek(editor, 0.1);
            await Seek(editor, 0.5);
            Check(growth.All(actor => Points(editor, actor).SequenceEqual(positions[actor.id])),
                "Backward seeking maintains separate model state");
        }
        finally
        {
            Physics(editor).dispose();
            editor.model.history.ClearHistory();
            editor.QueueFree();
            viewport.QueueFree();
            session._undo.Clear();
            session._redo.Clear();
            await Frames();
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task SceneFrames()
    {
        GetTree().Root.Size = new Vector2I(1400, 900);
        GetTree().Root.GuiEmbedSubwindows = true;
        string folder = ProjectSettings.GlobalizePath($"user://growth_frames_{ActorData.new_id()}");
        string projectPath = folder.PathJoin(".proj/Project.tres");
        DirAccess.MakeDirRecursiveAbsolute(projectPath.GetBaseDir().PathJoin(".trash"));
        using var project = Project.create("Growth validation");
        if (ResourceSaver.Save(project, projectPath) != Error.Ok) throw new InvalidOperationException("Could not save isolated project.");
        project.TakeOverPath(projectPath);
        StaticData.set_loaded_project(project);
        using var session = new KiwiModelSession();
        var growth = AddGroom(session, new Vector3(0.8f, 1, 0.8f), "Baked render hair").growth!;
        growth.settings["density"] = 150.0;
        growth.settings["length"] = 0.4;
        growth.rendering["gpu_threshold"] = 1;
        growth.appearance!.emission = new Color(0.2f, 0.5f, 0.1f);
        session.document.prepare_growth();
        string source = folder.PathJoin("Hair.tres");
        if (ResourceSaver.Save(session.document, source) != Error.Ok) throw new InvalidOperationException("Could not save the groom.");
        var main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
        AddChild(main);
        ActorTimelineEditor? editor = null;
        try
        {
            await Frames(12);
            editor = (ActorTimelineEditor)((ActorSceneTabs)GetTree().GetFirstNodeInGroup("actor_scene_tabs")).timeline!;
            Import(editor, source);
            await Frames(4);
            var actor = editor.model.actors.FirstOrDefault(candidate => candidate.display_name == "Baked render hair");
            Check(actor != null, "Native scene instantiates the groom for frame rendering");
            if (actor == null) return;
            ConfigurePhysics(actor, new Vector3(3, 0, 0), 8);
            var physics = Physics(editor);
            physics.mark_dirty();
            var error = await Resolve(physics.bake_group(editor, 0, 0.3, 60));
            Check(error.AsString().Length == 0, "Guide simulation bakes before rendering");
            var viewport = editor.runtime_holder!.GetViewport();
            var lens = viewport.GetCamera3D();
            lens.GlobalPosition = new Vector3(0, 1, 2);
            lens.LookAt(new Vector3(0, 0.2f, 0));
            editor.set_video_duration(0.25);
            var snapshots = new VectorSamples[] { new(), new() };
            for (int pass = 0; pass < 3; pass++)
            {
                int fps = pass == 1 ? 24 : 12;
                using var options = pass == 2 ? new Settings { ["motion_samples"] = 2, ["shutter"] = 0.5 } : new Settings();
                string path = folder.PathJoin($"test-growth-{pass}.mp4");
                var progress = Callable.From<int, int, string>((frame, _, stage) =>
                {
                    if (stage == "Rendering" && (pass == 0 || (pass == 1 && (frame - 1) % 2 == 0)))
                        snapshots[pass].Add(Points(editor, actor));
                });
                try
                {
                    error = await Resolve(ActorSceneExporter.render(editor, path, 192, 108, fps, progress, options));
                    Check(error.AsString().Length == 0 && FileAccess.FileExists(path), $"Synthetic scene clip renders at {fps} fps");
                    using var info = ActorVideo.info(path);
                    Check(info.TryGetValue("duration", out Variant duration) && Math.Abs(duration.AsDouble() - 0.25) < 0.05,
                        "Clip duration survives temporal sampling");
                }
                finally { DirAccess.RemoveAbsolute(path); }
            }
            Check(snapshots[0].Count > 0 && snapshots[0].Count == snapshots[1].Count &&
                snapshots[0].Zip(snapshots[1]).All(pair => pair.First.SequenceEqual(pair.Second)),
                "Baked guide samples match at corresponding timestamps across frame rates");
            Check(!viewport.HasMeta("kiwi_final_growth"), "Frame rendering restores interactive quality");
        }
        finally
        {
            if (editor != null)
            {
                Physics(editor).dispose();
                editor.model.history.ClearHistory();
            }
            main.QueueFree();
            await Frames(5);
            StaticData.set_loaded_project(null);
            session._undo.Clear();
            session._redo.Clear();
            DirAccess.RemoveAbsolute(source);
        }
    }

    private async Task GroomWorkspace()
    {
        var window = GetTree().Root;
        window.Size = new Vector2I(1600, 1000);
        window.GuiEmbedSubwindows = true;
        var workspace = new KiwiModelWorkspace();
        AddChild(workspace);
        try
        {
            await Frames(8);
            var session = workspace.session;
            var source = session.add("Plane", new Settings { ["size"] = new Vector3(2, 1, 2) })!;
            string sourceId = source.id;
            var sourceVertices = (Vector3[])source.mesh!.vertices.Clone();
            await Frames(5);
            Check(workspace.context.FindChildren("*", "Button", owned: false).OfType<Button>()
                .Any(button => button.Text == "Surface growth…"), "Modeling workspace exposes surface growth");
            Check(KiwiSurfaceGrowth.add(session, 0).Length == 0, "Surface growth generates in the running workspace");
            await Frames(8);
            string growthId = session.primary()!.id;
            KiwiSurfaceGrowthData Current() => session.document.component(growthId)!.growth!;
            var toggle = workspace.properties.FindChild("GrowthGroomMode", owned: false) as CheckButton;
            Check(toggle != null, "Growth component exposes Groom mode controls");
            if (toggle == null) return;
            toggle.ButtonPressed = true;
            await Frames(5);

            var canvas = workspace.canvas;
            var tool = (KiwiGroomTool)canvas.groom_tool;
            canvas.camera.GlobalPosition = new Vector3(0, 3, 4);
            canvas.camera.LookAt(Vector3.Zero);
            tool.tool = "Comb";
            tool.radius = 0.65;
            tool.strength = 0.8;
            void ButtonInput(Vector2 point, bool pressed)
            {
                point = canvas.GetGlobalTransformWithCanvas() * point;
                using var input = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = pressed, Position = point, GlobalPosition = point };
                window.PushInput(input, true);
            }
            void Motion(Vector2 point)
            {
                point = canvas.GetGlobalTransformWithCanvas() * point;
                using var input = new InputEventMouseMotion { ButtonMask = MouseButtonMask.Left, Position = point, GlobalPosition = point };
                window.PushInput(input, true);
            }
            Vector2 start = canvas.project(new Vector3(-0.3f, 0, 0));
            Vector2 end = canvas.project(new Vector3(0.3f, 0, 0));
            ButtonInput(start, true);
            for (int step = 1; step <= 5; step++)
            {
                Motion(start.Lerp(end, step / 5f));
                await Frames();
            }
            ButtonInput(end, false);
            await Frames(5);
            var layers = Current().groom_layers;
            Check(layers.Count == 1 && layers[0]["changes"].AsGodotDictionary().Count > 0,
                "Real viewport brushing commits one sparse grooming layer");
            if (layers.Count == 0) return;
            using var final = ((Godot.Collections.Array)layers).Duplicate(true);
            session.undo();
            await Frames(5);
            Check(Current().groom_layers.Count == 0, "One undo restores the entire brush gesture");
            session.redo();
            await Frames(5);
            Check(((Godot.Collections.Array)Current().groom_layers).RecursiveEqual(final), "Redo restores the sparse groom");

            int count = Current().groom_layers.Count;
            tool.drawing = true;
            tool.component_id = growthId;
            tool.stroke_id = "cancel";
            tool.apply_at(Current(), Vector3.Zero, new Vector3(0.1f, 0, 0), Vector3.Up);
            tool.finish(true);
            Check(Current().groom_layers.Count == count, "Cancellation discards uncommitted grooming");
            Check(session.document.component(sourceId)!.mesh!.vertices.SequenceEqual(sourceVertices), "Grooming preserves the base surface");

            // An explicit individual edit retains precedence over old
            // layers, but a new brush must still be able to change it.
            var targetRoot = Current().roots[0];
            string directId = targetRoot["id"].AsString();
            Current().individual[directId] = new Settings { ["length"] = .2 };
            Current().revision++;
            double DirectLength() => KiwiSurfaceGrowth.style(Current(), targetRoot)["length"].AsDouble();
            tool.tool = "Grow";
            tool.radius = .05; tool.value = .3; tool.strength = 1; tool.through = true;
            tool.drawing = true; tool.component_id = growthId; tool.stroke_id = "direct-grow";
            tool.apply_at(Current(), targetRoot["position"].AsVector3(), Vector3.Zero, Vector3.Up);
            Check(Math.Abs(DirectLength() - .5) < .0001, "Brush preview updates individually edited strand length");
            tool.finish(false);
            Check(Math.Abs(DirectLength() - .5) < .0001, "Commit preserves the direct strand brush preview");
            session.undo();
            Check(Math.Abs(DirectLength() - .2) < .0001, "Undo restores the previous individual strand length");
            session.redo();
            Check(Math.Abs(DirectLength() - .5) < .0001, "Redo restores the direct strand brush change");
            tool.drawing = true; tool.component_id = growthId; tool.stroke_id = "direct-cancel";
            tool.apply_at(Current(), targetRoot["position"].AsVector3(), Vector3.Zero, Vector3.Up);
            tool.finish(true);
            Check(Math.Abs(DirectLength() - .5) < .0001, "Cancelling a direct brush restores its original length");
            Current().individual.Remove(directId); Current().revision++;
            tool.radius = .65; tool.strength = .8; tool.through = false;
            tool.tool = "Guide";
            tool.create_guide(0);
            await Frames(5);
            string guideId = tool.selected_guide;
            Vector3[] Guide() => Current().guides[guideId].AsGodotDictionary()["points"].AsVector3Array();
            Vector3 before = Guide()[3];
            Vector2 handle = canvas.project(tool.guide_frame() * before);
            ButtonInput(handle, true);
            Vector2 target = handle + new Vector2(20, 0);
            Motion(target);
            await Frames();
            ButtonInput(target, false);
            await Frames(5);
            Vector3[] points = Guide();
            Check(points[0] == Vector3.Zero && points[3] != before, "Dragging a guide changes its curve and preserves its root");
            session.undo();
            await Frames(5);
            Check(Guide()[3].IsEqualApprox(before), "One undo restores the entire guide drag");
            var rotate = workspace.properties.FindChild("GrowthRotateGuide", owned: false) as CheckButton;
            Check(rotate != null, "Guide inspector exposes the viewport rotation mode");
            if (rotate == null) return;
            rotate.ButtonPressed = true;
            using var picking = new ModelViewportPicking();
            var frame = tool.guide_frame();
            using var rings = picking.GizmoAt(canvas, frame.Origin, frame.Basis.Orthonormalized(), 68);
            var axes = rings["axes"].AsGodotArray();
            int rotationAxis = Enumerable.Range(0, 3).MaxBy(axis => Math.Abs(axes[axis].AsVector3().Dot(canvas.camera.GlobalBasis.Z)));
            var curves = rings["rings"].AsGodotArray().Select(entry => entry.AsVector2Array()).ToArray();
            var ring = curves[rotationAxis];
            float RingSeparation(Vector2 point) => curves.Where((_, index) => index != rotationAxis)
                .Min(other => Enumerable.Range(0, other.Length - 1).Min(index =>
                    point.DistanceTo(Geometry2D.GetClosestPointToSegment(point, other[index], other[index + 1]))));
            int startIndex = Enumerable.Range(0, 64).MaxBy(index => RingSeparation(ring[index]));
            Vector2 ringStart = ring[startIndex], ringEnd = ring[(startIndex + 8) % 64];
            ButtonInput(ringStart, true);
            await Frames();
            Check(tool.RotationDrag?.Axis == rotationAxis, "The most visible rotation ring captures the pointer on its axis");
            Motion(ringEnd);
            await Frames();
            ButtonInput(ringEnd, false);
            await Frames(5);
            Vector3 GuideRotation()
            {
                using var guide = Current().guides[guideId].AsGodotDictionary();
                return guide.TryGetValue("rotation", out var value) ? value.AsVector3() : Vector3.Zero;
            }
            Vector3 rotation = GuideRotation();
            Vector3 axisDirection = Vector3.Zero;
            axisDirection[rotationAxis] = 1;
            using var geometry = new SurfaceGrowthGeometry();
            using var shaped = Current().guides[guideId].AsGodotDictionary();
            var handleFrame = geometry.GuideHandleFrame(tool, shaped);
            Basis actualRotation = Basis.FromEuler(rotation);
            float angleError = actualRotation.GetRotationQuaternion().AngleTo(new Basis(axisDirection, Mathf.Pi / 4).GetRotationQuaternion());
            Check(angleError < Mathf.DegToRad(2) &&
                Guide()[3].IsEqualApprox(before) && (handleFrame * Guide()[0]).IsEqualApprox(frame.Origin) &&
                (handleFrame * Guide()[3]).IsEqualApprox(frame * (actualRotation * before)),
                $"Dragging a rotation ring turns the visible guide at its root without rewriting its control points " +
                $"(axis {rotationAxis}, rotation {rotation}, error {Mathf.RadToDeg(angleError):F2} degrees)");
            session.undo();
            await Frames(5);
            Check(GuideRotation().IsZeroApprox(), "Undo clears the guide rotation in one action");
            session.redo();
            await Frames(5);
            Check(GuideRotation().IsEqualApprox(rotation), "Redo restores the guide rotation");
            int actions = session._undo.Count;
            ButtonInput(ringStart, true);
            await Frames();
            Motion(ringEnd);
            await Frames();
            Check(!GuideRotation().IsEqualApprox(rotation), "Guide rotation updates during the drag");
            using var escape = new InputEventKey { Keycode = Key.Escape, Pressed = true };
            tool.handle(escape);
            ButtonInput(ringEnd, false);
            await Frames(5);
            Check(GuideRotation().IsEqualApprox(rotation) && session._undo.Count == actions,
                "Cancelling a guide rotation restores its preview without adding an undo entry");
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = window.GetTexture().GetImage();
            Check(image.SavePng("user://growth_workspace.png") == Error.Ok, "The growth workspace renders");
        }
        finally
        {
            workspace.session._undo.Clear();
            workspace.session._redo.Clear();
            workspace.QueueFree();
            await Frames(5);
        }
    }

    private async Task PosedGrowth()
    {
        using var session = new KiwiModelSession();
        var body = session.add("Cylinder", new Settings { ["radius"] = 0.4, ["height"] = 2.0, ["segments"] = 8 })!;
        using var rig = KiwiRigEditor.for_session(session);
        rig.create("Tentacle", 3);
        string error = rig.bind("Smooth");
        if (error.Length > 0) throw new InvalidOperationException(error);
        session.select(body.id);
        KiwiSurfaceGrowth.add(session, 1);
        var groom = session.primary()!;
        groom.title = "Animated fur";
        var data = groom.growth!;
        data.settings["density"] = 25;
        session.document.prepare_growth();
        var roots = data.roots.ToArray();
        using var comb = new KiwiGroomTool { tool = "Comb", through = true, radius = 2 };
        comb.apply_at(data, roots[0]["position"].AsVector3(), Vector3.Right * 0.2f, Vector3.Up);
        data.groom_layers.Add(new Settings { ["id"] = "style", ["tool"] = "Comb", ["enabled"] = true,
            ["changes"] = data.pending.Duplicate(true) });
        data.pending.Clear();
        data.revision++;

        string path = ProjectSettings.GlobalizePath("user://animated_growth.tres");
        const string scenePath = "user://posed_growth_scene.tres";
        if (ResourceSaver.Save(session.document, path) != Error.Ok) throw new InvalidOperationException("Could not save rigged fixture.");
        var editor = new ActorTimelineEditor();
        var viewport = new SubViewport { OwnWorld3D = true, Size = new Vector2I(640, 400) };
        AddChild(editor);
        AddChild(viewport);
        editor.runtime_holder = new Node3D();
        viewport.AddChild(editor.runtime_holder);
        try
        {
            Import(editor, path);
            await Frames(2);
            await Seek(editor, 0);
            var fur = editor.model.actors.FirstOrDefault(actor => actor.display_name == "Animated fur");
            var rigActor = editor.model.actors.FirstOrDefault(actor => actor.type_id.ToString() == "skeleton_rig");
            Check(fur != null && rigActor != null, "A native model imports a separate groom and skeleton");
            if (fur == null || rigActor == null) return;
            var clip = editor.model.clip_for_actor_id(fur.id)!;
            var runtime = (BasicActorRuntime)editor._runtime_for_clip(clip.id)!;
            var visual = runtime.content!.GetChild<KiwiSurfaceGrowthInstance>(0);
            var skeleton = visual.growth_skeleton;
            Check(skeleton != null && visual.Mesh.GetSurfaceCount() > 0, "Scene growth resolves its rig and native geometry");
            if (skeleton == null) return;
            string[] rotation = { "bone_poses", "1", "rotation" };
            editor.model.playhead_time = 0;
            editor.model.add_keyframe(rigActor, rotation, "Bend", Vector3.Zero);
            editor.model.playhead_time = 0.8;
            editor.model.add_keyframe(rigActor, rotation, "Bend", new Vector3(0, 0, 50));
            Vector3[] Vertices()
            {
                visual.update_growth();
                using var arrays = visual.Mesh.SurfaceGetArrays(0);
                return arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            }
            await Seek(editor, 0);
            var initial = Vertices();
            await Seek(editor, 0.8);
            var deformed = Vertices();
            var live = visual.data!;
            Check(!initial.SequenceEqual(deformed) && live.roots.Count == roots.Length && live.roots.Zip(roots).All(pair =>
                pair.First["id"].AsInt32() == pair.Second["id"].AsInt32() &&
                pair.First["bary"].AsVector3().IsEqualApprox(pair.Second["bary"].AsVector3())),
                "Rig keyframes deform groomed fur while preserving authored root identities");
            var chosen = live.roots.First(root => root["density_rank"].AsDouble() <= KiwiSurfaceGrowth.style(live, root)["density"].AsDouble());
            var points = KiwiSurfaceGrowth.posed_points(live, skeleton);
            Vector3 expected = KiwiSurfaceGrowth.point_frame(live, chosen, points).Origin;
            Check(((deformed[0] + deformed[1]) * 0.5f).IsEqualApprox(expected), "Strand root stays on the animated barycentric surface");
            Check(visual.GlobalTransform.IsEqualApprox(skeleton.GlobalTransform), "Rig-space growth does not apply the component transform twice");
            var cached = visual.Mesh;
            await Seek(editor, 0.8);
            visual.update_growth();
            Check(visual.Mesh == cached, "Paused skeletal playback reuses the groom geometry");
            live.growth_style = new KiwiGrowthStyle { values = new Settings { ["length"] = .7 } };
            var longer = Vertices();
            Check(!longer.SequenceEqual(deformed), "A shared style refreshes geometry at a paused skeletal pose");
            live.growth_style.values["length"] = .15;
            var shorter = Vertices();
            Check(!shorter.SequenceEqual(longer) && live.roots.Count == roots.Length,
                "Editing a shared style in place refreshes posed strands without moving roots");
            using var snapshot = editor.capture_scene_data();
            Error saved = ResourceSaver.Save(snapshot, scenePath);
            using var reopened = ResourceLoader.Load<ActorSceneData>(scenePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && reopened.actors.Any(actor =>
                actor.get_value("model_component_data").AsGodotObject() is KiwiModelComponent item && item.growth?.groom_layers.Count > 0),
                "Scene round trip keeps editable groom layers and source geometry");
        }
        finally
        {
            Physics(editor).dispose();
            editor.model.history.ClearHistory();
            editor.QueueFree();
            viewport.QueueFree();
            session._undo.Clear();
            session._redo.Clear();
            await Frames(3);
            DirAccess.RemoveAbsolute(path);
            DirAccess.RemoveAbsolute(scenePath);
        }
    }

    private async Task GuidePhysics()
    {
        using var session = new KiwiModelSession();
        var groom = AddGroom(session, Vector3.One, "Moving hair");
        groom.growth!.settings["length"] = 0.5;
        groom.growth.settings["density"] = 45.0;
        session.document.prepare_growth();
        const string path = "user://growth_physics.tres";
        const string scenePath = "user://growth_physics_scene.tres";
        if (ResourceSaver.Save(session.document, path) != Error.Ok) throw new InvalidOperationException("Could not save growth fixture.");
        var editor = new ActorTimelineEditor();
        var viewport = new SubViewport { OwnWorld3D = true, Size = new Vector2I(600, 400) };
        AddChild(editor);
        AddChild(viewport);
        editor.runtime_holder = new Node3D();
        viewport.AddChild(editor.runtime_holder);
        try
        {
            Import(editor, path);
            await Frames(2);
            var actor = editor.model.actors.FirstOrDefault(item => item.display_name == "Moving hair");
            Check(actor != null, "Imported groom can use guide physics");
            if (actor == null) return;
            var movingSource = editor.model.actor_for_id(actor.parent_id) ?? actor;
            Vector3 initialPosition = movingSource.get_value("position").AsVector3();
            editor.model.playhead_time = 0;
            editor.model.add_keyframe(movingSource, new[] { "position" }, "Source position", initialPosition);
            editor.model.playhead_time = 1;
            editor.model.add_keyframe(movingSource, new[] { "position" }, "Source position", initialPosition + Vector3.Right * 2);
            ConfigurePhysics(actor, Vector3.Right * 2, 8);
            actor.get_value("physics").AsGodotDictionary()["gravity"] = 2.0;
            var physics = Physics(editor);
            physics.mark_dirty();
            await Seek(editor, 0);
            var initial = Points(editor, actor);
            await Seek(editor, 0.5);
            var moved = Points(editor, actor);
            Check(initial.Length == 72 && !moved.SequenceEqual(initial), "Guide simulation uses actual fixed-step motion");
            var pins = KiwiGrowthPhysics.pins(physics, actor.id, 0.5);
            Check(pins.Count == 8 && pins.All(pin => moved[pin.Key.AsInt32()].IsEqualApprox(pin.Value.AsVector3())),
                "Every simulated root stays attached to its source surface");
            var runtime = (BasicActorRuntime)editor._runtime_for_clip(editor.model.clip_for_actor_id(actor.id)!.id)!;
            var visual = runtime.content!.GetChild<KiwiSurfaceGrowthInstance>(0);
            var data = visual.data!;
            Check(data.motion_guides.Count == 8, "The native renderer receives all guide motion");
            long steps = physics.steps_taken;
            await Seek(editor, 0.5);
            Check(physics.steps_taken == steps && Points(editor, actor).SequenceEqual(moved), "Pausing does not advance guide simulation");
            await Seek(editor, 0.1);
            await Seek(editor, 0.5);
            Check(Points(editor, actor).SequenceEqual(moved), "Seeking replays the exact guide trajectory");
            using (var settings = new PhysicsSettingsOperations())
            {
                settings.edit(editor.model, actor, "growth_contact_distance", .35);
                settings.edit(editor.model, actor, "growth_self_collision", true);
                await Seek(editor, .5);
                var separated = Points(editor, actor);
                Check(separated.Length == moved.Length && separated.All(point => point.IsFinite()) &&
                    !separated.SequenceEqual(moved) &&
                    pins.All(pin => separated[pin.Key.AsInt32()].IsEqualApprox(pin.Value.AsVector3())),
                    "Guide self-collision changes the trajectory while keeping animated roots pinned");
                await Seek(editor, .1);
                await Seek(editor, .5);
                Check(Points(editor, actor).SequenceEqual(separated), "Self-colliding guide points replay deterministically");
                string contactBakeError = (await Resolve(physics.bake_group(editor, 0, 1, 30))).AsString();
                using var contactBake = actor.get_value("physics").AsGodotDictionary()["bake"].AsGodotDictionary()
                    .GetValueOrDefault("cache", default(Variant)).As<KiwiPhysicsBakeCache>();
                Check(contactBakeError.Length == 0 && contactBake != null &&
                    contactBake.frame(15)[actor.id].AsGodotDictionary()["points"].AsVector3Array().SequenceEqual(separated),
                    "The physics bake stores self-colliding guides at the expected frame");
                if (contactBakeError.Length == 0) editor.model.undo();
                editor.model.undo();
                editor.model.undo();
                await Seek(editor, .5);
                Check(Points(editor, actor).SequenceEqual(moved), "Undo restores the groom's original collision behavior");
            }
            string error = (await Resolve(physics.bake_group(editor, 0, 1, 30))).AsString();
            Check(error.Length == 0, $"Guide simulation bakes through the shared controller {error}");
            var cache = actor.get_value("physics").AsGodotDictionary()["bake"].AsGodotDictionary()["cache"].As<KiwiPhysicsBakeCache>();
            Vector3[] Baked() => cache.frame(15)[actor.id].AsGodotDictionary()["points"].AsVector3Array();
            Check(Baked().SequenceEqual(moved), "Baked guide positions exactly match the simulation");

            await Seek(editor, 0.5);
            int generation = physics.generation;
            var component = actor.get_value("model_component_data").As<KiwiModelComponent>();
            component.growth!.appearance!.mode = 1;
            component.growth.appearance.root_color = Colors.Red;
            physics.mark_dirty();
            await Seek(editor, 0.5);
            Check(physics.generation == generation && Points(editor, actor).SequenceEqual(moved), "Appearance changes preserve the baked trajectory");
            component.growth.settings["quality"] = 3;
            component.growth.settings["shaft_width"] = .19;
            component.growth.settings["shaft_taper"] = .6;
            component.growth.settings["vane_cup"] = -.4;
            physics.mark_dirty();
            await Seek(editor, 0.5);
            Check(physics.generation == generation, "Rendering detail and feather cross-sections preserve the physical guide topology");

            var control = physics.prototypes[actor.id].AsGodotDictionary()["growth"].AsGodotDictionary()["controls"].AsGodotArray()[0].AsGodotDictionary();
            string id = control["id"].AsString();
            Vector3[] Guide() => visual.data!.motion_guides[id].AsGodotDictionary()["points"].AsVector3Array();
            var baseline = Guide();
            using var selected = new Godot.Collections.Array { id };
            KiwiDestructionAuthoring.edit_fragments(editor.model, actor, "growth_overrides", selected, "offset", Vector3.Back);
            await Seek(editor, 0.5);
            Check(Guide()[^1].IsEqualApprox(baseline[^1] + Vector3.Back) && Baked().SequenceEqual(moved),
                "Post-bake offset changes rendered motion and preserves the original bake");
            editor.model.undo();
            await Seek(editor, 0.5);
            Check(Guide().SequenceEqual(baseline), "Guide corrections undo atomically");

            await Seek(editor, 0.1);
            var earlierGuide = Guide();
            var earlierRoot = Points(editor, actor)[0];
            KiwiDestructionAuthoring.edit_fragments(editor.model, actor, "growth_overrides", selected, "freeze_time", 0.1);
            await Seek(editor, 0.5);
            Check(Points(editor, actor)[0].DistanceTo(earlierRoot) > 0.1f
                && Guide().Zip(earlierGuide).All(pair => pair.First.DistanceTo(pair.Second) < 0.0001f),
                "A frozen guide sample retains its root-local shape on an animated source");
            editor.model.undo();
            await Seek(editor, 0.5);

            void Keys(string[] keys, string name, Variant start, Variant end)
            {
                editor.model.playhead_time = 0;
                editor.model.add_keyframe(actor, keys, name, start);
                editor.model.playhead_time = 1;
                editor.model.add_keyframe(actor, keys, name, end);
            }
            Keys(new[] { "growth_root_color" }, "Hair roots", Colors.Red, Colors.Blue);
            await Seek(editor, 0.5);
            Check(visual.data!.appearance!.root_color.IsEqualApprox(new Color(0.5f, 0, 0.5f)) && physics.generation == generation,
                "Appearance keyframes update uniforms without invalidating the guide bake");
            var frozen = Guide();
            physics.freeze(editor.model, actor);
            var parent = editor.model.actor_for_id(actor.parent_id);
            if (parent != null)
                editor.model.edit_property(parent, editor.registry.get_definition(parent.type_id)!, "position", Vector3.Right * 2);
            await Seek(editor, 0.8);
            Check(Guide().SequenceEqual(frozen) && Guide()[0] == Vector3.Zero, "Frozen guide shape follows its moved source");
            if (parent != null) editor.model.undo();
            editor.model.undo();
            await Seek(editor, 0.5);

            var custom = editor.registry.get_object_definition("shader_material")!.create_object();
            var shader = new Shader { Code = "shader_type spatial; uniform float gain=.2; void fragment(){ALBEDO=vec3(gain+TIME*.001);}" };
            custom.set_value("shader_path", shader);
            custom.set_value("uniforms", new Settings { [new StringName("gain")] = 0.2 });
            actor.set_value("growth_custom_material", ActorObjectReference.from_object(custom));
            actor.set_value("growth_rendering_mode", 2);
            Keys(new[] { "growth_custom_material", "uniforms", "gain" }, "Custom growth gain", 0.2, 0.8);
            await Seek(editor, 0.5);
            var material = visual.MaterialOverride as ShaderMaterial;
            Check(material != null && Mathf.IsEqualApprox(material.GetShaderParameter("gain").AsSingle(), 0.5f),
                "Nested uniform keyframes update the custom growth shader");
            string timeName = material?.GetMeta("kiwi_time_uniform", "").AsString() ?? "";
            Check(timeName.Length > 0 && Mathf.IsEqualApprox(material!.GetShaderParameter(timeName).AsSingle(), 0.5f),
                "Custom growth shader time follows the timeline");
            using var scene = editor.capture_scene_data();
            Error saved = ResourceSaver.Save(scene, scenePath);
            using var loaded = ResourceLoader.Load<ActorSceneData>(scenePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && loaded.actors.Any(item =>
                item.get_value("physics").AsGodotDictionary().TryGetValue("bake", out Variant bake) &&
                bake.AsGodotDictionary().TryGetValue("cache", out Variant stored) && stored.AsGodotObject() is KiwiPhysicsBakeCache),
                "The reopened scene preserves a reusable guide bake");
        }
        finally
        {
            Physics(editor).dispose();
            editor.model.history.ClearHistory();
            editor.QueueFree();
            viewport.QueueFree();
            session._undo.Clear();
            session._redo.Clear();
            await Frames(3);
            DirAccess.RemoveAbsolute(path);
            DirAccess.RemoveAbsolute(scenePath);
        }
    }
}
