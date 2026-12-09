using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;

public partial class PixelSelectionIntegrationTest : Node
{
    private int _checks;
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool condition, string label)
    {
        _checks++;
        if (!condition) _failures++;
        GD.Print(condition ? "PASS " : "FAIL ", label);
    }

    private async Task Frames(int count = 1)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task Until(Func<bool> pending)
    {
        ulong deadline = Time.GetTicksMsec() + 15000;
        while (pending() && Time.GetTicksMsec() < deadline) await Frames();
        if (pending()) throw new TimeoutException("Smart selection did not finish.");
    }

    private async void Run()
    {
        var studio = new KiwiImageWorkspace();
        var window = GetTree().Root;
        window.Size = new Vector2I(1400, 850);
        AddChild(studio);
        studio.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var canvas = studio.canvas;
        string path = $"user://selection_masks_{ActorData.new_id()}.tres";
        try
        {
            using var image = Image.CreateEmpty(128, 96, false, Image.Format.Rgba8);
            image.Fill(Colors.White);
            image.FillRect(new Rect2I(20, 20, 60, 56), Colors.Black);
            image.FillRect(new Rect2I(24, 24, 52, 48), Colors.Blue);
            image.FillRect(new Rect2I(36, 24, 10, 48), Colors.Red);
            image.FillRect(new Rect2I(53, 36, 10, 12), Colors.White);
            studio.open_source(ImageTexture.CreateFromImage(image));
            studio._set_tool("pixel_select");
            Task<Variant> Prepare() => GodotRequest.Resolve(studio, studio._prepare_pixel_selection());
            await Prepare();
            canvas.pixel_mode = "object";
            studio._refresh_context();
            studio._undo.Clear();
            studio._redo.Clear();
            Task Smart() => Until(() => !canvas._smart_ready && canvas._drag is "object_preview" or "edge_pending");
            bool Selected(float x, float y) => canvas.selected_pixel(new Vector2(x, y));
            async Task Threshold(float fraction)
            {
                await Frames(3);
                var slider = studio.FindChild("ObjectThreshold", true, false) as HSlider
                    ?? throw new InvalidOperationException("Object threshold slider is missing.");
                var point = slider.GetGlobalRect().Position + new Vector2(8 + (slider.Size.X - 16) * fraction, slider.Size.Y * 0.5f);
                using var input = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = point, GlobalPosition = point, Pressed = true };
                window.PushInput(input, true);
                input.Pressed = false;
                window.PushInput(input, true);
                await Frames();
                await Smart();
            }
            void Overlay()
            {
                if (!canvas._selection_overlay.Visible) return;
                var expected = canvas.GetGlobalTransform() * new Transform2D(0, canvas.origin()).ScaledLocal(Vector2.One * (float)canvas.zoom) *
                    new Transform2D(0, canvas.selection_preview_origin);
                Check(canvas._selection_overlay.GetGlobalTransform().IsEqualApprox(expected), "Selection overlay retains its offset through layout changes");
            }
            var seed = new Vector2(29, 40);
            canvas._begin_pixel_selection(seed);
            await Smart();
            Check(canvas._smart_ready && Selected(40, 40), "Object proposal is applied through the worker");
            Check(studio._undo.Count == 0, "Live proposals add no undo entries");
            await Threshold(0.1f);
            Check(canvas.object_threshold < 0.2 && !Selected(40, 40), "A pointer change to threshold removes the stripe from the proposal");
            canvas.set_object_threshold(0.2);
            await Threshold(0.5f);
            Check(canvas._smart_seed == seed && Selected(58, 40), "Slider updates the same seed and ignores stale worker results");
            canvas.commit_object_selection();
            var document = studio.document!;
            Check(studio._undo.Count == 1 && document.pixel_selection_owner == canvas.selected[^1], "Apply commits one layer-owned mask");
            studio.undo();
            Check(studio.document!.pixel_selection == null, "Undo restores prior selection");
            studio.redo();
            Check(studio.document!.pixel_selection != null, "Redo restores the committed mask");
            await Prepare();
            studio.document!.pixel_selection = null;
            canvas.clear_selection();
            canvas._begin_pixel_selection(seed);
            await Smart();
            canvas.commit_object_selection();
            await Threshold(0.1f);
            Check(canvas._drag == "object_preview" && !Selected(40, 40), "Slider reopens and edits an applied selection");
            await Threshold(0.5f);
            using (var pan = new InputEventMouseButton { ButtonIndex = MouseButton.Middle, Pressed = true, Position = new Vector2(60, 60) })
            {
                canvas._input_canvas(pan);
                pan.Pressed = false;
                canvas._input_canvas(pan);
            }
            await Threshold(0.1f);
            Check(canvas._drag == "object_preview" && !Selected(40, 40), "Panning preserves live threshold editing");
            await Threshold(0.5f);
            canvas.commit_object_selection();
            studio._save_selection_mask(false);
            string first = studio.document!.active_selection_mask;
            Overlay();
            int history = studio._undo.Count;
            studio._save_selection_mask(false);
            Check(studio.document.selection_masks.Count == 1 && studio.document.active_selection_mask == first && studio._undo.Count == history,
                "Save Mask updates the active mask and a no-op adds no history");
            studio._save_selection_mask(false, true);
            Check(studio.document.selection_masks.Count == 2 && studio.document.active_selection_mask != first, "Save New creates a separate mask");
            studio.undo();
            Check(studio.document!.selection_masks.Count == 1 && studio.document.active_selection_mask == first, "Save New is undoable");
            for (int frame = 0; frame < 4; frame++) { await Frames(); Overlay(); }
            canvas.paint_selection_only = true;
            studio._set_tool("brush");
            Overlay();
            for (int frame = 0; frame < 4; frame++) { await Frames(); Overlay(); }
            studio._set_tool("pixel_select");
            Overlay();
            studio._save_selection_mask(true);
            string second = studio.document.active_selection_mask;
            Check(studio.document.selection_masks.Count == 2 && studio.document.pixel_selection == null, "A second mask can start empty");
            studio._activate_selection_mask(first);
            Check(Selected(40, 40), "Switching masks restores saved pixels");
            studio.undo();
            Check(studio.document!.active_selection_mask == second, "Mask switching is undoable");
            studio.redo();
            Check(studio.document!.active_selection_mask == first, "Mask switching is redoable");
            await Prepare();
            canvas.edge_magnet = false;
            canvas.pixel_mode = "brush";
            canvas.pixel_box_select = false;
            var brushAt = new Vector2(8, 8);
            canvas._begin_pixel_selection(brushAt);
            await GodotRequest.Resolve(canvas, canvas._finish(brushAt));
            Overlay();
            for (int frame = 0; frame < 4; frame++) { await Frames(); Overlay(); }
            float SavedAlpha()
            {
                var texture = studio.document!.selection_masks[first].AsGodotDictionary()["texture"].As<Texture2D>();
                using var pixels = texture.GetImage();
                return pixels.GetPixel(8, 8).A;
            }
            Check(SavedAlpha() > 0.5, "Painting updates the active saved mask");
            studio.undo();
            Check(SavedAlpha() == 0, "Undo restores saved mask pixels exactly");
            studio.redo();
            Check(SavedAlpha() > 0.5, "Redo restores saved mask edits");
            using var snapshot = studio.document!.snapshot();
            Check(snapshot.selection_masks.Count == 2 && snapshot.active_selection_mask == first, "Snapshots retain named masks and active mask");
            Check(ResourceSaver.Save(snapshot, path) == Error.Ok, "Named masks serialize in editable project files");
            using var reopened = ResourceLoader.Load<KiwiImageDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(reopened.selection_masks.Count == 2 && reopened.active_selection_mask == first, "Reload restores named and active masks");
            canvas.edge_magnet = true;
            canvas.edge_threshold = 0.63;
            canvas.object_threshold = 0.72;
            var settings = studio._ui_state();
            Check(settings["edge_magnet"].AsBool() && Mathf.IsEqualApprox(settings["edge_threshold"].AsDouble(), 0.63) &&
                Mathf.IsEqualApprox(settings["object_threshold"].AsDouble(), 0.72), "Smart selection settings persist");
            await Prepare();
            canvas.pixel_mode = "object";
            foreach (bool shift in new[] { false, true })
            {
                canvas._begin_pixel_selection(seed, shift);
                await Smart();
                Check(Selected(8, 8), $"Object proposals keep previous pixels with Shift {shift}");
                canvas.cancel_gesture();
                await Frames(8);
            }
            canvas._begin_pixel_selection(seed);
            canvas.cancel_gesture();
            await Frames(30);
            Check(canvas._drag.Length == 0 && studio.document.active_selection_mask == first, "Cancel rejects stale results without changing the active mask");
            canvas.pixel_mode = "brush";
            canvas.edge_magnet = true;
            canvas.edge_threshold = 0.4;
            canvas.brush_size = 500;
            canvas.prepare_smart_selection();
            await Until(() => canvas.smart_selection.edges == null);
            var firstMotion = new Vector2(19, 30);
            var lastMotion = new Vector2(19, 60);
            canvas._begin_pixel_selection(firstMotion);
            using (var motion = new InputEventMouseMotion { ButtonMask = MouseButtonMask.Left })
            {
                for (int sample = 0; sample < 1000; sample++)
                {
                    motion.Position = canvas.origin() + firstMotion.Lerp(lastMotion, sample / 999f) * (float)canvas.zoom;
                    canvas._input_canvas(motion);
                }
            }
            Check(canvas._edge_motion_pending && canvas._last == firstMotion, "High-rate mouse input coalesces magnetic samples");
            await GodotRequest.Resolve(canvas, canvas._finish(lastMotion));
            Check(!canvas._edge_motion_pending && canvas._last.IsEqualApprox(lastMotion), "Release flushes the final magnetic sample");
            document = studio.document!;
            var originalSize = document.canvas_size;
            document.canvas_size = new Vector2I(2048, 2048);
            canvas.selection = Image.CreateEmpty(2048, 2048, false, Image.Format.Rgba8);
            canvas.selection.FillRect(new Rect2I(400, 400, 800, 800), Colors.White);
            int inverseCalls = 0;
            canvas.selection_forward_warp = Callable.From<Vector2, Vector2>(point => point / (1 + point.Y * 0.0001f));
            canvas.selection_inverse_warp = Callable.From<Vector2, Vector2>(point => { inverseCalls++; return point / (1 - point.Y * 0.0001f); });
            ulong start = Time.GetTicksUsec();
            canvas._update_selection_preview();
            Check(inverseCalls == 0 && ((ShaderMaterial)canvas._selection_overlay.Material).GetShaderParameter("warped").AsBool(),
                $"2048px warped selection preview draws via GPU projection ({Time.GetTicksUsec() - start} μs CPU)");
            await Frames(3);
            document.canvas_size = originalSize;
            canvas.sync_pixel_selection();
            await CheckStacks(studio);
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            studio.QueueFree();
            await Frames(8);
            DirAccess.RemoveAbsolute(path);
        }
        GD.Print($"PIXEL_SELECTION_INTEGRATION checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task CheckStacks(KiwiImageWorkspace studio)
    {
        studio._set_tool("effects");
        Check(studio.inspector.Visible && !studio._effects_dock.Visible, "Effects panel leaves layer inspection available");
        studio._open_stack_editor(false);
        var effects = studio.GetNode<ImageStackEditor>("EffectStackEditor");
        effects.add_entry("invert");
        await Frames(16);
        Check(effects.preview.texture != null && studio.document!.layers[0].effects.Count == 1, "Effect stack shows a live preview");
        effects.whole = true;
        await Frames(8);
        Check(effects.preview.texture == studio.renderer.composition_texture(), "Preview can show the whole composition");
        effects.search.Text = "mirror";
        effects.search.EmitSignal(LineEdit.SignalName.TextChanged, "mirror");
        Check(effects.library.GetChildCount() == 1, "Search filters the effect catalog");
        await Frames(4);
        using (var screenshot = effects.GetTexture().GetImage()) screenshot.SavePng("res://.godot/effects_stack_ui.png");
        effects.close_editor();
        await Frames(8);
        studio._set_tool("values");
        studio._open_stack_editor(true);
        var adjustments = studio.GetNode<ImageStackEditor>("AdjustmentStackEditor");
        var adjustmentTypes = new HashSet<string>();
        var fingerprints = new HashSet<int>();
        int Icon(string type)
        {
            using var icon = studio._icon(type).GetImage();
            return GD.Hash(icon.GetData());
        }
        foreach (var category in ImageStackEditor.adjustment_categories().Values)
        foreach (string type in category.AsStringArray())
        {
            adjustmentTypes.Add(type);
            Check(fingerprints.Add(Icon(type)), $"Adjustment has a unique icon ({type})");
        }
        foreach (var category in ImageStackEditor.effect_categories().Values)
        foreach (string type in category.AsStringArray())
            Check(!adjustmentTypes.Contains(type) && fingerprints.Add(Icon(type)), $"Effect has a separate entry and icon ({type})");
        adjustments.add_entry("clamp");
        Check(adjustments.stack.FindChildren("*", "OptionButton", true, false).Count == 0, "Math parameters use simple controls");
        studio._action(Callable.From(() => adjustments.entries().Clear()));
        adjustments.rebuild_stack();
        foreach (string operation in new[] { "brightness", "contrast", "vibrance" }) adjustments.add_entry(operation);
        adjustments.move_entry(2, 0);
        Check(studio.document!.layers[0].properties["value_operations"].AsGodotArray()[0].AsGodotDictionary()["type"].AsString() == "vibrance",
            "Adjustment stack reorders operations");
        await Frames(16);
        Check(adjustments.preview.texture != null && adjustments.library.FindChildren("*", "Button", true, false).Count > 40,
            "Categorized adjustment library has live GPU preview and searchable controls");
        using (var screenshot = adjustments.GetTexture().GetImage()) screenshot.SavePng("res://.godot/adjustment_stack_ui.png");
        adjustments.close_editor();
        await Frames(8);
    }
}
