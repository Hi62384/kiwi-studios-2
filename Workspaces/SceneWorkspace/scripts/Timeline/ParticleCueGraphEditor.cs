using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

internal sealed partial class ParticleCueGraphEditor
{
    private static readonly Color EventColor = new("81e3cc");
    private static readonly Color NumberColor = new("f3c37c");
    private static readonly Color ScalarColor = new("8dcaff");
    private static readonly Color BooleanColor = new("cca6ef");

    private static Color PortColor(int type) => type switch
    {
        1 => EventColor, 3 => ScalarColor, 4 => BooleanColor, 5 => new Color("#bb98f5"),
        6 => new Color("#f6bd83"), 7 => new Color("#f29dbe"), 8 => new Color("#e5db83"),
        9 => new Color("#8fd4b1"), 10 => new Color("#7fbadf"), 11 => new Color("#ed8bd0"), 12 => new Color("#c6a1ed"), 13 => new Color("#88dfef"), 14 => new Color("#a7b4ff"), 15 => new Color("#ff9ec8"), 16 => new Color("#ffd2a0"), 17 => new Color("#a4e5ac"), 18 => new Color("#d4b2ff"), ParticleCueGraph.IntegerPort => new Color("#f8cb84"),
        ParticleCueGraph.Vector2Port => new Color("#83d0be"), ParticleCueGraph.EventActorPort => new Color("#f0a679"),
        ParticleCueGraph.EventResourcePort => new Color("#bba2eb"), _ => NumberColor
    };

    private readonly ActorTimeline _model;
    private readonly ActorData _actor;
    private readonly ActorDefinition _definition;
    private readonly Node _dialog;
    private readonly GraphEdit _graph = new() { Name = "ParticleGraph", SizeFlagsVertical = Control.SizeFlags.ExpandFill };
    private VBoxContainer? _nodeFields;
    private bool _inspectorQueued;
    private readonly Label _status = new() { TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
    private readonly Button _bake = new() { Text = "Bake Events", TooltipText = "Save the compiled cue schedule with the actor." };
    private readonly Button _clearBake = new() { Text = "Clear Bake" };
    private string _sourcePath;
    private readonly Action? _sourceSaved;
    private readonly bool _embedded;
    private long _savedDraftHash;
    internal string SourcePath => _sourcePath;
    internal bool Dirty { get; private set; }
    internal event Action? SourceStateChanged;
    internal event Action? ApplyRequested;
    internal Func<string, bool>? OpenGraphTab { get; set; }
    private string _savedSourceHash = "";
    private bool _changing;

    internal static void Open(Window owner, ActorTimeline model, ActorData actor, ActorDefinition definition)
    {
        if (owner.GetNodeOrNull<AcceptDialog>("ParticleCueGraph") is { } existing) existing.PopupCentered();
        else _ = new ParticleCueGraphEditor(owner, model, actor, definition);
    }

    private ParticleCueGraphEditor(Node owner, ActorTimeline model, ActorData actor, ActorDefinition definition,
        string sourcePath = "", Action? sourceSaved = null, string sourceWindow = "SharedParticleCueGraph", bool embedded = false)
    {
        _model = model;
        _actor = actor;
        _definition = definition;
        _sourcePath = sourcePath;
        _sourceSaved = sourceSaved;
        _embedded = embedded;
        Dirty = embedded && sourcePath.Length == 0;
        using (var initial = Stack()) _savedDraftHash = GD.Hash(initial);
        if (sourcePath.Length > 0) _savedSourceHash = Godot.FileAccess.GetSha256(sourcePath);
        var window = embedded ? null : new AcceptDialog
        {
            Name = sourcePath.Length == 0 ? "ParticleCueGraph" : sourceWindow,
            Title = sourcePath.Length == 0 ? "Particle Event Graph" : sourcePath.GetFile(),
            OkButtonText = "Done"
        };
        _dialog = (Node?)window ?? owner;
        _dialog.SetMeta("particle_source_path", sourcePath);
        if (window != null) owner.AddChild(window);
        var layout = new VBoxContainer { CustomMinimumSize = embedded ? Vector2.Zero : new Vector2(810, 500) };
        _dialog.AddChild(layout);
        var header = new HBoxContainer();
        layout.AddChild(header);
        var file = new MenuButton { Name = "ParticleGraphMenu", Text = "Graph" };
        header.AddChild(file);
        if (embedded || _sourcePath.Length > 0) file.GetPopup().AddItem(embedded ? "Save" : "Save shared source", 8);
        file.GetPopup().AddItem(embedded ? "Save As…" : _sourcePath.Length == 0 ? "Save graph…" : "Save copy…", 1);
        file.GetPopup().AddItem("Load graph…", 2);
        file.GetPopup().AddItem("Save selected nodes…", 3);
        file.GetPopup().AddItem("Insert graph…", 4);
        file.GetPopup().AddSeparator();
        file.GetPopup().AddItem("Save graph variant…", 5);
        file.GetPopup().AddItem("Revert to base graph", 6);
        file.GetPopup().AddItem("Link shared subgraph…", 7);
        file.GetPopup().AddSeparator();
        file.GetPopup().AddItem("Save Graph to Super Clipboard", 9);
        file.GetPopup().AddItem("Load Graph from Super Clipboard…", 10);
        file.AboutToPopup += () =>
        {
            using var stack = Stack();
            using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
            file.GetPopup().SetItemDisabled(file.GetPopup().GetItemIndex(6),
                graph.GetValueOrDefault("variant_source", "").AsString().Length == 0);
        };
        file.GetPopup().IdPressed += command =>
        {
            if (command is 1 or 3) SaveGraph(command == 3, adoptPath: embedded && command == 1);
            else if (command is 2 or 4) LoadGraph(command == 4);
            else if (command == 5) SaveVariant();
            else if (command == 6) RevertToBase();
            else if (command == 7) ChooseLinkedGraph(null);
            else if (command == 8) SaveDocument();
            else if (command == 9)
            {
                using var graph = CopyForScene();
                if (graph != null && KiwiSuperClipboardService.active() is { } clipboard)
                    clipboard.quick_save(graph, _actor.display_name + " Graph");
            }
            else if (command == 10) LoadGraph(false, fromClipboard: true);
        };
        var add = new Button { Name = "AddParticleGraphNode", Text = "＋ Node…", TooltipText = "Find a graph node. Press Space in the graph to open the library." };
        header.AddChild(add);
        add.Pressed += () => BrowseNodes(new Vector2(42, 42));
        AddGraphEditMenu(header);
        var delete = new Button { Text = "Delete selected" };
        header.AddChild(delete);
        delete.Pressed += () => Delete(_graph.GetChildren().OfType<GraphElement>().Where(node => node.Selected).Select(node => node.Name.ToString()));
        if (embedded)
        {
            var bindings = new Button { Text = "Emitter Slots…" };
            header.AddChild(bindings);
            bindings.Pressed += BrowseEmitterSlots;
            var preview = new Button { Text = "Effect Preview…" };
            header.AddChild(preview);
            preview.Pressed += () => ParticleGraphPreviewWindow.Open(_dialog, _definition, _model, Stack);
            var apply = new Button { Text = "Use in Scene…" };
            header.AddChild(apply);
            apply.Pressed += () => ApplyRequested?.Invoke();
        }
        header.AddChild(_bake);
        header.AddChild(_clearBake);
        if (_sourcePath.Length > 0 || embedded)
        {
            var undo = new Button { Text = "Undo" };
            var redo = new Button { Text = "Redo" };
            header.AddChild(undo);
            header.AddChild(redo);
            undo.Pressed += _model.undo;
            redo.Pressed += _model.redo;
        }
        _bake.Pressed += () => Change(data =>
        {
            using var baked = ParticleCueGraph.Bake(data);
            data[ParticleCueGraph.BakeProperty] = baked;
            return true;
        }, false);
        _clearBake.Pressed += () => Change(data => data.Remove(ParticleCueGraph.BakeProperty), false);
        _status.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        header.AddChild(_status);
        if (embedded)
        {
            var split = new HSplitContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
            layout.AddChild(split);
            _graph.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            split.AddChild(_graph);
            var scroll = new ScrollContainer
            {
                CustomMinimumSize = new Vector2(275, 0), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            split.AddChild(scroll);
            _nodeFields = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            scroll.AddChild(_nodeFields);
            _graph.NodeSelected += _ => QueueNodeFields();
            _graph.NodeDeselected += _ => QueueNodeFields();
        }
        else layout.AddChild(_graph);
        BuildMonitor(header, layout);
        _graph.ConnectionRequest += (from, output, to, input) => Wire(new(from.ToString(), (int)output, to.ToString(), (int)input), true);
        _graph.DisconnectionRequest += (from, output, to, input) => Wire(new(from.ToString(), (int)output, to.ToString(), (int)input), false);
        _graph.DeleteNodesRequest += ids => Delete(ids.Select(id => id.ToString()));
        _graph.PopupRequest += at => BrowseNodes(at);
        _graph.ConnectionToEmpty += (from, port, at) => BrowseNodes(at, new PortOrigin(from.ToString(), (int)port, true));
        _graph.ConnectionFromEmpty += (to, port, at) => BrowseNodes(at, new PortOrigin(to.ToString(), (int)port, false));
        _graph.CopyNodesRequest += CopyNodes;
        _graph.PasteNodesRequest += () => InsertNodes(_copiedNodes, _graph.GetLocalMousePosition());
        _graph.DuplicateNodesRequest += DuplicateSelected;
        _graph.GuiInput += input =>
        {
            if (input is not InputEventKey { Pressed: true, Echo: false, CtrlPressed: false, AltPressed: false } key ||
                key.Keycode is not (Key.Space or Key.F)) return;
            _graph.AcceptEvent();
            if (key.Keycode == Key.Space) BrowseNodes(_graph.GetLocalMousePosition());
            else FrameGraph(!key.ShiftPressed);
        };
        _graph.EndNodeMove += StorePositions;
        _graph.RightDisconnects = true;
        if (window != null)
        {
            window.Confirmed += window.QueueFree;
            window.Canceled += window.QueueFree;
        }
        var refresh = Callable.From(() =>
        {
            if (embedded)
            {
                using var current = Stack();
                Dirty = _sourcePath.Length == 0 || GD.Hash(current) != _savedDraftHash;
                SourceStateChanged?.Invoke();
            }
            Rebuild();
        });
        _model.Connect(ActorTimeline.SignalName.changed, refresh);
        _dialog.TreeExiting += () =>
        {
            _copiedNodes?.Dispose();
            if (GodotObject.IsInstanceValid(_model) && _model.IsConnected(ActorTimeline.SignalName.changed, refresh))
                _model.Disconnect(ActorTimeline.SignalName.changed, refresh);
            if ((embedded || _sourcePath.Length > 0) && GodotObject.IsInstanceValid(_model))
            {
                _model.ReleaseHistory();
                var actors = _model.actors.ToArray();
                _model.actors.Clear();
                foreach (var actorData in actors) actorData.Dispose();
                _model.Dispose();
            }
        };
        Rebuild();
        RestoreSavedView();
        window?.PopupCentered(new Vector2I(850, 560));
    }

    private Settings Stack()
    {
        var raw = _actor.get_value(ParticleEmitterStack.Property);
        return raw.VariantType == Variant.Type.Dictionary ? raw.AsGodotDictionary() : new Settings();
    }

    private async void SaveGraph(bool selectedOnly, bool adoptPath = false, Action? saved = null)
    {
        using var stack = Stack();
        using var data = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        using var copied = selectedOnly ? CaptureNodes() : null;
        using var selectedNodes = copied != null ? ParticleCueGraph.Nodes(copied) : null;
        var selection = selectedOnly ? selectedNodes?.Keys.Select(key => key.AsString()).ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal) : null;
        using var asset = CaptureEditorAsset(data, stack, selection);
        if (copied != null && copied.TryGetValue("comments", out var comments)) asset.graph["comments"] = comments;
        if (!asset.IsValid())
        {
            _status.Text = selectedOnly ? "Select graph nodes before saving them." : "Add a valid node before saving the graph.";
            return;
        }
        await SaveGraphFile(asset, selectedOnly ? " Nodes" : "", adoptPath, saved);
    }

    private void SaveVariant()
    {
        ChooseGraph("Choose the variant's base graph", async path =>
        {
            using var parent = ResourceLoader.Load<ParticleEventGraphAsset>(path);
            using var stack = Stack();
            using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
            using var edited = CaptureEditorAsset(graph, stack);
            using var asset = parent == null ? null : ParticleEventGraphAsset.Derive(parent, edited);
            if (asset == null)
            {
                _status.Text = "Choose a valid base graph and keep at least one node in the variant.";
                return;
            }
            await SaveGraphFile(asset, " Variant");
        });
    }

    private async Task SaveGraphFile(ParticleEventGraphAsset asset, string suffix, bool adoptPath = false, Action? saved = null)
    {
        var answer = await GodotRequest.Resolve(_dialog, ActorProjectResourceSaveDialog.pick(_dialog,
            "Save particle graph", _actor.display_name + suffix, "tres", false, new[] { "tres", "res" }, asset));
        if (!ProjectFileThumbnailRequest.Current(_dialog) || answer.VariantType != Variant.Type.Dictionary) return;
        using var result = answer.AsGodotDictionary();
        if (result.GetValueOrDefault("cancelled", true).AsBool()) return;
        string path = result["path"].AsString();
        string destination = ProjectSettings.GlobalizePath(path).SimplifyPath();
        using (var resolved = asset.Resolve())
        {
            if (resolved == null || !ParticleLinkedSubgraph.Acyclic(resolved.graph, path))
            {
                _status.Text = "The shared graph would be recursive or exceeds the nesting limit.";
                return;
            }
        }
        for (ParticleEventGraphAsset? parent = asset.base_graph; parent != null; parent = parent.base_graph)
            if (ProjectSettings.GlobalizePath(parent.ResourcePath).SimplifyPath().Equals(destination, StringComparison.OrdinalIgnoreCase))
            {
                _status.Text = "Save the variant to a different file from its base graph.";
                return;
            }
        var error = ResourceSaver.Save(asset, path);
        _status.Text = error == Error.Ok ? "Graph saved." : $"Could not save graph ({error}).";
        if (error == Error.Ok)
        {
            ParticleLinkedSubgraph.Updated();
            LocalProjectFilesystem.update_root_folder();
            if (adoptPath) MarkSaved(path);
            saved?.Invoke();
        }
    }

    private void ChooseGraph(string title, Action<string> usePath, bool fromClipboard = false)
    {
        using var property = ActorProperty.create("particle_graph_asset", "Particle graph", "");
        property.options["extensions"] = new[] { "tres", "res" };
        property.options["native_resource_types"] = new[] { nameof(ParticleEventGraphAsset) };
        var picker = ActorProjectFilePicker.open(_dialog, property, title, fromClipboard);
        picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(path =>
        {
            if (ProjectFileThumbnailRequest.Current(_dialog) && path.Length > 0 && path != ActorProjectFilePicker.EMPTY_RESOURCE)
                usePath(path);
        }), (uint)(GodotObject.ConnectFlags.OneShot | GodotObject.ConnectFlags.Deferred));
    }

