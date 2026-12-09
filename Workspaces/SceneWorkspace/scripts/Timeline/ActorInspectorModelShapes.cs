using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class ActorInspectorOperations
{
    // Shape values are keyed by target name, independently for every model
    // actor. This also lets animation survive a mesh changing target order.
    internal static Settings model_shape_values(ActorData actor)
    {
        // Re-read the current source even when this instance already has
        // overrides: a linked model can gain or lose shape targets later.
        // Keep the instance's saved values for targets that still exist.
        Resource? component = null;
        if (!actor.values.ContainsKey("model_rig_bind_signature"))
        {
            string source = actor.values.GetValueOrDefault("model_component_source", "").AsString();
            string id = actor.values.GetValueOrDefault("model_component_id", "").AsString();
            if (source.Length > 0 && id.Length > 0 && KiwiModelSourceLink.load_resource(source) is KiwiModelDocument document)
                component = document.component(id);
        }
        if (component == null && actor.values.TryGetValue("model_component_data", out var stored) && stored.VariantType == Variant.Type.Object)
            component = stored.AsGodotObject() as Resource;
        Settings weights = component != null ? ModelBlendShapeValues.Snapshot(component) : new Settings();
        if (actor.values.TryGetValue("model_shape_weights", out var raw) && raw.VariantType == Variant.Type.Dictionary)
            foreach (var entry in raw.AsGodotDictionary())
                if ((component == null || weights.ContainsKey(entry.Key)) &&
                    entry.Value.VariantType is Variant.Type.Float or Variant.Type.Int &&
                    double.IsFinite(entry.Value.AsDouble()) && Math.Abs(entry.Value.AsDouble()) <= float.MaxValue)
                    weights[entry.Key] = entry.Value;
        return weights;
    }

    private void add_model_shape_editor(Control owner, ActorData actor)
    {
        Settings weights = model_shape_values(actor);
        if (weights.Count == 0) return;
        var model = Ui<ActorTimeline>(owner, "model");
        var panel = section_page(owner, "Shape Keys", "Properties");
        foreach (var entry in weights)
        {
            string shapeName = entry.Key.AsString();
            if (shapeName.Length == 0 || entry.Value.VariantType is not (Variant.Type.Float or Variant.Type.Int)) continue;
            var path = new[] { "model_shape_weights", shapeName };
            string previewKey = string.Join(" / ", path);
            bool CurrentActor() => GodotObject.IsInstanceValid(model) && GodotObject.IsInstanceValid(actor) && model.actor_for_id(actor.id) == actor;
            double Current()
            {
                var current = _animation.value_at_path(actor, path);
                static bool ValidWeight(Variant value) =>
                    value.VariantType is Variant.Type.Float or Variant.Type.Int &&
                    double.IsFinite(value.AsDouble()) && Math.Abs(value.AsDouble()) <= float.MaxValue;
                var fallback = ValidWeight(current) ? current : entry.Value;
                double time = model.clip_for_actor_id(actor.id)?.local_time(model.playhead_time) ?? 0;
                var sampled = _animation.sampled_value(actor, path, time, fallback);
                return ValidWeight(sampled) ? sampled.AsDouble() : fallback.AsDouble();
            }
            void ClearPreview()
            {
                if (!CurrentActor()) return;
                actor.animation_previews.Remove(previewKey);
                actor.EmitChanged();
                model.EmitSignal("changed");
            }
            void Commit(double value)
            {
                if (!CurrentActor() || !double.IsFinite(value) || Math.Abs(value) > float.MaxValue) return;
                bool keyed = actor.animation_track(path) != null;
                ClearPreview();
                if (keyed) { model.commit_animation_value(actor, path, value); return; }
                var values = actor.values;
                bool hasWeights = values.TryGetValue("model_shape_weights", out var existing) && existing.VariantType == Variant.Type.Dictionary;
                Variant before = hasWeights ? Variant.From(existing.AsGodotDictionary().Duplicate(true)) : default;
                var after = (hasWeights ? existing.AsGodotDictionary() : weights).Duplicate(true);
                if (after.TryGetValue(shapeName, out var old) && (old.VariantType is Variant.Type.Float or Variant.Type.Int) && old.AsDouble() == value) return;
                after[shapeName] = value;
                var history = model.history;
                var action = new ActorModelShapeHistoryAction(model, actor, before, after);
                history.CreateAction("Change Shape Key: " + shapeName);
                history.AddDoMethod(new Callable(action, nameof(ActorModelShapeHistoryAction.restore_after)));
                history.AddUndoMethod(new Callable(action, nameof(ActorModelShapeHistoryAction.restore_before)));
                history.AddDoReference(action);
                history.CommitAction();
            }
            var heading = new HBoxContainer();
            panel.AddChild(heading);
            heading.AddChild(new Label { Text = shapeName, TooltipText = shapeName, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
            var property = _properties.create("shape_" + shapeName, shapeName, entry.Value, true);
            add_keyframe_button(owner, heading, actor, property, path, entry.Value);
            var input = number(owner, Current(), .01);
            input.Name = "ShapeWeight_" + shapeName.ValidateNodeName();
            panel.AddChild(input);
            input.Connect("preview_changed", Callable.From<double>(value => { if (CurrentActor() && double.IsFinite(value) && Math.Abs(value) <= float.MaxValue) model.preview_animation_value(actor, path, value); }));
            input.Connect("drag_committed", Callable.From<double>(Commit));
            input.Connect("drag_cancelled", Callable.From(ClearPreview));
            input.ValueChanged += value => { if (!owner.Get("_syncing").AsBool()) Commit(value); };
            owner.Get("_updaters").AsGodotArray().Add(Callable.From(() => { if (CurrentActor()) input.SetValueNoSignal(Current()); }));
        }
    }
}
