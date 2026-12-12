using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal sealed class EnvironmentRainPuddles
{
    private const float RoadRange = 180;
    private const int RoadPatchBudget = 24;
    private const int TerrainPatchBudget = 24;
    private sealed record Patch(KiwiEnvironmentTerrain? Terrain, long Version,
        MeshInstance3D Node, TerrainPuddleBasins Basins)
    {
        internal (int History, Transform3D Pose, int Shelter, int Surface, int Appearance)? Sample;
        internal int[]? PreviousLevels;
        internal double PreviousDepth;
        internal bool PreviousVolumeMode;
    }

    private readonly Dictionary<string, Patch> _patches = new();
    private readonly HashSet<string> _active = new();
    private readonly List<(float Distance, string Id, Node3D Road, float Range)> _roads = new();

    internal void Update(KiwiEnvironmentRuntime runtime, Settings state, Transform3D worldToLocal,
        IReadOnlyList<EnvironmentPrecipitationShelters.Shelter> shelters, EnvironmentPrecipitationSurfaces? surfaces,
        PhysicsDirectSpaceState3D? space, PhysicsRayQueryParameters3D? query, Vector3? camera = null)
    {
        if (runtime.document?.climate is not { puddles_enabled: true } climate ||
            !state.TryGetValue("precipitation_time", out var timestamp))
        {
            Clear();
            return;
        }
        var history = runtime.AccumulationHistory;
        _active.Clear();
        _roads.Clear();
        var terrains = new List<(float Distance, string Id, Node3D Owner, KiwiEnvironmentTerrain Terrain)>();
        foreach (var entry in runtime.nodes)
        {
            string id = entry.Key.AsString();
            if (entry.Value.AsGodotObject() is not Node3D owner || !owner.IsVisibleInTree()) continue;
            var pose = owner.GlobalTransform;
            if (!pose.IsFinite() || Math.Abs(pose.Basis.Determinant()) < 1e-8f || pose.Basis.Y.Normalized().Dot(Vector3.Up) < .999f) continue;
            if (climate.road_puddles_enabled && owner.GetMeta("kiwi_road_wetness", false).AsBool())
                AddRoadCandidate(id, owner, camera);
            if (runtime.document.terrain(id) is not KiwiEnvironmentTerrain terrain) continue;
            float distance = 0;
            if (camera is { } eye)
            {
                var local = pose.AffineInverse() * eye;
                var dimensions = terrain.dimensions;
                var closest = pose * new Vector3(Math.Clamp(local.X, -dimensions.X * .5f, dimensions.X * .5f), local.Y,
                    Math.Clamp(local.Z, -dimensions.Y * .5f, dimensions.Y * .5f));
                distance = eye.DistanceSquaredTo(closest);
                float range = terrain.render_distance > 0 ? (float)terrain.render_distance : 300;
                if (!float.IsFinite(distance) || distance > range * range) continue;
            }
            terrains.Add((distance, id, owner, terrain));
        }
        foreach (var (_, id, owner, terrain) in terrains.OrderBy(t => t.Distance).ThenBy(t => t.Id, StringComparer.Ordinal).Take(TerrainPatchBudget))
        {
            var pose = owner.GlobalTransform;
            _active.Add(id);
            long version = HashCode.Combine(terrain.revision, terrain._base_key, terrain.water_key, terrain.dimensions,
                terrain.resolution, terrain.puddle_mask_path,
                (terrain.puddle_mask_threshold, terrain.puddle_surface, terrain.puddle_shore_distance, terrain.erosion_paint_field, terrain.erosion_paint_range, terrain.erosion_paint_strength, terrain.erosion_paint_blend, terrain.erosion_paint_invert),
                terrain.puddle_mask_path.Length == 0 ? 0UL : FileAccess.GetModifiedTime(terrain.puddle_mask_path));
            if (!_patches.TryGetValue(id, out var patch) || !GodotObject.IsInstanceValid(patch.Node) ||
                patch.Node.GetParent() != owner || patch.Terrain != terrain || patch.Version != version)
            {
                if (patch != null) Remove(patch);
                patch = new Patch(terrain, version, CreateSurface(owner, "Rain Puddles", (float)terrain.render_distance),
                    TerrainPuddleBasins.Capture(terrain));
                _patches[id] = patch;
            }
            UpdatePatch(patch, pose);
        }

        _roads.Sort(static (a, b) =>
        {
            int distance = a.Distance.CompareTo(b.Distance);
            return distance == 0 ? string.CompareOrdinal(a.Id, b.Id) : distance;
        });
        int roadCount = Math.Min(RoadPatchBudget, _roads.Count);
        var details = new Dictionary<string, List<(Node3D Node, bool Curb)>>(StringComparer.Ordinal);
        for (int index = 0; index < roadCount; index++) details[_roads[index].Id] = new();
        if (details.Count > 0)
        {
            foreach (var entry in runtime.nodes)
            {
                if (entry.Value.AsGodotObject() is not Node3D detail || !detail.IsVisibleInTree()) continue;
                string parent = detail.GetMeta("kiwi_road_drainage_parent", "").AsString();
                if (parent.Length > 0 && details.TryGetValue(parent, out var parts))
                    parts.Add((detail, detail.GetMeta("kiwi_road_drainage_detail", "").AsString() == "curbs"));
            }
        }
        for (int index = 0; index < roadCount; index++)
        {
            var (_, id, road, range) = _roads[index];
            var pose = road.GlobalTransform;
            var parts = RoadParts(road, details[id]);
            if (parts.Count == 0) continue;
            string key = "road:" + id;
            _active.Add(key);
            var hash = new HashCode();
            hash.Add(range);
            foreach (var part in parts)
            {
                hash.Add(part.Mesh.GetInstanceId());
                hash.Add(part.Pose);
                hash.Add(part.Curb);
            }
            long version = hash.ToHashCode();
            if (!_patches.TryGetValue(key, out var patch) || !GodotObject.IsInstanceValid(patch.Node) ||
                patch.Node.GetParent() != road || patch.Version != version)
            {
                if (patch != null) Remove(patch);
                patch = new Patch(null, version, CreateSurface(road, "Road Rain Puddles", range), TerrainPuddleBasins.CaptureRoad(parts));
                _patches[key] = patch;
            }
            UpdatePatch(patch, pose);
        }

        foreach (string id in _patches.Keys.Where(id => !_active.Contains(id)).ToArray())
        {
            Remove(_patches[id]);
            _patches.Remove(id);
        }

        void UpdatePatch(Patch patch, Transform3D pose)
        {
            var sampling = (history.Revision, worldToLocal * pose, runtime.PrecipitationShelters.Revision,
                surfaces?.Revision ?? -1, HashCode.Combine(climate.puddle_runoff_influence,
                    climate.puddle_volume_levels, climate.puddle_maximum_depth, climate.water_follows_weather,
                    climate.water_weather_strength, climate.water_freezing_temperature));
            if (patch.Sample == sampling || patch.Basins.Regions.Length == 0) return;
            patch.Sample = sampling;
            var basins = patch.Basins.Regions;
            var fractions = new int[basins.Length];
            for (int index = 0; index < basins.Length; index++)
            {
                var world = pose * basins[index].Floor;
                var local = worldToLocal * world;
                float exposure = 1;
                if (space != null && query != null && surfaces!.IsCovered(world + Vector3.Up * .25f, space, query)) exposure = 0;
                double fill = history.Sample(climate, local, exposure, collisionProbe: worldToLocal * (world + Vector3.Up * .25f)).Z;
                var basin = basins[index];
                if (climate.puddle_runoff_influence > 0 && basin.RunoffSources.Length > 0)
                {
                    double upstream = 0;
                    foreach (var source in basin.RunoffSources)
                    {
                        var sourceWorld = pose * source;
                        float sourceExposure = space != null && query != null && surfaces!.IsCovered(sourceWorld + Vector3.Up * .25f, space, query) ? 0 : 1;
                        upstream += history.Sample(climate, worldToLocal * sourceWorld, sourceExposure,
                            collisionProbe: worldToLocal * (sourceWorld + Vector3.Up * .25f)).Z;
                    }
                    upstream /= basin.RunoffSources.Length;
                    // Bounded catchment contribution; existing hydrology and
                    // spill-height clipping still determine the water footprint.
                    double contribution=(basin.CatchmentRatio-1)*climate.puddle_runoff_influence;
                    fill=climate.puddle_volume_levels?Math.Clamp(fill+Math.Clamp(upstream,0,1)*contribution,0,1):
                        1-(1-fill)*Math.Pow(1-Math.Clamp(upstream,0,1),contribution);
                }
                fractions[index] = Mathf.RoundToInt((float)Math.Clamp(fill, 0, 1) * 128);
            }
            if(patch.Node.MaterialOverride is StandardMaterial3D water)
            {
                float ice=0;
                if(climate.water_follows_weather)
                {
                    using var overrides=state.TryGetValue("climate_overrides",out var raw)?raw.AsGodotDictionary():new Settings();
                    using var local=climate.evaluate(worldToLocal*(pose*basins[0].Floor),timestamp.AsDouble(),double.NaN,overrides);
                    ice=EnvironmentWaterWeather.Ice(climate,local["temperature"].AsDouble());
                }
                water.AlbedoColor=new Color(.24f,.34f,.41f,.53f).Lerp(new Color(.64f,.82f,.91f,.92f),ice);
                water.Roughness=Mathf.Lerp(.09f,.29f,ice);
            }
            double depthLimit = climate.puddle_maximum_depth / Math.Max(.001f, pose.Basis.Y.Length());
            if (patch.PreviousDepth == depthLimit && patch.PreviousVolumeMode==climate.puddle_volume_levels && patch.PreviousLevels != null &&
                fractions.SequenceEqual(patch.PreviousLevels))
            {
                patch.Node.Visible = patch.Node.Mesh != null;
                return;
            }
            patch.PreviousLevels = fractions;
            patch.PreviousDepth = depthLimit;
            patch.PreviousVolumeMode=climate.puddle_volume_levels;
            var vertices = new List<Vector3>();
            for (int index = 0; index < fractions.Length; index++)
            {
                var basin = basins[index];
                float depth = Math.Min((float)depthLimit, basin.Spill - basin.Floor.Y);
                float level=climate.puddle_volume_levels?patch.Basins.LevelForFraction(basin,depth,fractions[index]/128f):
                    basin.Floor.Y+depth*fractions[index]/128;
                patch.Basins.Append(basin,level,vertices);
            }
            SetSurface(patch.Node, vertices);
        }
    }

    private void AddRoadCandidate(string id, Node3D road, Vector3? camera)
    {
        if (Math.Abs(road.GlobalTransform.Basis.Determinant()) < 1e-8f) return;
        foreach (var child in road.GetChildren())
        {
            if (child is not MeshInstance3D { Mesh: ArrayMesh, Visible: true } visual ||
                visual.HasMeta("kiwi_physics_excluded")) continue;
            var bounds = visual.GlobalTransform * visual.GetAabb();
            var nearest = camera is { } eye ? eye.Clamp(bounds.Position, bounds.End) : bounds.Position;
            float distance = camera?.DistanceSquaredTo(nearest) ?? 0;
            float range = visual.VisibilityRangeEnd > 0 ? Math.Min(RoadRange, visual.VisibilityRangeEnd) : RoadRange;
            if (float.IsFinite(distance) && distance <= range * range) _roads.Add((distance, id, road, range));
            return;
        }
    }

    private static List<TerrainPuddleBasins.RoadPart> RoadParts(Node3D road, List<(Node3D Node, bool Curb)> details)
    {
        var parts = new List<TerrainPuddleBasins.RoadPart>();
        Collect(road, Transform3D.Identity, false);
        var inverse = road.Transform.AffineInverse();
        foreach (var (node, curb) in details) Collect(node, inverse * node.Transform, curb);
        return parts;

        void Collect(Node3D node, Transform3D pose, bool curb)
        {
            foreach (var child in node.GetChildren())
                if (child is MeshInstance3D { Mesh: ArrayMesh mesh, Visible: true } visual &&
                    !visual.HasMeta("kiwi_physics_excluded"))
                    parts.Add(new TerrainPuddleBasins.RoadPart(mesh, pose * visual.Transform, curb));
        }
    }

    private static MeshInstance3D CreateSurface(Node3D parent, string name, float distance)
    {
        var puddles = new MeshInstance3D
        {
            Name = name, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Visible = false,
            VisibilityRangeEnd = Math.Max(0, distance),
            VisibilityRangeEndMargin = Math.Max(0, distance * .15f)
        };
        puddles.SetMeta("kiwi_physics_excluded", true);
        using var material = new StandardMaterial3D
        {
            ResourceName = "Rain Puddle Water", AlbedoColor = new Color(.24f, .34f, .41f, .53f),
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = .09f,
            Metallic = .18f, MetallicSpecular = .85f
        };
        puddles.MaterialOverride = material;
        parent.AddChild(puddles);
        return puddles;
    }

    private static void SetSurface(MeshInstance3D node, List<Vector3> vertices)
    {
        if (vertices.Count == 0)
        {
            node.Hide();
            node.Mesh = null;
            return;
        }
        using var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = Enumerable.Repeat(Vector3.Up, vertices.Count).ToArray();
        using var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        node.Mesh = mesh;
        node.Show();
    }

    internal void Hide()
    {
        foreach (var patch in _patches.Values)
        {
            patch.Sample = null;
            if (GodotObject.IsInstanceValid(patch.Node)) patch.Node.Hide();
        }
    }

    internal void Clear()
    {
        foreach (var patch in _patches.Values) Remove(patch);
        _patches.Clear();
    }

    private static void Remove(Patch patch)
    {
        if (!GodotObject.IsInstanceValid(patch.Node) || patch.Node.IsQueuedForDeletion()) return;
        if (patch.Node.IsInsideTree() && patch.Node.GetParent() is { } parent && !parent.IsQueuedForDeletion())
            parent.RemoveChild(patch.Node);
        patch.Node.QueueFree();
    }
}
