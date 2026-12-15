using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

internal static class CompositeSurfaceNodes
{
    internal const string Shadow = "Shadow Attenuation", Reflection = "Reflection Composite";
    internal const string Spill = "Light Spill", Volumetric = "Volumetric Composite";
    internal const string VolumetricLayout = "volumetric_delta_rgb";
    internal static readonly string[] Names = [Shadow, Reflection, Spill, Volumetric];
    internal static bool Contains(string kind) => kind is Shadow or Reflection or Spill or Volumetric;
    internal static string[] Inputs(string kind) => kind switch
    {
        Shadow => ["image", "shadow", "shadow_mask", "mask"],
        Spill => ["image", "emission", "mask"],
        Volumetric => ["image", "volume", "mask"],
        _ => ["image", "reflection", "mask", "distortion"]
    };
    internal static string[] Required(string kind) => kind switch
    {
        Shadow => ["image"],
        Spill => ["image", "emission"],
        Volumetric => ["image", "volume"],
        _ => ["image", "reflection"]
    };
    internal static bool MaskPort(string port) => port is "shadow_mask" or "mask";
}

public partial class CompositingEvaluator
{
    private CompositeBuffer? EvaluateSurface(string kind, Settings settings, Func<string, CompositeBuffer?> input,
        Func<string, bool> connected)
    {
        var plate = input("image");
        if (plate?.image is not { } target || target.IsEmpty()) return null;
        bool shadow = kind == CompositeSurfaceNodes.Shadow;
        bool spill = kind == CompositeSurfaceNodes.Spill;
        bool volumetric = kind == CompositeSurfaceNodes.Volumetric;
        bool useShadowMask = shadow && connected("shadow_mask");
        if (useShadowMask && connected("shadow"))
            return Fail("Connect either the shadow image or a shadow matte, then use the receiver mask to limit its coverage.");
        // Disabled passes must not schedule costly scene captures.
        float strength = Coverage(Value(settings, "strength", spill ? .35f : 1f).AsSingle());
        if (strength <= 0) return plate;
        string effectPort = kind switch
        {
            CompositeSurfaceNodes.Shadow => useShadowMask ? "shadow_mask" : "shadow",
            CompositeSurfaceNodes.Spill => "emission",
            CompositeSurfaceNodes.Volumetric => "volume",
            _ => "reflection"
        };
        var effect = input(effectPort);
        if (effect?.image is not { } pass || pass.IsEmpty())
        {
            if (last_error.Length > 0) return null;
            return Fail(kind switch
            {
                CompositeSurfaceNodes.Shadow => "Shadow Attenuation needs a shadow pass or a shadow matte.",
                CompositeSurfaceNodes.Spill => "Light Spill needs an emission pass.",
                CompositeSurfaceNodes.Volumetric => "Volumetric Composite needs a Scene Volumetrics pass.",
                _ => "Reflection Composite needs a reflection pass."
            });
        }
        if (volumetric && (effect.channel_layout != CompositeSurfaceNodes.VolumetricLayout || effect.color_space != "linear_srgb"))
            return Fail("Volumetric Composite needs a signed scene-linear Scene Volumetrics pass.");

        var receiver = input("mask");
        var distortion = kind == CompositeSurfaceNodes.Reflection ? input("distortion") : null;
        if (connected("mask") && receiver?.image is not { } ||
            !shadow && connected("distortion") && distortion?.image is not { }) return null;
        if (receiver?.image?.IsEmpty() == true || distortion?.image?.IsEmpty() == true)
            return Fail("The receiver mask or distortion image is empty.");

        bool fit = Value(settings, "fit_pass", false).AsBool();
        if (!fit && (!AlignedRaster(plate, effect) || receiver != null && !AlignedRaster(plate, receiver) ||
            distortion != null && !AlignedRaster(plate, distortion)))
            return Fail(kind + " needs aligned inputs. Enable Fit passes to plate for normalized image coordinates.");

        var size = target.GetSize();
        int spillRadius = spill ? Math.Clamp(Value(settings, "radius", 0).AsInt32(), 0, 32) : 0;
        using var spillRaster = spillRadius > 0 ? SpreadEmission() : null;
        var bytes = TemporalPixels(target);
        var output = MemoryMarshal.Cast<byte, Vector4>(bytes);
        var passPixels = MemoryMarshal.Cast<byte, Vector4>(TemporalPixels(spillRaster ?? pass));
        var distortionPixels = distortion?.image is { } map
            ? MemoryMarshal.Cast<byte, Vector4>(TemporalPixels(map)) : default;
        var masks = receiver?.image is { } clip ? ReadTemporalCoverage(clip, receiver.alpha_association == "premultiplied") : null;
        var receiverSize = receiver?.image?.GetSize() ?? Vector2I.Zero;
        var distortionSize = distortion?.image?.GetSize() ?? Vector2I.Zero;
        var passSize = pass.GetSize();
        var passScale = (Vector2)passSize / (Vector2)size;
        var receiverScale = (Vector2)receiverSize / (Vector2)size;
        var distortionScale = (Vector2)distortionSize / (Vector2)size;
        float amount = Value(settings, "distortion_amount", 8f).AsSingle();
        bool plateSrgb = plate.color_space == "srgb", platePremultiplied = plate.alpha_association == "premultiplied";
        bool passSrgb = spillRaster == null && effect.color_space == "srgb";
        bool passPremultiplied = spillRaster == null && effect.alpha_association == "premultiplied";
        bool clampPass = fit && distortion == null;
        bool luma = useShadowMask || Value(settings, "luma_shadow", false).AsBool();
        bool blendOver = Value(settings, "blend_over", false).AsBool();
        var tint = Value(settings, "tint", shadow ? Colors.Black : Colors.White).AsColor().SrgbToLinear();
        strength *= Coverage(tint.A);
        float surface = spill ? Coverage(Value(settings, "surface_influence", 0f).AsSingle()) : 0;
        float falloff = spill ? Value(settings, "falloff", 1f).AsSingle() : 1f;
        falloff = float.IsFinite(falloff) ? Math.Clamp(falloff, .25f, 4f) : 1f;

        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            int at = y * size.X + x;
            var center = new Vector2(x + .5f, y + .5f);
            var color = StraightLinear(output[at], plateSrgb, platePremultiplied);
            float mix = strength;
            if (masks != null)
            {
                var position = (center * receiverScale - Vector2.One * .5f).Clamp(Vector2.Zero,
                    (Vector2)receiverSize - Vector2.One);
                int u = Mathf.FloorToInt(position.X), v = Mathf.FloorToInt(position.Y);
                float left = MatteAt(masks, receiverSize, u, v);
                if (position.X == u && position.Y == v) mix *= left;
                else
                {
                    float top = Mathf.Lerp(left, MatteAt(masks, receiverSize, u + 1, v), position.X - u);
                    float bottom = Mathf.Lerp(MatteAt(masks, receiverSize, u, v + 1),
                        MatteAt(masks, receiverSize, u + 1, v + 1), position.X - u);
                    mix *= Mathf.Lerp(top, bottom, position.Y - v);
                }
            }
            if (mix > 0)
            {
                Vector2 offset = Vector2.Zero;
                if (distortion != null && float.IsFinite(amount) && amount != 0)
                {
                    var coordinate = center * distortionScale;
                    var vector = ReadSurfacePixel(distortionPixels, distortionSize, coordinate, clamp: true);
                    offset = new Vector2((Coverage(vector.X) - .5f) * 2, (Coverage(vector.Y) - .5f) * 2)
                        * (amount * Coverage(vector.W));
                }
                var layer = ReadSurfacePixel(passPixels, passSize, (center + offset) * passScale,
                    clampPass, true, passSrgb, passPremultiplied);
                if (shadow)
                {
                    float coverage = mix * Coverage(layer.W);
                    if (luma) coverage *= Coverage(ReadChannel(layer, 4));
                    color.X *= Mathf.Lerp(1, Coverage(tint.R), coverage);
                    color.Y *= Mathf.Lerp(1, Coverage(tint.G), coverage);
                    color.Z *= Mathf.Lerp(1, Coverage(tint.B), coverage);
                }
                else if (spill && color.W > 0)
                {
                    float coverage = Coverage(layer.W);
                    if (falloff != 1f) coverage = MathF.Pow(coverage, falloff);
                    coverage *= mix;
                    color.X += Math.Max(0, layer.X) * tint.R * coverage * Mathf.Lerp(1, Coverage(color.X), surface);
                    color.Y += Math.Max(0, layer.Y) * tint.G * coverage * Mathf.Lerp(1, Coverage(color.Y), surface);
                    color.Z += Math.Max(0, layer.Z) * tint.B * coverage * Mathf.Lerp(1, Coverage(color.Z), surface);
                }
                else if (volumetric && color.W > 0)
                {
                    float weight = mix * Coverage(layer.W);
                    color.X += weight * (float.IsFinite(layer.X) ? layer.X : 0);
                    color.Y += weight * (float.IsFinite(layer.Y) ? layer.Y : 0);
                    color.Z += weight * (float.IsFinite(layer.Z) ? layer.Z : 0);
                }
                else if (kind == CompositeSurfaceNodes.Reflection) color = PlaceReflection(color, layer, tint, mix, blendOver);
            }
            output[at] = color;
        }
        var result = ChannelResult(plate, size, bytes, "RGBA");
        result.source_identity = kind + ":" + plate.source_identity + ":" + effect.source_identity;
        return result;

