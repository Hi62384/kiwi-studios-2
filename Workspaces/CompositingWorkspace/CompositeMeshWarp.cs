using Godot;

internal sealed class CompositeMeshWarp
{
    private static readonly int[] Boundary = [0, 1, 2, 5, 8, 7, 6, 3];
    private static readonly Vector2 Outside = new(float.NaN, float.NaN);
    private readonly Triangle[] _triangles;

    private readonly struct Triangle
    {
        private readonly Vector2 _destination, _edgeU, _edgeV, _minimum, _maximum;
        private readonly Vector2 _source, _sourceU, _sourceV;
        private readonly float _inverseArea;

        internal Triangle(Vector2[] positions, int a, int b, int c)
        {
            _destination = positions[a];
            _edgeU = positions[b] - _destination;
            _edgeV = positions[c] - _destination;
            _minimum = _destination.Min(positions[b]).Min(positions[c]);
            _maximum = _destination.Max(positions[b]).Max(positions[c]);
            _source = CompositeMeshWarp.Source(a);
            _sourceU = CompositeMeshWarp.Source(b) - _source;
            _sourceV = CompositeMeshWarp.Source(c) - _source;
            float area = _edgeU.Cross(_edgeV);
            _inverseArea = area > 1e-7f && float.IsFinite(area) ? 1 / area : 0;
        }

        internal bool Valid => _inverseArea > 0;

        internal bool TryMap(Vector2 point, out Vector2 uv)
        {
            uv = Outside;
            const float epsilon = .000001f;
            if (point.X < _minimum.X - epsilon || point.X > _maximum.X + epsilon ||
                point.Y < _minimum.Y - epsilon || point.Y > _maximum.Y + epsilon)
                return false;
            var delta = point - _destination;
            float u = delta.Cross(_edgeV) * _inverseArea;
            float v = _edgeU.Cross(delta) * _inverseArea;
            if (u < -epsilon || v < -epsilon || u + v > 1 + epsilon) return false;
            uv = _source + _sourceU * u + _sourceV * v;
            return true;
        }
    }

    private CompositeMeshWarp(Triangle[] triangles) => _triangles = triangles;

    internal static Vector2 Source(int vertex) => new(vertex % 3 * .5f, vertex / 3 * .5f);

    internal static CompositeMeshWarp? Create(Vector2[] positions)
    {
        foreach (var point in positions)
            if (!point.IsFinite()) return null;
        for (int index = 0; index < Boundary.Length; index++)
        {
            int next = (index + 1) % Boundary.Length;
            for (int other = index + 2; other < Boundary.Length; other++)
            {
                int end = (other + 1) % Boundary.Length;
                if (end == index || next == other) continue;
                if (Crosses(positions[Boundary[index]], positions[Boundary[next]],
                    positions[Boundary[other]], positions[Boundary[end]]))
                    return null;
            }
        }
        var triangles = new Triangle[8];
        int at = 0;
        for (int row = 0; row < 2; row++)
        for (int column = 0; column < 2; column++)
        {
            int a = row * 3 + column;
            var top = new Triangle(positions, a, a + 1, a + 4);
            var bottom = new Triangle(positions, a, a + 4, a + 3);
            if (!top.Valid || !bottom.Valid) return null;
            triangles[at++] = top;
            triangles[at++] = bottom;
        }
        return new CompositeMeshWarp(triangles);
    }

    private static bool Crosses(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        const float epsilon = 1e-7f;
        float abc = (b - a).Cross(c - a), abd = (b - a).Cross(d - a);
        float cda = (d - c).Cross(a - c), cdb = (d - c).Cross(b - c);
        if (Opposite(abc, abd) && Opposite(cda, cdb)) return true;
        return OnSegment(c, a, b, abc) || OnSegment(d, a, b, abd) ||
            OnSegment(a, c, d, cda) || OnSegment(b, c, d, cdb);

        static bool Opposite(float u, float v) => u > epsilon && v < -epsilon || v > epsilon && u < -epsilon;
        static bool OnSegment(Vector2 point, Vector2 start, Vector2 end, float cross)
        {
            var low = start.Min(end) - Vector2.One * epsilon;
            var high = start.Max(end) + Vector2.One * epsilon;
            return Mathf.Abs(cross) <= epsilon && point.X >= low.X && point.X <= high.X &&
                point.Y >= low.Y && point.Y <= high.Y;
        }
    }

    internal Vector2 Map(Vector2 point)
    {
        foreach (var triangle in _triangles)
            if (triangle.TryMap(point, out var uv)) return uv;
        return Outside;
    }
}
