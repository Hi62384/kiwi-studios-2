using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class NaturalEnvironmentTest
{
    private SubViewport WorldView(Vector2I size, Color color, float ambient = 1)
    {
        var view = new SubViewport { OwnWorld3D = true, Size = size, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(view);
        view.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = color,
                AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White,
                AmbientLightEnergy = ambient
            }
        });
        return view;
    }

    private static void Look(SubViewport view, Vector3 eye, Vector3 target, float orthographicSize = 0)
    {
        var camera = new Camera3D { Position = eye, Current = true };
        if (orthographicSize > 0)
        {
            camera.Projection = Camera3D.ProjectionType.Orthogonal;
            camera.Size = orthographicSize;
        }
        view.AddChild(camera);
        camera.LookAt(target);
    }

    private async Task<Image> Capture(SubViewport view, int frames)
    {
        for (int frame = 0; frame < frames; frame++)
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        return view.GetTexture().GetImage();
    }

    private async Task Wind()
    {
        SubViewport? view = null;
        var workspace = new KiwiModelWorkspace();
        AddChild(workspace);
        try
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var item = workspace.session.add("Plant / Grass", new Settings { ["wind_strength"] = 1.0 });
            string id = item.id;
            var vertices = item.mesh!.vertices.ToArray();
            var material = item.surface_materials[1];
            KiwiNaturalUi.appearance(workspace, id, "season", 2);
            Check(item.mesh.vertices.SequenceEqual(vertices) && item.surface_materials[1] != material,
                "Season changes affect authored material without regenerating vertices");
            workspace.session.undo();
            item = workspace.session.document.component(id)!;
            Check(item.surface_materials[1] == material, "Undo restores the shared material");
            var mesh = item.render_mesh();
            var runtime = mesh.SurfaceGetMaterial(0) as ShaderMaterial;
            Check(runtime?.HasMeta("kiwi_time_uniform") == true && !runtime.Shader.Code.Contains("TIME", StringComparison.Ordinal),
                "Natural wind has a controllable timeline uniform");
            view = WorldView(new Vector2I(300, 300), Colors.Black);
            var node = new MeshInstance3D { Mesh = mesh };
            view.AddChild(node);
            Look(view, new Vector3(0, 1, 3), new Vector3(0, .5f, 0), 1.6f);
            KiwiNaturalRender.time(node, 0);
            if (DisplayServer.GetName() != "headless")
            {
                using var first = await Capture(view, 5);
                KiwiNaturalRender.time(node, 2);
                using var moved = await Capture(view, 3);
                KiwiNaturalRender.time(node, 0);
                using var replay = await Capture(view, 3);
                Check(!first.GetData().SequenceEqual(moved.GetData()) && first.GetData().SequenceEqual(replay.GetData()),
                    "Wind changes real rendered pixels and rewinds exactly");
            }
        }
        finally
        {
            view?.QueueFree();
            workspace.QueueFree();
            await Frames();
        }
    }

    private async Task TreeShowcase()
    {
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("Tree pixel checks use a renderer.");
        var view = WorldView(new Vector2I(1100, 650), new Color("182732"), .65f);
        try
        {
            view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-45, -30, 0), LightEnergy = 2 });
            string[] kinds = { "Tree / Oak", "Tree / Pine", "Tree / Palm", "Tree / Willow", "Tree / Acacia", "Tree / Ancient" };
            for (int i = 0; i < kinds.Length; i++)
            {
                var result = KiwiNaturalGenerator.generate(kinds[i], new Settings());
                var mesh = result["mesh"].As<KiwiModelMesh>().render_mesh(KiwiNaturalGenerator.materials(kinds[i]));
                view.AddChild(new MeshInstance3D { Mesh = mesh, Position = new Vector3((i % 3 - 1) * 10, 0, i / 3 * 11) });
            }
            Look(view, new Vector3(23, 21, 36), new Vector3(0, 3, 5), 33);
            using var frame = await Capture(view, 7);
            var colors = new HashSet<string>();
            int green = 0;
            for (int y = 0; y < frame.GetHeight(); y += 3)
            for (int x = 0; x < frame.GetWidth(); x += 3)
            {
                var pixel = frame.GetPixel(x, y);
                colors.Add(pixel.ToHtml());
                if (pixel.G > pixel.R * 1.15f && pixel.G > pixel.B * 1.1f) green++;
            }
            Check(colors.Count > 200 && green > 100, "Native viewport renders detailed bark and foliage silhouettes");
            frame.SavePng("user://native_tree_showcase.png");
        }
        finally
        {
            view.QueueFree();
            await Frames();
        }
    }

    private async Task CollisionLod()
    {
        using var session = new KiwiModelSession();
        var tree = session.add("Tree / Oak", new Settings { ["levels"] = 1 });
        var native = tree.render_mesh();
        var levels = native.GetMeta("environment_lods", new GArray()).AsGodotArray();
        bool reduced = false, foliageReduced = false;
        for (int surface = 0; surface < levels.Count; surface++)
        {
            var arrays = native.SurfaceGetArrays(surface);
            var indices = arrays[(int)Mesh.ArrayType.Index];
            int original = indices.VariantType == Variant.Type.Nil ?
                arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length : indices.AsInt32Array().Length;
            using var lod = levels[surface].AsGodotDictionary();
            reduced |= lod.Values.Any(level => level.AsInt32Array().Length < original);
            if(native.SurfaceGetMaterial(surface)?.GetMeta("kiwi_natural_foliage",false).AsBool()==true)
            {
                var sourceIndices=indices.AsInt32Array();
                var baseTriangles=new HashSet<(int,int,int)>();
                for(int i=0;i<sourceIndices.Length;i+=3)baseTriangles.Add((sourceIndices[i],sourceIndices[i+1],sourceIndices[i+2]));
                var previous=baseTriangles;
                bool intact=lod.Count>0;
                foreach(var key in lod.Keys.OrderBy(key=>key.AsDouble()))
                {
                    var coarse=lod[key].AsInt32Array();
                    var triangles=new HashSet<(int,int,int)>();
                    for(int i=0;i<coarse.Length;i+=3)triangles.Add((coarse[i],coarse[i+1],coarse[i+2]));
                    intact &= triangles.Count>0 && triangles.Count<previous.Count && triangles.IsSubsetOf(previous);
                    previous=triangles;
                }
                foliageReduced |= intact;
            }
        }
        Check(reduced, "Natural models publish real reduced-index LOD geometry");
        Check(foliageReduced, "Foliage publishes nested nonempty LODs using source triangles");
        using var lodOperations=new EnvironmentRuntimeOperations();
        using var lodCache=new Settings();
        Check(lodOperations.lod_mesh(native,lodCache)==native,"Scatter preserves the foliage-specific LODs instead of reoptimizing them");
        var wood = native.GetMeta("kiwi_collision_faces").AsVector3Array();
        Check(wood.Length > 0 && wood.Length < native.GetFaces().Length, "Tree collision keeps wood and excludes leaves");
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        var definition = registry.get_definition("basic_mesh")!;
        var actor = definition.create_actor();
        actor.set_value("mesh_path", session.document);
        actor.values[new StringName("model_component_id")] = tree.id;
        var runtime = definition.create_runtime(actor)!;
        AddChild(runtime);
        const string path = "user://promote_natural.res";
        try
        {
            runtime.evaluate_clip(ActorClip.create(actor), 0);
            using var filter = new Settings();
            using var captured = KiwiPhysicsGeometry.capture(runtime, filter);
            Check(captured.TryGetValue("collision_points", out var points) && points.AsVector3Array().Length == wood.Length &&
                captured["points"].AsVector3Array().Length > 0, "Physics captures both the wood-only proxy and real geometry");
            using var settings = KiwiPhysicsSettings.defaults();
            settings["shape"] = 6;
            settings["body_mode"] = 1;
            using var collision = KiwiPhysicsGeometry.collider(captured, settings);
            using var shape = collision["shape"];
            using var collider = shape.AsGodotObject() as ConcavePolygonShape3D;
            Check(collider != null && collider.GetFaces().Length == wood.Length, "Offline collider uses the wood-only triangles");
            collision.Clear();
            if (ResourceSaver.Save(session.document, path) != Error.Ok) throw new InvalidOperationException("Could not save the tree fixture.");
            using var environment = new KiwiEnvironmentSession();
            var terrain = environment.add_terrain()!;
            var document = environment.environment()!;
            using var rules = new KiwiEnvironmentScatter
            {
                terrain_id = terrain.id, palette = new GArray { new Settings { ["source"] = path } }
            };
            var layer = ScatterLayer(document, "Natural scatter", rules);
            var pose = new Transform3D(new Basis(Vector3.Up, .4f), new Vector3(1, 0, 2));
            string error = environment.promote_scatter(layer.id, "stable", new Settings { ["palette"] = 0, ["transform"] = pose });
            Check(error.Length == 0, "A scatter instance promotes to an editable native hierarchy");
            var group = environment.primary()!;
            var copy = environment.document.components[^1];
            string groupId = group.id;
            Check(environment.document.world_transform(group).IsEqualApprox(environment.document.world_transform(layer) * pose) &&
                copy.parent_id == groupId && copy.generator == tree.generator, "Promotion preserves pose, source settings and hierarchy");
            environment.undo();
            var scatter = environment.environment()!.component_settings[layer.id].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>();
            Check(!scatter.overrides.ContainsKey("stable") && environment.document.component(groupId) == null,
                "Promotion and scatter removal undo as one edit");
            environment.redo();
            Check(environment.document.component(groupId) != null, "Redo restores the same hierarchy");
            environment._undo.Clear();environment._redo.Clear();
        }
        finally
        {
            runtime.QueueFree();
            await Frames();
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task ForestPopulation()
    {
        using var pine = new KiwiModelSession();
        using var oak = new KiwiModelSession();
        using var grass = new KiwiModelSession();
        using var rock = new KiwiModelSession();
        var treeSettings = new Settings { ["levels"]=0, ["branches"]=4, ["foliage"]=.15, ["segments"]=6 };
        pine.add("Tree / Pine", treeSettings);
        oak.add("Tree / Oak", treeSettings);
        grass.add("Plant / Grass", new Settings {["branches"]=4});
        rock.add("Rock / Granite",new Settings {["detail"]=8});
        using var document = new KiwiEnvironmentDocument();
        using var terrain = new KiwiEnvironmentTerrain {dimensions=new Vector2(192,192),amplitude=4,resolution=65};
        string terrainId = document.add_terrain(terrain).id;
        using var trees = new KiwiEnvironmentScatter
        {
            terrain_id=terrainId, palette=new GArray {new Settings {["source"]=pine.document},new Settings {["source"]=oak.document}},
            region=new Rect2(-94,-94,188,188), budget=512,density=.03,minimum_distance=2,scale_range=new Vector2(.8f,1.3f),
            slope_range=new Vector2(0,90),lod_enabled=true
        };
        string treeId = ScatterLayer(document,"Mixed woodland",trees).id;
        using var understory = new KiwiEnvironmentScatter
        {
            terrain_id=terrainId,palette=new GArray {new Settings {["source"]=grass.document,["weight"]=4.0},new Settings {["source"]=rock.document}},
            region=trees.region,budget=2048,density=.2,minimum_distance=.35,slope_range=new Vector2(0,90),
            ecology_layer=treeId,ecology_mode=KiwiEnvironmentScatter.RootCompetition,ecology_radius=1.2f
        };
        string understoryId = ScatterLayer(document,"Ground cover",understory).id;
        var view = WorldView(new Vector2I(400,300),Colors.Black);
        const string path = "user://vegetation_mixed_forest.res";
        try
        {
            Look(view,new Vector3(20,110,110),Vector3.Zero);
            var runtime = new KiwiEnvironmentRuntime();
            view.AddChild(runtime);
            long initial=(long)OS.GetStaticMemoryUsage();
            ulong started=Time.GetTicksUsec();
            runtime.configure(document);
            double ms=(Time.GetTicksUsec()-started)/1000.0;
            long bytes=(long)OS.GetStaticMemoryUsage()-initial;
            int Count(string id)=>runtime.nodes[id].As<Node3D>().GetChildren().OfType<MultiMeshInstance3D>().Sum(batch=>batch.Multimesh.InstanceCount);
            int batches=runtime.nodes[treeId].As<Node3D>().GetChildren().OfType<MultiMeshInstance3D>().Count()+
                runtime.nodes[understoryId].As<Node3D>().GetChildren().OfType<MultiMeshInstance3D>().Count();
            Check(Count(treeId)==512&&Count(understoryId)==2048&&batches<=4,"Mixed forest and understory reuse native instance batches");
            Check(ms<20000&&bytes<300000000,"Mixed forest generation stays within bounded memory and time");
            Settings Placements(string id)=>runtime.nodes[id].As<Node3D>().GetMeta("scatter_result").AsGodotDictionary()["placements"].AsGodotDictionary();
            using var expected=Placements(treeId).Duplicate(true);
            Check(ResourceSaver.Save(document,path)==Error.Ok,"Save mixed terrain, vegetation and rock layers");
            using var reopened=ResourceLoader.Load<KiwiEnvironmentDocument>(path,cacheMode:ResourceLoader.CacheMode.Ignore);
            runtime.configure(reopened);
            Check(Placements(treeId).RecursiveEqual(expected)&&Count(understoryId)==2048,
                "Reopened woodland regenerates the same tree placement and ground cover count");
            int primitives=0;
            double frameMs=0;
            if(DisplayServer.GetName()!="headless")
            {
                ulong frameStart=Time.GetTicksUsec();
                using var frame=await Capture(view,6);
                frameMs=(Time.GetTicksUsec()-frameStart)/6000.0;
                primitives=view.GetRenderInfo(Viewport.RenderInfoType.Visible,Viewport.RenderInfo.PrimitivesInFrame);
                Check(primitives>2560,"Mixed forest is actually rendered with visible geometry");
            }
            GD.Print($"Forest population count={Count(treeId)+Count(understoryId)} batches={batches} generation_ms={ms:F2} tracked_bytes={bytes} visible_primitives={primitives} capture_ms_per_requested_frame={frameMs:F2}");
        }
        finally
        {
            view.QueueFree();await Frames();DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task FoliageRenderLod()
    {
        using var session=new KiwiModelSession();
        var tree=session.add("Tree / Oak",new Settings{["levels"]=1})!;
        var native=tree.render_mesh();
        int surface=-1;
        for(int i=0;i<native.GetSurfaceCount();i++)
            if(native.SurfaceGetMaterial(i)?.GetMeta("kiwi_natural_foliage",false).AsBool()==true){surface=i;break;}
        Check(surface>=0,"Native tree has a foliage surface");
        if(surface<0)return;
        using var sourceArrays=native.SurfaceGetArrays(surface);
        using var levels=native.GetMeta("environment_lods").AsGodotArray();
        using var lod=levels[surface].AsGodotDictionary();
        Check(lod.Count>0,"Tree foliage contains native density LOD levels");
        if(lod.Count==0)return;
        using var mesh=new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,sourceArrays,new Godot.Collections.Array<GArray>(),lod);
        mesh.SurfaceSetMaterial(0,native.SurfaceGetMaterial(surface));
        var view=WorldView(new Vector2I(360,360),Colors.Black,1);
        try
        {
            view.AddChild(new MeshInstance3D{Mesh=mesh});
            Look(view,new Vector3(0,5,18),new Vector3(0,4,0),12);
            if(DisplayServer.GetName()=="headless")return;
            int Green(Image image)
            {
                int total=0;
                for(int y=0;y<image.GetHeight();y+=2)for(int x=0;x<image.GetWidth();x+=2)
                {
                    var pixel=image.GetPixel(x,y);
                    if(pixel.G>.03f&&pixel.G>pixel.R*1.08f&&pixel.G>pixel.B*1.08f)total++;
                }
                return total;
            }
            view.MeshLodThreshold=0;
            using var near=await Capture(view,6);
            int full=view.GetRenderInfo(Viewport.RenderInfoType.Visible,Viewport.RenderInfo.PrimitivesInFrame);
            view.MeshLodThreshold=1000;
            using var far=await Capture(view,6);
            int reduced=view.GetRenderInfo(Viewport.RenderInfoType.Visible,Viewport.RenderInfo.PrimitivesInFrame);
            int fullPixels=Green(near),farPixels=Green(far);
            GD.Print($"Foliage LOD primitives={full}/{reduced} visible_green_samples={fullPixels}/{farPixels}");
            Check(full>0&&reduced>0&&reduced<full&&fullPixels>20&&farPixels>5,
                "Native renderer reduces foliage triangles without losing the entire canopy");
        }
        finally{view.QueueFree();await Frames();}
    }

    private async Task GrassRenderLod()
    {
        using var model=new KiwiModelSession();
        var item=model.add("Plant / Grass",new Settings{["branches"]=8,["curve"]=.5})!;
        using var native=item.render_mesh();
        int surface=-1;
        for(int i=0;i<native.GetSurfaceCount();i++)
            if(native.SurfaceGetMaterial(i)?.GetMeta("kiwi_natural_foliage",false).AsBool()==true){surface=i;break;}
        Check(surface>=0,"Native grass has an authored blade surface");if(surface<0)return;
        using var arrays=native.SurfaceGetArrays(surface);
        using var allLevels=native.GetMeta("environment_lods").AsGodotArray();
        using var lod=allLevels[surface].AsGodotDictionary();
        var indices=arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
        var uv=arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
        Check(lod.Count==2&&lod.Values.All(value=>value.AsInt32Array().Length<indices.Length)&&
            lod.Values.All(value=>value.AsInt32Array().Count(i=>uv[i].Y<.001f)>=8),
            "Grass ribbon LOD reduces segments while retaining all blade roots");
        if(lod.Count==0||DisplayServer.GetName()=="headless")return;
        var view=WorldView(new Vector2I(360,360),Colors.Black);
        try
        {
            using var mesh=new ArrayMesh();mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<GArray>(),lod);
            mesh.SurfaceSetMaterial(0,native.SurfaceGetMaterial(surface));
            using var multi=new MultiMesh{TransformFormat=MultiMesh.TransformFormatEnum.Transform3D,Mesh=mesh,InstanceCount=36};
            for(int i=0;i<36;i++)multi.SetInstanceTransform(i,new Transform3D(new Basis(Vector3.Up,i*.618f),new Vector3(i%6-2.5f,0,i/6-2.5f)));
            var batch=new MultiMeshInstance3D{Multimesh=multi};view.AddChild(batch);
            Look(view,new Vector3(5,4,7),new Vector3(0,.45f,0),8);
            int Green(Image image)
            {
                int pixels=0;
                for(int y=0;y<image.GetHeight();y+=2)for(int x=0;x<image.GetWidth();x+=2)
                {var c=image.GetPixel(x,y);if(c.G>.03f&&c.G>c.R*1.08f&&c.G>c.B*1.08f)pixels++;}
                return pixels;
            }
            view.MeshLodThreshold=0;
            using var full=await Capture(view,6);
            int near=view.GetRenderInfo(Viewport.RenderInfoType.Visible,Viewport.RenderInfo.PrimitivesInFrame);
            view.MeshLodThreshold=1000;
            using var reduced=await Capture(view,6);
            int far=view.GetRenderInfo(Viewport.RenderInfoType.Visible,Viewport.RenderInfo.PrimitivesInFrame);
            int a=Green(full),b=Green(reduced);
            // Godot's native MultiMesh LOD statistics can report the selected
            // index buffer's primitive count once rather than multiplying it
            // by the visible instance count. Independently render the exact
            // far index buffer as a mesh without native LOD and compare pixels.
            var farIndices=lod.Values.Select(v=>v.AsInt32Array()).OrderBy(v=>v.Length).First();
            using var referenceArrays=arrays.Duplicate();
            referenceArrays[(int)Mesh.ArrayType.Index]=farIndices;
            using var referenceMesh=new ArrayMesh();
            referenceMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,referenceArrays);
            referenceMesh.SurfaceSetMaterial(0,native.SurfaceGetMaterial(surface));
            multi.Mesh=referenceMesh;view.MeshLodThreshold=0;
            using var reference=await Capture(view,6);
            int referencePrimitives=view.GetRenderInfo(Viewport.RenderInfoType.Visible,Viewport.RenderInfo.PrimitivesInFrame);
            bool GreenPixel(Color c)=>c.G>.03f&&c.G>c.R*1.08f&&c.G>c.B*1.08f;
            int intersection=0,union=0;
            for(int y=0;y<reference.GetHeight();y++)
                for(int x=0;x<reference.GetWidth();x++)
                {
                    bool actual=GreenPixel(reduced.GetPixel(x,y)),expected=GreenPixel(reference.GetPixel(x,y));
                    if(actual&&expected)intersection++;
                    if(actual||expected)union++;
                }
            double overlap=union==0?0:intersection/(double)union;
            int farPerClump=farIndices.Length/3,expectedFar=farPerClump*multi.InstanceCount;
            GD.Print($"Grass LOD primitives={near}/{far} explicit_reference={referencePrimitives} expected={expectedFar} green_samples={a}/{b} mask_overlap={overlap:F4}");
            Check(near==indices.Length/3*multi.InstanceCount&&near>expectedFar&&farPerClump==8*4&&
                referencePrimitives==expectedFar&&(far==expectedFar||far==farPerClump)&&
                a>25&&b>a*.4&&overlap>.95,"Native instanced grass reduces detail without losing clumps");
        }
        finally{view.QueueFree();await Frames();}
    }

    private async Task SpeciesVisuals()
    {
        if(DisplayServer.GetName()=="headless")throw new InvalidOperationException("Species coverage requires a native renderer.");
        const int cell=200,columns=8;
        using var kinds=KiwiNaturalGenerator.kinds();
        var cases=kinds.Select(value=>(Kind:value.AsString(),Name:value.AsString(),Parameters:new Settings())).ToList();
        cases.Add(("Tree / Oak","Oak · sparse young",new Settings{["levels"]=0,["branches"]=3,["growth_stage"]=1,["crown_width"]=.35,["foliage"]=.2}));
        cases.Add(("Tree / Pine","Pine · broad mature",new Settings{["levels"]=1,["branches"]=16,["crown_width"]=1.5,["crown_density"]=1.5}));
        cases.Add(("Tree / Palm","Palm · curved crown",new Settings{["branches"]=12,["lean"]=.65,["leaf_width"]=1.5}));
        cases.Add(("Tree / Mangrove","Mangrove · roots",new Settings{["roots"]=16,["radius"]=.35,["levels"]=1}));
        using var sheet=Image.CreateEmpty(cell*columns,cell*((cases.Count+columns-1)/columns),false,Image.Format.Rgba8);
        sheet.Fill(Colors.Black);
        var manifest=new System.Text.StringBuilder();
        var view=WorldView(new Vector2I(cell,cell),Colors.Black,.8f);
        var sun=new DirectionalLight3D{RotationDegrees=new Vector3(-50,-35,0),LightEnergy=1.4f};view.AddChild(sun);
        var camera=new Camera3D{Projection=Camera3D.ProjectionType.Orthogonal,Current=true,Near=.01f,Far=2000};
        view.AddChild(camera);view.MeshLodThreshold=0;
        try
        {
            ModelNaturalGenerator.ClearCache();
            for(int index=0;index<cases.Count;index++)
            {
                var (kind,name,parameters)=cases[index];
                long memoryBefore=(long)OS.GetStaticMemoryUsage();ulong start=Time.GetTicksUsec();
                using var generated=KiwiNaturalGenerator.generate(kind,parameters);
                double generationMs=(Time.GetTicksUsec()-start)/1000.0;
                if(generated.GetValueOrDefault("mesh").AsGodotObject() is not KiwiModelMesh topology)
                {Check(false,"Native source generation: "+name);continue;}
                long meshBytes=topology.vertices.Length*12L+topology.materials.Length*4L;
                foreach(int[] face in topology.faces)meshBytes+=face.Length*12L; // position/index/UV payload estimate, not GPU allocation
                using var mesh=topology.render_mesh(KiwiNaturalGenerator.materials(kind,parameters));
                var bounds=mesh.GetAabb();float diagonal=bounds.Size.Length();
                if(mesh.GetSurfaceCount()==0||!bounds.Position.IsFinite()||!float.IsFinite(diagonal)||diagonal<.0001f)
                {Check(false,"Finite native mesh: "+name);continue;}
                var visual=new MeshInstance3D{Mesh=mesh};view.AddChild(visual);
                var center=bounds.GetCenter();camera.Size=diagonal*1.12f;
                camera.Position=center+new Vector3(1.4f,.85f,1.7f).Normalized()*Math.Max(.1f,diagonal*2.5f);
                camera.LookAt(center);
                ulong frameStart=Time.GetTicksUsec();
                using var image=await Capture(view,4);
                double frameMs=(Time.GetTicksUsec()-frameStart)/4000.0;
                int colored=0;
                for(int y=0;y<cell;y+=2)for(int x=0;x<cell;x+=2)
                {var c=image.GetPixel(x,y);if(Math.Max(c.R,Math.Max(c.G,c.B))>.045f)colored++;}
                int primitives=view.GetRenderInfo(Viewport.RenderInfoType.Visible,Viewport.RenderInfo.PrimitivesInFrame);
                Check(primitives>0&&colored>=12&&colored<cell*cell/4,"Rendered native silhouette: "+name);
                image.Convert(Image.Format.Rgba8);sheet.BlitRect(image,new Rect2I(0,0,cell,cell),new Vector2I((index%columns)*cell,(index/columns)*cell));
                manifest.AppendLine($"{index/columns+1},{index%columns+1},{name}");
                GD.Print($"Species visual {name}: generation_ms={generationMs:F2} mesh_payload_bytes={meshBytes} tracked_delta_bytes={(long)OS.GetStaticMemoryUsage()-memoryBefore} primitives={primitives} capture_ms_per_requested_frame={frameMs:F2} colored_samples={colored}");
                visual.Free();
                parameters.Dispose();
            }
            string renderer=RenderingServer.GetCurrentRenderingMethod();
            string dir=ProjectSettings.GlobalizePath("res://.godot/verification");
            DirAccess.MakeDirRecursiveAbsolute(dir);
            string prefix=dir+"/vegetation_ci_species_"+renderer;
            Check(sheet.SavePng(prefix+".png")==Error.Ok,"Saved native rendered species contact sheet");
            System.IO.File.WriteAllText(prefix+"_index.txt",manifest.ToString());
            using var process=System.Diagnostics.Process.GetCurrentProcess();
            process.Refresh();long peak=0;
            try{peak=process.PeakWorkingSet64;}catch(PlatformNotSupportedException){}
            GD.Print($"Species visual summary renderer={renderer} cases={cases.Count} process_peak_working_set_bytes={peak} tracked_bytes={OS.GetStaticMemoryUsage()}");
        }
        finally{view.QueueFree();ModelNaturalGenerator.ClearCache();await Frames();}
    }

    private async Task ScatterPicking()
    {
        var layer=new Node3D();AddChild(layer);
        try
        {
            using var source=new BoxMesh();
            using var instances=new MultiMesh{TransformFormat=MultiMesh.TransformFormatEnum.Transform3D,Mesh=source,InstanceCount=3};
            instances.SetInstanceTransform(0,new Transform3D(Basis.Identity,new Vector3(0,0,0)));
            instances.SetInstanceTransform(1,new Transform3D(Basis.Identity,new Vector3(0,0,-4)));
            instances.SetInstanceTransform(2,new Transform3D(Basis.Identity,new Vector3(4,0,0)));
            var batch=new MultiMeshInstance3D{Multimesh=instances};
            batch.SetMeta("kiwi_scatter_ids",new[]{"front","back","side"});layer.AddChild(batch);
            Vector3 origin=new(0,0,8);
            Check(ScatterViewportPicker.Pick(layer,origin,Vector3.Forward,origin,100)=="front",
                "Viewport ray selects the closest actual instance triangle");
            Check(ScatterViewportPicker.Pick(layer,origin,Vector3.Forward,origin,3)=="",
                "Terrain or other nearer geometry prevents picking occluded instances");
            instances.VisibleInstanceCount=2;
            Check(ScatterViewportPicker.Pick(layer,new Vector3(4,0,8),Vector3.Forward,origin,100)=="",
                "Hidden MultiMesh entries cannot be picked");
            layer.Position=Vector3.Right*10;
            Check(ScatterViewportPicker.Pick(layer,new Vector3(10,0,8),Vector3.Forward,origin,100)=="front",
                "Instance picking respects the composed layer transform");
            layer.Hide();
            Check(ScatterViewportPicker.Pick(layer,new Vector3(10,0,8),Vector3.Forward,origin,100)=="",
                "Invisible layers do not participate in picking");
            Check(ScatterRenderCells.TryCell(new Vector3(3e9f,0,-3e9f),1,out var cell)&&cell.X==3000000000L&&cell.Z==-3000000000L,
                "Render clusters retain 64-bit coordinates beyond the signed 32-bit range");
        }
        finally{layer.QueueFree();await Frames();}
    }

    private async Task Population()
    {
        using var model = new KiwiModelSession();
        model.add("Plant / Grass", new Settings { ["branches"] = 5 });
        const string path = "user://population_grass.res";
        if (ResourceSaver.Save(model.document, path) != Error.Ok) throw new InvalidOperationException("Could not save the grass fixture.");
        using var document = new KiwiEnvironmentDocument();
        using var terrain = new KiwiEnvironmentTerrain { dimensions = new Vector2(128, 128), amplitude = 0 };
        string terrainId = document.add_terrain(terrain).id;
        using var rules = new KiwiEnvironmentScatter
        {
            terrain_id = terrainId, palette = new GArray { new Settings { ["source"] = path } },
            budget = 20000, density = 2, minimum_distance = .3, region = new Rect2(-64, -64, 128, 128)
        };
        string layer = ScatterLayer(document, "20,000 grass clumps", rules).id;
        var view = WorldView(new Vector2I(400, 300), Colors.Black);
        try
        {
            Look(view, new Vector3(0, 60, 70), Vector3.Zero);
            long memory = (long)OS.GetStaticMemoryUsage();
            var runtime = new KiwiEnvironmentRuntime();
            view.AddChild(runtime);
            ulong started = Time.GetTicksUsec();
            runtime.configure(document);
            double elapsed = (Time.GetTicksUsec() - started) / 1000.0;
            var node = runtime.nodes[layer].As<Node3D>();
            var batches = node.GetChildren().OfType<MultiMeshInstance3D>().ToArray();
            int count = batches.Sum(item => item.Multimesh.InstanceCount);
            Check(count == 20000 && batches.Length == 1, "Twenty thousand grass clumps use one native instance batch");
            Check(node.GetChildCount() == 1, "Decorative populations avoid per-instance nodes and colliders");
            Settings Placements() => node.GetMeta("scatter_result").AsGodotDictionary()["placements"].AsGodotDictionary();
            var placements = Placements().Duplicate(true);
            runtime.sync();
            Check(Placements().RecursiveEqual(placements), "Unchanged sources retain the exact population");
            long delta = (long)OS.GetStaticMemoryUsage() - memory;
            Check(elapsed < 10000 && delta < 300000000, "Population generation and upload stay within the CPU and memory budgets");
            if (DisplayServer.GetName() != "headless")
            {
                ulong frameStart=Time.GetTicksUsec();
                using var frame = await Capture(view, 6);
                double frameMs=(Time.GetTicksUsec()-frameStart)/6000.0;
                int primitives = view.GetRenderInfo(Viewport.RenderInfoType.Visible, Viewport.RenderInfo.PrimitivesInFrame);
                Check(primitives > 20000, "Native rendering retains grass silhouettes at distant LOD");
                GD.Print($"Grass population capture_ms_per_requested_frame={frameMs:F2}");
                GD.Print($"Grass population rendered {primitives} primitives");
            }
            GD.Print($"Grass population count={count} batches={batches.Length} ms={elapsed:F2} tracked_bytes={delta}");
        }
        finally
        {
            view.QueueFree();
            await Frames();
            DirAccess.RemoveAbsolute(path);
        }
    }
}
