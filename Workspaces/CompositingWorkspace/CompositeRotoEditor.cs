using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CancellationTokenSource = System.Threading.CancellationTokenSource;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

internal static class CompositeRotoEditor
{
    private readonly record struct ShapeRow(int Index, int Parent = -1);

    internal static void Open(CompositingWorkspace workspace, Resource original, Resource target)
    {
        using var rules = new CompositingDocument();
        var settings = target.Get("settings").AsGodotDictionary();
        var shapes = settings.TryGetValue(CompositeRoto.Property, out var existing)
            ? existing.AsGodotArray().Duplicate(true) : new GArray { CompositeRoto.NewShape("Shape 1") };
        var dialog = new ConfirmationDialog { Title = "Rotoscope", OkButtonText = "Apply", InitialPosition = Window.WindowInitialPosition.CenterPrimaryScreen };
        workspace.AddChild(dialog);
        var root = new VBoxContainer { CustomMinimumSize = new Vector2(540, 360) };
        dialog.AddChild(root);
        var bar = new HBoxContainer();
        root.AddChild(bar);
        var shapePicker = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        bar.AddChild(shapePicker);
        var mode = new OptionButton
        {
            TooltipText = "Combine this shape with the masks above it. Alpha over preserves partial coverage; Additive sums and clamps. " +
                "Intersect and Multiply multiply coverage; Minimum and Maximum compare coverage; Replace uses only this shape."
        };
        foreach (var label in new[] { "Alpha over", "Subtract (alpha erase)", "Intersect (multiply)", "Union (maximum)", "Exclude", "Multiply", "Minimum", "Maximum", "Replace", "Additive", "Subtract (linear)" }) mode.AddItem(label);
        bar.AddChild(mode);
        var invert = new CheckButton { Text = "Invert", TooltipText = "Reverse this shape's coverage before combining it with other shapes." };
        bar.AddChild(invert);
        Button Button(Control row, string caption, Action run)
        {
            var button = new Button { Text = caption };
            row.AddChild(button);
            button.Pressed += run;
            return button;
        }

        int selected = 0;
        var rows = new List<ShapeRow>();
        Settings Entry(ShapeRow row)
        {
            if (row.Parent < 0) return shapes[row.Index].AsGodotDictionary();
            using var group = shapes[row.Parent].AsGodotDictionary();
            using var children = group["children"].AsGodotArray();
            return children[row.Index].AsGodotDictionary();
        }
        Settings? SelectedEntry() => selected >= 0 && selected < rows.Count ? Entry(rows[selected]) : null;
        Settings? Shape()
        {
            var entry = SelectedEntry();
            if (entry == null || !CompositeRoto.IsGroup(entry)) return entry;
            entry.Dispose();
            return null;
        }
        var controls = new HBoxContainer();
        root.AddChild(controls);
        SpinBox Field(string name, double minimum, double maximum, double step, double value, string suffix = "")
        {
            controls.AddChild(new Label { Text = name });
            var field = new SpinBox { MinValue = minimum, MaxValue = maximum, Step = step, Value = value, Suffix = suffix };
            controls.AddChild(field);
            return field;
        }
        double duration = original.Get("duration").AsDouble();
        var time = Field("Time", 0, Math.Max(0, duration), .001, workspace.preview_time, "s");
        var timingPicker = new OptionButton { TooltipText = "Store keys in composition time or follow the source timestamps of a video layer." };
        controls.AddChild(timingPicker);
        var sourceClock = new Label { Visible = false, TooltipText = "Timestamp used for this mask's keys." };
        controls.AddChild(sourceClock);
        var timingIds = new List<string> { "" };
        timingPicker.AddItem("Composition time");
        using (var layers = original.Get("layers").AsGodotArray())
            foreach (var item in layers)
            {
                if (item.As<Resource>() is not { } video || video.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video) continue;
                timingIds.Add(video.Get("id").AsString());
                timingPicker.AddItem(video.Get("name").AsString() + " · source time");
            }
        string timingLayer = settings.GetValueOrDefault(CompositeRotoTiming.Property, "").AsString();
        bool validTiming = CompositeRotoTiming.TryResolve(original, timingLayer, out var timing);
        bool followFraming = timingLayer.Length > 0 && settings.GetValueOrDefault(CompositingEvaluator.RotoFramingProperty, false).AsBool();
        var framing = new CheckButton
        {
            Text = "Follow video framing",
            ButtonPressed = followFraming,
            TooltipText = "Use normalized video coordinates and follow the video layer's transform and stabilization. Existing anchors are interpreted in the selected coordinate space."
        };
        controls.AddChild(framing);
        if (!timingIds.Contains(timingLayer))
        {
            timingIds.Add(timingLayer);
            timingPicker.AddItem("Missing timing source");
        }
        timingPicker.Select(timingIds.IndexOf(timingLayer));
        double KeyTime(double position) => timing.SourceTime(position);
        var interpolation = new OptionButton
        {
            Name = "RotoInterpolation", TooltipText = "Controls how the current pose changes toward the next key."
        };
        foreach (string choice in new[] { "Linear", "Smooth", "Hold", "Custom" }) interpolation.AddItem(choice);
        controls.AddChild(interpolation);
        var curveButton = new Button { Text = "Edit curve", Visible = false, TooltipText = "Edit easing from this key to the next." };
        controls.AddChild(curveButton);
        var feather = Field("Feather", 0, 25, .1, 0, "%");
        var falloff = Field("Feather falloff", .25, 4, .05, 1);
        var offset = Field("Edge offset", -25, 25, .1, 0, "%");
        offset.Name = "RotoEdgeOffset";
        offset.TooltipText = "Positive values expand the alpha edge. Negative values contract it.";
        var opacity = Field("Opacity", 0, 100, 1, 100, "%");
        var pointControls = new HBoxContainer();
        root.AddChild(pointControls);
        var pointLabel = new Label();
        pointControls.AddChild(pointLabel);
        var pointFeather = new SpinBox
        {
            Name = "RotoPointFeather", MinValue = 0, MaxValue = 25, Step = .1, Suffix = "%",
            TooltipText = "Override this point's feather width. The width blends along both neighboring edges."
        };
        pointControls.AddChild(pointFeather);
        var resetPointFeather = new Button { Text = "Use shape feather", Name = "RotoResetPointFeather" };
        pointControls.AddChild(resetPointFeather);
        var tangentMode = new OptionButton { TooltipText = "Choose how the selected point's tangent handles move." };
        tangentMode.AddItem("Corner");
        tangentMode.AddItem("Independent handles");
        tangentMode.AddItem("Smooth · linked handles");
        pointControls.AddChild(tangentMode);
        var mattePreview = new CheckButton
        {
            Name = "RotoMattePreview", Text = "View matte",
            TooltipText = "Show actual mask coverage in the viewer."
        };
        pointControls.AddChild(mattePreview);
        var openStroke = new CheckButton { Text = "Open stroke", TooltipText = "Mask along the curve with feathered edges and round ends." };
        pointControls.AddChild(openStroke);
        var strokeWidth = new SpinBox
        {
            MinValue = .1, MaxValue = 25, Step = .1, Suffix = "%", Visible = false,
            TooltipText = "Stroke width as a percentage of the shorter canvas side."
        };
        pointControls.AddChild(strokeWidth);
        var topology = new Label
        {
            Text = "Contour changes at next key", Visible = false,
            TooltipText = "The next key uses a different contour. The current contour stays in place until that key."
        };
        pointControls.AddChild(topology);
        var showTransform = new Button { Text = "Shape transform", ToggleMode = true };
        pointControls.AddChild(showTransform);
        var transformRow = new HBoxContainer { Visible = false };
        root.AddChild(transformRow);
        showTransform.Toggled += visible => transformRow.Visible = visible;
        SpinBox TransformField(string label, double minimum, double maximum, double initial, string suffix)
        {
            transformRow.AddChild(new Label { Text = label });
            var input = new SpinBox { MinValue = minimum, MaxValue = maximum, Step = .1, Value = initial, Suffix = suffix };
            transformRow.AddChild(input);
            return input;
        }
        var translateX = TransformField("X", -200, 200, 0, "%");
        var translateY = TransformField("Y", -200, 200, 0, "%");
        var rotation = TransformField("Rotate", -360, 360, 0, "°");
        var scaleX = TransformField("Scale X", 1, 2000, 100, "%");
        var scaleY = TransformField("Scale Y", 1, 2000, 100, "%");
        var shapeVisible = new CheckButton { Text = "Visible", ButtonPressed = true };
        transformRow.AddChild(shapeVisible);
        var keyBar = new HBoxContainer();
        root.AddChild(keyBar);
        var previousKey = new Button { Text = "◀", TooltipText = "Go to the previous shape key" };
        var addKey = new Button { Text = "◇ Key shape" };
        var removeKey = new Button { Text = "Remove key" };
        var nextKey = new Button { Text = "▶", TooltipText = "Go to the next shape key" };
        foreach (var button in new[] { previousKey, addKey, removeKey, nextKey }) keyBar.AddChild(button);
        (double? Previous, double? Current, double? Next) nearbyKeys = default;
        var canvas = new CompositeRotoCanvas
        {
            Name = "RotoCanvas",
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 240),
            ClipContents = true,
            FocusMode = Control.FocusModeEnum.All,
            TooltipText = "Drag an anchor or tangent. Click a segment to add a point. Right-click an anchor to remove it."
        };
        root.AddChild(canvas);
        var sourceSize = original.Get("canvas_size").AsVector2I();
        canvas.Extent = sourceSize;
        canvas.PixelAspect = original.Get("pixel_aspect_ratio").AsSingle();
        string id = target.Get("id").AsString();
        var renderer = new CompositingEvaluator { SceneRenderer = workspace.evaluator.SceneRenderer };
        CompositeRotoMapping MappingAt(double position, bool strict = false)
        {
            if (!followFraming) return CompositeRotoMapping.At(renderer, original, target, position);
            if (renderer.RotoVideoMapping(original, timingLayer, position, out var warning, out _) is { } mapping) return mapping;
            if (strict) throw new InvalidOperationException(warning);
            return CompositeRotoMapping.At(renderer, original, target, position);
        }
        var previewer = new CompositeWorkspacePreview();
        var backing = previewer.prepare(original, 640);
        var backingLayer = rules.layer_resource(backing, id);
        backingLayer?.Set("visible", false);
        foreach (var variant in backing.Get("layers").AsGodotArray())
            if (variant.As<Resource>() is { } layer && layer.Get("mask_id").AsString() == id)
                layer.Set("mask_id", "");
        backing.Set("solo_layer_id", "");
        var retry = new Timer { Name = "RotoPreviewRetry", WaitTime = .12 };
        dialog.AddChild(retry);
        bool waiting = false;
        bool matteDirty = false;
        Resource? matteDocument = null;
        CancellationTokenSource? tracking = null;

