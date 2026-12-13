using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingWorkspace
{
    internal void OpenPaintedMatte(Resource layer)
    {
        var active = document;
        string id = Text(layer, "id");
        if (layer.Get("locked").AsBool() || Layer(id) != layer) return;
        var dialog = new AcceptDialog { Title = "Painted matte", OkButtonText = "Done" };
        AddChild(dialog);
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(510, 0) };
        dialog.AddChild(column);
        var enabled = new CheckButton { Text = "Use painted matte" };
        var blend = new CheckButton { Text = "Interpolate coverage between frames" };
        var align = new CheckButton { Text = "Align to linked plane",
            TooltipText = "Uses this layer's linked tracking project. Set the layer's Tracking Mode to None to avoid applying the same motion twice." };
        var transparent = new CheckButton { Text = "Transparent before first frame" };
        var luminance = new CheckButton { Text = "Use luminance × alpha", TooltipText = "Use white for full coverage and black for zero coverage." };
        foreach (var toggle in new[] { enabled, blend, align, transparent, luminance }) column.AddChild(toggle);
        double Clock()
        {
            using var settings = layer.Get("settings").AsGodotDictionary();
            if (CompositePaintedMatte.SourceBound(settings) &&
                CompositePaintedMatte.TrySourceClock(active, settings, preview_time, out double sourceTime, out _))
                return Math.Max(0, sourceTime);
            return evaluator.source_time_for_layer(layer, preview_time);
        }
        var clock = new SpinBox { MinValue = 0, MaxValue = 86400, AllowGreater = true, Step = .000001,
            Suffix = " s", TooltipText = "Source timestamp of the correction frame." };
        clock.Value = Clock();
        var frameRow = new HBoxContainer();
        column.AddChild(frameRow);
        frameRow.AddChild(new Label { Text = "Frame time", SizeFlagsHorizontal = SizeFlags.ExpandFill });
        frameRow.AddChild(clock);
        var usePlayhead = new Button { Text = "Use playhead" };
        frameRow.AddChild(usePlayhead);
        var retime = new Button { Text = "Move selected", TooltipText = "Move the selected matte frame to the time entered here." };
        frameRow.AddChild(retime);
        usePlayhead.Pressed += () =>
        {
            if (Current()) clock.Value = Clock();
        };
        var frames = new ItemList { CustomMinimumSize = new Vector2(0, 145) };
        column.AddChild(frames);
        var actions = new HBoxContainer();
        column.AddChild(actions);
        var choose = new Button { Text = "Link image…" };
        var create = new Button { Text = "Create PNG & edit…" };
        var edit = new Button { Text = "Open in Image Workspace" };
        var remove = new Button { Text = "Remove frame" };
        foreach (var button in new[] { choose, create, edit, remove }) actions.AddChild(button);
        var message = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        var fromSelection = new CheckBox { Text = "Start new PNG from selected frame", Disabled = true };
        column.AddChild(fromSelection);
        column.AddChild(message);
        List<CompositePaintedMatte.Frame> items = new();

        bool Current() => GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion() &&
            document == active && Layer(id) == layer && !layer.Get("locked").AsBool();
        CompositePaintedMatte.Frame? Selected()
        {
            int[] selected = frames.GetSelectedItems();
            return selected.Length > 0 && selected[0] < items.Count ? items[selected[0]] : null;
        }
        void Refresh(string select = "")
        {
            using var settings = layer.Get("settings").AsGodotDictionary();
            items = CompositePaintedMatte.Frames(settings);
            frames.Clear();
            foreach (var frame in items)
            {
                int index = frames.AddItem($"{frame.Time:F3} s   {frame.Path.GetFile()}");
                frames.SetItemTooltip(index, frame.Path);
                if (frame.Key == select) frames.Select(index);
            }
            enabled.SetPressedNoSignal(settings.GetValueOrDefault(CompositePaintedMatte.Enabled, false).AsBool());
            blend.SetPressedNoSignal(settings.GetValueOrDefault(CompositePaintedMatte.BlendFrames, false).AsBool());
            bool sourceBound = CompositePaintedMatte.SourceBound(settings);
            align.SetPressedNoSignal(!sourceBound && settings.GetValueOrDefault(CompositePaintedMatte.Align, false).AsBool());
            align.Disabled = sourceBound;
            if (sourceBound) align.TooltipText = "This generated matte already follows the source video framing.";
            transparent.SetPressedNoSignal(settings.GetValueOrDefault(CompositePaintedMatte.TransparentBefore, false).AsBool());
            luminance.SetPressedNoSignal(settings.GetValueOrDefault(CompositePaintedMatte.Luminance, false).AsBool());
            edit.Disabled = remove.Disabled = fromSelection.Disabled = retime.Disabled = Selected() == null;
        }
        void Change(string label, Action<Settings> change, string select = "")
        {
            if (!Current()) return;
            var before = Snapshot();
            using var settings = layer.Get("settings").AsGodotDictionary();
            change(settings);
            layer.Set("settings", settings);
            _commit(label, before);
            Refresh(select);
        }
        void Toggle(CheckButton button, string key) =>
            button.Toggled += on => Change("Change painted matte", settings => settings[key] = on, Selected()?.Key ?? "");
        Toggle(enabled, CompositePaintedMatte.Enabled);
        Toggle(blend, CompositePaintedMatte.BlendFrames);
        Toggle(align, CompositePaintedMatte.Align);
        Toggle(transparent, CompositePaintedMatte.TransparentBefore);
        Toggle(luminance, CompositePaintedMatte.Luminance);
        frames.ItemSelected += _ =>
        {
            edit.Disabled = remove.Disabled = fromSelection.Disabled = retime.Disabled = false;
            if (Selected() is { } frame) clock.Value = frame.Time;
        };
        frames.ItemActivated += _ => OpenSelected();
        remove.Pressed += () =>
        {
            if (Selected() is { } frame) Change("Remove painted matte frame", settings => settings.Remove(frame.Key));
        };
        retime.Pressed += () =>
        {
            if (!Current() || Selected() is not { } frame || !double.IsFinite(clock.Value)) return;
            string destination = CompositePaintedMatte.At(clock.Value);
            if (destination == frame.Key) return;
            if (items.Exists(item => item.Key == destination))
            {
                message.Text = "There is already a matte frame at that time.";
                return;
            }
            Change("Move painted matte frame", settings =>
            {
                settings[destination] = settings[frame.Key];
                settings.Remove(frame.Key);
            }, destination);
            message.Text = "";
        };
        edit.Pressed += OpenSelected;
        void OpenSelected()
        {
            if (!Current() || Selected() is not { } selected) return;
            string path = CompositeSourceAssets.Resolve(selected.Path, ProjectAssetReference.Root());
            if (!Godot.FileAccess.FileExists(path))
            {
                message.Text = "This image is missing. Use Missing Sources to relink it.";
                return;
            }
            if (GetTree().GetFirstNodeInGroup("actor_scene_tabs") is ActorSceneTabs tabs && tabs.open_image(path))
                dialog.QueueFree();
            else message.Text = "Could not open the frame in the Image Workspace.";
        }
        void Link(string path, string key, bool open)
        {
            Change("Set painted matte frame", settings =>
            {
                settings[key] = path;
                settings[CompositePaintedMatte.Enabled] = true;
            }, key);
            if (open) OpenSelected();
        }
        void Browse(bool make)
        {
            if (!Current() || !double.IsFinite(clock.Value)) return;
            string key = CompositePaintedMatte.At(clock.Value);
            string seed = make && fromSelection.ButtonPressed ? Selected()?.Path ?? "" : "";
            if (items.Count >= CompositePaintedMatte.MaximumFrames && !items.Exists(frame => frame.Key == key))
            {
                message.Text = $"This matte already has {CompositePaintedMatte.MaximumFrames} correction frames.";
                return;
            }
            var picker = new FileDialog
            {
                Title = make ? "Create a PNG for this matte frame" : "Link a matte image at this time",
                Access = FileDialog.AccessEnum.Filesystem,
                FileMode = make ? FileDialog.FileModeEnum.SaveFile : FileDialog.FileModeEnum.OpenFile
            };
            dialog.AddChild(picker);
            string projectRoot = ProjectSettings.GlobalizePath(ProjectAssetReference.Root());
            if (DirAccess.DirExistsAbsolute(projectRoot)) picker.CurrentDir = projectRoot;
            picker.AddFilter(make ? "*.png" : "*.png, *.webp, *.jpg, *.jpeg, *.tga, *.bmp, *.exr", "Matte images");
            if (make) picker.CurrentFile = "Matte.png";
            picker.FileSelected += selected =>
            {
                picker.QueueFree();
                if (!Current()) return;
                string path = ProjectSettings.LocalizePath(selected);
                if (make)
                {
                    if (path.GetExtension().ToLowerInvariant() != "png") path += ".png";
                    if (Godot.FileAccess.FileExists(path))
                    {
                        message.Text = "That file already exists. Link it or choose another name.";
                        return;
                    }
                    var size = active.Get("canvas_size").AsVector2I();
                    using (var options = layer.Get("settings").AsGodotDictionary())
                        if (CompositePaintedMatte.SourceBound(options))
                            size = options.GetValueOrDefault(CompositePaintedMatte.RasterSize, size).AsVector2I();
                    if (size.X <= 0 || size.Y <= 0 || (long)size.X * size.Y > 16_777_216)
                    {
                        message.Text = "The canvas exceeds the new matte image size limit. Link an existing image instead.";
                        return;
                    }
                    string seedPath = CompositeSourceAssets.Resolve(seed, ProjectAssetReference.Root());
                    using var image = seed.Length == 0 ? Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8)
                        : Godot.FileAccess.FileExists(seedPath) ? Image.LoadFromFile(ProjectSettings.GlobalizePath(seedPath)) : null;
                    if (image == null || image.IsEmpty())
                    {
                        message.Text = "Could not read the selected frame.";
                        return;
                    }
                    if (image.SavePng(path) != Error.Ok)
                    {
                        message.Text = "Could not save the blank matte PNG.";
                        return;
                    }
                    LocalProjectFilesystem.update_root_folder();
                }
                Link(path, key, open: make);
            };
            picker.Canceled += picker.QueueFree;
            picker.PopupCentered(new Vector2I(700, 450));
        }
        choose.Pressed += () => Browse(false);
        create.Pressed += () => Browse(true);
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        Refresh();
        dialog.PopupCentered(new Vector2I(640, 375));
    }
}
