using Godot;
using System;
using System.Collections.Generic;

public partial class RoadCostGraph : AStar3D
{
    public double slope_weight {get;set;}=40;
    internal double DistanceWeight { get; init; } = 1;
    internal double SteepWeight { get; init; }
    internal double GradeThreshold { get; init; } = .12;
    private readonly Dictionary<(long, long), float> _construction = new();
    internal void AddConstructionCost(long a, long b, double cost)
    {
        if (cost > 0) _construction[a < b ? (a, b) : (b, a)] = (float)cost;
    }
    public override float _ComputeCost(long fromId,long toId)
    {
        var a = GetPointPosition(fromId);
        var b = GetPointPosition(toId);
        double horizontal = new Vector2(a.X, a.Z).DistanceTo(new Vector2(b.X, b.Z));
        double grade = Math.Abs(a.Y - b.Y) / Math.Max(.01, horizontal);
        return (float)(horizontal * (DistanceWeight + grade * grade * slope_weight +
            Math.Max(0, grade - GradeThreshold) * SteepWeight)) +
            _construction.GetValueOrDefault(fromId < toId ? (fromId, toId) : (toId, fromId));
    }
    public override float _EstimateCost(long fromId,long toId)
    {
        var a = GetPointPosition(fromId);
        var b = GetPointPosition(toId);
        return (float)(new Vector2(a.X, a.Z).DistanceTo(new Vector2(b.X, b.Z)) * DistanceWeight);
    }
}
