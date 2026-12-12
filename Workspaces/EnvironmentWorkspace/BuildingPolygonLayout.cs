using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class BuildingLayoutOperations
{
    // A corridor-and-wing partition, not an unrestricted architectural solver.
    // All clipping happens on a bounded candidate set in local plan coordinates.
    private const float PlanTolerance = .002f;
    private sealed record PlanRoom(int Ordinal, int Wing, Vector2[] Points);
    private readonly record struct PlanSpan(Vector2 A, Vector2 B)
    {
        internal float Length => A.DistanceTo(B);
    }

    private static Rect2 PlanBounds(Vector2[] points)
    {
        var bounds = new Rect2(points[0], Vector2.Zero);
        foreach (var p in points) bounds = bounds.Expand(p);
        return bounds;
    }

    private static double PlanArea(Vector2[] points)
    {
        double area = 0;
        for (int i = 0; i < points.Length; i++)
            area += (double)points[i].X * points[(i + 1) % points.Length].Y -
                (double)points[i].Y * points[(i + 1) % points.Length].X;
        return Math.Abs(area) * .5;
    }

    private static bool SpanOverlap(PlanSpan first, PlanSpan second, out PlanSpan shared)
    {
        shared = default;
        float length = first.Length;
        if (length < PlanTolerance) return false;
        var axis = (first.B - first.A) / length;
        var a = second.A - first.A;
        var b = second.B - first.A;
        if (Math.Abs(a.Cross(axis)) > PlanTolerance || Math.Abs(b.Cross(axis)) > PlanTolerance) return false;
        float low = Math.Max(0, Math.Min(a.Dot(axis), b.Dot(axis)));
        float high = Math.Min(length, Math.Max(a.Dot(axis), b.Dot(axis)));
        if (high - low <= PlanTolerance) return false;
        shared = new PlanSpan(first.A + axis * low, first.A + axis * high);
        return true;
    }

    private static IEnumerable<PlanSpan> PlanEdges(Vector2[] points)
    {
        for (int i = 0; i < points.Length; i++)
            yield return new PlanSpan(points[i], points[(i + 1) % points.Length]);
    }

    private Vector2[]? ClipPlan(Vector2[] outline, Rect2 bounds)
    {
        if (bounds.Size.X <= PlanTolerance || bounds.Size.Y <= PlanTolerance) return null;
        var parts = Geometry2D.IntersectPolygons(outline, polygon(bounds));
        // Disconnected wings or holes must not silently turn into missing rooms.
        if (parts.Count != 1) return null;
        var points = parts[0];
        if (points.Length < 3 || points.Length > 256 || PlanArea(points) < .1 ||
            Geometry2D.TriangulatePolygon(points).Length == 0) return null;
        return points;
    }

    private static List<PlanSpan> SharedPlanEdges(Vector2[] a, Vector2[] b)
    {
        var result = new List<PlanSpan>();
        foreach (var one in PlanEdges(a))
            foreach (var two in PlanEdges(b))
                if (SpanOverlap(one, two, out var span) && span.Length >= .1f)
                    result.Add(span);
        return result;
    }

    private static Settings LayoutDoor(string id, double t, double width = .85) => new()
    {
        ["id"] = id, ["type"] = "door", ["t"] = t, ["width"] = width,
        ["height"] = 2.05, ["bottom"] = 0.0, ["angle"] = 0.0
    };

    private static Settings LayoutWall(string id, PlanSpan span, GArray openings) => new()
    {
        ["id"] = id, ["a"] = span.A, ["b"] = span.B, ["height_mode"] = "level", ["openings"] = openings
    };

    private string PolygonLayout(Resource source, Settings floor, Vector2[] footprint,
        int roomCount, float corridorWidth, string[] types, float[] weights)
    {
        // Retain authored perimeter wall IDs, openings, materials and other metadata.
        // Do not invent missing exterior walls for an inconsistent authored footprint.
        var exterior = new List<Settings>();
        var perimeter = PlanEdges(footprint).ToArray();
        foreach (var value in floor["walls"].AsGodotArray())
        {
            var wall = value.AsGodotDictionary();
            var span = new PlanSpan(wall["a"].AsVector2(), wall["b"].AsVector2());
            if (perimeter.Any(edge => SpanOverlap(edge, span, out var overlap) &&
                overlap.Length >= span.Length - PlanTolerance))
                exterior.Add(wall);
        }
        foreach (var edge in perimeter)
        {
            if (edge.Length < .1f) return "The outline has an edge too short for a usable wall.";
            var axis = (edge.B - edge.A).Normalized();
            var intervals = new List<(float Low, float High)>();
            foreach (var wall in exterior)
            {
                if (!SpanOverlap(edge, new PlanSpan(wall["a"].AsVector2(), wall["b"].AsVector2()), out var span)) continue;
                intervals.Add(((span.A - edge.A).Dot(axis), (span.B - edge.A).Dot(axis)));
            }
            float cursor = 0;
            foreach (var interval in intervals.OrderBy(value => value.Low))
            {
                if (interval.Low > cursor + PlanTolerance) break;
                cursor = Math.Max(cursor, interval.High);
            }
            if (cursor < edge.Length - PlanTolerance)
                return "The floor outline and exterior walls do not match. Repair the perimeter before generating rooms.";
        }

        float wallThickness = source.Get("wall_thickness").AsSingle();
        if (corridorWidth < wallThickness + .65f || floor["height"].AsDouble() < 2.05)
            return "The hallway or level is too small for pedestrian doors.";
        var center = PlanBounds(footprint).GetCenter();
        var axes = new List<float> { 0, Mathf.Pi * .5f };
        foreach (var edge in perimeter.OrderByDescending(edge => edge.Length).Take(4))
        {
            float angle = (edge.B - edge.A).Angle();
            angle = Mathf.PosMod(angle, Mathf.Pi);
            foreach (float axis in new[] { angle, Mathf.PosMod(angle + Mathf.Pi * .5f, Mathf.Pi) })
                if (!axes.Any(value => Math.Abs(value - axis) < .01f || Math.Abs(value - axis) > Mathf.Pi - .01f))
                    axes.Add(axis);
        }
        foreach (float angle in axes)
        {
            var outline = footprint.Select(point => (point - center).Rotated(-angle)).ToArray();
            var bounds = PlanBounds(outline);
            if (bounds.Size.X < corridorWidth + 3 || bounds.Size.Y < 1.5f ||
                bounds.Size.X > 100000 || bounds.Size.Y > 100000) continue;
            // A shifted corridor can fit an L-shaped plan without dropping its short wing.
            foreach (float fraction in new[] { .5f, .33f, .67f })
            {
                float x = bounds.Position.X + bounds.Size.X * fraction;
                float left = x - corridorWidth * .5f, right = x + corridorWidth * .5f;
                if (left - bounds.Position.X < 1.5f || bounds.End.X - right < 1.5f) continue;
                var hall = ClipPlan(outline, new Rect2(left, bounds.Position.Y, corridorWidth, bounds.Size.Y));
                if (hall == null) continue;
                var rooms = new List<PlanRoom> { new(-1, -1, hall) };
                bool complete = true;
                for (int side = 0; side < 2 && complete; side++)
                {
                    float minX = side == 0 ? bounds.Position.X : right;
                    float maxX = side == 0 ? left : bounds.End.X;
                    var wing = ClipPlan(outline, new Rect2(minX, bounds.Position.Y, maxX - minX, bounds.Size.Y));
                    if (wing == null) { complete = false; break; }
                    var wingBounds = PlanBounds(wing);
                    int count = side == 0 ? (roomCount + 1) / 2 : roomCount / 2;
                    double available = wingBounds.Size.Y - 1.5 * count;
                    if (available < -.0001) { complete = false; break; }
                    using var rng = new RandomNumberGenerator();
                    using var seed = new GArray { source.Get("seed"), floor["id"], side };
                    rng.Seed = unchecked((uint)GD.Hash(seed));
                    var sizes = new double[count];
                    double total = 0;
                    for (int i = 0; i < count; i++)
                    {
                        int ordinal = i * 2 + side;
                        sizes[i] = Math.Max(.1, ordinal < weights.Length ? weights[ordinal] : 1) * rng.RandfRange(.92f, 1.08f);
                        total += sizes[i];
                    }
                    float cursor = wingBounds.Position.Y;
                    for (int i = 0; i < count; i++)
                    {
                        float end = i == count - 1 ? wingBounds.End.Y :
                            cursor + 1.5f + (float)(Math.Max(0, available) * sizes[i] / total);
                        var points = ClipPlan(wing, new Rect2(minX, cursor, maxX - minX, end - cursor));
                        if (points == null || PlanArea(points) < 2.25 || PlanBounds(points).Size.X < 1.5f)
                        { complete = false; break; }
                        rooms.Add(new PlanRoom(i * 2 + side, side, points));
                        cursor = end;
                    }
                }
                double area = PlanArea(outline);
                if (!complete || rooms.Count != roomCount + 1 ||
                    Math.Abs(rooms.Sum(room => PlanArea(room.Points)) - area) > Math.Max(.01, area * .00005)) continue;

                if(InstallPolygonRooms(source,floor,exterior,rooms,angle,center,wallThickness,types))return "";
            }
        }
        if(BranchingLayout(source,floor,footprint,roomCount,corridorWidth,types,weights,exterior,axes,center,wallThickness))return "";
        if(FlexibleLayout(source,floor,footprint,roomCount,corridorWidth,types,weights,exterior,axes,center,wallThickness))return "";
        return "No connected corridor layout fits this outline and room count. Widen the footprint, reduce rooms, or edit the plan manually.";
    }

    // Use the same authored walls, door tests and window placement for a straight
    // corridor or a branching one. Never publish partial floor edits.
    private bool InstallPolygonRooms(Resource source,Settings floor,List<Settings> exterior,
        List<PlanRoom> rooms,float angle,Vector2 center,float wallThickness,string[] types)
    {
        bool complete=true;
        var hall=rooms[0].Points;
        for(int i=0;i<rooms.Count;i++)for(int j=0;j<i;j++)
            if(Geometry2D.IntersectPolygons(rooms[i].Points,rooms[j].Points).Any(part=>PlanArea(part)>.002))return false;
        var roomRows = new GArray();
        var walls = new GArray();
        foreach (var wall in exterior) walls.Add(wall.Duplicate(true));
        foreach (var room in rooms)
        {
            string name = room.Ordinal < 0 ? "Hallway" : room.Ordinal < types.Length ? types[room.Ordinal] :
                new[] { "Living area", "Kitchen", "Bedroom", "Bedroom", "Bathroom" }[room.Ordinal % 5];
            roomRows.Add(new Settings {
                ["id"] = room.Ordinal < 0 ? "hall" : "layout:room" + room.Ordinal,
                ["name"] = name, ["type"] = room.Ordinal < 0 ? "corridor" : name.ToSnakeCase(),
                ["polygon"] = room.Points.Select(point => point.Rotated(angle) + center).ToArray()
            });
        }
        PlanSpan World(PlanSpan span) => new(span.A.Rotated(angle) + center, span.B.Rotated(angle) + center);
        for (int i = 1; i < rooms.Count && complete; i++)
        {
            var room = rooms[i];
            var shared = SharedPlanEdges(room.Points, hall).OrderByDescending(span => span.Length).ToArray();
            // Every bedroom/office must have actual door clearance into the hall.
            if (shared.Length == 0 || shared[0].Length < Math.Max(1.05f, .85f + wallThickness))
            { complete = false; break; }
            for (int j = 0; j < shared.Length; j++)
            {
                var openings = new GArray();
                if (j == 0) openings.Add(LayoutDoor("layout:door" + room.Ordinal, .5));
                walls.Add(LayoutWall("layout:doorwall" + room.Ordinal + (j == 0 ? "" : ":" + j),
                    World(shared[j]), openings));
            }
            for (int j = 1; j < i; j++)
            {
                var partitions = SharedPlanEdges(room.Points, rooms[j].Points);
                for (int k = 0; k < partitions.Count; k++)
                    walls.Add(LayoutWall("layout:partition:" + rooms[j].Ordinal + ":" + room.Ordinal + ":" + k,
                        World(partitions[k]), new GArray()));
            }
        }
        if (!complete || walls.Count > 128) return false;

        // Validate the generated door connections against the same region query
        // used by the installed navigation metadata, not just polygon bounds.
        var candidate = floor.Duplicate(true);
        candidate["rooms"] = roomRows;
        candidate["walls"] = walls;
        bool Passes(Settings wall, Settings opening, bool entrance)
        {
            var a = wall["a"].AsVector2();
            var b = wall["b"].AsVector2();
            var axis = (b - a).Normalized();
            var point = a.Lerp(b, Get(opening, "t", .5).AsSingle());
            var offset = new Vector2(-axis.Y, axis.X) * (wallThickness * .5f + .05f);
            string one = region(candidate, point + offset, source), two = region(candidate, point - offset, source);
            return one.Length > 0 && two.Length > 0 && one != two &&
                (entrance ? one == "outside" || two == "outside" : one != "outside" && two != "outside");
        }
        foreach (var row in walls)
        {
            var wall = row.AsGodotDictionary();
            if (!wall["id"].AsString().StartsWith("layout:doorwall", StringComparison.Ordinal)) continue;
            foreach (var opening in wall["openings"].AsGodotArray())
                if (!Passes(wall, opening.AsGodotDictionary(), false)) complete = false;
        }
        if (!complete) return false;

        bool firstLevel = floor["id"].AsString() == source.Get("floors").AsGodotArray()[0].AsGodotDictionary()["id"].AsString();
        if (firstLevel)
        {
            bool entrance = false;
            for (int i = 0; i < exterior.Count && !entrance; i++)
            {
                var wall = walls[i].AsGodotDictionary();
                foreach (var row in wall["openings"].AsGodotArray())
                {
                    var opening = row.AsGodotDictionary();
                    if (Get(opening, "type", "").AsString() is ("door" or "arch" or "slider") &&
                        Get(opening, "bottom", 0.0).AsDouble() <= .15 &&
                        Get(opening, "width", 0.0).AsDouble() >= .65 &&
                        Get(opening, "height", 0.0).AsDouble() >= 1.8 && Passes(wall, opening, true))
                    { entrance = true; break; }
                }
            }
            // If there is no existing accessible entrance, find space without
            // replacing authored windows or doors. Prefer the longest wall.
            foreach (int i in Enumerable.Range(0, exterior.Count).OrderByDescending(index =>
            {
                var wall = walls[index].AsGodotDictionary();
                return wall["a"].AsVector2().DistanceTo(wall["b"].AsVector2());
            }))
            {
                if (entrance) break;
                var wall = walls[i].AsGodotDictionary();
                if (_source.wall_height(source, floor, wall) < 2.05) continue;
                var openings = wall["openings"].AsGodotArray();
                float length = wall["a"].AsVector2().DistanceTo(wall["b"].AsVector2());
                if (length < 1.2f || openings.Count >= 32) continue;
                // At most 32 probes per wall, independent of footprint size.
                for (int sample = 0; sample < 32; sample++)
                {
                    double t = sample == 0 ? .5 : (sample - .5) / 32;
                    double position = t * length;
                    if (position < .6 || position > length - .6 ||
                        openings.Any(row =>
                        {
                            var opening = row.AsGodotDictionary();
                            return Math.Abs(Get(opening, "t", .5).AsDouble() * length - position) <
                                Get(opening, "width", 1.0).AsDouble() * .5 + .6;
                        })) continue;
                    var door = LayoutDoor("layout:entrance", t);
                    if (!Passes(wall, door, true)) continue;
                    openings.Add(door);
                    entrance = true;
                    break;
                }
            }
            if (!entrance) return false;
        }
        // Add a window to each room with an available exterior frontage.
        // Preserve authored openings, including any entrances just generated.
        foreach(var room in rooms.Where(value=>value.Ordinal>=0))
        {
            string regionId=floor["id"].AsString()+":layout:room"+room.Ordinal;
            var outlineWorld=room.Points.Select(point=>point.Rotated(angle)+center).ToArray();
            bool existing=false;
            var candidates=new List<(int Wall,PlanSpan Span)>();
            for(int wallIndex=0;wallIndex<exterior.Count;wallIndex++)
            {
                var wall=walls[wallIndex].AsGodotDictionary();
                var span=new PlanSpan(wall["a"].AsVector2(),wall["b"].AsVector2());
                var axis=(span.B-span.A).Normalized();
                var offset=new Vector2(-axis.Y,axis.X)*(wallThickness*.5f+.05f);
                foreach(var row in wall["openings"].AsGodotArray())
                {
                    var opening=row.AsGodotDictionary();
                    if(Get(opening,"type","").AsString() is not ("window" or "round_window"))continue;
                    var point=span.A.Lerp(span.B,Get(opening,"t",.5).AsSingle());
                    existing|=region(candidate,point+offset,source)==regionId||region(candidate,point-offset,source)==regionId;
                }
                foreach(var edge in PlanEdges(outlineWorld))
                    if(SpanOverlap(span,edge,out var shared)&&shared.Length>=1.0f)candidates.Add((wallIndex,shared));
            }
            if(existing)continue;
            foreach(var option in candidates.OrderByDescending(value=>value.Span.Length))
            {
                var wall=walls[option.Wall].AsGodotDictionary();
                if(_source.wall_height(source,floor,wall)<2.25)continue;
                var openings=wall["openings"].AsGodotArray();
                if(openings.Count>=32)continue;
                var a=wall["a"].AsVector2();var b=wall["b"].AsVector2();float length=a.DistanceTo(b);
                var midpoint=option.Span.A.Lerp(option.Span.B,.5f);
                double t=(midpoint-a).Dot(b-a)/(length*length),width=Math.Min(1.4,option.Span.Length-.35);
                if(width<.65||t*length-width*.5<.1||t*length+width*.5>length-.1)continue;
                if(openings.Any(row=>
                {
                    var opening=row.AsGodotDictionary();
                    return Math.Abs((Get(opening,"t",.5).AsDouble()-t)*length)<
                        (Get(opening,"width",1.0).AsDouble()+width)*.5+.12;
                }))continue;
                openings.Add(new Settings {["id"]="layout:window:layout:room"+room.Ordinal,["type"]="window",
                    ["t"]=t,["width"]=width,["height"]=1.2,["bottom"]=1.0});
                break;
            }
        }
        // Keep the authored footprint and source intact unless the complete candidate validates.
        using var probe=_source.copy(source);
        foreach(var row in probe.Get("floors").AsGodotArray())
        {
            var target=row.AsGodotDictionary();if(target["id"].AsString()!=floor["id"].AsString())continue;
            target["rooms"]=roomRows;target["walls"]=walls;break;
        }
        if(_source.validate(probe).Length>0)return false;
        floor["rooms"] = roomRows;
        floor["walls"] = walls;
        return true;
    }
}
