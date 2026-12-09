using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

internal static class CompositeChannelNodes
{
    internal const string Extract = "Extract Channel", Combine = "Combine Channels", Shuffle = "Shuffle Channels",
        Copy = "Copy Channel", Arithmetic = "Channel Math", Matte = "Channel to Matte";
    internal const string Layout = "linear_channel";
    internal static readonly string[] Names = [Extract, Combine, Shuffle, Copy, Arithmetic, Matte];
    internal static readonly string[] Sources = ["Red", "Green", "Blue", "Alpha", "Luminance", "Zero", "One"];
    internal static readonly string[] Targets = ["Red", "Green", "Blue", "Alpha"];
    internal static readonly string[] Operations = ["Add", "Subtract", "Multiply", "Divide", "Minimum", "Maximum", "Invert (1 − A)"];
    private static readonly string[] ColorPorts = ["red", "green", "blue", "alpha"];

    internal static bool Contains(string kind) => kind is Extract or Combine or Shuffle or Copy or Arithmetic or Matte;

    internal static string[] Inputs(string kind) => kind switch
    {
        Combine => ColorPorts,
        Extract or Shuffle => ["image"],
        Copy => ["image", "channel"],
        Arithmetic => ["channel_a", "channel_b"],
        Matte => ["channel"],
        _ => []
    };

    internal static string[] Required(string kind) => kind switch
    {
        Combine => ["red", "green", "blue"],
        Arithmetic => ["channel_a"],
        _ => Inputs(kind)
    };

    internal static string Output(string kind) => kind switch
    {
        Extract or Arithmetic => "channel",
        Matte => "mask",
        _ => "image"
    };

    internal static bool ScalarPort(string port) =>
        port is "channel" or "channel_a" or "channel_b" or "red" or "green" or "blue" or "alpha";
}

