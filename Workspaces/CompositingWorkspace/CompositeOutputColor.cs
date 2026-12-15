using Godot;
using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Collections.Generic;

internal sealed class CompositeOutputColor
{
    private enum Transfer { Srgb, Linear, Rec709, Rec2100Pq, Rec2100Hlg }
    private readonly Transfer _transfer;
    private readonly string _toneMap;
    private readonly bool _matte, _dither;
    private readonly Color _background;
    private readonly int _depth;
    internal int PngBitDepth => _depth;
    private readonly float _hdrWhite, _hdrPeak;
    internal bool HdrVideo => _transfer is Transfer.Rec2100Pq or Transfer.Rec2100Hlg;
    internal string VideoTransfer => _transfer switch
    {
        Transfer.Rec2100Pq => "smpte2084",
        Transfer.Rec2100Hlg => "arib-std-b67",
        _ => "bt709"
    };
    private static readonly byte[] Bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
    private static readonly uint[] CrcTable = CreateCrcTable();

    internal CompositeOutputColor(Resource document, bool video)
    {
        using var settings = document.Get("output_color_settings").AsGodotDictionary();
        _transfer = video ? settings.GetValueOrDefault("video_profile", "Rec709").AsString() switch
            { "PQ" => Transfer.Rec2100Pq, "HLG" => Transfer.Rec2100Hlg, _ => Transfer.Rec709 }
            : settings.GetValueOrDefault("transform", "sRGB").AsString() == "Linear"
            ? Transfer.Linear : Transfer.Srgb;
        _toneMap = settings.GetValueOrDefault("tone_map", "Clip").AsString();
        _matte = video || settings.GetValueOrDefault("flatten_alpha", false).AsBool();
        _dither = settings.GetValueOrDefault("dither", false).AsBool();
        _background = settings.GetValueOrDefault("background", Colors.Black).AsColor().SrgbToLinear();
        _depth = HdrVideo || !video && settings.GetValueOrDefault("png_depth", 8).AsInt32() == 16 ? 16 : 8;
        float white = settings.GetValueOrDefault("hdr_white", 203f).AsSingle();
        _hdrWhite = float.IsFinite(white) ? Math.Clamp(white, 80, 500) : 203;
        float peak = settings.GetValueOrDefault("hdr_peak", 1000f).AsSingle();
        _hdrPeak = float.IsFinite(peak) ? Math.Clamp(peak, _hdrWhite, 10000) : 1000;
    }

    private Color Flatten(Color color)
    {
        float alpha = Math.Clamp(float.IsFinite(color.A) ? color.A : 0, 0, 1);
        if (_matte) return new Color(
            Mathf.Lerp(_background.R, color.R, alpha), Mathf.Lerp(_background.G, color.G, alpha),
            Mathf.Lerp(_background.B, color.B, alpha), 1);
        color.A = alpha;
        return color;
    }

    private Color Encode(Color color)
    {
        color = Flatten(color);
        if (HdrVideo)
        {
            var rgb = ToRec2020(new Vector3(color.R, color.G, color.B));
            return _transfer == Transfer.Rec2100Hlg ? Hlg(rgb.X, rgb.Y, rgb.Z) :
                new Color(Pq(rgb.X, _hdrWhite, _hdrPeak), Pq(rgb.Y, _hdrWhite, _hdrPeak), Pq(rgb.Z, _hdrWhite, _hdrPeak), 1);
        }
        float scale = SdrToneScale(color.Luminance, _toneMap);
        float Convert(float value)
        {
            if (!float.IsFinite(value)) return 0;
            value = Math.Clamp(value * scale, 0, 1);
            return _transfer switch
            {
                Transfer.Linear => value,
                Transfer.Rec709 => value < .018f ? 4.5f * value : 1.099f * MathF.Pow(value, .45f) - .099f,
                _ => value <= .0031308f ? 12.92f * value : 1.055f * MathF.Pow(value, 1f / 2.4f) - .055f
            };
        }
        return new Color(Convert(color.R), Convert(color.G), Convert(color.B), color.A);
    }

