using Godot;
using System.Runtime.InteropServices;

internal static class CompositeAlphaNodes
{
    internal const string Premultiply = "Premultiply", Unpremultiply = "Unpremultiply", Associated = "associated_rgba";
    internal static bool Handles(string kind) => kind is Premultiply or Unpremultiply;
    internal static string Input(string kind) => kind == Premultiply ? "image" : "associated";
    internal static string Output(string kind) => kind == Premultiply ? "associated" : "image";
    internal static string PortType(string port) => port == "associated" ? Associated : port == "image" ? "image" : "";
}

public partial class CompositingEvaluator
{
    private CompositeBuffer? ConvertAlpha(string kind, CompositeBuffer? source)
    {
        if (source?.image is not { } frame) return null;
        bool associate = kind == CompositeAlphaNodes.Premultiply;
        if (source.channel_layout != "RGBA" || source.color_space == "data")
            return Fail("Alpha association needs an RGBA color image.");
        if (!associate)
        {
            if (source.alpha_association != "premultiplied") return Fail("Unpremultiply needs associated alpha.");
            var temporary = StraightLinearCopy(source, frame, true);
            if (temporary == null) return Fail("Unpremultiply could not read the associated image.");
            var straight = ProcessStraightColor(source, temporary, "unpremultiply:" + source.source_identity);
            straight.precision = "float32";
            return straight;
        }
        if (source.color_space != "linear_srgb" && source.color_space != "srgb")
            return Fail("Premultiply needs linear sRGB or display sRGB input.");
        using var linear = StraightLinearCopy(source, frame);
        byte[] data = TemporalPixels(linear ?? frame);
        var pixels = MemoryMarshal.Cast<byte, Vector4>(data);
        for (int i = 0; i < pixels.Length; i++)
        {
            var color = pixels[i];
            float alpha = Coverage(color.W);
            pixels[i] = new Vector4(color.X * alpha, color.Y * alpha, color.Z * alpha, alpha);
        }
        var result = source.WithImage(Image.CreateFromData(frame.GetWidth(), frame.GetHeight(), false, Image.Format.Rgbaf, data));
        result.color_space = "linear_srgb";
        result.precision = "float32";
        result.alpha_association = "premultiplied";
        result.source_identity = "premultiply:" + source.source_identity;
        return result;
    }
}
