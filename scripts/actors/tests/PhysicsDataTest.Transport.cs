using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class PhysicsDataTest
{
    private async Task GranularTimeline(bool powder)
    {
        var editor = new ActorTimelineEditor();
        var view = new SubViewport { Size = new Vector2I(640, 480), OwnWorld3D = powder };
        AddChild(editor);
        AddChild(view);
        editor.runtime_holder = new Node3D();
        view.AddChild(editor.runtime_holder);
        try
        {
            if (powder) await Transport(editor);
            else await FluidTimeline(editor);
        }
        finally
        {
            ResetPhysicsScene(editor);
            editor.QueueFree();
            view.QueueFree();
            await PhysicsFrames(3);
        }
    }

    private static void TransportKey(ActorData actor, string[] path, double time, Variant value)
    {
        var track = actor.animation_track(path);
        if (track == null)
        {
            track = new ActorAnimationTrack { path = path };
            actor.animation_tracks.Add(track);
        }
        track.keys.Add(new ActorKeyframe { time = time, value = value });
        track.sort_keys();
    }

    private async Task<string> PhysicsBake(ActorTimelineEditor editor, ActorData actor, double end)
    {
        Variant result = Physics(editor).bake(editor, actor, 0, end);
        if (result.VariantType != Variant.Type.Signal) return result.AsString();
        var signal = result.AsSignal();
        return (await ToSignal(signal.Owner, signal.Name))[0].AsString();
    }

    private async Task Transport(ActorTimelineEditor editor)
    {
        var floor = Destructible(editor, Vector3.Down * 0.1f, new Vector3(8, 0.2f, 8), false);
        floor.set_value("physics", new Settings { ["enabled"] = true, ["body_mode"] = 2, ["friction"] = 0.8, ["bounce"] = 0.0 });
        var dust = AddActor(editor, "powder", new Settings
        {
            [new StringName("position")] = Vector3.Up * 0.2f,
            [new StringName("powder_deposition")] = true,
            [new StringName("powder_dimensions")] = new Vector3(0.44f, 0.1f, 0.44f),
            [new StringName("powder_spacing")] = 0.11,
            [new StringName("powder_radius")] = 0.04,
            [new StringName("powder_density")] = 400.0,
            [new StringName("powder_restitution")] = 0.0,
            [new StringName("powder_sleep_delay")] = 0.15,
            [new StringName("powder_settling")] = 0.15
        });
        editor.model.clip_for_actor_id(dust.id)!.duration = 6;
        void Changed() => editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        Settings Dust() => State(editor, dust);
        Settings Inventory() => KiwiPowderTransport.inventory(Dust());
        Vector3[] Points() => Dust()["points"].AsVector3Array();
        Changed();
        await PhysicsSeek(editor, 1);
        var initial = Inventory();
        var positions = Points();
        double initialDeposit = initial["deposited"].AsDouble(), mass = initial["total"].AsDouble();
        Check(initialDeposit > 0 && Dust()["powder_cells"].AsGodotDictionary().Count > 0, "Grains create persistent surface coverage and thickness");
        int count = Dust()["powder_ids"].AsInt32Array().Length;
        string[] positionPath = { "position" };
        TransportKey(floor, positionPath, 0, new Vector3(0, -0.1f, 0));
        TransportKey(floor, positionPath, 1, new Vector3(0, -0.1f, 0));
        TransportKey(floor, positionPath, 2, new Vector3(1, -0.1f, 0));
        Changed();
        await PhysicsSeek(editor, 2);
        Check(Points()[0].X > positions[0].X + 0.9f, "Deposits move with their support in local coordinates");
        Check(Dust()["powder_ids"].AsInt32Array().Length == count && Math.Abs(Inventory()["total"].AsDouble() - mass) < 0.000001,
            "Moving the supporting object preserves grain identity and mass");
        string[] windPath = { "physics", "wind" };
        TransportKey(dust, windPath, 0, Vector3.Zero);
        TransportKey(dust, windPath, 2, Vector3.Zero);
        TransportKey(dust, windPath, 2.1, new Vector3(30, 8, 0));
        Changed();
        double windyTime = 2.7;
        await PhysicsSeek(editor, windyTime);
        var windy = Physics(editor)._snapshot(new Settings { [dust.id] = Dust() })[dust.id].AsGodotDictionary();
        var inventory = Inventory();
        Check(Dust()["powder_releases"].AsInt32() > 0 && inventory["deposited"].AsDouble() < initialDeposit, "Wind erodes deposits into moving grains");
        Check(inventory["airborne"].AsDouble() > 0, "Detached dust goes airborne");
        Check(Math.Abs(inventory["total"].AsDouble() - mass) < 0.000001, "All phase transitions conserve mass");
        await PhysicsSeek(editor, 0.3);
        await PhysicsSeek(editor, windyTime);
        bool SamePhase() => Dust()["powder_phase"].AsByteArray().SequenceEqual(windy["powder_phase"].AsByteArray());
        Check(Points().SequenceEqual(windy["points"].AsVector3Array()) && SamePhase() &&
            Dust()["powder_deposits"].AsGodotDictionary().RecursiveEqual(windy["powder_deposits"].AsGodotDictionary()),
            "Replay reconstructs deposit locations and airborne state");
        long steps = Physics(editor).steps_taken;
        await PhysicsSeek(editor, windyTime);
        Check(Physics(editor).steps_taken == steps, "Pausing never advances erosion");
        string status = await PhysicsBake(editor, dust, 2.8);
        Check(status.Length == 0, $"Timeline bake stores particle transport ({status})");
        if (status.Length > 0) return;
        await PhysicsSeek(editor, windyTime);
        Check(SamePhase(), "Baking preserves grain phases");
        const string path = "user://transport_test.tres";
        try
        {
            using var scene = editor.capture_scene_data();
            Error saved = ResourceSaver.Save(scene, path);
            using var reopened = ResourceLoader.Load<ActorSceneData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var actor = reopened.actors.Single(item => item.id == dust.id);
            var frames = PathMap(actor.values, "physics", "bake")["frames"].AsGodotArray();
            Check(saved == Error.Ok && actor.get_value("powder_deposition").AsBool() && frames.Count > 0 &&
                frames[^1].AsGodotDictionary()["powder_phase"].AsByteArray().Length > 0, "Serialization preserves transport controls and baked grain phases");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private async Task FluidTimeline(ActorTimelineEditor editor)
    {
        var definition = editor.registry.get_definition("fluid");
        Check(definition != null, "Fluid is in the actor catalog");
        if (definition == null) return;
        var floor = Destructible(editor, Vector3.Down * 0.25f, new Vector3(8, 0.5f, 8), false);
        floor.set_value("physics", new Settings { ["enabled"] = true, ["body_mode"] = 1 });
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        var liquid = AddActor(editor, "fluid", new Settings
        {
            [new StringName("position")] = Vector3.Up,
            [new StringName("fluid_dimensions")] = new Vector3(0.88f, 1.144f, 0.88f),
            [new StringName("fluid_quality")] = 0
        });
        editor.model.clip_for_actor_id(liquid.id)!.duration = 5;
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        Vector3[] Points() => State(editor, liquid)["points"].AsVector3Array();
        await PhysicsSeek(editor, 0);
        int count = Points().Length;
        Check(count is > 15 and < 200, "Liquid volume generates a bounded set of internal particles");
        var runtime = editor._runtime_for_clip(editor.model.clip_for_actor_id(liquid.id)!.id) as KiwiFluidRuntime;
        Check(runtime?.surface?.Mesh?.GetSurfaceCount() == 1 && runtime.surface.GetChildCount() == 0, "Fluid reconstructs a single surface mesh");
        await PhysicsSeek(editor, 0.7);
        var saved = Points();
        Check(saved.Length == count && saved.Min(point => point.Y) > 0.04, "Floor contact preserves the full volume");
        Check(saved.Max(point => new Vector2(point.X, point.Z).Length()) > 0.4, "An uncontained liquid spreads");
        var physics = Physics(editor);
        long steps = physics.steps_taken;
        await PhysicsSeek(editor, 0.7);
        Check(steps == physics.steps_taken, "Pausing never integrates the fluid again");
        await PhysicsSeek(editor, 0.2);
        await PhysicsSeek(editor, 0.7);
        Check(Points().SequenceEqual(saved), "Rewind reconstructs exact fluid positions");
        int generation = physics.generation;
        editor.model.edit_property(liquid, definition, "fluid_color", Colors.Red);
        await PhysicsSeek(editor, 0.7);
        Check(physics.generation == generation, "Appearance edits reuse the physical cache");
        KiwiFluidSettings.preset(editor.model, liquid, 2);
        await PhysicsSeek(editor, 0.2);
        Check(liquid.get_value("fluid_viscosity").AsDouble() > 50 && physics.generation > generation, "Honey changes viscosity and invalidates simulation");
        editor.model.undo();
        await PhysicsSeek(editor, 0.7);
        Check(Points().SequenceEqual(saved), "One undo restores the previous physical recipe");
        var emitter = AddActor(editor, "fluid", new Settings
        {
            [new StringName("position")] = new Vector3(2, 2, 0), [new StringName("fluid_source_mode")] = 1,
            [new StringName("fluid_emit_rate")] = 30.0, [new StringName("fluid_supply")] = 9, [new StringName("fluid_quality")] = 0
        });
        editor.model.clip_for_actor_id(emitter.id)!.duration = 5;
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await PhysicsSeek(editor, 0.4);
        Settings Emitted() => State(editor, emitter);
        var emitted = Emitted()["points"].AsVector3Array();
        Check(emitted.Length == 9 && Emitted()["fluid_ids"].AsInt32Array().Length == 9, "Finite sources retain stable IDs and respect the supply cap");
        await PhysicsSeek(editor, 0.1);
        await PhysicsSeek(editor, 0.4);
        Check(Emitted()["points"].AsVector3Array().SequenceEqual(emitted), "Emitter births and velocities are deterministic");
        string status = await PhysicsBake(editor, liquid, 0.4);
        Check(status.Length == 0, $"Fluid state bakes through the shared timeline ({status})");
        await PhysicsSeek(editor, 0.2);
        const string path = "user://fluid_timeline.tres";
        try
        {
            using var scene = editor.capture_scene_data();
            Check(ResourceSaver.Save(scene, path) == Error.Ok, "Scene writes baked particle state");
            using var reopened = ResourceLoader.Load<ActorSceneData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(reopened.actors.Any(actor => actor.type_id.ToString() == "fluid" &&
                KiwiPhysicsSettings.authored(actor)["bake"].AsGodotDictionary().Count > 0), "Fluid bake survives a resource round trip");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        var config = KiwiFluidSettings.effective(liquid.values);
        config["fluid_dimensions"] = Vector3.One * 10;
        config["budget"] = 16;
        Check(KiwiFluidVolume.generate(config, Transform3D.Identity)["error"].AsString().Length > 0, "Over-budget fluid volumes return a clear error");
    }
}
