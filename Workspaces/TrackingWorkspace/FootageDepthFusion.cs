using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Godot;

internal static class FootageDepthFusion
{
    internal readonly record struct ColorView(Transform3D Camera, Vector2I Size, FootageCameraCalibration.Intrinsics Lens)
    {
        internal static ColorView From(FootageDepthConsistency.DepthView view, Vector2I fallback,
            FootageCameraCalibration.Intrinsics lens) => new(view.Camera, view.PixelSize ?? fallback, view.Calibration ?? lens);
    }
    internal sealed record Cloud(FootageDepthMesher.Geometry Geometry, Color[] Colors, int ViewsUsed,
        IReadOnlyDictionary<ColorView, Vector3>? ColorGains = null);

    // Explicit failure is preferable to exhausting RAM or silently dropping
    // the far end of a scene. The UI can rerun with a larger voxel spacing.
    internal const int MaxVoxels = 300_000, MaxViews = 24, MaxInputPixels = 3_000_000;

    internal static int BoundedSide(int requested, int views) =>
        Math.Clamp(Math.Min(requested, (int)Math.Sqrt(MaxInputPixels / (double)Math.Max(1, views))), 16, 512);

    internal static void CheckBudget(FootageDepthConsistency.DepthView[] views, Vector2I size)
    {
        if (views.Length > MaxViews)
            throw new InvalidOperationException($"Fuse up to {MaxViews} calibrated views at a time.");
        long total = 0;
        foreach (var view in views)
        {
            var dimensions = view.PixelSize ?? size;
            if (dimensions.X > 0 && dimensions.Y > 0)
                total += (long)dimensions.X * dimensions.Y;
            if (total > MaxInputPixels)
                throw new InvalidOperationException("The input raster budget is exceeded. Reduce the depth map resolution.");
        }
    }

    // Group repeated camera centers independently of rotation. A different
    // orientation at a stationary camera can extend its field of view, but
    // cannot supply another independent geometric vote at the same point.
    internal static FootageDepthConsistency.DepthView[][] GroupCenters(FootageDepthConsistency.DepthView[] views)
    {
        var groups = new List<List<FootageDepthConsistency.DepthView>>();
        foreach (var view in views)
        {
            var group = groups.Find(g => g[0].Camera.Origin.DistanceSquaredTo(view.Camera.Origin) <= 1e-12f);
            if (group == null) groups.Add(new List<FootageDepthConsistency.DepthView> { view });
            else group.Add(view);
        }
        return groups.Select(g => g.ToArray()).ToArray();
    }

    private struct Sample
    {
        public Vector3 Position, Normal;
        public Color LinearColor;
        public float Weight, ColorWeight, WeightedConfidence;
    }

    internal static FootageDepthConsistency.DepthView[] VerifyViews(FootageDepthConsistency.DepthView[] views,
        Vector2I size, FootageCameraCalibration.Intrinsics lens, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        CheckBudget(views, size);
        var valid = views.Where(view => FootageDepthConsistency.ValidDepthView(view, size, lens)).ToArray();
        return valid.Select((view, index) => view with
        {
            Result = FootageDepthConsistency.VerifyView(view,
                valid.Where((_, other) => other != index).ToArray(), size, lens, cancellation)
        }).ToArray();
    }

