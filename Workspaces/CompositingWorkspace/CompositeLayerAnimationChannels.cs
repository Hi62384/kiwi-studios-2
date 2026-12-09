using Godot;
using System;

internal static class CompositeLayerAnimationChannels
{
    internal readonly record struct Channel(string Key, string Label, Variant Default);
    internal const string SettingPrefix = "settings/";

    private static readonly Channel[] Transform =
    [
        new("position", "Position", Vector2.Zero), new("rotation", "Rotation", 0d),
        new("scale", "Scale", Vector2.One), new("anchor", "Anchor", new Vector2(.5f, .5f)),
        new("opacity", "Opacity", 1d)
    ];

    private static readonly Channel[] Gradient =
    [
        .. Transform, new(SettingPrefix + "color_a", "Start Color", new Color(.12f, .12f, .12f)),
        new(SettingPrefix + "color_b", "End Color", new Color(.65f, .65f, .65f)),
        new(SettingPrefix + "angle", "Gradient Angle", 0d)
    ];

    private static readonly Channel[] Adjustments =
    [
        .. Transform, new(SettingPrefix + "exposure", "Exposure", 0d),
        new(SettingPrefix + "brightness", "Brightness", 0d), new(SettingPrefix + "contrast", "Contrast", 1d),
        new(SettingPrefix + "saturation", "Saturation", 1d), new(SettingPrefix + "temperature", "Temperature", 0d),
        new(SettingPrefix + "tint", "Tint", 0d), new(SettingPrefix + "contrast_pivot", "Contrast Pivot", .18d),
        new(SettingPrefix + "hue_rotation", "Hue Rotation", 0d), new(SettingPrefix + "vibrance", "Vibrance", 0d),
        new(SettingPrefix + "gamma", "Gamma", 1d), new(SettingPrefix + "luminance", "Luminance Offset", 0d),
        new(SettingPrefix + "white_reference", "Neutral Reference", Colors.White),
        new(SettingPrefix + "white_amount", "White Balance Mix", 1d)
    ];

    internal static Channel[] For(Resource layer) => (CompositeLayer.Kind)layer.Get("kind").AsInt32() switch
    {
        CompositeLayer.Kind.Gradient => Gradient,
        CompositeLayer.Kind.Adjustment => Adjustments,
        _ => Transform
    };

    internal static bool Supports(Resource layer, string key) => Array.Exists(For(layer), channel => channel.Key == key) ||
        layer.Get("kind").AsInt32() == (int)CompositeLayer.Kind.LinkedComposition && CompositeInstanceParameters.IsTrack(key);

    internal static Variant Read(Resource layer, Channel channel)
    {
        if (CompositeInstanceParameters.IsTrack(channel.Key))
        {
            using var options = layer.Get("settings").AsGodotDictionary();
            var raw = options.GetValueOrDefault(CompositeInstanceParameters.ValuesKey, default(Variant));
            if (raw.VariantType != Variant.Type.Dictionary) return channel.Default;
            using var values = raw.AsGodotDictionary();
            return values.GetValueOrDefault(channel.Key[CompositeInstanceParameters.TrackPrefix.Length..], channel.Default);
        }
        if (!channel.Key.StartsWith(SettingPrefix, StringComparison.Ordinal)) return layer.Get(channel.Key);
        using var settings = layer.Get("settings").AsGodotDictionary();
        return settings.GetValueOrDefault(channel.Key[SettingPrefix.Length..], channel.Default);
    }
}
