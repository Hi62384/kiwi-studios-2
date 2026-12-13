using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings=Godot.Collections.Dictionary;

public partial class EnvironmentSceneTest
{
    private async Task VerifyBakedWeatherShelter(ActorTimelineEditor editor,ActorData cube,ActorClip clip,KiwiEnvironmentRuntime runtime)
    {
        var physics=editor.physics;
        using var original=KiwiPhysicsSettings.authored(cube);
        var originalPosition=cube.get_value("position",Vector3.Zero);
        double originalDuration=clip.duration;
        var cache=new EnvironmentBakedShelterCache();
        try
        {
            clip.duration=.5;
            cube.set_value("position",new Vector3(0,5,0));
            using var config=original.Duplicate(true);
            config["gravity"]=0.0;config["velocity"]=Vector3.Right*12;config["damping"]=0.0;
            KiwiPhysicsSettings.assign(editor.model,cube,config);
            editor.model.EmitSignal("changed");
            physics.mark_dirty();
            await Seek(editor,.1);
            var result=await Resolve(physics.bake(editor,cube,0,.5));
            Check(result.AsString()=="","Timeline produces a real completed moving rigid-body bake for weather");
            await Seek(editor,.25);
            using var saved=KiwiPhysicsSettings.authored(cube);
            using var bake=saved["bake"].AsGodotDictionary();
            using var first=physics._baked(bake,.05);
            using var last=physics._baked(bake,.4);
            var captured=EnvironmentAnimatedOcclusion.Capture(runtime,Array.Empty<PhysicsBody3D>(),cache);
            if(first.Count==0||last.Count==0||captured==null||editor.runtime_holder==null)
            {Check(false,"Weather captures the actual isolated physics-world bake and collision shape");return;}
            var a=runtime.ToLocal(editor.runtime_holder.GlobalTransform*first["pose"].AsTransform3D().Origin)-Vector3.Up*3;
            var b=runtime.ToLocal(editor.runtime_holder.GlobalTransform*last["pose"].AsTransform3D().Origin)-Vector3.Up*3;
            captured.Prepare(new[]{.05,.4});
            Check(a.DistanceTo(b)>1&&captured.Covers(0,a)&&!captured.Covers(1,a)&&!captured.Covers(0,b)&&captured.Covers(1,b),
                "Weather captures historical rigid collision coverage directly from the real timeline bake");
        }
        finally
        {
            cache.Clear();
            clip.duration=originalDuration;cube.set_value("position",originalPosition);
            KiwiPhysicsSettings.assign(editor.model,cube,original);
            editor.model.EmitSignal("changed");physics.mark_dirty();
            await Seek(editor,1.5);
        }
    }

    private async Task VerifyTimelineWind(ActorTimelineEditor editor,ActorData environment,ActorData receiver)
    {
        var physics=editor.physics;
        var clip=editor.model.clip_for_actor_id(environment.id)!;
        var originalDuration=clip.duration;
        var originalAtmosphere=environment.get_value("include_atmosphere",false);
        var originalSpeed=environment.get_value("climate_wind_speed",-1.0);
        var originalDirection=environment.get_value("climate_wind_direction",Vector3.Zero);
        using var track=new ActorAnimationTrack{path=new[]{"rotation"}};
        track.keys.Add(new ActorKeyframe{time=0,value=Vector3.Zero,interpolation=ActorKeyframe.Interpolation.STEP});
        track.keys.Add(new ActorKeyframe{time=1,value=new Vector3(0,90,0),interpolation=ActorKeyframe.Interpolation.STEP});
        try
        {
            clip.duration=Math.Max(2,clip.duration);
            environment.set_value("include_atmosphere",true);
            environment.set_value("climate_wind_speed",12.0);
            environment.set_value("climate_wind_direction",Vector3.Right);
            environment.animation_tracks.Add(track);
            editor.model.EmitSignal("changed");
            physics.mark_dirty();
            await Seek(editor,1.25);
            var later=physics._environment_wind(receiver,1.25);
            var earlier=physics._environment_wind(receiver,.25);
            var repeat=physics._environment_wind(receiver,.25);
            Check(earlier.Length()>5&&later.Length()>5&&
                earlier.Normalized().Dot(Vector3.Right)>.95f&&
                later.Normalized().Dot(Vector3.Forward)>.95f&&earlier.IsEqualApprox(repeat),
                "Shared physical wind follows authored historical environment orientation independently of live playhead");
            environment.set_value("include_atmosphere",false);
            Check(physics._environment_wind(receiver,.25).IsZeroApprox(),"Disabled atmosphere does not exert physical wind");
        }
        finally
        {
            environment.animation_tracks.Remove(track);
            environment.set_value("include_atmosphere",originalAtmosphere);
            environment.set_value("climate_wind_speed",originalSpeed);
            environment.set_value("climate_wind_direction",originalDirection);
            clip.duration=originalDuration;
            editor.model.EmitSignal("changed");
            physics.mark_dirty();
            await Seek(editor,1.5);
        }
    }

