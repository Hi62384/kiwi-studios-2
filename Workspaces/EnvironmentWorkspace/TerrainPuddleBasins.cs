using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

internal sealed partial class TerrainPuddleBasins
{
    private const float Threshold = .006f;
    private const int MaxBasins = 64;
    private readonly Vector3[] _ground;
    private readonly int[] _labels;
    private readonly float[]? _mask;
    private readonly float _threshold;
    internal readonly Basin[] Regions;
    internal sealed record Basin(int Id, Vector3 Floor, float Spill, List<Triangle> Triangles)
    {
        internal Vector3[] RunoffSources { get; set; } = Array.Empty<Vector3>();
        internal float CatchmentRatio { get; set; } = 1;
    }
    internal readonly record struct Triangle(int A, int B, int C);

    private TerrainPuddleBasins(Vector3[] ground, int[] labels, Basin[] regions, float[]? mask, float threshold)
    {
        _ground = ground;
        _labels = labels;
        _mask = mask;
        _threshold = threshold;
        Regions = regions;
    }

    internal static TerrainPuddleBasins Capture(KiwiEnvironmentTerrain terrain)
    {
        terrain.prepare();
        int side = Math.Min(terrain.resolution, 65), count = side * side;
        float[]? mask = CaptureMask(terrain.puddle_mask_path, side);
        float threshold = float.IsFinite(terrain.puddle_mask_threshold)
            ? Math.Clamp(terrain.puddle_mask_threshold, .01f, 1) : .5f;
        bool filterSurface = terrain.puddle_surface is 1 or 2;
        var paintedSurface=filterSurface?TerrainMaterialLayers.Coverage(terrain):Array.Empty<float>();
        bool filterShore = float.IsFinite(terrain.puddle_shore_distance) && terrain.puddle_shore_distance > 0;
        var shore = filterShore ? terrain.water_data.GetValueOrDefault("shore_distance", Array.Empty<float>()).AsFloat32Array() : Array.Empty<float>();
        float sampleSpacing = Math.Max(.001f, Math.Min(terrain.dimensions.X, terrain.dimensions.Y) / (side - 1));
        if ((filterSurface || filterShore) && mask == null)
        {
            mask = new float[count];
            Array.Fill(mask, 1f);
        }
        var ground = new Vector3[count];
        var heights = new float[count];
        for (int z = 0; z < side; z++)
        for (int x = 0; x < side; x++)
        {
            int index = x + z * side;
            int gx = Mathf.RoundToInt(x * (terrain.resolution - 1f) / (side - 1));
            int gz = Mathf.RoundToInt(z * (terrain.resolution - 1f) / (side - 1));
            int grid = gz * terrain.resolution + gx;
            ground[index] = terrain.position(gx, gz);
            heights[index] = ground[index].Y;
            if (filterSurface)
            {
                float painted = grid<paintedSurface.Length?paintedSurface[grid]:0;
                float coverage = terrain.puddle_surface == 1 ? 1 - painted : painted;
                mask![index] = Math.Clamp(Math.Min(mask![index], coverage), 0, 1);
            }
            if (filterShore)
            {
                float coverage = grid < shore.Length && float.IsFinite(shore[grid])
                    ? Math.Clamp(threshold + (terrain.puddle_shore_distance - shore[grid]) / sampleSpacing, 0, 1)
                    : 0;
                mask![index] = Math.Min(mask![index], coverage);
            }
        }
        var spill = new float[count];
        var downstream = new int[count];
        var order = new List<int>(count);
        TerrainDrainage.Fill(heights, side, () => false, spill, downstream, order);
        var labels = new int[count];
        Array.Fill(labels, -1);
        var basins = new List<Basin>();
        var pending = new Queue<int>();
        for (int sample = 0; sample < count; sample++)
        {
            float level = spill[sample];
            if (labels[sample] != -1 || level - heights[sample] < Threshold) continue;
            int id = basins.Count, floor = sample;
            pending.Enqueue(sample);
            labels[sample] = id;
            while (pending.TryDequeue(out int current))
            {
                if (heights[current] < heights[floor]) floor = current;
                var cell = new Vector2I(current % side, current / side);
                foreach (var offset in TerrainDrainage.Neighbors)
                {
                    var next = cell + offset;
                    if (next.X < 0 || next.X >= side || next.Y < 0 || next.Y >= side) continue;
                    int adjacent = next.X + next.Y * side;
                    if (labels[adjacent] != -1 || spill[adjacent] - heights[adjacent] < Threshold ||
                        Math.Abs(spill[adjacent] - level) > .001f) continue;
                    labels[adjacent] = id;
                    pending.Enqueue(adjacent);
                }
            }
            basins.Add(new Basin(id, ground[floor], level, new List<Triangle>()));
        }
        for (int z = 0; z < side - 1; z++)
        for (int x = 0; x < side - 1; x++)
        {
            int a = x + z * side, b = a + 1, c = a + side, d = c + 1;
            Add(a, b, c);
            Add(b, d, c);
        }
        var candidates = basins.OrderByDescending(item => (item.Spill - item.Floor.Y) * item.Triangles.Count);
        var selected = new List<Basin>(MaxBasins);
        foreach (var basin in candidates)
        {
            if (mask != null && !basin.Triangles.Any(triangle => mask[triangle.A] >= threshold ||
                mask[triangle.B] >= threshold || mask[triangle.C] >= threshold)) continue;
            using var existing = terrain.water_at(basin.Floor + Vector3.Up * .001f);
            if (existing.Count > 0) continue;
            selected.Add(basin);
            if (selected.Count == MaxBasins) break;
        }
        // Route each grid sample along the existing drainage forest to the
        // first depression downstream. Keep at most eight representative
        // upstream locations per selected basin; no world-wide water grid.
        var receiver = new int[count];
        Array.Fill(receiver, -1);
        var catchments = new Dictionary<int, List<int>>();
        var wetCounts = new int[basins.Count];
        foreach (var basin in selected) catchments[basin.Id] = new List<int>();
        foreach (int point in order)
        {
            int id = labels[point];
            if (id >= 0) wetCounts[id]++;
            receiver[point] = id >= 0 ? id : downstream[point] >= 0 ? receiver[downstream[point]] : -1;
            if (id < 0 && catchments.TryGetValue(receiver[point], out var upstream) &&
                heights[point] >= basins[receiver[point]].Floor.Y) upstream.Add(point);
        }
        foreach (var basin in selected)
        {
            var upstream = catchments[basin.Id];
            if (upstream.Count == 0) continue;
            basin.CatchmentRatio = 1 + Math.Clamp(upstream.Count / (float)Math.Max(1, wetCounts[basin.Id]), 0, 7);
            int samples = Math.Min(8, upstream.Count);
            basin.RunoffSources = new Vector3[samples];
            for (int i = 0; i < samples; i++)
                basin.RunoffSources[i] = ground[upstream[(int)((i + .5) * upstream.Count / samples)]];
        }
        return new TerrainPuddleBasins(ground, labels, selected.ToArray(), mask, threshold);

        void Add(int a, int b, int c)
        {
            var triangle = new Triangle(a, b, c);
            int first = labels[a], second = labels[b], third = labels[c];
            if (first >= 0) basins[first].Triangles.Add(triangle);
            if (second >= 0 && second != first) basins[second].Triangles.Add(triangle);
            if (third >= 0 && third != first && third != second) basins[third].Triangles.Add(triangle);
        }
    }

