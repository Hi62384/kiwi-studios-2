using Godot;
using System;
using System.Threading.Tasks;

internal static class EnvironmentSceneSurfaceBakeInspector
{
    internal static void Add(Control owner, VBoxContainer parent, ActorData actor, ActorTimeline timeline)
    {
        var status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        var bake = new Button { Text = "Bake active clip's surface weather" };
        var clear = new Button { Text = "Clear scene surface bake" };
        parent.AddChild(bake); parent.AddChild(clear); parent.AddChild(status);
        bool Alive() => GodotObject.IsInstanceValid(owner) && owner.IsInsideTree() && !owner.IsQueuedForDeletion() &&
            GodotObject.IsInstanceValid(status) && !status.IsQueuedForDeletion();
        void Report(string message) { if (Alive()) status.Text = message; }
        EnvironmentActorRuntime? Runtime()
        {
            foreach (var editor in owner.GetTree().GetNodesInGroup("actor_timeline_editors"))
                if (editor.Get("model").AsGodotObject() == timeline &&
                    editor.Get("physics").As<KiwiTimelinePhysics>()?._runtime(actor.id) is EnvironmentActorRuntime runtime &&
                    runtime.active) return runtime;
            return null;
        }
        void Store(Variant next)
        {
            string property = EnvironmentAccumulationHistory.SceneBakeProperty;
            var old = actor.values.GetValueOrDefault(property);
            void Apply(Variant value)
            {
                if (value.VariantType == Variant.Type.Nil) { actor.values.Remove(property); actor.EmitChanged(); }
                else actor.set_value(property, value);
                timeline.EmitSignal(ActorTimeline.SignalName.changed);
            }
            timeline.history.CreateAction("Change scene surface bake");
            timeline.history.AddDoMethod(Callable.From(() => Apply(next)));
            timeline.history.AddUndoMethod(Callable.From(() => Apply(old)));
            timeline.history.CommitAction();
        }
        var saved = actor.values.GetValueOrDefault(EnvironmentAccumulationHistory.SceneBakeProperty).AsGodotObject() as EnvironmentSurfaceBake;
        status.Text = saved != null ? $"Saved scene bake: {saved.positions.Length} locations, {saved.clocks.Length} timestamps. Stale or unmatched samples use live weather."
            : "Bake sampled surface locations using this clip's weather keys. Moving collider histories remain live.";
        clear.Disabled = saved == null;
        clear.Pressed += () => Store(default);
        bake.Pressed += async () =>
        {
            if (!Alive()) return;
            bake.Disabled = true; clear.Disabled = true;
            try
            {
                var runtime = Runtime();
                if (runtime?.source_document?.climate is not EnvironmentClimate climate ||
                    runtime.content is not KiwiEnvironmentRuntime environment ||
                    runtime.ClimateHistoryClip is not ActorClip clip)
                { Report("Move the playhead into the loaded environment clip first."); return; }
                if (EnvironmentAccumulationHistory.HasTransientOverrides(actor, runtime.ClimateHistoryOverrides))
                { Report("Commit temporary weather edits before baking the clip."); return; }
                var keys = environment.AccumulationHistory.CaptureKeys();
                if (keys.Length == 0)
                { Report("No static-exposure samples available. Enable surface weather; animated collider histories stay live."); return; }
                var frames = EnvironmentSurfaceBake.ClipFrames(clip, 1);
                if (frames.Length == 0) { Report("The clip must contain a 24 Hz sample within 0–100000 seconds."); return; }
                long signature = climate.surface_signature();
                long scope = EnvironmentAccumulationHistory.AuthoredSignature(actor, clip, null);
                using var snapshot = climate.copy_climate();
                snapshot.surface_bake = null;
                using var current = new Godot.Collections.Dictionary();
                var history = new EnvironmentAccumulationHistory();
                var result = EnvironmentSurfaceBake.Create(signature, keys, frames, scope);
                bool Unchanged() => Alive() && GodotObject.IsInstanceValid(runtime) &&
                    timeline.actor_for_id(actor.id) == actor && timeline.clips.Contains(clip) &&
                    runtime.source_document?.climate?.surface_signature() == signature &&
                    EnvironmentAccumulationHistory.AuthoredSignature(actor, clip, null) == scope &&
                    !EnvironmentAccumulationHistory.HasTransientOverrides(actor, runtime.ClimateHistoryOverrides);
                ulong lastYield = Time.GetTicksUsec();
                try
                {
                    for (int frame = 0; frame < frames.Length; frame++)
                    {
                        history.Prepare(snapshot, frames[frame] / 24.0, current, actor, clip, useBakes: false);
                        for (int i = 0; i < keys.Length; i++)
                        {
                            var key = keys[i];
                            result.samples[frame * keys.Length + i] = history.Sample(snapshot, key.Position, key.Exposure / 100f, key.ShelterPosition);
                            if (Time.GetTicksUsec() - lastYield < 6000) continue;
                            if (!Unchanged()) { Report("Bake cancelled: the scene or climate changed."); return; }
                            Report($"Baking clip weather: {frame + 1}/{frames.Length}");
                            await owner.ToSignal(owner.GetTree(), SceneTree.SignalName.ProcessFrame);
                            lastYield = Time.GetTicksUsec();
                            if (!Unchanged()) { Report("Bake cancelled: the scene or climate changed."); return; }
                        }
                    }
                    if (!Unchanged()) { Report("Bake cancelled: the scene or climate changed."); return; }
                    Store(result);
                    Report($"Baked {keys.Length} locations at {frames.Length} timestamps. Save the scene to persist it.");
                }
                finally { history.Reset(); }
            }
            catch (Exception error) { Report("Scene weather bake failed: " + error.Message); }
            finally
            {
                if (Alive() && GodotObject.IsInstanceValid(bake) && GodotObject.IsInstanceValid(clear))
                {
                    bake.Disabled = false;
                    clear.Disabled = actor.values.GetValueOrDefault(EnvironmentAccumulationHistory.SceneBakeProperty).VariantType == Variant.Type.Nil;
                }
            }
        };
    }
}
