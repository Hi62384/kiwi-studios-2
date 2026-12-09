using Godot;
using System;

[GlobalClass]
public partial class KiwiCameraCalibrationPreset : Resource
{
    [Export] public double VerticalFov { get; set; } = 50;
    [Export] public double LensAspect { get; set; } = 16.0 / 9;
    [Export] public Vector2 Principal { get; set; } = Vector2.One / 2;
    [Export] public Vector2 Radial { get; set; }
    [Export] public Vector2 Tangential { get; set; }
    [Export(PropertyHint.Enum, "Rectilinear,Fisheye")] public int ProjectionModel { get; set; }
    [Export] public Vector2I FrameSize { get; set; }

    internal FootageCameraCalibration.Intrinsics Lens =>
        new(VerticalFov, LensAspect, Principal, Radial.X, Radial.Y, Tangential.X, Tangential.Y,
            (FootageCameraCalibration.ProjectionModel)ProjectionModel);

    internal bool IsValid() => FootageCameraCalibration.Valid(Lens) &&
        Principal.IsFinite() && Principal.X is >= 0 and <= 1 && Principal.Y is >= 0 and <= 1 &&
        Radial.IsFinite() && Math.Abs(Radial.X) <= 1 && Math.Abs(Radial.Y) <= 1 &&
        Tangential.IsFinite() && Math.Abs(Tangential.X) <= .150001 && Math.Abs(Tangential.Y) <= .150001;
}