        void RefreshFootage()
        {
            matteDirty = false;
            if (mattePreview.ButtonPressed)
            {
                matteDocument ??= previewer.prepare(original, 512);
                var previewLayer = rules.layer_resource(matteDocument, id)!;
                using var previewSettings = previewLayer.Get("settings").AsGodotDictionary();
                previewSettings[CompositeRoto.Property] = shapes;
                previewSettings[CompositeRotoTiming.Property] = timingLayer;
                previewSettings[CompositingEvaluator.RotoFramingProperty] = followFraming;
            }
            using var frame = mattePreview.ButtonPressed
                ? renderer.evaluate_layer_preview(matteDocument!, id, time.Value)
                : renderer.evaluate(backing, time.Value, false);
            if (frame?.image is { } image)
            {
                using var visible = mattePreview.ButtonPressed ? previewer.DisplayChannel(image, 5) : previewer.display_preview(image);
                if (canvas.Preview is ImageTexture texture && texture.GetWidth() == visible.GetWidth() &&
                    texture.GetHeight() == visible.GetHeight() && texture.GetFormat() == visible.GetFormat())
                    texture.Update(visible);
                else
                {
                    var previous = canvas.Preview;
                    canvas.Preview = ImageTexture.CreateFromImage(visible);
                    previous?.Dispose();
                }
            }
            waiting = CompositeSceneRenderHost.Pending(renderer.last_error);
            canvas.QueueRedraw();
        }
        retry.Timeout += () => { if ((waiting || matteDirty) && tracking == null) RefreshFootage(); };
        mattePreview.Toggled += _ => RefreshFootage();

        void RefreshPointControls()
        {
            int index = canvas.Point;
            var pose = canvas.Pose;
            bool valid = pose.Points != null && index >= 0 && index < pose.Points.Length;
            pointLabel.Text = valid ? $"Point {index + 1} feather" : "Point feather";
            pointFeather.SetValueNoSignal((valid ? pose.FeatherAt(index) : pose.Feather) * 100);
            pointFeather.Editable = valid && tracking == null;
            resetPointFeather.Disabled = !valid || tracking != null || pose.OverrideAt(index) < 0;
            tangentMode.Disabled = !valid || tracking != null;
            tangentMode.Select(valid ? (int)pose.ModeAt(index) : -1);
        }
        canvas.PointChanged = RefreshPointControls;

        void RefreshKeys(Settings? shape)
        {
            nearbyKeys = shape == null || !validTiming ? default : CompositeRoto.NearbyKeys(shape, KeyTime(time.Value), .00051 * timing.Speed);
            addKey.Disabled = shape == null || tracking != null || !validTiming;
            previousKey.Disabled = nearbyKeys.Previous == null || tracking != null;
            nextKey.Disabled = nearbyKeys.Next == null || tracking != null;
            removeKey.Disabled = nearbyKeys.Current == null || tracking != null;
            addKey.Text = nearbyKeys.Current == null ? "◇ Key shape" : "◆ Update key";
        }

