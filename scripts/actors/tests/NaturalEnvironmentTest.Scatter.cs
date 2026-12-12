using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class NaturalEnvironmentTest
{
    private static KiwiModelComponent ScatterLayer(KiwiEnvironmentDocument document, string name, KiwiEnvironmentScatter rules)
    {
        var layer = document.add_group(name);
        layer.parent_id = rules.terrain_id;
        document.component_settings[layer.id] = new Settings { ["kind"] = "scatter", ["scatter"] = rules };
        return layer;
    }

    private static MultiMeshInstance3D ScatterBatch(KiwiEnvironmentRuntime runtime, string id) =>
        runtime.nodes[id].As<Node3D>().GetChild<MultiMeshInstance3D>(0);

    private void ScatterEcologyKernels()
    {
        var graph=new System.Collections.Generic.Dictionary<string,string[]>
        {["a"]=new[]{"b","c"},["b"]=new[]{"c"},["c"]=Array.Empty<string>()};
        string[]? Links(string id)=>graph.TryGetValue(id,out var links)?links:null;
        Check(ScatterDependencyGraph.Valid("a",Links),"Shared companion dependencies form a valid DAG");
        graph["c"]=new[]{"a"};
        Check(!ScatterDependencyGraph.Valid("a",Links)&&!ScatterDependencyGraph.Valid("c",Links),"Multi-layer cycles are rejected from every entry point");
        var roots = new ScatterNeighbors(new[] { Vector3.Zero }, 2);
        Check(roots.RootPressure(Vector3.Zero) == 1 && roots.RootPressure(Vector3.Right) > 0 &&
            roots.RootPressure(Vector3.Right) < 1 && roots.RootPressure(Vector3.Right * 2) == 0,
            "Root competition falls off continuously and ends at the authored radius");
        var dense = new ScatterNeighbors(new[] { Vector3.Zero, Vector3.Zero }, 2);
        Check(dense.RootPressure(Vector3.Right) > roots.RootPressure(Vector3.Right) &&
            dense.RootPressure(Vector3.Zero) == 1, "Root pressure accumulates and saturates");
        var canopy = new ScatterNeighbors(new[] { Vector3.Up * 3 }, 1, Vector3.Up);
        Check(canopy.HasNearby(Vector3.Zero) && !canopy.HasNearby(Vector3.Right * 2) &&
            !canopy.HasNearby(Vector3.Up * 4), "Canopy shade affects points below, not above or outside the projected crown");
        var east = new ScatterNeighbors(new[] { Vector3.Up * 3 }, .5f, new Vector3(1, 1, 0));
        Check(east.HasNearby(Vector3.Left * 3) && !east.HasNearby(Vector3.Zero),
            "Angled sunlight displaces the canopy shade footprint");
        var grid = new ScatterPlacementGrid(1, true);
        grid.Add(Vector3.Zero);
        grid.Add(new Vector3(.8f, .8f, .8f));
        Check(grid.CanPlace(Vector3.Up * 2) && !grid.CanPlace(Vector3.One),
            "Cave spacing distinguishes elevations and retains multiple entries per cell");
        var planar = new ScatterPlacementGrid(1, false);
        planar.Add(Vector3.Zero);
        Check(!planar.CanPlace(Vector3.Up * 100), "Terrain spacing remains horizontal");
        var far = new ScatterPlacementGrid(1, false);
        far.Add(new Vector3(3e9f, 0, -3e9f));
        Check(!far.CanPlace(new Vector3(3e9f, 0, -3e9f)) && far.CanPlace(new Vector3(-3e9f, 0, 3e9f)),
            "Placement coordinates beyond 32-bit cells do not wrap");
    }

    private async Task ScatterEcology()
    {
        ScatterEcologyKernels();
        using var model = new KiwiModelDocument();
        model.components.Add(new KiwiModelComponent { title = "Plant", mesh = KiwiModelPrimitives.box(Vector3.One) });
        using var document = new KiwiEnvironmentDocument();
        using var terrain = new KiwiEnvironmentTerrain { dimensions = new Vector2(20, 20), amplitude = 0, resolution = 17 };
        string terrainId = document.add_terrain(terrain).id;
        KiwiEnvironmentScatter Rules(params float[] x) => new()
        {
            terrain_id = terrainId, palette = new GArray { new Settings { ["source"] = model } },
            region = new Rect2(-9, -9, 18, 18), minimum_distance = .2, use_anchors = true,
            anchor_points = new GArray(x.Select(value => Variant.From(new Transform3D(Basis.Identity, Vector3.Right * value))))
        };
        using var trees = Rules(-1);
        using var grass = Rules(-4, -1, 1, 4);
        using var shrubs=Rules(-4);
        var grassLayer = ScatterLayer(document, "Grass", grass);
        var treeLayer = ScatterLayer(document, "Trees", trees);
        var shrubLayer=ScatterLayer(document,"Shrubs",shrubs);
        treeLayer.transform = new Transform3D(Basis.Identity, Vector3.Right * 2);
        grass.ecology_layer = treeLayer.id;
        grass.ecology_radius = 1.25f;
        var runtime = new KiwiEnvironmentRuntime();
        AddChild(runtime);
        const string path = "user://scatter-relations.res";
        try
        {
            float[] Planted()
            {
                using var result = runtime.nodes[grassLayer.id].As<Node3D>().GetMeta("scatter_result").AsGodotDictionary();
                using var placements = result["placements"].AsGodotDictionary();
                return placements.Values.Select(value => value.AsGodotDictionary()["transform"].AsTransform3D().Origin.X).Order().ToArray();
            }
            runtime.configure(document);
            Check(Planted().SequenceEqual(new[] { -4f, -1f, 4f }),
                "A scatter layer avoids trees in a later layer and uses their composed positions");
            Settings CurrentPlacements() => runtime.nodes[grassLayer.id].As<Node3D>()
                .GetMeta("scatter_result").AsGodotDictionary()["placements"].AsGodotDictionary();
            using var avoided = CurrentPlacements().Duplicate(true);
            grass.ecology_strength = 0;
            runtime.sync();
            using var unrestricted = CurrentPlacements();
            Check(avoided.All(pair => unrestricted.TryGetValue(pair.Key, out var value) &&
                value.AsGodotDictionary().RecursiveEqual(pair.Value.AsGodotDictionary())),
                "Changing habitat influence never rerolls surviving asset choices and transforms");
            grass.ecology_strength = 1;
            grass.ecology_mode = KiwiEnvironmentScatter.RootCompetition;
            runtime.sync();
            Check(Planted().SequenceEqual(new[] { -4f, -1f, 4f }),
                "Root competition suppresses planting directly at a linked tree root");
            grass.ecology_mode = 2;
            document.sunlight["rotation"] = new Vector3(-90, 0, 0);
            runtime.sync();
            Check(Planted().SequenceEqual(new[] { 1f }), "Vertical sunlight selects the linked canopy footprint");
            grass.ecology_mode = 3;
            runtime.sync();
            Check(Planted().SequenceEqual(new[] { -4f, -1f, 4f }), "Avoiding canopy shade inverts the footprint");
            grass.ecology_mode = 0;
            grass.ecology_relations.Add(new Settings {["layer"]=shrubLayer.id,["mode"]=KiwiEnvironmentScatter.RootFacilitation,["radius"]=.75f,["strength"]=1f});
            runtime.sync();
            Check(Planted().SequenceEqual(new[]{-4f}),"Root facilitation and avoiding trees combine across two source layers");
            using var multiSession=new KiwiEnvironmentSession {document=document};
            multiSession.begin();grass.ecology_relations.Clear();multiSession.commit("Remove soil relationship");
            runtime.sync();
            Check(Planted().SequenceEqual(new[]{-4f,-1f,4f}),"Removing a companion updates the scatter");
            multiSession.undo();
            var multiDocument=multiSession.environment()!;
            runtime.configure(multiDocument);
            Check(Planted().SequenceEqual(new[]{-4f}),"Undo restores combined companion effects");
            string multiPath="user://scatter-multiple-relations.res";
            try
            {
                Check(ResourceSaver.Save(multiDocument,multiPath)==Error.Ok,"Save multiple companion relationships");
                using var multiSaved=ResourceLoader.Load<KiwiEnvironmentDocument>(multiPath,cacheMode:ResourceLoader.CacheMode.Ignore);
                runtime.configure(multiSaved);
                Check(Planted().SequenceEqual(new[]{-4f}),"Reopen multiple companion relationships and placement");
                using var multiClipboard=new KiwiEnvironmentSession {document=multiSaved};
                multiClipboard.select(grassLayer.id);
                using var selectedMulti=multiClipboard.selected_environment()!;
                using var multiDestination=new KiwiEnvironmentSession();
                string multiError=multiDestination.insert_environment(selectedMulti,Vector3.Zero);
                var pasted=multiDestination.environment()!;
                var dependent=pasted.component_settings.Values.Select(value=>value.AsGodotDictionary())
                    .Select(value=>value.GetValueOrDefault("scatter",default).AsGodotObject() as KiwiEnvironmentScatter)
                    .FirstOrDefault(value=>value?.ecology_relations.Count>0);
                Check(multiError.Length==0&&dependent!=null&&dependent.Dependencies().Length==2&&
                    dependent.Dependencies().All(key=>key!=treeLayer.id&&key!=shrubLayer.id&&pasted.component(key)!=null),
                    "Copying a dependent layer remaps every companion dependency");
                multiClipboard.select(shrubLayer.id);multiClipboard.delete_selected();
                var deleted=multiClipboard.environment()!.component_settings[grassLayer.id].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>();
                Check(deleted.ecology_relations.Count==0&&deleted.ecology_layer==treeLayer.id,"Deleting a source clears only its companion relationship");
            }
            finally{DirAccess.RemoveAbsolute(multiPath);}
            // Return to the original document for the existing single-layer
            // history and asynchronous publication fixture.
            grass.ecology_relations.Clear();
            runtime.configure(document);
            using var session = new KiwiEnvironmentSession { document = document };
            session.begin();
            grass.ecology_mode = 1;
            session.commit("Prefer trees");
            runtime.sync();
            Check(Planted().SequenceEqual(new[] { 1f }), "The companion rule keeps candidates inside the radius");
            session.undo();
            runtime.configure(session.environment()!);
            Check(Planted().SequenceEqual(new[] { -4f, -1f, 4f }), "Undo regenerates the original layer placement");
            session.redo();
            var edited = session.environment()!;
            edited.component(treeLayer.id)!.transform = new Transform3D(Basis.Identity, Vector3.Left * 2);
            runtime.configure(edited);
            Check(Planted().SequenceEqual(new[] { -4f }), "Moving the referenced layer invalidates the dependent scatter cache");
            bool saved = ResourceSaver.Save(edited, path) == Error.Ok;
            using var restored = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            runtime.configure(restored);
            Check(saved && Planted().SequenceEqual(new[] { -4f }), "A saved environment reopens with the same companion placement");
            using var clipboard = new KiwiEnvironmentSession { document = restored };
            clipboard.select(grassLayer.id);
            using var selected = clipboard.selected_environment() ?? throw new InvalidOperationException("Could not copy the scatter layer.");
            using var destination = new KiwiEnvironmentSession { document = new KiwiEnvironmentDocument() };
            string error = destination.insert_environment(selected, Vector3.Zero);
            var copy = destination.environment()!;
            var settings = copy.component_settings.Values.Select(value => value.AsGodotDictionary()).ToArray();
            var linked = settings.Select(value => value.TryGetValue("scatter", out var raw) ? raw.As<KiwiEnvironmentScatter>() : null)
                .FirstOrDefault(value => value is { ecology_layer.Length: > 0 });
            Check(error.Length == 0 && linked != null && linked.ecology_layer != treeLayer.id && copy.component(linked.ecology_layer) != null,
                "Copying a scatter layer includes and remaps its companion dependency");

            using var treeSettings = restored.component_settings[treeLayer.id].AsGodotDictionary();
            var wooded = treeSettings["scatter"].As<KiwiEnvironmentScatter>();
            wooded.use_anchors = false;
            wooded.budget = 1200;
            wooded.density = 6;
            runtime.progressive = true;
            runtime.sync();
            Check(runtime.scatter_jobs.Count == 1 && Planted().SequenceEqual(new[] { -4f }),
                "The dependent layer holds its last complete result while the reference worker runs");
            ulong deadline = Time.GetTicksMsec() + 20000;
            while (runtime.scatter_jobs.Count > 0 && Time.GetTicksMsec() < deadline) await Frames();
            Check(runtime.scatter_jobs.Count == 0 && Planted().SequenceEqual(new[] { -4f, -1f, 1f, 4f }),
                "Publishing the completed source automatically refreshes the dependent layer");

            var restoredTerrain = (KiwiEnvironmentTerrain)restored.terrain(terrainId)!;
            int resolution = restoredTerrain.resolution;
            restoredTerrain.edits = Enumerable.Range(0, resolution * resolution)
                .Select(index => index % resolution == resolution / 2 ? 5f : 0f).ToArray();
            restoredTerrain.revision++;
            using var grassSettings = restored.component_settings[grassLayer.id].AsGodotDictionary();
            var sensitive = grassSettings["scatter"].As<KiwiEnvironmentScatter>();
            sensitive.ecology_layer = "";
            sensitive.sunlight_range = new Vector2(.2f, 1);
            sensitive.anchor_points = new GArray { new Transform3D(Basis.Identity, Vector3.Left * 4), new Transform3D(Basis.Identity, Vector3.Right * 4) };
            runtime.progressive = false;
            restored.sunlight["rotation"] = new Vector3(-22, 90, 0);
            runtime.sync();
            bool east = Planted().SequenceEqual(new[] { 4f });
            restored.sunlight["rotation"] = new Vector3(-22, -90, 0);
            runtime.sync();
            Check(east && Planted().SequenceEqual(new[] { -4f }), "Terrain relief casts habitat shade and changing the authored sun invalidates the scatter cache");
            sensitive.sunlight_range=new Vector2(0,1);
            sensitive.palette[0].AsGodotDictionary()["habitat"]=new Settings{["sunlight"]=new Vector2(.2f,1)};
            runtime.sync();
            bool west=Planted().SequenceEqual(new[]{-4f});
            restored.sunlight["rotation"]=new Vector3(-22,90,0);
            runtime.sync();
            Check(west&&Planted().SequenceEqual(new[]{4f}),"Species sunlight independently invalidates scatter when authored sunlight moves");
        }
        finally
        {
            runtime.QueueFree();
            await Frames();
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task EmbeddedScatter()
    {
        using var model = new KiwiModelDocument();
        var item = new KiwiModelComponent { id = "inline-box", title = "Embedded tree stand-in", mesh = KiwiModelPrimitives.box(Vector3.One) };
        var shader = new Shader
        {
            Code = "shader_type spatial; uniform float strength=0.5; void vertex(){VERTEX.x += sin(TIME)*strength;}"
        };
        var authored = new ShaderMaterial { Shader = shader };
        item.surface_materials.Add(authored);
        model.components.Add(item);
        var loaded = KiwiEnvironmentAssets.load_scatter_parts(model);
        Check(loaded["error"].AsString().Length == 0 && loaded["parts"].AsGodotArray().Count == 1 &&
            KiwiEnvironmentAssets.load_scatter_parts(model)["key"].Equals(loaded["key"]),
            "Embedded models reuse cached meshes without temporary files");
        using var document = new KiwiEnvironmentDocument();
        using var terrain = new KiwiEnvironmentTerrain { dimensions = new Vector2(8, 8), resolution = 17 };
        string ground = document.add_terrain(terrain).id;
        using var rules = new KiwiEnvironmentScatter
        {
            terrain_id = ground, palette = new GArray { new Settings { ["source"] = model, ["weight"] = 1.0 } },
            region = new Rect2(-3, -3, 6, 6), density = .2, budget = 6
        };
        string layer = ScatterLayer(document, "Embedded scatter", rules).id;
        var first = new KiwiEnvironmentRuntime { preview_time = .5 };
        var second = new KiwiEnvironmentRuntime { preview_time = 1.5 };
        AddChild(first);
        AddChild(second);
        const string path = "user://embedded_scatter.res";
        try
        {
            first.configure(document);
            second.configure(document);
            var a = ScatterBatch(first, layer);
            var b = ScatterBatch(second, layer);
            Check(a.Multimesh.InstanceCount == 6 && document.validate().Length == 0, "MultiMesh renders embedded model palettes");
            var one = (ShaderMaterial)a.Multimesh.Mesh.SurfaceGetMaterial(0);
            var two = (ShaderMaterial)b.Multimesh.Mesh.SurfaceGetMaterial(0);
            string uniform = one.GetMeta("kiwi_time_uniform", "").AsString();
            bool Near(ShaderMaterial material, string parameter, double expected) =>
                Math.Abs(material.GetShaderParameter(parameter).AsDouble() - expected) < .001;
            Check(one != two && uniform.Length > 0 && Near(one, uniform, .5) && Near(two, uniform, 1.5),
                "Separate environments have independent scatter material clocks");
            KiwiEnvironmentAssets.clear_caches();
            authored.SetShaderParameter("strength", .8);
            KiwiNaturalRender.time(first, .75);
            Check(Near(one, "strength", .8) && Near(one, uniform, .75) && Near(two, uniform, 1.5),
                "Authored values survive cache eviction while runtime clocks stay isolated");
            var saved = ResourceSaver.Save(document, path);
            using var reopened = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var restored = reopened.component_settings[layer].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>();
            var embedded = restored.palette[0].AsGodotDictionary()["source"];
            Check(saved == Error.Ok && embedded.AsGodotObject() is KiwiModelDocument &&
                KiwiEnvironmentAssets.load_scatter_parts(embedded)["parts"].AsGodotArray().Count == 1,
                "Save and reopen preserves self-contained models");
            using var session = new KiwiEnvironmentSession { document = reopened };
            var generated = restored.generate(reopened.terrain(ground))["placements"].AsGodotDictionary();
            string identity = generated.Keys.First().AsString();
            string error = session.promote_scatter(layer, identity, generated[identity].AsGodotDictionary());
            Check(error.Length == 0 && session.primary() != null && restored.overrides[identity].AsGodotDictionary()["deleted"].AsBool(),
                "Promoting an embedded instance creates normal native components");
            session.undo();
            var reverted = session.environment()!.component_settings[layer].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>();
            Check(reverted.overrides.Count == 0, "Promotion is one undoable operation");
        }
        finally
        {
            first.QueueFree();
            second.QueueFree();
            await Frames();
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task BackgroundScatter()
    {
        using var model = new KiwiModelSession();
        model.add("Box");
        const string path = "user://environment-async-tree.tres";
        if (ResourceSaver.Save(model.document, path) != Error.Ok) throw new InvalidOperationException("Fixture model save failed.");
        using var document = new KiwiEnvironmentDocument();
        using var other = new KiwiEnvironmentDocument();
        string terrain = document.add_terrain().id;
        using var rules = new KiwiEnvironmentScatter
        {
            terrain_id = terrain, palette = new GArray { new Settings { ["source"] = path, ["weight"] = 1.0 } },
            region = new Rect2(-15, -15, 30, 30), density = 5, minimum_distance = .3, budget = 2000
        };
        string layer = ScatterLayer(document, "Forest", rules).id;
        var runtime = new KiwiEnvironmentRuntime { progressive = true };
        AddChild(runtime);
        try
        {
            runtime.configure(document);
            Check(runtime.scatter_jobs.Count == 1 && runtime.instances == 0, "Large scatter starts a worker without publishing partial instances");
            async Task Drain()
            {
                ulong deadline = Time.GetTicksMsec() + 20000;
                while (runtime.scatter_jobs.Count > 0 && Time.GetTicksMsec() < deadline)
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                Check(runtime.scatter_jobs.Count == 0, "Scatter worker finishes within the bounded test window");
            }
            await Drain();
            Check(runtime.instances == 2000 && runtime.nodes[layer].As<Node3D>().GetChildCount() == 1,
                "The completed worker publishes the full native batch");
            var expected = rules.generate(document.terrain(terrain))["batches"].AsGodotDictionary()[0].AsGodotArray();
            Check(ScatterBatch(runtime, layer).Multimesh.GetInstanceTransform(0).IsEqualApprox(expected[0].AsTransform3D()),
                "The worker reproduces deterministic synchronous placement");

            rules.seed = 99;
            runtime.sync();
            runtime.cancel_scatter_generation();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(runtime.scatter_jobs.Count == 0 && runtime.instances == 2000, "Cancellation retains the last completed preview");
            rules.seed = 100;
            runtime.sync();
            other.add_terrain();
            runtime.configure(other);
            await Drain();
            Check(!runtime.nodes.ContainsKey(layer) && runtime.instances == 0, "Old workers cannot add instances after switching documents");
        }
        finally
        {
            runtime.QueueFree();
            await Frames();
            model._undo.Clear();
            model._redo.Clear();
            DirAccess.RemoveAbsolute(path);
        }
    }
}
