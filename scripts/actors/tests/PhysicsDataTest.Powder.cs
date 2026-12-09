using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class PhysicsDataTest
{
    private sealed class PowderFluidFixture : IDisposable
    {
        internal ActorTimeline Model { get; } = new();
        internal KiwiTimelinePhysics Controller { get; }
        internal Settings Grain { get; } = new() {
            ["v"] = Vector3.Zero, ["type"] = 7, ["active"] = true, ["initialized"] = true, ["pose"] = Transform3D.Identity
        };
        internal Settings Fluid { get; } = new() {
            ["v"] = Vector3.Zero, ["type"] = 6, ["active"] = true, ["initialized"] = true, ["pose"] = Transform3D.Identity
        };
        internal Settings Batch { get; }
        private readonly GArray _batches;

        internal PowderFluidFixture(double density = 1800, float aspect = 1)
        {
            Controller = new KiwiTimelinePhysics { _model = Model };
            using var liquidDefinition = KiwiFluidDefinition.create();
            using var powderDefinition = KiwiPowderDefinition.create();
            var liquid = liquidDefinition.create_actor(new Settings { [new StringName("fluid_spacing")] = 0.2, [new StringName("fluid_quality")] = 1 });
            var powder = powderDefinition.create_actor(new Settings { [new StringName("powder_density")] = density, [new StringName("powder_radius")] = 0.05, [new StringName(PowderGrainContactShape.AspectProperty)] = aspect });
            Model.actors.Add(liquid);
            Model.actors.Add(powder);
            foreach (var actor in Model.actors)
            {
                var clip = ActorClip.create(actor);
                Model.clips.Add(clip);
                Controller.prototypes[actor.id] = new Settings { ["actor"] = actor, ["clip"] = clip,
                    ["geometry"] = new Settings { ["meshes"] = new GArray() } };
            }
            var points = new Vector3[125];
            int index = 0;
            for (int x = -2; x <= 2; x++)
                for (int y = -2; y <= 2; y++)
                    for (int z = -2; z <= 2; z++) points[index++] = new Vector3(x, y, z) * 0.2f;
            KiwiFluidSolver.initialize(Fluid, KiwiFluidSettings.effective(liquid.values), points);
            KiwiPowderSource.initialize(Grain);
            Grain["powder_time"] = 0.0;
            KiwiPowderSource.append(Grain, new Vector3(0.03f, 0.01f, 0.02f), Vector3.Down * 2, powder.values, Transform3D.Identity, 0, 0);
            // The fixture invokes the coupling phase after one fixed step;
            // newly born particles at t=0 must not receive that full step.
            Grain["powder_time"] = 1.0 / 60;
            Fluid["fluid_time"] = 1.0 / 60;
            Controller.states[liquid.id] = Fluid;
            Controller.states[powder.id] = Grain;
            Batch = new Settings { ["id"] = powder.id, ["state"] = Grain, ["settings"] = KiwiPowderSettings.effective(powder.values),
                ["config"] = KiwiPhysicsSettings.authored(powder), ["h"] = 1.0 / 60, ["moving"] = true, ["gravity"] = Vector3.Down * 9.8f };
            _batches = new GArray { Batch };
        }

        internal Vector3 Velocity
        {
            get => Grain["velocities"].AsVector3Array()[0];
            set => Grain["velocities"] = new[] { value };
        }

        internal Vector3 Momentum()
        {
            Vector3 total = Velocity * Grain["powder_masses"].AsFloat32Array()[0];
            var velocities = Fluid["velocities"].AsVector3Array();
            var masses = Fluid["fluid_masses"].AsFloat32Array();
            for (int index = 0; index < velocities.Length; index++) total += velocities[index] * masses[index];
            return total;
        }

        internal void Forces() => KiwiPowderFluid.forces(Controller, _batches, Grain["powder_time"].AsDouble());
        internal void Contacts() => KiwiPowderFluid.contacts(Controller, _batches, Grain["powder_time"].AsDouble());

        public void Dispose()
        {
            Controller.dispose();
            Controller.Dispose();
            Model.Dispose();
            _batches.Dispose();
            Batch.Dispose();
            Grain.Dispose();
            Fluid.Dispose();
        }
    }

    private void PowderFluid()
    {
        using var newborn = new PowderFluidFixture();
        newborn.Grain["powder_time"] = 0.0;
        newborn.Fluid["fluid_time"] = 0.0;
        var initialGrainPoints = newborn.Grain["points"].AsVector3Array();
        var initialFluidPoints = newborn.Fluid["points"].AsVector3Array();
        var initialVelocity = newborn.Velocity;
        newborn.Forces();
        newborn.Contacts();
        Check(newborn.Velocity == initialVelocity && newborn.Grain["points"].AsVector3Array().SequenceEqual(initialGrainPoints) &&
            newborn.Fluid["points"].AsVector3Array().SequenceEqual(initialFluidPoints),
            "Newborn particles do not receive coupling before their first integration interval");

        using var descending = new PowderFluidFixture();
        Vector3 initial = descending.Momentum();
        descending.Batch["gravity"] = Vector3.Zero;
        descending.Forces();
        Check(descending.Velocity.Y is > -2 and < 0, "Liquid drag slows a descending grain");
        Check(descending.Momentum().DistanceTo(initial) < 0.00001, "Grain and liquid exchange opposite momentum");
        Check(descending.Fluid["velocities"].AsVector3Array().Any(velocity => velocity.LengthSquared() > 0),
            "The fluid responds to granular drag");

        using var heavy = new PowderFluidFixture();
        using var buoyant = new PowderFluidFixture(500);
        foreach (var fixture in new[] { heavy, buoyant })
        {
            fixture.Velocity = Vector3.Zero;
            fixture.Forces();
        }
        Check(buoyant.Velocity.Y > heavy.Velocity.Y * 2, "Displaced volume and density affect buoyancy");
        using var moving = new PowderFluidFixture();
        Vector3[] before = moving.Fluid["points"].AsVector3Array();
        moving.Fluid["velocities"] = Enumerable.Repeat(Vector3.Right * 5, before.Length).ToArray();
        moving.Velocity = Vector3.Zero;
        moving.Forces();
        Check(moving.Velocity.X > 0.1f, "Liquid motion transfers momentum to grains");
        Vector3 grain = moving.Grain["points"].AsVector3Array()[0];
        moving.Contacts();
        Check(!moving.Fluid["points"].AsVector3Array().SequenceEqual(before) && moving.Grain["points"].AsVector3Array()[0] != grain,
            "Mass-weighted contact displaces both liquid and grains");
        Vector3 velocity = moving.Velocity;
        moving.Batch["config"].AsGodotDictionary()["mask"] = 2;
        moving.Forces();
        Check(moving.Velocity == velocity, "Coupling respects collision layer filtering");

        using var sphere = new PowderFluidFixture();
        using var capsule = new PowderFluidFixture(aspect: 3);
        foreach (var fixture in new[] { sphere, capsule })
        {
            fixture.Grain["points"] = new[] { Vector3.Zero };
            fixture.Velocity = Vector3.Zero;
            var separated = fixture.Fluid["points"].AsVector3Array();
            for (int i = 1; i < separated.Length; i++) separated[i] = Vector3.Right * (10 + i);
            separated[0] = Vector3.Up * .18f;
            fixture.Fluid["points"] = separated;
            fixture.Contacts();
        }
        Check(sphere.Grain["points"].AsVector3Array()[0] == Vector3.Zero &&
            capsule.Grain["points"].AsVector3Array()[0].Y < -.0001f,
            "Fluid particles contact elongated grains at their actual endcaps");

        Check(PowderTransportOperations.AirbornePhase(0, true, false, 1, .2) == 2 &&
            PowderTransportOperations.AirbornePhase(2, true, false, 0, .2) == 2 &&
            PowderTransportOperations.AirbornePhase(2, true, true, 1, .2) == 0 &&
            PowderTransportOperations.AirbornePhase(2, false, false, 1, .2) == 0,
            "Airborne grains retain their phase at a ballistic apex and settle on contact");
    }

    private async Task PowderMaterialFiles()
    {
        var editor = new ActorTimelineEditor();
        var view = new SubViewport { Size = new Vector2I(720, 480) };
        AddChild(editor);
        AddChild(view);
        editor.runtime_holder = new Node3D();
        view.AddChild(editor.runtime_holder);
        var inspector = new ActorInspector();
        AddChild(inspector);
        inspector.setup(editor.model, editor.registry);
        editor.inspector = inspector;
        string path = $"user://powder_shared_{ActorData.new_id()}.tres";
        string meshPath = $"user://powder_mesh_{ActorData.new_id()}.tres";
        using var material = KiwiPowderMaterial.preset(0);
        if (ResourceSaver.Save(material, path) != Error.Ok) throw new InvalidOperationException("Could not create test material.");
        try
        {
            var actor = AddActor(editor, "powder", new Settings {
                [new StringName("powder_simulate")] = false, [new StringName("powder_dimensions")] = Vector3.One * 0.4f
            });
            using var actors = new GArray { actor };
            KiwiPowderMaterial.apply(editor.model, actors, ActorObjectReference.from_asset(path, "powder_material"));
            await PhysicsSeek(editor, 0);
            var reference = actor.get_value("powder_material").As<ActorObjectReference>();
            var resolved = inspector._resolve_object(reference);
            Check(resolved != null && resolved == ActorAnimation.resolve_reference(reference), "Inspector and renderer resolve the same saved material");
            if (resolved == null) return;
            editor.model.edit_object_property(actor, resolved, editor.registry.get_object_definition("powder_material")!, "powder_roughness", 0.12);
            await PhysicsSeek(editor, 0);
            var runtime = (KiwiPowderRuntime)editor._runtime_for_clip(editor.model.clip_for_actor_id(actor.id)!.id)!;
            Check(Mathf.IsEqualApprox(runtime.grain_material!.GetShaderParameter("roughness").AsSingle(), 0.12f),
                "Inspector edits to shared material update the live grain shader");

            inspector.inspect_file_resource(path);
            var field = inspector.FindChild("material_name_text", owned: false) as LineEdit;
            Check(field != null, "The file inspector exposes the custom material name");
            if (field == null) return;
            field.Text = "Wet beach sand";
            field.EmitSignal(LineEdit.SignalName.TextSubmitted, field.Text);
            using var reopened = ResourceLoader.Load<ActorObjectData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(reopened.get_value("material_name").AsString() == "Wet beach sand", "Editing the name updates the saved resource");
            editor.model.undo();
            Check(ActorAnimation.resolve_reference(reference)!.get_value("material_name").AsString() == "Sand", "File edits undo through scene history");
            editor.model.redo();
            Check(ActorAnimation.resolve_reference(reference)!.get_value("material_name").AsString() == "Wet beach sand", "File edits redo");
            var noise = editor.registry.get_object_definition("noise_image")!.create_object();
            resolved.set_value("powder_texture", ActorObjectReference.from_object(noise));
            ResourceSaver.Save(resolved, path);
            inspector.inspect_file_resource(path);
            Check(inspector.FindChild("seed_value", owned: false) != null, "Saved powder materials expose embedded noise parameters");

            await PhysicsSeek(editor, 0);
            using var snapshot = KiwiPhysicsMeshSnapshot.capture(editor, actor);
            var mesh = snapshot["mesh"].As<ArrayMesh>();
            Check(snapshot["error"].AsString().Length == 0 && mesh?.GetSurfaceCount() > 0, "Native grain geometry converts to an ordinary mesh resource");
            Check(mesh != null && ResourceSaver.Save(mesh, meshPath) == Error.Ok && ResourceLoader.Load(meshPath) is ArrayMesh,
                "Converted grain geometry saves as a reusable mesh");
            Check(runtime.instance_count() == Points(editor, actor).Length, "Mesh conversion preserves the simulated grain inventory");
            var lens = new Camera3D { Position = Vector3.Back * .8f };
            view.AddChild(lens);
            lens.MakeCurrent();
            resolved.set_value("powder_render_detail", 3);
            runtime.evaluate(0, actor.values);
            runtime._Process(0);
            int count = runtime.instance_count();
            int Triangles() => runtime.batches.Sum(batch => batch.Multimesh.Mesh.GetFaces().Length / 3);
            int close = Triangles();
            var buffers = runtime.batches.Select(batch => batch.Multimesh.Buffer).ToArray();
            lens.Position = Vector3.Back * 100;
            runtime._Process(0);
            int distant = Triangles();
            Check(distant < close && runtime.instance_count() == count
                && runtime.batches.Select((batch, index) => batch.Multimesh.Buffer.SequenceEqual(buffers[index])).All(same => same),
                "Automatic grain detail lowers triangle cost without changing the instance data");
            view.SetMeta("kiwi_scene_frame_capture", true);
            runtime._Process(0);
            Check(runtime.CurrentDetail == 2 && Triangles() > distant,
                "Automatic detail keeps high geometry quality during frame capture");
            view.RemoveMeta("kiwi_scene_frame_capture");

            string beforeBulk = KiwiPhysicsSettings.fingerprint(editor.model);
            editor.model.edit_object_property(actor, resolved, editor.registry.get_object_definition("powder_material")!,
                "powder_bulk_mode", 1);
            await PhysicsSeek(editor, 0);
            var surface = runtime.content!.GetNodeOrNull<MeshInstance3D>("PowderBulkSurface");
            Check(surface is { Visible: true, Mesh: ArrayMesh meshSurface } && meshSurface.GetFaces().Length > 0 &&
                surface.GetMeta("kiwi_physics_excluded", false).AsBool() &&
                runtime.batches.All(batch => !batch.Visible) && runtime.instance_count() == count &&
                KiwiPhysicsSettings.fingerprint(editor.model) == beforeBulk,
                "Bulk rendering reconstructs the density surface from the same grains without invalidating physical state");
            using var bulk = KiwiPhysicsMeshSnapshot.CaptureBulk(editor, actor);
            using var savedSurface = bulk.TryGetValue("mesh", out var nativeSurface) ? nativeSurface.As<ArrayMesh>() : null;
            Check(savedSurface != null && savedSurface != surface?.Mesh &&
                savedSurface.GetFaces().SequenceEqual(surface!.Mesh.GetFaces()) &&
                ResourceSaver.Save(savedSurface, meshPath) == Error.Ok,
                "Saving the bulk surface produces an independent mesh with the displayed topology");
            editor.model.undo();
            await PhysicsSeek(editor, 0);
            Check(surface is { Visible: false } && runtime.batches.All(batch => batch.Visible),
                "Undo restores individual grain rendering");
            editor.model.redo();
            await PhysicsSeek(editor, 0);
            Check(surface is { Visible: true } && runtime.batches.All(batch => !batch.Visible),
                "Redo restores the bulk surface");
            editor.model.undo();

            string aspect = PowderGrainContactShape.AspectProperty;
            actor.set_value(aspect, 2.25);
            actor.set_value(PowderAngularMotion.Enabled, true);
            using var contactMaterial = KiwiPowderMaterial.capture(actor);
            actor.set_value(aspect, 1.0);
            actor.set_value(PowderAngularMotion.Enabled, false);
            using var physicalDefaults = ActorObjectReference.from_object(contactMaterial);
            KiwiPowderMaterial.apply(editor.model, actors, physicalDefaults, 2);
            Check(Math.Abs(actor.get_value(aspect).AsDouble() - 2.25) < .00001 &&
                actor.get_value(PowderAngularMotion.Enabled).AsBool(),
                "Reusable powder material physics preserves capsule aspect and rotation");
            editor.model.undo();
            Check(actor.get_value(aspect).AsDouble() == 1 && !actor.get_value(PowderAngularMotion.Enabled).AsBool(),
                "Undo restores the prior collision shape and rotation settings together");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            DirAccess.RemoveAbsolute(meshPath);
            Physics(editor).dispose();
            editor.model.history.ClearHistory();
            inspector.QueueFree();
            editor.QueueFree();
            view.QueueFree();
            await PhysicsFrames(2);
        }
    }
}
