using Godot;
using System;

internal sealed class CompositeWarpHandles
{
    private const float HitRadius = 11;
    private readonly Control _bounds, _overlay;
    private readonly TextureRect _image;
    private readonly Func<CompositeGraphNode?> _target;
    private readonly Func<double> _time;
    private readonly Action _pause;
    private readonly Action<CompositeGraphNode, int, Vector2> _commit;
    private readonly Action<string> _status;
    private CompositeGraphNode? _dragNode;
    private Vector2 _previewPoint, _grabOffset, _initial;
    private double _dragTime;
    private int _active = -1;

    internal CompositeWarpHandles(Control bounds, TextureRect image, Func<CompositeGraphNode?> target, Func<double> time,
        Action pause, Action<CompositeGraphNode, int, Vector2> commit, Action<string> status)
    {
        _bounds = bounds;
        _image = image;
        _target = target;
        _time = time;
        _pause = pause;
        _commit = commit;
        _status = status;
        _overlay = new Control { Name = "CompositeWarpHandles", MouseFilter = Control.MouseFilterEnum.Ignore };
        _bounds.AddChild(_overlay);
        _overlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _overlay.Draw += Draw;
        _bounds.FocusMode = Control.FocusModeEnum.Click;
        _bounds.GuiInput += Input;
        _bounds.FocusExited += Cancel;
    }

    internal void Refresh()
    {
        if (_dragNode != null && (_target() != _dragNode || _time() != _dragTime))
            Cancel();
        _overlay.QueueRedraw();
    }

    private Rect2 ImageRect => new(_image.Position, _image.Size);

    internal static string PointKey(CompositeGraphNode node, int index, bool vertical) =>
        (node.kind == CompositeWarpNodes.Mesh ? "vertex_" : "corner_") + index + (vertical ? "_y" : "_x");

    internal static Vector2[] Points(CompositeGraphNode node, double time)
    {
        bool mesh = node.kind == CompositeWarpNodes.Mesh;
        var points = new Vector2[mesh ? 9 : 4];
        for (int i = 0; i < points.Length; i++)
        {
            var initial = mesh ? CompositeMeshWarp.Source(i) : CompositeWarpNodes.UnitCorners[i];
            string x = PointKey(node, i, false), y = PointKey(node, i, true);
            points[i] = new Vector2(Read(x, initial.X), Read(y, initial.Y));
        }
        return points;

        float Read(string key, float fallback)
        {
            var authored = node.settings.GetValueOrDefault(key, fallback);
            return node.parameter_tracks.ContainsKey(key) ? node.Sample(key, time, authored).AsSingle() : authored.AsSingle();
        }
    }

    private void Draw()
    {
        if (_target() is not { } node || _image.Texture == null) return;
        var points = Points(node, _time());
        if (_dragNode == node && _active >= 0) points[_active] = _previewPoint;
        bool mesh = node.kind == CompositeWarpNodes.Mesh;
        var frame = ImageRect;
        var stroke = new Color(.31f, .9f, .83f, .95f);
        var outline = new Color(.04f, .09f, .13f, .95f);
        Vector2 ViewPoint(int i) => frame.Position + points[i] * frame.Size;
        void Edge(int first, int second)
        {
            var a = ViewPoint(first);
            var b = ViewPoint(second);
            if (!a.IsFinite() || !b.IsFinite()) return;
            _overlay.DrawLine(a, b, outline, 3.5f, true);
            _overlay.DrawLine(a, b, stroke, 1.5f, true);
        }
        for (int i = 0; i < points.Length; i++)
        {
            if (!mesh) Edge(i, (i + 1) % 4);
            else
            {
                if (i % 3 < 2) Edge(i, i + 1);
                if (i < 6) Edge(i, i + 3);
            }
        }
        for (int i = 0; i < points.Length; i++)
        {
            var point = ViewPoint(i);
            if (!point.IsFinite()) continue;
            bool active = i == _active && _dragNode == node;
            _overlay.DrawCircle(point, 7, outline);
            _overlay.DrawCircle(point, 5, active ? new Color(1, .8f, .42f) : stroke);
        }
    }

    private void Input(InputEvent value)
    {
        if (_target() is not { } node || _image.Texture == null) { Cancel(); return; }
        if (_dragNode != null && _dragNode != node) Cancel();
        if (_dragNode != null && (value is InputEventKey { Pressed: true, Keycode: Key.Escape } ||
            value is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right }))
        {
            Cancel();
            _bounds.AcceptEvent();
            return;
        }

        var frame = ImageRect;
        if (frame.Size.X <= 0 || frame.Size.Y <= 0) return;
        if (value is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
        {
            if (!button.Pressed)
            {
                if (_dragNode == null) return;
                Move(button.Position, frame);
                int index = _active;
                var point = _previewPoint;
                bool changed = !point.IsEqualApprox(_initial);
                Cancel();
                _bounds.AcceptEvent();
                if (!changed) return;
                var candidates = Points(node, _time());
                candidates[index] = point;
                bool valid = node.kind == CompositeWarpNodes.Mesh ? CompositeMeshWarp.Create(candidates) != null :
                    CompositeWarpNodes.ValidCornerLayout(candidates);
                if (valid) _commit(node, index, point);
                else _status("That edit would fold or collapse the warp.");
                return;
            }

            var points = Points(node, _time());
            float distance = HitRadius * HitRadius;
            int pointIndex = -1;
            for (int i = 0; i < points.Length; i++)
            {
                var center = frame.Position + points[i] * frame.Size;
                float gap = center.DistanceSquaredTo(button.Position);
                if (!float.IsFinite(gap) || gap >= distance) continue;
                distance = gap;
                pointIndex = i;
            }
            if (pointIndex < 0) return;
            _pause();
            _bounds.GrabFocus();
            _dragNode = node;
            _active = pointIndex;
            _dragTime = _time();
            _previewPoint = _initial = points[pointIndex];
            _grabOffset = _initial - (button.Position - frame.Position) / frame.Size;
            _bounds.AcceptEvent();
            Refresh();
        }
        else if (value is InputEventMouseMotion motion && _dragNode != null)
        {
            if ((motion.ButtonMask & MouseButtonMask.Left) == 0) { Cancel(); return; }
            Move(motion.Position, frame);
            _bounds.AcceptEvent();
            Refresh();
        }
    }

    private void Move(Vector2 pointer, Rect2 frame) =>
        _previewPoint = ((pointer - frame.Position) / frame.Size + _grabOffset).Clamp(new Vector2(-4, -4), new Vector2(5, 5));

    private void Cancel()
    {
        if (_dragNode == null) return;
        _dragNode = null;
        _active = -1;
        _overlay.QueueRedraw();
    }
}
