using Godot;
using System;
using System.Collections.Generic;

internal sealed class EnvironmentPrecipitationSurfaces
{
    private const float CellSize = 2;
    private const int MaximumCachedCells = 4096;
    internal const uint CollisionMask = 1;
    private readonly Dictionary<Vector3I, float> _height = new();
    private readonly Dictionary<Vector3, bool> _exposure = new();
    private readonly HashSet<PhysicsBody3D> _obstacles = new();
    private SceneTree? _tree;
    private ulong _worldId;
    private int _obstacleSignature;
    private int _historicalSignature;
    internal EnvironmentAnimatedOcclusion? CaptureAnimated(KiwiEnvironmentRuntime runtime) => EnvironmentAnimatedOcclusion.Capture(runtime, _obstacles);
    internal void SetHistoricalMode(int signature)
    {
        if (_historicalSignature == signature) return;
        _historicalSignature = signature;
        _exposure.Clear();
        Revision++;
    }
    private Transform3D? _lastTransform;
    private int? _verticalBand;
    internal int Revision { get; private set; }

    internal void Invalidate()
    {
        _height.Clear();
        _exposure.Clear();
        Revision++;
    }

    internal void Prepare(KiwiEnvironmentRuntime runtime, Transform3D transform, Vector3 camera)
    {
        ulong worldId = runtime.GetWorld3D()?.GetInstanceId() ?? 0;
        if (_worldId != worldId)
        {
            Detach();
            if (worldId == 0) return;
            _worldId = worldId;
            _tree = runtime.GetTree();
            _tree.NodeAdded += OnNodeAdded;
            _tree.NodeRemoved += OnNodeRemoved;
            foreach (var node in _tree.Root.FindChildren("*", "PhysicsBody3D", true, false))
                OnNodeAdded(node);
        }

        // A fixed timeline time can be resampled after an actor moves. The ray
        // cache must observe the current bodies instead of relying on the clock.
        var signature = new HashCode();
        foreach (var body in _obstacles)
        {
            if (!GodotObject.IsInstanceValid(body) || !body.IsInsideTree() || (body.CollisionLayer & CollisionMask) == 0) continue;
            signature.Add(body.GetInstanceId());
            signature.Add(body.GlobalTransform);
            signature.Add(body.ProcessMode);
            signature.Add(body.DisableMode);
            signature.Add(body.CanProcess());
            foreach (var child in body.GetChildren())
            {
                if (child is CollisionShape3D shape)
                {
                    signature.Add(shape.Transform);
                    signature.Add(shape.Disabled);
                    if (shape.HasMeta("terrain_collision_triangles"))
                    {
                        signature.Add(shape.GetMeta("terrain_collision_triangles").AsInt32());
                        continue;
                    }
                    var resource = shape.Shape;
                    signature.Add(resource?.GetInstanceId() ?? 0UL);
                    switch (resource)
                    {
                        case BoxShape3D box: signature.Add(box.Size); break;
                        case SphereShape3D sphere: signature.Add(sphere.Radius); break;
                        case CapsuleShape3D capsule: signature.Add(capsule.Radius); signature.Add(capsule.Height); break;
                        case CylinderShape3D cylinder: signature.Add(cylinder.Radius); signature.Add(cylinder.Height); break;
                    }
                }
                else if (child is CollisionPolygon3D polygon)
                {
                    signature.Add(polygon.Transform); signature.Add(polygon.Disabled); signature.Add(polygon.Depth);
                    foreach (var point in polygon.Polygon) signature.Add(point);
                }
            }
        }
        int obstacles = signature.ToHashCode();
        int band = Mathf.FloorToInt(camera.Y / 64);
        if (_lastTransform == transform && _verticalBand == band && _obstacleSignature == obstacles &&
            _height.Count < MaximumCachedCells) return;
        _lastTransform = transform;
        _verticalBand = band;
        _obstacleSignature = obstacles;
        Invalidate();
    }

    private void OnNodeAdded(Node node)
    {
        if (node is PhysicsBody3D body && body.IsInsideTree() &&
            body.GetWorld3D()?.GetInstanceId() == _worldId && _obstacles.Add(body))
            Invalidate();
    }

    private void OnNodeRemoved(Node node)
    {
        if (node is PhysicsBody3D body && _obstacles.Remove(body)) Invalidate();
    }

    internal void Detach()
    {
        if (_tree == null) return;
        if (GodotObject.IsInstanceValid(_tree))
        {
            _tree.NodeAdded -= OnNodeAdded;
            _tree.NodeRemoved -= OnNodeRemoved;
        }
        _tree = null;
        _worldId = 0;
        _obstacles.Clear();
        Invalidate();
    }

    internal bool IsCovered(Vector3 position, PhysicsDirectSpaceState3D space, PhysicsRayQueryParameters3D query)
    {
        if (!position.IsFinite()) return false;
        if (_exposure.TryGetValue(position, out bool covered)) return covered;
        query.From = position + Vector3.Up * 4096;
        query.To = position;
        using var collision = space.IntersectRay(query);
        covered = collision.Count > 0;
        if (_exposure.Count < MaximumCachedCells) _exposure.Add(position, covered);
        return covered;
    }

    internal float HeightAt(Vector3 position, PhysicsDirectSpaceState3D space, PhysicsRayQueryParameters3D query)
    {
        if (!position.IsFinite()) return float.NegativeInfinity;
        var cell = new Vector3I(Mathf.FloorToInt(position.X / CellSize), Mathf.FloorToInt(position.Y / 64), Mathf.FloorToInt(position.Z / CellSize));
        if (!_height.TryGetValue(cell, out float height))
        {
            float x = (cell.X + .5f) * CellSize, z = (cell.Z + .5f) * CellSize;
            float elevation = cell.Y * 64;
            query.From = new Vector3(x, elevation + 4096, z);
            query.To = new Vector3(x, elevation - 32, z);
            using var collision = space.IntersectRay(query);
            height = collision.TryGetValue("position", out var surface) ? surface.AsVector3().Y : float.NegativeInfinity;
            if (_height.Count < MaximumCachedCells) _height.Add(cell, height);
        }
        return height;
    }
}