    private async Task VerifyWeatherEmitters(ActorTimelineEditor editor,ActorData environment)
    {
        var spatial=new WeatherBirthFilter(point=>point.X<0?0:1);
        bool spatialBirths=true;
        for(int i=0;i<32;i++)spatialBirths&=spatial.Accept(new Vector3(i+.5f,0,0),i)&&
            !spatial.Accept(new Vector3(-i-.5f,0,0),i);
        Check(spatialBirths&&spatial.Queries==64&&!spatial.Accept(Vector3.Up,100)&&spatial.Exhausted&&
            spatial.Accept(new Vector3(.5f,0,0),101),
            "Weather emission checks actual exposed birth positions and fails closed beyond its fixed sample budget");
        var fraction=new WeatherBirthFilter(_=>.35);
        int accepted=Enumerable.Range(0,1000).Count(i=>fraction.Accept(Vector3.Zero,i));
        var replay=new WeatherBirthFilter(_=>.35);
        Check(accepted>=348&&accepted<=352&&fraction.Queries==1&&
            Enumerable.Range(0,1000).All(i=>fraction.Accept(Vector3.Zero,i)==replay.Accept(Vector3.Zero,i)),
            "Fractional weather flux uses stable candidate identities without repeated stationary queries");
        var physics=editor.physics;
        var environmentClip=editor.model.clip_for_actor_id(environment.id)!;
        var duration=environmentClip.duration;
        var atmosphere=environment.get_value("include_atmosphere",false);
        var intensity=environment.get_value("climate_intensity",-1.0);
        using var track=new ActorAnimationTrack{path=new[]{"climate_weather"}};
        track.keys.Add(new ActorKeyframe{time=0,value=1,interpolation=ActorKeyframe.Interpolation.STEP});
        track.keys.Add(new ActorKeyframe{time=.3,value=3,interpolation=ActorKeyframe.Interpolation.STEP});
        track.keys.Add(new ActorKeyframe{time=.8,value=7,interpolation=ActorKeyframe.Interpolation.STEP});
        ActorData Emitter(string type,int channel,Vector3 position)
        {
            editor.model.selected_layer=editor.model.clips.Count;
            using var settings=new Settings{["position"]=position,[type+"_source_mode"]=1,[type+"_weather_emission"]=channel,
                [type+"_emit_rate"]=18.0,[type+"_budget"]=32,[type+"_emit_end"]=1.3,
                [type+"_spacing"]=.2,[type+"_emit_radius"]=.15,
                ["physics"]=new Settings{["enabled"]=true,["mode"]=1,["gravity"]=0.0,["collision"]=false}};
            var clip=editor.model.create_actor(editor.registry.get_definition(type)!,0,settings)!;
            clip.start_time=0;clip.duration=1.5;
            return editor.model.actor_for_id(clip.actor_id)!;
        }
        try
        {
            environmentClip.duration=Math.Max(duration,2);
            environment.set_value("include_atmosphere",true);
            environment.set_value("climate_intensity",1.0);
            environment.animation_tracks.Add(track);
            var liquid=Emitter("fluid",1,new Vector3(6,6,0));
            var dust=Emitter("powder",4,new Vector3(-6,6,0));
            editor.model.EmitSignal("changed");
            physics.mark_dirty();
            await Frames(5);
            int Emitted(ActorData actor,string kind)
            {
                if(!physics.display_states.TryGetValue(actor.id,out var raw))return -1;
                using var state=raw.AsGodotDictionary();
                return state.GetValueOrDefault(kind+"_emitted",-1).AsInt32();
            }
            await Seek(editor,.2);
            Check(Emitted(liquid,"fluid")==0&&Emitted(dust,"powder")==0,
                "Weather-linked physical liquid and powder emitters stay idle under clear skies");
            await Seek(editor,.7);
            int rain=Emitted(liquid,"fluid");
            Check(rain>0&&rain<=12&&Emitted(dust,"powder")==0,
                "Rain feeds the existing bounded fluid emitter but not the dust emitter");
            await Seek(editor,1.2);
            int liquidEnd=Emitted(liquid,"fluid"),dustEnd=Emitted(dust,"powder");
            Check(liquidEnd>=rain&&liquidEnd<=12&&dustEnd>0&&dustEnd<=12,
                "Dust weather switches emission to real granular particles and stops further rain emission");
            await Seek(editor,.2);
            await Seek(editor,1.2);
            Check(Emitted(liquid,"fluid")==liquidEnd&&Emitted(dust,"powder")==dustEnd,
                "Weather-driven source counts reproduce after rewind");
        }
        finally
        {
            environment.animation_tracks.Remove(track);
            environment.set_value("include_atmosphere",atmosphere);
            environment.set_value("climate_intensity",intensity);
            environmentClip.duration=duration;
            editor.model.EmitSignal("changed");
            physics.mark_dirty();
        }
    }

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
        var rest=ActorSkeletonPose.value(rig,1,"position");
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
