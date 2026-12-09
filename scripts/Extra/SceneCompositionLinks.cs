using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal static class SceneCompositionLinks
{
    internal static void Show(Control owner, ActorTimelineEditor timeline, ActorSceneTabs tabs)
    {
        var model = timeline.model;
        int active = tabs._active_index;
        if (active < 0 || active >= tabs.documents.Count || model == null ||
            tabs.documents[active].GetValueOrDefault("type", "").AsString() != "scene") return;
        string sceneId = tabs.documents[active].GetValueOrDefault("id", "").AsString();
        bool SceneIsActive() => tabs._active_index >= 0 && tabs._active_index < tabs.documents.Count &&
            tabs.documents[tabs._active_index].GetValueOrDefault("id", "").AsString() == sceneId && timeline.model == model;

        var dialog = new AcceptDialog { Title = "Linked Compositions", OkButtonText = "Close" };
        owner.AddChild(dialog);
        var panel = new VBoxContainer { CustomMinimumSize = new Vector2(730, 305) };
        dialog.AddChild(panel);
        var columns = new HSplitContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        panel.AddChild(columns);
        var list = new ItemList { CustomMinimumSize = new Vector2(240, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        columns.AddChild(list);
        var right = new VBoxContainer { CustomMinimumSize = new Vector2(365, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        columns.AddChild(right);
        right.AddChild(new Label { Text = "Instance Controls" });
        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        right.AddChild(scroll);
        var fields = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scroll.AddChild(fields);
        var live = new SceneCompositionPreview();
        right.AddChild(live);
        var row = new HBoxContainer();
        panel.AddChild(row);
        var add = new Button { Text = "Link…" };
        var open = new Button { Text = "Open Source" };
        var preview = new Button { Text = "Open Instance Copy", TooltipText = "Open an editable copy with this scene’s overrides applied." };
        var relink = new Button { Text = "Relink…" };
        var remove = new Button { Text = "Unlink" };
        row.AddChild(add);
        row.AddChild(open);
        row.AddChild(preview);
        row.AddChild(relink);
        row.AddChild(remove);
        var message = new Label { TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        panel.AddChild(message);
        string Root() => ProjectAssetReference.Root();
        double Time() => timeline.canvas?.playhead ?? model.playhead_time;
        var controls = new CompositeInspectorControls();
        dialog.TreeExiting += controls.Dispose;
        bool applying = false, refreshQueued = false;
        int controlsVersion = 0;
        string describedPath = "";
        (ulong Modified, long Length) describedStamp = default;
        double describedTime = double.NaN;
        SceneCompositionControls.Field[]? describedFields = null;
        string Selected()
        {
            var indices = list.GetSelectedItems();
            return indices.Length > 0 ? list.GetItemMetadata(indices[0]).AsString() : "";
        }
        void Describe()
        {
            string selected = Selected();
            string path = ProjectAssetReference.Resolve(selected, Root());
            open.Disabled = path.Length == 0 || !ResourceLoader.Exists(path);
            preview.Disabled = open.Disabled;
            relink.Disabled = remove.Disabled = selected.Length == 0;
            message.Text = selected.Length == 0 ? "This scene has no linked compositions."
                : path.Length == 0 ? "The saved link is invalid." : path;
            BuildControls(selected, path);
            UpdatePreview();
        }
        void UpdatePreview(SceneCompositionControls.Field? draft = null, Variant requested = default)
        {
            string selected = Selected();
            string path = ProjectAssetReference.Resolve(selected, Root());
            if (path.Length > 0) path = ProjectSettings.LocalizePath(path);
            using var values = SceneCompositionControls.Values(model.CompositionOverrides, selected);
            if (draft is { } field && CompositeInstanceParameters.TryValue(field.Control, requested, out var value))
            {
                using var transient = values.Duplicate(false);
                transient[field.Key] = value;
                live.SetInput(path, transient, Time());
            }
            else live.SetInput(path, values, Time());
        }
        void Refresh(string preferred = "")
        {
            list.Clear();
            string root = Root();
            foreach (string location in model.LinkedCompositions)
            {
                string path = ProjectAssetReference.Resolve(location, root);
                bool exists = path.Length > 0 && ResourceLoader.Exists(path);
                list.AddItem(location.GetFile().GetBaseName() + (exists ? "" : " · Missing"));
                int index = list.ItemCount - 1;
                list.SetItemMetadata(index, location);
                list.SetItemTooltip(index, exists ? path : location);
                if (location == preferred) list.Select(index);
            }
            if (list.ItemCount > 0 && list.GetSelectedItems().Length == 0) list.Select(0);
            Describe();
        }
        void Apply(string label, string[] links, Settings values, string selected = "", bool refresh = true)
        {
            if (!SceneIsActive()) return;
            applying = true;
            try { Commit(model, label, links, values); }
            finally { applying = false; }
            if (refresh) Refresh(selected);
        }
        bool UpdateValue(string link, SceneCompositionControls.Field field, Variant requested)
        {
            if (!SceneIsActive() || Selected() != link || !model.LinkedCompositions.Contains(link)) return false;
            using var updated = model.CompositionOverrides.Duplicate(true);
            using var values = SceneCompositionControls.Values(updated, link);
            if (requested.VariantType == Variant.Type.Nil)
            {
                if (!values.Remove(field.Key)) return false;
            }
            else
            {
                if (!CompositeInstanceParameters.TryValue(field.Control, requested, out var value)) return false;
                if (values.TryGetValue(field.Key, out var previous) && previous.Equals(value)) return false;
                values[field.Key] = value;
            }
            if (values.Count == 0) updated.Remove(link);
            else updated[link] = values;
            Apply("Change scene composition control", model.LinkedCompositions, updated, refresh: false);
            UpdatePreview();
            return true;
        }
        void BuildControls(string link, string path)
        {
            int thisVersion = ++controlsVersion;
            foreach (Node child in fields.GetChildren())
            {
                fields.RemoveChild(child);
                child.QueueFree();
            }
            if (open.Disabled) return;
            string local = ProjectSettings.LocalizePath(path);
            double time = Time();
            var stamp = CompositingEvaluator.TrackingFileStamp(local);
            if (describedPath != local || describedStamp != stamp || describedTime != time || describedFields == null)
            {
                using var original = ResourceLoader.Load(local, cacheMode: ResourceLoader.CacheMode.Ignore);
                describedFields = original is CompositingDocument source ? SceneCompositionControls.Describe(source, time) : null;
                describedPath = local;
                describedStamp = stamp;
                describedTime = time;
            }
            if (describedFields == null)
            {
                fields.AddChild(new Label { Text = "This link cannot be read as a Kiwi composition." });
                preview.Disabled = true;
                return;
            }
            var exposed = describedFields;
            using var values = SceneCompositionControls.Values(model.CompositionOverrides, link);
            if (exposed.Length == 0 && values.Count == 0)
            {
                fields.AddChild(new Label { Text = "The source has no exposed controls." });
                return;
            }
            var resetAll = new Button { Text = "Reset All", Disabled = values.Count == 0 };
            fields.AddChild(resetAll);
            resetAll.Pressed += () =>
            {
                if (!SceneIsActive() || Selected() != link) return;
                using var next = model.CompositionOverrides.Duplicate(true);
                next.Remove(link);
                Apply("Reset scene composition controls", model.LinkedCompositions, next, link);
            };
            using var compatible = SceneCompositionControls.RetainCompatible(values, exposed);
            if (compatible.Count < values.Count)
                fields.AddChild(new Label { Text = "Some overrides no longer match controls in the source.",
                    AutowrapMode = TextServer.AutowrapMode.WordSmart });
            if (exposed.Length == 0)
            {
                fields.AddChild(new Label { Text = "The source has no exposed controls." });
                return;
            }
            string group = "";
            foreach (var field in exposed)
            {
                if (group != field.Group)
                {
                    group = field.Group;
                    fields.AddChild(new Label { Text = group, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis });
                }
                var controlRow = new HBoxContainer();
                fields.AddChild(controlRow);
                var editor = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                controlRow.AddChild(editor);
                var value = field.Inherited;
                bool overridden = values.TryGetValue(field.Key, out var saved) &&
                    CompositeInstanceParameters.TryValue(field.Control, saved, out value);
                if (!overridden) value = field.Inherited;
                var reset = new Button { Text = "Reset", Disabled = !overridden };
                void Change(Variant next)
                {
                    if (thisVersion != controlsVersion || dialog.IsQueuedForDeletion()) return;
                    if (!UpdateValue(link, field, next)) return;
                    reset.Disabled = false;
                    resetAll.Disabled = false;
                }
                void Draft(Variant next)
                {
                    if (thisVersion == controlsVersion && live.Enabled && SceneIsActive() && Selected() == link)
                        UpdatePreview(field, next);
                }
                if (field.Control.Default.VariantType == Variant.Type.Color)
                {
                    var picker = controls.color(editor, field.Control.Caption, value.AsColor());
                    Color previous = picker.Color;
                    picker.ColorChanged += color => Draft(color);
                    picker.PopupClosed += () =>
                    {
                        if (picker.Color != previous) Change(picker.Color);
                        else if (thisVersion == controlsVersion && live.Enabled && SceneIsActive() && Selected() == link)
                            UpdatePreview();
                        previous = picker.Color;
                    };
                }
                else
                {
                    var input = controls.number(editor, field.Control.Caption, value.AsDouble(), field.Control.Min,
                        field.Control.Max, field.Control.Step);
                    CompositeInspectorControls.ConnectNumber(input, next => Change(Variant.From(next)));
                    if (input is DragNumber slider)
                    {
                        slider.preview_changed += next => Draft(next);
                        slider.drag_cancelled += () =>
                        {
                            if (thisVersion == controlsVersion && live.Enabled && SceneIsActive() && Selected() == link)
                                UpdatePreview();
                        };
                    }
                }
                controlRow.AddChild(reset);
                reset.Pressed += () =>
                {
                    if (UpdateValue(link, field, default)) BuildControls(link, path);
                };
            }
        }
        void Pick(string replacing = "")
        {
            var picker = new FileDialog
            {
                Title = replacing.Length > 0 ? "Relink Composition" : "Link a Saved Composition",
                FileMode = FileDialog.FileModeEnum.OpenFile, Access = FileDialog.AccessEnum.Filesystem, CurrentDir = Root()
            };
            picker.AddFilter("*.tres, *.res", "Kiwi Composition");
            dialog.AddChild(picker);
            picker.Canceled += picker.QueueFree;
            picker.FileSelected += path =>
            {
                picker.QueueFree();
                if (!SceneIsActive() || replacing.Length > 0 && !model.LinkedCompositions.Contains(replacing)) return;
                string root = Root();
                string destination = ProjectSettings.LocalizePath(path);
                using var selected = ResourceLoader.Load(destination, "", ResourceLoader.CacheMode.Ignore);
                if (selected is not CompositingDocument composition)
                {
                    message.Text = "Choose a saved Kiwi composition.";
                    return;
                }
                string normalized = ProjectAssetReference.Normalize(path);
                string link = ProjectAssetReference.Encode(destination, root);
                if (link == replacing) return;
                if (model.LinkedCompositions.Any(current => current != replacing &&
                    string.Equals(ProjectAssetReference.Resolve(current, root), normalized, ProjectAssetReference.Comparison)))
                {
                    message.Text = "This composition is already linked.";
                    return;
                }
                string[] next = replacing.Length == 0 ? model.LinkedCompositions.Append(link).ToArray()
                    : model.LinkedCompositions.Select(item => item == replacing ? link : item).ToArray();
                using var overrides = model.CompositionOverrides.Duplicate(true);
                if (replacing.Length > 0)
                {
                    using var previous = SceneCompositionControls.Values(overrides, replacing);
                    using var compatible = SceneCompositionControls.RetainCompatible(previous, SceneCompositionControls.Describe(composition, Time()));
                    overrides.Remove(replacing);
                    if (compatible.Count > 0) overrides[link] = compatible;
                }
                Apply(replacing.Length == 0 ? "Link composition" : "Relink composition", next, overrides, link);
            };
            picker.PopupCenteredRatio(.7f);
        }
        add.Pressed += () => Pick();
        relink.Pressed += () => { string selected = Selected(); if (selected.Length > 0) Pick(selected); };
        remove.Pressed += () =>
        {
            string selected = Selected();
            if (selected.Length > 0) Apply("Unlink composition", model.LinkedCompositions.Where(item => item != selected).ToArray(),
                model.CompositionOverrides);
        };
        open.Pressed += () =>
        {
            string path = ProjectAssetReference.Resolve(Selected(), Root());
            if (path.Length == 0 || !SceneIsActive()) return;
            using var asset = ResourceLoader.Load(ProjectSettings.LocalizePath(path), "", ResourceLoader.CacheMode.Ignore);
            if (asset is CompositingDocument && tabs.open_composition(ProjectSettings.LocalizePath(path))) dialog.QueueFree();
            else message.Text = "The linked composition could not be opened.";
        };
        preview.Pressed += () =>
        {
            string link = Selected();
            string path = ProjectAssetReference.Resolve(link, Root());
            if (path.Length == 0 || !SceneIsActive()) return;
            using var asset = ResourceLoader.Load(ProjectSettings.LocalizePath(path), cacheMode: ResourceLoader.CacheMode.Ignore);
            if (asset is not CompositingDocument composition)
            {
                message.Text = "The linked composition could not be opened.";
                return;
            }
            using var values = SceneCompositionControls.Values(model.CompositionOverrides, link);
            var instance = SceneCompositionControls.InstanceCopy(composition, values, Time());
            if (tabs.open_composition(instance)) dialog.QueueFree();
            else
            {
                instance.Dispose();
                message.Text = "Could not open the composition instance.";
            }
        };
        list.ItemSelected += _ => Describe();
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        void ModelChanged()
        {
            if (applying || refreshQueued) return;
            refreshQueued = true;
            Callable.From(() =>
            {
                refreshQueued = false;
                if (!GodotObject.IsInstanceValid(dialog) || dialog.IsQueuedForDeletion()) return;
                if (SceneIsActive()) Refresh(Selected());
                else dialog.QueueFree();
            }).CallDeferred();
        }
        model.changed += ModelChanged;
        model.composition_links_changed += ModelChanged;
        dialog.TreeExiting += () =>
        {
            if (!GodotObject.IsInstanceValid(model)) return;
            model.changed -= ModelChanged;
            model.composition_links_changed -= ModelChanged;
        };
        Refresh();
        dialog.PopupCentered(new Vector2I(780, 410));
    }

    internal static void Link(ActorTimeline model, string path)
    {
        string root = ProjectAssetReference.Root();
        string absolute = ProjectAssetReference.Normalize(path);
        if (model.LinkedCompositions.Any(existing => string.Equals(ProjectAssetReference.Resolve(existing, root),
            absolute, ProjectAssetReference.Comparison))) return;
        string location = ProjectAssetReference.Encode(path, root);
        Commit(model, "Link composition", model.LinkedCompositions.Append(location).ToArray(), model.CompositionOverrides);
    }

    private static void Commit(ActorTimeline model, string label, string[] links, Settings values)
    {
        var history = model.history;
        var previous = model.CompositionOverrides.Duplicate(true);
        var next = values.Duplicate(true);
        var previousLinks = (string[])model.LinkedCompositions.Clone();
        history.CreateAction(label);
        history.AddDoMethod(Callable.From(() => model.replace_composition_links(links, next)));
        history.AddUndoMethod(Callable.From(() => model.replace_composition_links(previousLinks, previous)));
        history.CommitAction();
    }
}
