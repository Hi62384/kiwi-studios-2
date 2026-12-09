using Godot;
using System;

internal partial class FogSimulationInspector : Control
{
    private enum Channel { Density, Velocity, Obstacles, ActiveDensity, Boundaries }
    private float[] _values = Array.Empty<float>();
    private Vector2[] _arrows = Array.Empty<Vector2>();
    private int _resolution;
    private Channel _channel;
    private float _peak;

    internal static void Open(Control owner, ActorTimeline timeline, ActorData actor)
    {
        ActorTimelineEditor? editor = null;
        foreach (var node in owner.GetTree().GetNodesInGroup("actor_timeline_editors"))
        {
            if (node is not ActorTimelineEditor candidate || candidate.model != timeline) continue;
            editor = candidate;
            break;
        }
        if (editor == null) return;
        var dialog = new AcceptDialog { Title = "Fog Simulation · " + actor.display_name, OkButtonText = "Close" };
        owner.AddChild(dialog);
        var panel = new VBoxContainer { CustomMinimumSize = new Vector2(440, 325) };
        dialog.AddChild(panel);
        var controls = new HBoxContainer();
        panel.AddChild(controls);
        var channel = new OptionButton();
        foreach (string label in new[] { "Density", "Velocity", "Obstacle occupancy", "Cells containing fog", "Obstacle boundaries" }) channel.AddItem(label);
        controls.AddChild(channel);
        var axis = new OptionButton();
        foreach (string label in new[] { "X slice", "Y slice", "Z slice" }) axis.AddItem(label);
        axis.Select(1);
        controls.AddChild(axis);
        var plane = new HSlider { MinValue = 0, MaxValue = 0, Step = 1, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        plane.TooltipText = "Slice position";
        controls.AddChild(plane);
        var viewport = new FogSimulationInspector { SizeFlagsVertical = SizeFlags.ExpandFill };
        panel.AddChild(viewport);
        var caption = new Label();
        panel.AddChild(caption);
        var refresh = new Timer { WaitTime = .25 };
        dialog.AddChild(refresh);
        int resolution = 0;
        void Read()
        {
            if (!IsInstanceValid(editor) || editor.model != timeline || timeline.actor_for_id(actor.id) != actor)
            {
                dialog.QueueFree();
                return;
            }
            if (!editor.physics.display_states.TryGetValue(actor.id, out var entry) || entry.VariantType != Variant.Type.Dictionary)
            {
                Empty();
                return;
            }
            using var state = entry.AsGodotDictionary();
            int size = state.GetValueOrDefault("fog_n", 0).AsInt32();
            if (size is < 4 or > 32 || !state.ContainsKey("fog_density"))
            {
                Empty();
                return;
            }
            if (resolution != size)
            {
                resolution = size;
                plane.MaxValue = size - 1;
                plane.SetValueNoSignal(size / 2);
            }
            plane.Editable = true;
            int slice = (int)plane.Value;
            string info = viewport.ReadSlice(state, size, axis.Selected, slice, (Channel)channel.Selected);
            caption.Text = $"Slice {slice + 1} / {size}   ·   {size}³ grid   ·   {info}";
        }
        void Empty()
        {
            plane.Editable = false;
            viewport._resolution = 0;
            viewport.QueueRedraw();
            caption.Text = "No simulated fog at the current playhead.";
        }
        refresh.Timeout += Read;
        channel.ItemSelected += _ => Read();
        axis.ItemSelected += _ => Read();
        plane.ValueChanged += _ => Read();
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered(new Vector2I(510, 415));
        Read();
        if (!dialog.IsQueuedForDeletion()) refresh.Start();
    }

    private string ReadSlice(Godot.Collections.Dictionary state, int n, int axis, int slice, Channel channel)
    {
        _channel = channel;
        _resolution = n;
        if (_values.Length != n * n)
        {
            _values = new float[n * n];
            _arrows = new Vector2[n * n];
        }
        var density = channel is Channel.Density or Channel.ActiveDensity ? state["fog_density"].AsFloat32Array() : Array.Empty<float>();
        var solid = channel is Channel.Obstacles or Channel.Boundaries
            ? state.GetValueOrDefault("fog_solid", Array.Empty<byte>()).AsByteArray() : Array.Empty<byte>();
        var neighbors = channel == Channel.Boundaries ? FogTransportOperations.Topology(n).Neighbors : Array.Empty<int>();
        var velocity = channel == Channel.Velocity ? state.GetValueOrDefault("fog_velocity", Array.Empty<Vector3>()).AsVector3Array() : Array.Empty<Vector3>();
        int count = 0;
        _peak = 0;
        for (int row = 0; row < n; row++)
        for (int column = 0; column < n; column++)
        {
            int y = n - 1 - row;
            int source = axis switch
            {
                0 => slice + n * (y + n * column),
                1 => column + n * (slice + n * y),
                _ => column + n * (y + n * slice)
            };
            int cell = column + n * row;
            float amount;
            if (channel == Channel.Velocity)
            {
                var flow = source < velocity.Length && velocity[source].IsFinite() ? velocity[source] : Vector3.Zero;
                _arrows[cell] = axis switch { 0 => new Vector2(flow.Z, -flow.Y), 1 => new Vector2(flow.X, -flow.Z), _ => new Vector2(flow.X, -flow.Y) };
                amount = flow.Length();
            }
            else if (channel is Channel.Obstacles or Channel.Boundaries)
            {
                amount = source < solid.Length && solid[source] != 0 ? 1 : 0;
                if (amount > 0 && channel == Channel.Boundaries)
                {
                    amount = 0;
                    for (int side = 0; side < 6; side++)
                    {
                        int next = neighbors[source * 6 + side];
                        if (next >= 0 && next < solid.Length && solid[next] != 0) continue;
                        amount = 1;
                        break;
                    }
                }
            }
            else amount = source < density.Length && float.IsFinite(density[source]) ? Math.Max(0, density[source]) : 0;
            _values[cell] = amount;
            _peak = Math.Max(_peak, amount);
            if (amount > .00001f) count++;
        }
        QueueRedraw();
        return channel switch
        {
            Channel.Velocity => $"Peak speed {_peak:0.###} m/s",
            Channel.Obstacles => $"{count} occupied cells",
            Channel.Boundaries => $"{count} occupied cells touching a boundary",
            Channel.ActiveDensity => $"{count} cells containing fog",
            _ => $"Peak density {_peak:0.###}"
        };
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color("121e2a"));
        if (_resolution == 0) return;
        float cell = Math.Min(Size.X, Size.Y) / _resolution;
        var origin = (Size - Vector2.One * (cell * _resolution)) * .5f;
        var tint = _channel is Channel.Obstacles or Channel.Boundaries ? new Color("f0a168") : new Color("71dfca");
        var baseColor = new Color("1a2b39");
        for (int row = 0; row < _resolution; row++)
        for (int column = 0; column < _resolution; column++)
        {
            int index = column + _resolution * row;
            var position = origin + new Vector2(column, row) * cell;
            float strength = _channel is Channel.ActiveDensity or Channel.Obstacles or Channel.Boundaries
                ? (_values[index] > .00001f ? 1 : 0)
                : Math.Clamp(_values[index] / Math.Max(_peak, .00001f), 0, 1);
            DrawRect(new Rect2(position, Vector2.One * Math.Max(0, cell - .65f)),
                baseColor.Lerp(tint, _channel == Channel.Velocity ? strength * .23f : MathF.Sqrt(strength)));
            if (_channel != Channel.Velocity || _arrows[index].LengthSquared() < .00000001f) continue;
            var arrow = _arrows[index] * (cell * .78f / Math.Max(_peak, .00001f));
            var start = position + Vector2.One * (cell * .5f) - arrow * .5f;
            var end = start + arrow;
            var direction = arrow.Normalized();
            var left = -direction + direction.Orthogonal() * .55f;
            var right = -direction - direction.Orthogonal() * .55f;
            DrawLine(start, end, tint, 1, true);
            DrawLine(end, end + left * (arrow.Length() * .32f), tint, 1, true);
            DrawLine(end, end + right * (arrow.Length() * .32f), tint, 1, true);
        }
    }
}
