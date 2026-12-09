using Godot;
using System.Collections.Generic;

public partial class TimelinePhysicsOperations
{
    private sealed class StepSceneIndex
    {
        internal readonly KiwiTimelinePhysics Owner;
        internal readonly Dictionary<string, ActorData> Actors = new(System.StringComparer.Ordinal);
        internal readonly Dictionary<string, ActorClip> Clips = new(System.StringComparer.Ordinal);
        internal readonly List<Resource> Remotes = new();
        internal readonly List<Resource> Environments = new();
        internal readonly List<ActorData> WaveSources = new();

        internal StepSceneIndex(KiwiTimelinePhysics owner, ActorTimeline timeline)
        {
            Owner = owner;
            foreach (var actor in timeline.actors)
            {
                Actors.TryAdd(actor.id, actor);
                if (actor.type_id == "remote_transform") Remotes.Add(actor);
                if (actor.type_id == "environment_asset") Environments.Add(actor);
                if (HasParticleWaveImpact(actor)) WaveSources.Add(actor);
            }
            foreach (var clip in timeline.clips) Clips.TryAdd(clip.actor_id, clip);
        }
    }

    private StepSceneIndex? _stepScene;

    private Resource? FindActor(KiwiTimelinePhysics owner, string id) => _stepScene is { } index && index.Owner == owner
        ? index.Actors.GetValueOrDefault(id) : (Model(owner) as ActorTimeline)?.actor_for_id(id);

    private Resource? FindClip(KiwiTimelinePhysics owner, string id) => _stepScene is { } index && index.Owner == owner
        ? index.Clips.GetValueOrDefault(id) : (Model(owner) as ActorTimeline)?.clip_for_actor_id(id);

    private IEnumerable<Resource> SceneSources(KiwiTimelinePhysics owner, bool environment)
    {
        if (_stepScene is { } index && index.Owner == owner)
            return environment ? index.Environments : index.Remotes;
        return ReadSources(owner, environment ? "environment_asset" : "remote_transform");
    }

    private static IEnumerable<Resource> ReadSources(KiwiTimelinePhysics owner, string type)
    {
        if (Model(owner) is not ActorTimeline model) yield break;
        foreach (var actor in model.actors)
            if (actor.type_id == type) yield return actor;
    }
}
