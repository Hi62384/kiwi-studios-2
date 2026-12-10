using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class TerrainRuntimeTest
{
    private SubViewport RenderView(Vector2I size)
    {
        var view = new SubViewport { OwnWorld3D = true, Size = size, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(view);
        view.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Black,
                AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 1
            }
        });
        return view;
    }

    private static Camera3D Camera(SubViewport view, Vector3 position, Vector3 target)
    {
        var camera = new Camera3D { Position = position, Current = true };
        view.AddChild(camera);
        camera.LookAt(target);
        return camera;
    }

    private static KiwiEnvironmentRuntime Install(SubViewport view, KiwiEnvironmentDocument document)
    {
        var runtime = new KiwiEnvironmentRuntime();
        view.AddChild(runtime);
        runtime.configure(document);
        return runtime;
    }

    private async Task RenderFrames(int count)
    {
        for (int i = 0; i < count; i++)
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
    }

    private static MeshInstance3D Chunk(KiwiEnvironmentRuntime runtime, string id, string name = "Chunk_0_0") =>
        runtime.nodes[id].As<Node3D>().GetNode<MeshInstance3D>(name);

    private static MeshInstance3D Water(KiwiEnvironmentRuntime runtime, string id) =>
        runtime.nodes[id].As<Node3D>().GetNode<MeshInstance3D>("Water");

    private static Vector3[] CollisionFaces(MeshInstance3D chunk) =>
        ((ConcavePolygonShape3D)chunk.GetNode<CollisionShape3D>("Collision/Shape").Shape).GetFaces();

    private static int[] CaveIndices(KiwiEnvironmentTerrain terrain) =>
        terrain.volume_chunks[Vector2I.Zero].AsGodotDictionary()["indices"].AsInt32Array();

    private async Task CaveRuntime()
    {
        using var terrain = Terrain();
        var center = new Vector3(0, -3, 0);
        using var cave = new KiwiTerrainCave
        {
            radius = 1.5, radius_variation = 0, roughness = 0, chambers = new[] { new Vector4(0, -3, 0, 2) }
        };
        cave.paths.Add(new Vector3[] { new(0, 1, -6), center });
        terrain.caves.Add(cave);
        Check(terrain.prepare_volumes() && terrain.volumes_valid() && terrain.volume_chunks_rebuilt == 1,
            "Only the affected native chunk prepares persistent cave data");
        using var document = new KiwiEnvironmentDocument();
        string id = document.add_terrain(terrain).id;
        var view = RenderView(new Vector2I(240, 180));
        const string path = "user://terrain-cave.tres";
        try
        {
            var runtime = Install(view, document);
            var chunk = Chunk(runtime, id);
            var faces = chunk.Mesh.GetFaces();
            Check(faces.Length > 0 && CollisionFaces(chunk).SequenceEqual(faces), "Native rendering and physics use identical cave triangles");
            float RayWallX()
            {
                using var triangles = chunk.Mesh.GenerateTriangleMesh();
                var result = triangles.IntersectRay(center, Vector3.Right);
                return result.TryGetValue("position", out var hit) ? hit.AsVector3().X : float.NaN;
            }
            Check(RayWallX() is > 1.8f and < 2.2f, "An interior ray hits the actual cave wall");
            Camera(view, center, new Vector3(0, -3, 2));
            if (DisplayServer.GetName() != "headless")
            {
                await RenderFrames(5);
                using var image = view.GetTexture().GetImage();
                var pixel = image.GetPixel(120, 90);
                Check(pixel.G > .15f && pixel.G > pixel.B, "A camera inside the cave renders the interior");
            }
            var cached = CaveIndices(terrain);
            Check(terrain.prepare_volumes() && terrain.volume_chunks_rebuilt == 0, "Unchanged volumes reuse their derived cache");
            cave.edits.Add(new Settings { ["center"] = new Vector3(3, -3, 0), ["radius"] = 2.0, ["fill"] = false });
            Check(!terrain.volumes_valid() && terrain.prepare_volumes() && terrain.volume_chunks_rebuilt == 1,
                "A local dig invalidates and remeshes one chunk");
            runtime.sync();
            Check(RayWallX() > 4.7, "Digging widens the real wall");
            int full = chunk.Mesh.GetFaces().Length;
            runtime.cave_cutaway = true;
            runtime.sync();
            int cutaway = chunk.Mesh.GetFaces().Length;
            Check(cutaway < full && cutaway > 0, "Cutaway hides the ground and keeps cave geometry");
            runtime.cave_cutaway = false;
            runtime.sync();
            Check(chunk.Mesh.GetFaces().Length == full, "Leaving cutaway restores all terrain");
            var saved = ResourceSaver.Save(document, path);
            using var loaded = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var reopened = (KiwiEnvironmentTerrain)loaded.terrain(id)!;
            Check(saved == Error.Ok && reopened.volumes_valid() && CaveIndices(reopened).SequenceEqual(CaveIndices(terrain)) &&
                reopened.caves[0].As<KiwiTerrainCave>().edits.Count == 1, "Save and reopen preserve cave edits and cached geometry");
            Check(!cached.SequenceEqual(CaveIndices(terrain)), "A dig changes cave topology");
        }
        finally
        {
            await Remove(view);
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task WaterRuntime()
    {
        using var settings = new KiwiTerrainHydrology { automatic_rivers = false, automatic_lakes = false, ocean_enabled = true };
        using var source = Terrain();
        source.base_height = -1;
        source.hydrology = settings;
        using var job = new EnvironmentGenerationJob();
        job.start(source, new Settings(), false);
        while (!job.complete()) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        job.collect();
        var terrain = (KiwiEnvironmentTerrain)job.terrain!;
        Check(job.error.Length == 0 && terrain.water_valid() && job.mesh != null && source.water_data.Count == 0,
            "Worker publishes hydrology without mutating its source");
        using var document = new KiwiEnvironmentDocument();
        string id = document.add_terrain(terrain).id;
        var view = RenderView(new Vector2I(240, 180));
        const string path = "user://terrain-water.tres";
        try
        {
            var runtime = Install(view, document);
            var water = Water(runtime, id);
            var chunk = Chunk(runtime, id);
            Check(water.Mesh.GetSurfaceCount() == 1 && water.GetChildCount() == 0 &&
                water.GetMeta("kiwi_physics_excluded", false).AsBool(), "Water is a separate native surface excluded from solid collision");
            Check(CollisionFaces(chunk).SequenceEqual(chunk.Mesh.GetFaces()), "Carved terrain retains matching collision");
            var sample = terrain.water_at(new Vector3(0, -.5f, 0));
            Check(sample.Count > 0 && sample["inside"].AsBool() && Math.Abs(sample["depth"].AsDouble() - 1) < .0001 &&
                sample["surface"].AsVector3() == Vector3.Zero, "Water queries return true surface, depth and submerged state");
            var hydrology = (KiwiTerrainHydrology)terrain.hydrology!;
            var mesh = water.Mesh;
            hydrology.water_color = new Color(1, .1f, .1f);
            runtime.sync();
            Check(water.Mesh == mesh && ((ShaderMaterial)water.MaterialOverride).GetShaderParameter("liquid_color").AsColor() == hydrology.water_color,
                "Appearance edits keep the existing water geometry");
            Camera(view, new Vector3(0, 6, 6), Vector3.Zero);
            if (DisplayServer.GetName() != "headless")
            {
                await RenderFrames(5);
                using var image = view.GetTexture().GetImage();
                var pixel = image.GetPixel(120, 90);
                Check(pixel.R > pixel.B * 1.3f && pixel.R > .1, "Rendered camera observes the colored water surface");
            }

            int[] Indices(KiwiEnvironmentTerrain input) => input.water_data["mesh"].AsGodotDictionary()["indices"].AsInt32Array();
            var saved = ResourceSaver.Save(document, path);
            using var reopened = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var restored = (KiwiEnvironmentTerrain)reopened.terrain(id)!;
            Check(saved == Error.Ok && restored.water_valid() && Indices(restored).SequenceEqual(Indices(terrain)),
                "Saved environment preserves water geometry and drainage");
            var actor = new EnvironmentActorRuntime();
            AddChild(actor);
            try
            {
                actor.source_document = document;
                var content = (KiwiEnvironmentRuntime)actor.content!;
                content.configure(document);
                actor.set_active(true);
                actor.Position = new Vector3(10, 2, 0);
                actor.Scale = Vector3.One * 2;
                var world = actor.water_at(new Vector3(10, 1, 0));
                Check(world.Count > 0 && world["inside"].AsBool() && world["surface"].AsVector3().IsEqualApprox(new Vector3(10, 2, 0)) &&
                    Mathf.IsEqualApprox(world["depth"].AsDouble(), 2), "Scene instance transforms its water surface and depth");
                var material = (ShaderMaterial)Water(content, id).MaterialOverride;
                double LiquidTime() => material.GetShaderParameter("liquid_time").AsDouble();
                actor.set_timeline_time(2.5);
                Check(Mathf.IsEqualApprox(LiquidTime(), 2.5), "Scene water uses the exact timeline time");
                actor.set_timeline_time(.25);
                Check(Mathf.IsEqualApprox(LiquidTime(), .25), "Rewinding resets the liquid time");
                content.progressive = true;
                content._Process(.5);
                Check(Mathf.IsEqualApprox(LiquidTime(), .25), "Progressive uploads preserve paused liquid time");
            }
            finally
            {
                await Remove(actor);
            }
            var delta = terrain.water_delta.ToArray();
            Check(terrain.prepare_water() && terrain.water_delta.SequenceEqual(delta), "Repeated preparation does not carve the channel twice");
            hydrology.enabled = false;
            runtime.sync();
            Check(!water.Visible && terrain.water_at(Vector3.Zero).Count == 0, "Disabling removes water from view and queries");
        }
        finally
        {
            await Remove(view);
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task LevelOfDetail()
    {
        using var terrain = new KiwiEnvironmentTerrain { amplitude = 4 };
        terrain.prepare();
        using var mesh = terrain.chunk_mesh(Vector2I.Zero);
        var arrays = mesh.SurfaceGetArrays(0);
        var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var indices = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
        bool IsBorder(Vector3 point) => Mathf.IsEqualApprox(point.X, -16) || Mathf.IsZeroApprox(point.X) ||
            Mathf.IsEqualApprox(point.Z, -16) || Mathf.IsZeroApprox(point.Z);
        var boundaries = indices.Where(index => IsBorder(vertices[index])).ToHashSet();
        var levels = mesh.GetMeta("environment_lods").AsGodotArray()[0].AsGodotDictionary();
        bool valid = levels.Count > 0;
        int smallest = indices.Length;
        foreach (var level in levels.Values)
        {
            var reduced = level.AsInt32Array();
            smallest = Math.Min(smallest, reduced.Length);
            valid &= reduced.All(index => index >= 0 && index < vertices.Length) && boundaries.IsSubsetOf(reduced);
        }
        Check(valid && smallest < indices.Length / 2, "LOD reduces triangle counts while retaining shared boundary vertices");
        using var document = new KiwiEnvironmentDocument();
        string id = document.add_terrain(terrain).id;
        var view = RenderView(new Vector2I(400, 300));
        try
        {
            var camera = Camera(view, new Vector3(0, 25, 25), Vector3.Zero);
            var runtime = Install(view, document);
            var chunk = Chunk(runtime, id);
            Check(CollisionFaces(chunk).Length == 32 * 32 * 6, "Physics keeps full collision triangles independently of LOD");
            terrain.lod_bias = .5;
            terrain.render_distance = 100;
            runtime.sync();
            Check(Mathf.IsEqualApprox(chunk.LodBias, .5f) && Mathf.IsEqualApprox(chunk.VisibilityRangeEnd, 100) &&
                chunk.VisibilityRangeEndMargin > 0, "LOD and render-distance settings reach native geometry");
            if (DisplayServer.GetName() != "headless")
            {
                terrain.render_distance = 0;
                runtime.sync();
                view.MeshLodThreshold = 0;
                await RenderFrames(5);
                int Primitives() => view.GetRenderInfo(Viewport.RenderInfoType.Visible, Viewport.RenderInfo.PrimitivesInFrame);
                int high = Primitives();
                view.MeshLodThreshold = 1000;
                await RenderFrames(5);
                int low = Primitives();
                Check(high > 2000 && low < high * .7, "The renderer submits fewer triangles with coarse LOD");
                GD.Print($"Terrain primitives full={high} coarse={low}");
            }

            var diagnostics=new TerrainViewportDiagnostics();
            var originalDraw=view.DebugDraw;float originalThreshold=view.MeshLodThreshold;
            diagnostics.ApplyLod(view,TerrainViewportDiagnostics.FullMode);
            Check(view.MeshLodThreshold==0,"Full-detail diagnostics disable automatic LOD only in the editor viewport");
            diagnostics.ApplyLod(view,TerrainViewportDiagnostics.LodMode);
            Check(view.MeshLodThreshold>0&&(RenderingServer.GetCurrentRenderingMethod()!="forward_plus"||view.DebugDraw==Viewport.DebugDrawEnum.Wireframe),
                "LOD diagnostics use the native renderer wireframe and automatic threshold");
            diagnostics.ApplyLod(view,"Off");
            Check(view.DebugDraw==originalDraw&&view.MeshLodThreshold==originalThreshold,"Leaving LOD diagnostics restores previous viewport settings");
            var terrainNode=runtime.nodes[id].As<Node3D>();
            Image? baseline=null;
            if(DisplayServer.GetName()!="headless")
            {
                await RenderFrames(3);baseline=view.GetTexture().GetImage();
            }
            diagnostics.SyncCollision(view,terrainNode,camera);
            Check(diagnostics.CollisionChunks==4&&diagnostics.CollisionTriangles==4*32*32*2,"Collision diagnostics read the actual active concave shapes");
            var actual=CollisionFaces(chunk);
            var wire=TerrainViewportDiagnostics.WireVertices(actual);
            Check(wire.Length==actual.Length*2&&wire[0]==actual[0]&&wire[1]==actual[1]&&wire[2]==actual[1]&&wire[3]==actual[2]&&wire[4]==actual[2]&&wire[5]==actual[0],
                "Collision wire vertices reproduce the physics triangle edges exactly");
            var debugRoot=view.GetNodeOrNull<Node3D>("TerrainCollisionDebug");
            Check(debugRoot!=null&&debugRoot.GetChildCount()==4&&terrainNode.GetChildCount()==4,"Debug lines stay outside the reusable terrain hierarchy");
            if(debugRoot!=null)
            {
                var debugVisual=debugRoot.GetNode<MeshInstance3D>("Collision_"+chunk.GetInstanceId());
                var uploaded=debugVisual.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                Check(uploaded.SequenceEqual(wire)&&debugVisual.GlobalTransform==chunk.GetNode<CollisionShape3D>("Collision/Shape").GlobalTransform,
                    "Uploaded collision wire geometry uses the live collider's exact vertices and transform");
                var initialMesh=debugVisual.Mesh;
                diagnostics.SyncCollision(view,terrainNode,camera);
                Check(debugVisual.Mesh==initialMesh,"Unchanged collision previews reuse the existing GPU mesh");
            }
            if(baseline!=null)
            {
                using(baseline)
                {
                    await RenderFrames(3);using var debugFrame=view.GetTexture().GetImage();
                    int changed=0;for(int y=0;y<debugFrame.GetHeight();y+=3)for(int x=0;x<debugFrame.GetWidth();x+=3)
                    {var before=baseline.GetPixel(x,y);var after=debugFrame.GetPixel(x,y);if(after.G>before.G+.15f&&after.B>before.B+.1f)changed++;}
                    Check(changed>10,"The actual camera displays cyan collision geometry");
                }
            }
            var collisionBody=chunk.GetNode<StaticBody3D>("Collision");collisionBody.CollisionLayer=0;
            diagnostics.SyncCollision(view,terrainNode,camera);
            Check(diagnostics.CollisionChunks==3,"Disabled colliders are excluded from the diagnostic");
            collisionBody.CollisionLayer=1;
            diagnostics.ClearCollision();
            Check(diagnostics.CollisionTriangles==0&&diagnostics.CollisionChunks==0,"Closing collision diagnostics releases preview meshes");
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            Check(view.GetNodeOrNull<Node3D>("TerrainCollisionDebug")==null,"Closing collision diagnostics removes the temporary scene nodes");

            var progressive = new KiwiEnvironmentRuntime { progressive = true, upload_budget_usec = 1, priority_camera = camera };
            view.AddChild(progressive);
            camera.Position = new Vector3(14, 8, 14);
            progressive.configure(document);
            progressive._Process(0);
            Check(Chunk(progressive, id, "Chunk_1_1").Mesh != null && progressive.chunks_rebuilt == 1,
                "Progressive uploads prioritize the chunk nearest the camera");
            terrain.lod_enabled = false;
            using var full = terrain.chunk_mesh(Vector2I.Zero);
            Check(!full.HasMeta("environment_lods") && full.GetFaces().Length == mesh.GetFaces().Length,
                "Disabling LOD restores the full resolution source");
        }
        finally
        {
            await Remove(view);
        }
    }

    private async Task CliffTexture()
    {
        using var terrain = new KiwiEnvironmentTerrain { resolution = 65, dimensions = new Vector2(16, 16) };
        using var generation = KiwiTerrainGenerator.preset(0);
        generation.layers = new GArray { new Settings { ["type"] = "Cliff", ["height"] = 4.0, ["width"] = 4.0, ["length"] = 20.0 } };
        terrain.generation = generation;
        using var document = new KiwiEnvironmentDocument();
        string id = document.add_terrain(terrain).id;
        using var image = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
        for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
            image.SetPixel(x, y, (x / 2 + y / 2) % 2 == 0 ? Colors.White : Colors.Black);
        image.GenerateMipmaps();
        var ground = new StandardMaterial3D { AlbedoTexture = ImageTexture.CreateFromImage(image), Uv1Triplanar = true };
        var mask = terrain.material_mask;
        Array.Fill(mask, .5f);
        terrain.material_mask = mask;
        var settings = document.component_settings[id].AsGodotDictionary();
        settings["material"] = ground;
        settings["paint_material"] = ground.Duplicate(true);
        var view = RenderView(new Vector2I(400, 300));
        try
        {
            var runtime = Install(view, document);
            Camera(view, new Vector3(-8, 2, 0), new Vector3(0, 2, 0));
            if (DisplayServer.GetName() != "headless")
            {
                await RenderFrames(6);
                using var rendered = view.GetTexture().GetImage();
                static int Edges(float[] values)
                {
                    float min = values.Min();
                    float max = values.Max();
                    if (max - min < .1f) return 0;
                    float middle = (min + max) * .5f;
                    return values.Skip(1).Zip(values).Count(pair => (pair.First >= middle) != (pair.Second >= middle));
                }
                int horizontal = Edges(Enumerable.Range(160, 80).Select(x => rendered.GetPixel(x, 150).Luminance).ToArray());
                int vertical = Edges(Enumerable.Range(110, 80).Select(y => rendered.GetPixel(200, y).Luminance).ToArray());
                double ratio = horizontal / (double)Math.Max(1, vertical);
                Check(horizontal > 8 && vertical > 8 && ratio > .7 && ratio < 1.4, "Checker spacing stays even on a steep rendered cliff");
                GD.Print($"Cliff checker edges horizontal={horizontal} vertical={vertical}");
            }
            Check(Chunk(runtime, id).GetSurfaceOverrideMaterial(0) is ShaderMaterial, "Steep terrain uses the shared triplanar shader");
        }
        finally
        {
            await Remove(view);
        }
    }

    private async Task CaveBiomes()
    {
        using var terrain = Terrain();
        terrain.voxel_height = .25;
        using var cave = new KiwiTerrainCave { roughness = 0, chambers = new[] { new Vector4(0, -3, 0, 2) } };
        terrain.caves.Add(cave);
        using var biomes = new KiwiTerrainBiomes();
        terrain.biomes = biomes;
        using var rendererCapabilities = new TerrainBiomeRender();
        int surfaceCount = Math.Max(1, rendererCapabilities.capacity() - 3);
        for (int index = 0; index < surfaceCount; index++)
        {
            var surface = KiwiTerrainBiomes.starter(0);
            surface["id"] = index == 0 ? "grassland" : $"surface{index}";
            surface["materials"] = new GArray { new StandardMaterial3D() };
            biomes.definitions.Add(surface);
        }
        void Rule(int index, string surface, Color color)
        {
            var rule = KiwiTerrainBiomes.cave_starter(index);
            rule["surface_type"] = surface;
            if (surface == "ceiling") rule["submersion"] = new Vector2(-10000, 10000);
            rule["materials"].AsGodotArray()[0].As<BaseMaterial3D>().AlbedoColor = color;
            biomes.definitions.Add(rule);
        }
        Rule(0, "floor", Colors.Red);
        Rule(1, "wall", Colors.Green);
        Rule(2, "ceiling", Colors.Blue);
        terrain.prepare();
        terrain.prepare_biomes();
        terrain.prepare_volumes();
        Check(terrain.prepare_cave_biomes() && terrain.cave_biomes_valid() && terrain.cave_biome_data.Count > 0,
            "Bounded 3D cave climate evaluates independently from outdoor biomes");
        var floorPoint = new Vector3(0, -4.8f, 0);
        var floorWeights = terrain.cave_biome_at(floorPoint);
        var wall = terrain.cave_biome_at(new Vector3(1.8f, -3, 0));
        var ceiling = terrain.cave_biome_at(new Vector3(0, -1.2f, 0));
        static double Weight(Settings values, string key) => values.TryGetValue(key, out var value) ? value.AsDouble() : 0;
        Check(Weight(floorWeights, "cave_dry") > .9 && Weight(wall, "cave_damp") > .9 && Weight(ceiling, "cave_flooded") > .9,
            "Continuous cave suitability distinguishes floors, walls and ceilings");
        Check(!terrain.biome_data["weights"].AsGodotDictionary().ContainsKey("cave_dry") &&
            terrain.biome_at(Vector2.Zero).ContainsKey("grassland"), "Cave rules leave outdoor biomes independent");
        const string path = "user://cave-biomes.res";
        try
        {
            var saved = ResourceSaver.Save(terrain, path, ResourceSaver.SaverFlags.Compress);
            using var loaded = ResourceLoader.Load<KiwiEnvironmentTerrain>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && loaded.cave_biomes_valid() && loaded.cave_biome_at(floorPoint).RecursiveEqual(floorWeights),
                "Saving and reopening preserves 3D cave climate and normalized weights");
            if (DisplayServer.GetName() != "headless")
            {
                using var document = new KiwiEnvironmentDocument();
                string id = document.add_terrain(terrain).id;
                var view = RenderView(new Vector2I(240, 180));
                try
                {
                    var runtime = Install(view, document);
                    var material = (ShaderMaterial)Chunk(runtime, id).GetSurfaceOverrideMaterial(0);
                    Check(material.GetShaderParameter("has_cave_fields").AsBool() &&
                        material.GetShaderParameter("cave_weights").As<Texture3D>().GetDepth() == terrain.cave_biome_data["size"].AsVector3I().Z,
                        "Native shader receives the actual 3D cave material textures");
                    var camera = new Camera3D { Position = new Vector3(0, -3, 0), Current = true };
                    view.AddChild(camera);
                    camera.LookAt(new Vector3(0, -5, 0), Vector3.Forward);
                    await RenderFrames(5);
                    using var floor = view.GetTexture().GetImage();
                    camera.LookAt(new Vector3(0, -1, 0), Vector3.Forward);
                    await RenderFrames(4);
                    using var roof = view.GetTexture().GetImage();
                    var floorPixel = floor.GetPixel(120, 90);
                    var roofPixel = roof.GetPixel(120, 90);
                    Check(floorPixel.R > floorPixel.B * 1.5f && roofPixel.B > roofPixel.R * 1.5f,
                        "Camera renders different cave floor and ceiling materials at the same X/Z position");
                    using var job = new KiwiTerrainBake();
                    using var baked = await BakeResult(job, runtime, id);
                    Check(baked != null && baked.validate().Length == 0, "Cave material volumes survive editable terrain baking");
                }
                finally
                {
                    await Remove(view);
                }
            }
            biomes.definitions[surfaceCount].AsGodotDictionary()["surface_type"] = "ceiling";
            Check(!terrain.cave_biomes_valid(), "Changing a cave rule invalidates derived climate");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
    }
}
