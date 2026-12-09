using Godot;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

// Single-part OpenEXR 2 scan lines. Layers are identified by their channel prefixes.
internal sealed class CompositeNamedExr : IDisposable
{
    internal const int MaximumPasses = 8;
    internal const int Magic = 20000630;
    internal const int ScanlineVersion = 2;
    internal const string ChannelOrder = "ABGR";
    internal const string FrameIndexAttribute = "kiwiFrameIndex";
    internal const string TimeAttribute = "kiwiTimelineSeconds";
    private readonly FileStream _stream;
    private readonly Vector2I _size;
    private readonly byte[] _passRow;
    private readonly bool[] _written;
    private readonly long _firstLine;
    private readonly int _lineBytes;
    internal readonly record struct Pixels(Vector2I Size, int Components, int BytesPerComponent, bool Gray, byte[] Data);

    internal CompositeNamedExr(string path, Vector2I size, float aspect, IReadOnlyList<string> names, int frame, double time)
    {
        if (size.X < 1 || size.Y < 1 || names.Count is < 2 or > MaximumPasses)
            throw new ArgumentException("Named EXR needs a valid frame and two to eight render passes.");
        for (int i = 0; i < names.Count; i++)
        {
            if (names[i].Length is < 1 or > 29 || i > 0 && string.CompareOrdinal(names[i - 1], names[i]) >= 0)
                throw new ArgumentException("EXR layer names must be unique and sorted.");
        }
        _size = size;
        _written = new bool[names.Count];
        _passRow = new byte[checked(_size.X * 4 * sizeof(float))];
        _lineBytes = checked(_passRow.Length * names.Count);
        _stream = new FileStream(path, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None);
        try
        {
            using var writer = new BinaryWriter(_stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(Magic);
            writer.Write(ScanlineVersion);
            Attribute(writer, "channels", "chlist", payload =>
            {
                foreach (string name in names)
                foreach (char component in ChannelOrder)
                {
                    WriteName(payload, name + "." + component);
                    payload.Write(2); // Float32 samples.
                    payload.Write(0); // pLinear and three reserved bytes.
                    payload.Write(1);
                    payload.Write(1);
                }
                payload.Write((byte)0);
            });
            Attribute(writer, "compression", "compression", value => value.Write((byte)0));
            void Window(BinaryWriter value)
            {
                value.Write(0);
                value.Write(0);
                value.Write(size.X - 1);
                value.Write(size.Y - 1);
            }
            Attribute(writer, "dataWindow", "box2i", Window);
            Attribute(writer, "displayWindow", "box2i", Window);
            Attribute(writer, "lineOrder", "lineOrder", value => value.Write((byte)0));
            Attribute(writer, "pixelAspectRatio", "float", value => value.Write(aspect));
            Attribute(writer, "screenWindowCenter", "v2f", value => { value.Write(0f); value.Write(0f); });
            Attribute(writer, "screenWindowWidth", "float", value => value.Write(1f));
            Attribute(writer, FrameIndexAttribute, "int", value => value.Write(frame));
            Attribute(writer, TimeAttribute, "double", value => value.Write(time));
            writer.Write((byte)0);
            _firstLine = checked(_stream.Position + (long)size.Y * sizeof(long));
            for (int y = 0; y < size.Y; y++) writer.Write(LineOffset(y));
            writer.Flush();
            _stream.SetLength(LineOffset(size.Y));
            Span<byte> header = stackalloc byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(header[4..], _lineBytes);
            for (int y = 0; y < size.Y; y++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(header, y);
                RandomAccess.Write(_stream.SafeFileHandle, header, LineOffset(y));
            }
        }
        catch
        {
            _stream.Dispose();
            throw;
        }
    }

    internal static Pixels ReadPixels(Image image)
    {
        var format = image.GetFormat();
        int components = format switch
        {
            Image.Format.Rf or Image.Format.Rh or Image.Format.R8 or Image.Format.L8 => 1,
            Image.Format.Rgf or Image.Format.Rgh or Image.Format.Rg8 or Image.Format.La8 => 2,
            Image.Format.Rgbf or Image.Format.Rgbh or Image.Format.Rgb8 => 3,
            Image.Format.Rgbaf or Image.Format.Rgbah or Image.Format.Rgba8 => 4,
            _ => 0
        };
        int bytes = format switch
        {
            Image.Format.Rf or Image.Format.Rgf or Image.Format.Rgbf or Image.Format.Rgbaf => 4,
            Image.Format.Rh or Image.Format.Rgh or Image.Format.Rgbh or Image.Format.Rgbah => 2,
            _ => 1
        };
        bool gray = format is Image.Format.L8 or Image.Format.La8;
        if (components > 0) return new Pixels(image.GetSize(), components, bytes, gray, image.GetData());
        using var readable = (Image)image.Duplicate();
        if (readable.IsCompressed() && readable.Decompress() != Error.Ok)
            throw new IOException("Could not decode a compressed EXR pass source.");
        readable.Convert(Image.Format.Rgbaf);
        return new Pixels(readable.GetSize(), 4, 4, false, readable.GetData());
    }

    internal void WritePass(int pass, Pixels image, CancellationToken cancellation)
    {
        if (_written[pass]) throw new InvalidOperationException("This EXR layer was already written.");
        if (image.Size != _size) throw new InvalidOperationException("Named EXR passes must have matching resolutions.");
        int width = _size.X;
        int components = image.Components, bytes = image.BytesPerComponent;
        ReadOnlySpan<byte> pixels = image.Data;
        if (pixels.Length < (long)width * _size.Y * components * bytes)
            throw new IOException("An EXR pass returned incomplete pixel data.");
        for (int y = 0; y < _size.Y; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                int index = (y * width + x) * components * bytes;
                float r = Read(pixels, index, bytes);
                var color = image.Gray
                    ? new Color(r, r, r, components == 2 ? Read(pixels, index + bytes, bytes) : 1f)
                    : new Color(r, components > 1 ? Read(pixels, index + bytes, bytes) : 0f,
                        components > 2 ? Read(pixels, index + 2 * bytes, bytes) : 0f,
                        components == 4 ? Read(pixels, index + 3 * bytes, bytes) : 1f);
                Span<byte> row = _passRow;
                BinaryPrimitives.WriteSingleLittleEndian(row[(x * 4)..], color.A);
                BinaryPrimitives.WriteSingleLittleEndian(row[((width + x) * 4)..], color.B);
                BinaryPrimitives.WriteSingleLittleEndian(row[((2 * width + x) * 4)..], color.G);
                BinaryPrimitives.WriteSingleLittleEndian(row[((3 * width + x) * 4)..], color.R);
            }
            RandomAccess.Write(_stream.SafeFileHandle, _passRow, LineOffset(y) + 8 + (long)pass * _passRow.Length);
        }
        _written[pass] = true;
    }

    private long LineOffset(int row) => _firstLine + (long)row * (8 + _lineBytes);

    private static float Read(ReadOnlySpan<byte> source, int offset, int bytes) => bytes switch
    {
        4 => BinaryPrimitives.ReadSingleLittleEndian(source[offset..]),
        2 => (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(source[offset..])),
        _ => source[offset] / 255f
    };

    private static void Attribute(BinaryWriter writer, string name, string type, Action<BinaryWriter> fill)
    {
        using var bytes = new MemoryStream();
        using (var value = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true)) fill(value);
        WriteName(writer, name);
        WriteName(writer, type);
        writer.Write(checked((int)bytes.Length));
        writer.Write(bytes.GetBuffer(), 0, (int)bytes.Length);
    }

    private static void WriteName(BinaryWriter writer, string name)
    {
        writer.Write(Encoding.ASCII.GetBytes(name));
        writer.Write((byte)0);
    }

    public void Dispose() => _stream.Dispose();
}