    private void LoadGraph(bool insert, bool fromClipboard = false)
    {
        ChooseGraph("Choose particle graph", path =>
        {
            if (_embedded && !insert && OpenGraphTab is { } open)
            {
                if (!open(path)) Notice("The chosen graph could not be opened.");
                return;
            }
            using var loaded = ResourceLoader.Load<ParticleEventGraphAsset>(path, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
            using var asset = loaded?.Resolve();
            if (asset == null)
            {
                _status.Text = "The graph or its base file could not be opened.";
                return;
            }
            ApplyAsset(asset, insert, loaded!.inherits_graph ? path : "");
        }, fromClipboard);
    }

    private void RevertToBase()
    {
        using var stack = Stack();
        using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        string path = graph.GetValueOrDefault("variant_source", "").AsString();
        using var variant = path.Length == 0 || !Godot.FileAccess.FileExists(path) ? null :
            ResourceLoader.Load<ParticleEventGraphAsset>(path, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        using var source = variant?.base_graph?.Resolve();
        if (source == null) { _status.Text = "The variant's base graph is unavailable."; return; }
        ApplyAsset(source, false, path);
    }

    private void ChooseLinkedGraph(string? existingId, Vector2? placement = null)
    {
        ChooseGraph("Choose a shared particle subgraph", path =>
        {
            using var asset = ParticleLinkedSubgraph.Load(path);
            if (asset == null) { _status.Text = "Could not open the shared graph."; return; }
            using var stack = Stack();
            using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
            var emitters = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, raw) in rows)
            {
                if (raw.VariantType != Variant.Type.Dictionary) continue;
                using var row = raw.AsGodotDictionary();
                emitters[key.AsString()] = row.GetValueOrDefault("title", "Emitter").AsString();
            }
            var sources = _model.actors.Where(ParticleEventGraphAsset.IsSceneSource)
                .ToDictionary(actor => actor.id, actor => actor.display_name, StringComparer.Ordinal);
            using var emitterBindings = ParticleLinkedSubgraph.Match(asset.emitters, emitters, "");
            using var sceneBindings = ParticleLinkedSubgraph.Match(asset.scene_sources, sources, ParticleLinkedSubgraph.MissingSource);
            var markers = _model.Markers.ToDictionary(marker => marker.id, marker => marker.caption, StringComparer.Ordinal);
            using var markerBindings = ParticleLinkedSubgraph.Match(asset.scene_markers, markers, "");
            string message = "Shared graph linked.";
            bool changed = Change(data =>
            {
                using var nodes = ParticleCueGraph.Nodes(data);
                if (existingId == null && nodes.Count >= ParticleCueGraph.MaximumNodes) return false;
                string id = existingId ?? "n" + ActorData.new_id();
                if (existingId != null && !nodes.ContainsKey(id)) return false;
                using var row = existingId == null ? new Settings() : nodes[id].AsGodotDictionary();
                if (existingId == null)
                    row["position"] = placement ?? (_graph.ScrollOffset + Vector2.One * 32) / _graph.Zoom;
                row["kind"] = ParticleCueGraph.LinkedGraphKind;
                row["graph_path"] = path;
                row[ParticleLinkedSubgraph.Field(false)] = emitterBindings;
                row[ParticleLinkedSubgraph.Field(true)] = sceneBindings;
                row[ParticleLinkedSubgraph.MarkerField] = markerBindings;
                nodes[id] = row;
                data["nodes"] = nodes;
                if (ParticleLinkedSubgraph.Acyclic(data)) return true;
                message = "The shared graph contains a cycle or exceeds the nesting limit.";
                return false;
            }, true);
            _status.Text = changed || message != "Shared graph linked." ? message : "There is no room for another node.";
        });
    }

    private void OpenSource(string path)
    {
        if (_embedded && OpenGraphTab is { } open)
        {
            if (!open(path)) Notice("Could not open the shared source.");
            return;
        }
        if (!TryOpenSource(_dialog, _definition, path, Rebuild))
            _status.Text = "Could not open the shared source.";
    }

    private static string SourceWindowName(string path) => "SharedParticleCueGraph_" + ParticleLinkedSubgraph.Identity(path).Sha256Text();

    internal static bool TryOpenSource(Node owner, ActorDefinition definition, string path, Action? sourceSaved = null,
        bool standalone = false)
    {
        string windowName = standalone ? SourceWindowName(path) : "SharedParticleCueGraph";
        if (owner.GetNodeOrNull<AcceptDialog>(windowName) is { } existing && !existing.IsQueuedForDeletion())
        {
            if (existing.GetMeta("particle_source_path", "").AsString() != path) return false;
            existing.PopupCentered();
            return true;
        }
        using var asset = ParticleLinkedSubgraph.Load(path);
        if (asset == null) return false;
        _ = BuildSourceEditor(owner, definition, path, asset, sourceSaved, windowName, embedded: false);
        return true;
    }

    internal static ParticleCueGraphEditor BuildSourceEditor(Node owner, ActorDefinition definition, string path,
        ParticleEventGraphAsset asset, Action? sourceSaved, string windowName, bool embedded)
    {
        var scratch = new ActorTimeline();
        var actor = definition.create_actor();
        actor.display_name = path.Length > 0 ? path.GetFile().GetBaseName() : "Untitled VFX Graph";
        using var rows = new Settings();
        foreach (var (key, title) in asset.emitters) rows[key] = new Settings { ["title"] = title };
        using var stack = new Settings
        {
            ["rows"] = rows, ["order"] = asset.emitters.Keys.Select(key => key.AsString()).ToArray(),
            ["graph"] = asset.graph
        };
        actor.set_value(ParticleEmitterStack.Property, stack);
        scratch.actors.Add(actor);
        foreach (var (id, title) in asset.scene_sources)
            scratch.actors.Add(new ActorData { id = id.AsString(), display_name = title.AsString(), type_id = "basic_shape" });
        foreach (var (id, title) in asset.scene_markers)
            scratch.Markers.Add(new SceneTimelineMarker { id = id.AsString(), caption = title.AsString() });
        return new ParticleCueGraphEditor(owner, scratch, actor, definition, path, sourceSaved, windowName, embedded);
    }

