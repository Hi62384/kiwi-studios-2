using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Sample = MotionTrackingWorkspace.Sample;
using Settings = Godot.Collections.Dictionary;

// Local MoveNet MultiPose output: six rows of 17 y/x/score joints, box and person score.
// Association uses transient motion, clothing-region appearance and body proportions, never facial identity.
internal static class FootageMultiPose
{
    internal sealed record Detection(Rect2 Box, Sample[] Joints, float Quality, Vector3 Color, Vector3? LowerColor = null);
    // Keep a slowly changing appearance reference, not a sequence of images.
    // Unknown evidence is distinct from a mismatch; long-range recovery must
    // have both independent clothing regions and a compatible body shape.
    internal sealed record Frame(double Time, Detection[] People);
    internal sealed class Subject
    {
        internal string Group = "";
        internal Detection Last;
        internal double LastTime;
        internal Vector2 Velocity;
        internal Vector3 Appearance;
        internal Vector3? LowerAppearance;
        internal readonly List<Sample>[] Joints = Enumerable.Range(0, 17).Select(_ => new List<Sample>()).ToArray();
        internal Subject(Detection first, double time)
        { Last = first; LastTime = time; Appearance = first.Color; LowerAppearance = first.LowerColor; }
        // Only one lightweight, non-biometric checkpoint per subject is kept.
        // Its joint positions bind the evidence to the last actual observation;
        // corrections, relinking or retracking older frames cannot silently
        // borrow appearance/motion evidence from a different anchor.
        internal Settings AssociationCheckpoint()
        {
            int observed = 0;
            for (int i = 0; i < 17; i++)
                if (Last.Joints[i].Observed && float.IsFinite(Last.Joints[i].Quality) &&
                    Last.Joints[i].Quality > 0 && Last.Joints[i].Quality <= 1) observed |= 1 << i;
            return new Settings
            {
                ["time"] = LastTime, ["box"] = Last.Box, ["velocity"] = Velocity,
                ["upper"] = Appearance, ["lower"] = LowerAppearance ?? new Vector3(-1, -1, -1),
                ["quality"] = Last.Quality, ["points"] = Last.Joints.Select(j => j.Point).ToArray(),
                ["observed"] = observed
            };
        }

        internal bool RestoreAssociation(Settings state)
        {
            double time = state.GetValueOrDefault("time", double.NaN).AsDouble();
            if (!double.IsFinite(time) || Math.Abs(time - LastTime) > 1e-5) return false;
            var points = state.GetValueOrDefault("points", Array.Empty<Vector2>()).AsVector2Array();
            int observed = state.GetValueOrDefault("observed", 0).AsInt32();
            if (points.Length != 17 || observed == 0 || (observed & ~((1 << 17) - 1)) != 0) return false;
            for (int i = 0; i < 17; i++)
            {
                var joint = Last.Joints[i];
                if (joint.Manual || joint.Observed != ((observed & (1 << i)) != 0) ||
                    joint.Observed && (!points[i].IsFinite() || joint.Point.DistanceSquaredTo(points[i]) > 1e-10f))
                    return false;
            }
            var box = state.GetValueOrDefault("box", new Rect2()).AsRect2();
            var velocity = state.GetValueOrDefault("velocity", Vector2.Zero).AsVector2();
            var upper = state.GetValueOrDefault("upper", new Vector3(-1, -1, -1)).AsVector3();
            var lower = state.GetValueOrDefault("lower", new Vector3(-1, -1, -1)).AsVector3();
            float quality = state.GetValueOrDefault("quality", 0f).AsSingle();
            if (!box.Position.IsFinite() || !box.Size.IsFinite() || !box.HasArea() ||
                box.Position.X < 0 || box.Position.Y < 0 || box.End.X > 1.0001f || box.End.Y > 1.0001f ||
                !velocity.IsFinite() || !float.IsFinite(quality) || quality <= 0 || quality > 1)
                return false;
            Last = Last with { Box = box, Quality = quality };
            Velocity = velocity.LimitLength(2);
            Appearance = ValidColor(upper) ? upper : new Vector3(-1, -1, -1);
            LowerAppearance = ValidColor(lower) ? lower : null;
            return true;
        }