        void Refresh(bool resetPoint = false)
        {
            sourceClock.Visible = timingLayer.Length > 0;
            sourceClock.Text = validTiming ? $"Source {KeyTime(time.Value):F3} s" : "Timing source offline";
            using var shape = Shape();
            using var entry = SelectedEntry();
            RefreshKeys(shape);
            bool exists = shape != null;
            mode.Disabled = entry == null;
            invert.Disabled = entry == null;
            invert.SetPressedNoSignal(entry?.GetValueOrDefault("invert", false).AsBool() ?? false);
            if (entry != null) mode.Select(Math.Clamp(entry.GetValueOrDefault("mode", 0).AsInt32(), 0, mode.ItemCount - 1));
            interpolation.Disabled = !exists || tracking != null;
            feather.Editable = falloff.Editable = offset.Editable = exists;
            opacity.Editable = tracking == null && (exists || entry != null && CompositeRoto.IsGroup(entry));
            string? pointId = !resetPoint && canvas.Pose.PointIds is { } ids &&
                canvas.Point >= 0 && canvas.Point < ids.Length ? ids[canvas.Point] : null;
            bool hold = false;
            var pose = exists ? CompositeRoto.At(shape!, nearbyKeys.Current ?? KeyTime(time.Value), out hold) : default;
            topology.Visible = hold;
            openStroke.SetPressedNoSignal(exists && !pose.Closed);
            openStroke.Disabled = !exists || tracking != null || !pose.Closed && pose.Points.Length < 3;
            openStroke.TooltipText = exists && !pose.Closed && pose.Points.Length < 3
                ? "Add a third point before closing the contour." :
                "Mask along the curve with feathered edges and round ends.";
            strokeWidth.Visible = exists && !pose.Closed;
            strokeWidth.Editable = tracking == null;
            if (strokeWidth.Visible) strokeWidth.SetValueNoSignal(pose.StrokeWidth * 100);
            bool groupSelected = entry != null && CompositeRoto.IsGroup(entry);
            shapeVisible.Disabled = tracking != null || !exists && !groupSelected;
            shapeVisible.SetPressedNoSignal(exists ? pose.Visible : groupSelected && entry!.GetValueOrDefault("visible", true).AsBool());
            translateX.Editable = translateY.Editable = rotation.Editable = scaleX.Editable = scaleY.Editable = exists && tracking == null;
            if (exists)
            {
                translateX.SetValueNoSignal(pose.Placement.Offset.X * 100);
                translateY.SetValueNoSignal(pose.Placement.Offset.Y * 100);
                rotation.SetValueNoSignal(Mathf.RadToDeg(pose.Placement.Rotation));
                scaleX.SetValueNoSignal(pose.Placement.Size.X * 100);
                scaleY.SetValueNoSignal(pose.Placement.Size.Y * 100);
            }
            if (exists)
            {
                feather.SetValueNoSignal(pose.Feather * 100);
                falloff.SetValueNoSignal(pose.Falloff);
                offset.SetValueNoSignal(pose.Offset * 100);
                opacity.SetValueNoSignal(pose.Opacity * 100);
                interpolation.Select((int)pose.Outgoing);
            }
            else if (entry != null && CompositeRoto.IsGroup(entry))
            {
                float groupOpacity = entry.GetValueOrDefault("opacity", 1f).AsSingle();
                opacity.SetValueNoSignal((float.IsFinite(groupOpacity) ? Math.Clamp(groupOpacity, 0, 1) : 1) * 100);
            }
            curveButton.Visible = exists && pose.Outgoing == CompositeRoto.Interpolation.Custom;
            curveButton.Disabled = tracking != null;
            framing.Disabled = timingLayer.Length == 0 || !validTiming || tracking != null;
            framing.SetPressedNoSignal(followFraming);
            canvas.Mapping = MappingAt(time.Value);
            canvas.Pose = pose;
            canvas.Point = pointId != null && pose.PointIds != null ? Array.IndexOf(pose.PointIds, pointId) : -1;
            RefreshPointControls();
            matteDirty = mattePreview.ButtonPressed;
            canvas.QueueRedraw();
        }
        void ListShapes(string preferred = "")
        {
            rows.Clear();
            shapePicker.Clear();
            for (int i = 0; i < shapes.Count; i++)
            {
                using var entry = shapes[i].AsGodotDictionary();
                bool group = CompositeRoto.IsGroup(entry);
                AddRow(new ShapeRow(i), entry, group ? "▾ " : "");
                if (!group) continue;
                using var children = entry["children"].AsGodotArray();
                for (int j = 0; j < children.Count; j++)
                {
                    using var child = children[j].AsGodotDictionary();
                    AddRow(new ShapeRow(j, i), child, "    ");
                }
            }
            selected = Math.Clamp(selected, 0, Math.Max(0, rows.Count - 1));
            shapePicker.Disabled = rows.Count == 0;
            if (rows.Count > 0) shapePicker.Select(selected);
            Refresh(true);

            void AddRow(ShapeRow row, Settings entry, string indent)
            {
                if (preferred.Length > 0 && preferred == entry.GetValueOrDefault("id", "").AsString()) selected = rows.Count;
                rows.Add(row);
                shapePicker.AddItem(indent + entry.GetValueOrDefault("title", "Shape").AsString());
            }
        }
        void UpdatePose(CompositeRoto.PathPose pose, bool key = false)
        {
            using var shape = Shape();
            if (shape == null || !validTiming) return;
            CompositeRoto.SetPose(shape, pose, nearbyKeys.Current ?? KeyTime(time.Value), key);
            canvas.Pose = pose;
            RefreshPointControls();
            RefreshKeys(shape);
            matteDirty = mattePreview.ButtonPressed;
            canvas.QueueRedraw();
        }
        void EditPlacement(double _)
        {
            var pose = canvas.Pose;
            if (tracking != null || pose.Points is not { Length: > 0 } points) return;
            var pivot = pose.Placement.Pivot ?? points.Aggregate(Vector2.Zero, (sum, point) => sum + point) / points.Length;
            var placement = new CompositeRoto.Placement(new Vector2((float)translateX.Value, (float)translateY.Value) / 100,
                Mathf.DegToRad((float)rotation.Value), new Vector2((float)scaleX.Value, (float)scaleY.Value) / 100, pivot);
            UpdatePose(pose with { Placement = placement });
        }
        foreach (var input in new[] { translateX, translateY, rotation, scaleX, scaleY })
            input.ValueChanged += EditPlacement;
        shapeVisible.Toggled += value =>
        {
            if (tracking != null) return;
            using var entry = SelectedEntry();
            if (entry != null && CompositeRoto.IsGroup(entry))
            {
                entry["visible"] = value;
                matteDirty = mattePreview.ButtonPressed;
                canvas.QueueRedraw();
            }
            else if (canvas.Pose.Points != null) UpdatePose(canvas.Pose with { Visible = value });
        };
        Button(transformRow, "Reset transform", () =>
        {
            if (tracking != null || canvas.Pose.Points == null) return;
            UpdatePose(canvas.Pose with { Placement = default });
            Refresh();
        });
        var addShape = new MenuButton { Text = "＋ Shape" };
        bar.AddChild(addShape);
        var shapeMenu = addShape.GetPopup();
        shapeMenu.AddItem("Rectangle", 0);
        shapeMenu.AddItem("Ellipse", 1);
        shapeMenu.AddItem("Open stroke", 2);
        shapeMenu.AddSeparator();
        shapeMenu.AddItem("Draw polygon", 4);
        shapeMenu.AddItem("Draw freehand", 5);
        shapeMenu.AddItem("Paint mask stroke", 6);
        shapeMenu.AddItem("Erase mask stroke", 7);
        var draftTools = new HBoxContainer { Visible = false };
        root.AddChild(draftTools);
        var draftHelp = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        draftTools.AddChild(draftHelp);
        var finishDraft = Button(draftTools, "Finish contour", canvas.FinishDraft);
        var draftWidth = new SpinBox
        {
            MinValue = .1, MaxValue = 25, Value = 2.5, Step = .1, Suffix = "%",
            TooltipText = "Brush width as a percentage of the shorter canvas side."
        };
        draftTools.AddChild(draftWidth);
        draftWidth.ValueChanged += value => { canvas.DraftWidth = (float)value / 100; canvas.QueueRedraw(); };
        var endDraft = Button(draftTools, "Cancel", canvas.CancelDraft);
        canvas.DraftChanged = drawing =>
        {
            draftTools.Visible = drawing != CompositeRotoCanvas.DrawMode.None;
            finishDraft.Visible = drawing == CompositeRotoCanvas.DrawMode.Polygon;
            draftWidth.Visible = drawing is CompositeRotoCanvas.DrawMode.Brush or CompositeRotoCanvas.DrawMode.Erase;
            endDraft.Text = draftWidth.Visible ? "Done" : "Cancel";
            draftHelp.Text = drawing switch
            {
                CompositeRotoCanvas.DrawMode.Polygon => "Click to place points. Click the first point to close.",
                CompositeRotoCanvas.DrawMode.Brush => "Paint to add coverage.",
                CompositeRotoCanvas.DrawMode.Erase => "Paint to remove coverage.",
                _ => "Drag to draw an outline, then release to finish."
            };
            dialog.GetOkButton().Disabled = draftTools.Visible;
        };
        canvas.DraftError = message => draftHelp.Text = message;
        void AppendShape(Settings shape)
        {
            string identity;
            using (shape)
            {
                if (rows.Count >= 32) return;
                identity = shape["id"].AsString();
                shapes.Add(shape);
            }
            ListShapes(identity);
        }
        canvas.OutlineCreated = (points, drawing) =>
        {
            bool stroke = drawing is CompositeRotoCanvas.DrawMode.Brush or CompositeRotoCanvas.DrawMode.Erase;
            var pose = new CompositeRoto.PathPose(points, new Vector2[points.Length], new Vector2[points.Length], .008f, 1,
                Closed: !stroke, StrokeWidth: canvas.DraftWidth);
            if (drawing == CompositeRotoCanvas.DrawMode.Freehand)
                pose = CompositeRotoDraft.Smooth(pose, canvas.Mapping.RasterExtent);
            var shape = CompositeRoto.NewShape($"{(stroke ? "Stroke" : "Outline")} {shapes.Count + 1}", pose);
            if (drawing == CompositeRotoCanvas.DrawMode.Erase) shape["mode"] = 1;
            AppendShape(shape);
            if (rows.Count >= 32) canvas.CancelDraft();
        };
        shapeMenu.IdPressed += option =>
        {
            if (rows.Count >= 32 || tracking != null) return;
            canvas.CancelDraft();
            string name = $"Shape {shapes.Count + 1}";
            switch (option)
            {
                case 0: AppendShape(CompositeRoto.NewShape(name)); break;
                case 1: AppendShape(CompositeRoto.NewEllipse(name)); break;
                case 2:
                    AppendShape(CompositeRoto.NewShape(name, new CompositeRoto.PathPose(
                        [new Vector2(.3f, .5f), new Vector2(.7f, .5f)], new Vector2[2], new Vector2[2], .008f, 1, Closed: false)));
                    break;
                case 4:
                case 5:
                case 6:
                case 7:
                    if (option is 4 or 5) mattePreview.ButtonPressed = false;
                    canvas.BeginDraft(option switch
                    {
                        4 => CompositeRotoCanvas.DrawMode.Polygon,
                        6 => CompositeRotoCanvas.DrawMode.Brush,
                        7 => CompositeRotoCanvas.DrawMode.Erase,
                        _ => CompositeRotoCanvas.DrawMode.Freehand
                    });
                    break;
            }
        };
        Button(bar, "Duplicate", () =>
        {
            using var shape = Shape();
            if (shape == null || rows.Count >= 32) return;
            var copy = shape.Duplicate(true);
            copy["id"] = ActorData.new_id();
            copy["title"] = shape["title"].AsString() + " copy";
            AppendShape(copy);
        });
        Button(bar, "Remove", () =>
        {
            if (selected < 0 || selected >= rows.Count) return;
            var row = rows[selected];
            if (row.Parent < 0) shapes.RemoveAt(row.Index);
            else
            {
                using var group = shapes[row.Parent].AsGodotDictionary();
                using var children = group["children"].AsGodotArray();
                children.RemoveAt(row.Index);
                if (children.Count == 0) shapes.RemoveAt(row.Parent);
            }
            ListShapes();
        });
        var groupMenu = new MenuButton { Text = "Group" };
        bar.AddChild(groupMenu);
        groupMenu.GetPopup().AddItem("Group with previous", 0);
        groupMenu.GetPopup().AddItem("Ungroup or move out", 1);
        groupMenu.AboutToPopup += () =>
        {
            using var entry = SelectedEntry();
            var row = entry == null ? new ShapeRow(-1) : rows[selected];
            bool isGroup = entry != null && CompositeRoto.IsGroup(entry);
            groupMenu.GetPopup().SetItemDisabled(0, tracking != null || isGroup || row.Parent >= 0 || row.Index < 1);
            groupMenu.GetPopup().SetItemDisabled(1, tracking != null || !isGroup && row.Parent < 0);
        };
        groupMenu.GetPopup().IdPressed += action =>
        {
            using var entry = SelectedEntry();
            if (entry == null || tracking != null) return;
            var row = rows[selected];
            bool isGroup = CompositeRoto.IsGroup(entry);
            string identity = entry.GetValueOrDefault("id", "").AsString();
            if (action == 0 && !isGroup && row.Parent < 0 && row.Index > 0)
            {
                using var preceding = shapes[row.Index - 1].AsGodotDictionary();
                if (CompositeRoto.IsGroup(preceding))
                {
                    using var contents = preceding["children"].AsGodotArray();
                    contents.Add(entry);
                }
                else
                {
                    using var members = new GArray { preceding, entry };
                    using var group = new Settings
                    {
                        ["id"] = ActorData.new_id(), ["title"] = "Group · " + preceding.GetValueOrDefault("title", "Mask").AsString(),
                        ["children"] = members,
                        ["mode"] = preceding.GetValueOrDefault("mode", 0)
                    };
                    preceding["mode"] = 0;
                    shapes[row.Index - 1] = group;
                }
                shapes.RemoveAt(row.Index);
            }
            else if (action == 1 && row.Parent >= 0)
            {
                using var parent = shapes[row.Parent].AsGodotDictionary();
                using var contents = parent["children"].AsGodotArray();
                contents.RemoveAt(row.Index);
                shapes.Insert(row.Parent + 1, entry);
                if (contents.Count == 0) shapes.RemoveAt(row.Parent);
            }
            else if (action == 1 && isGroup)
            {
                using var contents = entry["children"].AsGodotArray();
                shapes.RemoveAt(row.Index);
                for (int i = 0; i < contents.Count; i++) shapes.Insert(row.Index + i, contents[i]);
                identity = "";
            }
            ListShapes(identity);
        };
        addKey.Pressed += () => { if (canvas.Pose.Points != null) UpdatePose(canvas.Pose, true); };
        previousKey.Pressed += () => { if (nearbyKeys.Previous is { } at) time.Value = timing.CompositionTime(at); };
        nextKey.Pressed += () => { if (nearbyKeys.Next is { } at) time.Value = timing.CompositionTime(at); };
        removeKey.Pressed += () =>
        {
            using var shape = Shape();
            if (shape == null || nearbyKeys.Current is not { } at || tracking != null) return;
            CompositeRoto.RemoveKey(shape, at);
            Refresh();
        };
        var tangentBar = new HBoxContainer();
        root.AddChild(tangentBar);
        tangentMode.ItemSelected += choice =>
        {
            var pose = canvas.Pose;
            int index = canvas.Point;
            if (tracking != null || pose.Points == null || index < 0 || index >= pose.Points.Length) return;
            UpdatePose(pose.WithTangents(index, (CompositeRoto.Tangents)choice));
        };
        var trackBack = new Button { Text = "Track backward" };
        var trackNext = new Button { Text = "Track forward" };
        var trackingSource = new OptionButton
        {
            TooltipText = "Use image features, a linked plane or object, or the active point or landmark in the linked tracking project."
        };
        trackingSource.AddItem("Image features");
        trackingSource.AddItem("Linked plane");
        trackingSource.AddItem("Linked object");
        trackingSource.AddItem("Linked point or landmark");
        trackingSource.Select(Math.Clamp(settings.GetValueOrDefault(CompositingEvaluator.RotoTrackingSourceProperty, 0).AsInt32(), 0,
            trackingSource.ItemCount - 1));
        tangentBar.AddChild(trackingSource);
        tangentBar.AddChild(trackBack);
        tangentBar.AddChild(trackNext);
        var trackAll = new CheckButton { Text = "All outlines",
            TooltipText = "Track each outline separately while sharing the footage frames." };
        tangentBar.AddChild(trackAll);
        var cancelTrack = Button(tangentBar, "Stop", () => tracking?.Cancel());
        cancelTrack.Visible = false;
        var subjectBar = new HBoxContainer();
        root.AddChild(subjectBar);
        var suggest = new Button { Text = "Suggest subject…", Name = "SuggestRotoSubject",
            TooltipText = "Generate a starting outline with a local U²-Net ONNX model." };
        var chooseModel = new Button { Text = "Change model…", Visible = false };
        var limitToShape = new CheckButton { Text = "Shape bounds", TooltipText = "Analyze only the area around the current outline." };
        var cutoff = new HSlider { MinValue = .05, MaxValue = .95, Step = .01, Value = .5,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(95, 0),
            TooltipText = "Subject score threshold", Visible = false };
        var adopt = new Button { Text = "Use outline", Disabled = true, Visible = false };
        var discard = new Button { Text = "Discard", Visible = false };
        foreach (var control in new Control[] { suggest, chooseModel, limitToShape, cutoff, adopt, discard }) subjectBar.AddChild(control);
        var matteBar = new HBoxContainer { Visible = false };
        root.AddChild(matteBar);
        var showMatte = new CheckButton { Text = "Preview soft alpha" };
        var useMatte = new Button { Text = "Add Soft Mask Layer", TooltipText = "Add the model's graded alpha as a mask layer in this composition." };
        var regionPicker = new OptionButton { Visible = false, TooltipText = "Choose which disconnected regions to turn into editable outlines." };
        matteBar.AddChild(regionPicker);
        matteBar.AddChild(showMatte);
        matteBar.AddChild(useMatte);
        var refineBar = new HBoxContainer { Visible = false };
        root.AddChild(refineBar);
        var softShift = new SpinBox { Prefix = "Edge shift ", Suffix = " px", MinValue = -64, MaxValue = 64,
            TooltipText = "Expand with a positive value or contract with a negative value within the analysis area." };
        var softFeather = new SpinBox { Prefix = "Feather ", Suffix = " px", MinValue = 0, MaxValue = 64,
            TooltipText = "Smooth the model’s alpha values across the edge." };
        refineBar.AddChild(softShift);
        refineBar.AddChild(softFeather);
        var reportRow = new HBoxContainer();
        root.AddChild(reportRow);
        var status = new Label { Visible = false, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        reportRow.AddChild(status);
        double rejectedTime = double.NaN;
        string rejectedShape = "";
        var rejected = Button(reportRow, "Inspect stopped frame", () =>
        {
            if (tracking != null || !double.IsFinite(rejectedTime)) return;
            time.Value = rejectedTime;
            ListShapes(rejectedShape);
        });
        rejected.Visible = false;
        var trackControls = new[] { bar, controls, tangentBar, subjectBar, matteBar, pointControls, transformRow, keyBar };
        var buttons = trackControls.SelectMany(row => row.GetChildren().OfType<BaseButton>())
            .Where(button => button != cancelTrack && button != mode && button != shapePicker).ToArray();
        void Report(string message)
        {
            status.Text = message;
            status.TooltipText = message;
            status.Visible = message.Length > 0;
        }
        void TrackMode(bool active)
        {
            foreach (var button in buttons) button.Disabled = active;
            mode.Disabled = shapePicker.Disabled = active;
            timingPicker.Disabled = active;
            framing.Disabled = active || timingLayer.Length == 0 || !validTiming;
            feather.Editable = falloff.Editable = offset.Editable = opacity.Editable = time.Editable = pointFeather.Editable = !active;
            softShift.Editable = softFeather.Editable = !active;
            cancelTrack.Visible = active;
            dialog.GetOkButton().Disabled = active;
            canvas.MouseFilter = active ? Control.MouseFilterEnum.Ignore : Control.MouseFilterEnum.Stop;
        }
        string model = "";
        CompositeSubjectMatte.Result? suggestion = null;
        Rect2 suggestionRegion = new(Vector2.Zero, Vector2.One);
        Vector2I suggestionSize = Vector2I.Zero;
        Rect2I suggestionPixels = default;
        ImageTexture? soft = null;
        (double Shift, double Feather) softSettings = default;
        Vector2[][] outlines = Array.Empty<Vector2[]>();
        double outlinedAt = double.NaN;
        var outlineTimer = new Timer { OneShot = true, WaitTime = .14 };
        dialog.AddChild(outlineTimer);
        void ClearSuggestion()
        {
            outlineTimer.Stop();
            suggestion = null;
            outlines = canvas.Suggestions = Array.Empty<Vector2[]>();
            outlinedAt = double.NaN;
            canvas.SoftSuggestion = null;
            soft?.Dispose();
            soft = null;
            matteBar.Visible = refineBar.Visible = false;
            cutoff.Visible = adopt.Visible = discard.Visible = false;
            canvas.QueueRedraw();
        }
        void PreviewSoftMatte(bool show)
        {
            var settings = (softShift.Value, softFeather.Value);
            if (show && (soft == null || softSettings != settings) && suggestion is { } result)
            {
                using var image = CompositeSubjectMatte.SoftMatte(result, suggestionSize, suggestionPixels,
                    (float)settings.Item1, (float)settings.Item2);
                if (soft == null) soft = ImageTexture.CreateFromImage(image);
                else soft.Update(image);
                softSettings = settings;
            }
            canvas.SoftSuggestion = show ? soft : null;
            canvas.QueueRedraw();
        }
        void ShowSuggestion()
        {
            if (suggestion is not { } result) return;
            if (outlinedAt != cutoff.Value)
            {
                outlinedAt = cutoff.Value;
                int previous = Math.Max(regionPicker.Selected, 0);
                outlines = CompositeSubjectMatte.Outlines(result, (float)outlinedAt)
                    .Select(outline => Array.ConvertAll(outline, point => suggestionRegion.Position + point * suggestionRegion.Size))
                    .ToArray();
                regionPicker.Clear();
                for (int index = 0; index < outlines.Length; index++)
                    regionPicker.AddItem($"Region {index + 1}");
                if (outlines.Length > 1) regionPicker.AddItem("All regions");
                if (regionPicker.ItemCount > 0) regionPicker.Select(Math.Min(previous, regionPicker.ItemCount - 1));
            }
            regionPicker.Visible = outlines.Length > 1;
            bool all = regionPicker.Selected == outlines.Length;
            canvas.Suggestions = outlines.Length == 0 ? Array.Empty<Vector2[]>()
                : all ? outlines : new[] { outlines[Math.Clamp(regionPicker.Selected, 0, outlines.Length - 1)] };
            using var shape = Shape();
            using var keys = shape?.GetValueOrDefault("keys", new GArray()).AsGodotArray();
            bool replace = canvas.Suggestions.Length == 1 && shape != null && keys?.Count == 0;
            adopt.Text = all ? "Add all outlines" : replace ? "Replace outline" : "Add outline";
            adopt.Disabled = canvas.Suggestions.Length == 0 || !replace && rows.Count + canvas.Suggestions.Length > 32;
            cutoff.Visible = adopt.Visible = discard.Visible = true;
            matteBar.Visible = refineBar.Visible = result.Peak > 0;
            PreviewSoftMatte(showMatte.ButtonPressed);
            Report(outlines.Length == 0
                ? "No distinct outline at this threshold."
                : $"Threshold {cutoff.Value:P0}  •  Peak score {result.Peak:P0}  •  {outlines.Length} region(s)");
            canvas.QueueRedraw();
        }
        async void Suggest()
        {
            if (tracking != null) return;
            using var image = canvas.Preview?.GetImage();
            if (image == null || image.IsEmpty()) { Report("Wait for the footage preview before suggesting a subject."); return; }
            image.Convert(Image.Format.Rgba8);
            var fullSize = image.GetSize();
            var region = new Rect2I(Vector2I.Zero, fullSize);
            if (limitToShape.ButtonPressed && canvas.Pose.Points is { Length: >= 3 })
            {
                var outline = CompositeRoto.Outline(canvas.Pose).Select(canvas.ToFrame).Where(point => point.IsFinite()).ToArray();
                if (outline.Length < 3) { Report("This outline has no usable footage region."); return; }
                var area = new Rect2(outline[0], Vector2.Zero);
                foreach (var point in outline) area = area.Expand(point);
                area = area.Grow(Math.Max(.012f, Math.Max(area.Size.X, area.Size.Y) * .12f))
                    .Intersection(new Rect2(Vector2.Zero, Vector2.One));
                var lower = (Vector2I)(area.Position * fullSize).Floor();
                var upper = (Vector2I)(area.End * fullSize).Ceil();
                region = new Rect2I(lower, upper - lower);
                if (region.Size.X < 8 || region.Size.Y < 8) { Report("Make the subject region at least eight pixels wide and high."); return; }
            }
            suggestionRegion = new Rect2((Vector2)region.Position / fullSize, (Vector2)region.Size / fullSize);
            suggestionPixels = region;
            suggestionSize = fullSize;
            using var crop = image.GetRegion(region);
            var pixels = crop.GetData();
            int width = crop.GetWidth(), height = crop.GetHeight();
            ClearSuggestion();
            using var operation = new CancellationTokenSource();
            tracking = operation;
            TrackMode(true);
            rejectedTime = double.NaN;
            rejectedShape = "";
            rejected.Visible = false;
            Report("Finding a subject locally…");
            try
            {
                var result = await Task.Run(() => CompositeSubjectMatte.Predict(model, pixels, width, height, operation.Token), operation.Token);
                if (workspace.document == original && GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion())
                    suggestion = result;
            }
            catch (OperationCanceledException)
            {
                if (GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion()) Report("Subject suggestion canceled.");
            }
            catch (Exception error)
            {
                if (GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion()) Report(error.Message);
            }
            finally
            {
                tracking = null;
                if (GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion())
                {
                    TrackMode(false);
                    ShowSuggestion();
                }
            }
        }
        void ChooseModel()
        {
            var picker = new FileDialog { Title = "Choose a local U²-Net ONNX model", FileMode = FileDialog.FileModeEnum.OpenFile,
                Access = FileDialog.AccessEnum.Filesystem, Filters = new[] { "*.onnx ; ONNX model" } };
            dialog.AddChild(picker);
            picker.FileSelected += path =>
            {
                model = path;
                chooseModel.Visible = true;
                picker.QueueFree();
                Suggest();
            };
            picker.Canceled += picker.QueueFree;
            picker.CloseRequested += picker.QueueFree;
            picker.PopupCenteredRatio(.65f);
        }
        suggest.Pressed += () => { if (model.Length == 0) ChooseModel(); else Suggest(); };
        chooseModel.Pressed += ChooseModel;
        discard.Pressed += () => { ClearSuggestion(); Report(""); };
        showMatte.Toggled += PreviewSoftMatte;
        useMatte.Pressed += () =>
        {
            if (suggestion is not { } result || result.Peak <= 0 || workspace.document != original ||
                target.Get("locked").AsBool()) return;
            using var image = CompositeSubjectMatte.SoftMatte(result, suggestionSize, suggestionPixels,
                (float)softShift.Value, (float)softFeather.Value);
            var before = (Resource)original.Duplicate(true);
            var mask = (CompositeLayer)rules.add_layer_resource(original, (int)CompositeLayer.Kind.Mask, "Subject Soft Mask");
            mask.settings[CompositeSubjectMatte.CanvasMatte] = true;
            mask.source_image = ImageTexture.CreateFromImage(image);
            workspace.selected_id = mask.id;
            dialog.Hide();
            workspace._commit("Add subject soft mask", before);
            dialog.QueueFree();
        };
        outlineTimer.Timeout += ShowSuggestion;
        regionPicker.ItemSelected += _ => ShowSuggestion();
        softShift.ValueChanged += _ => outlineTimer.Start();
        softFeather.ValueChanged += _ => outlineTimer.Start();
        cutoff.ValueChanged += _ =>
        {
            adopt.Disabled = true;
            outlineTimer.Start();
        };
        adopt.Pressed += () =>
        {
            var candidates = canvas.Suggestions.Select(outline => Array.ConvertAll(outline, canvas.Mapping.ToLayer)).ToArray();
            if (candidates.Length == 0 || candidates.Any(points => points.Length < 3 || points.Any(point => !point.IsFinite()))) return;
            using var selectedShape = Shape();
            using var keys = selectedShape?.GetValueOrDefault("keys", new GArray()).AsGodotArray();
            bool replace = candidates.Length == 1 && selectedShape != null && keys?.Count == 0;
            if (!replace && rows.Count + candidates.Length > 32) return;
            string adopted = "";
            for (int index = 0; index < candidates.Length; index++)
            {
                var points = candidates[index];
                using var newShape = replace ? null : CompositeRoto.NewShape(candidates.Length == 1 ? "Subject" : $"Subject {index + 1}");
                var shape = newShape ?? selectedShape!;
                var pose = CompositeRoto.At(shape, KeyTime(time.Value));
                CompositeRoto.SetPose(shape, pose with
                    {
                        Points = points, In = new Vector2[points.Length], Out = new Vector2[points.Length], PointFeathers = null,
                        PointModes = null, Placement = default, Closed = true
                    }, KeyTime(time.Value));
                if (newShape != null)
                {
                    if (index == 0) adopted = newShape["id"].AsString();
                    shapes.Add(newShape);
                }
            }
            ClearSuggestion();
            Report("");
            ListShapes(adopted);
        };
        async void Track(int direction)
        {
            if (tracking != null || !validTiming || timingLayer.Length > 0 && !timing.Contains(time.Value)) return;
            canvas.CancelDraft();
            ClearSuggestion();
            double start = time.Value;
            double fps = original.Get("frame_rate").AsDouble();
            var reference = rules.layer_resource(original, timingLayer);
            Func<double, double[]?>? linkedProjection = null;
            Vector2 trackingRaster = default;
            if (trackingSource.Selected != 0)
            {
                if (reference == null || !followFraming)
                {
                    Report("Choose a source video and enable Follow video framing to use its linked track.");
                    return;
                }
                if (renderer.RotoVideoMapping(original, timingLayer, start, out var warning, out _) is not { } mapping)
                {
                    Report(warning);
                    return;
                }
                linkedProjection = renderer.RotoTrackingProjection(reference, start,
                    (CompositingEvaluator.RotoTrackSource)trackingSource.Selected, out var bindingError);
                if (linkedProjection == null)
                {
                    Report(bindingError);
                    return;
                }
                trackingRaster = mapping.RasterExtent;
            }
            var cadence = reference == null ? null :
                renderer.SceneRenderer?.Footage.ReadyIndex(reference.Get("source_path").AsString());
            var shot = reference == null ? (Start: double.NegativeInfinity, End: double.PositiveInfinity)
                : renderer.RotoSourceShotBounds(reference, start);
            bool stoppedAtCut = false;
            var jobs = new List<CompositeRotoTracking.Job>();
            var trackedShapes = new List<Settings>();
            bool all = trackAll.ButtonPressed;
            if (all)
            {
                foreach (var row in rows)
                {
                    var entry = Entry(row);
                    if (CompositeRoto.IsGroup(entry)) entry.Dispose();
                    else AddTrack(entry);
                }
            }
            else if (Shape() is { } current)
            {
                AddTrack(current);
            }
            if (jobs.Count == 0)
            {
                Report(stoppedAtCut ? "The next frame is across a shot cut. Start a new track in that shot."
                    : "There are no usable outlines with unkeyed frames in this direction.");
                return;
            }
            int frames = jobs.Max(job => job.Times.Length);
            using var operation = new CancellationTokenSource();
            tracking = operation;
            TrackMode(true);
            Report($"Tracking 0 of {frames} frames…");
            try
            {
                void Progress(int count) => Report($"Tracking {count} of {frames} frames…");
                var results = linkedProjection == null
                    ? await CompositeRotoTracking.Follow(workspace, renderer, backing, original, target,
                        jobs, start, Progress, operation.Token, position => MappingAt(position, strict: true))
                    : await CompositeRotoTracking.FollowLinked(workspace, jobs, linkedProjection, trackingRaster,
                        start, Progress, operation.Token);
                if (workspace.document != original || !GodotObject.IsInstanceValid(dialog) || dialog.IsQueuedForDeletion()) return;
                int updated = 0, longest = 0;
                double furthest = start;
                for (int job = 0; job < results.Length; job++)
                {
                    var samples = results[job].Samples;
                    if (samples.Count == 0) continue;
                    var shape = trackedShapes[job];
                    CompositeRoto.SetPose(shape, jobs[job].Pose, KeyTime(start), true);
                    foreach (var item in samples)
                        CompositeRoto.SetPose(shape, item.Pose, KeyTime(item.Time), insertKey: true, tracked: true);
                    updated++;
                    if (samples.Count > longest)
                    {
                        longest = samples.Count;
                        furthest = samples[^1].Time;
                    }
                }
                if (updated > 0) time.Value = furthest;
                string reason = "";
                for (int job = 0; job < results.Length; job++)
                {
                    var stopped = results[job];
                    int next = stopped.Samples.Count;
                    if (stopped.StopReason.Length == 0 || next >= jobs[job].Times.Length) continue;
                    double at = jobs[job].Times[next];
                    if (double.IsFinite(rejectedTime) && Math.Abs(at - start) >= Math.Abs(rejectedTime - start)) continue;
                    rejectedTime = at;
                    rejectedShape = trackedShapes[job].GetValueOrDefault("id", "").AsString();
                    reason = $"{trackedShapes[job].GetValueOrDefault("title", "Outline").AsString()} · {at:F3} s · {stopped.StopReason}";
                }
                rejected.Visible = double.IsFinite(rejectedTime);
                string completed = updated == 0 ? "" : all ? $"Tracked {updated} outline(s) over up to {longest} frames. "
                    : $"Tracked {longest} frames. ";
                if (stoppedAtCut && reason.Length == 0) reason = "Stopped at a shot cut.";
                Report((completed + reason).TrimEnd());
            }
            catch (OperationCanceledException)
            {
                if (GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion()) Report("Tracking stopped.");
            }
            catch (Exception exception)
            {
                GD.PushError($"Rotoscope tracking failed. {exception.Message}");
                if (GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion()) Report("This frame range could not be tracked.");
            }
            finally
            {
                foreach (var shape in trackedShapes) shape.Dispose();
                tracking = null;
                if (GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion())
                {
                    TrackMode(false);
                    Refresh();
                }
            }

            void AddTrack(Settings shape)
            {
                var pose = CompositeRoto.At(shape, KeyTime(start));
                var times = CompositeRotoTracking.Range(shape, start, duration, fps, direction,
                    timingLayer.Length == 0 ? null : timing, cadence);
                if (reference != null && times.Length > 0)
                {
                    int count = 0;
                    foreach (double candidate in times)
                    {
                        double sourceTime = timing.SourceTime(candidate);
                        if (cadence != null) sourceTime = cadence.At(sourceTime);
                        if (sourceTime < shot.Start || sourceTime >= shot.End) { stoppedAtCut = true; break; }
                        count++;
                    }
                    if (count < times.Length) Array.Resize(ref times, count);
                }
                if (times.Length == 0 || !pose.Visible || pose.Points.Length < (pose.Closed ? 3 : 2))
                {
                    shape.Dispose();
                    return;
                }
                jobs.Add(new CompositeRotoTracking.Job(pose, times));
                trackedShapes.Add(shape);
            }
        }

        trackBack.Pressed += () => Track(-1);
        trackNext.Pressed += () => Track(1);
        timingPicker.ItemSelected += index =>
        {
            string chosen = timingIds[(int)index];
            if (chosen == timingLayer) return;
            if (!CompositeRotoTiming.TryResolve(original, chosen, out var next) || !validTiming && chosen.Length == 0)
            {
                timingPicker.Select(timingIds.IndexOf(timingLayer));
                Report("Choose a valid video timing source.");
                return;
            }
            if (validTiming) CompositeRotoTiming.Rebase(shapes, timing, next);
            else Report("The replacement video uses the mask's existing source-time keys.");
            validTiming = true;
            timing = next;
            timingLayer = chosen;
            if (chosen.Length == 0) followFraming = false;
            else if (followFraming && renderer.RotoVideoMapping(original, chosen, time.Value, out var warning, out _) == null)
            {
                followFraming = false;
                Report(warning);
            }
            canvas.CancelDraft();
            ClearSuggestion();
            Refresh();
        };
        framing.Toggled += enabled =>
        {
            if (enabled && renderer.RotoVideoMapping(original, timingLayer, time.Value, out var warning, out _) == null)
            {
                framing.SetPressedNoSignal(false);
                Report(warning);
                return;
            }
            followFraming = enabled;
            canvas.CancelDraft();
            ClearSuggestion();
            Refresh();
        };
        shapePicker.ItemSelected += index => { selected = (int)index; Refresh(true); ShowSuggestion(); };
        mode.ItemSelected += index =>
        {
            using var shape = SelectedEntry();
            if (shape == null) return;
            shape["mode"] = (int)index;
            matteDirty = mattePreview.ButtonPressed;
        };
        invert.Toggled += enabled =>
        {
            using var shape = SelectedEntry();
            if (shape == null) return;
            shape["invert"] = enabled;
            matteDirty = mattePreview.ButtonPressed;
        };
        time.ValueChanged += _ => { canvas.CancelDraft(); ClearSuggestion(); Refresh(); RefreshFootage(); };
        feather.ValueChanged += value => { if (canvas.Pose.Points != null) UpdatePose(canvas.Pose with { Feather = (float)value / 100 }); };
        falloff.ValueChanged += value => { if (canvas.Pose.Points != null) UpdatePose(canvas.Pose with { Falloff = (float)value }); };
        offset.ValueChanged += value => { if (canvas.Pose.Points != null) UpdatePose(canvas.Pose with { Offset = (float)value / 100 }); };
        interpolation.ItemSelected += value =>
        {
            if (canvas.Pose.Points != null)
            {
                UpdatePose(canvas.Pose with { Outgoing = (CompositeRoto.Interpolation)value }, key: true);
                Refresh();
            }
        };
        curveButton.Pressed += () =>
        {
            using var shape = Shape();
            if (shape == null || tracking != null) return;
            string identity = shape["id"].AsString();
            double at = time.Value;
            var editor = new ConfirmationDialog { Title = "Shape easing", OkButtonText = "Apply curve" };
            dialog.AddChild(editor);
            var column = new VBoxContainer { CustomMinimumSize = new Vector2(360, 240) };
            editor.AddChild(column);
            var plot = new ActorValueCurve
            {
                Name = "RotoEasingCurve", editable = true, SizeFlagsVertical = Control.SizeFlags.ExpandFill,
                curve = canvas.Pose.Easing is { } authored ? (Curve)authored.Duplicate() : ActorValueCurve.preset("Linear"),
                TooltipText = "Click to add a point. Drag points and tangent handles. Right-click to remove a point."
            };
            column.AddChild(plot);
            Button(column, "Reset tangents", plot.reset_tangents);
            editor.Confirmed += () =>
            {
                using var selectedShape = Shape();
                if (selectedShape != null && selectedShape["id"].AsString() == identity && at == time.Value &&
                    plot.curve is { PointCount: >= 2 } curve)
                {
                    UpdatePose(canvas.Pose with { Easing = (Curve)curve.Duplicate(), Outgoing = CompositeRoto.Interpolation.Custom }, true);
                    Refresh();
                }
                editor.QueueFree();
            };
            editor.Canceled += editor.QueueFree;
            editor.PopupCentered();
        };
        void EditPointFeather(float width)
        {
            if (canvas.Pose.Points is { } anchors && canvas.Point >= 0 && canvas.Point < anchors.Length)
                UpdatePose(canvas.Pose.WithPointFeather(canvas.Point, width));
        }
        pointFeather.ValueChanged += value => EditPointFeather((float)value / 100);
        resetPointFeather.Pressed += () => EditPointFeather(-1);
        opacity.ValueChanged += value =>
        {
            using var entry = SelectedEntry();
            if (entry != null && CompositeRoto.IsGroup(entry))
            {
                entry["opacity"] = (float)value / 100;
                matteDirty = mattePreview.ButtonPressed;
                canvas.QueueRedraw();
            }
            else if (canvas.Pose.Points != null) UpdatePose(canvas.Pose with { Opacity = (float)value / 100 });
        };
        openStroke.Toggled += enabled =>
        {
            if (tracking != null || canvas.Pose.Points == null) return;
            UpdatePose(canvas.Pose with { Closed = !enabled });
            Refresh();
        };
        strokeWidth.ValueChanged += value =>
        {
            if (tracking == null && canvas.Pose.Points != null && !canvas.Pose.Closed)
                UpdatePose(canvas.Pose with { StrokeWidth = (float)value / 100 });
        };
        canvas.PoseChanged = pose => UpdatePose(pose);
        canvas.PointInserted = (edge, t) =>
        {
            using var shape = Shape();
            if (shape == null) return;
            string? inserted = CompositeRoto.InsertPoint(shape, edge, t, KeyTime(time.Value));
            Refresh();
            if (inserted != null && canvas.Pose.PointIds is { } points)
            {
                canvas.Point = Array.IndexOf(points, inserted);
                canvas.QueueRedraw();
            }
        };
        canvas.PointRemoved = point =>
        {
            using var shape = Shape();
            if (shape == null) return;
            CompositeRoto.RemovePoint(shape, point, KeyTime(time.Value));
            Refresh(true);
        };

        dialog.Confirmed += () =>
        {
            if (workspace.document == original && !target.Get("locked").AsBool())
            {
                var before = (Resource)original.Duplicate(true);
                using var result = target.Get("settings").AsGodotDictionary();
                result[CompositeRoto.Property] = shapes;
                result[CompositeRotoTiming.Property] = timingLayer;
                result[CompositingEvaluator.RotoFramingProperty] = followFraming;
                result[CompositingEvaluator.RotoTrackingSourceProperty] = trackingSource.Selected;
                target.Set("settings", result);
                workspace._commit("Edit roto shapes", before);
            }
            dialog.QueueFree();
        };
        void Close()
        {
            tracking?.Cancel();
            dialog.QueueFree();
        }
        dialog.Canceled += Close;
        dialog.CloseRequested += Close;
        dialog.TreeExiting += () =>
        {
            tracking?.Cancel();
            matteDocument?.Dispose();
            canvas.SoftSuggestion = null;
            soft?.Dispose();
            canvas.Preview?.Dispose();
            canvas.Preview = null;
        };
        ListShapes();
        RefreshFootage();
        retry.Start();
        dialog.PopupCenteredRatio(.72f);
    }
}

