using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    private void ChooseReferenceShot()
    {
        if (_work != null) return;
        if (document.camera_samples.Count == 0 && document.reconstructed_points.Count == 0)
        {
            _status.Text = "Solve this shot before aligning it to a reference.";
            return;
        }
        var project = document;
        using var property = ActorProperty.create("reference_shot", "Tracking project", "");
        property.options["extensions"] = new[] { "tres", "res" };
        property.options["native_resource_types"] = new[] { nameof(MotionTrackingDocument) };
        var picker = ActorProjectFilePicker.open(this, property, "Choose reference shot", false);
        picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(path =>
        {
            if (!GodotObject.IsInstanceValid(this) || project != document || !IsVisibleInTree() ||
                path.Length == 0 || path == ActorProjectFilePicker.EMPTY_RESOURCE) return;
            if (ResourceLoader.Load(path) is MotionTrackingDocument reference &&
                (reference.camera_samples.Count > 0 || reference.reconstructed_points.Count > 0))
                AlignShotDialog(reference);
            else _status.Text = "Choose a reference shot with a solved camera or reconstructed points.";
        }), (uint)(ConnectFlags.OneShot | ConnectFlags.Deferred));
    }

    private void AlignShotDialog(MotionTrackingDocument reference)
    {
        var project = document;
        long signature = ReconstructionSource(project);
        long referenceSignature = ReconstructionSource(reference);
        var dialog = new ConfirmationDialog { Title = "Align to reference shot", OkButtonText = "Align shot" };
        AddChild(dialog);
        var form = new VBoxContainer { Name = "ShotAlignmentFields", CustomMinimumSize = new Vector2(440, 0) };
        dialog.AddChild(form);
        var scale = new CheckButton { Text = "Match reference scale", ButtonPressed = true };
        form.AddChild(scale);
        var tolerance = new SpinBox { MinValue = .0001, MaxValue = 100000, Step = .0001, Value = .05 };
        Setting(form, "Maximum error (reference units)", tolerance);
        var labels = new HBoxContainer();
        form.AddChild(labels);
        labels.AddChild(new Label { Text = project.title, SizeFlagsHorizontal = SizeFlags.ExpandFill });
        labels.AddChild(new Label { Text = reference.title, SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 152), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        form.AddChild(scroll);
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(rows);
        var tools = new HBoxContainer();
        form.AddChild(tools);
        var add = new Button { Text = "+ Match another point" };
        var auto = new Button { Text = "Match named landmarks",
            TooltipText = "Suggests pairs from shared track IDs and unique landmark names." };
        tools.AddChild(add);
        tools.AddChild(auto);
        var summary = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        form.AddChild(summary);
        var pairs = new List<(ShotAnchor Source, ShotAnchor Reference, Button Remove)>();
        FootageShotAlignment.Result? fit = null;
        void Update()
        {
            var source = pairs.Select(row => row.Source.Position()).ToArray();
            var target = pairs.Select(row => row.Reference.Position()).ToArray();
            bool complete = source.All(point => point.HasValue) && target.All(point => point.HasValue);
            fit = complete && source.Distinct().Count() == source.Length && target.Distinct().Count() == target.Length
                ? FootageShotAlignment.Match(source.Zip(target, (left, right) => new FootageShotAlignment.Pair(
                    left!.Value, right!.Value)).ToArray(), scale.ButtonPressed, tolerance.Value)
                : null;
            summary.Text = fit is { } solution
                ? $"{solution.Inliers}/{pairs.Count} matches · RMS {solution.Rms:G4} · scale ×{solution.Scale:G4}"
                : !complete ? "Enter all three coordinates for each custom point."
                : "Choose distinct points that form a triangle and agree within the maximum error.";
            dialog.GetOkButton().Disabled = fit == null;
            add.Disabled = pairs.Count >= 12;
            foreach (var row in pairs) row.Remove.Disabled = pairs.Count <= 3;
        }
        void AddPair(int sourceIndex = -1, int referenceIndex = -1, bool update = true)
        {
            var source = new ShotAnchor(project.reconstructed_points, sourceIndex >= 0 ? sourceIndex :
                Enumerable.Range(0, project.reconstructed_points.Count).FirstOrDefault(
                    index => pairs.All(pair => pair.Source.Picker.Selected != index), project.reconstructed_points.Count), Update);
            var target = new ShotAnchor(reference.reconstructed_points, referenceIndex >= 0 ? referenceIndex :
                Enumerable.Range(0, reference.reconstructed_points.Count).FirstOrDefault(
                    index => pairs.All(pair => pair.Reference.Picker.Selected != index), reference.reconstructed_points.Count), Update);
            var remove = new Button { Text = "−", TooltipText = "Remove point pair", SizeFlagsVertical = SizeFlags.ShrinkBegin };
            var row = new HBoxContainer();
            rows.AddChild(row);
            row.AddChild(source.Fields);
            row.AddChild(target.Fields);
            row.AddChild(remove);
            var pair = (source, target, remove);
            pairs.Add(pair);
            remove.Pressed += () => { pairs.Remove(pair); row.QueueFree(); Update(); };
            if (update) Update();
        }
        for (int i = 0; i < 3; i++) AddPair();
        add.Pressed += () => AddPair();
        auto.Pressed += () =>
        {
            var matches = SuggestAlignmentPairs(project.reconstructed_points, reference.reconstructed_points);
            if (matches.Count < 3)
            {
                summary.Text = "Fewer than three unique landmark names or track IDs match. Choose the remaining pairs by hand.";
                return;
            }
            foreach (var child in rows.GetChildren())
            {
                rows.RemoveChild(child);
                child.QueueFree();
            }
            pairs.Clear();
            foreach (var match in matches) AddPair(match.Source, match.Reference, false);
            Update();
        };
        scale.Toggled += _ => Update();
        tolerance.ValueChanged += _ => Update();
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            if (project == document && signature == ReconstructionSource(project) &&
                referenceSignature == ReconstructionSource(reference) && fit is { } solution)
                ApplyAlignment(solution.Rotation, solution.SourceCenter, solution.ReferenceCenter, solution.Scale,
                    $"Aligned to {reference.title} · {solution.Inliers}/{pairs.Count} matches · RMS {solution.Rms:G4}",
                    scale.ButtonPressed ? reference.metric_scale_known : null);
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }

    private sealed class ShotAnchor
    {
        internal readonly VBoxContainer Fields = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        internal readonly OptionButton Picker = new() { FitToLongestItem = false };
        private readonly LineEdit _coordinate = new()
        {
            PlaceholderText = "X, Y, Z",
            TooltipText = "Enter coordinates in this shot’s reconstruction space, separated by commas."
        };
        private readonly Vector3[] _landmarks;

        internal ShotAnchor(Godot.Collections.Array<Settings> landmarks, int selected, Action changed)
        {
            Fields.AddChild(Picker);
            Fields.AddChild(_coordinate);
            _landmarks = new Vector3[landmarks.Count];
            for (int i = 0; i < landmarks.Count; i++)
            {
                using var point = landmarks[i];
                Picker.AddItem(point.GetValueOrDefault("title", "Point").AsString());
                _landmarks[i] = point["position"].AsVector3();
            }
            Picker.AddItem("Custom coordinate…");
            Picker.Select(selected);
            _coordinate.Visible = selected == _landmarks.Length;
            Picker.ItemSelected += index =>
            {
                _coordinate.Visible = index == _landmarks.Length;
                changed();
            };
            _coordinate.TextChanged += _ => changed();
        }

        internal Vector3? Position()
        {
            int index = Picker.Selected;
            if (index < 0 || index > _landmarks.Length) return null;
            if (index < _landmarks.Length) return _landmarks[index].IsFinite() ? _landmarks[index] : null;
            var parts = _coordinate.Text.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length != 3) return null;
            var position = Vector3.Zero;
            for (int axis = 0; axis < 3; axis++)
            {
                if (!float.TryParse(parts[axis], NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ||
                    !float.IsFinite(value)) return null;
                position[axis] = value;
            }
            return position;
        }
    }

    private static List<(int Source, int Reference)> SuggestAlignmentPairs(
        Godot.Collections.Array<Settings> source, Godot.Collections.Array<Settings> reference)
    {
        const int maximum = 12;
        var usedSource = new HashSet<int>();
        var usedReference = new HashSet<int>();
        var candidates = new List<(int Source, int Reference)>();
        Match("track_id", StringComparer.Ordinal);
        Match("title", StringComparer.OrdinalIgnoreCase);
        if (candidates.Count <= maximum) return candidates;

        // Spread a limited set of correspondences across the reconstruction.
        // Sequential nearby points can make the rotation poorly constrained.
        var positions = candidates.Select(pair => Position(source, pair.Source)).ToArray();
        var selected = new List<(int Source, int Reference)>(maximum);
        var distances = Enumerable.Repeat(float.PositiveInfinity, positions.Length).ToArray();
        int next = 0;
        for (int step = 0; step < maximum; step++)
        {
            selected.Add(candidates[next]);
            Vector3 position = positions[next];
            distances[next] = float.NegativeInfinity;
            int farthest = 0;
            for (int i = 0; i < positions.Length; i++)
            {
                distances[i] = Math.Min(distances[i], position.DistanceSquaredTo(positions[i]));
                if (distances[i] > distances[farthest]) farthest = i;
            }
            next = farthest;
        }
        return selected;

        void Match(string field, StringComparer comparer)
        {
            var left = Unique(source, field, comparer);
            var right = Unique(reference, field, comparer);
            foreach (var pair in left.OrderBy(item => item.Value))
            {
                if (!right.TryGetValue(pair.Key, out int target) || usedSource.Contains(pair.Value) || usedReference.Contains(target) ||
                    !Position(source, pair.Value).IsFinite() || !Position(reference, target).IsFinite()) continue;
                usedSource.Add(pair.Value);
                usedReference.Add(target);
                candidates.Add((pair.Value, target));
            }
        }

        static Dictionary<string, int> Unique(Godot.Collections.Array<Settings> points, string field, StringComparer comparer)
        {
            var result = new Dictionary<string, int>(comparer);
            for (int i = 0; i < points.Count; i++)
            {
                using var data = points[i];
                string key = data.GetValueOrDefault(field, "").AsString().Trim();
                if (key.Length > 0 && !result.TryAdd(key, i)) result[key] = -1;
            }
            foreach (var key in result.Where(pair => pair.Value < 0).Select(pair => pair.Key).ToArray()) result.Remove(key);
            return result;
        }

        static Vector3 Position(Godot.Collections.Array<Settings> points, int index)
        {
            using var data = points[index];
            return data.GetValueOrDefault("position", new Vector3(float.NaN, float.NaN, float.NaN)).AsVector3();
        }
    }
}
