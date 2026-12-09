using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class SceneTabsOperations
{
    internal bool OpenVfxGraph(TabBar owner, string path = "", ParticleEventGraphAsset? authored = null, string actorId = "",
        string previewType = "particles_3d")
    {
        if (Timeline(owner) is not ActorTimelineEditor timeline || Workspace(owner, "scene")?.GetParent() is not { } workspace ||
            timeline.registry.get_definition(previewType) is not { } definition) return false;
        var documents = Documents(owner);
        string sceneId = "";
        if (actorId.Length > 0 && Active(owner) >= 0 && Active(owner) < documents.Count)
        {
            using var sceneTab = documents[Active(owner)].AsGodotDictionary();
            if (Kind(sceneTab) == "scene") sceneId = sceneTab["id"].AsString();
        }
        if (path.Length > 0)
        {
            string identity = ParticleLinkedSubgraph.Identity(path);
            for (int index = 0; index < documents.Count; index++)
            {
                using var existing = documents[index].AsGodotDictionary();
                if (VfxPane(existing)?.Editor?.SourcePath is not { Length: > 0 } current ||
                    !string.Equals(ParticleLinkedSubgraph.Identity(current), identity, ProjectAssetReference.Comparison)) continue;
                capture_current(owner);
                open_index(owner, index);
                return true;
            }
        }
        else if (sceneId.Length > 0)
        {
            for (int index = 0; index < documents.Count; index++)
            {
                using var existing = documents[index].AsGodotDictionary();
                if (VfxPane(existing) == null || existing.GetValueOrDefault("origin_scene", "").AsString() != sceneId ||
                    existing.GetValueOrDefault("origin_actor", "").AsString() != actorId) continue;
                capture_current(owner);
                open_index(owner, index);
                return true;
            }
        }

        using var resource = path.Length == 0
            ? authored == null ? NewVfxAsset() : (ParticleEventGraphAsset)authored.Duplicate(true)
            : ParticleLinkedSubgraph.Load(path);
        if (resource == null) return false;
        var pane = new VfxGraphPane
        {
            Name = "VfxGraphWorkspace_" + ActorData.new_id(), Visible = false,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        workspace.AddChild(pane);
        pane.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        pane.Editor = ParticleCueGraphEditor.BuildSourceEditor(pane, definition, path, resource, null, "", embedded: true);
        pane.Editor.OpenGraphTab = location => OpenVfxGraph(owner, location);
        pane.Editor.ApplyRequested += () => ChooseVfxActor(owner, pane);
        pane.Editor.SourceStateChanged += () =>
        {
            if (!GodotObject.IsInstanceValid(owner) || owner.IsQueuedForDeletion()) return;
            foreach (var entry in Documents(owner))
            {
                using var tab = entry.AsGodotDictionary();
                if (VfxPane(tab) != pane) continue;
                ReadVfxDocument(tab, pane);
                refresh_titles(owner);
                break;
            }
        };
        capture_current(owner);
        using var data = new Settings
        {
            ["type"] = "vfx_graph", ["id"] = ActorData.new_id(), ["editor"] = pane,
            ["origin_scene"] = sceneId, ["origin_actor"] = actorId
        };
        ReadVfxDocument(data, pane);
        AddWorkspaceDocument(owner, data, "res://resources/Images/ActorIcons/Particles3D.svg");
        return true;
    }

    private static ParticleEventGraphAsset NewVfxAsset()
    {
        using var start = new Settings { ["kind"] = 0, ["position"] = new Vector2(120, 100) };
        using var nodes = new Settings { ["n" + ActorData.new_id()] = start };
        return new ParticleEventGraphAsset
        {
            graph_id = ActorData.new_id(),
            graph = new Settings { ["nodes"] = nodes }
        };
    }

    internal bool OpenActorVfxGraph(TabBar owner, ActorTimeline model, ActorData actor)
    {
        if (Timeline(owner) is not ActorTimelineEditor timeline || timeline.model != model ||
            model.actor_for_id(actor.id) != actor) return false;
        using var stack = actor.get_value(ParticleEmitterStack.Property, new Settings()).AsGodotDictionary();
        using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        using var captured = ParticleEventGraphAsset.Capture(graph, stack, model);
        using var blank = captured.IsValid() ? null : NewVfxAsset();
        var authored = blank ?? captured;
        using var emitters = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        foreach (var (id, raw) in emitters)
        {
            if (raw.VariantType != Variant.Type.Dictionary) continue;
            using var emitter = raw.AsGodotDictionary();
            authored.emitters[id] = emitter.GetValueOrDefault("title", "Emitter");
        }
        foreach (var source in model.actors)
            if (source != null && ParticleEventGraphAsset.IsSceneSource(source))
                authored.scene_sources[source.id] = source.display_name;
        foreach (var marker in model.Markers)
            if (marker != null) authored.scene_markers[marker.id] = marker.caption;
        return OpenVfxGraph(owner, authored: authored, actorId: actor.id, previewType: actor.type_id.ToString());
    }

    private static VfxGraphPane? VfxPane(Settings tab) => Kind(tab) == "vfx_graph" &&
        tab.GetValueOrDefault("editor", default(Variant)).AsGodotObject() is VfxGraphPane pane &&
        GodotObject.IsInstanceValid(pane) && !pane.IsQueuedForDeletion() ? pane : null;

    private static void ReadVfxDocument(Settings tab, VfxGraphPane pane)
    {
        if (pane.Editor is not { } editor) return;
        tab["name"] = editor.SourcePath.Length > 0 ? editor.SourcePath.GetFile().GetBaseName() : "Untitled VFX Graph";
        tab["path"] = editor.SourcePath;
        tab["dirty"] = editor.Dirty;
    }

    private static void ShowVfxPane(Godot.Collections.Array documents, int active)
    {
        for (int i = 0; i < documents.Count; i++)
        {
            using var tab = documents[i].AsGodotDictionary();
            if (VfxPane(tab) is not { } pane) continue;
            pane.Visible = i == active;
            pane.ProcessMode = i == active ? Node.ProcessModeEnum.Inherit : Node.ProcessModeEnum.Disabled;
        }
    }

    private void ConfirmVfxClose(TabBar owner, Settings closing, VfxGraphPane pane)
    {
        // Keep the placement stable if the user switches tabs while the save picker is open.
        var dialog = new ConfirmationDialog
        {
            Title = "Unsaved VFX Graph", DialogText = "Save changes to " + closing["name"].AsString() + "?",
            OkButtonText = "Save", CancelButtonText = "Keep Editing"
        };
        owner.AddChild(dialog);
        void Close()
        {
            for (int i = 0; i < Documents(owner).Count; i++)
            {
                using var row = Documents(owner)[i].AsGodotDictionary();
                if (VfxPane(row) != pane) continue;
                owner.Call("close_scene", i, true);
                break;
            }
        }
        dialog.AddButton("Discard", false).Pressed += () => { dialog.QueueFree(); Close(); };
        dialog.Confirmed += () =>
        {
            dialog.QueueFree();
            if (!pane.Visible)
            {
                int current = -1;
                for (int i = 0; i < Documents(owner).Count; i++)
                {
                    using var row = Documents(owner)[i].AsGodotDictionary();
                    if (VfxPane(row) == pane) { current = i; break; }
                }
                if (current < 0) return;
                capture_current(owner);
                open_index(owner, current);
            }
            pane.Editor?.SaveDocument(Close);
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered(new Vector2I(380, 135));
    }

    private void ChooseVfxActor(TabBar owner, VfxGraphPane pane)
    {
        if (pane.Editor is not { } editor || Timeline(owner) is not ActorTimelineEditor timeline) return;
        var choices = new System.Collections.Generic.List<(string Scene, string Actor)>();
        var options = new OptionButton { FitToLongestItem = false, CustomMinimumSize = new Vector2(340, 0) };
        foreach (var entry in Documents(owner))
        {
            using var tab = entry.AsGodotDictionary();
            if (Kind(tab) != "scene" || tab.GetValueOrDefault("scene", default(Variant)).As<ActorSceneData>() is not { } scene)
                continue;
            foreach (var actor in scene.actors)
            {
                if (actor == null || timeline.registry.get_definition(actor.type_id)?.find_property(ParticleEmitterStack.Property) == null)
                    continue;
                choices.Add((tab.GetValueOrDefault("id", "").AsString(), actor.id));
                options.AddItem(tab["name"].AsString() + " · " + actor.display_name);
            }
        }
        if (choices.Count == 0)
        {
            options.Free();
            editor.Notice("Add a particle actor to an open scene first.");
            return;
        }
        int preferred = 0;
        int active = Active(owner);
        if (active >= 0 && active < Documents(owner).Count)
        {
            using var open = Documents(owner)[active].AsGodotDictionary();
            string scene = open.GetValueOrDefault("origin_scene", "").AsString();
            string actor = open.GetValueOrDefault("origin_actor", "").AsString();
            int origin = choices.IndexOf((scene, actor));
            if (origin >= 0) preferred = origin;
        }
        options.Select(preferred);
        var dialog = new ConfirmationDialog { Title = "Apply Graph to Particle Actor", OkButtonText = "Replace Graph" };
        owner.AddChild(dialog);
        var layout = new VBoxContainer();
        dialog.AddChild(layout);
        layout.AddChild(new Label { Text = "Replace the graph on this actor. You can undo the change from the scene." });
        layout.AddChild(options);
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            var selected = choices[options.Selected];
            dialog.QueueFree();
            if (!GodotObject.IsInstanceValid(pane) || pane.IsQueuedForDeletion() || !pane.Visible) return;
            using var source = editor.CopyForScene();
            if (source == null) return;
            int index = -1;
            for (int i = 0; i < Documents(owner).Count; i++)
            {
                using var row = Documents(owner)[i].AsGodotDictionary();
                if (Kind(row) == "scene" && row["id"].AsString() == selected.Scene) { index = i; break; }
            }
            if (index < 0) { editor.Notice("The destination scene was closed."); return; }
            int original = Active(owner);
            capture_current(owner);
            open_index(owner, index);
            if (timeline.model.actor_for_id(selected.Actor) is not { } target ||
                timeline.registry.get_definition(target.type_id) is not { } definition ||
                definition.find_property(ParticleEmitterStack.Property) == null)
            {
                open_index(owner, original);
                editor.Notice("The destination actor is unavailable.");
                return;
            }
            using var stack = target.get_value(ParticleEmitterStack.Property, new Settings()).AsGodotDictionary();
            using var updated = stack.Duplicate(true);
            using var graph = source.Rebind(timeline.model, stack, out int missing);
            updated["graph"] = graph;
            timeline.model.edit_property(target, definition, ParticleEmitterStack.Property, updated);
            timeline.model.focus_actor(target.id);
            if (missing > 0)
            {
                var information = new AcceptDialog
                {
                    Title = "Graph Applied",
                    DialogText = $"Reassign {missing} emitter or scene bindings in the actor’s graph."
                };
                owner.AddChild(information);
                information.Confirmed += information.QueueFree;
                information.Canceled += information.QueueFree;
                information.PopupCentered();
            }
        };
        dialog.PopupCentered();
    }
}