public partial class CompositingEvaluator
{
    private CompositeBuffer? EvaluateChannels(string kind, Settings settings, Func<string, CompositeBuffer?> input, Func<string, bool> connected)
    {
        var first = input(kind switch
        {
            CompositeChannelNodes.Combine => "red",
            CompositeChannelNodes.Arithmetic => "channel_a",
            CompositeChannelNodes.Matte => "channel",
            _ => "image"
        });
        if (first?.image is not { } image || image.IsEmpty()) return null;
        var size = image.GetSize();
        int count = checked(size.X * size.Y);
        if (kind == CompositeChannelNodes.Combine)
        {
            var green = input("green");
            var blue = input("blue");
            var alpha = input("alpha");
            if (!ChannelsAligned(first, first) || !ChannelsAligned(first, green) || !ChannelsAligned(first, blue) ||
                connected("alpha") && !ChannelsAligned(first, alpha))
                return Fail("Combine Channels needs matching channel dimensions and coordinates.");
            var redValues = ScalarPixels(first);
            var greenValues = ScalarPixels(green!);
            var blueValues = ScalarPixels(blue!);
            var alphaValues = alpha == null ? default : ScalarPixels(alpha);
            var bytes = new byte[checked(count * 16)];
            var colors = MemoryMarshal.Cast<byte, Vector4>(bytes);
            for (int i = 0; i < count; i++)
                colors[i] = new Vector4(redValues[i], greenValues[i], blueValues[i],
                    alpha == null ? 1 : Coverage(alphaValues[i]));
            var result = ChannelResult(first, size, bytes, "RGBA");
            bool SameFootage(string a, string b) => a.Length == 0 && b.Length == 0 || CompositeFootageRelink.SameSource(a, b);
            if (!SameFootage(green!.FootagePath, first.FootagePath) || !SameFootage(blue!.FootagePath, first.FootagePath) ||
                alpha != null && !SameFootage(alpha.FootagePath, first.FootagePath))
            {
                result.FootagePath = "";
                result.FootageTime = double.NaN;
            }
            return result;
        }

        if (kind is CompositeChannelNodes.Arithmetic or CompositeChannelNodes.Matte)
        {
            if (image.GetFormat() != Image.Format.Rf || first.channel_layout != CompositeChannelNodes.Layout)
                return Fail("Channel nodes need a single-channel input.");
            var sourceBytes = image.GetData();
            var values = MemoryMarshal.Cast<byte, float>(sourceBytes);
            if (kind == CompositeChannelNodes.Matte)
            {
                var bytes = new byte[checked(count * 16)];
                var pixels = MemoryMarshal.Cast<byte, Vector4>(bytes);
                for (int i = 0; i < count; i++)
                {
                    float sample = Coverage(values[i]);
                    pixels[i] = new Vector4(sample, sample, sample, 1);
                }
                return ChannelResult(first, size, bytes, "mask_coverage");
            }

            int operation = Value(settings, "operation", 0).AsInt32();
            var second = operation == 6 ? null : input("channel_b");
            if (operation != 6 && connected("channel_b") && !ChannelsAligned(first, second))
                return Fail("Channel Math needs matching channel dimensions and coordinates.");
            var other = second == null ? default : ScalarPixels(second);
            float constant = Value(settings, "constant", 0f).AsSingle();
            for (int i = 0; i < count; i++)
            {
                float a = values[i], b = second == null ? constant : other[i];
                float value = operation switch
                {
                    1 => a - b, 2 => a * b, 3 => MathF.Abs(b) > 1e-8f ? a / b : 0,
                    4 => MathF.Min(a, b), 5 => MathF.Max(a, b), 6 => 1 - a, _ => a + b
                };
                values[i] = float.IsFinite(value) ? value : 0;
            }
            return ChannelResult(first, size, sourceBytes, CompositeChannelNodes.Layout);
        }

        var colorBytes = TemporalPixels(image);
        var rgba = MemoryMarshal.Cast<byte, Vector4>(colorBytes);
        bool srgb = first.color_space == "srgb", premultiplied = first.alpha_association == "premultiplied";
        if (kind == CompositeChannelNodes.Extract)
        {
            int channel = Value(settings, "source", 0).AsInt32();
            var bytes = new byte[checked(count * sizeof(float))];
            var values = MemoryMarshal.Cast<byte, float>(bytes);
            for (int i = 0; i < count; i++)
                values[i] = ReadChannel(StraightLinear(rgba[i], srgb, premultiplied), channel);
            return ChannelResult(first, size, bytes, CompositeChannelNodes.Layout);
        }
        if (kind == CompositeChannelNodes.Copy)
        {
            var source = input("channel");
            if (!ChannelsAligned(first, source))
                return Fail("Copy Channel needs matching image and channel dimensions and coordinates.");
            var values = ScalarPixels(source!);
            int channel = Math.Clamp(Value(settings, "target", 3).AsInt32(), 0, 3);
            for (int i = 0; i < count; i++)
            {
                var color = StraightLinear(rgba[i], srgb, premultiplied);
                color[channel] = channel == 3 ? Coverage(values[i]) : values[i];
                rgba[i] = color;
            }
        }
        else
        {
            int r = Value(settings, "red", 0).AsInt32(), g = Value(settings, "green", 1).AsInt32();
            int b = Value(settings, "blue", 2).AsInt32(), a = Value(settings, "alpha", 3).AsInt32();
            for (int i = 0; i < count; i++)
            {
                var color = StraightLinear(rgba[i], srgb, premultiplied);
                rgba[i] = new Vector4(ReadChannel(color, r), ReadChannel(color, g), ReadChannel(color, b),
                    Coverage(ReadChannel(color, a)));
            }
        }
        return ChannelResult(first, size, colorBytes, "RGBA");
    }
    private static bool ChannelsAligned(CompositeBuffer first, CompositeBuffer? channel) =>
        channel?.image is { } image && channel.channel_layout == CompositeChannelNodes.Layout &&
        image.GetFormat() == Image.Format.Rf && image.GetSize() == first.image!.GetSize() &&
        Mathf.IsEqualApprox(channel.pixel_aspect_ratio, first.pixel_aspect_ratio) &&
        channel.coordinate_domain == first.coordinate_domain;

    private static ReadOnlySpan<float> ScalarPixels(CompositeBuffer channel) =>
        MemoryMarshal.Cast<byte, float>(channel.image!.GetData());

    private static float Coverage(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    private static Vector4 StraightLinear(Vector4 pixel, bool srgb, bool premultiplied)
    {
        if (premultiplied)
        {
            float reciprocal = pixel.W > 1e-6f ? 1 / pixel.W : 0;
            pixel = new Vector4(pixel.X * reciprocal, pixel.Y * reciprocal, pixel.Z * reciprocal, pixel.W);
        }
        if (!srgb) return pixel;
        var color = new Color(pixel.X, pixel.Y, pixel.Z, pixel.W).SrgbToLinear();
        return new Vector4(color.R, color.G, color.B, color.A);
    }

    private static float ReadChannel(Vector4 color, int selection) => selection switch
    {
        >= 0 and < 4 => color[selection],
        4 => color.X * .2126f + color.Y * .7152f + color.Z * .0722f,
        6 => 1,
        _ => 0
    };

    private static CompositeBuffer ChannelResult(CompositeBuffer source, Vector2I size, byte[] bytes, string layout)
    {
        var format = layout == CompositeChannelNodes.Layout ? Image.Format.Rf : Image.Format.Rgbaf;
        return new CompositeBuffer
        {
            image = Image.CreateFromData(size.X, size.Y, false, format, bytes),
            channel_layout = layout, precision = "float32", pixel_aspect_ratio = source.pixel_aspect_ratio,
            color_space = "linear_srgb", alpha_association = "straight", coordinate_domain = source.coordinate_domain,
            frame_time = source.frame_time, source_identity = "channels:" + source.source_identity,
            FootagePath = source.FootagePath, FootageTime = source.FootageTime
        };
    }

}