    internal static float SdrToneScale(float luminance, string mode)
    {
        float luma = Math.Max(0, luminance);
        return mode switch
        {
            "Reinhard" => 1 / (1 + luma),
            "Rolloff" when luma > .65f => (.65f + .35f * (1 - MathF.Exp(-(luma - .65f) / .35f))) / luma,
            _ => 1
        };
    }

    internal static Vector3 ToRec2020(Vector3 rgb) => new(
        .6274039f * rgb.X + .3292830f * rgb.Y + .0433131f * rgb.Z,
        .0690973f * rgb.X + .9195404f * rgb.Y + .0113623f * rgb.Z,
        .0163914f * rgb.X + .0880133f * rgb.Y + .8955953f * rgb.Z);

    internal static float Pq(float linear, float white, float peak)
    {
        if (!float.IsFinite(linear) || linear <= 0) return 0;
        double luminance = Math.Min(linear * white, peak) / 10000;
        double power = Math.Pow(luminance, .1593017578125);
        return (float)Math.Pow((.8359375 + 18.8515625 * power) / (1 + 18.6875 * power), 78.84375);
    }

    private Color Hlg(float red, float green, float blue)
    {
        // Invert the BT.2100 reference display OOTF before applying the HLG OETF.
        double ReferenceLevel(float channel) => float.IsFinite(channel) ? Math.Clamp(channel * _hdrWhite / 1000, 0, 1) : 0;
        double r = ReferenceLevel(red), g = ReferenceLevel(green), b = ReferenceLevel(blue);
        double luminance = .2627 * r + .6780 * g + .0593 * b;
        double gain = luminance > 0 ? Math.Pow(luminance, 1 / 1.2 - 1) : 0;
        float EncodeChannel(double display)
        {
            double scene = Math.Min(1, display * gain);
            return (float)(scene <= 1.0 / 12 ? Math.Sqrt(3 * scene) :
                .17883277 * Math.Log(12 * scene - .28466892) + .55991073);
        }
        return new Color(EncodeChannel(r), EncodeChannel(g), EncodeChannel(b), 1);
    }

