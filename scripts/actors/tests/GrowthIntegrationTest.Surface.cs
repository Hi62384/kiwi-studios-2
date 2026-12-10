using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class GrowthIntegrationTest
{
    private async Task ImportedSkinSeam()
    {
        // Imported meshes have separate vertex identities at UV/material
        // seams, even where their positions happen to coincide.
        using var imported = new ArrayMesh();
        for (int bone = 0; bone < 2; bone++)
        {
            using var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right, Vector3.Back };
            arrays[(int)Mesh.ArrayType.TexUV] = new[] { Vector2.Zero, Vector2.Right, Vector2.Down };
            arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2 };
            arrays[(int)Mesh.ArrayType.Bones] = Enumerable.Repeat(bone, 12).ToArray();
            arrays[(int)Mesh.ArrayType.Weights] = new float[] { 1,0,0,0, 1,0,0,0, 1,0,0,0 };
            imported.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        }
        var (mesh, weights) = SurfaceGrowthGeometry.GrowthSkinMesh(imported);
        using var skin = new Skin();
        skin.AddBind(0, Transform3D.Identity); skin.AddBind(1, Transform3D.Identity);
        var skeleton = new Skeleton3D();
        skeleton.AddBone("Left"); skeleton.AddBone("Right");
        AddChild(skeleton);
        try
        {
            skeleton.SetBonePosePosition(1, Vector3.Right * 4);
            await Frames();
            using var defaults = new SurfaceGrowthSettings();
            using var geometry = new SurfaceGrowthGeometry();
            using var data = new KiwiSurfaceGrowthData { source_points = mesh.vertices, source_weights = weights,
                source_skin = skin, settings = defaults.defaults(0) };
            for (int i = 0; i < 2; i++)
                data.roots.Add(new Settings { ["id"] = i, ["face"] = i, ["triangle"] = new Vector3I(i*3,i*3+1,i*3+2),
                    ["bary"] = Vector3.One/3, ["normal"] = Vector3.Up, ["position"] = new Vector3(1f/3,0,1f/3),
                    ["random"] = new Vector4(.5f,.5f,.5f,.5f), ["density_rank"] = 0f });
            var posed = geometry.posed_points(data, skeleton);
            var anchors = data.roots.Select(root => geometry.point_frame(data, root, posed).Origin).ToArray();
            Check(mesh.vertices.Length == 6 && weights.Count == 6 && weights[0].ContainsKey(0) &&
                weights[3].ContainsKey(1) && anchors[1].DistanceTo(anchors[0]) > 3.9f,
                "Coincident imported skin seams retain distinct bind weights and posed roots");
            using var brush = new KiwiGroomTool { tool = "Grow", radius = .15, strength = .8, through = true };
            int affected = geometry.ApplyBrush(brush, data, anchors[1], Vector3.Zero, Vector3.Up, false,
                brushPoints: posed, posedAnchors: anchors);
            Check(affected == 1 && data.pending.ContainsKey("1") && !data.pending.ContainsKey("0"),
                "A posed brush edits only the visible seam root, not the coincident rest-pose root");
            data.pending.Clear(); data.revision++;
            brush.through = false;
            brush.tool = "Comb";
            affected = geometry.ApplyBrush(brush, data, anchors[1], Vector3.Right * .1f, Vector3.Up, false,
                brushPoints: posed, posedAnchors: anchors);
            Check(affected == 1 && data.pending["1"].AsGodotDictionary().ContainsKey("direction"),
                "Posed brush direction is stored in the attached root frame");
        }
        finally { skeleton.QueueFree(); mesh.Dispose(); await Frames(); }
    }

    private void SweptGuideSegments()
    {
        // All four endpoints stay well outside the contact distance while the
        // center of the second strand crosses the fixed first strand.
        var previous = new[] { Vector3.Left, Vector3.Right, new Vector3(0,-1,-.3f), new Vector3(0,1,-.3f) };
        var points = new[] { Vector3.Left, Vector3.Right, new Vector3(0,-1,.3f), new Vector3(0,1,.3f) };
        var pins = new[] { true, true, false, false };
        var contacts = new ClothEdgeCollision(4, new[] { (0, 1), (2, 3) }, .05f);
        contacts.Project(points, previous, pins);
        Check(points[0] == previous[0] && points[1] == previous[1] &&
            (points[2].Z + points[3].Z) * .5f <= -.049f && points.All(point => point.IsFinite()),
            "Swept guide interior contacts prevent fast crossings without moving pinned roots");
    }

    private void SourceSurfaceContacts()
    {
        // A source that is not a Scene collider must still stop guide
        // segments from passing through its animated surface.
        var vertices = new[] { new Vector3(-2,0,-2), new Vector3(2,0,-2),
            new Vector3(-2,0,2), new Vector3(2,0,2) };
        using var mesh = GrowthSourceCollision.Build(vertices, new[] { 0,1,2, 1,3,2 });
        Check(mesh != null, "Complete growth source creates a bounded triangle acceleration structure");
        if (mesh == null) return;
        var pose = new Transform3D(Basis.Identity, Vector3.Up * 2);
        var previous = new[] { Vector3.Up, new Vector3(0,1.5f,0), new Vector3(.5f,1.6f,0) };
        var points = new[] { Vector3.Up * 2, new Vector3(0,1.2f,0), new Vector3(.5f,1.1f,0) };
        GrowthSourceCollision.Project(mesh, pose, points, previous, new[] { true,false,false }, new[] { 0,0,0 },
            new[] { Vector3.Up }, .03f);
        Check(points[0] == Vector3.Up * 2 && points.Skip(1).All(point => point.IsFinite() && point.Y >= 2.025f),
            "Moving source surface prevents inward guide motion while preserving pinned roots");
    }

    private async Task SurfaceGrowth()
    {
        await ImportedSkinSeam();
        SweptGuideSegments();
        SourceSurfaceContacts();
        using var session = new KiwiModelSession();
        var source = session.add("Sphere", new Settings { ["radius"] = 1.0, ["segments"] = 12, ["rings"] = 6 })!;
        session.mode = "Face";
        session.elements = new[] { 2, 3, 4 };
        Check(KiwiSurfaceGrowth.add(session, 0).Length == 0, "Hair generates on a selected face region");
        var item = session.primary()!;
        var data = item.growth!;
        Check(data.collision_indices.Length > data.surface_triangles.Count * 3,
            "Masked generation retains the entire source topology for collision and occlusion");
        Check(data.roots.Count > 0 && data.roots.All(root =>
        {
            var bary = root["bary"].AsVector3();
            return data.faces.Contains(root["face"].AsInt32()) && Math.Abs(bary.X + bary.Y + bary.Z - 1) < 0.00001;
        }), "Roots use barycentric coordinates on the selected face mask");
        using var original = ((Godot.Collections.Array)data.roots).Duplicate(true);
        bool SameRoots() => ((Godot.Collections.Array)data.roots).RecursiveEqual(original);
        var vertices = source.mesh!.vertices.ToArray();
        using var hair = KiwiSurfaceGrowth.render(data);
        Check(hair.GetSurfaceCount() > 0 && hair.SurfaceGetArrayLen(0) > data.roots.Count, "Hair uses actual tapered strand geometry in one batch");
        data.settings["length"] = 1.2;
        data.revision++;
        session.document.prepare_growth();
        Check(SameRoots(), "Length and appearance edits preserve the roots");
        data.generation_key = 0;
        session.document.prepare_growth();
        Check(SameRoots(), "Rebuilding the same seed reproduces roots exactly");
        data.settings["seed"] = 99;
        session.document.prepare_growth();
        Check(!SameRoots(), "Changing the seed changes the root distribution");
        data.settings["seed"] = 31;
        session.document.prepare_growth();
        Check(SameRoots(), "Restoring the seed restores the original roots");
        int count = data.roots.Count;
        data.settings["density"] = data.settings["density"].AsDouble() * 2;
        session.document.prepare_growth();
        Check(data.roots.Count > count, "Density changes the number of sampled roots");
        Check(source.mesh.vertices.SequenceEqual(vertices), "Growth leaves source mesh coordinates untouched");

        using var sampling = new KiwiModelSession();
        var unequal = new KiwiModelComponent { id = ActorData.new_id(), mesh = new KiwiModelMesh() };
        unequal.mesh.vertices = new[] { Vector3.Zero, Vector3.Right, Vector3.Back,
            Vector3.Right * 3, Vector3.Right * 6, new Vector3(3, 0, 3) };
        unequal.mesh.add_face(new[] { 0, 1, 2 });
        unequal.mesh.add_face(new[] { 3, 4, 5 });
        sampling.document.components.Add(unequal);
        sampling.selected.Add(unequal.id);
        KiwiSurfaceGrowth.add(sampling, 1);
        var rows = sampling.primary()!.growth!;
        double fraction = (double)rows.roots.Count(root => root["face"].AsInt32() == 1) / Math.Max(rows.roots.Count, 1);
        Check(fraction is > 0.85 and < 0.95, "Sampling weights source triangles by area");
        rows.settings["arrangement"] = 1;
        rows.settings["density"] = 5;
        rows.settings["rows"] = 3;
        sampling.document.prepare_growth();
        Check(rows.roots.Count > 0 && rows.roots.Select(root => Mathf.Snapped(root["position"].AsVector3().Z, 0.0001f))
            .Distinct().Count() <= 3, "Ordered rows project onto the selected surface");
        data.settings["type"] = 1;
        data.revision++;
        using var fur = KiwiSurfaceGrowth.render(data);
        data.settings["type"] = 2;
        data.revision++;
        using var feather = KiwiSurfaceGrowth.render(data);
        Check(feather.SurfaceGetArrayLen(0) > fur.SurfaceGetArrayLen(0), "Feathers have separate shaft and vane geometry");
        var previous = session.document.world_transform(item);
        source.transform = new Transform3D(Basis.FromEuler(new Vector3(0.2f, 0.4f, 0.1f)) * Basis.FromScale(new Vector3(2, 1, 1)),
            new Vector3(3, 2, 1));
        Check(session.document.world_transform(item) == source.transform && previous != source.transform,
            "Growth inherits the source transform");

        string path = $"user://growth_{ActorData.new_id()}.tres";
        string portable = ProjectSettings.GlobalizePath($"user://growth clipboard {ActorData.new_id()}.tres");
        try
        {
            Error saved = ResourceSaver.Save(session.document, path);
            Check(saved == Error.Ok, "Procedural growth saves inside the model resource");
            using var reopened = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var restored = reopened.components[^1].growth!;
            Check(reopened.validate().Length == 0 && restored.faces.SequenceEqual(data.faces) && restored.roots.Count == data.roots.Count &&
                restored.roots.Zip(data.roots).All(pair =>
                    pair.First["id"].AsString() == pair.Second["id"].AsString() &&
                    pair.First["bary"].AsVector3().IsEqualApprox(pair.Second["bary"].AsVector3())),
                "Reopen preserves identities, masks and barycentric coordinates");
            var runtime = reopened.instantiate_model();
            try { Check(runtime.FindChildren("*", "MeshInstance3D", owned: false).Count == 2, "A full growth component needs only one mesh instance"); }
            finally { runtime.Free(); }
            using var registry = new ActorRegistry();
            BasicActors.register_all(registry);
            using var scene = reopened.actor_scene(registry, path);
            Check(scene.actors.Count == 2 && scene.actors[^1].parent_id == source.id &&
                scene.actors[^1].get_value("model_component_data").As<KiwiModelComponent>().growth != null,
                "Instantiating into a scene preserves hierarchy and the editable growth source");
            using var copy = item.copy_component();
            copy.growth!.settings["length"] = 9;
            Check(data.settings["length"].AsDouble() != 9, "Duplicated growth settings are independent");
            using var snapshot = new KiwiClipboardSnapshot { root = portable.GetBaseDir() };
            bool captured = snapshot.capture(session.document, portable);
            using var clipboard = captured ? ResourceLoader.Load<KiwiModelDocument>(portable, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
            Check(clipboard != null && clipboard.components[^1].growth?.source_id == clipboard.components[0].id,
                "Portable clipboard snapshots retain the growth source dependency");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            DirAccess.RemoveAbsolute(portable);
        }
        data.settings["density"] = 10000000;
        data.generation_key = 0;
        Check(KiwiSurfaceGrowth.prepare(session.document, item, source).Length > 0, "Excessive density is rejected before unbounded allocation");

        using var rigging = new KiwiModelSession();
        var host = rigging.add("Cylinder", new Settings { ["height"] = 2.0, ["radius"] = 0.3, ["segments"] = 8 })!;
        var editor = KiwiRigEditor.for_session(rigging);
        var rig = editor.create("Tentacle", 3)!;
        Check(editor.bind("Smooth").Length == 0, "Native smooth skin binding supports growth sources");
        rigging.select(host.id);
        Check(KiwiSurfaceGrowth.add(rigging, 1).Length == 0, "Fur attaches to a skinned source");
        var grown = rigging.primary()!.growth!;
        var skeleton = ActorSkeletonRigRuntime.create_skeleton((Godot.Collections.Array)rig.bones);
        AddChild(skeleton);
        skeleton.SetBonePoseRotation(1, new Quaternion(Vector3.Forward, 0.6f));
        await Frames();
        var positions = KiwiSurfaceGrowth.posed_points(grown, skeleton);
        var rootData = grown.roots[0];
        var indices = rootData["triangle"].AsVector3I();
        var barycentric = rootData["bary"].AsVector3();
        var expected = positions[indices.X] * barycentric.X + positions[indices.Y] * barycentric.Y + positions[indices.Z] * barycentric.Z;
        Check(KiwiSurfaceGrowth.point_frame(grown, rootData, positions).Origin.IsEqualApprox(expected) &&
            !positions.SequenceEqual(grown.source_points), "Skinned roots follow exact barycentric attachment across bones");
        rigging.select(host.id);
        rigging.mode = "Face";
        rigging.elements = new[] { 2 };
        bool masked = KiwiSurfaceGrowth.add(rigging, 0).Length == 0;
        var roots = rigging.primary()!.growth?.roots;
        Check(masked && roots?.Count > 0 && roots.All(point => point["face"].AsInt32() == 2), "Skinned polygon masks retain the exact selected weighted triangles");
        skeleton.QueueFree();
        await Frames();
        using var benchmark = new KiwiModelSession();
        benchmark.add("Box", new Settings { ["size"] = Vector3.One * 2 });
        KiwiSurfaceGrowth.add(benchmark, 1);
        var dense = benchmark.primary()!.growth!;
        dense.settings["density"] = 180;
        dense.settings["quality"] = 0;
        benchmark.document.prepare_growth();
        ulong start = Time.GetTicksUsec();
        using var mesh = KiwiSurfaceGrowth.render(dense);
        GD.Print($"SURFACE_GROWTH_BENCH roots={dense.roots.Count} vertices={mesh.SurfaceGetArrayLen(0)} render_ms={(Time.GetTicksUsec() - start) / 1000.0:F3}");
    }
}
