using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class ImageWarpTest : Node
{
    private static readonly Vector2 Extent = new(256, 256);
    private static readonly Vector2 Center = new(0.5f, 0.5f);
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool condition, string label)
    {
        _checks++;
        if (!condition) _failures++;
        GD.Print(condition ? "PASS " : "FAIL ", label);
    }

    private async Task Frames(int count = 10)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private static KiwiImageWarpData Fresh()
    {
        var data = new KiwiImageWarpData();
        data.initialize(Extent);
        return data;
    }

    private static Vector2 Offset(KiwiImageWarpData data, Vector2 uv)
    {
        data.rebuild();
        return KiwiImageWarpData.sample_grid(data._field, data.grid_size, uv);
    }

    private void Fields()
    {
        var from = new Vector2(0.4f, 0.5f);
        var to = new Vector2(0.6f, 0.5f);
        bool Stroke(KiwiImageWarpData item, Vector2 a, Vector2 b, double diameter, double strength, string kind) =>
            KiwiImageWarpBrush.stroke(item, Extent, a, b, diameter, strength, 0.25, kind);
        using var field = Fresh();
        Check(!Stroke(field, from, to, 128, 0, "push"), "Zero strength preserves geometry");
        Stroke(field, from, to, 128, 0.8, "push");
        Check(Offset(field, Center).X < -0.05, "Push follows mouse displacement");
        foreach (string kind in new[] { "pinch", "bulge", "twirl_cw", "twirl_ccw" })
        {
            using var radial = Fresh();
            Stroke(radial, Center, Center, 128, 1, kind);
            var result = Offset(radial, new Vector2(0.625f, 0.5f));
            Check(kind switch { "pinch" => result.X > 0, "bulge" => result.X < 0, "twirl_cw" => result.Y < 0, _ => result.Y > 0 },
                $"{kind} deforms in the intended direction");
        }
        float before = Offset(field, Center).Length();
        for (int stroke = 0; stroke < 25; stroke++) Stroke(field, Center, Center, 200, 1, "restore");
        Check(Offset(field, Center).Length() < before * 0.15, "Restore reconstructs the original geometry");
        int middle = 32 * 65 + 32;
        using var smooth = Fresh();
        smooth.displacement[middle] = Vector2.Right * 0.1f;
        smooth.touch();
        Stroke(smooth, Center, Center, 80, 1, "smooth");
        Check(smooth.displacement[middle].X < 0.08, "Smooth removes localized field irregularities");
        using var frozen = Fresh();
        frozen.freeze[middle] = 1;
        frozen.capture_baseline();
        Stroke(frozen, from, to, 128, 1, "push");
        Check(Offset(frozen, Center).IsZeroApprox(), "Frozen areas resist deformation");
        using var restricted = Fresh();
        restricted.restriction = new float[restricted.displacement.Length];
        Stroke(restricted, from, to, 128, 1, "push");
        Check(Offset(restricted, Center).IsZeroApprox(), "Selection constraints preserve unselected geometry");
        using var mesh = Fresh();
        mesh.mesh_points[5] += Vector2.Right * 0.1f;
        mesh.touch();
        var meshSample = new Vector2(0.4f, 0.34f);
        Check(Offset(mesh, meshSample).X < -0.01, "Mesh controls deform real geometry");
        foreach (int resolution in new[] { 4, 8, 16 })
        {
            mesh.reset_mesh(resolution);
            Check(Offset(mesh, meshSample).Length() < 0.0001, $"Reset restores mesh identity at {resolution}");
        }
        using var pins = Fresh();
        Settings Pin(Vector2 source, Vector2 target, bool locked = false) => new() { ["source"] = source, ["target"] = target, ["radius"] = 0.5, ["locked"] = locked };
        var anchor = new Vector2(0.2f, 0.5f);
        pins.pins = new() { Pin(Center, to), Pin(anchor, anchor, true) };
        pins.touch();
        Check(Offset(pins, to).X < -0.04, "Pin movement deforms nearby pixels");
        Check(Offset(pins, anchor).Length() < 0.003, "Stationary locked pins anchor nearby geometry");
        var original = pins._field.ToArray();
        var point = new Vector2(0.55f, 0.45f);
        pins.pins.Add(Pin(point, point));
        pins.touch();
        pins.rebuild();
        Check(original.Length == pins._field.Length && original.Zip(pins._field).All(pair => pair.First.DistanceTo(pair.Second) < 0.000001),
            "Placing an unmoved pin preserves existing deformation");
        pins.pins[^1]["target"] = point + Vector2.Right * 0.0001f;
        pins.touch();
        Check(Offset(pins, Center).DistanceTo(KiwiImageWarpData.sample_grid(original, pins.grid_size, Center)) < 0.001,
            "Moving the new pin slightly leaves the warp continuous");
        Vector2[] controls = { Vector2.Zero, Vector2.Right * 0.1f, Vector2.Right * 0.3f, Vector2.One };
        var weights = ImageWarpInteraction.mesh_weights(controls, new[] { 0 }, Extent, 0.5, 2);
        var steep = ImageWarpInteraction.mesh_weights(controls, new[] { 0 }, Extent, 0.5, 5);
        Check(weights[0] == 1 && weights[1] > weights[2] && weights[2] > 0 && weights[3] == 0, "Neighboring mesh controls receive distance-weighted movement");
        Check(steep[1] < weights[1], "Higher attenuation reduces neighbor movement");
        pins.reset_all();
        Check(Offset(pins, to).Length() < 0.0001, "Reset clears pin displacement");
        using var large = new KiwiImageWarpData();
        var largeExtent = Vector2.One * 8192;
        large.initialize(largeExtent);
        ulong started = Time.GetTicksUsec();
        KiwiImageWarpBrush.stroke(large, largeExtent, from, new Vector2(0.42f, 0.5f), 2048, 0.8, 0.3, "push");
        large.rebuild();
        Check(large.displacement.Length <= 65 * 65, $"8192px image uses a compact field ({Time.GetTicksUsec() - started} μs)");
        using var detail = Fresh();
        detail.refine_for_brush(Extent, 3);
        Check(detail.grid_size.X > 65, "A small brush refines the field");
        Stroke(detail, new Vector2(0.497f, 0.5f), new Vector2(0.505f, 0.5f), 3, 1, "push");
        Check(Offset(detail, new Vector2(0.502f, 0.5f)).X < -0.001, "Detail brushes move local features");
    }

    private async void Run()
    {
        var studio = new KiwiImageWorkspace();
        string file = $"user://warp_roundtrip_{ActorData.new_id()}.tres";
        try
        {
            Fields();
            var window = GetTree().Root;
            window.Size = new Vector2I(1440, 900);
            window.GuiEmbedSubwindows = true;
            AddChild(studio);
            studio.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            using var source = Image.CreateEmpty(256, 256, false, Image.Format.Rgba8);
            for (int y = 0; y < 256; y++)
            for (int x = 0; x < 256; x++)
                source.SetPixel(x, y, new Color(x / 255f, y / 255f, 0.3f, new Vector2(x - 128, y - 128).Length() < 110 ? 1 : 0));
            studio.open_source(ImageTexture.CreateFromImage(source));
            studio._set_tool("warp");
            await Frames();
            var mode = (MenuButton)studio.FindChild("WarpMode", true, false);
            var menu = (MenuButton)studio.FindChild("WarpBrushType", true, false);
            var popup = menu.GetPopup();
            Check(mode.GetPopup().ItemCount == 4 && popup.ItemCount == 10, "Warp toolbar groups three modes and nine brush types");
            var icons = Enumerable.Range(1, popup.ItemCount - 1).Select(popup.GetItemIcon).ToArray();
            Check(icons.All(icon => icon != null) && icons.Select(icon => GD.Hash(icon.GetImage().GetData())).Distinct().Count() == 9, "All warp brushes have distinct icons");
            popup.Position = (Vector2I)(menu.GlobalPosition + Vector2.Down * menu.Size.Y);
            popup.Popup();
            await Frames(3);
            window.GetTexture().GetImage().SavePng("res://.godot/warp_brush_menu_ui.png");
            popup.Hide();
            var canvas = studio.canvas;
            Check(studio.tool_buttons.ContainsKey("warp") && canvas.tool == "warp", "Warp integrates with the workspace tools");
            var controller = (ImageWarpInteraction)canvas.warp_tool;
            controller.diameter = 160;
            controller.strength = 0.8;
            KiwiImageLayer Layer() => studio._main_layer()!;
            KiwiImageWarpData Warp() => Layer().warp!;
            var original = Layer().texture;
            using var button = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true };
            using var move = new InputEventMouseMotion { ButtonMask = MouseButtonMask.Left };
            void Pointer(Vector2 point, bool pressed = true)
            {
                button.Position = point;
                button.Pressed = pressed;
                canvas._input_canvas(button);
            }
            void DragTo(Vector2 point)
            {
                move.Position = point;
                canvas._input_canvas(move);
            }
            var from = canvas.origin() + new Vector2(110, 128) * (float)canvas.zoom;
            var to = canvas.origin() + new Vector2(150, 128) * (float)canvas.zoom;
            Pointer(from);
            DragTo(to);
            await Frames(12);
            Check(Warp() != null && Offset(Warp(), new Vector2(0.55f, 0.5f)).X < -0.02, "Warp updates while the pointer is held");
            Check(Layer().texture == original, "Warp retains the original texture");
            var output = studio.renderer.views[Layer().id].AsGodotDictionary()["output"].As<Sprite2D>();
            using var live = output.Texture!.GetImage();
            Check(live.GetPixel(198, 176).R < source.GetPixel(150, 128).R - 0.03, "Rendered preview shifts real pixels during a stroke");
            Pointer(to, false);
            Check(studio._undo.Count == 1, "A full warp stroke makes one undo entry");
            studio.undo();
            Check(Layer().warp == null, "Undo restores original geometry");
            studio.redo();
            Check(Layer().warp != null, "Redo restores deformation");
            using var snapshot = studio.document!.snapshot();
            Check(ResourceSaver.Save(snapshot, file) == Error.Ok, "Deformation saves in the editable image project");
            using var reopened = ResourceLoader.Load<KiwiImageDocument>(file, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(reopened?.layers[0].warp?.displacement.SequenceEqual(Warp().displacement) == true, "Reload restores the exact deformation field");
            var previous = Warp().displacement.ToArray();
            Pointer(from);
            DragTo(to);
            await Frames(5);
            canvas.cancel_gesture();
            Check(Warp().displacement.SequenceEqual(previous), "Cancel restores the uncommitted deformation");
            controller.mode = "mesh";
            controller.show_grid = true;
            studio._refresh_context();
            await Frames();
            canvas._mouse = controller.screen(Center, Layer());
            window.WarpMouse(canvas.GlobalPosition + canvas._mouse);
            canvas.QueueRedraw();
            await Frames(3);
            window.GetTexture().GetImage().SavePng("res://.godot/warp_mesh_ui.png");
            studio._set_tool("move");
            Check(Layer().warp != null, "Tool changes preserve committed warps");
            using var flattened = await studio.renderer.ReadFlattened();
            Check(flattened!.GetPixel(150, 128).R < source.GetPixel(150, 128).R - 0.03, "Flattened image uses the same warp as the preview");
            studio._set_tool("warp");
            controller.mode = "mesh";
            controller.show_grid = true;
            studio._action(Callable.From(() => Warp().reset_all()));
            int history = studio._undo.Count;
            var meshPoint = Warp().mesh_points[5];
            Pointer(controller.screen(meshPoint, Layer()));
            DragTo(controller.screen(meshPoint + Vector2.Right * 0.05f, Layer()));
            await Frames(6);
            Check(Warp().mesh_points[5].X > meshPoint.X + 0.04 && Warp().mesh_points[6].X > Warp().mesh_origin(6).X, "Mesh dragging moves its handle and nearby controls");
            Pointer(move.Position, false);
            Check(studio._undo.Count == history + 1, "Mesh drag makes one history entry");
            studio.undo();
            Check(Warp().mesh_points[5].IsEqualApprox(meshPoint) && Warp().mesh_points[6].IsEqualApprox(Warp().mesh_origin(6)), "Undo restores the entire attenuated mesh drag");
            controller.mode = "pins";
            controller.show_grid = false;
            history = studio._undo.Count;
            Pointer(controller.screen(Center, Layer()));
            DragTo(controller.screen(new Vector2(0.58f, 0.5f), Layer()));
            await Frames(6);
            Pointer(move.Position, false);
            Check(Warp().pins.Count == 1 && Warp().pins[0]["target"].AsVector2().X > 0.57, "Placing and dragging a pin deforms the layer");
            Check(studio._undo.Count == history + 1, "Pin placement and drag are one transaction");
            using var right = new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true, Position = move.Position };
            canvas._input_canvas(right);
            Check(Warp().pins.Count == 0, "Right-click removes the pin");
            studio.undo();
            Check(Warp().pins.Count == 1, "Removing a pin is undoable");
            Layer().rotation = 0.3;
            Layer().properties["flip_x"] = true;
            Layer().properties["yaw_left_right"] = 25.0;
            var uv = new Vector2(0.3f, 0.7f);
            Check(controller.local_uv(canvas.to_document(controller.screen(uv, Layer())), Layer()).DistanceTo(uv) < 0.0001, "Warp coordinates account for rotation, flip and yaw");
            studio._set_tool("brush");
            using var wheel = new InputEventMouseButton { ButtonIndex = MouseButton.WheelUp, Pressed = true, ShiftPressed = true, Position = canvas.Size / 2 };
            double BrushIncrement(double size)
            {
                canvas.brush_size = size;
                canvas._input_canvas(wheel);
                return canvas.brush_size - size;
            }
            Check(BrushIncrement(200) > BrushIncrement(50) * 3, "Shift-scroll adjusts larger brushes proportionally faster");
            studio._set_tool("warp");
            controller.mode = "mesh";
            controller.mesh_radius = 0.5;
            double diameter = controller.diameter, zoom = canvas.zoom;
            canvas._input_canvas(wheel);
            Check(controller.mesh_radius > 0.5 && controller.diameter == diameter && canvas.zoom == zoom, "Mesh Shift-scroll grows radius independently");
            wheel.ButtonIndex = MouseButton.WheelDown;
            canvas._input_canvas(wheel);
            Check(controller.mesh_radius < 0.56, "Shift-scroll down reduces mesh radius");
            controller.mesh_radius = 0;
            wheel.ButtonIndex = MouseButton.WheelUp;
            canvas._input_canvas(wheel);
            Check(controller.mesh_radius > 0, "Mesh radius can grow from zero");
            controller.mesh_radius = 2;
            canvas._input_canvas(wheel);
            Check(controller.mesh_radius == 2, "Radius stops at the toolbar maximum");
            Layer().rotation = 0;
            Layer().properties["flip_x"] = false;
            Layer().properties["yaw_left_right"] = 0.0;
            studio.renderer.sync(studio.document);
            using var beforeBake = await studio.renderer.ReadFlattened();
            await GodotRequest.Resolve(studio, ImageWarpToolbar._bake_confirmed(studio, Layer().id));
            Check(Layer().warp == null, "Bake applies deformation to the layer pixels");
            using var afterBake = await studio.renderer.ReadFlattened();
            Check(Math.Abs(beforeBake!.GetPixel(145, 128).R - afterBake!.GetPixel(145, 128).R) < 0.03, "Bake preserves warped pixel appearance");
            studio.undo();
            Check(Layer().warp != null, "Bake is undoable");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            studio.QueueFree();
            await Frames(4);
            DirAccess.RemoveAbsolute(file);
        }
        GD.Print($"IMAGE_WARP checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }
}
