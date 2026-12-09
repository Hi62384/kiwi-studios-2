using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class RigUiInspector
{
    private const string DiagnosticPoses = "rig_diagnostic_poses";
    private static readonly string[] PoseChannels = ["position", "rotation", "scale"];
    private static readonly (string Name, Vector3 Rotation)[] JointChecks =
    [
        ("Bend elbow", new Vector3(90, 0, 0)),
        ("Bend knee", new Vector3(-75, 0, 0)),
        ("Raise arm", new Vector3(0, 0, 70)),
        ("Rotate wrist", new Vector3(0, 65, 0)),
        ("Bend tail", new Vector3(35, 0, 0))
    ];

    private static void AddDiagnosticPoses(Control workspace, VBoxContainer parent, KiwiModelComponent rig, Action refresh)
    {
        if (Session(workspace) is not KiwiModelSession session || !session.document.editable_component(rig)) return;
        RigUiToolbar.Label(parent, "DIAGNOSTIC POSES");
        var jointMenu = new MenuButton { Text = "Test selected joint ▾",
            TooltipText = "Apply a predefined local rotation to the selected bone to inspect weight deformation." };
        parent.AddChild(jointMenu);
        var popup = jointMenu.GetPopup();
        for (int index = 0; index < JointChecks.Length; index++) popup.AddItem(JointChecks[index].Name, index);
        popup.IdPressed += id =>
        {
            if (!Current() || id < 0 || id >= JointChecks.Length) return;
            var editor = RigUiToolbar.Editor(workspace);
            int index = editor.selected_bone;
            if (editor.rig() != rig || (uint)index >= (uint)rig.bones.Count) return;
            var test = JointChecks[(int)id];
            var bone = rig.bones[index];
            var rest = bone["rest"].AsTransform3D().Basis.GetRotationQuaternion();
            var rotation = rest * Quaternion.FromEuler(test.Rotation * (Mathf.Pi / 180f));
            Apply(test.Name, () => bone["rotation"] = RigJointLimits.Clamp(bone, rotation.GetEuler() * (180f / Mathf.Pi)));
        };
        using var poses = rig.parameters.GetValueOrDefault(DiagnosticPoses, new Settings()).AsGodotDictionary();
        var picker = new OptionButton { ClipText = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        parent.AddChild(picker);
        foreach (var key in poses.Keys) picker.AddItem(key.AsString());
        if (picker.ItemCount > 0) picker.Select(0);
        var row = new HBoxContainer();
        parent.AddChild(row);
        var apply = new Button { Text = "Apply", Disabled = picker.ItemCount == 0 };
        var remove = new Button { Text = "Delete", Disabled = picker.ItemCount == 0 };
        var save = new Button { Text = "Save current…" };
        row.AddChild(save);
        row.AddChild(apply);
        row.AddChild(remove);

        bool Current() => GodotObject.IsInstanceValid(workspace) && workspace.IsInsideTree() &&
            Session(workspace)==session && session.document.component(rig.id) == rig && session.document.editable_component(rig);
        string Selected() => picker.Selected >= 0 ? picker.GetItemText(picker.Selected) : "";
        void Apply(string title, Action change)
        {
            if (!Current()) return;
            if (session._gesture.Count > 0 && !session._pending_source_valid())
            {
                workspace.Get("status").As<Label>().Text = "Finish the current modeling gesture before changing a diagnostic pose.";
                refresh();
                return;
            }
            session.begin();
            // Beginning the transaction may cancel a pending operation and
            // restore a different document. Never write the captured rig into
            // a discarded snapshot or consume another gesture's undo entry.
            if (!Current()) { session.cancel(); refresh(); return; }
            try { change(); session.commit(title); }
            catch { session.cancel(); throw; }
            refresh();
        }

        save.Pressed += () =>
        {
            var dialog = new ConfirmationDialog { Title = "Save Diagnostic Pose", OkButtonText = "Save" };
            var name = new LineEdit { PlaceholderText = "Pose name", MaxLength = 80 };
            dialog.AddChild(name);
            workspace.AddChild(dialog);
            dialog.GetOkButton().Disabled = true;
            name.TextChanged += value => dialog.GetOkButton().Disabled = string.IsNullOrWhiteSpace(value);
            dialog.Confirmed += () =>
            {
                string title = name.Text.Trim();
                if (Current() && title.Length > 0)
                {
                    using var snapshot = new Settings();
                    foreach (var bone in rig.bones)
                    {
                        using var channels = new Settings();
                        foreach (string channel in PoseChannels) channels[channel] = bone[channel];
                        snapshot[bone["id"]] = channels;
                    }
                    using var next = rig.parameters.GetValueOrDefault(DiagnosticPoses, new Settings()).AsGodotDictionary().Duplicate(true);
                    string unique = title;
                    for (int suffix = 2; next.ContainsKey(unique); suffix++) unique = $"{title} ({suffix})";
                    next[unique] = snapshot;
                    Apply("Save diagnostic pose", () => rig.parameters[DiagnosticPoses] = next);
                }
                dialog.QueueFree();
            };
            dialog.Canceled += dialog.QueueFree;
            dialog.CloseRequested += dialog.QueueFree;
            dialog.PopupCentered(new Vector2I(310, 0));
            name.GrabFocus();
        };
        apply.Pressed += () =>
        {
            if (!Current()) return;
            using var library = rig.parameters.GetValueOrDefault(DiagnosticPoses, new Settings()).AsGodotDictionary();
            if (!library.TryGetValue(Selected(), out var saved) || saved.VariantType != Variant.Type.Dictionary) return;
            using var pose = saved.AsGodotDictionary();
            Apply("Apply diagnostic pose", () =>
            {
                foreach (var bone in rig.bones)
                {
                    if (!pose.TryGetValue(bone["id"], out var stored) || stored.VariantType != Variant.Type.Dictionary) continue;
                    using var channels = stored.AsGodotDictionary();
                    foreach (string channel in PoseChannels)
                        if (channels.TryGetValue(channel, out var value) && value.VariantType == Variant.Type.Vector3 &&
                            value.AsVector3().IsFinite())
                        {
                            Vector3 vector=value.AsVector3();
                            if(channel=="rotation")vector=RigJointLimits.Clamp(bone,vector);
                            else if(channel=="scale")for(int axis=0;axis<3;axis++)
                                if(Mathf.Abs(vector[axis])<.001f)vector[axis]=vector[axis]<0?-.001f:.001f;
                            bone[channel]=vector;
                        }
                }
            });
        };
        remove.Pressed += () =>
        {
            if (!Current()) return;
            using var next = rig.parameters.GetValueOrDefault(DiagnosticPoses, new Settings()).AsGodotDictionary().Duplicate(true);
            if (!next.Remove(Selected())) return;
            Apply("Delete diagnostic pose", () => rig.parameters[DiagnosticPoses] = next);
        };
    }
}
