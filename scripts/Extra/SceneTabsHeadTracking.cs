using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class SceneTabsOperations
{
    private static void AddTrackedHead(ActorTimelineEditor editor, Settings track,
        Func<double, double> onTimeline, Func<double, bool> inside, double fps)
    {
        if (editor.registry.get_definition("point_3d") is not { } definition) return;
        var rows = track["head_pose"].AsGodotArray<Settings>();
        var frames = rows.Select(row => (Time: row["time"].AsDouble(), Angles: row["angles"]))
            .Where(sample => double.IsFinite(sample.Time) && inside(sample.Time))
            .OrderBy(sample => sample.Time).ToArray();
        int first = Array.FindIndex(frames, frame => frame.Angles.VariantType == Variant.Type.Vector3 && frame.Angles.AsVector3().IsFinite());
        if (first < 0) return;
        double start = Math.Max(0, onTimeline(frames[first].Time));
        double duration = Math.Max(.05, onTimeline(frames[^1].Time) - start + 1 / Math.Max(1, fps));
        Vector3 previous = HeadRotation(frames[first].Angles.AsVector3());
        var actor = definition.create_actor(new Settings { [new StringName("rotation")] = previous });
        actor.display_name = track.GetValueOrDefault("face_title", "Face").AsString() + " · Relative Head Pose";
        var rotation = new ActorAnimationTrack { path = new[] { "rotation" }, label = "Head pose / Rotation" };
        bool held = false;
        for (int i = first; i < frames.Length; i++)
        {
            var (time, raw) = frames[i];
            if (raw.VariantType != Variant.Type.Vector3 || !raw.AsVector3().IsFinite())
            {
                if (!held && rotation.keys.Count > 0) rotation.keys[^1].interpolation = ActorKeyframe.Interpolation.STEP;
                held = true;
                continue;
            }
            Vector3 measured = HeadRotation(raw.AsVector3());
            var delta = measured - previous;
            previous += new Vector3(Mathf.Wrap(delta.X, -180, 180), Mathf.Wrap(delta.Y, -180, 180), Mathf.Wrap(delta.Z, -180, 180));
            rotation.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = Math.Max(0, onTimeline(time) - start), value = previous });
            held = false;
        }
        actor.animation_tracks.Add(rotation);
        var snapshots = new Godot.Collections.Array<Settings> { TrackingSnapshot(actor, duration, 0) };
        editor.model.paste_authored_snapshots(snapshots, start, "Add relative head orientation");
    }

    internal static Vector3 HeadRotation(Vector3 degrees)
    {
        var yaw = new Basis(Vector3.Up, Mathf.DegToRad(degrees.X));
        var pitch = new Basis(Vector3.Right, Mathf.DegToRad(degrees.Y));
        var roll = new Basis(Vector3.Back, Mathf.DegToRad(-degrees.Z));
        return (yaw * pitch * roll).GetEuler() * (180 / Mathf.Pi);
    }
}
