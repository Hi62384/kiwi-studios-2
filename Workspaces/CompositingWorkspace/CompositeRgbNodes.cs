using Godot;

internal static class CompositeRgbNodes
{
    internal const string Extract = "Extract RGB", Combine = "RGBA from RGB", Type = "rgb";
    internal static bool Handles(string kind) => kind is Extract or Combine;

    internal static string Port(string kind, string port) => (kind, port) switch
    {
        (Extract, "image") or (Combine, "image") => "image",
        (Extract, "rgb") or (Combine, "rgb") => Type,
        (Combine, "mask") => "mask",
        _ => ""
    };

    internal static string[] Inputs(string kind) => kind == Extract ? ["image"] : ["rgb", "mask"];
    internal static string Output(string kind) => kind == Extract ? "rgb" : "image";
}

public partial class CompositingEvaluator
{
    private CompositeBuffer? ConvertRgb(string kind, CompositeBuffer? source, CompositeBuffer? matte)
    {
        if (source?.image is not { } frame) return null;
        bool extract = kind == CompositeRgbNodes.Extract;
        if (extract && source.channel_layout != "RGBA" || !extract && source.channel_layout != "RGB")
            return Fail(extract ? "Extract RGB needs an RGBA color image." : "RGBA from RGB needs an RGB image.");
        var linear = StraightLinearCopy(source, frame);
        var raster = linear ?? (Image)frame.Duplicate();
        raster.Convert(extract ? Image.Format.Rgbf : Image.Format.Rgbaf);
        if (!extract && matte?.image is { } mask)
        {
            using var opaque = raster;
            raster = _pixels.ApplyMatte(opaque, mask, true, null, 0);
        }
        var result = source.WithImage(raster);
        result.channel_layout = extract ? "RGB" : "RGBA";
        result.alpha_association = extract ? "none" : "straight";
        if (linear != null) result.color_space = "linear_srgb";
        result.precision = "float32";
        result.source_identity = kind + ":" + source.source_identity + ":" + (matte?.source_identity ?? "");
        return result;
    }
}