internal partial class CompositeRotoCanvas : Control
{
    internal enum DrawMode { None, Polygon, Freehand, Brush, Erase }

    private CompositeRoto.PathPose _pose;
    private Transform2D _placement = Transform2D.Identity;
    internal CompositeRoto.PathPose Pose
    {
        get => _pose;
        set
        {
            _pose = value;
            var extent = Mapping.RasterExtent;
            _placement = value.Placement.Matrix(extent == Vector2.Zero ? Extent : extent);
        }
    }
    internal Vector2 Extent = new(1920, 1080);
    internal float PixelAspect = 1;
    internal Texture2D? Preview;
    internal Texture2D? SoftSuggestion;
    internal Vector2[][] Suggestions = Array.Empty<Vector2[]>();
    internal CompositeRotoMapping Mapping;
    private int _point = -1;
    internal int Point
    {
        get => _point;
        set
        {
            if (_point == value) return;
            _point = value;
            PointChanged?.Invoke();
        }
    }
    internal Action? PointChanged;
    internal Action<CompositeRoto.PathPose>? PoseChanged;
    internal Action<int, float>? PointInserted;
    internal Action<int>? PointRemoved;
    internal Action<Vector2[], DrawMode>? OutlineCreated;
    internal Action<DrawMode>? DraftChanged;
    internal Action<string>? DraftError;
    private readonly List<Vector2> _draft = new();
    private DrawMode _drawMode;
    private Vector2 _cursor;
    private bool _drawing;
    internal float DraftWidth = .025f;
    private int _drag = -1;
    private static readonly Color Handle = new("#69dfc8");

