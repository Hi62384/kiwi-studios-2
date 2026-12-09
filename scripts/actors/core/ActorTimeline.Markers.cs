using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Markers = Godot.Collections.Array<SceneTimelineMarker>;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class ActorTimeline
{
    internal Markers Markers { get; set; } = new();

    internal SceneTimelineMarker? FindMarker(string id) =>
        id.Length == 0 ? null : Markers.FirstOrDefault(marker => marker.id == id);

    internal double? MarkerTime(SceneTimelineMarker marker)
    {
        if (marker.anchor_actor_id.Length == 0) return marker.time;
        if (clip_for_actor_id(marker.anchor_actor_id) is not { playback_speed: > 0 } clip) return null;
        double time = clip.start_time + (marker.time - clip.source_offset) / clip.playback_speed;
        return clip.contains_time(time) ? time : null;
    }

    internal IEnumerable<(SceneTimelineMarker Marker, double Time)> ActiveMarkers()
    {
        foreach (var marker in Markers)
            if (MarkerTime(marker) is { } time && double.IsFinite(time)) yield return (marker, time);
    }

    internal void SaveMarker(string id, string caption, double time)
    {
        if (!double.IsFinite(time) || time < 0 || time > 86400) return;
        var existing = FindMarker(id);
        if (existing == null && id.Length > 0) return;
        caption = caption.Trim();
        if (caption.Length == 0) caption = "Marker";
        if (caption.Length > 80) caption = caption[..80];
        if (existing != null && existing.caption == caption && MarkerTime(existing) == time) return;
        string anchor = existing?.anchor_actor_id ?? "";
        if (anchor.Length > 0)
        {
            if (clip_for_actor_id(anchor) is not { playback_speed: > 0 } clip || !clip.contains_time(time)) return;
            time = clip.local_time(time);
        }
        var edited = new SceneTimelineMarker
        {
            id = existing?.id ?? Guid.NewGuid().ToString("N"), caption = caption, time = time, anchor_actor_id = anchor
        };
        var next = new Markers(Markers.Where(marker => marker.id != id).Append(edited)
            .OrderBy(marker => marker.time).ThenBy(marker => marker.id, StringComparer.Ordinal));
        _operations.ChangeMarkers(this, next, existing == null ? "Add timeline marker" : "Edit timeline marker");
    }

    internal void DeleteMarker(string id)
    {
        if (FindMarker(id) == null) return;
        _operations.ChangeMarkers(this, new Markers(Markers.Where(marker => marker.id != id)), "Delete timeline marker");
    }

    public void _apply_timeline_markers(Markers value)
    {
        Markers = value;
        EmitSignal(SignalName.changed);
    }

    public void _insert_scene_copies(Godot.Collections.Array<Settings> entries, Godot.Collections.Array<string> selection,
        Markers markers)
    {
        Markers = markers;
        _insert_copies(entries, selection);
    }

    public void _remove_scene_copies(Godot.Collections.Array<string> ids, Godot.Collections.Array<string> selection,
        Markers markers)
    {
        Markers = markers;
        _remove_copies(ids, selection);
    }
}

public partial class ActorTimelineOperations
{
    internal void ChangeMarkers(ActorTimeline timeline, Markers next, string action)
    {
        const string apply = nameof(ActorTimeline._apply_timeline_markers);
        History(timeline, action, apply, new Godot.Collections.Array { next },
            apply, new Godot.Collections.Array { timeline.Markers });
    }

    private static List<SceneTimelineMarker> CopyInstanceMarkers(ActorSceneData? source, Settings actors, string rootId,
        double first, double length, Settings ids)
    {
        var result = new List<SceneTimelineMarker>();
        if (source == null) return result;
        foreach (var marker in source.markers)
        {
            string anchor = rootId;
            double local = marker.time - first;
            if (marker.anchor_actor_id.Length > 0)
            {
                if (!actors.TryGetValue(marker.anchor_actor_id, out var mapped)) continue;
                anchor = mapped.AsString();
                local = marker.time;
            }
            else if (local < 0 || local >= length) continue;
            if (!double.IsFinite(local)) continue;
            var copy = new SceneTimelineMarker
            {
                id = Guid.NewGuid().ToString("N"), caption = marker.caption, time = local, anchor_actor_id = anchor
            };
            ids[marker.id] = copy.id;
            result.Add(copy);
        }
        return result;
    }

    private static void InsertSceneCopies(RefCounted owner, string label, Godot.Collections.Array<Settings> entries,
        Godot.Collections.Array<string> selection, Godot.Collections.Array<string> clipIds, List<SceneTimelineMarker> markers)
    {
        var previous = Selected(owner).Duplicate();
        if (markers.Count > 0 && owner is ActorTimeline timeline)
        {
            var next = new Markers(timeline.Markers.Concat(markers));
            History(owner, label, nameof(ActorTimeline._insert_scene_copies), new GArray { entries, selection, next },
                nameof(ActorTimeline._remove_scene_copies), new GArray { clipIds, previous, timeline.Markers });
        }
        else History(owner, label, "_insert_copies", new GArray { entries, selection },
            "_remove_copies", new GArray { clipIds, previous });
    }
}
