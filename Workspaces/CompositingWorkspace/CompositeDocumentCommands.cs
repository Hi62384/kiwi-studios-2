using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using Items = Godot.Collections.Array;

public partial class CompositingWorkspace
{
    internal void AddCompositionMenu(Control parent)
    {
        var menu = new MenuButton { Text = "Composition", TooltipText = "Create, open, duplicate, or close a composition" };
        parent.AddChild(menu);
        var popup = menu.GetPopup();
        popup.AddItem("New Composition", 0);
        popup.AddItem("Open Composition…", 1);
        popup.AddItem("Duplicate Composition", 2);
        popup.AddItem("Send to Scene…", 4);
        popup.AddItem("Link to Source Video Actor", 5);
        popup.AddSeparator();
        popup.AddItem("Close Composition Tab", 3);
        popup.AboutToPopup += () =>
        {
            var tabs = GetTree().GetFirstNodeInGroup("actor_scene_tabs") as ActorSceneTabs;
            int index = tabs?._active_index ?? -1;
            using var current = tabs != null && index >= 0 && index < tabs.documents.Count ? tabs.documents[index] : null;
            popup.SetItemDisabled(popup.GetItemIndex(5), !IsFootage() ||
                current?.GetValueOrDefault("footage_actor_id", "").AsString().Length is not > 0);
        };
        popup.IdPressed += option =>
        {
            if (GetTree().GetFirstNodeInGroup("actor_scene_tabs") is not ActorSceneTabs tabs ||
                tabs.compositing_workspace != this || !IsVisibleInTree()) return;
            switch (option)
            {
                case 0: tabs.new_composition(); break;
                case 1: ChooseComposition(tabs); break;
                case 2: DuplicateComposition(tabs); break;
                case 3: tabs.close_scene(tabs._active_index); break;
                case 4: SendCompositionToScene(tabs); break;
                case 5: LinkFootageToActor(tabs); break;
            }
        };
    }

    private void LinkFootageToActor(ActorSceneTabs tabs)
    {
        string location = path.Length > 0 ? path : document.ResourcePath;
        if (document is not CompositingDocument edit || dirty || location.Length == 0 || !Godot.FileAccess.FileExists(location))
        {
            status.Text = "Save the footage edit before linking it to the source actor.";
            return;
        }
        int initial = tabs._active_index;
        using var row = tabs.documents[initial];
        string sceneId = row.GetValueOrDefault("footage_scene_id", "").AsString();
        string actorId = row.GetValueOrDefault("footage_actor_id", "").AsString();
        int chosen = -1;
        for (int i = 0; i < tabs.documents.Count; i++)
        {
            using var candidate = tabs.documents[i];
            if (candidate.GetValueOrDefault("type", "").AsString() == "scene" &&
                candidate.GetValueOrDefault("id", "").AsString() == sceneId)
            {
                chosen = i;
                break;
            }
        }
        if (chosen < 0 || actorId.Length == 0)
        {
            status.Text = "The source scene tab is closed. You can link this edit in a video actor’s Source section.";
            return;
        }
        tabs._capture_current();
        tabs._open_index(chosen);
        string problem = "The original video actor is no longer available.";
        if (tabs.timeline is ActorTimelineEditor editor && editor.model.actor_for_id(actorId) is { } actor &&
            editor.model.clip_for_actor_id(actorId) is { } clip && editor.registry.get_definition(actor.type_id) is { } definition)
        {
            string source = actor.get_value("video").AsString();
            problem = ActorFootagePlayback.Check(edit, source);
            if (problem.Length == 0 && !ActorFootagePlayback.CoversClip(edit, source, clip))
                problem = "The saved edit does not cover this whole clip. Extend the edit or trim the clip.";
            if (problem.Length == 0)
            {
                editor.model.edit_property(actor, definition, ActorFootagePlayback.Property, location);
                editor.model.focus_actor(actorId);
                return;
            }
        }
        tabs._open_index(initial);
        status.Text = problem;
    }

    private void ChooseComposition(ActorSceneTabs tabs)
    {
        using var descriptor = ActorProperty.create("composition", "Composition", "");
        descriptor.options["extensions"] = new[] { "tres", "res" };
        descriptor.options["native_resource_types"] = new[] { nameof(CompositingDocument) };
        var picker = ActorProjectFilePicker.open(this, descriptor, "Open Kiwi Composition", false);
        picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(selected =>
        {
            if (selected.Length == 0 || selected == ActorProjectFilePicker.EMPTY_RESOURCE || !IsInsideTree()) return;
            using var file = ResourceLoader.Exists(selected)
                ? ResourceLoader.Load(selected, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
            if (file is not CompositingDocument || !tabs.open_composition(ProjectSettings.LocalizePath(selected)))
                status.Text = "That file could not be opened as a Kiwi composition.";
        }), (uint)(GodotObject.ConnectFlags.OneShot | GodotObject.ConnectFlags.Deferred));
    }

