using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

internal static class CompositePatternNodes
{
    internal const string Gradient = "Gradient", Checkerboard = "Checkerboard", Shape = "Procedural Shape";
    internal static readonly string[] Names = [Gradient, Checkerboard, Shape];
    internal static bool Contains(string kind) => kind is Gradient or Checkerboard or Shape;
}

public partial class CompositingEvaluator
{
    private CompositeBuffer RenderPattern(Resource document, string kind, Settings settings, double time)
    {
        var size = Canvas(document);
        var bytes = new byte[checked(size.X * size.Y * 16)];
        var pixels = MemoryMarshal.Cast<byte, Vector4>(bytes);
        var dark = Value(settings, "color_a", new Color(.12f, .12f, .12f)).AsColor().SrgbToLinear();
        var light = Value(settings, "color_b", new Color(.65f, .65f, .65f)).AsColor().SrgbToLinear();

        if (kind == CompositePatternNodes.Checkerboard)
        {
            int tile = Math.Clamp(Value(settings, "tile", 64).AsInt32(), 1, 4096);
            var a = PatternPixel(dark);
            var b = PatternPixel(light);
            for (int y = 0; y < size.Y; y++)
            for (int x = 0; x < size.X; x++)
                pixels[y * size.X + x] = ((x / tile + y / tile) & 1) == 0 ? a : b;
        }
        else if (kind == CompositePatternNodes.Gradient)
        {
            float angle = Value(settings, "angle", 0f).AsSingle();
            var direction = Vector2.FromAngle(Mathf.DegToRad(float.IsFinite(angle) ? angle : 0));
            float aspect = Math.Max(.01f, (float)Number(document, "pixel_aspect_ratio"));
            var visualSize = new Vector2(size.X * aspect, size.Y);
            float inverseRange = 1 / visualSize.Dot(direction.Abs());
            float xStep = aspect * direction.X * inverseRange;
            float yStep = direction.Y * inverseRange;
            float start = .5f - (size.X - 1) * xStep * .5f - (size.Y - 1) * yStep * .5f;
            var a = PatternPixel(dark);
            var b = PatternPixel(light);
            for (int y = 0; y < size.Y; y++)
            {
                float row = start + y * yStep;
                for (int x = 0; x < size.X; x++)
                    pixels[y * size.X + x] = GradientPixel(a, b, Math.Clamp(row + x * xStep, 0, 1));
            }
        }
        else
        {
            float width = Math.Clamp(Value(settings, "width", .5f).AsSingle(), .0001f, 2) * size.X;
            float height = Math.Clamp(Value(settings, "height", .5f).AsSingle(), .0001f, 2) * size.Y;
            float cx = Value(settings, "center_x", .5f).AsSingle() * size.X;
            float cy = Value(settings, "center_y", .5f).AsSingle() * size.Y;
            float antialias = .5f + Math.Clamp(Value(settings, "feather", 0f).AsSingle(), 0, 256);
            var color = PatternPixel(Value(settings, "color", Colors.White).AsColor().SrgbToLinear());
            bool ellipse = Value(settings, "shape", 0).AsInt32() == 1;
            var radius = new Vector2(width, height) * .5f;
            for (int y = 0; y < size.Y; y++)
            for (int x = 0; x < size.X; x++)
            {
                var point = new Vector2(x + .5f - cx, y + .5f - cy).Abs();
                float distance;
                if (ellipse)
                {
                    float k0 = (point / radius).Length();
                    float k1 = (point / (radius * radius)).Length();
                    distance = k1 > 1e-6f ? k0 * (k0 - 1) / k1 : -Math.Min(radius.X, radius.Y);
                }
                else
                {
                    var edge = point - radius;
                    distance = edge.Max(Vector2.Zero).Length() + Math.Min(Math.Max(edge.X, edge.Y), 0);
                }
                float coverage = 1 - Mathf.SmoothStep(-antialias, antialias, distance);
                pixels[y * size.X + x] = new Vector4(color.X, color.Y, color.Z, color.W * coverage);
            }
        }
        return Buffer(Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, bytes), time, kind, document);
    }

    private static Vector4 PatternPixel(Color color) => new(color.R, color.G, color.B, color.A);

    private static Vector4 GradientPixel(Vector4 a, Vector4 b, float t)
    {
        float left = a.W * (1 - t), right = b.W * t, alpha = left + right;
        if (alpha <= 1e-6f) return Vector4.Zero;
        return new Vector4((a.X * left + b.X * right) / alpha,
            (a.Y * left + b.Y * right) / alpha, (a.Z * left + b.Z * right) / alpha, alpha);
    }
}