    private static float[]? CaptureMask(string path, int side)
    {
        if (path.Length == 0) return null;
        var samples = new float[side * side];
        if (!FileAccess.FileExists(path)) return samples;
        using var image = Image.LoadFromFile(ProjectSettings.GlobalizePath(path));
        if (image == null || image.IsEmpty()) return samples;
        image.Resize(side, side, Image.Interpolation.Bilinear);
        for (int z = 0; z < side; z++)
        for (int x = 0; x < side; x++)
        {
            var pixel = image.GetPixel(x, z);
            samples[z * side + x] = (.2126f * pixel.R + .7152f * pixel.G + .0722f * pixel.B) * pixel.A;
        }
        return samples;
    }

    internal void Append(Basin basin, float level, List<Vector3> output)
    {
        if (level - basin.Floor.Y < Threshold) return;
        Span<int> indices = stackalloc int[3];
        Span<Vector3> points = stackalloc Vector3[3];
        Span<Vector3> polygon = stackalloc Vector3[4];
        Span<float> weights = stackalloc float[4];
        Span<Vector3> masked = stackalloc Vector3[6];
        foreach (var triangle in basin.Triangles)
        {
            indices[0] = triangle.A;
            indices[1] = triangle.B;
            indices[2] = triangle.C;
            for (int corner = 0; corner < 3; corner++)
            {
                int index = indices[corner];
                points[corner] = _ground[index];
                if (_labels[index] != basin.Id) points[corner].Y = Math.Max(points[corner].Y, basin.Spill);
            }
            int count = 0;
            for (int corner = 0; corner < 3; corner++)
            {
                var from = points[(corner + 2) % 3];
                var to = points[corner];
                float startMask = _mask?[indices[(corner + 2) % 3]] ?? 1;
                float endMask = _mask?[indices[corner]] ?? 1;
                bool fromWet = from.Y < level, toWet = to.Y < level;
                if (fromWet != toWet)
                {
                    float mix = (level - from.Y) / (to.Y - from.Y);
                    weights[count] = Mathf.Lerp(startMask, endMask, mix);
                    polygon[count++] = from.Lerp(to, mix) with { Y = level + .002f };
                }
                if (toWet)
                {
                    weights[count] = endMask;
                    polygon[count++] = to with { Y = level + .002f };
                }
            }
            if (count < 3) continue;
            var surface = polygon;
            if (_mask != null)
            {
                int clipped = 0;
                for (int i = 0; i < count; i++)
                {
                    int prev = (i + count - 1) % count;
                    float from = weights[prev], to = weights[i];
                    bool fromShown = from >= _threshold, toShown = to >= _threshold;
                    if (fromShown != toShown)
                        masked[clipped++] = polygon[prev].Lerp(polygon[i], (_threshold - from) / (to - from));
                    if (toShown) masked[clipped++] = polygon[i];
                }
                surface = masked;
                count = clipped;
            }
            for (int index = 2; index < count; index++)
            {
                output.Add(surface[0]);
                output.Add(surface[index - 1]);
                output.Add(surface[index]);
            }
        }
    }
}
