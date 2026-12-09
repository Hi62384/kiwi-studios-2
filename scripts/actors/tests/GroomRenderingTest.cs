using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class GroomRenderingTest : Node
{
    [Export(PropertyHint.Enum, "Materials,Level of Detail,Feathers,Guides and Grooming,Brushes,Material Geometry,Regional Materials")] public int Suite { get; set; }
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
            if (Suite == 0) await Materials();
            else if (Suite == 1) await LevelOfDetail();
            else if (Suite == 2) await Feathers();
            else if (Suite == 3) Guides();
            else if (Suite == 4) GroomBrushes();
            else if (Suite == 5) await MaterialGeometry();
            else if (Suite == 6) await RegionalMaterials();
            else throw new InvalidOperationException("Unknown groom fixture.");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        for (int frame = 0; frame < 3; frame++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"GROOM_RENDERING suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task Materials()
    {
        using var session = new KiwiModelSession();
        session.add("Plane", new Settings { ["size"] = Vector3.One });
        KiwiSurfaceGrowth.add(session, 0);
        var first = session.primary()!;
        var other = first.copy_component(true);
        other.growth!.appearance = first.growth!.appearance;
        session.document.components.Add(other);
        var originalId = first.growth.appearance!.asset_id;
        string firstId = first.id;
        string otherId = other.id;
        KiwiModelComponent Primary() => session.document.component(firstId)!;
        KiwiGrowthMaterial Appearance() => Primary().growth!.appearance!;
        KiwiGrowthMaterial Shared() => session.document.component(otherId)!.growth!.appearance!;

        session.action("Make growth material unique", Callable.From(() => first.growth.appearance = Appearance().copy_material(true)));
        Check(Appearance().asset_id != originalId, "Make Unique changes resource identity");
        session.undo();
        Check(Appearance() == Shared(), "Undo restores shared material ownership");
        session.redo();
        Check(Appearance() != Shared(), "Redo restores independent materials");

        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        var projectMaterial = registry.get_object_definition("shader_material")!.create_object();
        var shader = new Shader
        {
            Code = "shader_type spatial; uniform float gain=.4; uniform sampler2D detail; void fragment(){ALBEDO=vec3(gain+TIME*.001);}"
        };
        projectMaterial.set_value("shader_path", shader);
        projectMaterial.set_value("uniforms", new Settings { [new StringName("gain")] = .4 });
        using var material = new KiwiGrowthMaterial { mode = 2, custom_asset = projectMaterial };
        var adapted = material.material() as ShaderMaterial;
        Check(adapted?.Shader != null && !adapted.Shader.Code.Contains("+TIME", StringComparison.Ordinal) &&
            shader.Code.Contains("+TIME", StringComparison.Ordinal), "The adapter preserves authored shader source and remaps runtime time");
        projectMaterial.set_value("uniforms", new Settings { [new StringName("gain")] = .7 });
        adapted = (ShaderMaterial)material.material();
        Check(Mathf.IsEqualApprox(adapted.GetShaderParameter("gain").AsDouble(), .7), "Custom material parameters refresh through the adapter");

        var component = Primary();
        component.growth!.appearance = material;
        var instance = new KiwiSurfaceGrowthInstance();
        AddChild(instance);
        const string path = "user://growth-source-image.png";
        try
        {
            instance.configure(component, true);
            instance.update_growth();
            instance.set_growth_time(.25);
            var runtime = (ShaderMaterial)instance.MaterialOverride;
            string uniform = runtime.GetMeta("kiwi_time_uniform", "").AsString();
            Check(uniform.Length > 0 && Mathf.IsEqualApprox(runtime.GetShaderParameter(uniform).AsDouble(), .25),
                "Growth shaders use the scene timeline clock");

            var noise = registry.get_object_definition("noise_image")!.create_object();
            noise.set_value("resolution", 0);
            projectMaterial.set_value("uniforms", new Settings
            {
                [new StringName("gain")] = .7, [new StringName("detail")] = ActorObjectReference.from_object(noise)
            });
            var before = ((ShaderMaterial)material.material()).GetShaderParameter("detail").AsGodotObject();
            noise.set_value("frequency", .25);
            adapted = (ShaderMaterial)material.material();
            Check(before is Texture2D && adapted.GetShaderParameter("detail").AsGodotObject() != before, "Noise Image subproperties refresh shader textures");

            using var bitmap = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
            bitmap.Fill(Colors.Red);
            bitmap.SavePng(path);
            using var textured = new KiwiGrowthMaterial { texture_sources = new Settings { ["albedo_texture"] = path } };
            textured.material();
            bitmap.Fill(Colors.Green);
            bitmap.SavePng(path);
            KiwiGrowthMaterial.invalidate_source(path);
            textured.material();
            using var reloaded = textured.albedo_texture!.GetImage();
            Check(reloaded.GetPixel(0, 0).G > .9, "Save invalidation detects same-second changes to texture content");
        }
        finally
        {
            instance.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            DirAccess.RemoveAbsolute(path);
        }
    }

    private static int Vertices(Mesh mesh) =>
        Enumerable.Range(0, mesh.GetSurfaceCount()).Sum(surface =>
            mesh.SurfaceGetArrays(surface)[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length);

    private async Task LevelOfDetail()
    {
        using var session = new KiwiModelSession();
        session.add("Plane", new Settings { ["size"] = new Vector3(2, 1, 2) });
        KiwiSurfaceGrowth.add(session, 1);
        var component = session.primary()!;
        component.growth!.settings["density"] = 500.0;
        component.growth.settings["quality"] = 2;
        session.document.prepare_growth();
        var viewport = new SubViewport { Size = new Vector2I(640, 480), OwnWorld3D = true };
        AddChild(viewport);
        try
        {
            var camera = new Camera3D { Position = new Vector3(0, 1, 2), Current = true };
            viewport.AddChild(camera);
            var instance = new KiwiSurfaceGrowthInstance();
            viewport.AddChild(instance);
            instance.configure(component, true);
            instance.update_growth();
            var data = instance.data!;
            int near = Vertices(instance.Mesh);
            var roots = ((Godot.Collections.Array)data.roots).Duplicate(true);
            ulong started = Time.GetTicksUsec();
            camera.Position = new Vector3(0, 1, 30);
            instance.update_growth();
            double rebuild = (Time.GetTicksUsec() - started) / 1000.0;
            int distant = Vertices(instance.Mesh);
            Check(distant < near / 3 && distant > 0, "Distant LOD reduces actual strand and subdivision counts");
            bool RootsSame() => ((Godot.Collections.Array)data.roots).RecursiveEqual(roots);
            Check(RootsSame() && component.growth.lod_upper == 1, "LOD preserves authored roots and source data");
            long builds = data.chunk_builds;
            instance.update_growth();
            Check(data.chunk_builds == builds, "An unchanged camera reuses its LOD mesh");
            viewport.SetMeta("kiwi_final_growth", true);
            instance.update_growth();
            int final = Vertices(instance.Mesh);
            Check(final > near && data.render_final, "Final rendering restores full coverage and subdivisions");
            viewport.RemoveMeta("kiwi_final_growth");
            camera.Position = new Vector3(0, 1, 2);
            instance.update_growth();
            Check(Vertices(instance.Mesh) == near, "Leaving final render restores viewport quality");
            data.appearance!.mode = 1;
            instance.update_growth();
            Check(Vertices(instance.Mesh) < near && RootsSame(), "Stylized geometry simplifies without modifying the groom");
            GD.Print($"Groom LOD near={near} far={distant} final={final} ms={rebuild:F2}");
        }
        finally
        {
            viewport.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }
}
