using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class FogSceneTest
{
    private static ActorData TransportFog(ActorTimelineEditor editor, bool wallTest)
    {
        var emitter = editor.registry.get_object_definition("fog_emitter")!.create_object();
        emitter.set_value("shape", 0);
        emitter.set_value("position", new Vector3(-1, 0, 0));
        emitter.set_value("velocity", Vector3.Right * (wallTest ? 2 : 1));
        if (wallTest)
        {
            emitter.set_value("mode", 1);
            emitter.set_value("burst", 0.2);
        }
        else emitter.set_value("rate", 0.3);
        var clip = Create(editor, "fog_volume", new Settings
        {
            [new StringName("shape")] = 3, [new StringName("volume_size")] = Vector3.One * 4,
            [new StringName("fog_motion_mode")] = 2, [new StringName("fog_initial")] = 1,
            [new StringName("fog_wind")] = Vector3.Right * (wallTest ? 2 : 1),
            [new StringName("fog_velocity_damping")] = 0.0, [new StringName("fog_obstacles")] = wallTest,
            [new StringName("fog_boundaries")] = wallTest ? 1 : 0,
            [new StringName("fog_pressure_iterations")] = wallTest ? 0 : 12,
            [new StringName("fog_character_proxies")] = false,
            [new StringName("fog_source_0")] = ActorObjectReference.from_object(emitter)
        });
        clip.start_time = 0;
        clip.duration = 5;
        clip.layer = editor.model.clips.Count - 1;
        return editor.model.actor_for_id(clip.actor_id)!;
    }

    private async Task TransportTimeline(ActorTimelineEditor editor)
    {
        var physics = (KiwiTimelinePhysics)editor.physics;
        var fog = TransportFog(editor, false);
        var settings = KiwiPhysicsSettings.authored(fog);
        Check(settings["enabled"].AsBool() && settings["type"].AsInt32() == 9, "Simulated local fog uses the shared timeline controller");
        var options = editor.registry.get_definition("global_fog")!.find_property("fog_motion_mode")!.options;
        Check(options["choices"].AsGodotArray().Count == 2, "Global fog offers static and procedural motion");
        Settings State() => physics.display_states[fog.id].AsGodotDictionary();
        var sizePath = new[] { "volume_size" };
        editor.model.playhead_time = 0;
        editor.model.add_keyframe(fog, sizePath, "Volume size", Vector3.One * 4);
        editor.model.playhead_time = 0.25;
        editor.model.add_keyframe(fog, sizePath, "Volume size", new Vector3(6, 4, 4));
        physics.mark_dirty();
        await Seek(editor, 0.5);
        var before = physics._snapshot(new Settings { ["fog"] = State() })["fog"].AsGodotDictionary();
        Check(Math.Abs(FogTransportSolver.total_mass(before) + before["fog_lost"].AsDouble() - 0.15) < 0.0001 &&
            before["fog_emitted"].AsDouble() > 0.14, "Continuous emission injects density at fixed source time");
        Check(fog.animation_track(sizePath)?.keys.Count == 2 &&
            before["fog_size"].AsVector3().IsEqualApprox(new Vector3(6, 4, 4)) &&
            before["fog_step"].AsInt32() >= 14 && FogTransportSolver.total_mass(before) > 0.14,
            "Keyed domain growth preserves earlier emissions and advances the existing solver");
        var runtime = physics._runtime(fog.id);
        if (FogEnvironmentCoordinator.SupportsRendering)
        {
            var material = runtime?.Get("content").As<FogVolume>()?.Material as ShaderMaterial;
            Check(material != null && material.GetShaderParameter("has_simulation").AsBool() &&
                material.GetShaderParameter("simulation_density").AsGodotObject() is ImageTexture3D,
                "Concentration uploads into the native volumetric material");
        }
        else
        {
            using var diagnostics = runtime?.GetMeta("fog_motion_stats", new Settings()).AsGodotDictionary() ?? new Settings();
            Check(diagnostics.GetValueOrDefault("error", "").AsString() == FogMotionRenderOperations.PreviewUnavailable &&
                diagnostics.GetValueOrDefault("upload_ms", -1.0).AsDouble() == 0,
                "Unsupported renderers report their limitation while continuing the simulation");
        }

        long steps = physics.steps_taken;
        await Seek(editor, 0.5);
        Check(physics.steps_taken == steps, "Paused fog does not advance the solver");
        await Seek(editor, 0.1);
        await Seek(editor, 0.5);
        var concentration = before["fog_density"].AsFloat32Array();
        Check(State()["fog_density"].AsFloat32Array().SequenceEqual(concentration) &&
            State()["fog_velocity"].AsVector3Array().SequenceEqual(before["fog_velocity"].AsVector3Array()),
            "Backward seeks replay identical density and velocity");
        string signature = KiwiPhysicsSettings.fingerprint(editor.model);
        fog.set_value("albedo", Colors.Red);
        fog.set_value("density", 0.1);
        Check(signature == KiwiPhysicsSettings.fingerprint(editor.model), "Appearance edits preserve the physical signature");
        var emitter = ActorAnimation.resolve_reference(fog.get_value("fog_source_0").As<ActorObjectReference>())!;
        emitter.set_value("rate", 0.6);
        Check(signature != KiwiPhysicsSettings.fingerprint(editor.model), "Nested physical changes invalidate cached simulation");
        emitter.set_value("rate", 0.3);
        physics.mark_dirty();
        await Seek(editor, 0.5);

        Variant result = physics.bake_group(editor, 0, 0.6, 30);
        if (result.VariantType == Variant.Type.Signal)
        {
            var signal = result.AsSignal();
            result = (await ToSignal(signal.Owner, signal.Name))[0];
        }
        Check(result.AsString().Length == 0, $"Fog bakes through the persistent physics transaction {result.AsString()}");
        await Seek(editor, 0.5);
        Check(State()["fog_density"].AsFloat32Array().SequenceEqual(concentration), "Baked concentration matches the live sample");
        using var originalBake = KiwiPhysicsSettings.authored(fog)["bake"].AsGodotDictionary();
        using var invalidBake = originalBake.Duplicate();
        invalidBake["rate"] = 0.0;
        Check(physics._baked(invalidBake, .25).Count == 0,
            "Invalid fog bake timing is rejected safely");
        using var quarterState = physics._baked(originalBake, .25);
        using var earlyState = physics._baked(originalBake, .1);
        string bakeSignature = KiwiPhysicsSettings.fingerprint(editor.model);
        fog.set_value("fog_bake_playback_speed", .5);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await Seek(editor, .5);
        Check(State()["fog_density"].AsFloat32Array().SequenceEqual(quarterState["fog_density"].AsFloat32Array()) &&
            KiwiPhysicsSettings.fingerprint(editor.model) == bakeSignature,
            "Baked fog playback speed retimes density without invalidating the simulation");
        if (FogEnvironmentCoordinator.SupportsRendering && runtime?.Get("content").AsGodotObject() is FogVolume renderedFog)
        {
            var expectedUpload = GD.Hash(new Godot.Collections.Array { State()["fog_n"], State()["fog_density"] });
            Check(renderedFog.GetMeta("kiwi_fog_simulation_key", -1L).AsInt64() == expectedUpload,
                "Retimed density is uploaded to the rendered fog volume");
        }
        await Seek(editor, .8);
        using var slowerLateState = physics._baked(originalBake, .4);
        Check(State()["fog_density"].AsFloat32Array().SequenceEqual(slowerLateState["fog_density"].AsFloat32Array()),
            "Slower baked fog playback remains available beyond the original bake interval");
        fog.set_value("fog_bake_playback_speed", 1.0);
        fog.set_value("fog_bake_time_offset", -.4);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await Seek(editor, .5);
        var shiftedDensity = State()["fog_density"].AsFloat32Array();
        var earlyDensity = earlyState["fog_density"].AsFloat32Array();
        Check(shiftedDensity.Length == earlyDensity.Length &&
            shiftedDensity.Zip(earlyDensity, (a, b) => Math.Abs(a - b)).All(error => error < .000001f),
            "Baked fog time offset samples a different point in the saved simulation");
        fog.set_value("fog_bake_time_offset", 10.0);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await Seek(editor, .5);
        using var finalState = physics._baked(originalBake, .6);
        Check(State()["fog_density"].AsFloat32Array().SequenceEqual(finalState["fog_density"].AsFloat32Array()),
            "Baked fog timing holds the last available sample beyond the bake");
        fog.set_value("fog_bake_time_offset", 0.0);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await Seek(editor, .5);
        Check(State()["fog_density"].AsFloat32Array().SequenceEqual(concentration),
            "Resetting baked fog timing restores the original playback");
        var speedPath = new[] { "fog_bake_playback_speed" };
        editor.model.playhead_time = 0;
        editor.model.add_keyframe(fog, speedPath, "Baked playback speed", .5);
        editor.model.playhead_time = 1;
        editor.model.add_keyframe(fog, speedPath, "Baked playback speed", 1.0);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await Seek(editor, .5);
        using var keyedState = physics._baked(originalBake, .375);
        Check(State()["fog_density"].AsFloat32Array().SequenceEqual(keyedState["fog_density"].AsFloat32Array()) &&
            KiwiPhysicsSettings.fingerprint(editor.model) == bakeSignature,
            "Keyframed baked fog timing updates playback without rebaking");
        var speedTrack = fog.animation_track(speedPath);
        if (speedTrack != null) fog.animation_tracks.Remove(speedTrack);
        fog.set_value("fog_bake_playback_speed", 1.0);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await Seek(editor, .5);
        var previousBake = KiwiPhysicsSettings.authored(fog)["bake"].AsGodotDictionary().Duplicate();
        var intervalResult = physics.bake_group(editor, 0, 0.6, 30, default,
            new Settings { ["reuse"] = previousBake, ["recalculate_from"] = .3 });
        if (intervalResult.VariantType == Variant.Type.Signal)
        {
            var signal = intervalResult.AsSignal();
            intervalResult = (await ToSignal(signal.Owner, signal.Name))[0];
        }
        Check(intervalResult.AsString().Length == 0, "A fog bake can recalculate a verified interval: " + intervalResult.AsString());
        await Seek(editor, 0.5);
        Check(State()["fog_density"].AsFloat32Array().SequenceEqual(concentration),
            "Recalculating a fog interval preserves the original density when inputs are unchanged");
        var validCache = KiwiPhysicsSettings.authored(fog)["bake"].AsGodotDictionary()["cache"].AsGodotObject();
        var cancelProgress = Callable.From<long, long, long>((done, total, bytes) =>
        {
            if (done == 2) physics.cancel_bake();
        });
        var canceled = physics.bake_group(editor, 0, 0.6, 30, cancelProgress);
        if (canceled.VariantType == Variant.Type.Signal)
        {
            var signal = canceled.AsSignal();
            canceled = (await ToSignal(signal.Owner, signal.Name))[0];
        }
        Check(canceled.AsString().Contains("canceled", StringComparison.OrdinalIgnoreCase) &&
            KiwiPhysicsSettings.authored(fog)["bake"].AsGodotDictionary()["cache"].AsGodotObject() == validCache,
            "Canceling a fog rebake preserves the previous valid cache");
        const string path = "user://fog-motion.tres";
        fog.set_value("fog_bake_time_offset", .1);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await Seek(editor, .5);
        var retimedBeforeSave = State()["fog_density"].AsFloat32Array();
        try
        {
            using var scene = editor.capture_scene_data();
            Error saved = ResourceSaver.Save(scene, path);
            using var reopened = ResourceLoader.Load<ActorSceneData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var actor = reopened?.actors.FirstOrDefault(item => item.id == fog.id);
            Check(saved == Error.Ok && actor?.values["physics"].AsGodotDictionary()["bake"].AsGodotDictionary()["cache"].AsGodotObject()
                is KiwiPhysicsBakeCache, "Scene resources preserve baked fog grids");
            if (reopened == null || actor == null) throw new InvalidOperationException("Could not reopen the baked fog scene.");
            var reopenedEditor = new ActorTimelineEditor();
            var reopenedViewport = new SubViewport { OwnWorld3D = true, Size = new Vector2I(64, 64) };
            AddChild(reopenedEditor);
            AddChild(reopenedViewport);
            reopenedEditor.runtime_holder = new Node3D();
            reopenedViewport.AddChild(reopenedEditor.runtime_holder);
            try
            {
                reopenedEditor.restore_scene_data(reopened);
                await Seek(reopenedEditor, 0.5);
                var reopenedPhysics = (KiwiTimelinePhysics)reopenedEditor.physics;
                Check(reopenedPhysics.display_states.TryGetValue(fog.id, out var restoredState) &&
                    restoredState.AsGodotDictionary()["fog_density"].AsFloat32Array().SequenceEqual(retimedBeforeSave) &&
                    Math.Abs(actor.get_value("fog_bake_time_offset", 0.0).AsDouble() - .1) < .000001,
                    "A reloaded scene replays saved fog with its playback timing");
            }
            finally
            {
                ((KiwiTimelinePhysics)reopenedEditor.physics).dispose();
                reopenedEditor.model.history.ClearHistory();
                reopenedEditor.QueueFree();
                reopenedViewport.QueueFree();
            }
        }
        finally { DirAccess.RemoveAbsolute(path); }
        fog.set_value("fog_bake_time_offset", 0.0);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await Seek(editor, .5);
        using var inspectorActions = new PhysicsInspectorOperations();
        var inspector = new ActorInspector { model = editor.model, registry = editor.registry };
        AddChild(inspector);
        var panel = new VBoxContainer();
        inspector.AddChild(panel);
        using var inspectorState = new KiwiPhysicsInspector
        {
            inspector = inspector, actor = fog, model = editor.model, panel = panel,
            settings = KiwiPhysicsSettings.authored(fog)
        };
        inspectorActions.actions(inspectorState);
        var clearButton = panel.FindChildren("*", "Button", true, false).OfType<Button>()
            .FirstOrDefault(button => button.Text == "Clear bake");
        Check(clearButton != null, "The simulated fog inspector exposes Clear bake");
        clearButton?.EmitSignal(Button.SignalName.Pressed);
        var cleared = KiwiPhysicsSettings.authored(fog);
        Check(cleared["bake"].AsGodotDictionary().Count == 0 && cleared["mode"].AsInt32() != 4,
            "Clearing the fog bake restores the live simulation mode");
        var historyVersion = editor.model.history.GetVersion();
        inspectorActions.clear_bake(editor.model, fog);
        Check(editor.model.history.GetVersion() == historyVersion && KiwiPhysicsSettings.authored(fog)["mode"].AsInt32() == cleared["mode"].AsInt32(),
            "Clearing an empty fog bake leaves the simulation and history unchanged");
        await Seek(editor, 0.1);
        await Seek(editor, 0.5);
        Check(State()["fog_density"].AsFloat32Array().SequenceEqual(concentration),
            "Live fog simulation replays after its bake is cleared");
        editor.model.history.Undo();
        var restored = KiwiPhysicsSettings.authored(fog);
        Check(restored["bake"].AsGodotDictionary().GetValueOrDefault("cache", default).AsGodotObject() is KiwiPhysicsBakeCache,
            "Undo restores the cleared fog bake");
        await Seek(editor, 0.5);
        Check(State()["fog_density"].AsFloat32Array().SequenceEqual(concentration),
            "The restored fog bake reproduces its original density");
        physics.freeze(editor.model, fog);
        var frozen = KiwiPhysicsSettings.authored(fog);
        Check(frozen["mode"].AsInt32() == 3, "Fog can freeze its current baked state");
        await Seek(editor, 1.0);
        Check(State()["fog_density"].AsFloat32Array().SequenceEqual(concentration),
            "Frozen fog retains the same density at a later playhead time");
        editor.model.history.Undo();
        await Seek(editor, 0.5);
        Check(State()["fog_density"].AsFloat32Array().SequenceEqual(concentration),
            "Undoing freeze restores the baked timeline state");
        inspector.QueueFree();

        inspectorActions.clear_bake(editor.model, fog);
        fog.set_value("fog_initial", 0);
        fog.set_value("fog_source_0", default(Variant));
        fog.set_value("shape", 7);
        var boundaryClip = Create(editor, "basic_shape", new Settings
        {
            [new StringName("position")] = new Vector3(0, 0, -3),
            [new StringName("box_size")] = new Vector3(1.5f, 1.5f, 1.5f)
        });
        boundaryClip.start_time = 0;
        boundaryClip.duration = 5;
        boundaryClip.layer = editor.model.clips.Count - 1;
        var boundaryActor = editor.model.actor_for_id(boundaryClip.actor_id)!;
        fog.set_value("boundary_actor", boundaryActor.id);
        editor._sync_runtimes();
        var boundaryContent = editor._runtime_for_clip(boundaryClip.id)?.Get("content").AsGodotObject() as Node3D;
        if (boundaryContent == null) throw new InvalidOperationException("The boundary actor has no scene content.");
        boundaryContent.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = Vector3.One * .8f }, Position = Vector3.Right * 1.25f });
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        physics.signature = "";
        physics.mark_dirty();
        await Seek(editor, 0);
        var initialGrid = State()["fog_density"].AsFloat32Array();
        int gridWidth = State()["fog_n"].AsInt32();
        double CenterX(float[] density)
        {
            double weighted = 0, total = 0;
            for (int i = 0; i < density.Length; i++) { weighted += (i % gridWidth) * density[i]; total += density[i]; }
            return total > 0 ? weighted / total : double.NaN;
        }
        double initialCenter = CenterX(initialGrid);
        Check(initialGrid.Any(value => value > .5f) && initialGrid.Any(value => value == 0),
            "Fog simulation initializes inside a scene mesh actor rather than its whole domain");
        Check(initialGrid.Where((value, index) => index % gridWidth >= 6).Any(value => value > .5f) &&
            initialGrid.Where((value, index) => index % gridWidth <= 3).Any(value => value > .5f),
            "The fog simulation initializes inside both mesh components");
        int originalFilled = initialGrid.Count(value => value > .5f);
        boundaryActor.set_value("box_size", new Vector3(2.5f, 2.5f, 2.5f));
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        physics.mark_dirty();
        await Seek(editor, 0);
        Check(State()["fog_density"].AsFloat32Array().Count(value => value > .5f) > originalFilled,
            "Editing the boundary actor's mesh rebuilds initial simulated density");
        boundaryActor.set_value("box_size", new Vector3(1.5f, 1.5f, 1.5f));
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        physics.mark_dirty();
        await Seek(editor, 0);
        var fogVolume = physics._runtime(fog.id)?.Get("content").AsGodotObject() as FogVolume;
        // Compatibility intentionally creates no volumetric shader. Validate its
        // live boundary mask instead; Forward+ must also bind the actual shader.
        if (FogEnvironmentCoordinator.SupportsRendering)
            Check(fogVolume?.Material is ShaderMaterial boundaryMaterial && boundaryMaterial.GetShaderParameter("has_boundary").AsBool() &&
                boundaryMaterial.GetShaderParameter("boundary_map").AsGodotObject() is Texture3D,
                "The scene timeline connects the selected mesh actor to the native fog boundary shader");
        else
        {
            using var boundaryState = State();
            var solid = boundaryState["fog_solid"].AsByteArray();
            var density = boundaryState["fog_density"].AsFloat32Array();
            Check(fogVolume != null && fogVolume.Material == null && boundaryState.GetValueOrDefault("initialized", false).AsBool() &&
                solid.Length == density.Length && solid.Any(value => value != 0) && solid.Any(value => value == 0) &&
                density.Zip(solid, (amount, blocked) => blocked == 0 || amount <= .000001f).All(valid => valid),
                "The scene timeline applies the selected mesh boundary to the Compatibility solver without an unsupported fog shader");
        }
        boundaryActor.set_value("position", new Vector3(1, 0, -3));
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        physics.mark_dirty();
        await Seek(editor, 0);
        double movedCenter = CenterX(State()["fog_density"].AsFloat32Array());
        Check(double.IsFinite(initialCenter) && movedCenter > initialCenter + .5,
            "Moving the boundary actor invalidates and repositions initial simulated density");
        var initialSolid = State()["fog_solid"].AsByteArray();
        Check(initialSolid.Any(value => value != 0) && initialSolid.Any(value => value == 0),
            "The exterior of the mesh boundary is solid to the fog solver");
        var boundaryPath = new[] { "position" };
        editor.model.playhead_time = 0;
        editor.model.add_keyframe(boundaryActor, boundaryPath, "Position", new Vector3(0, 0, -3));
        editor.model.playhead_time = 1;
        editor.model.add_keyframe(boundaryActor, boundaryPath, "Position", new Vector3(1, 0, -3));
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        physics.mark_dirty();
        await Seek(editor, .25);
        var movingState = State();
        var movingSolid = movingState["fog_solid"].AsByteArray();
        var movingDensity = movingState["fog_density"].AsFloat32Array();
        var boundaryVelocity = movingState["fog_boundary_velocity"].AsVector3Array();
        Check(boundaryVelocity.Any(value => value.Length() > .1f),
            "An animated mesh boundary contributes its movement to the fog solver");
        Check(movingSolid.Zip(movingDensity, (occupied, density) => occupied == 0 || density <= .000001f).All(value => value),
            "Simulated fog remains outside solid mesh-boundary cells");
        var movingVelocity = movingState["fog_velocity"].AsVector3Array();
        double movingMass = FogTransportSolver.total_mass(movingState) + movingState["fog_lost"].AsDouble();
        await Seek(editor, 0);
        await Seek(editor, .25);
        Check(State()["fog_density"].AsFloat32Array().SequenceEqual(movingDensity) &&
            State()["fog_velocity"].AsVector3Array().SequenceEqual(movingVelocity),
            "Moving mesh boundaries replay the same fog state after a backward seek");
        Check(double.IsFinite(movingMass) && movingMass > 0 &&
            Math.Abs(FogTransportSolver.total_mass(State()) + State()["fog_lost"].AsDouble() - movingMass) < .000001,
            "Moving mesh boundaries retain the same accounted fog mass on replay");
        var boundaryRotation = new[] { "rotation" };
        editor.model.playhead_time = 0;
        editor.model.add_keyframe(boundaryActor, boundaryRotation, "Boundary rotation", Vector3.Zero);
        editor.model.playhead_time = 1;
        editor.model.add_keyframe(boundaryActor, boundaryRotation, "Boundary rotation", new Vector3(0, 90, 0));
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        physics.mark_dirty();
        await Seek(editor, .25);
        var turningVelocity = State()["fog_boundary_velocity"].AsVector3Array();
        Check(turningVelocity.Any(value => value.Z > .1f) && turningVelocity.Any(value => value.Z < -.1f),
            "A rotating mesh enclosure drives opposite boundary velocities");
        fog.set_value("fog_obstacle_motion", 0.0);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        physics.mark_dirty();
        await Seek(editor, .25);
        Check(State()["fog_solid"].AsByteArray().Any(value => value != 0) &&
            State()["fog_boundary_velocity"].AsVector3Array().All(value => value.IsZeroApprox()),
            "Zero moving-boundary influence keeps the enclosure solid without injecting velocity");
        fog.set_value("fog_obstacle_motion", 1.0);
        boundaryActor.values[new StringName("physics")] = new Settings { ["enabled"] = true, ["body_mode"] = 1 };
        fog.set_value("fog_obstacles", true);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        physics.mark_dirty();
        await Seek(editor, 0);
        var colliderBoundary = State()["fog_solid"].AsByteArray();
        Check(colliderBoundary.Any(value => value == 0) && State()["fog_density"].AsFloat32Array().Any(value => value > 0),
            "The boundary actor's own collider does not fill its enclosed fog interior");
        fog.set_value("shape", 3);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        physics.mark_dirty();
        await Seek(editor, 0);
        int middle = gridWidth / 2;
        int centerCell = middle + gridWidth * (middle + gridWidth * middle);
        Check(State()["fog_solid"].AsByteArray()[centerCell] != 0,
            "A previously selected mesh actor becomes an ordinary collider when mesh boundaries are off");
        fog.set_value("shape", 7);
        fog.set_value("boundary_actor", "missing-boundary-actor");
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        physics.mark_dirty();
        await Seek(editor, 0);
        Check(!State().GetValueOrDefault("initialized", false).AsBool() &&
            physics.status.Contains("boundary", StringComparison.OrdinalIgnoreCase),
            "A missing scene mesh boundary stops fog simulation with a warning");
        const string meshPath = "user://fog-tetrahedron-boundary.tres";
        using var tetrahedron = new ArrayMesh();
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new[]
        {
            new Vector3(-1, -1, -1), new Vector3(1, -1, -1),
            new Vector3(0, 1, -1), new Vector3(0, 0, 1)
        };
        arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 2, 1, 0, 1, 3, 1, 2, 3, 2, 0, 3 };
        tetrahedron.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        try
        {
            var savedMesh = ResourceSaver.Save(tetrahedron, meshPath);
            fog.set_value("boundary_actor", "");
            fog.set_value("boundary_mesh", meshPath);
            fog.set_value("fog_obstacles", false);
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            physics.mark_dirty();
            await Seek(editor, 0);
            var fileSolid = State()["fog_solid"].AsByteArray();
            Check(savedMesh == Error.Ok && State().GetValueOrDefault("initialized", false).AsBool() &&
                fileSolid.Any(value => value == 0) && fileSolid.Any(value => value != 0),
                "A closed mesh file constrains the simulated fog domain");
        }
        finally { DirAccess.RemoveAbsolute(meshPath); }
        await MovingWindowTimeline(editor, fog);
    }

    private async Task TransportObstacles(ActorTimelineEditor editor)
    {
        var physics = (KiwiTimelinePhysics)editor.physics;
        var clip = Create(editor, "basic_shape", new Settings { [new StringName("box_size")] = new Vector3(0.2f, 6, 6) });
        clip.start_time = 0;
        clip.duration = 5;
        var wall = editor.model.actor_for_id(clip.actor_id)!;
        wall.values["physics"] = new Settings { ["enabled"] = true, ["body_mode"] = 1 };
        var fog = TransportFog(editor, true);
        Settings State() => physics.display_states[fog.id].AsGodotDictionary();
        double RightMass()
        {
            var state = State();
            int size = state["fog_n"].AsInt32();
            return state["fog_density"].AsFloat32Array().Where((_, index) => index % size >= size / 2 + 1).Sum(value => (double)value);
        }
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await Seek(editor, 0.6);
        Check(RightMass() < 0.000001, "A full static wall blocks density transport");
        var solid = State()["fog_solid"].AsByteArray();
        Check(solid.Any(value => value > 0) && Math.Abs(FogTransportSolver.total_mass(State()) - 0.2) < 0.0001,
            "Occupied voxels preserve injected mass in a sealed domain");
        wall.set_value("position", new Vector3(0, 5, 0));
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await Seek(editor, 0.6);
        Check(RightMass() > 0.01, "Moving the wall opens the physical path");

        var sampled = State()["fog_density"].AsFloat32Array();
        bool stable = true;
        foreach (int fps in new[] { 24, 30, 60 })
        {
            await Seek(editor, 0);
            for (int frame = 0; frame <= fps / 2; frame++) await Seek(editor, (double)frame / fps);
            await Seek(editor, 0.6);
            stable &= State()["fog_density"].AsFloat32Array().SequenceEqual(sampled);
        }
        Check(stable, "Matching scene times reproduce density across three frame schedules");

        wall.set_value("position", fog.get_value("position").AsVector3());
        var rotationPath = new[] { "rotation" };
        editor.model.playhead_time = 0;
        editor.model.add_keyframe(wall, rotationPath, "Wall rotation", Vector3.Zero);
        editor.model.playhead_time = .5;
        editor.model.add_keyframe(wall, rotationPath, "Wall rotation", new Vector3(0, 90, 0));
        physics.mark_dirty();
        await Seek(editor, .25);
        var rotatingBoundary = State()["fog_boundary_velocity"].AsVector3Array();
        float low = rotatingBoundary.Min(point => point.X);
        float high = rotatingBoundary.Max(point => point.X);
        Check(wall.animation_track(rotationPath)?.keys.Count == 2 && high > .1f && low < -.1f,
            $"A wall rotating in place drives its boundary in opposite directions ({low:F2} to {high:F2})");
        fog.set_value("fog_obstacle_motion", 0.0);
        physics.mark_dirty();
        await Seek(editor, .25);
        Check(State()["fog_solid"].AsByteArray().Any(value => value > 0) &&
            State()["fog_boundary_velocity"].AsVector3Array().All(value => value.IsZeroApprox()),
            "Zero motion influence leaves a rotating obstacle solid and suppresses the airflow it creates");
        var linked = ActorAnimation.resolve_reference(fog.get_value("fog_source_0").As<ActorObjectReference>())!;
        linked.set_value("source_actor", wall.id);
        using var copy = fog.copy_actor();
        copy.set_value("boundary_actor", wall.id);
        FogMotionDefinition.remap_actor(copy, new Settings { [wall.id] = "new-wall" });
        Check(FogMotionDefinition.dependencies(copy).SequenceEqual(new[] { "new-wall" }) &&
            copy.get_value("boundary_actor").AsString() == "new-wall" &&
            linked.get_value("source_actor").AsString() == wall.id, "Copy remaps fog boundary and source attachments independently");
        FogMotionDefinition.remap_actor(copy, new Settings(), true);
        Check(FogMotionDefinition.dependencies(copy).Count == 0 && copy.get_value("boundary_actor").AsString().Length == 0,
            "Instancing releases missing external fog attachments");
        physics.freeze(editor.model, fog);
        await Seek(editor, 0.6);
        var held = State()["fog_density"].AsFloat32Array();
        await Seek(editor, 0.8);
        Check(State()["fog_density"].AsFloat32Array().SequenceEqual(held), "Freeze holds concentration");
        editor.model.undo();
        await Seek(editor, 0.6);
        Check(KiwiPhysicsSettings.authored(fog)["mode"].AsInt32() == 1, "Freeze uses the shared undo history");

        linked.set_value("source_actor", "");
        wall.animation_tracks.Clear();
        wall.set_value("position", Vector3.Up * 10);
        static ArrayMesh Panel(bool opening)
        {
            using var surface = new SurfaceTool();
            surface.Begin(Mesh.PrimitiveType.Triangles);
            void Quad(float low, float high)
            {
                var a = new Vector3(0, low, -3);
                var b = new Vector3(0, high, -3);
                var c = new Vector3(0, high, 3);
                var d = new Vector3(0, low, 3);
                foreach (var vertex in new[] { a, b, c, a, c, d }) surface.AddVertex(vertex);
            }
            if (opening) { Quad(-3, -1.2f); Quad(1.2f, 3); }
            else Quad(-3, 3);
            return surface.Commit();
        }
        using var solidPanel = Panel(false);
        using var openPanel = Panel(true);
        using var closedBox = new BoxMesh { Size = Vector3.One * 2 };
        string path = $"user://fog_panel_{ActorData.new_id()}";
        string closedPath = path + ".tres", openPath = path + "_opening.tres", boxPath = path + "_box.tres";
        try
        {
            if (ResourceSaver.Save(solidPanel, closedPath) != Error.Ok || ResourceSaver.Save(openPanel, openPath) != Error.Ok ||
                ResourceSaver.Save(closedBox, boxPath) != Error.Ok)
                throw new InvalidOperationException("Could not write the fog obstacle meshes.");
            var panelClip = Create(editor, "basic_mesh", new Settings());
            panelClip.start_time = 0;
            panelClip.duration = 5;
            panelClip.layer = editor.model.clips.Count - 1;
            var panel = editor.model.actor_for_id(panelClip.actor_id)!;
            panel.set_value("mesh_path", closedPath);
            panel.values["physics"] = new Settings { ["enabled"] = true, ["body_mode"] = 1, ["shape"] = 6 };
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            await Seek(editor, .6);
            var closedCells = State()["fog_solid"].AsByteArray();
            using var panelBody = physics.world.bodies.GetValueOrDefault(panel.id, new Settings()).AsGodotDictionary();
            var nativePanel = panelBody.GetValueOrDefault("shape").AsGodotObject() as ConcavePolygonShape3D;
            int closedCount = closedCells.Count(cell => cell != 0);
            Check(nativePanel != null && closedCount > 0 && RightMass() < .000001,
                $"A thin native triangle collider blocks fog transport (triangles {(nativePanel?.GetFaces().Length ?? 0) / 3}, cells {closedCount}, right mass {RightMass():G5})");
            var panelDefinition = editor.registry.get_definition("basic_mesh")!;
            editor.model.edit_property(panel, panelDefinition, "mesh_path", openPath);
            await Seek(editor, .6);
            int openCount = State()["fog_solid"].AsByteArray().Count(cell => cell != 0);
            Check(openCount < closedCount && RightMass() > .01,
                $"Changing the collision mesh leaves its opening clear for fog (cells {openCount}, right mass {RightMass():G5})");
            editor.model.undo();
            await Seek(editor, .6);
            Check(State()["fog_solid"].AsByteArray().SequenceEqual(closedCells) && RightMass() < .000001,
                "Undo and replay restore the closed mesh and its fog boundary");
            editor.model.edit_property(panel, panelDefinition, "mesh_path", boxPath);
            await Seek(editor, .6);
            using var boxed = State();
            int cellsPerSide = boxed["fog_n"].AsInt32();
            int middle = cellsPerSide / 2;
            var boxCells = boxed["fog_solid"].AsByteArray();
            Check(boxCells[middle + cellsPerSide * (middle + cellsPerSide * middle)] == 1 && boxCells[0] == 0,
                "A watertight mesh occupies its interior while preserving the surrounding free cells");
            await CharacterFogWake(editor, fog);
            await LinkedMeshObstacleTimeline(editor, fog);
            await PrimitiveDomainTimeline(editor);
        }
        finally
        {
            DirAccess.RemoveAbsolute(closedPath);
            DirAccess.RemoveAbsolute(openPath);
            DirAccess.RemoveAbsolute(boxPath);
        }
    }

    private void Appearance()
    {
        using var registry = new ActorRegistry();
        Check(BasicActors.register_all(registry), "Register fog actors and objects without invalid defaults");
        Check(registry.get_definition("global_fog") != null && registry.get_object_definition("fog_appearance") != null &&
            registry.get_object_definition("fog_field") != null, "Fog appearance and fields use the common registry");
        using var defaults = FogAppearance.definition().create_object();
        var values = defaults.values;
        Check(FogAppearance.optical_density(0, values) == 0, "Contrast preserves empty space");
        defaults.set_value("opacity", 0.5);
        double density = FogAppearance.optical_density(1, values);
        Check(Math.Abs(density - 0.5) < 0.00001 && Math.Exp(-density * 4) < Math.Exp(-density),
            "Opacity scales extinction and longer paths attenuate more");
        defaults.set_value("opacity", 0.0);
        Check(FogAppearance.optical_density(1, values) == 0, "Zero opacity removes extinction");
        Check(FogField.combine(1, 0.5, 4, 1) == 0.5 && FogField.combine(1, 0, 1, 1) == 0,
            "Subtraction and multiplication follow nonnegative density rules");
        Check(FogField.combine(1, 0, 3, 0) == 1, "Zero strength leaves unrelated density intact");

        using var field = FogField.definition().create_object();
        field.set_value("mode", 4);
        field.set_value("resolution", 0);
        float Noise()
        {
            using var noise = FogField.noise_for(field.values);
            return noise.GetNoise3D(0.2f, 0.4f, 0.7f);
        }
        float a = Noise();
        field.set_value("seed", 91);
        float b = Noise();
        field.set_value("seed", 1);
        Check(a != b && a == Noise(), "Seed changes voxel noise reproducibly");
        var texture = FogField.texture(field.values);
        long builds = FogField.build_count();
        Check(texture != null && texture == FogField.texture(field.values) && builds == FogField.build_count(),
            "Unchanged fields reuse a cached volume texture");

        using var appearance = FogAppearance.preset(4);
        appearance.set_value("layer_1", ActorObjectReference.from_object(field));
        const string path = "user://fog-appearance-test.tres";
        try
        {
            Check(ResourceSaver.Save(appearance, path) == Error.Ok, "Save reusable appearance and nested fields");
            using var loaded = ResourceLoader.Load<ActorObjectData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var nested = ActorAnimation.resolve_reference(loaded.get_value("layer_1").As<ActorObjectReference>());
            Check(loaded.type_id.ToString() == "fog_appearance" &&
                loaded.get_value("secondary").AsColor() == appearance.get_value("secondary").AsColor() &&
                nested?.get_value("seed").AsInt32() == 1, "Colors and nested fields reopen intact");
        }
        finally { DirAccess.RemoveAbsolute(path); }

        using var model = new ActorTimeline();
        var definition = registry.get_definition("fog_volume")!;
        var clip = model.create_actor(definition, 0)!;
        var actor = model.actor_for_id(clip.actor_id)!;
        try
        {
            model.edit_property(actor, definition, "appearance", ActorObjectReference.from_object(appearance));
            model.history.Undo();
            Check(actor.get_value("appearance").VariantType == Variant.Type.Nil, "Appearance assignment undoes");
            model.history.Redo();
            Check(ActorAnimation.resolve_reference(actor.get_value("appearance").As<ActorObjectReference>()) != null,
                "Appearance assignment redoes");
            string[] keys = { "appearance", "color" };
            model.playhead_time = 0;
            model.add_keyframe(actor, keys, "Fog color", Colors.Red);
            model.playhead_time = 1;
            model.add_keyframe(actor, keys, "Fog color", Colors.Blue);
            Color At(double time)
            {
                using var sampled = ActorAnimation.sampled_values(actor, time);
                using var key = new StringName("appearance");
                return ActorAnimation.resolve_reference(sampled[key].As<ActorObjectReference>())!.get_value("color").AsColor();
            }
            Check(At(0.5).IsEqualApprox(new Color(0.5f, 0, 0.5f)), "Nested appearance colors interpolate on the actor timeline");
            Check(At(0) == Colors.Red, "Backward seeks reconstruct the original appearance");
        }
        finally { model.history.ClearHistory(); }
    }
}
