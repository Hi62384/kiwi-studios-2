using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class PhysicsDataTest
{
    private async Task TimelineSimulation()
    {
        var editor = new ActorTimelineEditor();
        var viewport = new SubViewport { Size = new Vector2I(640, 480) };
        AddChild(editor);
        AddChild(viewport);
        var holder = new Node3D();
        editor.runtime_holder = holder;
        viewport.AddChild(holder);
        var model = editor.model;
        var physics = Physics(editor);
        void Sync() => model.EmitSignal(ActorTimeline.SignalName.changed);
        Task Seek(double time) => PhysicsSeek(editor, time, 120000);
        ActorData Create(Vector3 position, Settings simulation, Settings? geometry = null)
        {
            geometry ??= new Settings();
            geometry[new StringName("position")] = position;
            var actor = AddActor(editor, "basic_shape", geometry);
            model.clip_for_actor_id(actor.id)!.duration = 12;
            var config = KiwiPhysicsSettings.defaults();
            config.Merge(simulation, true);
            config["enabled"] = true;
            actor.set_value("physics", config);
            Sync();
            return actor;
        }
        Transform3D Transform(ActorData actor) => Pose(State(editor, actor));
        float Height(ActorData actor) => Transform(actor).Origin.Y;
        Settings Prototype(ActorData actor) => physics.prototypes[actor.id].AsGodotDictionary();
        Vector3[] Rest(ActorData actor) => Prototype(actor)["graph"].AsGodotDictionary()["rest"].AsVector3Array();
        string bakePath = $"user://physics_bake_{ActorData.new_id()}.tres";
        string scenePath = $"user://physics_scene_{ActorData.new_id()}.tres";
        try
        {
            Create(Vector3.Down * 0.5f, new Settings { ["body_mode"] = 1, ["bounce"] = 0.0 },
                new Settings { [new StringName("box_size")] = new Vector3(20, 1, 20) });
            var ball = Create(Vector3.Up * 3, new Settings { ["damping"] = 0.0, ["bounce"] = 0.6 },
                new Settings { [new StringName("shape")] = 1, [new StringName("sphere_radius")] = 0.5, [new StringName("sphere_height")] = 1.0,
                    [new StringName("sphere_radial_segments")] = 12, [new StringName("sphere_rings")] = 6 });
            await Seek(0);
            Check(Mathf.IsEqualApprox(Height(ball), 3), "Physics starts at the authored pose");
            await Seek(0.5);
            Check(Height(ball) is > 1.6f and < 2, "The ball falls in fixed timeline time");
            var firstHalf = Transform(ball);
            int steps = physics.steps_taken;
            await PhysicsFrames(20);
            Check(physics.steps_taken == steps && Transform(ball).IsEqualApprox(firstHalf), "Pausing advances no simulation");
            await Seek(1.2);
            Check(Height(ball) > 0.49, "Swept collision catches the falling ball");
            await Seek(0.5);
            Check(Transform(ball).IsEqualApprox(firstHalf), "Rewind restores historical transforms");
            await Seek(3);
            var atThree = Transform(ball);
            physics.signature = "";
            physics.mark_dirty();
            await Seek(3);
            Check(Transform(ball).IsEqualApprox(atThree), "Direct seek and replay yield identical poses");
            steps = physics.steps_taken;
            await Seek(3);
            Check(physics.steps_taken == steps, "Repeated sampling uses the cache");
            double interval = 1.0 / physics.rate;
            await Seek(3 + interval * .25);
            steps = physics.steps_taken;
            var early = Transform(ball);
            await Seek(3 + interval * .75);
            Check(physics.steps_taken == steps, "Fractional seeks reuse the enclosing fixed-step bracket");
            await Seek(3 + interval * .25);
            Check(physics.steps_taken == steps && Transform(ball).IsEqualApprox(early), "Reverse fractional seeks reuse the bracket and reproduce poses");
            await Seek(3);
            Check(Transform(ball).IsEqualApprox(atThree), "Exact lower endpoint restores the fixed step");
            int generation = physics.generation;
            model.rename_actor(ball, "Renamed ball");
            await Seek(3);
            Check(physics.generation == generation, "An unrelated name edit preserves physics state");
            KiwiPhysicsSettings.edit(model, ball, "gravity", 3.0);
            await Seek(0.5);
            Check(physics.generation > generation && Height(ball) > firstHalf.Origin.Y, "Gravity edits invalidate cached motion");
            model.undo();
            await Seek(0.5);
            Check(Transform(ball).IsEqualApprox(firstHalf), "Undo restores the original trajectory");
            model.redo();
            await Seek(0.5);
            Check(Height(ball) > firstHalf.Origin.Y, "Redo replays with edited gravity");

            var timed = Create(new Vector3(4, 4, 0), new Settings
            {
                ["activation"] = 2.0, ["collision"] = false, ["inherit_velocity"] = false, ["damping"] = 0.0
            });
            await Seek(1);
            Check(Height(timed) == 4, "Body stays at rest before activation");
            await Seek(2);
            Check(Height(timed) == 4, "Activation initializes at the exact release pose");
            await Seek(2.5);
            Check(Height(timed) is > 2.6f and < 3.0f, "Simulation starts at release time");
            var cube = Create(new Vector3(-4, 2, 0), new Settings { ["type"] = 2, ["stiffness"] = 20.0, ["position_limit"] = 1.0, ["collision"] = false });
            await Seek(1);
            Check(Height(cube) is > 1 and < 1.95f, "Jiggle responds to gravity within its spring offset");
            var cloth = Create(new Vector3(0, 4, 3), new Settings
            {
                ["type"] = 4, ["pin_region"] = 1, ["collision"] = false, ["particles"] = 64, ["stretch"] = 0.9,
                ["bend"] = 0.05, ["wind"] = new Vector3(0, 0, 5)
            }, new Settings
            {
                [new StringName("shape")] = 4, [new StringName("plane_size")] = new Vector2(2, 2), [new StringName("plane_orientation")] = 2,
                [new StringName("plane_subdivide_width")] = 5, [new StringName("plane_subdivide_depth")] = 5
            });
            await Seek(0.6);
            var clothPoints = Points(editor, cloth);
            Check(clothPoints.Length > 3 && clothPoints.Zip(Rest(cloth)).Max(pair => pair.First.DistanceTo(pair.Second)) > 0.05,
                "Cloth visibly deforms independently at multiple vertices");
            await Seek(1.1);
            await Seek(0.6);
            Check(Points(editor, cloth).SequenceEqual(clothPoints), "Rewinding restores the entire cloth mesh");
            Check(editor._runtime_for_clip(model.clip_for_actor_id(cloth.id)!.id)?.Get("content").AsGodotObject() is MeshInstance3D { Mesh: ArrayMesh },
                "Cloth drives the rendered mesh");
            await VerifyClothSelfCollision(editor);
            VerifySweptRopeSelfCollision();
            var triangle = new[] { Vector3.Zero, Vector3.Right, Vector3.Up };
            using var fixedPoint = new Settings { [0] = Vector3.Zero };
            var pressureVelocities = new Vector3[3];
            Check(TimelinePhysicsOperations.ApplyClothAirPressure(triangle, pressureVelocities, new[] { 0, 1, 2 },
                fixedPoint, Vector3.Back * 5, 1, 1f / 60, 1) &&
                pressureVelocities[0] == Vector3.Zero && pressureVelocities[1].Z > 0,
                "Cloth pressure pushes along face normal and leaves pins fixed");
            Array.Clear(pressureVelocities);
            Check(TimelinePhysicsOperations.ApplyClothAirPressure(triangle, pressureVelocities, new[] { 0, 1, 2 },
                fixedPoint, Vector3.Right * 5, 1, 1f / 60, 1) && pressureVelocities.All(v => v == Vector3.Zero),
                "Tangential airflow produces no normal pressure");
            Check(!TimelinePhysicsOperations.ApplyClothAirPressure(new Vector3[3], pressureVelocities, new[] { 0, 1, 2 },
                fixedPoint, Vector3.Back * 5, 1, 1f / 60, 1), "Degenerate pressure faces fall back to wind");

            var attachment = new Vector3(4, 4, 3);
            var rope = Create(attachment, new Settings
            {
                ["type"] = 5, ["rope_start"] = true, ["rope_end"] = false, ["rope_points"] = 12, ["rope_length"] = 2.0,
                ["collision"] = false, ["wind"] = Vector3.Right * 3
            });
            await Seek(0.8);
            var ropePoints = Points(editor, rope);
            Check(ropePoints.Length == 12 && ropePoints[0].DistanceTo(attachment) < 0.001f, "Rope simulates twelve points with a fixed start");
            Check(Prototype(rope)["rope_node"].As<MeshInstance3D>().Mesh?.GetSurfaceCount() == 1, "Rope creates real tube geometry");
            Check(ropePoints.Zip(ropePoints.Skip(1)).Max(pair => Math.Abs(pair.First.DistanceTo(pair.Second) - 2.0 / 11)) < 0.08,
                "Rope constraints preserve its approximate length");
            var soft = Create(new Vector3(-3, 3, 3), new Settings
            {
                ["type"] = 1, ["collision"] = true, ["particles"] = 64, ["stretch"] = 0.7, ["recovery"] = 5.0
            }, new Settings
            {
                [new StringName("box_subdivide_width")] = 2, [new StringName("box_subdivide_height")] = 2, [new StringName("box_subdivide_depth")] = 2
            });
            await Seek(1);
            var softPoints = Points(editor, soft);
            Check(softPoints.Length > 8 && softPoints.Any(point => point.Y > 0.4), "Soft body points deform and collide with the floor");
            float deformation = 0;
            var rest = Rest(soft);
            foreach (double time in new[] { 0.65, 0.7, 0.75, 0.8, 1.0 })
            {
                await Seek(time);
                softPoints = Points(editor, soft);
                var displacement = softPoints[0] - rest[0];
                deformation = Math.Max(deformation, softPoints.Zip(rest).Max(pair => (pair.First - pair.Second).DistanceTo(displacement)));
            }
            Check(deformation > 0.005, "Floor contact causes elastic deformation");

            var rig = AddActor(editor, "skeleton_rig", new Settings());
            model.clip_for_actor_id(rig.id)!.duration = 12;
            Settings Bone(string name, int parent, Vector3 offset) => new()
            {
                ["name"] = name, ["parent"] = parent, ["rest"] = new Transform3D(Basis.Identity, offset),
                ["position"] = Vector3.Zero, ["rotation"] = Vector3.Zero, ["scale"] = Vector3.One
            };
            rig.set_value("rig_bones", new Godot.Collections.Array<Settings> { Bone("Root", -1, Vector3.Zero), Bone("Tail", 0, Vector3.Up), Bone("Arm", 0, Vector3.Right) });
            var config = KiwiPhysicsSettings.defaults();
            config.Merge(new Settings { ["enabled"] = true, ["type"] = 3, ["bones"] = new Godot.Collections.Array<string> { "Tail" },
                ["gravity_direction"] = Vector3.Right, ["gravity"] = 8.0, ["collision"] = false }, true);
            rig.set_value("physics", config);
            editor._recreate_runtimes();
            Sync();
            await Seek(0.7);
            var skeleton = ((ActorSkeletonRigRuntime)editor._runtime_for_clip(model.clip_for_actor_id(rig.id)!.id)!).skeleton!;
            var bones = State(editor, rig)["bones"].AsGodotDictionary();
            Check(bones.Count == 1 && bones.ContainsKey("Tail"), "Physics affects only explicitly selected bones");
            var rotation = skeleton.GetBonePoseRotation(1);
            Check(!rotation.IsEqualApprox(Quaternion.Identity) && skeleton.GetBonePoseRotation(2).IsEqualApprox(Quaternion.Identity),
                "The selected bone responds while the other remains animated");
            await Seek(1.2);
            await Seek(0.7);
            Check(skeleton.GetBonePoseRotation(1).IsEqualApprox(rotation), "Seeking restores bone poses");
            KiwiPhysicsSettings.edit(model, rig, "enabled", false);
            await Seek(0.7);
            Check(skeleton.GetBonePoseRotation(1).IsEqualApprox(Quaternion.Identity), "Disabling physics restores the animated pose");

            await Seek(0.6);
            var liveCloth = Points(editor, cloth);
            string result = await PhysicsBake(editor, cloth, 1.2);
            Check(result.Length == 0 && KiwiPhysicsSettings.authored(cloth)["mode"].AsInt32() == 4, "Physics bakes as one authored transaction");
            await Seek(0.6);
            Check(Points(editor, cloth).SequenceEqual(liveCloth), "Baked and live deformation match");
            ActorSceneData Capture() => new() { actors = new(model.actors), clips = new(model.clips) };
            using var baked = Capture();
            Check(ResourceSaver.Save(baked, bakePath) == Error.Ok, "Scene persists baked point states");
            using var reopened = ResourceLoader.Load<ActorSceneData>(bakePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            using var reloadModel = new ActorTimeline { actors = new(reopened.actors), clips = new(reopened.clips) };
            Check(KiwiPhysicsSettings.fingerprint(reloadModel) == KiwiPhysicsSettings.fingerprint(model), "Physics fingerprints survive scene reload");
            var storedBake = KiwiPhysicsSettings.authored(reopened.actors[model.actors.IndexOf(cloth)])["bake"].AsGodotDictionary();
            Check(storedBake["frames"].AsGodotArray().Count > 60, "Baked data preserves many complete deformation frames");
            model.undo();
            await Seek(0.6);
            Check(KiwiPhysicsSettings.authored(cloth)["mode"].AsInt32() == 1, "Undo removes the bake");
            model.redo();
            await Seek(0.6);
            Check(Points(editor, cloth).SequenceEqual(liveCloth), "Redo restores the same bake");
            KiwiPhysicsSettings.edit(model, cloth, "wind", new Vector3(5, 0, 0));
            await Seek(0.6);
            Check(physics.status.Contains("stale") && !Points(editor, cloth).SequenceEqual(liveCloth), "Editing a driver invalidates a stale bake");
            await Seek(0.8);
            physics.freeze(model, ball);
            await Seek(2);
            var frozen = Transform(ball);
            await Seek(3);
            Check(Transform(ball).IsEqualApprox(frozen), "Freeze holds the exact world pose throughout the timeline");
            using var saved = Capture();
            Check(ResourceSaver.Save(saved, scenePath) == Error.Ok, "Scene saves all physics types and frozen states");
            using var loaded = ResourceLoader.Load<ActorSceneData>(scenePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded.actors.Count == model.actors.Count && KiwiPhysicsSettings.authored(loaded.actors[1])["enabled"].AsBool(),
                "Scene reload restores actor physics configuration");
        }
        finally
        {
            ResetPhysicsScene(editor);
            editor.QueueFree();
            viewport.QueueFree();
            await PhysicsFrames(4);
            DirAccess.RemoveAbsolute(bakePath);
            DirAccess.RemoveAbsolute(scenePath);
        }
    }

    private void VerifySweptRopeSelfCollision()
    {
        // Two nonadjacent links of a four-point rope cross between
        // samples, while the connecting link remains excluded.
        var before = new[] { new Vector3(-1, 0, 0), new Vector3(1, 0, 0),
            new Vector3(0, 1, -1), new Vector3(0, 1, 1) };
        var crossed = (Vector3[])before.Clone();
        crossed[2].Y = crossed[3].Y = -1;
        var pinned = new[] { true, true, false, false };
        var replay = (Vector3[])crossed.Clone();
        RopeSelfCollision.Project(crossed, before, pinned, .05f, 2f);
        Check(crossed[0] == before[0] && crossed[1] == before[1] &&
            crossed[2].Y >= .099f && crossed[3].Y >= .099f,
            "Swept rope contact prevents fast links passing through pinned nonadjacent links");
        RopeSelfCollision.Project(replay, before, pinned, .05f, 2f);
        Check(crossed.SequenceEqual(replay), "Swept rope contacts are deterministic");

        var missBefore = (Vector3[])before.Clone();
        missBefore[2].X = missBefore[3].X = 3;
        var miss = (Vector3[])missBefore.Clone();
        miss[2].Y = miss[3].Y = -1;
        var missOriginal = (Vector3[])miss.Clone();
        RopeSelfCollision.Project(miss, missBefore, pinned, .05f, 2f);
        Check(miss.SequenceEqual(missOriginal), "Swept rope broad phase rejects nonintersecting links");

        var movingBefore = new[] { new Vector3(-1, -1, 0), new Vector3(1, -1, 0),
            new Vector3(0, 0, -1), new Vector3(0, 0, 1) };
        var moving = (Vector3[])movingBefore.Clone();
        moving[0].Y = moving[1].Y = 1;
        RopeSelfCollision.Project(moving, movingBefore, pinned, .05f, 2f);
        Check(moving[0].Y == 1 && moving[1].Y == 1 &&
            moving[2].Y >= 1.099f && moving[3].Y >= 1.099f,
            "An animated pinned rope link cannot sweep through a free link");

        var free = (Vector3[])before.Clone();
        free[2].Y = free[3].Y = -1;
        var center = (free[0] + free[1] + free[2] + free[3]) * .25f;
        RopeSelfCollision.Project(free, before, new bool[4], .05f, 2f);
        Check(((free[0] + free[1] + free[2] + free[3]) * .25f).DistanceTo(center) < .00001f &&
            ((free[2] + free[3] - free[0] - free[1]) * .5f).Y >= .099f,
            "Free rope links share symmetric swept-contact corrections");

        var adjacent = new[] { Vector3.Zero, Vector3.Right, Vector3.Zero };
        var adjacentOriginal = (Vector3[])adjacent.Clone();
        RopeSelfCollision.Project(adjacent, adjacentOriginal, new bool[3], .05f, 1);
        Check(adjacent.SequenceEqual(adjacentOriginal), "Adjacent rope links are excluded from self-contact");

        var invalid = (Vector3[])before.Clone();
        invalid[2].Y = float.NaN;
        RopeSelfCollision.Project(invalid, before, pinned, .05f, 2);
        Check(invalid[3] == before[3] && invalid[0] == before[0],
            "Nonfinite rope segments cannot poison other simulation points");
    }

    private async Task VerifyClothSelfCollision(ActorTimelineEditor editor)
    {
        var pairs = new ClothSelfCollision(3, .08f, new[] { (0, 1) });
        var points = new[] { Vector3.Zero, Vector3.Right * .01f, Vector3.Back * .005f };
        var original = (Vector3[])points.Clone();
        pairs.Project(points, original, new[] { true, true, false });
        Check(points[0] == original[0] && points[1] == original[1] && points[2].DistanceTo(points[0]) >= .079f,
            "Self-contact respects pins and separates an unconnected point");

        var triangle = new ClothSurfaceCollision(4, new[] { 0, 1, 2 },
            new[] { (0, 1), (1, 2), (0, 2) }, .08f);
        var stationary = new[] { Vector3.Zero, Vector3.Right, Vector3.Up, new Vector3(.25f, .25f, 2) };
        var crossing = (Vector3[])stationary.Clone();
        crossing[3].Z = -2;
        var pins = new[] { true, true, true, false };
        triangle.Project(crossing, stationary, pins);
        Check(crossing[3].Z >= .079f && crossing.Take(3).SequenceEqual(stationary.Take(3)),
            "Swept cloth face prevents a fast point tunneling through a pinned triangle");

        var moving = new[] { Vector3.Back * 2, Vector3.Right + Vector3.Back * 2,
            Vector3.Up + Vector3.Back * 2, new Vector3(.25f, .25f, 0) };
        triangle.Project(moving, new[] { Vector3.Forward * 2, Vector3.Right + Vector3.Forward * 2,
            Vector3.Up + Vector3.Forward * 2, moving[3] }, pins);
        Check(moving[3].Z >= 2.079f, "Moving cloth faces cannot sweep through stationary points");

        var missStart = (Vector3[])stationary.Clone();
        missStart[3] = new Vector3(.9f, .9f, 2);
        var miss = (Vector3[])missStart.Clone();
        miss[3].Z = -2;
        triangle.Project(miss, missStart, pins);
        Check(miss[3].Z == -2, "Swept cloth does not collide with empty space outside a triangle");

        var topology = new ModelGeometryOperations.Topology();
        foreach (float z in new[] { 0f, .015f })
        {
            int start = topology.Points.Count;
            topology.Points.AddRange(new[] { new Vector3(0, 0, z), new Vector3(1, 0, z),
                new Vector3(1, 1, z), new Vector3(0, 1, z) });
            topology.AddFace(new[] { start, start + 1, start + 2, start + 3 });
        }
        using var input = (KiwiModelMesh)topology.Build();
        var mesh = input.render_mesh();
        var actor = AddActor(editor, "basic_mesh", new Settings { [new StringName("position")] = Vector3.Up * 8 });
        editor.model.clip_for_actor_id(actor.id)!.duration = 12;
        actor.set_value("mesh_path", mesh);
        actor.set_value("physics", new Settings { ["enabled"] = true, ["type"] = 4, ["gravity"] = 0.0,
            ["collision"] = false, ["cloth_thickness"] = .08 });
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await PhysicsSeek(editor, 0.1);
        Vector3[] before = Points(editor, actor);
        Check(before.Length == 8 && before.Max(point => point.Z) - before.Min(point => point.Z) < .02f,
            "Cloth self-contact is opt-in for older scenes");

        string fingerprint = KiwiPhysicsSettings.fingerprint(editor.model);
        KiwiPhysicsSettings.edit(editor.model, actor, "cloth_self_collision", true);
        await PhysicsSeek(editor, .1);
        var after = Points(editor, actor);
        Check(after.Max(point => point.Z) - after.Min(point => point.Z) > .07f
            && KiwiPhysicsSettings.fingerprint(editor.model) != fingerprint,
            "Cloth self-contact separates the sheets and invalidates the physics cache");
        await PhysicsSeek(editor, 0);
        await PhysicsSeek(editor, .1);
        Check(Points(editor, actor).SequenceEqual(after), "Cloth contacts replay deterministically after rewinding");
        editor.model.undo();
        await PhysicsSeek(editor, .1);
        Check(Points(editor, actor).SequenceEqual(before) && KiwiPhysicsSettings.fingerprint(editor.model) == fingerprint,
            "Undo restores both the cloth settings and original trajectory");
    }
}
