using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using GArray = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

// Bounded union of individually closed actor meshes in actor-local space.
internal static class FogCompositeBoundary
{
    private static readonly Dictionary<string, Settings> Cache = new();
    private sealed record Part(FogExclusionVoxels Voxels, Transform3D ToUnit, Aabb Bounds, Transform3D Local);

    internal static Settings Prepare(IReadOnlyList<(Mesh Mesh, Transform3D Local)> meshes)
    {
        if (meshes.Count == 0) return new Settings { ["error"] = "The boundary actor has no mesh." };
        if (meshes.Count > 16) return new Settings { ["error"] = "A fog boundary supports up to 16 mesh components." };
        using var identity = new GArray();
        foreach (var (mesh, local) in meshes)
        {
            var basis = local.Basis;
            double scale = (double)basis.X.Length() * basis.Y.Length() * basis.Z.Length();
            double determinant = basis.Determinant();
            if (!GodotObject.IsInstanceValid(mesh) || !local.IsFinite() || !double.IsFinite(scale) || scale <= 0 ||
                !double.IsFinite(determinant) || Math.Abs(determinant) <= scale * 1e-7)
                return new Settings { ["error"] = "A boundary mesh component has an invalid transform." };
            var revision = FogMesh.revisions.GetValue(mesh, source =>
            {
                var tracker = new FogMesh.MeshRevision(); source.Changed += tracker.Changed; return tracker;
            });
            identity.Add(new GArray { unchecked((long)mesh.GetInstanceId()), revision.Value, local });
        }
        string key = GD.VarToStr(identity).Sha256Text();
        if (Cache.TryGetValue(key, out var cached) &&
            GodotObject.IsInstanceValid(cached.GetValueOrDefault("texture", default).AsGodotObject())) return cached.Duplicate(false);
        var parts = new List<Part>();
        Aabb aggregate = default;
        bool first = true;
        foreach (var (mesh, local) in meshes)
        {
            using var prepared = FogMesh.prepare_mesh(mesh);
            string error = prepared.GetValueOrDefault("error", "").AsString();
            var texture = prepared.GetValueOrDefault("texture", default).AsGodotObject() as Texture3D;
            if (error.Length > 0 || texture == null)
                return new Settings { ["error"] = error.Length > 0 ? error : "A boundary mesh could not be prepared." };
            var bounds = prepared["bounds"].AsAabb();
            using var slices = prepared["slices"].AsGodotArray();
            var voxels = FogExclusionVoxels.Read(texture, slices);
            var toUnit = new Transform3D(Basis.FromScale(Vector3.One / bounds.Size), -bounds.Position / bounds.Size) * local.AffineInverse();
            var transformed = new Aabb(local * bounds.GetEndpoint(0), Vector3.Zero);
            for (int corner = 1; corner < 8; corner++) transformed = transformed.Expand(local * bounds.GetEndpoint(corner));
            aggregate = first ? transformed : aggregate.Merge(transformed); first = false;
            parts.Add(new Part(voxels, toUnit, bounds, local));
        }
        if (!aggregate.Position.IsFinite() || !aggregate.Size.IsFinite() ||
            aggregate.Size.X <= 0 || aggregate.Size.Y <= 0 || aggregate.Size.Z <= 0)
            return new Settings { ["error"] = "The combined boundary has invalid bounds." };
        const int size = 32;
        var resultSlices = new Godot.Collections.Array<Image>();
        for (int z = 0; z < size; z++)
        {
            var bytes = new byte[size * size];
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                var point = aggregate.Position + (new Vector3(x, y, z) + Vector3.One * .5f) / size * aggregate.Size;
                foreach (var part in parts)
                {
                    var unit = part.ToUnit * point;
                    if (unit.X < 0 || unit.Y < 0 || unit.Z < 0 || unit.X > 1 || unit.Y > 1 || unit.Z > 1) continue;
                    if (part.Voxels.Sample(unit) <= .5f) continue;
                    bytes[y * size + x] = 255; break;
                }
            }
            resultSlices.Add(Image.CreateFromData(size, size, false, Image.Format.R8, bytes));
        }
        var combined = new ImageTexture3D();
        if (combined.Create(Image.Format.R8, size, size, size, false, resultSlices) != Error.Ok)
            return new Settings { ["error"] = "The combined boundary texture could not be created." };
        var result = new Settings { ["error"] = "", ["texture"] = combined, ["bounds"] = aggregate, ["slices"] = resultSlices };
        if (Cache.Count >= 4) Cache.Remove(Cache.Keys.First());
        Cache[key] = result;
        return result.Duplicate(false);
    }
}
