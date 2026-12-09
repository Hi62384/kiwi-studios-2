using Godot;
using System;
using System.Runtime.InteropServices;

public partial class CompositingEvaluator
{
    internal CompositeBuffer? EvaluateMatteDifference(Resource document, string id, double time)
    {
        last_error = "";
        nodes_evaluated = 0;
        if (_documents.layer_resource(document, id) is not { } layer ||
            layer.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Mask)
            return Fail("Select a mask layer to inspect changes between frames.");
        double fps = Number(document, "frame_rate");
        if (!double.IsFinite(fps) || fps <= 0 || !double.IsFinite(time))
            return Fail("Matte difference needs a valid frame time and rate.");
        double previousTime = Math.Max(0, time - 1 / fps);
        Vector2I size = Canvas(document);
        if (time <= previousTime + .000001) return Result(new byte[checked(size.X * size.Y)]);

        using var current = Mask(document, id, time);
        if (current == null) return null;
        using var previous = Mask(document, id, previousTime);
        if (previous == null) return null;
        if (current.GetSize() != size || previous.GetSize() != size) return Fail("Both mask frames need the composition size.");

        var a = MemoryMarshal.Cast<byte, float>(TemporalPixels(current));
        var b = MemoryMarshal.Cast<byte, float>(TemporalPixels(previous));
        var changes = new byte[checked(size.X * size.Y)];
        for (int i = 0; i < changes.Length; i++)
        {
            int offset = i * 4;
            float difference = Math.Abs(Coverage(a, offset) - Coverage(b, offset));
            changes[i] = (byte)Mathf.RoundToInt(difference * 255);
        }
        return Result(changes);

        CompositeBuffer Result(byte[] pixels)
        {
            var buffer = Buffer(Image.CreateFromData(size.X, size.Y, false, Image.Format.L8, pixels), time,
                "matte-difference:" + id, document);
            buffer.channel_layout = "mask_difference";
            buffer.color_space = "data";
            return buffer;
        }
    }

    private static float Coverage(ReadOnlySpan<float> samples, int index)
    {
        float coverage = samples[index + 3] *
            (.2126f * samples[index] + .7152f * samples[index + 1] + .0722f * samples[index + 2]);
        return float.IsFinite(coverage) ? Math.Clamp(coverage, 0, 1) : 0;
    }
}
