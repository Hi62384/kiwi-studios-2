using Godot;
using System;
using System.Globalization;
using Settings = Godot.Collections.Dictionary;

internal readonly record struct CompositeFootageGeometry(Vector2I Size, float PixelAspect)
{
    internal static CompositeFootageGeometry Read(Settings media)
    {
        int width = media.GetValueOrDefault("width", 0).AsInt32();
        int height = media.GetValueOrDefault("height", 0).AsInt32();
        bool sideways = Math.Abs(media.GetValueOrDefault("rotation", 0).AsInt32() % 180) == 90;
        var aspect = media.GetValueOrDefault("sample_aspect_ratio", "1:1").AsString();
        int colon = aspect.IndexOf(':');
        double ratio = 1;
        if (colon > 0 &&
            double.TryParse(aspect.AsSpan(0, colon), NumberStyles.Integer, CultureInfo.InvariantCulture, out double x) &&
            double.TryParse(aspect.AsSpan(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out double y) &&
            x > 0 && y > 0)
            ratio = sideways ? y / x : x / y;
        float pixelAspect = double.IsFinite(ratio) && ratio is >= .01 and <= 100 ? (float)ratio : 1;
        return sideways ? new(new Vector2I(height, width), pixelAspect) : new(new Vector2I(width, height), pixelAspect);
    }

    internal static Vector2I Fit(Vector2I size, int pixels)
    {
        if (size.X <= 0 || size.Y <= 0 || (long)size.X * size.Y <= pixels) return size;
        double factor = Math.Sqrt((double)Math.Max(1, pixels) / ((long)size.X * size.Y));
        return new Vector2I(Math.Max(1, (int)(size.X * factor)), Math.Max(1, (int)(size.Y * factor)));
    }
}
