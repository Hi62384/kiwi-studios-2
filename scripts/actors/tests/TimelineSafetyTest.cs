using System;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class TimelineSafetyTest : Node
{
    [Export(PropertyHint.Enum, "Sibling Collisions,Structure Performance,Bake Interval,Cave Physics,Water Physics,Debris Collision,Baked Assembly")] public int Suite { get; set; }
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
                case 0: SiblingCollisions(); break;
                case 1: StructurePerformance(); break;
                case 2: await BakeInterval(); break;
                case 3: await TerrainPhysics(false); break;
                case 4: await TerrainPhysics(true); break;
                case 5: DebrisCollision(); break;
                case 6: await BakedAssembly(); break;
                default: throw new InvalidOperationException("Unknown timeline fixture.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        for (int pass = 0; pass < 3; pass++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"TIMELINE_SAFETY suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private void SiblingCollisions()
    {
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        var definition = registry.get_definition("point_3d")!;
        using var model = new ActorTimeline();
        var a = model.create_actor(definition, 0)!;
        var child = model.create_actor(definition, 6)!;
        var b = model.create_actor(definition, 12)!;
        try
        {
            model.set_parent(child.actor_id, a.actor_id);
            model.set_timeline_children_visible(a.actor_id, false);
            model.focus_actor(b.actor_id);
            Check(model.hidden_clip_obstructs_view(model._index_of(a.id)), "Focusing B displays hidden sibling A");
            Check(!model.can_place(b.id, a.start_time, b.duration, a.layer), "B cannot overlap A");
            model.focus_actor(a.actor_id);
            Check(model.hidden_clip_obstructs_view(model._index_of(b.id)), "Focusing A displays hidden sibling B");
            Check(!model.can_place(a.id, b.start_time, a.duration, b.layer), "A cannot overlap B");
            var target = new Settings
            {
                ["start"] = b.start_time, ["duration"] = a.duration, ["layer"] = b.layer, ["offset"] = a.source_offset
            };
            Check(!model.can_place_group(new Settings { [a.id] = target }), "Drag preview rejects sibling overlap");
            Check(model.can_place(child.id, b.start_time, child.duration, b.layer), "Isolated child C can share space with B");
            model.select(child.id);
            Check(!model.hidden_clip_obstructs_view(model._index_of(b.id)), "Selecting C hides the unrelated obstruction for B");
            model.select(a.id, true);
            Check(model.hidden_clip_obstructs_view(model._index_of(b.id)), "Adding A to the selection restores the obstruction for B");
            model.move_clip(a.id, b.start_time, b.layer);
            Check(a.start_time + a.duration <= b.start_time || a.start_time >= b.start_time + b.duration, "Moving A snaps away from B");
            model.leave_actor_focus();
            Check(model.can_place_group(new Settings()), "Returning to the section retains valid placements");
        }
        finally
        {
            model.history.ClearHistory();
        }
    }

    private void StructurePerformance()
    {
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        var definition = registry.get_definition("basic_shape")!;
        foreach (int count in new[] { 16, 64, 128 })
        {
            using var model = new ActorTimeline();
            using var physics = new KiwiTimelinePhysics { _model = model };
            var structure = (KiwiStructureBridge)physics.structure;
            try
            {
                for (int index = 0; index < count; index++)
                {
                    var point = new Vector3(index, 0, 0);
                    var actor = definition.create_actor(new Settings
                    {
                        [new StringName("structure_enabled")] = true, [new StringName("structure_role")] = index == 0 ? 1 : 0,
                        [new StringName("position")] = point
                    });
                    var clip = ActorClip.create(actor);
                    model.actors.Add(actor);
                    model.clips.Add(clip);
                    var geometry = new Settings { ["meshes"] = new GArray(), ["bounds"] = new Aabb(-Vector3.One * .5f, Vector3.One) };
                    physics.prototypes[actor.id] = new Settings { ["actor"] = actor, ["clip"] = clip, ["geometry"] = geometry };
                    physics.states[actor.id] = new Settings
                    {
                        ["active"] = true, ["type"] = 0, ["initialized"] = true,
                        ["pose"] = new Transform3D(Basis.Identity, point), ["v"] = Vector3.Zero, ["w"] = Vector3.Zero, ["sleep"] = 0.0
                    };
                    if (index == 0) continue;
                    var link = KiwiStructure.connection(actor.id, Vector3.Right * .5f, Vector3.Left * .5f);
                    link["prevent_failure"] = true;
                    model.actors[index - 1].values[new StringName("structure_connections")] = new Settings { ["joint"] = link };
                }

                structure.step(physics, 0, 0);
                ulong elapsed = 0;
                const double step = 1.0 / 60;
                for (int frame = 1; frame <= 5; frame++)
                {
                    foreach (var raw in physics.states.Values)
                    {
                        var state = raw.AsGodotDictionary();
                        var velocity = state["v"].AsVector3() + Vector3.Down * (float)(9.8 * step);
                        var pose = state["pose"].AsTransform3D();
                        pose.Origin += velocity * (float)step;
                        state["v"] = velocity;
                        state["pose"] = pose;
                    }
                    ulong start = Time.GetTicksUsec();
                    structure.step(physics, frame * step, step);
                    elapsed += Time.GetTicksUsec() - start;
                }
                GD.Print($"Structure elements={count} joints={count - 1} mean_ms={elapsed / 5000.0:F2} graph_rebuilds={structure.graph_builds}");
                Check(structure.graph_builds == 1, $"Stable topology keeps the same island graph for {count} elements");
            }
            finally
            {
                physics.dispose();
            }
        }
    }

    private static Settings PhysicsSettings(ActorData actor) => actor.values[new StringName("physics")].AsGodotDictionary();
    private static KiwiPhysicsBakeCache Cache(ActorData actor) => PhysicsSettings(actor)["bake"].AsGodotDictionary()["cache"].As<KiwiPhysicsBakeCache>();
    private static Transform3D Pose(KiwiPhysicsBakeCache cache, ActorData actor, int frame) =>
        cache.frame(frame)[actor.id].AsGodotDictionary()["pose"].AsTransform3D();

    private async Task<string> BakeResult(Variant result)
    {
        if (result.VariantType != Variant.Type.Signal) return result.AsString();
        var signal = result.AsSignal();
        var arguments = await ToSignal(signal.Owner, signal.Name);
        return arguments.Length == 1 ? arguments[0].AsString() : throw new InvalidOperationException("Bake returned no result.");
    }

    private async Task BakeInterval()
    {
        var editor = new ActorTimelineEditor();
        var view = new SubViewport { Size = new Vector2I(600, 400) };
        AddChild(editor);
        AddChild(view);
        var physics = (KiwiTimelinePhysics)editor.physics;
        editor.runtime_holder = new Node3D();
        view.AddChild(editor.runtime_holder);
        KiwiPhysicsBakeCache? replacement = null;
        try
        {
            var clip = editor.model.create_actor(editor.registry.get_definition("basic_shape")!, 0,
                new Settings { [new StringName("position")] = new Vector3(0, 2, 0) })!;
            clip.duration = 5;
            clip.layer = editor.model.clips.Count - 1;
            var cube = editor.model.selected_actor()!;
            cube.values[new StringName("physics")] = new Settings { ["enabled"] = true, ["gravity"] = 1.0, ["collision"] = false };

            var error = await BakeResult(physics.bake_group(editor, 0, 1, 30));
            Check(error.Length == 0, "Original interacting bake completes");
            if (error.Length > 0) throw new InvalidOperationException(error);
            var previous = PhysicsSettings(cube)["bake"].AsGodotDictionary().Duplicate();
            var original = Cache(cube);
            var exact = Pose(original, cube, 30);
            var options = new Settings
            {
                ["reuse"] = previous, ["recalculate_from"] = .5, ["external"] = true, ["directory"] = "user://interval-bakes"
            };
            error = await BakeResult(physics.bake_group(editor, 0, 1, 30, default, options));
            Check(error.Length == 0, "Verified interval resumes from a fixed-step checkpoint: " + error);
            if (error.Length > 0) throw new InvalidOperationException(error);
            replacement = Cache(cube);
            Check(replacement != original && Pose(replacement, cube, 10) == Pose(original, cube, 10), "Unchanged prefix is exact");
            Check(Pose(replacement, cube, 30).IsEqualApprox(exact), "Resumed simulation matches full recalculation");
            editor.model.undo();
            Check(Cache(cube) == original, "Interval replacement is one atomic undo");
            editor.model.redo();
            Check(Cache(cube) == replacement, "Redo restores the streamed interval cache");
            var changed = KiwiPhysicsSettings.authored(cube);
            changed["gravity"] = 2.0;
            cube.values[new StringName("physics")] = changed;
            error = await BakeResult(physics.bake_group(editor, 0, 1, 30, default,
                new Settings { ["reuse"] = previous, ["recalculate_from"] = .5 }));
            Check(error.Contains("earlier physical edits", StringComparison.Ordinal) && Cache(cube) == replacement,
                "Earlier physical edits reject unsafe prefix reuse without replacing the bake");
        }
        finally
        {
            replacement?.abort_stream();
            physics.dispose();
            editor.QueueFree();
            view.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }
}