        internal void Append(double time, Detection? hit, bool uncertain)
        {
            if (hit != null)
            {
                double dt = time - LastTime;
                if (Math.Abs(dt) > 1.5) Velocity = Vector2.Zero;
                else if (Math.Abs(dt) > .0001) Velocity = Velocity.Lerp(((hit.Box.GetCenter() - Last.Box.GetCenter()) / (float)dt).LimitLength(2), .6f);
                // Do not contaminate the stable appearance model after a
                // prolonged gap or from a low-confidence detection.
                if (hit.Quality >= .65f && Math.Abs(dt) <= .5)
                {
                    if (ValidColor(hit.Color))
                        Appearance = ValidColor(Appearance) ? Appearance.Lerp(hit.Color, .12f) : hit.Color;
                    if (hit.LowerColor is { } lower && ValidColor(lower))
                        LowerAppearance = LowerAppearance is { } before && ValidColor(before) ? before.Lerp(lower, .12f) : lower;
                }
                Last = hit; LastTime = time;
            }
            for (int i = 0; i < 17; i++)
            {
                var joint = hit?.Joints[i] ?? default;
                var prior = Joints[i].Count > 0 ? Joints[i][^1].Point : Last.Joints[i].Point;
                if (!prior.IsFinite()) prior = Last.Box.GetCenter();
                Joints[i].Add(hit != null && joint.Observed && float.IsFinite(joint.Quality) && joint.Quality > 0 && joint.Quality <= 1
                    ? joint with { Time = time }
                    : new Sample(time, prior, 0, false, true, uncertain));
            }
        }
    }
    private static double Area(Rect2 r) => r.Size.X * r.Size.Y;
    private static bool ValidColor(Vector3 c) => c.IsFinite() &&
        c.X is >= 0 and <= 1 && c.Y is >= 0 and <= 1 && c.Z is >= 0 and <= 1;
    private static double ColorDistance(Vector3 a, Vector3 b)
    {
        // Chromaticity is less sensitive to moderate exposure variation;
        // retain some luminance evidence so black/white clothes differ.
        float sa = a.X+a.Y+a.Z, sb=b.X+b.Y+b.Z;
        var ca = a / Math.Max(.12f,sa); var cb = b / Math.Max(.12f,sb);
        return .65 * ca.DistanceTo(cb) + .35 * a.DistanceTo(b);
    }
    private static readonly (int A,int B)[] ProportionBones =
        [(5,6),(11,12),(5,11),(6,12),(5,7),(6,8),(7,9),(8,10),(11,13),(12,14),(13,15),(14,16)];
    private static double? ProportionDistance(Detection a, Detection b)
    {
        // Ratios to each person's box height are rough, view-dependent
        // evidence, not a biometric identity or an exact skeletal model.
        double sum=0; int n=0;
        foreach(var (i,j) in ProportionBones)
        {
            if(!a.Joints[i].Observed||!a.Joints[j].Observed||!b.Joints[i].Observed||!b.Joints[j].Observed)continue;
            double x=a.Joints[i].Point.DistanceTo(a.Joints[j].Point)/Math.Max(.05f,a.Box.Size.Y);
            double y=b.Joints[i].Point.DistanceTo(b.Joints[j].Point)/Math.Max(.05f,b.Box.Size.Y);
            if(!double.IsFinite(x)||!double.IsFinite(y))continue;
            sum+=Math.Min(1,Math.Abs(x-y)/Math.Max(.06,Math.Max(x,y)));n++;
        }
        return n>=5?sum/n:null;
    }
    private static double Cost(Subject subject, Detection candidate, double time)
    {
        double elapsed = time - subject.LastTime;
        double age = Math.Abs(elapsed);
        var last = subject.Last.Box;
        var predicted = last.GetCenter() + (subject.Velocity * (float)Math.Clamp(elapsed, -.45, .45)).LimitLength(.16f);
        double distance = predicted.DistanceTo(candidate.Box.GetCenter());
        double scale = Math.Max(.055, last.Size.Length());
        bool upperKnown = ValidColor(subject.Appearance) && ValidColor(candidate.Color);
        bool lowerKnown = subject.LowerAppearance is { } lower && ValidColor(lower) &&
            candidate.LowerColor is { } other && ValidColor(other);
        double upper = upperKnown ? ColorDistance(subject.Appearance, candidate.Color) : .18;
        double bottom = lowerKnown ? ColorDistance(subject.LowerAppearance!.Value,candidate.LowerColor!.Value) : .18;
        double color = lowerKnown ? .5*(upper+bottom) : upper;
        double ratio = Math.Abs(Math.Log(Math.Max(.0001, Area(candidate.Box)) / Math.Max(.0001, Area(last))));
        double? proportion = ProportionDistance(subject.Last,candidate);
        if (ratio > 1.25 || color > .65 || lowerKnown && bottom > .55 || upperKnown && upper > .65) return double.PositiveInfinity;
        if (age > 1.5)
        {
            // After a long absence, extrapolated position is no longer a
            // trustworthy hard gate. Permit a distant return only with
            // independent strong evidence; global assignment still rejects
            // nearly equal alternatives below.
            bool strong = upperKnown && lowerKnown && upper < .14 && bottom < .14 &&
                ratio < .65 && proportion is { } shape && shape < .24;
            if (strong) return .12 + .18*Math.Min(1,distance/scale) + .5*color + .18*ratio + .18*proportion!.Value;
            // Position alone after a long absence cannot establish continuity.
            // Leave the old identity lost instead of silently attaching it to
            // an unrelated person who happens to occupy the predicted region.
            return double.PositiveInfinity;
        }
        if (distance > Math.Min(.32, scale * (.55 + Math.Min(age, 1) * .5))) return double.PositiveInfinity;
        return distance / scale + .38 * ratio + .48 * color + .12 * (1 - candidate.Quality) + .12*(proportion??0);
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
    internal static List<Subject> Associate(IEnumerable<Frame> frames, int maximum, CancellationToken token, List<Subject>? seeds = null, int direction = 1)
    {
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        maximum = Math.Clamp(maximum, 1, 6);
        var subjects = seeds ?? new List<Subject>();
        double previousTime = subjects.Select(s => direction * s.LastTime).DefaultIfEmpty(double.NegativeInfinity).Max();
        foreach (var frame in frames)
        {
            token.ThrowIfCancellationRequested();
            if (!double.IsFinite(frame.Time) || direction * frame.Time < previousTime - 1e-5) continue;
            previousTime = Math.Max(previousTime, direction * frame.Time);
            var people = frame.People.Where(p => p.Box.HasArea() && p.Box.Position.IsFinite() && p.Box.Size.IsFinite() &&
                    float.IsFinite(p.Quality) && p.Quality > 0 && p.Quality <= 1 && p.Joints.Length == 17 &&
                    p.Joints.Count(j => j.Observed && float.IsFinite(j.Quality) && j.Quality > 0 && j.Quality <= 1) >= 4)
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
        int width, int height, float threshold, int maximum, CancellationToken token, List<Subject>? seeds = null, int direction = 1)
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
                    // Independent torso and lower-body patches reduce
                    // ambiguity between similar shirts. Prefer the observed
                    // shoulders/hips when available, not a face crop.
                    Vector3 Patch(Vector2 lo,Vector2 hi)
                    {
                        var color=Vector3.Zero; int count=0;
                        for(int y=0;y<4;y++)for(int x=0;x<4;x++)
                        {
                            var uv=lo+(hi-lo)*new Vector2((x+.5f)/4,(y+.5f)/4);
                            if(uv.X<0||uv.X>=1||uv.Y<0||uv.Y>=1)continue;
                            int p=((int)(uv.Y*height)*width+(int)(uv.X*width))*3;
                            color+=new Vector3(frame.Pixels[p],frame.Pixels[p+1],frame.Pixels[p+2])/255;count++;
                        }
                        return count>=8?color/count:new Vector3(-1,-1,-1);
                    }
                    var upperLo=box.Position+box.Size*new Vector2(.32f,.34f);
                    var upperHi=box.Position+box.Size*new Vector2(.68f,.61f);
                    if(!joints[5].Lost&&!joints[6].Lost&&!joints[11].Lost&&!joints[12].Lost)
                    {
                        var shoulders=(joints[5].Point+joints[6].Point)*.5f;
                        var hips=(joints[11].Point+joints[12].Point)*.5f;
                        var c=shoulders.Lerp(hips,.55f);
                        var extent=new Vector2(Math.Max(.02f,Math.Abs(joints[5].Point.X-joints[6].Point.X)*.32f),
                            Math.Max(.015f,Math.Abs(hips.Y-shoulders.Y)*.22f));
                        upperLo=c-extent;upperHi=c+extent;
                    }
                    var color=Patch(upperLo,upperHi);
                    var lowerColor=Patch(box.Position+box.Size*new Vector2(.32f,.64f),box.Position+box.Size*new Vector2(.68f,.86f));
                    detections.Add(new Detection(box,joints,score,color,ValidColor(lowerColor)?lowerColor:null));
                }
                yield return new Frame(frame.Seconds,detections.ToArray());
            }
        }
        return Associate(Read(),maximum,token,seeds,direction);
    }
}
