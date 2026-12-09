using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public partial class CompositingWorkspace
{
    private enum SourceType { Raster, Video, Group, Scene, Composition, Tracking, Calibration, Depth, Sequence, EditableAsset, InpaintModel }

    private readonly record struct LinkedSource(string Path, SourceType Type);
    private sealed record SequenceScan(MissingSource Source, string Pattern, int First, int Last, MissingSource? Endpoint);

    private sealed record MissingSource(Resource? Owner, string Property, bool InSettings, string Path, string Label,
        SourceType Type, CompositeGraph? Graph = null, LinkedSource? Container = null, string? AuthoredPath = null,
        int AssetIndex = -1)
    {
        internal string CurrentPath()
        {
            if (Owner == null) return Path;
            if (AssetIndex >= 0)
            {
                var paths = CompositeSourceAssets.Links(Owner);
                return AssetIndex < paths.Length ? paths[AssetIndex] : "";
            }
            if (!InSettings) return Owner.Get(Property).AsString();
            using var options = Owner.Get("settings").AsGodotDictionary();
            return options.GetValueOrDefault(Property, "").AsString();
        }

        internal void SetPath(string path)
        {
            if (Owner == null) return;
            if (!InSettings) Owner.Set(Property, path);
            else
            {
                using var options = Owner.Get("settings").AsGodotDictionary();
                if (AssetIndex >= 0)
                {
                    var paths = CompositeSourceAssets.Links(Owner);
                    paths[AssetIndex] = ProjectAssetReference.Encode(path, ProjectAssetReference.Root());
                    options[Property] = paths;
                }
                else options[Property] = path;
                if (Type is SourceType.Tracking or SourceType.Calibration) options.Remove("tracking_document");
                Owner.Set("settings", options);
            }
        }
    }

    public void _show_missing_sources()
    {
        var project = document;
        var dialog = new AcceptDialog { Title = "Missing Sources", OkButtonText = "Close" };
        AddChild(dialog);
        var panel = new VBoxContainer { CustomMinimumSize = new Vector2(565, 270) };
        dialog.AddChild(panel);
        var list = new ItemList { SizeFlagsVertical = SizeFlags.ExpandFill };
        panel.AddChild(list);
        var detail = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        panel.AddChild(detail);
        var tools = new HBoxContainer();
        panel.AddChild(tools);
        var locate = new Button { Text = "Locate replacement…" };
        var rescan = new Button { Text = "Rescan" };
        var includeLinked = new CheckButton { Text = "Include linked files" };
        var fullSequences = new CheckButton
        {
            Text = "Check sequences",
            TooltipText = "Check every expected filename in sequences with a defined end frame."
        };
        tools.AddChild(locate);
        tools.AddChild(rescan);
        tools.AddChild(includeLinked);
        tools.AddChild(fullSequences);
        var entries = new List<MissingSource>();
        CancellationTokenSource? scan = null;
        dialog.TreeExiting += () => scan?.Cancel();
        void Add(MissingSource entry)
        {
            entries.Add(entry);
            list.AddItem(entry.Label + " · " + entry.Path.GetFile());
            list.SetItemTooltip(list.ItemCount - 1, entry.Path);
        }
        async void Refresh()
        {
            scan?.Cancel();
            entries.Clear();
            list.Clear();
            if (document != project) { DescribeSelection(); return; }
            using var work = new CancellationTokenSource();
            scan = work;
            bool Current() => !work.IsCancellationRequested && GodotObject.IsInstanceValid(dialog) &&
                !dialog.IsQueuedForDeletion() && IsInsideTree() && document == project;
            var pending = includeLinked.ButtonPressed ? new Queue<LinkedSource>() : null;
            var sequences = fullSequences.ButtonPressed ? new List<SequenceScan>() : null;
            var checkedSequences = new Dictionary<(string Pattern, int First, int Last), (long Count, string Example)>();
            var visited = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            bool linkLimit = false, unreadableSequence = false;
            try
            {
                foreach (var entry in CollectMissingSources(project, pending, sequences: sequences)) Add(entry);
                if (entries.Count > 0) list.Select(0);
                DescribeSelection();
                if (entries.Count == 0 && (sequences is { Count: > 0 } || pending is { Count: > 0 }))
                    detail.Text = "Checking linked files and sequences…";
                await ScanSequences();
                string source = path.Length > 0 ? path : project.ResourcePath;
                if (source.Length > 0) visited.Add(CanonicalPath(source));
                while (Current() && pending != null && pending.TryDequeue(out var link))
                {
                    if (!visited.Add(CanonicalPath(link.Path))) continue;
                    if (visited.Count > 256) { linkLimit = true; break; }
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    if (!Current()) return;
                    using (var asset = ResourceLoader.Load(link.Path, "", ResourceLoader.CacheMode.Ignore))
                    {
                        if (asset is CompositeGraph or CompositingDocument)
                            foreach (var entry in CollectMissingSources(asset, pending, link, sequences)) Add(entry);
                        else if (asset is ActorSceneData scene)
                        {
                            string root = ProjectAssetReference.Root();
                            foreach (string reference in CompositeSourceAssets.SceneReferences(scene, includeRenderMedia: true))
                            {
                                string sourcePath = CompositeSourceAssets.Resolve(reference, root);
                                if (sourcePath.Length > 0 &&
                                    (Godot.FileAccess.FileExists(sourcePath) || ResourceLoader.Exists(sourcePath))) continue;
                                Add(new MissingSource(null, "", false, sourcePath.Length > 0 ? sourcePath : reference,
                                    link.Path.GetFile() + " / Scene asset", SourceType.EditableAsset, Container: link));
                            }
                        }
                    }
                    await ScanSequences();
                }
                if (!Current()) return;
                if (entries.Count > 0 && list.GetSelectedItems().Length == 0) list.Select(0);
                DescribeSelection();
                if (unreadableSequence) detail.Text += "\nSome sequence folders could not be fully checked.";
                if (linkLimit) detail.Text += "\nStopped after checking the first 256 linked resources.";
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested) { }
            finally
            {
                if (ReferenceEquals(scan, work)) scan = null;
            }

            async Task ScanSequences()
            {
                if (sequences == null) return;
                foreach (var item in sequences)
                {
                    if (!Current()) return;
                    string fullPattern = ProjectSettings.GlobalizePath(item.Pattern);
                    var key = (fullPattern, item.First, item.Last);
                    if (!checkedSequences.TryGetValue(key, out var result))
                    {
                        var token = work.Token;
                        result = await Task.Run(() => CompositeImageSequence.CountMissingFrames(fullPattern, item.First, item.Last, token), token);
                        if (!Current()) return;
                        checkedSequences[key] = result;
                    }
                    if (result.Count > 0)
                    {
                        string caption = result.Count == 1 ? "one frame missing" : $"{result.Count} frames missing";
                        Add(item.Source with { Path = result.Example.Length > 0 ? result.Example : item.Pattern,
                            Label = item.Source.Label + " · " + caption });
                    }
                    else if (result.Count < 0)
                    {
                        unreadableSequence = true;
                        if (item.Endpoint is { } endpoint) Add(endpoint);
                    }
                }
                sequences.Clear();
            }
        }
        void DescribeSelection()
        {
            var selected = list.GetSelectedItems();
            locate.Disabled = selected.Length == 0;
            locate.Text = "Locate replacement…";
            if (selected.Length == 0)
            {
                detail.Text = "No missing source files found.";
                return;
            }
            var entry = entries[selected[0]];
            detail.Text = entry.Path;
            if (entry.Container is { } container)
            {
                locate.Text = "Open linked source";
                detail.Text += "\nIn " + container.Path;
            }
        }
        list.ItemSelected += _ => DescribeSelection();
        rescan.Pressed += Refresh;
        includeLinked.Toggled += _ => Refresh();
        fullSequences.Toggled += _ => Refresh();
        locate.Pressed += () =>
        {
            var selection = list.GetSelectedItems();
            if (selection.Length == 0 || document != project) return;
            var entry = entries[selection[0]];
            if (entry.Container is { } container)
            {
                if (OpenMissingSourceContainer(container)) dialog.QueueFree();
                else detail.Text = "Could not open the linked source.";
                return;
            }
            if ((entry.AssetIndex >= 0 || entry.Type == SourceType.Video ||
                entry.Property.StartsWith(CompositePaintedMatte.Prefix, StringComparison.Ordinal)) &&
                entry.Owner is { } linkedLayer && linkedLayer.Get("locked").AsBool())
            {
                detail.Text = "Unlock this layer before relinking its source asset.";
                return;
            }
            var picker = new FileDialog
            {
                Title = entry.Type == SourceType.Sequence ? "Choose the first frame of the replacement sequence"
                    : "Locate " + entry.Path.GetFile(),
                FileMode = FileDialog.FileModeEnum.OpenFile,
                Access = FileDialog.AccessEnum.Filesystem
            };
            picker.AddFilter(SourceFilter(entry.Type), "Compatible files");
            dialog.AddChild(picker);
            picker.Canceled += picker.QueueFree;
            picker.FileSelected += file =>
            {
                picker.QueueFree();
                if (document != project || !GodotObject.IsInstanceValid(entry.Owner) ||
                    entry.CurrentPath() != (entry.AuthoredPath ?? entry.Path)) { Refresh(); return; }
                string path = ProjectSettings.LocalizePath(file);
                string pattern = "";
                int first = 0;
                bool depthResource = entry.Type == SourceType.Depth && KiwiFootageDepthMap.IsResourcePath(path);
                bool modelSource = entry.Type == SourceType.EditableAsset && CompositeSourceAssets.IsModelPath(path);
                using var asset = depthResource || entry.Type is SourceType.Group or SourceType.Scene or SourceType.Composition or SourceType.Tracking or SourceType.Calibration ||
                    entry.Type == SourceType.EditableAsset && !modelSource
                    ? ResourceLoader.Load(path, "", ResourceLoader.CacheMode.Ignore) : null;
                bool valid = entry.Type switch
                {
                    SourceType.Group => asset is CompositeGraph graph && graph.compile_errors().Length == 0,
                    SourceType.Scene => asset is ActorSceneData,
                    SourceType.Composition => asset is CompositingDocument composition &&
                        (entry.Property != LinkedMatte || IsEditableMatte(composition)),
                    SourceType.Tracking => asset is MotionTrackingDocument,
                    SourceType.Calibration => asset is MotionTrackingDocument ||
                        asset is KiwiCameraCalibrationPreset preset && preset.IsValid(),
                    SourceType.Depth when depthResource => asset is KiwiFootageDepthMap,
                    SourceType.Sequence => Godot.FileAccess.FileExists(path) &&
                        CompositeImageSequence.TryPattern(path, out pattern, out first),
                    SourceType.EditableAsset => modelSource ? Godot.FileAccess.FileExists(path) :
                        CompositeSourceAssets.IsEditable(asset),
                    SourceType.InpaintModel => path.GetExtension().Equals("onnx", StringComparison.OrdinalIgnoreCase) &&
                        CompositingEvaluator.TrackingFileStamp(path).Length is > 0 and <= 64L * 1024 * 1024,
                    _ => Godot.FileAccess.FileExists(path)
                };
                if (!valid)
                {
                    detail.Text = "The selected file does not match this source.";
                    return;
                }
                if (asset is CompositingDocument nested && CompositionLinkError(path, nested) is { Length: > 0 } linkError)
                {
                    detail.Text = linkError;
                    return;
                }
                var before = Snapshot();
                if (asset is CompositeGraph group && entry.Graph is { } host &&
                    entry.Owner is CompositeGraphNode instance && !TryCaptureGroupPorts(host, instance, group))
                {
                    before.Dispose();
                    detail.Text = "The replacement group has a different port layout. Disconnect the changed ports first.";
                    return;
                }
                if (entry.Type == SourceType.Sequence && entry.Owner is { } sequence)
                {
                    using var settings = sequence.Get("settings").AsGodotDictionary();
                    CompositeImageSequence.SetPattern(settings, pattern, first, preserveRange: true);
                    sequence.Set("settings", settings);
                }
                else if (entry.Type == SourceType.Video && entry.Owner is { } video)
                {
                    if (!CompositeFootageRelink.Replace(document, video, path, out string error))
                    {
                        before.Dispose();
                        if (error.Length > 0) detail.Text = error;
                        else Refresh();
                        return;
                    }
                }
                else entry.SetPath(path);
                _commit("Relink missing source", before);
                Refresh();
            };
            picker.PopupCenteredRatio(.7f);
        };
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        Refresh();
        dialog.PopupCentered(new Vector2I(700, 390));
    }

    private static string CanonicalPath(string path) => CompositeSourceAssets.Resolve(path, ProjectAssetReference.Root());

    private bool OpenMissingSourceContainer(LinkedSource link)
    {
        if (link.Type == SourceType.Scene)
            return GetTree().GetFirstNodeInGroup("actor_scene_tabs") is ActorSceneTabs sceneTabs &&
                sceneTabs.open_scene(ProjectSettings.LocalizePath(link.Path));
        if (link.Type == SourceType.Composition)
            return GetTree().GetFirstNodeInGroup("actor_scene_tabs") is ActorSceneTabs tabs &&
                tabs.open_composition(ProjectSettings.LocalizePath(link.Path));
        using var resource = ResourceLoader.Load(link.Path, "", ResourceLoader.CacheMode.Ignore);
        if (resource is not CompositeGraph group) return false;
        OpenGroupDefinition(group, link.Path);
        _set_mode(1);
        return true;
    }

    private static string SourceFilter(SourceType type)
    {
        if (type == SourceType.EditableAsset) return CompositeSourceAssets.Filter;
        if (type == SourceType.InpaintModel) return "*.onnx";
        if (type == SourceType.Video)
        {
            using var extensions = ActorVideo.extensions();
            return string.Join(", ", extensions.Select(value => "*." + value.AsString()));
        }
        if (type is SourceType.Scene or SourceType.Group or SourceType.Composition or SourceType.Tracking or SourceType.Calibration)
            return "*.tres, *.res";
        var raster = CompositeWorkspaceFiles.RasterExtensions.Select(value => "*." + value);
        return string.Join(", ", type == SourceType.Depth ? raster.Concat(["*.tres", "*.res"]) : raster);
    }

    private static MissingSource[] CollectMissingSources(Resource project, Queue<LinkedSource>? links,
        LinkedSource? container = null, List<SequenceScan>? sequences = null)
    {
        var missing = new List<MissingSource>();
        var scanned = new HashSet<ulong>();
        var found = new Dictionary<string, bool>(StringComparer.Ordinal);
        string projectRoot = ProjectAssetReference.Root();
        bool Exists(string path)
        {
            if (!found.TryGetValue(path, out bool present))
                found[path] = present = path.Length > 0 && (Godot.FileAccess.FileExists(path) ||
                    path.StartsWith("uid://", StringComparison.Ordinal) && ResourceLoader.Exists(path));
            return present;
        }
        MissingSource Context(MissingSource entry) => container == null ? entry : entry with
            {
                Owner = null, Graph = null, Container = container,
                Label = container.Value.Path.GetFile() + " / " + entry.Label
            };
        void Record(MissingSource entry) => missing.Add(Context(entry));
        void Check(Resource owner, string key, bool setting, string label, SourceType type, CompositeGraph? host = null)
        {
            if (type is SourceType.Tracking or SourceType.Calibration)
            {
                using var settings = owner.Get("settings").AsGodotDictionary();
                var embedded = settings.GetValueOrDefault("tracking_document", default(Variant));
                if (embedded.VariantType == Variant.Type.Object && embedded.AsGodotObject() is MotionTrackingDocument) return;
            }
            var entry = new MissingSource(owner, key, setting, "", label, type, host);
            string authored = entry.CurrentPath();
            if (authored.Length == 0) return;
            string path = CompositeSourceAssets.Resolve(authored, projectRoot);
            if (!Exists(path)) Record(entry with { Path = path.Length > 0 ? path : authored, AuthoredPath = authored });
            else if (type is SourceType.Group or SourceType.Composition or SourceType.Scene)
                links?.Enqueue(new LinkedSource(ProjectSettings.LocalizePath(path), type));
        }
        void CheckSequence(CompositeGraphNode node, string label)
        {
            var settings = node.settings;
            if (settings.GetValueOrDefault("transparent_missing", false).AsBool()) return;
            string authored = settings.GetValueOrDefault("pattern", "").AsString();
            string pattern = CompositeSourceAssets.Resolve(authored, projectRoot);
            int first = settings.GetValueOrDefault("first", 0).AsInt32();
            int last = settings.GetValueOrDefault("last", -1).AsInt32();
            var source = new MissingSource(node, "pattern", true, pattern, label, SourceType.Sequence, AuthoredPath: authored);
            MissingSource? endpoint = null;
            if (CompositeImageSequence.TryFrame(pattern, first, last, 1, 0, out string start) && start.Length > 0 && !Exists(start))
                endpoint = source with { Path = start, Label = label + " first frame" };
            else if (last > first && CompositeImageSequence.TryFrame(pattern, last, last, 1, 0, out string end) &&
                end.Length > 0 && !Exists(end))
                endpoint = source with { Path = end, Label = label + " last frame" };
            if (sequences != null && last >= first && start.Length > 0)
                sequences.Add(new SequenceScan(Context(source), pattern, first, last, endpoint == null ? null : Context(endpoint)));
            else if (endpoint != null) Record(endpoint);
        }
        if (project is CompositeGraph group)
        {
            ScanGraph(group);
            return missing.ToArray();
        }
        using var layers = project.Get("layers").AsGodotArray();
        foreach (var value in layers)
        {
            if (value.As<Resource>() is not { } layer) continue;
            string name = Text(layer, "name");
            var kind = (CompositeLayer.Kind)layer.Get("kind").AsInt32();
            using var options = layer.Get("settings").AsGodotDictionary();
            var linkedAssets = CompositeSourceAssets.Links(layer);
            for (int i = 0; i < linkedAssets.Length; i++)
            {
                string authored = linkedAssets[i];
                if (authored.Length == 0) continue;
                string resolved = CompositeSourceAssets.Resolve(authored, projectRoot);
                if (!Exists(resolved) && (resolved.Length == 0 || !resolved.StartsWith("uid://", StringComparison.Ordinal) ||
                    !ResourceLoader.Exists(resolved)))
                    Record(new MissingSource(layer, CompositeSourceAssets.Property, true,
                        resolved.Length > 0 ? resolved : authored, name + " source asset", SourceType.EditableAsset,
                        AuthoredPath: authored, AssetIndex: i));
            }
            bool live = options.GetValueOrDefault("live_scene", false).AsBool();
            if (kind == CompositeLayer.Kind.Video) Check(layer, "source_path", false, name, SourceType.Video);
            else if (kind == CompositeLayer.Kind.LinkedComposition)
                Check(layer, "source_path", false, name, SourceType.Composition);
            else if (live && kind is CompositeLayer.Kind.Cgi or CompositeLayer.Kind.Vfx)
                Check(layer, "source_path", false, name, SourceType.Scene);
            else if (kind is CompositeLayer.Kind.Image or CompositeLayer.Kind.Cgi or CompositeLayer.Kind.Vfx or CompositeLayer.Kind.Mask)
            {
                if (layer.Get("source_image").AsGodotObject() == null)
                    Check(layer, "source_path", false, name, SourceType.Raster);
                if (kind == CompositeLayer.Kind.Mask)
                {
                    Check(layer, LinkedMatte, true, name, SourceType.Composition);
                    foreach (var frame in CompositePaintedMatte.Frames(options))
                        Check(layer, frame.Key, true, $"{name} · painted mask {frame.Time:F3} s", SourceType.Raster);
                }
            }
            Check(layer, "tracking_path", true, name + " tracking", SourceType.Tracking);
        }
        using var graphs = project.Get("graphs").AsGodotArray();
        foreach (var value in graphs)
            if (value.As<Resource>() is CompositeGraph graph) ScanGraph(graph);
        return missing.ToArray();

        void ScanGraph(CompositeGraph graph)
        {
            if (scanned.Count >= 128 || !scanned.Add(graph.GetInstanceId())) return;
            foreach (var node in graph.nodes.OfType<CompositeGraphNode>())
            {
                string label = graph.name + " / " + node.kind;
                switch (node.kind)
                {
                    case "Image Source": Check(node, "path", true, label, SourceType.Raster); break;
                    case "Patch Repair" when node.settings.GetValueOrDefault("mode", 0).AsInt32() == 2:
                        Check(node, CompositingEvaluator.LocalInpaintPath, true, label, SourceType.InpaintModel);
                        break;
                    case CompositeImageSequence.Kind: CheckSequence(node, label); break;
                    case "Depth Map": Check(node, "path", true, label, SourceType.Depth); break;
                    case "Lens Correction":
                        Check(node, "tracking_path", true, label, SourceType.Calibration);
                        break;
                    case CompositeWarpNodes.Tracked:
                    case "Reference Plane Depth":
                        Check(node, "tracking_path", true, label, SourceType.Tracking);
                        break;
                    case CompositeLinkedGroup.Kind:
                        Check(node, CompositeLinkedGroup.Path, true, label, SourceType.Group, graph);
                        var stored = node.settings.GetValueOrDefault(CompositeLinkedGroup.Embedded, default(Variant));
                        if (stored.VariantType == Variant.Type.Object && stored.AsGodotObject() is CompositeGraph embedded)
                            ScanGraph(embedded);
                        break;
                }
            }
        }
    }
}
