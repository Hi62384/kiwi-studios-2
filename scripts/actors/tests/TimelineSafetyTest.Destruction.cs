using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class TimelineSafetyTest
{
    private void DebrisCollision()
    {
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        var definition = registry.get_definition("basic_shape")!;
        using var model = new ActorTimeline();
        using var physics = new KiwiTimelinePhysics { _model = model };
        var collision = (KiwiPhysicsCollisionWorld)physics.world;
        var debris = (KiwiDebrisBridge)physics.debris;
        var destruction = (KiwiDestructionBridge)physics.destruction;
        collision.create();
        try
        {
            ActorData Body(Settings settings)
            {
                var actor = definition.create_actor();
                actor.values[new StringName("physics")] = settings;
                var clip = ActorClip.create(actor);
                model.actors.Add(actor);
                model.clips.Add(clip);
                physics.prototypes[actor.id] = new Settings
                {
                    ["actor"] = actor, ["clip"] = clip, ["geometry"] = new Settings { ["meshes"] = new GArray() }
                };
                return actor;
            }
            var source = Body(new Settings
            {
                ["enabled"] = true, ["gravity"] = 0.0, ["damping"] = 0.0, ["angular_damping"] = 0.0, ["friction"] = 0.0, ["bounce"] = .2
            });
            var fragments = new GArray();
            foreach (int sign in new[] { -1, 1 })
                fragments.Add(new Settings
                {
                    ["id"] = $"{source.id}:fragment:{sign}", ["mesh"] = KiwiModelPrimitives.box(Vector3.One * .5f),
                    ["pose"] = new Transform3D(Basis.Identity, new Vector3(sign, 0, 0)), ["v"] = new Vector3(-sign * 4, 0, 0),
                    ["w"] = Vector3.Zero, ["mass"] = 1.0, ["sleep"] = 0.0
                });
            var state = new Settings
            {
                ["pose"] = Transform3D.Identity, ["type"] = 0, ["initialized"] = true, ["active"] = true, ["v"] = Vector3.Zero,
                ["destruction_detached"] = true, ["destruction_fragments"] = fragments,
                ["destruction_geometry"] = new Settings { ["materials"] = new GArray(), ["rows"] = new GArray(), ["key"] = 0 }
            };
            physics.states[source.id] = state;
            destruction.sync_actor_world(physics, source.id, state, 0);
            for (int step = 0; step < 30; step++) debris.step(physics, step / 60.0, 1.0 / 60);
            var left = fragments[0].AsGodotDictionary();
            var right = fragments[1].AsGodotDictionary();
            Check(left["pose"].AsTransform3D().Origin.X < right["pose"].AsTransform3D().Origin.X,
                "Opposing fragment hulls cannot pass through one another");
            var velocityA = left["v"].AsVector3();
            var velocityB = right["v"].AsVector3();
            Check((velocityA + velocityB).Length() < .001f, "Fragment collision exchanges equal and opposite impulses");
            Check(velocityA.X < 3.5f && velocityB.X > -3.5f, "Mutual contacts change actual motion");

            var target = Body(new Settings { ["enabled"] = true, ["mass"] = 2.0 });
            var targetState = new Settings
            {
                ["pose"] = Transform3D.Identity, ["type"] = 0, ["initialized"] = true, ["active"] = true,
                ["responds"] = true, ["v"] = Vector3.Zero, ["w"] = Vector3.Zero, ["sleep"] = 0.0
            };
            physics.states[target.id] = targetState;
            using var targetShape = new BoxShape3D { Size = Vector3.One };
            collision.add(target.id, targetShape, Transform3D.Identity, 1, 1);
            collision.place(target.id, Transform3D.Identity);
            collision.remove(left["id"].AsString());
            collision.remove(right["id"].AsString());
            fragments.Resize(1);
            var pose = new Transform3D(Basis.Identity, new Vector3(-1.5f, 0, 0));
            left["pose"] = pose;
            left["v"] = new Vector3(6, 0, 0);
            left["w"] = Vector3.Zero;
            destruction.sync_actor_world(physics, source.id, state, 0);
            var motion = new Vector3(3, 0, 0);
            var blocked = collision.move(left["id"].AsString(), pose, motion);
            var ignored = collision.move(left["id"].AsString(), pose, motion, new GArray { target.id });
            Check(blocked["hits"].AsGodotArray().Count > 0 && ignored["hits"].AsGodotArray().Count == 0 && ignored["travel"].AsVector3() == motion,
                "Collision exclusions remove ignored bodies from contact queries");
            for (int step = 0; step < 20; step++) debris.step(physics, (step + 31) / 60.0, 1.0 / 60);
            Check(targetState["v"].AsVector3().X > .1f, "Debris impulses push live rigid bodies");

            collision.remove(target.id);
            physics.states.Remove(target.id);physics.prototypes.Remove(target.id);
            var cloth=Body(new Settings{["enabled"]=true,["type"]=4,["mass"]=3.0,["gravity"]=0.0,["collision"]=true});
            var points=new[]{new Vector3(-2,0,-2),new Vector3(2,0,-2),new Vector3(0,0,2)};
            var clothState=new Settings{["pose"]=Transform3D.Identity,["active"]=true,["initialized"]=true,["type"]=4,
                ["points"]=points,["velocities"]=new Vector3[3],["v"]=Vector3.Zero,["w"]=Vector3.Zero};
            physics.states[cloth.id]=clothState;
            var prototype=physics.prototypes[cloth.id].AsGodotDictionary();
            prototype["geometry"]=new Settings{["bounds"]=new Aabb(new Vector3(-2,0,-2),new Vector3(4,0,4)),["meshes"]=new GArray()};
            prototype["graph"]=new Settings{["local"]=points,["contact_faces"]=new[]{0,1,2}};
            left["pose"]=new Transform3D(Basis.Identity,Vector3.Up);
            left["v"]=Vector3.Down*6;left["w"]=Vector3.Zero;left["sleep"]=0.0;
            destruction.sync_actor_world(physics,source.id,state,1);
            debris.step(physics,1,.2);
            var clothVelocities=clothState["velocities"].AsVector3Array();
            Check(left["pose"].AsTransform3D().Origin.Y>.2f&&clothVelocities.Sum(v=>v.Y)<-.1f&&left["v"].AsVector3().Y>-5,
                "Swept debris contacts a cloth triangle between solver vertices and transfers momentum");
            Check(Math.Abs(clothVelocities.Sum(v=>v.Y)+left["v"].AsVector3().Y+6)<.01,
                "Cloth and debris share equal and opposite impulse at the same timeline time");
        }
        finally
        {
            physics.dispose();
        }
    }

    private async Task BakedAssembly()
    {
        var editor = new ActorTimelineEditor();
        AddChild(editor);
        var view = new SubViewport { Size = new Vector2I(600, 400) };
        AddChild(view);
        editor.runtime_holder = new Node3D();
        view.AddChild(editor.runtime_holder);
        var physics = (KiwiTimelinePhysics)editor.physics;
        const string path = "user://baked assembly.tres";
        try
        {
            var model = editor.model;
            var clip = model.create_actor(editor.registry.get_definition("basic_shape")!, 0, new Settings
            {
                [new StringName("position")] = new Vector3(0, 2, 0), [new StringName("destruction_enabled")] = true
            })!;
            clip.start_time = 0;
            clip.duration = 5;
            clip.layer = 0;
            var actor = model.actor_for_id(clip.actor_id)!;
            actor.values[new StringName("physics")] = new Settings { ["enabled"] = true, ["gravity"] = 1.0, ["collision"] = false };
            var cut = KiwiDestructionDefinition.operation(0, .2);
            cut["impulse"] = 1.0;
            KiwiDestructionDefinition.edit(model, actor, new Settings { ["cut"] = cut });
            string error = await BakeResult(physics.bake_group(editor, 0, 1, 30));
            Check(error.Length == 0, "Source group bake completes");
            async Task Seek(double time)
            {
                editor.canvas!.playhead = time;
                editor._evaluate_runtimes();
                ulong deadline = Time.GetTicksMsec() + 20000;
                while (physics.pending && Time.GetTicksMsec() < deadline)
                {
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    editor._evaluate_runtimes();
                }
                if (physics.pending) throw new TimeoutException("Baked assembly seek timed out.");
            }
            Settings State(ActorData item) => physics.display_states[item.id].AsGodotDictionary();
            await Seek(.5);
            var original = physics._snapshot(new Settings { [actor.id] = State(actor) })[actor.id].AsGodotDictionary();
            var captured = KiwiBakeEditing.portable_scene(editor);
            error = captured["error"].AsString();
            Check(error.Length == 0, "A portable bake contains its authored source");
            if (error.Length > 0) throw new InvalidOperationException(error);
            if (ResourceSaver.Save(captured["scene"].As<ActorSceneData>(), path) != Error.Ok)
                throw new InvalidOperationException("Could not save the baked scene fixture.");
            var scene = ResourceLoader.Load<ActorSceneData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var group = model.instantiate_scene(scene, editor.registry.get_definition("point_3d")!, 2, 3, "Reusable break");
            Check(group != null && Mathf.IsEqualApprox(group.duration, 1), "Assembly duration matches its verified baked interval");
            var parent = model.actor_for_id(group!.actor_id)!;
            parent.values[new StringName("position")] = new Vector3(5, 0, 0);
            parent.values[new StringName("rotation")] = new Vector3(0, 30, 0);
            physics.mark_dirty();
            await Seek(2.5);
            var child = model.actors.FirstOrDefault(item => item.parent_id == parent.id);
            Check(child != null && State(child).TryGetValue("destruction_detached", out var detached) && detached.AsBool(),
                "Instantiated bake replays the fracture at remapped scene time");
            if (child == null) return;
            Settings Fragment(Settings entry) => entry["destruction_fragments"].AsGodotArray()[0].AsGodotDictionary();
            var fragment = Fragment(State(child));
            var offset = physics.animated_world(parent.id, 2.5);
            Check(fragment["pose"].AsTransform3D().IsEqualApprox(offset * Fragment(original)["pose"].AsTransform3D()),
                "Parent transform affects actual baked fragment poses");
            Check(fragment["id"].AsString().StartsWith(child.id + ":fragment:", StringComparison.Ordinal),
                "Baked fragment ownership remaps to the new actor");
            int steps = physics.steps_taken;
            await Seek(2.5);
            Check(physics.steps_taken == steps, "Paused portable playback does not advance simulation");
            Check(Cache(child) == Cache(scene.actors[0]), "Instances share immutable compressed bake data");
            var data = PhysicsSettings(child);
            var bake = data["bake"].AsGodotDictionary();
            var previous = physics._baked(bake, 2.5);
            data["gravity"] = 2.0;
            physics.mark_dirty();
            await Seek(2.5);
            Check(previous.Count > 0 && physics._baked(bake, 2.5).Count == 0, "Physics edits invalidate portable playback and require recalculation");
        }
        finally
        {
            physics.dispose();
            editor.model.history.ClearHistory();
            editor.QueueFree();
            view.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            DirAccess.RemoveAbsolute(path);
        }
    }
}
