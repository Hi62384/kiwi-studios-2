using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class PhysicsDataTest
{
    private static Settings PowderGeometry(GArray surfaces) =>
        new() { ["meshes"] = new GArray { new Settings { ["local"] = Transform3D.Identity, ["surfaces"] = surfaces } } };

    private static Settings PowderGeometry(Mesh mesh) =>
        PowderGeometry(new GArray(Enumerable.Range(0, mesh.GetSurfaceCount()).Select(index => (Variant)mesh.SurfaceGetArrays(index))));

    private async Task PowderSources()
    {
        using var definition = KiwiPowderDefinition.create();
        using var actor = definition.create_actor();
        var values = actor.values;
        Check(definition.type_id.ToString() == "powder" && definition.category == "Simulation" && definition.icon != null,
            "Powder is present in the simulation catalog with a distinct icon");
        var pose = new Transform3D(Basis.FromEuler(new Vector3(0.2f, 0.5f, 0)) *
            Basis.FromScale(new Vector3(2, 1, 0.8f)), new Vector3(3, 2, -1));
        var local = pose.AffineInverse();
        var radius = actor.get_value("powder_dimensions").AsVector3() * 0.5f;
        for (int shape = 0; shape < 3; shape++)
        {
            actor.set_value("powder_shape", shape);
            var result = KiwiPowderSource.volume(values, pose);
            var points = result["points"].AsVector3Array();
            Check(result["error"].AsString().Length == 0 && points.Length > 20 && points.All(world =>
            {
                Vector3 point = local * world;
                Vector3 length = point.Abs();
                Vector3 normalized = point / radius;
                return length.X <= 0.5f && length.Y <= 0.5f && length.Z <= 0.5f &&
                    (shape != 1 || normalized.LengthSquared() <= 1.00001f) &&
                    (shape != 2 || new Vector2(normalized.X, normalized.Z).LengthSquared() <= 1.00001f);
            }), $"Volume shape {shape} fills its actual transformed interior");
            Check(points.SequenceEqual(KiwiPowderSource.volume(values, pose)["points"].AsVector3Array()),
                $"Volume shape {shape} regenerates the same jitter");
        }
        actor.set_value("powder_shape", 3);
        using var torus = new TorusMesh { InnerRadius = 0.35f, OuterRadius = 0.85f, Rings = 24, RingSegments = 16 };
        var torusResult = KiwiPowderSource.volume(values, Transform3D.Identity, PowderGeometry(torus));
        var torusPoints = torusResult["points"].AsVector3Array();
        Check(torusResult["error"].AsString().Length == 0 && torusPoints.Length > 5 &&
            torusPoints.All(point => new Vector2(point.X, point.Z).Length() > 0.3f), "Closed torus sampling leaves its central hole empty");
        using var plane = new PlaneMesh();
        Check(KiwiPowderSource.volume(values, Transform3D.Identity, PowderGeometry(plane))["error"].AsString().Length > 0,
            "Open mesh reports an actionable error");
        using var degenerate = new GArray();
        degenerate.Resize((int)Mesh.ArrayType.Max);
        degenerate[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right, Vector3.Right * 2 };
        Check(KiwiVolumeSampler.closed_mesh(PowderGeometry(new GArray { degenerate }))["error"].AsString()
            .Contains("degenerate", StringComparison.OrdinalIgnoreCase), "Degenerate triangles cannot define a closed volume");
        using var box = new BoxMesh();
        var duplicate = PowderGeometry(box);
        var meshes = duplicate["meshes"].AsGodotArray();
        meshes.Add(meshes[0]);
        Check(KiwiVolumeSampler.closed_mesh(duplicate)["error"].AsString().Length > 0, "Duplicate mesh boundaries are rejected");
        actor.set_value("powder_shape", 0);
        actor.set_value("powder_dimensions", Vector3.One * 3);
        actor.set_value("powder_budget", 10);
        var rejected = KiwiPowderSource.volume(values, Transform3D.Identity);
        Check(rejected["points"].AsVector3Array().Length == 0 && rejected["error"].AsString().Contains("budget", StringComparison.OrdinalIgnoreCase),
            "Budget overflow rejects the whole source and reports the reason");
        actor.set_value("powder_dimensions", new Vector3(0, 1, 1));
        Check(KiwiPowderSource.volume(values, Transform3D.Identity)["error"].AsString().Length > 0, "Zero-size source dimensions are rejected");

        using var distribution = definition.create_actor(new Settings
        {
            [new StringName("powder_radius")] = 0.04, [new StringName("powder_size_variation")] = 0.3
        });
        var grains = new Settings { ["v"] = Vector3.Zero };
        KiwiPowderSource.initialize(grains);
        for (int grain = 0; grain < 20; grain++)
            KiwiPowderSource.append(grains, Vector3.Right * grain, Vector3.Zero, distribution.values, Transform3D.Identity, 0, 0);
        var radii = grains["powder_radii"].AsFloat32Array();
        var masses = grains["powder_masses"].AsFloat32Array();
        Check(radii.Length == 20 && radii.Min() >= 0.028f && radii.Max() <= 0.052f && radii.Max() > radii.Min() * 1.2 &&
            radii.Zip(masses).All(pair => Math.Abs(pair.Second - 1600.0 * (4.0 / 3.0) * Math.PI * Math.Pow(pair.First, 3)) < 0.00001),
            "Seeded size variation adjusts physical radius and density-derived mass");
        distribution.set_value("powder_budget", 20);
        KiwiPowderSource.append(grains, Vector3.Zero, Vector3.Zero, distribution.values, Transform3D.Identity, 0, 0);
        Check(grains["points"].AsVector3Array().Length == 20 &&
            grains["powder_warning"].AsString().Length > 0, "Every source append respects its current grain budget");
        distribution.set_value("powder_budget", 21);
        KiwiPowderSource.append(grains, Vector3.Zero, Vector3.Zero, distribution.values,
            new Transform3D(Basis.FromScale(new Vector3(1, 0, 1)), Vector3.Zero), 0, 0);
        Check(grains["points"].AsVector3Array().Length == 20, "Collapsed source transforms cannot create grains");
        distribution.set_value("powder_density", -1.0);
        Check(KiwiPowderSource.validate(distribution.values).Length > 0, "Negative density cannot enter source data");

        actor.set_value("powder_dimensions", Vector3.One * 3);
        actor.set_value("powder_spacing", 0.1);
        actor.set_value("powder_radius", 0.035);
        actor.set_value("powder_budget", 40000);
        ulong started = Time.GetTicksUsec();
        var volume = KiwiPowderSource.volume(values, Transform3D.Identity);
        double generationMs = (Time.GetTicksUsec() - started) / 1000.0;
        int count = volume["points"].AsVector3Array().Length;
        Check(count == 27000 && volume["error"].AsString().Length == 0, "A moderate source generates 27,000 grains");
        using var previewSource = definition.create_actor();
        var preview = (KiwiPowderRuntime)definition.create_runtime(previewSource)!;
        AddChild(preview);
        try
        {
            var previewRadii = Enumerable.Repeat(0.035f, count).ToArray();
            started = Time.GetTicksUsec();
            preview.show_state(new Settings { ["points"] = volume["points"], ["powder_radii"] = previewRadii });
            double updateMs = (Time.GetTicksUsec() - started) / 1000.0;
            Check(preview.instance_count() == 27000 && preview.grains?.GetChildCount() == 0 && preview.GetChildCount() < 10,
                "Preview uses GPU instances with a constant scene-node count");
            GD.Print($"POWDER_SOURCE count={count} generate_ms={generationMs:F3} preview_update_ms={updateMs:F3}");
        }
        finally
        {
            preview.QueueFree();
            await PhysicsFrames(2);
        }
    }
}
