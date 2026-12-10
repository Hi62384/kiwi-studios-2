using Godot;
using System;

// Source-local threshold field shared by fragment birth timing and the
// temporary dissolve material. Noise uses integer hashing rather than sine
// so CPU and shader samples agree at the same position.
internal sealed class ParticleDissolveField
{
    internal readonly int Mode, Seed;
    internal readonly float NoiseScale, NoiseMix;
    internal readonly bool Canvas, Reverse;
    internal readonly Texture2D? MaskTexture;
    private readonly byte[] _mask;
    private readonly int _width, _height;

    private ParticleDissolveField(int mode, uint seed, float scale, float mix, bool canvas, bool reverse,
        byte[] mask, int width, int height, Texture2D? texture)
    {
        Mode = mode; Seed = (int)(seed & 0x7fffffffu);
        NoiseScale = Math.Clamp(float.IsFinite(scale) ? scale : 8, 1, 64);
        NoiseMix = Math.Clamp(float.IsFinite(mix) ? mix : .45f, 0, 1);
        Canvas = canvas; Reverse = reverse;
        _mask = mask; _width = width; _height = height; MaskTexture = texture;
    }

    internal static ulong MaskStamp(string path)
    {
        if (path.Length == 0) return 0;
        string resolved = ProjectAssetReference.Resolve(path, ProjectAssetReference.Root());
        return resolved.Length > 0 && Godot.FileAccess.FileExists(resolved) ? Godot.FileAccess.GetModifiedTime(resolved) :
            Godot.FileAccess.FileExists(path) ? Godot.FileAccess.GetModifiedTime(path) : 0;
    }

    internal static ParticleDissolveField Create(int mode, uint seed, float scale, float mix,
        bool canvas, bool reverse, string maskPath, int channel, bool invert)
    {
        mode = Math.Clamp(mode, 0, 4);
        if (mode is 3 or 4)
        {
            string path = ResourceLoader.Exists(maskPath, "Texture2D") ? maskPath :
                ProjectAssetReference.Resolve(maskPath, ProjectAssetReference.Root());
            if (path.Length > 0 && ResourceLoader.Exists(path, "Texture2D"))
            {
                var texture = ResourceLoader.Load<Texture2D>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
                if (texture != null && texture.GetWidth() > 0 && texture.GetHeight() > 0 &&
                    (long)texture.GetWidth() * texture.GetHeight() <= 4_194_304)
                {
                    using var image = texture.GetImage();
                    if (image != null && !image.IsEmpty() && (!image.IsCompressed() || image.Decompress() == Error.Ok))
                        return FromImage(mode, seed, scale, mix, canvas, reverse, image, channel, invert);
                }
            }
            mode = 0; // Missing or unsupported masks never silently erase the actor.
        }
        return new ParticleDissolveField(mode, seed, scale, mix, canvas, reverse, Array.Empty<byte>(), 0, 0, null);
    }

    // Store at most 256x256 scalar samples, and upload precisely those same
    // quantized samples to the shader. No full-resolution CPU cache is kept.
    internal static ParticleDissolveField FromImage(int mode, uint seed, float scale, float mix,
        bool canvas, bool reverse, Image image, int channel, bool invert)
    {
        int width = image.GetWidth(), height = image.GetHeight();
        if (width <= 0 || height <= 0 || (long)width * height > 4_194_304)
            return new ParticleDissolveField(0, seed, scale, mix, canvas, reverse, Array.Empty<byte>(), 0, 0, null);
        float ratio = Math.Min(1, 256f / Math.Max(width, height));
        int w = Math.Max(1, (int)Math.Round(width * ratio)), h = Math.Max(1, (int)Math.Round(height * ratio));
        if (w != width || h != height) image.Resize(w, h, Image.Interpolation.Bilinear);
        var mask = new byte[w * h];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            Color color = image.GetPixel(x, y);
            float value = channel switch { 1 => color.R, 2 => color.G, 3 => color.B, 4 => color.A,
                _ => color.R * .2126f + color.G * .7152f + color.B * .0722f };
            if (!float.IsFinite(value)) value = 0;
            value = Math.Clamp(value, 0, 1);
            mask[x + y * w] = (byte)Math.Clamp((int)Math.Round((invert ? 1 - value : value) * 255), 0, 255);
        }
        using var packed = Image.CreateFromData(w, h, false, Image.Format.R8, mask);
        return new ParticleDissolveField(mode, seed, scale, mix, canvas, reverse, mask, w, h, ImageTexture.CreateFromImage(packed));
    }

    private float Hash(int x, int y, int z)
    {
        unchecked
        {
            uint h = (uint)x * 374761393u ^ (uint)y * 668265263u ^ (uint)z * 2246822519u ^ (uint)Seed * 3266489917u;
            h ^= h >> 16; h *= 2146121005u; h ^= h >> 15; h *= 2221713035u; h ^= h >> 16;
            return (h >> 8) * (1f / 16777216f);
        }
    }

    private float Noise(Vector3 position)
    {
        var grid = position * NoiseScale;
        var cell = grid.Floor(); var t = grid - cell;
        t = t * t * (Vector3.One * 3 - t * 2);
        int x = (int)cell.X, y = (int)cell.Y, z = (int)cell.Z;
        float a = Mathf.Lerp(Mathf.Lerp(Hash(x, y, z), Hash(x + 1, y, z), t.X),
            Mathf.Lerp(Hash(x, y + 1, z), Hash(x + 1, y + 1, z), t.X), t.Y);
        float b = Mathf.Lerp(Mathf.Lerp(Hash(x, y, z + 1), Hash(x + 1, y, z + 1), t.X),
            Mathf.Lerp(Hash(x, y + 1, z + 1), Hash(x + 1, y + 1, z + 1), t.X), t.Y);
        return Mathf.Lerp(a, b, t.Z);
    }

    internal float Threshold(Vector3 point, Vector3 axis, float low, float high, Vector3 minimum, Vector3 size)
    {
        float plane = Math.Clamp((point.Dot(axis) - low) / Math.Max(.00001f, high - low), 0, 1);
        if (Mode == 0) return plane;
        var p = ((point - minimum) / size).Max(Vector3.Zero).Min(Vector3.One);
        float pattern;
        if (Mode is 1 or 2) pattern = Noise(p);
        else
        {
            if (_width == 0 || _height == 0) return plane;
            Vector2 uv = Canvas || Math.Abs(axis.Z) > .5f ? new Vector2(p.X, p.Y) :
                Math.Abs(axis.X) > .5f ? new Vector2(p.Y, p.Z) : new Vector2(p.X, p.Z);
            int x = Math.Clamp((int)(uv.X * _width), 0, _width - 1), y = Math.Clamp((int)(uv.Y * _height), 0, _height - 1);
            pattern = _mask[x + y * _width] / 255f;
        }
        if (Reverse) pattern = 1 - pattern;
        return Mode is 2 or 4 ? Mathf.Lerp(plane, pattern, NoiseMix) : pattern;
    }
}
