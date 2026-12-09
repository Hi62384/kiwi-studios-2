using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal static class WorldRoadOverpasses
{
    internal const float DeckClearance = 5.2f;
    private const int IntersectionBudget = 350_000;
    internal sealed record Plan(float[] Deck, Godot.Collections.Array<Rect2> Clearances, string Error);

    internal static Plan Find(Resource source, Settings selected, Vector3[] path, Func<Vector2, Settings> ground,
        RoadGeometryOperations geometry, RoadSectionOperations sections)
    {
        var deck = new float[path.Length];
        Array.Fill(deck, float.NegativeInfinity);
        var clearances = new Godot.Collections.Array<Rect2>();
        var arc = new float[path.Length];
        var boundary = new Rect2(Xz(path[0]), Vector2.Zero);
        for (int point = 1; point < path.Length; point++)
        {
            arc[point] = arc[point - 1] + Xz(path[point]).DistanceTo(Xz(path[point - 1]));
            boundary = boundary.Expand(Xz(path[point]));
        }
        boundary = boundary.Grow(1);
        float selectedHalf = (float)sections.outer_half(selected);
        string id = selected["id"].AsString();
        int tests = 0;
        foreach (var item in source.Get("roads").AsGodotArray())
        {
            using var other = item.AsGodotDictionary();
            if (other["id"].AsString() == id || !other.GetValueOrDefault("enabled", true).AsBool() ||
                other.GetValueOrDefault("mode", "Ground").AsString() == "Tunnel") continue;
            var controls = other["points"].AsVector3Array();
            var sampled = other.GetValueOrDefault("linear_profile", false).AsBool() ? controls : geometry.sample(controls, 2);
            float otherHalf = (float)sections.outer_half(other);
            bool follows = other.GetValueOrDefault("mode", "Ground").AsString() == "Ground" &&
                other.GetValueOrDefault("follow_terrain", false).AsBool();
            for (int segment = 1; segment < sampled.Length; segment++)
            {
                Vector2 a = Xz(sampled[segment - 1]), b = Xz(sampled[segment]);
                if (!new Rect2(a, Vector2.Zero).Expand(b).Grow(.001f).Intersects(boundary)) continue;
                Vector2 crossingDirection = (b - a).Normalized();
                for (int part = 1; part < path.Length; part++)
                {
                    if (++tests > IntersectionBudget) return new Plan(deck, clearances, "Use a shorter road to find crossings in this dense network.");
                    Vector2 from = Xz(path[part - 1]), to = Xz(path[part]);
                    var direction = (to - from).Normalized();
                    float sine = Math.Abs(direction.Cross(crossingDirection));
                    if (sine < .2f || Geometry2D.SegmentIntersectsSegment(from, to, a, b) is not { VariantType: Variant.Type.Vector2 } hit)
                        continue;
                    Vector2 center = hit.AsVector2();
                    float at = arc[part - 1] + from.DistanceTo(center);
                    if (at < .1f || arc[^1] - at < .1f) continue;
                    float fraction = Math.Clamp(a.DistanceTo(center) / Math.Max(.001f, a.DistanceTo(b)), 0, 1);
                    float height = Mathf.Lerp(sampled[segment - 1].Y, sampled[segment].Y, fraction);
                    if (follows)
                    {
                        using var terrain = ground(center);
                        if (terrain.TryGetValue("height", out var surface)) height = surface.AsSingle();
                    }
                    float span = (otherHalf + selectedHalf * Math.Abs(direction.Dot(crossingDirection)) + 1) / sine;
                    var clear = new Rect2(center - Vector2.One * (span + .8f), Vector2.One * (2 * span + 1.6f));
                    if (!clearances.Contains(clear)) clearances.Add(clear);
                    for (int sample = 0; sample < path.Length; sample++)
                        if (Math.Abs(arc[sample] - at) <= span)
                            deck[sample] = Math.Max(deck[sample], height + DeckClearance);
                }
            }
        }
        return new Plan(deck, clearances, clearances.Count == 0
            ? "This road does not cross another road between its endpoints." : "");
    }

    private static Vector2 Xz(Vector3 point) => new(point.X, point.Z);
}
