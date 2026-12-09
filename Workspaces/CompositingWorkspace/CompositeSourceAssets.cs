using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

internal static class CompositeSourceAssets
{
    internal const string Property = "editable_source_assets";
    internal const string Filter = "*.tres, *.res, *.gdshader, *.glb, *.gltf, *.obj, *.fbx, *.dae, *.blend";
    private static readonly string[] EditableProperties =
        ["mesh_path", "mesh", "model_component_source", "material", "fog_material", "draw_material", "process_shader"];
    private static readonly string[] MediaProperties =
        ["video", ActorFootagePlayback.Property, "image_path", "texture", "environment", "text_settings", "transformation"];
    internal static string[] Links(Resource layer)
    {
        using var settings = layer.Get("settings").AsGodotDictionary();
        return settings.GetValueOrDefault(Property, System.Array.Empty<string>()).AsStringArray();
    }

    internal static bool IsModelPath(string path) =>
        path.GetExtension().ToLowerInvariant() is "glb" or "gltf" or "obj" or "fbx" or "dae" or "blend";

    internal static bool HasImportSettings(string path) => IsModelPath(path) ||
        path.GetExtension().ToLowerInvariant() is "png" or "jpg" or "jpeg" or "webp" or "exr" or "hdr" or "svg";

    internal static bool IsMaterial(Resource? resource) => resource is Material or KiwiTextureMaterial ||
        resource is ActorObjectData data && (data.type_id.ToString() is "material" or "shader_material" or "natural_material" or
            "canvas_shader_material" or "fog_shader_material" or "particle_process_shader");

    internal static bool IsEditable(Resource? resource) => IsMaterial(resource) ||
        resource is ParticleEventGraphAsset or KiwiModelDocument or Mesh or PackedScene or Shader;

    internal static string Resolve(string path, string root)
    {
        if (path.StartsWith("uid://", StringComparison.Ordinal))
        {
            long id = ResourceUid.TextToId(path);
            if (ResourceUid.HasId(id)) path = ResourceUid.GetIdPath(id);
        }
        return ProjectAssetReference.Resolve(path, root);
    }

    internal static IEnumerable<string> SceneReferences(ActorSceneData scene, bool includeRenderMedia = false)
    {
        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var actor in scene.actors)
        {
            foreach (string property in EditableProperties) Add(actor.get_value(property));
            if (includeRenderMedia)
                foreach (string property in MediaProperties) Add(actor.get_value(property));
            foreach (var track in actor.animation_tracks)
            {
                if (track == null || track.path.Length != 1) continue;
                string property = track.path[0];
                bool isReference = System.Array.IndexOf(EditableProperties, property) >= 0;
                bool isMedia = System.Array.IndexOf(MediaProperties, property) >= 0;
                if (!isReference && !(includeRenderMedia && isMedia)) continue;
                foreach (var key in track.keys)
                    if (key != null) Add(key.value);
            }
            var raw = actor.get_value(ParticleEmitterStack.Property);
            if (raw.VariantType != Variant.Type.Dictionary) continue;
            using var stack = raw.AsGodotDictionary();
            using var graph = stack.GetValueOrDefault("graph", default(Variant)) is { VariantType: Variant.Type.Dictionary } graphValue
                ? graphValue.AsGodotDictionary() : null;
            if (graph != null)
            {
                Add(graph.GetValueOrDefault("variant_source", ""));
                using var nodes = ParticleCueGraph.Nodes(graph);
                foreach (var entry in nodes)
                {
                    if (entry.Value.VariantType != Variant.Type.Dictionary) continue;
                    using var row = entry.Value.AsGodotDictionary();
                    Add(row.GetValueOrDefault("graph_path", ""));
                }
            }
            var rawRows = stack.GetValueOrDefault("rows", default(Variant));
            if (rawRows.VariantType != Variant.Type.Dictionary) continue;
            using var rows = rawRows.AsGodotDictionary();
            foreach (var entry in rows)
            {
                if (entry.Value.VariantType != Variant.Type.Dictionary) continue;
                using var row = entry.Value.AsGodotDictionary();
                Add(row.GetValueOrDefault("material", default(Variant)));
                Add(row.GetValueOrDefault("trail_material", default(Variant)));
                Add(row.GetValueOrDefault("mesh_path", ""));
            }
        }
        return paths.OrderBy(path => path.GetFile(), StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.Ordinal);

