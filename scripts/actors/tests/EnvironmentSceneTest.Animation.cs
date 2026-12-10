using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings=Godot.Collections.Dictionary;

public partial class EnvironmentSceneTest
{
    private async Task AnimatedTerrainScene(ActorTimelineEditor editor,string folder,KiwiEnvironmentRuntime terrainRuntime,string terrainId)
    {
        string modelPath=folder.PathJoin("Terrain Character.tres");
        using var fixture=ModelHierarchyRigTest.RigFixture();
        using var model=KiwiModelImport.load_document(fixture);
        Check(model!=null&&ResourceSaver.Save(model,modelPath)==Error.Ok,"Save a real weighted two-bone model for terrain-scene integration");
        editor.model.selected_layer=editor.model.clips.Count;
        editor.model.create_actor(editor.registry.get_definition("basic_mesh")!,0,new Settings {["mesh_path"]=modelPath});
        await Frames(6);
        var root=editor.model.actors.First(a=>a.display_name=="Character");
        var rig=editor.model.actors.First(a=>a.display_name=="Rig");
        var body=editor.model.actors.First(a=>a.display_name=="Body");
        root.set_value("position",new Vector3(-3,2,0));
        using var addresses=new ActorSkeletonPoseOperations();
        string[] path=addresses.path(rig,1,"position");
        var rest=ActorSkeletonPose.value(rig,1,"position").AsVector3();
        var track=new ActorAnimationTrack {path=path};
        track.keys.Add(new ActorKeyframe {time=0,value=rest});
        track.keys.Add(new ActorKeyframe {time=2,value=rest+Vector3.Right*2});
        rig.animation_tracks.Add(track);
        editor.model.selected_layer=editor.model.clips.Count;
        var cameraClip=editor.model.create_actor(editor.registry.get_definition("camera_3d")!,0,
            new Settings {["position"]=new Vector3(-3,5,10),["rotation"]=new Vector3(-17,0,0)})!;
        cameraClip.start_time=0;cameraClip.duration=5;
        editor.model.EmitSignal("changed");
        editor.model.select(cameraClip.id);
        await Frames(5);
        ActorRuntime Runtime(ActorData data)=>editor._runtime_for_clip(editor.model.clip_for_actor_id(data.id)!.id)!;
        var skeleton=((ActorSkeletonRigRuntime)Runtime(rig)).skeleton!;
        var visual=((BasicActorRuntime)Runtime(body)).content!.GetChild<MeshInstance3D>(0);
        var lens=((BasicActorRuntime)editor._runtime_for_clip(cameraClip.id)!).content as Camera3D;
        var gizmo=editor.viewport_gizmo!;
        Check(lens!=null&&visual.Skin!=null&&visual.GetNode(visual.Skeleton)==skeleton&&terrainRuntime.nodes.ContainsKey(terrainId),
            "Linked terrain, real skin binding and authored camera coexist in the Scene Workspace");
        async Task<(int Ground,int Character,double Center)> Sample(double time)
        {
            await Seek(editor,time);
            editor.model.select(cameraClip.id);
            await Frames(4);
            gizmo._Process(0);
            await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
            var preview=gizmo.camera_preview;
            if(preview==null||!gizmo.preview_active)return (0,0,double.NaN);
            using var image=preview.GetTexture().GetImage();
            int ground=0,character=0;double sum=0;
            for(int y=0;y<image.GetHeight();y++)for(int x=0;x<image.GetWidth();x++)
            {
                var pixel=image.GetPixel(x,y);
                if(pixel.G>pixel.R+.015f&&pixel.G>pixel.B+.02f)ground++;
                if(pixel.R>pixel.G+.045f&&pixel.G>pixel.B+.015f){character++;sum+=x;}
            }
            return(ground,character,character>0?sum/character:double.NaN);
        }
        var first=await Sample(.1);
        var pose=skeleton.GetBonePosePosition(1);
        var later=await Sample(1.8);
        var moved=skeleton.GetBonePosePosition(1);
        var replay=await Sample(.1);
        Check(moved.X>pose.X+1&&skeleton.GetBonePosePosition(1).IsEqualApprox(pose),"Bone animation advances and rewinds while the linked terrain is active");
        Check(first.Ground>100&&first.Character>10&&later.Ground>100&&later.Character>10&&
            later.Center>first.Center+3&&Math.Abs(replay.Center-first.Center)<2,
            $"The authored camera visibly renders terrain and the moving skinned model ({first.Character}/{later.Character} pixels; {first.Center:F1}->{later.Center:F1}->{replay.Center:F1})");
        // Keep the linked model available until the scene tab has been closed.
    }
}
