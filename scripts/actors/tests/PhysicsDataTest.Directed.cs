using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class PhysicsDataTest
{
    private async Task DirectedDestruction()
    {
        var editor = new ActorTimelineEditor();
        var viewport = new SubViewport { Size = new Vector2I(600, 400), OwnWorld3D = true };
        AddChild(editor);
        AddChild(viewport);
        editor.runtime_holder = new Node3D();
        viewport.AddChild(editor.runtime_holder);
        var physics = Physics(editor);
        var destruction = (KiwiDestructionBridge)physics.destruction;
        string path = $"user://directed_{ActorData.new_id()}.tres";
        try
        {
            var cube = Destructible(editor, Vector3.Zero, Vector3.One, true);
            var second = Destructible(editor, Vector3.Right * 4, Vector3.One, true);
            foreach (var actor in new[] { cube, second })
                actor.set_value("physics", new Settings { ["enabled"] = true, ["gravity"] = 0.0, ["collision"] = false });
            var cut = KiwiDestructionDefinition.operation(0, 0.2);
            cut["impulse"] = 0;
            Settings CutOnly() => new() { ["cut"] = cut };
            void Edit(Settings? operations = null) => KiwiDestructionDefinition.edit(editor.model, cube, operations ?? CutOnly());
            Settings CubeState() => State(editor, cube);
            Settings Fragment() => Fragments(CubeState())[0];
            Vector3[] SourceVertices() => destruction.source(physics, cube.id, CubeState())["mesh"].As<KiwiModelMesh>().vertices.ToArray();
            Edit();
            await PhysicsSeek(editor, 0.4);
            Check(Fragments(CubeState()).Length == 2, "Directed fracture creates fragments at the authored time");
            long prepared = destruction.builds;
            string firstId = Fragment()["id"].AsString();
            var original = SourceVertices();
            cut["impulse"] = 2;
            Edit();
            await PhysicsSeek(editor, 0.4);
            Check(destruction.builds == prepared && Fragment()["id"].AsString() == firstId, "Impulse edits preserve prepared topology and fragment IDs");
            cut["enabled"] = false;
            Edit();
            await PhysicsSeek(editor, 0.4);
            Check(!Detached(CubeState()), "Disabling an operation restores the intact source");
            cut["enabled"] = true;
            cut["impulse"] = 0;
            Edit();
            await PhysicsSeek(editor, 0.4);
            Check(SourceVertices().SequenceEqual(original), "Directed edits leave the original shared mesh intact");

            var protection = KiwiDestructionDefinition.operation(13);
            protection["radius"] = 0.1;
            var protectedCut = new Settings { ["protect"] = protection, ["cut"] = cut };
            Edit(protectedCut);
            await PhysicsSeek(editor, 0.4);
            Check(!Detached(CubeState())&&Fragments(CubeState()).Length==0, "A protected region blocks a fracture plane without detaching the source");
            Check(double.IsPositiveInfinity(KiwiDestructionAuthoring.resistance(protectedCut, Vector3.Zero)), "Protected regions also reject impact damage");
            var weakRegion = new Settings { ["weak"] = KiwiDestructionDefinition.operation(12) };
            Check(KiwiDestructionAuthoring.resistance(weakRegion, Vector3.Zero) < 1, "Weakness regions lower physical resistance");
            Edit();
            await PhysicsSeek(editor, 0.4);
            var later=KiwiDestructionDefinition.operation(0,.6);
            later["direction"]=Vector3.Up;later["impulse"]=0;
            Edit(new Settings{["cut"]=cut,["later"]=later});
            await PhysicsSeek(editor,.4);
            Check(Fragments(CubeState()).Length==2,"Future fracture does not change earlier fragment identity");
            await PhysicsSeek(editor,.8);
            var laterFragments=Fragments(CubeState());
            Check(laterFragments.Length==4&&Math.Abs(laterFragments.Sum(f=>f["mass"].AsDouble())-1)<1e-5,
                "A second authored cut splits live fragments and conserves mass");
            var laterIds=laterFragments.Select(f=>f["id"].AsString()).ToArray();
            await PhysicsSeek(editor,.1);
            await PhysicsSeek(editor,.8);
            Check(Fragments(CubeState()).Select(f=>f["id"].AsString()).SequenceEqual(laterIds),
                "Progressive fracture IDs replay deterministically");
            // A warm geometry cache must still enforce a smaller physical capacity.
            using var twoCuts = new Settings { ["cut"] = cut, ["later"] = later };
            using var highBudget = new Settings { ["debris_budget"] = 96 };
            using var lowBudget = new Settings { ["debris_budget"] = 2 };
            using var preparedFour = destruction.prepare(physics, cube.id, CubeState(), highBudget, twoCuts);
            long cachedBuilds = destruction.builds;
            using var rejected = destruction.prepare(physics, cube.id, CubeState(), lowBudget, twoCuts);
            Check(preparedFour["error"].AsString().Length == 0 &&
                preparedFour["rows"].AsGodotArray().Count == 4 &&
                rejected["error"].AsString().Contains("physical debris budget") && destruction.builds == cachedBuilds,
                "Cached fracture still enforces a reduced physical debris budget");
            using var acceptedAgain = destruction.prepare(physics, cube.id, CubeState(), highBudget, twoCuts);
            Check(acceptedAgain["error"].AsString().Length == 0 && destruction.builds == cachedBuilds,
                "Budget rejection leaves the prepared geometry reusable");
            Edit();
            await PhysicsSeek(editor,.4);
            string key = KiwiDestructionAuthoring.fragment_key(cube.id, firstId);
            using var ids = new GArray { key };
            void FragmentEdit(string property, Variant value) =>
                KiwiDestructionAuthoring.edit_fragments(editor.model, cube, "destruction_fragments", ids, property, value);
            void Override(string property, Variant value) =>
                KiwiDestructionAuthoring.edit_fragments(editor.model, cube, "destruction_overrides", ids, property, value);
            FragmentEdit("guided_target", Vector3.Right * 2);
            await PhysicsSeek(editor, 0.8);
            Check(Pose(Fragment()).Origin.X > 0, "Force guidance changes a selected fragment trajectory");
            editor.model.undo();
            await PhysicsSeek(editor, 0.8);
            Check(!cube.get_value("destruction_fragments").AsGodotDictionary().ContainsKey(key), "Undo removes the target drag in one step");
            FragmentEdit("pin_until", 0.5);
            await PhysicsSeek(editor, 0.4);
            var pinned = Pose(Fragment());
            await PhysicsSeek(editor, 0.49);
            Check(Pose(Fragment()) == pinned, "Temporary pin holds the selected fragment through the authored interval");

            cube.set_value("debris_budget",32);
            await PhysicsSeek(editor, 0.4);
            Check(Fragments(CubeState()).Any(f => f["id"].AsString() == firstId),
                "Changing an unused debris capacity preserves the authored fragment ID");
            cube.set_value("destruction_use_density",false);
            cube.set_value("debris_deformables",false);
            using var setup = KiwiDestructionAuthoring.capture_setup(physics, cube);
            await PhysicsSeek(editor, 0);
            await PhysicsFrames(1);
            await PhysicsSeek(editor, 0);
            string status = KiwiDestructionAuthoring.apply_setup(editor.model, physics, second, setup);
            Check(status.Length == 0 && second.get_value("destruction_operations").AsGodotDictionary().ContainsKey("cut"),
                $"Reusable setup validates topology and copies independent operations ({status})");
            Check(second.get_value("debris_budget").AsInt32()==32&&!second.get_value("debris_deformables").AsBool(),"Reusable setup copies debris budgets and contact controls");
            FragmentEdit("impulse", Vector3.Right);
            FragmentEdit("impulse_time", 0.55);
            async Task<string> Bake(Variant progress = default)
            {
                Variant result = physics.bake_group(editor, 0, 1, 30, progress);
                if (result.VariantType == Variant.Type.Signal)
                {
                    var signal = result.AsSignal();
                    result = (await ToSignal(signal.Owner, signal.Name))[0];
                }
                return result.AsString();
            }
            Settings BakeSettings(ActorData actor) => actor.get_value("physics").AsGodotDictionary();
            KiwiPhysicsBakeCache Cache(ActorData actor) => BakeSettings(actor)["bake"].AsGodotDictionary()["cache"].As<KiwiPhysicsBakeCache>();
            status = await Bake();
            Check(status.Length == 0, $"Chunked group bake completes ({status})");
            if (status.Length > 0) return;
            var cache = Cache(cube);
            Check(cache.count == 31 && cache.records.Count <= 3 && cache.resources.Count < 16, "Bake interns shared geometry across frames");
            Check(Cache(second) == cache && BakeSettings(second)["mode"].AsInt32() == 4, "Interacting actors share a single atomic group bake");
            await PhysicsSeek(editor, 0.8);
            var raw = Pose(Fragment());
            Check(Fragment()["id"].AsString() == firstId, "Baking preserves the selected fragment identity");
            var rawCached = Pose(Fragments(cache.frame(24)[cube.id].AsGodotDictionary())[0]);
            int generation = physics.generation;
            Override("offset", Vector3.Up * 2);
            await PhysicsSeek(editor, 0.8);
            Vector3 corrected = raw.Origin + Vector3.Up * 2;
            Check(Pose(Fragment()).Origin.IsEqualApprox(corrected) && physics.generation == generation && Cache(cube) == cache,
                "Post-bake offsets preserve the simulation cache");
            await PhysicsSeek(editor, 0.8);
            Check(Pose(Fragment()).Origin.IsEqualApprox(corrected), "Pausing never accumulates the offset");
            await PhysicsSeek(editor, 0.4);
            await PhysicsSeek(editor, 0.8);
            Check(Pose(Fragment()).Origin.IsEqualApprox(corrected) &&
                Pose(Fragments(cache.frame(24)[cube.id].AsGodotDictionary())[0]) == rawCached &&
                physics.generation == generation, "Scrubbing re-applies the correction without mutating baked frames");
            KiwiDestructionAuthoring.key_fragments(editor.model, cube, "destruction_overrides", ids, "offset", Vector3.Zero);
            Check(cube.animation_track(new[] { "destruction_overrides", key, "offset" }) != null, "Fragment corrections use the editable keyframe timeline");
            using var scene = editor.capture_scene_data();
            var saved = ResourceSaver.Save(scene, path);
            Check(saved == Error.Ok, "Group bake writes through scene persistence");
            using var reopened = ResourceLoader.Load<ActorSceneData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var stored = reopened.actors.First(actor => actor.id == cube.id);
            Check(Fragments(Cache(stored).frame(24)[cube.id].AsGodotDictionary())[0]["mesh"].AsGodotObject() is KiwiModelMesh,
                "Reopened compressed frames recover mesh resources and fragment topology");
            status = await Bake(Callable.From((int done, int total, int bytes) =>
            {
                if (done == 2) physics.cancel_bake();
            }));
            Check(status.Contains("canceled", StringComparison.OrdinalIgnoreCase) && Cache(cube) == cache,
                "Canceling a new bake preserves the previous valid bake");
            Override("freeze_time", 0.6);
            await PhysicsSeek(editor, 0.8);
            var held = Pose(Fragment());
            await PhysicsSeek(editor, 0.9);
            Check(Pose(Fragment()) == held, "A fragment can freeze independently after baking");
            var dependent = cut.Duplicate(true);
            dependent["depends_on"] = new GArray { "cut" };
            Edit(new Settings { ["cut"] = cut, ["dependent"] = dependent });
            Check(KiwiDestructionAuthoring.operation_action(editor.model, cube, "dependent", "Up").Length > 0,
                "Operation reordering respects geometry dependencies");
        }
        finally
        {
            ResetPhysicsScene(editor);
            editor.QueueFree();
            viewport.QueueFree();
            await PhysicsFrames(3);
            DirAccess.RemoveAbsolute(path);
        }
    }
}
