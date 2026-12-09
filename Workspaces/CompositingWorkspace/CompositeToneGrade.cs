using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

internal readonly record struct CompositeToneGrade(float InputBlack, float InputScale, float Lift,
    Vector3 Global, CompositeToneGrade.Band Shadows, CompositeToneGrade.Band Midtones, CompositeToneGrade.Band Highlights)
{
    private static readonly Vector3 Luma = new(.2126f, .7152f, .0722f);
    private static readonly string[] Regions = ["global", "shadows", "midtones", "highlights"];
    private static readonly float[] Centers = [0, .12f, .47f, .85f];

    internal readonly record struct Band(Vector3 Bias, float Center, float Width, float Falloff)
    {
        internal Vector3 At(float light)
        {
            if (Bias == Vector3.Zero) return Vector3.Zero;
            float distance = Math.Abs(light - Center);
            return Bias * (distance <= Width ? 1 : 1 - Mathf.SmoothStep(Width, Width + Falloff, distance));
        }
    }

    internal bool HasBias => Global != Vector3.Zero || Shadows.Bias != Vector3.Zero || Midtones.Bias != Vector3.Zero ||
        Highlights.Bias != Vector3.Zero;

    internal Vector3 Bias(float light) => Global + Shadows.At(light) + Midtones.At(light) + Highlights.At(light);

    internal static CompositeToneGrade Read(Settings values)
    {
        float ReadFloat(string key, float fallback, float min, float max)
        {
            float number = values.GetValueOrDefault(key, fallback).AsSingle();
            return float.IsFinite(number) ? Math.Clamp(number, min, max) : fallback;
        }
        float black = ReadFloat("input_black", 0, -2, 2), white = ReadFloat("input_white", 1, .001f, 16);
        if (white - black <= .001f) { black = 0; white = 1; }
        float gain = ReadFloat("tone_gain", 1, 0, 8);
        float lift = ReadFloat("tone_lift", 0, -2, 2);
        float balance = ReadFloat("tone_balance", 0, -.5f, .5f);

        Vector3 Tint(int region)
        {
            string prefix = "tone_" + Regions[region];
            float strength = ReadFloat(prefix + "_strength", 0, 0, 2);
            if (strength <= 0) return Vector3.Zero;
            var color = values.GetValueOrDefault(prefix + "_color", Colors.White).AsColor().SrgbToLinear();
            var rgb = new Vector3(color.R, color.G, color.B);
            if (!rgb.IsFinite() || rgb.X == rgb.Y && rgb.X == rgb.Z) return Vector3.Zero;
            return (rgb - Vector3.One * rgb.Dot(Luma)) * (.35f * strength);
        }

        Band Region(int region)
        {
            string prefix = "tone_" + Regions[region];
            float center = Math.Clamp(ReadFloat(prefix + "_center", Centers[region], 0, 1) + balance, 0, 1);
            return new Band(Tint(region), center, ReadFloat(prefix + "_width", .14f, 0, 1),
                ReadFloat(prefix + "_falloff", .22f, .001f, 1));
        }
        return new CompositeToneGrade(black, gain / (white - black), lift, Tint(0), Region(1), Region(2), Region(3));
    }

    internal static void Controls(Control parent, Control workspace,
        Action<Control, string, string, double, double, double, double> number,
        Action<Control, string, string, Color> wheel)
    {
        var fold = new FoldableContainer { Title = "Tonal Controls",
            Folded = workspace.GetMeta("composite_tone_folded", true).AsBool() };
        parent.AddChild(fold);
        fold.FoldingChanged += folded => workspace.SetMeta("composite_tone_folded", folded);
        var fields = new VBoxContainer();
        fold.AddChild(fields);
        number(fields, "Black level", "input_black", 0, -2, 2, .001);
        number(fields, "White level", "input_white", 1, .001, 16, .001);
        number(fields, "Lift", "tone_lift", 0, -2, 2, .005);
        number(fields, "Gain", "tone_gain", 1, 0, 8, .005);
        number(fields, "Tonal balance", "tone_balance", 0, -.5, .5, .005);

        var selector = new OptionButton { FitToLongestItem = false };
        foreach (string name in new[] { "Global", "Shadows", "Midtones", "Highlights" }) selector.AddItem(name);
        int selected = Math.Clamp(workspace.GetMeta("composite_tone_region", 0).AsInt32(), 0, Regions.Length - 1);
        selector.Select(selected);
        fields.AddChild(selector);
        var panels = new VBoxContainer[Regions.Length];
        selector.ItemSelected += index =>
        {
            workspace.SetMeta("composite_tone_region", (int)index);
            for (int i = 0; i < panels.Length; i++) panels[i].Visible = i == index;
        };
        for (int region = 0; region < Regions.Length; region++)
        {
            string prefix = "tone_" + Regions[region];
            var regionFields = panels[region] = new VBoxContainer { Visible = region == selected };
            fields.AddChild(regionFields);
            wheel(regionFields, "Color bias", prefix + "_color", Colors.White);
            number(regionFields, "Intensity", prefix + "_strength", 0, 0, 2, .005);
            if (region == 0) continue;
            number(regionFields, "Luminance center", prefix + "_center", Centers[region], 0, 1, .005);
            number(regionFields, "Half-width", prefix + "_width", .14, 0, 1, .005);
            number(regionFields, "Falloff", prefix + "_falloff", .22, .001, 1, .005);
        }
    }
}
