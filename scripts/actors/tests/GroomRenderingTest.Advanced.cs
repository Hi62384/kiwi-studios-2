using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class GroomRenderingTest
{
    private async Task Feathers()
    {
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("Feather pixel checks require a renderer.");
        using var data = new KiwiSurfaceGrowthData { settings = KiwiSurfaceGrowth.defaults(2), generation_key = 1 };
        data.settings.Merge(new Settings { ["length"] = 1.0, ["width"] = .6, ["curvature"] = 0.0, ["variation"] = 0.0,
            ["orientation_variation"] = 0.0 }, true);
        data.source_points = new Vector3[] { new(-.5f, 0, 0), new(.5f, 0, 0), new(-.5f, 0, 1) };
        data.roots.Add(new Settings
        {
            ["id"] = 0, ["triangle"] = new Vector3I(0, 1, 2), ["bary"] = new Vector3(.3f, .4f, .3f), ["normal"] = Vector3.Up,
            ["random"] = new Vector4(.5f, .5f, .5f, .5f), ["position"] = new Vector3(-.1f, 0, .3f), ["density_rank"] = 0.0, ["face"] = 0
        });
        using var appearance = new KiwiGrowthMaterial
        {
            root_color = Colors.White, tip_color = Colors.White, specular = 0, feather_detail = 0, shaft_color = Colors.Blue
        };
        data.appearance = appearance;
        using var component = new KiwiModelComponent { growth = data };
        var viewport = new SubViewport
        {
            OwnWorld3D = true, Size = new Vector2I(400, 400), Msaa3D = Viewport.Msaa.Msaa4X,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always
        };
        AddChild(viewport);
        try
        {
            var renderer = new KiwiSurfaceGrowthInstance();
            viewport.AddChild(renderer);
            renderer.configure(component, true);
            var camera = new Camera3D
            {
                Position = new Vector3(-.1f, .5f, 3), Projection = Camera3D.ProjectionType.Orthogonal, Size = 1.3f, Current = true
            };
            viewport.AddChild(camera);
            camera.LookAt(new Vector3(-.1f, .5f, .3f));
            viewport.AddChild(new WorldEnvironment
            {
                Environment = new Godot.Environment
                {
                    BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Black,
                    AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 1
                }
            });
            async Task<Image> Read()
            {
                for (int frame = 0; frame < 5; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                return viewport.GetTexture().GetImage();
            }
            using var plain = await Read();
            var local = renderer.data!.appearance!;
            local.feather_pattern = 1;
            local.feather_pattern_color = Colors.Red;
            local.feather_pattern_width = .5;
            renderer.update_growth();
            using var marked = await Read();
            int red = 0;
            int blue = 0;
            for (int y = 0; y < 400; y += 2)
            for (int x = 0; x < 400; x += 2)
            {
                var pixel = marked.GetPixel(x, y);
                if (pixel.R > pixel.G + .1f && pixel.R > pixel.B + .1f) red++;
                if (pixel.B > pixel.R + .1f && pixel.B > pixel.G + .1f) blue++;
            }
            Check(!plain.GetData().SequenceEqual(marked.GetData()) && red > 100, "Feather bands change actual vane pixels");
            Check(blue > 20, "Shaft color renders independently of the vane");
            var featherData = renderer.data!;
            featherData.settings["shaft_width"] = .17;
            featherData.settings["shaft_taper"] = .85;
            featherData.settings["vane_cup"] = .8;
            using var cupped = KiwiSurfaceGrowth.render_roots(featherData, featherData.source_points, 0, 1, -1);
            using var geometry = cupped.SurfaceGetArrays(0);
            var vertices = geometry[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var uv = geometry[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            var flags = geometry[(int)Mesh.ArrayType.Custom0].AsFloat32Array();
            int[] shaftRing(float t) => Enumerable.Range(0, uv.Length)
                .Where(index => flags[index * 4 + 3] < 0 && Mathf.IsEqualApprox(uv[index].Y, t)).ToArray();
            float ringSpan(int[] ring) => vertices[ring[0]].DistanceTo(vertices[ring[2]]);
            var thick = shaftRing(0);
            var narrow = shaftRing(1);
            Check(thick.Length == 4 && narrow.Length == 4 && ringSpan(thick) > .1f && ringSpan(narrow) < ringSpan(thick) * .2f,
                "The feather shaft is three-dimensional and tapers from the authored width");
            var middle = Enumerable.Range(0, uv.Length).Where(index => flags[index * 4 + 3] > 0 &&
                uv[index].Y is > .4f and < .6f).GroupBy(index => uv[index].Y).First().ToArray();
            Check(middle.Length == 5 && vertices[middle[2]].DistanceTo(vertices[middle[0]].Lerp(vertices[middle[4]], .5f)) > .05f &&
                geometry[(int)Mesh.ArrayType.Normal].AsVector3Array().All(normal => normal.IsFinite() && normal.LengthSquared() > .8f),
                "Cupping bends the vane across its width and supplies valid surface normals");
            renderer.update_growth();
            using var shaped = await Read();
            Check(!shaped.GetData().SequenceEqual(marked.GetData()), "Shaft and vane shape controls update the rendered feather");
            local.feather_barb_count = 12;
            local.feather_barb_sweep = .5;
            local.feather_barb_separation = 1;
            renderer.update_growth();
            using var barbs = await Read();
            int openings = 0;
            for (int y = 0; y < 400; y += 2)
            for (int x = 0; x < 400; x += 2)
            {
                Color before = shaped.GetPixel(x, y), after = barbs.GetPixel(x, y);
                if (Math.Max(before.R, Math.Max(before.G, before.B)) > .15 &&
                    Math.Max(after.R, Math.Max(after.G, after.B)) < .035) openings++;
            }
            Check(openings > 15, $"Barb separation opens visible gaps in the actual vane edge ({openings} pixels)");
            featherData.settings["barb_geometry"] = 12;
            featherData.settings["barb_gap"] = .2;
            featherData.settings["barb_sweep"] = .25;
            local.feather_barb_separation = 0;
            using var detailed = KiwiSurfaceGrowth.render_roots(featherData, featherData.source_points, 0, 1, -1);
            using var detailedArrays = detailed.SurfaceGetArrays(0);
            var detailedVertices = detailedArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var detailedFlags = detailedArrays[(int)Mesh.ArrayType.Custom0].AsFloat32Array();
            int barbVertices = Enumerable.Range(0, detailedVertices.Length).Count(i => detailedFlags[i*4+3] > 0);
            var detailedIndices = detailedArrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            Check(barbVertices == 12 * 12 && detailedVertices.All(v => v.IsFinite()) &&
                detailedIndices.All(i => i >= 0 && i < detailedVertices.Length),
                "Detailed feather builds actual independent paired barb ribbons with valid indices");
            renderer.update_growth();
            using var realBarbs = await Read();
            Check(!realBarbs.GetData().SequenceEqual(shaped.GetData()), "Geometric feather barbs change actual rendered pixels");
            marked.SavePng("user://feather_markings.png");
            GD.Print($"Feather pixels red={red} blue={blue}");
        }
        finally
        {
            viewport.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    private void Guides()
    {
        using var session = new KiwiModelSession();
        session.add("Plane", new Settings { ["size"] = Vector3.One });
        KiwiSurfaceGrowth.add(session, 0);
        var data = session.primary()!.growth!;
        data.settings.Merge(new Settings { ["length"] = 1.0, ["curvature"] = 0.0, ["variation"] = 0.0, ["orientation_variation"] = 0.0 }, true);
        var root = data.roots[0];
        string id = root["id"].ToString();
        var first = new Settings { ["root"] = root["id"], ["points"] = new[] { Vector3.Zero, new Vector3(1, 1, 0) }, ["influence"] = 1.0 };
        var second = new Settings { ["root"] = root["id"], ["points"] = new[] { Vector3.Zero, new Vector3(-1, 1, 0) }, ["influence"] = 1.0 };
        data.guides = new Settings { ["a"] = first, ["b"] = second };
        var groom = new Settings { ["guide_weights"] = new Settings { ["a"] = 1.0, ["b"] = 1.0 } };
        data.groom[id] = groom;
        data.revision++;
        var curve = KiwiSurfaceGrowth.curve(data, root);
        Check(curve[^1].IsEqualApprox(Vector3.Up) && curve[0] == Vector3.Zero, "Weighted guide curves blend without moving the roots");

        groom["guide_weights"] = new Settings { ["a"] = 1.0 };
        first["rotation"] = new Vector3(0, 0, Mathf.Pi / 2);
        first["length_scale"] = 2.0;
        data.revision++;
        Check(KiwiSurfaceGrowth.curve(data, root)[^1].IsEqualApprox(new Vector3(-2, 2, 0)),
            "Guide rotation and length change the real interpolated shape");
        data.groom.Clear();
        data.guides.Clear();
        data.revision++;
        var original = ((GArray)data.roots).Duplicate(true);
        int changed = KiwiSurfaceGrowth.cut_plane(data, new Plane(Vector3.Up, .25f));
        Check(changed > 0 && ((GArray)data.roots).RecursiveEqual(original), "Plane-cut edits retain stable roots");
        Check(data.roots.All(candidate =>
        {
            var tip = KiwiSurfaceGrowth.point_frame(data, candidate, data.source_points) * KiwiSurfaceGrowth.curve(data, candidate)[^1];
            return Math.Abs(tip.Y - .25) < .0001;
        }), "Plane cut trims actual curve intersections");
        data.groom_layers.Add(new Settings
        {
            ["id"] = "test", ["enabled"] = true, ["changes"] = new Settings { [id] = new Settings { ["length"] = 2.0 } }
        });
        data.revision++;
        Check(Mathf.IsEqualApprox(KiwiSurfaceGrowth.style(data, root)["length"].AsDouble(), .25) &&
            Math.Abs((KiwiSurfaceGrowth.point_frame(data, root, data.source_points) * KiwiSurfaceGrowth.curve(data, root)[^1]).Y - .25) < .0001,
            "Individual plane-cut length and actual tip take precedence over groom layers");
        data.individual[id].AsGodotDictionary()["length"] = .5;
        data.revision++;
        Check(Math.Abs((KiwiSurfaceGrowth.point_frame(data, root, data.source_points) * KiwiSurfaceGrowth.curve(data, root)[^1]).Y - .5) < .0001,
            "Editing a cut strand length changes its real tip without freezing the curve");
        using var brush = new KiwiGroomTool { tool = "Color paint", paint_color = Colors.Red, through = true, radius = 3, strength = 1, falloff = 0 };
        brush.apply_at(data, root["position"].AsVector3(), Vector3.Zero, Vector3.Up);
        var painted = KiwiSurfaceGrowth.style(data, root)["color"].AsColor();
        Check(painted.R == 1 && painted.G < 1, "Color paint changes strand appearance");
        Check(KiwiPhysicsSettings.physical_groom(new Settings { [id] = new Settings { ["color"] = Colors.Red, ["density"] = .8 } }).Count == 0,
            "Appearance-only edits preserve the physics cache");

        data.brush_presets.Add(new Settings { ["tool"] = "Comb", ["radius"] = .3, ["strength"] = .6, ["falloff"] = .4, ["paint_color"] = Colors.Green });
        const string path = "user://groom advanced.tres";
        try
        {
            var status = ResourceSaver.Save(session.document, path);
            using var loaded = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var reopened = loaded.components[^1].growth!;
            Check(status == Error.Ok && reopened.brush_presets.Count == 1 && reopened.individual.Count > 0,
                "Brush presets and direct edits survive native save and reopen");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
        MirroredGuide();
    }

    private void MirroredGuide()
    {
        using var session = new KiwiModelSession();
        session.add("Plane", new Settings { ["size"] = Vector3.One });
        KiwiSurfaceGrowth.add(session, 0);
        var data = session.primary()!.growth!;
        data.source_points = new[] { new Vector3(-.7f, 0, -.5f), new Vector3(-.2f, 0, -.5f), new Vector3(-.7f, 0, .5f),
            new Vector3(.7f, 0, -.5f), new Vector3(.7f, 0, .5f), new Vector3(.2f, 0, -.5f) };
        using var left = new Settings { ["id"] = 1, ["position"] = new Vector3(-.5f, 0, -.2f),
            ["triangle"] = new Vector3I(0, 1, 2), ["bary"] = new Vector3(.3f, .4f, .3f), ["normal"] = Vector3.Up };
        using var right = new Settings { ["id"] = 2, ["position"] = new Vector3(.5f, 0, -.2f),
            ["triangle"] = new Vector3I(3, 4, 5), ["bary"] = new Vector3(.3f, .3f, .4f), ["normal"] = Vector3.Up };
        Vector3 offset = Vector3.Right * 1.2f;
        data.source_points = data.source_points.Select(point => point + offset).ToArray();
        left["position"] = left["position"].AsVector3() + offset;
        right["position"] = right["position"].AsVector3() + offset;
        data.roots = new Godot.Collections.Array<Settings> { left, right };
        data.groom.Clear();
        using var original = new Settings { ["root"] = 1, ["points"] = new[] { Vector3.Zero, new Vector3(.3f, .6f, .15f) },
            ["rotation"] = new Vector3(.05f, .18f, -.25f), ["length_scale"] = 1.15, ["influence"] = .73 };
        data.guides = new Settings { ["original"] = original };
        var viewport = new KiwiModelViewport { session = session };
        viewport.AddChild(viewport.viewport);
        viewport.viewport.AddChild(viewport.world);
        viewport.world.AddChild(viewport.camera);
        viewport.world.AddChild(viewport.grid);
        viewport.AddChild(viewport.display);
        viewport.AddChild(viewport.overlay);
        try
        {
            using var tool = new KiwiGroomTool { canvas = viewport, symmetry = 0, symmetry_offset = offset.X, radius = .3, selected_guide = "original" };
            using var operations = new SurfaceGrowthGeometry();
            tool.build_grid(data);
            var sourceFrame = KiwiSurfaceGrowth.point_frame(data, left, data.source_points);
            var targetFrame = KiwiSurfaceGrowth.point_frame(data, right, data.source_points);
            data.individual["2"] = new Settings { ["locked"] = true };
            Check(operations.mirror_guide(tool).Length > 0 && data.guides.Count == 1, "Guide mirroring respects a protected root");
            data.individual.Remove("2");
            Check(operations.mirror_guide(tool) == "" && data.guides.Count == 2,
                "Mirroring across an offset local plane creates a compatible root on the opposite side");
            using var mirrored = data.guides[tool.selected_guide].AsGodotDictionary();
            Vector3 expected = sourceFrame.Basis * Basis.FromEuler(original["rotation"].AsVector3()) *
                original["points"].AsVector3Array()[1] * original["length_scale"].AsSingle();
            expected.X = -expected.X;
            Vector3 result = targetFrame.Basis * mirrored["points"].AsVector3Array()[1];
            string mirroredId = tool.selected_guide;
            bool Assigned(Settings candidate) => KiwiSurfaceGrowth.style(data, candidate)
                .GetValueOrDefault("guide", "").AsString() == mirroredId;
            Check(mirrored["root"].AsInt32() == 2 && result.IsEqualApprox(expected) && Assigned(right) && !Assigned(left) &&
                data.groom_layers.Count == 1 && data.groom.Count == 0,
                "A mirrored guide preserves its reflected pose and assigns only the other side in an editable layer");
            session.undo();
            Check(data.guides.Count == 1 && data.groom_layers.Count == 0 && !Assigned(right),
                "Undo removes the mirrored guide and its assignments together");
            session.redo();
            Check(data.guides.Count == 2 && data.groom_layers.Count == 1 && Assigned(right) && !Assigned(left),
                "Redo restores the mirrored guide and its assignment");
        }
        finally { viewport.Free(); }
    }
}
