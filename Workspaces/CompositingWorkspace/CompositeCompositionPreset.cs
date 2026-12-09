using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class CompositeCompositionPreset : Resource
{
    [Export] public string title { get; set; } = "";
    [Export] public CompositingDocument? template { get; set; }

    internal CompositingDocument? Instantiate()
    {
        if (template == null || template.validate().Length > 0) return null;
        var composition = CopyPortable(template, forStorage: false);
        composition.document_id = Guid.NewGuid().ToString("N");
        composition.title = title.Length > 0 ? title : template.title;
        return composition;
    }

    internal static CompositingDocument CopyPortable(CompositingDocument source, bool forStorage)
    {
        var copy = (CompositingDocument)source.DuplicateDeep(Resource.DeepDuplicateMode.Internal);
        copy.ResourcePath = "";
        copy.solo_layer_id = "";
        copy.cache_references = new Settings();
        copy.workspace_state = new Settings();
        string root = ProjectAssetReference.Root();
        string Rewrite(string path) => forStorage ? ProjectAssetReference.Encode(path, root)
            : ProjectAssetReference.Rebase(path, root);
        for (int i = 0; i < copy.media_references.Count; i++)
            copy.media_references[i] = Rewrite(copy.media_references[i]);
        foreach (var layer in copy.layers)
        {
            if (layer is not CompositeLayer native || native.ResourcePath.Length > 0 && !native.IsBuiltIn()) continue;
            native.source_path = Rewrite(native.source_path);
            RewriteSettings(native.settings, Rewrite, "tracking_path", "font_path", CompositingWorkspace.LinkedMatte,
                CompositeFootageRelink.ShotCutSource);
            foreach (var frame in CompositePaintedMatte.Frames(native.settings))
                native.settings[frame.Key] = Rewrite(frame.Path);
            var sourceAssets = CompositeSourceAssets.Links(native);
            if (sourceAssets.Length > 0)
                native.settings[CompositeSourceAssets.Property] = sourceAssets.Select(Rewrite).ToArray();
        }
        var visited = new HashSet<ulong>();
        foreach (var graph in copy.graphs.OfType<CompositeGraph>()) Visit(graph);
        foreach (var row in copy.render_references)
            RewriteSettings(row, Rewrite, "path", "source_path");
        return copy;

        void Visit(CompositeGraph graph)
        {
            if (!visited.Add(graph.GetInstanceId()) || graph.ResourcePath.Length > 0 && !graph.IsBuiltIn()) return;
            foreach (var node in graph.nodes.OfType<CompositeGraphNode>())
            {
                if (node.ResourcePath.Length > 0 && !node.IsBuiltIn()) continue;
                RewriteSettings(node.settings, Rewrite, "path", "pattern", "tracking_path", "bake_origin", CompositeLinkedGroup.Path,
                    CompositingEvaluator.LocalInpaintPath);
                var embedded = node.settings.GetValueOrDefault(CompositeLinkedGroup.Embedded, default(Variant));
                if (embedded.VariantType == Variant.Type.Object && embedded.AsGodotObject() is CompositeGraph group)
                    Visit(group);
            }
        }
    }

    private static void RewriteSettings(Settings settings, Func<string, string> rewrite, params string[] keys)
    {
        foreach (string key in keys)
            if (settings.TryGetValue(key, out var raw) && raw.VariantType == Variant.Type.String)
                settings[key] = rewrite(raw.AsString());
    }
}

internal static class CompositeCompositionPresetCatalog
{
    internal const string FileSuffix = ".composition-preset.tres";

    internal static string DirectoryPath => ProjectAssetReference.Root().PathJoin("Composition Presets");

    internal static bool Open(ActorSceneTabs tabs, CompositeCompositionPreset preset)
    {
        var composition = preset.Instantiate();
        if (composition == null) return false;
        if (tabs.open_composition(composition)) return true;
        composition.Dispose();
        return false;
    }

