using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class PhysicsDataTest
{
    private void DestructionMaterials()
    {
        using var glass = KiwiDestructionMaterial.preset(0);
        using var steel = KiwiDestructionMaterial.preset(1);
        using var wood = KiwiDestructionMaterial.preset(3);
        using var stone = KiwiDestructionMaterial.preset(4);
        using var concrete = KiwiDestructionMaterial.preset(5);
        using var rubber = KiwiDestructionMaterial.preset(8);
        static Settings Response(ActorObjectData material, double energy, Settings? cell = null, Vector3? normal = null) =>
            KiwiDestructionMaterial.response(material, new Settings { ["energy"] = energy, ["normal"] = normal ?? Vector3.Up,
                ["local_point"] = Vector3.Zero }, cell ?? new Settings(), 0.3);
        static Variant Read(Settings result, string key, Variant fallback = default) =>
            result.TryGetValue(key, out Variant value) ? value : fallback;
        static int Kind(Settings result) => Read(result, "type", -1).AsInt32();
        var resolver=new DestructionMaterialOperations();
        var mapped=KiwiDestructionMaterial.region_definition().create_object();
        mapped.set_value("surface_index",2);mapped.set_value("limit_to_radius",false);
        mapped.set_value("material",ActorObjectReference.from_object(wood));
        var regional=new Settings{["destruction_material"]=ActorObjectReference.from_object(steel),["destruction_region_3"]=ActorObjectReference.from_object(mapped)};
        Check(resolver.resolve(regional,Vector3.Zero,2)==wood&&resolver.resolve(regional,Vector3.Zero,1)==steel,
            "Explicit source surface mapping selects physical material without changing other faces");
        var brittle = Response(glass, 12);
        var ductile = Response(steel, 12);
        var grain = Response(wood, 12);
        var spring = Response(rubber, 12);
        var rock = Response(stone, 12);
        var cement = Response(concrete, 12);
        Check(Kind(brittle) == 2 && Kind(ductile) == 9, "Identical energy shatters glass and dents steel");
        Check(Kind(spring) == 9 && Read(spring, "elastic", false).AsBool(), "Rubber deforms recoverably");
        Check(Read(rock, "pieces").AsInt32() != Read(cement, "pieces").AsInt32() &&
            Read(rock, "irregularity").AsDouble() != Read(cement, "irregularity").AsDouble(), "Stone and concrete split differently");
        using var strengthened = glass.copy_object();
        strengthened.set_value("strength", 300.0);
        Check(Kind(Response(strengthened, 12)) != 2, "Strength raises the failure threshold");
        using var toughened = glass.copy_object();
        toughened.set_value("toughness", 300.0);
        Check(Kind(Response(toughened, 12)) != 2, "Toughness resists crack propagation");
        using var cell = new Settings { ["damage"] = 0.0 };
        int first = Kind(Response(glass, 0.8, cell)), last = -1;
        for (int index = 0; index < 20; index++) last = Kind(Response(glass, 0.8, cell));
        Check(first != 2 && last == 2, "Repeated small impacts accumulate local damage");
        using var untouched = new Settings { ["damage"] = 0.0 };
        Response(glass, 0.01, untouched);
        Check(untouched["damage"].AsDouble() == 0, "Damage stays local");
        var along = Response(wood, 2, normal: Vector3.Up);
        var across = Response(wood, 2, normal: Vector3.Right);
        Check(Kind(along) != Kind(across) || Read(along, "amount").AsDouble() != Read(across, "amount").AsDouble(),
            "Wood grain changes the physical response");
        using var cube = KiwiModelPrimitives.box(Vector3.One);
        using var a = KiwiDestructionGeometry.evaluate(cube, new Settings { ["impact"] = brittle }, 1);
        using var b = KiwiDestructionGeometry.evaluate(cube, new Settings { ["impact"] = grain }, 1);
        Check(Success(a) && Success(b) && !Parts(a)[0].vertices.SequenceEqual(Parts(b)[0].vertices),
            "Material parameters change valid deterministic geometry");
        using var seeded = brittle.Duplicate(true);
        seeded["seed"] = seeded["seed"].AsInt64() + 1;
        using var varied = KiwiDestructionGeometry.evaluate(cube, new Settings { ["impact"] = seeded }, 1);
        Check(Success(varied) && !Parts(varied)[0].vertices.SequenceEqual(Parts(a)[0].vertices), "Fracture seed changes the generated pieces");
        using var advanced = steel.copy_object();
        advanced.set_value("advanced", true);
        advanced.set_value("yield_energy", 35.0);
        advanced.set_value("fracture_energy", 500.0);
        Response(advanced, 20);
        Check(advanced.get_value("yield_energy").AsDouble() == 35 && advanced.get_value("fracture_energy").AsDouble() == 500,
            "Advanced energies override the starter recipe");

        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        using var model = new ActorTimeline();
        var definition = registry.get_definition("basic_shape")!;
        using var actor = definition.create_actor();
        actor.set_value("destruction_enabled", true);
        actor.set_value("destruction_material", ActorObjectReference.from_object(steel));
        using var region = registry.get_object_definition("destruction_region")!.create_object();
        region.set_value("material", ActorObjectReference.from_object(glass));
        region.set_value("center", Vector3.Left);
        region.set_value("radius", 0.3);
        actor.set_value("destruction_region", ActorObjectReference.from_object(region));
        Check(KiwiDestructionMaterial.resolve(actor.values, Vector3.Left) == glass &&
            KiwiDestructionMaterial.resolve(actor.values, Vector3.Right) == steel, "A local region overrides material only at its impact point");
        using var visual = registry.get_object_definition("material")!.create_object();
        visual.set_value("damage_material", ActorObjectReference.from_object(wood));
        actor.set_value("material", ActorObjectReference.from_object(visual));
        actor.set_value("destruction_material", default);
        actor.set_value("destruction_region", default);
        Check(KiwiDestructionMaterial.resolve(actor.values) == wood, "A visual material may reference a separate physical material");
        const string path = "user://damage_material.tres";
        try
        {
            Error saved = ResourceSaver.Save(wood, path);
            using var loaded = ResourceLoader.Load<ActorObjectData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && loaded.get_value("material_id").AsString() == wood.get_value("material_id").AsString() &&
                loaded.get_value("anisotropy").AsDouble() == wood.get_value("anisotropy").AsDouble(), "Save retains physical identity and anisotropy");
            using var store = KiwiClipboardStore.open_store($"user://damage_clipboard_{ActorData.new_id()}");
            string id = store.save(wood, "Wood physics");
            using var portable = ResourceLoader.Load<ActorObjectData>(store.entry_path(id), cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(portable?.type_id.ToString() == "destruction_material", "Destruction materials reuse clipboard storage");
            model.create_actor(definition, 0, actor.values);
            var data = model.selected_actor()!;
            string before = KiwiPhysicsSettings.fingerprint(model);
            visual.set_value("tint", Colors.Red);
            Check(KiwiPhysicsSettings.fingerprint(model) == before, "Visual material edits preserve physical caches");
            KiwiDestructionMaterial.resolve(data.values)!.set_value("strength", 800.0);
            Check(KiwiPhysicsSettings.fingerprint(model) != before, "Physical material edits invalidate dependent caches");
        }
        finally
        {
            model.history.ClearHistory();
            DirAccess.RemoveAbsolute(path);
        }
    }

    private static ActorData StructureElement(ActorTimelineEditor editor, Vector3 position, int role = 0, double mass = 1, Vector3? size = null)
    {
        var actor = AddActor(editor, "basic_shape", new Settings {
            [new StringName("position")] = position, [new StringName("box_size")] = size ?? Vector3.One,
            [new StringName("structure_enabled")] = true, [new StringName("structure_role")] = role
        });
        editor.model.clip_for_actor_id(actor.id)!.duration = 8;
        actor.values["physics"] = new Settings { ["mass"] = mass, ["damping"] = 0.1, ["angular_damping"] = 0.3, ["bounce"] = 0.0 };
        return actor;
    }

    private static Settings PathMap(Settings data, string first, string second) => data[first].AsGodotDictionary()[second].AsGodotDictionary();
    private static Settings Link(ActorData actor, string id) => PathMap(actor.values, "structure_connections", id);

    private static string Connect(ActorTimelineEditor editor, ActorData anchor, ActorData body, Vector3 at, double strength = 10000, int kind = 0)
    {
        Transform3D PoseAt(ActorData actor) => new(Basis.Identity, actor.get_value("position").AsVector3());
        string id = KiwiStructure.connect_actors(editor.model, anchor, body, at, PoseAt(anchor), PoseAt(body), kind);
        var link = Link(anchor, id);
        link["breaking_force"] = strength;
        link["breaking_torque"] = strength * 10;
        link["damage_rate"] = 0.0;
        return id;
    }

    private static void ResetPhysicsScene(ActorTimelineEditor editor)
    {
        Physics(editor).dispose();
        editor.model.history.ClearHistory();
        editor.model.actors.Clear();
        editor.model.clips.Clear();
        editor.model.selected_ids.Clear();
        editor.model.selected_id = "";
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
    }

    private async Task StructurePhysics()
    {
        var editor = new ActorTimelineEditor();
        var viewport = new SubViewport { Size = new Vector2I(800, 600) };
        AddChild(editor);
        AddChild(viewport);
        editor.runtime_holder = new Node3D();
        viewport.AddChild(editor.runtime_holder);
        var physics = Physics(editor);
        async Task Seek(double time)
        {
            physics.mark_dirty();
            await PhysicsSeek(editor, time);
        }
        Settings Links(ActorData actor) => PathMap(State(editor, actor), "structural", "links");
        Settings Joint(ActorData actor, string id) => Links(actor)[id].AsGodotDictionary();
        float Height(ActorData actor) => Pose(State(editor, actor)).Origin.Y;
        const string path = "user://structure_physics.tres";
        try
        {
            var anchor = StructureElement(editor, new Vector3(0, 3, 0), 1);
            var body = StructureElement(editor, new Vector3(0, 1, 0));
            string weld = Connect(editor, anchor, body, new Vector3(0, 2, 0), 40);
            await Seek(0.5);
            Check(!Joint(anchor, weld)["broken"].AsBool() && Height(body) > 0.98, "A weld holds a gravity-loaded rigid element");
            body.values["physics"].AsGodotDictionary()["forces"] = new GArray {
                new Settings { ["time"] = 0.5, ["duration"] = 0.3, ["force"] = new Vector3(0, -100, 0) }
            };
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            await Seek(1.1);
            Check(Joint(anchor, weld)["broken"].AsBool() && Height(body) < 0.8, "Extra load breaks the joint and releases the element");

            ResetPhysicsScene(editor);
            var platform = StructureElement(editor, new Vector3(0, 3, 0), mass: 12, size: new Vector3(4, 0.3f, 2));
            var first = StructureElement(editor, new Vector3(-1.5f, 1.5f, 0), 1, size: new Vector3(0.3f, 2.5f, 0.3f));
            var second = StructureElement(editor, new Vector3(1.5f, 1.5f, 0), 1, size: new Vector3(0.3f, 2.5f, 0.3f));
            string left = Connect(editor, first, platform, new Vector3(-1.5f, 2.8f, 0), 70);
            string right = Connect(editor, second, platform, new Vector3(1.5f, 2.8f, 0), 70);
            foreach (var support in new[] { first, second }) support.values["physics"].AsGodotDictionary()["collision"] = false;
            await Seek(0.5);
            double baseline = Joint(second, right)["load"].AsDouble();
            Check(Height(platform) > 2.95 && Joint(first, left)["load"].AsDouble() > 20 && baseline > 20,
                "Both supports carry the platform's load");
            Link(first, left)["break_at"] = 0.6;
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            await Seek(0.62);
            Check(Joint(second, right)["load"].AsDouble() > baseline * 1.15, "Removing one support transfers load to the other");
            await Seek(1.4);
            Check(Joint(second, right)["broken"].AsBool() && Height(platform) < 2.5, "Redistributed load causes progressive collapse");
            var snapshot = Pose(State(editor, platform));
            using var integrity = Links(second).Duplicate(true);
            long steps = physics.steps_taken;
            await Seek(1.4);
            Check(physics.steps_taken == steps, "Paused structural simulation takes no hidden steps");
            await Seek(0.4);
            Check(!Joint(first, left)["broken"].AsBool() && Height(platform) > 2.95, "Rewind restores joint integrity and support");
            await Seek(1.4);
            Check(Pose(State(editor, platform)).IsEqualApprox(snapshot) && Links(second).RecursiveEqual(integrity),
                "Replay reconstructs transforms, load and damage");
            var otherAnchor = StructureElement(editor, new Vector3(8, 3, 0), 1);
            var other = StructureElement(editor, new Vector3(8, 1, 0));
            string otherJoint = Connect(editor, otherAnchor, other, new Vector3(8, 2, 0), 1000);
            await Seek(1.4);
            Check(!Joint(otherAnchor, otherJoint)["broken"].AsBool() && Height(other) > 0.98 && Height(platform) < 2.5,
                "An independent support stays standing during partial collapse");
            string fingerprint = KiwiPhysicsSettings.fingerprint(editor.model);
            other.set_value("color", Colors.Red);
            Check(KiwiPhysicsSettings.fingerprint(editor.model) == fingerprint, "Appearance preserves the structural cache");
            using var scene = editor.capture_scene_data();
            Error saved = ResourceSaver.Save(scene, path);
            using var loaded = ResourceLoader.Load<ActorSceneData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var stored = Link(loaded.actors.First(actor => actor.id == first.id), left);
            Check(saved == Error.Ok && stored["target"].AsString() == platform.id && stored["break_at"].AsDouble() == 0.6,
                "Scene save preserves structural targets and authored breaks");
            Variant result = physics.bake(editor, platform, 0, 1.5);
            if (result.VariantType == Variant.Type.Signal)
            {
                var signal = result.AsSignal();
                result = (await ToSignal(signal.Owner, signal.Name))[0];
            }
            Check(result.AsString().Length == 0, "The physics bake records structural collapse");
            await Seek(1.4);
            Check(Pose(State(editor, platform)).IsEqualApprox(snapshot), "Baked playback reproduces the collapse pose");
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
