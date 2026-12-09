using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class WorldSettlementOperations
{
    internal static Settings PlotOverride(Resource source, string id)
    {
        using var edits = source.Get("plot_overrides").AsGodotDictionary();
        if (edits.TryGetValue(id, out var raw) && raw.VariantType == Variant.Type.Dictionary) return raw.AsGodotDictionary();
        var edit = new Settings();
        edits[id] = edit;
        return edit;
    }

    internal static bool ValidPlotBoundary(Vector2[] polygon)
    {
        if (polygon.Length is < 3 or > 512 || polygon.Any(point => !point.IsFinite())) return false;
        using var rules = new WorldDistrictOperations();
        return Math.Abs(rules.area(polygon)) > .01 && Geometry2D.TriangulatePolygon(polygon).Length > 0 && rules.simple(polygon);
    }

    internal static Vector2[][] SplitPlotBoundary(Vector2[] polygon, Transform3D pose)
    {
        if (!ValidPlotBoundary(polygon)) return [];
        using var geometry = new WorldBlockOperations();
        var across = new Vector2(pose.Basis.X.X, pose.Basis.X.Z).Normalized();
        var forward = across.Orthogonal();
        var center = geometry.bounds(polygon).GetCenter();
        float min = polygon.Min(point => (point - center).Dot(across));
        float max = polygon.Max(point => (point - center).Dot(across));
        float padding = geometry.bounds(polygon).Size.Length() + 1;
        var depth = forward * padding;
        foreach (float fraction in new[] { .5f, .42f, .58f })
        {
            var cut = center + across * Mathf.Lerp(min, max, fraction);
            var left = cut - across * padding;
            var right = cut + across * padding;
            var first = Geometry2D.IntersectPolygons(polygon, new[] { left - depth, cut - depth, cut + depth, left + depth });
            var second = Geometry2D.IntersectPolygons(polygon, new[] { cut - depth, right - depth, right + depth, cut + depth });
            if (first.Count == 1 && second.Count == 1 && Math.Abs(geometry.area(first[0])) >= 25 && Math.Abs(geometry.area(second[0])) >= 25)
                return [first[0], second[0]];
        }
        return [];
    }

    internal static Vector2[] MergePlotBoundaries(Vector2[] first, Vector2[] second)
    {
        using var geometry = new WorldBlockOperations();
        if (!geometry.bounds(first).Grow(.002f).Intersects(geometry.bounds(second))) return [];
        var union = Geometry2D.MergePolygons(first, second);
        if (union.Count != 1) return [];
        var boundary = geometry.simplify(union[0]);
        double expected = Math.Abs(geometry.area(first)) + Math.Abs(geometry.area(second));
        return ValidPlotBoundary(boundary) && Math.Abs(Math.Abs(geometry.area(boundary)) - expected) < .01 ? boundary : [];
    }

    private string[] ApplyPlotBoundaries(Resource source, Godot.Collections.Array<Settings> plots, GArray blocks,
        Settings frontageIndex, WorldSpatialIndex roadIndex, WorldSpatialIndex masks, RefCounted? field,
        Func<bool> cancelled)
    {
        using var overrides = source.Get("plot_overrides").AsGodotDictionary();
        if (overrides.Count == 0) return Array.Empty<string>();
        using var geometry = new WorldBlockOperations();
        var errors = new List<string>();
        var blockById = new Dictionary<string, Vector2[]>(StringComparer.Ordinal);
        foreach (var value in blocks)
        {
            using var block = value.AsGodotDictionary();
            blockById.TryAdd(block["id"].AsString(), block["polygon"].AsVector2Array());
        }
        ExpandPlotSplits(overrides, plots, cancelled);
        using var occupied = new WorldSpatialIndex();
        var changes = new List<Settings>();
        for (int index = plots.Count - 1; index >= 0; index--)
        {
            var plot = plots[index];
            string id = plot["id"].AsString();
            if (overrides.TryGetValue(id, out var raw) && raw.VariantType == Variant.Type.Dictionary)
            {
                using var edit = raw.AsGodotDictionary();
                if (Get(edit, "deleted", false).AsBool())
                {
                    plots.RemoveAt(index);
                    continue;
                }
                if (edit.TryGetValue("polygon", out var boundary))
                {
                    plot["polygon"] = boundary;
                    changes.Add(plot);
                }
            }
            var polygon = plot["polygon"].AsVector2Array();
            if (polygon.Length >= 3 && polygon.All(point => point.IsFinite())) occupied.add(geometry.bounds(polygon), plot);
        }
        if (plots.Count > source.Get("max_building_plots").AsInt32())
            return ["Increase the world plot budget before splitting more plots."];
        foreach (var plot in changes)
        {
            if (cancelled()) break;
            string id = plot["id"].AsString();
            var polygon = plot["polygon"].AsVector2Array();
            void Error(string detail) => errors.Add($"Plot {id}: {detail}");
            if (!ValidPlotBoundary(polygon)) { Error("use a simple boundary with at least three points."); continue; }
            double area = Math.Abs(geometry.area(polygon));
            var bounds = geometry.bounds(polygon);
            var dimensions = source.Get("dimensions").AsVector2();
            if (!new Rect2(-dimensions / 2, dimensions).Encloses(bounds) ||
                blockById.TryGetValue(plot["block"].AsString(), out var block) &&
                Geometry2D.IntersectPolygons(block, polygon).Sum(piece => Math.Abs(geometry.area(piece))) < area - .01)
            {
                Error("keep the boundary inside its block and world.");
                continue;
            }
            bool Overlap(Vector2[] other) => Geometry2D.IntersectPolygons(polygon, other).Any(piece => Math.Abs(geometry.area(piece)) > .001);
            using var neighbours = occupied.query(bounds);
            using var protectedAreas = masks.query(bounds);
            if (neighbours.Any(value =>
            {
                using var other = value.AsGodotDictionary();
                return other["id"].AsString() != id && Overlap(other["polygon"].AsVector2Array());
            }) || protectedAreas.Any(value =>
            {
                using var other = value.AsGodotDictionary();
                bool self = Get(other, "world", "").AsString() == source.Get("world_id").AsString() && Get(other, "plot", "").AsString() == id;
                return !self && Overlap(other["polygon"].AsVector2Array());
            }))
            {
                Error("the boundary overlaps another plot or protected area.");
                continue;
            }
            using var roads = roadIndex.query(bounds);
            if (roads.Any(value =>
            {
                using var road = value.AsGodotDictionary();
                using var properties = road["road"].AsGodotDictionary();
                return overlaps_road(polygon, properties, road["points"].AsVector3Array());
            }))
            {
                Error("the boundary crosses a road.");
                continue;
            }
            var frontageId = plot["frontage"].AsString();
            using var frontage = frontageIndex[frontageId].AsGodotDictionary();
            using var edge = new Settings { ["points"] = frontage["points"], ["source"] = frontageId };
            using var edges = new GArray { edge };
            using var fitted = geometry.FitPlot(polygon, edges, cancelled);
            if (fitted.Count == 0) { Error("leave enough space for a building and access to the frontage."); continue; }
            using var updated = plot.Duplicate(true);
            updated["polygon"] = polygon;
            updated["pose"] = fitted["pose"];
            updated["width"] = Math.Min(plot["width"].AsDouble(), fitted["width"].AsDouble());
            updated["depth"] = Math.Min(plot["depth"].AsDouble(), fitted["depth"].AsDouble());
            if (field != null && !SitePlot(updated, field, frontage)) { Error("the new building footprint has unsuitable terrain."); continue; }
            plot.Merge(updated, true);
        }
        return errors.ToArray();
    }

    private static void ExpandPlotSplits(Settings overrides, Godot.Collections.Array<Settings> plots, Func<bool> cancelled)
    {
        var children = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var pair in overrides)
        {
            if (pair.Value.VariantType != Variant.Type.Dictionary) continue;
            using var edit = pair.Value.AsGodotDictionary();
            string parent = Get(edit, "split_from", "").AsString();
            if (parent.Length == 0 || !edit.ContainsKey("polygon")) continue;
            if (!children.TryGetValue(parent, out var list)) children[parent] = list = new List<string>();
            list.Add(pair.Key.AsString());
        }
        var ids = plots.Select(plot => plot["id"].AsString()).ToHashSet(StringComparer.Ordinal);
        for (int index = 0; index < plots.Count && !cancelled(); index++)
        {
            using var parent = plots[index];
            if (!children.TryGetValue(parent["id"].AsString(), out var list)) continue;
            foreach (string id in list.Order(StringComparer.Ordinal))
            {
                if (!ids.Add(id)) continue;
                using var child = parent.Duplicate(true);
                child["id"] = id;
                plots.Add(child);
            }
        }
    }

    private bool SitePlot(Settings plot, RefCounted field, Settings frontage)
    {
        var pose = plot["pose"].AsTransform3D();
        double highest = double.NegativeInfinity, lowest = double.PositiveInfinity;
        for (int z = 0; z < 3; z++)
        for (int x = 0; x < 3; x++)
        {
            var point = pose * new Vector3((float)((x * .5 - .5) * plot["width"].AsDouble()), 0,
                (float)((z * .5 - .5) * plot["depth"].AsDouble()));
            using var surface = Surface(field, new Vector2(point.X, point.Z));
            if (surface.Count == 0 || Get(surface, "water", false).AsBool() || surface["normal"].AsVector3().Y < .94) return false;
            double height = surface["height"].AsDouble();
            highest = Math.Max(highest, height);
            lowest = Math.Min(lowest, height);
        }
        if (highest - lowest > 1.2) return false;
        using var access = road_access(pose * new Vector3(0, 0, (float)(-plot["depth"].AsDouble() * .5)), frontage);
        if (access.Count > 0) highest = Math.Max(highest, access["position"].AsVector3().Y);
        pose.Origin = new Vector3(pose.Origin.X, (float)(highest + .15), pose.Origin.Z);
        plot["pose"] = pose;
        plot["foundation_depth"] = Math.Max(.4, highest - lowest + .4);
        return true;
    }
}
