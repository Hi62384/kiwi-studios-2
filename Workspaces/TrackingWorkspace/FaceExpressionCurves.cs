using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using Rows = Godot.Collections.Array<Godot.Collections.Dictionary>;

// Original model observations remain untouched. All derived curves are
// computed from source timestamps and the saved filter settings.
internal static class FaceExpressionCurves
{
    internal static int Radius(Settings track) => Math.Clamp(track.GetValueOrDefault("face_expression_radius", 2).AsInt32(),1,12);
    internal static float Strength(Settings track)
    {
        float strength=track.GetValueOrDefault("face_expression_strength",0f).AsSingle();
        return float.IsFinite(strength)?Math.Clamp(strength,0,1):0;
    }
    internal static double Interval(double fps) => 1/(double.IsFinite(fps)&&fps>0?Math.Clamp(fps,1,240):24);
    internal static double Time(Settings row) => row.GetValueOrDefault("time",double.NaN).AsDouble();
    internal static float[]? Raw(Settings row)
    {
        if(!row.GetValueOrDefault("valid",false).AsBool()||!double.IsFinite(Time(row)))return null;
        var scores=row.GetValueOrDefault("coefficients",Array.Empty<float>()).AsFloat32Array();
        return scores.Length==FootageFaceExpressions.Names.Length&&scores.All(v=>float.IsFinite(v)&&v>=0&&v<=1)?scores:null;
    }
    internal static int Nearest(Rows rows,double time)
    {
        if(rows.Count==0||!double.IsFinite(time))return -1;
        int a=0,b=rows.Count-1;
        while(a<b){int m=(a+b)/2;if(Time(rows[m])<time)a=m+1;else b=m;}
        return a>0&&Math.Abs(Time(rows[a-1])-time)<Math.Abs(Time(rows[a])-time)?a-1:a;
    }
    internal static float[]? Filter(Rows rows,int index,int radius,float strength,double fps,double[] cuts)
    {
        if(index<0||index>=rows.Count||Raw(rows[index]) is not { } current)return null;
        if(!float.IsFinite(strength)||strength<=0)return current;
        radius=Math.Clamp(radius,1,12);strength=Math.Clamp(strength,0,1);
        double maxGap=2.5*Interval(fps),at=Time(rows[index]);
        var sum=(float[])current.Clone();float total=1;
        foreach(int direction in new[]{-1,1})
        {
            double previous=at;
            for(int step=1;step<=radius;step++)
            {
                int next=index+direction*step;
                if(next<0||next>=rows.Count)break;
                double time=Time(rows[next]);
                if(!double.IsFinite(time)||Math.Abs(time-previous)>maxGap||
                    !FootageShotCuts.SameShot(cuts,at,time)||Raw(rows[next]) is not { } sample)break;
                previous=time;
                float weight=1f/(1+step);
                for(int j=0;j<sum.Length;j++)sum[j]+=sample[j]*weight;
                total+=weight;
            }
        }
        for(int j=0;j<sum.Length;j++)sum[j]=Mathf.Lerp(current[j],sum[j]/total,strength);
        return sum;
    }
    internal static object Export(Settings track,double[] cuts,double fps)
    {
        var rows=track["face_expressions"].AsGodotArray<Settings>();
        int radius=Radius(track);float strength=Strength(track);
        return new
        {
            face_id=track.GetValueOrDefault("face_group","").AsString(),
            anchor_track=track.GetValueOrDefault("id","").AsString(),
            model="MediaPipe Face Mesh V2 + face blendshapes",
            channels=FootageFaceExpressions.Names,
            smoothing=new{radius,strength},
            samples=Enumerable.Range(0,rows.Count).Where(i=>double.IsFinite(Time(rows[i]))).Select(i=>
            {
                var row=rows[i];var raw=Raw(row);
                float presence=row.GetValueOrDefault("presence",0f).AsSingle();
                return new{time=Time(row),presence=float.IsFinite(presence)?Math.Clamp(presence,0,1):0,
                    valid=raw!=null,coefficients=raw,smoothed_coefficients=strength>0?Filter(rows,i,radius,strength,fps,cuts):null};
            })
        };
    }
    internal readonly record struct Scalar(double Time,double Value,bool Valid);
    private static Scalar[] Reduce(List<Scalar> run,double tolerance)
    {
        if(run.Count<=2||tolerance<=0)return run.ToArray();
        var keep=new bool[run.Count];keep[0]=keep[^1]=true;
        var stack=new Stack<(int A,int B)>();stack.Push((0,run.Count-1));
        while(stack.Count>0)
        {
            var(a,b)=stack.Pop();double span=run[b].Time-run[a].Time;
            if(span<=0)continue;
            double max=tolerance;int at=-1;
            for(int i=a+1;i<b;i++)
            {
                double expected=run[a].Value+(run[b].Value-run[a].Value)*(run[i].Time-run[a].Time)/span;
                double error=Math.Abs(expected-run[i].Value);
                if(error>max){max=error;at=i;}
            }
            if(at>=0){keep[at]=true;stack.Push((a,at));stack.Push((at,b));}
        }
        return run.Where((_,i)=>keep[i]).ToArray();
    }