    internal void SaveDocument(Action? saved = null)
    {
        if (_sourcePath.Length == 0)
        {
            SaveGraph(false, adoptPath: _embedded, saved: saved);
            return;
        }
        if (!Godot.FileAccess.FileExists(_sourcePath) || Godot.FileAccess.GetSha256(_sourcePath) != _savedSourceHash)
        {
            _status.Text = "The source file changed. Reopen it or save a copy.";
            return;
        }
        using var original = ResourceLoader.Load<ParticleEventGraphAsset>(_sourcePath, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        if (original == null) { _status.Text = "The graph source could not be read."; return; }
        using var stack = Stack();
        using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        using var edited = CaptureEditorAsset(graph, stack);
        if (!edited.IsValid() || !ParticleLinkedSubgraph.Acyclic(edited.graph, _sourcePath))
        {
            _status.Text = "Keep at least one valid node and remove any recursive links.";
            return;
        }
        using var variant = original.inherits_graph && original.base_graph != null
            ? ParticleEventGraphAsset.Derive(original.base_graph, edited) : null;
        var output = original.inherits_graph ? variant : edited;
        if (output == null) { _status.Text = "The base graph is unavailable."; return; }
        output.graph_id = original.graph_id;
        var error = ResourceSaver.Save(output, _sourcePath);
        if (error != Error.Ok) { _status.Text = $"Could not save shared source ({error})."; return; }
        ParticleLinkedSubgraph.Updated();
        LocalProjectFilesystem.update_root_folder();
        _status.Text = "Shared source saved.";
        MarkSaved(_sourcePath);
        _sourceSaved?.Invoke();
        saved?.Invoke();
    }

    internal void SaveAs() => SaveGraph(false, adoptPath: _embedded);
    internal void Undo() => _model.undo();
    internal void Redo() => _model.redo();

    internal ParticleEventGraphAsset? CopyForScene()
    {
        using var stack = Stack();
        using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        var asset = CaptureEditorAsset(graph, stack);
        if (asset.IsValid() && ParticleLinkedSubgraph.Acyclic(asset.graph)) return asset;
        asset.Dispose();
        Notice("Add a valid node and remove any recursive links before applying this graph.");
        return null;
    }

    internal void Notice(string message) => _status.Text = message;

    private void MarkSaved(string path)
    {
        _sourcePath = path;
        _savedSourceHash = Godot.FileAccess.GetSha256(path);
        using var current = Stack();
        _savedDraftHash = GD.Hash(current);
        Dirty = false;
        SourceStateChanged?.Invoke();
    }

    private async void MakeUnique(string id, string sourcePath)
    {
        using var asset = ParticleLinkedSubgraph.Load(sourcePath);
        if (asset == null) { _status.Text = "Could not open the shared source."; return; }
        asset.graph_id = ActorData.new_id();
        var response = await GodotRequest.Resolve(_dialog, ActorProjectResourceSaveDialog.pick(_dialog,
            "Save independent subgraph", sourcePath.GetFile().GetBaseName() + " Copy", "tres", false,
            new[] { "tres", "res" }, asset));
        if (!ProjectFileThumbnailRequest.Current(_dialog) || response.VariantType != Variant.Type.Dictionary) return;
        using var values = response.AsGodotDictionary();
        if (values.GetValueOrDefault("cancelled", true).AsBool()) return;
        string path = values["path"].AsString();
        if (ParticleLinkedSubgraph.Identity(path).Equals(ParticleLinkedSubgraph.Identity(sourcePath), StringComparison.OrdinalIgnoreCase) ||
            !ParticleLinkedSubgraph.Acyclic(asset.graph, path))
        {
            _status.Text = "Choose a different file that does not introduce a recursive link.";
            return;
        }
        bool changed = Change(data =>
        {
            using var nodes = ParticleCueGraph.Nodes(data);
            if (!nodes.TryGetValue(id, out var raw)) return false;
            using var row = raw.AsGodotDictionary();
            if (row.GetValueOrDefault("graph_path", "").AsString() != sourcePath) return false;
            var error = ResourceSaver.Save(asset, path);
            if (error != Error.Ok) { _status.Text = $"Could not save the independent copy ({error})."; return false; }
            row["graph_path"] = path;
            ParticleLinkedSubgraph.Updated();
            LocalProjectFilesystem.update_root_folder();
            return true;
        }, true);
        if (changed) _status.Text = "This node now uses the independent copy.";
    }

    private void ApplyAsset(ParticleEventGraphAsset asset, bool insert, string variantPath)
    {
        using var stack = Stack();
        using var rebound = asset.Rebind(_model, stack, out int missing);
        string failure = "";
        bool applied = Change(graph =>
        {
            if (insert) return ParticleEventGraphAsset.Insert(graph, rebound, (_graph.ScrollOffset + Vector2.One * 32) / _graph.Zoom, out failure);
            graph.Clear();
            foreach (var (key, value) in rebound) graph[key] = value;
            if (variantPath.Length > 0) graph["variant_source"] = variantPath;
            return true;
        }, true);
        _status.Text = !applied ? (failure.Length > 0 ? failure : "Could not load the graph.") : missing > 0
            ? $"Reassign {missing} missing bindings" : insert ? "Nodes inserted." : "Graph loaded.";
    }

    private bool Change(Func<Settings, bool> apply, bool rebuild)
        => EditStack(stack =>
        {
            using var data = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
            if (!apply(data)) return false;
            stack["graph"] = data;
            return true;
        }, rebuild);

    private bool EditStack(Func<Settings, bool> apply, bool rebuild)
    {
        if (_changing || _model.actor_for_id(_actor.id) != _actor) return false;
        using var current = Stack();
        using var stack = current.Duplicate(true);
        if (!apply(stack)) return false;
        _changing = true;
        try { _model.edit_property(_actor, _definition, ParticleEmitterStack.Property, stack); }
        finally { _changing = false; }
        if (rebuild) Rebuild();
        else
        {
            using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
            UpdateBake(graph);
        }
        return true;
    }

    private void UpdateBake(Settings graph)
    {
        using var nodes = ParticleCueGraph.Nodes(graph);
        bool hasBake = graph.ContainsKey(ParticleCueGraph.BakeProperty);
        bool current = hasBake && ParticleCueGraph.HasCurrentBake(graph);
        _bake.Text = hasBake && !current ? "Rebake Events" : "Bake Events";
        _bake.Disabled = nodes.Count == 0 || current;
        _clearBake.Visible = hasBake;
        _status.Text = current ? "Saved event schedule" : hasBake ? "Live events · rebake to update the saved schedule" : "";
    }

    private void AddNode(int kind, Vector2 placement, PortOrigin? origin)
    {
        string id = "n" + ActorData.new_id();
        bool changed = Change(data =>
        {
            using var nodes = ParticleCueGraph.Nodes(data);
            if (nodes.Count >= ParticleCueGraph.MaximumNodes) return false;
            if (kind is ParticleCueGraph.GraphOutputKind or ParticleCueGraph.SecondsOutputKind or ParticleCueGraph.TintOutputKind or ParticleCueGraph.OffsetOutputKind or ParticleCueGraph.AmountOutputKind or ParticleCueGraph.NumberOutputKind or ParticleCueGraph.VectorOutputKind or ParticleCueGraph.ColorOutputKind or ParticleCueGraph.BooleanOutputKind or ParticleCueGraph.DirectionOutputKind or ParticleCueGraph.TransformOutputKind or ParticleCueGraph.EnergyOutputKind or ParticleCueGraph.EventNumberOutputKind or ParticleCueGraph.EventVectorOutputKind or ParticleCueGraph.EventColorOutputKind &&
                ParticleEventGraphAsset.HasOutput(nodes, kind)) return false;
            using var added = new Settings { ["kind"] = kind, ["position"] = placement };
            nodes[id] = added;
            if (origin is { } open)
            {
                var possible = PortMatch(kind, open);
                if (possible < 0) return false;
                var edge = AuthoredEdge(open.FromOutput ? new(open.Node, open.Port, id, possible)
                    : new(id, possible, open.Node, open.Port));
                var edges = ParticleCueGraph.Edges(data);
                if (!ParticleCueGraph.CanConnect(nodes, edges, edge)) return false;
                edges.Add(edge);
                ParticleEventGraphAsset.WriteEdges(data, edges);
            }
            data["nodes"] = nodes;
            return true;
        }, true);
        if (!changed) _status.Text = origin.HasValue
            ? "Could not add a compatible connection at this port."
            : "The graph is full or already has a shared output.";
        else SelectNodes([id]);
    }

    private void Wire(ParticleCueGraph.Edge edge, bool connect)
    {
        var authored = AuthoredEdge(edge);
        bool refreshRoutes = edge != authored;
        using (var current = Stack())
        using (var graph = current.GetValueOrDefault("graph", new Settings()).AsGodotDictionary())
        using (var nodes = ParticleCueGraph.Nodes(graph))
        {
            if (nodes.TryGetValue(authored.To, out var raw) && raw.VariantType == Variant.Type.Dictionary)
            {
                using var target = raw.AsGodotDictionary();
                refreshRoutes |= ParticleCueGraph.InputType(target.GetValueOrDefault("kind", -1).AsInt32(), authored.Input) == 18;
            }
        }
        bool changed = Change(data =>
        {
            using var nodes = ParticleCueGraph.Nodes(data);
            var edges = ParticleCueGraph.Edges(data);
            if (connect)
            {
                if (!ParticleCueGraph.CanConnect(nodes, edges, authored)) return false;
                edges.Add(authored);
            }
            else if (!edges.Remove(authored)) return false;
            ParticleEventGraphAsset.WriteEdges(data, edges);
            return ParticleLinkedSubgraph.Acyclic(data, _sourcePath);
        }, refreshRoutes);
        if (changed)
        {
            _status.Text = "";
            if (!refreshRoutes)
            {
                if (connect) _graph.ConnectNode(edge.From, edge.Output, edge.To, edge.Input);
                else _graph.DisconnectNode(edge.From, edge.Output, edge.To, edge.Input);
            }
        }
        else if (connect) _status.Text = "That port is incompatible, occupied, or creates a loop.";
    }

    private void Delete(IEnumerable<string> ids)
    {
        var removed = new HashSet<string>(ids, StringComparer.Ordinal);
        if (removed.Count == 0) return;
        Change(data =>
        {
            using var nodes = ParticleCueGraph.Nodes(data);
            using var comments = GraphComments(data);
            foreach (string id in removed)
            {
                nodes.Remove(id);
                comments.Remove(CommentId(id));
            }
            foreach (var value in comments.Values)
            {
                if (value.VariantType != Variant.Type.Dictionary) continue;
                using var comment = value.AsGodotDictionary();
                comment["members"] = comment.GetValueOrDefault("members", Array.Empty<string>()).AsStringArray()
                    .Where(id => !removed.Contains(id)).ToArray();
            }
            data["nodes"] = nodes;
            var edges = ParticleCueGraph.Edges(data);
            edges.RemoveAll(edge => removed.Contains(edge.From) || removed.Contains(edge.To));
            ParticleEventGraphAsset.WriteEdges(data, edges);
            return true;
        }, true);
    }

    private void StorePositions()
    {
        Change(data =>
        {
            using var nodes = ParticleCueGraph.Nodes(data);
            bool changed = false;
            foreach (var control in _graph.GetChildren().OfType<GraphNode>())
            {
                if (!control.Visible || control.HasMeta(CommentMeta)) continue;
                if (!nodes.TryGetValue(control.Name.ToString(), out var raw)) continue;
                using var node = raw.AsGodotDictionary();
                if (node.GetValueOrDefault("position", Vector2.Zero).AsVector2().IsEqualApprox(control.PositionOffset)) continue;
                node["position"] = control.PositionOffset;
                changed = true;
            }
            return StoreCommentPositions(data) || changed;
        }, false);
    }

    private void Set(string id, string key, Variant value)
    {
        Change(data =>
        {
            using var nodes = ParticleCueGraph.Nodes(data);
            if (!nodes.TryGetValue(id, out var raw)) return false;
            using var node = raw.AsGodotDictionary();
            node[key] = value;
            return true;
        }, false);
    }

    private void Rebuild()
    {
        if (_changing || _dialog.IsQueuedForDeletion()) return;
        if (_model.actor_for_id(_actor.id) != _actor) { _dialog.QueueFree(); return; }
        var selection = _graph.GetChildren().OfType<GraphElement>()
            .Where(item => item.Selected && !item.IsQueuedForDeletion())
            .Select(item => item.HasMeta(CommentMeta) ? item.GetMeta(CommentMeta).AsString() : item.Name.ToString()).ToArray();
        _graph.ClearConnections();
        RemoveCommentVisuals();
        foreach (var node in _graph.GetChildren().OfType<GraphNode>())
        {
            _graph.RemoveChild(node);
            node.QueueFree();
        }
        using var stack = Stack();
        using var data = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        UpdateBake(data);
        using var nodes = ParticleCueGraph.Nodes(data);
        using var emitters = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        var order = stack.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray();
        foreach (var entry in nodes)
        {
            if (entry.Value.VariantType != Variant.Type.Dictionary) continue;
            using var node = entry.Value.AsGodotDictionary();
            BuildNode(entry.Key.AsString(), node, emitters, order);
        }
        var valid = new List<ParticleCueGraph.Edge>();
        foreach (var edge in ParticleCueGraph.Edges(data))
        {
            if (!ParticleCueGraph.CanConnect(nodes, valid, edge)) continue;
            valid.Add(edge);
        }
        BuildComments(data, nodes, valid);
        foreach (var authored in valid)
        {
            var drawn = VisibleEdge(authored);
            if (drawn is { } edge) _graph.ConnectNode(edge.From, edge.Output, edge.To, edge.Input);
        }
        SelectNodes(selection);
    }

    private void QueueNodeFields()
    {
        if (_nodeFields == null || _inspectorQueued) return;
        _inspectorQueued = true;
        Callable.From(() =>
        {
            _inspectorQueued = false;
            if (!GodotObject.IsInstanceValid(_nodeFields) || _dialog.IsQueuedForDeletion()) return;
            var fields = _nodeFields!;
            foreach (Node child in fields.GetChildren())
            {
                fields.RemoveChild(child);
                child.QueueFree();
            }
            var selection = _graph.GetChildren().OfType<GraphNode>().FirstOrDefault(item => item.Selected);
            if (selection == null)
            {
                fields.AddChild(new Label { Text = "Select a node to edit its properties." });
                return;
            }
            if (selection.HasMeta(CommentMeta))
            {
                string group = selection.GetMeta(CommentMeta).AsString();
                var expand = new Button { Text = "Expand “" + selection.Title + "”" };
                fields.AddChild(expand);
                expand.Pressed += () => ToggleGroup(group);
                return;
            }
            string id = selection.Name.ToString();
            using var stack = Stack();
            using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
            using var nodes = ParticleCueGraph.Nodes(graph);
            using var emitters = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
            if (!nodes.TryGetValue(id, out var raw) || raw.VariantType != Variant.Type.Dictionary) return;
            using var selected = raw.AsGodotDictionary();
            fields.AddChild(new Label { Text = selection.Title, Modulate = EventColor });
            BuildNode(id, selected, emitters, stack.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray(), fields);
        }).CallDeferred();
    }

    private void BuildNode(string id, Settings data, Settings emitters, string[] order, Control? inspector = null)
    {
        int kind = data.GetValueOrDefault("kind", 0).AsInt32();
        if (kind < 0 || kind >= ParticleCueGraph.Names.Length) return;
        var visual = inspector == null ? new GraphNode
        {
            Name = id,
            Title = data.GetValueOrDefault("label", ParticleCueGraph.Names[kind]).AsString(),
            PositionOffset = data.GetValueOrDefault("position", Vector2.Zero).AsVector2()
        } : null;
        if (visual != null)
        {
            _graph.AddChild(visual);
            bool compact = _embedded || data.GetValueOrDefault("collapsed", false).AsBool();
            var fold = new Button
            {
                Flat = true, Text = compact ? "▸" : "▾", TooltipText = "Collapse or expand node fields",
                Visible = !_embedded && !ParticleCueGraph.IsReroute(kind)
            };
            visual.GetTitlebarHBox().AddChild(fold);
            fold.Pressed += () =>
            {
                Set(id, "collapsed", !compact);
                Rebuild();
            };
            if (compact) Callable.From(() =>
            {
                if (!GodotObject.IsInstanceValid(visual) || visual.IsQueuedForDeletion()) return;
                foreach (var field in visual.GetChildren().OfType<Control>())
                {
                    field.Visible = field.HasMeta("vfx_port_row") && field.GetMeta("vfx_port_row").AsBool();
                    for (int i = 1; i < field.GetChildCount(); i++)
                        if (field.GetChild(i) is Control child) child.Hide();
                }
                visual.ResetSize();
            }).CallDeferred();
        }
        Control node = (Control?)visual ?? inspector!;
        HBoxContainer Row(string text, int input = 0, int output = 0)
        {
            int slot = node.GetChildCount();
            var row = new HBoxContainer { CustomMinimumSize = new Vector2(160, 26) };
            row.SetMeta("vfx_port_row", input > 0 || output > 0);
            node.AddChild(row);
            row.AddChild(new Label
            {
                Text = text, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, TooltipText = text
            });
            visual?.SetSlot(slot, input > 0, input, PortColor(input), output > 0, output, PortColor(output));
            return row;
        }
        if (ParticleCueGraph.IsReroute(kind))
        {
            int connectionType = ParticleCueGraph.InputType(kind, 0);
            Row(ParticleCueGraph.Names[kind][8..], connectionType, connectionType);
            return;
        }
        void Number(Control row, string key, double fallback, double minimum, double maximum, double step)
        {
            var input = new DragNumber { MinValue = minimum, MaxValue = maximum, Step = step, CustomMinimumSize = new Vector2(75, 0) };
            input.SetValueNoSignal(data.GetValueOrDefault(key, fallback).AsDouble());
            row.AddChild(input);
            input.ValueChanged += value => { if (!input.Get("dragging").AsBool()) Set(id, key, value); };
            input.Connect("drag_committed", Callable.From<double>(value => Set(id, key, value)));
        }
        void CurveControl()
        {
            var original = ParticleCueGraph.ReadCurve(data);
            var plot = new ActorValueCurve
            {
                editable = true, curve = original == null ? ActorValueCurve.preset("Linear") : (Curve)original.Duplicate(),
                CustomMinimumSize = new Vector2(190, 118),
                TooltipText = "Click to add a point. Drag points or tangent handles. Right-click to remove a point."
            };
            node.AddChild(plot);
            Curve? before = null;
            plot.edit_started += () =>
            {
                before?.Dispose();
                before = (Curve?)plot.curve?.Duplicate();
            };
            plot.edit_committed += () =>
            {
                if (plot.curve == null) return;
                if (plot.curve.PointCount > ParticleCueGraph.MaximumCurvePoints)
                {
                    plot.curve = before;
                    before = null;
                    plot.QueueRedraw();
                    return;
                }
                using var saved = (Curve)plot.curve.Duplicate();
                Set(id, "curve", saved);
            };
            plot.TreeExiting += () => before?.Dispose();
            var controls = Row("");
            var tangents = new Button { Text = "Reset tangents" };
            controls.AddChild(tangents);
            tangents.Pressed += plot.reset_tangents;
            var linear = new Button { Text = "Linear" };
            controls.AddChild(linear);
            linear.Pressed += () =>
            {
                plot.cancel_edit();
                plot.curve = ActorValueCurve.preset("Linear");
                plot.QueueRedraw();
                using var saved = (Curve)plot.curve.Duplicate();
                Set(id, "curve", saved);
            };
        }
        void EmitterPicker(string label, string key, int input = 0, int output = 0)
        {
            var picker = new OptionButton { FitToLongestItem = false, CustomMinimumSize = new Vector2(120, 0) };
            Row(label, input, output).AddChild(picker);
            picker.AddItem("Choose…");
            picker.SetItemMetadata(0, "");
            string selected = data.GetValueOrDefault(key, "").AsString();
            foreach (string emitter in order)
            {
                if (!emitters.TryGetValue(emitter, out var raw) || raw.VariantType != Variant.Type.Dictionary) continue;
                using var settings = raw.AsGodotDictionary();
                picker.AddItem(settings.GetValueOrDefault("title", "Emitter").AsString());
                picker.SetItemMetadata(picker.ItemCount - 1, emitter);
                if (selected == emitter) picker.Select(picker.ItemCount - 1);
            }
            picker.ItemSelected += index => Set(id, key, picker.GetItemMetadata((int)index).AsString());
        }

        if (kind is ParticleCueGraph.EventActorReferenceKind or ParticleCueGraph.EventResourceReferenceKind)
        {
            Row(kind == ParticleCueGraph.EventActorReferenceKind ? "Recorded source actor" : "Recorded asset reference",
                0, ParticleCueGraph.OutputType(kind, 0));
            return;
        }
        if (kind is ParticleCueGraph.EventActorMatchesKind or ParticleCueGraph.EventResourceMatchesKind)
        {
            bool asset = kind == ParticleCueGraph.EventResourceMatchesKind;
            Row(asset ? "Event resource / Matches" : "Event actor / Matches", ParticleCueGraph.InputType(kind, 0), 13);
            var expected = Row(asset ? "Expected asset" : "Expected scene actor", ParticleCueGraph.InputType(kind, 1));
            if (asset)
            {
                string path = data.GetValueOrDefault("resource_path", "").AsString();
                var pick = new Button { Text = path.Length == 0 ? "Choose asset…" : path.GetFile() };
                expected.AddChild(pick);
                pick.Pressed += () =>
                {
                    using var property = ActorProperty.create("event_resource", "Event resource", "");
                    property.options["extensions"] = ParticlePresetDependencies.Extensions(ParticlePresetDependencies.Kind.EventResource);
                    var picker = ActorProjectFilePicker.open(_dialog, property, "Choose the asset to match", false);
                    picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(selected =>
                    {
                        if (!ProjectFileThumbnailRequest.Current(_dialog) || selected.Length == 0) return;
                        string next = selected == ActorProjectFilePicker.EMPTY_RESOURCE ? "" :
                            ProjectAssetReference.Encode(selected, ProjectAssetReference.Root());
                        Set(id, "resource_path", next);
                        if (GodotObject.IsInstanceValid(pick)) pick.Text = next.Length == 0 ? "Choose asset…" : next.GetFile();
                    }), (uint)(GodotObject.ConnectFlags.OneShot | GodotObject.ConnectFlags.Deferred));
                };
            }
            return;
        }
        if (kind == ParticleCueGraph.GraphResourceReferenceKind)
        {
            string path = data.GetValueOrDefault("resource_path", "").AsString();
            var choose = new Button { Text = path.Length == 0 ? "Choose graph…" : path.GetFile() };
            Row("Graph asset", 0, 18).AddChild(choose);
            choose.Pressed += () => ChooseGraph("Choose VFX graph resource", selected =>
            {
                using var asset = ParticleLinkedSubgraph.Load(selected);
                if (asset == null) { Notice("The graph resource could not be opened."); return; }
                if (!Change(graph =>
                {
                    using var nodes = ParticleCueGraph.Nodes(graph);
                    if (!nodes.TryGetValue(id, out var raw)) return false;
                    using var row = raw.AsGodotDictionary();
                    row["resource_path"] = selected;
                    return ParticleLinkedSubgraph.Acyclic(graph, _sourcePath);
                }, true)) Notice("The graph resource creates a cycle or exceeds the nesting limit.");
            });
            return;
        }

        if (kind == ParticleCueGraph.LinkedGraphKind)
        {
            Row("Trigger / Event output", 1, 1);
            Row("Seconds input / output", 2, 2);
            Row("Random tint input / output", 11, 11);
            Row("Random offset input / output", 12, 12);
            Row("Random amount input / output", 8, 8);
            Row("Number input / output", 3, 3);
            Row("Vector3 input / output", 5, 5);
            Row("Color input / output", 7, 7);
            Row("Boolean input / output", 4, 4);
            Row("Direction input / output", 9, 9);
            Row("Transform input / output", 10, 10);
            Row("Event energy input / output", 6, 6);
            Row("Event number input / output", 13, 13);
            Row("Event vector input / output", 14, 14);
            Row("Event color input / output", 15, 15);
            using var authoredStack = Stack();
            using var authoredGraph = authoredStack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
            using var authoredNodes = ParticleCueGraph.Nodes(authoredGraph);
            var resourceInputs = ParticleLinkedSubgraph.ValidInputs(authoredGraph, authoredNodes);
            bool wired = resourceInputs.ContainsKey((id, 15));
            string path = ParticleLinkedSubgraph.EffectivePath(authoredNodes, resourceInputs, id, data.GetValueOrDefault("graph_path", "").AsString());
            var replace = new Button { Text = path.Length == 0 ? "Choose graph…" : path.GetFile(), Disabled = wired,
                TooltipText = wired ? "The resource input overrides the authored file. Disconnect to choose a local source." : "Choose a different shared graph" };
            Row("Shared file / resource", 18).AddChild(replace);
            Row("Integer input / output", ParticleCueGraph.IntegerPort, ParticleCueGraph.IntegerPort);
            Row("Vector2 input / output", ParticleCueGraph.Vector2Port, ParticleCueGraph.Vector2Port);
            replace.Pressed += () => ChooseLinkedGraph(id);
            var open = new Button { Text = "Edit Source" };
            var unique = new Button { Text = "Make Unique", Disabled = wired };
            var actions = Row("");
            actions.AddChild(open);
            actions.AddChild(unique);
            open.Pressed += () => OpenSource(path);
            unique.Pressed += () => MakeUnique(id, path);
            using var asset = ParticleLinkedSubgraph.Load(path);
            if (asset == null) { Row("Shared graph unavailable"); return; }
            foreach (bool sceneSource in new[] { false, true })
            {
                var ports = sceneSource ? asset.scene_sources : asset.emitters;
                using var mappings = ParticleLinkedSubgraph.Bindings(data, sceneSource);
                foreach (var (key, name) in ports)
                {
                    string original = key.AsString();
                    var picker = new OptionButton { FitToLongestItem = false, CustomMinimumSize = new Vector2(125, 0) };
                    Row(name.AsString()).AddChild(picker);
                    string absent = sceneSource ? ParticleLinkedSubgraph.MissingSource : "";
                    string selected = mappings.GetValueOrDefault(original, absent).AsString();
                    picker.AddItem("Unassigned");
                    picker.SetItemMetadata(0, absent);
                    void AddBinding(string target, string title)
                    {
                        picker.AddItem(title);
                        int index = picker.ItemCount - 1;
                        picker.SetItemMetadata(index, target);
                        if (selected == target) picker.Select(index);
                    }
                    if (sceneSource)
                    {
                        foreach (var actor in _model.actors.Where(ParticleEventGraphAsset.IsSceneSource))
                            AddBinding(actor.id, actor.display_name);
                    }
                    else
                    {
                        foreach (string emitter in order)
                        {
                            if (!emitters.TryGetValue(emitter, out var raw) || raw.VariantType != Variant.Type.Dictionary) continue;
                            using var settings = raw.AsGodotDictionary();
                            AddBinding(emitter, settings.GetValueOrDefault("title", "Emitter").AsString());
                        }
                    }
                    picker.ItemSelected += index => Change(graph =>
                    {
                        using var nodes = ParticleCueGraph.Nodes(graph);
                        if (!nodes.TryGetValue(id, out var raw)) return false;
                        using var nodeData = raw.AsGodotDictionary();
                        using var bindings = ParticleLinkedSubgraph.Bindings(nodeData, sceneSource);
                        bindings[original] = picker.GetItemMetadata((int)index);
                        nodeData[ParticleLinkedSubgraph.Field(sceneSource)] = bindings;
                        return true;
                    }, false);
                }
            }
            using var markerBindings = ParticleLinkedSubgraph.Bindings(data, ParticleLinkedSubgraph.MarkerField);
            foreach (var (key, name) in asset.scene_markers)
            {
                string source = key.AsString();
                var picker = new OptionButton { FitToLongestItem = false, CustomMinimumSize = new Vector2(125, 0) };
                Row(name.AsString() + " (marker)").AddChild(picker);
                picker.AddItem("Unassigned");
                picker.SetItemMetadata(0, "");
                string selected = markerBindings.GetValueOrDefault(source, "").AsString();
                foreach (var (marker, time) in _model.ActiveMarkers().OrderBy(entry => entry.Time))
                {
                    int index = picker.ItemCount;
                    picker.AddItem($"{marker.caption} · {time:F3}s");
                    picker.SetItemMetadata(index, marker.id);
                    if (selected == marker.id) picker.Select(index);
                }
                picker.ItemSelected += index => Change(graph =>
                {
                    using var nodes = ParticleCueGraph.Nodes(graph);
                    if (!nodes.TryGetValue(id, out var raw)) return false;
                    using var nodeData = raw.AsGodotDictionary();
                    using var bindings = ParticleLinkedSubgraph.Bindings(nodeData, ParticleLinkedSubgraph.MarkerField);
                    bindings[source] = picker.GetItemMetadata((int)index);
                    nodeData[ParticleLinkedSubgraph.MarkerField] = bindings;
                    return true;
                }, false);
            }
            return;
        }
        if (kind == ParticleCueGraph.GraphInputKind)
        {
            Row("Incoming event", 0, 1);
            return;
        }
        if (kind == ParticleCueGraph.MergeEventsKind)
        {
            Row("Event A", 1, 1).TooltipText = "Forward events from either input to the same downstream nodes.";
            Row("Event B", 1);
            return;
        }
        if (kind == ParticleCueGraph.MaterialGateKind)
        {
            Row("Recorded material event", 1, 1).TooltipText =
                "Only events with matching recorded metadata pass. Missing values never match a requested family, ID, name or surface.";
            var family = new OptionButton();
            Row("Debris VFX family").AddChild(family);
            foreach (string caption in ParticleCueGraph.MaterialFamilies) family.AddItem(caption);
            family.Select(Math.Clamp(data.GetValueOrDefault("material_family", 0).AsInt32(), 0, 4));
            family.ItemSelected += index => Set(id, "material_family", (int)index);
            Number(Row("Surface index (-1 = any)"), "material_surface", -1, -1, 4096, 1);
            void TextFilter(string label, string field)
            {
                var input = new LineEdit { Text = data.GetValueOrDefault(field, "").AsString(), MaxLength = 256,
                    PlaceholderText = "Any", CustomMinimumSize = new Vector2(120, 0),
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                Row(label).AddChild(input);
                input.TextSubmitted += value => Set(id, field, value.Trim());
                input.FocusExited += () => Set(id, field, input.Text.Trim());
            }
            TextFilter("Material name (exact)", "material_name");
            TextFilter("Material ID (exact)", "material_id");
            return;
        }
        if (kind == ParticleCueGraph.ImpactSpeedGateKind)
        {
            Row("Collision event", 1, 1);
            Number(Row("Minimum speed (m/s)", 3), "minimum_speed", .5, 0, 100000, .1);
            var maximum = Row("Maximum speed (m/s)", 3);
            maximum.TooltipText = "Use −1 for no upper limit.";
            Number(maximum, "maximum_speed", -1, -1, 100000, .1);
            return;
        }
        if (kind == ParticleCueGraph.GraphOutputKind)
        {
            Row("Send event to parent", 1);
            return;
        }
        if (kind == ParticleCueGraph.SecondsInputKind)
        {
            Number(Row("Default seconds", 0, 2), "seconds", .25, -1, 86400, .01);
            return;
        }
        if (kind == ParticleCueGraph.SecondsOutputKind)
        {
            Row("Return seconds to parent", 2);
            return;
        }
        if (kind == ParticleCueGraph.TintInputKind)
        {
            Row("Incoming random tint", 0, 11);
            return;
        }
        if (kind == ParticleCueGraph.TintOutputKind)
        {
            Row("Return random tint to parent", 11);
            return;
        }
        if (kind == ParticleCueGraph.OffsetInputKind)
        {
            Row("Incoming random offset", 0, 12);
            return;
        }
        if (kind == ParticleCueGraph.OffsetOutputKind)
        {
            Row("Return random offset to parent", 12);
            return;
        }
        if (kind == ParticleCueGraph.AmountInputKind)
        {
            Row("Incoming random amount", 0, 8);
            return;
        }
        if (kind == ParticleCueGraph.AmountOutputKind)
        {
            Row("Return random amount to parent", 8);
            return;
        }
        if (kind == ParticleCueGraph.NumberInputKind)
        {
            Number(Row("Default number", 0, 3), "a", 0, -100000, 100000, .001);
            return;
        }
        if (kind == ParticleCueGraph.NumberOutputKind)
        {
            Row("Return number to parent", 3);
            return;
        }
        if (kind == ParticleCueGraph.VectorInputKind)
        {
            Number(Row("Default X", 0, 5), "a", 0, -100000, 100000, .01);
            Number(Row("Default Y"), "b", 0, -100000, 100000, .01);
            Number(Row("Default Z"), "c", 0, -100000, 100000, .01);
            return;
        }
        if (kind == ParticleCueGraph.VectorOutputKind)
        {
            Row("Return vector to parent", 5);
            return;
        }
        if (kind == ParticleCueGraph.ColorOutputKind)
        {
            Row("Return color to parent", 7);
            return;
        }
        if (kind == ParticleCueGraph.BooleanInputKind)
        {
            var value = new CheckButton { ButtonPressed = data.GetValueOrDefault("value", false).AsBool() };
            Row("Default condition", 0, 4).AddChild(value);
            value.Toggled += enabled => Set(id, "value", enabled);
            return;
        }
        if (kind == ParticleCueGraph.BooleanOutputKind)
        {
            Row("Return boolean to parent", 4);
            return;
        }
        if (kind == ParticleCueGraph.BooleanLogicKind)
        {
            var operation = new OptionButton();
            foreach (string name in new[] { "AND", "OR", "XOR", "NOT A", "NAND", "NOR", "Equal" }) operation.AddItem(name);
            operation.Select(Math.Clamp(data.GetValueOrDefault("operation", 0).AsInt32(), 0, 6));
            Row("Logic", 0, 4).AddChild(operation);
            operation.ItemSelected += value => Set(id, "operation", (int)value);
            var first = new CheckButton { ButtonPressed = data.GetValueOrDefault("bool_a", false).AsBool() };
            var second = new CheckButton { ButtonPressed = data.GetValueOrDefault("bool_b", false).AsBool() };
            Row("A · default", 4).AddChild(first);
            Row("B · default", 4).AddChild(second);
            first.Toggled += value => Set(id, "bool_a", value);
            second.Toggled += value => Set(id, "bool_b", value);
            return;
        }
        if (kind == ParticleCueGraph.SelectNumberKind)
        {
            var condition = new CheckButton { ButtonPressed = data.GetValueOrDefault("condition", false).AsBool() };
            Row("Condition · default", 4, 3).AddChild(condition);
            condition.Toggled += value => Set(id, "condition", value);
            Number(Row("When true", 3), "a", 0, -100000, 100000, .001);
            Number(Row("When false", 3), "b", 0, -100000, 100000, .001);
            return;
        }
        if (kind == ParticleCueGraph.SelectSecondsKind)
        {
            var condition = new CheckButton { ButtonPressed = data.GetValueOrDefault("condition", false).AsBool() };
            Row("Condition · default", 4, 2).AddChild(condition);
            condition.Toggled += value => Set(id, "condition", value);
            Number(Row("When true (s)", 2), "seconds_a", 0, 0, 86400, .01);
            Number(Row("When false (s)", 2), "seconds_b", 0, 0, 86400, .01);
            return;
        }
        if (kind == ParticleCueGraph.SelectTransformKind)
        {
            var condition = new CheckButton { ButtonPressed = data.GetValueOrDefault("condition", false).AsBool() };
            Row("Condition · default", 4, 10).AddChild(condition);
            condition.Toggled += value => Set(id, "condition", value);
            Row("When true · identity if empty", 10);
            Row("When false · identity if empty", 10);
            return;
        }
        if (kind == ParticleCueGraph.SelectDirectionKind)
        {
            var condition = new CheckButton { ButtonPressed = data.GetValueOrDefault("condition", false).AsBool() };
            Row("Condition · default", 4, 9).AddChild(condition);
            condition.Toggled += value => Set(id, "condition", value);
            Row("When true · authored if empty", 9);
            Row("When false · authored if empty", 9);
            return;
        }
        if (kind == ParticleCueGraph.SelectEnergyKind)
        {
            var condition = new CheckButton { ButtonPressed = data.GetValueOrDefault("condition", false).AsBool() };
            Row("Condition · default", 4, 6).AddChild(condition);
            condition.Toggled += value => Set(id, "condition", value);
            Row("When true · no mapping if empty", 6);
            Row("When false · no mapping if empty", 6);
            return;
        }
        if (kind is ParticleCueGraph.SelectAmountVariationKind or ParticleCueGraph.SelectTintVariationKind or ParticleCueGraph.SelectOffsetVariationKind)
        {
            int type = kind == ParticleCueGraph.SelectAmountVariationKind ? 8 : kind == ParticleCueGraph.SelectTintVariationKind ? 11 : 12;
            var condition = new CheckButton { ButtonPressed = data.GetValueOrDefault("condition", false).AsBool() };
            Row("Condition · default", 4, type).AddChild(condition);
            condition.Toggled += value => Set(id, "condition", value);
            Row("When true · none if empty", type);
            Row("When false · none if empty", type);
            return;
        }
        if (kind is ParticleCueGraph.SelectVectorKind or ParticleCueGraph.SelectColorKind)
        {
            bool isVector = kind == ParticleCueGraph.SelectVectorKind;
            var condition = new CheckButton { ButtonPressed = data.GetValueOrDefault("condition", false).AsBool() };
            Row("Condition · default", 4, isVector ? 5 : 7).AddChild(condition);
            condition.Toggled += value => Set(id, "condition", value);
            foreach (bool first in new[] { true, false })
            {
                string name = first ? "When true" : "When false";
                if (isVector)
                {
                    string field = first ? "first" : "second";
                    var row = Row(name, 5);
                    foreach (char axis in "xyz") Number(row, field + "_" + axis, 0, -100000, 100000, .01);
                }
                else
                {
                    string field = first ? "color_a" : "color_b";
                    var color = new ColorPickerButton { Color = data.GetValueOrDefault(field, Colors.White).AsColor(), CustomMinimumSize = new Vector2(90, 0) };
                    Row(name, 7).AddChild(color);
                    color.PopupClosed += () => Set(id, field, color.Color);
                }
            }
            return;
        }
        if (kind == ParticleCueGraph.DirectionInputKind)
        {
            var selector = new OptionButton();
            Row("Default direction", 0, 9).AddChild(selector);
            foreach (string option in new[] { "Authored direction", "Surface normal", "Impact velocity", "Reflected impact", "Impact velocity and speed" })
                selector.AddItem(option);
            selector.Select(Math.Clamp(data.GetValueOrDefault("direction_source", -1).AsInt32() + 1, 0, 4));
            selector.TooltipText = "Used when the parent direction input is disconnected. Event directions require a scene event.";
            selector.ItemSelected += index => Set(id, "direction_source", (int)index - 1);
            return;
        }
        if (kind == ParticleCueGraph.DirectionOutputKind)
        {
            Row("Return direction to parent", 9);
            return;
        }
        if (kind == ParticleCueGraph.TransformOutputKind)
        {
            Row("Return transform to parent", 10);
            return;
        }
        if (kind == ParticleCueGraph.EnergyOutputKind)
        {
            Row("Return event energy to parent", 6);
            return;
        }
        if (kind == ParticleCueGraph.EventNumberInputKind)
        {
            Number(Row("Default event number", 0, 13), "event_value", 0, -100000, 100000, .001);
            return;
        }
        if (kind == ParticleCueGraph.StaticToEventNumberKind)
        {
            Number(Row("Static number → event number", 3, 13), "a", 0, -100000, 100000, .001);
            return;
        }
        if (kind is ParticleCueGraph.EventNumberOutputKind or ParticleCueGraph.EventVectorOutputKind or ParticleCueGraph.EventColorOutputKind)
        {
            Row("Return per-event value to parent", ParticleCueGraph.InputType(kind, 0));
            return;
        }
        if (kind is ParticleCueGraph.EventVectorKind or ParticleCueGraph.EventColorKind or ParticleCueGraph.EventVectorInputKind or ParticleCueGraph.EventColorInputKind)
        {
            bool color = kind is ParticleCueGraph.EventColorKind or ParticleCueGraph.EventColorInputKind;
            bool inlet = kind is ParticleCueGraph.EventVectorInputKind or ParticleCueGraph.EventColorInputKind;
            Row(color ? "RGBA per event" : "Vector3 per event", 0, color ? 15 : 14);
            string labels = color ? "RGBA" : "XYZ";
            for (int i = 0; i < labels.Length; i++)
                Number(Row(labels[i] + " · default", inlet ? 0 : 13), "abcd"[i].ToString(), color ? 1 : 0,
                    color ? 0 : -100000, color ? (i == 3 ? 1 : 8) : 100000, .001);
            return;
        }
        if (kind is ParticleCueGraph.SplitEventVectorKind or ParticleCueGraph.SplitEventColorKind)
        {
            bool color = kind == ParticleCueGraph.SplitEventColorKind;
            Row(color ? "Event color" : "Event vector", color ? 15 : 14);
            foreach (char channel in color ? "RGBA" : "XYZ") Row(channel.ToString(), 0, 13);
            return;
        }
        if (kind is ParticleCueGraph.EventSelectNumberKind or ParticleCueGraph.EventSelectVectorKind or ParticleCueGraph.EventSelectColorKind)
        {
            int type = kind == ParticleCueGraph.EventSelectNumberKind ? 13 :
                kind == ParticleCueGraph.EventSelectVectorKind ? 14 : 15;
            Number(Row("Condition > 0", 13, type), "condition", 0, -100000, 100000, .001);
            if (type == 13)
            {
                Number(Row("True value", type), "a", 1, -100000, 100000, .001);
                Number(Row("False value", type), "b", 0, -100000, 100000, .001);
            }
            else
            {
                Row("True value", type);
                Row("False value", type);
            }
            return;
        }
        if (kind is ParticleCueGraph.StaticToEventVectorKind or ParticleCueGraph.StaticToEventColorKind)
        {
            bool color = kind == ParticleCueGraph.StaticToEventColorKind;
            Row(color ? "Static color → event color" : "Static vector → event vector", color ? 7 : 5, color ? 15 : 14);
            return;
        }
        if (kind is ParticleCueGraph.EventVectorMathKind or ParticleCueGraph.EventVectorMeasureKind or ParticleCueGraph.EventColorMathKind)
        {
            bool color = kind == ParticleCueGraph.EventColorMathKind;
            bool measure = kind == ParticleCueGraph.EventVectorMeasureKind;
            int type = color ? 15 : 14;
            string[] operations = color ? ParticleCueGraph.EventColorOperations :
                measure ? ParticleCueGraph.VectorMeasurements : ParticleCueGraph.EventVectorOperations;
            var picker = new OptionButton();
            Row("Per-event calculation", 0, measure ? 13 : type).AddChild(picker);
            foreach (string label in operations) picker.AddItem(label);
            int operation = Math.Clamp(data.GetValueOrDefault("operation", 0).AsInt32(), 0, operations.Length - 1);
            picker.Select(operation);
            picker.ItemSelected += index => Set(id, "operation", (int)index);
            Row("A · required", type);
            Row("B · binary operations", type).TooltipText = "Not required for unary operations or vector scale.";
            if (!measure)
                Number(Row("Factor · scale or mix", 13), "factor", color || operation == 7 ? .5 : 1, -100000, 100000, .001);
            return;
        }
        if (kind == ParticleCueGraph.EventWeightedChoiceKind)
        {
            Row("Weighted choice per event", 0, 13).TooltipText =
                "Select one of four values using relative nonnegative weights. Zero or negative weights disable a choice; missing or all-zero weights suppress the result.";
            for (int i = 0; i < 4; i++)
            {
                string label = ((char)('A' + i)).ToString();
                Number(Row(label + " · value", 13), "choice_" + i, (i + 1) / 4.0, -100000, 100000, .001);
                Number(Row(label + " · weight", 13), "weight_" + i, 1, 0, 100000, .001);
            }
            Number(Row("Seed"), "seed", 1, -2147483648, 2147483647, 1);
            return;
        }
        if (kind is ParticleCueGraph.EventRandomNumberKind or ParticleCueGraph.EventRandomVectorKind or ParticleCueGraph.EventRandomColorKind)
        {
            bool scalar = kind == ParticleCueGraph.EventRandomNumberKind;
            bool color = kind == ParticleCueGraph.EventRandomColorKind;
            int type = scalar ? 13 : color ? 15 : 14;
            Row("Random value per event", 0, type).TooltipText =
                "Stable per-occurrence random value. Connect dynamic endpoints or edit the defaults below.";
            if (scalar)
            {
                Number(Row("First endpoint", type), "random_min", 0, -100000, 100000, .001);
                Number(Row("Last endpoint", type), "random_max", 1, -100000, 100000, .001);
            }
            else
            {
                Row("First endpoint", type);
                Row("Last endpoint", type);
                if (color)
                {
                    foreach (var (field, label, fallback) in new[] { ("color_a", "First color", Colors.Black),
                        ("color_b", "Last color", Colors.White) })
                    {
                        var picker = new ColorPickerButton { Color = data.GetValueOrDefault(field, fallback).AsColor(),
                            CustomMinimumSize = new Vector2(90, 0) };
                        Row(label).AddChild(picker);
                        picker.PopupClosed += () => Set(id, field, picker.Color);
                    }
                }
                else
                {
                    foreach (char axis in "xyz")
                        Number(Row("First " + char.ToUpperInvariant(axis)), "first_" + axis, 0, -100000, 100000, .001);
                    foreach (char axis in "xyz")
                        Number(Row("Last " + char.ToUpperInvariant(axis)), "last_" + axis, 1, -100000, 100000, .001);
                }
                var independent = new CheckButton { ButtonPressed = data.GetValueOrDefault("independent_channels", !color).AsBool(),
                    TooltipText = "Use independent random samples for each component instead of one shared interpolation factor." };
                Row("Independent components").AddChild(independent);
                independent.Toggled += value => Set(id, "independent_channels", value);
            }
            Number(Row("Levels (0–1 = continuous)"), "levels", 0, 0, 256, 1);
            Number(Row("Seed"), "seed", 1, -2147483648, 2147483647, 1);
            return;
        }
        if (kind == ParticleCueGraph.EventValueKind)
        {
            var picker = new OptionButton();
            Row("Per-event value", 0, 13).AddChild(picker);
            foreach (string label in ParticleCueGraph.EventMetrics) picker.AddItem(label);
            picker.Select(Math.Clamp(data.GetValueOrDefault("event_metric", 0).AsInt32(), 0, ParticleCueGraph.EventMetrics.Length - 1));
            picker.ItemSelected += index => Set(id, "event_metric", (int)index);
            Number(Row("Constant value"), "event_value", 1, -100000, 100000, .001);
            Number(Row("Random seed"), "seed", 1, 0, int.MaxValue, 1);
            return;
        }
        if (kind == ParticleCueGraph.EventMathKind)
        {
            var picker = new OptionButton();
            Row("Per-event operation", 0, 13).AddChild(picker);
            foreach (string label in ParticleCueGraph.EventMathOperations) picker.AddItem(label);
            picker.Select(Math.Clamp(data.GetValueOrDefault("operation", 0).AsInt32(), 0, ParticleCueGraph.EventMathOperations.Length - 1));
            picker.ItemSelected += index => Set(id, "operation", (int)index);
            Number(Row("A · unconnected default", 13), "a", 0, -100000, 100000, .001);
            Number(Row("B · unconnected default", 13), "b", 1, -100000, 100000, .001);
            return;
        }
        if (kind is ParticleCueGraph.OnceKind or ParticleCueGraph.CooldownKind or ParticleCueGraph.CounterKind or ParticleCueGraph.RateLimitKind)
        {
            Row("Event", 1, 1);
            if (kind is ParticleCueGraph.CooldownKind or ParticleCueGraph.RateLimitKind)
                Number(Row("Interval (seconds)", 2), "seconds", 1, .016, 86400, .016);
            if (kind is ParticleCueGraph.CounterKind or ParticleCueGraph.RateLimitKind)
            {
                Number(Row(kind == ParticleCueGraph.CounterKind ? "Every N events" : "Max events per interval",
                    ParticleCueGraph.IntegerPort), "count", 1, 1, 4096, 1);
            }
            return;
        }
        if (kind == ParticleCueGraph.EventBranchKind)
        {
            Row("Event / true (> 0)", 1, 1);
            Number(Row("Condition / false (≤ 0)", 13, 1), "event_value", 1, -100000, 100000, .001);
            return;
        }
        if (kind is ParticleCueGraph.IntegerKind or ParticleCueGraph.IntegerInputKind or ParticleCueGraph.NumberToIntegerKind)
        {
            Number(Row(kind == ParticleCueGraph.NumberToIntegerKind ? "Number (truncate toward zero)" : "Integer",
                ParticleCueGraph.InputType(kind, 0), ParticleCueGraph.IntegerPort), "a", 0, int.MinValue, int.MaxValue,
                kind == ParticleCueGraph.NumberToIntegerKind ? .001 : 1);
            return;
        }
        if (kind is ParticleCueGraph.CombineVector2Kind or ParticleCueGraph.Vector2InputKind)
        {
            Number(Row("X", ParticleCueGraph.InputType(kind, 0), ParticleCueGraph.Vector2Port), "a", 0, -100000, 100000, .001);
            Number(Row("Y", ParticleCueGraph.InputType(kind, 1)), "b", 0, -100000, 100000, .001);
            return;
        }
        if (kind == ParticleCueGraph.SplitVector2Kind)
        {
            Row("Vector2 / X", ParticleCueGraph.Vector2Port, 3);
            Row("Y", 0, 3);
            return;
        }
        if (kind is ParticleCueGraph.IntegerToNumberKind or ParticleCueGraph.IntegerOutputKind or ParticleCueGraph.Vector2OutputKind or
            ParticleCueGraph.Vector2ToVector3Kind or ParticleCueGraph.Vector3ToVector2Kind)
        {
            Row(ParticleCueGraph.Names[kind], ParticleCueGraph.InputType(kind, 0), ParticleCueGraph.OutputType(kind, 0));
            if (kind == ParticleCueGraph.Vector2ToVector3Kind) Number(Row("Z", 3), "c", 0, -100000, 100000, .001);
            return;
        }
        if (kind == ParticleCueGraph.ScalarKind)
        {
            Number(Row("Number", 0, 3), "a", 0, -100000, 100000, .001);
            return;
        }
        if (kind is ParticleCueGraph.MathKind or ParticleCueGraph.CompareKind)
        {
            bool compare = kind == ParticleCueGraph.CompareKind;
            var operations = compare ? ParticleCueGraph.CompareOperations : ParticleCueGraph.MathOperations;
            var selector = new OptionButton();
            Row("Operation", 0, compare ? 4 : 3).AddChild(selector);
            foreach (string option in operations) selector.AddItem(option);
            selector.Select(Math.Clamp(data.GetValueOrDefault("operation", 0).AsInt32(), 0, operations.Length - 1));
            Number(Row("A", 3), "a", 0, -100000, 100000, .001);
            var second = Row("B", 3);
            Number(second, "b", 1, -100000, 100000, .001);
            void Describe(long operation)
            {
                string label = !compare && operation is 21 or 22 ? "B · period" :
                    !compare && operation == 23 ? "B · threshold" :
                    !compare && operation is 7 or 9 or 10 or 11 or 12 or 13 or 14 or 15 or 16 or 18 or 19 or 20 or 24 or 25 or 26
                        ? "B · unused" : "B";
                var title = second.GetChild<Label>(0);
                title.Text = label;
                title.TooltipText = label;
            }
            Describe(selector.Selected);
            selector.ItemSelected += index => { Set(id, "operation", (int)index); Describe(index); };
            return;
        }
        if (kind == ParticleCueGraph.TimeScaleKind)
        {
            Number(Row("Seconds", 2, 2), "seconds", 1, 0, 86400, .01);
            Number(Row("Multiplier", 3), "b", 1, 0, 100000, .001);
            return;
        }
        if (kind == ParticleCueGraph.ClampKind)
        {
            Number(Row("Value", 3, 3), "a", 0, -100000, 100000, .001);
            Number(Row("Minimum", 3), "b", 0, -100000, 100000, .001);
            Number(Row("Maximum", 3), "c", 1, -100000, 100000, .001);
            return;
        }
        if (kind is ParticleCueGraph.CurveSampleKind or ParticleCueGraph.EventCurveKind)
        {
            int type = kind == ParticleCueGraph.EventCurveKind ? 13 : 3;
            Number(Row("Position", type, type), "curve_position", .5, 0, 1, .01);
            CurveControl();
            return;
        }
        if (kind == ParticleCueGraph.TimeCurveKind)
        {
            Number(Row("Seconds", 2, 2), "seconds", .5, 0, 86400, .01);
            Number(Row("Input duration"), "curve_input_length", 1, .001, 86400, .01);
            Number(Row("Output duration"), "curve_output_length", 1, 0, 86400, .01);
            CurveControl();
            return;
        }
        if (kind is ParticleCueGraph.RemapKind or ParticleCueGraph.EventRemapKind)
        {
            int type = kind == ParticleCueGraph.EventRemapKind ? 13 : 3;
            Number(Row("Value", type, type), "a", 0, -100000, 100000, .001);
            Number(Row("Input start", type), "b", 0, -100000, 100000, .001);
            Number(Row("Input end", type), "c", 1, -100000, 100000, .001);
            Number(Row("Output start", type), "d", 0, -100000, 100000, .001);
            Number(Row("Output end", type), "e", 1, -100000, 100000, .001);
            var clamp = new CheckButton { ButtonPressed = data.GetValueOrDefault("clamp_range", true).AsBool() };
            Row("Clamp to range").AddChild(clamp);
            clamp.Toggled += value => Set(id, "clamp_range", value);
            return;
        }
        if (kind == ParticleCueGraph.DistanceFalloffKind)
        {
            Number(Row("Distance", 3, 3), "a", 0, 0, 100000, .01);
            Number(Row("Full strength at", 3), "b", 0, 0, 100000, .01);
            Number(Row("Zero strength at", 3), "c", 10, 0, 100000, .01);
            Number(Row("Falloff exponent", 3), "d", 1, .05, 16, .01);
            return;
        }
        if (kind == ParticleCueGraph.CombineVectorKind)
        {
            Number(Row("X", 3, 5), "a", 0, -100000, 100000, .01);
            Number(Row("Y", 3), "b", 0, -100000, 100000, .01);
            Number(Row("Z", 3), "c", 0, -100000, 100000, .01);
            return;
        }
        if (kind == ParticleCueGraph.SplitVectorKind)
        {
            Row("Vector3", 5);
            Row("X", 0, 3);
            Row("Y", 0, 3);
            Row("Z", 0, 3);
            return;
        }
        if (kind == ParticleCueGraph.VectorMathKind)
        {
            var selector = new OptionButton();
            Row("Operation", 0, 5).AddChild(selector);
            foreach (string option in ParticleCueGraph.VectorOperations) selector.AddItem(option);
            selector.Select(Math.Clamp(data.GetValueOrDefault("operation", 0).AsInt32(), 0, selector.ItemCount - 1));
            Row("Vector A", 5);
            var second = Row("Vector B", 5);
            void Describe(long operation)
            {
                string label = operation is 9 or 13 ? "Vector B · normal" :
                    operation == 8 ? "Vector B · axis" :
                    operation == 14 ? "Vector B · maximum length" :
                    operation is 3 or 11 or 12 or 15 or 16 or 17 or 18 ? "Vector B · unused" : "Vector B";
                var title = second.GetChild<Label>(0);
                title.Text = label;
                title.TooltipText = label;
            }
            Describe(selector.Selected);
            selector.ItemSelected += index => { Set(id, "operation", (int)index); Describe(index); };
            return;
        }
        if (kind == ParticleCueGraph.ScaleVectorKind)
        {
            Row("Vector3", 5, 5);
            Number(Row("Multiplier", 3), "b", 1, -100000, 100000, .01);
            return;
        }
        if (kind is ParticleCueGraph.InterpolateKind or ParticleCueGraph.VectorMeasureKind)
        {
            bool interpolate = kind == ParticleCueGraph.InterpolateKind;
            string[] modes = interpolate ? ["Linear", "Smoothstep"] : ParticleCueGraph.VectorMeasurements;
            var selector = new OptionButton();
            Row("Operation", 0, 3).AddChild(selector);
            foreach (string mode in modes) selector.AddItem(mode);
            selector.Select(Math.Clamp(data.GetValueOrDefault("operation", 0).AsInt32(), 0, modes.Length - 1));
            selector.ItemSelected += index => Set(id, "operation", (int)index);
            if (interpolate)
            {
                Number(Row("Start", 3), "a", 0, -100000, 100000, .001);
                Number(Row("End", 3), "b", 1, -100000, 100000, .001);
                Number(Row("Progress", 3), "c", .5, 0, 1, .001);
            }
            else
            {
                Row("Vector A", 5);
                Row("Vector B", 5);
            }
            return;
        }
        if (kind == ParticleCueGraph.RotateVectorKind)
        {
            Row("Vector", 5, 5);
            Row("Axis", 5).TooltipText = "Defaults to the positive Y axis.";
            Number(Row("Degrees", 3), "degrees", 0, -36000, 36000, .01);
            return;
        }
        if (kind is ParticleCueGraph.ComposeTransformKind or ParticleCueGraph.TransformInputKind)
        {
            void Triple(HBoxContainer row, string field, double fallback)
            {
                foreach (char axis in "xyz")
                {
                    row.AddChild(new Label { Text = char.ToUpperInvariant(axis).ToString() });
                    Number(row, field + "_" + axis, fallback, -100000, 100000, .01);
                }
            }
            bool isInput = kind == ParticleCueGraph.TransformInputKind;
            Triple(Row(isInput ? "Default translation" : "Translation", isInput ? 0 : 5, 10), "translate", 0);
            Triple(Row(isInput ? "Default rotation (°)" : "Rotation (°)", isInput ? 0 : 5), "rotation", 0);
            Triple(Row(isInput ? "Default scale" : "Scale", isInput ? 0 : 5), "scale", 1);
            return;
        }
        if (kind == ParticleCueGraph.ActorReferenceKind)
        {
            var picker = new OptionButton { FitToLongestItem = false, CustomMinimumSize = new Vector2(130, 0) };
            Row("Actor", 0, 16).AddChild(picker);
            picker.AddItem("Choose…");
            picker.SetItemMetadata(0, "");
            string selected = data.GetValueOrDefault("source_actor", "").AsString();
            foreach (var actor in _model.actors.Where(ParticleEventGraphAsset.IsSceneSource))
            {
                int item = picker.ItemCount;
                picker.AddItem(actor.display_name);
                picker.SetItemMetadata(item, actor.id);
                if (selected == actor.id) picker.Select(item);
            }
            if (selected.Length > 0 && picker.Selected <= 0)
            {
                picker.AddItem("Missing source actor");
                picker.SetItemMetadata(picker.ItemCount - 1, selected);
                picker.Select(picker.ItemCount - 1);
            }
            picker.ItemSelected += index => Set(id, "source_actor", picker.GetItemMetadata((int)index).AsString());
            return;
        }
        if (kind == ParticleCueGraph.EmitterReferenceKind)
        {
            EmitterPicker("Emitter", "emitter", 0, 17);
            return;
        }
        if (kind is ParticleCueGraph.TransformVectorKind or ParticleCueGraph.TransformEventVectorKind)
        {
            int vectorType = kind == ParticleCueGraph.TransformEventVectorKind ? 14 : 5;
            Row("Vector", vectorType, vectorType);
            Row("Transform", 10);
            var mode = new OptionButton();
            mode.AddItem("Position");
            mode.AddItem("Direction");
            mode.Select(data.GetValueOrDefault("is_direction", false).AsBool() ? 1 : 0);
            Row("Apply to").AddChild(mode);
            mode.ItemSelected += index => Set(id, "is_direction", index == 1);
            var inverse = new CheckButton { ButtonPressed = data.GetValueOrDefault("inverse", false).AsBool() };
            Row("Inverse").AddChild(inverse);
            inverse.Toggled += enabled => Set(id, "inverse", enabled);
            return;
        }
        if (kind is ParticleCueGraph.EventEnergyKind or ParticleCueGraph.EnergyInputKind)
        {
            Row(kind == ParticleCueGraph.EnergyInputKind ? "Default event mapping" : "Amount multiplier", 0, 6).TooltipText =
                "Scales emission using a value from each triggering event.";
            var metric = new OptionButton();
            metric.AddItem("Event energy");
            metric.AddItem("Impact speed");
            metric.Select(data.GetValueOrDefault("energy_input_speed", false).AsBool() ? 1 : 0);
            Row("Measure").AddChild(metric);
            metric.ItemSelected += index => Set(id, "energy_input_speed", index == 1);
            Number(Row("Zero amount at"), "energy_from", 0, 0, 999999, .01);
            Number(Row("Full amount at"), "energy_to", 10, .01, 1000000, .01);
            var custom = new CheckButton { ButtonPressed = ParticleCueGraph.ReadCurve(data) != null };
            Row("Custom response").AddChild(custom);
            custom.Toggled += enabled => Change(graph =>
            {
                using var definitions = ParticleCueGraph.Nodes(graph);
                if (!definitions.TryGetValue(id, out var raw)) return false;
                using var definition = raw.AsGodotDictionary();
                if (enabled)
                {
                    using var curve = ActorValueCurve.preset("Linear");
                    definition["curve"] = curve;
                }
                else definition.Remove("curve");
                return true;
            }, true);
            if (custom.ButtonPressed) CurveControl();
            else Number(Row("Exponent"), "energy_curve", 1, .05, 8, .01);
            return;
        }
        if (kind is ParticleCueGraph.ColorKind or ParticleCueGraph.ColorInputKind)
        {
            var color = new ColorPickerButton { Color = data.GetValueOrDefault("color", Colors.White).AsColor(),
                CustomMinimumSize = new Vector2(90, 0) };
            Row(kind == ParticleCueGraph.ColorInputKind ? "Default color" : "Color", 0, 7).AddChild(color);
            color.PopupClosed += () => Set(id, "color", color.Color);
            return;
        }
        if (kind == ParticleCueGraph.MixColorKind)
        {
            Row("Color A", 7, 7);
            Row("Color B", 7);
            Number(Row("Mix", 3), "mix", .5, 0, 1, .01);
            return;
        }
        if (kind is ParticleCueGraph.GradientSampleKind or ParticleCueGraph.EventGradientKind)
        {
            bool perEvent = kind == ParticleCueGraph.EventGradientKind;
            Number(Row("Position", perEvent ? 13 : 3, perEvent ? 15 : 7), "gradient_position", .5, 0, 1, .01);
            using var fallback = new Gradient();
            var gradient = ParticleCueGraph.ReadGradient(data) ?? fallback;
            var preview = new GradientTexture1D { Gradient = (Gradient)gradient.Duplicate(), Width = 160 };
            node.AddChild(new TextureRect
            {
                Texture = preview, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale, CustomMinimumSize = new Vector2(0, 15)
            });
            void EditGradient(Action<Gradient> edit, bool rebuild = false) => Change(graph =>
            {
                using var definitions = ParticleCueGraph.Nodes(graph);
                if (!definitions.TryGetValue(id, out var raw)) return false;
                using var nodeData = raw.AsGodotDictionary();
                var original = ParticleCueGraph.ReadGradient(nodeData);
                using var next = original != null ? (Gradient)original.Duplicate() : new Gradient();
                edit(next);
                nodeData["gradient"] = next;
                if (!rebuild) preview.Gradient = next;
                return true;
            }, rebuild);
            var interpolation = new OptionButton();
            foreach (string mode in new[] { "Linear", "Constant", "Cubic" }) interpolation.AddItem(mode);
            interpolation.Select((int)gradient.InterpolationMode);
            Row("Interpolation").AddChild(interpolation);
            interpolation.ItemSelected += index => EditGradient(value => value.InterpolationMode = (Gradient.InterpolationModeEnum)index);
            int count = gradient.GetPointCount();
            for (int index = 0; index < count; index++)
            {
                int stop = index;
                var row = Row("Stop " + (stop + 1));
                float offset = gradient.GetOffset(stop);
                var position = new DragNumber
                {
                    Step = .001, MinValue = stop > 0 ? Math.Min(offset, gradient.GetOffset(stop - 1) + .001f) : 0,
                    MaxValue = stop + 1 < count ? Math.Max(offset, gradient.GetOffset(stop + 1) - .001f) : 1,
                    CustomMinimumSize = new Vector2(66, 0)
                };
                position.SetValueNoSignal(offset);
                row.AddChild(position);
                void Move(double value) => EditGradient(item => item.SetOffset(stop, (float)value), true);
                position.ValueChanged += value => { if (!position.Get("dragging").AsBool()) Move(value); };
                position.Connect("drag_committed", Callable.From<double>(Move));
                var color = new ColorPickerButton { Color = gradient.GetColor(stop), CustomMinimumSize = new Vector2(42, 0) };
                row.AddChild(color);
                color.PopupClosed += () => EditGradient(item => item.SetColor(stop, color.Color));
                var remove = new Button { Text = "−", TooltipText = "Remove stop", Disabled = count <= 2 };
                row.AddChild(remove);
                remove.Pressed += () => EditGradient(item => item.RemovePoint(stop), true);
            }
            var add = new Button { Text = "Add stop", Disabled = count >= ParticleCueGraph.MaximumStops };
            Row("").AddChild(add);
            add.Pressed += () => EditGradient(item =>
            {
                float widest = 0, midpoint = .5f;
                for (int index = 1; index < item.GetPointCount(); index++)
                {
                    float first = item.GetOffset(index - 1), last = item.GetOffset(index);
                    if (last - first <= widest) continue;
                    widest = last - first;
                    midpoint = (first + last) * .5f;
                }
                item.AddPoint(midpoint, item.Sample(midpoint));
            }, true);
            return;
        }
        if (kind == ParticleCueGraph.RandomAmountKind)
        {
            Row("Random multiplier", 0, 8).TooltipText = "Draws a stable emission multiplier for each event or repetition.";
            Number(Row("Minimum"), "random_min", .5, 0, 1, .01);
            Number(Row("Maximum"), "random_max", 1, 0, 1, .01);
            Number(Row("Levels (0–1 = continuous)"), "levels", 0, 0, 256, 1);
            Number(Row("Seed"), "seed", 1, -2147483648, 2147483647, 1);
            return;
        }
        if (kind == ParticleCueGraph.RandomTintKind)
        {
            Row("Random tint", 0, 11).TooltipText = "Choose a deterministic color between the endpoints for each event or repetition.";
            foreach (var (field, label) in new[] { ("color_a", "Color A"), ("color_b", "Color B") })
            {
                var picker = new ColorPickerButton { Color = data.GetValueOrDefault(field, Colors.White).AsColor(),
                    CustomMinimumSize = new Vector2(90, 0) };
                Row(label).AddChild(picker);
                picker.PopupClosed += () => Set(id, field, picker.Color);
            }
            var independent = new CheckButton { ButtonPressed = data.GetValueOrDefault("independent_channels", false).AsBool(),
                TooltipText = "Randomize each RGBA component independently within its two endpoint values." };
            Row("Independent channels").AddChild(independent);
            independent.Toggled += value => Set(id, "independent_channels", value);
            Number(Row("Seed"), "seed", 1, -2147483648, 2147483647, 1);
            return;
        }
        if (kind == ParticleCueGraph.RandomOffsetKind)
        {
            Row("Random local offset", 0, 12).TooltipText = "Sample a stable local offset inside the chosen shape per event.";
            var distribution = new OptionButton();
            foreach (string name in new[] { "Box", "Ellipsoid", "Ellipse (XY)", "Ellipsoid shell", "Ellipse outline (XY)", "Box surface" }) distribution.AddItem(name);
            distribution.Select(Math.Clamp(data.GetValueOrDefault("shape", 0).AsInt32(), 0, 5));
            distribution.TooltipText = "Outlines use scaled circular or spherical samples; spacing is not uniform when stretched.";
            Row("Distribution").AddChild(distribution);
            distribution.ItemSelected += value => Set(id, "shape", (int)value);
            foreach (string axis in new[] { "x", "y", "z" })
                Number(Row("Corner A " + axis.ToUpperInvariant()), "first_" + axis, 0, -100000, 100000, .01);
            foreach (string axis in new[] { "x", "y", "z" })
                Number(Row("Corner B " + axis.ToUpperInvariant()), "last_" + axis, 0, -100000, 100000, .01);
            Number(Row("Seed"), "seed", 1, -2147483648, 2147483647, 1);
            return;
        }
        if (kind == ParticleCueGraph.EventDirectionKind)
        {
            var selector = new OptionButton();
            Row("Direction", 0, 9).AddChild(selector);
            selector.AddItem("Surface normal");
            selector.AddItem("Impact velocity");
            selector.AddItem("Reflected impact");
            selector.AddItem("Impact velocity and speed");
            selector.TooltipText = "Reflection uses the recorded impact velocity and surface normal. Velocity and speed multiplies the emitter's speed by the recorded impact speed. Missing data keeps authored values.";
            selector.Select(Math.Clamp(data.GetValueOrDefault("direction_source", 0).AsInt32(), 0, 3));
            selector.ItemSelected += index => Set(id, "direction_source", (int)index);
            return;
        }
        if (kind == ParticleCueGraph.RandomDirectionKind)
        {
            Number(Row("Cone angle (°)", 0, 9), "cone_angle", 180, 0, 180, .5);
            Number(Row("World axis X"), "axis_x", 0, -100, 100, .01);
            Number(Row("World axis Y"), "axis_y", 1, -100, 100, .01);
            Number(Row("World axis Z"), "axis_z", 0, -100, 100, .01);
            Number(Row("Seed"), "seed", 1, -2147483648, 2147483647, 1);
            return;
        }
        if (kind == ParticleCueGraph.BranchKind)
        {
            Row("Event", 1);
            var fallback = new CheckButton { ButtonPressed = data.GetValueOrDefault("enabled", true).AsBool() };
            Row("Condition", 4).AddChild(fallback);
            fallback.TooltipText = "Default condition when the condition port is disconnected.";
            fallback.Toggled += value => Set(id, "enabled", value);
            Row("True", 0, 1);
            Row("False", 0, 1);
            return;
        }
        if (kind == ParticleCueGraph.ProbabilityGateKind)
        {
            Row("Pass event", 1, 1).TooltipText = "The same seed gives the same result each time you play or scrub the scene.";
            Number(Row("Chance"), "chance", .5, 0, 1, .01);
            Number(Row("Seed"), "seed", 1, -2147483648, 2147483647, 1);
            return;
        }
        if (kind == ParticleCueGraph.NativeSubEmitterKind)
        {
            Row(ParticleCueGraph.SupportsSubEmitters ? "GPU → GPU, CPU → CPU, CPU → GPU bursts" : "CPU → CPU or CPU → GPU bursts");
            Row("CPU→GPU: one-shot bursts and supported native GPU tails. Inherit velocity with fixed child speed/direction (or zero speed); use CPU conversion for random/directed-mesh inheritance or GPU→CPU routes.");
            EmitterPicker("Parent emitter", "source_emitter", 17);
            EmitterPicker("Secondary emitter", "emitter", 17);
            var trigger = new OptionButton();
            Row("Trigger").AddChild(trigger);
            foreach (string label in ParticleCueGraph.SubEmitterTriggers) trigger.AddItem(label);
            trigger.Select(Math.Clamp(data.GetValueOrDefault("trigger", 4).AsInt32(), 1, 4) - 1);
            var interval = Row("Interval (s)");
            Number(interval, "seconds", .15, .0167, 60, .01);
            var count = Row("Particles per event");
            Number(count, "count", 1, 1, 32, 1);
            void UpdateTrigger()
            {
                interval.Visible = trigger.Selected == 0;
                count.Visible = trigger.Selected != 0;
            }
            trigger.ItemSelected += index => { Set(id, "trigger", index + 1); UpdateTrigger(); };
            UpdateTrigger();
            var inherit = new CheckButton { ButtonPressed = data.GetValueOrDefault("inherit_velocity", false).AsBool() };
            Row("Inherit velocity").AddChild(inherit);
            inherit.Toggled += enabled => Set(id, "inherit_velocity", enabled);
            return;
        }
        if (kind == 4)
        {
            Number(Row("Seconds", 0, 2), "seconds", .25, -1, 86400, .01);
            return;
        }
        if (kind == 6)
        {
            Row("Scene event / actor reference", 16, 1);
            var actorPicker = new OptionButton { FitToLongestItem = false, CustomMinimumSize = new Vector2(130, 0) };
            var sourceRow = Row("Source actor");
            sourceRow.AddChild(actorPicker);
            actorPicker.AddItem("Choose...");
            actorPicker.SetItemMetadata(0, "");
            string selectedActor = data.GetValueOrDefault("source_actor", "").AsString();
            foreach (var actor in _model.actors.Where(ParticleEventGraphAsset.IsSceneSource))
            {
                int item = actorPicker.ItemCount;
                actorPicker.AddItem(actor.display_name);
                actorPicker.SetItemMetadata(item, actor.id);
                if (selectedActor == actor.id) actorPicker.Select(item);
            }
            if (selectedActor.Length > 0 && actorPicker.Selected <= 0)
            {
                actorPicker.AddItem("Missing source actor");
                actorPicker.SetItemMetadata(actorPicker.ItemCount - 1, selectedActor);
                actorPicker.Select(actorPicker.ItemCount - 1);
            }
            actorPicker.ItemSelected += index => Set(id, "source_actor", actorPicker.GetItemMetadata((int)index).AsString());
            var markerRow = Row("Timeline marker");
            var markerPicker = new OptionButton { FitToLongestItem = false, CustomMinimumSize = new Vector2(130, 0) };
            markerRow.AddChild(markerPicker);
            markerPicker.AddItem("Choose...");
            markerPicker.SetItemMetadata(0, "");
            string markerId = data.GetValueOrDefault("marker_id", "").AsString();
            foreach (var (marker, time) in _model.ActiveMarkers().OrderBy(entry => entry.Time))
            {
                int item = markerPicker.ItemCount;
                markerPicker.AddItem($"{marker.caption} · {time:F3}s");
                markerPicker.SetItemMetadata(item, marker.id);
                if (markerId == marker.id) markerPicker.Select(item);
            }
            if (markerId.Length > 0 && markerPicker.Selected == 0)
            {
                markerPicker.AddItem("Missing marker");
                markerPicker.SetItemMetadata(markerPicker.ItemCount - 1, markerId);
                markerPicker.Select(markerPicker.ItemCount - 1);
            }
            markerPicker.ItemSelected += index => Set(id, "marker_id", markerPicker.GetItemMetadata((int)index).AsString());
            var types = new OptionButton();
            Row("Event type").AddChild(types);
            string eventKind = data.GetValueOrDefault("event_kind", "").AsString();
            void ShowSource(string code)
            {
                markerRow.Visible = code == "timeline_marker";
                sourceRow.Visible = !markerRow.Visible;
            }
            ShowSource(eventKind);
            foreach (var (caption, code) in new[] { ("Any destruction event", ""), ("Fracture", "fracture"),
                ("Impact", "impact"), ("Collision", "collision"), ("Secondary fracture", "secondary"), ("Lightning", "lightning"),
                ("Weather override changes", "weather_override_key"), ("Rain starts at override key", "rain_override_key"),
                ("Wind threshold at override key", "wind_override_key"),
                ("Source clip starts", "clip_start"), ("Source clip ends", "clip_end"), ("Trigger keyframe", "keyframe_pulse"),
                ("Any actor keyframe", "any_keyframe"), ("Timeline marker", "timeline_marker") })
            {
                int item = types.ItemCount;
                types.AddItem(caption);
                types.SetItemMetadata(item, code);
                if (eventKind == code) types.Select(item);
            }
            string LimitLabel(string code, bool minimum)
            {
                if (code == "wind_override_key") return minimum ? "Crosses wind speed (m/s)" : "Maximum wind speed (m/s)";
                bool strength = code is "lightning" or "clip_start" or "clip_end" or "keyframe_pulse" or "any_keyframe" or "timeline_marker"
                    or "weather_override_key" or "rain_override_key";
                return (minimum ? "Minimum " : "Maximum ") + (strength ? "strength" : "energy (J)");
            }
            var threshold = Row(LimitLabel(eventKind, true));
            var pathRow = Row("Keyframe property path");
            var keyPath = new LineEdit { Text = data.GetValueOrDefault("keyframe_path", "").AsString(),
                PlaceholderText = "All properties", TooltipText = "Optional property path, separated by /; leave empty for all keyframes.",
                CustomMinimumSize = new Vector2(120, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            pathRow.AddChild(keyPath);
            pathRow.Visible = eventKind == "any_keyframe";
            keyPath.TextSubmitted += value => Set(id, "keyframe_path", value.Trim());
            keyPath.FocusExited += () => Set(id, "keyframe_path", keyPath.Text.Trim());
            var propertyPicker = new OptionButton { FitToLongestItem = false, CustomMinimumSize = new Vector2(135, 0),
                TooltipText = "Choose a keyed property from the source actor." };
            var propertyRow = Row("Keyed properties");
            propertyRow.AddChild(propertyPicker);
            propertyRow.Visible = eventKind == "any_keyframe";
            void RefreshProperties(string actorId)
            {
                propertyPicker.Clear();
                propertyPicker.AddItem("All properties");
                propertyPicker.SetItemMetadata(0, "");
                string current = string.Join("/", keyPath.Text.Split('/').Select(part => part.Trim()));
                var source = _model.actor_for_id(actorId);
                if (source != null)
                {
                    foreach (var track in source.animation_tracks.Where(track => track.keys.Count > 0)
                        .GroupBy(track => string.Join("/", track.path), StringComparer.OrdinalIgnoreCase)
                        .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        string path = track.Key;
                        if (path.Length == 0) continue;
                        int item = propertyPicker.ItemCount;
                        propertyPicker.AddItem(path.Replace("/", " / "));
                        propertyPicker.SetItemMetadata(item, path);
                        if (path.Equals(current, StringComparison.OrdinalIgnoreCase)) propertyPicker.Select(item);
                    }
                }
                if (current.Length > 0 && propertyPicker.Selected == 0)
                {
                    propertyPicker.AddItem("Custom / missing property");
                    propertyPicker.SetItemMetadata(propertyPicker.ItemCount - 1, current);
                    propertyPicker.Select(propertyPicker.ItemCount - 1);
                }
            }
            RefreshProperties(selectedActor);
            keyPath.TextSubmitted += _ => RefreshProperties(actorPicker.GetItemMetadata(actorPicker.Selected).AsString());
            keyPath.FocusExited += () => RefreshProperties(actorPicker.GetItemMetadata(actorPicker.Selected).AsString());
            actorPicker.ItemSelected += index => RefreshProperties(actorPicker.GetItemMetadata((int)index).AsString());
            propertyPicker.ItemSelected += index =>
            {
                string path = propertyPicker.GetItemMetadata((int)index).AsString();
                keyPath.Text = path;
                Set(id, "keyframe_path", path);
            };
            Number(threshold, "minimum_energy", 0, 0, 100000, .1);
            var ceiling = Row(LimitLabel(eventKind, false));
            Number(ceiling, "maximum_energy", -1, -1, 100000, .1);
            ceiling.GetChild<Control>(1).TooltipText = "A negative value leaves the upper limit open.";
            types.ItemSelected += index =>
            {
                string code = types.GetItemMetadata((int)index).AsString();
                Set(id, "event_kind", code);
                ShowSource(code);
                pathRow.Visible = code == "any_keyframe";
                propertyRow.Visible = code == "any_keyframe";
                threshold.GetChild<Label>(0).Text = LimitLabel(code, true);
                ceiling.GetChild<Label>(0).Text = LimitLabel(code, false);
            };
            if (_actor.type_id.ToString() == "particles_3d")
            {
                var position = new CheckButton { ButtonPressed = data.GetValueOrDefault("use_position", true).AsBool() };
                Row("Spawn at event position").AddChild(position);
                position.Toggled += enabled => Set(id, "use_position", enabled);
            }
            return;
        }
        Row(kind == 0 ? "At source time zero" : "Event", kind == 0 ? 0 : 1, kind == 3 ? 0 : 1);
        if (kind == 1) Number(Row("Delay (s)", 2), "seconds", .25, 0, 86400, .01);
        if (kind == 2)
        {
            Number(Row("Interval (s)", 2), "seconds", 1, .016, 86400, .01);
            Number(Row("Times", ParticleCueGraph.IntegerPort), "count", 8, 1, 16384, 1);
        }
        if (kind == 3)
        {
            Number(Row("Window (s)", 2), "seconds", -1, -1, 86400, .01);
            Number(Row("Emission amount", 3), "amount_ratio", 1, 0, 1, .01);
            Row("Local offset", 5).TooltipText = "Add a Vector3 to the emitter's local offset at the active event.";
            Row("Event energy", 6).TooltipText = "Connect a Remap Event Energy node to scale the emission amount of each scene event.";
            Row("Tint", 7).TooltipText = "Multiply the authored emitter, wave, or bolt color.";
            Row("Random amount", 8).TooltipText = "Connect Random Event Amount to vary the emission level from event to event.";
            Row("Emission direction", 9).TooltipText = "Connect Impact Direction or Random Direction to steer a 3D emitter.";
            Row("Random tint", 11).TooltipText = "Multiply the emitter, wave, or bolt tint by a stable random color per event.";
            Row("Random offset", 12).TooltipText = "Add a stable local-space random offset per event.";
            Row("Per-event amount", 13).TooltipText = "Evaluate event data and math at every occurrence; multiply the existing emission amount (0–1).";
            Row("Per-event local offset", 14).TooltipText = "Add the computed local-space vector to authored and random offsets.";
            Row("Per-event tint", 15).TooltipText = "Multiply authored and random tint by computed RGBA.";
            Row("Per-event world direction", 14).TooltipText = "A nonzero finite vector overrides the event heading; missing values keep the authored direction.";
            EmitterPicker("Emitter", "emitter", 17);
        }
        if (kind == 5)
        {
            var gate = new CheckButton { ButtonPressed = data.GetValueOrDefault("enabled", true).AsBool() };
            Row("Enabled").AddChild(gate);
            gate.Toggled += state => Set(id, "enabled", state);
        }
    }
}
