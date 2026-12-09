using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class PhysicsDataTest
{
    private async Task DebrisEffects()
    {
        var editor = new ActorTimelineEditor();
        var view = new SubViewport { Size = new Vector2I(800, 600), OwnWorld3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(editor);
        AddChild(view);
        editor.runtime_holder = new Node3D();
        view.AddChild(editor.runtime_holder);
        var camera = new Camera3D { Position = new Vector3(4, 4, 7), Current = true };
        view.AddChild(camera);
        camera.LookAt(new Vector3(0, 1, 0));
        view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-55, -25, 0) });
        var physics = Physics(editor);
        var world = (KiwiPhysicsCollisionWorld)physics.world;
        var vfx = (KiwiDestructionVFX)physics.vfx;
        async Task Seek(double time)
        {
            physics.mark_dirty();
            await PhysicsSeek(editor, time);
        }
        ActorData Fracture(Vector3 position, double mass, int material = 5, bool secondary = false)
        {
            var actor = StructureElement(editor, position, mass: mass, size: Vector3.One * 0.8f);
            actor.set_value("structure_enabled", false);
            var body = actor.get_value("physics").AsGodotDictionary();
            body["enabled"] = true;
            body["angular_velocity"] = new Vector3(0, 45, 10);
            actor.set_value("destruction_enabled", true);
            actor.set_value("destruction_material", ActorObjectReference.from_object(KiwiDestructionMaterial.preset(material)));
            actor.set_value("debris_secondary", secondary);
            actor.set_value("debris_secondary_energy", 1.0);
            actor.set_value("debris_depth", 1);
            actor.set_value("debris_budget", 32);
            var operation = KiwiDestructionDefinition.operation(1, 0.1);
            operation["pieces"] = 3;
            operation["impulse"] = 0.15;
            KiwiDestructionDefinition.edit(editor.model, actor, new Settings { ["fracture"] = operation });
            return actor;
        }
        void AddFloor() => StructureElement(editor, new Vector3(0, -0.2f, 0), 1, size: new Vector3(20, 0.4f, 20));
        const string path = "user://debris_scene.tres";
        try
        {
            AddFloor();
            var actor = Fracture(new Vector3(0, 2, 0), 8);
            Settings Current() => State(editor, actor);
            GArray Events() => Current()["destruction_events"].AsGodotArray();
            await Seek(0.3);
            var initial = Fragments(Current());
            Check(initial.Length == 3 && initial.Select(piece => piece["id"].AsString()).Distinct().Count() == 3,
                "Fracture produces unique physical pieces");
            Check(Math.Abs(initial.Sum(piece => piece["mass"].AsDouble()) - 8) < 0.00001 &&
                initial.Select(piece => piece["v"].AsVector3()).Distinct().Count() > 1, "Fragments conserve mass and inherit angular motion");
            await Seek(1.6);
            var pieces = Fragments(Current());
            Check(pieces.Length > 0 && pieces.All(piece => Pose(piece).Origin.Y is > -0.1f and < 1.1f && world.bodies.ContainsKey(piece["id"])),
                "Fragments tumble and collide with the floor");
            int pairs = pieces.Sum(first => pieces.Count(second => first["id"].AsString() != second["id"].AsString() &&
                Pose(first).Origin.DistanceTo(Pose(second).Origin) > 0.15f));
            Check(pairs >= 4, "Fragments separate through independent physics contacts");
            Check(Events().Any(entry => entry.AsGodotDictionary()["type"].AsString() == "impact"), "Physical impacts produce timestamped effects");
            var snapshot = physics._snapshot(new Settings { [actor.id] = Current() })[actor.id].AsGodotDictionary();
            long particles = vfx.particle_count, steps = physics.steps_taken;
            await Seek(1.6);
            Check(physics.steps_taken == steps && vfx.particle_count == particles, "Paused debris does not advance or duplicate bursts");
            await Seek(0.05);
            Check(!Current().ContainsKey("destruction_fragments") && vfx.particle_count == 0, "Rewind restores intact geometry and removes effects");
            await Seek(1.6);
            Check(Pose(Fragments(Current())[0]) == Pose(Fragments(snapshot)[0]) &&
                Events().RecursiveEqual(snapshot["destruction_events"].AsGodotArray()), "Physical and effect samples replay exactly");
            string before = KiwiPhysicsSettings.fingerprint(editor.model);
            actor.set_value("debris_intensity", 2.0);
            Check(KiwiPhysicsSettings.fingerprint(editor.model) == before, "Visual intensity preserves physical caches");
            var @event = Events()[0].AsGodotDictionary();
            Settings Material(int kind)
            {
                var values = actor.values.Duplicate(true);
                values["destruction_material"] = ActorObjectReference.from_object(KiwiDestructionMaterial.preset(kind));
                return values;
            }
            int styles = new[] { 0, 1, 3, 5 }.Select(index =>
            {
                using var values = Material(index);
                return string.Join(",", KiwiDestructionVFX.rules(values).Select(rule => rule["style"].AsInt32()));
            }).Distinct().Count();
            Check(styles == 4, "Glass, metal, wood and concrete choose distinct effect styles");
            using var metal = Material(1);
            var spark = KiwiDestructionVFX.rules(metal)[0];
            using var scrape = @event.Duplicate();
            scrape["type"] = "scrape";
            scrape["energy"] = 30.0;
            double time = @event["time"].AsDouble() + 0.1;
            Check(KiwiDestructionVFX.particles(@event, spark, metal, time).Count == 0 && KiwiDestructionVFX.particles(scrape, spark, metal, time).Count > 0,
                "Metal sparks respond to energetic scraping");
            var effect = editor.registry.get_object_definition("debris_vfx")!.create_object();
            effect.set_value("color", Colors.Magenta);
            effect.set_value("style", 1);
            actor.set_value("debris_vfx_preset", ActorObjectReference.from_object(effect));
            var rules = KiwiDestructionVFX.rules(actor.values);
            Check(rules.Count == 1 && rules[0]["color"].AsColor() == Colors.Magenta, "Custom effect presets override automatic rules");
            using (var scene = editor.capture_scene_data())
            {
                Error saved = ResourceSaver.Save(scene, path);
                using var reopened = ResourceLoader.Load<ActorSceneData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
                var stored = reopened.actors.First(item => item.id == actor.id).get_value("debris_vfx_preset").As<ActorObjectReference>();
                Check(saved == Error.Ok && ActorAnimation.resolve_reference(stored)?.get_value("color").AsColor() == Colors.Magenta,
                    "Scene save preserves the custom effects resource");
            }
            actor.set_value("debris_vfx_preset", default);
            await Seek(1.2);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using (var image = view.GetTexture().GetImage())
                Check(image.SavePng("user://debris_effects.png") == Error.Ok, "The rendered debris scene can be captured");
            int total = editor.model.actors.Count;
            KiwiDebris.copy_fragments(editor, actor);
            Check(editor.model.actors.Count > total, "Physical fragments can become editable mesh actors");
            editor.model.undo();
            Check(editor.model.actors.Count == total, "Copying fragments undoes as one action");
            Variant result = physics.bake(editor, actor, 0, 1.7);
            if (result.VariantType == Variant.Type.Signal)
            {
                var signal = result.AsSignal();
                result = (await ToSignal(signal.Owner, signal.Name))[0];
            }
            Check(result.AsString().Length == 0, "Bake stores fragment motion and effects");
            await Seek(1.6);
            Check(Events().RecursiveEqual(snapshot["destruction_events"].AsGodotArray()), "Baked event timing matches live simulation");

            ResetPhysicsScene(editor);
            AddFloor();
            actor = Fracture(new Vector3(0, 3, 0), 10, 0, true);
            await Seek(1.5);
            var secondary = Fragments(Current());
            int depth = secondary.Max(piece => piece.TryGetValue("depth", out Variant value) ? value.AsInt32() : 0);
            Check(depth == 1 && secondary.Length is > 3 and <= 32 && Math.Abs(secondary.Sum(piece => piece["mass"].AsDouble()) - 10) < 0.0001,
                "Secondary fracture respects recursion and mass budgets");
            ResetPhysicsScene(editor);
            AddFloor();
            var target = StructureElement(editor, new Vector3(0, 0.5f, 0), size: new Vector3(3, 0.4f, 3));
            target.set_value("structure_enabled", false);
            target.set_value("physics", new Settings { ["enabled"] = true, ["body_mode"] = 1 });
            target.set_value("destruction_enabled", true);
            target.set_value("destruction_mode", 1);
            target.set_value("destruction_material", ActorObjectReference.from_object(KiwiDestructionMaterial.preset(0)));
            Fracture(new Vector3(0, 3, 0), 12);
            await Seek(1.5);
            var impact = State(editor, target);
            Check(Detached(impact) || impact.TryGetValue("destruction_damage_cells", out Variant damage) && damage.AsGodotDictionary().Count > 0,
                "Falling debris transfers energy into another material");
        }
        finally
        {
            ResetPhysicsScene(editor);
            editor.QueueFree();
            view.QueueFree();
            await PhysicsFrames(3);
            DirAccess.RemoveAbsolute(path);
        }
    }
}
