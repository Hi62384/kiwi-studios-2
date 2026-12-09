using Godot;
using System;
using System.Runtime.InteropServices;

internal static class CompositeInputColor
{
    internal enum Profile { Auto, Srgb, LinearSrgb, Rec709, DisplayP3, LinearRec2020, Rec2100Pq, Rec2100Hlg, AcesCg, AcesCct, RawData }
    internal static readonly string[] Labels =
    [
        "Auto", "sRGB", "Linear sRGB", "Rec.709", "Display P3", "Linear Rec.2020",
        "Rec.2100 PQ", "Rec.2100 HLG", "ACEScg", "ACEScct", "Raw RGB data"
    ];
    internal const string Property = "input_color";

    internal static Profile Read(Variant value) => (Profile)Math.Clamp(value.AsInt32(), 0, Labels.Length - 1);

    internal static Profile Still(Profile profile, string path, bool linearFallback = false)
    {
        if (profile != Profile.Auto) return profile;
        string suffix = path.GetExtension().ToLowerInvariant();
        return linearFallback || suffix is "exr" or "hdr" ? Profile.LinearSrgb : Profile.Srgb;
    }

    internal static Vector3 ToLinear(Vector3 rgb, Profile profile)
    {
        if (!rgb.IsFinite()) return Vector3.Zero;
        if (profile is Profile.LinearSrgb or Profile.RawData) return rgb;
        if (profile is Profile.Srgb or Profile.DisplayP3 or Profile.Auto)
            rgb = new Vector3(DecodeSrgb(rgb.X), DecodeSrgb(rgb.Y), DecodeSrgb(rgb.Z));
        if (profile == Profile.Rec709)
            rgb = new Vector3(Decode709(rgb.X), Decode709(rgb.Y), Decode709(rgb.Z));
        if (profile == Profile.Rec2100Pq)
            rgb = new Vector3(DecodePq(rgb.X), DecodePq(rgb.Y), DecodePq(rgb.Z));
        if (profile == Profile.Rec2100Hlg)
        {
            rgb = new Vector3(DecodeHlg(rgb.X), DecodeHlg(rgb.Y), DecodeHlg(rgb.Z));
            float luma = .2627f * rgb.X + .678f * rgb.Y + .0593f * rgb.Z;
            rgb *= 1000f / 203 * MathF.Pow(Math.Max(0, luma), .2f);
        }
        if (profile == Profile.AcesCct)
            rgb = new Vector3(DecodeAcesCct(rgb.X), DecodeAcesCct(rgb.Y), DecodeAcesCct(rgb.Z));

        // RGB-to-XYZ matrices from primary chromaticities. AP1 is Bradford-adapted to D65.
        return profile switch
        {
            Profile.DisplayP3 => FromDisplayP3(rgb),
            Profile.LinearRec2020 or Profile.Rec2100Pq or Profile.Rec2100Hlg => FromRec2020(rgb),
            Profile.AcesCg or Profile.AcesCct => new Vector3(
                1.70505099f * rgb.X - .62179212f * rgb.Y - .08325887f * rgb.Z,
                -.13025642f * rgb.X + 1.14080474f * rgb.Y - .01054832f * rgb.Z,
                -.02400336f * rgb.X - .12896898f * rgb.Y + 1.15297233f * rgb.Z),
            _ => rgb
        };
    }

    internal static Vector3 FromDisplayP3(Vector3 rgb) => new(
        1.22494018f * rgb.X - .22494018f * rgb.Y,
        -.04205695f * rgb.X + 1.04205695f * rgb.Y,
        -.01963755f * rgb.X - .07863605f * rgb.Y + 1.09827360f * rgb.Z);

    internal static Vector3 FromRec2020(Vector3 rgb) => new(
        1.660491f * rgb.X - .5876411f * rgb.Y - .0728499f * rgb.Z,
        -.1245505f * rgb.X + 1.1328999f * rgb.Y - .0083494f * rgb.Z,
        -.0181508f * rgb.X - .1005789f * rgb.Y + 1.1187297f * rgb.Z);

