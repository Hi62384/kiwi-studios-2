using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

// MediaPipe Face Mesh V2 / MLP-Mixer model interface. The landmark subset and
// channel order follow Google's face_blendshapes_graph.cc (Apache-2.0).
// https://github.com/google-ai-edge/mediapipe/blob/master/mediapipe/tasks/cc/vision/face_landmarker/face_blendshapes_graph.cc
internal static class FootageFaceExpressions
{
    internal readonly record struct Observation(double Time, float Presence, float[]? Coefficients);
    internal static readonly string[] Names = {
        "_neutral","browDownLeft","browDownRight","browInnerUp","browOuterUpLeft","browOuterUpRight",
        "cheekPuff","cheekSquintLeft","cheekSquintRight","eyeBlinkLeft","eyeBlinkRight","eyeLookDownLeft","eyeLookDownRight",
        "eyeLookInLeft","eyeLookInRight","eyeLookOutLeft","eyeLookOutRight","eyeLookUpLeft","eyeLookUpRight",
        "eyeSquintLeft","eyeSquintRight","eyeWideLeft","eyeWideRight","jawForward","jawLeft","jawOpen","jawRight",
        "mouthClose","mouthDimpleLeft","mouthDimpleRight","mouthFrownLeft","mouthFrownRight","mouthFunnel","mouthLeft",
        "mouthLowerDownLeft","mouthLowerDownRight","mouthPressLeft","mouthPressRight","mouthPucker","mouthRight",
        "mouthRollLower","mouthRollUpper","mouthShrugLower","mouthShrugUpper","mouthSmileLeft","mouthSmileRight",
        "mouthStretchLeft","mouthStretchRight","mouthUpperUpLeft","mouthUpperUpRight","noseSneerLeft","noseSneerRight"
    };
    private static readonly int[] Subset = {
        0,1,4,5,6,7,8,10,13,14,17,21,33,37,39,40,46,52,53,54,55,58,61,63,65,66,67,70,78,80,
        81,82,84,87,88,91,93,95,103,105,107,109,127,132,133,136,144,145,146,148,149,150,152,153,
        154,155,157,158,159,160,161,162,163,168,172,173,176,178,181,185,191,195,197,234,246,
        249,251,263,267,269,270,276,282,283,284,285,288,291,293,295,296,297,300,308,310,311,
        312,314,317,318,321,323,324,332,334,336,338,356,361,362,365,373,374,375,377,378,379,
        380,381,382,384,385,386,387,388,389,390,397,398,400,402,405,409,415,454,466,468,469,
        470,471,472,473,474,475,476,477
    };
    private const int Side = 256;
    internal static bool TryLandmarkInput(float[] xyz, Rect2 crop, float[] result)
    {
        if (xyz.Length != 478*3 || result.Length != Subset.Length*2 ||
            !crop.Position.IsFinite() || !crop.Size.IsFinite() || !crop.HasArea()) return false;
        for (int i = 0; i < Subset.Length; i++)
        {
            int p = Subset[i] * 3;
            var point = new Vector2(xyz[p],xyz[p+1]) / Side;
            if (!point.IsFinite() || point.X < -.5f || point.Y < -.5f || point.X > 1.5f || point.Y > 1.5f) return false;
            point = crop.Position + point * crop.Size;
            if (!point.IsFinite()) return false;
            result[i*2] = point.X; result[i*2+1] = point.Y;
        }
        // Reject collapsed meshes, even if the face presence output is high.
        var a = new Vector2(xyz[33*3],xyz[33*3+1]);
        var b = new Vector2(xyz[263*3],xyz[263*3+1]);
        return a.DistanceTo(b) >= 8;
    }

