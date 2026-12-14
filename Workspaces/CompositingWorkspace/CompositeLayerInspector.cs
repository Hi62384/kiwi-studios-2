using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class CompositeLayerInspector : RefCounted
{
    private readonly CompositeInspectorControls _controls = new();
    private readonly CompositingDocument _rules = new();
    private readonly CompositeWorkspaceAnimation _animation = new();
    private static Variant Setting(Resource layer, string key, Variant fallback)
    { var settings = layer.Get("settings").AsGodotDictionary(); return settings.TryGetValue(key, out var found) ? found : fallback; }
    private static void SetSetting(Resource layer, string key, Variant value)
    { var settings = layer.Get("settings").AsGodotDictionary(); settings[key] = value; layer.Set("settings", settings); }

    private static void AddFieldRepairOptions(Control parent, Resource layer, Action<int> apply)
    {
        var row = new HBoxContainer();
        parent.AddChild(row);
        row.AddChild(new Label { Text = "Deinterlace" });
        var picker = new OptionButton
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Disabled = layer.Get("locked").AsBool()
        };
        var file = layer.Get("source_path").AsString();
        using var media = ActorVideo.info(file);
        var detected = media.GetValueOrDefault("field_order", "unknown").AsString() switch
        {
            "progressive" => "Progressive",
            "tt" or "bt" => "Top field displayed first",
            "bb" or "tb" => "Bottom field displayed first",
            _ => "Field order unknown"
        };
        picker.AddItem("Original");
        picker.AddItem("Auto");
        picker.AddItem("Top field first");
        picker.AddItem("Bottom field first");
        picker.Select(Math.Clamp(Setting(layer, "deinterlace_fields", 0).AsInt32(), 0, picker.ItemCount - 1));
        picker.TooltipText = "Source metadata · " + detected;
        picker.ItemSelected += mode => apply((int)mode);
        row.AddChild(picker);
    }

    public void build(Control parent, Resource document, Resource? layer, double time, Control workspace)
    {
        if (layer == null) { parent.AddChild(new Label { Text = "Select a layer to edit its source, blend, and timing.", AutowrapMode = TextServer.AutowrapMode.WordSmart }); return; }
        int kind = layer.Get("kind").AsInt32(); string id = layer.Get("id").AsString();
        string[] names = { "Image", "Solid", "Video", "CGI", "VFX", "Text", "Shape", "Mask", "Adjustment", "Group", "Linked Composition", "Gradient" };
        parent.AddChild(new Label { Text = "LAYER · " + (kind >= 0 && kind < names.Length ? names[kind] : "Unknown") });
        void Edit(string message, Action action)
        {
            var before = CompositeWorkspaceHistory.Capture(document); action(); workspace.Call("_commit", message, before);
        }
        void Line(string caption, string value, string message, Action<string> apply)
        { var control = _controls.line(parent, caption, value); control.TextSubmitted += next => Edit(message, () => apply(next)); }
        void Number(string caption, double value, double minimum, double maximum, double step, string message, Action<double> apply)
        { var control = _controls.number(parent, caption, value, minimum, maximum, step); CompositeInspectorControls.ConnectNumber(control, next => Edit(message, () => apply(next))); }
        void Check(string caption, bool value, string message, Action<bool> apply)
        { var control = _controls.check(parent, caption, value); control.Toggled += next => Edit(message, () => apply(next)); }
        void ColorField(string caption, Color value, string message, string setting = "")
        {
            var control = _controls.color(parent, caption, value);
            control.PopupClosed += () =>
            {
                if (control.Color == value || workspace.Get("document").AsGodotObject() != document ||
                    _rules.layer_resource(document, id) != layer || layer.Get("locked").AsBool()) return;
                Edit(message, () =>
                {
                    if (setting.Length > 0) AnimateSetting(setting, control.Color);
                    else layer.Set("color", control.Color);
                });
            };
        }
        void WarnMissing(string source)
        {
            if (source.Length == 0 || Godot.FileAccess.FileExists(source)) return;
            var missing = new Label
            {
                Text = "Source file missing",
                TooltipText = source
            };
            missing.AddThemeColorOverride("font_color", new Color("#efca79"));
            parent.AddChild(missing);
        }
        void AddRasterSource(string caption)
        {
            string source = layer.Get("source_path").AsString();
            Line(caption, source, "Change image source", SetRasterPath);
            WarnMissing(source);
            if (workspace is CompositingWorkspace compositor && layer.Get("source_image").AsGodotObject() == null)
                compositor.AddSourceLaunchControl(parent, source, CompositeEditableSource.Image);
            var relink = new Button { Text = "Choose image…", Disabled = layer.Get("locked").AsBool() };
            parent.AddChild(relink);
            relink.Pressed += () =>
            {
                var property = ActorProperty.create("source_path", caption, layer.Get("source_path"));
                property.options["extensions"] = CompositeWorkspaceFiles.RasterExtensions;
                var picker = ActorProjectFilePicker.open(workspace, property, "Choose an image source", false);
                picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(selected =>
                {
                    if (selected.Length == 0 || selected == ActorProjectFilePicker.EMPTY_RESOURCE ||
                        !GodotObject.IsInstanceValid(workspace) || workspace.Get("document").AsGodotObject() != document ||
                        _rules.layer_resource(document, id) != layer || layer.Get("locked").AsBool()) return;
                    Edit("Relink image source", () => SetRasterPath(selected));
                }), (uint)GodotObject.ConnectFlags.OneShot);
            };

            void SetRasterPath(string path)
            {
                if (layer.Get("source_path").AsString() == path) return;
                layer.Set("source_path", path);
                layer.Set("source_image", default(Variant));
            }
        }
        Variant Sample(string property) => _rules.sample_layer_value_resource(document, id, property, time, layer.Get(property));
        void Animated(string property, Variant value) => _animation.set_property(document, id, property, time, value);
        Variant SampleSetting(string name, Variant fallback) => _rules.sample_layer_value_resource(document, id,
            CompositeLayerAnimationChannels.SettingPrefix + name, time, Setting(layer, name, fallback));
        void AnimateSetting(string name, Variant value) => Animated(CompositeLayerAnimationChannels.SettingPrefix + name, value);
        void VectorComponent(string property, bool x, double value)
        { var vector = Sample(property).AsVector2(); if (x) vector.X = (float)value; else vector.Y = (float)value; Animated(property, vector); }
        Line("Name", layer.Get("name").AsString(), "Rename layer", value => layer.Set("name", value));
        Check("Visible", layer.Get("visible").AsBool(), "Toggle visibility", value => layer.Set("visible", value));
        Check("Lock", layer.Get("locked").AsBool(), "Lock layer", value => layer.Set("locked", value));
        bool passThrough = kind == (int)CompositeLayer.Kind.Group && Setting(layer, "pass_through", false).AsBool();
        if (kind == (int)CompositeLayer.Kind.Group)
        {
            var mode = new OptionButton
            {
                Name = "GroupCompositeMode",
                TooltipText = "Pass Through lets children blend with the layers below. Use Isolated for group-wide transforms and blend modes."
            };
            mode.AddItem("Isolated");
            mode.AddItem("Pass Through");
            mode.Select(passThrough ? 1 : 0);
            parent.AddChild(mode);
            mode.ItemSelected += index => Edit("Change group mode", () => SetSetting(layer, "pass_through", index == 1));
            if (workspace is CompositingWorkspace composition)
            {
                var precompose = new Button
                {
                    Text = "Precompose Group...", Disabled = passThrough || layer.Get("locked").AsBool(),
                    TooltipText = "Save the group in a separate editable composition and link it here."
                };
                parent.AddChild(precompose);
                precompose.Pressed += () => composition.PrecomposeGroup(layer);
                var process = new Button
                {
                    Text = "Group Effects…", Disabled = passThrough || layer.Get("locked").AsBool(),
                    TooltipText = "Open a processing graph for the group's combined image. Available in Isolated mode."
                };
                parent.AddChild(process);
                process.Pressed += composition._open_layer_graph;
            }
        }
        Number("Opacity", Sample("opacity").AsDouble(), 0, 1, .01, "Change opacity", value => Animated("opacity", value));
        if (!passThrough)
        {
            var position = Sample("position").AsVector2(); var scale = Sample("scale").AsVector2();
            Number("X", position.X, -10000, 10000, 1, "Change position", value => VectorComponent("position", true, value));
            Number("Y", position.Y, -10000, 10000, 1, "Change position", value => VectorComponent("position", false, value));
            Number("Rotation", Mathf.RadToDeg(Sample("rotation").AsDouble()), -3600, 3600, 1, "Change rotation", value => Animated("rotation", Mathf.DegToRad(value)));
            Number("Scale X", scale.X, .01, 100, .01, "Change scale", value => VectorComponent("scale", true, value));
            Number("Scale Y", scale.Y, .01, 100, .01, "Change scale", value => VectorComponent("scale", false, value));
            if (kind != (int)CompositeLayer.Kind.Adjustment)
            {
                var anchor = Sample("anchor").AsVector2();
                Number("Anchor X (%)", anchor.X * 100, 0, 100, .1, "Change anchor", value => VectorComponent("anchor", true, value / 100));
                Number("Anchor Y (%)", anchor.Y * 100, 0, 100, .1, "Change anchor", value => VectorComponent("anchor", false, value / 100));
            }
        }
        parent.AddChild(new Label { Text = "ANIMATION · " + time.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " s" });
        var key = new Button { Text = passThrough ? "Set opacity key" : "Set transform & opacity keys", CustomMinimumSize = new Vector2(0, 24) }; parent.AddChild(key);
        key.Pressed += () =>
        {
            if (passThrough) Edit("Set opacity key", () => _rules.set_layer_key_resource(document, id, "opacity", time, Sample("opacity")));
            else Edit("Set transform and opacity keys", () => _animation.key_transform(document, id, time));
        };
        var keyed = new List<string>(); foreach (string property in passThrough ? new[] { "opacity" } : new[] { "position", "rotation", "scale", "anchor", "opacity" }) if (_rules.has_layer_track_resource(document, id, property)) keyed.Add(char.ToUpperInvariant(property[0]) + property[1..]);
        parent.AddChild(new Label { Text = "Animated: " + (keyed.Count == 0 ? "None" : string.Join(", ", keyed)) });
        if (workspace is CompositingWorkspace keysWorkspace)
        {
            var editKeys = new Button { Text = "Edit Keyframes…" };
            parent.AddChild(editKeys);
            editKeys.Pressed += () => keysWorkspace.EditLayerKeys(layer);
        }
        double start = layer.Get("start_time").AsDouble(), end = layer.Get("end_time").AsDouble(), duration = document.Get("duration").AsDouble();
        Number("Timeline start", start, 0, end >= 0 ? end : duration, .01, "Move layer in time", value => layer.Set("start_time", value));
        Number("Timeline end", end >= 0 ? end : duration, start, duration, .01, "Trim layer in time", value => layer.Set("end_time", value));
        if (kind == 1) ColorField("Color", layer.Get("color").AsColor(), "Change solid color");
        if (kind == (int)CompositeLayer.Kind.Gradient)
        {
            ColorField("Start color", SampleSetting("color_a", new Color(.12f, .12f, .12f)).AsColor(),
                "Change gradient start", "color_a");
            ColorField("End color", SampleSetting("color_b", new Color(.65f, .65f, .65f)).AsColor(),
                "Change gradient end", "color_b");
            Number("Angle", SampleSetting("angle", 0f).AsDouble(), -360, 360, .1,
                "Rotate gradient", value => AnimateSetting("angle", value));
        }
        if (kind == 6)
        {
            string[] shapes = { "rectangle", "ellipse", "triangle", "polygon" }; var picker = new OptionButton(); foreach (string shape in shapes) picker.AddItem(char.ToUpperInvariant(shape[0]) + shape[1..]);
            picker.Select(Math.Max(0, System.Array.IndexOf(shapes, Setting(layer, "shape", "rectangle").AsString()))); parent.AddChild(picker);
            picker.ItemSelected += index => Edit("Change shape", () => SetSetting(layer, "shape", shapes[(int)index]));
            var size = Setting(layer, "size", new Vector2I(256, 256)).AsVector2I();
            void Resize(bool x, double value) { var current = Setting(layer, "size", new Vector2I(256, 256)).AsVector2I(); if (x) current.X = (int)value; else current.Y = (int)value; SetSetting(layer, "size", current); }
            Number("Width", size.X, 1, 4096, 1, "Resize shape", value => Resize(true, value)); Number("Height", size.Y, 1, 4096, 1, "Resize shape", value => Resize(false, value));
            ColorField("Fill", layer.Get("color").AsColor(), "Change shape color");
        }
        if (kind == 5)
        {
            Line("Text", Setting(layer, "text", "Text").AsString(), "Change text", value => SetSetting(layer, "text", value));
            Number("Font size", Setting(layer, "font_size", 72).AsDouble(), 1, 512, 1, "Change text size", value => SetSetting(layer, "font_size", (int)value));
            Line("Font resource path", Setting(layer, "font_path", "").AsString(), "Change text font", value => SetSetting(layer, "font_path", value));
            ColorField("Text color", layer.Get("color").AsColor(), "Change text color");
        }
        if (kind == (int)CompositeLayer.Kind.Adjustment)
        {
            if (workspace is CompositingWorkspace gradeWorkspace)
                gradeWorkspace.AddGradePresetControls(parent, layer);
            foreach (var entry in new[] { ("Exposure", "exposure", -16.0, 16.0, .05), ("Brightness", "brightness", -2.0, 2.0, .01), ("Contrast", "contrast", 0.0, 4.0, .01), ("Saturation", "saturation", 0.0, 4.0, .01), ("Temperature", "temperature", -1.0, 1.0, .01), ("Tint", "tint", -1.0, 1.0, .01) })
                Number(entry.Item1, SampleSetting(entry.Item2, entry.Item2 is "contrast" or "saturation" ? 1.0 : 0.0).AsDouble(), entry.Item3, entry.Item4, entry.Item5, "Change adjustment", value => AnimateSetting(entry.Item2, value));
            Number("Contrast pivot", SampleSetting("contrast_pivot", .18).AsDouble(), 0, 1, .01,
                "Change contrast pivot", value => AnimateSetting("contrast_pivot", value));
            Number("Hue rotation (°)", SampleSetting("hue_rotation", 0).AsDouble(), -180, 180, 1,
                "Change hue rotation", value => AnimateSetting("hue_rotation", value));
            Number("Vibrance", SampleSetting("vibrance", 0).AsDouble(), -1, 1, .01,
                "Change vibrance", value => AnimateSetting("vibrance", value));
            var neutral = _controls.color(parent, "Neutral reference", SampleSetting("white_reference", Colors.White).AsColor());
            Number("Gamma", SampleSetting("gamma", 1.0).AsDouble(), .1, 5, .01,
                "Change gamma", value => AnimateSetting("gamma", value));
            Number("Luminance offset", SampleSetting("luminance", 0.0).AsDouble(), -2, 2, .01,
                "Change luminance", value => AnimateSetting("luminance", value));
            neutral.Name = "NeutralWhiteReference";
            neutral.EditAlpha = false;
            neutral.PopupClosed += () =>
            {
                if (neutral.Color != SampleSetting("white_reference", Colors.White).AsColor())
                    Edit("Change white reference", () => AnimateSetting("white_reference", neutral.Color));
            };
            Number("White balance mix", SampleSetting("white_amount", 1.0).AsDouble(), 0, 1, .01,
                "Change white balance mix", value => AnimateSetting("white_amount", value));
            CompositeGradeRange.Controls(parent, (key, fallback) => Setting(layer, key, fallback),
                (key, value) => Edit("Change grade range", () => SetSetting(layer, key, value)),
                (label, key, fallback, minimum, maximum, step) =>
                    Number(label, Setting(layer, key, fallback).AsDouble(), minimum, maximum, step,
                        "Change grade range", value => SetSetting(layer, key, value)));
            CompositeToneGrade.Controls(parent, workspace,
                (group, label, key, fallback, minimum, maximum, step) =>
                {
                    var input = _controls.number(group, label, Setting(layer, key, fallback).AsDouble(), minimum, maximum, step);
                    CompositeInspectorControls.ConnectNumber(input, value => Edit("Change tonal grade", () => SetSetting(layer, key, value)));
                },
                (group, label, key, fallback) =>
                {
                    var picker = _controls.color(group, label, Setting(layer, key, fallback).AsColor());
                    picker.EditAlpha = false;
                    picker.PickerCreated += () => picker.GetPicker().PickerShape = ColorPicker.PickerShapeType.HsvWheel;
                    picker.PopupClosed += () => Edit("Change tonal color", () => SetSetting(layer, key, picker.Color));
                });
            _controls.curves(parent, layer, workspace);
        }
        if (kind == (int)CompositeLayer.Kind.Image) AddRasterSource("Image source");
        if (kind == (int)CompositeLayer.Kind.Video)
        {
            string path = layer.Get("source_path").AsString();
            var editPath = _controls.line(parent, "Video source", path);
            editPath.Editable = !layer.Get("locked").AsBool();
            editPath.TextSubmitted += RelinkVideo;
            WarnMissing(path);
            string notice = Setting(layer, CompositeFootageRelink.Notice, "").AsString();
            if (notice.Length > 0)
            {
                parent.AddChild(new Label { Text = notice, AutowrapMode = TextServer.AutowrapMode.WordSmart });
                var dismiss = new Button { Text = "Dismiss Relink Notice", Disabled = layer.Get("locked").AsBool() };
                parent.AddChild(dismiss);
                dismiss.Pressed += () => Edit("Dismiss footage relink notice", () =>
                {
                    using var options = layer.Get("settings").AsGodotDictionary();
                    options.Remove(CompositeFootageRelink.Notice);
                    layer.Set("settings", options);
                });
            }
            if (workspace is CompositingWorkspace compositor)
            {
                compositor.AddSourceLaunchControl(parent, path, CompositeEditableSource.Footage);
                compositor.AddLearnedMatteControl(parent, layer);
            }
        }
        void RelinkVideo(string selected)
        {
            if (layer.Get("locked").AsBool()) return;
            var before = CompositeWorkspaceHistory.Capture(document);
            if (CompositeFootageRelink.Replace(document, layer, selected.Trim(), out string error))
                workspace.Call("_commit", "Relink footage", before);
            else
            {
                before.Dispose();
                if (error.Length > 0) workspace.Get("status").As<Label>().Text = error;
            }
        }
        if (kind == (int)CompositeLayer.Kind.LinkedComposition)
        {
            string path = layer.Get("source_path").AsString();
            var choose = new Button
            {
                Text = path.Length == 0 ? "Link composition…" : path.GetFile(),
                TooltipText = path,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
            };
            parent.AddChild(choose);
            choose.Pressed += () =>
            {
                var property = ActorProperty.create("source_path", "Composition", "");
                property.options["extensions"] = new[] { "tres", "res" };
                property.options["native_resource_types"] = new[] { "CompositingDocument" };
                var picker = ActorProjectFilePicker.open(workspace, property, "Choose a composition", false);
                picker.finished += selected =>
                {
                    if (!GodotObject.IsInstanceValid(workspace) || workspace.Get("document").AsGodotObject() != document || selected.Length == 0)
                        return;
                    if (selected == ActorProjectFilePicker.EMPTY_RESOURCE)
                    {
                        Edit("Unlink composition", () => ReplaceSource(""));
                        return;
                    }
                    using var linked = ResourceLoader.Load(selected, cacheMode: ResourceLoader.CacheMode.Ignore);
                    if (linked is not CompositingDocument candidate) return;
                    string error = workspace is CompositingWorkspace compositor
                        ? compositor.CompositionLinkError(selected, candidate) : "";
                    if (error.Length > 0)
                    {
                        workspace.Get("status").As<Label>().Text = error;
                        return;
                    }
                    Edit("Link composition", () => ReplaceSource(selected));
                };
                void ReplaceSource(string next)
                {
                    if (layer.Get("source_path").AsString() == next) return;
                    using var options = layer.Get("settings").AsGodotDictionary();
                    options.Remove(CompositeInstanceParameters.ValuesKey);
                    _rules.RemoveInstanceTracks(document, id);
                    layer.Set("settings", options);
                    layer.Set("source_path", next);
                }
            };
            if (workspace is CompositingWorkspace composition)
            {
                var actions = new HBoxContainer();
                parent.AddChild(actions);
                var openLinked = new Button { Text = "Open Source", Disabled = path.Length == 0 };
                var makeUnique = new Button
                {
                    Text = "Make Unique...",
                    Disabled = path.Length == 0 || layer.Get("locked").AsBool(),
                    TooltipText = "Save a copy of the source file and link this layer to that copy."
                };
                actions.AddChild(openLinked);
                actions.AddChild(makeUnique);
                openLinked.Pressed += () => composition.OpenLinkedComposition(layer);
                makeUnique.Pressed += () => composition.MakeLinkedCompositionUnique(layer);
                composition.BuildCompositionInstanceControls(parent, layer, _controls);
            }
            Number("Source offset (s)", layer.Get("source_time_offset").AsDouble(), 0, 86400, .001,
                "Change composition offset", value => layer.Set("source_time_offset", value));
            Number("Playback speed", layer.Get("playback_speed").AsDouble(), .01, 100, .01,
                "Change composition playback speed", value => layer.Set("playback_speed", value));
            Check("Include linked audio", Setting(layer, "audio_enabled", true).AsBool(),
                "Toggle linked composition audio", value => SetSetting(layer, "audio_enabled", value));
            Number("Audio gain (dB)", Setting(layer, "audio_gain_db", 0.0).AsDouble(), -80, 24, .1,
                "Change linked composition audio gain", value => SetSetting(layer, "audio_gain_db", value));
        }
        if (kind is 3 or 4)
        {
            bool live = Setting(layer, "live_scene", false).AsBool();
            string sourcePath = layer.Get("source_path").AsString();
            var scene = new Button
            {
                Text = live && sourcePath.Length > 0 ? sourcePath.GetFile() : "Link Kiwi scene…",
                TooltipText = live ? sourcePath : "Render the linked scene camera at the composition playhead",
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
            };
            parent.AddChild(scene);
            scene.Pressed += () =>
            {
                var property = ActorProperty.create("source_path", "Scene", "");
                property.options["extensions"] = new[] { "tres", "res" };
                var picker = ActorProjectFilePicker.open(workspace, property, "Choose a Kiwi scene", false);
                picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(selected =>
                {
                    if (!GodotObject.IsInstanceValid(workspace) || workspace.Get("document").AsGodotObject() != document || selected.Length == 0)
                        return;
                    if (selected == ActorProjectFilePicker.EMPTY_RESOURCE)
                    {
                        Edit("Unlink scene", () => { layer.Set("source_path", ""); SetSetting(layer, "live_scene", false); });
                        return;
                    }
                    if (ResourceLoader.Load(selected, cacheMode: ResourceLoader.CacheMode.Ignore) is not ActorSceneData) return;
                    Edit("Link scene render", () => { layer.Set("source_path", selected); SetSetting(layer, "live_scene", true); });
                }), (uint)GodotObject.ConnectFlags.OneShot);
            };
            if (workspace is CompositingWorkspace assets)
                assets.AddSourceAssetControl(parent, layer);
            if (!live) AddRasterSource("Baked image");
            else
            {
                WarnMissing(sourcePath);
                if (workspace is CompositingWorkspace compositor)
                    compositor.AddSourceLaunchControl(parent, sourcePath, CompositeEditableSource.Scene);
            }
            Number("Scene offset (s)", layer.Get("source_time_offset").AsDouble(), 0, 86400, .001,
                "Change scene sample offset", value => layer.Set("source_time_offset", value));
            if (live)
            {
                Number("Playback speed", layer.Get("playback_speed").AsDouble(), .01, 100, .01, "Change scene playback speed",
                    value => layer.Set("playback_speed", value));
                Check("Include scene audio", Setting(layer, "audio_enabled", kind == 3).AsBool(),
                    "Toggle scene audio", value => SetSetting(layer, "audio_enabled", value));
                Number("Audio gain (dB)", Setting(layer, "audio_gain_db", 0.0).AsDouble(), -80, 24, .1,
                    "Change scene audio gain", value => SetSetting(layer, "audio_gain_db", value));
            }
        }
        bool bakedRaster = kind == (int)CompositeLayer.Kind.Image ||
            kind is 3 or 4 && !Setting(layer, "live_scene", false).AsBool();
        if (bakedRaster || kind == (int)CompositeLayer.Kind.Video)
        {
            var inputColor = new OptionButton
            {
                FitToLongestItem = false, Disabled = layer.Get("locked").AsBool(),
                TooltipText = "Auto uses video color tags or the image file type. Choose a profile to override the interpretation."
            };
            foreach (string label in CompositeInputColor.Labels) inputColor.AddItem(label);
            inputColor.Select((int)CompositeInputColor.Read(Setting(layer, CompositeInputColor.Property, 0)));
            parent.AddChild(new Label { Text = "Input color" });
            parent.AddChild(inputColor);
            inputColor.ItemSelected += slot => Edit("Change input color", () =>
                SetSetting(layer, CompositeInputColor.Property, (int)slot));
            if (bakedRaster)
                Check("Premultiplied alpha", Setting(layer, "premultiplied", false).AsBool(),
                    "Change input alpha", active => SetSetting(layer, "premultiplied", active));
        }
        if (kind == 2)
        {
            var relink = new Button
            {
                Text = "Relink footage…", Disabled = layer.Get("locked").AsBool(),
                TooltipText = "Choose a new source file and keep this layer's timing, masks, and processing graph."
            };
            parent.AddChild(relink);
            relink.Pressed += () =>
            {
                var property = ActorProperty.create("source_path", "Video footage", layer.Get("source_path"));
                using var extensions = ActorVideo.extensions();
                property.options["extensions"] = extensions.Select(extension => extension.AsString()).ToArray();
                var picker = ActorProjectFilePicker.open(workspace, property, "Relink footage", false);
                picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(selected =>
                {
                    if (selected.Length == 0 || selected == ActorProjectFilePicker.EMPTY_RESOURCE ||
                        !GodotObject.IsInstanceValid(workspace) || workspace.Get("document").AsGodotObject() != document ||
                        _rules.layer_resource(document, id) != layer || layer.Get("locked").AsBool()) return;
                    RelinkVideo(selected);
                }), (uint)GodotObject.ConnectFlags.OneShot);
            };
            Number("Source offset", layer.Get("source_time_offset").AsDouble(), 0, 100000, .01, "Change video source offset", value => layer.Set("source_time_offset", value));
            Number("Playback speed", layer.Get("playback_speed").AsDouble(), .01, 100, .01, "Change video playback speed", value => layer.Set("playback_speed", value));
            AddFieldRepairOptions(parent, layer, mode => Edit("Change footage field order", () => SetSetting(layer, "deinterlace_fields", mode)));
            var cutsButton = new Button
            {
                Text = "Shot cuts…", Disabled = layer.Get("locked").AsBool(),
                TooltipText = "Mark boundaries in source time so temporal effects stay within each shot."
            };
            parent.AddChild(cutsButton);
            cutsButton.Pressed += () =>
            {
                double start = layer.Get("start_time").AsDouble(), offset = layer.Get("source_time_offset").AsDouble();
                double speed = layer.Get("playback_speed").AsDouble();
                double sourceTime = offset + Math.Max(0, workspace.Get("preview_time").AsDouble() - start) * speed;
                string footage = layer.Get("source_path").AsString();
                using var info = ActorVideo.info(footage);
                var savedCuts = Setting(layer, "shot_cuts", Array.Empty<double>()).AsFloat64Array();
                FootageShotCuts.Edit(workspace, sourceTime, info.GetValueOrDefault("duration", 0.0).AsDouble(), savedCuts, cuts =>
                {
                    if (!GodotObject.IsInstanceValid(workspace) || workspace.Get("document").AsGodotObject() != document ||
                        _rules.layer_resource(document, id) != layer || layer.Get("locked").AsBool() ||
                        layer.Get("source_path").AsString() != footage) return;
                    Edit("Change shot cuts", () =>
                    {
                        using var options = layer.Get("settings").AsGodotDictionary();
                        options["shot_cuts"] = cuts;
                        options[CompositeFootageRelink.ShotCutSource] = footage;
                        layer.Set("settings", options);
                    });
                }, footage, info.GetValueOrDefault("fps", 24.0).AsDouble());
            };
            Check("Include source audio", Setting(layer, "audio_enabled", true).AsBool(),
                "Toggle footage audio", value => SetSetting(layer, "audio_enabled", value));
            Number("Audio gain (dB)", Setting(layer, "audio_gain_db", 0.0).AsDouble(), -80, 24, .1,
                "Change footage audio gain", value => SetSetting(layer, "audio_gain_db", value));
            if (workspace is CompositingWorkspace editWorkspace)
            {
                var keying = new Button { Text = "Add Chroma Key", Disabled = layer.Get("locked").AsBool() };
                parent.AddChild(keying);
                keying.Pressed += () => editWorkspace.AddFootageNode(layer, "Chroma Key");
                editWorkspace.AddRestorationMenu(parent, layer);
                editWorkspace.AddFootageStackButton(parent, layer);
                var cgi = new Button { Text = "Create calibrated CGI shot…",
                    TooltipText = "Build an editable lens-matched CGI, depth, shadow and reflection graph." };
                parent.AddChild(cgi);
                cgi.Pressed += () => editWorkspace.ChooseCalibratedCgiShot(layer.Get("id").AsString());
                var repair = new Button { Text = "Object removal…", Disabled = layer.Get("locked").AsBool() };
                parent.AddChild(repair);
                repair.Pressed += () => editWorkspace.ChooseObjectRemoval(layer);
            }
        }
        if (kind == (int)CompositeLayer.Kind.Mask && workspace is CompositingWorkspace rotoWorkspace)
        {
            string linked = Setting(layer, CompositingWorkspace.LinkedMatte, "").AsString();
            bool painted = Setting(layer, CompositePaintedMatte.Enabled, false).AsBool();
            if (!painted && linked.Length == 0 && !Setting(layer, CompositeSubjectMatte.CanvasMatte, false).AsBool())
            {
                var roto = new Button { Text = "Edit Roto…", Disabled = layer.Get("locked").AsBool() };
                parent.AddChild(roto);
                roto.Pressed += () => CompositeRotoEditor.Open(rotoWorkspace, document, layer);
            }
            var paint = new Button { Text = painted ? "Painted matte frames…" : "Use painted matte…",
                Disabled = layer.Get("locked").AsBool() };
            parent.AddChild(paint);
            paint.Pressed += () => rotoWorkspace.OpenPaintedMatte(layer);
            var linkMatte = new Button { Text = linked.Length > 0 ? linked.GetFile() : "Link editable matte…",
                TooltipText = linked, Disabled = layer.Get("locked").AsBool(), TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
            parent.AddChild(linkMatte);
            linkMatte.Pressed += () => rotoWorkspace.LinkEditableMatte(id);
            var saveMatte = new Button { Text = "Save editable matte…" };
            parent.AddChild(saveMatte);
            saveMatte.Pressed += () => rotoWorkspace.SaveEditableMatte(id);
            if (linked.Length > 0)
            {
                var unlink = new Button { Text = "Unlink matte", Disabled = layer.Get("locked").AsBool() };
                parent.AddChild(unlink);
                unlink.Pressed += () => Edit("Unlink editable matte", () =>
                {
                    using var options = layer.Get("settings").AsGodotDictionary();
                    options.Remove(CompositingWorkspace.LinkedMatte);
                    layer.Set("settings", options);
                });
            }
        }
        else
        {
            var mattes = new List<string> { "" };
            var picker = new OptionButton();
            picker.AddItem("No matte");
            foreach (var entry in document.Get("layers").AsGodotArray())
            {
                if (entry.As<Resource>() is not { } matte || matte.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Mask) continue;
                mattes.Add(matte.Get("id").AsString());
                picker.AddItem(matte.Get("name").AsString());
            }
            if (mattes.Count > 1)
            {
                parent.AddChild(new Label { Text = "Layer matte" });
                picker.Select(Math.Max(0, mattes.IndexOf(layer.Get("mask_id").AsString())));
                parent.AddChild(picker);
                picker.ItemSelected += index => Edit("Change layer matte", () => layer.Set("mask_id", mattes[(int)index]));
            }
            else picker.Free();
        }
        if (!passThrough && kind != (int)CompositeLayer.Kind.Adjustment && kind != (int)CompositeLayer.Kind.LinkedComposition)
        {
            string trackingPath = Setting(layer, "tracking_path", "").AsString();
            string resolvedTracking = trackingPath.Length == 0 ? "" : CompositingEvaluator.ResolveTrackingPath(trackingPath);
            var embeddedTracking = Setting(layer, "tracking_document", default(Variant));
            var embeddedMotion = embeddedTracking.VariantType == Variant.Type.Object
                ? embeddedTracking.AsGodotObject() as MotionTrackingDocument : null;
            bool missingTracking = trackingPath.Length > 0 && embeddedMotion == null &&
                (resolvedTracking.Length == 0 || !ResourceLoader.Exists(resolvedTracking));
            var tracking = new Button
            {
                Text = missingTracking ? "Missing tracking · " + trackingPath.GetFile()
                    : trackingPath.Length > 0 ? trackingPath.GetFile() : embeddedMotion?.title ?? "Link motion tracking…",
                TooltipText = trackingPath, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
            };
            parent.AddChild(tracking);
            tracking.Pressed += () =>
            {
                string opened = workspace.Get("path").AsString();
                var property = ActorProperty.create("tracking_path", "Motion Tracking", "");
                property.options["extensions"] = new[] { "tres", "res" };
                property.options["native_resource_types"] = new[] { nameof(MotionTrackingDocument) };
                var picker = ActorProjectFilePicker.open(workspace, property, "Choose a motion tracking project", false);
                picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(selected =>
                {
                    if (!GodotObject.IsInstanceValid(workspace) || workspace.Get("document").AsGodotObject() != document
                        || workspace.Get("path").AsString() != opened || selected.Length == 0) return;
                    if (selected == ActorProjectFilePicker.EMPTY_RESOURCE)
                    {
                        Edit("Clear motion tracking", () =>
                        {
                            SetSetting(layer, "tracking_path", "");
                            SetSetting(layer, "tracking_document", default(Variant));
                            SetSetting(layer, "tracking_mode", 0);
                            SetSetting(layer, "tracking_object_id", "");
                            SetSetting(layer, CompositingEvaluator.TrackingTimingLayer, "");
                        });
                        return;
                    }
                    if (ResourceLoader.Load(selected) is not MotionTrackingDocument motion) return;
                    var firstObject = motion.object_tracks.FirstOrDefault(track => track.samples.Any(sample => sample["valid"].AsBool()));
                    bool hasObject = firstObject != null || motion.object_samples.Count > 0;
                    bool hasCamera = kind == (int)CompositeLayer.Kind.Video && motion.camera_samples.Count > 0 &&
                        !MotionTrackingWorkspace.Lens(motion).HasDistortion;
                    if (motion.planar_samples.Count == 0 && !hasObject && !hasCamera) return;
                    Edit("Link motion tracking", () =>
                    {
                        SetSetting(layer, "tracking_path", selected);
                        SetSetting(layer, "tracking_document", default(Variant));
                        SetSetting(layer, "tracking_object_id", firstObject?.id ?? "");
                        // Keep explicit timing references; mismatched clips
                        // remain missing until the artist rebinds them.
                        int current = Setting(layer, "tracking_mode", 0).AsInt32();
                        if (motion.planar_samples.Count == 0 && hasCamera && !hasObject)
                        {
                            SetSetting(layer, "tracking_mode", 2);
                            SetSetting(layer, CompositeStabilizationModel.Property, CompositeStabilizationModel.CameraPath);
                            SetSetting(layer, "stabilize_window", .25);
                        }
                        else if (motion.planar_samples.Count == 0) SetSetting(layer, "tracking_mode", CompositingEvaluator.FollowObject);
                        else if (current == 0 || current == CompositingEvaluator.FollowObject && !hasObject)
                        {
                            SetSetting(layer, "tracking_mode", kind == (int)CompositeLayer.Kind.Video ? 2 : 1);
                            if (kind == (int)CompositeLayer.Kind.Video && current == 0 && Setting(layer, "stabilize_window", -1).AsDouble() < 0)
                                SetSetting(layer, "stabilize_window", .25);
                        }
                    });
                }), (uint)GodotObject.ConnectFlags.OneShot);
            };
            if (trackingPath.Length > 0 || embeddedMotion != null)
            {
                var mode = new OptionButton();
                mode.AddItem("Tracking off"); mode.AddItem("Follow plane"); mode.AddItem("Stabilize");
                mode.AddItem("Follow object");
                mode.Select(Math.Clamp(Setting(layer, "tracking_mode", 0).AsInt32(), 0, CompositingEvaluator.FollowObject));
                parent.AddChild(mode);
                mode.ItemSelected += index => Edit("Change motion tracking mode", () => SetSetting(layer, "tracking_mode", (int)index));
                var boundMotion = embeddedMotion ?? (!missingTracking && resolvedTracking.Length > 0
                    ? ResourceLoader.Load<MotionTrackingDocument>(resolvedTracking) : null);
                if (kind != (int)CompositeLayer.Kind.Video && (mode.Selected is 1 or CompositingEvaluator.FollowObject) &&
                    boundMotion != null)
                {
                    parent.AddChild(new Label { Text = "Tracking timing clip" });
                    var timing = new OptionButton
                    {
                        FitToLongestItem = false, Disabled = layer.Get("locked").AsBool(),
                        TooltipText = "Bind this attachment to one specific instance of the original footage. Outside that clip, the attachment is hidden."
                    };
                    timing.AddItem("Automatic / own timing");
                    timing.SetItemMetadata(0, "");
                    string selectedTiming = Setting(layer, CompositingEvaluator.TrackingTimingLayer, "").AsString();
                    int chosen = selectedTiming.Length == 0 ? 0 : -1;
                    using var allLayers = document.Get("layers").AsGodotArray();
                    foreach (var entry in allLayers)
                    {
                        if (entry.As<Resource>() is not { } video ||
                            video.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video ||
                            !CompositeFootageRelink.SameSource(video.Get("source_path").AsString(), boundMotion.footage)) continue;
                        string videoId = video.Get("id").AsString();
                        timing.AddItem($"{video.Get("name").AsString()} · {video.Get("start_time").AsDouble():F2}s");
                        timing.SetItemMetadata(timing.ItemCount - 1, videoId);
                        if (videoId == selectedTiming) chosen = timing.ItemCount - 1;
                    }
                    if (chosen < 0)
                    {
                        timing.AddItem("Missing or relinked timing clip");
                        chosen = timing.ItemCount - 1;
                        timing.SetItemMetadata(chosen, selectedTiming);
                    }
                    timing.Select(chosen);
                    parent.AddChild(timing);
                    timing.ItemSelected += index => Edit("Bind tracked attachment timing clip",
                        () => SetSetting(layer, CompositingEvaluator.TrackingTimingLayer, timing.GetItemMetadata((int)index)));
                }
                if (mode.Selected == CompositingEvaluator.FollowObject &&
                    boundMotion is MotionTrackingDocument { object_tracks.Count: > 0 } tracked)
                {
                    var targets = new OptionButton { FitToLongestItem = false };
                    string selected = Setting(layer, "tracking_object_id", "").AsString();
                    foreach (var item in tracked.object_tracks)
                    {
                        targets.AddItem(item.title);
                        targets.SetItemMetadata(targets.ItemCount - 1, item.id);
                        if (item.id == selected) targets.Select(targets.ItemCount - 1);
                    }
                    parent.AddChild(targets);
                    targets.ItemSelected += index => Edit("Choose tracked object",
                        () => SetSetting(layer, "tracking_object_id", targets.GetItemMetadata((int)index)));
                }
                if (mode.Selected == 2)
                {
                    var motionModel = new OptionButton { FitToLongestItem = false, TooltipText = "Choose which components of the tracked motion to correct." };
                    foreach (string label in CompositeStabilizationModel.Labels) motionModel.AddItem(label);
                    motionModel.Select(Math.Clamp(Setting(layer, CompositeStabilizationModel.Property, 0).AsInt32(), 0, motionModel.ItemCount - 1));
                    parent.AddChild(motionModel);
                    motionModel.ItemSelected += index => Edit("Change stabilization motion model", () =>
                    {
                        SetSetting(layer, CompositeStabilizationModel.Property, (int)index);
                        if (index == CompositeStabilizationModel.CameraPath && Setting(layer, "stabilize_window", 0).AsDouble() <= 0)
                            SetSetting(layer, "stabilize_window", .25);
                    });
                    if (motionModel.Selected == CompositeStabilizationModel.Custom)
                        foreach (var (label, property) in new[]
                        {
                            ("Translation correction", "stabilize_translation_weight"),
                            ("Rotation correction", "stabilize_rotation_weight"), ("Scale correction", "stabilize_scale_weight")
                        }) Number(label, Setting(layer, property, 1).AsDouble(), 0, 1, .01, label,
                            value => SetSetting(layer, property, value));
                    else if (motionModel.Selected == CompositeStabilizationModel.CameraPath)
                        Number("Reference depth (0 = rotation only)", Setting(layer, "stabilize_reference_depth", 0).AsDouble(), 0, 100000, .01,
                            "Approximate translational parallax at this depth. Requires a solved camera with an undistorted lens.",
                            value => SetSetting(layer, "stabilize_reference_depth", value));
                    if (kind == (int)CompositeLayer.Kind.Video && workspace is CompositingWorkspace stabilizationWorkspace)
                    {
                        var saveTransform = new Button { Text = "Save stabilization transforms…" };
                        parent.AddChild(saveTransform);
                        saveTransform.Pressed += () => stabilizationWorkspace.ChooseStabilizationOutput(id);
                    }
                    Number("Strength", Setting(layer, "stabilize_strength", 1.0).AsDouble(), 0, 1, .01, "Blend the stabilization correction",
                        value => SetSetting(layer, "stabilize_strength", value));
                    var lockedReference = new CheckButton
                    {
                        Text = "Lock to reference",
                        ButtonPressed = Setting(layer, "stabilize_lock_reference", false).AsBool(),
                        TooltipText = "Hold the tracked reference framing. For 3D camera paths, use the first solved pose in the shot."
                    };
                    parent.AddChild(lockedReference);
                    lockedReference.Toggled += value => Edit("Change reference lock",
                        () => SetSetting(layer, "stabilize_lock_reference", value));
                    if (!lockedReference.ButtonPressed)
                        Number("Smoothing window (s)", Setting(layer, "stabilize_window", 0.0).AsDouble(), 0, 4, .01,
                            "Use a positive window to retain intended motion. Zero keeps legacy planar reference behavior.",
                            value => SetSetting(layer, "stabilize_window", value));
                    Number("Max correction (0 = unlimited)", Setting(layer, "stabilize_max_correction", 0).AsDouble(), 0, 2, .01,
                        "Limit corner displacement as a fraction of the frame before cropping.",
                        value => SetSetting(layer, "stabilize_max_correction", value));
                    Number("Crop zoom", Setting(layer, "stabilize_zoom", 1.0).AsDouble(), 1, 4, .01, "Adjust stabilization framing",
                        value => SetSetting(layer, "stabilize_zoom", value));
                    var crop = new CheckButton { Text = "Auto crop stabilization", Name = "TrackingAutoCrop",
                        ButtonPressed = Setting(layer, "stabilize_auto_crop", false).AsBool(),
                        TooltipText = "Adjust each frame to keep the stabilized image inside its source bounds." };
                    parent.AddChild(crop);
                    crop.Toggled += enabled => Edit("Change stabilization crop", () => SetSetting(layer, "stabilize_auto_crop", enabled));
                    if (!crop.ButtonPressed)
                    {
                        Number("Crop center X", Setting(layer, "stabilize_center_x", .5).AsDouble(), 0, 1, .001,
                            "Move stabilization crop", value => SetSetting(layer, "stabilize_center_x", value));
                        Number("Crop center Y", Setting(layer, "stabilize_center_y", .5).AsDouble(), 0, 1, .001,
                            "Move stabilization crop", value => SetSetting(layer, "stabilize_center_y", value));
                    }
                    if (crop.ButtonPressed)
                    {
                        var fixedCrop = new CheckButton
                        {
                            Text = "Fixed crop per shot",
                            ButtonPressed = Setting(layer, "stabilize_shot_crop", false).AsBool(),
                            TooltipText = "Fits one framing per shot using up to 180 tracked frames. A zoom cap or an unsampled frame can leave borders."
                        };
                        parent.AddChild(fixedCrop);
                        fixedCrop.Toggled += enabled => Edit("Change shot framing",
                            () => SetSetting(layer, "stabilize_shot_crop", enabled));
                        if (!fixedCrop.ButtonPressed)
                            Number("Crop smoothing (s)", Setting(layer, "stabilize_crop_window", 0.0).AsDouble(), 0, 4, .01,
                                "Smooth stabilization crop", value => SetSetting(layer, "stabilize_crop_window", value));
                        Number("Maximum zoom (0 = unlimited)", Setting(layer, "stabilize_crop_max_zoom", 0.0).AsDouble(),
                            0, 16, .05, "Limit stabilization zoom",
                            value => SetSetting(layer, "stabilize_crop_max_zoom", value == 0 ? 0 : Math.Max(1, value)));
                    }
                    if (kind == (int)CompositeLayer.Kind.Video)
                    {
                        bool directFootage = layer.Get("processing_graph_id").AsString().Length == 0;
                        var neighborFill = new CheckButton
                        {
                            Text = "Fill borders from nearby frames",
                            ButtonPressed = Setting(layer, "stabilize_neighbor_fill", false).AsBool(),
                            Disabled = !directFootage,
                            TooltipText = directFootage
                                ? "Align two nearby frames from the same shot to recover pixels just outside the current frame."
                                : "Neighbor-frame fill is available on footage layers without a processing graph."
                        };
                        parent.AddChild(neighborFill);
                        neighborFill.Toggled += enabled => Edit("Change tracked border fill",
                            () => SetSetting(layer, "stabilize_neighbor_fill", enabled));
                        if (neighborFill.ButtonPressed && directFootage)
                            Number("Neighbor distance (frames)", Setting(layer, "stabilize_border_offset", 4).AsDouble(), 1, 12, 1,
                                "Change border reference distance", value => SetSetting(layer, "stabilize_border_offset", (int)value));
                        var mirror = new CheckButton
                        {
                            Text = "Mirror missing borders",
                            ButtonPressed = Setting(layer, "stabilize_mirror_edges", false).AsBool(),
                            TooltipText = "Fills small gaps by reflecting nearby pixels from the same frame."
                        };
                        parent.AddChild(mirror);
                        mirror.Toggled += enabled => Edit("Change stabilization borders",
                            () => SetSetting(layer, "stabilize_mirror_edges", enabled));
                        if (mirror.ButtonPressed)
                            Number("Mirror limit (fraction)", Setting(layer, "stabilize_mirror_limit", .1).AsDouble(), 0, .5, .01,
                                "Limit mirrored border fill", value => SetSetting(layer, "stabilize_mirror_limit", value));
                    }
                }
            }
        }
        if (passThrough) return;
        var blend = new OptionButton(); foreach (string name in new[] { "Over", "Under", "In", "Out", "Atop", "Add", "Subtract", "Multiply", "Screen", "Difference", "Minimum", "Maximum", "Crossfade" }) blend.AddItem(name);
        blend.Select(layer.Get("blend_mode").AsInt32()); parent.AddChild(blend); blend.ItemSelected += value => Edit("Change blend mode", () => layer.Set("blend_mode", (int)value));
    }
}
