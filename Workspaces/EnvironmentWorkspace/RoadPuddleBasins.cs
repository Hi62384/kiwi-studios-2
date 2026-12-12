using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

internal sealed partial class TerrainPuddleBasins
{
    private const int RoadFaceBudget = 8000;
    internal readonly record struct RoadPart(ArrayMesh Mesh, Transform3D Pose, bool Curb);

    internal static TerrainPuddleBasins CaptureRoad(IReadOnlyList<RoadPart> parts)
    {
        var ground = new List<Vector3>();
        var triangles = new List<Triangle>();
        var positions = new Dictionary<Vector3, int>();
        var curbs = new Dictionary<(Vector2I, Vector2I), float>();
        var edges = new Dictionary<Vector2I, int>();
        int faceVertices = 0;
        foreach (var part in parts)
        {
            for (int surface = 0; surface < part.Mesh.GetSurfaceCount(); surface++)
            {
                int indices = part.Mesh.SurfaceGetArrayIndexLen(surface);
                int count = indices > 0 ? indices : part.Mesh.SurfaceGetArrayLen(surface);
                if (faceVertices > RoadFaceBudget * 3 - count) return EmptyRoad();
                faceVertices += count;
            }

            var vertices = part.Mesh.GetFaces();
            for (int i = 0; i + 2 < vertices.Length; i += 3)
            {
                Vector3 a = part.Pose * vertices[i], b = part.Pose * vertices[i + 1], c = part.Pose * vertices[i + 2];
                if (!a.IsFinite() || !b.IsFinite() || !c.IsFinite()) continue;
                float up = (c - a).Cross(b - a).Normalized().Dot(Vector3.Up);
                if (up <= .05f) continue;
                if (part.Curb)
                {
                    Curb(a, b);
                    Curb(b, c);
                    Curb(c, a);
                }
                else
                {
                    int ia = Vertex(a), ib = Vertex(b), ic = Vertex(c);
                    if (ia == ib || ib == ic || ic == ia) continue;
                    triangles.Add(new Triangle(ia, ib, ic));
                    Edge(ia, ib);
                    Edge(ib, ic);
                    Edge(ic, ia);
                }
            }
        }
        if (triangles.Count == 0) return EmptyRoad();

        var adjacent = new List<int>[ground.Count];
        for (int index = 0; index < adjacent.Length; index++) adjacent[index] = new List<int>();
        var spill = new float[ground.Count];
        Array.Fill(spill, float.PositiveInfinity);
        var flood = new PriorityQueue<int, (float Height, int Index)>();
        var downstream=new int[ground.Count];Array.Fill(downstream,-1);
        var order=new List<int>(ground.Count);
        foreach (var (edge, count) in edges)
        {
            adjacent[edge.X].Add(edge.Y);
            adjacent[edge.Y].Add(edge.X);
            if (count == 2) continue;
            float curb = count == 1 ? Crest(ground[edge.X], ground[edge.Y]) : float.NegativeInfinity;
            Offer(edge.X, Math.Max(ground[edge.X].Y, curb),-1);
            Offer(edge.Y, Math.Max(ground[edge.Y].Y, curb),-1);
        }

        while (flood.TryDequeue(out int point, out var priority))
        {
            if (priority.Height != spill[point]) continue;
            order.Add(point);
            foreach (int neighbor in adjacent[point])
                Offer(neighbor, Math.Max(ground[neighbor].Y, priority.Height),point);
        }

        var labels = new int[ground.Count];
        Array.Fill(labels, -1);
        var basins = new List<Basin>();
        var pending = new Queue<int>();
        bool Wet(int index) => float.IsFinite(spill[index]) && spill[index] - ground[index].Y >= Threshold;
        for (int start = 0; start < labels.Length; start++)
        {
            if (labels[start] != -1 || !Wet(start)) continue;
            float crest = spill[start];
            int floor = start, id = basins.Count;
            labels[start] = id;
            pending.Enqueue(start);
            while (pending.TryDequeue(out int point))
            {
                if (ground[point].Y < ground[floor].Y) floor = point;
                foreach (int next in adjacent[point])
                {
                    if (labels[next] >= 0 || !Wet(next) || Math.Abs(spill[next] - crest) > .002f) continue;
                    labels[next] = id;
                    pending.Enqueue(next);
                }
            }
            basins.Add(new Basin(id, ground[floor], crest, new List<Triangle>()));
        }
        foreach (var triangle in triangles)
        {
            int a = labels[triangle.A], b = labels[triangle.B], c = labels[triangle.C];
            if (a >= 0) basins[a].Triangles.Add(triangle);
            if (b >= 0 && b != a) basins[b].Triangles.Add(triangle);
            if (c >= 0 && c != a && c != b) basins[c].Triangles.Add(triangle);
        }
        var ranked = basins.Where(basin => basin.Triangles.Count > 0)
            .OrderByDescending(basin => (basin.Spill - basin.Floor.Y) * basin.Triangles.Count).Take(32).ToArray();
        var weights=new float[ground.Count];
        foreach(var triangle in triangles)
        {
            var a=ground[triangle.A];var b=ground[triangle.B];var c=ground[triangle.C];
            float area=Math.Abs((b.X-a.X)*(c.Z-a.Z)-(b.Z-a.Z)*(c.X-a.X))/6;
            weights[triangle.A]+=area;weights[triangle.B]+=area;weights[triangle.C]+=area;
        }
        AttachCatchments(ground,labels,basins,ranked,downstream,order,weights);
        return new TerrainPuddleBasins(ground.ToArray(), labels, ranked, null, .5f);

        int Vertex(Vector3 position)
        {
            var key = position.Snapped(Vector3.One * .001f);
            if (positions.TryGetValue(key, out var index)) return index;
            index = ground.Count;
            positions.Add(key, index);
            ground.Add(position);
            return index;
        }

        void Edge(int a, int b)
        {
            var key = new Vector2I(Math.Min(a, b), Math.Max(a, b));
            edges[key] = edges.GetValueOrDefault(key) + 1;
        }

        void Offer(int index, float height,int parent)
        {
            if (height >= spill[index]) return;
            spill[index] = height;
            downstream[index]=parent;
            flood.Enqueue(index, (height, index));
        }

        void Curb(Vector3 a, Vector3 b)
        {
            var first = Cell(a);
            var second = Cell(b);
            if (first == second) return;
            var key = Ordered(first, second);
            curbs[key] = Math.Max(curbs.GetValueOrDefault(key, float.NegativeInfinity), Math.Min(a.Y, b.Y));
        }

        float Crest(Vector3 a, Vector3 b)
        {
            if (curbs.Count == 0) return float.NegativeInfinity;
            var first = Cell(a);
            var second = Cell(b);
            if (curbs.TryGetValue(Ordered(first, second), out float crest)) return crest;
            // A curb height counts only when a continuous curb edge covers this outlet.
            // Matching two disconnected curb endpoints would seal the open ends of the road.
            float result = float.NegativeInfinity;
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            for (int t = -1; t <= 1; t++)
            for (int s = -1; s <= 1; s++)
            {
                var key = Ordered(first + new Vector2I(x, y), second + new Vector2I(s, t));
                result = Math.Max(result, curbs.GetValueOrDefault(key, float.NegativeInfinity));
            }
            return result;
        }

        static (Vector2I, Vector2I) Ordered(Vector2I a, Vector2I b) =>
            a.X < b.X || a.X == b.X && a.Y <= b.Y ? (a, b) : (b, a);
    }

    private static Vector2I Cell(Vector3 point) =>
        new(Mathf.RoundToInt(point.X * 50), Mathf.RoundToInt(point.Z * 50));

    private static TerrainPuddleBasins EmptyRoad() =>
        new(Array.Empty<Vector3>(), Array.Empty<int>(), Array.Empty<Basin>(), null, .5f);
}
