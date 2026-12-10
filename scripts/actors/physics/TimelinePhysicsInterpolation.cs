using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class TimelinePhysicsOperations
{
    private static readonly string[] PowderFields={"points","velocities","powder_ids","powder_radii","powder_masses","powder_birth_times","powder_birth_positions","powder_birth_velocities","powder_sources","powder_compaction","powder_sleep","powder_contacts","powder_phase","powder_settle"};
    public void interpolate_points(Settings result,Settings left,Settings right,double fraction)
    {
        if (left.ContainsKey(ParticleHistoricalSimulation.StateKey) || right.ContainsKey(ParticleHistoricalSimulation.StateKey))
        {
            using var frame = (fraction >= 1 ? right : left).GetValueOrDefault(ParticleHistoricalSimulation.StateKey, new Settings()).AsGodotDictionary();
            result[ParticleHistoricalSimulation.StateKey] = frame.Duplicate(true);
        }
        FogMotionBridge.interpolate(result,left,right,fraction);KiwiDestructionBridge.interpolate(result,left,right,fraction);if(left.ContainsKey("structural"))result["structural"]=left["structural"].AsGodotDictionary().Duplicate(true);if(left.ContainsKey("destruction_events"))result["destruction_events"]=left["destruction_events"].AsGodotArray().Duplicate(true);else result.Remove("destruction_events");float weight=(float)fraction;
        if (left.ContainsKey("powder_ids") || right.ContainsKey("powder_ids")) InterpolatePowder(result, left, right, fraction);
        else if (left.ContainsKey("fluid_ids") || right.ContainsKey("fluid_ids"))
        {
            try
            {
            if (fraction >= 1 && right.ContainsKey("fluid_ids"))
            {
                foreach (string key in new[] { "points", "velocities", "fluid_ids", "fluid_masses", "fluid_foam", "fluid_density", "fluid_texture_origins", "fluid_birth_times", "fluid_birth_velocities", "fluid_time" })
                    if (right.TryGetValue(key, out var field)) result[key] = PackedCopy(field); else result.Remove(key);
                return;
            }
            if (!left.ContainsKey("fluid_ids"))
            {
                foreach (string key in new[] { "points", "velocities", "fluid_ids", "fluid_masses", "fluid_foam", "fluid_density", "fluid_texture_origins", "fluid_birth_times", "fluid_birth_velocities" })
                    if (right.TryGetValue(key, out var field)) result[key] = AppendPowder(field, field, Array.Empty<int>(), empty: true);
                    else result.Remove(key);
                result["initialized"] = false;
                return;
            }
            foreach (string key in new[] { "points", "velocities", "fluid_ids", "fluid_masses", "fluid_foam", "fluid_density", "fluid_texture_origins", "fluid_birth_times", "fluid_birth_velocities" })
                if (left.TryGetValue(key, out var field)) result[key] = key is "fluid_texture_origins" or "fluid_birth_times" or "fluid_birth_velocities" ? field : PackedCopy(field); else result.Remove(key);
            if (!right.ContainsKey("fluid_ids") || !left.ContainsKey("points") || !right.ContainsKey("points")) return;
            if (left.TryGetValue("initial_time", out var leftStart) && right.TryGetValue("initial_time", out var rightStart) &&
                !Mathf.IsEqualApprox(leftStart.AsDouble(), rightStart.AsDouble())) return;
            var ids = left["fluid_ids"].AsInt32Array();
            var points = left["points"].AsVector3Array();
            var nextIds = right["fluid_ids"].AsInt32Array();
            var next = right["points"].AsVector3Array();
            var foam = Get(left, "fluid_foam", Array.Empty<float>()).AsFloat32Array();
            var nextFoam = Get(right, "fluid_foam", Array.Empty<float>()).AsFloat32Array();
            var velocities = Get(left, "velocities", Array.Empty<Vector3>()).AsVector3Array();
            var nextVelocities = Get(right, "velocities", Array.Empty<Vector3>()).AsVector3Array();
            var densities = Get(left, "fluid_density", Array.Empty<float>()).AsFloat32Array();
            var nextDensities = Get(right, "fluid_density", Array.Empty<float>()).AsFloat32Array();
            var indices = new Dictionary<int, int>();
            for (int i = 0; i < Math.Min(nextIds.Length, next.Length); i++) indices.TryAdd(nextIds[i], i);
            float fluidWeight = float.IsFinite(weight) ? Math.Clamp(weight, 0, 1) : 0;
            for (int i = 0; i < Math.Min(points.Length, ids.Length); i++)
            {
                if (!indices.TryGetValue(ids[i], out int j)) continue;
                if (points[i].IsFinite() && next[j].IsFinite()) points[i] = points[i].Lerp(next[j], fluidWeight);
                if (i < foam.Length && j < nextFoam.Length && float.IsFinite(foam[i]) && float.IsFinite(nextFoam[j]))
                    foam[i] = Mathf.Lerp(foam[i], nextFoam[j], fluidWeight);
                if (i < velocities.Length && j < nextVelocities.Length && velocities[i].IsFinite() && nextVelocities[j].IsFinite())
                    velocities[i] = velocities[i].Lerp(nextVelocities[j], fluidWeight);
                if (i < densities.Length && j < nextDensities.Length && float.IsFinite(densities[i]) && float.IsFinite(nextDensities[j]))
                    densities[i] = Mathf.Lerp(densities[i], nextDensities[j], fluidWeight);
            }
            result["points"] = points;
            if (left.ContainsKey("fluid_foam")) result["fluid_foam"] = foam;
            if (left.ContainsKey("velocities")) result["velocities"] = velocities;
            if (left.ContainsKey("fluid_density")) result["fluid_density"] = densities;
            double first = Get(left, "fluid_time", double.NaN).AsDouble(), last = Get(right, "fluid_time", double.NaN).AsDouble();
            var births = Get(right, "fluid_birth_times", Array.Empty<double>()).AsFloat64Array();
            var birthPositions = Get(right, "fluid_texture_origins", Array.Empty<Vector3>()).AsVector3Array();
            if (!double.IsFinite(first) || !double.IsFinite(last) || last <= first ||
                points.Length != ids.Length || next.Length != nextIds.Length) return;
            if (births.Length != nextIds.Length)
            {
                var completed = new double[nextIds.Length]; Array.Fill(completed, double.NaN);
                Array.Copy(births, completed, Math.Min(births.Length, completed.Length));
                births = completed;
            }
            var hasBirthPosition = new bool[nextIds.Length];
            for (int i = 0; i < Math.Min(birthPositions.Length, hasBirthPosition.Length); i++)
                hasBirthPosition[i] = birthPositions[i].IsFinite();
            if (birthPositions.Length != nextIds.Length)
            {
                var completed = (Vector3[])next.Clone();
                Array.Copy(birthPositions, completed, Math.Min(birthPositions.Length, completed.Length));
                birthPositions = completed;
            }
            for (int i = 0; i < birthPositions.Length; i++)
                if (!hasBirthPosition[i]) birthPositions[i] = next[i];
            double sampleTime = first + (last - first) * fluidWeight;
            result["fluid_time"] = sampleTime;
            var existing = ids.ToHashSet();
            var added = new List<int>();
            for (int i = 0; i < nextIds.Length; i++)
                if (existing.Add(nextIds[i]) && double.IsFinite(births[i]) && births[i] >= first && births[i] <= sampleTime &&
                    birthPositions[i].IsFinite() && next[i].IsFinite()) added.Add(i);
            if (added.Count == 0) return;
            string[] alignedFields = { "velocities", "fluid_ids", "fluid_masses", "fluid_foam", "fluid_density" };
            foreach (string key in alignedFields)
                if (!left.ContainsKey(key) || !right.ContainsKey(key) || Count(left[key]) != ids.Length || Count(right[key]) != nextIds.Length) return;
            foreach (string key in alignedFields) result[key] = AppendPowder(result[key], right[key], added);
            var combined = new Vector3[points.Length + added.Count];
            Array.Copy(points, combined, points.Length);
            var combinedVelocities = result["velocities"].AsVector3Array();
            var initialVelocities = Get(right, "fluid_birth_velocities", Array.Empty<Vector3>()).AsVector3Array();
            for (int i = 0; i < added.Count; i++)
            {
                int index = added[i];
                double duration = last - births[index];
                float age = duration > 0 ? (float)Math.Clamp((sampleTime - births[index]) / duration, 0, 1) : 1;
                combined[points.Length + i] = birthPositions[index].Lerp(next[index], age);
                if (duration > 0 && hasBirthPosition[index])
                {
                    var linearVelocity = (next[index] - birthPositions[index]) / (float)duration;
                    if (linearVelocity.IsFinite()) combinedVelocities[points.Length + i] = linearVelocity;
                }
                if (duration > 0 && hasBirthPosition[index] && index < initialVelocities.Length && index < nextVelocities.Length &&
                    initialVelocities[index].IsFinite() && nextVelocities[index].IsFinite())
                {
                    // Interpolate position and velocity together so an emitted
                    // particle starts along its nozzle velocity instead of
                    // moving in a straight chord to its next simulated point.
                    float t2 = age * age, t3 = t2 * age;
                    var curved = birthPositions[index] * (2 * t3 - 3 * t2 + 1) +
                        initialVelocities[index] * (float)duration * (t3 - 2 * t2 + age) +
                        next[index] * (-2 * t3 + 3 * t2) +
                        nextVelocities[index] * (float)duration * (t3 - t2);
                    combinedVelocities[points.Length + i] = initialVelocities[index].Lerp(nextVelocities[index], age);
                    var curvedVelocity = birthPositions[index] * (float)((6 * t2 - 6 * age) / duration) +
                        initialVelocities[index] * (3 * t2 - 4 * age + 1) +
                        next[index] * (float)((-6 * t2 + 6 * age) / duration) +
                        nextVelocities[index] * (3 * t2 - 2 * age);
                    if (curved.IsFinite() && curvedVelocity.IsFinite())
                    {
                        combined[points.Length + i] = curved;
                        combinedVelocities[points.Length + i] = curvedVelocity;
                    }
                }
            }
            result["points"] = combined;
            result["velocities"] = combinedVelocities;
            var oldOrigins = Get(left, "fluid_texture_origins", left["points"]).AsVector3Array();
            if (oldOrigins.Length != ids.Length)
            {
                var completed = left["points"].AsVector3Array();
                Array.Copy(oldOrigins, completed, Math.Min(oldOrigins.Length, completed.Length));
                oldOrigins = completed;
            }
            result["fluid_texture_origins"] = AppendPowder(oldOrigins, birthPositions, added);
            var oldBirths = Get(left, "fluid_birth_times", Array.Empty<double>()).AsFloat64Array();
            if (oldBirths.Length != ids.Length)
            {
                var completed = new double[ids.Length]; Array.Fill(completed, first);
                Array.Copy(oldBirths, completed, Math.Min(oldBirths.Length, completed.Length));
                oldBirths = completed;
            }
            result["fluid_birth_times"] = AppendPowder(oldBirths, births, added);
            var oldInitialVelocities = Get(left, "fluid_birth_velocities", left["velocities"]).AsVector3Array();
            if (oldInitialVelocities.Length != ids.Length)
            {
                var completed = left["velocities"].AsVector3Array();
                Array.Copy(oldInitialVelocities, completed, Math.Min(oldInitialVelocities.Length, completed.Length));
                oldInitialVelocities = completed;
            }
            if (initialVelocities.Length != nextIds.Length)
            {
                var completed = right["velocities"].AsVector3Array();
                Array.Copy(initialVelocities, completed, Math.Min(initialVelocities.Length, completed.Length));
                initialVelocities = completed;
            }
            result["fluid_birth_velocities"] = AppendPowder(oldInitialVelocities, initialVelocities, added);
            }
            finally { FluidContactAbsorption.Sample(result, left, right, fraction); }
        }
        else
        {
            var points = left["points"].AsVector3Array();
            var next = right["points"].AsVector3Array();
            if (points.Length == next.Length)
            {
                for (int i = 0; i < points.Length; i++) points[i] = points[i].Lerp(next[i], weight);
                result["points"] = points;
            }
            var velocities = Get(left, "velocities", Array.Empty<Vector3>()).AsVector3Array();
            var nextVelocities = Get(right, "velocities", Array.Empty<Vector3>()).AsVector3Array();
            if (velocities.Length == nextVelocities.Length)
            {
                for (int i = 0; i < velocities.Length; i++) velocities[i] = velocities[i].Lerp(nextVelocities[i], weight);
                result["velocities"] = velocities;
            }
        }
    }
    private Settings BlendBake(Settings left,Settings right,double fraction,bool duplicateLeft){var result=snapshot(new Settings{["value"]=left})["value"].AsGodotDictionary();result["pose"]=left["pose"].AsTransform3D().InterpolateWith(right["pose"].AsTransform3D(),(float)fraction);interpolate_points(result,duplicateLeft?result.Duplicate(true):left,right,fraction);var bones=result["bones"].AsGodotDictionary();var rightBones=right["bones"].AsGodotDictionary();foreach(var name in bones.Keys)if(rightBones.ContainsKey(name)){var bone=bones[name].AsGodotDictionary();bone["pose"]=bone["pose"].AsTransform3D().InterpolateWith(rightBones[name].AsGodotDictionary()["pose"].AsTransform3D(),(float)fraction);}return result;}
    internal static (int Frame, double Fraction) BakeFrame(double from, double to, double rate, int count, double time)
    {
        if (count <= 1 || time <= from) return (0, 0);
        if (time >= to) return (count - 1, 0);
        double exact = Math.Clamp((time - from) * rate, 0, count - 1);
        double nearest = Math.Round(exact);
        if (Math.Abs(exact - nearest) < 1e-9) return ((int)nearest, 0);
        int frame = (int)Math.Floor(exact);
        if (frame >= count - 1) return (count - 1, 0);
        double first = from + frame / rate;
        double last = frame == count - 2 ? to : first + 1 / rate;
        double duration = last - first;
        return (frame, duration > 0 ? Math.Clamp((time - first) / duration, 0, 1) : 0);
    }

    public Settings baked(KiwiTimelinePhysics owner,Settings bake,double time)
    {
        if (!double.IsFinite(time)) return new Settings();
        if(Get(bake,"portable",false).AsBool()){var actor=Model(owner)!.Call("actor_for_id",Get(bake,"owner","")).As<ActorData>();var clip=actor!=null?Model(owner)!.Call("clip_for_actor_id",actor.id).As<ActorClip>():null;if(actor==null||clip==null||Get(bake,"portable_authored","").AsString()!=KiwiBakeEditing.portable_signature(actor)){warn(owner,"Reusable bake has physical edits; recalculate the interacting group.");return new Settings();}if(!double.IsFinite(clip.playback_speed)||clip.playback_speed==0)return new Settings();var source=bake.Duplicate();source["portable"]=false;source["signature"]=owner.signature;source["actor"]=bake["source_actor"];var value=baked(owner,source,KiwiBakeEditing.portable_time(bake,clip,time));if(value.Count==0)return value;string root=Get(bake,"portable_root","").AsString();var offset=root.Length>0?animated_world(owner,root,time,true,new Settings()):Transform3D.Identity;return KiwiBakeEditing.portable_state(value,bake,clip,offset);}
        double from=Get(bake,"from",double.NaN).AsDouble(),to=Get(bake,"to",double.NaN).AsDouble(),rate=Get(bake,"rate",double.NaN).AsDouble();
        if(Get(bake,"signature","").AsString()!=owner.signature||!double.IsFinite(from)||!double.IsFinite(to)||to<from||!double.IsFinite(rate)||rate<=0||time<from||time>to)return new Settings();var cache=Get(bake,"cache").AsGodotObject() as Resource;
        if (ActorDataOperations.ScriptIs(cache,"res://scripts/actors/physics/destruction/physics_bake_cache.gd"))
        {
            int count = cache!.Get("count").AsInt32();
            if (count <= 0) return new Settings();
            var (index, fraction) = BakeFrame(from, to, rate, count, time);
            string actorId = bake["actor"].AsString();
            using var leftFrame = cache.Call("frame", index).AsGodotDictionary();
            using var left = Get(leftFrame, actorId, new Settings()).AsGodotDictionary();
            string error = cache.Get("error").AsString();
            if (error.Length > 0) warn(owner, error);
            if (left.Count == 0) return new Settings();
            if (fraction <= 0) return snapshot(new Settings { ["value"] = left })["value"].AsGodotDictionary();
            using var rightFrame = cache.Call("frame", index + 1).AsGodotDictionary();
            using var right = Get(rightFrame, actorId, new Settings()).AsGodotDictionary();
            error = cache.Get("error").AsString();
            if (error.Length > 0) warn(owner, error);
            if (right.Count == 0) return new Settings();
            return BlendBake(left, right, fraction, false);
        }
        using var frames = Get(bake,"frames",new GArray()).AsGodotArray();
        if (frames.Count == 0) return new Settings();
        var (frame, weight) = BakeFrame(from, to, rate, frames.Count, time);
        using var firstFrame = frames[frame].AsGodotDictionary();
        if (weight <= 0) return snapshot(new Settings { ["value"] = firstFrame })["value"].AsGodotDictionary();
        using var nextFrame = frames[frame + 1].AsGodotDictionary();
        if (nextFrame.ContainsKey("powder_ids") && !nextFrame.ContainsKey("powder_phase"))
        {
            using var normalized = snapshot(new Settings { ["value"] = nextFrame })["value"].AsGodotDictionary();
            return BlendBake(firstFrame, normalized, weight, true);
        }
        return BlendBake(firstFrame, nextFrame, weight, true);
    }
}
