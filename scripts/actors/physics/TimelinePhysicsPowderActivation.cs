using System;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class TimelinePhysicsOperations
{
    // A trimmed source or an enable key can begin between two fixed steps.
    // Initialize at the actual activation, then integrate only its active tail.
    private double PowderActivationTime(KiwiTimelinePhysics owner, Resource actor, Resource clip,
        Settings config, double end, double dt)
    {
        double speed = clip.Get("playback_speed").AsDouble();
        if (!double.IsFinite(speed) || speed <= 0 || !double.IsFinite(dt) || dt <= 0) return end;
        double offset = clip.Get("source_offset").AsDouble();
        double clipStart = clip.Get("start_time").AsDouble();
        double minimum = end - dt;
        double authored = clipStart + (Math.Max(0, config["activation"].AsDouble()) - offset) / speed;
        double at = double.IsFinite(authored) ? Math.Clamp(authored, minimum, end) : end;
        if (actor is ActorData data)
            foreach (var track in data.animation_tracks)
            {
                if (track.path.Length == 0 || !(track.path[0] == "powder_enabled" ||
                    track.path.Length == 2 && track.path[0] == "physics" && track.path[1] == "enabled")) continue;
                foreach (var key in track.keys)
                {
                    double keyScene = clipStart + (key.time - offset) / speed;
                    if (key.value.AsBool() && double.IsFinite(keyScene) &&
                        keyScene >= minimum - 1e-9 && keyScene <= end + 1e-9)
                        at = Math.Max(at, Math.Clamp(keyScene, minimum, end));
                }
            }
        using var sampled = _settings.sample(actor, local(owner, actor, at) + 1e-10);
        return sampled["enabled"].AsBool() ? at : end;
    }
}
