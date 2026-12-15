using Godot;
using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;

public partial class CompositorProjectWorkflowTest
{
    private void VerifyOutputColor()
    {
        string name = ActorData.new_id();
        string linearPath = ProjectSettings.GlobalizePath($"user://linear_{name}.png");
        string ditherPath = ProjectSettings.GlobalizePath($"user://dither_{name}.png");
        string pqPath = ProjectSettings.GlobalizePath($"user://pq_{name}.png");
        string mattePath = ProjectSettings.GlobalizePath($"user://matte_{name}.png");
        using var document = new CompositingDocument();
        document.output_color_settings["transform"] = "Linear";
        document.output_color_settings["png_depth"] = 16;
        using var source = Image.CreateEmpty(4, 4, false, Image.Format.Rgbaf);
        source.Fill(new Color(.18f, .4f, .55f, .25f));
        using var buffer = new CompositeBuffer { image = source };
        try
        {
            byte[] Chunk(byte[] bytes, string type)
            {
                for (int i = 8; i + 12 <= bytes.Length;)
                {
                    int length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(i, 4));
                    if (length < 0 || length > bytes.Length - i - 12) break;
                    if (System.Text.Encoding.ASCII.GetString(bytes, i + 4, 4) == type)
                        return bytes.AsSpan(i + 8, length).ToArray();
                    i += length + 12;
                }
                return Array.Empty<byte>();
            }
            byte[] Decompress(byte[] png)
            {
                using var payload = new MemoryStream(Chunk(png, "IDAT"));
                using var stream = new ZLibStream(payload, CompressionMode.Decompress);
                using var pixels = new MemoryStream();
                stream.CopyTo(pixels);
                return pixels.ToArray();
            }
            new CompositeOutputColor(document, false).SavePng(buffer, linearPath);
            byte[] linear = File.ReadAllBytes(linearPath);
            byte[] decoded = Decompress(linear);
            var header = Chunk(linear, "IHDR");
            using var reopened = Image.LoadFromFile(linearPath);
            Check(header[8] == 16 && header[9] == 6 && reopened?.GetSize() == new Vector2I(4, 4) &&
                Chunk(linear, "cICP").SequenceEqual(new byte[] { 1, 8, 0, 1 }) &&
                Math.Abs(BinaryPrimitives.ReadUInt16BigEndian(decoded.AsSpan(1, 2)) - .18 * 65535) < 1 &&
                Math.Abs(BinaryPrimitives.ReadUInt16BigEndian(decoded.AsSpan(7, 2)) - .25 * 65535) < 1,
                "The 16-bit PNG preserves linear RGB precision, unassociated alpha, and color metadata");

            document.output_color_settings["png_depth"] = 8;
            document.output_color_settings["dither"] = true;
            source.Fill(new Color(.5f, .5f, .5f, .5f));
            new CompositeOutputColor(document, false).SavePng(buffer, ditherPath);
            byte[] stipple = Decompress(File.ReadAllBytes(ditherPath));
            int[] red = Enumerable.Range(0, 16).Select(pixel => (int)stipple[pixel / 4 * 17 + 1 + pixel % 4 * 4]).ToArray();
            Check(red.Contains(127) && red.Contains(128) &&
                Enumerable.Range(0, 16).All(pixel => stipple[pixel / 4 * 17 + 4 + pixel % 4 * 4] == 128),
                "Ordered dithering distributes RGB rounding without dithering alpha");
            document.output_color_settings["flatten_alpha"] = true;
            document.output_color_settings["background"] = Colors.Blue;
            source.Fill(new Color(2, 0, 0, .25f));
            using var exr = new CompositeOutputColor(document, false).PrepareExr(buffer);
            var flattened = exr.GetPixel(0, 0);
            Check(flattened.IsEqualApprox(new Color(.5f, 0, .75f, 1)), "The output matte blends in scene-linear light");
            document.output_color_settings["video_profile"] = "PQ";
            source.Fill(Colors.White);
            new CompositeOutputColor(document, true).SavePng(buffer, pqPath);
            byte[] pq = File.ReadAllBytes(pqPath);
            byte[] pqPixels = Decompress(pq);
            float code = BinaryPrimitives.ReadUInt16BigEndian(pqPixels.AsSpan(1, 2)) / 65535f;
            Check(Chunk(pq, "IHDR")[8] == 16 && Chunk(pq, "cICP").SequenceEqual(new byte[] { 9, 16, 0, 1 }) &&
                code is > .57f and < .59f, $"The PQ intermediate encodes 203-nit reference white with BT.2020 primaries ({code:F4})");

            buffer.channel_layout = "mask_coverage";
            buffer.alpha_association = "premultiplied";
            source.Fill(new Color(.25f, .25f, .25f, .5f));
            new CompositeOutputColor(document, false).SavePng(buffer, mattePath, matteOnly: true);
            byte[] matte = File.ReadAllBytes(mattePath);
            Check(Chunk(matte, "IHDR")[9] == 0 && Decompress(matte)[1] == 64,
                "Grayscale PNG export preserves premultiplied mask coverage");
        }
        finally
        {
            File.Delete(linearPath);
            File.Delete(ditherPath);
            File.Delete(pqPath);
            File.Delete(mattePath);
        }
    }
}
