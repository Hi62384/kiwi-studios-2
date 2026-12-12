using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class ArchitectureAuthoringTest
{
    private async Task Uploads()
    {
        using var session = new KiwiEnvironmentSession();
        BuildingSession.add(session, Vector3.Zero, 6);
        int count = session.document.components.Count(item => item.mesh != null);
        var renderer = new KiwiEnvironmentRuntime { progressive = true, upload_budget_usec = 1 };
        AddChild(renderer);
        renderer.SetProcess(false);
        renderer.configure(session.environment()!);
        var canvas = new KiwiModelViewport { session = session, upload_budget_usec = 1 };
        var bridge = new EnvironmentActorRuntime { content = renderer };
        try
        {
            Check(count > 64 && renderer.pending_assets.Count == count, "Large building previews queue actual component uploads");
            Check(!bridge.physics_geometry_ready(), "Physics waits for generated collision uploads");
            renderer._Process(0);
            Check(renderer.pending_assets.Count == count - 1, "Tiny scheduling budget installs one real mesh per pass");
            for (int pass = 0; pass < count + 5 && renderer.pending_assets.Count > 0; pass++)
                renderer._Process(0);
            Check(renderer.pending_assets.Count == 0 && session.document.components.Where(item => item.mesh != null).All(item =>
                renderer.nodes[item.id].As<Node3D>().GetChildCount() > 0), "All native meshes and colliders eventually install");
            Check(bridge.physics_geometry_ready(), "Scene physics is ready after the structural upload");

            AddChild(canvas);
            canvas.SetProcess(false);
            canvas.sync();
            Check(canvas._pending_sync && canvas.signatures.Count == 1, "Model preview uses the same bounded upload policy");
            for (int pass = 0; pass <= count && canvas._pending_sync; pass++) canvas.sync();
            Check(!canvas._pending_sync && canvas.signatures.Count == count, "Scheduled uploads retain authored components");
            var state = session.document.hierarchy_state();
            var transforms = state["poses"].AsGodotDictionary();
            var visible = state["visible"].AsGodotDictionary();
            Check(session.document.components.All(item =>
                transforms[item.id].AsTransform3D().IsEqualApprox(session.document.world_transform(item)) &&
                visible[item.id].AsBool() == session.document.visible_component(item)), "Indexed hierarchy preserves transforms and visibility");
            var other = new KiwiEnvironmentDocument();
            var group = other.add_group("New source");
            renderer.configure(session.environment()!);
            renderer.pending_assets["stale"] = new Settings { ["node"] = renderer.nodes.Values.First(), ["item"] = session.document.components[0] };
            renderer.configure(other);
            renderer._Process(0);
            Check(renderer.pending_assets.Count == 0 && renderer.nodes.Count == 1 && renderer.nodes.ContainsKey(group.id),
                "Switching environments discards stale uploads");
        }
        finally
        {
            bridge.content = null;
            bridge.Free();
            canvas.QueueFree();
            renderer.QueueFree();
            await Frames();
        }
    }

    private void WeatherMaterialScale()
    {
        using var authored=NaturalMaterialEngine.create_spatial_material(NaturalMaterialEngine.defaults("stone/brick"));
        var shared=(ShaderMaterial)KiwiEnvironmentAssets.timeline_material(authored,true)!;
        Check(shared.Shader!=null&&!shared.Shader.Code.Contains("instance uniform vec3 kiwi_wet_surface")&&shared.Shader.GetMeta("kiwi_weather_material_uniform",false).AsBool(), "Dry architectural shaders do not allocate per-instance weather uniforms");
        using var mesh=new BoxMesh {Material=shared};
        var one=new MeshInstance3D {Mesh=mesh};var two=new MeshInstance3D {Mesh=mesh};var wetness=new EnvironmentShaderWetness();
        try
        {
            var response=new Vector3(.75f,.4f,.2f);wetness.Begin();wetness.Apply(one,0,response);wetness.Apply(two,0,response);wetness.Trim();
            var variant=one.GetSurfaceOverrideMaterial(0) as ShaderMaterial;
            Check(variant!=null&&variant==two.GetSurfaceOverrideMaterial(0)&&wetness.Variants==1&&variant.GetShaderParameter("kiwi_wet_surface").AsVector3()==response&&shared.GetShaderParameter("kiwi_wet_surface").AsVector3()==Vector3.Zero,"Wet surfaces share a material variant without mutating the dry source");
            shared.SetShaderParameter("roughness",.27);wetness.Begin();wetness.Apply(one,0,response);wetness.Apply(two,0,response);wetness.Trim();
            Check(variant!=null&&Math.Abs(variant.GetShaderParameter("roughness").AsDouble()-.27)<.001,"Live material changes propagate to shared wet variants");
            wetness.Reset();Check(one.GetSurfaceOverrideMaterial(0)==null&&two.GetSurfaceOverrideMaterial(0)==null&&wetness.Variants==0,"Drying removes overrides and releases unused weather material variants");
        }
        finally{wetness.Reset();one.Free();two.Free();shared.Dispose();}
    }

    private async Task Scale()
    {
        WeatherMaterialScale();
        long memory = (long)OS.GetStaticMemoryUsage();
        using var source = BuildingSource.rectangular(24, 32, 8);
        var layout = BuildingLayout.generate(source, 12, 2);
        Check(Valid(layout), "Eight-level constrained plan generates 96 rooms and hallways");
        ulong started = Time.GetTicksUsec();
        var result = BuildingGeometry.generate(layout["source"].As<BuildingSource>());
        double generation = (Time.GetTicksUsec() - started) / 1000.0;
        var document = result["document"].As<KiwiModelDocument>();
        Check(document != null && Valid(result) && document.components.Count > 500, "Large building has complete native component geometry");
        if (document == null) return;
        int vertices = 0;
        int faces = 0;
        int windows = 0;
        int solids = 0;
        started = Time.GetTicksUsec();
        foreach (var item in document.components)
        {
            var mesh = item.mesh;
            if (mesh == null) continue;
            vertices += mesh.vertices.Length;
            faces += mesh.faces.Count;
            string type = item.parameters.TryGetValue("architecture_type", out var value) ? value.AsString() : "";
            if (type == "window") windows++;
            if (type == "wall") solids += BuildingCollision.parts(mesh).Count;
        }
        double collisions = (Time.GetTicksUsec() - started) / 1000.0;
        Check(windows >= 96 && solids > 96 && vertices > 10000, "Repeated openings retain geometry and compound collision");
        var view = new SubViewport { OwnWorld3D = true, Size = new Vector2I(360, 360), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(view);
        try
        {
            started = Time.GetTicksUsec();
            view.AddChild(document.instantiate_model());
            double upload = (Time.GetTicksUsec() - started) / 1000.0;
            view.AddChild(new WorldEnvironment
            {
                Environment = new Godot.Environment
                {
                    BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(.04f, .06f, .09f),
                    AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = .4f
                }
            });
            view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-45, -30, 0) });
            var camera = new Camera3D { Position = new Vector3(34, 30, 40), Current = true };
            view.AddChild(camera);
            camera.LookAt(new Vector3(0, 12, 0));
            await Frames(5);
            if (DisplayServer.GetName() != "headless")
            {
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var pixels = view.GetTexture().GetImage();
                var colors = new HashSet<uint>();
                for (int y = 0; y < 360; y += 6)
                for (int x = 0; x < 360; x += 6)
                    colors.Add(pixels.GetPixel(x, y).ToRgba32());
                Check(colors.Count > 20, "Eight-level building renders through the actual viewport");
                pixels.SavePng("user://architecture_eight_levels.png");
            }
            GD.Print($"Architecture scale components={document.components.Count} vertices={vertices} faces={faces} windows={windows} solids={solids} generation_ms={generation:F2} collision_ms={collisions:F2} native_upload_ms={upload:F2} tracked_bytes={(long)OS.GetStaticMemoryUsage() - memory}");
        }
        finally
        {
            view.QueueFree();
            await Frames();
        }
    }

    private async Task BuildingStream()
    {
        using var authored = BuildingSource.rectangular(8, 10, 2, false);
        authored.source_id = "streamed-building";
        using var document = new KiwiEnvironmentDocument();
        using var source = new WorldSource { building_detail_distance = 80, max_active_buildings = 4 };
        using var climate = new EnvironmentClimate
        {
            ground_snow_enabled = true, roof_snow_enabled = true, ground_initial_snow = .75, temperature = -8
        };
        document.climate = climate;
        var world = new KiwiModelComponent { id = "stream-world", title = "World", parameters = new Settings { ["world_source"] = source } };
        document.components.Add(world);
        document.component_settings[world.id] = new Settings { ["kind"] = "group" };
        var shell = WorldBuildingMassingApi.mesh(authored);
        var item = new KiwiModelComponent
        {
            id = authored.source_id, title = "Streamed building", parent_id = world.id, mesh = shell, parameters = new Settings
            {
                ["architecture_source"] = authored, ["architecture_type"] = "building", ["architecture_owner"] = authored.source_id,
                ["world_lazy_building"] = true, ["world_owner"] = world.id, ["_architecture_mesh"] = BuildingGeometry.mesh_key(shell),
                ["_architecture_materials"] = new GArray()
            }
        };
        document.components.Add(item);
        document.component_settings[item.id] = new Settings { ["kind"] = "building", ["collision"] = true };
        Check(document.validate().Length == 0, "A massing shell keeps a valid editable building source");
        string path = $"user://lazy_building_{ActorData.new_id()}.tres";
        var view = new SubViewport { OwnWorld3D = true, Size = new Vector2I(480, 360), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(view);
        var runtime = new KiwiEnvironmentRuntime();
        try
        {
            var saved = ResourceSaver.Save(document, path);
            using var loaded = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && loaded != null && loaded.component_kind(item.id) == "building" &&
                loaded.component(item.id)!.parameters["world_lazy_building"].AsBool(), "Massing preserves editable source through save and reopen");
            var camera = new Camera3D { Position = new Vector3(0, 8, 16), Current = true };
            view.AddChild(camera);
            camera.LookAt(Vector3.Zero);
            view.AddChild(runtime);
            runtime.configure(document);
            async Task<bool> Complete(bool collision, ulong timeout)
            {
                ulong deadline = Time.GetTicksMsec() + timeout;
                while (!runtime.geometry_ready(collision) && Time.GetTicksMsec() < deadline) await Frames();
                return runtime.geometry_ready(collision);
            }
            bool ready = await Complete(false, 15000);
            var node = runtime.nodes[item.id].As<Node3D>();
            var massing = node.GetNodeOrNull<MeshInstance3D>("BuildingDistanceShell");
            var detail = node.GetNodeOrNull<KiwiEnvironmentRuntime>("BuildingDetail");
            Check(ready && detail?.nodes.Count > 1 && massing?.Visible == false, "Nearby buildings replace coarse massing with native detail");
            int SnowSurfaces()
            {
                using var weather = climate.evaluate(camera.Position, .5);
                runtime.update_weather_particles(weather, camera);
                return node.FindChildren("*", "MeshInstance3D", owned: false).OfType<MeshInstance3D>()
                    .Count(mesh => mesh.Name.ToString().StartsWith("Weather Snow", StringComparison.Ordinal) && mesh.IsVisibleInTree());
            }
            int nearbySnow = SnowSurfaces();
            Check(nearbySnow > 0, "Streamed roof meshes inherit roof snow from the parent environment");
            int initial = runtime.building_stream.builds;
            camera.Position = new Vector3(0, 0, 82);
            runtime.geometry_ready(false);
            await Frames();
            Check(node.GetNodeOrNull<KiwiEnvironmentRuntime>("BuildingDetail") != null && massing?.Visible == false && runtime.building_stream.builds == initial,
                "A small movement past the LOD boundary retains detail without generating another building");
            camera.Position = new Vector3(0, 0, 500);
            runtime.geometry_ready(false);
            await Frames();
            Check(node.GetNodeOrNull<KiwiEnvironmentRuntime>("BuildingDetail") == null && massing!.Visible &&
                runtime.building_stream.cache_bytes > 0, "Distant detail releases the render nodes while retaining the bounded cache");
            Check(SnowSurfaces() == 0, "Unloading streamed roof detail clears its weather overlay");
            camera.Position = new Vector3(0, 8, 16);
            Check(await Complete(false, 5000) && runtime.building_stream.builds == initial, "Returning near reuses generated detail");
            Check(nearbySnow > 0 && SnowSurfaces() == nearbySnow, "Returning restores the same roof snow on regenerated render nodes");
            camera.Position = new Vector3(0, 0, 500);
            ready = await Complete(true, 15000);
            detail = node.GetNodeOrNull<KiwiEnvironmentRuntime>("BuildingDetail");
            bool hasCollider = detail?.FindChildren("*", "CollisionShape3D", owned: false).OfType<CollisionShape3D>()
                .Any(collider => collider.Shape != null) == true;
            Check(ready && detail?.Visible == false && hasCollider && massing?.Visible == true,
                "Physics retains full distant collision while the visible shell stays coarse");
        }
        finally
        {
            runtime.building_stream.dispose();
            view.QueueFree();
            await Frames();
            DirAccess.RemoveAbsolute(path);
        }
    }
}
