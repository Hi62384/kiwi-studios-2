using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Sample = MotionTrackingWorkspace.Sample;

internal static class FootageFaceLandmarks
{
    internal readonly record struct HeadPose(double Time, Vector3? Degrees);
    internal static readonly string[] Names =
    {
        "Left eye corner 1", "Left eye corner 2", "Right eye corner 1", "Right eye corner 2",
        "Nose tip", "Nasal septum", "Right nostril", "Left nostril",
        "Mouth corner 1", "Mouth corner 2", "Upper lip", "Lower lip",
        "Left brow start", "Left brow arch", "Left brow end",
        "Right brow start", "Right brow arch", "Right brow end",
        "Contour 1", "Contour 2", "Contour 3", "Contour 4", "Contour 5", "Contour 6", "Contour 7", "Contour 8",
        "Chin", "Contour 10", "Contour 11", "Contour 12", "Contour 13", "Contour 14", "Contour 15", "Contour 16", "Contour 17"
    };
    internal static readonly (int Start, int End)[] Connections = new[]
    {
        (0,1), (2,3), (4,5), (5,6), (5,7), (8,10), (10,9), (9,11), (11,8), (12,13), (13,14), (15,16), (16,17)
    }.Concat(Enumerable.Range(18, 16).Select(i => (i, i + 1))).ToArray();

    internal static List<Sample>[] Analyze(string model, IReadOnlyList<FootageTrackingDecode.TimedPixels> frames,
        int width, int height, Rect2?[] regions, CancellationToken cancellation, string headModel, List<HeadPose> headSamples)
    {
        cancellation.ThrowIfCancellationRequested();
        if (width <= 0 || height <= 0 || regions.Length != frames.Count)
            throw new InvalidDataException("Face tracking needs valid frame dimensions and one crop entry per frame.");
        using var session = new LocalOnnxSession(model);
        using var head = headModel.Length == 0 ? null : new LocalOnnxSession(headModel, "fc_y", "fc_p", "fc_r");
        if (session.Input.Type != LocalOnnxSession.Float32 || session.Input.Dimensions is not [1, 3, 60, 60])
            throw new InvalidDataException("Choose a compatible OpenVINO 35-landmark ONNX model with a 60 × 60 BGR float input.");
        if (head != null && (head.Input.Type != LocalOnnxSession.Float32 || head.Input.Dimensions is not [1, 3, 60, 60]))
            throw new InvalidDataException("Choose an OpenVINO-compatible head-pose ONNX model with a 60 × 60 BGR float input.");
        const int side = 60;
        int plane = side * side;
        var input = new float[plane * 3];
        var result = Enumerable.Range(0, Names.Length).Select(_ => new List<Sample>(frames.Count)).ToArray();
        var previous = Enumerable.Repeat(regions.FirstOrDefault(region => region.HasValue)?.GetCenter() ?? Vector2.One / 2,
            Names.Length).ToArray();
        var size = new Vector2(width, height);
        for (int frame = 0; frame < frames.Count; frame++)
        {
            cancellation.ThrowIfCancellationRequested();
            Vector2?[]? points = null;
            var source = frames[frame];
            if ((long)width * height * 3 != source.Pixels.LongLength)
                throw new InvalidDataException("The decoded face-tracking frame has invalid dimensions.");
            if (regions[frame] is { } region && region.Position.IsFinite() && region.Size.IsFinite() &&
                region.Size.X * width >= 8 && region.Size.Y * height >= 8 &&
                region.Intersection(new Rect2(Vector2.Zero, Vector2.One)).HasArea())
            {
                for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++)
                {
                    var uv = region.Position + new Vector2((x + .5f) / side, (y + .5f) / side) * region.Size;
                    int target = y * side + x;
                    if (uv.X is < 0 or >= 1 || uv.Y is < 0 or >= 1)
                    {
                        input[target] = input[plane + target] = input[2 * plane + target] = 0;
                        continue;
                    }
                    var p = (uv * size - Vector2.One * .5f).Clamp(Vector2.Zero, size - Vector2.One);
                    int sx = (int)p.X, sy = (int)p.Y;
                    int right = Math.Min(sx + 1, width - 1), bottom = Math.Min(sy + 1, height - 1);
                    float fx = p.X - sx, fy = p.Y - sy;
                    for (int channel = 0; channel < 3; channel++)
                    {
                        int rgbChannel = 2 - channel;
                        float top = Mathf.Lerp(source.Pixels[(sy * width + sx) * 3 + rgbChannel],
                            source.Pixels[(sy * width + right) * 3 + rgbChannel], fx);
                        float lower = Mathf.Lerp(source.Pixels[(bottom * width + sx) * 3 + rgbChannel],
                            source.Pixels[(bottom * width + right) * 3 + rgbChannel], fx);
                        input[channel * plane + target] = Mathf.Lerp(top, lower, fy);
                    }
                }
                var (values, dimensions) = session.Predict(input, session.Input.Dimensions, cancellation);
                if (values.Length != Names.Length * 2 || dimensions is not [1, 70] && dimensions is not [1, 70, 1, 1])
                    throw new InvalidDataException("The facial model must return 35 ordered x/y landmark pairs.");
                var coordinates = new Vector2[Names.Length];
                for (int i = 0; i < coordinates.Length; i++) coordinates[i] = new Vector2(values[i * 2], values[i * 2 + 1]);
                bool Valid(Vector2 p) => p.IsFinite() && p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1;
                Vector2? Eye(int a, int b)
                {
                    bool first = Valid(coordinates[a]), second = Valid(coordinates[b]);
                    return first && second ? (coordinates[a] + coordinates[b]) / 2 :
                        first ? coordinates[a] : second ? coordinates[b] : null;
                }
                if (Eye(0, 1) is { } leftEye && Eye(2, 3) is { } rightEye)
                {
                    float eyeDistance = leftEye.DistanceTo(rightEye);
                    // The model supplies coordinates, not confidence values.
                    // Validate face geometry and retain each visible landmark
                    // independently when part of the face leaves the crop.
                    if (eyeDistance is > .06f and < .9f)
                    {
                        var mapped = coordinates.Select(uv => Valid(uv) ? region.Position + uv * region.Size : new Vector2(float.NaN, float.NaN))
                            .Select(point => Valid(point) ? (Vector2?)point : null).ToArray();
                        if (mapped.Count(point => point.HasValue) >= 12 &&
                            (mapped[0].HasValue || mapped[1].HasValue) && (mapped[2].HasValue || mapped[3].HasValue)) points = mapped;
                    }
                }
            }
            if (points != null)
                for (int index = 0; index < previous.Length; index++)
                    if (points[index] is { } point) previous[index] = point;
            if (head != null)
            {
                Vector3? pose = null;
                if (points != null)
                {
                    var angles = head.PredictOutputs(input, head.Input.Dimensions, cancellation);
                    if (angles.Length != 3 || angles.Any(angle => angle.Values.Length != 1))
                        throw new InvalidDataException("Each head-pose output must contain one angle in degrees.");
                    var measured = new Vector3(angles[0].Values[0], angles[1].Values[0], angles[2].Values[0]);
                    if (measured.IsFinite() && Math.Abs(measured.X) <= 90 && Math.Abs(measured.Y) <= 70 && Math.Abs(measured.Z) <= 70)
                        pose = measured;
                }
                headSamples.Add(new HeadPose(source.Seconds, pose));
            }
            for (int index = 0; index < Names.Length; index++)
            {
                bool visible = points != null && points[index].HasValue;
                result[index].Add(new Sample(source.Seconds, previous[index], visible ? 1 : 0, false, !visible));
            }
        }
        return result;
    }
}
