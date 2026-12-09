using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class ImageStudioTest
{
    private async Task TransformsAndBrushPerformance()
    {
        using var original = Pixels(64, 64, Colors.Red);
        foreach (float angle in new[] { 0, Mathf.Pi * 0.25f, Mathf.Pi * 0.5f })
        for (int handle = 0; handle < 8; handle++)
        {
            Open(original);
            var layer = Layer;
            layer.dimensions = new Vector2(160, 80);
            layer.position = new Vector2(140, 160);
            layer.rotation = angle;
            layer.properties["keep_aspect"] = true;
            Canvas.snapping = false;
            var bounds = Canvas.selection_bounds();
            var grips = Canvas._projected_handles(new Rect2(Canvas.origin() + bounds.Position * (float)Canvas.zoom, bounds.Size * (float)Canvas.zoom));
            var anchor = Canvas.to_document(grips[(handle + 4) % 8]);
            var dragged = Canvas.to_document(grips[handle]);
            Canvas._bounds = bounds;
            Canvas._start = dragged;
            Canvas._begin_transform("resize" + handle);
            bool fixedAnchor = true;
            foreach (float factor in new[] { 0.5f, 1.5f, 0.75f, 1, 0.6f })
            {
                Canvas._transform(anchor + (dragged - anchor) * factor, false);
                var actual = Canvas.selection_bounds();
                fixedAnchor &= actual.Position.DistanceTo(anchor + (bounds.Position - anchor) * factor) < 0.005f &&
                    actual.Size.DistanceTo(bounds.Size * factor) < 0.005f;
            }
            Check(fixedAnchor, $"Aspect lock retains the opposite anchor when reversing resize ({angle:F2}, {handle})");
            await Resolve(Canvas._finish(dragged));
            _studio.undo();
            bool undo = Layer.dimensions.IsEqualApprox(new Vector2(160, 80));
            _studio.redo();
            Check(undo && Layer.dimensions.IsEqualApprox(new Vector2(96, 48)), "Aspect-locked resize undoes and redoes exactly");
        }
        Open();
        var rotated = Layer;
        rotated.dimensions = new Vector2(160, 80);
        rotated.position = new Vector2(100, 120);
        rotated.rotation = Mathf.Pi * 0.5;
        rotated.properties["keep_aspect"] = false;
        Canvas.snapping = false;
        var initial = Canvas._bounds = Canvas.selection_bounds();
        Canvas._start = Document.world_transform(rotated) * new Vector2(160, 40);
        Canvas._begin_transform("resize3");
        var end = Canvas._start + Vector2.Down * 40;
        Canvas._transform(end, false);
        var resized = Canvas.selection_bounds();
        Check(resized.Position.IsEqualApprox(initial.Position) && Mathf.IsEqualApprox(resized.Size.Y, initial.Size.Y + 40) &&
            Mathf.IsEqualApprox(resized.Size.X, initial.Size.X), "Rotated resize uses local axes and preserves the opposite edge");
        await Resolve(Canvas._finish(end));
        var beforeFlip = rotated.local_transform();
        _studio._flip_layer(true);
        var flipped = rotated.local_transform();
        Check(flipped.X.IsEqualApprox(beforeFlip.X * new Vector2(-1, 1)) && flipped.Y.IsEqualApprox(beforeFlip.Y * new Vector2(-1, 1)),
            "Horizontal flip uses canvas axes after rotation");
        _studio.fill_selected_to_parent();
        Check(rotated.rotation == 0 && rotated.local_transform().X.IsEqualApprox(Vector2.Right) && rotated.dimensions == (Vector2)Document.canvas_size,
            "Fill aligns the layer with its parent axes");
        Canvas.tool = "brush";
        Canvas.painting_mode = "color";
        Canvas.brush_type = "normal";
        Canvas._active_mode = "freehand";
        Canvas.color = Colors.Red;
        Canvas.hardness = 1;
        Canvas.brush_size = 40;
        Canvas.brush_opacity = 0.25;
        var at = Vector2.One * 60;
        await Resolve(Canvas._begin_paint(at));
        for (int repeat = 0; repeat < 12; repeat++) Canvas._paint_line(at, at);
        await Resolve(Canvas._finish(at));
        Check(Math.Abs(Pixel(Layer, 60, 60).A - 0.25) < 0.02, "Overlap within a stroke does not build opacity");
        await Stroke(at);
        Check(Math.Abs(Pixel(Layer, 60, 60).A - 0.4375) < 0.02, "Separate strokes can build opacity");
        Check(new Rect2(Vector2.Zero, Canvas.Size).HasPoint(Canvas._shape_screen_handle(Vector2.One * 100000)), "Offscreen shape handles stay reachable");
        Canvas._active_mode = "circle";
        Canvas._start = Vector2.Zero;
        Canvas._shape_end = Vector2.One * 100;
        Canvas._circle_profiles = Vector4.One * 2;
        var round = Canvas._shape_path();
        Canvas._shape_handle = 4;
        Canvas._move_shape_handle(Vector2.One * 96, false);
        Check(Canvas._circle_profiles.X > 2 && !Canvas._shape_path().SequenceEqual(round) && Canvas._shape_end == Vector2.One * 100,
            "Circle profile controls curvature independently of shape size");
        Canvas._active_mode = "line";
        Check(Canvas._shape_handles().Count == 0, "Line shows no inaccessible handles");
        Open();
        Canvas.tool = "fill";
        Canvas.painting_mode = "color";
        Canvas.color = new Color("367dd8");
        Canvas.fill_threshold = 0.08;
        ulong start = Time.GetTicksMsec();
        await Resolve(Canvas._begin_paint(new Vector2(20, 20)));
        Check(Time.GetTicksMsec() - start < 2500 && Pixel(Layer, 1000, 500).B > 0.5, "Full canvas uses scanline Bucket fill");
        Canvas.tool = "brush";
        Canvas._active_mode = "freehand";
        Canvas.brush_size = 500;
        Canvas.brush_opacity = 1;
        Canvas.color = new Color("ef8b55");
        start = Time.GetTicksMsec();
        await Stroke(new Vector2(640, 360));
        Check(Time.GetTicksMsec() - start < 1500, "Large brush strokes use cached stamps");
        foreach (string mode in new[] { "line", "curve", "circle" })
        {
            Canvas._active_mode = mode;
            start = Time.GetTicksMsec();
            await Resolve(Canvas._begin_paint(new Vector2(200, 200)));
            Check(Canvas._drag == "shape_stroke", $"{mode} starts a non-destructive guide");
            Canvas._shape_end = new Vector2(1000, 550);
            Canvas._shape_control = new Vector2(550, 50);
            Canvas.confirm_stroke();
            Check(Time.GetTicksMsec() - start < 1500 && Canvas._drag.Length == 0, $"{mode} commits promptly");
        }
        await ExtremeHandles();
        await MovingSelections();
    }

    private async Task ExtremeHandles()
    {
        foreach (int handle in new[] { 0, 2, 4, 6 })
        {
            Open();
            var layer = Layer;
            layer.dimensions = new Vector2(4000, 3000);
            layer.position = ((Vector2)Document.canvas_size - layer.dimensions) * 0.5f;
            layer.properties["keep_aspect"] = true;
            Canvas.zoom = 1;
            Canvas.pan = Vector2.Zero;
            Canvas.snapping = false;
            var bounds = Canvas._bounds = Canvas.selection_bounds();
            var grip = Canvas._handles(new Rect2(Canvas.origin() + bounds.Position, bounds.Size))[handle];
            Canvas._start = Canvas.to_document(grip);
            Canvas._begin_transform("resize" + handle);
            Check(Canvas._resize_proxy_active, "Oversized layer uses a reachable proxy handle");
            Canvas._transform(Canvas._start, false);
            Check(Canvas.selection_bounds().IsEqualApprox(bounds), "Proxy does not jump on initial press");
            var direction = new Vector2(handle is 0 or 6 ? 1 : -1, handle is 0 or 2 ? 1 : -1);
            int opposite = (handle + 4) % 8;
            bool anchored = true;
            foreach (var amount in new[] { new Vector2(30, 20), new Vector2(12, 45), new Vector2(45, 12), Vector2.Zero, new Vector2(25, 35) })
            {
                var mouse = grip + amount * direction;
                Canvas._transform(Canvas.to_document(mouse), false);
                var updated = Canvas.selection_bounds();
                anchored &= Canvas._handles(new Rect2(Canvas.origin() + updated.Position, updated.Size))[handle].IsEqualApprox(mouse) &&
                    Mathf.IsEqualApprox(updated.Size.X / updated.Size.Y, bounds.Size.X / bounds.Size.Y) &&
                    Canvas._raw_handles(updated)[opposite].IsEqualApprox(Canvas._raw_handles(bounds)[opposite]);
            }
            Check(anchored, "Reachable corner tracks cursor while preserving aspect and anchor");
            await Resolve(Canvas._finish(Canvas._start + new Vector2(25, 35) * direction));
            _studio.undo();
            Check(Canvas.selection_bounds().IsEqualApprox(bounds), "Proxy corner resize is undoable");
        }
        foreach (double angle in new[] { 0.3, 0.8, 1.57 })
        foreach (var yaw in new[] { Vector2.Zero, new Vector2(25, 40), new Vector2(-50, 0), new Vector2(80, 80), new Vector2(88, -88), new Vector2(-85, 85) })
        {
            Open();
            var layer = Layer;
            layer.dimensions = new Vector2(160, 80);
            layer.position = new Vector2(200, 180);
            layer.rotation = angle;
            layer.properties["yaw_up_down"] = yaw.X;
            layer.properties["yaw_left_right"] = yaw.Y;
            layer.properties["keep_aspect"] = false;
            var local = new Vector2(40, 25);
            Check(layer.unproject_point(layer.project_point(local)).DistanceTo(local) < 0.1, "Even steep yaw can be projected and picked accurately");
            var basis = layer.local_transform();
            var world = Document.world_transform(layer);
            var anchor = world * layer.projected_bounds().Position;
            Canvas._start = world * layer.projected_bounds().End;
            Canvas._bounds = Canvas.selection_bounds();
            Canvas.snapping = false;
            Canvas._begin_transform("resize4");
            var desired = Canvas._start + world.BasisXform(new Vector2(25, 18));
            Canvas._transform(desired, false);
            var current = Document.world_transform(layer);
            var projected = layer.projected_bounds();
            Check((current * projected.Position).DistanceTo(anchor) < 0.01 && (current * projected.End).DistanceTo(desired) < 0.1 &&
                layer.local_transform().X.IsEqualApprox(basis.X) && layer.local_transform().Y.IsEqualApprox(basis.Y),
                "Rotated and yawed resize follows cursor and remains anchored without shear");
            await Resolve(Canvas._finish(desired));
        }
    }

    private async Task MovingSelections()
    {
        void Mask(Rect2I area)
        {
            using var mask = Pixels(1280, 720, Colors.Transparent);
            mask.FillRect(area, Colors.White);
            Document.pixel_selection = ImageTexture.CreateFromImage(mask);
            Document.pixel_selection_owner = Layer.id;
            Canvas.sync_pixel_selection();
        }
        Open();
        Mask(new Rect2I(20, 30, 10, 10));
        Canvas.snapping = false;
        Canvas._bounds = Canvas.selection_bounds();
        Canvas._start = Vector2.One * 100;
        Canvas._begin_transform("move");
        var target = new Vector2(140, 130);
        Canvas._transform(target, false);
        var oldPoint = new Vector2(25, 35);
        var newPoint = new Vector2(65, 65);
        Check(Canvas.selected_pixel(newPoint) && !Canvas.selected_pixel(oldPoint), "Pixel selection follows layer translation");
        await Resolve(Canvas._finish(target));
        _studio.undo();
        Check(Canvas.selected_pixel(oldPoint) && !Canvas.selected_pixel(newPoint), "Undo restores layer and selection");
        _studio.redo();
        Check(Canvas.selected_pixel(newPoint), "Redo restores moved selection");
        foreach (double angle in new[] { 0, 0.7, Mathf.Pi * 0.5 })
        {
            Open();
            var layer = Layer;
            layer.dimensions = new Vector2(160, 100);
            layer.position = new Vector2(220, 160);
            Mask(new Rect2I(245, 185, 10, 10));
            var first = new Vector2(250, 190);
            var current = Document.world_transform(layer);
            _studio._begin();
            Document.resize_layer(layer, new Vector2(260, 170));
            layer.rotation = angle;
            _studio._preview();
            var mapping = Document.world_transform(layer).ScaledLocal(new Vector2(260, 170) / new Vector2(160, 100)) * current.AffineInverse();
            var moved = mapping * first;
            Check(Canvas.selected_pixel(moved), "Selection follows resize and rotation during the gesture");
            _studio._commit();
            Check(Canvas.selected_pixel(moved), "Transformed mask survives commit");
            _studio.undo();
            Check(Canvas.selected_pixel(first), "Undo restores the original mask transform");
            _studio.redo();
            Check(Canvas.selected_pixel(moved), "Redo restores rotation and resize of the mask");
        }
        Open();
        var yawed = Layer;
        yawed.dimensions = new Vector2(180, 120);
        yawed.position = new Vector2(180, 140);
        var yawPoint = new Vector2(220, 180);
        Mask(new Rect2I(215, 175, 12, 12));
        _studio._begin();
        yawed.properties["yaw_left_right"] = 68.0;
        yawed.properties["yaw_up_down"] = 35.0;
        yawed.position = new Vector2(-900, -500);
        _studio._preview();
        var old = _studio._before!.pixel_selection_reference!;
        var local = old.unproject_point(_studio._before.pixel_selection_reference_world.AffineInverse() * yawPoint);
        var offscreen = Document.world_transform(yawed) * yawed.project_point(local / old.dimensions * yawed.dimensions);
        Check(Canvas.selected_pixel(offscreen), "Selection follows nonlinear yaw outside the canvas");
        _studio._commit();
        _studio._begin();
        yawed.position = new Vector2(180, 140);
        yawed.properties["yaw_left_right"] = yawed.properties["yaw_up_down"] = 0.0;
        _studio._preview();
        Check(Canvas.selected_pixel(yawPoint), "Offscreen transform preserves selection when layer returns");
        _studio._commit();
        Open();
        Layer.properties["value_basics"] = new Settings { ["brightness"] = 0.1, ["saturation"] = 0.7 };
        Canvas.tool = "brush";
        Canvas.painting_mode = "color";
        Canvas.paint_selection_only = false;
        Canvas.brush_size = 800;
        Canvas.hardness = 0.7;
        Canvas.brush_opacity = 1;
        ulong start = Time.GetTicksMsec();
        await Resolve(Canvas._begin_paint(new Vector2(500, 300)));
        Canvas._paint_line(new Vector2(500, 300), new Vector2(550, 300));
        Check(Time.GetTicksMsec() - start < 1200, "Inverse color is solved once per adjusted large stroke");
        await Resolve(Canvas._finish(new Vector2(550, 300)));
    }
}
