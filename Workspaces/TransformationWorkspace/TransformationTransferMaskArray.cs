using Godot;
using System;

// Packs independently sampled transfer masks into array layers. A layer per
// mask matters: blending two UV samples before taking their maximum is not
// equivalent to blending samples from an already-combined mask.
internal static class TransformationTransferMaskArray
{
    // Bound peak CPU/GPU allocation when artwork or an imported document is
    // unusually large. The caller must leave the original masks intact if
    // packing fails.
    internal const long MaximumBytes = 128L * 1024 * 1024;
    internal const int MaximumLayers = 256;

    internal static bool Fits(int count, int width, int height)
    {
        if(count<0||count>MaximumLayers||width<0||height<0)return false;
        if(count<=4||width==0||height==0)return true;
        // Divide before multiplying: malformed imported dimensions can exceed
        // Int64 even though each individual dimension is a valid Int32.
        return (long)width*height<=MaximumBytes/count;
    }

    internal static Texture2DArray? Create(Godot.Collections.Array<Texture2D> masks)
    {
        if (masks.Count == 0 || masks.Count > MaximumLayers) return null;
        int width = 0, height = 0;
        foreach (var mask in masks)
        {
            if (mask == null || !GodotObject.IsInstanceValid(mask)) return null;
            width = Math.Max(width, mask.GetWidth());
            height = Math.Max(height, mask.GetHeight());
        }
        if (width < 1 || height < 1 || !Fits(masks.Count,width,height)) return null;
        var images = new Godot.Collections.Array<Image>();
        try
        {
            foreach (var mask in masks)
            {
                using var source = mask.GetImage();
                if (source == null || source.IsEmpty()) return null;
                // GetData includes all mip levels. Only the base image belongs
                // in each mask layer, and retaining mipmaps would make the
                // byte-length check fail for otherwise valid imported masks.
                if (source.HasMipmaps()) source.ClearMipmaps();
                source.Convert(Image.Format.Rgba8);
                if (source.GetFormat() != Image.Format.Rgba8) return null;
                if (source.GetWidth() != width || source.GetHeight() != height)
                    source.Resize(width, height, Image.Interpolation.Bilinear);
                byte[] rgba = source.GetData();
                if (rgba.LongLength != (long)width * height * 4) return null;
                var alpha = new byte[width * height];
                for (int i = 0; i < alpha.Length; i++) alpha[i] = rgba[i * 4 + 3];
                var layer = Image.CreateFromData(width, height, false, Image.Format.L8, alpha);
                if (layer == null || layer.IsEmpty()) { layer?.Dispose(); return null; }
                images.Add(layer);
            }
            var result = new Texture2DArray();
            if (result.CreateFromImages(images) == Error.Ok) return result;
            result.Dispose();
            return null;
        }
        finally
        {
            foreach (var image in images) image.Dispose();
        }
    }
}