    private Rect2 Picture
    {
        get
        {
            float aspect = float.IsFinite(PixelAspect) && PixelAspect > 0 ? PixelAspect : 1;
            var display = Extent * new Vector2(aspect, 1);
            var size = display * Math.Min(Size.X / display.X, Size.Y / display.Y);
            return new Rect2((Size - size) / 2, size);
        }
    }
    internal Vector2 ToFrame(Vector2 point) => Mapping.ToFrame(_placement * point);
    private Vector2 Display(Vector2 point) => Picture.Position + Picture.Size * ToFrame(point);
    private Vector2 LayerPoint(Vector2 point) => Mapping.ToLayer((point - Picture.Position) / Picture.Size);
    private Vector2 Local(Vector2 point) => _placement.AffineInverse() * LayerPoint(point);

    internal void BeginDraft(DrawMode mode)
    {
        _draft.Clear();
        _drawMode = mode;
        _cursor = GetLocalMousePosition();
        _drawing = false;
        _drag = -1;
        GrabFocus();
        DraftChanged?.Invoke(mode);
        QueueRedraw();
    }

    internal void CancelDraft()
    {
        if (_drawMode == DrawMode.None) return;
        _draft.Clear();
        _drawMode = DrawMode.None;
        _drawing = false;
        DraftChanged?.Invoke(DrawMode.None);
        QueueRedraw();
    }

