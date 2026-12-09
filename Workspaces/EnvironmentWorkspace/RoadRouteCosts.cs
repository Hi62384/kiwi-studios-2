using Godot;
using System;

internal readonly record struct RoadRouteCosts(double Distance, double Slope, double Steep, double Grade,
    double Water, double CutFill, double RoadCrossings)
{
    internal static RoadRouteCosts Default => new(1, 40, 0, .12, 5, 0, 0);

    internal static RoadRouteCosts From(Resource source)
    {
        if (source is not WorldSource world) return Default;
        var settings = world.routing_costs;
        var fallback = Default;
        double Value(string name, double defaultValue, double minimum, double maximum)
        {
            double value = settings.TryGetValue(name, out var stored) ? stored.AsDouble() : defaultValue;
            return double.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : defaultValue;
        }
        return new(Value("distance", fallback.Distance, .1, 20), Value("slope", fallback.Slope, 0, 500),
            Value("steep", fallback.Steep, 0, 500), Value("grade", fallback.Grade, .01, 1),
            Value("water", fallback.Water, 1, 100), Value("cut_fill", fallback.CutFill, 0, 500),
            Value("road_crossings", fallback.RoadCrossings, 0, 5000));
    }
}
