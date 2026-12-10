using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class GroomRenderingTest
{
    private void GroomBrushes()
    {
        using var session = new KiwiModelSession();
        session.add("Plane", new Settings { ["size"] = new Vector3(2, 1, 2) });
        KiwiSurfaceGrowth.add(session, 0);
        var data = session.primary()!.growth!;
        using var tool = new KiwiGroomTool { radius = 0.5, through = true, strength = 0.8 };
        var root = data.roots[0];
        Vector3 center = root["position"].AsVector3();
        string rootId = root["id"].AsString();
        using var anchors = ((GArray)data.roots).Duplicate(true);
        var raw = KiwiSurfaceGrowth.curve(data, root);
        foreach (string name in new[] { "Comb", "Brush", "Cut", "Grow", "Curl", "Clump", "Density", "Length", "Smooth", "Part", "Feather width", "Spread" })
        {
            data.pending.Clear();
            data.revision++;
            tool.tool = name;
            // The root exactly on a parting line intentionally has no
            // lateral direction; move the part line beside it.
            Vector3 dab = name == "Part" ? center + Vector3.Back * .1f : center;
            int affected = tool.apply_at(data, dab, Vector3.Right * 0.2f, Vector3.Up);
            Check(affected > 0 && data.pending.TryGetValue(rootId, out Variant change) && change.AsGodotDictionary().Count > 0,
                $"{name} alters a sparse set of strands");
        }
        data.pending.Clear();
        data.revision++;
        tool.tool = "Part";
        tool.apply_at(data, center, Vector3.Right * .2f, Vector3.Up);
        Check(!data.pending.ContainsKey(rootId), "Part leaves the exact centerline root unchanged");
        data.pending.Clear();
        data.revision++;
        tool.tool = "Brush";
        tool.apply_at(data, center, Vector3.Right * 0.3f, Vector3.Up);
        var styled = KiwiSurfaceGrowth.curve(data, root);
        Check(styled[0] == Vector3.Zero && styled[^1] != raw[^1] && ((GArray)data.roots).RecursiveEqual(anchors),
            "Brush shapes curves and preserves root positions");
        var distant = data.roots.FirstOrDefault(row => row["position"].AsVector3().DistanceTo(center) > tool.radius * 2);
        Check(distant != null && !data.pending.ContainsKey(distant["id"].AsString()), "Local grooming preserves unrelated strands");
        var stroke = new Settings { ["id"] = "stroke", ["tool"] = "Brush", ["enabled"] = true, ["changes"] = data.pending.Duplicate(true) };
        data.groom_layers.Add(stroke);
        data.pending.Clear();
        data.revision++;
        Check(KiwiSurfaceGrowth.curve(data, root).SequenceEqual(styled), "Groom commit preserves the preview as a non-destructive layer");
        stroke["enabled"] = false;
        data.revision++;
        Check(KiwiSurfaceGrowth.curve(data, root).SequenceEqual(raw), "Disabling the layer restores the base generation");

        const string path = "user://groom_brushes.tres";
        try
        {
            stroke["enabled"] = true;
            data.revision++;
            Error saved = ResourceSaver.Save(session.document, path);
            using var document = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && KiwiSurfaceGrowth.curve(document.components[^1].growth!, root).SequenceEqual(styled),
                "Groom layers reopen with the same curve");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        int DensityCount() => data.roots.Count(row => row["density_rank"].AsDouble() <
            KiwiSurfaceGrowth.style(data, row)["density"].AsDouble());
        int before = DensityCount();
        tool.tool = "Density";
        tool.replace = true;
        tool.value = 1;
        tool.radius = 3;
        tool.apply_at(data, Vector3.Zero, Vector3.Zero, Vector3.Up);
        Check(DensityCount() > before && ((GArray)data.roots).RecursiveEqual(anchors),
            "Density painting reveals reserved roots and leaves survivors in place");
        data.pending.Clear();
        data.revision++;
        int[] included = data.roots.Take(3).Select(row => row["id"].AsInt32()).ToArray();
        data.regions.Add(new Settings { ["id"] = "test-region", ["name"] = "Scalp", ["roots"] = included, ["enabled"] = true });
        tool.MaskMode = "test-region";
        tool.tool = "Grow";
        Check(tool.apply_at(data, Vector3.Zero, Vector3.Zero, Vector3.Up) == included.Length &&
            data.pending.Keys.Select(key => int.Parse(key.AsString())).Order().SequenceEqual(included.Order()),
            "A grooming mask restricts a broad stroke to the roots of a saved local region");
        data.pending.Clear();
        data.revision++;
        tool.MaskMode = "@clump";
        tool.selected_root = -1;
        Check(tool.apply_at(data, Vector3.Zero, Vector3.Zero, Vector3.Up) == 0 && data.pending.Count == 0,
            "An empty selected clump mask leaves all strands untouched");
        tool.selected_root = root["id"].AsInt32();
        tool.MaskMode = "@face";
        int face = root["face"].AsInt32();
        var onFace = data.roots.Where(row => row["face"].AsInt32() == face).Select(row => row["id"].AsString()).ToHashSet();
        Check(tool.apply_at(data, Vector3.Zero, Vector3.Zero, Vector3.Up) == onFace.Count &&
            data.pending.Keys.All(key => onFace.Contains(key.AsString())),
            "The source-face mask follows the selected strand");
        data.pending.Clear();
        data.regions.Clear();
        data.revision++;
        tool.MaskMode = "";
        using var geometry = new SurfaceGrowthGeometry();
        var seam = new Vector3(center.X, 0, 0);
        int positive = geometry.apply_at(tool, data, seam, Vector3.Zero, Vector3.Up, false, 0, center.X, 1);
        int negative = geometry.apply_at(tool, data, seam, Vector3.Zero, Vector3.Up, false, 0, center.X, -1, false);
        Check(positive + negative == data.roots.Count && data.pending.Count == data.roots.Count,
            "A mirrored brush covers both sides while applying to a root on the offset plane only once");
        data.pending.Clear();
        data.settings["type"] = 2;
        data.revision++;
        Check(KiwiSurfaceGrowth.render(data).GetSurfaceCount() > 0, "Groomed feathers retain vane and shaft surfaces");
        session._undo.Clear();
        session._redo.Clear();
    }

    private async Task MaterialGeometry()
    {
        using var session = new KiwiModelSession();
        session.add("Sphere", new Settings { ["radius"] = 0.6, ["segments"] = 12, ["rings"] = 8 });
        KiwiSurfaceGrowth.add(session, 0);
        var data = session.primary()!.growth!;
        data.settings["length"] = 0.35;
        data.settings["direction_mode"] = 0;
        var mesh = KiwiSurfaceGrowth.render(data);
        using var roots = ((GArray)data.roots).Duplicate(true);
        long generation = data.generation_key;
        long builds = data.chunk_builds;
        var appearance = data.appearance!;
        Check(mesh.GetSurfaceCount() > 0 && appearance.material() is ShaderMaterial, "Growth uses a specialized shared material");
        using var arrays = mesh.SurfaceGetArrays(0);
        Vector3[] vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        Check(arrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array().Length == vertices.Length * 4 &&
            arrays[(int)Mesh.ArrayType.Custom0].VariantType != Variant.Type.Nil, "Rendered vertices carry tangent and root-space pattern data");
        appearance.root_color = new Color(0.9f, 0.02f, 0.01f);
        appearance.tip_color = new Color(1, 0.4f, 0.02f);
        bool Unchanged() => data.chunk_builds == builds && ((GArray)data.roots).RecursiveEqual(roots);
        Check(KiwiSurfaceGrowth.render(data) == mesh && Unchanged(), "Color changes update uniforms without rebuilding geometry");
        foreach (int mode in new[] { 1, 0, 1, 0 })
        {
            appearance.mode = mode;
            KiwiSurfaceGrowth.render(data);
        }
        Check(Unchanged() && data.generation_key == generation, "Repeated rendering-mode switches preserve roots and geometry");
        using var custom = new StandardMaterial3D();
        appearance.custom = custom;
        appearance.mode = 2;
        Check(KiwiSurfaceGrowth.render(data).SurfaceGetMaterial(0) == custom, "Custom shading attaches to existing geometry");
        appearance.mode = 0;
        KiwiSurfaceGrowth.render(data);
        session.action("Material test", Callable.From(() => { data.appearance!.roughness = 0.85; }));
        session.undo();
        Check(Math.Abs(session.primary()!.growth!.appearance!.roughness - 0.85) > 0.00001, "Material edits use modeling undo");
        session.redo();
        data = session.primary()!.growth!;
        Check(Math.Abs(data.appearance!.roughness - 0.85) < 0.00001, "Redo restores the authored material");
        data.growth_style = KiwiGrowthStyle.preset("Curly");
        data.revision++;
        var curled = KiwiSurfaceGrowth.render(data);
        Check(!curled.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array().SequenceEqual(vertices) &&
            ((GArray)data.roots).RecursiveEqual(roots), "Style presets change curves while retaining roots");
        data.growth_style = KiwiGrowthStyle.preset("Coarse fur");
        data.revision++;
        mesh = KiwiSurfaceGrowth.render(data);
        Check(mesh.SurfaceGetArrayLen(0) > vertices.Length, "Rounded styles build actual cross-section geometry");

        const string path = "user://growth_appearance.tres";
        try
        {
            Error saved = ResourceSaver.Save(session.document, path);
            using var loaded = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var restored = loaded.components[^1].growth;
            Check(saved == Error.Ok && restored?.appearance != null && restored.growth_style?.title == "Coarse fur",
                "Model resource preserves separate styles and materials");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            session._undo.Clear();
            session._redo.Clear();
        }

        if (DisplayServer.GetName() == "headless") return;
        var viewport = new SubViewport { Size = new Vector2I(640, 480), OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(viewport);
        var instance = new MeshInstance3D { Mesh = mesh };
        viewport.AddChild(instance);
        var camera = new Camera3D { Position = new Vector3(0, 0.3f, 2), Current = true };
        viewport.AddChild(camera);
        camera.LookAt(Vector3.Zero);
        viewport.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-45, -25, 0) });
        viewport.AddChild(new WorldEnvironment { Environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(0.07f, 0.08f, 0.1f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 0.35f
        } });
        async Task<Image> Frame()
        {
            for (int frame = 0; frame < 4; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            return viewport.GetTexture().GetImage();
        }
        try
        {
            foreach (int mode in new[] { 0, 1 })
            {
                data.appearance.mode = mode;
                instance.Mesh = KiwiSurfaceGrowth.render(data);
                using var image = await Frame();
                Check(image.SavePng($"user://growth_render_{mode}.png") == Error.Ok, $"Rendering mode {mode} produces real pixels");
            }
            viewport.Msaa3D = Viewport.Msaa.Msaa4X;
            foreach (int coverage in new[] { 1, 2 })
            {
                data.appearance.coverage = coverage;
                data.appearance.opacity = 0.65;
                instance.Mesh = KiwiSurfaceGrowth.render(data);
                using var image = await Frame();
                Check(!image.IsEmpty(), $"Coverage {coverage} renders with MSAA");
            }
        }
        finally
        {
            viewport.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    private async Task RegionalMaterials()
    {
        using var session = new KiwiModelSession();
        session.add("Plane", new Settings { ["size"] = new Vector3(0.8f, 1, 0.8f) });
        KiwiSurfaceGrowth.add(session, 0);
        var component = session.primary()!;
        var data = component.growth!;
        data.settings["length"] = 0.5;
        data.settings["density"] = 100.0;
        session.document.prepare_growth();
        var appearance = data.appearance!;
        appearance.root_color = Colors.Black;
        appearance.tip_color = Colors.Black;
        appearance.emission = Colors.Blue;
        var selected = data.roots.Where(root => root["position"].AsVector3().X < 0).ToArray();
        var material = appearance.copy_material();
        material.emission = Colors.Red;
        var style = new KiwiGrowthStyle { values = new Settings { ["length"] = 0.25 } };
        data.regions.Add(new Settings { ["id"] = "left", ["name"] = "Left region", ["roots"] = selected.Select(root => root["id"].AsInt32()).ToArray(),
            ["enabled"] = true, ["material"] = material, ["style"] = style });
        data.revision++;
        using var roots = ((GArray)data.roots).Duplicate(true);
        var mesh = KiwiSurfaceGrowth.render(data);
        Check(mesh.GetSurfaceCount() > 1 && KiwiSurfaceGrowth.style(data, selected[^1])["length"].AsDouble() == 0.25,
            "Local styles and materials build bounded native surface batches");
        var shared = appearance.material();
        var local = material.material();
        Check(Enumerable.Range(0, mesh.GetSurfaceCount()).All(surface =>
        {
            var shader = mesh.SurfaceGetMaterial(surface);
            return shader == shared || shader == local;
        }), "Surfaces share a material per batch");
        long builds = data.chunk_builds;
        material.emission = Colors.Green;
        Check(KiwiSurfaceGrowth.render(data) == mesh && builds == data.chunk_builds &&
            ((GArray)data.roots).RecursiveEqual(roots), "Local color edits preserve roots and mesh cache");

        const string path = "user://growth regions.tres";
        try
        {
            Error saved = ResourceSaver.Save(session.document, path);
            using var document = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var revived = document.components[^1].growth!.regions[0];
            Check(saved == Error.Ok && revived["material"].AsGodotObject() is KiwiGrowthMaterial &&
                revived["style"].AsGodotObject() is KiwiGrowthStyle, "Native serialization keeps editable local dependencies");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            session._undo.Clear();
            session._redo.Clear();
        }
        using var copied = data.copy_data();
        copied.regions[0]["material"].As<KiwiGrowthMaterial>().roughness = 0.99;
        Check(material.roughness != 0.99, "Independent copies have their own editable material");

        if (DisplayServer.GetName() == "headless") return;
        var viewport = new SubViewport { Size = new Vector2I(500, 400), OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(viewport);
        var visual = new KiwiSurfaceGrowthInstance();
        viewport.AddChild(visual);
        visual.configure(component, true);
        var camera = new Camera3D { Position = new Vector3(0, 0.7f, 2), Current = true };
        viewport.AddChild(camera);
        camera.LookAt(new Vector3(0, 0.2f, 0));
        async Task Render()
        {
            for (int index = 0; index < 5; index++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        }
        try
        {
            await Render();
            using var image = viewport.GetTexture().GetImage();
            int green = 0, blue = 0;
            for (int y = 0; y < 400; y += 2)
                for (int x = 0; x < 500; x += 2)
                {
                    var color = image.GetPixel(x, y);
                    if (color.G > color.R + 0.1f && color.G > color.B + 0.1f) green++;
                    if (color.B > color.R + 0.1f && color.B > color.G + 0.1f) blue++;
                }
            Check(green > 20 && blue > 20, "Actual pixels show both independent materials");
            image.SavePng("user://growth_regions.png");
            var current = visual.data!;
            current.rendering["gpu_threshold"] = 1;
            current.motion_binding = 431;
            using var guide = new Settings { ["points"] = new[] { Vector3.Zero, new Vector3(0.2f, 0.5f, 0) },
                ["delta_points"] = new[] { Vector3.Zero, Vector3.Right * 0.2f } };
            current.motion_guides = new Settings { ["g"] = guide };
            foreach (var row in current.roots)
                current.motion_weights[row["id"].AsString()] = new Settings { ["g"] = 1.0 };
            visual.update_growth();
            await Render();
            Check(current.gpu_motion && visual.MaterialOverride == null && visual.gpu.regional.Count == 2,
                "Regional materials share GPU pose tables by material batch");
            var cached = visual.Mesh;
            builds = current.chunk_builds;
            guide["delta_points"] = new[] { Vector3.Zero, Vector3.Right * 0.3f };
            visual.update_growth();
            Check(visual.Mesh == cached && current.chunk_builds == builds, "Regional guide motion preserves native strand geometry");
            var regional = current.regions[0]["material"].As<KiwiGrowthMaterial>();
            regional.mode = 2;
            regional.custom = new StandardMaterial3D { AlbedoColor = Colors.Yellow };
            visual.update_growth();
            Check(!current.gpu_motion && Enumerable.Range(0, visual.Mesh.GetSurfaceCount()).All(surface =>
                visual.GetSurfaceOverrideMaterial(surface) is not ShaderMaterial shader || !shader.GetShaderParameter("growth_guide_motion").AsBool()),
                "Custom regional material uses CPU deformation and clears GPU overrides");
        }
        finally
        {
            viewport.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }
}
