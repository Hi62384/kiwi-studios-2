using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal sealed class ParticleEmitterStackEditor
{
    private readonly ActorTimeline _model;
    private readonly ActorData _actor;
    private readonly ActorDefinition _definition;
    private readonly bool _is2D;
    private readonly AcceptDialog _dialog;
    private readonly ItemList _list = new() { CustomMinimumSize = new Vector2(170, 0), SizeFlagsVertical = Control.SizeFlags.ExpandFill };
    private readonly VBoxContainer _fields = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly CheckButton _base = new() { Text = "Base emitter" };
    private readonly Label _presetStatus = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private string _selected = "";
    private bool _editing;
    private bool _rebuilding;

    public static void Open(Control owner, ActorTimeline model, ActorData actor, ActorDefinition definition)
    {
        var existing = owner.GetNodeOrNull<AcceptDialog>("ParticleEmitterEditor");
        if (existing != null)
        {
            existing.PopupCentered();
            return;
        }
        _ = new ParticleEmitterStackEditor(owner, model, actor, definition);
    }

    private ParticleEmitterStackEditor(Control owner, ActorTimeline model, ActorData actor, ActorDefinition definition)
    {
        _model = model;
        _actor = actor;
        _definition = definition;
        _is2D = actor.type_id.ToString() == "particles_2d";
        _dialog = new AcceptDialog { Name = "ParticleEmitterEditor", Title = "Particle Emitters", OkButtonText = "Done" };
        owner.AddChild(_dialog);
        var columns = new HBoxContainer { CustomMinimumSize = new Vector2(580, 410) };
        columns.AddThemeConstantOverride("separation", 14);
        _dialog.AddChild(columns);
        var sidebar = new VBoxContainer();
        columns.AddChild(sidebar);
        sidebar.AddChild(_base);
        _base.TooltipText = "Use the particle actor's original emitter alongside this stack.";
        _base.Toggled += active => Change(stack => stack["base_enabled"] = active);
        sidebar.AddChild(_list);
        _list.ItemSelected += index =>
        {
            _selected = _list.GetItemMetadata((int)index).AsString();
            DrawFields();
        };

        var actions = new HBoxContainer();
        sidebar.AddChild(actions);
        Button(actions, "+", "Add emitter", () => Add(false));
        Button(actions, "⧉", "Duplicate emitter", () => Add(true));
        Button(actions, "↑", "Move earlier", () => Move(-1));
        Button(actions, "↓", "Move later", () => Move(1));
        Button(actions, "×", "Remove emitter", Remove);
        Button(sidebar, "Event graph…", "Schedule emitters with events", () => ParticleCueGraphEditor.Open(_dialog, _model, _actor, _definition));
        Button(sidebar, "Open Graph Tab", "Edit a copy in the VFX Graph workspace", () =>
        {
            if (_dialog.GetTree().GetFirstNodeInGroup("actor_scene_tabs") is ActorSceneTabs tabs &&
                tabs.OpenActorVfxGraph(_model, _actor))
                _dialog.QueueFree();
        });
        Button(sidebar, "Effect library…", "Browse and preview ready-to-use emitters",
            () => ParticleRecipeBrowser.Open(_dialog, _is2D, AddPreset));
        Button(sidebar, "Save emitter preset…", "Save the selected emitter and its keyframes", () => SavePreset(true));
        Button(sidebar, "Save appearance preset…", "Save selected emitter styling without its motion or graph", () => SavePreset(true, true));
        Button(sidebar, "Save stack preset…", "Save the emitter settings, keyframes and event graph", () => SavePreset(false));
        Button(sidebar, "Load preset…", "Add an emitter or replace the stack; review missing or external dependencies", () => LoadStackPreset());
        Button(sidebar, "Review preset…", "Inspect or relink references before applying a preset copy", () => LoadStackPreset(reviewAll: true));
        Button(sidebar, "Link appearance…", "Follow a shared static appearance asset while retaining local animation", () => LoadStackPreset(true));
        Button(sidebar, "Repair unsupported routes", "Convert only unsupported connected chains to an authoritative CPU backend (undoable)", () => ConvertRoutes(true));
        Button(sidebar, "Use CPU graph routes", "Convert GPU members of all secondary-effect chains to an authoritative CPU backend (undoable)", () => ConvertRoutes(false));
        Button(sidebar, "Bake particle visuals…", "Render an isolated stack to a sprite sheet or transparent sequence; budget-truncated GPU frames are rejected", OpenSpriteBake);
        Button(sidebar, "Bake VFX stack…", "Capture the event schedule and all fixed-step CPU layers within a shared memory budget", () => OpenCpuBake(""));
        Button(sidebar, "Load stack bake…", "Attach a compatible saved event and motion stack manifest", LoadStackBake);
        sidebar.AddChild(_presetStatus);
        var scroll = new ScrollContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        columns.AddChild(scroll);
        scroll.AddChild(_fields);
        _dialog.Confirmed += _dialog.QueueFree;
        _dialog.Canceled += _dialog.QueueFree;
        var refresh = Callable.From(Refresh);
        _model.Connect(ActorTimeline.SignalName.changed, refresh);
        _dialog.TreeExiting += () =>
        {
            if (GodotObject.IsInstanceValid(_model) && _model.IsConnected(ActorTimeline.SignalName.changed, refresh))
                _model.Disconnect(ActorTimeline.SignalName.changed, refresh);
        };
        Refresh();
        _dialog.PopupCentered(new Vector2I(630, 470));
    }

    private static void Button(Control parent, string text, string tooltip, Action action)
    {
        var button = new Button { Text = text, TooltipText = tooltip };
        parent.AddChild(button);
        button.Pressed += action;
    }

    private Settings Read()
    {
        var value = _actor.get_value(ParticleEmitterStack.Property);
        return value.VariantType == Variant.Type.Dictionary ? value.AsGodotDictionary() : new Settings();
    }

    private static string[] Order(Settings stack) => stack.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray();
    private static Settings Rows(Settings stack) => stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();

    private void SavePreset(bool selectedOnly, bool appearanceOnly = false, bool variant = false)
    {
        using var stack = Read();
        string[] order = Order(stack);
        if (order.Length == 0 || selectedOnly && !order.Contains(_selected))
        {
            _presetStatus.Text = "Add an emitter before saving a preset.";
            return;
        }
        string id = selectedOnly ? _selected : "";
        var save = ActorProjectResourceSaveDialog.open(_dialog, variant ? "Save linked appearance variant" : appearanceOnly ? "Save appearance preset" : selectedOnly ? "Save emitter preset" : "Save emitter stack preset", _actor.display_name,
            "tres", false, Array.Empty<string>(), default);
        save.Connect(ActorProjectResourceSaveDialog.SignalName.finished, Callable.From<Settings>(result =>
        {
            if (!ProjectFileThumbnailRequest.Current(_dialog) || result.GetValueOrDefault("cancelled", true).AsBool()) return;
            using var authored = Read();
            using var preset = ParticleEmitterPreset.Capture(_actor, authored, id, appearanceOnly, variant);
            if (!preset.CanApply(_is2D))
            {
                _presetStatus.Text = "The stack changed. Reopen the save dialog to try again.";
                return;
            }
            string destination = result["path"].AsString();
            if (variant)
            {
                using var resolved = ParticleAppearanceLinks.ResolveStyle(preset, _is2D, true, destination);
                if (preset.base_appearance_path.Length == 0 || resolved == null)
                { _presetStatus.Text = "Cannot save a recursive or unresolved appearance variant."; return; }
            }
            Error error = ResourceSaver.Save(preset, destination);
            if (error == Error.Ok) ParticleAppearanceLinks.Invalidate(destination);
            var dependencies = ParticlePresetDependencies.Audit(preset, id => _model.actor_for_id(id) != null);
            _presetStatus.Text = error == Error.Ok
                ? $"Preset saved. {dependencies.References.Length} direct references; {dependencies.Warnings} missing, external or unbound." +
                    (dependencies.Truncated ? " Dependency review exceeded its budget." : "")
                : $"Preset could not be saved ({error}).";
            if (error == Error.Ok) LocalProjectFilesystem.update_root_folder();
        }), (uint)GodotObject.ConnectFlags.OneShot);
    }

    private void LoadStackPreset(bool link = false, bool reviewAll = false)
    {
        using var property = ActorProperty.create("emitter_preset", "Particle preset", "");
        property.options["extensions"] = new[] { "tres", "res" };
        property.options["native_resource_types"] = new[] { nameof(ParticleEmitterPreset) };
        var picker = ActorProjectFilePicker.open(_dialog, property, "Load particle preset", false);
        picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(path =>
        {
            if (!ProjectFileThumbnailRequest.Current(_dialog) || path.Length == 0 || path == ActorProjectFilePicker.EMPTY_RESOURCE) return;
            using var resource = ResourceLoader.Load(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            if (resource is not ParticleEmitterPreset preset || !preset.CanApply(_is2D) || link && (!preset.appearance_only || preset.tracks.Count > 0))
                _presetStatus.Text = link ? "Choose a compatible static appearance preset (copy animated presets instead)." : $"Choose a valid {(_is2D ? "2D" : "3D")} particle preset.";
            else
                ReviewPreset(preset, link ? picker._godot_resource_path(path) : "", reviewAll);
        }), (uint)(GodotObject.ConnectFlags.OneShot | GodotObject.ConnectFlags.Deferred));
    }

    private void ReviewPreset(ParticleEmitterPreset preset, string linkedPath, bool reviewAll)
    {
        string emitter = _selected;
        bool Current() => ProjectFileThumbnailRequest.Current(_dialog) && _model.actor_for_id(_actor.id) == _actor;
        bool ActorExists(string id) => _model.actor_for_id(id) != null;
        var working = preset.EditableCopy();
        var report = ParticlePresetDependencies.Audit(working, ActorExists);
        void Apply()
        {
            if (!Current()) return;
            _presetStatus.Text = working.Apply(_model, _actor, emitter, linkedPath) ? "Preset loaded." :
                "Select an emitter, check preset dependencies, or make room in the stack.";
        }
        // Embedded meshes and resolved local assets do not require a modal
        // confirmation on every load. Explicit Review remains available even
        // for healthy presets; warnings must always be acknowledged.
        if (!reviewAll && report.Warnings == 0 && !report.Truncated)
        {
            using (working) Apply();
            return;
        }
        var review = new ConfirmationDialog { Name = "ParticlePresetReview", Title = "Review preset dependencies", OkButtonText = "Apply preset",
            DialogHideOnOk = false };
        _dialog.AddChild(review);
        var body = new VBoxContainer { CustomMinimumSize = new Vector2(650, 330) };
        review.AddChild(body);
        var hint = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        body.AddChild(hint);
        var list = new ItemList { SizeFlagsVertical = Control.SizeFlags.ExpandFill, AllowReselect = true };
        body.AddChild(list);
        var details = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(0, 52) };
        body.AddChild(details);
        var relink = new Button { Text = "Relink selected reference…", Disabled = true };
        body.AddChild(relink);
        void RefreshReport()
        {
            report = ParticlePresetDependencies.Audit(working, ActorExists);
            hint.Text = $"{report.References.Length} direct references · {report.Warnings} warnings. " +
                (linkedPath.Length > 0 ? "Linked sources are read-only here; load a copy to relink." :
                    "Relinking changes the copy, including matching keyframes, not the saved preset.") +
                (report.Truncated ? " Audit limit reached; relink is disabled." : "") +
                " Scene actor bindings can be corrected in the emitter or graph editor after applying.";
            list.Clear();
            foreach (var item in report.References)
            {
                int index = list.AddItem($"{item.Status} · {item.Location} · {item.Path.GetFile()}");
                list.SetItemTooltip(index, item.Path);
                if (item.Status is ParticlePresetDependencies.State.Missing or ParticlePresetDependencies.State.SceneUnbound)
                    list.SetItemCustomFgColor(index, new Color("#e6a47c"));
            }
            details.Text = "Select a dependency to see the original reference.";
            relink.Disabled = true;
        }
        list.ItemSelected += index =>
        {
            var item = report.References[(int)index];
            details.Text = $"{item.Type} · {item.Status}\n{item.Path}";
            relink.Disabled = linkedPath.Length > 0 || report.Truncated || !item.Relinkable;
        };
        relink.Pressed += () =>
        {
            var selected = list.GetSelectedItems();
            if (selected.Length != 1 || linkedPath.Length > 0 || report.Truncated) return;
            var item = report.References[selected[0]];
            if (!item.Relinkable) return;
            var property = ActorProperty.create("preset_dependency", item.Type.ToString(), "");
            property.options["extensions"] = ParticlePresetDependencies.Extensions(item.Type);
            property.options["native_resource_types"] = new[] { ParticlePresetDependencies.NativeType(item.Type) };
            if (item.Type == ParticlePresetDependencies.Kind.Texture)
                property.options["raw_extensions"] = new[] { "png", "jpg", "jpeg", "webp", "bmp", "tga" };
            var picker = ActorProjectFilePicker.open(review, property, "Relink preset dependency", false);
            picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(path =>
            {
                if (!GodotObject.IsInstanceValid(review) || review.IsQueuedForDeletion() || !Current() ||
                    path.Length == 0 || path == ActorProjectFilePicker.EMPTY_RESOURCE) return;
                int count = ParticlePresetDependencies.Relink(working, item, picker._godot_resource_path(path));
                if (count == 0) details.Text = "Replacement is unavailable or incompatible; original reference preserved.";
                else { RefreshReport(); details.Text = $"Relinked {count} reference(s) in this copy."; }
            }), (uint)(GodotObject.ConnectFlags.OneShot | GodotObject.ConnectFlags.Deferred));
        };
        review.Confirmed += () => { Apply(); review.QueueFree(); };
        review.Canceled += review.QueueFree;
        review.TreeExiting += working.Dispose;
        RefreshReport();
        review.PopupCentered();
    }

    private void Change(Action<Settings> change, bool rebuild = false)
    {
        if (_editing || _model.actor_for_id(_actor.id) != _actor) return;
        using var current = Read();
        using var changed = current.Duplicate(true);
        change(changed);
        _editing = true;
        try { _model.edit_property(_actor, _definition, ParticleEmitterStack.Property, changed); }
        finally { _editing = false; }
        if (rebuild) Refresh();
    }

    private void ConvertRoutes(bool unsupportedOnly)
    {
        if (_actor.animation_tracks.Any(track => track.path is ["emitter_stack", "rows", _, "backend" or "render_mode"] ||
            unsupportedOnly && track.path is ["emitter_stack", "rows", _, "burst" or "spread" or "velocity" or "speed_randomness" or "shape" or "surface_normals"]))
        { _presetStatus.Text = "Remove animated backend/type switches (and mixed-route eligibility settings for repair), or convert all graph routes."; return; }
        int changedCount = 0;
        Change(stack => changedCount = ParticleEmitterStack.ConvertGraphRoutesToCpu(stack, _is2D, unsupportedOnly), true);
        _presetStatus.Text = changedCount > 0 ? $"Converted {changedCount} GPU emitter(s). CPU capacity and lifetime limits apply." :
            unsupportedOnly ? "No repairable unsupported GPU routes found. Cycles and incompatible CPU backend combinations still require manual edits." :
                "No compatible GPU routes to convert. Snapshot and historical CPU components must use one backend.";
    }

    private void Add(bool duplicate)
    {
        Change(stack =>
        {
            var order = Order(stack).ToList();
            if (order.Count >= ParticleEmitterStack.MaximumEmitters) return;
            using var rows = Rows(stack);
            using var row = duplicate && rows.TryGetValue(_selected, out var selected)
                ? selected.AsGodotDictionary().Duplicate(true)
                : ParticleEmitterStack.NewEmitter(_is2D, $"Emitter {order.Count + 1}");
            if (duplicate) row["title"] = row["title"].AsString() + " copy";
            _selected = ActorData.new_id();
            rows[_selected] = row;
            order.Add(_selected);
            stack["rows"] = rows;
            stack["order"] = order.ToArray();
        }, true);
    }

    private void AddPreset(int index)
    {
        Change(stack =>
        {
            var order = Order(stack).ToList();
            var emitters = ParticleEffectRecipes.Create(index, _is2D);
            try
            {
                if (order.Count + emitters.Length > ParticleEmitterStack.MaximumEmitters)
                {
                    _presetStatus.Text = "This effect needs more room in the emitter stack.";
                    return;
                }
                using var rows = Rows(stack);
                foreach (var emitter in emitters)
                {
                    string id = ActorData.new_id();
                    rows[id] = emitter;
                    order.Add(id);
                }
                _selected = order[^emitters.Length];
                stack["rows"] = rows;
                stack["order"] = order.ToArray();
                stack["base_enabled"] = false;
            }
            finally
            {
                foreach (var emitter in emitters) emitter.Dispose();
            }
        }, true);
    }

    private void Remove()
    {
        if (_editing || _model.actor_for_id(_actor.id) != _actor) return;
        using var original = Read();
        using var changed = original.Duplicate(true);
        using var rows = Rows(changed);
        if (!rows.Remove(_selected)) return;
        changed["rows"] = rows;
        changed["order"] = Order(changed).Where(id => id != _selected).ToArray();
        var before = _model.animation_snapshot(_actor);
        var after = new Godot.Collections.Array<ActorAnimationTrack>(before.Where(track =>
            track.path.Length < 4 || track.path[0] != ParticleEmitterStack.Property ||
            track.path[1] != "rows" || track.path[2] != _selected));
        _editing = true;
        try { _model.replace_emitter_state(_actor, original, changed, before, after); }
        finally { _editing = false; }
        Refresh();
    }

    private void Move(int delta)
    {
        Change(stack =>
        {
            var order = Order(stack);
            int from = Array.IndexOf(order, _selected), to = from + delta;
            if (from < 0 || to < 0 || to >= order.Length) return;
            (order[from], order[to]) = (order[to], order[from]);
            stack["order"] = order;
        }, true);
    }

    private void Set(string key, Variant value, bool rebuild = false)
    {
        string[] path = FieldPath(key);
        if (_actor.animation_track(path) != null)
        {
            _editing = true;
            try { _model.commit_animation_value(_actor, path, value); }
            finally { _editing = false; }
            return;
        }
        Change(stack =>
        {
            using var rows = Rows(stack);
            if (!rows.TryGetValue(_selected, out var item)) return;
            using var row = item.AsGodotDictionary();
            row[key] = value;
            ParticleAppearanceLinks.Override(row, key);
        }, rebuild);
    }

    private string[] FieldPath(string key) => new[] { ParticleEmitterStack.Property, "rows", _selected, key };

    private double LocalTime() => _model.clip_for_actor_id(_actor.id)?.local_time(_model.playhead_time) ?? 0;

    private void Refresh()
    {
        if (_editing || _dialog.IsQueuedForDeletion()) return;
        if (_model.actor_for_id(_actor.id) != _actor)
        {
            _dialog.QueueFree();
            return;
        }
        using var stack = Read();
        _base.SetPressedNoSignal(stack.GetValueOrDefault("base_enabled", true).AsBool());
        using var rows = Rows(stack);
        _list.Clear();
        foreach (string id in Order(stack))
        {
            if (!rows.TryGetValue(id, out var item) || item.VariantType != Variant.Type.Dictionary) continue;
            using var row = item.AsGodotDictionary();
            int index = _list.ItemCount;
            _list.AddItem(row.GetValueOrDefault("title", "Emitter").AsString());
            _list.SetItemMetadata(index, id);
            if (id == _selected) _list.Select(index);
        }
        if (_list.ItemCount > 0 && _list.GetSelectedItems().Length == 0)
        {
            _selected = _list.GetItemMetadata(0).AsString();
            _list.Select(0);
        }
        DrawFields();
    }

    private ActorTimelineEditor? FindTimelineEditor()
    {
        foreach (var node in _dialog.GetTree().GetNodesInGroup("actor_timeline_editors"))
            if (node is ActorTimelineEditor candidate && candidate.model == _model) return candidate;
        return null;
    }

    private void OpenSpriteBake()
    {
        if (DisplayServer.GetName() == "headless")
        { _presetStatus.Text = "A rendering viewport is required to bake a sprite sheet."; return; }
        var clip = _model.clip_for_actor_id(_actor.id);
        double duration = clip == null ? 4 : Math.Max(.1, Math.Abs(clip.duration * clip.playback_speed));
        if (!double.IsFinite(duration)) duration = 4;
        var dialog = new AcceptDialog { Title = "Bake particle visuals", OkButtonText = "Choose save location…" };
        _dialog.AddChild(dialog);
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(520, 455) };
        dialog.AddChild(scroll);
        var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scroll.AddChild(grid);
        SpinBox Field(string label, double initial, double min, double max, double step)
        {
            grid.AddChild(new Label { Text = label });
            var field = new SpinBox { MinValue = min, MaxValue = max, Step = step, Value = initial,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            grid.AddChild(field);
            return field;
        }
        var from = Field("Effect time from (s)", 0, 0, 60, .01);
        var to = Field("Effect time to (s)", Math.Min(3, duration), .01, 60, .01);
        var rate = Field("Frames per second", 24, 1, 30, 1);
        var size = Field("Frame width (px)", 256, 64, 512, 1);
        var height = Field("Frame height (px)", 256, 64, 512, 1);
        grid.AddChild(new Label { Text = "Output" });
        var output = new OptionButton();
        output.AddItem("Reusable sprite sheet"); output.AddItem("Transparent PNG sequence");
        output.AddItem("Linear HDR EXR sequence");
        output.SetItemDisabled(2, !ParticleSpriteBakeJob.SupportsHdrCapture);
        output.TooltipText = "HDR EXR requires Forward+ and floating-point viewport readback. PNG and sprite sheets work in both renderers.";
        output.Select(0); grid.AddChild(output);
        var columns = Field("Atlas columns (0 = auto)", 0, 0, 120, 1);
        var padding = Field("Atlas padding (px)", 1, 0, 16, 1);
        grid.AddChild(new Label { Text = "Atlas frame order" });
        var columnMajor = new CheckButton { Text = "Column-major" }; grid.AddChild(columnMajor);
        grid.AddChild(new Label { Text = "Render quality" });
        var supersample = new CheckButton { Text = "2× supersampling" }; grid.AddChild(supersample);
        grid.AddChild(new Label { Text = "Alpha encoding" });
        var unpremultiply = new CheckButton { Text = "Unpremultiply captured RGB",
            TooltipText = "Enable only when the renderer or custom shader produced premultiplied alpha." };
        grid.AddChild(unpremultiply);
        output.ItemSelected += index =>
        {
            columns.Editable = padding.Editable = index == 0;
            columnMajor.Disabled = index != 0;
        };
        var view = Field(_is2D ? "Canvas zoom" : "Orthographic view height", _is2D ? 1 : 6, .1, 100, .1);
        var centerX = Field("Capture center X", 0, -10000, 10000, .05);
        var centerY = Field("Capture center Y", _is2D ? 0 : .4, -10000, 10000, .05);
        SpinBox? centerZ = null, yaw = null, elevation = null, fov = null, distance = null;
        CheckButton? perspective = null;
        if (!_is2D)
        {
            centerZ = Field("Capture center Z", 0, -10000, 10000, .05);
            yaw = Field("Camera yaw (degrees)", 28.18, -360, 360, .01);
            elevation = Field("Camera elevation (degrees)", 15.82, -89, 89, .01);
            grid.AddChild(new Label { Text = "Projection" });
            perspective = new CheckButton { Text = "Perspective" }; grid.AddChild(perspective);
            fov = Field("Perspective FOV (degrees)", 50, 10, 120, .1);
            distance = Field("Camera distance", 6.6, .1, 1000, .1);
            fov.Editable = distance.Editable = false;
            perspective.Toggled += value => { fov.Editable = distance.Editable = value; view.Editable = !value; };
        }
        var pivotX = Field("Sprite pivot X (0–1)", .5, 0, 1, .01);
        var pivotY = Field("Sprite pivot Y (0–1)", .5, 0, 1, .01);
        grid.AddChild(new Label { Text = "Playback" });
        var playback = new OptionButton();
        foreach (string item in new[] { "Once", "Loop", "Ping-pong" }) playback.AddItem(item);
        playback.Select(0);
        grid.AddChild(playback);
        var explanation = new Label
        {
            Text = "Isolated transparent preview, up to 120 samples. Atlas: 32 MiB limit. PNG/EXR sequences write one frame at a time to a new <name>_frames folder with timing metadata. EXR uses floating-point linear viewport values, not raw lighting passes. Scene-dependent colliders, linked actors and historical physics are not supported in this preview. Native GPU replay remains bounded.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(0, 76)
        };
        grid.AddChild(explanation);
        grid.AddChild(new Control());
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            var options = new ParticleSpriteBakeJob.Options(from.Value, to.Value, (int)rate.Value,
                (int)size.Value, (float)view.Value, (KiwiSpriteSheet.Playback)playback.Selected,
                new Vector3((float)centerX.Value, (float)centerY.Value, (float)(centerZ?.Value ?? 0)),
                yaw != null && elevation != null ? new Vector2((float)yaw.Value, (float)elevation.Value) : null,
                new Vector2((float)pivotX.Value, (float)pivotY.Value), (int)height.Value, (int)columns.Value,
                (int)padding.Value, columnMajor.ButtonPressed, supersample.ButtonPressed ? 2 : 1,
                perspective?.ButtonPressed == true ? (float?)fov!.Value : null,
                perspective?.ButtonPressed == true ? (float?)distance!.Value : null,
                (ParticleSpriteBakeJob.OutputMode)output.Selected, unpremultiply.ButtonPressed);
            dialog.QueueFree();
            string problem = ParticleSpriteBakeJob.Validate(options);
            if (problem.Length > 0) { _presetStatus.Text = problem; return; }
            bool sequence = ParticleSpriteBakeJob.IsSequence(options.Output);
            string extension = ParticleSpriteBakeJob.Extension(options.Output);
            var save = ActorProjectResourceSaveDialog.open(_dialog,
                sequence ? "Choose " + extension.ToUpperInvariant() + " sequence base name" : "Save particle sprite sheet", _actor.display_name + " sprites",
                extension, false, Array.Empty<string>(), default);
            save.Connect(ActorProjectResourceSaveDialog.SignalName.finished, Callable.From<Settings>(async result =>
            {
                if (!ProjectFileThumbnailRequest.Current(_dialog) || result.GetValueOrDefault("cancelled", true).AsBool()) return;
                var progress = new AcceptDialog { Title = "Baking particle visuals", OkButtonText = "Cancel" };
                var message = new Label { Text = "Preparing preview…", CustomMinimumSize = new Vector2(340, 0) };
                progress.AddChild(message); _dialog.AddChild(progress);
                bool cancelled = false;
                progress.Confirmed += () => cancelled = true;
                progress.Canceled += () => cancelled = true;
                progress.PopupCentered();
                ulong version = _model.history.GetVersion();
                string error = await ParticleSpriteBakeJob.Run(_dialog, _actor, options, result["path"].AsString(),
                    () => !cancelled && ProjectFileThumbnailRequest.Current(_dialog) && _model.actor_for_id(_actor.id) == _actor &&
                        version == _model.history.GetVersion(),
                    text => { if (GodotObject.IsInstanceValid(message)) message.Text = text; });
                if (GodotObject.IsInstanceValid(progress)) progress.QueueFree();
                if (!ProjectFileThumbnailRequest.Current(_dialog)) return;
                _presetStatus.Text = error.Length == 0
                    ? sequence ? extension.ToUpperInvariant() + " frames and manifest saved to " + ParticleSpriteBakeJob.SequenceDirectory(result["path"].AsString())
                        : "Sprite sheet saved. Use it in an Image 2D actor or particle flipbook."
                    : error;
                if (error.Length == 0) LocalProjectFilesystem.update_root_folder();
            }), (uint)GodotObject.ConnectFlags.OneShot);
        };
        dialog.PopupCentered();
    }

    private bool AttachStackBake(ParticleStackBakeManifest manifest, ActorTimelineEditor editor)
    {
        if (_editing || _model.actor_for_id(_actor.id) != _actor || !GodotObject.IsInstanceValid(editor)) return false;
        using var original = Read();
        using var changed = original.Duplicate(true);
        if (!manifest.TryAttach(changed, _actor.id, ParticleCpuBakeDependencies.Signature(_model))) return false;
        _editing = true;
        try { _model.edit_property(_actor, _definition, ParticleEmitterStack.Property, changed); }
        finally { _editing = false; }
        Refresh();
        return true;
    }

    private void LoadStackBake()
    {
        var editor = FindTimelineEditor();
        if (editor == null) { _presetStatus.Text = "Select the scene timeline first."; return; }
        var property = ActorProperty.create("stack_motion_bake", "VFX stack manifest", "");
        property.options["extensions"] = new[] { "res", "tres" };
        property.options["native_resource_types"] = new[] { nameof(ParticleStackBakeManifest) };
        var picker = ActorProjectFilePicker.open(_dialog, property, "Load stack motion bake", false);
        picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(path =>
        {
            if (!ProjectFileThumbnailRequest.Current(_dialog) || path.Length == 0 || path == ActorProjectFilePicker.EMPTY_RESOURCE) return;
            using var loaded = ResourceLoader.Load(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            _presetStatus.Text = loaded is ParticleStackBakeManifest manifest && AttachStackBake(manifest, editor)
                ? "Compatible event and CPU caches attached in one edit. Other layers retain their own evaluators."
                : "Invalid, stale or different-actor stack bake; existing caches preserved.";
        }), (uint)(GodotObject.ConnectFlags.OneShot | GodotObject.ConnectFlags.Deferred));
    }

    private void OpenCpuBake(string emitterId)
    {
        bool group = emitterId.Length == 0;
        var editor = FindTimelineEditor();
        var clip = _model.clip_for_actor_id(_actor.id);
        if (editor == null || clip == null || !double.IsFinite(clip.duration) || clip.duration <= 0 ||
            !double.IsFinite(clip.start_time) || clip.start_time < 0)
        { _presetStatus.Text = "Select an active scene clip before baking motion."; return; }
        if (group)
        {
            using var stack = Read();
            if (!ParticleStackBakeManifest.CanCapture(stack))
            { _presetStatus.Text = "Add a fixed-step CPU emitter or an event graph before baking the stack."; return; }
        }
        var interval = new AcceptDialog { Title = group ? "Bake VFX event and motion stack" : "Bake CPU motion", OkButtonText = "Choose save location…" };
        _dialog.AddChild(interval);
        var fields = new VBoxContainer { CustomMinimumSize = new Vector2(390, 0) };
        interval.AddChild(fields);
        fields.AddChild(new Label { Text = group
            ? "Bake the graph schedule and capture every fixed-step CPU layer from the same scene samples (30/s, up to 30 s and 8 MiB total). Scene event sources remain live. Other layers keep native replay, procedural or group-physics evaluation."
            : "Scene-time interval (30 samples/s, up to 30 s and 8 MiB).", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        if (group)
        {
            using var stack = Read();
            using var rows = Rows(stack);
            foreach (string id in Order(stack).Distinct().Take(ParticleEmitterStack.MaximumEmitters))
            {
                if (!rows.TryGetValue(id, out var raw) || raw.VariantType != Variant.Type.Dictionary) continue;
                using var row = raw.AsGodotDictionary();
                fields.AddChild(new Label { Text = row.GetValueOrDefault("title", id).AsString() + " · " +
                    ParticleStackBakeManifest.Mode(row, _is2D), AutowrapMode = TextServer.AutowrapMode.WordSmart });
            }
        }
        SpinBox Bound(string label, double initial)
        {
            var row = new HBoxContainer();
            fields.AddChild(row);
            row.AddChild(new Label { Text = label, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
            var value = new SpinBox { MinValue = clip.start_time, MaxValue = clip.start_time + clip.duration, Step = .001, Value = initial };
            row.AddChild(value);
            return value;
        }
        var from = Bound("From (s)", clip.start_time);
        var to = Bound("To (s)", Math.Min(clip.start_time + clip.duration, clip.start_time + 10));
        interval.Canceled += interval.QueueFree;
        interval.Confirmed += () =>
        {
            double start = from.Value, end = to.Value;
            interval.QueueFree();
            if (end <= start || end - start > ParticleCpuBake.MaximumDuration)
            { _presetStatus.Text = "Choose a positive interval of at most 30 seconds."; return; }
            var save = ActorProjectResourceSaveDialog.open(_dialog, group ? "Save VFX stack manifest" : "Save CPU motion bake",
                _actor.display_name + (group ? " motion stack" : " motion"), "res", false, Array.Empty<string>(), default);
            save.Connect(ActorProjectResourceSaveDialog.SignalName.finished, Callable.From<Settings>(async result =>
            {
                if (!ProjectFileThumbnailRequest.Current(_dialog) || result.GetValueOrDefault("cancelled", true).AsBool()) return;
                string path = result["path"].AsString();
                _presetStatus.Text = "Baking CPU motion…";
                void Progress(string text) { if (GodotObject.IsInstanceValid(_presetStatus)) _presetStatus.Text = text; }
                if (group)
                {
                    var batch = await ParticleCpuBakeJob.RunStack(_dialog, editor, _actor, start, end, path, Progress);
                    if (!ProjectFileThumbnailRequest.Current(_dialog)) return;
                    if (batch.Manifest is not { } manifest) { _presetStatus.Text = batch.Error; return; }
                    _presetStatus.Text = AttachStackBake(manifest, editor)
                        ? $"Saved and attached {manifest.bakes.Count} CPU layer caches and {(manifest.graph_bake.Count > 0 ? "an event schedule" : "no event graph")}; other layers remain independent."
                        : "Manifest saved, but scene changed before attachment.";
                    LocalProjectFilesystem.update_root_folder();
                    return;
                }
                var outcome = await ParticleCpuBakeJob.Run(_dialog, editor, _actor, emitterId, start, end, path, Progress);
                if (!ProjectFileThumbnailRequest.Current(_dialog)) return;
                _presetStatus.Text = outcome.Error;
                if (outcome.Bake is not { } bake) return;
                Change(stack =>
                {
                    using var rows = Rows(stack);
                    if (!rows.TryGetValue(emitterId, out var raw)) return;
                    using var row = raw.AsGodotDictionary();
                    row[ParticleCpuBake.Field] = bake;
                }, true);
                _presetStatus.Text = "Motion bake saved; procedural settings retained.";
                LocalProjectFilesystem.update_root_folder();
            }), (uint)GodotObject.ConnectFlags.OneShot);
        };
        interval.PopupCentered();
    }

    private void DrawFields()
    {
        _rebuilding = true;
        foreach (Node child in _fields.GetChildren())
        {
            _fields.RemoveChild(child);
            child.QueueFree();
        }
        _rebuilding = false;
        using var stack = Read();
        using var rows = Rows(stack);
        if (!rows.TryGetValue(_selected, out var item)) return;
        using var authoredValues = item.AsGodotDictionary();
        using var values = ParticleAppearanceLinks.EffectiveRow(authoredValues, _is2D);
        using var defaults = ParticleEmitterStack.NewEmitter(_is2D, "Emitter");
        Variant Get(string key) => ActorAnimation.sampled_value(_actor, FieldPath(key), LocalTime(),
            values.GetValueOrDefault(key, defaults[key]));
        HBoxContainer Row(string label)
        {
            var row = new HBoxContainer();
            _fields.AddChild(row);
            row.AddChild(new Label { Text = label, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
            return row;
        }
        void AddKey(Control row, string key, string label, bool stepped = false)
        {
            string[] path = FieldPath(key);
            Variant fallback = values.GetValueOrDefault(key, defaults[key]);
            string title = values.GetValueOrDefault("title", "Emitter").AsString();
            string emitterId = _selected;
            var button = new Button
            {
                Text = _actor.animation_track(path) == null ? "◇" : "◆",
                TooltipText = "Insert a keyframe at the timeline playhead"
            };
            row.AddChild(button);
            button.Pressed += () =>
            {
                if (_editing || emitterId != _selected || _model.actor_for_id(_actor.id) != _actor) return;
                _editing = true;
                try
                {
                    var value = ActorAnimation.sampled_value(_actor, path, LocalTime(), fallback);
                    _model.add_keyframe(_actor, path, $"Emitters / {title} / {label}", value, stepped);
                    button.Text = "◆";
                }
                finally { _editing = false; }
            };
        }
        void Toggle(string key, string label)
        {
            var input = new CheckButton { ButtonPressed = Get(key).AsBool() };
            var row = Row(label);
            row.AddChild(input);
            AddKey(row, key, label, true);
            input.Toggled += active => Set(key, active, key is "wave_physics" or "canvas_streak" or "dissolve_source" or "burst");
        }
        void Number(string key, string label, double minimum, double maximum, double step)
        {
            var input = new DragNumber { MinValue = minimum, MaxValue = maximum, Step = step, CustomMinimumSize = new Vector2(90, 0) };
            input.SetValueNoSignal(Get(key).AsDouble());
            var row = Row(label);
            row.AddChild(input);
            bool integer = key is "amount" or "seed" or "cpu_collision_mask" or "trail_sections" or "trail_subdivisions" or "wave_mask" or "bolt_branches" or "bolt_segments" or "bolt_seed" or "bolt_damage_mask" or ParticleRenderOrder.PriorityField;
            AddKey(row, key, label, integer);
            void Commit(double value) => Set(key, integer ? Variant.From((long)value) : Variant.From(value));
            input.ValueChanged += value => { if (!input.Get("dragging").AsBool()) Commit(value); };
            input.Connect("drag_committed", Callable.From<double>(Commit));
        }
        void VectorField(string key, string label)
        {
            var row = Row(label);
            var initial = Get(key).AsVector3();
            for (int axis = 0; axis < (_is2D ? 2 : 3); axis++)
            {
                int component = axis;
                var input = new DragNumber { MinValue = -10000, MaxValue = 10000, Step = .01, Prefix = "XYZ"[axis].ToString(), CustomMinimumSize = new Vector2(65, 0) };
                input.SetValueNoSignal(initial[axis]);
                row.AddChild(input);
                void Commit(double value)
                {
                    using var now = Read();
                    using var allRows = Rows(now);
                    if (!allRows.TryGetValue(_selected, out var current)) return;
                    using var emitter = current.AsGodotDictionary();
                    var next = ActorAnimation.sampled_value(_actor, FieldPath(key), LocalTime(),
                        emitter.GetValueOrDefault(key, initial)).AsVector3();
                    next[component] = (float)value;
                    Set(key, next);
                }
                input.ValueChanged += value => { if (!input.Get("dragging").AsBool()) Commit(value); };
                input.Connect("drag_committed", Callable.From<double>(Commit));
            }
            AddKey(row, key, label);
        }
        OptionButton Choice(string key, string label, params string[] choices)
        {
            var input = new OptionButton();
            for (int i = 0; i < choices.Length; i++)
                input.AddItem(choices[i], key == "render_mode" && _is2D && i == 2 ? ParticleBolt.LayerKind : i);
            input.Select(Math.Max(0, input.GetItemIndex(Get(key).AsInt32())));
            var row = Row(label);
            row.AddChild(input);
            AddKey(row, key, label, true);
            input.ItemSelected += index => Set(key, input.GetItemId((int)index), key is "trail" or "collision" or "render_mode" or "mesh" or "shape" or "backend" or "dissolve_mode" or "appearance_style");
            return input;
        }
        if (ParticleAppearanceLinks.IsLinked(authoredValues))
        {
            string shared = authoredValues.GetValueOrDefault(ParticleAppearanceLinks.PathField, "").AsString();
            using var linkedStyle = ParticleAppearanceLinks.Source(authoredValues, _is2D);
            _fields.AddChild(new Label { Text = (linkedStyle == null ? "Missing preset (using local snapshot): " : "Linked appearance: ") + shared.GetFile(),
                AutowrapMode = TextServer.AutowrapMode.WordSmart });
            var overrides = authoredValues.GetValueOrDefault(ParticleAppearanceLinks.OverridesField, Array.Empty<string>()).AsStringArray();
            _fields.AddChild(new Label { Text = $"{overrides.Length} local style overrides; local keyframes take precedence." });
            void EditLink(Action<Settings> action) => Change(current =>
            {
                using var all = Rows(current);
                if (!all.TryGetValue(_selected, out var raw)) return;
                using var row = raw.AsGodotDictionary();
                action(row);
            }, true);
            Button(_fields, "Reset appearance overrides", "Follow the current source values again; preserve local keyframes",
                () => EditLink(row => row[ParticleAppearanceLinks.OverridesField] = Array.Empty<string>()));
            Button(_fields, "Make appearance unique", "Copy the effective style and detach its source",
                () => EditLink(row => ParticleAppearanceLinks.MakeUnique(row, _is2D)));
            Button(_fields, "Save linked appearance variant…", "Save only local style overrides with a shared base",
                () => SavePreset(true, true, true));
        }
        var name = new LineEdit { Text = Get("title").AsString(), MaxLength = 64, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _fields.AddChild(name);
        string emitterId = _selected;
        string previousName = name.Text;
        void Rename()
        {
            string title = name.Text.Trim();
            if (!_rebuilding && emitterId == _selected && !_dialog.IsQueuedForDeletion() && title.Length > 0 && title != previousName)
            {
                previousName = title;
                Set("title", title, true);
            }
        }
        name.TextSubmitted += _ => Rename();
        name.FocusExited += () => { if (GodotObject.IsInstanceValid(name) && !_dialog.IsQueuedForDeletion() && _list.GetSelectedItems().Length > 0) Rename(); };
        Choice("render_mode", "Layer type", _is2D ? new[] { "Particles", "Expanding ring", "Lightning bolt" } :
            new[] { "Particles", "Expanding ring", "Spherical wavefront", "Lightning bolt" });
        Toggle("enabled", "Enabled");
        int mode = Get("render_mode").AsInt32();
        if (mode == ParticleBolt.LayerKind)
        {
            Number("start", "Start (s)", 0, 86400, .01);
            Number("end", "End (s), −1 for full clip", -1, 86400, .01);
            Number("lifetime", "Duration (s)", .05, 30, .01);
            Toggle("bolt_continuous", "Continuous arc");
            Number("bolt_repeat", "Repeat interval (s), 0 for a single strike", 0, 120, .05);
            Number("bolt_fade_in", "Fade in (s)", 0, 30, .01);
            Number("bolt_fade_out", "Fade out (s), −1 for automatic", -1, 30, .01);
            Number("bolt_pulse_rate", "Pulse rate (Hz)", 0, 60, .05);
            Number("bolt_pulse_depth", "Pulse depth", 0, 1, .01);
            Number("bolt_pulse_phase", "Pulse phase (cycles)", 0, 1, .01);
            VectorField("offset", "Start point");
            ActorEndpoint("bolt_start_actor", "Attach start");
            VectorField("bolt_end", "End point");
            ActorEndpoint("bolt_end_actor", "Attach end");
            BoltTargets();
            Number("size", "Bolt width", .001, 1000, .01);
            Number("bolt_branches", "Branches", 0, 6, 1);
            Number("bolt_branch_length", "Branch length", .1, 3, .01);
            Number("bolt_segments", "Main segments", 8, 64, 1);
            Number("bolt_bend", "Arc bend", -1, 1, .01);
            Number("bolt_roughness", "Jitter", 0, 1, .01);
            Number("bolt_flicker", "Flicker rate (Hz)", 0, 60, .25);
            Number("bolt_seed", "Variation seed", int.MinValue, int.MaxValue, 1);
            ColorField("color", "Bolt color");
            Number("bolt_brightness", "Bolt brightness", 0, 8, .05);
            if (!_is2D)
            {
                Number("bolt_light_energy", "Flash energy", 0, 32, .05);
                Number("bolt_damage_energy", "Destruction energy / strike (0 = visual only)", 0, 100000, .1);
                Number("bolt_damage_mask", "Strike collision layer mask", 0, int.MaxValue, 1);
                _fields.AddChild(new Label { Text = "Damage is deposited on the first physics collider along the strike. Enable impact-driven destruction on that actor. Continuous arcs strike once at onset; repeated bolts strike once per pulse.", AutowrapMode = TextServer.AutowrapMode.WordSmart });
            }
            return;
        }
        bool IsEndpoint(ActorData candidate) => candidate.id != _actor.id &&
            candidate.get_value("position").VariantType == (_is2D ? Variant.Type.Vector2 : Variant.Type.Vector3);

        void BoltTargets()
        {
            var selected = new HashSet<string>(Get("bolt_targets").AsStringArray(), StringComparer.Ordinal);
            var menu = new MenuButton
            {
                Text = selected.Count > 0 ? $"Choose targets ({selected.Count})" : "Choose targets…",
                TooltipText = "Use the nearest active checked actor inside the radius. The attached end or local point is the fallback."
            };
            Row("Automatic end target").AddChild(menu);
            var popup = menu.GetPopup();
            popup.AddItem("Clear targets", 0);
            popup.SetItemDisabled(0, selected.Count == 0);
            popup.AddSeparator();
            var candidates = _model.actors.Where(IsEndpoint).ToArray();
            for (int i = 0; i < candidates.Length; i++)
            {
                string id = candidates[i].id;
                popup.AddCheckItem(candidates[i].display_name, i + 1);
                int index = popup.ItemCount - 1;
                bool contains = selected.Contains(id);
                popup.SetItemChecked(index, contains);
                popup.SetItemDisabled(index, !contains && selected.Count >= 32);
            }
            popup.IdPressed += picked =>
            {
                if (picked == 0) selected.Clear();
                else if (picked > 0 && picked <= candidates.Length)
                {
                    string id = candidates[(int)picked - 1].id;
                    if (!selected.Remove(id) && selected.Count < 32) selected.Add(id);
                }
                Set("bolt_targets", selected.OrderBy(id => id, StringComparer.Ordinal).ToArray(), true);
            };
            if (selected.Count > 0)
                Number("bolt_target_radius", "Target radius (local units)", .01, 10000, .01);
        }

        void ActorEndpoint(string key, string label, string? onlyType = null, bool deformable = false)
        {
            var input = new OptionButton { FitToLongestItem = false, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(130, 0), TooltipText = "Use the local point when the linked actor is outside its clip." };
            input.AddItem(onlyType == null && !deformable ? "Local point" : "None");
            input.SetItemMetadata(0, "");
            input.Select(0);
            string linked = Get(key).AsString();
            foreach (var candidate in _model.actors)
            {
                if (!IsEndpoint(candidate) || onlyType != null && candidate.type_id.ToString() != onlyType) continue;
                if (deformable)
                {
                    using var settings = KiwiPhysicsSettings.authored(candidate);
                    if (settings["type"].AsInt32() is not (1 or 4 or 5)) continue;
                }
                input.AddItem(candidate.display_name);
                int index = input.ItemCount - 1;
                input.SetItemMetadata(index, candidate.id);
                if (candidate.id == linked) input.Select(index);
            }
            if (linked.Length > 0 && input.Selected <= 0)
            {
                input.AddItem("Unavailable actor");
                input.SetItemMetadata(input.ItemCount - 1, linked);
                input.SetItemDisabled(input.ItemCount - 1, true);
                input.Select(input.ItemCount - 1);
            }
            Row(label).AddChild(input);
            input.ItemSelected += index => Set(key, input.GetItemMetadata((int)index), true);
        }
        if (mode == 1 || mode == 2 && !_is2D)
        {
            Number("start", "Start (s)", 0, 86400, .01);
            Number("end", "End (s), −1 for full clip", -1, 86400, .01);
            Number("lifetime", "Duration (s)", .05, 30, .01);
            Number("radius", "Initial radius", .001, 10000, .01);
            Number("velocity", "Expansion speed", 0, 10000, .01);
            Number("size", "Wave width", .001, 10000, .01);
            VectorField("offset", "Offset");
            ColorField("color", "Wave color");
            Number("wave_refraction", "Air distortion (px)", 0, 48, .25);
            if (!_is2D)
            {
                Toggle("wave_physics", "Push dynamic bodies");
                if (Get("wave_physics").AsBool())
                {
                    Number("wave_impulse", "Impulse", 0, 10000, .1);
                    Number("wave_falloff", "Falloff", 0, 8, .05);
                    Toggle("wave_shape_contact", "Detect collider surface");
                    Toggle("wave_fluid", "Affect fluid particles");
                    Toggle("wave_powder", "Affect granular particles");
                    Number("wave_occlusion", "Obstacle attenuation", 0, 1, .05);
                    Number("wave_mask", "Collision mask", 0, uint.MaxValue, 1);
                }
            }
            return;
        }
        Choice("backend", "Simulation backend", _is2D ? new[] { "Native GPU", "CPU collision / fixed-step" } :
            new[] { "Native GPU", "CPU collision / fixed-step", "CPU timeline physics" });
        bool historical = !_is2D && Get("backend").AsInt32() == 2;
        bool cpu = historical || Get("backend").AsInt32() == 1;
        if (cpu)
        {
            _fields.AddChild(new Label
            {
                Text = historical ? "Timeline physics: world-space particles use fixed-step collider and wind history. 128 particles per layer, 512 across the scene; use the scene physics bake for coupled motion. Enable physics on target colliders. Positive-speed clips; historical CPU-to-CPU graph routes support spawn, death, collision and interval events. Linked source dissolve uses the other CPU backend." :
                    "CPU: up to 128 particles per layer (512 per actor), 8 s lifetime; collision and history trails. 3D world-space emission samples authored birth poses. Moving colliders and wind use scene snapshots. CPU flipbooks and history trails can render together.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            });
        }
        Toggle("burst", "Single burst");
        if (!cpu && Get("burst").AsBool())
        {
            Toggle("overlap_bursts", "Keep overlapping graph bursts");
            _fields.AddChild(new Label { Text = "Up to five concurrent bursts per emitter within the shared GPU particle budget. Native secondary chains keep their original single-emitter behavior.", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        }
        if (!historical && (!cpu || !_is2D)) Toggle("local", "Follow actor");
        Number("start", "Start (s)", 0, 86400, .01);
        Number("end", "End (s), −1 for full clip", -1, 86400, .01);
        Number("amount", "Capacity", 1, cpu ? ParticleCpuMotion.MaximumParticles : 4096, 1);
        Number("rate", "Particles/s (−1 = capacity / lifetime; capped by capacity)", -1, 100000, .1);
        Number("lifetime", "Lifetime (s)", .05, cpu ? ParticleCpuMotion.MaximumLifetime : 30, .01);
        if (cpu && !historical)
        {
            var saved = values.GetValueOrDefault(ParticleCpuBake.Field, default(Variant)).AsGodotObject() as ParticleCpuBake;
            if (saved != null)
            {
                var timeline = FindTimelineEditor();
                bool current = timeline != null && saved.dependency == ParticleCpuBakeDependencies.Current(timeline);
                _fields.AddChild(new Label
                {
                    Text = current ? $"Motion bake: {saved.from:0.00}–{saved.to:0.00} s · {saved.FrameCount} samples" :
                        "Motion bake is stale; live CPU evaluation is used.",
                    AutowrapMode = TextServer.AutowrapMode.WordSmart
                });
                Button(_fields, "Clear motion bake", "Keep procedural settings; remove only the attached bake", () =>
                {
                    Change(stack =>
                    {
                        using var all = Rows(stack);
                        if (!all.TryGetValue(_selected, out var raw)) return;
                        using var row = raw.AsGodotDictionary();
                        row.Remove(ParticleCpuBake.Field);
                    }, true);
                });
            }
            Button(_fields, "Bake CPU motion…", "Sample this emitter over a timeline interval into a reusable binary resource",
                () => OpenCpuBake(_selected));
        }
        Number("lifetime_randomness", "Lifetime variation", 0, .99, .01);
        Number("emission_randomness", "Spawn timing variation", 0, 1, .01);
        Number("seed", "Random seed (−1 = automatic)", -1, int.MaxValue, 1);
        if (_is2D) Choice("shape", "Emission shape", "Point", "Disc", "Ring", "Box", "Line");
        else Choice("shape", "Emission shape", "Point", "Sphere", "Sphere surface", "Box", "Mesh surface", "Ring", "Mesh volume", "Cylinder", "Line");
        int shape = Get("shape").AsInt32();
        Number("radius", "Shape radius", .001, 10000, .01);
        if (shape == 3) VectorField("box_extents", "Box half extents (zero = radius)");
        if ((_is2D && shape == 4) || (!_is2D && shape == 8)) Number("line_length", "Line length", .001, 10000, .01);
        if (!_is2D && shape is 5 or 7) VectorField("ring_axis", "Ring/cylinder axis");
        if (!_is2D && shape == 7) Number("ring_height", "Cylinder height", .001, 10000, .01);
        if ((_is2D && shape == 2) || (!_is2D && shape == 5)) Number("ring_inner_ratio", "Inner radius fraction", 0, .9999, .001);
        if (!_is2D && shape is 4 or 6)
        {
            string sourceId = _selected;
            var rawMesh = values.GetValueOrDefault("emission_mesh", default(Variant));
            var mesh = rawMesh.VariantType == Variant.Type.Object ? rawMesh.AsGodotObject() as Mesh : null;
            var source = new Button
            {
                Text = mesh == null ? "Choose mesh…" : mesh.ResourcePath.Length == 0 ? mesh.GetClass() : mesh.ResourcePath.GetFile(),
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                CustomMinimumSize = new Vector2(120, 0),
                TooltipText = "Mesh volume needs a closed mesh. Mesh surface also works with open surfaces."
            };
            Row("Emission mesh").AddChild(source);
            source.Pressed += () =>
            {
                var property = ActorProperty.create("emission_mesh", "Emission mesh", "");
                property.options["extensions"] = new[] { "tres", "res", "mesh" };
                property.options["native_resource_types"] = new[] { "Mesh" };
                var picker = ActorProjectFilePicker.open(_dialog, property, "Choose an emission mesh", false);
                picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(path =>
                {
                    if (sourceId != _selected || path.Length == 0 || _dialog.IsQueuedForDeletion()) return;
                    if (path == ActorProjectFilePicker.EMPTY_RESOURCE)
                    {
                        Set("emission_mesh", default, true);
                        return;
                    }
                    var asset = ResourceLoader.Load(picker._godot_resource_path(path), "Mesh") as Mesh;
                    if (asset != null) Set("emission_mesh", asset, true);
                }), (uint)GodotObject.ConnectFlags.OneShot);
            };
            Toggle("surface_normals", "Emit along surface normal");
        }
        if (cpu && !historical)
        {
            var source = new OptionButton { FitToLongestItem = false, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(150, 0), TooltipText = "Sample the evaluated surface of a linked actor. Overrides the emitter's ordinary shape." };
            source.AddItem("Use emitter shape"); source.SetItemMetadata(0, ""); source.Select(0);
            string linked = Get("emission_actor").AsString();
            foreach (var candidate in _model.actors)
            {
                if (candidate.id == _actor.id) continue;
                string type = candidate.type_id.ToString();
                if (_is2D ? type is not ("basic_shape_2d" or "image_2d" or "video_2d") : type is not ("basic_shape" or "basic_mesh" or "image_3d")) continue;
                source.AddItem(candidate.display_name);
                int index = source.ItemCount - 1;
                source.SetItemMetadata(index, candidate.id);
                if (candidate.id == linked) source.Select(index);
            }
            if (linked.Length > 0 && source.Selected == 0)
            {
                source.AddItem("Unavailable actor"); source.SetItemMetadata(source.ItemCount - 1, linked);
                source.SetItemDisabled(source.ItemCount - 1, true); source.Select(source.ItemCount - 1);
            }
            Row("Surface source actor").AddChild(source);
            source.ItemSelected += index => Set("emission_actor", source.GetItemMetadata((int)index), true);
            if (linked.Length > 0)
            {
                Toggle("surface_normals", "Emit along sampled surface normals");
                Toggle("dissolve_source", "Synchronized source disintegration");
                if (Get("dissolve_source").AsBool())
                {
                    Number("dissolve_duration", "Dissolve duration (s)", .05, 30, .01);
                    Choice("dissolve_axis", "Dissolve axis", _is2D ? new[] { "X", "Y" } : new[] { "X", "Y", "Z" });
                    Toggle("dissolve_reverse", "Reverse dissolve direction");
                    Choice("dissolve_mode", "Dissolve pattern", new[] { "Plane", "Noise", "Plane + noise", "Image mask", "Plane + image mask" });
                    int pattern = Get("dissolve_mode").AsInt32();
                    if (pattern is 1 or 2) Number("dissolve_noise_scale", "Noise frequency across source", 1, 64, .1);
                    if (pattern is 2 or 4) Number("dissolve_noise_mix", "Pattern blend", 0, 1, .01);
                    if (pattern is 3 or 4)
                    {
                        TrailAsset("dissolve_mask", "Projected mask texture", true);
                        Choice("dissolve_mask_channel", "Mask channel", new[] { "Luminance", "Red", "Green", "Blue", "Alpha" });
                        Toggle("dissolve_mask_invert", "Invert mask");
                    }
                    Number("dissolve_edge_width", "Glowing edge fraction", 0, .5, .005);
                    ColorField("dissolve_edge_color", "Dissolve edge color");
                    _fields.AddChild(new Label { Text = "Disintegration uses the same plane, seeded noise or projected mask threshold for source visibility and fragment births. Imported masks are bounded to 256×256 samples; missing masks use a plane. Compatible custom shaders are copied non-destructively; unsupported multi-pass or clip-space shaders stay unchanged. Skin samples use the evaluated pose.", AutowrapMode = TextServer.AutowrapMode.WordSmart });
                }
            }
        }
        VectorField("offset", "Local position");
        VectorField("direction", "Direction");
        Number("spread", "Spread (°)", 0, 180, .1);
        Number("velocity", "Speed", 0, 5000, .01);
        Number("speed_randomness", "Speed variation", 0, 1, .01);
        VectorField("gravity", "Gravity");
        VectorField("force", "Directional acceleration");
        VectorField("physical_force", "Directional force (force / mass)");
        Number("mass", "Particle mass", .001, 10000, .01);
        Number("radial_accel", "Radial acceleration", -1000, 1000, .01);
        Number("tangential_accel", "Tangential acceleration", -1000, 1000, .01);
        if (_is2D) Number("orbit_velocity", "Orbit speed (revolutions/s)", -20, 20, .01);
        Number("wind_influence", "Environment wind influence", 0, 20, .01);
        Number("damping", "Damping", 0, 100, .01);
        Number("turbulence", "Turbulence", 0, 100, .01);
        Number("turbulence_scale", "Turbulence scale", .001, 100, .01);
        if (!_is2D && !cpu) Toggle("use_attractors", "Scene force volumes");
        bool collisionAvailable = cpu || !_is2D || ParticleEmitterStack.SupportsCanvasCollision;
        var collision = Choice("collision", cpu ? "Swept CPU collision" : _is2D ? "Shape collision" : "GPU collision",
            cpu ? new[] { "Off", "Bounce and slide", "Hide on contact", "Stick on contact" } :
                new[] { "Off", "Bounce and slide", "Hide on contact" });
        if (cpu && Get("collision").AsInt32() > 0) Number("cpu_collision_mask", historical ? "Physics collision layer mask" : "CPU collision layer mask (authored shapes use layer 1)", 0, int.MaxValue, 1);
        if (historical)
        {
            Toggle("cpu_self_collision", "Particle contacts (within and between enabled CPU timeline emitters)");
            if (Get("collision").AsInt32() == 1) Toggle("cpu_rigid_feedback", "Transfer contact impulse to rigid bodies");
            ActorEndpoint("cpu_fog_actor", "Smoke / fog simulation target", "fog_volume");
            Number("cpu_fog_mass_rate", "Fog mass / live particle / second", 0, 10, .01);
            Number("cpu_fog_velocity", "Fog inherits particle velocity", 0, 4, .05);
            Number("cpu_fog_temperature", "Fire / smoke temperature", 0, 1, .01);
            ActorEndpoint("cpu_fluid_actor", "Liquid interaction target", "fluid");
            Number("cpu_fluid_drag", "Liquid drag (1/s)", 0, 100, .1);
            Number("cpu_fluid_buoyancy", "Liquid buoyancy ratio", 0, 10, .05);
            Toggle("cpu_fluid_feedback", "Transfer momentum back to live liquid");
            if (Get("collision").AsInt32() > 0)
            {
                ActorEndpoint("cpu_powder_actor", "Granular collision target", "powder");
                ActorEndpoint("cpu_deformable_actor", "Cloth / rope / soft-body target", deformable: true);
                if (Get("collision").AsInt32() == 1)
                {
                    Toggle("cpu_powder_feedback", "Transfer impulse / dislodge powder");
                    Toggle("cpu_deformable_feedback", "Transfer impulse to unpinned deformable points");
                }
            }
        }
        collision.Disabled = !collisionAvailable;
        if (!collisionAvailable) collision.TooltipText = "2D shape collision is available in Forward+.";
        if (collisionAvailable && Get("collision").AsInt32() > 0)
            Number("collision_size", "Collision size multiplier", .01, 20, .01);
        if (collisionAvailable && Get("collision").AsInt32() == 1)
        {
            Number("bounce", "Bounce", 0, 1, .01);
            Number("friction", "Collision friction", 0, 1, .01);
        }
        if (!_is2D)
        {
            Choice("mesh", "Particle geometry", "Sphere", "Billboard", "Box", "Velocity streak");
            if (Get("mesh").AsInt32() == 3) Number("streak_length", "Streak length", .5, 100, .05);
        }
        else
        {
            Toggle("canvas_streak", "Velocity streak (without sheet or trail)");
            if (Get("canvas_streak").AsBool()) Number("streak_length", "Streak length", .5, 100, .05);
        }
        if (ParticleEmitterStack.SupportsTrails || cpu)
        {
            Choice("trail", "Particle trail", _is2D ? new[] { "Off", "Ribbon" } : new[] { "Off", "Ribbon", "Tube" });
            if (Get("trail").AsInt32() > 0)
            {
                Number("trail_time", "Trail duration (s)", .01, 10, .01);
                Number("trail_sections", "Trail sections", 2, cpu ? ParticleCpuMotion.MaximumTrailSections : 24, 1);
                if (cpu)
                {
                    Number("trail_width", "Trail width multiplier", .01, 20, .01);
                    Number("trail_tail_width", "Tail width multiplier", 0, 1, .01);
                    Number("trail_taper", "Taper exponent", .1, 8, .05);
                    if (!_is2D)
                    {
                        if (Get("trail").AsInt32() == 1)
                            Choice("trail_ribbon_shape", "Ribbon profile", "Camera facing", "Flat", "Crossed");
                        TrailAsset("trail_material", "Trail material (albedo, PBR, emission)", image: false);
                    }
                    TrailAsset("trail_texture", "Trail texture", image: true);
                    Number("trail_repeat", "Texture repeats along trail", .1, 64, .1);
                    ColorField("trail_head_tint", "Trail head tint and opacity");
                    ColorField("trail_tail_tint", "Trail tail tint and opacity");
                }
                else if (_is2D)
                {
                    Number("trail_subdivisions", "Section subdivisions", 1, 6, 1);
                }
                else
                {
                    Number("trail_width", "Trail width", .01, 20, .01);
                    Number("trail_tail_width", "Tail width multiplier", 0, 1, .01);
                    Number("trail_taper", "Taper exponent", .1, 8, .05);
                    if (Get("trail").AsInt32() == 1)
                        Choice("trail_ribbon_shape", "Ribbon profile", "Default", "Flat", "Crossed");
                    TrailAsset("trail_material", "Trail material", image: false);
                    TrailAsset("trail_texture", "Trail texture", image: true);
                    Number("trail_repeat", "Texture repeats along trail", .1, 64, .1);
                    ColorField("trail_head_tint", "Trail head tint and opacity");
                    ColorField("trail_tail_tint", "Trail tail tint and opacity");
                }
            }
        }
        void TrailAsset(string field, string label, bool image, bool shader = false)
        {
            string emitter = _selected;
            string texture = Get(field).AsString();
            var row = Row(label);
            string prompt = image ? "Choose texture…" : "Choose material…";
            var source = new Button
            {
                Text = texture.Length == 0 ? prompt : texture.GetFile(),
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                CustomMinimumSize = new Vector2(90, 0),
                TooltipText = texture
            };
            row.AddChild(source);
            source.Pressed += () =>
            {
                var property = ActorProperty.create(field, label, "");
                property.options["extensions"] = image
                    ? new[] { "png", "jpg", "jpeg", "webp", "bmp", "tga", "tres", "res" } : new[] { "tres", "res" };
                if (image) property.options["raw_extensions"] = new[] { "png", "jpg", "jpeg", "webp", "bmp", "tga" };
                property.options["native_resource_types"] = new[] { image ? nameof(Texture2D) : shader ? nameof(ShaderMaterial) : nameof(StandardMaterial3D) };
                var picker = ActorProjectFilePicker.open(_dialog, property, prompt, false);
                picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(path =>
                {
                    if (emitter != _selected || path.Length == 0 || _dialog.IsQueuedForDeletion()) return;
                    Set(field, path == ActorProjectFilePicker.EMPTY_RESOURCE ? "" : picker._godot_resource_path(path), true);
                }), (uint)GodotObject.ConnectFlags.OneShot);
            };
        }
        Number("angle_min", "Initial angle minimum (°)", -360, 360, .1);
        Number("angle_max", "Initial angle maximum (°)", -360, 360, .1);
        Number("spin_min", "Spin minimum (°/s)", -720, 720, .1);
        Number("spin_max", "Spin maximum (°/s)", -720, 720, .1);
        Number("size", "Particle size", .001, 500, .01);
        Number("size_randomness", "Size variation", 0, .99, .01);
        Number("end_size", "End size multiplier", .01, 4, .01);
        void ColorField(string key, string label)
        {
            var color = new ColorPickerButton { Color = Get(key).AsColor(), CustomMinimumSize = new Vector2(90, 0) };
            var row = Row(label);
            row.AddChild(color);
            AddKey(row, key, label);
            color.PopupClosed += () => Set(key, color.Color);
        }
        ColorField("color", "Start color");
        Toggle("gradient", "Color over lifetime");
        ColorField("end_color", "End color");
        Number("color_transition_speed", "Color transition speed", .25, 4, .05);
        Choice("appearance_style", "Rendering style", ParticleRenderStyle.Names);
        int style = Get("appearance_style").AsInt32();
        if (style != 0)
        {
            if (_is2D || style != 5)
            {
                ColorField("style_outline", "Outline tint");
                Number("style_outline_width", "Outline thickness", 0, .4, .005);
                Number("style_detail", "Silhouette and internal detail", 0, 1, .01);
                Number("style_bands", "Shading bands", 2, 8, 1);
                if (style == 4) Number("style_pixel_grid", "Pixel grid resolution", 4, 64, 1);
            }
            if (!_is2D) Number("style_emission", "Emissive strength", 0, 8, .05);
            _fields.AddChild(new Label { Text = "An assigned sprite sheet takes precedence. Native GPU styles replace native trail geometry; CPU styles retain motion history trails.", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        }
        TrailAsset(ParticleCustomMaterial.HeadField, "Custom particle shader material", image: false, shader: true);
        TrailAsset(ParticleCustomMaterial.TrailField, "Custom trail shader material", image: false, shader: true);
        _fields.AddChild(new Label { Text = "Custom shaders replace built-in appearance and own their UVs, blending, billboard and taper logic. Use a canvas shader for 2D or spatial shader for 3D. Native GPU spatial trail shaders require particle_trails; incompatible assets fall back to built-in rendering. Declare uniform float kiwi_clip_time or kiwi_effect_time for seekable shader animation (seconds); avoid TIME for deterministic baking.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
        Toggle("sprite", "Soft sprite");
        {
            string emitter = _selected;
            string sheet = Get("sprite_sheet").AsString();
            var source = new Button
            {
                Text = sheet.Length == 0 ? "Choose sprite sheet…" : sheet.GetFile(),
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                TooltipText = "Plays the sheet from particle birth. Native GPU sheets use billboards instead of native trails; CPU sheets can retain history trails."
            };
            Row("Animated sprite").AddChild(source);
            source.Pressed += () =>
            {
                var property = ActorProperty.create("sprite_sheet", "Animated sprite", "");
                property.options["extensions"] = new[] { "res", "tres" };
                property.options["native_resource_types"] = new[] { "KiwiSpriteSheet" };
                var picker = ActorProjectFilePicker.open(_dialog, property, "Choose a sprite sheet", false);
                picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(path =>
                {
                    if (emitter != _selected || path.Length == 0 || _dialog.IsQueuedForDeletion()) return;
                    Set("sprite_sheet", path == ActorProjectFilePicker.EMPTY_RESOURCE ? "" : picker._godot_resource_path(path), true);
                }), (uint)GodotObject.ConnectFlags.OneShot);
            };
        }
        Toggle("additive", "Legacy additive blend");
        Choice(ParticleBlend.BlendField, "Blend mode", ParticleBlend.Names);
        Choice(ParticleBlend.CoverageField, "Alpha coverage", ParticleBlend.CoverageNames);
        Number(ParticleBlend.CutoffField, "Alpha clip cutoff", .001, 1, .01);
        _fields.AddChild(new Label { Text = "Subtract and multiply require a background; use scene rendering instead of transparent bake. Native GPU 3D trail meshes use alpha fallback for premultiply/multiply; choose CPU trails for those blend modes.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
        Choice(ParticleRenderOrder.SortField, "Particle draw order", _is2D
            ? new[] { "Backend default", "Stable slot order", "Longest remaining life in front", "Shortest remaining life in front" }
            : new[] { "Backend default", "Stable slot order", "Longest remaining life in front", "Shortest remaining life in front", "Camera depth (back to front)" });
        Number(ParticleRenderOrder.PriorityField, _is2D ? "Canvas layer offset" : "Transparent render priority offset", -128, 127, 1);
        Toggle("fade", "Fade out");
        Number("fade_start", "Fade start (lifetime fraction), −1 for automatic", -1, .99, .01);
        if (!_is2D)
        {
            Toggle("lighting", "Receive scene lighting");
            Number("depth_fade", "Surface fade distance", 0, 1000, .01);
            Toggle(ParticleRenderOrder.PrepassField, "Near-opaque alpha depth prepass");
            _fields.AddChild(new Label { Text = "Depth order is per emitter and CPU trail segment, not global transparency sorting. Stable slot order preserves native motion-vector support. Alpha prepass is disabled with non-alpha blend, clip/dither or soft surface fade.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart });
        }
    }
}
