using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Buffers.Binary;
using System.Text;
using Settings = Godot.Collections.Dictionary;
using FileAccess = Godot.FileAccess;

public partial class FileOperationsNative
{
    private static Texture2D Icon(string name) => GD.Load<Texture2D>("res://resources/Images/ActorIcons/" + name + ".svg");
    private static Texture2D DefaultIcon => GD.Load<Texture2D>("uid://mwmlqweqemfk");
    private sealed record DepthPreview(long Modification, long Length, Vector2I Size, byte[] Pixels)
    {
        internal Texture2D Texture()
        {
            using var image = Image.CreateFromData(Size.X, Size.Y, false, Image.Format.Rgba8, Pixels);
            return ImageTexture.CreateFromImage(image);
        }
    }

    private static readonly Dictionary<string, DepthPreview> DepthPreviews = new(StringComparer.Ordinal);

    private static FileInfo? DepthFile(string path)
    {
        try
        {
            var file = new FileInfo(ProjectSettings.GlobalizePath(path));
            return file.Exists ? file : null;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static DepthPreview? CachedDepth(string path)
    {
        if (DepthFile(path) is not { } file) return null;
        lock (DepthPreviews)
        {
            if (!DepthPreviews.TryGetValue(file.FullName, out var preview)) return null;
            if (file.LastWriteTimeUtc.Ticks == preview.Modification && file.Length == preview.Length) return preview;
            DepthPreviews.Remove(file.FullName);
            return null;
        }
    }

    private static DepthPreview? RememberDepth(string path, KiwiFootageDepthMap asset)
    {
        if (DepthFile(path) is not { } file) return null;
        using var calculated = DepthThumbnail(asset);
        if (calculated == null) return null;
        var preview = new DepthPreview(file.LastWriteTimeUtc.Ticks, file.Length, calculated.GetSize(), calculated.GetData());
        lock (DepthPreviews)
        {
            if (DepthPreviews.Count >= 96) DepthPreviews.Remove(DepthPreviews.Keys.First());
            DepthPreviews[file.FullName] = preview;
        }
        return preview;
    }

    internal static void UpdateDepthThumbnail(string path, KiwiFootageDepthMap asset) => RememberDepth(path, asset);

    private static Image? DepthThumbnail(KiwiFootageDepthMap asset)
    {
        if (!asset.IsUsable || asset.Samples is not { } image) return null;
        float factor = Math.Min(1, 144f / Math.Max(image.GetWidth(), image.GetHeight()));
        int width = Math.Max(1, Mathf.RoundToInt(image.GetWidth() * factor));
        int height = Math.Max(1, Mathf.RoundToInt(image.GetHeight() * factor));
        var values = new float[width * height];
        int sourceWidth = image.GetWidth(), sourceHeight = image.GetHeight();
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
            values[y * width + x] = image.GetPixel(x * sourceWidth / width, y * sourceHeight / height).R;
        float near = float.PositiveInfinity, far = 0;
        foreach (float value in values)
        {
            if (!float.IsFinite(value) || value <= 0) continue;
            near = Math.Min(near, value);
            far = Math.Max(far, value);
        }
        var preview = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
        var low = new Color("#263459");
        var high = asset.SourceMethod == KiwiFootageDepthMap.Method.Monocular ? new Color("#eeab75") : new Color("#73dfcd");
        for (int i = 0; i < values.Length; i++)
        {
            float value = values[i];
            var color = !float.IsFinite(value) || value <= 0 ? new Color("#121b26") :
                low.Lerp(high, far > near ? 1 - Mathf.Clamp((value - near) / (far - near), 0, 1) : .55f);
            preview.SetPixel(i % width, i / width, color);
        }
        return preview;
    }
    public Godot.Collections.Array file_type_to_extension(int type)
    {
        var map = FileOperations.ExtensionTable;
        return map.TryGetValue(type, out var value) ? value.AsGodotArray() : new Godot.Collections.Array();
    }
    public int get_type_of_file(string path)
    {
        string extension = path.GetExtension().ToLowerInvariant();
        if (extension == "") return 0;
        if (extension == "tres" && get_tres_type(path) == "ActorSceneData")
            return FileOperations.scene_file_type();
        if (extension is "tres" or "res")
        {
            if (CachedDepth(path) != null) return 0;
            var resource = ResourceLoader.Load(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            if (resource is KiwiFootageDepthMap depth)
            {
                RememberDepth(path, depth);
                return 0;
            }
            if (ActorDataOperations.ScriptIs(resource, "res://scripts/actors/core/actor_scene_data.gd")) return 10;
            if (ActorDataOperations.ScriptIs(resource, "res://scripts/actors/core/actor_object_data.gd"))
            {
                string type = resource!.Get("type_id").AsString();
                if (type == "environment") return 7;
                if (type is "image" or "noise_image") return 1;
            }
            return resource switch { Godot.Environment => 7, Mesh => 4, PackedScene => 3, AudioStream => 2, Texture2D => 1, StandardMaterial3D => 8, _ => 0 };
        }
        var map = FileOperations.ExtensionTable;
        foreach (var key in map.Keys) if (map[key].AsGodotArray().Contains(extension)) return key.AsInt32();
        return 0;
    }
    private static bool Is(Resource? resource, string path) => ActorDataOperations.ScriptIs(resource, path);
    private static Settings Texture(Texture2D? texture) => new() { ["texture"] = texture == null ? default(Variant) : Variant.From(texture) };
    private static Settings Render(string kind, Resource resource) => new() { ["render"] = kind, ["resource"] = resource };

    // Workspace saves place their rendered PNG in the root resource. Read it
    // without instantiating every mesh, material and C# subresource in the file.
    private static bool TryEmbeddedPreview(string path, out Texture2D? texture)
    {
        texture = null;
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
        if (file == null) return false;
        const ulong scanLimit = 1024 * 1024;
        ulong length = file.GetLength();
        ulong count = Math.Min(length, scanLimit);
        file.Seek(length - count);
        string tail = Encoding.UTF8.GetString(file.GetBuffer((long)count));
        int root = tail.LastIndexOf("\n[resource]", StringComparison.Ordinal);
        if (root < 0) return false;

        const string prefix = "\npreview_png = PackedByteArray(\"";
        int start = tail.IndexOf(prefix, root, StringComparison.Ordinal);
        if (start < 0)
            return tail.IndexOf("\npreview = ", root, StringComparison.Ordinal) < 0
                && tail.IndexOf("\npreview_png = ", root, StringComparison.Ordinal) < 0;
        start += prefix.Length;
        int end = tail.IndexOf("\")", start, StringComparison.Ordinal);
        if (end <= start) return false;

        byte[] bytes;
        try { bytes = Convert.FromBase64String(tail[start..end]); }
        catch (FormatException) { return false; }
        if (bytes.Length < 24 || !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            return false;
        uint width = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16, 4));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20, 4));
        if (width == 0 || height == 0 || width > 2048 || height > 2048)
            return false;
        using var image = new Image();
        if (image.LoadPngFromBuffer(bytes) != Error.Ok) return false;
        texture = ImageTexture.CreateFromImage(image);
        return true;
    }
    private static bool RendererAvailable
    {
        get
        {
            return GodotObject.IsInstanceValid(ThumbnailRenderer.Instance);
        }
    }
    private static Texture2D ImageDocumentThumbnail(Texture2D preview)
    {
        using var result = Image.CreateEmpty(192, 144, false, Image.Format.Rgba8);
        result.Fill(Colors.Transparent);
        result.FillRect(new Rect2I(16, 4, 170, 126), new Color("385b62"));
        result.FillRect(new Rect2I(8, 10, 170, 126), new Color("508f89"));
        result.FillRect(new Rect2I(0, 18, 170, 126), new Color("152735"));
        using var image = (Image)preview.GetImage().Duplicate();
        if (image.IsEmpty()) return ImageTexture.CreateFromImage(result);
        float factor = Math.Min(158f / image.GetWidth(), 100f / image.GetHeight());
        image.Resize(Math.Max(1, Mathf.RoundToInt(image.GetWidth() * factor)), Math.Max(1, Mathf.RoundToInt(image.GetHeight() * factor)), Image.Interpolation.Lanczos);
        result.BlendRect(image, new Rect2I(Vector2I.Zero, image.GetSize()), new Vector2I(6 + (158 - image.GetWidth()) / 2, 24 + (100 - image.GetHeight()) / 2));
        for (int line = 0; line < 3; line++) result.FillRect(new Rect2I(10 + line * 5, 128 + line * 3, 18, 2), new Color("75e2c4"));
        return ImageTexture.CreateFromImage(result);
    }
    private static Texture2D EnvironmentDocumentThumbnail(Texture2D preview)
    {
        using var result = Image.CreateEmpty(192, 144, false, Image.Format.Rgba8);
        result.Fill(new Color("23594b"));
        using var image = (Image)preview.GetImage().Duplicate();
        if (!image.IsEmpty())
        {
            image.Convert(Image.Format.Rgba8); image.Resize(180, 116, Image.Interpolation.Lanczos);
            result.BlendRect(image, new Rect2I(Vector2I.Zero, image.GetSize()), new Vector2I(6, 6));
        }
        result.FillRect(new Rect2I(6, 128, 54, 4), new Color("7fe4c3"));
        result.FillRect(new Rect2I(66, 128, 24, 4), new Color("a8d5e5"));
        return ImageTexture.CreateFromImage(result);
    }
    private static Variant Value(Resource resource, string key, Variant fallback = default) => resource.Call("get_value", new StringName(key), fallback);
    private readonly ActorImageGeneratorOperations _images = new();
    private StandardMaterial3D PreviewMaterial(Resource resource)
    {
        var tint = Value(resource, "tint", Colors.White).AsColor();
        tint.A *= Value(resource, "opacity", 1.0).AsSingle();
        var result = new StandardMaterial3D
        {
            AlbedoColor = tint, Roughness = Value(resource, "roughness", 1.0).AsSingle(),
            Metallic = Value(resource, "metallic", 0.0).AsSingle(), MetallicSpecular = Value(resource, "specular", 0.5).AsSingle(),
            EmissionEnabled = Value(resource, "emission_enabled", false).AsBool(), Emission = Value(resource, "emission_color", Colors.Black).AsColor(),
            EmissionEnergyMultiplier = Value(resource, "emission_energy", 1.0).AsSingle()
        };
        var reference = Value(resource, "albedo_map");
        if (reference.VariantType == Variant.Type.Object && reference.AsGodotObject() is Resource slot)
        {
            Resource? image = null;
            if (slot.Get("source").AsInt32() == 1)
            {
                string path = slot.Get("asset_id").AsString();
                if (path != "") image = ResourceLoader.Load(path, "", ResourceLoader.CacheMode.Ignore);
            }
            else if (slot.Get("embedded").VariantType == Variant.Type.Object) image = slot.Get("embedded").As<Resource>();
            if (!ActorDataOperations.ScriptIs(image,"res://scripts/actors/core/actor_object_data.gd") || image!.Get("type_id").AsString() != slot.Get("object_type").AsString()) image = null;
            result.AlbedoTexture = _images.texture_for_object(image);
        }
        return result;
    }
    public Settings thumbnail_plan(string path)
    {
        if (!path_exists(path)) return Texture(null);
        string extension = path.GetExtension().ToLowerInvariant();
        if (extension == "gdshader") return Texture(Icon("Shader"));
        if (extension == "tres")
        {
            string type = get_tres_type(path);
            if (type == "ActorSceneData") return Texture(Icon("Scene"));
            if (type is "KiwiModelDocument" or "KiwiEnvironmentDocument" or "KiwiTransformationImage2D"
                && TryEmbeddedPreview(path, out var preview))
            {
                return type switch
                {
                    "KiwiEnvironmentDocument" => Texture(preview == null ? Icon("WorldEnvironment") : EnvironmentDocumentThumbnail(preview)),
                    "KiwiTransformationImage2D" => Texture(preview ?? Icon("Transformation2D")),
                    _ => Texture(preview ?? Icon("BasicMesh"))
                };
            }
        }
        if (extension is "tres" or "res")
        {
            if (CachedDepth(path) is { } cached) return Texture(cached.Texture());
            var resource = ResourceLoader.Load(path, "", ResourceLoader.CacheMode.Ignore);
            if (resource is KiwiFootageDepthMap depth)
                return Texture(RememberDepth(path, depth)?.Texture() ?? DefaultIcon);
            if (resource is KiwiSpriteSheet { IsUsable: true } sheet)
                return Texture(new AtlasTexture { Atlas = sheet.Atlas, Region = (Rect2)sheet.Region(0), FilterClip = true });
            if (resource is ParticleEmitterPreset preset)
                return Texture(Icon(preset.canvas_space ? "Particles2D" : "Particles3D"));
            if (resource is ParticleEventGraphAsset)
                return Texture(Icon("Particles3D"));
            if (Is(resource, "res://Workspaces/ModelWorkspace/growth/growth_style.gd") || Is(resource, "res://Workspaces/ModelWorkspace/growth/growth_material.gd")) return Texture(resource!.Call("thumbnail").As<Texture2D>());
            if (Is(resource, "res://Workspaces/TransformationWorkspace/transformation_document.gd")) return Texture(resource!.Call("thumbnail").As<Texture2D>() ?? Icon("Transformation2D"));
            if (Is(resource, "res://Workspaces/EnvironmentWorkspace/environment_document.gd"))
            {
                var preview = resource!.Call("thumbnail").As<Texture2D>();
                return Texture(preview == null ? Icon("WorldEnvironment") : EnvironmentDocumentThumbnail(preview));
            }
            if (Is(resource, "res://Workspaces/ModelWorkspace/model_document.gd")) return Texture(resource!.Call("thumbnail").As<Texture2D>() ?? Icon("BasicMesh"));
            if (resource is RigPreset || Is(resource, "res://Workspaces/ModelWorkspace/rig/rig_preset.gd")) return Texture(Icon("SkeletonRig"));
            if (Is(resource, "res://Workspaces/ImageWorkspace/image_pattern_preset.gd")) return Texture(resource!.Get("texture").As<Texture2D>() ?? DefaultIcon);
            if (Is(resource, "res://Workspaces/ImageWorkspace/image_document.gd"))
            {
                var preview = resource!.Get("preview").As<Texture2D>();
                return Texture(preview == null ? Icon("Image2D") : ImageDocumentThumbnail(preview));
            }
            if (Is(resource, "res://scripts/actors/core/actor_scene_data.gd")) return Texture(Icon("Scene"));
            if (Is(resource, "res://scripts/actors/core/actor_object_data.gd"))
            {
                string type = resource!.Get("type_id").AsString();
                if (type == "text_settings") return RendererAvailable ? Render("text_settings", resource) : Texture(Icon("TextSettings"));
                if (type == "environment") return RendererAvailable ? Render("actor_environment", resource) : Texture(DefaultIcon);
                if (type is "image" or "noise_image") return Texture(_images.texture_for_object(resource));
                if (type == "material" && RendererAvailable) return Render("material", PreviewMaterial(resource));
            }
            if (resource is Godot.Environment) return RendererAvailable ? Render("environment", resource) : Texture(DefaultIcon);
            if (resource is Texture2D texture) return Texture(texture);
            if (resource is StandardMaterial3D)
                return RendererAvailable ? Render("material", resource) : Texture(DefaultIcon);
            if (resource is Mesh or PackedScene) return Texture(GD.Load<Texture2D>("uid://bw47linn7yref"));
            if (resource is AudioStream) return Texture(GD.Load<Texture2D>("uid://dcqki3r6v5dxo"));
            return Texture(DefaultIcon);
        }
        if (DirAccess.DirExistsAbsolute(path)) return Texture(GD.Load<Texture2D>("uid://h5xgw3ns54ys"));
        switch (get_type_of_file(path))
        {
            case 1: return Texture(load_image(path));
            case 2: return Texture(GD.Load<Texture2D>("uid://dcqki3r6v5dxo"));
            case 9: return new Settings { ["video"] = path };
            case 3: case 4: return Texture(GD.Load<Texture2D>("uid://bw47linn7yref"));
            case 7: case 8:
                if (RendererAvailable) return Render(get_type_of_file(path) == 7 ? "environment" : "material", ResourceLoader.Load(path));
                break;
        }
        return Texture(DefaultIcon);
    }
}
