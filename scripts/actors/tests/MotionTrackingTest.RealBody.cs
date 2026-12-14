using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

public partial class MotionTrackingTest
{
    private async Task CheckPretrainedBodyFootage()
    {
        string? model=System.Environment.GetEnvironmentVariable("KIWI_TEST_REAL_BODY_MODEL");
        string? multi=System.Environment.GetEnvironmentVariable("KIWI_TEST_REAL_MULTI_MODEL");
        string? first=System.Environment.GetEnvironmentVariable("KIWI_TEST_BODY_FOOTAGE");
        string? firstReference=System.Environment.GetEnvironmentVariable("KIWI_TEST_BODY_REFERENCE");
        string? second=System.Environment.GetEnvironmentVariable("KIWI_TEST_SQUAT_FOOTAGE");
        string? secondReference=System.Environment.GetEnvironmentVariable("KIWI_TEST_SQUAT_REFERENCE");
        if(new[]{model,multi,first,firstReference,second,secondReference}.Any(string.IsNullOrWhiteSpace))
        {GD.Print("SKIP real tracking body fixtures (models/reference trajectories not configured)");return;}
        string[] names=FootageBodyLandmarks.Names.Select(n=>n.ToLowerInvariant().Replace(' ','_')).ToArray();
        int[] blaze={0,2,5,7,8,11,12,13,14,15,16,23,24,25,26,27,28};
        foreach(var (footage,reference,mediaPipe) in new[]{(first!,firstReference!,false),(second!,secondReference!,true)})
        {
            using var info=ActorVideo.info(footage);
            int ow=info["width"].AsInt32(),oh=info["height"].AsInt32();
            double fps=info.GetValueOrDefault("fps",30d).AsDouble();
            float ratio=Math.Min(1,640f/Math.Max(ow,oh));
            int w=Math.Max(16,(int)Math.Round(ow*ratio)),h=Math.Max(16,(int)Math.Round(oh*ratio));
            var size=new Vector2(ow,oh);
            using var json=JsonDocument.Parse(File.ReadAllText(reference));
            var source=json.RootElement;
            Vector2[] Reference(int index)=>Enumerable.Range(0,17).Select(j=>
            {
                var p=mediaPipe?source[index][blaze[j]]:source[index].GetProperty(names[j]);
                return (mediaPipe?new Vector2(p[0].GetSingle(),p[1].GetSingle()):
                    new Vector2(p.GetProperty("x").GetSingle(),p.GetProperty("y").GetSingle()))/size;
            }).ToArray();
            var decoder=ActorVideo.executable("ffmpeg");
            int count=Math.Min(16,source.GetArrayLength());
            var frames=await FootageTrackingDecode.ReadRgb(decoder,footage,w,h,0,count/Math.Max(1,fps),default,lowResource:true);
            frames=frames.Take(count).ToList();
            Check(frames.Count>=8&&frames.Sum(f=>(long)f.Pixels.Length)<=FootageTrackingDecode.MemoryBudget&&
                frames.Zip(frames.Skip(1),(a,b)=>a.Seconds<b.Seconds).All(x=>x),
                $"Reference body clip {Path.GetFileName(footage)} decodes original timestamps with bounded RGB memory");
            if(frames.Count<8)continue;
            int Index(double time)=>Math.Clamp((int)Math.Round((time-frames[0].Seconds)*fps),0,source.GetArrayLength()-1);
            Rect2 Seed(Vector2[] p)
            {
                var low=p.Aggregate((a,b)=>a.Min(b));var high=p.Aggregate((a,b)=>a.Max(b));
                var box=new Rect2(low,high-low);
                return box.Grow(.12f).Intersection(new Rect2(Vector2.Zero,Vector2.One));
            }
            var seed=Seed(Reference(0));
            var single=FootageBodyLandmarks.Analyze(model!,frames,w,h,seed,.25f,default);
            var observed=new List<double>();int eligible=0,valid=0;
            for(int i=0;i<frames.Count;i++)
            {
                var points=Reference(Index(frames[i].Seconds));
                for(int j=0;j<17;j++)
                {
                    if(!points[j].IsFinite()||points[j].X<0||points[j].X>1||points[j].Y<0||points[j].Y>1)continue;
                    eligible++;
                    if(!single[j][i].Observed)continue;
                    valid++;
                    observed.Add(((single[j][i].Point-points[j])*size).Length()/Math.Max(1,oh));
                }
            }
            observed.Sort();
            double median=observed.Count>0?observed[observed.Count/2]:double.PositiveInfinity;
            Check(valid>=eligible*.6&&median<.07&&single.All(j=>j.Select(s=>s.Time).SequenceEqual(frames.Select(f=>f.Seconds))),
                $"Pretrained SinglePose agrees with saved detector reference {Path.GetFileName(footage)} ({valid}/{eligible} visible, median normalized error {median:F3})");
            var regions=Enumerable.Repeat<Rect2?>(seed,frames.Count).ToArray();regions[3]=null;
            var repaired=FootageBodyLandmarks.Analyze(model!,frames.Take(6).ToArray(),w,h,seed,.25f,default,regions.Take(6).ToArray());
            Check(repaired.All(j=>j[3].Lost)&&repaired.Count(j=>j[4].Observed)>=8,
                "Pretrained body tracker preserves a deliberately missing region and resumes measurement on the next visible frame");
            // Run MultiPose on actual footage, not constant synthetic tensors.
            // Keep the window short and compare the dominant session-local
            // subject to reference coordinates, without claiming true IDs.
            var subjects=FootageMultiPose.Analyze(multi!,frames,w,h,.2f,4,default);
            if(!mediaPipe)
            {
                var backwards=frames.Take(8).Reverse().ToArray();
                var reversed=FootageMultiPose.Analyze(multi!,backwards,w,h,.2f,4,default,direction:-1);
                Check(reversed.Any(s=>s.Joints.Count(j=>j.Count==backwards.Length&&j.Count(v=>v.Observed)>=6)>=7)&&
                    reversed.All(s=>s.Joints[0].Zip(s.Joints[0].Skip(1),(a,b)=>a.Time>b.Time).All(ok=>ok)),
                    "Pretrained MultiPose tracks real footage backwards in original presentation time order");
            }
            var best=subjects.Select(subject=>
            {
                var errors=new List<double>();int hits=0;
                foreach(var joint in subject.Joints.Select((samples,j)=>(Samples:samples,Joint:j)))
                foreach(var sample in joint.Samples.Where(s=>s.Observed))
                {
                    var target=Reference(Index(sample.Time))[joint.Joint];
                    if(!target.IsFinite()||target.X<0||target.X>1||target.Y<0||target.Y>1)continue;
                    double error=((sample.Point-target)*size).Length()/Math.Max(1,oh);
                    errors.Add(error);if(error<.12)hits++;
                }
                errors.Sort();return (Hits:hits,Median:errors.Count>0?errors[errors.Count/2]:double.PositiveInfinity);
            }).OrderByDescending(s=>s.Hits).FirstOrDefault();
            Check(subjects.Count>0&&best.Hits>=frames.Count*7&&best.Median<.10,
                $"Pretrained MultiPose follows reference body motion on {Path.GetFileName(footage)} ({best.Hits} agreeing joint observations; median {best.Median:F3})");
        }
    }
}