    internal static Cloud? Fuse(FootageDepthConsistency.DepthView[] views, Vector2I size,
        FootageCameraCalibration.Intrinsics lens, float voxelSize, CancellationToken cancellation,
        int voxelBudget = MaxVoxels, FootageTextureAtlas.Balance balance = FootageTextureAtlas.Balance.Exposure)
    {
        cancellation.ThrowIfCancellationRequested();
        if (views.Length < 2 || !float.IsFinite(voxelSize) || voxelSize <= 0) return null;
        CheckBudget(views, size);
        voxelBudget = Math.Clamp(voxelBudget, 1, MaxVoxels);
        // Exposure and color are estimated from a bounded subset of measured
        // world points, with depth-checked overlap rather than image histograms.
        // This also covers vertex-colored surfaces and point clouds, not only
        // texture atlases. Disconnected views retain their original colors.
        views = views.Where(view =>
        {
            if (!FootageDepthConsistency.ValidDepthView(view, size, lens)) return false;
            var dimensions = view.PixelSize ?? size;
            return view.Result.ValidPixels > 0 && view.View.Rgba?.LongLength == (long)dimensions.X * dimensions.Y * 4;
        }).ToArray();
        // Avoid duplicating the influence of the same pose/raster/calibration.
        // Keep the best populated duplicate, without changing source order.
        views = views.GroupBy(view => (view.Camera, view.PixelSize ?? size, view.Calibration ?? lens))
            .Select(group => group.OrderByDescending(view => view.Result.ValidPixels).First()).ToArray();
        if (GroupCenters(views).Length < 2) return null;
        var pointsForBalance = new List<Vector3>(2048);
        if (balance != FootageTextureAtlas.Balance.Off)
        {
            int perView = Math.Max(1, 2048 / views.Length);
            foreach (var view in views)
            {
                var dimensions = view.PixelSize ?? size;
                int count = dimensions.X * dimensions.Y;
                int stride = Math.Max(1, (count + perView - 1) / perView);
                var cameraLens = view.Calibration ?? lens;
                Vector3 cameraNormal = view.Camera.Basis.Z.Normalized();
                for (int i = stride / 2; i < count && pointsForBalance.Count < 2048; i += stride)
                {
                    cancellation.ThrowIfCancellationRequested();
                    float z = view.Result.Depth[i];
                    if (!float.IsFinite(z) || z <= 0 || view.Result.Confidence[i] == 0) continue;
                    var ray = FootageCameraCalibration.WorldRay(cameraLens, view.Camera,
                        new Vector2((i % dimensions.X + .5f) / dimensions.X, (i / dimensions.X + .5f) / dimensions.Y));
                    float cosine = ray.Dot(cameraNormal);
                    if (!ray.IsFinite() || cosine >= -.00001f) continue;
                    var point = view.Camera.Origin - ray * (z / cosine);
                    if (point.IsFinite()) pointsForBalance.Add(point);
                }
            }
        }
        var gains = FootageTextureAtlas.MatchViews(pointsForBalance.ToArray(), views, size, lens,
            voxelSize, 0, balance, cancellation);
        var cells = new Dictionary<(long, long, long), Sample>();
        var usedCenters = new List<Vector3>(views.Length);
        for (int index = 0; index < views.Length; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var view = views[index];
            if (!FootageDepthConsistency.ValidDepthView(view, size, lens)) continue;
            var pixels = view.View.Rgba;
            var dimensions = view.PixelSize ?? size;
            var cameraLens = view.Calibration ?? lens;
            long pixelCount = (long)dimensions.X * dimensions.Y;
            if (dimensions.X <= 0 || dimensions.Y <= 0 || pixelCount > int.MaxValue / 4 ||
                pixels == null || pixels.LongLength != pixelCount * 4 ||
                view.Result.Depth.LongLength != pixelCount || view.Result.Confidence.LongLength != pixelCount) continue;
            var verified = view.Result;
            if (verified.ValidPixels == 0) continue;
            var mask = view.ProjectionMask;
            bool hasMask = mask != null && mask.LongLength == pixelCount;
            bool contributed = false;
            var cameraNormal = view.Camera.Basis.Z.Normalized();
            var rows = new[] { new Vector3[dimensions.X], new Vector3[dimensions.X], new Vector3[dimensions.X] };
            var validRows = new[] { new bool[dimensions.X], new bool[dimensions.X], new bool[dimensions.X] };
            void FillRow(int y)
            {
                if (y >= dimensions.Y) return;
                var rowPoints = rows[y % 3];
                var valid = validRows[y % 3];
                for (int x = 0; x < dimensions.X; x++)
                {
                    if ((x & 2047) == 0) cancellation.ThrowIfCancellationRequested();
                    int slot = y * dimensions.X + x;
                    float depth = verified.Depth[slot];
                    valid[x] = false;
                    if (!float.IsFinite(depth) || depth <= 0 || verified.Confidence[slot] == 0) continue;
                    var ray = FootageCameraCalibration.WorldRay(cameraLens, view.Camera,
                        new Vector2((x + .5f) / dimensions.X, (y + .5f) / dimensions.Y));
                    float cosine = ray.Dot(cameraNormal);
                    if (!ray.IsFinite() || cosine >= -.00001f) continue;
                    var point = view.Camera.Origin - ray * (depth / cosine);
                    if (!point.IsFinite()) continue;
                    rowPoints[x] = point;
                    valid[x] = true;
                }
            }
            bool Neighbor(int x, int y, float referenceDepth, out Vector3 point)
            {
                point = Vector3.Zero;
                if ((uint)x >= (uint)dimensions.X || (uint)y >= (uint)dimensions.Y) return false;
                int slot = y * dimensions.X + x;
                float depth = verified.Depth[slot];
                // Do not compute a tangent across a depth edge or an invalid
                // measurement; those edges are commonly occlusions.
                if (!validRows[y % 3][x] ||
                    Math.Abs(depth - referenceDepth) > Math.Max(voxelSize * 4, referenceDepth * .05f)) return false;
                point = rows[y % 3][x];
                return true;
            }
            FillRow(0);
            for (int y = 0; y < dimensions.Y; y++)
            {
                cancellation.ThrowIfCancellationRequested();
                FillRow(y + 1);
                for (int x = 0; x < dimensions.X; x++)
                {
                    int pixel = y * dimensions.X + x;
                    float depth = verified.Depth[pixel];
                    if (!validRows[y % 3][x]) continue;
                    var position = rows[y % 3][x];
                    var ray = (position - view.Camera.Origin).Normalized();
                    float cosine = ray.Dot(cameraNormal);
                    var grid = position / voxelSize;
                    if (!grid.IsFinite() || Math.Max(Math.Abs(grid.X), Math.Max(Math.Abs(grid.Y), Math.Abs(grid.Z))) > 1e12) continue;
                    var key = ((long)Math.Floor(grid.X), (long)Math.Floor(grid.Y), (long)Math.Floor(grid.Z));
                    int colorIndex = pixel * 4;
                    var color = new Color(pixels[colorIndex] / 255f, pixels[colorIndex + 1] / 255f,
                        pixels[colorIndex + 2] / 255f, 1).SrgbToLinear();
                    var gain = gains[index];
                    color = new Color(color.R * gain.X, color.G * gain.Y, color.B * gain.Z, 1);
                    Vector3 horizontal = Vector3.Zero, vertical = Vector3.Zero;
                    if (Neighbor(x + 1, y, depth, out var right)) horizontal = right - position;
                    else if (Neighbor(x - 1, y, depth, out var left)) horizontal = position - left;
                    if (Neighbor(x, y + 1, depth, out var down)) vertical = down - position;
                    else if (Neighbor(x, y - 1, depth, out var up)) vertical = position - up;
                    var normal = horizontal.Cross(vertical);
                    if (!normal.IsFinite() || normal.LengthSquared() < 1e-14f) normal = cameraNormal;
                    else
                    {
                        normal = normal.Normalized();
                        if (normal.Dot(view.Camera.Origin - position) < 0) normal = -normal;
                    }
                    // A grazing view is more sensitive to depth error and
                    // projects fewer source pixels onto the actual surface.
                    float incidence = Math.Clamp(normal.Dot(-ray), .05f, 1f);
                    float weight = Math.Max(1, (int)verified.Confidence[pixel]) * -cosine * incidence;
                    if (!cells.TryGetValue(key, out var sample) && cells.Count >= voxelBudget)
                        throw new InvalidOperationException("The point cloud exceeds its voxel budget. Increase voxel spacing or reduce image size.");
                    sample.Position += position * weight;
                    sample.Normal += normal * weight;
                    // Projection masks and source alpha restrict color observations;
                    // they do not discard otherwise valid depth geometry.
                    float colorWeight = weight * (pixels[colorIndex + 3] / 255f) * (hasMask ? mask![pixel] / 255f : 1);
                    sample.LinearColor += color * colorWeight;
                    sample.ColorWeight += colorWeight;
                    sample.Weight += weight;
                    sample.WeightedConfidence += verified.Confidence[pixel] * weight;
                    cells[key] = sample;
                    contributed = true;
                }
            }
            if (contributed && !usedCenters.Any(center => center.DistanceSquaredTo(view.Camera.Origin) <= 1e-12f))
                usedCenters.Add(view.Camera.Origin);
        }
        int used = usedCenters.Count;
        if (used < 2 || cells.Count == 0) return null;
        var points = new Vector3[cells.Count];
        var normals = new Vector3[cells.Count];
        var colors = new Color[cells.Count];
        var confidence = new byte[cells.Count];
        int output = 0;
        foreach (var sample in cells.Values)
        {
            if ((output & 2047) == 0) cancellation.ThrowIfCancellationRequested();
            points[output] = sample.Position / sample.Weight;
            normals[output] = sample.Normal.Normalized();
            confidence[output] = (byte)Math.Clamp(Mathf.RoundToInt(sample.WeightedConfidence / sample.Weight), 0, 255);
            var color = sample.ColorWeight > 0
                ? (sample.LinearColor / sample.ColorWeight).LinearToSrgb() : Colors.Transparent;
            color.A = Math.Clamp(sample.ColorWeight / sample.Weight, 0, 1);
            colors[output++] = color;
        }
        // Retain only the tiny calibration/gain table, not source rasters.
        // Surface extraction can then reuse the same exposure solution.
        var colorGains = views.Select((view, index) => (Key: ColorView.From(view, size, lens), Gain: gains[index]))
            .ToDictionary(pair => pair.Key, pair => pair.Gain);
        return new Cloud(new FootageDepthMesher.Geometry(points, normals, new Vector2[cells.Count],
            Array.Empty<int>(), true, confidence), colors, used, colorGains);
    }
}
