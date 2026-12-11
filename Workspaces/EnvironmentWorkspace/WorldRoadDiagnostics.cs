using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

internal static class WorldRoadDiagnostics
{
    internal enum Kind { Disconnected, DeadEnd, Grade, MissingApproach, Water, Clearance, PlotAccess, PlotOverlap, Protected, ScanLimit, RoadOverlap, OccupiedOverlap, BuildingOutsidePlot, PlotOutsideBlock }
    internal readonly record struct Finding(Kind Type, string Message, Vector3 Position);
    private sealed record Road(string Id, string Name, string Start, string End, Vector3[] Points,
        float Grade, float HalfWidth, string Mode);

    internal static Finding[] Inspect(Settings graph, WorldTerrainField? terrain, GArray? plots = null, GArray? protectedAreas = null, GArray? occupied = null, bool detailed = true)
    {
        using var nodes = graph.GetValueOrDefault("nodes", new Settings()).AsGodotDictionary();
        using var edges = graph.GetValueOrDefault("edges", new GArray()).AsGodotArray();
        var roads = new List<Road>();
        var findings = new List<Finding>();
        var connections = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        using var sections = new RoadSectionOperations();
        foreach (var value in edges)
        {
            using var edge = value.AsGodotDictionary();
            var name = edge.GetValueOrDefault("name", "Road").AsString();
            var start = edge["from"].AsString();
            var end = edge["to"].AsString();
            var points = edge["points"].AsVector3Array();
            if (points.Length < 2) continue;
            if (!nodes.ContainsKey(start) || !nodes.ContainsKey(end))
            {
                findings.Add(new(Kind.MissingApproach, $"{name} has an endpoint without a junction.", points[0]));
                continue;
            }
            if (!connections.TryGetValue(start, out var from)) connections[start] = from = new List<string>();
            if (!connections.TryGetValue(end, out var to)) connections[end] = to = new List<string>();
            from.Add(end);
            to.Add(start);
            string source = edge.GetValueOrDefault("source_road_id", edge.GetValueOrDefault("id", name)).AsString();
            roads.Add(new Road(source, name, start, end, points, edge.GetValueOrDefault("max_grade", .12f).AsSingle(),
                (float)sections.outer_half(edge), edge.GetValueOrDefault("mode", "Ground").AsString()));
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var component = new Dictionary<string, string>(StringComparer.Ordinal);
        var networks = new List<(string Start, int Size)>();
        foreach (string start in connections.Keys)
        {
            if (!visited.Add(start)) continue;
            int size = 0;
            var frontier = new Stack<string>();
            frontier.Push(start);
            while (frontier.TryPop(out var node))
            {
                size++;
                component[node] = start;
                foreach (string next in connections[node])
                    if (visited.Add(next)) frontier.Push(next);
            }
            networks.Add((start, size));
        }
        foreach (var island in networks.OrderByDescending(network => network.Size).Skip(1))
            findings.Add(new(Kind.Disconnected, $"A separate road network contains {island.Size} junctions and endpoints.",
                nodes[island.Start].AsVector3()));

        var checkedEndpoints = new HashSet<string>(StringComparer.Ordinal);
        foreach (var road in roads)
        {
            foreach (string endpoint in new[] { road.Start, road.End })
                if (connections[endpoint].Count == 1 && checkedEndpoints.Add(endpoint))
                    findings.Add(new(Kind.DeadEnd, $"{road.Name} ends here.", nodes[endpoint].AsVector3()));
            float steepest = road.Grade + .001f;
            Vector3? gradePosition = null, flooded = null;
            for (int index = 1; index < road.Points.Length; index++)
            {
                var a = road.Points[index - 1];
                var b = road.Points[index];
                float run = new Vector2(b.X - a.X, b.Z - a.Z).Length();
                float grade = Math.Abs(b.Y - a.Y) / Math.Max(.001f, run);
                var midpoint = a.Lerp(b, .5f);
                if (grade > steepest)
                {
                    steepest = grade;
                    gradePosition = midpoint;
                }
                if (terrain == null || flooded.HasValue || road.Mode != "Ground") continue;
                int divisions = Math.Clamp(Mathf.CeilToInt(run / 2), 1, 128);
                for (int sample = 0; sample <= divisions; sample++)
                {
                    var point = a.Lerp(b, sample / (float)divisions);
                    using var surface = terrain.sample(new Vector2(point.X, point.Z));
                    if (surface.Count == 0 || !surface.GetValueOrDefault("water", false).AsBool() ||
                        point.Y > surface.GetValueOrDefault("water_level", point.Y).AsSingle() + .1f) continue;
                    flooded = point;
                    break;
                }
            }
            if (gradePosition is { } steep)
                findings.Add(new(Kind.Grade, $"{road.Name} reaches a {steepest:P0} grade. Its limit is {road.Grade:P0}.", steep));
            if (flooded is { } wet)
                findings.Add(new(Kind.Water, $"{road.Name} enters water at ground level.", wet));
        }
        if(detailed)InspectClearance(roads, findings);
        if (detailed && (plots is { Count: > 0 } || protectedAreas is { Count: > 0 } || occupied is { Count: > 0 }))
            InspectFootprints(plots, protectedAreas, occupied, roads, component,
                networks.OrderByDescending(network => network.Size).FirstOrDefault().Start, findings);
        return findings.OrderBy(finding => finding.Type).ThenBy(finding => finding.Message, StringComparer.Ordinal).ToArray();
    }

    private static Vector2 Xz(Vector3 point) => new(point.X, point.Z);

    private static void InspectClearance(List<Road> roads, List<Finding> findings)
    {
        var candidates = RoadNetworkOperations.Candidates(roads.Select(road => road.Points).ToArray(), () => false);
        if (candidates.Error.Length > 0)
        {
            findings.Add(new(Kind.ScanLimit, candidates.Error, roads[0].Points[0]));
            return;
        }
        var reported = new HashSet<(string, string)>();
        foreach (var pair in candidates.Pairs)
        {
            var a = roads[pair.X];
            var b = roads[pair.Z];
            if (a.Id == b.Id || a.Mode == "Tunnel" || b.Mode == "Tunnel") continue;
            var identity = string.CompareOrdinal(a.Id, b.Id) < 0 ? (a.Id, b.Id) : (b.Id, a.Id);
            if (reported.Contains(identity)) continue;
            var a0 = a.Points[pair.Y];
            var a1 = a.Points[pair.Y + 1];
            var b0 = b.Points[pair.W];
            var b1 = b.Points[pair.W + 1];
            var result = Geometry2D.SegmentIntersectsSegment(Xz(a0), Xz(a1), Xz(b0), Xz(b1));
            bool overlap = false;
            Vector2 cross;
            if (result.VariantType == Variant.Type.Vector2) cross = result.AsVector2();
            else if (RoadRouteCrossings.CollinearOverlap(Xz(a0), Xz(a1), Xz(b0), Xz(b1), out cross)) overlap = true;
            else continue;
            float Height(Vector3 start, Vector3 end) =>
                Mathf.Lerp(start.Y, end.Y, cross.DistanceTo(Xz(start)) / Math.Max(.001f, Xz(start).DistanceTo(Xz(end))));
            float y = Height(a0, a1);
            float separation = Math.Abs(y - Height(b0, b1));
            if (overlap && separation <= 1.001f)
            {
                findings.Add(new(Kind.RoadOverlap, $"{a.Name} and {b.Name} overlap at the same level.", new Vector3(cross.X, y, cross.Y)));
                reported.Add(identity);
                continue;
            }
            if (separation <= 1.001f || separation >= WorldRoadOverpasses.DeckClearance - .01f) continue;
            findings.Add(new(Kind.Clearance, $"{a.Name} and {b.Name} cross with {separation:F1} m of clearance.",
                new Vector3(cross.X, y, cross.Y)));
            reported.Add(identity);
        }
    }

    private static void InspectFootprints(GArray? plots, GArray? areas, GArray? occupied, List<Road> roads,
        Dictionary<string, string> components, string? main, List<Finding> findings)
    {
        var accessible = roads.Where(road => components[road.Start] == main).Select(road => road.Id).ToHashSet();
        using var index = new WorldSpatialIndex();
        using var sources = new WorldSettlementOperations();
        for (int i = 0; i < roads.Count; i++)
        {
            var road = roads[i];
            index.add(index.polygon_bounds(road.Points.Select(Xz).ToArray()).Grow(road.HalfWidth + .05f), i);
        }
        IEnumerable<Road> Overlapping(Vector2[] polygon, bool groundOnly)
        {
            if (polygon.Length < 3) yield break;
            using var nearby = index.query(index.polygon_bounds(polygon));
            foreach (var item in nearby)
            {
                var road = roads[item.AsInt32()];
                if (groundOnly && road.Mode != "Ground") continue;
                using var width = new Settings { ["width"] = road.HalfWidth * 2, ["section"] = false };
                if (sources.overlaps_road(polygon, width, road.Points)) yield return road;
            }
        }
        foreach (var value in plots ?? Enumerable.Empty<Variant>())
        {
            using var plot = value.AsGodotDictionary();
            string frontage = plot.GetValueOrDefault("frontage", "").AsString();
            var position = plot.GetValueOrDefault("pose", Transform3D.Identity).AsTransform3D().Origin;
            if (!accessible.Contains(frontage))
                findings.Add(new(Kind.PlotAccess, "A building plot has no frontage on the connected road network.", position));
            var polygon = plot.GetValueOrDefault("polygon", Array.Empty<Vector2>()).AsVector2Array();
            if (Overlapping(polygon, true).FirstOrDefault() is { } obstruction)
                findings.Add(new(Kind.PlotOverlap, $"A building plot crosses the road edge of {obstruction.Name}.", position));
        }
        foreach (var value in occupied ?? Enumerable.Empty<Variant>())
        {
            using var entry=value.AsGodotDictionary();
            var polygon=entry.GetValueOrDefault("polygon",Array.Empty<Vector2>()).AsVector2Array();
            if(Overlapping(polygon,true).FirstOrDefault() is { } obstruction)
            {
                var center=index.polygon_bounds(polygon).GetCenter();
                findings.Add(new(Kind.OccupiedOverlap,$"An existing or moved structure overlaps {obstruction.Name}.",
                    new Vector3(center.X,obstruction.Points[0].Y,center.Y)));
            }
        }
        foreach (var value in areas ?? Enumerable.Empty<Variant>())
        {
            using var entry = value.AsGodotDictionary();
            if (!entry.GetValueOrDefault("protected", true).AsBool()) continue;
            var polygon = entry.GetValueOrDefault("polygon", Array.Empty<Vector2>()).AsVector2Array();
            foreach (var road in Overlapping(polygon, false).DistinctBy(road => road.Id))
            {
                var center = index.polygon_bounds(polygon).GetCenter();
                string name = entry.GetValueOrDefault("name", "a protected region").AsString();
                findings.Add(new(Kind.Protected, $"{road.Name} crosses {name}.",
                    new Vector3(center.X, road.Points[0].Y, center.Y)));
            }
        }
    }
}