    internal Image PrepareExr(CompositeBuffer buffer)
    {
        var image = (Image)buffer.image!.Duplicate();
        if (!_matte || buffer.channel_layout != "RGBA" || buffer.color_space != "linear_srgb") return image;
        image.Convert(Image.Format.Rgbaf);
        byte[] bytes = image.GetData();
        var floats = MemoryMarshal.Cast<byte, float>(bytes);
        for (int index = 0; index < floats.Length; index += 4)
        {
            var input = new Color(floats[index], floats[index + 1], floats[index + 2], floats[index + 3]);
            if (buffer.alpha_association == "premultiplied")
            {
                float inverse = input.A > 1e-6f ? 1 / input.A : 0;
                input = new Color(input.R * inverse, input.G * inverse, input.B * inverse, input.A);
            }
            var merged = Flatten(input);
            floats[index] = merged.R; floats[index + 1] = merged.G; floats[index + 2] = merged.B; floats[index + 3] = 1;
        }
        image.SetData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgbaf, bytes);
        return image;
    }

    internal void SavePng(CompositeBuffer buffer, string path, bool matteOnly = false)
    {
        Image input = buffer.image!;
        using var converted = input.GetFormat() == Image.Format.Rgbaf && !input.HasMipmaps() ? null : (Image)input.Duplicate();
        if (converted?.HasMipmaps() == true) converted.ClearMipmaps();
        converted?.Convert(Image.Format.Rgbaf);
        Image source = converted ?? input;
        int width = source.GetWidth(), height = source.GetHeight();
        int channels = matteOnly ? 1 : _matte ? 3 : 4;
        int bytesPerSample = _depth / 8;
        byte[] row = new byte[checked(1 + width * channels * bytesPerSample)];
        var samples = MemoryMarshal.Cast<byte, float>(source.GetData());
        bool srgbInput = buffer.color_space == "srgb";
        bool premultiplied = buffer.alpha_association == "premultiplied";
        bool maskInput = buffer.channel_layout == "mask" || buffer.channel_layout == "mask_coverage";
        using var file = new FileStream(path, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None);
        WritePngHeader(file, width, height, matteOnly);
        using (var compressed = new PngDataChunks(file))
        using (var zip = new ZLibStream(compressed, CompressionLevel.Fastest, true))
        {
            int max = _depth == 16 ? 65535 : 255;
            for (int y = 0; y < height; y++)
            {
                int offset = 1;
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 4;
                    if (matteOnly)
                    {
                        float coverage = samples[i + 3];
                        if (maskInput)
                        {
                            float luminance = .2126f * samples[i] + .7152f * samples[i + 1] + .0722f * samples[i + 2];
                            coverage = premultiplied ? (coverage > 0 ? luminance : 0) : coverage * luminance;
                        }
                        int gray = float.IsFinite(coverage) ? Mathf.RoundToInt(Math.Clamp(coverage, 0, 1) * max) : 0;
                        if (_depth == 16) row[offset++] = (byte)(gray >> 8);
                        row[offset++] = (byte)gray;
                        continue;
                    }
                    var linear = new Color(samples[i], samples[i + 1], samples[i + 2], samples[i + 3]);
                    if (premultiplied)
                    {
                        float inverse = linear.A > 1e-6f ? 1 / linear.A : 0;
                        linear = new Color(linear.R * inverse, linear.G * inverse, linear.B * inverse, linear.A);
                    }
                    var output = Encode(srgbInput ? linear.SrgbToLinear() : linear);
                    float noise = _dither ? (Bayer[(y & 3) * 4 + (x & 3)] + .5f) / 16 - .5f : 0;
                    for (int c = 0; c < channels; c++)
                    {
                        int number = Math.Clamp(Mathf.RoundToInt(output[c] * max + (c == 3 ? 0 : noise)), 0, max);
                        if (_depth == 16) row[offset++] = (byte)(number >> 8);
                        row[offset++] = (byte)number;
                    }
                }
                zip.Write(row);
            }
        }
        Chunk(file, "IEND"u8, ReadOnlySpan<byte>.Empty);
    }

    private void WritePngHeader(Stream file, int width, int height, bool matteOnly)
    {
        file.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = (byte)_depth;
        header[9] = (byte)(matteOnly ? 0 : _matte ? 2 : 6);
        Chunk(file, "IHDR"u8, header);
        if (matteOnly)
        {
            Span<byte> linearGamma = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(linearGamma, 100000);
            Chunk(file, "gAMA"u8, linearGamma);
        }
        else if (_transfer == Transfer.Srgb) Chunk(file, "sRGB"u8, new byte[] { 0 });
        else if (HdrVideo) Chunk(file, "cICP"u8, new byte[] { 9, _transfer == Transfer.Rec2100Hlg ? (byte)18 : (byte)16, 0, 1 });
        else Chunk(file, "cICP"u8, new byte[] { 1, (byte)(_transfer == Transfer.Linear ? 8 : 1), 0, 1 });
    }

    // PNG permits one zlib stream split across consecutive IDAT chunks.
    private sealed class PngDataChunks(Stream output) : Stream
    {
        private readonly byte[] _bytes = new byte[64 * 1024];
        private int _length;

        public override void Write(ReadOnlySpan<byte> source)
        {
            while (!source.IsEmpty)
            {
                int count = Math.Min(_bytes.Length - _length, source.Length);
                source[..count].CopyTo(_bytes.AsSpan(_length));
                source = source[count..];
                _length += count;
                if (_length == _bytes.Length) Flush();
            }
        }

        public override void Flush()
        {
            if (_length == 0) return;
            Chunk(output, "IDAT"u8, _bytes.AsSpan(0, _length));
            _length = 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Flush();
            base.Dispose(disposing);
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < 256; index++)
        {
            uint value = index;
            for (int bit = 0; bit < 8; bit++) value = (value >> 1) ^ ((value & 1) != 0 ? 0xEDB88320u : 0);
            table[index] = value;
        }
        return table;
    }

    private static void Chunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> content)
    {
        Span<byte> field = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(field, content.Length);
        output.Write(field);
        output.Write(type);
        output.Write(content);
        uint crc = uint.MaxValue;
        foreach (byte value in type) crc = CrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
        foreach (byte value in content) crc = CrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
        BinaryPrimitives.WriteUInt32BigEndian(field, ~crc);
        output.Write(field);
    }
}
