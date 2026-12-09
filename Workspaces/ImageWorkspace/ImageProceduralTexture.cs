using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ImageProceduralTexture : RefCounted
{
    public static Settings types() => new()
    {
        ["Noise"] = new GArray { "white", "smooth", "perlin", "simplex", "fractal", "cellular" },
        ["Surfaces"] = new GArray { "grain", "speckles", "paper", "fabric", "stone", "dirt", "clouds", "scratches", "stipple" },
        ["Geometry"] = new GArray { "stripes", "dots", "checkerboard", "grid", "waves", "triangles" }
    };

    public static Image generate(KiwiImageTextureRecipe recipe, Vector2I size, Variant cancelled)
    {
        using var operations = new ImageProceduralTextureOperations();
        return operations.generate(recipe, size, cancelled, EngineVariantDispatch.CallableValid(cancelled));
    }

    public static Image generate(KiwiImageTextureRecipe recipe, Vector2I size) => generate(recipe, size, default);
}
