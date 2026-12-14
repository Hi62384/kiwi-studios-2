using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class SceneTabsOperations
{
    public bool open_video_tracking(TabBar owner, ActorData actor)
    {
        string footage = actor.get_value("video").AsString();
        if (footage.Length == 0) return false;
        int current = Active(owner);
        var documents = Documents(owner);
        string sceneId = current >= 0 && current < documents.Count
            ? documents[current].AsGodotDictionary().GetValueOrDefault("id", "").AsString() : "";
        string identity = $"video:{sceneId}:{actor.id}";
        int prior = Find(owner, "tracking", identity);
        if (prior >= 0)
        {
            capture_current(owner);
            open_index(owner, prior);
            return true;
        }

        bool sourceExists = Godot.FileAccess.FileExists(footage);
        var document = new MotionTrackingDocument
        {
            title = footage.GetFile().GetBaseName() + " Tracking",
            footage = footage,
            linked_actor_id = actor.id,
            source_scene_id = sceneId,
            source_modified = sourceExists ? (long)Godot.FileAccess.GetModifiedTime(footage) : 0
        };
        using var file = sourceExists ? Godot.FileAccess.Open(footage, Godot.FileAccess.ModeFlags.Read) : null;
        if (file != null) document.source_bytes = (long)file.GetLength();
        if (!open_simple_workspace(owner, "tracking", document)) return false;
        documents[Active(owner)].AsGodotDictionary()["identity"] = identity;
        return true;
    }

    private ActorTimelineEditor? TrackingScene(TabBar owner, MotionTrackingDocument tracking)
    {
        capture_current(owner);
        var documents = Documents(owner);
        int destination = -1;
        for (int index = documents.Count - 1; index >= 0; index--)
        {
            using var entry = documents[index].AsGodotDictionary();
            if (Kind(entry) != "scene") continue;
            if (destination < 0) destination = index;
            if (entry.GetValueOrDefault("id", "").AsString() == tracking.source_scene_id)
            {
                destination = index;
                break;
            }
        }
        if (destination >= 0) open_index(owner, destination);
        else new_scene(owner);
        return Timeline(owner) as ActorTimelineEditor;
    }

    public void tracking_light_to_scene(TabBar owner, Resource source, Vector3 towardLight, Color tint, double energy, double softness = 1, double angularSize = .5)
    {
        if (source is not MotionTrackingDocument tracking || !towardLight.IsFinite() || towardLight.IsZeroApprox() ||
            !double.IsFinite(energy) || !double.IsFinite(softness) || !double.IsFinite(angularSize) || TrackingScene(owner, tracking) is not { } editor ||
            editor.registry.get_definition("directional_light") is not { } definition) return;
        var direction = towardLight.Normalized();
        var up = Math.Abs(direction.Y) > .99f ? Vector3.Right : Vector3.Up;
        var orientation = Basis.LookingAt(-direction, up).GetEuler() * (180 / Mathf.Pi);
        using var setting = new Settings
        {
            [new StringName("rotation")] = orientation,
            [new StringName("color")] = tint,
            [new StringName("energy")] = Math.Clamp(energy, 0, 16),
            [new StringName("shadow_blur")] = Math.Clamp(softness, 0, 8),
            [new StringName("angular_distance")] = Math.Clamp(angularSize, 0, 90),
            [new StringName("shadows")] = true
        };
        var actor = definition.create_actor(setting);
        actor.display_name = "Matched Shadow Light";
        var clip = editor.model.clip_for_actor_id(tracking.linked_actor_id);
        double start = clip?.start_time ?? 0;
        double end = tracking.camera_samples.Select(row => row.GetValueOrDefault("time", 0.0).AsDouble())
            .Where(double.IsFinite).DefaultIfEmpty(0).Max();
        double duration = clip?.duration ?? Math.Max(.1, end + 1.0 / 24);
        var snapshots = new Godot.Collections.Array<Settings> { TrackingSnapshot(actor, duration, 0) };
        editor.model.paste_authored_snapshots(snapshots, start, "Add shadow-matched light");
    }

    public void tracking_proxy_to_scene(TabBar owner, Resource source, Mesh mesh)
    {
        string role = mesh.GetMeta("reconstruction_role", "").AsString();
        if (source is not MotionTrackingDocument tracking || role is not ("Render Geometry" or "Collision Proxy" or "Occlusion Proxy") ||
            TrackingScene(owner, tracking) is not { } editor ||
            editor.registry.get_definition("basic_mesh") is not { } definition) return;
        using var values = new Settings { [new StringName("mesh_path")] = mesh };
        var actor = definition.create_actor(values);
        using var physics = new Settings
        {
            ["enabled"] = true, ["body_mode"] = 1, ["shape"] = 6, ["collision"] = true, ["collision_only"] = true
        };
        if (role == "Collision Proxy")
            actor.set_value("physics", physics);
        actor.display_name = mesh.ResourceName.Length > 0 ? mesh.ResourceName : role;
        var clip = editor.model.clip_for_actor_id(tracking.linked_actor_id);
        double end = tracking.camera_samples.Select(row => row.GetValueOrDefault("time", 0d).AsDouble())
            .Where(double.IsFinite).DefaultIfEmpty(0d).Max();
        var snapshots = new Godot.Collections.Array<Settings>
        {
            TrackingSnapshot(actor, clip?.duration ?? Math.Max(.1, end + 1.0 / 24), 0)
        };
        editor.model.paste_authored_snapshots(snapshots, clip?.start_time ?? 0, "Add reconstruction proxy");
    }

    public void tracking_to_scene(TabBar owner, Resource source, string id)
    {
        if (source is not MotionTrackingDocument tracking) return;
        bool camera = id == "::camera::";
        bool cloud = id == "::points::";
        const string objectPrefix = "::object::";
        const string headPrefix = "::head::";
        const string expressionPrefix = "::expressions::";
        bool expression = id.StartsWith(expressionPrefix, StringComparison.Ordinal);
        var expressionTrack = expression ? MotionTrackingWorkspace.FindExpressionTrack(tracking, id[expressionPrefix.Length..]) : null;
        bool head = id.StartsWith(headPrefix, StringComparison.Ordinal);
        using var headPose = head ? MotionTrackingWorkspace.FindHeadPoseTrack(tracking, id[headPrefix.Length..]) : null;
        bool movingObject = id.StartsWith(objectPrefix, StringComparison.Ordinal);
        string objectId = movingObject ? id[objectPrefix.Length..] : "";
        var objectTrack = movingObject ? tracking.ObjectTrack(objectId) : null;
        var track = tracking.tracks.FirstOrDefault(item => item.GetValueOrDefault("id", "").AsString() == id);
        if (!camera && !cloud && !movingObject && !head && !expression && track == null || camera && tracking.camera_samples.Count == 0 ||
            expression && expressionTrack == null ||
            cloud && !MotionTrackingWorkspace.ReconstructionCurrent(tracking) ||
            head && headPose == null ||
            movingObject && (objectId.Length > 0 && objectTrack == null ||
                !(objectTrack?.samples ?? tracking.object_samples).Any(row => row["valid"].AsBool()))) return;
        var allSamples = track == null ? Array.Empty<MotionTrackingWorkspace.Sample>()
            : MotionTrackingWorkspace.ReadSamples(track).Where(sample => sample.Point.IsFinite()).OrderBy(sample => sample.Time).ToArray();
        var samples = allSamples.Where(sample => !sample.Lost).ToArray();
        if (!camera && !cloud && !movingObject && !head && !expression && samples.Length == 0) return;

        using var media = ActorVideo.info(tracking.footage);
        double rate = media.GetValueOrDefault("fps", 0.0).AsDouble();
        if (!double.IsFinite(rate) || rate <= 0) rate = tracking.source_frame_rate;
        double fps = double.IsFinite(rate) && rate > 0 ? Math.Clamp(rate, 1, 240) : 24;
        if (TrackingScene(owner, tracking) is not { } editor) return;
        var model = editor.model;
        var original = model.actor_for_id(tracking.linked_actor_id);
        var clip = original != null ? model.clip_for_actor_id(original.id) : null;
        Vector2 viewportSize = editor.runtime_holder?.GetViewport().GetVisibleRect().Size ?? new Vector2(1280, 720);
        var existingRuntime = clip != null ? editor._runtime_for_clip(clip.id) as ActorUIRuntime : null;
        string video = original != null ? original.get_value("video").AsString() : "";
        bool matches = CompositeFootageRelink.SameSource(video, tracking.footage);
        if (!matches) { clip = null; original = null; existingRuntime = null; }

        double OnTimeline(double sourceTime) => clip != null
            ? clip.start_time + (sourceTime - clip.source_offset) / Math.Max(.00001, clip.playback_speed)
            : sourceTime;
        bool Inside(double sourceTime) => clip == null || OnTimeline(sourceTime) >= clip.start_time - .0001 &&
            OnTimeline(sourceTime) < clip.start_time + clip.duration + .0001;
        if (expressionTrack != null)
        {
            // Capture the source clip time transform before opening a modal scene dialog.
            double sourceStart=clip?.source_offset??double.NegativeInfinity;
            double sourceSpeed=clip==null?1:Math.Max(.00001,clip.playback_speed);
            double sourceTimelineStart=clip?.start_time??0;
            double sourceEnd=clip==null?double.PositiveInfinity:sourceStart+clip.duration*sourceSpeed;
            double ExpressionTimeline(double at)=>double.IsNegativeInfinity(sourceStart)?at:
                sourceTimelineStart+(at-sourceStart)/sourceSpeed;
            OpenTrackedExpressionMapping(editor, expressionTrack.Duplicate(true), (double[])tracking.shot_cuts.Clone(),
                fps, ExpressionTimeline, at=>at>=sourceStart-1e-6&&at<sourceEnd, sourceEnd);
            return;
        }
        if (headPose != null)
        {
            AddTrackedHead(editor, headPose, OnTimeline, Inside, fps * (clip?.playback_speed ?? 1));
            return;
        }
        if (cloud)
        {
            if (editor.registry.get_definition("point_3d") is not { } definition3d) return;
            var times = tracking.camera_samples.Select(row => row["time"].AsDouble()).Where(Inside).ToArray();
            if (times.Length == 0) return;
            double start3d = Math.Max(0, OnTimeline(times[0]));
            double duration3d = Math.Max(.1, OnTimeline(times[^1]) - start3d + 1 / fps);
            var root = definition3d.create_actor(new Settings());
            root.display_name = "Reconstructed Points";
            root.link_timeline_children = true;
            root.show_timeline_children = false;
            var points = new Godot.Collections.Array<Settings>
            {
                TrackingSnapshot(root, duration3d, 0)
            };
            foreach (var sample in tracking.reconstructed_points)
            {
                var marker3d = definition3d.create_actor(new Settings { [new StringName("position")] = sample["position"] });
                marker3d.parent_id = root.id;
                marker3d.display_name = sample["title"].AsString();
                points.Add(TrackingSnapshot(marker3d, duration3d, points.Count));
            }
            model.paste_authored_snapshots(points, start3d, "Add reconstructed points");
            return;
        }
        if (camera)
        {
            var calibrated = tracking.camera_samples.Select(sample =>
                (Time: sample["time"].AsDouble(), Pose: sample["pose"].AsTransform3D()))
                .Where(sample => double.IsFinite(sample.Time) && sample.Pose.IsFinite() && Inside(sample.Time))
                .OrderBy(sample => sample.Time).DistinctBy(sample => sample.Time).ToArray();
            var frames = new List<(double Time, Transform3D Pose, bool Hold)>();
            if (clip != null && (calibrated.Length == 0 || clip.source_offset < calibrated[0].Time - .000001) &&
                MotionTrackingWorkspace.CameraAt(tracking, clip.source_offset, 1.1 / fps) is { } trimmedPose &&
                trimmedPose.IsFinite())
                frames.Add((clip.start_time, trimmedPose,
                    calibrated.Length > 0 && !FootageShotCuts.SameShot(tracking.shot_cuts, clip.source_offset, calibrated[0].Time)));
            for (int index = 0; index < calibrated.Length; index++)
            {
                var sample = calibrated[index];
                bool hold = index + 1 < calibrated.Length &&
                    !FootageShotCuts.SameShot(tracking.shot_cuts, sample.Time, calibrated[index + 1].Time);
                if (frames.Count > 0 && frames[^1].Hold)
                {
                    double cut = FootageShotCuts.Bounds(tracking.shot_cuts, sample.Time).Start;
                    if (double.IsFinite(cut) && cut < sample.Time - .000001 && Inside(cut))
                        frames.Add((OnTimeline(cut), sample.Pose, false));
                }
                frames.Add((OnTimeline(sample.Time), sample.Pose, hold));
            }
            AddCalibratedCamera(editor, tracking.camera_fov, tracking.camera_principal, frames.ToArray(),
                fps * (clip?.playback_speed ?? 1), clip == null ? null : clip.start_time + clip.duration);
            return;
        }
        Vector2 AtPoint(Vector2 point, double time)
        {
            var offset = point - Vector2.One * .5f;
            if (original?.type_id.ToString() != "video_2d") return offset * viewportSize;
            using var values = ActorAnimation.sampled_values(original, time);
            var size = values.GetValueOrDefault("size", existingRuntime?.bounds().Size ?? viewportSize).AsVector2();
            var position = values.GetValueOrDefault("position", Vector2.Zero).AsVector2();
            var scale = values.GetValueOrDefault("scale", Vector2.One).AsVector2();
            float angle = values.GetValueOrDefault("rotation", 0.0).AsSingle();
            return position + (offset * size * scale).Rotated(Mathf.DegToRad(angle));
        }
        if (movingObject)
        {
            AddTrackedObject(editor, objectTrack?.title, objectTrack?.region ?? tracking.object_region,
                objectTrack?.samples ?? tracking.object_samples, AtPoint, OnTimeline, Inside, fps);
            return;
        }
        if (clip != null)
            samples = samples.Where(sample => Inside(sample.Time)).ToArray();
        if (samples.Length == 0) return;
        Vector2 At(MotionTrackingWorkspace.Sample sample) => AtPoint(sample.Point, sample.Time);

        var definition = editor.registry.get_definition("basic_shape_2d");
        if (definition == null) return;
        var markerColor = new Color("68e9c9");
        var actor = definition.create_actor(new Settings
        {
            [new StringName("position")] = At(samples[0]),
            [new StringName("color")] = markerColor,
            [new StringName("size")] = new Vector2(20, 20)
        });
        actor.display_name = track!.GetValueOrDefault("title", "Point").AsString() + " • Tracking";
        double start = Math.Max(0, OnTimeline(samples[0].Time));
        double duration = Math.Max(.05, OnTimeline(samples[^1].Time) - start + 1 / fps);
        var positionTrack = new ActorAnimationTrack { path = new[] { "position" }, label = "Tracking / Position" };
        foreach (var sample in samples)
        {
            positionTrack.keys.Add(new ActorKeyframe
            {
                id = ActorData.new_id(), time = Math.Max(0, OnTimeline(sample.Time) - start), value = At(sample)
            });
        }
        actor.animation_tracks.Add(positionTrack);
        var coverage = new ActorAnimationTrack { path = new[] { "color" }, label = "Tracking / Visibility" };
        bool? lastVisible = null;
        foreach (var sample in allSamples)
        {
            if (sample.Time < samples[0].Time || sample.Time > samples[^1].Time) continue;
            bool visible = !sample.Lost;
            if (lastVisible == visible) continue;
            lastVisible = visible;
            var color = markerColor;
            color.A = visible ? 1 : 0;
            coverage.keys.Add(new ActorKeyframe
            {
                id = ActorData.new_id(), time = Math.Max(0, OnTimeline(sample.Time) - start),
                value = color, interpolation = ActorKeyframe.Interpolation.STEP
            });
        }
        if (coverage.keys.Count > 1) actor.animation_tracks.Add(coverage);
        var rows = new Godot.Collections.Array<Settings> { TrackingSnapshot(actor, duration, 0) };
        model.paste_authored_snapshots(rows, start, "Add tracked point");
    }

    private static void AddTrackedObject(ActorTimelineEditor editor, string? label, Rect2 region, IEnumerable<Settings> rows,
        Func<Vector2, double, Vector2> map, Func<double, double> onTimeline, Func<double, bool> inside, double fps)
    {
        if (editor.registry.get_definition("basic_shape_2d") is not { } definition) return;
        var frames = new List<(double Time, Vector2 Position, Vector2 Size, float Rotation, bool Visible)>();
        foreach (var row in rows)
        {
            double time = row["time"].AsDouble();
            if (!inside(time)) continue;
            if (!row["valid"].AsBool())
            {
                frames.Add((onTimeline(time), Vector2.Zero, Vector2.Zero, 0, false));
                continue;
            }
            var corners = MotionTrackingWorkspace.ObjectCorners(region, row["matrix"].AsFloat64Array());
            if (corners.Length != 4) continue;
            var topLeft = map(corners[0], time);
            var horizontal = map(corners[1], time) - topLeft;
            var vertical = map(corners[3], time) - topLeft;
            var origin = map(row["position"].AsVector2(), time);
            frames.Add((onTimeline(time), origin, new Vector2(horizontal.Length(), vertical.Length()),
                Mathf.RadToDeg(horizontal.Angle()), true));
        }
        var valid = frames.Where(frame => frame.Visible).OrderBy(frame => frame.Time).ToArray();
        if (valid.Length == 0) return;
        var first = valid[0];
        double start = Math.Max(0, first.Time), duration = Math.Max(.05, frames.Max(frame => frame.Time) - start + 1 / fps);
        var color = new Color(1, .78f, .38f, .35f);
        var actor = definition.create_actor(new Settings
        {
            [new StringName("position")] = first.Position, [new StringName("size")] = first.Size,
            [new StringName("rotation")] = first.Rotation, [new StringName("color")] = color
        });
        actor.display_name = label == null ? "Tracked Object" : label + " • Tracking";
        ActorAnimationTrack Track(string name) => new() { path = new[] { name }, label = "Object Tracking / " + name.Capitalize() };
        var position = Track("position");
        var size = Track("size");
        var rotation = Track("rotation");
        var coverage = Track("color");
        float previous = first.Rotation;
        foreach (var frame in valid)
        {
            double at = Math.Max(0, frame.Time - start);
            previous += Mathf.Wrap(frame.Rotation - previous, -180, 180);
            position.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = at, value = frame.Position });
            size.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = at, value = frame.Size });
            rotation.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = at, value = previous });
        }
        bool? visible = null;
        foreach (var frame in frames.Where(frame => frame.Time >= first.Time).OrderBy(frame => frame.Time))
        {
            if (frame.Visible == visible) continue;
            visible = frame.Visible;
            var tint = color;
            if (!frame.Visible) tint.A = 0;
            coverage.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = Math.Max(0, frame.Time - start),
                value = tint, interpolation = ActorKeyframe.Interpolation.STEP });
        }
        foreach (var track in new[] { position, size, rotation, coverage }) actor.animation_tracks.Add(track);
        editor.model.paste_authored_snapshots(new Godot.Collections.Array<Settings> { TrackingSnapshot(actor, duration, 0) },
            start, "Add tracked object");
    }

    private static void AddCalibratedCamera(ActorTimelineEditor editor, double fov, Vector2 principal,
        (double Time, Transform3D Pose, bool Hold)[] frames,
        double fps, double? clipEnd)
    {
        if (frames.Length == 0 || editor.registry.get_definition("camera_3d") is not { } definition) return;
        var first = frames[0];
        double start = Math.Max(0, first.Time);
        double duration = Math.Max(.05, frames[^1].Time - start + 1 / fps);
        if (clipEnd is { } end) duration = Math.Min(duration, end - start);
        if (duration <= 0) return;
        var previous = first.Pose.Basis.GetEuler() * (180 / Mathf.Pi);
        var actor = definition.create_actor(new Settings
        {
            [new StringName("position")] = first.Pose.Origin, [new StringName("rotation")] = previous, [new StringName("fov")] = fov
        });
        actor.set_value("lens_center", principal);
        actor.display_name = "Calibrated Camera";
        var positions = new ActorAnimationTrack { path = new[] { "position" }, label = "Camera Solve / Position" };
        var rotations = new ActorAnimationTrack { path = new[] { "rotation" }, label = "Camera Solve / Rotation" };
        foreach (var frame in frames)
        {
            var next = frame.Pose.Basis.GetEuler() * (180 / Mathf.Pi);
            for (int axis = 0; axis < 3; axis++) next[axis] = previous[axis] + Mathf.Wrap(next[axis] - previous[axis], -180, 180);
            double local = Math.Max(0, frame.Time - start);
            var interpolation = frame.Hold ? ActorKeyframe.Interpolation.STEP : ActorKeyframe.Interpolation.LINEAR;
            positions.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = local, value = frame.Pose.Origin, interpolation = interpolation });
            rotations.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = local, value = next, interpolation = interpolation });
            previous = next;
        }
        actor.animation_tracks.Add(positions);
        actor.animation_tracks.Add(rotations);
        var rows = new Godot.Collections.Array<Settings> { TrackingSnapshot(actor, duration, 0) };
        editor.model.paste_authored_snapshots(rows, start, "Add calibrated camera");
    }

    private static Settings TrackingSnapshot(ActorData actor, double duration, int layer) => new()
    {
        ["actor"] = actor, ["source_id"] = actor.id, ["source_parent"] = actor.parent_id,
        ["start"] = 0.0, ["duration"] = duration, ["offset"] = 0.0, ["speed"] = 1.0, ["layer"] = layer
    };
}
