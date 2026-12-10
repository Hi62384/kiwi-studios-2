using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class TimelinePhysicsOperations
{
    private static readonly string[] PowderCollections =
        { "powder_deposits", "powder_cells", "powder_inventory", "powder_supports", "powder_releases", "powder_cleared", "powder_bonds", PowderSurfaceWear.StateKey, "powder_wear_count", "powder_wear_restored", "powder_wear_warning" };

    private void InterpolatePowder(Settings result, Settings left, Settings right, double fraction)
    {
        bool hasLeft = left.ContainsKey("powder_ids"), hasRight = right.ContainsKey("powder_ids");
        var source = !hasLeft || hasRight && fraction >= 1 ? right : left;
        bool angular = left.ContainsKey(PowderAngularMotion.Orientations) || right.ContainsKey(PowderAngularMotion.Orientations);
        foreach (string key in PowderCollections)
            if (source.TryGetValue(key, out var value))
                result[key] = value.VariantType == Variant.Type.Dictionary
                    ? Variant.From(value.AsGodotDictionary().Duplicate(true)) : value;
            else result.Remove(key);
        foreach (string key in PowderFields)
        {
            var field = PowderField(source, key);
            result[key] = key is "powder_birth_times" or "powder_birth_positions" or "powder_birth_velocities"
                ? field : PackedCopy(field);
        }
        if (angular)
        {
            int count = !hasLeft && fraction < 1 ? 0 : Count(source["powder_ids"]);
            result[PowderAngularMotion.Orientations] = PowderAngularMotion.ReadOrientations(source, count);
            result[PowderAngularMotion.BirthOrientations] = PowderAngularMotion.ReadBirthOrientations(source, count);
            result[PowderAngularMotion.Spins] = PowderAngularMotion.ReadSpins(source, count);
        }
        result["initialized"] = source["initialized"];
        result["powder_time"] = source["powder_time"];
        if (!hasLeft && fraction < 1)
        {
            foreach (string key in PowderFields) result[key] = AppendPowder(result[key], result[key], Array.Empty<int>(), empty: true);
            result["initialized"] = false;
            return;
        }
        if (!hasLeft || !hasRight || fraction <= 0 || fraction >= 1 ||
            !Mathf.IsEqualApprox(left["initial_time"].AsDouble(), right["initial_time"].AsDouble())) return;

        double start = left["powder_time"].AsDouble(), end = right["powder_time"].AsDouble();
        if (!double.IsFinite(start) || !double.IsFinite(end) || end <= start) return;
        double time = Mathf.Lerp(start, end, fraction);
        result["powder_time"] = time;
        float weight = (float)fraction;
        var ids = left["powder_ids"].AsInt32Array();
        var nextIds = right["powder_ids"].AsInt32Array();
        var points = left["points"].AsVector3Array();
        var nextPoints = right["points"].AsVector3Array();
        var velocities = left["velocities"].AsVector3Array();
        var nextVelocities = right["velocities"].AsVector3Array();
        var compaction = left["powder_compaction"].AsFloat32Array();
        var nextCompaction = right["powder_compaction"].AsFloat32Array();
        Vector4[] orientations = angular ? PowderAngularMotion.ReadOrientations(left, ids.Length) : Array.Empty<Vector4>();
        Vector4[] nextOrientations = angular ? PowderAngularMotion.ReadOrientations(right, nextIds.Length) : Array.Empty<Vector4>();
        Vector4[] birthOrientations = angular ? PowderAngularMotion.ReadBirthOrientations(left, ids.Length) : Array.Empty<Vector4>();
        Vector4[] nextBirthOrientations = angular ? PowderAngularMotion.ReadBirthOrientations(right, nextIds.Length) : Array.Empty<Vector4>();
        Vector3[] spins = angular ? PowderAngularMotion.ReadSpins(left, ids.Length) : Array.Empty<Vector3>();
        Vector3[] nextSpins = angular ? PowderAngularMotion.ReadSpins(right, nextIds.Length) : Array.Empty<Vector3>();
        void MixGrain(int at, int next)
        {
            if (at >= points.Length || next >= nextPoints.Length) return;
            if (points[at].IsFinite() && nextPoints[next].IsFinite()) points[at] = points[at].Lerp(nextPoints[next], weight);
            if (at < velocities.Length && next < nextVelocities.Length && velocities[at].IsFinite() && nextVelocities[next].IsFinite())
                velocities[at] = velocities[at].Lerp(nextVelocities[next], weight);
            if (at < compaction.Length && next < nextCompaction.Length && float.IsFinite(compaction[at]) && float.IsFinite(nextCompaction[next]))
                compaction[at] = Mathf.Lerp(compaction[at], nextCompaction[next], weight);
            if (!angular) return;
            orientations[at] = PowderAngularMotion.Pack(PowderAngularMotion.Orientation(orientations[at])
                .Slerp(PowderAngularMotion.Orientation(nextOrientations[next]), weight));
            spins[at] = spins[at].Lerp(nextSpins[next], weight);
        }
        void WriteSpin()
        {
            if (!angular) return;
            result[PowderAngularMotion.Orientations] = orientations;
            result[PowderAngularMotion.BirthOrientations] = birthOrientations;
            result[PowderAngularMotion.Spins] = spins;
        }
        if (ids.AsSpan().SequenceEqual(nextIds))
        {
            for (int i = 0; i < Math.Min(points.Length, ids.Length); i++) MixGrain(i, i);
            result["points"] = points;
            result["velocities"] = velocities;
            result["powder_compaction"] = compaction;
            WriteSpin();
            return;
        }

        // Deposition and source births can compact or replace slots between samples.
        var remaining = new Dictionary<int, int>(nextIds.Length);
        for (int i = 0; i < nextIds.Length; i++) remaining[nextIds[i]] = i;
        for (int i = 0; i < ids.Length; i++)
            if (remaining.Remove(ids[i], out int next)) MixGrain(i, next);

        var births = PowderField(right, "powder_birth_times").AsFloat64Array();
        var newborns = new List<int>();
        for (int i = 0; i < nextIds.Length; i++)
            if (remaining.ContainsKey(nextIds[i]) && double.IsFinite(births[i]) && births[i] >= start && births[i] <= time)
                newborns.Add(i);
        result["points"] = points;
        result["velocities"] = velocities;
        result["powder_compaction"] = compaction;
        if (newborns.Count == 0) { WriteSpin(); return; }

        foreach (string key in PowderFields)
            if (PackedCount(PowderField(left, key)) != ids.Length || PackedCount(PowderField(right, key)) != nextIds.Length)
            { WriteSpin(); return; }
        foreach (string key in PowderFields) result[key] = AppendPowder(result[key], PowderField(right, key), newborns);
        var combined = result["points"].AsVector3Array();
        var birthPositions = PowderField(right, "powder_birth_positions").AsVector3Array();
        var recordedBirthPositions = right.TryGetValue("powder_birth_positions", out var positionsValue) &&
            positionsValue.VariantType == Variant.Type.PackedVector3Array ? positionsValue.AsVector3Array() : Array.Empty<Vector3>();
        var initialVelocities = right.TryGetValue("powder_birth_velocities", out var velocitiesValue) &&
            velocitiesValue.VariantType == Variant.Type.PackedVector3Array ? velocitiesValue.AsVector3Array() : Array.Empty<Vector3>();
        var combinedVelocities = result["velocities"].AsVector3Array();
        if (angular)
        {
            Array.Resize(ref orientations, combined.Length);
            Array.Resize(ref birthOrientations, combined.Length);
            Array.Resize(ref spins, combined.Length);
        }
        for (int i = 0; i < newborns.Count; i++)
        {
            int index = newborns[i];
            double duration = end - births[index];
            float age = duration > 0 ? (float)Math.Clamp((time - births[index]) / duration, 0, 1) : 1;
            combined[points.Length + i] = birthPositions[index].IsFinite() && nextPoints[index].IsFinite()
                ? birthPositions[index].Lerp(nextPoints[index], age) : nextPoints[index];
            if (duration > 0 && index < recordedBirthPositions.Length && recordedBirthPositions[index].IsFinite() && nextPoints[index].IsFinite())
            {
                var linearVelocity = (nextPoints[index] - recordedBirthPositions[index]) / (float)duration;
                if (linearVelocity.IsFinite()) combinedVelocities[points.Length + i] = linearVelocity;
            }
            if (duration > 0 && index < recordedBirthPositions.Length && recordedBirthPositions[index].IsFinite() &&
                index < initialVelocities.Length && index < nextVelocities.Length &&
                birthPositions[index].IsFinite() && nextPoints[index].IsFinite() &&
                initialVelocities[index].IsFinite() && nextVelocities[index].IsFinite())
            {
                float t2 = age * age, t3 = t2 * age;
                // Evaluate Hermite in birth-relative coordinates to avoid
                // cancellation for tiny movements far from the world origin.
                var displacement = nextPoints[index] - birthPositions[index];
                var position = birthPositions[index] + displacement * (-2 * t3 + 3 * t2) +
                    initialVelocities[index] * (float)duration * (t3 - 2 * t2 + age) +
                    nextVelocities[index] * (float)duration * (t3 - t2);
                var velocity = displacement * (float)((-6 * t2 + 6 * age) / duration) +
                    initialVelocities[index] * (3 * t2 - 4 * age + 1) + nextVelocities[index] * (3 * t2 - 2 * age);
                if (position.IsFinite() && velocity.IsFinite())
                { combined[points.Length + i] = position; combinedVelocities[points.Length + i] = velocity; }
            }
            if (angular)
            {
                birthOrientations[points.Length + i] = nextBirthOrientations[index];
                orientations[points.Length + i] = PowderAngularMotion.Pack(PowderAngularMotion.Orientation(nextBirthOrientations[index]).Slerp(
                    PowderAngularMotion.Orientation(nextOrientations[index]), age));
                spins[points.Length + i] = nextSpins[index] * age;
            }
        }
        result["points"] = combined;
        result["velocities"] = combinedVelocities;
        WriteSpin();
    }

    private Variant PowderField(Settings state, string key)
    {
        bool optional = key is "powder_phase" or "powder_settle" or "powder_birth_positions" or "powder_birth_velocities" or "powder_birth_times";
        if (state.TryGetValue(key, out var value) && !optional) return value;
        int count = Count(state["powder_ids"]);
        if (!optional) throw new InvalidOperationException("Missing granular sample field: " + key);
        Variant.Type expected = key switch
        {
            "powder_phase" => Variant.Type.PackedByteArray,
            "powder_settle" => Variant.Type.PackedFloat32Array,
            "powder_birth_positions" or "powder_birth_velocities" => Variant.Type.PackedVector3Array,
            _ => Variant.Type.PackedFloat64Array
        };
        if (state.TryGetValue(key, out value) && value.VariantType == expected && PackedCount(value) == count) return value;
        Variant fallback = key switch
        {
            "powder_phase" => new byte[count],
            "powder_settle" => new float[count],
            "powder_birth_positions" => BirthPositionFallback(state, count),
            "powder_birth_velocities" => BirthVelocityFallback(state, count),
            "powder_birth_times" => UnknownBirthTimes(count),
            _ => throw new InvalidOperationException("Missing granular sample field: " + key)
        };
        if (!state.TryGetValue(key, out value) || value.VariantType != fallback.VariantType) return fallback;
        switch (key)
        {
            case "powder_phase":
                var bytes = fallback.AsByteArray(); var oldBytes = value.AsByteArray();
                Array.Copy(oldBytes, bytes, Math.Min(oldBytes.Length, count)); return Variant.From(bytes);
            case "powder_settle":
                var floats = fallback.AsFloat32Array(); var oldFloats = value.AsFloat32Array();
                Array.Copy(oldFloats, floats, Math.Min(oldFloats.Length, count)); return Variant.From(floats);
            case "powder_birth_positions": case "powder_birth_velocities":
                var positions = fallback.AsVector3Array(); var oldPositions = value.AsVector3Array();
                Array.Copy(oldPositions, positions, Math.Min(oldPositions.Length, count)); return Variant.From(positions);
            default:
                var times = fallback.AsFloat64Array(); var oldTimes = value.AsFloat64Array();
                Array.Copy(oldTimes, times, Math.Min(oldTimes.Length, count)); return Variant.From(times);
        }
    }

    private static Vector3[] BirthPositionFallback(Settings state, int count)
    {
        var points = state["points"].AsVector3Array();
        Array.Resize(ref points, count);
        return points;
    }

    private static Vector3[] BirthVelocityFallback(Settings state, int count)
    {
        var velocities = state["velocities"].AsVector3Array();
        Array.Resize(ref velocities, count);
        return velocities;
    }

    private int PackedCount(Variant value) => value.VariantType switch
    {
        Variant.Type.PackedVector3Array or Variant.Type.PackedInt32Array or Variant.Type.PackedFloat32Array or
            Variant.Type.PackedFloat64Array or Variant.Type.PackedByteArray => Count(value),
        _ => -1
    };

    private static double[] UnknownBirthTimes(int count)
    {
        var times = new double[count];
        Array.Fill(times, double.NaN);
        return times;
    }

    private static Variant AppendPowder(Variant left, Variant right, IReadOnlyList<int> indices, bool empty = false)
    {
        T[] Append<T>(T[] current, T[] next)
        {
            if (empty) return Array.Empty<T>();
            var data = new T[current.Length + indices.Count];
            current.CopyTo(data, 0);
            for (int i = 0; i < indices.Count; i++) data[current.Length + i] = next[indices[i]];
            return data;
        }
        return right.VariantType switch
        {
            Variant.Type.PackedVector3Array => Append(left.AsVector3Array(), right.AsVector3Array()),
            Variant.Type.PackedInt32Array => Append(left.AsInt32Array(), right.AsInt32Array()),
            Variant.Type.PackedFloat32Array => Append(left.AsFloat32Array(), right.AsFloat32Array()),
            Variant.Type.PackedFloat64Array => Append(left.AsFloat64Array(), right.AsFloat64Array()),
            Variant.Type.PackedByteArray => Append(left.AsByteArray(), right.AsByteArray()),
            _ => throw new InvalidOperationException("Unsupported granular sample field: " + right.VariantType)
        };
    }
}