        Image SpreadEmission()
        {
            using var linear = _pixels.normalize(pass, effect.color_space == "srgb", effect.alpha_association == "premultiplied");
            return _pixels.blur(linear, spillRadius);
        }
    }

    private static Vector4 ReadSurfacePixel(ReadOnlySpan<Vector4> pixels, Vector2I size, Vector2 point, bool clamp,
        bool color = false, bool srgb = false, bool premultiplied = false)
    {
        var position = point - Vector2.One * .5f;
        if (!position.IsFinite() || !clamp &&
            (position.X <= -1 || position.Y <= -1 || position.X >= size.X || position.Y >= size.Y))
            return Vector4.Zero;
        if (clamp) position = position.Clamp(Vector2.Zero, (Vector2)size - Vector2.One);
        int x = Mathf.FloorToInt(position.X), y = Mathf.FloorToInt(position.Y);
        float u = position.X - x, v = position.Y - y;
        var a = SurfaceAt(pixels, size, x, y);
        if (u == 0 && v == 0) return color ? StraightLinear(a, srgb, premultiplied) : a;
        var b = SurfaceAt(pixels, size, x + 1, y);
        var c = SurfaceAt(pixels, size, x, y + 1);
        var d = SurfaceAt(pixels, size, x + 1, y + 1);
        if (!color) return a.Lerp(b, u).Lerp(c.Lerp(d, u), v);
        Vector4 Premultiply(Vector4 pixel)
        {
            var straight = StraightLinear(pixel, srgb, premultiplied);
            float alpha = Coverage(straight.W);
            return new Vector4(straight.X * alpha, straight.Y * alpha, straight.Z * alpha, alpha);
        }
        var result = Premultiply(a).Lerp(Premultiply(b), u).Lerp(Premultiply(c).Lerp(Premultiply(d), u), v);
        return StraightLinear(result, false, true);
    }

    private static Vector4 SurfaceAt(ReadOnlySpan<Vector4> pixels, Vector2I size, int x, int y) =>
        (uint)x < (uint)size.X && (uint)y < (uint)size.Y ? pixels[y * size.X + x] : Vector4.Zero;

    private static Vector4 PlaceReflection(Vector4 baseColor, Vector4 light, Color tint, float mix, bool over)
    {
        float addedAlpha = Coverage(light.W) * mix;
        if (addedAlpha <= 0) return baseColor;
        float baseAlpha = Coverage(baseColor.W), alpha = addedAlpha + baseAlpha * (1 - addedAlpha);
        float baseWeight = baseAlpha * (over ? 1 - addedAlpha : 1);
        var result = new Vector3(baseColor.X, baseColor.Y, baseColor.Z) * baseWeight +
            new Vector3(light.X * tint.R, light.Y * tint.G, light.Z * tint.B) * addedAlpha;
        return new Vector4(result.X / alpha, result.Y / alpha, result.Z / alpha, alpha);
    }
}
