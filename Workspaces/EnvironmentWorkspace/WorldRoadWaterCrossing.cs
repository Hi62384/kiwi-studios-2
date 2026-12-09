using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

// Fit only the authored road. Existing graph endpoints stay fixed so every other
// road attached to the same nodes keeps its position.
internal static class WorldRoadWaterCrossing
{
    private const float WaterClearance = .75f;
    private const float MinimumRavineDepth = 1.5f;
    private const float MinimumRavineSpan = 3f;

    internal static string Plan(Vector3[] points, Func<Vector2, Settings> sample, float maximumGrade, out List<int> cuts,
        bool includeRavines = false, float[]? roadDeck = null)
    {
        cuts = new();
        var deck = new float[points.Length];
        var terrain = new float[points.Length];
        var distances = new float[points.Length];
        var wet = new bool[points.Length];
        bool hasWater = false;
        for (int index = 0; index < points.Length; index++)
        {
            using var surface = sample(Xz(points[index]));
            if (surface.Count == 0) return "The road leaves the referenced terrain.";
            terrain[index] = surface["height"].AsSingle();
            wet[index] = surface["water"].AsBool();
            deck[index] = wet[index] ? Math.Max(terrain[index], surface["water_level"].AsSingle() + WaterClearance) : terrain[index];
            if (roadDeck != null && float.IsFinite(roadDeck[index]))
            {
                deck[index] = Math.Max(deck[index], roadDeck[index]);
                wet[index] = true;
            }
            hasWater |= wet[index];
            if (index > 0) distances[index] = Xz(points[index]).DistanceTo(Xz(points[index - 1]));
        }
        if (!hasWater && !includeRavines) return "This road does not cross water.";
        if (wet[0] || wet[^1]) return "Extend both road ends beyond the crossing before adding a bridge.";
        float start = points[0].Y, end = points[^1].Y;
        deck[0] = start;
        deck[^1] = end;
        // Propagate the clearance uphill in both directions. This also merges
        // overlapping approaches to adjacent crossings into a single bridge.
        for (int index = 1; index < points.Length; index++)
            deck[index] = Math.Max(deck[index], deck[index - 1] - maximumGrade * distances[index]);
        for (int index = points.Length - 2; index >= 0; index--)
            deck[index] = Math.Max(deck[index], deck[index + 1] - maximumGrade * distances[index + 1]);
        if (deck[0] > start + .001f || deck[^1] > end + .001f)
            return "There is too little approach length at the current road elevations. Extend the approaches or fit the road to the terrain first.";
        deck[0] = start;
        deck[^1] = end;
        for (int index = 0; index < points.Length; index++) points[index].Y = deck[index];
        int next = 1;
        while (next < points.Length - 1)
        {
            if (!Elevated(next)) { next++; continue; }
            int left = next - 1;
            bool crossesWater = false;
            float depth = 0, span = 0;
            while (next < points.Length - 1 && Elevated(next))
            {
                crossesWater |= wet[next];
                depth = Math.Max(depth, deck[next] - terrain[next]);
                span += distances[next++];
            }
            if (!crossesWater && (!includeRavines || depth < MinimumRavineDepth || span + distances[next] < MinimumRavineSpan))
                continue;
            // A single on-grade control point between two approaches provides
            // no ground span. Use one bridge across both wet sections.
            if (cuts.Count > 0 && cuts[^1] == left) cuts[^1] = next;
            else { cuts.Add(left); cuts.Add(next); }
        }
        return cuts.Count > 0 ? "" : "This road does not cross a deep enough terrain depression.";

        bool Elevated(int i) => wet[i] || deck[i] > terrain[i] + .03f;
    }

    private static Vector2 Xz(Vector3 point) => new(point.X, point.Z);
}
