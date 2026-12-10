using System;
using System.Linq;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogSceneTest
{
    private static Settings SeedFog()
    {
        var density = new float[512];
        density[2 + 8 * (4 + 8 * 4)] = 1;
        return FogTransportSolver.initialize(8, Vector3.One * 4, density);
    }

    private static Vector3 Centroid(Settings state)
    {
        var grid = FogTransportSolver.grid(state["fog_n"].AsInt32());
        var points = grid["positions"].AsVector3Array();
        var density = state["fog_density"].AsFloat32Array();
        Vector3 extent = state["fog_size"].AsVector3();
        Vector3 sum = Vector3.Zero;
        float weight = 0;
        for (int index = 0; index < points.Length; index++)
        {
            sum += points[index] * extent * density[index];
            weight += density[index];
        }
        return sum / Math.Max(0.000001f, weight);
    }

    private void Solver()
    {
        ResizingGrid();
        MovingWindowGrid();
        const int center = 2 + 8 * (4 + 8 * 4);
        using var state = SeedFog();
        double mass = FogTransportSolver.total_mass(state);
        Vector3 initial = Centroid(state);
        state["fog_velocity"] = Enumerable.Repeat(Vector3.Right, 512).ToArray();
        using var wind = new Settings { ["wind"] = Vector3.Right, ["damping"] = 0.0, ["wind_response"] = 10.0, ["pressure_iterations"] = 4 };
        void Advance(Settings sample, Settings options, int steps, double dt)
        {
            for (int index = 0; index < steps; index++) FogTransportSolver.step(sample, options, dt);
        }
        double Lost(Settings sample) => sample["fog_lost"].AsDouble();
        Advance(state, wind, 30, 1.0 / 30);
        Check(Centroid(state).X > initial.X + 0.7f, "Wind transports persistent 3D concentration");
        Check(Math.Abs(FogTransportSolver.total_mass(state) + Lost(state) - mass) < 0.00001,
            "Open-boundary flow accounts for outgoing concentration");

        using var a = SeedFog();
        using var b = SeedFog();
        using var mixing = new Settings { ["closed"] = true, ["turbulence"] = 0.5, ["turbulence_scale"] = 0.7,
            ["seed"] = 19, ["diffusion"] = 0.05, ["expansion"] = 0.5, ["pressure_iterations"] = 4 };
        Advance(a, mixing, 20, 0.05);
        Advance(b, mixing, 20, 0.05);
        Check(a["fog_density"].AsFloat32Array().SequenceEqual(b["fog_density"].AsFloat32Array()) &&
            a["fog_velocity"].AsVector3Array().SequenceEqual(b["fog_velocity"].AsVector3Array()), "Seed and fixed steps reproduce density and velocity");
        Check(Math.Abs(FogTransportSolver.total_mass(a) - mass) < 0.00001, "Closed mixing conserves represented mass");
        Check(a["fog_density"].AsFloat32Array().Count(value => value > 0.0001) > 5 &&
            a["fog_velocity"].AsVector3Array().Any(velocity => velocity != Vector3.Zero), "Turbulence and mixing evolve the cloud");
        using var decay = SeedFog();
        Advance(decay, new Settings { ["closed"] = true, ["dissipation"] = 1.0, ["pressure_iterations"] = 0 }, 20, 0.05);
        Check(Math.Abs(FogTransportSolver.total_mass(decay) - mass * Math.Exp(-1)) < 0.00001, "Dissipation is a calibrated exponential sink");

        using var fieldState = SeedFog();
        using var fields = new GArray
        {
            new Settings { ["direction"] = Vector3.Right, ["radius"] = 10.0, ["falloff"] = 0.0, ["strength"] = 2.0 },
            new Settings { ["direction"] = Vector3.Up, ["radius"] = 10.0, ["falloff"] = 0.0, ["strength"] = 3.0 },
            new Settings { ["enabled"] = false, ["strength"] = 100.0 }
        };
        using var fieldOptions = new Settings
        {
            ["closed"] = true, ["fields"] = fields, ["pressure_iterations"] = 0, ["wind_response"] = 0.0, ["buoyancy"] = 1.0
        };
        FogTransportSolver.step(fieldState, fieldOptions, 0.01);
        Check(fieldState["fog_velocity"].AsVector3Array()[center].IsEqualApprox(new Vector3(.02f, .04f, 0)),
            "Ordered force fields and buoyancy add at the target cell, ignoring disabled fields");

        using var wall = SeedFog();
        var mask = new byte[512];
        var boundary = new Vector3[512];
        for (int z = 0; z < 8; z++)
            for (int y = 0; y < 8; y++) mask[4 + 8 * (y + 8 * z)] = 1;
        FogTransportSolver.set_obstacles(wall, mask, boundary);
        wall["fog_velocity"] = Enumerable.Repeat(Vector3.Right, 512).ToArray();
        Advance(wall, wind, 30, 1.0 / 30);
        double RightMass() => wall["fog_density"].AsFloat32Array().Where((_, index) => index % 8 > 4).Sum(value => (double)value);
        Check(RightMass() == 0, "Transport stays on its side of a solid wall");
        mask[4 + 8 * (4 + 8 * 4)] = 0;
        FogTransportSolver.set_obstacles(wall, mask, boundary);
        Advance(wall, wind, 45, 1.0 / 30);
        Check(RightMass() > 0.0001, "A passage in the wall allows fog to cross");
        using var moving = SeedFog();
        Array.Clear(mask);
        mask[center] = 1;
        boundary[center] = Vector3.Right * 2;
        FogTransportSolver.set_obstacles(moving, mask, boundary);
        Check(moving["fog_density"].AsFloat32Array()[center] == 0 &&
            Math.Abs(FogTransportSolver.total_mass(moving) - mass) < 0.00001, "Moving solids redistribute displaced density");
        FogTransportSolver.step(moving, new Settings { ["closed"] = true, ["pressure_iterations"] = 4 }, 1.0 / 30);
        Check(moving["fog_velocity"].AsVector3Array().Sum(velocity => velocity.Length()) > 0.1,
            "Moving boundaries influence surrounding airflow");

        using var emitted = FogTransportSolver.initialize(8, Vector3.One * 4);
        for (int index = 0; index < 30; index++)
        {
            FogTransportSolver.inject(emitted, new[] { center }, new[] { 1f }, 1.0 / 30, Vector3.Right);
            FogTransportSolver.step(emitted, wind, 1.0 / 30);
        }
        Check(Math.Abs(FogTransportSolver.total_mass(emitted) + Lost(emitted) - 1) < 0.0001 && Centroid(emitted).X > initial.X,
            "Continuous sources add moving concentration with accounted mass");

        var start = new float[512];
        start[6 + 8 * (4 + 8 * 4)] = 1;
        using var vortex = FogTransportSolver.initialize(8, Vector3.One * 4, start);
        Vector3 before = Centroid(vortex);
        Advance(vortex, new Settings
        {
            ["fields"] = new GArray { new Settings { ["type"] = 3, ["direction"] = Vector3.Up, ["center"] = Vector3.Zero,
                ["radius"] = 3.0, ["strength"] = 4.0, ["falloff"] = 0.0 } },
            ["pressure_iterations"] = 4
        }, 15, 0.05);
        Check(Centroid(vortex).Z < before.Z - 0.01, "An authored vortex carries concentration around its axis");
    }

    private void ResizingGrid()
    {
        using var state = FogTransportSolver.initialize(8, Vector3.One * 4, Enumerable.Repeat(1f, 512).ToArray());
        var solver = new FogTransportOperations();
        state["fog_velocity"] = Enumerable.Repeat(Vector3.Right, 512).ToArray();
        state["fog_step"] = 17;
        state["fog_time"] = .75;
        using var bursts = state["fog_bursts"].AsGodotDictionary();
        bursts[0] = true;
        Check(solver.Resize(state, 10, new Vector3(8, 4, 4)) &&
            Math.Abs(FogTransportSolver.total_mass(state) - 64) < .0001 &&
            state["fog_lost"].AsDouble() < .0001, "Expanding the domain at a new resolution preserves existing fog mass");
        var expanded = state["fog_density"].AsFloat32Array();
        var velocity = state["fog_velocity"].AsVector3Array();
        Check(expanded[0] == 0 && velocity[0] == Vector3.Zero &&
            Mathf.IsEqualApprox(expanded[5], 1) && velocity[5].IsEqualApprox(Vector3.Right),
            "Expanded cells start empty and overlapping cells carry their flow");
        Check(solver.Resize(state, 8, new Vector3(2, 4, 4)) &&
            Math.Abs(FogTransportSolver.total_mass(state) - 32) < .0001 &&
            Math.Abs(state["fog_lost"].AsDouble() - 32) < .0001,
            "Shrinking the simulation clips only the density outside the new domain");
        Check(state["fog_step"].AsInt32() == 17 && state["fog_time"].AsDouble() == .75 && bursts[0].AsBool(),
            "Resizing retains the transport clock and the one-shot emitter history");
        using var trapped = state["fog_trapped"].AsGodotDictionary();
        trapped[0] = 1f;
        double trappedMass = FogTransportSolver.total_mass(state);
        Check(solver.Resize(state, 12, new Vector3(2, 4, 4)) &&
            Math.Abs(FogTransportSolver.total_mass(state) - trappedMass) < .0001 &&
            state["fog_trapped"].AsGodotDictionary().Count == 0,
            "Changing resolution preserves temporarily trapped mass while rebuilding occupancy");
    }

    private void CloudFields()
    {
        NestedMasks();
        var signatures = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        bool populated = true;
        using var field = FogField.definition().create_object();
        field.set_value("mode", 8);
        field.set_value("resolution", 0);
        for (int kind = 0; kind < 6; kind++)
        {
            field.set_value("cloud_type", kind);
            var texture = FogField.texture(field.values);
            using var data = FogField.prepare_cpu(field.values);
            var slices = data["images"].AsGodotArray().Select(value => value.As<Image>()).ToArray();
            double total = 0;
            float peak = 0;
            foreach (var image in slices)
                for (int y = 0; y < image.GetHeight(); y++)
                    for (int x = 0; x < image.GetWidth(); x++)
                    {
                        float density = image.GetPixel(x, y).R;
                        total += density;
                        peak = Math.Max(peak, density);
                    }
            populated &= total > 1 && peak > 0.02;
            signatures.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(slices.SelectMany(image => image.GetData()).ToArray())));
            Check(texture != null && texture == FogField.texture(field.values), $"Formation {kind} reuses its cached density texture");
        }
        Check(populated, "All six formations contain actual volumetric density");
        Check(signatures.Count == 6, "Six formations have distinct volume structures");
        field.set_value("cloud_type", 0);
        byte[] Slice()
        {
            using var data = FogField.prepare_cpu(field.values);
            return data["images"].AsGodotArray()[8].As<Image>().GetData();
        }
        byte[] first = Slice();
        field.set_value("seed", 9);
        byte[] changed = Slice();
        field.set_value("seed", 1);
        Check(!first.SequenceEqual(changed) && first.SequenceEqual(Slice()), "Seed changes and restores the cloud structure deterministically");
        field.set_value("scale", new Vector3(.8f, .9f, 1));
        field.set_value("offset", new Vector3(.1f, .05f, 0));
        field.set_value("contrast", 1.7);
        field.set_value("threshold", .1);
        field.set_value("invert", true);
        const int maskX = 7, maskY = 6, maskZ = 8;
        var maskPoint = (new Vector3(maskX, maskY, maskZ) + Vector3.One * .5f) / 16;
        using var maskNoise = FogField.noise_for(field.values);
        using var cloudNoise = FogCloudField.prepare(field.values);
        using var noPaint = new Settings();
        double expected = FogField.sample_mask(field.values, maskPoint, maskNoise, noPaint, 16, cloudNoise);
        var maskTexture = FogField.texture(field.values, true)!;
        var maskSlices = FogField.texture_images[unchecked((long)maskTexture.GetInstanceId())].AsGodotArray();
        Check(maskSlices.Count > maskZ && Math.Abs(maskSlices[maskZ].As<Image>().GetPixel(maskX, maskY).R - expected) < 0.00001,
            "Generated cloud masks honor coordinate transforms, threshold, contrast and inversion");
        field.set_value("scale", Vector3.One);
        field.set_value("offset", Vector3.Zero);
        field.set_value("contrast", 1.0);
        field.set_value("threshold", 0.0);
        field.set_value("invert", false);
        field.set_value("cloud_type", 5);
        using var haze = FogField.prepare_cpu(field.values);
        Check(FogField.sample_prepared(haze, Vector3.One * 0.5f, Vector3.Zero) >
            FogField.sample_prepared(haze, Vector3.One * 0.5f, Vector3.Up * 10), "Haze uses real world elevation falloff");

        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        using var model = new ActorTimeline();
        var clip = model.create_actor(registry.get_definition("fog_volume")!, 0)!;
        var actor = model.actor_for_id(clip.actor_id)!;
        using var painted = FogField.definition().create_object();
        painted.set_value("mode", 5);
        using var paint = new Settings { [new Vector3I(15, 15, 15)] = 0.75 };
        painted.set_value("paint", paint);
        actor.set_value("field", ActorObjectReference.from_object(painted));
        ActorObjectData Cloud() => ActorAnimation.resolve_reference(actor.get_value("field").As<ActorObjectReference>())!;
        ActorObjectData Mask(ActorObjectData cloud) => ActorAnimation.resolve_reference(cloud.get_value("mask").As<ActorObjectReference>())!;
        const string path = "user://cloud-field.tres";
        try
        {
            FogCloudPresets.apply(model, actor, 0);
            Check(Mask(Cloud()).get_value("paint").AsGodotDictionary().RecursiveEqual(paint), "Atmosphere presets preserve authored paint in an editable mask");
            FogCloudPresets.apply(model, actor, 4);
            var cloud = Cloud();
            Check(Mask(cloud).get_value("mode").AsInt32() == 5, "Switching presets keeps the painted mask");
            model.undo();
            Check(Cloud().get_value("cloud_type").AsInt32() == 0, "A full preset changes in one undo action");
            int count = FogCloudPresets.preset_count();
            bool configured = Enumerable.Range(0, count).All(index =>
            {
                using var setup = FogCloudPresets.configuration(index);
                using var density = new StringName("density");
                using var fieldKey = new StringName("field");
                using var appearance = new StringName("appearance");
                return setup[density].AsDouble() > 0 && setup[fieldKey].AsGodotObject() is ActorObjectReference &&
                    setup[appearance].AsGodotObject() is ActorObjectReference;
            });
            Check(count == 20 && configured, "All twenty atmosphere presets configure editable field and appearance objects");
            Error saved = ResourceSaver.Save(cloud, path);
            using var loaded = ResourceLoader.Load<ActorObjectData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && loaded != null && loaded.get_value("cloud_type").AsInt32() == cloud.get_value("cloud_type").AsInt32() &&
                Mask(loaded).get_value("paint").AsGodotDictionary().RecursiveEqual(paint), "Cloud fields reopen with authored mask dependencies");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            model.history.ClearHistory();
        }
    }
}