    private static float DecodeSrgb(float code)
    {
        float magnitude = MathF.Abs(code);
        return MathF.CopySign(magnitude <= .04045f ? magnitude / 12.92f :
            MathF.Pow((magnitude + .055f) / 1.055f, 2.4f), code);
    }

    private static float Decode709(float code)
    {
        float magnitude = MathF.Abs(code);
        return MathF.CopySign(magnitude < .081f ? magnitude / 4.5f :
            MathF.Pow((magnitude + .099f) / 1.099f, 1 / .45f), code);
    }

    private static float DecodePq(float value)
    {
        double code = Math.Clamp(value, 0, 1);
        double power = Math.Pow(code, 1 / 78.84375);
        return (float)(10000.0 / 203 * Math.Pow(Math.Max(0, power - .8359375) /
            (18.8515625 - 18.6875 * power), 1 / .1593017578125));
    }

    private static float DecodeHlg(float value)
    {
        double code = Math.Clamp(value, 0, 1);
        return (float)(code <= .5 ? code * code / 3 : (Math.Exp((code - .55991073) / .17883277) + .28466892) / 12);
    }

    private static float DecodeAcesCct(float code) => code <= .155251141552511f
        ? (code - .0729055341958355f) / 10.5402377416545f
        : MathF.Pow(2, code * 17.52f - 9.72f);
}

public partial class CompositingEvaluator
{
    private static Image? StraightLinearCopy(CompositeBuffer source, Image image, bool forceFloat = false)
    {
        bool srgb = source.color_space == "srgb";
        bool associated = source.alpha_association == "premultiplied";
        return srgb || associated || forceFloat && image.GetFormat() != Image.Format.Rgbaf
            ? InterpretRaster(image, srgb ? CompositeInputColor.Profile.Srgb : CompositeInputColor.Profile.LinearSrgb, associated)
            : null;
    }

    private static Image InterpretRaster(Image source, CompositeInputColor.Profile profile, bool premultiplied)
    {
        var bytes = TemporalPixels(source);
        var pixels = MemoryMarshal.Cast<byte, Vector4>(bytes);
        for (int index = 0; index < pixels.Length; index++)
        {
            var color = pixels[index];
            var rgb = new Vector3(color.X, color.Y, color.Z);
            float alpha = profile == CompositeInputColor.Profile.RawData && float.IsFinite(color.W)
                ? color.W : Coverage(color.W);
            if (premultiplied) rgb = alpha > 1e-6f ? rgb / alpha : Vector3.Zero;
            var linear = CompositeInputColor.ToLinear(rgb, profile);
            if (!linear.IsFinite()) linear = Vector3.Zero;
            pixels[index] = new Vector4(linear.X, linear.Y, linear.Z, alpha);
        }
        return Image.CreateFromData(source.GetWidth(), source.GetHeight(), false, Image.Format.Rgbaf, bytes);
    }

    private static CompositeBuffer InterpretedSource(Image source, CompositeInputColor.Profile profile, bool premultiplied,
        double time, string identity)
    {
        var buffer = Buffer(InterpretRaster(source, profile, premultiplied), time, identity);
        if (profile == CompositeInputColor.Profile.RawData) buffer.color_space = "data";
        buffer.InputInterpretation = DescribeInputColor(profile, premultiplied);
        return buffer;
    }

    private static string DescribeInputColor(CompositeInputColor.Profile profile, bool premultiplied) =>
        "Input · " + CompositeInputColor.Labels[(int)profile] +
            (profile == CompositeInputColor.Profile.RawData ? "" : " → scene-linear sRGB") +
            (premultiplied ? " · unpremultiplied" : "");

    private static CompositeInputColor.Profile LayerInputColor(Resource layer)
    {
        using var settings = Options(layer);
        return CompositeInputColor.Read(Value(settings, CompositeInputColor.Property, 0));
    }
}
