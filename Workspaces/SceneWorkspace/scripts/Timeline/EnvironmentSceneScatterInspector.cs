using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

internal static class EnvironmentSceneScatterInspector
{
    internal static void Add(Control owner, VBoxContainer parent, ActorData actor, ActorTimeline timeline)
    {
        var status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, Visible = false };
        void Report(string message)
        {
            if (!GodotObject.IsInstanceValid(status) || status.IsQueuedForDeletion()) return;
            status.Text = message;
            status.Visible = message.Length > 0;
        }
        var promote = new Button { Text = "Promote scatter to actor…" };
        var asset = new Button { Text = "Promote mesh component to actor…" };
        void Open(bool authored)
        {
            foreach (var editor in owner.GetTree().GetNodesInGroup("actor_timeline_editors"))
            {
                if (editor.Get("model").AsGodotObject() != timeline || editor.Get("registry").As<ActorRegistry>() is not { } registry ||
                    editor.Get("physics").As<KiwiTimelinePhysics>()?._runtime(actor.id) is not EnvironmentActorRuntime runtime)
                    continue;
                if (authored ? ChooseAsset(owner, timeline, registry, actor, runtime, Report)
                    : Choose(owner, timeline, registry, actor, runtime, Report)) return;
            }
            Report(authored ? "Move the playhead into this environment's clip and wait for mesh components to load."
                : "Move the playhead into this environment's clip and wait for its scatter to load.");
        }
        promote.Pressed += () => Open(false);
        asset.Pressed += () => Open(true);
        parent.AddChild(promote);
        parent.AddChild(asset);
        using var records = EnvironmentSceneScatter.Records(actor);
        if (records.Count > 0)
        {
            var restore = new Button { Text = "Restore environment component…" };
            parent.AddChild(restore);
            restore.Pressed += () => ChooseRestore(owner, timeline, actor, Report);
        }
        parent.AddChild(status);
        EnvironmentSceneSurfaceBakeInspector.Add(owner, parent, actor, timeline);
    }

    private static bool ChooseAsset(Control owner, ActorTimeline timeline, ActorRegistry registry, ActorData actor,
        EnvironmentActorRuntime runtime, Action<string> report)
    {
        if (!runtime.active || runtime.source_document is not { } source) return false;
        var meshIds = source.components.Where(component => EnvironmentSceneScatter.FindAsset(runtime, component.id, out _))
            .Select(component => component.id).ToHashSet(StringComparer.Ordinal);
        var byId = source.components.ToDictionary(component => component.id, StringComparer.Ordinal);
        var groupIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in meshIds)
        {
            string ancestor = byId[id].parent_id;
            int depth = 0;
            while (depth++ < 256 && byId.TryGetValue(ancestor, out var component))
            {
                string kind = source.component_kind(ancestor);
                if (kind == "group") groupIds.Add(ancestor);
                else if (kind != "asset") break;
                ancestor = component.parent_id;
            }
        }
        var components = source.components.Where(component => meshIds.Contains(component.id) || groupIds.Contains(component.id)).ToArray();
        if (components.Length == 0) return false;
        var dialog = new ConfirmationDialog { Title = "Promote mesh component to actor", OkButtonText = "Promote" };
        owner.AddChild(dialog);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(360, 0) };
        dialog.AddChild(form);
        var choices = new OptionButton { FitToLongestItem = false };
        foreach (var component in components)
            choices.AddItem(groupIds.Contains(component.id) ? component.title + " · group" : component.title);
        choices.Select(0);
        form.AddChild(choices);
        var include = new CheckButton
        {
            Text = "Include child mesh components",
            TooltipText = "Preserve the branch's hierarchy. The promoted meshes can be animated or given physics individually."
        };
        form.AddChild(include);
        var rigid = new CheckButton { Text = "Enable rigid-body physics" };
        form.AddChild(rigid);
        void UpdateOptions()
        {
            include.Disabled = groupIds.Contains(components[choices.Selected].id);
            if (include.Disabled) include.SetPressedNoSignal(true);
            rigid.Text = include.ButtonPressed ? "Make leaf meshes rigid bodies" : "Enable rigid-body physics";
            rigid.TooltipText = include.ButtonPressed
                ? "Meshes at the ends of the branch simulate independently. Parent transforms keep the hierarchy together."
                : "Turn the promoted mesh into a dynamic rigid body.";
        }
        include.Toggled += _ => UpdateOptions();
        choices.ItemSelected += _ => UpdateOptions();
        UpdateOptions();
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            string id = components[choices.Selected].id;
            string message = !GodotObject.IsInstanceValid(runtime) ? "The component is unavailable."
                : include.ButtonPressed ? EnvironmentSceneScatter.PromoteBranch(timeline, registry, actor, runtime, id, rigid.ButtonPressed)
                : EnvironmentSceneScatter.PromoteAsset(timeline, registry, actor, runtime, id, rigid.ButtonPressed);
            if (GodotObject.IsInstanceValid(owner) && !owner.IsQueuedForDeletion()) report(message);
            dialog.QueueFree();
        };
        dialog.PopupCentered();
        return true;
    }

    private static bool Choose(Control owner, ActorTimeline timeline, ActorRegistry registry, ActorData actor,
        EnvironmentActorRuntime runtime, Action<string> report)
    {
        if (runtime.source_document is not { } source || !runtime.active) return false;
        var layers = new List<(string Id, string Name)>();
        foreach (var component in source.components)
            if (EnvironmentSceneScatter.FindScatter(runtime, component.id, out _, out _))
                layers.Add((component.id, component.title));
        if (layers.Count == 0) return false;
        var dialog = new ConfirmationDialog { Title = "Promote scatter to actor", OkButtonText = "Promote" };
        owner.AddChild(dialog);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(390, 0) };
        dialog.AddChild(form);
        var layerChoice = new OptionButton { FitToLongestItem = false };
        form.AddChild(layerChoice);
        foreach (var layer in layers) layerChoice.AddItem(layer.Name);
        var candidates = new ItemList { CustomMinimumSize = new Vector2(0, 240) };
        form.AddChild(candidates);
        var rigid = new CheckButton { Text = "Enable rigid-body physics" };
        form.AddChild(rigid);
        var error = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        form.AddChild(error);
        void Fill()
        {
            candidates.Clear();
            error.Text = "";
            if (EnvironmentSceneScatter.FindScatter(runtime, layers[layerChoice.Selected].Id, out var node, out _))
            {
                using var result = node!.GetMeta("scatter_result").AsGodotDictionary();
                using var placement = result.GetValueOrDefault("placements", new Godot.Collections.Dictionary()).AsGodotDictionary();
                foreach (var id in placement.Keys.Take(1000))
                {
                    using var value = placement[id].AsGodotDictionary();
                    var position = value["transform"].AsTransform3D().Origin;
                    var name = $"{position.X:0.#}, {position.Y:0.#}, {position.Z:0.#} m   ·   {id.AsString()}";
                    candidates.AddItem(name);
                    candidates.SetItemMetadata(candidates.ItemCount - 1, id);
                }
                if (placement.Count > 1000) error.Text = "Showing the first 1,000 prepared instances.";
            }
            dialog.GetOkButton().Disabled = candidates.ItemCount == 0;
            if (candidates.ItemCount > 0) candidates.Select(0);
        }
        layerChoice.Select(0);
        Fill();
        layerChoice.ItemSelected += _ => Fill();
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            var selection = candidates.GetSelectedItems();
            string message = selection.Length == 0 || !GodotObject.IsInstanceValid(runtime) ? "The selected instance is unavailable."
                : EnvironmentSceneScatter.Promote(timeline, registry, actor, runtime, layers[layerChoice.Selected].Id,
                    candidates.GetItemMetadata(selection[0]).AsString(), rigid.ButtonPressed);
            if (GodotObject.IsInstanceValid(owner) && !owner.IsQueuedForDeletion()) report(message);
            dialog.QueueFree();
        };
        dialog.PopupCentered();
        return true;
    }

    private static void ChooseRestore(Control owner, ActorTimeline timeline, ActorData actor, Action<string> report)
    {
        using var records = EnvironmentSceneScatter.Records(actor);
        if (records.Count == 0) return;
        var dialog = new ConfirmationDialog { Title = "Restore environment component", OkButtonText = "Restore" };
        owner.AddChild(dialog);
        var choices = new OptionButton { CustomMinimumSize = new Vector2(375, 0) };
        dialog.AddChild(choices);
        foreach (var entry in records)
        {
            using var value = entry.Value.AsGodotDictionary();
            string identity = value.GetValueOrDefault("identity", "").AsString();
            string name = value.GetValueOrDefault("name", "Environment component").AsString();
            string branch = value.GetValueOrDefault("branch", "").AsString();
            if (branch.Length > 0 && branch != entry.Key.AsString()) continue;
            if (branch.Length > 0) name += " · branch";
            choices.AddItem(identity.Length > 0 ? name + " · " + identity : name);
            choices.SetItemMetadata(choices.ItemCount - 1, entry.Key);
        }
        if (choices.ItemCount == 0)
        {
            dialog.QueueFree();
            return;
        }
        choices.Select(0);
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            EnvironmentActorRuntime? runtime = null;
            foreach (var editor in owner.GetTree().GetNodesInGroup("actor_timeline_editors"))
            {
                if (editor.Get("model").AsGodotObject() != timeline) continue;
                runtime = editor.Get("physics").As<KiwiTimelinePhysics>()?._runtime(actor.id) as EnvironmentActorRuntime;
                if (GodotObject.IsInstanceValid(runtime)) break;
            }
            string message = EnvironmentSceneScatter.Restore(timeline, actor, choices.GetItemMetadata(choices.Selected).AsString(), runtime);
            if (GodotObject.IsInstanceValid(owner) && !owner.IsQueuedForDeletion()) report(message);
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }
}
