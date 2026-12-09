using Godot;
using System;
using System.Linq;

public partial class TimelineCanvasOperations
{
    private static readonly Color MarkerColor = new("c49efa");

    private static float MarkerX(Control canvas, double time) =>
        (float)(LabelWidth + (time - N(canvas, "scroll_time")) * N(canvas, "pixels_per_second"));

    private static void DrawMarkers(Control canvas, ActorTimeline timeline, Font font)
    {
        float labelEnd = LabelWidth;
        foreach (var (marker, time) in timeline.ActiveMarkers().OrderBy(entry => entry.Time))
        {
            float x = MarkerX(canvas, time);
            if (x < LabelWidth || x >= canvas.Size.X) continue;
            canvas.DrawColoredPolygon(new Vector2[] { new(Math.Max(LabelWidth, x - 4), 20),
                new(Math.Min(canvas.Size.X, x + 4), 20), new(x, 26) }, MarkerColor);
            canvas.DrawLine(new Vector2(x, 26), new Vector2(x, canvas.Size.Y), new Color(MarkerColor, .32f));
            if (x + 6 < labelEnd || canvas.Size.X - x < 18) continue;
            float width = Math.Min(105, canvas.Size.X - x - 6);
            canvas.DrawString(font, new Vector2(x + 6, 28), marker.caption, HorizontalAlignment.Left, width, 10, MarkerColor);
            labelEnd = x + 10 + Math.Min(width, font.GetStringSize(marker.caption, fontSize: 10).X);
        }
    }

    private void OpenMarkerEditor(Control canvas, ActorTimeline timeline, Vector2 pointer, bool bypassSnap)
    {
        double hitDistance = 8;
        SceneTimelineMarker? selected = null;
        foreach (var (marker, markerTime) in timeline.ActiveMarkers())
        {
            double distance = Math.Abs(MarkerX(canvas, markerTime) - pointer.X);
            if (distance >= hitDistance) continue;
            hitDistance = distance;
            selected = marker;
        }
        string id = selected?.id ?? "";
        var dialog = new ConfirmationDialog
        {
            Name = "TimelineMarkerEditor", Title = selected == null ? "Add Timeline Marker" : "Edit Timeline Marker",
            OkButtonText = "Save", Transient = true, Exclusive = true
        };
        var content = new VBoxContainer();
        dialog.AddChild(content);
        content.AddChild(new Label { Text = "Name" });
        var caption = new LineEdit { Text = selected?.caption ?? "Marker", MaxLength = 80 };
        content.AddChild(caption);
        content.AddChild(new Label { Text = "Time (seconds)" });
        var time = new SpinBox
        {
            MinValue = 0, MaxValue = 86400, Step = .001,
            Value = selected == null ? snapped_playhead(canvas, time_at(canvas, pointer.X), bypassSnap, false) :
                timeline.MarkerTime(selected) ?? 0
        };
        if (selected is { anchor_actor_id.Length: > 0 } && timeline.clip_for_actor_id(selected.anchor_actor_id) is { } anchor)
        {
            time.MinValue = anchor.start_time;
            time.MaxValue = Math.Max(anchor.start_time, anchor.start_time + anchor.duration - time.Step);
        }
        content.AddChild(time);
        dialog.RegisterTextEnter(caption);
        dialog.RegisterTextEnter(time.GetLineEdit());
        dialog.Confirmed += () =>
        {
            time.Apply();
            timeline.SaveMarker(id, caption.Text, time.Value);
        };
        if (selected != null)
        {
            var remove = dialog.AddButton("Delete", true, "delete");
            remove.Pressed += () =>
            {
                timeline.DeleteMarker(id);
                dialog.Hide();
            };
        }
        dialog.VisibilityChanged += () => { if (!dialog.Visible) dialog.QueueFree(); };
        canvas.AddChild(dialog);
        dialog.PopupCentered(new Vector2I(320, 148));
        caption.GrabFocus();
        caption.SelectAll();
    }
}
