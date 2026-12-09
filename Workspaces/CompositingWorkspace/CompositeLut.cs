using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Godot;
using Settings = Godot.Collections.Dictionary;

internal sealed class CompositeLut
{
    private readonly Vector3[] _values;
    private readonly int _size;
    private readonly bool _cube;
    private readonly Vector3 _min;
    private readonly Vector3 _max;

    private CompositeLut(Vector3[] values, int size, bool cube, Vector3 min, Vector3 max)
    { _values = values; _size = size; _cube = cube; _min = min; _max = max; }

    internal static Settings Import(TextReader file, string label)
    {
        int dimension = 0, size = 0, expected = 0;
        Vector3 min = Vector3.Zero, max = Vector3.One;
        var values = new List<Vector3>();
        string? line;
        int row = 0;
        FormatException Invalid() => new($"Invalid .cube entry on line {row}.");
        while ((line = file.ReadLine()) != null)
        {
            row++;
            int comment = line.IndexOf('#');
            if (comment >= 0) line = line[..comment];
            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0 || tokens[0].Equals("TITLE", StringComparison.OrdinalIgnoreCase)) continue;
            string key = tokens[0].ToUpperInvariant();
            switch (key)
            {
                case "LUT_1D_SIZE": case "LUT_3D_SIZE":
                    dimension = key == "LUT_3D_SIZE" ? 3 : 1;
                    if (expected != 0 || tokens.Length != 2 ||
                        !int.TryParse(tokens[1], CultureInfo.InvariantCulture, out size) ||
                        size < 2 || size > (dimension == 3 ? 65 : 65536)) throw Invalid();
                    expected = dimension == 3 ? size * size * size : size;
                    values.Capacity = expected;
                    break;
                case "DOMAIN_MIN": case "DOMAIN_MAX":
                    if (tokens.Length != 4 || values.Count > 0 || !ReadVector(tokens, 1, out var domain)) throw Invalid();
                    if (key == "DOMAIN_MIN") min = domain; else max = domain;
                    break;
                default:
                    if (tokens.Length != 3 || values.Count >= expected || !ReadVector(tokens, 0, out var color)) throw Invalid();
                    values.Add(color);
                    break;
            }
        }
        if (expected == 0 || expected != values.Count || min.X >= max.X || min.Y >= max.Y || min.Z >= max.Z)
            throw new FormatException("The LUT table or input domain is incomplete.");
        return new Settings
        {
            ["name"] = label, ["size"] = size, ["cube"] = dimension == 3,
            ["domain_min"] = min, ["domain_max"] = max, ["values"] = values.ToArray()
        };
    }

    private static bool ReadVector(string[] parts, int start, out Vector3 value)
    {
        value = default;
        for (int i = 0; i < 3; i++)
        {
            if (!float.TryParse(parts[start + i], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) || !float.IsFinite(f)) return false;
            value[i] = f;
        }
        return true;
    }

    internal static CompositeLut? Load(Settings data)
    {
        int n = data.GetValueOrDefault("size", 0).AsInt32();
        bool cube = data.GetValueOrDefault("cube", true).AsBool();
        if (n < 2 || n > (cube ? 65 : 65536)) return null;
        var min = data.GetValueOrDefault("domain_min", Vector3.Zero).AsVector3();
        var max = data.GetValueOrDefault("domain_max", Vector3.One).AsVector3();
        var values = data.GetValueOrDefault("values", Array.Empty<Vector3>()).AsVector3Array();
        var span = max - min;
        return values.Length == (cube ? n * n * n : n) && min.IsFinite() && max.IsFinite() &&
            span.IsFinite() && span.X > 0 && span.Y > 0 && span.Z > 0 &&
            !Array.Exists(values, value => !value.IsFinite()) ? new CompositeLut(values, n, cube, min, max) : null;
    }

    internal Vector3 Map(Vector3 input)
    {
        var p = ((input - _min) / (_max - _min)).Clamp(Vector3.Zero, Vector3.One) * (_size - 1);
        int x = Math.Clamp((int)p.X, 0, _size - 2);
        int y = Math.Clamp((int)p.Y, 0, _size - 2);
        int z = Math.Clamp((int)p.Z, 0, _size - 2);
        var f = p - new Vector3(x, y, z);
        if (!_cube)
            return new Vector3(Mathf.Lerp(_values[x].X, _values[x + 1].X, f.X),
                Mathf.Lerp(_values[y].Y, _values[y + 1].Y, f.Y), Mathf.Lerp(_values[z].Z, _values[z + 1].Z, f.Z));
        int area = _size * _size, offset = z * area + y * _size + x;
        Vector3 Slice(int start) => _values[start].Lerp(_values[start + 1], f.X)
            .Lerp(_values[start + _size].Lerp(_values[start + _size + 1], f.X), f.Y);
        return Slice(offset).Lerp(Slice(offset + area), f.Z);
    }

    internal Vector3 ApplyLinear(Vector3 original, Vector3 encoded, bool srgb)
    {
        var corrected = Map(encoded);
        if (srgb)
        {
            var linear = new Color(corrected.X, corrected.Y, corrected.Z).SrgbToLinear();
            corrected = new Vector3(linear.R, linear.G, linear.B);
        }
        return corrected.IsFinite() ? corrected : original;
    }
}

