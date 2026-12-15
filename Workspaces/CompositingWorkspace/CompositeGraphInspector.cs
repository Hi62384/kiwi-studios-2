using Godot;
using System;
using System.Linq;
using System.Collections.Generic;

public partial class CompositeGraphInspector : RefCounted
{
    private readonly CompositeInspectorControls _controls = new();
    private readonly CompositeGraphView _ports = new();
    public bool build(Control parent, Resource document, Resource? graph, string selected, Control workspace)
    {
        using var rules = new CompositeGraph(); var node = graph == null ? null : rules.node_resource(graph, selected);
        if (node == null) { parent.AddChild(new Label { Text = "Select a node to edit its settings." }); return false; }
        string kind = node.Get("kind").AsString(); parent.AddChild(new Label { Text = "NODE · " + kind });
        if (CompositeSceneRenderHost.NodePass(kind) is { } pass && CompositeSceneRenderHost.PassUnavailable(pass) is { Length: > 0 } reason)
            parent.AddChild(new Label { Text = reason, AutowrapMode = TextServer.AutowrapMode.WordSmart, Modulate = new Color("f0c98a") });
        var availableOutputs = _ports.Ports(node, output: true);
        if (availableOutputs.Length > 1 && workspace is CompositingWorkspace previewWorkspace)
        {
            var row = new HBoxContainer();
            row.AddChild(new Label { Text = "Preview output" });
            var picker = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, FitToLongestItem = false };
            string current = previewWorkspace.PreviewPort(selected);
            foreach (var port in availableOutputs)
            {
                picker.AddItem(port.Name.Capitalize());
                if (port.Id == current) picker.Select(picker.ItemCount - 1);
            }
            if (picker.Selected < 0) picker.Select(0);
            picker.ItemSelected += index => previewWorkspace.SetPreviewPort(selected, availableOutputs[(int)index].Id);
            row.AddChild(picker);
            parent.AddChild(row);
        }
        if (graph != null)
            foreach (string problem in CompositeGraph.InputProblems(graph, node))
                parent.AddChild(new Label
                {
                    Text = problem, Modulate = new Color("f0c98a"),
                    AutowrapMode = TextServer.AutowrapMode.WordSmart
                });
        var editable = node as CompositeGraphNode;
        if (editable is { parameter_tracks.Count: > 0 } && workspace is CompositingWorkspace keyEditor)
        {
            var editKeys = new Button { Text = "Edit Keyframes..." };
            parent.AddChild(editKeys);
            editKeys.Pressed += () => keyEditor.EditNodeKeys(editable);
        }
        var exposedOptions = new Dictionary<string, CompositeInstanceParameters.Control>();
        double Time() => workspace.Get("preview_time").AsDouble();
        Variant Value(string key, Variant fallback) { var settings = node.Get("settings").AsGodotDictionary(); return settings.TryGetValue(key, out var value) ? value : fallback; }
        if (kind is "Lens Correction" or "Reference Plane Depth" or CompositeWarpNodes.Tracked)
        {
            string authored = Value("tracking_path", "").AsString();
            var embedded = Value("tracking_document", default);
            string path = CompositingEvaluator.ResolveTrackingPath(authored);
            if (authored.Length > 0 && (embedded.VariantType != Variant.Type.Object ||
                embedded.AsGodotObject() is not MotionTrackingDocument) &&
                (path.Length == 0 || !ResourceLoader.Exists(path)))
                parent.AddChild(new Label
                {
                    Text = "Missing tracking or calibration · " + authored.GetFile(),
                    TooltipText = authored, Modulate = new Color("f0c98a"),
                    AutowrapMode = TextServer.AutowrapMode.WordSmart
                });
        }
        void Set(string key, Variant value, bool parameter = false)
        {
            var before = CompositeWorkspaceHistory.Capture(document);
            if (parameter && editable?.parameter_tracks.ContainsKey(key) == true) editable.SetKey(key, Time(), value);
            else
            {
                using var settings = node.Get("settings").AsGodotDictionary();
                bool depthPathChanged = kind == "Depth Map" && key == "path" &&
                    settings.GetValueOrDefault("path", "").AsString() != value.AsString();
                if (kind == CompositeImageSequence.Kind && key == "pattern" &&
                    settings.GetValueOrDefault("pattern", "").AsString() != value.AsString())
                    CompositeImageSequence.SetPattern(settings, value.AsString(),
                        settings.GetValueOrDefault("first", 0).AsInt32(), preserveRange: true);
                else settings[key] = value;
                if (depthPathChanged)
                {
                    settings.Remove(CompositeNamedExrSequence.Layer);
                    settings.Remove("texture");
                    settings.Remove(CompositeDepthSequence.Property);
                }
                if (kind == "Scene Reflections" && key == "layer_id") settings.Remove("receiver");
                if (key == "tracking_path" && kind is ("Lens Correction" or "Reference Plane Depth" or CompositeWarpNodes.Tracked))
                    settings.Remove("tracking_document");
                node.Set("settings", settings);
            }
            string message = "Change " + kind + " settings";
            if (workspace is CompositingWorkspace compositor && CompositingEvaluator.SupportsTiledNode(kind))
                compositor.CommitGraphChange(message, before);
            else workspace.Call("_commit", message, before);
        }
        void KeyButton(Control field, string caption, string key, Func<Variant> read)
        {
            if (editable == null) return;
            var button = new Button
            {
                Text = editable.parameter_tracks.ContainsKey(key) ? "◆" : "◇",
                TooltipText = "Key " + caption + " at the playhead"
            };
            field.AddChild(button);
            button.Pressed += () =>
            {
                var before = CompositeWorkspaceHistory.Capture(document);
                editable.SetKey(key, Time(), read());
                workspace.Call("_commit", "Key " + caption, before);
            };
        }
        if (CompositeGraphNode.CanBypassRepair(kind))
        {
            const string key = CompositeGraphNode.RepairEnabled;
            var row = new HBoxContainer();
            parent.AddChild(row);
            var setting = Value(key, true);
            var enabled = _controls.check(row, "Enable operation", (editable?.Sample(key, Time(), setting, true) ?? setting).AsBool());
            enabled.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            enabled.Toggled += value => Set(key, value, true);
            KeyButton(row, "operation enabled", key, () => enabled.ButtonPressed);
            Number("Apply from (s, −1 for start)", CompositeGraphNode.RepairStart, -1, -1, 86400, .001);
            Number("Apply through (s, −1 for end)", CompositeGraphNode.RepairEnd, -1, -1, 86400, .001);
        }
        void Number(string caption, string key, double fallback, double minimum, double maximum, double step, bool integer = false, Control? targetParent = null)
        {
            Variant NumberValue(double n) => integer ? Variant.From((int)n) : Variant.From(n);
            exposedOptions[key] = new CompositeInstanceParameters.Control(caption, NumberValue(fallback), minimum, maximum, step);
            var baseValue = Value(key, fallback);
            var current = editable?.Sample(key, Time(), baseValue, integer) ?? baseValue;
            var field = _controls.number(targetParent ?? parent, caption, current.AsDouble(), minimum, maximum, step);
            CompositeInspectorControls.ConnectNumber(field, value => Set(key, NumberValue(value), true));
            KeyButton((Control)field.GetParent(), caption, key, () => NumberValue(field.Value));
        }
        void ColorField(string caption, string key, Color fallback, Control? targetParent = null, bool wheel = false)
        {
            exposedOptions[key] = new CompositeInstanceParameters.Control(caption, fallback);
            var baseValue = Value(key, fallback);
            var current = editable?.Sample(key, Time(), baseValue) ?? baseValue;
            var row = new HBoxContainer();
            (targetParent ?? parent).AddChild(row);
            var field = _controls.color(row, caption, current.AsColor());
            if (wheel)
            {
                field.EditAlpha = false;
                field.PickerCreated += () => field.GetPicker().PickerShape = ColorPicker.PickerShapeType.HsvWheel;
            }
            field.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            field.PopupClosed += () => Set(key, field.Color, true);
            KeyButton(row, caption, key, () => field.Color);
        }
        void BooleanField(string caption, string key, bool fallback)
        {
            exposedOptions[key] = new CompositeInstanceParameters.Control(caption, fallback);
            var baseValue = Value(key, fallback);
            bool current = (editable?.Sample(key, Time(), baseValue, true) ?? baseValue).AsBool();
            var row = new HBoxContainer();
            parent.AddChild(row);
            var field = _controls.check(row, caption, current);
            field.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            field.Toggled += value => Set(key, value, true);
            KeyButton(row, caption, key, () => field.ButtonPressed);
        }
        void RepairRange()
        {
            var limited = _controls.check(parent, "Limit active range", Value("limit_range", false).AsBool());
            limited.Toggled += enabled => Set("limit_range", enabled);
            if (limited.ButtonPressed)
            {
                double duration = document.Get("duration").AsDouble();
                Number("Active from (s)", "active_start", 0, 0, Math.Max(0, duration), .001);
                Number("Active through (s)", "active_end", duration, 0, Math.Max(0, duration), .001);
            }
            Number("Mask time offset (s)", "mask_time_offset", 0, -86400, 86400, .001);
            Number("Mask offset X", "mask_x", 0, -1, 1, .001);
            Number("Mask offset Y", "mask_y", 0, -1, 1, .001);
        }
        void Choice(string caption, string key, string[] labels, int fallback)
        {
            var row = new VBoxContainer();
            parent.AddChild(row);
            row.AddChild(new Label { Text = caption });
            var field = new OptionButton { FitToLongestItem = false };
            row.AddChild(field);
            foreach (string name in labels) field.AddItem(name);
            field.Select(Math.Clamp(Value(key, fallback).AsInt32(), 0, labels.Length - 1));
            field.ItemSelected += index => Set(key, (int)index);
        }
        void Note(string text) => parent.AddChild(new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart });
        void LocalFlowOptions()
        {
            string flowModel = Value(CompositingEvaluator.LearnedFlowPath, "").AsString();
            var chooseFlow = new Button
            {
                Text = flowModel.Length == 0 ? "Choose optional local optical-flow model…" : flowModel.GetFile(),
                TooltipText = "Two float32 RGB inputs; selected output is full-size XY displacement. The OpenCV Zoo RAFT model uses byte range and output 1."
            };
            parent.AddChild(chooseFlow);
            chooseFlow.Pressed += () =>
            {
                var picker = new FileDialog { Title = "Choose trusted local RAFT-compatible ONNX model",
                    Access = FileDialog.AccessEnum.Filesystem, FileMode = FileDialog.FileModeEnum.OpenFile };
                workspace.AddChild(picker);
                picker.AddFilter("*.onnx", "Optical-flow models");
                picker.FileSelected += file =>
                {
                    if (workspace.Get("document").As<Resource>() == document && GodotObject.IsInstanceValid(node))
                        Set(CompositingEvaluator.LearnedFlowPath, ProjectSettings.LocalizePath(file));
                    picker.QueueFree();
                };
                picker.Canceled += picker.QueueFree;
                picker.CloseRequested += picker.QueueFree;
                picker.PopupCentered(new Vector2I(640, 420));
            };
            if (flowModel.Length > 0)
            {
                Choice("Flow model RGB range", "learned_flow_range", ["0–255", "0–1", "−1–1"], 0);
                Number("Flow output index", "learned_flow_output", 1, 0, 63, 1, true);
                var removeFlow = new Button { Text = "Use classical motion only" };
                parent.AddChild(removeFlow);
                removeFlow.Pressed += () => Set(CompositingEvaluator.LearnedFlowPath, "");
            }
            Note("Optional local model: bidirectional consistency and color checks still reject unknown pixels. Draft uses the classical solver.");
            if (kind != "Frame Repair")
                Note("Learned flow limits the detailed temporal window to two neighbors on each side; nested effects use a smaller window. Each frame pair is analyzed locally and reused across effects.");
        }
        bool LutFile(string caption, string key)
        {
            var value = Value(key, default);
            using var saved = value.VariantType == Variant.Type.Dictionary ? value.AsGodotDictionary() : null;
            bool assigned = saved != null;
            var row = new HBoxContainer();
            parent.AddChild(row);
            var choose = new Button
            {
                Text = assigned ? caption + " · " + saved!.GetValueOrDefault("name", "Color LUT").AsString() : "Import " + caption.ToLowerInvariant() + " LUT...",
                TooltipText = saved?.GetValueOrDefault("source_path", "").AsString() ?? "",
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
            };
            row.AddChild(choose);
            if (assigned)
            {
                var clear = new Button { Text = "Clear" };
                row.AddChild(clear);
                clear.Pressed += () => Set(key, default);
            }
            choose.Pressed += () =>
            {
                var files = new FileDialog
                { Title = "Import " + caption + " Color LUT", Access = FileDialog.AccessEnum.Filesystem, FileMode = FileDialog.FileModeEnum.OpenFile };
                files.AddFilter("*.cube", "Color LUT");
                workspace.AddChild(files);
                files.Canceled += files.QueueFree;
                files.FileSelected += file =>
                {
                    try
                    {
                        if (!GodotObject.IsInstanceValid(parent) || parent.IsQueuedForDeletion() ||
                            workspace.Get("document").AsGodotObject() != document) return;
                        var info = new System.IO.FileInfo(ProjectSettings.GlobalizePath(file));
                        if (info.Length > 16 * 1024 * 1024) throw new FormatException("The LUT exceeds the 16 MB import limit.");
                        using var reader = info.OpenText();
                        using var loaded = CompositeLut.Import(reader, file.GetFile());
                        loaded["source_path"] = ProjectSettings.LocalizePath(file);
                        Set(key, loaded);
                    }
                    catch (Exception error) when (error is FormatException or System.IO.IOException or UnauthorizedAccessException)
                    {
                        workspace.Get("status").As<Label>().Text = error.Message;
                    }
                    finally { files.QueueFree(); }
                };
                files.PopupCentered(new Vector2I(700, 470));
            };
            return assigned;
        }

        void LayerField(string placeholder, CompositeLayer.Kind? filter)
        {
            var options = new OptionButton();
            options.AddItem(placeholder);
            options.SetItemMetadata(0, "");
            int index = 0;
            string current = Value("layer_id", "").AsString();
            foreach (var entry in document.Get("layers").AsGodotArray())
            {
                if (entry.As<Resource>() is not { } layer || filter.HasValue && layer.Get("kind").AsInt32() != (int)filter.Value) continue;
                int slot = options.ItemCount;
                options.AddItem(layer.Get("name").AsString());
                var layerId = layer.Get("id");
                options.SetItemMetadata(slot, layerId);
                if (current == layerId.AsString()) index = slot;
            }
            if (index == 0 && current.Length > 0)
            {
                options.SetItemText(0, "Missing layer · choose a replacement");
                options.TooltipText = "The layer referenced by this node is missing or incompatible with this input.";
            }
            options.Select(index);
            parent.AddChild(options);
            options.ItemSelected += slot => Set("layer_id", options.GetItemMetadata((int)slot));
        }
        switch (kind)
        {
            case CompositeValueNodes.Scalar:
                string shutterRole = Value(CompositeCgiShot.ShutterControl, "").AsString();
                if (shutterRole == "exposure")
                {
                    Note("Shared physical shutter duration of the photographed exposure. All connected CGI passes use this source-time interval; 0 disables blur. Retiming converts it to composition seconds.");
                    Number("Source exposure (s)", "value", 0, 0, 1, .0001);
                }
                else if (shutterRole == "center")
                    Number("Shared shutter center", "value", 0, -.5, .5, .01);
                else Number("Value", "value", 0, -1000000, 1000000, .01);
                break;
            case CompositeValueNodes.Integer:
                if (Value(CompositeCgiShot.ShutterControl, "").AsString() == "samples")
                {
                    Note("All connected passes use the same sample count, limited by the selected render quality.");
                    Number("Shared shutter samples", "value", 3, 2, 8, 1, true);
                }
                else Number("Value", "value", 0, int.MinValue, int.MaxValue, 1, true);
                break;
            case CompositeValueNodes.Boolean:
                BooleanField("Value", "value", false); break;
            case CompositeValueNodes.ColorValue:
                ColorField("Value", "value", Colors.White); break;
            case CompositeValueNodes.Vector2Value:
            case CompositeValueNodes.Vector3Value:
                Number("X", "x", 0, -1000000, 1000000, .01);
                Number("Y", "y", 0, -1000000, 1000000, .01);
                if (kind == CompositeValueNodes.Vector3Value) Number("Z", "z", 0, -1000000, 1000000, .01);
                break;
            case CompositeValueNodes.TransformValue:
                Number("X", "x", 0, -1000000, 1000000, .01);
                Number("Y", "y", 0, -1000000, 1000000, .01);
                Number("Rotation (degrees)", "rotation", 0, -36000, 36000, .1);
                Number("Scale X", "scale_x", 1, -1000, 1000, .01);
                Number("Scale Y", "scale_y", 1, -1000, 1000, .01);
                break;
            case CompositeValueNodes.ResourceValue:
                var reference = _controls.line(parent, "Resource path", Value("value", "").AsString());
                reference.PlaceholderText = "Choose a project file…";
                reference.TextSubmitted += value => Set("value", value.Trim());
                var chooseResource = new Button { Text = "Choose Project File…" };
                parent.AddChild(chooseResource);
                chooseResource.Pressed += () =>
                {
                    var property = ActorProperty.create("value", "Resource", Value("value", ""));
                    var picker = ActorProjectFilePicker.open(workspace, property, "Choose a resource", false);
                    picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(file =>
                    {
                        if (!GodotObject.IsInstanceValid(parent) || parent.IsQueuedForDeletion() ||
                            workspace.Get("document").AsGodotObject() != document || file.Length == 0) return;
                        Set("value", file == ActorProjectFilePicker.EMPTY_RESOURCE ? "" : file);
                    }), (uint)GodotObject.ConnectFlags.OneShot);
                };
                break;
            case CompositeValueNodes.SelectImage:
                BooleanField("Use true branch when unconnected", "condition", false); break;
            case CompositeImageSequence.Kind:
                var pattern = _controls.line(parent, "Frame pattern", Value("pattern", "").AsString());
                pattern.PlaceholderText = "frames/shot_####.png";
                pattern.TextSubmitted += value => Set("pattern", value.Trim());
                var chooseFirst = new Button { Text = "Choose first frame..." };
                parent.AddChild(chooseFirst);
                chooseFirst.Pressed += () =>
                {
                    var dialog = new FileDialog
                    {
                        Title = "Choose the first numbered frame",
                        Access = FileDialog.AccessEnum.Filesystem, FileMode = FileDialog.FileModeEnum.OpenFile
                    };
                    dialog.AddFilter("*.png, *.exr, *.hdr, *.jpg, *.jpeg, *.webp, *.bmp", "Image frames");
                    workspace.AddChild(dialog);
                    dialog.Canceled += dialog.QueueFree;
                    dialog.FileSelected += file =>
                    {
                        dialog.QueueFree();
                        if (!GodotObject.IsInstanceValid(parent) || parent.IsQueuedForDeletion() ||
                            workspace.Get("document").As<Resource>() != document) return;
                        if (!CompositeImageSequence.TryPattern(ProjectSettings.LocalizePath(file), out string sequence, out int first))
                        {
                            workspace.Get("status").As<Label>().Text = "Choose an image with a frame number immediately before its extension.";
                            return;
                        }
                        var before = CompositeWorkspaceHistory.Capture(document);
                        using var sequenceSettings = node.Get("settings").AsGodotDictionary();
                        bool fromBake = CompositeImageSequence.SetPattern(sequenceSettings, sequence, first);
                        workspace.Call("_commit", fromBake ? "Choose baked image sequence" : "Choose image sequence", before);
                    };
                    dialog.PopupCentered(new Vector2I(700, 470));
                };
                Number("First frame", "first", 0, 0, int.MaxValue, 1, true);
                Number("Last frame (-1 = unbounded)", "last", -1, -1, int.MaxValue, 1, true);
                Number("Source pixel aspect", "source_aspect", 1, .01, 100, .01);
                Number("Source frames per second", "fps", 24, .001, 1000, .001);
                Number("Timeline start (s)", "start", 0, -86400, 86400, .001);
                bool sequenceDepth = Value(CompositeImageSequence.DepthOutput, false).AsBool();
                var observedSequenceSettings = node.Get("settings").AsGodotDictionary();
                bool sequenceMotion = CompositeImageSequence.IsMotion(observedSequenceSettings);
                var depthOutput = _controls.check(parent, "Use red channel as depth", sequenceDepth);
                depthOutput.Disabled = graph is CompositeGraph typedGraph &&
                    typedGraph.connections.Any(edge => edge != null && edge.Get("from_node").AsString() == selected);
                depthOutput.TooltipText = depthOutput.Disabled
                    ? "Disconnect the output before changing its type." : "Expose a depth connector for view-space depth sequences.";
                depthOutput.Toggled += enabled => Set(CompositeImageSequence.DepthOutput, enabled);
                if (sequenceDepth)
                {
                    Choice("Depth units", "sequence_depth_units", ["From sequence", "Meters", "Relative"], 0);
                    var sequenceCamera = _controls.line(parent, "Camera reference", Value("camera_reference", "").AsString());
                    sequenceCamera.TextSubmitted += value => Set("camera_reference", value);
                }
                else if (!sequenceMotion)
                {
                    Choice("Input color", CompositeInputColor.Property, CompositeInputColor.Labels, 0);
                    var associated = _controls.check(parent, "Premultiplied alpha", Value("premultiplied", false).AsBool());
                    associated.Toggled += value => Set("premultiplied", value);
                }
                else Note("Signed motion vectors. Connect this pass to Motion Blur’s Motion input.");
                if (CompositeNamedExrSequence.TryLayout(Value("pattern", "").AsString(),
                    Value("first", 0).AsInt32(), out var namedLayout))
                    CompositeNamedExrSequence.AddSelector(parent, namedLayout,
                        Value(CompositeNamedExrSequence.Layer, "").AsString(), layer =>
                        {
                            if (workspace.Get("document").As<Resource>() != document) return;
                            var before = CompositeWorkspaceHistory.Capture(document);
                            using var sequenceSettings = node.Get("settings").AsGodotDictionary();
                            CompositeNamedExrSequence.ApplyLayer(sequenceSettings, layer, namedLayout, applyTiming: false);
                            workspace.Call("_commit", "Choose EXR layer", before);
                        });
                string bakedLayout = Value("baked_layout", "").AsString();
                if (bakedLayout.Length > 0)
                    Note(bakedLayout == "RGBA" ? "Baked color sequence" : "Baked pass · " + bakedLayout + " · raw image channels");
                if (workspace is CompositingWorkspace bakeWorkspace)
                    bakeWorkspace.AddSourceLaunchControl(parent, Value("bake_origin", "").AsString(), CompositeEditableSource.Composition);
                if (Value(CompositeBakeDependencies.Property, default(Variant)).VariantType == Variant.Type.Array)
                {
                    var verify = new Button { Text = "Verify baked input contents", Name = "VerifyBakeContent" };
                    var auditStatus = new Label { Text = "On-demand SHA-256 check; playback uses lightweight file stamps.",
                        AutowrapMode = TextServer.AutowrapMode.WordSmart };
                    parent.AddChild(verify);
                    parent.AddChild(auditStatus);
                    System.Threading.CancellationTokenSource? auditJob = null;
                    verify.TreeExiting += () => auditJob?.Cancel();
                    verify.Pressed += async () =>
                    {
                        if (auditJob != null) { auditJob.Cancel(); return; }
                        if (!GodotObject.IsInstanceValid(node) || workspace.Get("document").As<Resource>() != document) return;
                        using var sequenceOptions = node.Get("settings").AsGodotDictionary();
                        using var rows = sequenceOptions.GetValueOrDefault(CompositeBakeDependencies.Property, new Godot.Collections.Array()).AsGodotArray();
                        var stamps = CompositeBakeDependencies.ReadSettings(rows).ToArray();
                        string projectRoot = ProjectAssetReference.Root();
                        using var job = new System.Threading.CancellationTokenSource();
                        auditJob = job;
                        verify.Text = "Cancel content verification";
                        auditStatus.Text = "Checking recorded file fingerprints…";
                        bool Current() => GodotObject.IsInstanceValid(verify) && !verify.IsQueuedForDeletion() &&
                            GodotObject.IsInstanceValid(auditStatus) && workspace.Get("document").As<Resource>() == document;
                        try
                        {
                            var audit = await System.Threading.Tasks.Task.Run(() =>
                                CompositeBakeDependencies.VerifyContent(stamps, projectRoot, job.Token), job.Token);
                            if (Current()) auditStatus.Text = projectRoot == ProjectAssetReference.Root() ? audit.Summary : "Project changed; run the content audit again.";
                        }
                        catch (OperationCanceledException) { if (Current()) auditStatus.Text = "Content verification canceled."; }
                        catch (Exception error) { if (Current()) auditStatus.Text = "Content verification failed: " + error.Message; }
                        finally
                        {
                            auditJob = null;
                            if (Current()) verify.Text = "Verify baked input contents";
                        }
                    };
                }
                var missing = _controls.check(parent, "Use transparency for missing frames", Value("transparent_missing", false).AsBool());
                missing.Toggled += value => Set("transparent_missing", value);
                break;
            case "Image Source":
                string imagePath = Value("path", "").AsString();
                var path = _controls.line(parent, "Image path", imagePath);
                path.TextSubmitted += value => Set("path", value);
                if (imagePath.Length > 0 && !Godot.FileAccess.FileExists(imagePath))
                    Note("Source file missing.");
                if (workspace is CompositingWorkspace imageWorkspace)
                    imageWorkspace.AddSourceLaunchControl(parent, imagePath, CompositeEditableSource.Image);
                var chooseImage = new Button { Text = "Choose image…" };
                parent.AddChild(chooseImage);
                chooseImage.Pressed += () =>
                {
                    var property = ActorProperty.create("path", "Image source", imagePath);
                    property.options["extensions"] = CompositeWorkspaceFiles.RasterExtensions;
                    var picker = ActorProjectFilePicker.open(workspace, property, "Choose an image source", false);
                    picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(file =>
                    {
                        if (!GodotObject.IsInstanceValid(parent) || parent.IsQueuedForDeletion() ||
                            workspace.Get("document").AsGodotObject() != document ||
                            file.Length == 0 || file == ActorProjectFilePicker.EMPTY_RESOURCE) return;
                        Set("path", file);
                    }), (uint)GodotObject.ConnectFlags.OneShot);
                };
                Choice("Input color", CompositeInputColor.Property, CompositeInputColor.Labels, 0);
                var imageAlpha = _controls.check(parent, "Premultiplied alpha", Value("premultiplied", false).AsBool());
                imageAlpha.Toggled += value => Set("premultiplied", value);
                break;
            case CompositeWarpNodes.Tracked:
                Note("Connect the footage to Image. Optional Mask, Pass and Depth inputs use the same tracked mapping.");
                LayerField("Optional video layer for tracking and timing", CompositeLayer.Kind.Video);
                string trackedSource = Value("tracking_path", "").AsString();
                var trackPath = _controls.line(parent, "Planar tracking project", trackedSource);
                trackPath.TextSubmitted += value => Set("tracking_path", value.Trim());
                if (workspace is CompositingWorkspace warpWorkspace)
                    warpWorkspace.AddSourceLaunchControl(parent, trackedSource, CompositeEditableSource.Tracking);
                var chooseTrack = new Button { Text = "Choose planar track..." };
                parent.AddChild(chooseTrack);
                chooseTrack.Pressed += () =>
                {
                    using var descriptor = ActorProperty.create("tracking", "Planar tracking project", "");
                    descriptor.options["extensions"] = new[] { "tres", "res" };
                    descriptor.options["native_resource_types"] = new[] { nameof(MotionTrackingDocument) };
                    var picker = ActorProjectFilePicker.open(workspace, descriptor, "Choose planar tracking project", false);
                    picker.finished += selectedFile =>
                    {
                        if (selectedFile.Length == 0 || !GodotObject.IsInstanceValid(parent) || parent.IsQueuedForDeletion() ||
                            workspace.Get("document").As<Resource>() != document) return;
                        Set("tracking_path", selectedFile == ActorProjectFilePicker.EMPTY_RESOURCE ? "" : ProjectSettings.LocalizePath(selectedFile));
                    };
                };
                Number("Track time offset (s)", "source_offset", 0, -86400, 86400, .001);
                var stabilizeWarp = _controls.check(parent, "Stabilize instead of following", Value("stabilize", false).AsBool());
                stabilizeWarp.Toggled += value => Set("stabilize", value);
                if (stabilizeWarp.ButtonPressed)
                {
                    Choice("Motion model", CompositeStabilizationModel.Property, CompositeStabilizationModel.Labels, 0);
                    int motion = Value(CompositeStabilizationModel.Property, 0).AsInt32();
                    if (motion == CompositeStabilizationModel.Custom)
                    {
                        Number("Translation correction", "stabilize_translation_weight", 1, 0, 1, .01);
                        Number("Rotation correction", "stabilize_rotation_weight", 1, 0, 1, .01);
                        Number("Scale correction", "stabilize_scale_weight", 1, 0, 1, .01);
                    }
                    else if (motion == CompositeStabilizationModel.CameraPath)
                    {
                        Number("Reference depth (0 = rotation only)", "stabilize_reference_depth", 0, 0, 100000, .01);
                        Note("Use a solved camera with an undistorted lens. Set a positive smoothing window to stabilize motion.");
                    }
                    Number("Strength", "strength", 1, 0, 1, .01);
                    var lockWarp = _controls.check(parent, "Lock to reference", Value("stabilize_lock_reference", false).AsBool());
                    lockWarp.Toggled += value => Set("stabilize_lock_reference", value);
                    if (!lockWarp.ButtonPressed) Number("Smoothing (s)", "smoothing", 0, 0, 4, .01);
                    Number("Max correction (0 = unlimited)", "stabilize_max_correction", 0, 0, 2, .01);
                    Number("Zoom", "zoom", 1, 1, 8, .01);
                    var cropWarp = _controls.check(parent, "Crop to stable area", Value("auto_crop", false).AsBool());
                    cropWarp.Toggled += value => Set("auto_crop", value);
                    if (cropWarp.ButtonPressed)
                    {
                        var fixedCrop = _controls.check(parent, "Keep crop fixed across shot",
                            Value("stabilize_shot_crop", false).AsBool());
                        fixedCrop.Toggled += value => Set("stabilize_shot_crop", value);
                        Number("Max crop zoom (0 = unlimited)", "stabilize_crop_max_zoom", 0, 0, 8, .01);
                    }
                }
                break;
            case CompositeWarpNodes.Mesh:
                Note("Drag a control point in the Auto preview, or select it here for precise edits.");
                int warpPoint = Math.Clamp(workspace.GetMeta("composite_warp_point", 4).AsInt32(), 0, 8);
                var selector = new OptionButton { FitToLongestItem = false };
                foreach (string vertex in new[] { "Top left", "Top center", "Top right", "Middle left", "Center",
                             "Middle right", "Bottom left", "Bottom center", "Bottom right" })
                    selector.AddItem(vertex);
                selector.Select(warpPoint);
                parent.AddChild(selector);
                selector.ItemSelected += index =>
                {
                    workspace.SetMeta("composite_warp_point", (int)index);
                    workspace.CallDeferred("_refresh_inspector");
                };
                var initial = CompositeMeshWarp.Source(warpPoint);
                Number("Control point X", $"vertex_{warpPoint}_x", initial.X, -4, 5, .001);
                Number("Control point Y", $"vertex_{warpPoint}_y", initial.Y, -4, 5, .001);
                break;
            case CompositeWarpNodes.Reframe:
            case CompositeWarpNodes.CornerPin:
            case CompositeWarpNodes.UvMap:
                if (kind == CompositeWarpNodes.Reframe)
                {
                    Choice("Fit", "fit", ["Contain", "Cover", "Stretch", "Native scale"], 0);
                    Number("Zoom", "zoom", 1, .001, 100, .001);
                    Number("Offset X (px)", "offset_x", 0, -32768, 32768, .1);
                    Number("Offset Y (px)", "offset_y", 0, -32768, 32768, .1);
                    Number("Rotation (degrees)", "rotation", 0, -360, 360, .1);
                }
                else if (kind == CompositeWarpNodes.CornerPin)
                {
                    Note("Drag corners in the Auto preview or enter precise coordinates here.");
                    for (int corner = 0; corner < CompositeWarpNodes.Corners.Length; corner++)
                    {
                        string label = CompositeWarpNodes.Corners[corner];
                        var start = CompositeWarpNodes.UnitCorners[corner];
                        Number(label + " X", $"corner_{corner}_x", start.X, -4, 5, .001);
                        Number(label + " Y", $"corner_{corner}_y", start.Y, -4, 5, .001);
                    }
                }
                else
                {
                    Note("Choose Raw RGB data on the map source. Red and green store normalized coordinates, and alpha stores coverage.");
                    var flipV = _controls.check(parent, "Flip V", Value("flip_v", false).AsBool());
                    flipV.Toggled += value => Set("flip_v", value);
                }
                var clampEdges = _controls.check(parent, "Extend edge pixels", Value("clamp_edges", false).AsBool());
                clampEdges.Toggled += value => Set("clamp_edges", value);
                break;
            case CompositeLinkedGroup.Input:
            case CompositeLinkedGroup.Output:
                if (editable == null || graph == null) break;
                var portName = _controls.line(parent, "Port name", CompositeLinkedGroup.BoundaryName(editable));
                portName.TextSubmitted += value => Set(CompositeLinkedGroup.Caption, value.Trim());
                var signalType = new OptionButton { FitToLongestItem = false };
                foreach (string label in CompositeLinkedGroup.TypeLabels) signalType.AddItem(label);
                parent.AddChild(signalType);
                string currentType = CompositeLinkedGroup.BoundaryType(editable);
                int typeIndex = System.Array.IndexOf(CompositeLinkedGroup.Types, currentType);
                signalType.Select(typeIndex);
                signalType.ItemSelected += index =>
                {
                    if (index == typeIndex) return;
                    using var wires = graph.Get("connections").AsGodotArray();
                    bool connected = wires.Any(wire => wire.As<Resource>() is Resource edge &&
                        edge.Get(kind == CompositeLinkedGroup.Input ? "from_node" : "to_node").AsString() == editable.id);
                    if (connected)
                    {
                        signalType.Select(typeIndex);
                        workspace.Get("status").As<Label>().Text = "Disconnect this boundary port before changing its type.";
                    }
                    else Set(CompositeLinkedGroup.SignalType, CompositeLinkedGroup.Types[index]);
                };
                if (kind == CompositeLinkedGroup.Input && currentType == "image") LayerField("Preview with a layer", null);
                break;
            case CompositeLinkedGroup.Kind:
                if (workspace is CompositingWorkspace compositor && graph is CompositeGraph host && editable != null)
                    compositor.BuildLinkedGroupInspector(parent, host, editable, _controls);
                break;
            case "Layer Source":
                LayerField("Choose a source layer", null); break;
            case CompositeChannelNodes.Extract:
                Choice("Source channel", "source", CompositeChannelNodes.Sources, 0); break;
            case CompositeChannelNodes.Shuffle:
                Choice("Red output", "red", CompositeChannelNodes.Sources, 0);
                Choice("Green output", "green", CompositeChannelNodes.Sources, 1);
                Choice("Blue output", "blue", CompositeChannelNodes.Sources, 2);
                Choice("Alpha output", "alpha", CompositeChannelNodes.Sources, 3);
                break;
            case CompositeChannelNodes.Copy:
                Choice("Replace channel", "target", CompositeChannelNodes.Targets, 3); break;
            case CompositeChannelNodes.Arithmetic:
                Choice("Operation", "operation", CompositeChannelNodes.Operations, 0);
                if (Value("operation", 0).AsInt32() != 6)
                    Number("B when unconnected", "constant", 0, -10000, 10000, .01);
                break;
            case CompositeChannelNodes.Combine:
            case CompositeChannelNodes.Matte:
                break;
            case CompositePatternNodes.Gradient:
            case CompositePatternNodes.Checkerboard:
                ColorField("Color A", "color_a", new Color(.12f, .12f, .12f));
                ColorField("Color B", "color_b", new Color(.65f, .65f, .65f));
                if (kind == CompositePatternNodes.Gradient) Number("Angle (°)", "angle", 0, -360, 360, .1);
                else Number("Tile size (px)", "tile", 64, 1, 4096, 1, true);
                break;
            case CompositePatternNodes.Shape:
                Choice("Shape", "shape", ["Rectangle", "Ellipse"], 0);
                ColorField("Fill", "color", Colors.White);
                Number("Center X", "center_x", .5, -1, 2, .005);
                Number("Center Y", "center_y", .5, -1, 2, .005);
                Number("Width", "width", .5, .0001, 2, .005);
                Number("Height", "height", .5, .0001, 2, .005);
                Number("Feather (px)", "feather", 0, 0, 256, .5);
                break;
            case "Solid Color": ColorField("Color", "color", Colors.White); break;
            case "Color Grade":
                if (workspace is CompositingWorkspace gradeWorkspace) gradeWorkspace.AddGradePresetControls(parent, node);
                Number("Exposure", "exposure", 0, -16, 16, .05); Number("Brightness", "brightness", 0, -2, 2, .01);
                Number("Contrast", "contrast", 1, 0, 4, .01); Number("Saturation", "saturation", 1, 0, 4, .01);
                Number("Contrast pivot", "contrast_pivot", .18, 0, 1, .01);
                Number("Hue rotation (°)", "hue_rotation", 0, -180, 180, 1);
                Number("Vibrance", "vibrance", 0, -1, 1, .01);
                Number("Temperature", "temperature", 0, -1, 1, .01);
                Number("Tint", "tint", 0, -1, 1, .01);
                Number("Gamma", "gamma", 1, .1, 5, .01);
                Number("Luminance offset", "luminance", 0, -2, 2, .01);
                ColorField("Neutral reference", "white_reference", Colors.White);
                Number("White balance mix", "white_amount", 1, 0, 1, .01);
                CompositeGradeRange.Controls(parent, Value, (key, value) => Set(key, value),
                    (label, key, fallback, minimum, maximum, step) => Number(label, key, fallback, minimum, maximum, step));
                CompositeToneGrade.Controls(parent, workspace,
                    (group, label, key, fallback, min, max, step) => Number(label, key, fallback, min, max, step, targetParent: group),
                    (group, label, key, fallback) => ColorField(label, key, fallback, group, wheel: true));
                _controls.curves(parent, node, workspace); break;
            case "Color Match":
                Number("Match strength", "strength", 1, 0, 1, .01);
                Number("Tone matching", "tone_strength", 1, 0, 1, .01);
                Number("Color matching", "color_strength", 1, 0, 1, .01);
                var contrastMatch = _controls.check(parent, "Match contrast", Value("match_contrast", true).AsBool());
                contrastMatch.Toggled += value => Set("match_contrast", value);
                break;
            case "Color LUT":
                var enabled = _controls.check(parent, "Enable LUT", Value("enabled", true).AsBool());
                enabled.Toggled += active => Set("enabled", active);
                bool primaryLut = LutFile("Primary", "lut");
                bool secondaryLut = LutFile("Secondary", "lut_b");
                var colorSpace = new OptionButton();
                colorSpace.AddItem("sRGB LUT");
                colorSpace.AddItem("Scene-linear LUT");
                colorSpace.Select(Value("srgb", true).AsBool() ? 0 : 1);
                colorSpace.ItemSelected += selectedMode => Set("srgb", selectedMode == 0);
                parent.AddChild(colorSpace);
                Number("Strength", "strength", 1, 0, 1, .01);
                if (primaryLut && secondaryLut) Number("Blend toward secondary", "lut_mix", .5, 0, 1, .01);
                break;
            case "Merge":
                var modes = new OptionButton(); foreach (string name in new[] { "Over", "Under", "In", "Out", "Atop", "Add", "Subtract", "Multiply", "Screen", "Difference", "Minimum", "Maximum", "Crossfade" }) modes.AddItem(name);
                modes.Select(Math.Clamp(Value("mode", 0).AsInt32(), 0, modes.ItemCount - 1));
                parent.AddChild(modes); modes.ItemSelected += value => Set("mode", (int)value);
                Number(modes.Selected == (int)CompositeLayer.Blend.Crossfade ? "Mix" : "Opacity", "opacity", 1, 0, 1, .01); break;
            case "Blur": Number("Radius", "radius", 2, 0, 32, 1, true); break;
            case "Glow":
                Number("Threshold", "threshold", 1, 0, 16, .01);
                Number("Soft knee", "knee", .25, .001, 4, .01);
                Number("Radius", "radius", 8, 1, 32, 1, true);
                Number("Strength", "strength", .5, 0, 4, .01);
                break;
            case "Grain":
                Number("Strength", "strength", .08, 0, 1, .01);
                Number("Size (px)", "size", 1, 1, 12, 1, true);
                Number("Color variation", "chroma", 0, 0, 1, .01);
                Number("Temporal variation", "temporal_variation", 1, 0, 1, .01);
                Number("Seed", "seed", 0, -1000000, 1000000, 1, true);
                var animateGrain = _controls.check(parent, "Animate grain", Value("animate", true).AsBool());
                animateGrain.Toggled += value => Set("animate", value);
                break;
            case "Vignette":
                Number("Strength", "strength", .4, 0, 1, .01);
                Number("Radius", "radius", .55, 0, 2, .01);
                Number("Feather", "feather", .55, .001, 2, .01);
                Number("Roundness", "roundness", 0, 0, 1, .01);
                Number("Center X", "center_x", .5, 0, 1, .01);
                Number("Center Y", "center_y", .5, 0, 1, .01);
                break;
            case "Chromatic Aberration":
                Number("RGB separation (px)", "shift", 1.5, -30, 30, .1);
                Number("Center X", "center_x", .5, 0, 1, .01);
                Number("Center Y", "center_y", .5, 0, 1, .01);
                break;
            case "Light Wrap":
                Number("Edge radius", "radius", 5, 1, 32, 1, true);
                Number("Strength", "strength", .5, 0, 1, .01);
                Number("Background influence", "background_influence", 1, 0, 1, .01);
                ColorField("Light tint", "tint", Colors.White);
                var addWrapLight = _controls.check(parent, "Add light", Value("add_light", false).AsBool());
                addWrapLight.TooltipText = "Add scattered light instead of blending the edge toward its color.";
                addWrapLight.Toggled += value => Set("add_light", value);
                break;
            case "Motion Blur":
                int blurMode = Value("blur_mode", 0).AsInt32();
                bool ShutterWired(string port) => graph is CompositeGraph motionGraph &&
                    motionGraph.connections.OfType<CompositeGraphConnection>().Any(edge =>
                        edge.to_node == selected && edge.to_port == port);
                bool sourceShutter = Value(CompositeCgiShot.SourceShutter, false).AsBool();
                if (sourceShutter) Note("Calibrated shot shutter. Adjust the shared exposure, center and sample nodes for synchronized virtual passes.");
                else Choice("Blur type", "blur_mode", ["Auto", "Directional", "Sample subframes", "Motion vectors"], 0);
                var preserveMotion = _controls.check(parent, "Preserve filmed motion blur", Value("preserve_source_motion", false).AsBool());
                preserveMotion.TooltipText = "Pass video footage through as filmed. For a composite, put Motion Blur on the CGI branch before merging.";
                preserveMotion.Toggled += value => Set("preserve_source_motion", value);
                if (blurMode == 1)
                {
                    Number("Direction (degrees)", "direction_angle", 0, -360, 360, .1);
                    Number("Length (px)", "direction_length", 12, 0, 512, .1);
                }
                else
                {
                    if (ShutterWired("exposure_seconds")) Note("Exposure duration is driven by a connected scalar.");
                    else if (sourceShutter) Number("Source exposure (s)", "exposure_seconds", 0, 0, 1, .0001);
                    else
                    {
                        Choice("Exposure units", "exposure_mode", ["Shutter angle", "Seconds"], 0);
                        if (Value("exposure_mode", 0).AsInt32() == 1)
                            Number("Exposure (s)", "exposure_seconds", .02083333, 0, 1, .0001);
                        else Number("Shutter angle (°)", "shutter", 180, 0, 360, 1);
                    }
                    Number("Blur strength", "blur_strength", 1, 0, 1, .01);
                    if (blurMode != 3)
                    {
                        if (!ShutterWired("shutter_center"))
                            Number("Subframe shutter center", "shutter_center", 0, -.5, .5, .01);
                        LayerField(sourceShutter ? "Original footage timing layer" : "Optional video layer for shot cuts", CompositeLayer.Kind.Video);
                    }
                    else Note("Connect a signed scene motion pass to the Motion input.");
                }
                if (!ShutterWired("samples"))
                    Number("Samples", "samples", 4, 2, blurMode == 1 ? 16 : 8, 1, true);
                break;
            case "Temporal Denoise":
                LayerField("Use graph source for shot cuts", CompositeLayer.Kind.Video);
                Number("Neighbor frames", "radius", 2, 1, 3, 1, true);
                Choice("Neighbor direction", "temporal_direction", new[] { "Past and future", "Past only", "Future only" }, 0);
                Number("Distance falloff", "temporal_decay", 1, 0, 4, .05);
                Number("Strength", "strength", .75, 0, 1, .01);
                Number("Motion tolerance", "motion", .15, .001, 1, .01);
                Number("Minimum frame agreement", "min_agreement", 0, 0, 1, .01);
                Number("Edge protection", "edge_protection", 0, 0, 1, .01);
                Number("Cut threshold", "cut", .22, .001, 1, .01);
                var invertTemporalDenoiseMask=_controls.check(parent,"Protect masked area",Value("invert_mask",false).AsBool());
                invertTemporalDenoiseMask.Toggled+=enabled=>Set("invert_mask",enabled);
                var compensate = new OptionButton();
                foreach (string alignment in new[] { "No motion compensation", "Linked planar tracking", "Automatic camera motion", "Dense local motion" })
                    compensate.AddItem(alignment);
                compensate.Select(Math.Clamp(Value("align_mode", Value("align", false).AsBool() ? 1 : 0).AsInt32(), 0, 3));
                parent.AddChild(compensate);
                compensate.ItemSelected += mode => Set("align_mode", (int)mode);
                if (compensate.Selected >= 2)
                {
                    Number("Motion search", "align_search", 20, 4, 48, 1, true);
                    if (compensate.Selected == 2) Number("Local motion correction", "local_motion", 0, 0, 1, .05);
                    else
                    {
                        Note("Bidirectional local correspondences reject uncertain or occluded areas; slower than camera alignment.");
                        LocalFlowOptions();
                    }
                }
                break;
            case "Frame Blend":
                LayerField("Use graph source for shot cuts", CompositeLayer.Kind.Video);
                Number("Frame offset", "offset", -1, -24, 24, 1, true);
                Number("Blend", "strength", .5, 0, 1, .01);
                Number("Cut threshold (0 = off)", "cut_threshold", 0, 0, 1, .01);
                break;
            case "Temporal Smooth":
                LayerField("Use graph source for shot cuts", CompositeLayer.Kind.Video);
                Choice("Sample frames", "temporal_direction", ["Both directions", "Earlier only", "Later only"], 0);
                Number("Frame radius", "radius", 3, 1, 6, 1, true);
                Number("Strength", "strength", .5, 0, 1, .01);
                Number("Distance falloff", "temporal_falloff", 1, 0, 8, .05);
                Number("Cut threshold (0 = off)", "cut_threshold", 0, 0, 1, .01);
                Number("Motion rejection (0 = off)", "motion_threshold", 0, 0, 1, .01);
                Number("Motion rejection softness", "motion_softness", 0, 0, 1, .01);
                var smoothAlign = _controls.check(parent, "Automatic motion alignment", Value("auto_align", false).AsBool());
                smoothAlign.Toggled += enabled => Set("auto_align", enabled);
                if (smoothAlign.ButtonPressed)
                {
                    Number("Motion search", "align_search", 20, 4, 48, 1, true);
                    var denseSmooth = _controls.check(parent, "Dense local motion", Value("dense_motion", false).AsBool());
                    denseSmooth.Toggled += enabled => Set("dense_motion", enabled);
                    if (denseSmooth.ButtonPressed) LocalFlowOptions();
                }
                break;
            case "Echo Trails":
                LayerField("Use graph source for shot cuts", CompositeLayer.Kind.Video);
                Number("Echo count", "radius", 3, 1, 6, 1, true);
                Number("Frame spacing", "spacing", 2, 1, 24, 1, true);
                Number("Strength", "strength", .5, 0, 1, .01);
                Number("Decay", "decay", .6, 0, 1, .01);
                Number("Cut threshold (0 = off)", "cut_threshold", 0, 0, 1, .01);
                break;
            case "Frame Difference":
                LayerField("Use graph source for shot cuts", CompositeLayer.Kind.Video);
                Number("Frame offset", "offset", -1, -24, 24, 1, true);
                Number("Difference gain", "gain", 1, 0, 16, .05);
                break;
            case "Deflicker":
                Number("Neighbor frames", "radius", 2, 1, 3, 1, true);
                Choice("Neighbor direction", "temporal_direction", new[] { "Past and future", "Past only", "Future only" }, 0);
                Number("Exposure correction", "strength", 1, 0, 1, .01);
                Number("Color correction", "color_strength", 0, 0, 1, .01);
                Number("Maximum change (stops)", "max_stops", .85, .05, 3, .05);
                Number("Minimum correction (stops)", "min_stops", 0, 0, .25, .005);
                Number("Cut sensitivity", "cut_sensitivity", .22, .02, 1, .01);
                Note("Reference Mask samples a stable surface. Mask limits the correction. Protect keeps intentional lighting unchanged.");
                break;
            case "Deblock":
                int blockSize = Math.Clamp(Value("block_size", 8).AsInt32(), 4, 64);
                Number("Strength", "strength", .8, 0, 1, .01);
                Number("Edge threshold", "edge_threshold", .07, .001, 1, .005);
                Number("Detail preservation", "detail", .7, 0, 1, .01);
                Number("Ringing reduction", "dering", 0, 0, 1, .01);
                Number("Chroma smoothing", "chroma", 0, 0, 1, .01);
                Number("Gradient debanding", "deband", 0, 0, 1, .01);
                Number("Deband radius (px)", "deband_radius", 5, 1, 12, 1, true);
                Number("Block size (px)", "block_size", 8, 4, 64, 1, true);
                Number("Grid offset X (px)", "offset_x", 0, 0, blockSize - 1, 1, true);
                Number("Grid offset Y (px)", "offset_y", 0, 0, blockSize - 1, 1, true);
                break;
            case "Spatial Denoise":
                Number("Strength", "strength", 1, 0, 1, .01);
                Number("Radius (px)", "radius", 2, 1, 6, 1, true);
                Number("Luminance smoothing", "luma_strength", .65, 0, 1, .01);
                Number("Chroma smoothing", "chroma_strength", .85, 0, 1, .01);
                Number("Edge threshold", "edge_threshold", .09, .005, .5, .005);
                Number("Detail preservation", "detail", 0, 0, 1, .01);
                var invertSpatialDenoiseMask=_controls.check(parent,"Protect masked area",Value("invert_mask",false).AsBool());
                invertSpatialDenoiseMask.Toggled+=enabled=>Set("invert_mask",enabled);
                break;
            case "Frame Repair":
                var repairMode = new OptionButton();
                foreach (string labelMode in new[] { "Keep source", "Nearest anchor", "Blend anchors", "Motion-aligned blend",
                    "Mark missing (transparent)", "Manual image replacement", "Previous anchor", "Next anchor" })
                    repairMode.AddItem(labelMode);
                parent.AddChild(repairMode);
                repairMode.Select(Math.Clamp(Value("mode", 0).AsInt32(), 0, repairMode.ItemCount - 1));
                repairMode.ItemSelected += mode => Set("mode", (int)mode);
                double repairFps = Math.Max(1, document.Get("frame_rate").AsDouble());
                double repairDuration = Math.Max(0, document.Get("duration").AsDouble());
                Number("First affected time (s)", "repair_start", 0, 0, repairDuration, .001);
                Number("Last affected time (s)", "repair_end", Value("repair_start", 0.0).AsDouble(),
                    0, repairDuration, .001);
                var usePlayhead = new Button { Text = "Repair frame at playhead" };
                parent.AddChild(usePlayhead);
                usePlayhead.Pressed += () =>
                {
                    var before = CompositeWorkspaceHistory.Capture(document);
                    using var options = node.Get("settings").AsGodotDictionary();
                    double playhead = Math.Clamp(Math.Round(Time() * repairFps) / repairFps, 0, repairDuration);
                    options["repair_start"] = playhead;
                    options["repair_end"] = playhead;
                    if (repairMode.Selected == 0) options["mode"] = 1;
                    node.Set("settings", options);
                    workspace.Call("_commit", "Set frame repair range", before);
                };
                if (repairMode.Selected is 1 or 2 or 3 or 6 or 7)
                {
                    Number("Previous anchor distance (frames)", "before_offset", 1, 1, 120, 1, true);
                    Number("Next anchor distance (frames)", "after_offset", 1, 1, 120, 1, true);
                }
                if (repairMode.Selected is 2 or 3)
                {
                    Number("Cut threshold", "cut_threshold", .17, .03, .35, .005);
                    Number("Anchor blend", "blend_strength", 1, 0, 1, .01);
                    Number("Occlusion sensitivity (0 = off)", "occlusion_threshold", 0, 0, 1, .01);
                    Note("When the anchors disagree, favor the nearer observation to reduce ghosting.");
                }
                if (repairMode.Selected == 3)
                {
                    Number("Motion search radius", "motion_search", 24, 4, 48, 1, true);
                    var denseRepair = _controls.check(parent, "Dense local motion (bidirectional)", Value("dense_repair_motion", false).AsBool());
                    denseRepair.Toggled += enabled => Set("dense_repair_motion", enabled);
                    if (denseRepair.ButtonPressed)
                    {
                        Note("Independent motion regions are checked in both directions. Uncertain areas use the nearest original anchor and appear bright in the uncertainty output.");
                        var nativeDetail = _controls.check(parent, "Native-resolution subpixel detail", Value("native_flow_detail", false).AsBool());
                        nativeDetail.TooltipText = "Detailed rendering refines reliable local correspondences at native output resolution. Slower than the proxy; skipped in Draft or above the bounded 8-megapixel raster.";
                        nativeDetail.Toggled += enabled => Set("native_flow_detail", enabled);
                        LocalFlowOptions();
                    }
                    else Number("Local motion refinement", "local_motion", 0, 0, 1, .01);
                }
                if (repairMode.Selected == 5) Note("Connect the image to use in the replacement input.");
                break;
            case "Sharpen":
                Number("Strength", "strength", .5, 0, 3, .01);
                Number("Radius (px)", "radius", 2, 1, 12, 1, true);
                Number("Detail threshold", "threshold", .005, 0, .25, .001);
                Number("Halo suppression", "halo", .8, 0, 1, .01);
                var directionalSharpen = _controls.check(parent, "Directional", Value("directional", false).AsBool());
                directionalSharpen.Toggled += value => Set("directional", value);
                if (directionalSharpen.ButtonPressed) Number("Motion direction (°)", "angle", 0, -180, 180, 1);
                var deconvolution = _controls.check(parent, "Approximate deconvolution", Value("deconvolution", false).AsBool());
                deconvolution.Toggled += value => Set("deconvolution", value);
                if (deconvolution.ButtonPressed)
                {
                    Number("Refinement passes", "deconvolution_passes", 2, 1, 5, 1, true);
                    Note("Use for mild blur. Fine detail lost in the source can only be estimated.");
                }
                break;
            case "Stuck Pixels":
                Number("Strength", "strength", 1, 0, 1, .01);
                Number("Contrast threshold", "threshold", .28, .02, 1, .01);
                Number("Stability tolerance", "stability", .035, .002, .15, .001);
                Number("Neighbor distance (frames)", "distance", 2, 1, 12, 1, true);
                var markDefects = _controls.check(parent, "Show candidates", Value("highlight", false).AsBool());
                markDefects.Toggled += enabled => Set("highlight", enabled);
                Note("Use Patch Repair with an animated matte for dust, scratches or larger defects.");
                break;
            case "Rolling Shutter":
                Choice("Operation", "readout_operation", ["Correct footage", "Match CGI to footage"], 0);
                LayerField("Choose the tracked video", CompositeLayer.Kind.Video);
                Note("Place before transforms and effects. Link the original video's tracking project on its layer.");
                var readout = _controls.check(parent, "Enable correction", Value("enabled", true).AsBool());
                readout.Toggled += value => Set("enabled", value);
                Choice("Readout motion", "readout_motion_model", ["Planar track", "3D camera path"], 0);
                if (Value("readout_motion_model", 0).AsInt32() == 1)
                {
                    Number("Reference depth (0 = rotation only)", "readout_reference_depth", 0, 0, 100000, .01);
                    Note("Camera-based correction requires an undistorted lens and estimates translation at one depth.");
                }
                Number("Correction strength", "readout_strength", 1, 0, 1, .01);
                var direction = new OptionButton();
                foreach (string scanDirection in new[] { "Top to bottom", "Bottom to top", "Left to right", "Right to left" })
                    direction.AddItem(scanDirection);
                parent.AddChild(direction);
                direction.Select(Math.Clamp(Value("readout_direction", 0).AsInt32(), 0, 3));
                direction.ItemSelected += value => Set("readout_direction", (int)value);
                Number("Readout time (ms)", "readout_ms", 15, 0, 250, .1);
                Number("Readout samples", "readout_quality", 16, 4, 64, 1, true);
                break;
            case "Lens Correction":
                string calibrationPath = Value("tracking_path", "").AsString();
                var calibration = _controls.line(parent, "Camera calibration path", calibrationPath);
                calibration.TextSubmitted += value => Set("tracking_path", value);
                if (workspace is CompositingWorkspace calibrationWorkspace)
                    calibrationWorkspace.AddSourceLaunchControl(parent, calibrationPath, CompositeEditableSource.Tracking);
                var chooseCalibration = new Button { Text = "Choose camera calibration…" };
                parent.AddChild(chooseCalibration);
                chooseCalibration.Pressed += () =>
                {
                    using var property = ActorProperty.create("calibration", "Camera calibration", "");
                    property.options["extensions"] = new[] { "tres", "res" };
                    property.options["native_resource_types"] = new[] { nameof(KiwiCameraCalibrationPreset), nameof(MotionTrackingDocument) };
                    var picker = ActorProjectFilePicker.open(workspace, property, "Choose camera calibration", false);
                    picker.finished += path =>
                    {
                        if (path.Length == 0 || !GodotObject.IsInstanceValid(workspace) ||
                            workspace.Get("document").As<Resource>() != document || graph == null) return;
                        using var validation = new CompositeGraph();
                        if (validation.node_resource(graph, selected) != node) return;
                        Set("tracking_path", path == ActorProjectFilePicker.EMPTY_RESOURCE ? "" : path);
                    };
                };
                var addLens = _controls.check(parent, "Add distortion", Value("add_distortion", false).AsBool());
                addLens.Toggled += value => Set("add_distortion", value);
                if (calibrationPath.Length == 0)
                {
                    LayerField("Use calibration from footage", CompositeLayer.Kind.Video);
                    if (Value("layer_id", "").AsString().Length > 0) break;
                    Choice("Lens projection", "lens_projection", ["Rectilinear", "Fisheye"], 0);
                    Number("Field of view (°)", "fov", 50, 5, 170, .1);
                    Number("Lens center X", "principal_x", .5, 0, 1, .001);
                    Number("Lens center Y", "principal_y", .5, 0, 1, .001);
                    Number("Radial K1", "k1", 0, -1, 1, .001);
                    Number("Radial K2", "k2", 0, -1, 1, .001);
                    if (Value("lens_projection", 0).AsInt32() == 0)
                    {
                        Number("Tangential P1", "p1", 0, -.15, .15, .001);
                        Number("Tangential P2", "p2", 0, -.15, .15, .001);
                    }
                }
                break;
            case "Mask":
                BooleanField("Fit mask to image", "fit_mask", false);
                var replaceAlpha = _controls.check(parent, "Replace alpha", Value("replace_alpha", false).AsBool());
                replaceAlpha.TooltipText = "Apply the new matte directly while retaining the image's color.";
                replaceAlpha.Toggled += enabled => Set("replace_alpha", enabled);
                var cleanEdge = _controls.check(parent, "Remove background tint at edges", Value("edge_cleanup", false).AsBool());
                cleanEdge.TooltipText = "Use the original background color to correct partially covered pixels.";
                cleanEdge.Toggled += enabled => Set("edge_cleanup", enabled);
                if (cleanEdge.ButtonPressed)
                {
                    ColorField("Original background color", "edge_background", Colors.Black);
                    Number("Edge cleanup strength", "edge_cleanup_strength", 1, 0, 1, .01);
                }
                break;
            case CompositeMatteNodes.Combine:
                Choice("Combine", "operation", CompositeMatteNodes.Operations, 0);
                Number("Mix", "mix", 1, 0, 1, .01);
                var invertMatteA = _controls.check(parent, "Invert matte A", Value("invert_a", false).AsBool());
                invertMatteA.Toggled += enabled => Set("invert_a", enabled);
                var invertMatteB = _controls.check(parent, "Invert matte B", Value("invert_b", false).AsBool());
                invertMatteB.Toggled += enabled => Set("invert_b", enabled);
                break;
            case CompositeMatteNodes.Refine:
                Choice("Refine", "operation", CompositeMatteNodes.Refinements, 0);
                int refineMode = Value("operation", 0).AsInt32();
                if (refineMode is >= 1 and <= 3)
                {
                    Number("Radius (px)", "radius", 4, 0, 128, 1, true);
                    if (refineMode == 1)
                        Number("Feather smoothing passes", "feather_passes", 1, 1, 3, 1, true);
                    var preserveEdges = _controls.check(parent, "Preserve frame edges", Value("preserve_edges", false).AsBool());
                    preserveEdges.TooltipText = "Do not fade or contract the matte solely because it touches the image boundary.";
                    preserveEdges.Toggled += enabled => Set("preserve_edges", enabled);
                }
                else if (refineMode is 4 or 5 or 6)
                {
                    Number("Lower bound", "black", 0, 0, 1, .005);
                    Number("Upper bound", "white", 1, 0, 1, .005);
                    if (refineMode is 5 or 6) Number("Midtone gamma", "gamma", 1, .05, 20, .01);
                }
                else if (refineMode == 7)
                {
                    Number("Edge contrast", "edge_contrast", 1, .05, 20, .05);
                    Number("Edge center", "edge_center", .5, .005, .995, .005);
                }
                else if (refineMode == 8)
                {
                    Number("Passes", "speckle_passes", 1, 1, 5, 1, true);
                    Number("Strength", "speckle_strength", 1, 0, 1, .01);
                    Number("Difference threshold", "speckle_threshold", 0, 0, 1, .005);
                }
                break;
            case CompositeMatteNodes.Transform:
                Number("Offset X (px)", "offset_x", 0, -32768, 32768, .1);
                Number("Offset Y (px)", "offset_y", 0, -32768, 32768, .1);
                Number("Scale X", "scale_x", 1, -100, 100, .01);
                Number("Scale Y", "scale_y", 1, -100, 100, .01);
                Number("Rotation (degrees)", "rotation", 0, -360, 360, .1);
                Number("Pivot X (frame fraction)", "pivot_x", .5, -10, 10, .01);
                Number("Pivot Y (frame fraction)", "pivot_y", .5, -10, 10, .01);
                Choice("Sampling", "sampling", new[] { "Bilinear", "Nearest" }, 0);
                var extendMatteEdges = _controls.check(parent, "Extend frame edges", Value("extend_edges", false).AsBool());
                extendMatteEdges.TooltipText = "Extend the nearest edge coverage outside the source frame.";
                extendMatteEdges.Toggled += enabled => Set("extend_edges", enabled);
                break;
            case CompositingEvaluator.FrameDelayNode:
                Number("Delay (frames)", "frames", 1, 1, 2400, 1, true);
                var preroll = _controls.check(parent, "Transparent before first sample", Value("transparent_preroll", true).AsBool());
                preroll.Toggled += enabled => Set("transparent_preroll", enabled);
                break;
            case CompositingEvaluator.RetimeNode:
                int timingMode = Value("mode", 0).AsInt32();
                Choice("Timing", "mode", ["Offset", "Speed / remap", "Freeze time", "Select frame", "Loop", "Ping-pong"], 0);
                if (timingMode == 0) Number("Source offset (s)", "offset", 0, -86400, 86400, .001);
                if (timingMode is 1 or 4 or 5)
                {
                    Number("Timeline anchor (s)", "anchor", 0, -86400, 86400, .001);
                    Number("Speed", "speed", 1, -100, 100, .001);
                }
                if (timingMode is 1 or 2 or 4 or 5) Number("Source time (s)", "source_time", 0, 0, 86400, .001);
                if (timingMode == 3) Number("Composition frame", "frame", 0, 0, int.MaxValue, 1, true);
                if (timingMode is 4 or 5)
                {
                    Number("Loop start (s)", "range_start", 0, 0, 86400, .001);
                    Number("Loop end (s)", "range_end", 1, 0, 86400, .001);
                }
                else
                {
                    var transparentOutside = _controls.check(parent, "Transparent outside the composition",
                        Value("transparent_outside", false).AsBool());
                    transparentOutside.Toggled += value => Set("transparent_outside", value);
                }
                break;
            case "Alpha Extract":
                Choice("Coverage from", "channel", CompositeMatteNodes.Channels, 0);
                var matchAlphaInput = _controls.check(parent, "Match input size", Value("match_input", false).AsBool());
                matchAlphaInput.Toggled += enabled => Set("match_input", enabled);
                break;
            case "Temporal Matte":
                LayerField("Use automatic shot bounds", CompositeLayer.Kind.Video);
                Number("Strength", "strength", .65, 0, 1, .01);
                Number("Neighbor frames", "radius", 2, 1, 3, 1, true);
                Choice("Neighbor direction", "temporal_direction", new[] { "Past and future", "Past only", "Future only" }, 0);
                Number("Distance falloff", "temporal_decay", 1, 0, 4, .05);
                Number("Edge tolerance", "tolerance", .4, .02, 1, .01);
                Number("Cut threshold", "cut", .22, .03, .7, .01);
                Number("Motion search", "motion_search", 20, 4, 48, 1, true);
                var holdMatteCore = _controls.check(parent, "Protect solid areas", Value("hold_core", true).AsBool());
                holdMatteCore.Toggled += enabled => Set("hold_core", enabled);
                var hardMatteEdges = _controls.check(parent, "Stabilize hard edges", Value("stabilize_hard_edges", false).AsBool());
                hardMatteEdges.Toggled += enabled => Set("stabilize_hard_edges", enabled);
                var denseMatte = _controls.check(parent, "Dense local guide motion", Value("dense_motion", false).AsBool());
                denseMatte.Toggled += enabled => Set("dense_motion", enabled);
                if (denseMatte.ButtonPressed) LocalFlowOptions();
                Note("Connect original footage to Guide. Dense local motion follows separate moving regions and rejects uncertain correspondences. A key's Mask output retains source framing.");
                break;
            case "Roto Matte":
                Choice("Matte source", CompositingEvaluator.RotoMatteSource, ["Mask layer", "Tracked plane", "Tracked object"], 0);
                int matteSourceKind = Value(CompositingEvaluator.RotoMatteSource, 0).AsInt32();
                if (matteSourceKind == 0) LayerField("Choose a mask layer", CompositeLayer.Kind.Mask);
                else
                {
                    LayerField("Choose the tracked video", CompositeLayer.Kind.Video);
                    Number("Edge feather", "region_feather", .005, 0, .25, .001);
                }
                var sourceMatte = _controls.check(parent, "Source-space output", Value(CompositingEvaluator.RawRotoPort, false).AsBool());
                sourceMatte.TooltipText = "Output the normalized roto before framing. Connect it to a warp's Mask input to move it with the image.";
                sourceMatte.Toggled += enabled => Set(CompositingEvaluator.RawRotoPort, enabled);
                break;
            case "Clean Plate":
                Note("Connect a foreground matte to Protect to keep it above the repair.");
                if (graph != null && workspace is CompositingWorkspace plateRepair) plateRepair.AddRepairMaskEdit(parent, graph, node);
                LayerField("Choose a reference video", CompositeLayer.Kind.Video);
                Number("Reference time (s)", "source_time", 0, 0, 86400, .001);
                var samples = new OptionButton { TooltipText = "Use a range where the background appears in most sampled frames." };
                samples.AddItem("Single reference", 1);
                foreach (int count in new[] { 3, 5, 7 }) samples.AddItem(count + " reference samples", count);
                samples.Select(Math.Max(0, samples.GetItemIndex(Value("reference_count", 1).AsInt32())));
                parent.AddChild(samples);
                samples.ItemSelected += index => Set("reference_count", samples.GetItemId((int)index));
                if (samples.GetSelectedId() >= 3)
                {
                    Number("Reference range end (s)", "reference_end", 1, 0, 86400, .001);
                    Number("Reference agreement (0 = off)", "reference_agreement", .15, 0, 1, .01);
                    var reject = _controls.check(parent, "Reject covered reference pixels", Value("reject_reference_matte", false).AsBool());
                    reject.TooltipText = "Use the animated removal matte at each reference frame to exclude the moving object.";
                    reject.Toggled += value => Set("reject_reference_matte", value);
                }
                Number("Strength", "strength", 1, 0, 1, .01);
                var align = _controls.check(parent, "Align with tracking", Value("align", false).AsBool());
                align.Toggled += value => Set("align", value);
                if (align.ButtonPressed)
                {
                    Choice("Alignment model", "patch_alignment_model", ["Planar track", "3D camera at reference depth", "3D camera with background depth"], 0);
                    if (Value("patch_alignment_model", 0).AsInt32() == 1)
                        Number("Reference depth (0 = rotation only)", "patch_alignment_depth", 0, 0, 100000, .01);
                    if (Value("patch_alignment_model", 0).AsInt32() == 2)
                    {
                        Note("Connect background depth aligned to the image. Optional Reference Depth rejects hidden or conflicting surfaces. Use camera-space meters and an undistorted camera solve.");
                        Number("Reference depth tolerance (m)", "patch_depth_tolerance", .04, 0, 100, .001);
                    }
                }
                var placePatch = _controls.check(parent, "Transform reference patch", Value("transform_reference_patch", false).AsBool());
                placePatch.Toggled += value => Set("transform_reference_patch", value);
                if (placePatch.ButtonPressed)
                {
                    Number("Reference offset X", "patch_x", 0, -2, 2, .001);
                    Number("Reference offset Y", "patch_y", 0, -2, 2, .001);
                    Number("Reference scale X", "patch_scale_x", 1, .01, 20, .01);
                    Number("Reference scale Y", "patch_scale_y", 1, .01, 20, .01);
                    Number("Reference rotation (°)", "patch_rotation", 0, -360, 360, .1);
                }
                Number("Match color near the edge", "patch_color_match", 0, 0, 1, .01);
                Number("Patch feather (px)", "patch_feather", 0, 0, 64, 1, true);
                Choice("Patch blend", "patch_blend", ["Over", "Crossfade", "Add", "Multiply", "Screen"], 0);
                RepairRange();
                break;
            case "Patch Repair":
                Note("Connect a foreground matte to Protect to keep it above the repair.");
                if (graph != null && workspace is CompositingWorkspace patchRepair) patchRepair.AddRepairMaskEdit(parent, graph, node);
                var patchMode = new OptionButton();
                patchMode.AddItem("Inpaint");
                patchMode.AddItem("Clone nearby pixels");
                patchMode.AddItem("Local ONNX inpainting");
                patchMode.Select(Math.Clamp(Value("mode", 0).AsInt32(), 0, 2));
                parent.AddChild(patchMode);
                patchMode.ItemSelected += mode => Set("mode", (int)mode);
                if (patchMode.Selected == 0)
                {
                    Choice("Fill method", "inpaint_method", ["Diffusion", "Edge-aware diffusion"], 0);
                    Number("Inpaint radius (px)", "inpaint_radius", 1, 1, 8, 1, true);
                    Number("Smooth passes", "passes", 12, 1, 48, 1, true);
                    if (Value("inpaint_method", 0).AsInt32() == 1)
                        Number("Edge preservation", "inpaint_edge_preservation", .6, 0, 1, .01);
                }
                else if (patchMode.Selected == 1)
                {
                    Note("Offsets are fractions of the frame. Positive X samples to the right and positive Y samples below.");
                    Number("Clone offset X", "clone_x", .1, -1, 1, .001);
                    Number("Clone offset Y", "clone_y", 0, -1, 1, .001);
                }
                else
                {
                    string modelPath = Value(CompositingEvaluator.LocalInpaintPath, "").AsString();
                    var chooseModel = new Button { Text = modelPath.Length == 0 ? "Choose local ONNX model…" : modelPath.GetFile(), TooltipText = modelPath };
                    parent.AddChild(chooseModel);
                    chooseModel.Pressed += () =>
                    {
                        var picker = new FileDialog
                        {
                            Title = "Choose an installed inpainting model", Access = FileDialog.AccessEnum.Filesystem,
                            FileMode = FileDialog.FileModeEnum.OpenFile
                        };
                        workspace.AddChild(picker);
                        picker.AddFilter("*.onnx", "Local inpainting models");
                        picker.FileSelected += path =>
                        {
                            if (workspace.Get("document").As<Resource>() == document && GodotObject.IsInstanceValid(node))
                                Set(CompositingEvaluator.LocalInpaintPath, ProjectSettings.LocalizePath(path));
                            picker.QueueFree();
                        };
                        picker.Canceled += picker.QueueFree;
                        picker.PopupCentered(new Vector2I(640, 420));
                    };
                    Note("Uses a local float32 NCHW RGB-plus-mask model on the CPU. Inputs up to 512 × 512 and models up to 64 MiB.");
                }
                Number("Strength", "strength", 1, 0, 1, .01);
                RepairRange();
                break;
            case "Chroma Key":
                ColorField("Key color", "key_color", Colors.Green); Number("Tolerance", "tolerance", .2, 0, 2, .01);
                if (graph != null && editable != null && workspace is CompositingWorkspace keying)
                {
                    var sampleFrame = new Button { Text = "Sample background colors…" };
                    parent.AddChild(sampleFrame);
                    sampleFrame.Pressed += () => keying.OpenKeySampling(graph, editable);
                }
                Number("Softness", "softness", .1, .001, 1, .01);
                Number("Brightness sensitivity", "brightness_sensitivity", .15, 0, 1, .01);
                Number("Chroma sensitivity", "chroma_sensitivity", 1, 0, 2, .01);
                Number("Matte black point", "matte_black", 0, 0, .99, .005);
                Number("Matte white point", "matte_white", 1, .01, 1, .005);
                var constrainKey = _controls.check(parent, "Limit key to luma and chroma range", Value("limit_key_range", false).AsBool());
                constrainKey.Toggled += enabled => Set("limit_key_range", enabled);
                if (constrainKey.ButtonPressed)
                {
                    Number("Minimum luminance", "key_luma_low", 0, 0, 1, .005);
                    Number("Maximum luminance", "key_luma_high", 1, 0, 1, .005);
                    Number("Minimum chroma", "key_min_chroma", 0, 0, 1, .005);
                    Number("Range transition", "key_range_softness", .04, .001, .25, .005);
                }
                var despill = _controls.check(parent, "Suppress color spill", Value("despill_enabled", true).AsBool());
                despill.Toggled += enabled => Set("despill_enabled", enabled);
                if (despill.ButtonPressed)
                {
                    Number("Spill strength", "spill", .5, 0, 1, .01);
                    Number("Spill range", "spill_range", .45, .01, 2, .01);
                    Number("Edge-only spill cleanup", "spill_edge_weight", 0, 0, 1, .01);
                    Number("Protect warm foreground", "spill_protect_warm", 0, 0, 1, .01);
                    Number("Replacement tint strength", "spill_tint_mix", 0, 0, 1, .01);
                    ColorField("Replacement tint", "spill_tint", Colors.White);
                }
                Number("Matte expansion (px)", "matte_expansion", 0, -64, 64, 1, true);
                Number("Edge feather (px)", "matte_feather", 0, 0, 64, 1, true);
                Number("Feather smoothing passes", "matte_feather_passes", 1, 1, 3, 1, true);
                Number("Preserve fine edge detail", "matte_keep_detail", 0, 0, 1, .01);
                var sampleScreen = _controls.check(parent, "Adapt key to screen region", Value("adapt_screen", false).AsBool());
                sampleScreen.Toggled += enabled => Set("adapt_screen", enabled);
                if (sampleScreen.ButtonPressed)
                {
                    Number("Sample X", "screen_x", .02, 0, .99, .01);
                    Number("Sample Y", "screen_y", .02, 0, .99, .01);
                    Number("Sample width", "screen_w", .22, .01, 1, .01);
                    Number("Sample height", "screen_h", .2, .01, 1, .01);
                    Number("Screen color mix", "screen_mix", .65, 0, 1, .01);
                    Number("Maximum hue deviation", "screen_hue_limit", .35, .05, .75, .01);
                }
                break;
            case "Luma Key":
                Number("Low threshold", "low", .1, 0, 1, .01); Number("High threshold", "high", .9, 0, 1, .01); Number("Softness", "softness", .05, .001, 1, .01);
                var invert = _controls.check(parent, "Invert matte", Value("invert", false).AsBool()); invert.Toggled += value => Set("invert", value); break;
            case "Depth Map":
                string authoredDepthPath = Value("path", "").AsString();
                string resolvedDepthPath = CompositingEvaluator.ResolveDepthPath(authoredDepthPath);
                var depthPath = _controls.line(parent, "Depth image", authoredDepthPath);
                depthPath.TextSubmitted += value => Set("path", value);
                if (CompositeNamedExrReader.TryProbe(resolvedDepthPath, out var depthExr))
                    CompositeNamedExrSequence.AddSelector(parent, depthExr,
                        Value(CompositeNamedExrSequence.Layer, "").AsString(), layer => Set(CompositeNamedExrSequence.Layer, layer));
                var chooseDepth = new Button { Text = "Choose depth asset…" };
                parent.AddChild(chooseDepth);
                chooseDepth.Pressed += () =>
                {
                    using var descriptor = ActorProperty.create("depth_file", "Depth asset", "");
                    descriptor.options["extensions"] = new[] { "res", "tres", "exr", "hdr", "png" };
                    descriptor.options["native_resource_types"] = new[] { nameof(KiwiFootageDepthMap) };
                    var picker = ActorProjectFilePicker.open(workspace, descriptor, "Choose depth asset", false);
                    picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(path =>
                    {
                        if (GodotObject.IsInstanceValid(parent) && !parent.IsQueuedForDeletion() &&
                            workspace.Get("document").As<Resource>() == document &&
                            path.Length > 0 && path != ActorProjectFilePicker.EMPTY_RESOURCE)
                            Set("path", ProjectAssetReference.Encode(path, ProjectAssetReference.Root()));
                    }), (uint)(GodotObject.ConnectFlags.OneShot | GodotObject.ConnectFlags.Deferred));
                };
                bool depthSequenceEnabled;
                CompositeDepthSequence.Manifest? depthManifest;
                using (var currentDepthSettings = node.Get("settings").AsGodotDictionary())
                {
                    depthSequenceEnabled = CompositeDepthSequence.Enabled(currentDepthSettings);
                    depthManifest = CompositeDepthSequence.Read(currentDepthSettings);
                }
                if (depthSequenceEnabled)
                    Note(depthManifest == null ? "Depth sequence metadata is invalid." :
                        $"{depthManifest.Times.Length} linked depth frames · {depthManifest.Times[0]:F3}–{depthManifest.Times[^1]:F3} s · {depthManifest.Footage.GetFile()}");
                var chooseSequence = new Button { Text = "Build / replace measured depth sequence…" };
                parent.AddChild(chooseSequence);
                chooseSequence.Pressed += () =>
                {
                    var picker = new FileDialog { Title = "Select aligned metric depth resources",
                        FileMode = FileDialog.FileModeEnum.OpenFiles, Access = FileDialog.AccessEnum.Filesystem,
                        Filters = new[] { "*.res, *.tres ; Kiwi depth resources" } };
                    workspace.AddChild(picker);
                    picker.FilesSelected += files =>
                    {
                        picker.QueueFree();
                        if (!GodotObject.IsInstanceValid(parent) || parent.IsQueuedForDeletion() ||
                            workspace.Get("document").As<Resource>() != document) return;
                        using var manifest = CompositeDepthSequence.Build(files, out string error);
                        if (manifest != null) Set(CompositeDepthSequence.Property, manifest);
                        else
                        {
                            var warning = new AcceptDialog { Title = "Depth sequence", DialogText = error };
                            workspace.AddChild(warning);
                            warning.Confirmed += warning.QueueFree;
                            warning.CloseRequested += warning.QueueFree;
                            warning.PopupCentered();
                        }
                    };
                    picker.Canceled += picker.QueueFree;
                    picker.CloseRequested += picker.QueueFree;
                    picker.PopupCenteredRatio(.75f);
                };
                if (depthSequenceEnabled)
                {
                    var clearSequence = new Button { Text = "Remove depth sequence" };
                    parent.AddChild(clearSequence);
                    clearSequence.Pressed += () => { using var empty = new Godot.Collections.Dictionary(); Set(CompositeDepthSequence.Property, empty); };
                    Note("Only the matching source frame is loaded. Missing frames remain unknown; moving depth is never held or interpolated.");
                }
                bool kiwiDepthAsset = depthSequenceEnabled || KiwiFootageDepthMap.IsResourcePath(resolvedDepthPath);
                if (kiwiDepthAsset)
                {
                    Number("Kiwi asset confidence cutoff", "asset_minimum_confidence", 0, 0, 1, .01);
                    LayerField(depthSequenceEnabled ? "Depth sequence footage layer (required)" : "Bind to measured footage frame (optional)", CompositeLayer.Kind.Video);
                    if (Value("layer_id", "").AsString().Length > 0)
                    {
                        BooleanField("Depth raster is rectified", "rectified", false);
                        Note("A depth observation is unknown at other source frames. It is not stretched across a moving shot.");
                    }
                }
                int legacyDepth = Value("normalized", false).AsBool() ? 1 : 0;
                int depthEncoding = Value("interpretation", legacyDepth).AsInt32();
                if (!kiwiDepthAsset)
                    Choice("Image depth encoding", "interpretation",
                        ["Linear meters", "Normalized linear", "Perspective depth buffer", "Relative view depth"], legacyDepth);
                if (!kiwiDepthAsset && depthEncoding is 1 or 2)
                {
                    var reversed = _controls.check(parent, "Near is white", Value("reversed", false).AsBool());
                    reversed.Toggled += value => Set("reversed", value);
                    var clear = _controls.check(parent, "Treat far value as missing",
                        Value("missing_far", depthEncoding == 2).AsBool());
                    clear.Toggled += value => Set("missing_far", value);
                    Number("Near (m)", "near", .1, .001, 10000, .01);
                    Number("Far (m)", "far", 50, .01, 100000, .01);
                }
                var depthCamera = _controls.line(parent, "Camera reference", Value("camera_reference", "").AsString());
                depthCamera.TextSubmitted += value => Set("camera_reference", value);
                break;
            case CompositeDepthNodes.Edge:
                Number("Depth difference", "threshold", .05, 0, 100, .001);
                Number("Softness", "softness", .15, .00001, 100, .001);
                break;
            case CompositeDepthNodes.Merge:
                var farthest = _controls.check(parent, "Keep farthest depth", Value("farthest", false).AsBool());
                farthest.Toggled += value => Set("farthest", value);
                break;
            case CompositeDepthNodes.Remap:
                Number("Depth multiplier", "scale", 1, .00001, 10000, .01);
                Number("Depth offset", "offset", 0, -100000, 100000, .01);
                var calibrateDepth = _controls.check(parent, "Calibrate relative depth to meters",
                    Value("calibrate_to_meters", false).AsBool());
                calibrateDepth.TooltipText = "Use when the scale and offset come from measured reference distances.";
                calibrateDepth.Toggled += value => Set("calibrate_to_meters", value);
                break;
            case CompositeDepthNodes.Fog:
            case CompositeDepthNodes.Visualize:
                bool fogNode = kind == CompositeDepthNodes.Fog;
                Number(fogNode ? "Start (m)" : "Black depth", "near", .1, 0, 100000, .01);
                Number(fogNode ? "Distance limit (m)" : "White depth", "far", 20, .001, 100000, .01);
                if (fogNode)
                {
                    ColorField("Fog color", "color", new Color(.55f, .64f, .7f));
                    Number("Density", "density", .1, 0, 10, .001);
                    Number("Distance desaturation", "desaturation", 0, 0, 1, .01);
                    Number("Mix", "mix", 1, 0, 1, .01);
                }
                else
                {
                    var nearWhite = _controls.check(parent, "Invert grayscale", Value("near_white", false).AsBool());
                    nearWhite.Toggled += value => Set("near_white", value);
                }
                break;
            case "Depth Range Matte":
                Number("Near bound", "near", 0, 0, 100000, .01);
                Number("Far bound", "far", 10, 0, 100000, .01);
                Number("Feather (depth units)", "feather", 0, 0, 10000, .01);
                var invertDepth = _controls.check(parent, "Invert range", Value("invert", false).AsBool());
                invertDepth.TooltipText = "Select valid depth outside the range. Missing depth remains transparent.";
                invertDepth.Toggled += value => Set("invert", value);
                break;
            case "Reference Plane Depth":
                LayerField("Use footage timing (optional)", CompositeLayer.Kind.Video);
                string referencePath = Value("tracking_path", "").AsString();
                var referenceInput = _controls.line(parent, "Calibrated tracking project", referencePath);
                referenceInput.TextSubmitted += value => Set("tracking_path", value.Trim());
                if (workspace is CompositingWorkspace referenceWorkspace)
                    referenceWorkspace.AddSourceLaunchControl(parent, referencePath, CompositeEditableSource.Tracking);
                var chooseReference = new Button { Text = "Choose tracking project…" };
                parent.AddChild(chooseReference);
                chooseReference.Pressed += () =>
                {
                    using var descriptor = ActorProperty.create("tracking", "Calibrated tracking project", "");
                    descriptor.options["extensions"] = new[] { "tres", "res" };
                    descriptor.options["native_resource_types"] = new[] { nameof(MotionTrackingDocument) };
                    var picker = ActorProjectFilePicker.open(workspace, descriptor, "Choose tracking project", false);
                    picker.finished += chosen =>
                    {
                        if (chosen.Length == 0 || !GodotObject.IsInstanceValid(parent) || parent.IsQueuedForDeletion()
                            || workspace.Get("document").As<Resource>() != document || graph == null) return;
                        using var validation = new CompositeGraph();
                        if (validation.node_resource(graph, selected) != node) return;
                        Set("tracking_path", chosen == ActorProjectFilePicker.EMPTY_RESOURCE ? "" :
                            ProjectAssetReference.Encode(chosen, ProjectAssetReference.Root()));
                    };
                };
                Number("Source offset (s)", "source_offset", 0, -86400, 86400, .001);
                BooleanField("Rectified lens coordinates", "rectified", false);
                break;
            case "Scene Depth":
            case "Occlusion Proxy Depth":
                LayerField("Choose a linked scene render", CompositeLayer.Kind.Cgi);
                var camera = _controls.line(parent, "Camera reference", Value("camera_reference", "").AsString());
                camera.TooltipText = "Optional source footage identifier for checking compatible depth passes.";
                camera.TextSubmitted += value => Set("camera_reference", value);
                break;
            case CompositeSurfaceNodes.Shadow:
            case CompositeSurfaceNodes.Reflection:
                bool attenuation = kind == CompositeSurfaceNodes.Shadow;
                Number("Strength", "strength", 1, 0, 1, .01);
                ColorField(attenuation ? "Shaded light tint" : "Reflection tint", "tint",
                    attenuation ? Colors.Black : Colors.White);
                var fitSurfacePasses = _controls.check(parent, "Fit passes to plate", Value("fit_pass", false).AsBool());
                fitSurfacePasses.TooltipText = "Align the full extents by normalized image coordinates.";
                fitSurfacePasses.Toggled += value => Set("fit_pass", value);
                if (attenuation)
                {
                    var lumaShadow = _controls.check(parent, "Read shadow image luminance", Value("luma_shadow", false).AsBool());
                    lumaShadow.TooltipText = "Use for white shadows on black. Scene Shadows uses alpha.";
                    lumaShadow.Toggled += value => Set("luma_shadow", value);
                }
                else
                {
                    var reflectionOver = _controls.check(parent, "Blend reflection over plate", Value("blend_over", false).AsBool());
                    reflectionOver.TooltipText = "Turn off to add reflected light while preserving the plate contribution.";
                    reflectionOver.Toggled += value => Set("blend_over", value);
                    Number("Distortion (px)", "distortion_amount", 8, -512, 512, .1);
                    Note("Distortion input uses red and green offsets. A value of 0.5 in both channels is neutral.");
                }
                break;
            case CompositeSurfaceNodes.Spill:
                Number("Spill strength", "strength", .35, 0, 1, .01);
                ColorField("Light tint", "tint", Colors.White);
                Number("Spread radius (px)", "radius", 0, 0, 32, 1, true);
                Number("Falloff", "falloff", 1, .25, 4, .05);
                Number("Surface color influence", "surface_influence", 0, 0, 1, .01);
                var fitSpill = _controls.check(parent, "Fit emission to plate", Value("fit_pass", false).AsBool());
                fitSpill.Toggled += value => Set("fit_pass", value);
                break;
            case "Scene Shadows":
                LayerField("Choose a linked scene render", CompositeLayer.Kind.Cgi);
                Note("Shadow Catcher actors receive shadows from the linked scene. Optional metric occluder depth hides shadows behind photographed foreground surfaces.");
                Number("Receiver depth bias (m)", "receiver_depth_bias", .05, 0, 1, .005);
                Number("Receiver depth softness (m)", "receiver_depth_softness", .02, 0, 1, .005);
                break;
            case "Scene Reflections":
                LayerField("Choose a linked scene render", CompositeLayer.Kind.Cgi);
                var receivers = new OptionButton();
                receivers.AddItem("First active Reflection Catcher");
                receivers.SetItemMetadata(0, "");
                string receiverId = Value("receiver", "").AsString();
                using (var layers = new CompositingDocument())
                {
                    string sourcePath = layers.layer_resource(document, Value("layer_id", "").AsString())?.Get("source_path").AsString() ?? "";
                    if (sourcePath.Length > 0 && ResourceLoader.Exists(sourcePath))
                    {
                        using var linked = ResourceLoader.Load<ActorSceneData>(sourcePath, cacheMode: ResourceLoader.CacheMode.Ignore);
                        if (linked != null)
                            foreach (var actor in linked.actors)
                            {
                                if (actor.type_id != "reflection_catcher") continue;
                                int index = receivers.ItemCount;
                                receivers.AddItem(actor.display_name);
                                receivers.SetItemMetadata(index, actor.id);
                                if (actor.id == receiverId) receivers.Select(index);
                            }
                    }
                }
                parent.AddChild(receivers);
                receivers.ItemSelected += index => Set("receiver", receivers.GetItemMetadata((int)index));
                var reflect = _controls.check(parent, "Enable reflections", Value("enabled", true).AsBool());
                reflect.Toggled += value => Set("enabled", value);
                Number("Opacity", "opacity", .65, 0, 1, .01);
                Number("Roughness", "roughness", .1, 0, 1, .01);
                Number("Fresnel", "fresnel", .25, 0, 1, .01);
                ColorField("Reflection tint", "tint", Colors.White);
                Note("Optional metric occluder depth compares with the selected planar receiver before compositing.");
                Number("Receiver depth bias (m)", "receiver_depth_bias", .05, 0, 1, .005);
                Number("Receiver depth softness (m)", "receiver_depth_softness", .02, 0, 1, .005);
                break;
            case "Scene Normals":
            case "Scene Specular":
                LayerField("Choose a linked scene render", CompositeLayer.Kind.Cgi);
                break;
            case "Scene Emission":
                LayerField("Choose a linked scene render", CompositeLayer.Kind.Cgi);
                Note("Captures scene-linear emission from standard materials and supported spatial shaders.");
                break;
            case "Scene Volumetrics":
                LayerField("Choose a linked scene render", CompositeLayer.Kind.Cgi);
                Note("Captures the signed scene-linear change from volumetric fog, including light lost to attenuation. Uses Forward+.");
                break;
            case "Scene Object IDs":
            case "Scene Material IDs":
                LayerField("Choose a linked scene render", CompositeLayer.Kind.Cgi);
                break;
            case "Object Matte":
                var connection = graph?.Get("connections").AsGodotArray().Select(value => value.AsGodotObject()).OfType<CompositeGraphConnection>()
                    .FirstOrDefault(edge => edge.to_node == selected && edge.to_port == "ids");
                if (graph == null || connection == null)
                {
                    Note("Connect Scene Object IDs to choose a scene actor.");
                    break;
                }
                var sourceNode = rules.node_resource(graph, connection.from_node) as CompositeGraphNode;
                string sourceId = sourceNode != null && sourceNode.settings.TryGetValue("layer_id", out var sourceLayer) ? sourceLayer.AsString() : "";
                using (var layers = new CompositingDocument())
                {
                    string scenePath = layers.layer_resource(document, sourceId)?.Get("source_path").AsString() ?? "";
                    if (scenePath.Length == 0 || !ResourceLoader.Exists(scenePath))
                    {
                        Note("Choose a linked scene on the Scene Object IDs node.");
                        break;
                    }
                    using var scene = ResourceLoader.Load<ActorSceneData>(scenePath, cacheMode: ResourceLoader.CacheMode.Ignore);
                    if (scene == null) break;
                    var actors = new OptionButton { Name = "ObjectMatteActor", FitToLongestItem = false };
                    actors.AddItem("Choose actor");
                    actors.SetItemMetadata(0, "");
                    string activeActor = Value("actor_id", "").AsString();
                    foreach (var item in scene.actors.OrderBy(actor => actor.display_name, StringComparer.OrdinalIgnoreCase))
                    {
                        int index = actors.ItemCount;
                        actors.AddItem(item.display_name);
                        actors.SetItemMetadata(index, item.id);
                        if (item.id == activeActor) actors.Select(index);
                    }
                    parent.AddChild(actors);
                    actors.ItemSelected += index => Set("actor_id", actors.GetItemMetadata((int)index));
                }
                break;
            case "Scene Motion":
                LayerField("Choose a linked scene render", CompositeLayer.Kind.Cgi);
                Note("R and G store signed pixel displacement to the previous frame. Alpha marks valid geometry.");
                break;
            case "Normal Matte":
                Number("View direction X", "x", 0, -1, 1, .01);
                Number("View direction Y", "y", 0, -1, 1, .01);
                Number("View direction Z", "z", 1, -1, 1, .01);
                Number("Minimum alignment", "threshold", .65, -1, 1, .01);
                Number("Softness", "softness", .1, 0, 1, .01);
                Number("Minimum roughness", "roughness", 0, 0, 1, .01);
                break;
            case "Depth Compare":
                bool Connected(string port) => graph is CompositeGraph activeGraph &&
                    activeGraph.connections.OfType<CompositeGraphConnection>()
                        .Any(edge => edge.to_node == selected && edge.to_port == port);
                if (!Connected("foreground_depth"))
                    Number("Subject depth (m)", "subject_depth", 3, .001, 100000, .01);
                Number("Edge depth blend (m)", "softness", .02, 0, 10, .001);
                Number("Depth bias (m)", "bias", 0, -10, 10, .001);
                if (Connected("confidence_mask"))
                    Number("Minimum depth confidence", "minimum_confidence", 0, 0, 1, .01);
                var hideUnknownDepth = _controls.check(parent, "Hide subject where depth is unknown",
                    Value("hide_unknown", false).AsBool());
                hideUnknownDepth.Toggled += value => Set("hide_unknown", value);
                Note("A white occlusion mask hides the subject. A white depth bypass mask skips depth comparison and keeps the occlusion mask active.");
                break;
            case "Depth of Field":
                Number("Focus distance (m)", "focus", 3, .001, 10000, .01);
                Choice("Aperture control", "aperture_mode", ["Artistic strength", "Lens settings"], 0);
                if (Value("aperture_mode", 0).AsInt32() == 1)
                {
                    Number("Focal length (mm)", "focal_mm", 50, 1, 1200, .1);
                    Number("F-number", "f_number", 2.8, .5, 64, .1);
                    Number("Sensor width (mm)", "sensor_mm", 36, 1, 100, .1);
                }
                else Number("Aperture strength", "aperture", 2, 0, 8, .01);
                Choice("Bokeh shape", "bokeh_shape", ["Round", "Hexagonal", "Octagonal", "Triangular", "Square", "Pentagonal"], 0);
                if (Value("bokeh_shape", 0).AsInt32() != 0)
                    Number("Bokeh rotation (°)", "bokeh_rotation", 0, -180, 180, 1);
                Number("Maximum radius", "radius", 16, 0, 32, 1, true);
                Number("Depth boundary (m)", "boundary", .12, .001, 100, .01);
                Number("In-focus width (m)", "focus_range", 0, 0, 10000, .01);
                Number("Foreground blur", "foreground_blur", 1, 0, 4, .01);
                Number("Background blur", "background_blur", 1, 0, 4, .01);
                Choice("Aperture sampling", "quality", ["Fast", "Balanced", "Detailed"], 2);
                break;
        }
        if (editable != null && (exposedOptions.Count > 0 || editable.exposed))
        {
            var publish = _controls.check(parent, "Expose controls to instances", editable.exposed);
            publish.TooltipText = "Linked instances can override these numbers and colors independently of the source.";
            publish.Toggled += enabled =>
            {
                var before = CompositeWorkspaceHistory.Capture(document);
                editable.exposed = enabled;
                if (enabled)
                {
                    using var controls = new Godot.Collections.Dictionary();
                    foreach (var entry in exposedOptions)
                    {
                        using var descriptor = entry.Value.Serialize();
                        controls[entry.Key] = descriptor;
                    }
                    editable.settings[CompositeInstanceParameters.ControlsKey] = controls;
                }
                else editable.settings.Remove(CompositeInstanceParameters.ControlsKey);
                workspace.Call("_commit", enabled ? "Expose node controls" : "Unexpose node controls", before);
            };
        }
        if (editable?.parameter_tracks.Count > 0 && workspace is CompositingWorkspace composite)
        {
            var keys = new Button { Text = "Edit Parameter Keys…" };
            parent.AddChild(keys);
            keys.Pressed += () => CompositeNodeKeys.Open(composite, document, editable);
        }
        return true;
    }
}
