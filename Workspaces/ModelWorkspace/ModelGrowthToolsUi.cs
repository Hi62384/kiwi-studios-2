using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class ModelWorkspaceOperations
{
    private static void BuildGroomMask(Node parent, KiwiGroomTool tool, KiwiSurfaceGrowthData data, string component)
    {
        var picker = new OptionButton { Name = "GrowthBrushMask", FitToLongestItem = false,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            TooltipText = "Use Select strands to pick a face or clump. Use Guide to choose a guide. Saved local assignments are also available." };
        var row = new HBoxContainer();
        parent.AddChild(row);
        row.AddChild(new Label { Text = "Groom mask" });
        row.AddChild(picker);
        void Add(string caption, string id)
        {
            picker.AddItem(caption);
            int index = picker.ItemCount - 1;
            picker.SetItemMetadata(index, id);
            if (tool.MaskComponent == component && tool.MaskMode == id) picker.Select(index);
        }
        Add("All strands", "");
        Add("Selected strand's face", "@face");
        Add("Selected guide group", "@guide");
        Add("Selected clump", "@clump");
        foreach (var region in data.regions)
        {
            string id = GrowthValue(region, "id", "").AsString();
            if (id.Length != 0) Add(GrowthValue(region, "name", "Local region").AsString(), id);
        }
        if (tool.MaskComponent == component && picker.Selected == 0) tool.MaskMode = "";
        picker.ItemSelected += index =>
        {
            tool.MaskMode = picker.GetItemMetadata((int)index).AsString();
            tool.MaskComponent = component;
        };
    }

    public void growth_build_presets(Control workspace, Node parent, Resource data)
    {
        var tool = GroomTool(workspace); var row = new HBoxContainer(); parent.AddChild(row); var presets = new OptionButton { FitToLongestItem = false, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; row.AddChild(presets); presets.AddItem("Brush presets"); var saved = data.Get("brush_presets").AsGodotArray();
        foreach (var value in saved) { var preset = value.AsGodotDictionary(); string name = preset["tool"].AsString(); presets.AddIconItem(growth_icon(name), name + " · " + Mathf.Snapped(preset["radius"].AsDouble(), .01).ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        int selected = tool.Get("selected_preset").AsInt32(); if (selected >= 0 && selected < saved.Count) presets.Select(selected + 1);
        presets.ItemSelected += index =>
        {
            if (index == 0) { tool.Set("selected_preset", -1); return; } tool.Set("selected_preset", index - 1);
            tool.Set("symmetry_offset", 0.0);
            tool.Set("reset_channel", 0);
            foreach (var pair in saved[(int)index - 1].AsGodotDictionary()) tool.Set(pair.Key.AsStringName(), pair.Value); workspace.Set("_refresh_pending", true);
        };
        var session = Session(workspace);
        foreach (bool fresh in new[] { false, true }) AddButton(row, fresh ? "+" : "Save", () =>
        {
            var preset = new Settings(); foreach (string field in new[] { "tool", "radius", "strength", "falloff", "spacing", "value", "frequency", "symmetry", "symmetry_offset", "through", "replace", "target_cut", "reset_channel", "paint_color", "clump_start", "clump_end", "clump_variation" }) preset[field] = tool.Get(field);
            Action(session, "Save groom brush preset", () =>
            {
                int at = tool.Get("selected_preset").AsInt32(); if (fresh || at < 0 || at >= saved.Count) { if (saved.Count < 32) { saved.Add(preset); tool.Set("selected_preset", saved.Count - 1); } } else saved[at] = preset;
            });
        });
        if (selected >= 0 && selected < saved.Count) AddButton(row, "×", () => Action(session, "Delete groom brush preset", () => { saved.RemoveAt(tool.Get("selected_preset").AsInt32()); tool.Set("selected_preset", -1); }));
    }
    public void growth_build_individual(Control workspace, Node parent, Resource data)
    {
        var tool = GroomTool(workspace); Settings? root = null;
        foreach (var value in data.Get("roots").AsGodotArray()) { var candidate = value.AsGodotDictionary(); if (candidate["id"].AsInt64() == tool.Get("selected_root").AsInt64()) { root = candidate; break; } }
        if (root == null) { Label(parent, "Click a strand root to edit it."); return; }
        string id = root["id"].AsInt64().ToString(System.Globalization.CultureInfo.InvariantCulture); Label(parent, "STRAND " + id); var values = _growth.style(data, root); var basis = _growthSettings.base_settings(data);
        Settings Individual() { var all = GrowthDict(data, "individual"); if (!all.ContainsKey(id)) all[id] = new Settings(); return all[id].AsGodotDictionary(); }
        foreach (var (field, title, fallback, minimum, maximum) in new[] {
            ("length", "Length", values["length"].AsDouble(), 0.0, 100.0), ("thickness", "Thickness", GrowthValue(basis, "thickness", .01).AsDouble(), .0001, 2.0),
            ("width", "Feather width", GrowthValue(basis, "width", .14).AsDouble(), .0001, 10.0), ("curl", "Curl", 0.0, -4.0, 4.0), ("roll", "Roll (degrees)", 0.0, -180.0, 180.0), ("frizz", "Frizz", 0.0, 0.0, 2.0) })
            Number(workspace, parent, title, GrowthValue(values, field, fallback).AsDouble(), minimum, maximum, .001, next => { Individual()[field] = next; GrowthChanged(data); });
        foreach (string field in new[] { "direction", "offset" }) for (int axis = 0; axis < 3; axis++)
        {
            int at = axis; Vector3 fallback = field == "direction" ? Vector3.Up : Vector3.Zero, initial = GrowthValue(values, field, fallback).AsVector3();
            Number(workspace, parent, field.Capitalize() + " " + "XYZ"[at], initial[at], -10, 10, .01, next => { var own = Individual(); Vector3 vector = GrowthValue(own, field, GrowthValue(values, field, fallback)).AsVector3(); vector[at] = (float)next; own[field] = vector; GrowthChanged(data); });
        }
        var session = Session(workspace); AddButton(parent, "Reset selected strand", () => Action(session, "Reset strand", () => { GrowthDict(data, "individual").Remove(id); GrowthChanged(data); }));
    }
    public void growth_build_guides(Control workspace, Node parent, Resource data)
    {
        var tool = GroomTool(workspace); Label(parent, "Click root → guide · Drag gold handles"); var choose = new OptionButton { FitToLongestItem = false }; parent.AddChild(choose); var guides = GrowthDict(data, "guides");
        foreach (var pair in guides) { string id = pair.Key.AsString(); choose.AddItem("Guide " + (choose.ItemCount + 1)); choose.SetItemMetadata(choose.ItemCount - 1, id); if (id == tool.Get("selected_guide").AsString()) choose.Select(choose.ItemCount - 1); }
        void SelectGuide(string id)
        {
            tool.selected_guide = id;
            if (guides.TryGetValue(id, out var entry))
                tool.selected_root = GrowthValue(entry.AsGodotDictionary(), "root", -1).AsInt32();
            workspace.Set("_refresh_pending", true);
            GrowthCanvas(workspace).Get("overlay").As<Control>().QueueRedraw();
        }
        choose.ItemSelected += index => SelectGuide(choose.GetItemMetadata((int)index).AsString());
        string selected = tool.selected_guide;
        if (!guides.TryGetValue(selected, out var value))
        {
            if (choose.ItemCount == 0) return;
            selected = choose.GetItemMetadata(0).AsString();
            choose.Select(0);
            SelectGuide(selected);
            value = guides[selected];
        }
        var guide = value.AsGodotDictionary(); var session = Session(workspace);
        var rotate = new CheckButton { Name = "GrowthRotateGuide", Text = "Rotate in viewport", ButtonPressed = tool.Get("rotate_guide").AsBool() };
        parent.AddChild(rotate);
        rotate.Toggled += next =>
        {
            tool.Set("rotate_guide", next);
            GrowthCanvas(workspace).Get("overlay").As<Control>().QueueRedraw();
        };
        var locked = new CheckButton { Text = "Lock guide", ButtonPressed = GrowthValue(guide, "locked", false).AsBool() };
        parent.AddChild(locked);
        locked.Toggled += next => Action(session, "Lock groom guide", () =>
        {
            guides[selected].AsGodotDictionary()["locked"] = next;
            workspace.Set("_refresh_pending", true);
        });
        if (!locked.ButtonPressed)
        {
            void Field(string key, string title, double minimum, double maximum, double fallback) =>
                Number(workspace, parent, title, GrowthValue(guide, key, fallback).AsDouble(), minimum, maximum, .01,
                    next => { guides[selected].AsGodotDictionary()[key] = next; GrowthChanged(data); });
            Field("length_scale", "Guide length", .01, 10, 1);
            for (int axis = 0; axis < 3; axis++)
            {
                int at = axis;
                Number(workspace, parent, "Guide rotation " + "XYZ"[at], Mathf.RadToDeg(GrowthValue(guide, "rotation", Vector3.Zero).AsVector3()[at]),
                    -360, 360, 1, next =>
                    {
                        var own = guides[selected].AsGodotDictionary();
                        Vector3 rotation = GrowthValue(own, "rotation", Vector3.Zero).AsVector3();
                        rotation[at] = Mathf.DegToRad((float)next);
                        own["rotation"] = rotation;
                        GrowthChanged(data);
                    });
            }
            Field("influence", "Guide influence", 0, 1, 1);
            BuildGuidePointActions(workspace, parent, data, guides, selected, guide, tool, session);
        }
        var row = new HFlowContainer(); parent.AddChild(row);
        AddButton(row, "Mirror guide", () =>
        {
            string result = _growth.mirror_guide(tool);
            if (result.Length > 0) GrowthNotice(workspace, result);
            else workspace.Set("_refresh_pending", true);
        });
        AddButton(row, "Duplicate guide", () =>
        {
            string result = tool.DuplicateGuide();
            if (result.Length > 0) GrowthNotice(workspace, result);
            else workspace.Set("_refresh_pending", true);
        });
        if (!locked.ButtonPressed)
            AddButton(row, "Remove guide", () => Action(session, "Remove groom guide", () =>
            {
                guides.Remove(selected);
                void RemoveAssignments(Settings assignments)
                {
                    foreach (var entry in assignments.Values)
                    {
                        using var assignment = entry.AsGodotDictionary();
                        using var weights = GrowthValue(assignment, "guide_weights", new Settings()).AsGodotDictionary();
                        if (weights.Remove(selected)) assignment["guide_weights"] = weights;
                        if (GrowthValue(assignment, "guide", "").AsString() != selected) continue;
                        string replacement = "";
                        double best = double.NegativeInfinity;
                        foreach (var pair in weights)
                        {
                            double weight = pair.Value.AsDouble();
                            if (!double.IsFinite(weight) || weight <= best || !guides.ContainsKey(pair.Key)) continue;
                            best = weight;
                            replacement = pair.Key.AsString();
                        }
                        // Keep an explicit empty value in layered overrides so a
                        // removed guide cannot reappear from a lower layer.
                        assignment["guide"] = replacement;
                    }
                }
                RemoveAssignments(GrowthDict(data, "groom"));
                RemoveAssignments(GrowthDict(data, "individual"));
                RemoveAssignments(GrowthDict(data, "pending"));
                foreach (var entry in data.Get("groom_layers").AsGodotArray())
                {
                    using var layer = entry.AsGodotDictionary();
                    if (layer.TryGetValue("changes", out var changes) && changes.VariantType == Variant.Type.Dictionary)
                        RemoveAssignments(changes.AsGodotDictionary());
                }
                tool.selected_guide = "";
                GrowthChanged(data);
            }));
    }

    private static void BuildGuidePointActions(Control workspace, Node parent, Resource data, Settings guides,
        string selected, Settings guide, KiwiGroomTool tool, RefCounted session)
    {
        int count = guide["points"].AsVector3Array().Length;
        if (count < 2) return;
        if (tool.ControlPointGuide != selected)
        {
            tool.ControlPointGuide = selected;
            tool.ControlPoint = 1;
        }
        var points = new OptionButton();
        parent.AddChild(points);
        for (int i = 0; i < count; i++) points.AddItem(i == 0 ? "Root" : i == count - 1 ? "Tip" : "Control point " + i);
        points.Select(Math.Clamp(tool.ControlPoint, 0, count - 1));
        points.ItemSelected += index =>
        {
            tool.ControlPoint = (int)index;
            GrowthCanvas(workspace).Get("overlay").As<Control>().QueueRedraw();
        };
        var actions = new HFlowContainer();
        parent.AddChild(actions);
        void Edit(string label, Func<Vector3[], Vector3[]?> change)
        {
            if (!guides.TryGetValue(selected, out var current)) return;
            using var own = current.AsGodotDictionary();
            if (GrowthValue(own, "locked", false).AsBool()) return;
            var result = change(own["points"].AsVector3Array());
            if (result == null) return;
            Action(session, label, () =>
            {
                own["points"] = result;
                GrowthChanged(data);
                workspace.Set("_refresh_pending", true);
            });
        }
        AddButton(actions, "Insert after", () => Edit("Insert guide point", curve =>
        {
            if (curve.Length is < 2 or >= 64) return null;
            int at = Math.Clamp(points.Selected, 0, curve.Length - 1);
            var list = curve.ToList();
            Vector3 next = at < curve.Length - 1 ? curve[at].Lerp(curve[at + 1], .5f)
                : curve[at] + (curve[at] - curve[at - 1]) * .5f;
            list.Insert(at + 1, next);
            tool.ControlPoint = at + 1;
            return list.ToArray();
        }));
        AddButton(actions, "Remove point", () => Edit("Remove guide point", curve =>
        {
            if (points.Selected <= 0 || points.Selected >= curve.Length || curve.Length <= 2) return null;
            var list = curve.ToList();
            list.RemoveAt(points.Selected);
            tool.ControlPoint = Math.Min(points.Selected, list.Count - 1);
            return list.ToArray();
        }));
        AddButton(actions, "Smooth guide", () => Edit("Smooth groom guide", curve =>
        {
            if (curve.Length < 3) return null;
            var result = (Vector3[])curve.Clone();
            for (int i = 1; i < curve.Length - 1; i++) result[i] = curve[i] * .5f + (curve[i - 1] + curve[i + 1]) * .25f;
            return result;
        }));
        AddButton(actions, "Even spacing", () => Edit("Redistribute guide points", curve =>
            curve.Length > 2 ? KiwiSurfaceGrowth.resample_curve(curve, curve.Length) : null));
    }
}
