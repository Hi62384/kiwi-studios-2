using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class WorldAuthoringTest
{
    // Real native world generation and rendering, not a synthetic allocation loop.
    // Use a moderate fixture so both GL and software Vulkan can run sequentially
    // on a small CI runner, and report measured memory and frame timings.
    private async Task MixedWorldScale()
    {
        using var process=System.Diagnostics.Process.GetCurrentProcess();
        process.Refresh();long baseline=process.WorkingSet64;
        using var session=new KiwiEnvironmentSession();
        var terrainItem=session.add_terrain()!;
        var terrain=Terrain(session,terrainItem.id);
        terrain.dimensions=new Vector2(1024,1024);terrain.resolution=129;terrain.amplitude=0;terrain.prepare();
        var root=KiwiWorldSession.add(session,Vector3.Zero,true)!;
        string id=root.id;
        var authored=Source(root).copy();
        authored.dimensions=terrain.dimensions;authored.region_size=128;authored.terrain_id=terrainItem.id;
        authored.connect_settlements=false;authored.max_building_plots=256;authored.eager_building_limit=0;
        authored.building_detail_distance=110;authored.max_active_buildings=4;authored.building_cache_mb=32;
        authored.render_distance=500;authored.configure_regions();
        using var template=BuildingSource.rectangular(8,8,1,true);
        for(int i=0;i<4;i++)
        {
            authored.settlements.Add(new Settings {["id"]="scale-town-"+i,["name"]="District "+i,["profile"]="Town",
                ["center"]=new Vector3(i%2*480-240,0,i/2*480-240),["radius"]=72.0,["blocks"]=6,["seed"]=100+i,
                ["enabled"]=true,["locked"]=false,["template"]=template,["height_min"]=1,["height_max"]=2,["setback"]=2.0});
        }
        authored=(WorldSource)KiwiWorldForests.create(authored,Vector3.Zero);
        foreach(var forest in authored.forests)forest["budget"]=384;
        authored=(WorldSource)KiwiWorldSession.add_road(authored,new Vector3(-480,.03f,0),new Vector3(480,.03f,0));
        authored=(WorldSource)KiwiWorldSession.add_road(authored,new Vector3(0,.03f,-480),new Vector3(0,.03f,480));
        ulong started=Time.GetTicksUsec();
        var result=(await WorldEdit.Request(session,id,authored,"Generate mixed scale world")).AsGodotDictionary();
        double generation=(Time.GetTicksUsec()-started)/1000.0;
        var document=session.environment()!;
        var buildings=document.components.Where(item=>Flag(item.parameters,"world_lazy_building")).ToArray();
        var layers=document.components.Where(item=>document.component_settings.TryGetValue(item.id,out var meta)&&
            meta.AsGodotDictionary().GetValueOrDefault("kind","").AsString()=="scatter").ToArray();
        Check(ErrorsEmpty(result)&&buildings.Length>=128&&layers.Length==4&&document.validate().Length==0,
            $"Mixed world generates four editable settlements, {buildings.Length} buildings and {layers.Length} native forest layers");
        if(buildings.Length<2||layers.Length!=4||!ErrorsEmpty(result))return;
        var left=document.world_transform(buildings[0]).Origin;
        var right=buildings.Select(item=>document.world_transform(item).Origin).OrderByDescending(point=>point.DistanceSquaredTo(left)).First();
        var signature=Source(document.component(id)!).signature();
        var identities=buildings.Select(item=>item.id).OrderBy(value=>value,StringComparer.Ordinal).ToArray();
        var view=new SubViewport {OwnWorld3D=true,Size=new Vector2I(480,360),RenderTargetUpdateMode=SubViewport.UpdateMode.Always};
        AddChild(view);
        try
        {
            var camera=new Camera3D {Current=true,Position=left+new Vector3(0,20,30),Far=1500};
            view.AddChild(camera);camera.LookAt(left);
            var runtime=new KiwiEnvironmentRuntime {progressive=true,upload_budget_usec=4000,include_lighting=true};
            view.AddChild(runtime);
            started=Time.GetTicksUsec();runtime.configure(document);
            async Task<bool> Settle()
            {
                ulong deadline=Time.GetTicksMsec()+45000;
                while(Time.GetTicksMsec()<deadline)
                {
                    if(runtime.geometry_ready(false)&&runtime.scatter_jobs.Count==0&&runtime._retired_scatter.Count==0)return true;
                    if(runtime.errors.Length>0||runtime.building_stream.failure().Length>0)return false;
                    await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
                }
                return false;
            }
            string[] Details()=>runtime.building_stream.entries.Values.Select(value=>value.AsGodotDictionary())
                .Where(entry=>entry.GetValueOrDefault("detail",default(Variant)).AsGodotObject() is Node3D node&&GodotObject.IsInstanceValid(node)&&node.Visible)
                .Select(entry=>entry["id"].AsString()).OrderBy(value=>value,StringComparer.Ordinal).ToArray();
            bool ready=await Settle();double upload=(Time.GetTicksUsec()-started)/1000.0;
            var first=Details();int logical=runtime.instances;
            GD.Print($"WORLD_INITIAL_READY ready={ready} pending_assets={runtime.pending_assets.Count} pending_chunks={runtime.pending_chunks.Count} scatter_jobs={runtime.scatter_jobs.Count} active_detail={first.Length} road_wanted={runtime.RoadAssets.WantedCount} road_total={runtime.RoadAssets.Count} errors={string.Join(" | ",runtime.errors)}");
            Check(runtime.RoadAssets.Count>=256&&runtime.RoadAssets.WantedCount>0&&runtime.RoadAssets.WantedCount<runtime.RoadAssets.Count,
                "Mixed-world preview defers road assets beyond its authored render range");
            var foliage=runtime.FindChildren("*","MultiMeshInstance3D",owned:false).OfType<MultiMeshInstance3D>().Where(batch=>batch.Multimesh?.Mesh?.GetMeta(ScatterFoliageClimate.CustomTag,false).AsBool()==true).ToArray();
            Check(foliage.Length>0&&foliage.All(batch=>batch.Multimesh.UseCustomData&&Enumerable.Range(0,batch.Multimesh.Mesh.GetSurfaceCount()).All(surface=>
                batch.Multimesh.Mesh.SurfaceGetMaterial(surface) is not ShaderMaterial shader||!shader.GetMeta("kiwi_natural_foliage",false).AsBool()||shader.Shader?.Code.Contains("instance uniform")==false)),
                "Streamed forest uses custom-data climate shaders without per-batch uniform slots");
            Check(foliage.Length>0&&foliage.All(batch=>
            {
                var ids=batch.GetMeta("kiwi_scatter_ids",Array.Empty<string>()).AsStringArray();
                return ids.Length==batch.Multimesh.InstanceCount&&ids.All(value=>value.Length>0)&&
                    ids.Distinct(StringComparer.Ordinal).Count()==ids.Length;
            }),"Streamed climate foliage preserves stable editable and pickable vegetation identities");
            Check(ready&&runtime.errors.Length==0&&first.Length is >0 and <=4&&runtime.building_stream.cache_bytes<=32*1048576L&&logical==1536,
                "Native renderer loads nearby building detail and vegetation within active/cache budgets");
            started=Time.GetTicksUsec();camera.Position=right+new Vector3(0,20,30);camera.LookAt(right);
            ready=await Settle();double travel=(Time.GetTicksUsec()-started)/1000.0;
            var second=Details();
            Check(ready&&second.Length is >0 and <=4&&!first.Intersect(second).Any()&&runtime.building_stream.cache_bytes<=32*1048576L,
                "Cross-region travel retires old detail and maintains bounded active geometry");
            camera.Position=left+new Vector3(0,20,30);camera.LookAt(left);
            ready=await Settle();
            Check(ready&&Details().SequenceEqual(first)&&runtime.instances==logical&&Source(document.component(id)!).signature()==signature&&
                document.components.Where(item=>Flag(item.parameters,"world_lazy_building")).Select(item=>item.id).OrderBy(value=>value,StringComparer.Ordinal).SequenceEqual(identities),
                "Returning to a region restores the same detail and logical population without altering authored source");
            double frameMs=0;int primitives=0;
            if(DisplayServer.GetName()!="headless")
            {
                started=Time.GetTicksUsec();
                for(int frame=0;frame<5;frame++)await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
                frameMs=(Time.GetTicksUsec()-started)/5000.0;
                primitives=view.GetRenderInfo(Viewport.RenderInfoType.Visible,Viewport.RenderInfo.PrimitivesInFrame);
            }
            process.Refresh();
            GD.Print($"WORLD_MIXED_SCALE buildings={buildings.Length} instances={logical} components={document.components.Count} regions={authored.regions.Count} generation_ms={generation:F2} upload_ms={upload:F2} cross_region_ms={travel:F2} frame_ms={frameMs:F2} primitives={primitives} process_baseline_bytes={baseline} process_working_bytes={process.WorkingSet64} process_peak_bytes={process.PeakWorkingSet64} godot_bytes={OS.GetStaticMemoryUsage()} detail_cache_bytes={runtime.building_stream.cache_bytes} active_detail={Details().Length} road_assets_total={runtime.RoadAssets.Count} road_assets_wanted={runtime.RoadAssets.WantedCount} foliage_batches={foliage.Length}");
        }
        finally
        {
            view.QueueFree();
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
        }
    }
}
