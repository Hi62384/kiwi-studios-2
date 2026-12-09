using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class ImportedSkinBoundsGpuTest : Node3D
{
    public override async void _Ready()
    {
        try
        {
            var skeleton=new Skeleton3D { Position=new Vector3(2,1,0) };AddChild(skeleton);
            skeleton.AddBone("A");skeleton.AddBone("B");skeleton.SetBonePosePosition(1,Vector3.Up*2);
            using var skin=new Skin();skin.AddBind(0,Transform3D.Identity);
            skin.AddBind(1,new Transform3D(Basis.Identity,Vector3.Left));skin.SetBindBone(1,-1);skin.SetBindName(1,"B");
            using var arrays=new Godot.Collections.Array();arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex]=new[] { Vector3.Zero,Vector3.Right,Vector3.Up };
            arrays[(int)Mesh.ArrayType.Bones]=new[] { 0,0,0,0,0,0,0,0, 1,0,0,0,0,0,0,0, 0,1,0,0,0,0,0,0 };
            arrays[(int)Mesh.ArrayType.Weights]=new[] { 1f,0,0,0,0,0,0,0, 1f,0,0,0,0,0,0,0, .5f,.5f,0,0,0,0,0,0 };
            using var mesh=new ArrayMesh();using var lods=new Godot.Collections.Dictionary();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<Godot.Collections.Array>(),lods,Mesh.ArrayFormat.FlagUse8BoneWeights);
            var visual=new MeshInstance3D { Mesh=mesh,Skin=skin,Position=new Vector3(3,0,0) };AddChild(visual);visual.Skeleton=visual.GetPathTo(skeleton);
            var camera=new Camera3D { Position=new Vector3(0,0,8),Current=true };AddChild(camera);
            for(int i=0;i<4;i++)await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
            using var baked=visual.BakeMeshFromCurrentSkeletonPose() ?? throw new InvalidOperationException("Skeleton bake unavailable.");
            var points=baked.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if(points.Length==0)throw new InvalidOperationException("Skeleton bake is empty.");
            var expected=new Aabb(points[0],Vector3.Zero);foreach(var point in points)expected=expected.Expand(point);
            if(!ModelImportedSkinBounds.TryCalculate(mesh,skin,skeleton,Array.Empty<float>(),out var calculated)||
               calculated.Position.DistanceTo(expected.Position)>.001f||calculated.Size.DistanceTo(expected.Size)>.001f)
                throw new InvalidOperationException("Imported skin bounds do not match the rendered skeleton pose.");
            var canvas=new KiwiModelViewport();canvas.visuals["part"]=visual;
            using var rig=new KiwiModelComponent { id="rig",is_skeleton=true,transform=skeleton.Transform };
            using var part=new KiwiModelComponent { id="part",skeleton_id="rig",skin=skin,skin_mesh=mesh,transform=visual.Transform };
            var lookup=new Dictionary<string,Resource> { [rig.id]=rig,[part.id]=part };
            if(!ModelViewportTransforms.TryImportedSkinSurfaceBounds(canvas,part.id,lookup,lookup,out var world,out var handoff)||
               !world.IsEqualApprox(visual.Transform)||!handoff.Position.IsEqualApprox(calculated.Position)||!handoff.Size.IsEqualApprox(calculated.Size))
                throw new InvalidOperationException("Imported skin bounds use the wrong instance transform.");
            // Godot's skeleton bake ignores blend shapes, so compare the
            // calculated bounds with the actual rendered silhouette instead.
            GetTree().Root.Size=new Vector2I(256,256);RenderingServer.SetDefaultClearColor(Colors.Black);
            using var shape=new Godot.Collections.Array();shape.Resize((int)Mesh.ArrayType.Max);
            shape[(int)Mesh.ArrayType.Vertex]=new[] { Vector3.Right*2,Vector3.Right*2,Vector3.Right*2 };
            using var shapedArrays=arrays.Duplicate(true);
            shapedArrays[(int)Mesh.ArrayType.Vertex]=new[] { new Vector3(-2,-1,0),Vector3.Right,Vector3.Up };
            shapedArrays[(int)Mesh.ArrayType.Weights]=new[] { 0f,0,0,0,0,0,0,0, .25f,0,0,0,0,0,0,0, .5f,.5f,0,0,0,0,0,0 };
            using var shapedMesh=new ArrayMesh { BlendShapeMode=Mesh.BlendShapeMode.Relative };shapedMesh.AddBlendShape("Shift");
            shapedMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,shapedArrays,new Godot.Collections.Array<Godot.Collections.Array> { shape },lods,Mesh.ArrayFormat.FlagUse8BoneWeights);
            using var material=new StandardMaterial3D { ShadingMode=BaseMaterial3D.ShadingModeEnum.Unshaded,
                CullMode=BaseMaterial3D.CullModeEnum.Disabled,AlbedoColor=Colors.White };
            using var environment=new Godot.Environment { BackgroundMode=Godot.Environment.BGMode.Color,BackgroundColor=Colors.Black };
            visual.Mesh=shapedMesh;visual.MaterialOverride=material;visual.SetBlendShapeValue(0,.75f);
            camera.Position=new Vector3(3,0,8);camera.Projection=Camera3D.ProjectionType.Orthogonal;camera.Size=8;camera.Environment=environment;
            for(int i=0;i<6;i++)await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
            if(!ModelImportedSkinBounds.TryCalculate(shapedMesh,skin,skeleton,new[] { .75f },out var shapeBounds))
                throw new InvalidOperationException("Skinned blend-shape bounds are unavailable.");
            var corners=Enumerable.Range(0,8).Select(i=>camera.UnprojectPosition(visual.GlobalTransform*shapeBounds.GetEndpoint(i))).ToArray();
            float left=corners.Min(p=>p.X),right=corners.Max(p=>p.X),top=corners.Min(p=>p.Y),bottom=corners.Max(p=>p.Y);
            using var image=GetViewport().GetTexture().GetImage();
            int minX=image.GetWidth(),minY=image.GetHeight(),maxX=-1,maxY=-1;
            for(int y=0;y<image.GetHeight();y++)for(int x=0;x<image.GetWidth();x++)
            {
                var pixel=image.GetPixel(x,y);if(pixel.R<=.6f||pixel.G<=.6f||pixel.B<=.6f)continue;
                minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);minY=Math.Min(minY,y);maxY=Math.Max(maxY,y);
            }
            if(maxX<0||Math.Abs(minX-left)>3||Math.Abs(maxX-right)>3||Math.Abs(minY-top)>3||Math.Abs(maxY-bottom)>3)
                throw new InvalidOperationException("Skinned blend-shape bounds do not match the rendered silhouette.");
            // An unadopted skin remains in its mesh instance's space when the
            // separate skeleton node moves; it must remain a snap target.
            skeleton.Position+=Vector3.Right;
            for(int i=0;i<4;i++)await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
            using var movedImage=GetViewport().GetTexture().GetImage();int movedMin=movedImage.GetWidth(),movedMax=-1;
            for(int y=0;y<movedImage.GetHeight();y++)for(int x=0;x<movedImage.GetWidth();x++)
            {
                var pixel=movedImage.GetPixel(x,y);if(pixel.R<=.6f||pixel.G<=.6f||pixel.B<=.6f)continue;
                movedMin=Math.Min(movedMin,x);movedMax=Math.Max(movedMax,x);
            }
            if(movedMin!=minX||movedMax!=maxX)throw new InvalidOperationException("An unparented imported skin moved with its separate skeleton node.");
            canvas.visuals.Clear();canvas.Free();visual.Skin=null;visual.Mesh=null;visual.MaterialOverride=null;
            camera.Environment=null;RemoveChild(visual);visual.Free();RemoveChild(camera);camera.Free();RemoveChild(skeleton);skeleton.Free();
            GD.Print("PASS Imported skin bounds match the GPU pose, blend shape, partial and unweighted vertices, and mesh instance transform");GetTree().Quit(0);
        }
        catch(Exception error){GD.PushError(error.ToString());GetTree().Quit(1);}
    }
}
