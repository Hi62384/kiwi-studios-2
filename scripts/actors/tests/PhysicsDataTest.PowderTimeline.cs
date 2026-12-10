using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class PhysicsDataTest
{
    private async Task PowderScenario(bool simulate)
    {
        var editor = new ActorTimelineEditor();
        var view = new SubViewport { Size = new Vector2I(640, 480) };
        AddChild(editor);
        AddChild(view);
        editor.runtime_holder = new Node3D();
        view.AddChild(editor.runtime_holder);
        try
        {
            if (simulate) await GranularCollisions(editor);
            else await GranularSources(editor);
        }
        finally
        {
            ResetPhysicsScene(editor);
            editor.QueueFree();
            view.QueueFree();
            await PhysicsFrames(3);
        }
    }

    private async Task GranularCollisions(ActorTimelineEditor editor)
    {
        var model = editor.model;
        var physics = Physics(editor);
        void Sync() => model.EmitSignal(ActorTimeline.SignalName.changed);
        Task Seek(double time) => PhysicsSeek(editor, time, 180000);
        var definition = editor.registry.get_definition("powder")!;
        ActorData Box(Vector3 center, Vector3 size, int mode)
        {
            var item = Destructible(editor, center, size, false);
            item.set_value("physics", new Settings { ["enabled"] = true, ["body_mode"] = mode, ["friction"] = 0.8, ["bounce"] = 0.1 });
            return item;
        }
        Box(Vector3.Down * 0.1f, new Vector3(30, 0.2f, 15), 1);
        Box(new Vector3(-0.32f, 0.7f, 0), new Vector3(0.1f, 1.4f, 0.7f), 1);
        Box(new Vector3(0.32f, 0.7f, 0), new Vector3(0.1f, 1.4f, 0.7f), 1);
        Box(new Vector3(0, 0.7f, -0.32f), new Vector3(0.7f, 1.4f, 0.1f), 1);
        Box(new Vector3(0, 0.7f, 0.32f), new Vector3(0.7f, 1.4f, 0.1f), 1);
        var sand = AddActor(editor, "powder", new Settings
        {
            [new StringName("position")] = Vector3.Up, [new StringName("powder_dimensions")] = Vector3.One * 0.44f,
            [new StringName("powder_spacing")] = 0.11, [new StringName("powder_radius")] = 0.045
        });
        model.clip_for_actor_id(sand.id)!.duration = 5;
        Sync();
        await Seek(1.2);
        Vector3[] Sand() => Points(editor, sand);
        var placed = Sand();
        Check(placed.Length == 64 && placed.Min(point => point.Y) > 0.04 && placed.Max(point => point.Y) < 0.8,
            "Native colliders catch falling grains and support a pile");
        var snapshot = physics._snapshot(new Settings { [sand.id] = State(editor, sand) })[sand.id].AsGodotDictionary();
        long steps = physics.steps_taken;
        await Seek(1.2);
        Check(physics.steps_taken == steps, "Paused powder takes no extra steps");
        await Seek(0.3);
        await Seek(1.2);
        Check(Sand().SequenceEqual(placed) &&
            State(editor, sand)["velocities"].AsVector3Array().SequenceEqual(snapshot["velocities"].AsVector3Array()) &&
            State(editor, sand)["powder_sleep"].AsFloat32Array().SequenceEqual(snapshot["powder_sleep"].AsFloat32Array()),
            "Rewind restores exact positions, velocities and sleep state");
        int generation = physics.generation;
        model.edit_property(sand, definition, "powder_color", Colors.Red);
        await Seek(1.2);
        Check(physics.generation == generation, "Color changes preserve physical caches");
        model.edit_property(sand, definition, "powder_friction", 0.15);
        await Seek(1.2);
        Check(physics.generation > generation, "Friction edits invalidate subsequent simulation");
        model.undo();
        await Seek(1.2);
        Check(Sand().SequenceEqual(placed), "Undo restores the prior granular simulation");
        TransportKey(sand, new[] { "powder_cohesion" }, 0, 0.0);
        TransportKey(sand, new[] { "powder_cohesion" }, 1, 2.0);
        Sync();
        await Seek(0.5);
        Check(Math.Abs(KiwiPowderBridge.values(physics, sand.id, 0.5)["powder_cohesion"].AsDouble() - 1) < 0.001,
            "Physical properties sample the ordinary animation track");
        sand.animation_tracks.Clear();
        var emitter = AddActor(editor, "powder", new Settings
        {
            [new StringName("position")] = new Vector3(2, 0.8f, 0), [new StringName("powder_source_mode")] = 1,
            [new StringName("powder_emit_rate")] = 36.0, [new StringName("powder_emit_radius")] = 0.12,
            [new StringName("powder_emit_end")] = 1.0, [new StringName("powder_radius")] = 0.045
        });
        model.clip_for_actor_id(emitter.id)!.duration = 5;
        Sync();
        await Seek(1.8);
        var pile = Points(editor, emitter);
        Check(pile.Length == 36 && pile.Max(point => point.Y) > 0.13, "Emitted grains accumulate into a supported pile");
        await Seek(2.3);
        float Drift() => pile.Zip(Points(editor, emitter)).Max(pair => pair.First.DistanceTo(pair.Second));
        Check(Drift() < 0.15, $"The emitted pile settles after the source stops (drift={Drift():F5}m)");
        var tool = Box(Vector3.Zero, new Vector3(0.22f, 0.8f, 0.8f), 2);
        var start = new Vector3(1.2f, 0.4f, 0);
        TransportKey(tool, new[] { "position" }, 0, start);
        TransportKey(tool, new[] { "position" }, 1.5, start);
        TransportKey(tool, new[] { "position" }, 2.3, new Vector3(2.6f, 0.4f, 0));
        Sync();
        await Seek(2.3);
        Check(Drift() > 0.15, "An animated solid collider displaces grains");
        var block = Box(Vector3.Up * 1.8f, new Vector3(0.5f, 0.3f, 0.5f), 0);
        block.set_value("physics", new Settings
        {
            ["enabled"] = true, ["mass"] = 2.0, ["inherit_velocity"] = false, ["friction"] = 0.8, ["damping"] = 0.1
        });
        Sync();
        foreach (double time in new[] { 0.6, 0.8, 1, 1.5 }) await Seek(time);
        float BlockHeight() => Pose(State(editor, block)).Origin.Y;
        float Speed() => State(editor, block)["v"].AsVector3().Length();
        float light = BlockHeight();
        Check(light is > 0.21f and < 1.1f && Speed() < 2, "The granular bed supports a dynamic rigid body above the floor");
        block.get_value("physics").AsGodotDictionary()["mass"] = 20.0;
        Sync();
        await Seek(1.5);
        Check(BlockHeight() > 0.21f && BlockHeight() <= light + 0.03f && Speed() < 2, "A heavier rigid body compacts the bed without tunneling");
        var compacted = State(editor, sand);
        Check(compacted["powder_radii"].AsFloat32Array().All(radius => Math.Abs(radius - 0.045) < 0.00001) &&
            compacted["powder_compaction"].AsFloat32Array().Any(value => value > 0.1f), "Packing records compression without shrinking grains");
        await Seek(0.2);
        var before = Sand();
        string status = await PhysicsBake(editor, sand, 0.3);
        Check(status.Length == 0, $"Shared bake stores complete granular states ({status})");
        await Seek(0.2);
        Check(Sand().SequenceEqual(before), "Baked granular playback matches the live timeline");
        physics.freeze(model, emitter);
        await Seek(2.5);
        var held = Points(editor, emitter);
        await Seek(3);
        Check(held.SequenceEqual(Points(editor, emitter)), "Freeze holds every grain in place");
        model.undo();
        await Seek(0.2);
        const string path = "user://powder_physics_roundtrip.tres";
        try
        {
            using var scene = editor.capture_scene_data();
            Check(ResourceSaver.Save(scene, path) == Error.Ok, "Baked packed states save with a scene");
            using var loaded = ResourceLoader.Load<ActorSceneData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded.actors.Any(actor => actor.id == sand.id && KiwiPhysicsSettings.authored(actor)["bake"].AsGodotDictionary().Count > 0),
                "Reopening retains baked grain state");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        Check(((KiwiPhysicsCollisionWorld)physics.world).bodies.Count < 16, "Grains reuse native collision probes");
    }

    private async Task GranularSources(ActorTimelineEditor editor)
    {
        var model = editor.model;
        var physics = Physics(editor);
        void Sync() => model.EmitSignal(ActorTimeline.SignalName.changed);
        Task Seek(double time) => PhysicsSeek(editor, time);
        var definition = editor.registry.get_definition("powder");
        Check(definition != null, "Powder is available in the normal Scene registry");
        if (definition == null) return;
        ActorData Add(string type, Settings? values = null)
        {
            var actor = AddActor(editor, type, values ?? new Settings());
            model.clip_for_actor_id(actor.id)!.duration = 6;
            if (type == "powder") actor.set_value("powder_simulate", false);
            Sync();
            return actor;
        }
        void Key(ActorData actor, string path, double time, Variant value) => TransportKey(actor, new[] { path }, time, value);
        KiwiPowderRuntime Runtime(ActorData actor) => (KiwiPowderRuntime)editor._runtime_for_clip(model.clip_for_actor_id(actor.id)!.id)!;
        Vector3[] Sample(ActorData actor) => Points(editor, actor);
        int Grains(ActorData actor) => Sample(actor).Length;
        var volume = Add("powder");
        await Seek(0);
        var initial = State(editor, volume);
        Check(Grains(volume) == 216 && Runtime(volume).instance_count() == 216, "Packed grain state drives actual instance batches");
        Check(initial["powder_ids"].AsInt32Array().Length == 216 && initial["powder_masses"].AsFloat32Array().FirstOrDefault() > 0 &&
            initial["powder_radii"].AsFloat32Array().FirstOrDefault() > 0, "Generated grains retain their physical fields and identity");
        var powder = (KiwiPowderBridge)physics.powder;
        long generation = powder.generation_count, updates = Runtime(volume).preview_updates;
        await Seek(0.8);
        await Seek(0);
        await Seek(0.8);
        Check(powder.generation_count == generation && Runtime(volume).preview_updates == updates, "Stationary replacements reuse cached source and preview");
        model.edit_property(volume, definition, "powder_dimensions", Vector3.One * 0.5f);
        await Seek(0);
        Check(Grains(volume) < 216, "Dimensions regenerate the finite source");
        model.undo();
        await Seek(0);
        Check(Grains(volume) == 216, "Undo restores original dimension sampling");
        model.redo();
        await Seek(0);
        Check(Grains(volume) < 216, "Redo restores the smaller source");
        var parent = Add("point_3d");
        Key(parent, "position", 0, Vector3.Zero);
        Key(parent, "position", 3, Vector3.Right * 6);
        var emitter = Add("powder", new Settings
        {
            [new StringName("powder_source_mode")] = 1, [new StringName("powder_emit_rate")] = 12.0,
            [new StringName("powder_emit_shape")] = 0
        });
        emitter.parent_id = parent.id;
        editor._recreate_runtimes();
        Sync();
        await Seek(0);
        Check(Grains(emitter) == 0, "An emitter begins empty at source time zero");
        await Seek(1);
        var emitted = Sample(emitter);
        int[] Ids(ActorData actor) => State(editor, actor)["powder_ids"].AsInt32Array();
        var identities = Ids(emitter);
        var velocities = State(editor, emitter)["velocities"].AsVector3Array();
        Check(emitted.Length == 12 && identities.SequenceEqual(Enumerable.Range(0, 12)), "A known rate yields exact counts and stable IDs");
        Check(Math.Abs(emitted[0].X - 1.0 / 6) < 0.001 && Math.Abs(emitted[^1].X - 2) < 0.001, "The moving parent is sampled at each birth time");
        await Seek(2);
        Check(Grains(emitter) == 24 && Sample(emitter)[0] == emitted[0], $"Released grains stop following the moving parent (count={Grains(emitter)}, original={emitted[0]}, actual={Sample(emitter).FirstOrDefault()})");
        long steps = physics.steps_taken;
        await Seek(2);
        Check(steps == physics.steps_taken, "Pausing emits nothing");
        await Seek(0.1);
        await Seek(1);
        Check(Sample(emitter).SequenceEqual(emitted) && Ids(emitter).SequenceEqual(identities) &&
            State(editor, emitter)["velocities"].AsVector3Array().SequenceEqual(velocities), "Rewind restores exact birth state");
        await Seek(0.087);
        Check(Grains(emitter) == 1, "Fractional playback displays a particle immediately after birth");
        Key(emitter, "powder_emit_rate", 0, 0.0);
        Key(emitter, "powder_emit_rate", 2, 24.0);
        Sync();
        await Seek(2);
        Check(Grains(emitter) == 24, $"Ordinary animation tracks integrate variable emission rate (count={Grains(emitter)})");
        emitter.animation_tracks.Clear();
        emitter.set_value("powder_continuous", false);
        emitter.set_value("powder_supply", 5);
        Sync();
        await Seek(2);
        Check(Grains(emitter) == 5, "Finite supply caps emission");
        var source = Add("basic_shape", new Settings
        {
            [new StringName("position")] = new Vector3(4, 2, 0), [new StringName("rotation")] = Vector3.Up * 30,
            [new StringName("scale")] = new Vector3(2, 1, 1)
        });
        Settings MeshSource(ActorData item) => new()
        {
            [new StringName("powder_shape")] = 3, [new StringName("powder_mesh_actor")] = item.id
        };
        var fill = Add("powder", MeshSource(source));
        await Seek(0);
        var planted = Sample(fill);
        Check(planted.Length > 10 && State(editor, fill)["powder_error"].AsString().Length == 0, "Actor references fill the actual transformed mesh");
        source.set_value("position", source.get_value("position").AsVector3() + Vector3.Right);
        Sync();
        await Seek(0);
        Check(Math.Abs(Sample(fill)[0].X - planted[0].X - 1) < 0.001, "Transform edits invalidate a mesh-referenced finite volume");
        string fillId = fill.id, sourceId = source.id;
        const string path = "user://powder_source_roundtrip.tres";
        try
        {
            using var scene = editor.capture_scene_data();
            Check(ResourceSaver.Save(scene, path) == Error.Ok, "Scene saves normal powder configuration");
            using var loaded = ResourceLoader.Load<ActorSceneData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var saved = loaded.actors.Single(actor => actor.id == fillId);
            Check(saved.get_value("powder_mesh_actor").AsString() == sourceId && saved.animation_tracks.Count == fill.animation_tracks.Count,
                "Reopening retains source references and tracks");
            Check(!Godot.FileAccess.GetFileAsString(path).Contains("powder_birth_positions", StringComparison.Ordinal),
                "Unbaked saves reconstruct runtime arrays instead of serializing them");
            var original = Sample(fill);
            var savedIds = Ids(fill);
            editor.restore_scene_data(loaded);
            await Seek(0);
            fill = model.actor_for_id(fillId)!;
            source = model.actor_for_id(sourceId)!;
            Check(Sample(fill).SequenceEqual(original) && Ids(fill).SequenceEqual(savedIds), "Unbaked state reproduces positions and IDs after reopen");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        Settings Emitter(double rate) => new()
        {
            [new StringName("powder_source_mode")] = 1, [new StringName("powder_emit_rate")] = rate
        };
        var trimmed = Add("powder", Emitter(10));
        var clip = model.clip_for_actor_id(trimmed.id)!;
        clip.start_time = 1;
        clip.source_offset = 0.5;
        clip.playback_speed = 2;
        Sync();
        await Seek(1);
        Check(Grains(trimmed) == 5, $"Trimmed clips replay source-time emission history (count={Grains(trimmed)})");
        trimmed.get_value("physics").AsGodotDictionary()["activation"] = 0.25;
        Sync();
        await Seek(1);
        Check(Grains(trimmed) == 2, "Emission respects source-time activation");
        var snapshots = new Godot.Collections.Array<Settings>();
        using var instance = new ActorSceneData();
        foreach (var actor in new[] { source, fill })
        {
            var timing = model.clip_for_actor_id(actor.id)!;
            snapshots.Add(new Settings
            {
                ["actor"] = actor, ["source_id"] = actor.id, ["source_parent"] = actor.parent_id, ["start"] = timing.start_time,
                ["duration"] = timing.duration, ["offset"] = timing.source_offset, ["speed"] = timing.playback_speed, ["layer"] = timing.layer
            });
            instance.actors.Add(actor);
            instance.clips.Add(timing);
        }
        instance.sections = model.sections;
        var copies = model.paste_snapshots(snapshots, 0, 20).Select(timing => model.actor_for_id(timing.actor_id)!).ToArray();
        var copiedSource = copies.FirstOrDefault(actor => actor.type_id.ToString() != "powder");
        var copiedPowder = copies.FirstOrDefault(actor => actor.type_id.ToString() == "powder");
        Check(copiedSource != null && copiedPowder?.get_value("powder_mesh_actor").AsString() == copiedSource.id, "Copying source and powder remaps the dependency");
        model.undo();
        var root = model.instantiate_scene(instance, editor.registry.get_definition("point_3d")!, 0, 20)!;
        Check(model.actors.Any(actor => actor.id != fill.id && actor.type_id.ToString() == "powder" && actor.parent_id == root.actor_id &&
            actor.get_value("powder_mesh_actor").AsString() != source.id &&
            model.actor_for_id(actor.get_value("powder_mesh_actor").AsString()) != null), "Scene instancing remaps internal powder dependencies");
        var toggled = Add("powder", Emitter(30));
        Key(toggled, "powder_enabled", 0, true);
        Key(toggled, "powder_enabled", 0.2, false);
        Key(toggled, "powder_enabled", 0.4, true);
        Sync();
        await Seek(0.399);
        await Seek(0.5);
        Check(Grains(toggled) == 3 && State(editor, toggled)["powder_birth_times"].AsFloat64Array()[0] >= 0.4,
            $"Animated disabling and enabling resets births across fractional seeks (count={Grains(toggled)})");
        var delayed = Add("powder");
        delayed.get_value("physics").AsGodotDictionary()["activation"] = 1.0;
        Sync();
        await Seek(0.999);
        Check(Runtime(delayed).instance_count() == 0, "Fractional playback hides volumes before activation");
        await Seek(1);
        Check(Grains(delayed) == 216, "The finite volume appears at activation");
        var group = Add("point_3d");
        var nested = Add("basic_shape", new Settings { [new StringName("box_size")] = Vector3.One * 0.4f });
        nested.parent_id = group.id;
        editor._recreate_runtimes();
        var grouped = Add("powder", MeshSource(group));
        await Seek(0);
        int count = Grains(grouped);
        nested.set_value("box_size", new Vector3(0.8f, 0.4f, 0.4f));
        Sync();
        await Seek(0);
        Check(Grains(grouped) > count && State(editor, grouped)["powder_error"].AsString().Length == 0,
            "Nested geometry changes invalidate the group-referenced source");
    }
}
