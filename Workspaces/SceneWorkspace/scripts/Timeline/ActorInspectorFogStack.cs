using Godot;
using System;
using System.Linq;
using Tracks = Godot.Collections.Array<ActorAnimationTrack>;

public partial class ActorInspectorOperations
{
    private void AddFogStackControl(Control owner, VBoxContainer parent, ActorTimeline timeline, ActorData actor,
        ActorDefinition definition, bool emission)
    {
        var slots = emission ? FogMotionDefinition.SourceSlots : FogMotionDefinition.VelocitySlots;
        string? AvailableSlot() => slots.FirstOrDefault(slot => actor.get_value(slot).VariantType == Variant.Type.Nil &&
            !actor.animation_tracks.Any(track => track.path.Length > 0 && track.path[0] == slot));
        var add = new Button
        {
            Text = emission ? "Add emission source" : "Add velocity field",
            Disabled = AvailableSlot() == null,
            TooltipText = $"Up to {FogMotionDefinition.SlotLimit} per fog volume."
        };
        parent.AddChild(add);
        add.Pressed += () =>
        {
            if (timeline.actor_for_id(actor.id) != actor || AvailableSlot() is not { } slot) return;
            var registry = Ui<RefCounted>(owner, "registry");
            string type = emission ? "fog_emitter" : "fog_velocity_field";
            var template = _definitions.get_object_definition(registry, new StringName(type));
            if (template == null) return;
            var value = _data.from_object(_definitions.create_object(template));
            timeline.edit_property(actor, definition, new StringName(slot), value);
            owner.CallDeferred("_rebuild_selected");
        };
    }

    private void ClearFogStackSlot(Control owner, ActorTimeline timeline, ActorData actor, Resource property)
    {
        if (timeline.actor_for_id(actor.id) != actor) return;
        var key = property.Get("id").AsStringName();
        string slot = key.ToString();
        var previous = actor.get_value(key);
        var retained = new Tracks(actor.animation_tracks.Where(track => track.path.Length == 0 || track.path[0] != slot));
        if (previous.VariantType == Variant.Type.Nil && retained.Count == actor.animation_tracks.Count) return;
        var before = new Tracks(actor.animation_tracks);
        void Apply(Variant value, Tracks tracks)
        {
            actor.animation_tracks = new Tracks(tracks);
            timeline._set_property(actor, key, value);
        }
        var history = timeline.history;
        history.CreateAction("Remove " + property.Get("label").AsString().ToLowerInvariant());
        history.AddDoMethod(Callable.From(() => Apply(default, retained)));
        history.AddUndoMethod(Callable.From(() => Apply(previous, before)));
        history.CommitAction();
        owner.CallDeferred("_rebuild_selected");
    }
}
