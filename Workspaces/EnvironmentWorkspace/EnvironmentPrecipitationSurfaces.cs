using Godot;
using System;
using System.Collections.Generic;

internal sealed class EnvironmentPrecipitationSurfaces
{
    private const float CellSize = 2;
    private const int MaximumCachedCells = 4096;
    internal const uint CollisionMask = 1;
    private readonly Dictionary<Vector2I, float> _height = new();
    private readonly HashSet<PhysicsBody3D> _obstacles = new();
    private SceneTree? _tree;
    private ulong _worldId;
    private int _obstacleSignature;
    private Transform3D? _lastTransform;
    private int? _verticalBand;
    internal int Revision { get; private set; }

    internal void Invalidate()
    {
        _height.Clear();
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
            if ((body.CollisionLayer & CollisionMask) == 0) continue;
            signature.Add(body.GetInstanceId());
            signature.Add(body.GlobalTransform);
            signature.Add(body.ProcessMode);
            signature.Add(body.DisableMode);
            signature.Add(body.CanProcess());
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
        => position.Y < HeightAt(position, space, query);

    internal float HeightAt(Vector3 position, PhysicsDirectSpaceState3D space, PhysicsRayQueryParameters3D query)
    {
        var cell = new Vector2I(Mathf.FloorToInt(position.X / CellSize), Mathf.FloorToInt(position.Z / CellSize));
        if (!_height.TryGetValue(cell, out float height))
        {
            float x = (cell.X + .5f) * CellSize, z = (cell.Y + .5f) * CellSize;
            float elevation = (_verticalBand ?? 0) * 64;
            query.From = new Vector3(x, elevation + 4096, z);
            query.To = new Vector3(x, elevation - 32, z);
            using var collision = space.IntersectRay(query);
            height = collision.TryGetValue("position", out var surface) ? surface.AsVector3().Y : float.NegativeInfinity;
            _height.Add(cell, height);
        }
        return height;
    }
}
