using Godot;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

internal static class CompositeNamedExrReader
{
    private const int MaxHeaderBytes = 16384;
    private const long MaxLayerBytes = 512L * 1024 * 1024;
    internal readonly record struct Layout(Vector2I Size, float Aspect, string[] Layers, long LineOffset);

    internal static bool TryProbe(string path, out Layout layout)
    {
        layout = default;
        if (path.GetExtension().ToLowerInvariant() != "exr" || !Godot.FileAccess.FileExists(path)) return false;
        try
        {
            using var stream = Open(path);
            using var reader = new BinaryReader(stream);
            return TryHeader(reader, out layout);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    internal static Image? ReadLayer(string path, string name, bool redOnly = false)
        => ReadLayer(path, name, out _, redOnly);

    internal static Image? ReadLayer(string path, string name, out float pixelAspect, bool redOnly = false)
    {
        pixelAspect = 1;
        try
        {
            using var stream = Open(path);
            using var reader = new BinaryReader(stream);
            if (!TryHeader(reader, out var layout)) return null;
            int layer = Array.IndexOf(layout.Layers, name);
            if (layer < 0) return null;
            int width = layout.Size.X, height = layout.Size.Y;
            int layerBytes = width * 16, scanlineBytes = layerBytes * layout.Layers.Length;
            int rowBytes = redOnly ? width * 4 : layerBytes;
            if ((long)rowBytes * height > MaxLayerBytes) return null;
            long firstLine = layout.LineOffset;
            for (int y = 1; y < height; y++)
                if (reader.ReadInt64() != firstLine + (long)y * (8 + scanlineBytes)) return null;
            byte[] scanline = redOnly ? [] : new byte[layerBytes];
            var pixels = new byte[checked(rowBytes * height)];
            Span<byte> chunk = stackalloc byte[8];
            for (int y = 0; y < height; y++)
            {
                stream.Position = firstLine + (long)y * (8 + scanlineBytes);
                stream.ReadExactly(chunk);
                if (BinaryPrimitives.ReadInt32LittleEndian(chunk) != y ||
                    BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]) != scanlineBytes) return null;
                stream.Position += (long)layer * layerBytes;
                var row = pixels.AsSpan(y * rowBytes, rowBytes);
                if (redOnly)
                {
                    stream.Position += width * 12L;
                    stream.ReadExactly(row);
                    continue;
                }
                stream.ReadExactly(scanline);
                var channels = MemoryMarshal.Cast<byte, uint>(scanline.AsSpan());
                var packed = MemoryMarshal.Cast<byte, uint>(row);
                for (int x = 0; x < width; x++)
                {
                    int pixel = x * 4;
                    packed[pixel] = channels[3 * width + x];
                    packed[pixel + 1] = channels[2 * width + x];
                    packed[pixel + 2] = channels[width + x];
                    packed[pixel + 3] = channels[x];
                }
            }
            pixelAspect = layout.Aspect;
            return Image.CreateFromData(width, height, false, redOnly ? Image.Format.Rf : Image.Format.Rgbaf, pixels);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static FileStream Open(string path) => new(ProjectSettings.GlobalizePath(path), FileMode.Open,
        System.IO.FileAccess.Read, FileShare.Read | FileShare.Delete);

    private static bool TryHeader(BinaryReader reader, out Layout layout)
    {
        layout = default;
        var stream = reader.BaseStream;
        if (reader.ReadInt32() != CompositeNamedExr.Magic || reader.ReadInt32() != CompositeNamedExr.ScanlineVersion)
            return false;
        Vector2I size = Vector2I.Zero;
        float aspect = 1;
        bool uncompressed = false, increasing = false, frame = false, time = false;
        string[] names = [];
        for (;;)
        {
            if (stream.Position >= MaxHeaderBytes) return false;
            string? attribute = Name(reader, MaxHeaderBytes);
            if (attribute == null) return false;
            if (attribute.Length == 0) break;
            string? type = Name(reader, MaxHeaderBytes);
            int length = reader.ReadInt32();
            long end = stream.Position + length;
            if (type == null || length < 0 || end > MaxHeaderBytes || end > stream.Length) return false;
            switch (attribute, type, length)
            {
                case ("channels", "chlist", _):
                    names = ChannelGroups(reader, end);
                    break;
                case ("compression", "compression", 1): uncompressed = reader.ReadByte() == 0; break;
                case ("lineOrder", "lineOrder", 1): increasing = reader.ReadByte() == 0; break;
                case ("dataWindow", "box2i", 16):
                    if (reader.ReadInt32() != 0 || reader.ReadInt32() != 0) return false;
                    int right = reader.ReadInt32(), bottom = reader.ReadInt32();
                    if (right is < 0 or >= 16384 || bottom is < 0 or >= 16384) return false;
                    size = new Vector2I(right + 1, bottom + 1);
                    break;
                case ("pixelAspectRatio", "float", 4): aspect = reader.ReadSingle(); break;
                case (CompositeNamedExr.FrameIndexAttribute, "int", 4): frame = reader.ReadInt32() >= 0; break;
                case (CompositeNamedExr.TimeAttribute, "double", 8): time = double.IsFinite(reader.ReadDouble()); break;
            }
            stream.Position = end;
        }
        if (!uncompressed || !increasing || !frame || !time || size.X == 0 || size.Y == 0 || names.Length < 2)
            return false;
        long firstLine = stream.Position + (long)size.Y * 8;
        long stride = 8L + (long)size.X * names.Length * 16;
        if (stream.Length != firstLine + size.Y * stride || reader.ReadInt64() != firstLine) return false;
        layout = new Layout(size, float.IsFinite(aspect) && aspect > 0 ? aspect : 1f, names, firstLine);
        return true;
    }

    private static string[] ChannelGroups(BinaryReader reader, long end)
    {
        var groups = new List<string>(CompositeNamedExr.MaximumPasses);
        var stream = reader.BaseStream;
        string previous = "";
        while (stream.Position < end)
        {
            string? first = Name(reader, end);
            if (first == "") return stream.Position == end ? groups.ToArray() : [];
            if (first == null || first.Length < 3 || !first.EndsWith(".A", StringComparison.Ordinal) ||
                groups.Count == CompositeNamedExr.MaximumPasses) return [];
            string prefix = first[..^2];
            if (string.CompareOrdinal(previous, prefix) >= 0 || !Channel(reader, end)) return [];
            foreach (char component in CompositeNamedExr.ChannelOrder.AsSpan(1))
                if (Name(reader, end) != prefix + "." + component || !Channel(reader, end)) return [];
            groups.Add(prefix);
            previous = prefix;
        }
        return [];
    }

    private static bool Channel(BinaryReader reader, long end) => reader.BaseStream.Position + 16 <= end &&
        reader.ReadInt32() == 2 && reader.ReadInt32() == 0 && reader.ReadInt32() == 1 && reader.ReadInt32() == 1;

    private static string? Name(BinaryReader reader, long end)
    {
        Span<char> chars = stackalloc char[31];
        int length = 0;
        while (reader.BaseStream.Position < end)
        {
            byte next = reader.ReadByte();
            if (next == 0) return new string(chars[..length]);
            if (next is < 32 or > 126 || length == chars.Length) return null;
            chars[length++] = (char)next;
        }
        return null;
    }
}
