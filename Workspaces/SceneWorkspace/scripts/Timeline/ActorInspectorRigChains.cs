using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Bones = Godot.Collections.Array;

public partial class ActorInspectorOperations
{
    private void AddRigChains(Control owner, ActorData actor, Bones bones)
    {
        if (Ui<RefCounted>(owner, "model") is not ActorTimeline model) return;
        var tips = Enumerable.Range(0, bones.Count).Where(index => RigTwoBoneReach.CanReach(bones, index)).ToArray();
        if (tips.Length == 0) return;
        var panel = section_page(owner, "IK Chains", "Properties");
        var toolbar = new HBoxContainer();
        panel.AddChild(toolbar);
        var chains = new OptionButton { Name = "RigChains", FitToLongestItem = false, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        toolbar.AddChild(chains);
        var add = new Button { Name = "AddRigChain", Text = "+", TooltipText = "Add a two-bone IK chain" };
        toolbar.AddChild(add);
        var moveUp = new Button { Name = "MoveRigChainUp", Text = "↑", TooltipText = "Solve this chain earlier" };
        toolbar.AddChild(moveUp);
        var moveDown = new Button { Name = "MoveRigChainDown", Text = "↓", TooltipText = "Solve this chain later" };
        toolbar.AddChild(moveDown);
        var remove = new Button { Name = "RemoveRigChain", Text = "×", TooltipText = "Remove the selected chain and its keys" };
        toolbar.AddChild(remove);
        var fields = new VBoxContainer();
        panel.AddChild(fields);
        var refreshFields = new List<Action>();
        string selected = actor.GetMeta("editor_selected_ik_chain", "").AsString(), signature = "";

        void Select(string id)
        {
            selected = id;
            actor.SetMeta("editor_selected_ik_chain", selected);
            Refresh();
        }
        chains.ItemSelected += index => Select(chains.GetItemMetadata((int)index).AsString());
        add.Pressed += () =>
        {
            int bone = actor.GetMeta("editor_selected_bone", -1).AsInt32();
            string id = ActorRigChains.Add(model, actor, bones, tips.Contains(bone) ? bone : tips[0]);
            if (id.Length > 0) Select(id);
        };
        moveUp.Pressed += () => { ActorRigChains.Move(model, actor, selected, -1); Refresh(); };
        moveDown.Pressed += () => { ActorRigChains.Move(model, actor, selected, 1); Refresh(); };
        remove.Pressed += () => ActorRigChains.Remove(model, actor, selected);

        void Refresh()
        {
            if (panel.IsQueuedForDeletion()) return;
            using var state = ActorRigChains.Read(actor);
            using var rows = ActorRigChains.Rows(state);
            string[] order = ActorRigChains.Order(state).Where(id => rows.ContainsKey(id)).ToArray();
            if (!order.Contains(selected)) selected = order.FirstOrDefault() ?? "";
            int selectedIndex = Array.IndexOf(order, selected);
            moveUp.Disabled = selectedIndex <= 0;
            moveDown.Disabled = selectedIndex < 0 || selectedIndex >= order.Length - 1;
            string current = selected + "|" + string.Join(",", order);
            if (current != signature)
            {
                signature = current;
                chains.Clear();
                foreach (string id in order)
                {
                    chains.AddItem("");
                    chains.SetItemMetadata(chains.ItemCount - 1, id);
                    if (id == selected) chains.Select(chains.ItemCount - 1);
                }
                chains.Disabled = remove.Disabled = selected.Length == 0;
                ChainFields(selected);
            }
            for (int i = 0; i < order.Length; i++)
            {
                string label = ActorRigChains.Value(actor, order[i], "name", "Chain").AsString();
                chains.SetItemText(i, label);
            }
            foreach (var updater in refreshFields) updater();
        }
        void ChainFields(string id)
        {
            refreshFields.Clear();
            foreach (Node child in fields.GetChildren())
            {
                fields.RemoveChild(child);
                child.QueueFree();
            }
            if (id.Length == 0)
            {
                add_label(fields, "Add a chain for a connected pair of bones.");
                return;
            }

            var name = new LineEdit { Name = "RigChainName", PlaceholderText = "Chain name", MaxLength = 64,
                Text = ActorRigChains.Value(actor, id, "name", "Chain").AsString() };
            fields.AddChild(name);
            void Rename()
            {
                string text = name.Text.Trim();
                if (text.Length > 0) ActorRigChains.Set(model, actor, id, "name", text);
                name.Text = ActorRigChains.Value(actor, id, "name", "Chain").AsString();
            }
            name.TextSubmitted += _ => Rename();
            name.FocusExited += Rename;
            refreshFields.Add(() => { if (!name.HasFocus()) name.Text = ActorRigChains.Value(actor, id, "name", "Chain").AsString(); });
            add_label(fields, "Tip bone");
            var tip = new OptionButton { Name = "RigChainTip", FitToLongestItem = false };
            fields.AddChild(tip);
            foreach (int bone in tips)
            {
                using var info = bones[bone].AsGodotDictionary();
                tip.AddItem(info["name"].AsString());
            }
            tip.ItemSelected += index => ActorRigChains.Set(model, actor, id, "tip", tips[(int)index]);
            refreshFields.Add(() => tip.Select(Array.IndexOf(tips, ActorRigChains.Value(actor, id, "tip", -1).AsInt32())));
            var segmentRow = new HBoxContainer();
            fields.AddChild(segmentRow);
            segmentRow.AddChild(new Label { Text = "Bones in chain", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
            var segments = new OptionButton { Name = "RigChainSegments", FitToLongestItem = false };
            segmentRow.AddChild(segments);
            int available = -1;
            int Length() => Math.Clamp(ActorRigChains.Value(actor, id, "segments", 2).AsInt32(), 2, Math.Max(2, available));
            segments.ItemSelected += index => ActorRigChains.Set(model, actor, id, "segments", segments.GetItemId((int)index));
            refreshFields.Add(() =>
            {
                int count = Math.Max(2, RigChainReach.Available(bones, ActorRigChains.Value(actor, id, "tip", -1).AsInt32()));
                if (count != available)
                {
                    segments.Clear();
                    for (int i = 2; i <= count; i++) segments.AddItem(i.ToString(), i);
                    available = count;
                }
                segmentRow.Visible = available > 2;
                segments.Select(Math.Clamp(Length(), 2, available) - 2);
            });

            HBoxContainer Header(string field, string title, Variant value)
            {
                var row = new HBoxContainer();
                fields.AddChild(row);
                row.AddChild(new Label { Text = title, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
                string label = "IK / " + name.Text + " / " + title;
                var property = ActorProperty.create("rig_chain_" + field, label, value, true);
                property.options["track_label"] = label;
                BuildKeyframeButtons(owner, row, actor, property, ActorRigChains.Path(id, field), value, refreshFields.Add);
                return row;
            }
            var enabled = new CheckButton { Name = "RigChainEnabled" };
            Header("enabled", "Enabled", true).AddChild(enabled);
            enabled.Toggled += value => ActorRigChains.Set(model, actor, id, "enabled", value);
            refreshFields.Add(() => enabled.SetPressedNoSignal(ActorRigChains.Value(actor, id, "enabled", true).AsBool()));
            BindNumber(Header("weight", "Influence", 1.0), "weight", "RigChainWeight",
                () => ActorRigChains.Value(actor, id, "weight", 1.0).AsDouble(), value => Math.Clamp(value, 0, 1), 1);
            ActorLink("target_actor", "Target actor", "Rig-local target");
            VectorField("target", "Target (rig local)");
            ActorLink("pole_actor", "Pole actor", "Rig-local direction");
            VectorField("bend", "Bend direction");
            var flexionHeader = Header("flexion", "Joint flexion limits (°)", RigTwoBoneReach.FullFlexion);
            var jointOverrides = new MenuButton
            {
                Name = "RigJointFlexion", Text = "Individual joints", TooltipText = "Set a different range on a specific joint."
            };
            flexionHeader.AddChild(jointOverrides);
            var jointMenu = jointOverrides.GetPopup();
            jointMenu.AboutToPopup += () =>
            {
                jointMenu.Clear();
                int bone = ActorRigChains.Value(actor, id, "tip", -1).AsInt32();
                for (int step = 1; step < Length() && bone >= 0 && bone < bones.Count; step++)
                {
                    using var definition = bones[bone].AsGodotDictionary();
                    jointMenu.AddItem(definition["name"].AsString(), bone);
                    bone = definition["parent"].AsInt32();
                }
            };
            var limits = new HBoxContainer { TooltipText = "Applies to every bend in the chain. 0° is fully extended, 180° is fully folded." };
            fields.AddChild(limits);
            Vector2 Flexion() => ActorRigChains.Value(actor, id, "flexion", RigTwoBoneReach.FullFlexion).AsVector2();
            BindNumber(limits, "flexion", "RigChainMinimumFlexion", () => Flexion().X, value =>
            {
                var range = Flexion();
                range.X = Math.Min((float)value, range.Y);
                return range;
            }, 180).Prefix = "Min ";
            BindNumber(limits, "flexion", "RigChainMaximumFlexion", () => Flexion().Y, value =>
            {
                var range = Flexion();
                range.Y = Math.Max((float)value, range.X);
                return range;
            }, 180).Prefix = "Max ";

            var jointKeys = new HBoxContainer { Visible = false };
            fields.AddChild(jointKeys);
            int selectedJoint = -1;
            Action? updateJointKeys = null;
            refreshFields.Add(() =>
            {
                int current = ActorRigChains.Value(actor, id, "tip", -1).AsInt32();
                bool available = false;
                for (int step = 1; step < Length() && current >= 0 && current < bones.Count; step++)
                {
                    if (current == selectedJoint)
                    {
                        available = true;
                        break;
                    }
                    using var definition = bones[current].AsGodotDictionary();
                    current = definition["parent"].AsInt32();
                }
                jointKeys.Visible = available;
                if (available) updateJointKeys?.Invoke();
            });
            jointMenu.IdPressed += index =>
            {
                int bone = (int)index;
                if (bone < 0 || bone >= bones.Count) return;
                if (selectedJoint != bone)
                {
                    selectedJoint = bone;
                    foreach (Node child in jointKeys.GetChildren())
                    {
                        jointKeys.RemoveChild(child);
                        child.QueueFree();
                    }
                    using var definition = bones[bone].AsGodotDictionary();
                    string boneName = definition["name"].AsString();
                    string field = ActorRigChains.JointFlexionField(bone);
                    string trackLabel = $"IK / {name.Text} / {boneName} / Flexion limits";
                    var editJoint = new Button
                    {
                        Text = boneName,
                        TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                        SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                        TooltipText = $"Edit {boneName} flexion limits"
                    };
                    editJoint.Pressed += () => EditJointLimits(bone);
                    jointKeys.AddChild(editJoint);
                    var property = ActorProperty.create("rig_chain_" + field, trackLabel, ActorRigChains.InheritFlexion, true);
                    property.options["track_label"] = trackLabel;
                    BuildKeyframeButtons(owner, jointKeys, actor, property, ActorRigChains.Path(id, field),
                        ActorRigChains.InheritFlexion, updater => updateJointKeys = updater);
                }
                jointKeys.Show();
                EditJointLimits(bone);
            };

            void EditJointLimits(int bone)
            {
                if (bone < 0 || bone >= bones.Count) return;
                string field = ActorRigChains.JointFlexionField(bone);
                using var definition = bones[bone].AsGodotDictionary();
                var dialog = new ConfirmationDialog
                {
                    Name = "JointFlexionDialog", Title = "Joint limits · " + definition["name"].AsString(),
                    OkButtonText = "Apply", Unresizable = true
                };
                owner.AddChild(dialog);
                var form = new VBoxContainer { CustomMinimumSize = new Vector2(270, 0) };
                dialog.AddChild(form);
                var current = ActorRigChains.Value(actor, id, field, ActorRigChains.InheritFlexion).AsVector2();
                bool inherited = current == ActorRigChains.InheritFlexion;
                var shareLimits = new CheckButton { Name = "InheritJointFlexion", Text = "Use chain limits", ButtonPressed = inherited };
                form.AddChild(shareLimits);
                var range = inherited ? Flexion() : current;
                var minimum = new SpinBox { Name = "JointFlexionMin", Prefix = "Minimum ", Suffix = "°",
                    MinValue = 0, MaxValue = 180, Step = .1, Value = range.X, Editable = !inherited };
                var maximum = new SpinBox { Name = "JointFlexionMax", Prefix = "Maximum ", Suffix = "°",
                    MinValue = 0, MaxValue = 180, Step = .1, Value = range.Y, Editable = !inherited };
                form.AddChild(minimum);
                form.AddChild(maximum);
                shareLimits.Toggled += enabled => minimum.Editable = maximum.Editable = !enabled;
                minimum.ValueChanged += value => { if (value > maximum.Value) maximum.SetValueNoSignal(value); };
                maximum.ValueChanged += value => { if (value < minimum.Value) minimum.SetValueNoSignal(value); };
                dialog.Confirmed += () =>
                {
                    ActorRigChains.Set(model, actor, id, field, shareLimits.ButtonPressed ? ActorRigChains.InheritFlexion :
                        new Vector2((float)minimum.Value, (float)maximum.Value));
                    dialog.QueueFree();
                };
                dialog.Canceled += dialog.QueueFree;
                dialog.PopupCentered();
            }

            void ActorLink(string field, string label, string fallback)
            {
                add_label(fields, label);
                var picker = new OptionButton { Name = "RigChain_" + field, FitToLongestItem = false };
                fields.AddChild(picker);
                (string Id, string Label)[] previous = Array.Empty<(string, string)>();
                picker.ItemSelected += item => ActorRigChains.Set(model, actor, id, field, picker.GetItemMetadata((int)item));
                refreshFields.Add(() =>
                {
                    var entries = model.actors.Where(candidate => candidate != actor && candidate.get_value("position").VariantType == Variant.Type.Vector3)
                        .Select(candidate => (candidate.id, candidate.display_name)).Prepend(("", fallback)).ToArray();
                    if (!previous.SequenceEqual(entries))
                    {
                        previous = entries;
                        picker.Clear();
                        foreach (var (actorId, actorLabel) in entries)
                        {
                            picker.AddItem(actorLabel);
                            picker.SetItemMetadata(picker.ItemCount - 1, actorId);
                        }
                    }
                    string linked = ActorRigChains.Value(actor, id, field, "").AsString();
                    picker.Select(Math.Max(0, Array.FindIndex(previous, entry => entry.Id == linked)));
                });
            }

            void VectorField(string field, string title)
            {
                Header(field, title, Vector3.Zero);
                var row = new HBoxContainer();
                fields.AddChild(row);
                for (int axis = 0; axis < 3; axis++)
                {
                    int component = axis;
                    Vector3 Value() => ActorRigChains.Value(actor, id, field, Vector3.Zero).AsVector3();
                    var input = BindNumber(row, field, $"RigChain_{field}_{axis}", () => Value()[component], number =>
                    {
                        var updated = Value();
                        updated[component] = (float)number;
                        return updated;
                    });
                    input.Prefix = "XYZ"[axis] + " ";
                }
            }
            SpinBox BindNumber(Control parent, string field, string controlName, Func<double> read,
                Func<double, Variant> value, double maximum = 0)
            {
                var input = (DragNumber)number(owner, read(), .01);
                input.Name = controlName;
                input.CustomMinimumSize = new Vector2(56, 0);
                if (maximum > 0)
                {
                    input.MinValue = 0;
                    input.MaxValue = maximum;
                    input.AllowGreater = input.AllowLesser = false;
                }
                parent.AddChild(input);
                var path = ActorRigChains.Path(id, field);
                void ClearPreview()
                {
                    if (actor.animation_previews.Remove(string.Join(" / ", path)))
                        model.EmitSignal(ActorTimeline.SignalName.changed);
                }
                void Commit(double next)
                {
                    Variant desired = value(next);
                    ClearPreview();
                    ActorRigChains.Set(model, actor, id, field, desired);
                }
                input.preview_changed += next => model.preview_animation_value(actor, path, value(next));
                input.drag_committed += Commit;
                input.drag_cancelled += ClearPreview;
                input.ValueChanged += next => { if (!input.dragging && !owner.Get("_syncing").AsBool()) Commit(next); };
                refreshFields.Add(() =>
                {
                    if (!input.dragging && !input.GetLineEdit().HasFocus()) input.SetValueNoSignal(read());
                });
                return input;
            }
        }

        Refresh();
        owner.Get("_updaters").AsGodotArray().Add(Callable.From(Refresh));
    }
}
