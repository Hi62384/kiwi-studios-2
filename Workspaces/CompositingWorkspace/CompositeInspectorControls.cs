using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

/// <summary>Native property widgets and curve edit transactions for the compositor.</summary>
public partial class CompositeInspectorControls : RefCounted
{
    public void curves(Control parent, Resource target, Control workspace)
    {
        var settings = target.Get("settings").AsGodotDictionary();
        var values = settings.TryGetValue("curves", out var initial) ? initial.AsGodotDictionary().Duplicate(true) : new Settings();
        parent.AddChild(new Label { Text = "CHANNEL CURVES" });
        var channels = new OptionButton(); foreach (string name in new[] { "Master", "Red", "Green", "Blue", "Luminance", "Alpha", "Hue vs Saturation" }) channels.AddItem(name);
        parent.AddChild(channels); var editor = new CompositeCurveEditor(); parent.AddChild(editor);
        string[] names = { "master", "red", "green", "blue", "luminance", "alpha", "hue_saturation" };
        string channelState = "curve_channel_" + target.Get("id").AsString();
        int active = Math.Clamp(workspace.GetMeta(channelState, 0).AsInt32(), 0, names.Length - 1);
        Resource? before = null;
        void Load(int index)
        {
            active = index;
            bool hue = names[index] == "hue_saturation";
            editor.set_cyclic(hue);
            editor.TooltipText = hue ? "Choose a hue along X. The middle line keeps saturation unchanged." : "";
            using var points = values.TryGetValue(names[index], out var curve) ? curve.AsGodotArray() : new Godot.Collections.Array();
            editor.set_points(points);
        }
        channels.ItemSelected += index =>
        {
            workspace.SetMeta(channelState, (int)index);
            Load((int)index);
        };
        channels.Select(active);
        Load(active);
        editor.edit_started += () => before = CompositeWorkspaceHistory.Capture(workspace.Get("document").As<Resource>());
        editor.points_changed += points =>
        {
            values[names[active]] = points; var currentSettings = target.Get("settings").AsGodotDictionary();
            currentSettings["curves"] = values.Duplicate(true); target.Set("settings", currentSettings);
            if (target is not CompositeGraphNode)
                workspace.Get("evaluator").As<CompositingEvaluator>().clear_cache();
            workspace.Call("_render");
        };
        editor.edit_finished += () =>
        {
            if (before == null) return;
            var snapshot = before; before = null;
            string label = "Edit " + char.ToUpperInvariant(names[active][0]) + names[active][1..] + " curve";
            if (target is CompositeGraphNode && workspace is CompositingWorkspace studio)
                studio.CommitGraphChange(label, snapshot);
            else workspace.Call("_commit", label, snapshot);
        };
    }
    public LineEdit line(Control parent, string caption, string value)
    {
        var row = new VBoxContainer(); parent.AddChild(row);
        row.AddChild(new Label { Text = caption });
        var edit = new LineEdit { Text = value }; row.AddChild(edit);
        return edit;
    }
    public SpinBox number(Control parent, string caption, double value, double minimum, double maximum, double step)
    {
        var row = new HBoxContainer(); parent.AddChild(row);
        row.AddChild(new Label { Text = caption, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var spin = new DragNumber { MinValue = minimum, MaxValue = maximum, Step = step, Value = value, CustomMinimumSize = new Vector2(96, 0) };
        row.AddChild(spin); return spin;
    }
    internal static void ConnectNumber(SpinBox control, Action<double> commit)
    {
        control.ValueChanged += value => commit(value);
        if (control is DragNumber drag) drag.drag_committed += value => commit(value);
    }
    public CheckButton check(Control parent, string caption, bool value)
    {
        var control = new CheckButton { Text = caption, ButtonPressed = value }; parent.AddChild(control);
        return control;
    }
    public ColorPickerButton color(Control parent, string caption, Color value)
    {
        var control = new ColorPickerButton { Text = caption, Color = value }; parent.AddChild(control);
        return control;
    }

}
