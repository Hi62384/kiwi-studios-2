using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class PhysicsDataTest
{
    private async Task PowderRecipes()
    {
        var editor = new ActorTimelineEditor();
        var view = new SubViewport { Size = new Vector2I(800, 600) };
        AddChild(editor);
        AddChild(view);
        editor.runtime_holder = new Node3D();
        view.AddChild(editor.runtime_holder);
        string path = $"user://powder_material_{ActorData.new_id()}.tres";
        try
        {
            var actor = AddActor(editor, "powder", new Settings { [new StringName("powder_dimensions")] = Vector3.One * 0.5f });
            var shapes = new HashSet<int>();
            var density = new HashSet<double>();
            for (int index = 0; index < 7; index++)
            {
                using var preset = KiwiPowderMaterial.preset(index);
                var meshes = KiwiPowderGeometry.variants(preset.values);
                var channels = meshes[0].SurfaceGetArrays(0);
                shapes.Add(GD.Hash(channels));
                density.Add(preset.get_value("powder_density").AsDouble());
                Check(KiwiPowderMaterial.Physics.All(key => preset.values.ContainsKey(key)) &&
                    KiwiPowderMaterial.Transport.All(key => preset.values.ContainsKey(key)),
                    "Each built-in recipe contains a complete reusable physics and transport configuration");
                Check(meshes.Count == 3 && channels[(int)Mesh.ArrayType.TexUV].AsVector2Array().Length > 0,
                    $"{KiwiPowderMaterial.preset_name(index)} creates cached textured geometry");
            }
            Check(shapes.Count == 7 && density.Count >= 6, "Seven presets provide distinct geometry and physical recipes");
            void Preset(int index, int mode) =>
                KiwiPowderMaterial.apply(editor.model, new GArray { actor }, ActorObjectReference.from_object(KiwiPowderMaterial.preset(index)), mode);
            ActorObjectReference Reference(ActorData owner) => owner.get_value("powder_material").As<ActorObjectReference>();
            Preset(3, 0);
            double priorDensity = actor.get_value("powder_density").AsDouble();
            var previous = Reference(actor);
            Preset(1, 1);
            Check(actor.get_value("powder_density").AsDouble() == priorDensity &&
                KiwiPowderMaterial.appearance(actor.values)["powder_grain_shape"].AsInt32() == 3, "Appearance-only application preserves the adopted physics");
            editor.model.undo();
            Check(Reference(actor) == previous, "Preset application is one undoable action");
            editor.model.redo();
            var snow = Reference(actor);
            Preset(4, 2);
            Check(Reference(actor) == snow && actor.get_value("powder_density").AsDouble() == 300, "Physics-only application preserves the visual material");
            await PhysicsSeek(editor, 0.2);
            var physics = Physics(editor);
            int generation = physics.generation;
            var material = ActorAnimation.resolve_reference(Reference(actor))!;
            editor.model.edit_object_property(actor, material, editor.registry.get_object_definition("powder_material")!, "powder_color", Colors.Red);
            await PhysicsSeek(editor, 0.2);
            Check(physics.generation == generation, "Linked material appearance leaves simulated trajectories cached");
            var runtime = (KiwiPowderRuntime)editor._runtime_for_clip(editor.model.clip_for_actor_id(actor.id)!.id)!;
            Variant Uniform(string name) => runtime.grain_material!.GetShaderParameter(name);
            Check(Uniform("base_color").AsColor() == Colors.Red, "Changing the linked color updates the grain shader");
            var identities = runtime.GrainAppearances.ToArray();
            await PhysicsSeek(editor, 0.3);
            Check(runtime.GrainAppearances.Count == identities.Length && identities.All(pair =>
                runtime.GrainAppearances.TryGetValue(pair.Key, out var appearance) && appearance == pair.Value),
                "Moving grains retain shape and orientation identities");
            using var green = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
            green.Fill(Colors.Green);
            var image = editor.registry.get_object_definition("image")!.create_object();
            image.set_value("source", ImageTexture.CreateFromImage(green));
            material.set_value("powder_texture", ActorObjectReference.from_object(image));
            material.set_value("powder_texture_scale", new Vector2(2, 3));
            material.EmitChanged();
            await PhysicsSeek(editor, 0.3);
            Check(Uniform("has_albedo").AsBool() && Uniform("texture_scale").AsVector2() == new Vector2(2, 3),
                "Nested texture and UV controls reach the actual grain shader");
            Color TextureColor(ActorObjectData loaded)
            {
                var source = loaded.get_value("powder_texture").As<ActorObjectReference>().embedded!.get_value("source").As<Texture2D>();
                using var pixels = source.GetImage();
                return pixels.GetPixel(0, 0);
            }
            Check(ResourceSaver.Save(material, path) == Error.Ok, "Powder material saves as a native resource");
            using var loaded = ResourceLoader.Load<ActorObjectData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded.type_id.ToString() == "powder_material" && TextureColor(loaded).G > 0.9f &&
                loaded.get_value("material_id").AsString() == material.get_value("material_id").AsString(),
                "Reopening retains identity and embedded texture dependencies");
            var other = AddActor(editor, "powder", new Settings());
            using var shared = ActorObjectReference.from_asset(path, "powder_material");
            KiwiPowderMaterial.apply(editor.model, new GArray { actor, other }, shared, 1);
            var common = ActorAnimation.resolve_reference(Reference(actor))!;
            common.set_value("powder_roughness", 0.17);
            double Roughness() => KiwiPowderMaterial.appearance(other.values)["powder_roughness"].AsDouble();
            Check(Mathf.IsEqualApprox(Roughness(), 0.17), "Saved references share appearance edits");
            var unique = Reference(other).make_unique(Callable.From<string, Resource>(file => ResourceLoader.Load(file)));
            KiwiPowderMaterial.apply(editor.model, new GArray { other }, unique, 1);
            common.set_value("powder_roughness", 0.7);
            Check(Mathf.IsEqualApprox(Roughness(), 0.17), "Making one reference unique preserves the other material");
            using var store = KiwiClipboardStore.open_store($"user://powder_clipboard_{ActorData.new_id()}");
            string entry = store.save(loaded, "Reusable powder");
            using var portable = ResourceLoader.Load<ActorObjectData>(store.entry_path(entry), cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(portable != null && TextureColor(portable).G > 0.9f, "Portable clipboard maps the material image into its dependencies");
            string[] keyPath = { "powder_material", "powder_color" };
            TransportKey(actor, keyPath, 0, Colors.Red);
            TransportKey(actor, keyPath, 1, Colors.Blue);
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            await PhysicsSeek(editor, 0);
            generation = physics.generation;
            await PhysicsSeek(editor, 0.5);
            Check(Uniform("base_color").AsColor().B > 0.4f && physics.generation == generation, "Appearance keyframes animate without restarting simulation");
            editor.model.edit_property(actor, editor.registry.get_definition("powder")!, "powder_density", 900.0);
            await PhysicsSeek(editor, 0.5);
            Check(physics.generation > generation, "Changing physical density recalculates trajectories");
            long count = KiwiPowderGeometry.build_count();
            await PhysicsSeek(editor, 0.5);
            await PhysicsSeek(editor, 0.5);
            Check(KiwiPowderGeometry.build_count() == count, "Repeated preview frames reuse cached grain geometry");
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
