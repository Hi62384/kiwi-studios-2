using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class ClipboardSnapshotOperations
{
    private Variant FailedValue(RefCounted owner, string message) { Fail(owner, message); return default; }
    private static bool HasAssetScheme(string path) => ProjectAssetReference.IsProjectRelative(path) ||
        path.StartsWith("uid://", StringComparison.Ordinal);

    private static string ResolveAssetReference(string path)
    {
        if (path.StartsWith("uid://", StringComparison.Ordinal))
        {
            long id = ResourceUid.TextToId(path);
            return ResourceUid.HasId(id) ? ResourceUid.GetIdPath(id) : "";
        }
        return ProjectAssetReference.IsProjectRelative(path)
            ? ProjectAssetReference.Rebase(path, ProjectAssetReference.Root()) : path;
    }

    private void CloneSceneCompositionLinks(RefCounted owner, ActorSceneData source, ActorSceneData target)
    {
        using var overrides = new Settings();
        var links = new System.Collections.Generic.List<string>(source.linked_compositions.Length);
        foreach (string original in source.linked_compositions)
        {
            if (original.Length == 0) continue;
            string link = clone_value(owner, original, "linked_compositions").AsString();
            if (ErrorText(owner).Length > 0) return;
            links.Add(link);
            if (source.composition_overrides.TryGetValue(original, out var controls) && controls.VariantType == Variant.Type.Dictionary)
            {
                using var values = controls.AsGodotDictionary();
                using var copy = values.Duplicate(true);
                overrides[link] = copy;
            }
        }
        target.linked_compositions = links.ToArray();
        target.composition_overrides = overrides.Duplicate(false);
    }

    public Variant clone_value(RefCounted owner, Variant value, string field)
    {
        if (ErrorText(owner).Length > 0) return default;
        var resource = value.VariantType == Variant.Type.Object ? value.AsGodotObject() as Resource : null;
        var resources = Map(owner, "resources");
        var files = Map(owner, "files");
        if (Is(resource, "res://scripts/actors/physics/destruction/physics_bake_cache.gd"))
        {
            long id = unchecked((long)resource!.GetInstanceId()); if (resources.TryGetValue(id, out var cached)) return cached;
            var clone = resource.Duplicate(false); resources[id] = clone;
            var childResources = resource.Get("resources").AsGodotArray().Duplicate(); childResources.Clear(); clone.Set("resources", childResources);
            foreach (var child in resource.Get("resources").AsGodotArray()) childResources.Add(clone_value(owner, child, ""));
            clone.Set("records", clone_value(owner, resource.Get("records"), ""));
            var chunks = resource.Get("chunks").AsGodotArray().Duplicate(); chunks.Clear(); clone.Set("chunks", chunks); clone.Set("storage_root", "");
            foreach (var valueChunk in resource.Get("chunks").AsGodotArray()) { var chunk = valueChunk.AsGodotDictionary().Duplicate(true); if (chunk.ContainsKey("file")) chunk["file"] = copy_file(owner, chunk["file"].AsString()); chunks.Add(chunk); }
            return clone;
        }
        if (Is(resource, "res://scripts/actors/core/actor_object_reference.gd") && resource!.Get("source").AsInt32() == 1)
        {
            string originalAsset = resource.Get("asset_id").AsString();
            string asset = ResolveAssetReference(originalAsset);
            using var visited = new Settings();
            if (!FileAccess.FileExists(asset) || !safe_resource(asset, visited))
                return FailedValue(owner, "Missing or unsafe resource dependency: " + originalAsset);
            var embedded = ResourceLoader.Load(asset, "", ResourceLoader.CacheMode.Ignore);
            if (!Is(embedded, "res://scripts/actors/core/actor_object_data.gd")) return FailedValue(owner, "Invalid resource dependency: " + asset);
            var copy = clone_value(owner, embedded, "");
            return copy.VariantType == Variant.Type.Object && copy.AsGodotObject() is Resource objectCopy ? Variant.From(_data.from_object(objectCopy)) : default(Variant);
        }
        if (resource is Script script)
        {
            if (!script.ResourcePath.StartsWith("res://", StringComparison.Ordinal)) return FailedValue(owner, "External executable scripts are not supported."); return script;
        }
        // Portable textures must also be copied through their pixel data. Generic
        // Resource.Duplicate/property assignment can apply size_override before
        // compressed data initializes the rendering-server texture.
        if (resource is ImageTexture or CompressedTexture2D or PortableCompressedTexture2D or ViewportTexture)
        {
            long id = unchecked((long)resource.GetInstanceId()); if (resources.TryGetValue(id, out var cached)) return cached;
            using var image = ((Texture2D)resource).GetImage();
            if (image == null || image.IsEmpty()) return FailedValue(owner, "The texture has no persistent image data.");
            if (image.IsCompressed() && image.Decompress() != Error.Ok) return FailedValue(owner, "The texture's compression cannot be decoded.");
            if (image.GetFormat() is Image.Format.Rf or Image.Format.Rgf or Image.Format.Rgbf or Image.Format.Rgbaf or Image.Format.Rh or Image.Format.Rgh or Image.Format.Rgbh or Image.Format.Rgbah or Image.Format.Rgbe9995)
            {
                var hdr = ImageTexture.CreateFromImage(image); resources[id] = hdr; return hdr;
            }
            // Lossless portable texture compression runs synchronously here.
            // For large editable textures, keep the image-backed snapshot and
            // avoid a long compression stall and its temporary memory spike.
            if ((long)image.GetWidth() * image.GetHeight() >= 4L * 1024 * 1024)
            {
                var uncompressed = ImageTexture.CreateFromImage(image); resources[id] = uncompressed; return uncompressed;
            }
            var compact = new PortableCompressedTexture2D { KeepCompressedBuffer = true }; compact.CreateFromImage(image, PortableCompressedTexture2D.CompressionMode.Lossless); resources[id] = compact; return compact;
        }
        if (resource is AudioStreamMicrophone) return FailedValue(owner, "Live microphone streams must be recorded before storing them.");
        if (resource != null)
        {
            long id = unchecked((long)resource.GetInstanceId()); if (resources.TryGetValue(id, out var cached)) return cached;
            var result = resource.Duplicate(false); if (result == null) return FailedValue(owner, "Cannot copy " + resource.GetClass());
            resources[id] = result; result.ResourcePath = "";
            foreach (var property in resource.GetPropertyList())
            {
                string key = property["name"].AsString(); if ((property["usage"].AsInt64() & (long)PropertyUsageFlags.Storage) == 0 || key is "resource_path" or "resource_name" or "resource_local_to_scene") continue;
                if (resource is ActorSceneData && key is ("linked_compositions" or "composition_overrides")) continue;
                if (resource is CompositingDocument && key == "cache_references")
                {
                    using var empty = new Settings();
                    result.Set(key, empty);
                    continue;
                }
                if (key == "settings" && resource is CompositeGraphNode { kind: CompositeImageSequence.Kind } sequence)
                {
                    result.Set(key, CloneSequenceSettings(owner, sequence.settings));
                    continue;
                }
                if (key == "output_path") { result.Set(key, ""); continue; }
                if (Is(resource, "res://Workspaces/AudioWorkspace/KiwiAudioDocument.cs") && key == "scene_binding") { result.Set(key, new Settings()); continue; }
                result.Set(key, clone_value(owner, resource.Get(key), key));
            }
            if (resource is ActorSceneData scene && result is ActorSceneData sceneCopy) CloneSceneCompositionLinks(owner, scene, sceneCopy);
            if (result is Shader shader) shader.Code = inline_shader(owner, shader.Code, resource.ResourcePath.GetBaseDir(), new Settings()); return result;
        }
        if (value.VariantType == Variant.Type.Dictionary)
        {
            var original = value.AsGodotDictionary(); var result = original.Duplicate(); foreach (var key in result.Keys.ToArray()) result[key] = clone_value(owner, original[key], key.ToString()); return result;
        }
        if (value.VariantType == Variant.Type.Array)
        {
            var original = value.AsGodotArray(); var result = original.Duplicate(); for (int i = 0; i < result.Count; i++) result[i] = clone_value(owner, original[i], field); return result;
        }
        if (value.VariantType == Variant.Type.PackedStringArray && field is ("media_references" or CompositeSourceAssets.Property))
        {
            var paths = value.AsStringArray();
            for (int index = 0; index < paths.Length && ErrorText(owner).Length == 0; index++)
                paths[index] = clone_value(owner, paths[index], field).AsString();
            return paths;
        }
        if (value.VariantType is Variant.Type.String or Variant.Type.StringName)
        {
            if (new[] { "code", "text", "label", "name", "display_name", "title", "description", "tooltip_text" }.Contains(field)) return value;
            string path = value.AsString(); if (path == "") return value;
            if (HasAssetScheme(path))
            {
                string resolved = ResolveAssetReference(path);
                if (resolved.Length == 0 || ProjectAssetReference.IsProjectRelative(resolved))
                    return FailedValue(owner, "Unresolved project dependency: " + path);
                path = resolved;
            }
            if (path.IsAbsolutePath() || path.StartsWith("res://", StringComparison.Ordinal) || path.StartsWith("user://", StringComparison.Ordinal))
            {
                string extension = path.GetExtension().ToLowerInvariant();
                if (extension is "gd" or "cs" or "gde" or "gdextension")
                    return path.StartsWith("res://", StringComparison.Ordinal) && FileAccess.FileExists(path)
                        ? Variant.From(path) : FailedValue(owner, "External executable scripts are not supported.");
                if (!FileAccess.FileExists(path)) { Fail(owner, "Missing dependency: " + path); return value; }
                if (extension is "gltf" or "obj" || extension == "glb" && !self_contained_glb(path))
                    return FailedValue(owner, "Save " + path.GetFile() + " as an editable Kiwi model before copying it. The model can reference companion files.");
                if (extension is "tres" or "res" or "mesh" or "material" or "gdshader")
                {
                    string fullPath = ProjectAssetReference.Normalize(path);
                    if (files.TryGetValue(fullPath, out var copied)) return copied;
                    using var visited = new Settings();
                    if (!safe_resource(path, visited)) { Fail(owner, "Unsafe resource dependency: " + path); return value; }
                    // Resource bytes alone do not identify their resolved dependencies. Two
                    // identical files in different folders, or captures made before and
                    // after a dependency edit, must not overwrite one another's snapshot.
                    string baseTarget = destination(owner, path); if (ErrorText(owner) != "") return value;
                    string target = baseTarget.GetBaseName() + "-" + Guid.NewGuid().ToString("N") + "." + baseTarget.GetExtension(); files[fullPath] = target;
                    var original = ResourceLoader.Load(path, "", ResourceLoader.CacheMode.Ignore);
                    var clone = clone_value(owner, original, "");
                    if (ErrorText(owner).Length > 0) return default;
                    if (clone.VariantType != Variant.Type.Object || clone.AsGodotObject() is not Resource cloned ||
                        ResourceSaver.Save(cloned, target, ResourceSaver.SaverFlags.RelativePaths) != Error.Ok)
                        return FailedValue(owner, "Unable to package dependency: " + path);
                    Dependencies(owner).Add(target); return target;
                }
                return copy_file(owner, path);
            }
        }
        if (value.VariantType == Variant.Type.Object && value.AsGodotObject() == null) return default;
        if (value.VariantType is Variant.Type.Object or Variant.Type.Callable or Variant.Type.Signal or Variant.Type.Rid)
            return FailedValue(owner, $"Live objects and callbacks cannot be stored as reusable resources ({field}).");
        return value;
    }
}
