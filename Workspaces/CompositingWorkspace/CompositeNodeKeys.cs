using Godot;
using System;
using System.Globalization;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal static class CompositeNodeKeys
{
    internal static void Open(CompositingWorkspace workspace, Resource original, CompositeGraphNode node)
    {
        var tracks = node.parameter_tracks.Duplicate(true);
        var dialog = new ConfirmationDialog { Title = $"{node.kind} Parameter Keys", OkButtonText = "Apply" };
        workspace.AddChild(dialog);
        var panel = new VBoxContainer { CustomMinimumSize = new Vector2(360, 275) };
        dialog.AddChild(panel);
        var parameters = new OptionButton();
        panel.AddChild(parameters);
        var keys = new ItemList { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        panel.AddChild(keys);
        var row = new HBoxContainer();
        panel.AddChild(row);
        var time = new SpinBox
        {
            MinValue = 0, MaxValue = original.Get("duration").AsDouble(), Step = .001, Suffix = " s",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        row.AddChild(time);
        var move = new Button { Text = "Move" };
        var remove = new Button { Text = "Delete key" };
        row.AddChild(move);
        row.AddChild(remove);
        var valueRow = new HBoxContainer();
        valueRow.AddChild(new Label { Text = "Value" });
        panel.AddChild(valueRow);
        var interpolationRow = new HBoxContainer();
        interpolationRow.AddChild(new Label { Text = "To next key", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var interpolation = new OptionButton();
        interpolation.AddItem("Linear");
        interpolation.AddItem("Smoothstep");
        interpolation.AddItem("Hold");
        interpolationRow.AddChild(interpolation);
        panel.AddChild(interpolationRow);
        int keyIndex = -1;
        bool edited = false;
        string Key() => parameters.Selected >= 0 ? parameters.GetItemMetadata(parameters.Selected).AsString() : "";
        Godot.Collections.Array Keys() => tracks.TryGetValue(Key(), out var current) ? current.AsGodotArray() : new();
        static string Description(Settings entry)
        {
            string time = entry["time"].AsDouble().ToString("0.###", CultureInfo.InvariantCulture);
            var value = entry["value"];
            string display = value.VariantType == Variant.Type.Color ? "#" + value.AsColor().ToHtml() : value.ToString();
            return time + " s     " + display;
        }
        void SelectKey(int index)
        {
            using var rows = Keys();
            keyIndex = index >= 0 && index < rows.Count ? index : -1;
            bool active = keyIndex >= 0;
            time.Editable = active;
            move.Disabled = remove.Disabled = !active;
            valueRow.Visible = interpolationRow.Visible = active;
            for (int child = valueRow.GetChildCount() - 1; child >= 1; child--)
            {
                Node control = valueRow.GetChild(child);
                valueRow.RemoveChild(control);
                control.QueueFree();
            }
            if (!active) return;
            using var entry = rows[keyIndex].AsGodotDictionary();
            time.SetValueNoSignal(entry["time"].AsDouble());
            var value = entry["value"];
            bool stepped = value.VariantType is Variant.Type.Int or Variant.Type.Bool or Variant.Type.String;
            interpolation.Disabled = stepped || index == rows.Count - 1;
            interpolation.Select(stepped ? 2 : entry.GetValueOrDefault("interpolation", "").AsString() switch
            {
                "smooth" => 1,
                "hold" => 2,
                _ => 0
            });
            string parameter = Key();
            void Assign(Variant changed)
            {
                if (parameter != Key() || keyIndex != index) return;
                using var current = Keys();
                if (index >= current.Count) return;
                using var selected = current[index].AsGodotDictionary();
                if (selected["value"].Equals(changed)) return;
                selected["value"] = changed;
                keys.SetItemText(index, Description(selected));
                edited = true;
            }
            void Number(double initial, string prefix, bool integer, Action<double> change)
            {
                var spin = new SpinBox { AllowGreater = true, AllowLesser = true,
                    MinValue = -1000, MaxValue = 1000, Step = integer ? 1 : .001, Prefix = prefix,
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                spin.SetValueNoSignal(initial);
                valueRow.AddChild(spin);
                spin.ValueChanged += number => { if (double.IsFinite(number)) change(number); };
            }
            switch (value.VariantType)
            {
                case Variant.Type.Int:
                    Number(value.AsDouble(), "", true, number => Assign(number >= long.MaxValue ? long.MaxValue :
                        number <= long.MinValue ? long.MinValue : (long)number));
                    break;
                case Variant.Type.Float:
                    Number(value.AsDouble(), "", false, number => Assign(number));
                    break;
                case Variant.Type.Vector2:
                case Variant.Type.Vector3:
                    bool vector2 = value.VariantType == Variant.Type.Vector2;
                    Vector3 vector = vector2 ? new Vector3(value.AsVector2().X, value.AsVector2().Y, 0) : value.AsVector3();
                    for (int axis = 0; axis < (vector2 ? 2 : 3); axis++)
                    {
                        int component = axis;
                        Number(vector[component], "XYZ"[axis] + " ", false, number =>
                        {
                            if (Math.Abs(number) > float.MaxValue) return;
                            vector[component] = (float)number;
                            Assign(vector2 ? Variant.From(new Vector2(vector.X, vector.Y)) : Variant.From(vector));
                        });
                    }
                    break;
                case Variant.Type.Color:
                    var color = new ColorPickerButton { Color = value.AsColor(), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                    valueRow.AddChild(color);
                    color.ColorChanged += colorValue => Assign(colorValue);
                    break;
                case Variant.Type.Bool:
                    var check = new CheckButton { ButtonPressed = value.AsBool() };
                    valueRow.AddChild(check);
                    check.Toggled += state => Assign(state);
                    break;
                default:
                    valueRow.AddChild(new Label { Text = value.ToString(), TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis });
                    break;
            }
        }
        void RefreshKeys(int selected = -1)
        {
            keys.Clear();
            using var rows = Keys();
            foreach (var item in rows)
            {
                using var entry = item.AsGodotDictionary();
                keys.AddItem(Description(entry));
            }
            int index = Math.Min(selected, rows.Count - 1);
            if (index >= 0) keys.Select(index);
            SelectKey(index);
        }
        foreach (string parameter in tracks.Keys.Select(item => item.AsString()).OrderBy(name => name, StringComparer.Ordinal))
        {
            parameters.AddItem(parameter.Replace('_', ' '));
            parameters.SetItemMetadata(parameters.ItemCount - 1, parameter);
        }
        parameters.Select(0);
        parameters.ItemSelected += _ => RefreshKeys();
        keys.ItemSelected += index => SelectKey((int)index);
        interpolation.ItemSelected += item =>
        {
            using var rows = Keys();
            if (keyIndex < 0 || keyIndex >= rows.Count - 1 || interpolation.Disabled) return;
            using var entry = rows[keyIndex].AsGodotDictionary();
            if (item == 0) entry.Remove("interpolation");
            else entry["interpolation"] = item == 1 ? "smooth" : "hold";
            edited = true;
        };
        move.Pressed += () =>
        {
            using var rows = Keys();
            if (keyIndex < 0 || keyIndex >= rows.Count) return;
            using var moving = rows[keyIndex].AsGodotDictionary();
            double value = time.Value;
            if (!double.IsFinite(value) || Math.Abs(moving["time"].AsDouble() - value) <= .00001) return;
            rows.RemoveAt(keyIndex);
            int insert = 0;
            while (insert < rows.Count && rows[insert].AsGodotDictionary()["time"].AsDouble() < value - .00001) insert++;
            moving["time"] = value;
            if (insert < rows.Count && Math.Abs(rows[insert].AsGodotDictionary()["time"].AsDouble() - value) <= .00001)
                rows[insert] = moving;
            else rows.Insert(insert, moving);
            edited = true;
            RefreshKeys(insert);
        };
        remove.Pressed += () =>
        {
            using var rows = Keys();
            if (keyIndex < 0 || keyIndex >= rows.Count) return;
            rows.RemoveAt(keyIndex);
            edited = true;
            RefreshKeys(Math.Max(0, keyIndex - 1));
        };
        dialog.Confirmed += () =>
        {
            if (edited && workspace.document == original)
            {
                var before = (Resource)original.Duplicate(true);
                foreach (var key in tracks.Keys.ToArray())
                    if (tracks[key].AsGodotArray().Count == 0) tracks.Remove(key);
                node.parameter_tracks = tracks;
                workspace._commit("Edit node parameter keys", before);
            }
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        RefreshKeys(0);
        dialog.PopupCentered();
    }
}