        void Add(Variant reference)
        {
            if (reference.VariantType is Variant.Type.String or Variant.Type.StringName)
            {
                AddPath(reference.AsString());
                return;
            }
            if (reference.VariantType != Variant.Type.Object) return;
            if (reference.AsGodotObject() is ActorObjectReference linked)
            {
                if (linked.source == ActorObjectReference.Source.ASSET) AddPath(linked.asset_id);
                else if (linked.embedded is { } embedded)
                {
                    AddPath(embedded.ResourcePath);
                    Add(embedded.get_value("shader_path"));
                    Add(embedded.get_value("shader"));
                    if (includeRenderMedia)
                    {
                        var media = embedded.get_value("source");
                        if (media.VariantType is Variant.Type.String or Variant.Type.StringName) AddPath(media.AsString());
                        else if (media.VariantType == Variant.Type.Object && media.AsGodotObject() is Texture2D texture)
                            AddPath(texture.ResourcePath);
                    }
                }
            }
            else if (reference.AsGodotObject() is Resource resource) AddPath(resource.ResourcePath);
        }
        void AddPath(string path)
        {
            if (path.Contains("::", StringComparison.Ordinal)) return;
            if (path.StartsWith("uid://", StringComparison.Ordinal) || path.GetExtension().Length > 0) paths.Add(path);
        }
    }
}

public partial class CompositingWorkspace
{
    private bool _sourceCaptureInvalidated;

    internal void AddSourceAssetControl(Control parent, Resource layer)
    {
        var button = new Button { Text = "Source Assets…" };
        parent.AddChild(button);
        button.Pressed += () => OpenSourceAssets(layer);
    }