    internal static Observation[] Analyze(string meshModel, string blendModel,
        IReadOnlyList<FootageTrackingDecode.TimedPixels> frames, int width, int height,
        IReadOnlyList<Rect2?> regions, CancellationToken token)
    {
        if (width <= 0 || height <= 0 || frames.Count != regions.Count) throw new ArgumentException("Invalid face expression frames.");
        using var mesh = new LocalOnnxSession(meshModel, "Identity", "Identity_1");
        using var blend = new LocalOnnxSession(blendModel);
        if (mesh.Input.Type != LocalOnnxSession.Float32 ||
            mesh.Input.Dimensions is not [1 or -1,256,256,3] ||
            blend.Input.Type != LocalOnnxSession.Float32 || blend.Input.Dimensions is not [1 or -1,146,2])
            throw new InvalidDataException("Choose MediaPipe Face Mesh V2 (NHWC RGB) and the 146-point face blendshape ONNX model.");
        var input = new float[Side*Side*3];
        var points = new float[Subset.Length*2];
        var output = new Observation[frames.Count];
        var size = new Vector2(width,height);
        var bounds = new Rect2(Vector2.Zero,size);
        for (int i=0;i<frames.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            var frame=frames[i];
            if (frame.Pixels.LongLength!=(long)width*height*3) throw new InvalidDataException("Malformed RGB frame.");
            output[i]=new Observation(frame.Seconds,0,null);
            if (regions[i] is not { } region || !region.Position.IsFinite() || !region.Size.IsFinite() || !region.HasArea()) continue;
            var rect=new Rect2(region.Position*size,region.Size*size);
            float side=Math.Max(rect.Size.X,rect.Size.Y)*1.2f;
            if (!float.IsFinite(side) || side<16 || side>4*Math.Max(width,height)) continue;
            var crop=new Rect2(rect.GetCenter()-Vector2.One*side*.5f,Vector2.One*side);
            var intersection=crop.Intersection(bounds);
            if (!intersection.HasArea() || intersection.Size.X*intersection.Size.Y < side*side*.25f) continue;
            double sum=0,squared=0; int visible=0;
            for(int y=0;y<Side;y++)
            {
                if((y&15)==0)token.ThrowIfCancellationRequested();
                for(int x=0;x<Side;x++)
                {
                    var p=crop.Position+new Vector2((x+.5f)/Side,(y+.5f)/Side)*crop.Size-Vector2.One*.5f;
                    bool inside=p.X>=-.5f&&p.Y>=-.5f&&p.X<width-.5f&&p.Y<height-.5f;
                    p=p.Clamp(Vector2.Zero,size-Vector2.One);
                    int sx=(int)p.X,sy=(int)p.Y,ex=Math.Min(sx+1,width-1),ey=Math.Min(sy+1,height-1);
                    float luma=0;
                    for(int channel=0;channel<3;channel++)
                    {
                        float value=inside?Mathf.Lerp(
                            Mathf.Lerp(frame.Pixels[(sy*width+sx)*3+channel],frame.Pixels[(sy*width+ex)*3+channel],p.X-sx),
                            Mathf.Lerp(frame.Pixels[(ey*width+sx)*3+channel],frame.Pixels[(ey*width+ex)*3+channel],p.X-sx),p.Y-sy)/255f:0;
                        input[(y*Side+x)*3+channel]=value; luma+=value/3;
                    }
                    if(inside){sum+=luma;squared+=luma*luma;visible++;}
                }
            }
            if(visible==0||squared/visible-Math.Pow(sum/visible,2)<.000025)continue;
            var prediction=mesh.PredictOutputs(input,new long[]{1,Side,Side,3},token);
            if(prediction.Length!=2||prediction[0].Values.Length!=478*3||prediction[1].Values.Length!=1)
                throw new InvalidDataException("Face Mesh V2 must return 478 XYZ landmarks and one presence logit.");
            float logit=prediction[1].Values[0];
            if(!float.IsFinite(logit))continue;
            float presence=1/(1+MathF.Exp(-Math.Clamp(logit,-80,80)));
            output[i]=new Observation(frame.Seconds,presence,null);
            if(presence<.5f||!TryLandmarkInput(prediction[0].Values,crop,points))continue;
            var (scores,shape)=blend.Predict(points,new long[]{1,146,2},token);
            if(scores.Length!=Names.Length)throw new InvalidDataException("Face blendshape model must return 52 coefficients.");
            if(scores.Any(value=>!float.IsFinite(value)||value<-.001f||value>1.001f))continue;
            output[i]=new Observation(frame.Seconds,presence,scores.Select(value=>Math.Clamp(value,0,1)).ToArray());
        }
        return output;
    }
}
