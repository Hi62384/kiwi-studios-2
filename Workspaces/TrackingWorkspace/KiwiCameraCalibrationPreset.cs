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
    // Zero identifies older presets with unknown source pixel aspect.
    [Export] public double FramePixelAspect { get; set; }

    internal bool MatchesFrame(Vector2I orientedSize, double pixelAspect)
    {
        if (orientedSize.X <= 0 || orientedSize.Y <= 0 || !double.IsFinite(pixelAspect) || pixelAspect <= 0)
            return false;
        double rasterAspect = (double)orientedSize.X / orientedSize.Y;
        static bool Close(double a, double b) => Math.Abs(a - b) <= .01 * b;
        // Intrinsic Fx/Fy and the source raster aspect are independent.
        // Isotropic resizing preserves normalized intrinsics; cropping or
        // rotating a raster does not. New presets store oriented geometry.
        if (FrameSize.X > 0 && FrameSize.Y > 0)
        {
            double savedAspect = (double)FrameSize.X / FrameSize.Y;
            if (FramePixelAspect > 0 && double.IsFinite(FramePixelAspect))
                return Close(savedAspect, rasterAspect) && Close(FramePixelAspect, pixelAspect);
            if (Close(savedAspect, rasterAspect) && Close(pixelAspect, 1)) return true;
        }
        // Legacy presets may contain raw (unrotated) frame dimensions.
        return Close(LensAspect, rasterAspect * pixelAspect);
    }

    internal FootageCameraCalibration.Intrinsics Lens =>
        new(VerticalFov, LensAspect, Principal, Radial.X, Radial.Y, Tangential.X, Tangential.Y,
            (FootageCameraCalibration.ProjectionModel)ProjectionModel);

    internal bool IsValid() => FootageCameraCalibration.Valid(Lens) &&
        Principal.IsFinite() && Principal.X is >= 0 and <= 1 && Principal.Y is >= 0 and <= 1 &&
        Radial.IsFinite() && Math.Abs(Radial.X) <= 1 && Math.Abs(Radial.Y) <= 1 &&
        Tangential.IsFinite() && Math.Abs(Tangential.X) <= .150001 && Math.Abs(Tangential.Y) <= .150001;
}
