using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

internal readonly record struct CompositeGradeRange(int Mode, float Center, float Width, float Falloff, float Strength, bool Invert)
{
    private readonly record struct RangeFields(string Prefix, float Center, float Width, float Falloff, float Maximum);
    private static readonly RangeFields[] Fields =
    {
        new("", 0, 0, 0, 0),
        new("hue", 120, 30, 15, 360),
        new("sat", .5f, .2f, .1f, 1),
        new("luma", .5f, .2f, .1f, 1)
    };

    internal static CompositeGradeRange Read(Settings settings)
    {
        int mode = Math.Clamp(settings.GetValueOrDefault("grade_range", 0).AsInt32(), 0, 3);
        if (mode == 0) return default;
        var field = Fields[mode];
        float ReadNumber(string key, float fallback, float max)
        {
            float value = settings.GetValueOrDefault(key, fallback).AsSingle();
            return float.IsFinite(value) ? Math.Clamp(value, 0, max) : fallback;
        }
        return new CompositeGradeRange(mode, ReadNumber(field.Prefix + "_center", field.Center, field.Maximum),
            ReadNumber(field.Prefix + "_width", field.Width, mode == 1 ? 180 : 1),
            ReadNumber(field.Prefix + "_feather", field.Falloff, mode == 1 ? 180 : 1),
            ReadNumber("grade_range_strength", 1, 1), settings.GetValueOrDefault("grade_range_invert", false).AsBool());
    }

    internal float Coverage(float r, float g, float b)
    {
        if (Mode == 0) return 1;
        if (Strength <= 0) return 0;
        float distance;
        float chroma = 1;
        if (Mode == 3)
        {
            distance = Math.Abs(Math.Clamp(r * .2126f + g * .7152f + b * .0722f, 0, 1) - Center);
        }
        else
        {
            r = Math.Max(0, r);
            g = Math.Max(0, g);
            b = Math.Max(0, b);
            float maximum = Math.Max(r, Math.Max(g, b)), minimum = Math.Min(r, Math.Min(g, b));
            float spread = maximum - minimum;
            float saturation = maximum <= .000001f ? 0 : spread / maximum;
            if (Mode == 2)
            {
                distance = Math.Abs(saturation - Center);
            }
            else
            {
                chroma = Mathf.SmoothStep(.001f, .04f, saturation);
                if (chroma == 0) return Invert ? Strength : 0;
                float hue = 60 * (maximum == r ? (g - b) / spread : maximum == g ? 2 + (b - r) / spread : 4 + (r - g) / spread);
                if (hue < 0) hue += 360;
                distance = Math.Abs(hue - Center);
                distance = Math.Min(distance, 360 - distance);
            }
        }
        if (!float.IsFinite(distance)) return 0;
        float weight = distance <= Width ? chroma
            : Falloff > 0 ? chroma * (1 - Mathf.SmoothStep(Width, Width + Falloff, distance)) : 0;
        return (Invert ? 1 - weight : weight) * Strength;
    }

    internal static void Controls(Control parent, Func<string, Variant, Variant> read, Action<string, Variant> write,
        Action<string, string, double, double, double, double> number)
    {
        int mode = Math.Clamp(read("grade_range", 0).AsInt32(), 0, 3);
        var row = new HBoxContainer();
        parent.AddChild(row);
        row.AddChild(new Label { Text = "Limit grade to", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var choice = new OptionButton();
        row.AddChild(choice);
        foreach (string name in new[] { "Whole image", "Hue range", "Saturation range", "Luminance range" })
            choice.AddItem(name);
        choice.Select(mode);
        choice.ItemSelected += item => write("grade_range", (int)item);
        if (mode == 0) return;

        var field = Fields[mode];
        double step = mode == 1 ? 1 : .01;
        number(mode == 1 ? "Hue center (°)" : "Range center", field.Prefix + "_center", field.Center, 0, field.Maximum, step);
        number(mode == 1 ? "Hue half-width (°)" : "Range half-width", field.Prefix + "_width", field.Width, 0, mode == 1 ? 180 : 1, step);
        number(mode == 1 ? "Hue falloff (°)" : "Range falloff", field.Prefix + "_feather", field.Falloff, 0, mode == 1 ? 180 : 1, step);
        number("Range strength", "grade_range_strength", 1, 0, 1, .01);
        var invert = new CheckButton { Text = "Invert range", ButtonPressed = read("grade_range_invert", false).AsBool() };
        parent.AddChild(invert);
        invert.Toggled += value => write("grade_range_invert", value);
    }
}
