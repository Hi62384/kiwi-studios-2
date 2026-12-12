using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class NaturalEnvironmentTest : Node
{
    [Export(PropertyHint.Enum, "Cave Scatter,Stability,Vines,Workspace,Spatial Index,Embedded Scatter,Background Scatter,Wind,Tree Showcase,Collision LOD,Population,Natural Source Editing,Natural Generators,Scatter Rules,Mixed Forest,Foliage Render LOD,Viewport Instance Picking,Species Visual Coverage")] public int Suite { get; set; }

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
            switch (Suite)
            {
                case 0: CaveScatter(); break;
                case 1: ScatterStability(); break;
                case 2: Vine(); break;
                case 3: await Workspace(); break;
                case 4: SpatialIndex(); break;
                case 5: await EmbeddedScatter(); await ScatterEcology(); break;
                case 6: await BackgroundScatter(); break;
                case 7: await Wind(); break;
                case 8: await TreeShowcase(); break;
                case 9: await CollisionLod(); break;
                case 10: await Population(); break;
                case 11: await NaturalSourceEditing(); break;
                case 12: NaturalGenerators(); break;
                case 13: ScatterRules(); break;
                case 14: await ForestPopulation(); break;
                case 15: await FoliageRenderLod(); await GrassRenderLod(); break;
                case 16: await ScatterPicking(); break;
                case 17: await SpeciesVisuals(); break;
                default: throw new InvalidOperationException("Unknown environment fixture.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        if (Suite == 9 || Suite >= 11)
        {
            for (int frame = 0; frame < 3; frame++)
            {
                await Frames();
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        GD.Print($"NATURAL_ENVIRONMENT suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private void CaveScatter()
    {
        using var terrain = new KiwiEnvironmentTerrain { amplitude = 0, base_height = 4 };
        terrain.prepare();
        using var cave = new KiwiTerrainCave { radius = 2, roughness = 0, radius_variation = 0 };
        cave.paths.Add(new Vector3[] { new(-6, 0, 0), new(6, 0, 0) });
        terrain.caves.Add(cave);
        using var scatter = new KiwiEnvironmentScatter
        {
            palette = new GArray { new Settings { ["source"] = "decoration.res" } },
            budget = 20, minimum_distance = .1, density = .1, slope_range = new Vector2(0, 90)
        };
        for (int domain = 1; domain <= 3; domain++)
        {
            scatter.surface_domain = domain;
            var result = scatter.generate(terrain);
            var batches = result["batches"].AsGodotDictionary();
            bool attached = result["count"].AsInt32() > 0;
            bool aligned = true;
            foreach (var batch in batches.Values)
            foreach (var transform in batch.AsGodotArray())
            {
                var pose = transform.AsTransform3D();
                attached &= Math.Abs(cave.distance(pose.Origin)) < .005;
                aligned &= domain switch
                {
                    1 => pose.Basis.Y.Y > .5f,
                    2 => pose.Basis.Y.Y < -.5f,
                    _ => Math.Abs(pose.Basis.Y.Y) < .5f
                };
            }
            Check(attached, $"Domain {domain} touches actual cave boundaries");
            Check(aligned, $"Domain {domain} aligns to the inward surface normal");
            Check(batches.RecursiveEqual(scatter.generate(terrain)["batches"].AsGodotDictionary()), $"Domain {domain} is deterministic");
        }
    }

    private void ScatterStability()
    {
        using var terrain = new KiwiEnvironmentTerrain { amplitude = 0 };
        terrain.prepare();
        using var scatter = new KiwiEnvironmentScatter
        {
            palette = new GArray { new Settings { ["source"] = "tree.tres" } },
            slope_range = new Vector2(0, 90), density = .2, minimum_distance = .5
        };
        var result = scatter.generate(terrain);
        var original = result["placements"].AsGodotDictionary();
        var id = original.Keys.First();
        scatter.overrides[id] = new Settings { ["deleted"] = true };
        var deleted = scatter.generate(terrain)["placements"].AsGodotDictionary();
        Check(!deleted.ContainsKey(id), "Per-instance deletion survives regeneration");
        int surviving = original.Count(entry => !entry.Key.Equals(id) && deleted.TryGetValue(entry.Key, out var found) &&
            found.AsGodotDictionary().RecursiveEqual(entry.Value.AsGodotDictionary()));
        Check(surviving >= result["count"].AsInt32() - 2, "Removing one candidate keeps neighboring placements stable");
        scatter.overrides.Clear();
        var pose = original[id].AsGodotDictionary()["transform"].AsTransform3D();
        pose.Origin += Vector3.Up * 3;
        scatter.overrides[id] = new Settings { ["transform"] = pose };
        Check(scatter.generate(terrain)["placements"].AsGodotDictionary()[id].AsGodotDictionary()["transform"].AsTransform3D() == pose,
            "Explicit transform override survives generation");
        scatter.overrides.Clear();
        scatter.cluster_count = 3;
        scatter.cluster_radius = 2;
        var clustered = scatter.generate(terrain);
        Check(clustered["count"].AsInt32() > 0 && clustered["batches"].AsGodotDictionary().RecursiveEqual(
            scatter.generate(terrain)["batches"].AsGodotDictionary()), "Cluster distributions are real and repeatable");
        // An explicit manual edit is persistent even when its old candidate ID
        // cannot be generated anymore (changed seed, masks or instance budget).
        using var lockedRules = (KiwiEnvironmentScatter)scatter.Duplicate(true);
        var lockedIdentity = clustered["placements"].AsGodotDictionary().Keys.First().AsString();
        var pinned = new Transform3D(Basis.FromEuler(new Vector3(.2f,.4f,.1f)),new Vector3(6,1,-5));
        Check(lockedRules.lock_instance(lockedIdentity,pinned,0),"Individual instance accepts a finite authored pose");
        lockedRules.seed = 922;
        lockedRules.density = 0;
        lockedRules.paint_regions = new GArray { new Vector3(-6,-6,.1f) };
        using var retained = lockedRules.generate(terrain);
        Check(retained["count"].AsInt32()==1 && retained["placements"].AsGodotDictionary()[lockedIdentity].AsGodotDictionary()["transform"].AsTransform3D()==pinned,
            "Locked instance survives seed, density and mask changes");
        lockedRules.palette[0].AsGodotDictionary()["weight"]=0.0;
        Check(lockedRules.generate(terrain)["count"].AsInt32()==1, "Locked instance survives zero procedural asset weight");
        lockedRules.palette[0].AsGodotDictionary()["weight"]=1.0;
        const string lockPath = "user://locked_scatter.res";
        try
        {
            var savedLock = ResourceSaver.Save(lockedRules,lockPath);
            using var reopened = ResourceLoader.Load<KiwiEnvironmentScatter>(lockPath,cacheMode:ResourceLoader.CacheMode.Ignore);
            Check(savedLock==Error.Ok && reopened.generate(terrain)["placements"].AsGodotDictionary().RecursiveEqual(retained["placements"].AsGodotDictionary()),
                "Locked scatter pose and identity survive resource save and reopen");
            using var session = new KiwiEnvironmentSession();
            var environment = session.environment()!;
            var layer = environment.add_group("Locked object");
            environment.component_settings[layer.id] = new Settings {["kind"]="scatter",["scatter"]=lockedRules};
            session.begin();
            lockedRules.overrides.Remove(lockedIdentity);
            session.commit("Unlock scatter object");
            session.undo();
            var restoredLock = session.environment()!.component_settings[layer.id].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>();
            Check(restoredLock.generate(terrain)["count"].AsInt32()==1, "Undo restores a locked instance");
            session.redo();
            var removedLock = session.environment()!.component_settings[layer.id].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>();
            Check(removedLock.generate(terrain)["count"].AsInt32()==0, "Redo removes the authored lock");
            session._undo.Clear();session._redo.Clear();
        }
        finally { DirAccess.RemoveAbsolute(lockPath); }
        const string path = "user://stable_scatter.res";
        var saved = ResourceSaver.Save(scatter, path);
        using var loaded = ResourceLoader.Load<KiwiEnvironmentScatter>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
        Check(saved == Error.Ok && loaded != null && loaded.generate(terrain)["placements"].AsGodotDictionary().RecursiveEqual(
            clustered["placements"].AsGodotDictionary()), "Candidate identities survive save and reopen");
    }

    private void Vine()
    {
        using var surface = KiwiModelPrimitives.box(new Vector3(4, 4, .2f));
        var original = surface.vertices.ToArray();
        Vector3[] path = { new(-.5f, -1, .7f), new(.2f, 0, .5f), new(.5f, 1.5f, .6f) };
        var source = new Settings { ["growth_path"] = path, ["growth_surface"] = surface, ["branches"] = 6, ["radius"] = .2 };
        var generated = KiwiNaturalGenerator.generate("Plant / Vine", source);
        var mesh = generated["mesh"].As<KiwiModelMesh>();
        var branch = generated["branches"].AsGodotArray()[0].AsGodotDictionary()["points"].AsVector3Array();
        Check(mesh != null && mesh.validate().Length == 0 && branch.All(point => Math.Abs(point.Z - .115f) < .001f),
            "Vine path projects onto the real surface triangles with clearance");
        Check(surface.vertices.SequenceEqual(original) && source["growth_path"].AsVector3Array().SequenceEqual(path),
            "Attachment preserves the source mesh and authored path");
        Check(generated["attachments"].AsGodotArray().Count != 0, "Vine generates stem and leaf attachment geometry");
        using var session = new KiwiModelSession();
        var item = session.add("Plant / Vine", source);
        const string savePath = "user://natural_vine.res";
        var saved = ResourceSaver.Save(session.document, savePath);
        using var loaded = ResourceLoader.Load<KiwiModelDocument>(savePath, cacheMode: ResourceLoader.CacheMode.Ignore);
        var restored = loaded?.components[0];
        var recreated = restored != null
            ? KiwiNaturalGenerator.generate(restored.generator, restored.parameters)["mesh"].As<KiwiModelMesh>() : null;
        Check(saved == Error.Ok && loaded != null && loaded.validate().Length == 0 && recreated != null &&
            recreated.vertices.SequenceEqual(item.mesh!.vertices), "Attached vine regenerates identically after saving");
        var invalid = KiwiNaturalGenerator.generate("Plant / Vine", new Settings { ["growth_path"] = new[] { Vector3.One, Vector3.One } });
        Check(invalid["mesh"].VariantType == Variant.Type.Nil && !string.IsNullOrWhiteSpace(invalid["error"].AsString()),
            "Collapsed paths fail safely");
    }

    private async Task Workspace()
    {
        var workspace = new KiwiEnvironmentWorkspace();
        AddChild(workspace);
        try
        {
            await Frames();
            var item = workspace.session.add("Tree / Birch", new Settings { ["seed"] = 71, ["levels"] = 1 });
            workspace.canvas.Call("frame");
            await Frames();
            Check(workspace.session.environment()!.validate().Length == 0, "Procedural sources fit the ordinary environment document");
            Check(workspace.canvas.renderer.Get("nodes").AsGodotDictionary().ContainsKey(item.id),
                "Environment renderer displays the native procedural model");
            var original = item.mesh!.vertices.ToArray();
            var material = item.surface_materials[0];
            workspace.session.action("Material only", Callable.From(() => item.surface_materials[1] = new StandardMaterial3D()));
            Check(item.mesh.vertices.SequenceEqual(original), "Material edits leave source geometry and its distribution unchanged");
            workspace.session.undo();
            Check(workspace.session.document.component(item.id)!.surface_materials[0].Equals(material), "Undo retains the authored material");
            var trees = KiwiNaturalGenerator.trees();
            Check(trees.Length == 17, "All seventeen tree families are available");
            var signatures = trees.Select(name =>
                GD.Hash(KiwiNaturalGenerator.generate("Tree / " + name, new Settings { ["levels"] = 1 })["mesh"].As<KiwiModelMesh>().vertices));
            Check(signatures.Distinct().Count() == 17, "Each family generates distinct geometry");
        }
        finally
        {
            workspace.QueueFree();
            await Frames();
        }
    }

    private async Task Frames()
    {
        for (int frame = 0; frame < 2; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private void SpatialIndex()
    {
        using var spatial = new KiwiWorldSpatialIndex();
        using var random = new RandomNumberGenerator { Seed = 1987 };
        var source = new Rect2[1000];
        for (int i = 0; i < source.Length; i++)
        {
            source[i] = new Rect2(random.RandfRange(-1000, 1000), random.RandfRange(-1000, 1000),
                random.RandfRange(1, 200), random.RandfRange(1, 200));
            spatial.add(source[i], i);
        }

        bool matches = true;
        ulong started = Time.GetTicksUsec();
        for (int i = 0; i < 100; i++)
        {
            var bounds = new Rect2(random.RandfRange(-1000, 1000), random.RandfRange(-1000, 1000), 50, 70);
            var expected = Enumerable.Range(0, source.Length).Where(index => source[index].Intersects(bounds, true));
            matches &= spatial.query(bounds).Select(value => value.AsInt32()).OrderBy(index => index).SequenceEqual(expected);
        }
        Check(matches, "All 100 indexed queries exactly match brute-force overlap checks");
        int binsBefore = spatial.bins.Count;
        spatial.add(new Rect2(-10000, -10000, 20000, 20000), "large");
        Check(spatial.bins.Count == binsBefore && spatial.query(new Rect2(-2, -2, 4, 4)).Contains("large"),
            "World-sized bounds use the bounded large-footprint list");
        Check(spatial.query(new Rect2(-10000, -10000, 20000, 20000)).Count == 1001, "Wide queries return each footprint once");
        using var edge = new KiwiWorldSpatialIndex();
        edge.add(new Rect2(-64, -64, 64, 64), "edge");
        Check(edge.query(new Rect2(0, 0, 1, 1)).Contains("edge"), "Boundary contacts reach the exact geometry check");
        GD.Print($"Compared 100 spatial queries in {(Time.GetTicksUsec() - started) / 1000.0:F1} ms across {spatial.bins.Count} bins.");
    }
}