    internal static void Show(Node owner, ActorSceneTabs tabs)
    {
        var dialog = new ConfirmationDialog
        {
            Title = "Composition Presets", OkButtonText = "Create composition"
        };
        owner.AddChild(dialog);
        var panel = new VBoxContainer { CustomMinimumSize = new Vector2(480, 320) };
        dialog.AddChild(panel);
        var search = new LineEdit { PlaceholderText = "Search project presets", ClearButtonEnabled = true };
        panel.AddChild(search);
        var list = new ItemList { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        panel.AddChild(list);
        var options = new HBoxContainer();
        panel.AddChild(options);
        var browse = new Button { Text = "Browse…" };
        options.AddChild(browse);
        var message = new Label
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        options.AddChild(message);

        string directory = DirectoryPath;
        using var folder = DirAccess.Open(directory);
        string[] assets = folder?.GetFiles().Where(file => file.EndsWith(FileSuffix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        bool hasFolder = folder != null;
        dialog.GetOkButton().Disabled = true;
        void Refresh()
        {
            list.Clear();
            string query = search.Text.Trim();
            foreach (string asset in assets)
            {
                string title = asset[..^FileSuffix.Length];
                if (!title.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                list.AddItem(title);
                list.SetItemMetadata(list.ItemCount - 1, directory.PathJoin(asset));
            }
            dialog.GetOkButton().Disabled = true;
            message.Text = assets.Length == 0 ? "Save a composition as a preset to add it here."
                : list.ItemCount == 0 ? "No matching presets." : "";
        }
        bool OpenFile(string path)
        {
            using var asset = ResourceLoader.Load(ProjectSettings.LocalizePath(path), "", ResourceLoader.CacheMode.Ignore);
            if (asset is CompositeCompositionPreset preset && Open(tabs, preset))
            {
                dialog.QueueFree();
                return true;
            }
            message.Text = "This composition preset could not be opened.";
            return false;
        }
        void ConfirmItem(int index)
        {
            if (index < 0 || index >= list.ItemCount) return;
            if (!OpenFile(list.GetItemMetadata(index).AsString()) && !dialog.Visible)
                dialog.PopupCentered(new Vector2I(580, 420));
        }
        search.TextChanged += _ => Refresh();
        list.ItemSelected += _ => dialog.GetOkButton().Disabled = false;
        list.ItemActivated += index => ConfirmItem((int)index);
        dialog.Confirmed += () =>
        {
            var selected = list.GetSelectedItems();
            if (selected.Length > 0) ConfirmItem(selected[0]);
        };
        browse.Pressed += () =>
        {
            var picker = new FileDialog
            {
                Title = "Choose a Composition Preset",
                Access = FileDialog.AccessEnum.Filesystem, FileMode = FileDialog.FileModeEnum.OpenFile,
                CurrentDir = hasFolder ? directory : ProjectAssetReference.Root()
            };
            picker.AddFilter("*.tres, *.res", "Kiwi Composition Preset");
            dialog.AddChild(picker);
            picker.Canceled += picker.QueueFree;
            picker.FileSelected += path => { picker.QueueFree(); OpenFile(path); };
            picker.PopupCenteredRatio(.7f);
        };
        dialog.Canceled += dialog.QueueFree;
        Refresh();
        dialog.PopupCentered(new Vector2I(580, 420));
    }
}

public partial class CompositingWorkspace
{
    public void _show_composition_presets()
    {
        if (GetTree().GetFirstNodeInGroup("actor_scene_tabs") is ActorSceneTabs tabs)
            CompositeCompositionPresetCatalog.Show(this, tabs);
    }

    public void _save_composition_preset()
    {
        if (document is not CompositingDocument active) return;
        var dialog = new ConfirmationDialog { Title = "Save Composition Preset", OkButtonText = "Save preset" };
        AddChild(dialog);
        var name = new LineEdit { Text = active.title, CustomMinimumSize = new Vector2(365, 0), PlaceholderText = "Preset name" };
        dialog.AddChild(name);
        dialog.GetOkButton().Disabled = string.IsNullOrWhiteSpace(name.Text);
        name.TextChanged += value => dialog.GetOkButton().Disabled = string.IsNullOrWhiteSpace(value);
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            dialog.QueueFree();
            if (document != active || string.IsNullOrWhiteSpace(name.Text)) return;
            string[] errors = active.validate();
            if (errors.Length > 0)
            {
                status.Text = errors[0];
                return;
            }
            string directory = CompositeCompositionPresetCatalog.DirectoryPath;
            Error created = DirAccess.MakeDirRecursiveAbsolute(ProjectSettings.GlobalizePath(directory));
            if (created != Error.Ok && created != Error.AlreadyExists)
            {
                status.Text = "Could not create the project preset folder · " + created;
                return;
            }
            string title = name.Text.Trim(), stem = FileName(title);
            string destination = directory.PathJoin(stem + CompositeCompositionPresetCatalog.FileSuffix);
            for (int count = 2; Godot.FileAccess.FileExists(destination); count++)
                destination = directory.PathJoin(stem + " (" + count + ")" + CompositeCompositionPresetCatalog.FileSuffix);
            using var copy = CompositeCompositionPreset.CopyPortable(active, forStorage: true);
            using var preset = new CompositeCompositionPreset { ResourceName = title, title = title, template = copy };
            Error saved = ResourceSaver.Save(preset, ProjectSettings.LocalizePath(destination));
            if (saved == Error.Ok) LocalProjectFilesystem.update_root_folder();
            status.Text = saved == Error.Ok ? "Saved composition preset · " + destination
                : "Could not save composition preset · " + saved;
        };
        dialog.PopupCentered();
        name.GrabFocus();
        name.SelectAll();
    }
}