public partial class CompositingEvaluator
{
    internal CompositeBuffer? ApplyLuts(CompositeBuffer source, Settings settings)
    {
        if (source.image is not { } input || input.IsEmpty() || !Value(settings, "enabled", true).AsBool()) return source;
        float strength = Value(settings, "strength", 1f).AsSingle();
        float blend = Value(settings, "lut_mix", .5f).AsSingle();
        if (!float.IsFinite(strength) || !float.IsFinite(blend)) return Fail("Color LUT strength and blend must be finite.");
        strength = Coverage(strength);
        if (strength <= 0) return source;
        string invalid = "";
        CompositeLut? Read(string key, string slot)
        {
            var value = Value(settings, key);
            if (value.VariantType == Variant.Type.Nil) return null;
            if (value.VariantType != Variant.Type.Dictionary)
            {
                invalid = $"The {slot} color LUT is invalid.";
                return null;
            }
            using var table = value.AsGodotDictionary();
            if (table.Count == 0) return null;
            var lut = CompositeLut.Load(table);
            if (lut == null)
            {
                string name = table.GetValueOrDefault("name", slot).AsString();
                invalid = $"Color LUT “{name}” has invalid samples or an invalid input range.";
            }
            return lut;
        }

        var primary = Read("lut", "primary");
        if (invalid.Length > 0) return Fail(invalid);
        float mix = Coverage(blend);
        var secondary = primary == null || mix > 0 ? Read("lut_b", "secondary") : null;
        if (invalid.Length > 0) return Fail(invalid);
        if (primary == null || mix >= 1 && secondary != null)
        {
            primary = secondary;
            secondary = null;
        }
        if (primary == null) return source;
        if (source.color_space == "data") return Fail("Color LUT needs a color image.");
        if (secondary == null) mix = 0;
        bool encodedInput = Value(settings, "srgb", true).AsBool();
        bool sourceSrgb = source.color_space == "srgb", premultiplied = source.alpha_association == "premultiplied";
        var bytes = TemporalPixels(input);
        var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Vector4>(bytes);
        for (int i = 0; i < pixels.Length; i++)
        {
            var pixel = StraightLinear(pixels[i], sourceSrgb, premultiplied);
            var original = new Vector3(pixel.X, pixel.Y, pixel.Z);
            if (!original.IsFinite()) { pixels[i] = pixel; continue; }
            var encoded = original;
            if (encodedInput)
            {
                var color = new Color(original.X, original.Y, original.Z).LinearToSrgb();
                encoded = new Vector3(color.R, color.G, color.B);
            }
            if (!encoded.IsFinite()) { pixels[i] = pixel; continue; }
            var graded = primary.ApplyLinear(original, encoded, encodedInput);
            if (mix > 0) graded = graded.Lerp(secondary!.ApplyLinear(original, encoded, encodedInput), mix);
            var result = original.Lerp(graded, strength);
            pixels[i] = new Vector4(result.X, result.Y, result.Z, pixel.W);
        }
        var output = ChannelResult(source, input.GetSize(), bytes, "RGBA");
        output.source_identity = "lut:" + source.source_identity;
        return output;
    }
}
