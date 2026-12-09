using Godot;
using System;

public partial class CompositeWorkspacePreview : RefCounted
{
    public Resource prepare(Resource document, int maximum_axis)
        => Prepare(document, maximum_axis, draft: false);

    internal Resource Prepare(Resource document, int maximumAxis, bool draft,
        CompositeSceneRenderHost.Quality quality = CompositeSceneRenderHost.Quality.Final)
    {
        bool shareMedia = document is CompositingDocument;
        var preview = shareMedia ? CompositeWorkspaceHistory.CopyEditableState(document) : document.Duplicate(true);
        Vector2I size = document.Get("canvas_size").AsVector2I();
        using var layers = preview.Get("layers").AsGodotArray();
        for (int i = 0; !shareMedia && i < layers.Count; i++)
        {
            // Deep duplication leaves external resources shared with the authored document.
            if (layers[i].As<Resource>() is not { } layer || layer.ResourcePath.Length == 0 || layer.IsBuiltIn()) continue;
            layers[i] = (Resource)layer.Duplicate(true);
        }
        preview.Set("layers", layers);
        SetQuality(preview, draft ? CompositeSceneRenderHost.Quality.Fast : quality);
        float factor = Math.Min(1f, maximumAxis / (float)Math.Max(size.X, size.Y));
        if (factor >= 1) return preview;
        using (var processing = preview.Get("processing_settings").AsGodotDictionary())
        {
            processing["preview_raster_scale"] = factor;
            preview.Set("processing_settings", processing);
        }
        preview.Set("canvas_size", new Vector2I(Math.Max(1, Mathf.RoundToInt(size.X * factor)), Math.Max(1, Mathf.RoundToInt(size.Y * factor))));
        var canvasRasterLayers = new System.Collections.Generic.HashSet<string>();
        foreach (Variant value in layers)
        {
            var layer = value.As<Resource>(); if (layer == null) continue;
            layer.Set("position", layer.Get("position").AsVector2() * factor);
            using var settings = layer.Get("settings").AsGodotDictionary();
            int kind = layer.Get("kind").AsInt32();
            if (kind is (int)CompositeLayer.Kind.Gradient or (int)CompositeLayer.Kind.Solid or (int)CompositeLayer.Kind.Group ||
                kind == (int)CompositeLayer.Kind.Mask && (settings.ContainsKey(CompositeRoto.Property) ||
                settings.ContainsKey(CompositeSubjectMatte.CanvasMatte) || settings.ContainsKey(CompositingWorkspace.LinkedMatte) ||
                settings.GetValueOrDefault(CompositePaintedMatte.Enabled, false).AsBool()) ||
                kind is 3 or 4 && settings.TryGetValue("live_scene", out var live) && live.AsBool())
                canvasRasterLayers.Add(layer.Get("id").AsString());
            else layer.Set("scale", layer.Get("scale").AsVector2() * factor);
        }
        foreach (Variant value in preview.Get("animation").AsGodotArray())
        {
            var track = value.AsGodotDictionary();
            if (!track.TryGetValue("property", out var property) || property.AsString() is not ("position" or "scale") || !track.TryGetValue("keys", out var keys)) continue;
            if (property.AsString() == "scale" && track.TryGetValue("layer_id", out var id) && canvasRasterLayers.Contains(id.AsString())) continue;
            foreach (Variant keyValue in keys.AsGodotArray())
            {
                var key = keyValue.AsGodotDictionary();
                if (key.TryGetValue("value", out var position) && position.VariantType == Variant.Type.Vector2) key["value"] = position.AsVector2() * factor;
            }
        }
        return preview;
    }

    internal static void SetQuality(Resource snapshot, CompositeSceneRenderHost.Quality quality)
    {
        using var saved = snapshot.Get("processing_settings").AsGodotDictionary();
        using var settings = saved.Duplicate(false);
        settings["draft_temporal"] = quality == CompositeSceneRenderHost.Quality.Fast;
        settings["scene_render_quality"] = (int)quality;
        snapshot.Set("processing_settings", settings);
    }

    public Image display_preview(Image source) => DisplayPreview(source, "Clip", 0, false, false);

    internal Image DisplayColor(CompositeBuffer buffer, Resource document)
    {
        using var settings = document.Get("output_color_settings").AsGodotDictionary();
        string mode = settings.GetValueOrDefault("view_tone_map", "Clip").AsString();
        float stops = settings.GetValueOrDefault("view_exposure", 0f).AsSingle();
        return DisplayPreview(buffer.image!, mode, stops, buffer.color_space == "srgb",
            buffer.alpha_association == "premultiplied", buffer.color_space == "data");
    }

