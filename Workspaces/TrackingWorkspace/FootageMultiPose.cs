using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Sample = MotionTrackingWorkspace.Sample;

// Local MoveNet MultiPose output: six rows of 17 y/x/score joints, box and person score.
// Association uses only transient spatial and clothing-color evidence, never facial identity.
internal static class FootageMultiPose
{
    internal sealed record Detection(Rect2 Box, Sample[] Joints, float Quality, Vector3 Color);
    internal sealed record Frame(double Time, Detection[] People);
    internal sealed class Subject
    {
        internal string Group = "";
        internal Detection Last;
        internal double LastTime;
        internal Vector2 Velocity;
        internal readonly List<Sample>[] Joints = Enumerable.Range(0, 17).Select(_ => new List<Sample>()).ToArray();
        internal Subject(Detection first, double time) { Last = first; LastTime = time; }
        internal void Append(double time, Detection? hit, bool uncertain)
        {
            if (hit != null)
            {
                double dt = time - LastTime;
                if (dt > .0001) Velocity = Velocity.Lerp(((hit.Box.GetCenter() - Last.Box.GetCenter()) / (float)dt).LimitLength(2), .6f);
                Last = hit; LastTime = time;
            }
            for (int i = 0; i < 17; i++)
            {
                var joint = hit?.Joints[i] ?? default;
                var prior = Joints[i].Count > 0 ? Joints[i][^1].Point : Last.Joints[i].Point;
                Joints[i].Add(hit != null && !joint.Lost
                    ? joint with { Time = time }
                    : new Sample(time, prior, 0, false, true, uncertain));
            }
        }
    }
    private static double Area(Rect2 r) => r.Size.X * r.Size.Y;
    private static double Cost(Subject subject, Detection candidate, double time)
    {
        double age = Math.Max(0, time - subject.LastTime);
        var last = subject.Last.Box;
        var predicted = last.GetCenter() + (subject.Velocity * (float)Math.Min(age, .45)).LimitLength(.16f);
        double distance = predicted.DistanceTo(candidate.Box.GetCenter());
        double scale = Math.Max(.055, last.Size.Length());
        double color = subject.Last.Color.X < 0 || candidate.Color.X < 0 ? .18 : subject.Last.Color.DistanceTo(candidate.Color);
        double ratio = Math.Abs(Math.Log(Math.Max(.0001, Area(candidate.Box)) / Math.Max(.0001, Area(last))));
        if (distance > Math.Min(.32, scale * (.55 + Math.Min(age, 1) * .5)) || ratio > 1.25 || color > .65) return double.PositiveInfinity;
        if (age > 1.5 && (distance > scale * .4 || color > .25)) return double.PositiveInfinity;
        return distance / scale + .38 * ratio + .48 * color + .12 * (1 - candidate.Quality);
    }
    private static (double Cost, int[] Picks) Assign(double[,] costs, int blockA = -1, int blockB = -1)
    {
        int n = costs.GetLength(0), m = costs.GetLength(1), masks = 1 << m;
        var dp = new double[n + 1, masks];
        var choice = new int[n, masks];
        for (int i = n - 1; i >= 0; i--)
            for (int mask = 0; mask < masks; mask++)
            {
                double best = .9 + dp[i + 1, mask]; int pick = -1;
                for (int j = 0; j < m; j++)
                {
                    if ((mask & (1 << j)) != 0 || (i == blockA && j == blockB) || costs[i,j] >= .9) continue;
                    double value = costs[i,j] + dp[i + 1, mask | (1 << j)];
                    if (value < best - 1e-8) { best = value; pick = j; }
                }
                dp[i,mask] = best; choice[i,mask] = pick;
            }
        var picks = new int[n]; int used = 0;
        for (int i = 0; i < n; i++) { picks[i] = choice[i,used]; if (picks[i] >= 0) used |= 1 << picks[i]; }
        return (dp[0,0], picks);
    }
    internal static List<Subject> Associate(IEnumerable<Frame> frames, int maximum, CancellationToken token, List<Subject>? seeds = null)
    {
        maximum = Math.Clamp(maximum, 1, 6);
        var subjects = seeds ?? new List<Subject>();
        foreach (var frame in frames)
        {
            token.ThrowIfCancellationRequested();
            var people = frame.People.Where(p => p.Box.HasArea() && p.Box.Position.IsFinite() && p.Box.Size.IsFinite() && p.Joints.Length == 17)
                .OrderByDescending(p => p.Quality).Take(6).ToArray();
            int n = subjects.Count, m = people.Length;
            var costs = new double[n,m];
            for (int i = 0; i < n; i++) for (int j = 0; j < m; j++) costs[i,j] = Cost(subjects[i], people[j], frame.Time);
            var assignment = Assign(costs); var used = new bool[m];
            for (int i = 0; i < n; i++)
            {
                int j = assignment.Picks[i];
                bool uncertain = j >= 0 && Assign(costs, i, j).Cost - assignment.Cost < .10;
                if (j >= 0) used[j] = true;
                if (j < 0) uncertain = Enumerable.Range(0,m).Any(k => costs[i,k] < .9);
                subjects[i].Append(frame.Time, j >= 0 && !uncertain ? people[j] : null, uncertain);
            }
            for (int j = 0; j < m && subjects.Count < maximum; j++)
            {
                // Never create a new ID for a plausible but ambiguous existing subject.
                if (used[j] || Enumerable.Range(0,n).Any(i => costs[i,j] < .9)) continue;
                var subject = new Subject(people[j], frame.Time);
                subject.Append(frame.Time, people[j], false); subjects.Add(subject);
            }
        }
        return subjects;
    }
    internal static List<Subject> Analyze(string model, IReadOnlyList<FootageTrackingDecode.TimedPixels> frames,
        int width, int height, float threshold, int maximum, CancellationToken token, List<Subject>? seeds = null)
    {
        using var session = new LocalOnnxSession(model);
        var input = session.Input.Dimensions;
        bool last = input.Length == 4 && input[3] == 3;
        bool first = input.Length == 4 && input[1] == 3;
        if ((!last && !first) || input[0] is not (1 or -1)) throw new InvalidDataException("Choose a MoveNet MultiPose ONNX model.");
        int w = checked((int)input[last ? 2 : 3]), h = checked((int)input[last ? 1 : 2]);
        w = w == -1 ? 256 : w; h = h == -1 ? 256 : h;
        if (w is < 16 or > 640 || h is < 16 or > 640 || width <= 0 || height <= 0) throw new InvalidDataException("MultiPose input must be 16–640 pixels.");
        long[] shape = last ? new long[] { 1,h,w,3 } : new long[] { 1,3,h,w };
        Array pixels = session.Input.Type switch {
            LocalOnnxSession.Float32 => new float[w*h*3], LocalOnnxSession.UInt8 => new byte[w*h*3],
            LocalOnnxSession.Int32 => new int[w*h*3], LocalOnnxSession.Int64 => new long[w*h*3],
            _ => throw new InvalidDataException("Unsupported MultiPose input type.")
        };
        var target = new Vector2(w,h); var size = new Vector2(width,height);
        var resized = size * Math.Min(w/(float)width,h/(float)height); var inset = (target-resized)*.5f;
        var coords = new Vector2[w*h];
        for (int y=0;y<h;y++) for(int x=0;x<w;x++)
        {
            var uv=(new Vector2(x+.5f,y+.5f)-inset)/resized;
            coords[y*w+x] = uv.X is <0 or >=1 || uv.Y is <0 or >=1 ? new Vector2(-1,-1) :
                (uv*size-Vector2.One*.5f).Clamp(Vector2.Zero,size-Vector2.One);
        }
        Vector2 Decode(float y,float x) => (new Vector2(x,y)*target-inset)/resized;
        IEnumerable<Frame> Read()
        {
            foreach(var frame in frames)
            {
                token.ThrowIfCancellationRequested();
                FootageBodyLandmarks.StorePixels(pixels,frame.Pixels,coords,width,height,last,token);
                var (values,actual)=session.Predict(pixels,shape,token);
                if(actual is not [1,6,56] || values.Length!=336) throw new InvalidDataException("Expected MoveNet MultiPose output [1,6,56].");
                var detections=new List<Detection>(6);
                for(int person=0;person<6;person++)
                {
                    int at=person*56; float score=values[at+55];
                    if(!float.IsFinite(score)||score<threshold||score>1) continue;
                    var a=Decode(values[at+51],values[at+52]); var b=Decode(values[at+53],values[at+54]);
                    if(!a.IsFinite()||!b.IsFinite()||b.X<=a.X||b.Y<=a.Y) continue;
                    var box=new Rect2(a,b-a).Intersection(new Rect2(Vector2.Zero,Vector2.One));
                    if(box.Size.X*width<6||box.Size.Y*height<6) continue;
                    var joints=new Sample[17];
                    for(int k=0;k<17;k++)
                    {
                        int j=at+k*3; var uv=Decode(values[j],values[j+1]); float q=values[j+2];
                        bool lost=!uv.IsFinite()||!float.IsFinite(q)||q<threshold||q>1||uv.X is <0 or >1||uv.Y is <0 or >1;
                        joints[k]=new Sample(frame.Seconds,lost?box.GetCenter():uv,lost?0:q,false,lost);
                    }
                    if(joints.Count(j=>!j.Lost)<4)continue;
                    // Sample a small torso patch for clothing color; no face crop or embedding is retained.
                    var color=Vector3.Zero; int count=0;
                    for(int y=0;y<4;y++)for(int x=0;x<4;x++)
                    {
                        var uv=box.Position+box.Size*new Vector2(.32f+.12f*x,.34f+.09f*y);
                        int p=(Math.Clamp((int)(uv.Y*height),0,height-1)*width+Math.Clamp((int)(uv.X*width),0,width-1))*3;
                        color+=new Vector3(frame.Pixels[p],frame.Pixels[p+1],frame.Pixels[p+2])/255;count++;
                    }
                    detections.Add(new Detection(box,joints,score,color/count));
                }
                yield return new Frame(frame.Seconds,detections.ToArray());
            }
        }
        return Associate(Read(),maximum,token,seeds);
    }
}
