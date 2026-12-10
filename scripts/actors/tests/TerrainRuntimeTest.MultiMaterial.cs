using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings=Godot.Collections.Dictionary;

public partial class TerrainRuntimeTest
{
    private async Task MultiMaterialPaint()
    {
        using var document=new KiwiEnvironmentDocument();
        using var terrain=Terrain();
        string id=document.add_terrain(terrain).id;
        using var session=new KiwiEnvironmentSession {document=document};
        var red=new StandardMaterial3D {AlbedoColor=Colors.Red,Roughness=1};
        var blue=new StandardMaterial3D {AlbedoColor=Colors.Blue,Roughness=1};
        string first=TerrainMaterialLayers.Add(terrain,red,"Red clay"),second=TerrainMaterialLayers.Add(terrain,blue,"Blue stone");
        terrain.prepare();
        var original=terrain._base.ToArray();
        void Paint(string layer,Vector2 position,bool cancel=false,int mode=5)
        {
            session.begin_terrain(id,true);
            session.sculpt(position,3,1,1,0,0,new Settings {["material_brush_layer"]=layer,["material_brush_mode"]=mode,["material_brush_weight"]=1.0});
            session.finish_terrain(cancel);
        }
        float[] Mask(string layer)
        {
            using var row=TerrainMaterialLayers.Find((KiwiEnvironmentTerrain)session.environment()!.terrain(id)!,layer);
            return TerrainMaterialLayers.Mask(row!);
        }
        Paint(first,new Vector2(-3,0));var firstMask=Mask(first);
        Paint(second,new Vector2(3,0));var secondMask=Mask(second);
        Check(firstMask.Max()>.99&&secondMask.Max()>.99&&Mask(first).SequenceEqual(firstMask)&&terrain._base.SequenceEqual(original),"Two material masks paint independently without changing geometry");
        session.undo();
        Check(Mask(second).All(v=>v==0)&&Mask(first).SequenceEqual(firstMask),"Undo removes only the selected layer's stroke");
        session.redo();Check(Mask(second).SequenceEqual(secondMask),"Redo restores the independent mask");
        Paint(first,Vector2.Zero,true);Check(Mask(first).SequenceEqual(firstMask),"Canceled stroke restores the exact mask");
        var view=RenderView(new Vector2I(192,144));
        const string path="user://multi_terrain_paint.tres";
        try
        {
            var current=(KiwiEnvironmentTerrain)session.environment()!.terrain(id)!;
            var runtime=Install(view,session.environment()!);
            var chunk=Chunk(runtime,id);var mesh=chunk.Mesh;var collision=CollisionFaces(chunk);
            var camera=new Camera3D {Position=new Vector3(0,12,0),RotationDegrees=new Vector3(-90,0,0),Projection=Camera3D.ProjectionType.Orthogonal,Size=16,Current=true};view.AddChild(camera);
            await RenderFrames(5);
            var shader=chunk.GetActiveMaterial(0) as ShaderMaterial;
            Check(shader!=null,"Manual materials render through shared triplanar blending without requiring a biome");
            using var image=view.GetTexture().GetImage();
            var pixels=image.GetData();
            var left=image.GetPixel(60,72);var right=image.GetPixel(132,72);
            Check(left.R>left.B+.2f&&right.B>right.R+.2f,"Native rendering shows two distinct painted regions");
            Paint(second,new Vector2(-3,0));runtime.sync();
            await RenderFrames(3);
            using var updated=view.GetTexture().GetImage();
            Check(!updated.GetData().SequenceEqual(pixels)&&chunk.Mesh==mesh&&CollisionFaces(chunk).SequenceEqual(collision),"Overlapping layers update pixels without rebuilding terrain collision or mesh");
            var weights=shader!.GetShaderParameter("weights0").As<ImageTexture>();
            using var map=weights.GetImage();
            var overlap=map.GetPixel(10,16);
            Check(Math.Abs(overlap.B+overlap.A-1)<.02&&overlap.B>.4&&overlap.A>.4,"Overlapping manual weights normalize instead of exceeding total coverage");
            var coverage=TerrainMaterialLayers.Coverage(current);
            Check(coverage[10+16*33]>.99&&coverage[22+16*33]>.99&&coverage[16] == 0,"Both manual masks contribute to painted-ground scatter and puddle coverage");
            using var job=new KiwiTerrainBake();
            using var baked=await BakeResult(job,runtime,id);
            Check(baked!=null&&baked.validate().Length==0,"Multi-material terrain bakes into an independent editable model");
            if(baked!=null)
            {
                var bakedMaterial=baked.components[1].surface_materials[0].As<ShaderMaterial>();
                using var bakedMap=bakedMaterial.GetShaderParameter("weights0").As<Texture2D>().GetImage();
                Paint(second,new Vector2(-3,0),false,1);runtime.sync();
                Check(bakedMap.GetPixel(10,16).IsEqualApprox(overlap)&&bakedMaterial.GetShaderParameter("weights0").As<Texture2D>()!=weights,
                    "Baking freezes independent material weights even after the source is repainted");
            }
            Check(ResourceSaver.Save(session.environment(),path)==Error.Ok,"Independent paint layers save in the environment document");
            using var loaded=ResourceLoader.Load<KiwiEnvironmentDocument>(path,cacheMode:ResourceLoader.CacheMode.Ignore);
            var restored=(KiwiEnvironmentTerrain)loaded.terrain(id)!;
            Check(TerrainMaterialLayers.Mask(TerrainMaterialLayers.Find(restored,first)!).SequenceEqual(Mask(first))&&TerrainMaterialLayers.Mask(TerrainMaterialLayers.Find(restored,second)!).SequenceEqual(Mask(second)),"Saved material identities and weights reopen exactly");
            restored.resolution=65;restored.prepare();
            Check(TerrainMaterialLayers.Mask(TerrainMaterialLayers.Find(restored,first)!).Length==65*65&&TerrainMaterialLayers.Mask(TerrainMaterialLayers.Find(restored,second)!).Max()>.95,"Both authored masks survive resolution changes");
        }
        finally
        {
            session._undo.Clear();session._redo.Clear();
            await Remove(view);DirAccess.RemoveAbsolute(path);
        }
    }
}
