using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;

public partial class CompositingWorkspace
{
    private static readonly string[] LayerInterpolation = ["linear", "smooth", "hold"];

    internal void EditLayerKeys(Resource layer) => OpenKeyEditor(layer);

    internal void EditNodeKeys(CompositeGraphNode node) => OpenKeyEditor(node, node);

    private void OpenKeyEditor(Resource target, CompositeGraphNode? node = null)
    {
        Resource current = document;
        string id = Text(target, "id");
        string graphId = Text(current, "active_graph_id");
        CompositeLayerAnimationChannels.Channel[] channels = node == null
            ? [.. CompositeLayerAnimationChannels.For(target), .. _documents.InstanceChannels(current, id)] : NodeChannels(node);
        if (channels.Length == 0) return;
        var window = new AcceptDialog { Title = "Keyframes · " + (node?.kind ?? Text(target, "name")), OkButtonText = "Close" };
        AddChild(window);
        var content = new VBoxContainer { CustomMinimumSize = new Vector2(420, 240) };
        window.AddChild(content);
        var controls = new HBoxContainer();
        content.AddChild(controls);
        var property = new OptionButton { TooltipText = node == null ? "Layer property" : "Node parameter" };
        controls.AddChild(property);
        foreach (var channel in channels) property.AddItem(channel.Label);
        var insert = new Button { Text = "Set at Playhead" };
        controls.AddChild(insert);
        var seek = new Button { Text = "Go to Key" };
        controls.AddChild(seek);
        var list = new ItemList { SizeFlagsVertical = SizeFlags.ExpandFill };
        content.AddChild(list);
        var row = new HBoxContainer();
        content.AddChild(row);
        row.AddChild(new Label { Text = "Time" });
        var timing = new SpinBox
        {
            MinValue = 0, MaxValue = Math.Max(.00001, current.Get("duration").AsDouble()), Step = .00001,
            Suffix = " s", CustomMinimumSize = new Vector2(100, 0)
        };
        row.AddChild(timing);
        var curve = new OptionButton { TooltipText = "Interpolation from this key to the next" };
        foreach (string interpolation in LayerInterpolation) curve.AddItem(interpolation.Capitalize());
        row.AddChild(curve);
        var apply = new Button { Text = "Apply" };
        row.AddChild(apply);
        var remove = new Button { Text = "Delete Key" };
        row.AddChild(remove);
        var feedback = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        content.AddChild(feedback);

        List<(double Time, Variant Value, string Interpolation)> keys = new();
        CompositeLayerAnimationChannels.Channel Track() => channels[Math.Max(0, property.Selected)];
        bool Current() => document == current && (node == null
            ? Layer(id) == target
            : Text(document, "active_graph_id") == graphId && _graph_by_id(graphId) is CompositeGraph graph && graph.node(id) == node);
        bool Editable() => Current() && (node != null || !target.Get("locked").AsBool());
        bool Stepped() => (node != null || CompositeInstanceParameters.IsTrack(Track().Key)) &&
            Track().Default.VariantType is Variant.Type.Bool or Variant.Type.Int or Variant.Type.String;
        void Commit(string label, Resource before)
        {
            if (node == null) _commit(label, before);
            else CommitGraphChange(label, before);
        }
        List<(double Time, Variant Value, string Interpolation)> Read()
        {
            if (node == null) return _documents.LayerKeys(current, id, Track().Key);
            using var stored = node.KeysFor(Track().Key);
            return CompositingDocument.ReadKeys(stored);
        }
        int Selected()
        {
            var selected = list.GetSelectedItems();
            return selected.Length == 0 ? -1 : selected[0];
        }
        void ShowKey()
        {
            int index = Selected();
            bool selected = index >= 0;
            seek.Disabled = !selected;
            insert.Disabled = !Editable();
            timing.Editable = selected && Editable();
            curve.Disabled = !timing.Editable || Stepped();
            apply.Disabled = !timing.Editable;
            remove.Disabled = !timing.Editable;
            if (!selected) return;
            var key = keys[index];
            timing.SetValueNoSignal(key.Time);
            curve.Select(Stepped() ? 2 : Math.Max(0, Array.IndexOf(LayerInterpolation, key.Interpolation)));
        }
        void Refresh(double? selectTime = null)
        {
            list.Clear();
            keys = Current() ? Read() : [];
            int match = -1;
            for (int index = 0; index < keys.Count; index++)
            {
                var key = keys[index];
                string value = node == null && Track().Key == "rotation"
                    ? Mathf.RadToDeg(key.Value.AsDouble()).ToString("0.###", CultureInfo.InvariantCulture) + "°" : key.Value.ToString();
                string interpolation = Stepped() ? "Hold" : key.Interpolation.Capitalize();
                list.AddItem(FormattableString.Invariant($"{key.Time:0.###} s   ·   {value}   ·   {interpolation}"));
                if (selectTime.HasValue && Math.Abs(selectTime.Value - key.Time) < .00001) match = index;
            }
            if (keys.Count > 0) list.Select(match >= 0 ? match : 0);
            feedback.Text = keys.Count == 0 ? "No keys for this property." : "";
            ShowKey();
        }
        void Seek()
        {
            int index = Selected();
            if (!Current() || index < 0) return;
            _time_changed(keys[index].Time);
        }
        void Change(double? newTime)
        {
            int index = Selected();
            if (!Editable() || index < 0) return;
            var before = Snapshot();
            string name = Track().Key;
            string interpolation = LayerInterpolation[curve.Selected];
            bool edited;
            if (node == null) edited = _documents.EditLayerKey(current, id, name, keys[index].Time, newTime, interpolation);
            else
            {
                using var stored = node.KeysFor(name);
                edited = CompositingDocument.EditKeys(stored, keys[index].Time, newTime, interpolation);
                if (edited && stored.Count == 0) node.parameter_tracks.Remove(name);
            }
            if (!edited)
            {
                before.Dispose();
                feedback.Text = "Choose an unused time within the composition.";
                return;
            }
            Commit(newTime.HasValue ? "Edit composition keyframe" : "Delete composition keyframe", before);
            Refresh(newTime);
        }
        property.ItemSelected += _ => Refresh();
        list.ItemSelected += _ => ShowKey();
        list.ItemActivated += _ => Seek();
        seek.Pressed += Seek;
        apply.Pressed += () => Change(timing.Value);
        remove.Pressed += () => Change(null);
        insert.Pressed += () =>
        {
            if (!Editable()) return;
            var track = Track();
            double time = preview_time;
            var before = Snapshot();
            if (node == null)
            {
                var value = _documents.sample_layer_value_resource(current, id, track.Key, time,
                    CompositeLayerAnimationChannels.Read(target, track));
                if (_documents.set_layer_key_resource(current, id, track.Key, time, value))
                    Commit("Set composition keyframe", before);
                else before.Dispose();
            }
            else
            {
                var value = node.Sample(track.Key, time, node.settings.GetValueOrDefault(track.Key, track.Default), Stepped());
                node.SetKey(track.Key, time, value);
                Commit("Set node keyframe", before);
            }
            Refresh(time);
        };
        window.Confirmed += window.QueueFree;
        window.Canceled += window.QueueFree;
        property.Select(0);
        Refresh();
        window.PopupCentered(new Vector2I(530, 365));
    }

    private static CompositeLayerAnimationChannels.Channel[] NodeChannels(CompositeGraphNode node)
    {
        var channels = new List<CompositeLayerAnimationChannels.Channel>();
        foreach (Variant property in node.parameter_tracks.Keys)
        {
            string key = property.AsString();
            using var stored = node.KeysFor(key);
            if (stored.Count == 0 || stored[0].VariantType != Variant.Type.Dictionary) continue;
            using var first = stored[0].AsGodotDictionary();
            var value = first.GetValueOrDefault("value", default(Variant));
            string label = CompositeInstanceParameters.IsTrack(key) ? CompositeInstanceParameters.TrackLabel(key) : key.Capitalize();
            channels.Add(new(key, label, value));
        }
        return channels.ToArray();
    }
}
