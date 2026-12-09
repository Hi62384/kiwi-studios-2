using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class MotionObjectTrack : Resource
{
    [Export] public string id { get; set; } = Guid.NewGuid().ToString("N");
    [Export] public string title { get; set; } = "Object";
    [Export] public Rect2 region { get; set; }
    [Export] public double reference_time { get; set; }
    [Export] public int model { get; set; } = (int)FootageObjectMotion.Model.Similarity;
    [Export] public Godot.Collections.Array<Settings> samples { get; set; } = new();
    [Export] public string smoothing_source_id { get; set; } = "";
    [Export] public int smoothing_radius { get; set; } = 1;
    [Export] public double smoothing_strength { get; set; } = .35;
    [Export] public double smoothing_limit { get; set; } = .05;
    [Export] public double smoothing_min_confidence { get; set; } = .2;

    internal MotionObjectTrack Snapshot() => new()
    {
        ResourceName = ResourceName, ResourceLocalToScene = ResourceLocalToScene,
        id = id, title = title, region = region, reference_time = reference_time, model = model,
        samples = samples.Duplicate(true), smoothing_source_id = smoothing_source_id, smoothing_radius = smoothing_radius,
        smoothing_strength = smoothing_strength, smoothing_limit = smoothing_limit, smoothing_min_confidence = smoothing_min_confidence
    };

    internal long Fingerprint()
    {
        using var fields = new Godot.Collections.Array { id, title, region, reference_time, model, samples,
            smoothing_source_id, smoothing_radius, smoothing_strength, smoothing_limit, smoothing_min_confidence };
        return (long)GD.Hash(fields);
    }
}