    // Bake only onto an explicitly selected, presently unanimated channel.
    // Missing footage does not get an invented measured score: an authored
    // fallback key restores the destination's default until a valid run.
    internal static ActorAnimationTrack? Bake(Settings anchor,int channel,string shape,double fps,double[] cuts,
        Func<double,double?> map,double start,double end,double fallback,double gain,double offset,double tolerance)
    {
        if(channel<1||channel>=FootageFaceExpressions.Names.Length||string.IsNullOrWhiteSpace(shape)||
            !double.IsFinite(start)||!double.IsFinite(end)||end<=start||!double.IsFinite(fallback)||
            !double.IsFinite(gain)||!double.IsFinite(offset)||!double.IsFinite(tolerance))return null;
        var rows=anchor["face_expressions"].AsGodotArray<Settings>();
        var raw=new List<Scalar>();double? previous=null;double interval=Interval(fps);double maxGap=2.5*interval;
        int radius=Radius(anchor);float strength=Strength(anchor);
        for(int i=0;i<rows.Count;i++)
        {
            double time=Time(rows[i]);if(!double.IsFinite(time)||map(time) is not { } local||
                !double.IsFinite(local)||local<start-1e-6||local>=end)continue;
            var scores=Filter(rows,i,radius,strength,fps,cuts);
            if(previous is { } earlier)
            {
                bool discontinuous=time-earlier>maxGap||!FootageShotCuts.SameShot(cuts,earlier,time);
                if(discontinuous&&raw.Count>0&&raw[^1].Valid)
                {
                    double cut=FootageShotCuts.Bounds(cuts,time).Start;
                    double gap=Math.Min(earlier+interval,cut);
                    if(gap>earlier+1e-6&&gap<time-1e-6&&map(gap) is { } missing&&missing>raw[^1].Time&&missing<local)
                        raw.Add(new(missing,fallback,false));
                    else if(local-raw[^1].Time>1e-6)
                        raw.Add(new(Math.Max(raw[^1].Time,local-1e-6),fallback,false));
                }
            }
            if(raw.Count>0&&local<=raw[^1].Time+1e-9)continue;
            raw.Add(new(local,scores==null?fallback:Math.Clamp(scores[channel]*gain+offset,0,1),scores!=null));
            previous=time;
        }
        if(!raw.Any(row=>row.Valid))return null;
        if(raw[0].Time>start+1e-6)raw.Insert(0,new(start,fallback,false));
        if(previous is { } last&&raw[^1].Valid&&map(last+interval) is { } tail&&tail>raw[^1].Time&&tail<end)
            raw.Add(new(tail,fallback,false));
        var reduced=new List<Scalar>();var run=new List<Scalar>();
        foreach(var item in raw)
        {
            if(item.Valid){run.Add(item);continue;}
            reduced.AddRange(Reduce(run,Math.Clamp(tolerance,0,.1)));run.Clear();
            reduced.Add(item);
        }
        reduced.AddRange(Reduce(run,Math.Clamp(tolerance,0,.1)));
        var track=new ActorAnimationTrack{path=new[]{"model_shape_weights",shape},label="Face tracking / "+shape};
        for(int i=0;i<reduced.Count;i++)
        {
            var item=reduced[i];
            track.keys.Add(new ActorKeyframe{id=ActorData.new_id(),time=item.Time,value=item.Value,
                interpolation=!item.Valid||i+1<reduced.Count&&!reduced[i+1].Valid?
                    ActorKeyframe.Interpolation.STEP:ActorKeyframe.Interpolation.LINEAR});
        }
        return track;
    }
}
