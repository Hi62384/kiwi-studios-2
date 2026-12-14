using Godot;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

public partial class MotionTrackingTest
{
    private async Task CheckRealCameraMotion()
    {
        string? root=System.Environment.GetEnvironmentVariable("KIWI_TEST_RGBD_ROOT");
        if(string.IsNullOrWhiteSpace(root)){GD.Print("SKIP real tracking RGB-D camera fixture");return;}
        const int w=640,h=480;
        var size=new Vector2(w,h);
        var frames=await FootageTrackingDecode.Read(ActorVideo.executable("ffmpeg"),Path.Combine(root,"motion.mkv"),w,h,0,.6,default,lowResource:true);
        var depth=File.ReadAllBytes(Path.Combine(root,"first-depth.bin"));
        Check(frames.Count==5&&depth.Length==w*h*2,"Real Redwood camera sequence and registered sensor depth decode correctly");
        if(frames.Count!=5||depth.Length!=w*h*2)return;
        var lines=File.ReadLines(Path.Combine(root,"odometry.log")).Where(s=>!string.IsNullOrWhiteSpace(s)).ToArray();
        var reference=new List<Transform3D>();
        for(int i=0;i+4<lines.Length;i+=5)
        {
            var m=lines.Skip(i+1).Take(4).Select(line=>line.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
                .Select(v=>float.Parse(v,CultureInfo.InvariantCulture)).ToArray()).ToArray();
            if(m.Any(row=>row.Length!=4))break;
            var b=new Basis(new Vector3(m[0][0],m[1][0],m[2][0]),new Vector3(m[0][1],m[1][1],m[2][1]),
                new Vector3(m[0][2],m[1][2],m[2][2])).Orthonormalized();
            reference.Add(new Transform3D(b,new Vector3(m[0][3],m[1][3],m[2][3])));
        }
        Check(reference.Count>=frames.Count,"Real RGB-D reference camera odometry supplies a pose for each captured view");
        if(reference.Count<frames.Count)return;
        var flip=new Basis(Vector3.Right,Vector3.Down,Vector3.Forward);
        var first=reference[0];
        var poses=reference.Take(frames.Count).Select(p=>first.AffineInverse()*p)
            .Select(p=>new Transform3D(flip*p.Basis*flip,flip*p.Origin)).ToArray();
        // The fixture uses registered PrimeSense images: fx=fy=525 px.
        var lens=new FootageCameraCalibration.Intrinsics(2*Math.Atan(h/(2*525d))*180/Math.PI,w/(double)h,
            new Vector2(319.5f/w,239.5f/h));
        float Z(Vector2 p)
        {
            int x=(int)Math.Round(p.X),y=(int)Math.Round(p.Y);
            if(x<2||x>=w-2||y<2||y>=h-2)return 0;
            int min=ushort.MaxValue,max=0;
            for(int dy=-1;dy<=1;dy++)for(int dx=-1;dx<=1;dx++)
            {
                int z=BinaryPrimitives.ReadUInt16LittleEndian(depth.AsSpan(((y+dy)*w+x+dx)*2,2));
                if(z<300||z>5500)return 0;
                min=Math.Min(min,z);max=Math.Max(max,z);
            }
            return max-min>60?0:BinaryPrimitives.ReadUInt16LittleEndian(depth.AsSpan((y*w+x)*2,2))/1000f;
        }
        var features=FootagePointTracker.Detect(frames[0].Image,72,new Rect2I(28,28,w-56,h-56),accept:p=>Z(p)>0);
        var tracks=new List<(Vector3 World,List<Vector2> Pixels)>();
        foreach(var p in features)
        {
            float z=Z(p);if(z<=0)continue;
            var ray=FootageCameraCalibration.WorldRay(lens,Transform3D.Identity,p/size);
            var world=ray*(z/-ray.Z);
            var samples=new List<Vector2>{p/size};
            var last=p;
            for(int i=1;i<frames.Count;i++)
            {
                var match=FootagePointTracker.Track(frames[i-1].Image,frames[i].Image,last,last,10,32,.76);
                if(!match.Found)break;
                var back=FootagePointTracker.Track(frames[i].Image,frames[i-1].Image,match.Position,last,10,16,.76);
                if(!back.Found||back.Position.DistanceTo(last)>1.5f)break;
                samples.Add(match.Position/size);last=match.Position;
            }
            if(samples.Count>=3)tracks.Add((world,samples));
        }
        Check(tracks.Count>=12,$"Real moving-camera footage retains {tracks.Count} depth-backed forward/backward-consistent features");
        if(tracks.Count<12)return;
        var recovered=new List<Transform3D>{Transform3D.Identity};
        double worstTranslation=0,worstRotation=0,worstReprojection=0;
        for(int i=1;i<frames.Count;i++)
        {
            var observations=tracks.Where(t=>t.Pixels.Count>i)
                .Select(t=>new FootageCameraResection.Observation(t.World,t.Pixels[i])).ToArray();
            var solution=FootageCameraResection.Solve(lens,observations,recovered[^1],.009,default);
            if(solution is not { } solve)break;
            recovered.Add(solve.Camera);
            worstTranslation=Math.Max(worstTranslation,solve.Camera.Origin.DistanceTo(poses[i].Origin));
            worstRotation=Math.Max(worstRotation,solve.Camera.Basis.GetRotationQuaternion().AngleTo(poses[i].Basis.GetRotationQuaternion())*180/Math.PI);
            worstReprojection=Math.Max(worstReprojection,solve.Error*h);
        }
        Check(recovered.Count==5&&worstTranslation<.12&&worstRotation<6&&worstReprojection<4.5,
            $"Metric camera resection from real image tracks and sensor depth agrees with reference odometry (views {recovered.Count}, translation {worstTranslation:F3} m, rotation {worstRotation:F2} deg, RMS {worstReprojection:F2} px-height)");
        if(recovered.Count<3)return;
        var errors=new List<float>();
        foreach(var track in tracks.Where(t=>t.Pixels.Count>=3))
        {
            int count=Math.Min(track.Pixels.Count,recovered.Count);
            var observations=Enumerable.Range(0,count).Select(i=>new FootageTriangulation.Observation(recovered[i],track.Pixels[i])).ToArray();
            if(FootageTriangulation.Solve(lens,observations,.008f) is { } point)
                errors.Add(point.World.DistanceTo(track.World)/Math.Max(.3f,track.World.Length()));
        }
        errors.Sort();
        Check(errors.Count>=8&&errors[errors.Count/2]<.25f,
            $"Multi-view triangulation of real tracks agrees with sensor depth (points {errors.Count}, median relative 3D error {(errors.Count>0?errors[errors.Count/2]:float.NaN):P1})");
    }
}