    private void OpenSourceAssets(Resource layer)
    {
        Resource project = document;
        string layerId = Text(layer, "id");
        bool Current() => document == project && Layer(layerId) == layer;
        var dialog = new AcceptDialog { Title = "Source Assets · " + Text(layer, "name"), OkButtonText = "Close" };
        AddChild(dialog);
        var fields = new VBoxContainer { CustomMinimumSize = new Vector2(490, 285) };
        dialog.AddChild(fields);
        var list = new ItemList { SizeFlagsVertical = SizeFlags.ExpandFill };
        fields.AddChild(list);
        var bar = new HBoxContainer();
        fields.AddChild(bar);
        Button AddButton(string name)
        {
            var button = new Button { Text = name };
            bar.AddChild(button);
            return button;
        }
        var choose = AddButton("Link asset…");
        var discover = AddButton("Find in scene");
        var open = AddButton("Open");
        var toggleLink = AddButton("Keep link");
        var detail = new Label { TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        fields.AddChild(detail);
        string root = ProjectAssetReference.Root();
        var candidates = new List<(string Path, bool Linked)>();
        string[] discovered = [];
        bool locked = layer.Get("locked").AsBool();
        choose.Disabled = locked;
        using (var settings = layer.Get("settings").AsGodotDictionary())
            discover.Disabled = !settings.GetValueOrDefault("live_scene", false).AsBool() || Text(layer, "source_path").Length == 0;

        int Selection()
        {
            var selected = list.GetSelectedItems();
            return selected.Length > 0 ? selected[0] : -1;
        }
        void Describe()
        {
            int selected = Selection();
            open.Disabled = selected < 0;
            bool linked = selected >= 0 && candidates[selected].Linked;
            toggleLink.Disabled = locked || selected < 0;
            toggleLink.Text = linked ? "Unlink" : "Keep link";
            detail.Text = selected < 0 ? "No source assets listed." : CompositeSourceAssets.Resolve(candidates[selected].Path, root);
        }
        void Refresh(string selection = "")
        {
            candidates.Clear();
            list.Clear();
            foreach (string path in CompositeSourceAssets.Links(layer)) candidates.Add((path, true));
            foreach (string path in discovered)
                if (!candidates.Any(item => SamePath(item.Path, path))) candidates.Add((path, false));
            foreach (var candidate in candidates)
            {
                string path = CompositeSourceAssets.Resolve(candidate.Path, root);
                bool exists = path.Length > 0 && (Godot.FileAccess.FileExists(path) || ResourceLoader.Exists(path));
                string suffix = !exists ? " · Missing" : candidate.Linked ? "" : " · In scene";
                list.AddItem((path.Length > 0 ? path : candidate.Path).GetFile() + suffix);
                int index = list.ItemCount - 1;
                list.SetItemTooltip(index, candidate.Path);
                if (selection.Length > 0 && SamePath(selection, candidate.Path)) list.Select(index);
            }
            if (list.ItemCount > 0 && Selection() < 0) list.Select(0);
            Describe();
        }
        bool SamePath(string a, string b) => string.Equals(CompositeSourceAssets.Resolve(a, root),
            CompositeSourceAssets.Resolve(b, root), ProjectAssetReference.Comparison);
        void SaveLinks(string[] paths, string action, string selected = "")
        {
            if (!Current() || layer.Get("locked").AsBool()) return;
            var before = Snapshot();
            using var settings = layer.Get("settings").AsGodotDictionary();
            if (paths.Length == 0) settings.Remove(CompositeSourceAssets.Property);
            else settings[CompositeSourceAssets.Property] = paths;
            layer.Set("settings", settings);
            CommitGraphChange(action, before);
            Refresh(selected);
        }
        choose.Pressed += () =>
        {
            var picker = new FileDialog
            {
                Title = "Link a Source Asset", Access = FileDialog.AccessEnum.Filesystem,
                FileMode = FileDialog.FileModeEnum.OpenFile, CurrentDir = root
            };
            picker.AddFilter(CompositeSourceAssets.Filter, "Models, materials and VFX graphs");
            dialog.AddChild(picker);
            picker.Canceled += picker.QueueFree;
            picker.FileSelected += file =>
            {
                picker.QueueFree();
                if (!Current()) return;
                string path = ProjectSettings.LocalizePath(file);
                bool modelFile = CompositeSourceAssets.IsModelPath(path);
                using var asset = modelFile ? null : ResourceLoader.Load(path, "", ResourceLoader.CacheMode.Ignore);
                if (!modelFile && !CompositeSourceAssets.IsEditable(asset))
                {
                    detail.Text = "Choose a model, material or particle event graph.";
                    return;
                }
                string stored = ProjectAssetReference.Encode(path, root);
                string[] links = CompositeSourceAssets.Links(layer);
                if (links.Any(other => SamePath(other, stored))) { Refresh(stored); return; }
                SaveLinks(links.Append(stored).ToArray(), "Link source asset", stored);
            };
            picker.PopupCenteredRatio(.7f);
        };
        discover.Pressed += () =>
        {
            if (!Current()) return;
            string source = Text(layer, "source_path");
            using var asset = ResourceLoader.Load(source, "", ResourceLoader.CacheMode.Ignore);
            if (asset is ActorSceneData scene)
            {
                discovered = CompositeSourceAssets.SceneReferences(scene).ToArray();
                Refresh();
            }
            else detail.Text = "Could not read the linked scene.";
        };
        void OpenSelected()
        {
            int selected = Selection();
            if (selected < 0 || !Current()) return;
            string resolved = CompositeSourceAssets.Resolve(candidates[selected].Path, root);
            if (!OpenEditableAsset(dialog, resolved, out bool switched))
                detail.Text = "Could not open this source asset.";
            else if (switched) dialog.QueueFree();
        }
        open.Pressed += OpenSelected;
        list.ItemActivated += _ => OpenSelected();
        list.ItemSelected += _ => Describe();
        toggleLink.Pressed += () =>
        {
            int selected = Selection();
            if (selected < 0) return;
            var candidate = candidates[selected];
            string[] links = CompositeSourceAssets.Links(layer);
            if (candidate.Linked)
                SaveLinks(links.Where(path => !SamePath(path, candidate.Path)).ToArray(), "Unlink source asset");
            else
            {
                string path = ProjectAssetReference.Encode(candidate.Path, root);
                SaveLinks(links.Append(path).ToArray(), "Link source asset", path);
            }
        };
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        Refresh();
        dialog.PopupCentered(new Vector2I(560, 375));
    }

    private bool OpenEditableAsset(Window owner, string resolved, out bool switched)
    {
        switched = false;
        if (resolved.Length == 0 || GetTree().GetFirstNodeInGroup("actor_scene_tabs") is not ActorSceneTabs tabs) return false;
        string path = ProjectSettings.LocalizePath(resolved);
        bool modelFile = CompositeSourceAssets.IsModelPath(path) && Godot.FileAccess.FileExists(path);
        using var asset = modelFile || !ResourceLoader.Exists(path) ? null : ResourceLoader.Load(path, "", ResourceLoader.CacheMode.Ignore);
        if (modelFile || asset is KiwiModelDocument or Mesh or PackedScene)
        {
            InvalidateSourceRender(rebuild: false);
            return switched = tabs.open_model(path);
        }
        if (asset is Shader)
        {
            InvalidateSourceRender(rebuild: false);
            return switched = tabs.open_shader(path);
        }
        if (tabs.timeline is not ActorTimelineEditor timeline) return false;
        return asset switch
        {
            ParticleEventGraphAsset when timeline.registry.get_definition("particles_3d") is { } definition =>
                ParticleCueGraphEditor.TryOpenSource(owner, definition, path, () => InvalidateSourceRender(true), standalone: true),
            ActorObjectData when CompositeSourceAssets.IsMaterial(asset) =>
                CompositeSourceMaterialEditor.OpenKiwi(owner, timeline.registry, path, () => InvalidateSourceRender(true)),
            Godot.Material or KiwiTextureMaterial =>
                CompositeSourceMaterialEditor.Open(owner, tabs, path, () => InvalidateSourceRender(true)),
            _ => false
        };
    }

    private void InvalidateSourceRender(bool rebuild)
    {
        if (!IsInsideTree() || IsQueuedForDeletion()) return;
        if (media_exporter.busy)
        {
            _sourceCaptureInvalidated = true;
            return;
        }
        _sourceCaptureInvalidated = false;
        evaluator.clear_cache();
        evaluator.SceneRenderer?.InvalidateSceneCaptures();
        if (rebuild && IsVisibleInTree()) _render();
    }
}