    private static Image DisplayPreview(Image source, string mode, float stops, bool srgb, bool premultiplied, bool raw = false)
    {
        using var image = source.GetFormat() == Image.Format.Rgbaf && !source.HasMipmaps() ? null : (Image)source.Duplicate();
        if (image != null)
        {
            if (image.HasMipmaps()) image.ClearMipmaps();
            image.Convert(Image.Format.Rgbaf);
        }
        var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Vector4>((image ?? source).GetData());
        float exposure = float.IsFinite(stops) ? MathF.Pow(2, Math.Clamp(stops, -12, 12)) : 1;
        byte[] output = new byte[checked(source.GetWidth() * source.GetHeight() * 4)];
        for (int i = 0; i < output.Length / 4; i++)
        {
            var rgba = pixels[i];
            float alpha = float.IsFinite(rgba.W) ? Math.Clamp(rgba.W, 0, 1) : 0;
            var rgb = new Vector3(rgba.X, rgba.Y, rgba.Z);
            if (premultiplied) rgb = alpha > 1e-6 ? rgb / alpha : Vector3.Zero;
            if (srgb) rgb = CompositeInputColor.ToLinear(rgb, CompositeInputColor.Profile.Srgb);
            if (!rgb.IsFinite()) rgb = Vector3.Zero;
            if (!raw)
            {
                rgb *= exposure;
                rgb *= CompositeOutputColor.SdrToneScale(new Color(rgb.X, rgb.Y, rgb.Z).Luminance, mode);
            }
            var color = new Color(SafeUnit(rgb.X), SafeUnit(rgb.Y), SafeUnit(rgb.Z), alpha);
            if (!raw) color = color.LinearToSrgb();
            int at = i * 4;
            output[at] = (byte)color.R8;
            output[at + 1] = (byte)color.G8;
            output[at + 2] = (byte)color.B8;
            output[at + 3] = (byte)color.A8;
        }
        return Image.CreateFromData(source.GetWidth(), source.GetHeight(), false, Image.Format.Rgba8, output);
    }

    private static float SafeUnit(float channel) => float.IsFinite(channel) ? Math.Clamp(channel, 0, 1) : 0;

    internal Image DisplayChannel(Image source, int channel) => DisplayChannel(source, channel, false, false, false);

    internal Image DisplayChannel(CompositeBuffer source, int channel) => DisplayChannel(source.image!, channel,
        source.color_space == "srgb", source.alpha_association == "premultiplied", source.color_space == "data");

    private Image DisplayChannel(Image source, int channel, bool srgb, bool premultiplied, bool raw)
    {
        using var converted = source.GetFormat() == Image.Format.Rgbaf ? null : (Image)source.Duplicate();
        converted?.Convert(Image.Format.Rgbaf);
        var values = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>((converted ?? source).GetData());
        int component = channel == 1 ? 3 : Math.Clamp(channel - 2, 0, 2);
        var visible = new byte[source.GetWidth() * source.GetHeight()];
        for (int index = 0; index < visible.Length; index++)
        {
            int offset = index * 4;
            float sample = channel == 5
                ? values[offset + 3] * (values[offset] * .2126f + values[offset + 1] * .7152f + values[offset + 2] * .0722f)
                : values[offset + component];
            if (!float.IsFinite(sample)) continue;
            if (component != 3 && channel != 5 && premultiplied)
            {
                float alpha = values[offset + 3];
                sample = float.IsFinite(alpha) && alpha > 1e-6f ? sample / alpha : 0;
            }
            if (component != 3 && channel != 5 && !raw && !srgb)
                sample = sample <= .0031308f ? sample * 12.92f : 1.055f * MathF.Pow(sample, 1f / 2.4f) - .055f;
            visible[index] = (byte)Mathf.RoundToInt(Math.Clamp(sample, 0, 1) * 255);
        }
        return Image.CreateFromData(source.GetWidth(), source.GetHeight(), false, Image.Format.L8, visible);
    }

    internal static Image DisplayScalarChannel(Image source)
    {
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(source.GetData());
        var visible = new byte[checked(source.GetWidth() * source.GetHeight())];
        for (int i = 0; i < visible.Length; i++)
        {
            float value = samples[i];
            if (float.IsFinite(value)) visible[i] = (byte)Mathf.RoundToInt(Math.Clamp(value, 0, 1) * 255);
        }
        return Image.CreateFromData(source.GetWidth(), source.GetHeight(), false, Image.Format.L8, visible);
    }

    public Image display_depth(Image source)
    {
        using var image = (Image)source.Duplicate();
        if (image.HasMipmaps()) image.ClearMipmaps();
        image.Convert(Image.Format.Rf);
        var meters = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(image.GetData());
        var visible = new byte[meters.Length];
        for (int index = 0; index < meters.Length; index++)
        {
            float depth = meters[index];
            if (float.IsFinite(depth) && depth > 0)
                visible[index] = (byte)Math.Clamp(255 / (1 + depth * .16f), 0, 255);
        }
        return Image.CreateFromData(image.GetWidth(), image.GetHeight(), false, Image.Format.L8, visible);
    }

    public Image display_normals(Image source)
    {
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(source.GetData());
        var pixels = new byte[samples.Length];
        for (int index = 0; index < samples.Length; index += 4)
        {
            if (samples[index + 3] < 0) continue;
            for (int channel = 0; channel < 3; channel++)
                pixels[index + channel] = (byte)Mathf.RoundToInt(Math.Clamp(samples[index + channel] * .5f + .5f, 0, 1) * 255);
            pixels[index + 3] = 255;
        }
        return Image.CreateFromData(source.GetWidth(), source.GetHeight(), false, Image.Format.Rgba8, pixels);
    }

    public Image display_motion(Image source)
    {
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(source.GetData());
        var pixels = new byte[samples.Length];
        for (int index = 0; index < samples.Length; index += 4)
        {
            if (samples[index + 3] <= 0) continue;
            pixels[index] = (byte)Mathf.RoundToInt(Math.Clamp(samples[index] / 32 + .5f, 0, 1) * 255);
            pixels[index + 1] = (byte)Mathf.RoundToInt(Math.Clamp(samples[index + 1] / 32 + .5f, 0, 1) * 255);
            pixels[index + 2] = 128;
            pixels[index + 3] = 255;
        }
        return Image.CreateFromData(source.GetWidth(), source.GetHeight(), false, Image.Format.Rgba8, pixels);
    }
}