    internal void FinishDraft()
    {
        if (_drawMode == DrawMode.None) return;
        bool stroke = _drawMode is DrawMode.Brush or DrawMode.Erase;
        if (stroke && _draft.Count == 1) _draft.Add(_draft[0]);
        if (_draft.Count < (stroke ? 2 : 3))
        {
            DraftError?.Invoke("An outline needs at least three points.");
            return;
        }
        if (!stroke && _draft.Count > 3 && _draft[0].DistanceSquaredTo(_draft[^1]) < 9) _draft.RemoveAt(_draft.Count - 1);
        var draft = _drawMode == DrawMode.Polygon ? _draft.ToArray() : CompositeRotoDraft.Simplify(_draft, !stroke);
        var points = draft.Select(LayerPoint).ToArray();
        if (points.Any(point => !point.IsFinite()) || !stroke &&
            !points.Skip(2).Any(point => Math.Abs((points[1] - points[0]).Cross(point - points[0])) > 1e-8))
        {
            DraftError?.Invoke("Draw a contour that encloses an area.");
            return;
        }
        var mode = _drawMode;
        if (stroke)
        {
            _draft.Clear();
            _drawing = false;
            DraftChanged?.Invoke(mode);
            QueueRedraw();
        }
        else CancelDraft();
        OutlineCreated?.Invoke(points, mode);
    }

