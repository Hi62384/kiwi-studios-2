using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class WorldAuthoringTest
{
    private async Task WorldRendering()
    {
        using var session = new KiwiEnvironmentSession();
        var owner = KiwiWorldSession.add(session)!;
        Source(owner).render_distance = 180;
        var document = session.environment()!;
        using var terrain = new KiwiEnvironmentTerrain { dimensions = new Vector2(256, 256), resolution = 33 };
        var ground = document.add_terrain(terrain);
        ground.visible = false;
        using var model = new KiwiModelDocument();
        var sphere = new KiwiModelComponent
        {
            id = "sphere",
            mesh = KiwiModelPrimitives.create("Sphere", new Settings { ["segments"] = 48, ["radius"] = 2.0 })
        };
        model.components.Add(sphere);
        var solid = new KiwiModelComponent
        {
            id = "world-mesh", parent_id = owner.id, mesh = sphere.mesh,
            parameters = new Settings { ["world_owner"] = owner.id }
        };
        document.components.Add(solid);
        document.component_settings[solid.id] = new Settings { ["kind"] = "asset", ["collision"] = true };
        using var scatter = new KiwiEnvironmentScatter
        {
            terrain_id = ground.id,
            palette = new GArray { new Settings { ["source"] = model, ["weight"] = 1.0 } },
            region = new Rect2(-80, -80, 160, 160),
            use_anchors = true, render_cluster_size = 16, render_distance = 140, lod_enabled = true, minimum_distance = 0.1
        };
        for (int z = -1; z <= 1; z++)
        for (int x = -1; x <= 1; x++)
            scatter.anchor_points.Add(new Transform3D(Basis.Identity, new Vector3(x * 24, 0, z * 24)));
        var layer = document.add_group("Clustered spheres");
        layer.parent_id = owner.id;
        document.component_settings[layer.id] = new Settings { ["kind"] = "scatter", ["scatter"] = scatter };
        var scatterResult = scatter.generate(terrain);
        long signature = scatter.signature();
        var view = new SubViewport { OwnWorld3D = true, Size = new Vector2I(640, 480), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(view);
        var camera = new Camera3D { Position = new Vector3(0, 28, 75) };
        view.AddChild(camera);
        camera.LookAt(Vector3.Zero);
        camera.MakeCurrent();
        var runtime = new KiwiEnvironmentRuntime();
        view.AddChild(runtime);
        const string path = "user://world_rendering_test.res";
        try
        {
            runtime.configure(document);
            Node3D ScatterNode() => runtime.nodes[layer.id].As<Node3D>();
            MultiMeshInstance3D[] Clusters() => ScatterNode().FindChildren("*", "MultiMeshInstance3D", owned: false).OfType<MultiMeshInstance3D>().ToArray();
            var batches = Clusters();
            var poses = new List<Vector3>();
            foreach (var batch in batches)
            for (int index = 0; index < batch.Multimesh.InstanceCount; index++)
                poses.Add(batch.Transform * batch.Multimesh.GetInstanceTransform(index).Origin);
            var placed = scatterResult["batches"].AsGodotDictionary().Values
                .SelectMany(value => value.AsGodotArray()).Select(value => value.AsTransform3D()).ToArray();
            Check(batches.Length == 9 && poses.Count == 9 && placed.Length == 9 &&
                placed.All(pose => poses.Any(point => point.IsEqualApprox(pose.Origin))), "Native clusters preserve every authored transform");
            Check(batches.All(batch => batch.Multimesh.Mesh.HasMeta("environment_lods") && batch.VisibilityRangeEnd == 140) &&
                runtime.errors.Length == 0, "Clusters use native LOD indices and independent fading distances");
            var visual = runtime.nodes[solid.id].As<Node3D>().GetChild<MeshInstance3D>(0);
            var original = solid.mesh!.vertices.ToArray();
            var collider = visual.GetNode<Node3D>("Collision").GetChild<CollisionShape3D>(0);
            Check(visual.Mesh.HasMeta("environment_lods") && visual.VisibilityRangeEnd == 180 &&
                collider.Shape is ConcavePolygonShape3D shape && shape.GetFaces().Length == visual.Mesh.GetFaces().Length &&
                solid.mesh.vertices.SequenceEqual(original), "World assets retain full collision and authored geometry while rendering LOD");
            var cached = ScatterNode().GetMeta("scatter_result").AsGodotDictionary();
            scatter.render_cluster_size = 32;
            scatter.lod_bias = 0.5;
            scatter.render_distance = 90;
            runtime.sync();
            batches = Clusters();
            Check(scatter.signature() == signature && cached.RecursiveEqual(ScatterNode().GetMeta("scatter_result").AsGodotDictionary()) &&
                batches.Length is > 0 and < 9 && batches.All(batch => batch.LodBias == 0.5f && batch.VisibilityRangeEnd == 90),
                "Cluster and detail edits reuse the scatter placements");
            if (DisplayServer.GetName() != "headless")
            {
                async Task<int> Primitives(float threshold)
                {
                    view.MeshLodThreshold = threshold;
                    for (int frame = 0; frame < 5; frame++) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    return view.GetRenderInfo(Viewport.RenderInfoType.Visible, Viewport.RenderInfo.PrimitivesInFrame);
                }
                int high = await Primitives(0), low = await Primitives(1000);
                Check(high > 1000 && low < high * 0.7, $"Native LOD reduces real rendered primitives from {high} to {low}");
            }
            Error saved = ResourceSaver.Save(document, path);
            using var loaded = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var restored = loaded?.component_settings[layer.id].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>();
            Check(saved == Error.Ok && restored?.render_cluster_size == 32 && Source(loaded!.component(owner.id)!).render_distance == 180,
                "Render distance and cluster settings survive reopening");
        }
        finally
        {
            view.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            DirAccess.RemoveAbsolute(path);
        }
        await RoadAssetStreaming();
    }

    private async Task RoadAssetStreaming()
    {
        using var document=new KiwiEnvironmentDocument();
        using var source=new WorldSource {world_id="road-stream-fixture",render_distance=64};
        var root=WorldRoot(document,source);
        using var shared=KiwiModelPrimitives.box(new Vector3(1,.25f,1));
        Check(KiwiEnvironmentRuntime.StreamUploadBudget(4000,1.0/60,true)==4000&&
            KiwiEnvironmentRuntime.StreamUploadBudget(4000,.15,true)>=64000&&
            KiwiEnvironmentRuntime.StreamUploadBudget(4000,.4,true)>=180000&&
            KiwiEnvironmentRuntime.StreamUploadBudget(4000,2,true)==192000&&
            KiwiEnvironmentRuntime.StreamUploadBudget(1,.4,true)==1&&
            KiwiEnvironmentRuntime.StreamUploadBudget(4000,0,true)==4000&&
            KiwiEnvironmentRuntime.StreamUploadBudget(4000,.4,false)==4000,
            "Large streams retain throughput even on severely slow frames, with a hard cap and unchanged small-scene/manual budgets");
        const int count=260;
        for(int index=0;index<count;index++)
        {
            var part=new KiwiModelComponent {id=root.id+":road:"+index,parent_id=root.id,title="Road tile "+index,
                mesh=shared,transform=new Transform3D(Basis.Identity,new Vector3((index<count/2?-200:200)+(index%13),0,(index%10)-5)),
                parameters=new Settings {["world_owner"]=root.id,["world_generated"]=true,["world_road"]="source:"+index}};
            document.components.Add(part);document.component_settings[part.id]=new Settings {["kind"]="asset",["collision"]=true};
        }
        var view=new SubViewport {OwnWorld3D=true,Size=new Vector2I(96,64),RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled};
        AddChild(view);
        try
        {
            var camera=new Camera3D {Current=true,Position=new Vector3(-200,15,15)};view.AddChild(camera);
            var runtime=new KiwiEnvironmentRuntime {progressive=true,upload_budget_usec=4000};view.AddChild(runtime);runtime.SetProcess(false);
            runtime.configure(document);
            bool Pump(bool physics)
            {
                for(int i=0;i<count+16;i++)
                {
                    if(runtime.geometry_ready(physics))return true;
                    runtime._Process(0);
                }
                return runtime.geometry_ready(physics);
            }
            bool Installed(int index)=>runtime.nodes[root.id+":road:"+index].As<Node3D>().FindChildren("*","CollisionShape3D",owned:false).Count>0;
            Check(Pump(false)&&runtime.RoadAssets.Count==count&&runtime.RoadAssets.WantedCount==count/2&&
                Installed(0)&&!Installed(count-1),"Large-world road preview loads nearby real meshes/colliders without loading distant ones");
            camera.Position=new Vector3(200,15,15);
            Check(Pump(false)&&!Installed(0)&&Installed(count-1),"Camera travel unloads previous road render and physics resources");
            Check(Pump(true)&&runtime.RoadAssets.WantedCount==count&&Installed(0)&&Installed(count-1),
                "Full physics readiness installs road colliders independently of camera range");
            Check(Pump(false)&&!Installed(0)&&Installed(count-1)&&document.components.Count==count+1&&
                document.components.All(item=>item.id==root.id||item.mesh==shared),
                "Returning to preview releases distant uploads without altering the editable document");
        }
        finally
        {
            view.QueueFree();
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
        }
    }
}
