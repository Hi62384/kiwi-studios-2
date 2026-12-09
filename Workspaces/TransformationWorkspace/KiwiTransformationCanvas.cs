using Godot;

[GlobalClass]
public partial class KiwiTransformationCanvas : KiwiImageCanvas
{
    [Signal] public delegate void pivot_changedEventHandler(Vector2 value);
    [Signal] public delegate void reveal_pointEventHandler(Vector2 value);
    [Signal] public delegate void reveal_point_remove_requestedEventHandler(int index);
    [Signal] public delegate void move_reveal_pointEventHandler(int index, Vector2 value);
    [Signal] public delegate void insert_reveal_pointEventHandler(int index, Vector2 value);

    public bool previewing { get; set; }
    public Vector2 pivot_uv { get; set; } = new(0.5f, 0.5f);
    public bool show_grid { get; set; }
    public KiwiImageLayer? onion { get; set; }
    public Vector2 pivot_before { get; set; }
    internal Vector2[] RevealPath { get; set; } = System.Array.Empty<Vector2>();
    internal System.Func<bool>? CanStartCanvasEdit { get; set; }
    private (int Index, Vector2[] Path, KiwiImageDocument Document, KiwiImageLayer Layer, Vector2 Position)? _revealDrag;

    private readonly TransformationCanvasOperations _operations = new();

    public override void _Ready()
    {
        base._Ready();
        _operations.ready(this);
    }

    public override void _Draw()
    {
        string saved = tool;
        try
        {
            if (previewing)
                tool = "animation_preview";
            base._Draw();
        }
        finally
        {
            tool = saved;
        }
        _operations.draw(this);
        if (previewing || tool != "reveal_path" || RevealPath.Length == 0 || selected.Count != 1 ||
            document?.layer_for_id(selected[0]) is not { } layer) return;
        var transform = document.world_transform(layer);
        var projection = new ImageLayerProjection(layer);
        var start = origin();
        var color = new Color("84e6ca");
        Vector2? previous = null;
        for (int index = 0; index < RevealPath.Length; index++)
        {
            var uv = _revealDrag is { } drag && drag.Path == RevealPath && drag.Document == document && drag.Layer == layer && drag.Index == index
                ? drag.Position : RevealPath[index];
            var point = start + (transform * projection.Project(uv * layer.dimensions, new Vector2(-1, -1))) * (float)zoom;
            if (previous is { } from) DrawLine(from, point, color, 2, true);
            DrawCircle(point, index == 0 ? 5 : 4, index == 0 ? new Color("ffd18a") : color, true, -1, true);
            previous = point;
        }
    }

    public override void _input_canvas(InputEvent input)
    {
        if (!previewing && _drag.Length == 0 && input is InputEventMouseButton
            { ButtonIndex: MouseButton.Left, Pressed: true } && !Input.IsKeyPressed(Key.Space) &&
            CanStartCanvasEdit?.Invoke() == false)
        {
            EmitSignal("hint_changed", "Finish the current edit before changing the canvas.");
            AcceptEvent();
            return;
        }
        if (!previewing && tool == "reveal_path" &&
            selected.Count == 1 && document?.layer_for_id(selected[0]) is { } layer && document.can_edit(layer))
        {
            var transform = document.world_transform(layer);
            var projection = new ImageLayerProjection(layer);
            Vector2 Screen(Vector2 uv) => origin() + (transform * projection.Project(uv * layer.dimensions, new Vector2(-1, -1))) * (float)zoom;
            Vector2 Uv(Vector2 point) => (projection.Unproject(transform.AffineInverse() * to_document(point)) / layer.dimensions)
                .Clamp(Vector2.Zero, Vector2.One);
            if (_revealDrag is { } drag && drag.Path == RevealPath && drag.Document == document && drag.Layer == layer)
            {
                if (input is InputEventMouseMotion motion)
                {
                    var point = Uv(motion.Position);
                    if (point.IsFinite()) _revealDrag = (drag.Index, drag.Path, drag.Document, drag.Layer, point);
                    QueueRedraw();
                    AcceptEvent();
                    return;
                }
                if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false })
                {
                    _revealDrag = null;
                    var point = drag.Position;
                    if (point.IsFinite() && !point.IsEqualApprox(RevealPath[drag.Index]))
                        EmitSignal(SignalName.move_reveal_point, drag.Index, point);
                    QueueRedraw();
                    AcceptEvent();
                    return;
                }
                if (input is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true })
                {
                    // Cancel the in-progress move instead of falling through
                    // to the right-click point deletion handler.
                    _revealDrag = null;
                    QueueRedraw();
                    AcceptEvent();
                    return;
                }
                if (input is InputEventKey { Keycode: Key.Escape, Pressed: true })
                {
                    _revealDrag = null;
                    QueueRedraw();
                    AcceptEvent();
                    return;
                }
            }
            else _revealDrag = null;
            if (input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left or MouseButton.Right } click ||
                Input.IsKeyPressed(Key.Space))
            {
                if (!_operations.input(this, input)) base._input_canvas(input);
                return;
            }
            int closest = -1;
            float distance = 9 * 9;
            for (int i = 0; i < RevealPath.Length; i++)
            {
                var point = Screen(RevealPath[i]);
                float squared = point.DistanceSquaredTo(click.Position);
                if (squared >= distance) continue;
                distance = squared;
                closest = i;
            }
            if (closest >= 0)
            {
                if (click.ButtonIndex == MouseButton.Right)
                    EmitSignal(SignalName.reveal_point_remove_requested, closest);
                else
                {
                    _revealDrag = (closest, RevealPath, document, layer, RevealPath[closest]);
                    GrabFocus();
                }
                AcceptEvent();
                return;
            }
            if (click.ButtonIndex == MouseButton.Left && click.ShiftPressed)
            {
                int insertAt = -1;
                Vector2 point = default;
                if (RevealPath.Length < 64)
                    for (int i = 1; i < RevealPath.Length; i++)
                    {
                        var a = Screen(RevealPath[i - 1]);
                        var b = Screen(RevealPath[i]);
                        var span = b - a;
                        if (span.LengthSquared() < .001f) continue;
                        float t = (click.Position - a).Dot(span) / span.LengthSquared();
                        if (t <= 0 || t >= 1) continue;
                        float squared = (a + span * t).DistanceSquaredTo(click.Position);
                        if (squared >= distance) continue;
                        distance = squared;
                        insertAt = i;
                        point = Uv(a + span * t);
                    }
                if (insertAt >= 0) EmitSignal(SignalName.insert_reveal_point, insertAt, point);
                AcceptEvent();
                return;
            }
        }
        else _revealDrag = null;
        if (!_operations.input(this, input))
            base._input_canvas(input);
    }

    public override void _transform(Vector2 point, bool constrained, bool control)
    {
        if (!_operations.transform(this, point, constrained, control))
            base._transform(point, constrained, control);
    }
}