    private void DrawDraft()
    {
        var stroke = new Color("#ffd273");
        if (_drawMode is DrawMode.Brush or DrawMode.Erase)
        {
            float width = Math.Max(1, DraftWidth * Math.Min(Picture.Size.X, Picture.Size.Y));
            var tint = _drawMode == DrawMode.Erase ? new Color(.96f, .39f, .46f, .55f) : new Color(.4f, .9f, .77f, .55f);
            for (int i = 1; i < _draft.Count; i++) DrawLine(_draft[i - 1], _draft[i], tint, width, true);
            if (Picture.HasPoint(_cursor)) DrawCircle(_cursor, width / 2, tint);
            return;
        }
        for (int i = 1; i < _draft.Count; i++)
            DrawLine(_draft[i - 1], _draft[i], stroke, 2, true);
        if (_drawMode != DrawMode.Polygon) return;
        Vector2 tip = _draft.Count >= 3 && _draft[0].DistanceSquaredTo(_cursor) < 144 ? _draft[0] : _cursor;
        if (_draft.Count > 0)
        {
            DrawLine(_draft[^1], tip, stroke, 1.5f, true);
            DrawCircle(_draft[0], 5, Handle);
        }
        if (Picture.HasPoint(tip)) DrawCircle(tip, 3, stroke);
    }

