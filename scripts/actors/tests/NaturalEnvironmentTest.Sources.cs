using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class NaturalEnvironmentTest
{
    private async Task NaturalSourceEditing()
    {
        var workspace = new KiwiModelWorkspace();
        AddChild(workspace);
        const string path = "user://async_natural.res";
        try
        {
            await Frames();
            var session = workspace.session;
            var source = session.add("Tree / Oak", new Settings { ["levels"] = 1 })!;
            string id = source.id;
            KiwiModelComponent Current() => session.document.component(id)!;
            var original = (Vector3[])source.mesh!.vertices.Clone();
            int history = session._undo.Count;
            async Task WaitForSource()
            {
                for (int frame = 0; frame < 600; frame++)
                {
                    if (workspace.GetMeta("natural_edit", new Settings()).AsGodotDictionary().Count == 0) return;
                    await Frames();
                }
                throw new TimeoutException("Natural source job failed to settle.");
            }

            NaturalEdit.request(workspace, id, "height", 10, false);
            NaturalEdit.request(workspace, id, "height", 12, false);
            Check(source.parameters["height"].AsDouble() == 6 && source.mesh.vertices.SequenceEqual(original),
                "Pending workers leave the live geometry intact");
            NaturalEdit.finish(workspace);
            await WaitForSource();
            Check(Current().parameters["height"].AsDouble() == 12 && session._undo.Count == history + 1,
                "Latest superseding result commits a single gesture");
            session.undo();
            Check(Current().mesh!.vertices.SequenceEqual(original), "Undo restores exactly the previous geometry");
            session.redo();
            Check(Current().parameters["height"].AsDouble() == 12, "Redo restores exact source parameters");
            var before = (Vector3[])Current().mesh!.vertices.Clone();
            NaturalEdit.request(workspace, id, "seed", 93, false);
            NaturalEdit.cancel(workspace);
            for (int frame = 0; frame < 20; frame++) await Frames();
            Check(Current().mesh!.vertices.SequenceEqual(before), "Cancelled workers cannot install late geometry");
            NaturalEdit.request(workspace, id, "seed", 94, true);
            session.undo();
            await WaitForSource();
            Check(Current().parameters["height"].AsDouble() == 12, "Undo cancels the pending job without stepping back another action");

            using var job = new NaturalGenerationJob();
            job.cancel();
            job.start("Tree / Oak", new Settings());
            for (int frame = 0; !job.complete() && frame < 600; frame++) await Frames();
            using var cancelled = job.collect();
            Check(cancelled.TryGetValue("cancelled", out Variant stopped) && stopped.AsBool() &&
                cancelled["mesh"].VariantType == Variant.Type.Nil, "Cancelled generation returns no partial mesh");
            session.dirty = false;
            NaturalEdit.request(workspace, id, "seed", 95, false);
            NaturalEdit.cancel(workspace);
            Check(!session.dirty, "Cancellation preserves the prior saved status");
            session.document.workspace_state["natural_folds"] = new Settings { ["preserved"] = true };
            NaturalEdit.request(workspace, id, "height", 11, true);
            Variant saved = workspace.save_to(path);
            if (saved.VariantType == Variant.Type.Signal)
            {
                var signal = saved.AsSignal();
                var result = await ToSignal(signal.Owner, signal.Name);
                saved = result[0];
            }
            using var loaded = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved.AsInt32() == (int)Error.Ok && loaded?.component(id)?.parameters["height"].AsDouble() == 11,
                "Save waits for the latest source result");
            Check(loaded?.workspace_state["natural_folds"].AsGodotDictionary()["preserved"].AsBool() == true,
                "Save preserves inspector folds");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            workspace.session._undo.Clear();
            workspace.session._redo.Clear();
            workspace.QueueFree();
            await Frames();
        }
    }

    private void NaturalGenerators()
    {
        using var kinds = KiwiNaturalGenerator.kinds();
        foreach (Variant entry in kinds)
        {
            string kind = entry.AsString();
            using var first = KiwiNaturalGenerator.generate(kind, new Settings());
            using var second = KiwiNaturalGenerator.generate(kind, new Settings());
            var a = first["mesh"].As<KiwiModelMesh>();
            var b = second["mesh"].As<KiwiModelMesh>();
            Check(a.validate().Length == 0 && a.faces.Count > 0, $"{kind} has valid editable topology");
            Check(a.vertices.SequenceEqual(b.vertices) && a.faces.Count == b.faces.Count &&
                a.faces.Zip(b.faces).All(pair => pair.First.SequenceEqual(pair.Second)), $"{kind} regenerates deterministically");
            if (!kind.StartsWith("Tree", StringComparison.Ordinal)) continue;
            var branches = first["branches"].AsGodotArray().Select(value => value.AsGodotDictionary())
                .ToDictionary(row => row["id"].AsString(), row => row["points"].AsVector3Array());
            Check(first["attachments"].AsGodotArray().Select(value => value.AsGodotDictionary()).All(leaf =>
                branches.TryGetValue(leaf["branch"].AsString(), out Vector3[]? points) && points.Contains(leaf["position"].AsVector3())),
                $"{kind} leaves are attached to actual twig points");
        }
        using var flower=KiwiNaturalGenerator.generate("Plant / Flower",new Settings{["branches"]=1,["petal_count"]=5});
        using var manyPetals=KiwiNaturalGenerator.generate("Plant / Flower",new Settings{["branches"]=1,["petal_count"]=12,["petal_size"]=1.7,["petal_curvature"]=-1});
        Check(manyPetals["mesh"].As<KiwiModelMesh>().faces.Count>flower["mesh"].As<KiwiModelMesh>().faces.Count&&manyPetals["mesh"].As<KiwiModelMesh>().validate().Length==0,"Flower petal count, size and curvature produce editable geometry");
        var blossomMesh=manyPetals["mesh"].As<KiwiModelMesh>();
        Check(new[]{0,1,2,3}.All(slot=>blossomMesh.materials.Contains(slot)),"Flower stem, leaves, petals, buds and center use editable material slots");
        using var narrow=KiwiNaturalGenerator.generate("Plant / Flower",new Settings{["branches"]=1,["petal_width"]=.2,["bud_count"]=0,["stem_curve"]=0.0});
        using var broad=KiwiNaturalGenerator.generate("Plant / Flower",new Settings{["branches"]=1,["petal_width"]=1.1,["bud_count"]=3,["stem_curve"]=.8});
        Check(broad["mesh"].As<KiwiModelMesh>().faces.Count>narrow["mesh"].As<KiwiModelMesh>().faces.Count&&!broad["mesh"].As<KiwiModelMesh>().vertices.SequenceEqual(narrow["mesh"].As<KiwiModelMesh>().vertices),"Flower controls alter real blossom and stem geometry");
        using var fallenTree=KiwiNaturalGenerator.generate("Prop / Fallen tree",new Settings());
        var fallenPoints=fallenTree["mesh"].As<KiwiModelMesh>().vertices;
        Check(fallenTree["branches"].AsGodotArray().Count>1&&fallenPoints.Min(v=>v.Y)>=-.0001f&&fallenPoints.Max(v=>v.X)-fallenPoints.Min(v=>v.X)>fallenPoints.Max(v=>v.Y),"Fallen tree keeps real branches and rests on its lowest geometry");
        using var litter=KiwiNaturalGenerator.generate("Prop / Leaf litter",new Settings{["branches"]=5});
        using var moreLitter=KiwiNaturalGenerator.generate("Prop / Leaf litter",new Settings{["branches"]=12});
        Check(moreLitter["mesh"].As<KiwiModelMesh>().faces.Count>litter["mesh"].As<KiwiModelMesh>().faces.Count,"Leaf litter exposes deterministic coverage geometry");
        using var shortGrass=KiwiNaturalGenerator.generate("Plant / Grass",new Settings{["branches"]=24,["grass_style"]=1});
        using var tallGrass=KiwiNaturalGenerator.generate("Plant / Grass",new Settings{["branches"]=24,["grass_style"]=2,["blade_width"]=1.5});
        Check(shortGrass["mesh"].As<KiwiModelMesh>().vertices.Length==24*14&&tallGrass["mesh"].As<KiwiModelMesh>().vertices.Max(v=>v.Y)>shortGrass["mesh"].As<KiwiModelMesh>().vertices.Max(v=>v.Y)*2,"Dense grass presets create actual short and tall blades");
        using var denseBush=KiwiNaturalGenerator.generate("Plant / Bush",new Settings{["shrub_style"]=2});
        using var sparseBush=KiwiNaturalGenerator.generate("Plant / Bush",new Settings{["shrub_style"]=4});
        Check(denseBush["mesh"].As<KiwiModelMesh>().vertices.Length>sparseBush["mesh"].As<KiwiModelMesh>().vertices.Length,"Shrub styles change real canopy density");
        using var crystal=KiwiNaturalGenerator.generate("Rock / Crystal",new Settings{["crystal_count"]=1});
        using var crystals=KiwiNaturalGenerator.generate("Rock / Crystal",new Settings{["crystal_count"]=5});
        Check(crystals["mesh"].As<KiwiModelMesh>().validate().Length==0&&crystals["mesh"].As<KiwiModelMesh>().vertices.Length>crystal["mesh"].As<KiwiModelMesh>().vertices.Length,"Crystal count creates closed faceted mineral geometry");
        using var smoothRock=KiwiNaturalGenerator.generate("Rock / Granite",new Settings());
        using var faultRock=KiwiNaturalGenerator.generate("Rock / Granite",new Settings{["angularity"]=.8,["fracture_count"]=4,["fracture_depth"]=.3,["layering"]=.4});
        Check(faultRock["mesh"].As<KiwiModelMesh>().validate().Length==0&&!faultRock["mesh"].As<KiwiModelMesh>().vertices.SequenceEqual(smoothRock["mesh"].As<KiwiModelMesh>().vertices),"Rock angularity, geological layering and fault depth deform real geometry");
        using var leafSettings = new Settings { ["levels"] = 0, ["branches"] = 2, ["foliage"] = .5 };
        using var baseLeaves = KiwiNaturalGenerator.generate("Tree / Birch", leafSettings);
        leafSettings["leaf_shape"] = 2;
        leafSettings["leaf_width"] = .7;
        leafSettings["leaf_curvature"] = -1.2;
        leafSettings["leaf_tip_bias"] = 1.0;
        using var customLeaves = KiwiNaturalGenerator.generate("Tree / Birch", leafSettings);
        var customMesh = customLeaves["mesh"].As<KiwiModelMesh>();
        Check(customMesh.validate().Length == 0 && customMesh.faces.Count < baseLeaves["mesh"].As<KiwiModelMesh>().faces.Count,
            "Needle profiles replace broad leaf geometry without invalid topology");
        var attachments = customLeaves["attachments"].AsGodotArray();
        Check(attachments.Count == baseLeaves["attachments"].AsGodotArray().Count &&
            attachments.All(leaf => leaf.AsGodotDictionary()["t"].AsDouble() == 1),
            "Tip concentration redistributes leaves to branch tips without altering density");
        using var crownSettings = new Settings { ["levels"] = 0, ["branches"] = 4, ["foliage"] = .25 };
        using var mature = KiwiNaturalGenerator.generate("Tree / Oak", crownSettings);
        crownSettings["crown_width"] = 1.8;
        crownSettings["crown_shape"] = 5;
        crownSettings["crown_asymmetry"] = .4;
        using var crown = KiwiNaturalGenerator.generate("Tree / Oak", crownSettings);
        using var crownAgain = KiwiNaturalGenerator.generate("Tree / Oak", crownSettings);
        var matureMesh = mature["mesh"].As<KiwiModelMesh>();
        var crownMesh = crown["mesh"].As<KiwiModelMesh>();
        Check(crownMesh.validate().Length == 0 && !matureMesh.vertices.SequenceEqual(crownMesh.vertices) &&
            crownMesh.vertices.SequenceEqual(crownAgain["mesh"].As<KiwiModelMesh>().vertices),
            "Crown shape, width and asymmetry change connected morphology deterministically");
        crownSettings["leaf_shape"] = 6;
        using var compound = KiwiNaturalGenerator.generate("Tree / Oak", crownSettings);
        Check(compound["mesh"].As<KiwiModelMesh>().validate().Length == 0 &&
            compound["mesh"].As<KiwiModelMesh>().vertices.Length > crownMesh.vertices.Length &&
            compound["attachments"].AsGodotArray().Count == crown["attachments"].AsGodotArray().Count,
            "Pinnate foliage adds rachis and paired leaflets at the same branch attachments");
        crownSettings["growth_stage"] = 1;
        using var sapling = KiwiNaturalGenerator.generate("Tree / Oak", crownSettings);
        var saplingTrunk = sapling["branches"].AsGodotArray()[0].AsGodotDictionary()["points"].AsVector3Array();
        var matureTrunk = mature["branches"].AsGodotArray()[0].AsGodotDictionary()["points"].AsVector3Array();
        Check(saplingTrunk[^1].Y < matureTrunk[^1].Y * .5f &&
            sapling["branches"].AsGodotArray().Count < mature["branches"].AsGodotArray().Count &&
            sapling["settings"].AsGodotDictionary()["height"].AsDouble() == 6,
            "Sapling morphology changes branch count and trunk without baking multipliers into authored settings");
        crownSettings["growth_stage"] = 4;
        using var dead = KiwiNaturalGenerator.generate("Tree / Oak", crownSettings);
        Check(dead["attachments"].AsGodotArray().Count == 0 && dead["mesh"].As<KiwiModelMesh>().validate().Length == 0,
            "Dead growth stage retains wood but removes foliage");
        using var invalidSource = KiwiNaturalGenerator.generate("Tree / Oak", new Settings { ["crown_width"] = double.NaN });
        Check(invalidSource["mesh"].VariantType == Variant.Type.Nil &&
            invalidSource["error"].AsString().Length > 0, "Nonfinite source controls fail without producing broken geometry");

        using var barePalm = KiwiNaturalGenerator.generate("Tree / Palm", new Settings { ["foliage"] = 0.0 });
        using var densePalm = KiwiNaturalGenerator.generate("Tree / Palm", new Settings { ["foliage"] = 2.0 });
        Check(barePalm["attachments"].AsGodotArray().Count == 0 && densePalm["attachments"].AsGodotArray().Count == 280,
            "Palm density controls the actual number of attached leaflets");
        using var session = new KiwiModelSession();
        var item = session.add("Tree / Oak", new Settings { ["seed"] = 42, ["branches"] = 4, ["levels"] = 1 })!;
        string id = item.id;
        var original = (Vector3[])item.mesh!.vertices.Clone();
        Check(item.surface_materials.Count == 3, "Natural sources use native material slots");
        session.action("Regenerate source", Callable.From(() =>
        {
            item.parameters["seed"] = 43;
            item.mesh = KiwiNaturalGenerator.generate(item.generator, item.parameters)["mesh"].As<KiwiModelMesh>();
        }));
        Check(!item.mesh.vertices.SequenceEqual(original), "Seed changes geometry");
        session.undo();
        var previous = session.document.component(id)!;
        Check(previous.mesh!.vertices.SequenceEqual(original) && previous.parameters["seed"].AsInt32() == 42,
            "Undo restores source and mesh");
        session.redo();
        Check(session.document.component(id)!.parameters["seed"].AsInt32() == 43, "Redo restores procedural settings");
        const string path = "user://natural_generator_test.res";
        try
        {
            Check(ResourceSaver.Save(session.document, path) == Error.Ok, "Natural source saves to a regular model resource");
            using var loaded = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded?.validate().Length == 0 && loaded.component(id)?.generator == "Tree / Oak", "Source and geometry survive reopening");
            var node = loaded!.instantiate_model();
            Check(node.GetChildCount() > 0, "Normal model renderer instantiates natural geometry");
            node.Free();
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            session._undo.Clear();
            session._redo.Clear();
        }

        using var baseline = KiwiNaturalGenerator.generate("Tree / Oak", new Settings());
        using var pruned = KiwiNaturalGenerator.generate("Tree / Oak",
            new Settings { ["branch_overrides"] = new Settings { ["b0"] = new Settings { ["pruned"] = true } } });
        var branchesBefore = baseline["branches"].AsGodotArray().Select(value => value.AsGodotDictionary()).ToArray();
        var pointsBefore = branchesBefore.ToDictionary(row => row["id"].AsString(), row => row["points"].AsVector3Array());
        var pointsAfter = pruned["branches"].AsGodotArray().Select(value => value.AsGodotDictionary())
            .ToDictionary(row => row["id"].AsString(), row => row["points"].AsVector3Array());
        Check(!pointsAfter.ContainsKey("b0") && pointsAfter.ContainsKey("b1") &&
            pointsAfter.All(row => pointsBefore.TryGetValue(row.Key, out Vector3[]? old) && row.Value.SequenceEqual(old)),
            "Pruning preserves surviving branch identity and geometry");
        Check(branchesBefore.Count(row => row.TryGetValue("joined", out Variant joined) && joined.AsBool()) == branchesBefore.Length - 1,
            "Every limb has a stitched parent-surface junction");
        var mesh = baseline["mesh"].As<KiwiModelMesh>();
        using var wood = new KiwiModelMesh { vertices = mesh.vertices };
        for (int index = 0; index < mesh.faces.Count; index++)
            if (mesh.materials[index] == 0) wood.add_face(mesh.faces[index], mesh.uv[index]);
        Check(wood.edges().All(edge => edge["faces"].AsInt32Array().Length == 2), "Wood joints remain closed and manifold");
    }

    private void SpeciesGroundHabitat(KiwiEnvironmentTerrain ground)
    {
        using var scatter=new KiwiEnvironmentScatter
        {
            palette=new GArray{new Settings{["source"]="base.tres",["habitat"]=new Settings{["ground_coverage"]=new Vector2(0,.25f),["sunlight"]=new Vector2(.8f,1),["roughness"]=new Vector2(0,1)}},
                new Settings{["source"]="painted.tres",["habitat"]=new Settings{["ground_coverage"]=new Vector2(.75f,1),["sunlight"]=new Vector2(.8f,1)}}},
            use_anchors=true,anchor_ids=new[]{"base","painted"},anchor_points=new GArray{new Transform3D(Basis.Identity,Vector3.Left*4),new Transform3D(Basis.Identity,Vector3.Right*4)},
            minimum_distance=.1,slope_range=new Vector2(0,90)
        };
        using var result=scatter.generate(ground);
        using var placed=result["placements"].AsGodotDictionary();
        Check(placed.Count==2&&placed["base"].AsGodotDictionary()["palette"].AsInt32()==0&&placed["painted"].AsGodotDictionary()["palette"].AsInt32()==1,
            "Species choose distinct ground coverage, direct-light and roughness habitats");
        using var operations=new EnvironmentScatterOperations();using var cancellation=new Settings();
        using var shaded=operations.Generate(scatter,ground,cancellation,null,Vector3.Zero);
        Check(shaded["count"].AsInt32()==0,"Species direct-light range excludes shade independently of layer range");
        using var sampler=new EnvironmentTerrainSampler(ground);
        Check(sampler.Roughness(Vector2.Left*4)<.01f,"Flat terrain has negligible roughness");
        using var profile=new Settings{["roughness"]=new Vector2(25,180)};
        var habitat=new ScatterSpeciesHabitat(profile);
        var sample=new ScatterHabitatSample(20,.5f,0,0,0,40,null,Roughness:0);
        Check(habitat.Score(sample)==0&&habitat.Score(sample with {Roughness=40})==1,
            "Roughness is distinct from slope and participates in species suitability");
    }

    private void SpeciesHabitatRules(KiwiEnvironmentTerrain terrain)
    {
        using var first=new Settings {["enabled"]=true,["elevation"]=new Vector2(-1,1),["biome_ids"]=new[]{"forest"}};
        using var second=new Settings {["enabled"]=true,["elevation"]=new Vector2(4,6),["offset"]=-.25f,["alignment"]=0f};
        var profile=new ScatterSpeciesHabitat(first);
        var mixed=new System.Collections.Generic.Dictionary<string,double>{{"forest",.4},{"desert",.6}};
        var sample=new ScatterHabitatSample(20,.8f,10,0,0,0,mixed);
        Check(Math.Abs(profile.Score(sample)-.4)<1e-6,"Species scores follow blended biome weights");
        first["biome_ids"]=Array.Empty<string>();first["feather"]=.2f;first["growth"]=1f;
        profile=new ScatterSpeciesHabitat(first);
        Check(profile.Score(sample with {Elevation=6})>0&&profile.Score(sample with {Elevation=6})<1&&
            profile.Score(sample with {Elevation=20})==0,"Species range feathering creates a finite smooth habitat transition");
        Check(profile.GrowthScale(sample with {Humidity=.9f}).Y>profile.GrowthScale(sample with {Humidity=.1f}).Y,
            "Growth response produces environmentally different proportions");
        first["feather"]=0f;first["growth"]=0f;
        terrain.edits=Enumerable.Range(0,17*17).Select(i=>i%17>=8?5f:0f).ToArray();terrain.revision++;
        using var species=new KiwiEnvironmentScatter
        {
            palette=new GArray {new Settings {["source"]="lowland.tres",["habitat"]=first},new Settings {["source"]="alpine.tres",["habitat"]=second}},
            use_anchors=true,anchor_points=new GArray {new Transform3D(Basis.Identity,Vector3.Left*4),new Transform3D(Basis.Identity,Vector3.Right*4)},
            scale_range=Vector2.One,slope_range=new Vector2(0,90)
        };
        using var result=species.generate(terrain);
        using var batches=result["batches"].AsGodotDictionary();
        bool valid=batches.Count==2&&batches.TryGetValue(0,out var low)&&batches.TryGetValue(1,out var high);
        Check(valid&&Math.Abs(batches[0].AsGodotArray()[0].AsTransform3D().Origin.Y)<.001f&&
            Math.Abs(batches[1].AsGodotArray()[0].AsTransform3D().Origin.Y-4.75f)<.001f,
            "Mixed species select correct elevation habitats and apply per-asset burial");
        const string path="user://species_habitat.res";
        try
        {
            var saved=ResourceSaver.Save(species,path);
            using var reopened=ResourceLoader.Load<KiwiEnvironmentScatter>(path,cacheMode:ResourceLoader.CacheMode.Ignore);
            Check(saved==Error.Ok&&reopened.generate(terrain)["batches"].AsGodotDictionary().RecursiveEqual(batches),
                "Per-species habitat, asset choice and placement survive resource reopen");
        }
        finally{DirAccess.RemoveAbsolute(path);}
    }

    private void DensityBrushRules(KiwiEnvironmentTerrain ground)
    {
        using var scatter=new KiwiEnvironmentScatter
        {
            palette=new GArray{new Settings{["source"]="tree.tres"},new Settings{["source"]="grass.tres"}},
            use_anchors=true,anchor_ids=new[]{"left","center","right"},minimum_distance=.1,slope_range=new Vector2(0,90),
            anchor_points=new GArray{new Transform3D(Basis.Identity,Vector3.Left*4),Transform3D.Identity,new Transform3D(Basis.Identity,Vector3.Right*4)}
        };
        scatter.overrides["left"]=new Settings{["palette"]=0};scatter.overrides["center"]=new Settings{["palette"]=1};scatter.overrides["right"]=new Settings{["palette"]=0};
        using var before=scatter.generate(ground);
        using var original=before["placements"].AsGodotDictionary();
        using var session=new KiwiEnvironmentSession();
        var item=session.add_terrain()!;var document=session.environment()!;
        var layer=document.add_group("Density brush");scatter.terrain_id=item.id;
        document.component_settings[layer.id]=new Settings{["kind"]="scatter",["scatter"]=scatter};
        Check(session.begin_scatter(layer.id)&&session.paint_scatter_density(Vector2.Zero,5,1,1,4,1,0,false),"Species density brush begins and records a dab");
        session.finish_scatter();
        using var thinned=scatter.generate(ground);
        using var remaining=thinned["placements"].AsGodotDictionary();
        Check(remaining.Count==2&&!remaining.ContainsKey("center")&&remaining["left"].AsGodotDictionary().RecursiveEqual(original["left"].AsGodotDictionary())&&remaining["right"].AsGodotDictionary().RecursiveEqual(original["right"].AsGodotDictionary()),
            "Species exclusion preserves unaffected candidate identities and transforms");
        session.undo();Check(scatter.density_strokes.Count==0,"Density gesture undoes all dabs");
        session.redo();Check(scatter.density_strokes.Count==1,"Density gesture redoes all dabs");
        session.begin_scatter(layer.id);session.paint_scatter_density(Vector2.Zero,5,1,1,5,1,1,false);session.finish_scatter(true);
        Check(scatter.density_strokes.Count==1,"Cancelling density paint restores the prior ordered field");
        Check(ScatterDensityField.Append(scatter,new(Vector2.Zero,5,1,1,5,1,1,false)),"Density restore records a solid brush");
        using var restored=scatter.generate(ground);
        Check(restored["placements"].AsGodotDictionary().RecursiveEqual(original),"Restore recovers exact seeded positions");
        scatter.density_strokes.Clear();scatter.density_base_weight=0;
        ScatterDensityField.Append(scatter,new(Vector2.Zero,4,1,1,0,-1,1,false));
        var field=new ScatterDensityField(scatter);
        Check(field.Evaluate(Vector2.Zero,0)==1&&Math.Abs(field.Evaluate(Vector2.Right*2,1)-.5f)<.001&&field.Evaluate(Vector2.Right*5,0)==0,
            "Additive density from empty has radial strength and falloff");
        ScatterDensityField.Append(scatter,new(Vector2.Zero,4,1,1,3,-1,0,false));
        Check(new ScatterDensityField(scatter).Evaluate(Vector2.Zero,0)<1,"Smoothing uses the previous neighborhood rather than a fixed target");
        ScatterDensityField.Append(scatter,new(Vector2.Zero,1,1,1,2,-1,.25f,true));
        Check(Math.Abs(new ScatterDensityField(scatter).Evaluate(Vector2.Zero,1)-.25f)<.001,"Set density paints an explicit target");
        const string path="user://density_brush_test.res";
        try
        {
            Check(ResourceSaver.Save(scatter,path)==Error.Ok,"Density field saves as a native resource");
            using var loaded=ResourceLoader.Load<KiwiEnvironmentScatter>(path,cacheMode:ResourceLoader.CacheMode.Ignore);
            using var generated=scatter.generate(ground);using var reopened=loaded.generate(ground);
            Check(loaded.density_strokes.RecursiveEqual(scatter.density_strokes)&&reopened["placements"].AsGodotDictionary().RecursiveEqual(generated["placements"].AsGodotDictionary()),
                "Reopening reproduces ordered density dabs and placements");
        }
        finally{DirAccess.RemoveAbsolute(path);session._undo.Clear();session._redo.Clear();}
        scatter.density_strokes.Clear();scatter.density_base_weight=1;
        ScatterDensityField.Append(scatter,new(Vector2.Zero,1,1,1,4,1,0,false));
        scatter.palette.RemoveAt(0);ScatterDensityField.RemovePalette(scatter,0);
        Check(new ScatterDensityField(scatter).Evaluate(Vector2.Zero,0)==0,"Palette removal remaps species density strokes");
    }

    private void ScatterDiagnosticRules(KiwiEnvironmentTerrain ground)
    {
        using var rules=new KiwiEnvironmentScatter
        {
            palette=new GArray{new Settings{["source"]="tree.tres"}},region=new Rect2(-8,-8,16,16),
            distribution_mode=1,grid_spacing=.5,grid_jitter=0,density=4,minimum_distance=.1,budget=1024,
            slope_range=new Vector2(0,90),density_base_weight=0
        };
        using var removed=rules.generate(ground);
        using var trace=removed["diagnostics"].AsGodotDictionary();
        Check(removed["count"].AsInt32()==0&&removed["density_masked"].AsInt32()==1024&&
            trace["density_points"].AsVector3Array().Length==ScatterDiagnosticTrace.Limit&&
            trace["density_scores"].AsFloat32Array().All(v=>v==0),"Density diagnostics retain a bounded sample of rejected candidates");
        rules.density_base_weight=1;
        using var placed=rules.generate(ground);using var repeated=rules.generate(ground);
        using var trace2=placed["diagnostics"].AsGodotDictionary();
        Check(placed["count"].AsInt32()==1024&&trace2.RecursiveEqual(repeated["diagnostics"].AsGodotDictionary())&&
            trace2["normals"].AsVector3Array().All(v=>v.IsEqualApprox(Vector3.Up)),
            "Diagnostic reservoir is deterministic and captures actual surface normals");
        Check(ScatterViewportDiagnostics.SampleIndices(20000,128).Distinct().Count()==128&&
            ScatterViewportDiagnostics.SampleIndices(0,128).Length==0,"Viewport diagnostic sampling remains bounded for large layers");
        var layer=new Node3D();AddChild(layer);
        try
        {
            var debug=new ScatterViewportDiagnostics();
            debug.Build(layer,rules,placed,"Root positions",ground,null);
            Check(debug.PointCount==ScatterViewportDiagnostics.PointBudget&&debug.Summary.Contains("seed"),"Root diagnostic samples live placements and reports seed");
            debug.Build(layer,rules,placed,"Surface normals",ground,null);
            Check(debug.LineCount==ScatterDiagnosticTrace.Limit,"Surface diagnostic draws actual normal samples");
            rules.exclude_polygons.Add(new Vector2[]{new(-1,-1),new(1,-1),new(1,1),new(-1,1)});
            debug.Build(layer,rules,placed,"Placement masks & exclusions",ground,null);
            Check(debug.LineCount>=8&&debug.LineCount<=ScatterViewportDiagnostics.LineBudget,"Placement diagnostics outline region and authored exclusions");
            debug.Reset();Check(debug.LineCount==0&&debug.PointCount==0&&debug.Summary.Length==0,"Disabling diagnostics releases preview data");
        }
        finally{layer.Free();}
    }

    private void NaturalVariantPools(KiwiEnvironmentTerrain ground)
    {
        using var model=new KiwiModelDocument();
        using var parameters=KiwiNaturalGenerator.defaults("Tree / Birch");
        parameters["levels"]=1;parameters["branches"]=4;
        using var original=KiwiNaturalGenerator.generate("Tree / Birch",parameters);
        var component=new KiwiModelComponent{id="birch",title="Birch",generator="Tree / Birch",parameters=parameters,
            mesh=original["mesh"].As<KiwiModelMesh>(),surface_materials=KiwiNaturalGenerator.materials("Tree / Birch",parameters)};
        model.components.Add(component);
        using var scatter=new KiwiEnvironmentScatter
        {
            palette=new GArray{new Settings{["source"]=model,["weight"]=3.0,
                ["habitat"]=new Settings{["enabled"]=true}}},region=new Rect2(-8,-8,16,16),
            density=1,budget=160,minimum_distance=.2,slope_range=new Vector2(0,90)
        };
        var environmentalPlan=NaturalScatterVariants.Plan(component,3,321,0,false,true);
        Check(environmentalPlan[0]["height"].AsDouble()<environmentalPlan[1]["height"].AsDouble()&&
            environmentalPlan[0]["crown_asymmetry"].AsDouble()>environmentalPlan[1]["crown_asymmetry"].AsDouble()&&
            environmentalPlan[0]["foliage"].AsDouble()<environmentalPlan[1]["foliage"].AsDouble(),
            "Habitat variants alter actual correlated crown, trunk and foliage generator parameters");
        var dry=new ScatterHabitatSample(20,.05f,0,0,0,60,null);
        var wet=new ScatterHabitatSample(20,.95f,0,0,0,0,null);
        Check(ScatterVariantGroups.Affinity(1,1,dry)>ScatterVariantGroups.Affinity(2,1,dry)&&
            ScatterVariantGroups.Affinity(2,1,wet)>ScatterVariantGroups.Affinity(1,1,wet),
            "Within-family structural affinity favors exposed or sheltered geometry");
        var plan=NaturalScatterVariants.Plan(component,4,321,.2f,true,true);
        var repeated=NaturalScatterVariants.Plan(component,4,321,.2f,true,true);
        Check(plan.Zip(repeated).All(pair=>pair.First.RecursiveEqual(pair.Second))&&plan.Select(p=>p["seed"].AsInt64()).Distinct().Count()==4,
            "Structural variant plans have reproducible distinct seeds and correlated growth");
        var models=new System.Collections.Generic.List<KiwiModelDocument>();
        for(int i=0;i<plan.Length;i++)
        {
            using var generated=KiwiNaturalGenerator.generate(component.generator,plan[i]);
            models.Add(NaturalScatterVariants.Build(component,plan[i],generated["mesh"].As<KiwiModelMesh>(),i+1));
        }
        Check(models.Select(m=>GD.Hash(m.components[0].mesh!.vertices)).Append(GD.Hash(component.mesh!.vertices)).Distinct().Count()==5,
            "Variants regenerate actual distinct editable tree topology");
        // A second independent species must keep its exact placements after
        // expanding the first species' pool, including its random transform.
        scatter.palette.Add(new Settings{["source"]="rock.tres",["weight"]=2.0});
        using var prior=scatter.generate(ground);
        using var document=new KiwiEnvironmentDocument();
        using var nativeGround=new KiwiEnvironmentTerrain{dimensions=new Vector2(16,16),amplitude=0,resolution=17};
        scatter.terrain_id=document.add_terrain(nativeGround).id;
        var layer=ScatterLayer(document,"Birch variants",scatter);
        using var session=new KiwiEnvironmentSession{document=document};
        session.begin();string error=NaturalScatterVariants.Append(scatter,0,models);session.commit("Generate variants");
        Check(error.Length==0&&scatter.palette.Count==6&&Math.Abs(scatter.palette.Sum(v=>v.AsGodotDictionary()["weight"].AsDouble())-5)<1e-8&&
            scatter.palette.Where((_,i)=>i!=1).All(v=>v.AsGodotDictionary().ContainsKey("habitat")),
            "Variant pool preserves total species weight and habitat rules");
        KiwiEnvironmentScatter Current()=>session.environment()!.component_settings[layer.id].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>();
        session.undo();Check(Current().palette.Count==2,"Variant expansion undoes as one action");
        session.redo();var authored=Current();Check(authored.palette.Count==6,"Redo restores complete variant pool");
        using var generatedPool=authored.generate(ground);
        Check(generatedPool["batches"].AsGodotDictionary().Count==6,"All generated structural variants participate in weighted placement");
        using var beforeRock=prior["batches"].AsGodotDictionary()[1].AsGodotArray();
        using var afterRock=generatedPool["batches"].AsGodotDictionary()[1].AsGodotArray();
        Check(beforeRock.RecursiveEqual(afterRock),"Expanding a structural family preserves unrelated species choices and transforms");
        var groups=new ScatterVariantGroups(authored.palette);
        double[] cumulative={.6,2.6,3.2,3.8,4.4,5};
        int dryForms=0,wetForms=0;
        for(int i=0;i<1000;i++)
        {
            int a=groups.Select(.2,(i+.5)/1000,cumulative,dry),b=groups.Select(.2,(i+.5)/1000,cumulative,wet);
            if(authored.palette[a].AsGodotDictionary().GetValueOrDefault("variant_form",0).AsInt32()==1)dryForms++;
            if(authored.palette[b].AsGodotDictionary().GetValueOrDefault("variant_form",0).AsInt32()==1)wetForms++;
        }
        Check(dryForms>wetForms+100,"Habitat changes variant frequency without changing total species weight");
        const string path="user://natural-variant-pool.res";
        try
        {
            Check(ResourceSaver.Save(authored,path)==Error.Ok,"Save generated reusable variant pool");
            using var loaded=ResourceLoader.Load<KiwiEnvironmentScatter>(path,cacheMode:ResourceLoader.CacheMode.Ignore);
            using var result=loaded.generate(ground);
            Check(loaded.palette.Count==6&&result["placements"].AsGodotDictionary().RecursiveEqual(generatedPool["placements"].AsGodotDictionary()),
                "Reopened embedded variants retain deterministic placement");
        }
        finally{DirAccess.RemoveAbsolute(path);}
    }

    private void GridAndMeshScatter(KiwiEnvironmentTerrain ground)
    {
        using var scatter=new KiwiEnvironmentScatter
        {
            palette=new GArray{new Settings{["source"]="tree.tres"}},region=new Rect2(-8,-8,16,16),
            distribution_mode=1,grid_spacing=2,grid_jitter=0,density=1,minimum_distance=.2,
            yaw_range=Vector2.Zero,scale_range=Vector2.One,slope_range=new Vector2(0,90),budget=100
        };
        Transform3D[] Poses(Settings result)=>result["placements"].AsGodotDictionary().Values
            .Select(value=>value.AsGodotDictionary()["transform"].AsTransform3D()).ToArray();
        using var uniform=scatter.generate(ground);
        using var repeat=scatter.generate(ground);
        Check(uniform["count"].AsInt32()==64&&uniform["placements"].AsGodotDictionary().RecursiveEqual(repeat["placements"].AsGodotDictionary())&&
            Poses(uniform).All(p=>Math.Abs((p.Origin.X+7)%2)<.001f&&Math.Abs((p.Origin.Z+7)%2)<.001f),
            "Grid places exactly one deterministic candidate at each cell center");
        scatter.grid_jitter=.8f;
        using var jittered=scatter.generate(ground);
        using var original=uniform["placements"].AsGodotDictionary();
        using var changed=jittered["placements"].AsGodotDictionary();
        Check(original.Count==changed.Count&&original.Keys.All(key=>changed.ContainsKey(key))&&
            original.Keys.Any(key=>!original[key].AsGodotDictionary().RecursiveEqual(changed[key].AsGodotDictionary())),
            "Jitter changes positions without changing cell identities");
        scatter.budget=16;
        using var reduced=scatter.generate(ground);
        Check(reduced["count"].AsInt32()==16&&reduced["placements"].AsGodotDictionary().All(pair=>changed[pair.Key].AsGodotDictionary().RecursiveEqual(pair.Value.AsGodotDictionary())),
            "Grid budget reduction retains the same seeded cells");
        scatter.grid_spacing=double.NaN;
        Check(scatter.validate().Length>0,"Invalid grid settings are rejected");
        scatter.grid_spacing=2;
        Check(ScatterCandidateGrid.TryCreate(new Rect2(-100000,-100000,200000,200000),1,42,out var huge)&&
            Enumerable.Range(0,20000).Select(huge!.Cell).Distinct().Count()==20000,
            "Large grid visits distinct cells without allocating the grid");

        scatter.surface_domain=4;scatter.distribution_mode=0;scatter.budget=200;scatter.density=10;
        scatter.mesh_surface_faces=new[]{new Vector3(-4,3,-4),new Vector3(4,3,-4),new Vector3(-4,3,4),
            new Vector3(4,3,-4),new Vector3(4,3,4),new Vector3(-4,3,4)};
        scatter.mesh_surface_name="Elevated platform";
        using var surface=scatter.generate(ground);
        var poses=Poses(surface);
        Check(poses.Length>30&&poses.All(p=>Math.Abs(p.Origin.Y-3)<.001f&&Math.Abs(p.Origin.X)<=4&&Math.Abs(p.Origin.Z)<=4&&p.Basis.Y.Dot(Vector3.Up)>.999f),
            "Mesh placement uses actual surface height, winding and triangle area");
        using var surfaceAgain=scatter.generate(ground);
        Check(surface["placements"].AsGodotDictionary().RecursiveEqual(surfaceAgain["placements"].AsGodotDictionary()),
            "Mesh snapshot placement is reproducible");
        const string path="user://scatter-grid-and-mesh.res";
        try
        {
            Check(ResourceSaver.Save(scatter,path)==Error.Ok,"Mesh snapshot and grid settings save natively");
            using var loaded=ResourceLoader.Load<KiwiEnvironmentScatter>(path,cacheMode:ResourceLoader.CacheMode.Ignore);
            using var restored=loaded.generate(ground);
            Check(loaded.grid_jitter==scatter.grid_jitter&&loaded.mesh_surface_name==scatter.mesh_surface_name&&
                restored["placements"].AsGodotDictionary().RecursiveEqual(surface["placements"].AsGodotDictionary()),
                "Reopened mesh placement reproduces the embedded geometry without its original source");
        }
        finally{DirAccess.RemoveAbsolute(path);}
        scatter.mesh_surface_faces=new[]{Vector3.Zero,Vector3.Zero,Vector3.Zero};
        Check(scatter.validate().Length>0,"Degenerate captured surfaces are rejected");
    }

    private void ScatterRules()
    {
        using var terrain = new KiwiEnvironmentTerrain { amplitude = 3 };
        terrain.prepare();
        using var scatter = new KiwiEnvironmentScatter {
            palette = new GArray { new Settings { ["source"] = "tree.tres", ["weight"] = 1 }, new Settings { ["source"] = "rock.tres", ["weight"] = 2 } },
            slope_range = new Vector2(0, 90)
        };
        Settings Batches(Settings result) => result["batches"].AsGodotDictionary();
        Transform3D[] Transforms(Variant batch) => batch.AsGodotArray().Select(value => value.AsTransform3D()).ToArray();
        Vector2 Ground(Vector3 point) => new(point.X, point.Z);
        var a = scatter.generate(terrain);
        var b = scatter.generate(terrain);
        Check(a["count"].AsInt32() > 20 && Batches(a).RecursiveEqual(Batches(b)), "Weighted scatter regenerates deterministic placements");
        var all = Batches(a).Values.SelectMany(Transforms).ToArray();
        Check(all.All(transform =>
        {
            var hit = terrain.sample(Ground(transform.Origin));
            return Math.Abs(hit["height"].AsDouble() - transform.Origin.Y) < 0.00001 &&
                transform.Basis.Y.Normalized().Dot(hit["normal"].AsVector3()) > 0.999;
        }), "Scatter follows physical terrain height and normal");
        bool separated = true;
        for (int i = 0; i < all.Length; i++)
            for (int j = 0; j < i; j++)
                separated &= Ground(all[i].Origin).DistanceTo(Ground(all[j].Origin)) >= scatter.minimum_distance - 0.0001;
        Check(separated, "Spatial rejection enforces minimum spacing");
        scatter.seed = 19;
        Check(!Batches(a).RecursiveEqual(Batches(scatter.generate(terrain))), "Changing the seed changes placement");
        scatter.paint_regions = new GArray { new Vector3(0, 0, 3) };
        scatter.erase_regions = new GArray { new Vector3(0, 0, 1) };
        var masked = scatter.generate(terrain);
        Check(masked["count"].AsInt32() > 0 && Batches(masked).Values.SelectMany(Transforms)
            .All(transform => Ground(transform.Origin).Length() is >= 0.999f and <= 3.001f), "Paint and erase regions act as generation masks");
        scatter.paint_regions.Clear();
        scatter.erase_regions.Clear();
        scatter.budget = 25;
        scatter.density = 100;
        var bounded = scatter.generate(terrain);
        Check(bounded["count"].AsInt32() <= 25, "Generation respects the instance budget");
        terrain.edits = Enumerable.Repeat(2f, terrain.edits.Length).ToArray();
        terrain.revision++;
        var moved = Batches(scatter.generate(terrain));
        var original = Batches(bounded);
        Check(original.Count == moved.Count && original.All(row =>
        {
            var previous = Transforms(row.Value);
            var current = Transforms(moved[row.Key]);
            return previous.Length == current.Length && current.Zip(previous)
                .All(pair => Math.Abs(pair.First.Origin.Y - pair.Second.Origin.Y - 2) < 0.0001);
        }), "Terrain edits preserve seeded positions and update elevation");

        using var ground = new KiwiEnvironmentTerrain { amplitude = 0, resolution = 17, dimensions = new Vector2(16, 16) };
        ground.prepare();
        ground.material_mask = Enumerable.Range(0, 17 * 17).Select(index => index % 17 >= 8 ? 1f : 0f).ToArray();
        using var habitat = new KiwiEnvironmentScatter
        {
            palette = new GArray { new Settings { ["source"] = "tree.tres" } }, use_anchors = true,
            anchor_points = new GArray { new Transform3D(Basis.Identity, Vector3.Left * 4), new Transform3D(Basis.Identity, Vector3.Right * 4) },
            ground_filter = 2, ground_coverage = .75f
        };
        using var painted = habitat.generate(ground);
        habitat.ground_filter = 1;
        using var unpainted = habitat.generate(ground);
        Check(Batches(painted).Values.SelectMany(Transforms).Single().Origin.X == 4 &&
            Batches(unpainted).Values.SelectMany(Transforms).Single().Origin.X == -4,
            "Scatter uses painted or base material coverage to distinguish habitat on the same terrain");

        ScatterDiagnosticRules(ground);
        GridAndMeshScatter(ground);
        NaturalVariantPools(ground);
        SpeciesGroundHabitat(ground);
        SpeciesHabitatRules(ground);
        DensityBrushRules(ground);
        using var session = new KiwiEnvironmentSession();
        var item = session.add_terrain()!;
        var document = session.environment()!;
        var layer = document.add_group("Painted objects");
        scatter.terrain_id = item.id;
        document.component_settings[layer.id] = new Settings { ["kind"] = "scatter", ["scatter"] = scatter };
        Check(session.begin_scatter(layer.id), "Mask painting begins on an editable scatter layer");
        session.paint_scatter(Vector2.Zero, 3, false);
        session.paint_scatter(Vector2.One, 1, true);
        session.finish_scatter();
        Check(scatter.paint_regions.Count == 1 && scatter.erase_regions.Count == 1, "A gesture stores editable inclusion and exclusion masks");
        session.undo();
        Check(scatter.paint_regions.Count == 0 && scatter.erase_regions.Count == 0, "All dabs undo in one action");
        session.redo();
        Check(scatter.paint_regions.Count == 1 && scatter.erase_regions.Count == 1, "Redo restores generation masks");
        session.begin_scatter(layer.id);
        session.paint_scatter(new Vector2(5, 5), 1, false);
        session.finish_scatter(true);
        Check(scatter.paint_regions.Count == 1, "Cancelling restores the previous mask");
        session._undo.Clear();
        session._redo.Clear();
    }
}
