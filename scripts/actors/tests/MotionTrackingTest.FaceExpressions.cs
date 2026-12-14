using Godot;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingTest
{
    private async Task CheckFaceExpressions()
    {
        var xyz=new float[478*3];
        for(int i=0;i<478;i++){xyz[i*3]=64+i%100;xyz[i*3+1]=96+i%80;}
        var input=new float[146*2];
        Check(FootageFaceExpressions.Names.Length==52 && FootageFaceExpressions.Names[25]=="jawOpen" &&
            FootageFaceExpressions.TryLandmarkInput(xyz,new Rect2(10,20,256,256),input)&&
            Math.Abs(input[0]-74)<.001f&&Math.Abs(input[1]-116)<.001f,"Face expression model uses the documented 146-point pixel input and 52 channel order");
        xyz[0]=float.NaN;
        Check(!FootageFaceExpressions.TryLandmarkInput(xyz,new Rect2(10,20,256,256),input),"Invalid mesh points cannot generate expression measurements");
        var track=new Settings();
        var coefficients=Enumerable.Range(0,52).Select(i=>i/52f).ToArray();
        MotionTrackingWorkspace.MergeFaceExpressions(track,0,1,new[]{new FootageFaceExpressions.Observation(0,.9f,coefficients),
            new FootageFaceExpressions.Observation(1,0,null)});
        MotionTrackingWorkspace.MergeFaceExpressions(track,1,2,new[]{new FootageFaceExpressions.Observation(1,.8f,coefficients),
            new FootageFaceExpressions.Observation(2,0,null)});
        var rows=track["face_expressions"].AsGodotArray<Settings>();
        Check(rows.Count==3&&rows[0]["valid"].AsBool()&&rows[1]["valid"].AsBool()&&!rows[2]["valid"].AsBool(),
            "Expression retracking preserves observations outside the corrected range and explicit gaps");
        string? mesh=System.Environment.GetEnvironmentVariable("KIWI_TEST_FACE_MESH_MODEL");
        string? blend=System.Environment.GetEnvironmentVariable("KIWI_TEST_FACE_EXPRESSIONS_MODEL");
        string? footage=System.Environment.GetEnvironmentVariable("KIWI_TEST_VITTRACK_FOOTAGE");
        string? gt=System.Environment.GetEnvironmentVariable("KIWI_TEST_VITTRACK_GROUND_TRUTH");
        if(new[]{mesh,blend,footage,gt}.Any(string.IsNullOrWhiteSpace))
        {GD.Print("SKIP real tracking expressions (local model fixtures not set)");return;}
        using var info=ActorVideo.info(footage!);
        int w=info["width"].AsInt32(),h=info["height"].AsInt32();
        double fps=info.GetValueOrDefault("fps",25d).AsDouble();
        var boxes=File.ReadLines(gt!).Where(s=>!string.IsNullOrWhiteSpace(s)).Take(12)
            .Select(s=>s.Split(',').Select(v=>float.Parse(v,CultureInfo.InvariantCulture)).ToArray())
            .Select(v=>(Rect2?)new Rect2(v[0]/w,v[1]/h,v[2]/w,v[3]/h)).ToArray();
        var frames=await FootageTrackingDecode.ReadRgb(ActorVideo.executable("ffmpeg"),footage!,w,h,0,boxes.Length/Math.Max(1,fps),default,lowResource:true);
        if(frames.Count>boxes.Length)frames.RemoveRange(boxes.Length,frames.Count-boxes.Length);
        Check(frames.Count>=8,"Real facial expression footage decodes enough annotated frames");
        if(frames.Count<8)return;
        boxes=boxes.Take(frames.Count).ToArray();
        boxes[3]=null;
        var measured=FootageFaceExpressions.Analyze(mesh!,blend!,frames,w,h,boxes,default);
        var valid=measured.Where(row=>row.Coefficients!=null).ToArray();
        Check(valid.Length>=Math.Max(3,frames.Count/2)&&measured[3].Coefficients==null&&
            measured.Select(s=>s.Time).SequenceEqual(frames.Select(s=>s.Seconds))&&
            valid.All(s=>s.Coefficients!.Length==52&&s.Coefficients.All(v=>float.IsFinite(v)&&v>=0&&v<=1)),
            $"Pretrained models produce bounded facial movement channels from real footage ({valid.Length}/{frames.Count}) and preserve missing observations");
        Check(valid.Length>=2&&valid.Skip(1).Any(s=>s.Coefficients!.Zip(valid[0].Coefficients!).Any(p=>Math.Abs(p.First-p.Second)>.0001f)),
            "Learned expression channels respond to changes in real decoded images");
    }
}