    private void DuplicateComposition(ActorSceneTabs tabs)
    {
        if (document is not CompositingDocument original) return;
        var copy = CopyEditableComposition(original);
        copy.title += " Copy";
        copy.workspace_state = CaptureSavedEditorState();
        if (tabs.open_composition(copy)) return;
        copy.Dispose();
        status.Text = "Could not open the duplicate composition.";
    }

    private void SendCompositionToScene(ActorSceneTabs tabs)
    {
        string location = path.Length > 0 ? path : document.ResourcePath;
        if (location.Length == 0 || !Godot.FileAccess.FileExists(location) || dirty)
        {
            status.Text = "Save the composition before linking it to a scene.";
            return;
        }
        Resource active = document;
        var dialog = new ConfirmationDialog { Title = "Link Composition to Scene", OkButtonText = "Link Composition" };
        AddChild(dialog);
        var choices = new OptionButton { CustomMinimumSize = new Vector2(330, 0), FitToLongestItem = false };
        dialog.AddChild(choices);
        for (int index = 0; index < tabs.documents.Count; index++)
        {
            using var tab = tabs.documents[index];
            if (tab.GetValueOrDefault("type", "").AsString() != "scene") continue;
            string id = tab.GetValueOrDefault("id", "").AsString();
            if (id.Length == 0) continue;
            choices.AddItem(tab.GetValueOrDefault("name", "Scene").AsString());
            choices.SetItemMetadata(choices.ItemCount - 1, id);
        }
        choices.AddItem("New Scene");
        choices.SetItemMetadata(choices.ItemCount - 1, "");
        choices.Select(0);
        dialog.Confirmed += () =>
        {
            dialog.QueueFree();
            if (document != active || !GodotObject.IsInstanceValid(tabs)) return;
            string selected = choices.GetItemMetadata(choices.Selected).AsString();
            if (selected.Length == 0) tabs.new_scene();
            else
            {
                int index;
                for (index = 0; index < tabs.documents.Count; index++)
                {
                    using var row = tabs.documents[index];
                    if (row.GetValueOrDefault("id", "").AsString() == selected) break;
                }
                if (index == tabs.documents.Count)
                {
                    status.Text = "The destination scene tab was closed.";
                    return;
                }
                tabs._open_index(index);
            }
            if (tabs.timeline is ActorTimelineEditor timeline) SceneCompositionLinks.Link(timeline.model, location);
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered(new Vector2I(415, 155));
    }

    internal static CompositingDocument CopyEditableComposition(CompositingDocument original)
    {
        var copy = (CompositingDocument)original.DuplicateDeep(Resource.DeepDuplicateMode.Internal);
        copy.ResourcePath = "";
        copy.document_id = Guid.NewGuid().ToString("N");
        copy.cache_references = new Settings();
        OwnChildren(copy, "layers", "graphs", "masks");
        foreach (var entry in copy.graphs)
            if (entry is CompositeGraph graph) OwnChildren(graph, "nodes", "connections", "comments");
        return copy;
    }

    private static void OwnChildren(Resource owner, params string[] properties)
    {
        foreach (string property in properties)
        {
            using Items entries = owner.Get(property).AsGodotArray();
            for (int index = 0; index < entries.Count; index++)
            {
                if (entries[index].As<Resource>() is not { } entry || entry.ResourcePath.Length == 0 || entry.IsBuiltIn())
                    continue;
                entries[index] = entry.DuplicateDeep(Resource.DeepDuplicateMode.Internal);
            }
        }
    }

    private Settings CaptureSavedEditorState()
    {
        var state = CaptureEditorState();
        state.Remove("comparison_reference");
        return state;
    }

    internal void ReleaseClosedComposition(Resource? closed, CompositeWorkspaceHistory history)
    {
        QueueSourceClosed(closed);
        history.clear();
        if (document != closed || !IsInsideTree() || IsVisibleInTree() || media_exporter.busy) return;
        play_timer.Stop();
        using var empty = new Settings();
        _comparison.Restore(empty);
        UpdatePixelSource(null);
        image_view.Texture = null;
        evaluator.clear_cache();
        evaluator.SceneRenderer?.InvalidateSceneCaptures();
        document = new CompositingDocument();
        path = "";
        source = default;
        _history = new CompositeWorkspaceHistory();
        foreach (Node child in inspector.GetChildren())
        {
            inspector.RemoveChild(child);
            child.QueueFree();
        }
        _graphView.Refresh(graph_edit, null, "", null);
    }
}