    private void InputDraft(InputEvent input)
    {
        if (input is InputEventKey { Pressed: true } key)
        {
            if (key.Keycode == Key.Escape) CancelDraft();
            else if (key.Keycode is Key.Enter or Key.KpEnter) FinishDraft();
            else if (key.Keycode == Key.Backspace && _draft.Count > 0) _draft.RemoveAt(_draft.Count - 1);
            else return;
        }
        else if (input is InputEventMouseMotion motion)
        {
            _cursor = motion.Position;
            if (_drawing && (motion.ButtonMask & MouseButtonMask.Left) != 0) AddDraftPoint(_cursor);
            else if (_drawing) _drawing = false;
        }
        else if (input is InputEventMouseButton button)
        {
            _cursor = button.Position;
            if (button.ButtonIndex == MouseButton.Right && button.Pressed) CancelDraft();
            else if (button.ButtonIndex == MouseButton.Left)
            {
                if (_drawMode == DrawMode.Polygon && button.Pressed && Picture.HasPoint(button.Position))
                {
                    if (_draft.Count >= 3 && (_draft[0].DistanceSquaredTo(button.Position) < 144 || button.DoubleClick))
                        FinishDraft();
                    else AddDraftPoint(button.Position);
                }
                else if (_drawMode != DrawMode.Polygon && button.Pressed && Picture.HasPoint(button.Position))
                {
                    _draft.Clear();
                    AddDraftPoint(button.Position);
                    _drawing = true;
                }
                else if (_drawing && !button.Pressed)
                {
                    _drawing = false;
                    AddDraftPoint(button.Position);
                    FinishDraft();
                }
            }
            else return;
        }
        else return;
        QueueRedraw();
        AcceptEvent();
    }

    private void AddDraftPoint(Vector2 point)
    {
        point = point.Clamp(Picture.Position, Picture.End);
        if (_draft.Count > 0 && _draft[^1].DistanceSquaredTo(point) < 9) return;
        if (_drawMode == DrawMode.Polygon && _draft.Count >= 64) return;
        if (_draft.Count >= 512)
            for (int index = _draft.Count - 2; index > 0; index -= 2) _draft.RemoveAt(index);
        _draft.Add(point);
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color("#101820"));
        if (Preview != null) DrawTextureRect(Preview, Picture, false);
        if (SoftSuggestion != null) DrawTextureRect(SoftSuggestion, Picture, false, new Color(1, .78f, .26f, .7f));
        foreach (var outlineCandidate in Suggestions)
        {
            var candidate = outlineCandidate.Select(point => Picture.Position + point * Picture.Size).ToArray();
            if (SoftSuggestion == null && Geometry2D.TriangulatePolygon(candidate).Length > 0)
                DrawColoredPolygon(candidate, new Color("#ffcc5750"));
            DrawPolyline(candidate.Append(candidate[0]).ToArray(), new Color("#ffcc57"), 2, true);
        }
        if (_drawMode != DrawMode.None)
        {
            DrawDraft();
            return;
        }
        if (Pose.Points == null || Pose.Points.Length < (Pose.Closed ? 3 : 2)) return;
        var outline = CompositeRoto.Outline(Pose).Select(Display).ToArray();
        for (int i = 0; i < outline.Length - (Pose.Closed ? 0 : 1); i++)
            if (outline[i].IsFinite() && outline[(i + 1) % outline.Length].IsFinite())
                DrawLine(outline[i], outline[(i + 1) % outline.Length], Handle, 2, true);
        for (int i = 0; i < Pose.Points.Length; i++)
        {
            var point = Display(Pose.Points[i]);
            if (!point.IsFinite()) continue;
            if (i == Point)
            {
                foreach (var tangent in new[] { Pose.In[i], Pose.Out[i] })
                {
                    if (tangent.IsZeroApprox()) continue;
                    var tip = Display(Pose.Points[i] + tangent);
                    if (!tip.IsFinite()) continue;
                    DrawLine(point, tip, Colors.White, 1, true);
                    DrawCircle(tip, 4, Colors.White, true, -1, true);
                }
            }
            DrawCircle(point, 5, i == Point ? Colors.White : Handle, true, -1, true);
            DrawCircle(point, 5, new Color("#10212b"), false, 1, true);
        }
    }

    public override void _GuiInput(InputEvent input)
    {
        if (_drawMode != DrawMode.None)
        {
            if (Picture.Size.X > 0 && Picture.Size.Y > 0 && Math.Abs(Mapping.Transform.Determinant()) >= .000001f)
                InputDraft(input);
            return;
        }
        if (Pose.Points == null || Pose.Points.Length < (Pose.Closed ? 3 : 2) || Picture.Size.X <= 0 || Picture.Size.Y <= 0 ||
            Math.Abs(Mapping.Transform.Determinant()) < .000001f) return;
        if (input is InputEventMouseMotion motion && _drag >= 0 && Point >= 0)
        {
            if ((motion.ButtonMask & MouseButtonMask.Left) == 0) { _drag = -1; return; }
            var position = Local(motion.Position);
            if (!position.IsFinite()) return;
            position = position.Clamp(-Vector2.One, Vector2.One * 2);
            switch (_drag)
            {
                case 0: Pose.Points[Point] = position; break;
                case 1: Pose.MoveTangent(Point, true, position - Pose.Points[Point]); break;
                case 2: Pose.MoveTangent(Point, false, position - Pose.Points[Point]); break;
            }
            PoseChanged?.Invoke(Pose);
            AcceptEvent();
            return;
        }
        if (input is not InputEventMouseButton button) return;
        if (button.ButtonIndex == MouseButton.Left && !button.Pressed) { _drag = -1; AcceptEvent(); return; }
        if (!button.Pressed || button.ButtonIndex is not (MouseButton.Left or MouseButton.Right)) return;
        int count = Pose.Points.Length;
        int nearest = -1;
        float closest = 100;
        for (int i = 0; i < count; i++)
        {
            float distance = button.Position.DistanceSquaredTo(Display(Pose.Points[i]));
            if (!float.IsFinite(distance) || distance >= closest) continue;
            nearest = i;
            closest = distance;
        }
        if (button.ButtonIndex == MouseButton.Right)
        {
            if (nearest >= 0 && count > (Pose.Closed ? 3 : 2)) PointRemoved?.Invoke(nearest);
            AcceptEvent();
            return;
        }
        if (nearest >= 0) { Point = nearest; _drag = 0; QueueRedraw(); }
        else if (Point >= 0 && !Pose.In[Point].IsZeroApprox() && button.Position.DistanceSquaredTo(Display(Pose.Points[Point] + Pose.In[Point])) < 81)
            _drag = 1;
        else if (Point >= 0 && !Pose.Out[Point].IsZeroApprox() && button.Position.DistanceSquaredTo(Display(Pose.Points[Point] + Pose.Out[Point])) < 81)
            _drag = 2;
        else if (count < 64)
        {
            int edge = -1;
            float bestT = 0;
            closest = 144;
            const int steps = 24;
            for (int i = 0; i < count - (Pose.Closed ? 0 : 1); i++)
            {
                int next = (i + 1) % count;
                Vector2 a = Display(Pose.Points[i]), b = Display(Pose.Points[i] + Pose.Out[i]);
                Vector2 c = Display(Pose.Points[next] + Pose.In[next]), d = Display(Pose.Points[next]);
                var previous = a;
                for (int step = 1; step <= steps; step++)
                {
                    float t = step / (float)steps;
                    var sample = a.BezierInterpolate(b, c, d, t);
                    var segment = sample - previous;
                    float u = Math.Clamp((button.Position - previous).Dot(segment) / Math.Max(.0001f, segment.LengthSquared()), 0, 1);
                    float distance = button.Position.DistanceSquaredTo(previous + segment * u);
                    if (distance < closest) { closest = distance; edge = i; bestT = (step - 1 + u) / steps; }
                    previous = sample;
                }
            }
            if (edge >= 0)
            {
                PointInserted?.Invoke(edge, Math.Clamp(bestT, .01f, .99f));
                if (Point >= 0) _drag = 0;
            }
        }
        AcceptEvent();
    }
}
