using Godot;
using System;

[GlobalClass]
public partial class KiwiFootageDepthMap : Resource
{
    public enum Method { Multiview, Stereo, Monocular }

    [Export] public Image? Samples { get; set; }
    [Export] public string OriginalDepthPath { get; set; } = "";
    [Export] public Godot.Collections.Dictionary Corrections { get; set; } = new();
    [Export] public Image? Provenance { get; set; }
    [Export] public Method SourceMethod { get; set; }
    [Export] public string FootagePath { get; set; } = "";
    [Export] public string SecondaryImage { get; set; } = "";
    [Export] public double SourceTime { get; set; }
    [Export] public double SecondarySourceTime { get; set; } = -1;
    [Export] public bool HasSecondaryCamera { get; set; }
    [Export] public Transform3D SecondaryCameraPose { get; set; } = Transform3D.Identity;
    [Export] public bool HasSecondaryLens { get; set; }
    [Export] public double SecondaryVerticalFov { get; set; } = 50;
    [Export] public double SecondaryLensAspect { get; set; } = 1;
    [Export] public Vector2 SecondaryPrincipal { get; set; } = Vector2.One * .5f;
    [Export] public Vector2 SecondaryRadial { get; set; }
    [Export] public Vector2 SecondaryTangential { get; set; }
    [Export] public int SecondaryProjectionModel { get; set; }
    // Independent still pairs define their own left-camera coordinate
    // system. They must not be silently treated as a registered world.
    [Export] public bool LocalPairFrame { get; set; }
    [Export] public bool PairPoseEstimated { get; set; }
    [Export] public int PairInlierCount { get; set; }
    [Export] public double PairReprojectionRms { get; set; }
    [Export] public double ValidFraction { get; set; }
    [Export] public bool HasConfidence { get; set; }
    [Export(PropertyHint.Enum, "Unspecified,Meters,Relative,Approximate")] public int DepthUnits { get; set; }
    [Export] public bool HasAlignedCamera { get; set; }
    [Export] public Transform3D CameraPose { get; set; } = Transform3D.Identity;
    [Export] public double VerticalFov { get; set; } = 50;
    [Export] public double LensAspect { get; set; } = 1;
    [Export] public Vector2 Principal { get; set; } = Vector2.One * .5f;
    [Export] public Vector2 Radial { get; set; }
    [Export] public Vector2 Tangential { get; set; }
    [Export(PropertyHint.Enum, "Rectilinear,Fisheye")] public int ProjectionModel { get; set; }
    [Export] public Vector2 ApproximateRange { get; set; }
    // A learned depth map remains an estimate even after landmark scaling.
    [Export] public int CalibrationAnchorCount { get; set; }
    [Export] public Vector2 CalibrationInverseFit { get; set; }
    [Export] public Vector2 CalibrationInverseSupport { get; set; }
    [Export] public double CalibrationRelativeRms { get; set; }
    [Export] public bool CalibrationMetricAnchors { get; set; }

    internal FootageCameraCalibration.Intrinsics Lens =>
        new(VerticalFov, LensAspect, Principal, Radial.X, Radial.Y, Tangential.X, Tangential.Y,
            (FootageCameraCalibration.ProjectionModel)ProjectionModel);

    internal FootageCameraCalibration.Intrinsics SecondaryLens => new(SecondaryVerticalFov, SecondaryLensAspect,
        SecondaryPrincipal, SecondaryRadial.X, SecondaryRadial.Y, SecondaryTangential.X, SecondaryTangential.Y,
        (FootageCameraCalibration.ProjectionModel)SecondaryProjectionModel);

    // Older native still-pair assets did not store a camera or local-frame flag.
    internal bool IsLocalStereoFrame => LocalPairFrame ||
        SourceMethod == Method.Stereo && !HasAlignedCamera && SecondaryImage.Length > 0;

    internal bool IsUsable => Samples is { } image && !image.IsEmpty() &&
        (long)image.GetWidth() * image.GetHeight() <= 32_000_000 &&
        (HasConfidence ? image.GetFormat() == Image.Format.Rgbf : image.GetFormat() is Image.Format.Rf or Image.Format.Rgbf) &&
        SourceMethod is Method.Multiview or Method.Stereo or Method.Monocular &&
        double.IsFinite(SourceTime) && SourceTime >= 0 &&
        FootageCameraCalibration.Valid(Lens) &&
        (!HasAlignedCamera || FootageCameraCalibration.ValidCamera(CameraPose)) &&
        (!HasSecondaryLens || FootageCameraCalibration.Valid(SecondaryLens)) &&
        (!LocalPairFrame || SourceMethod == Method.Stereo && HasAlignedCamera && HasSecondaryCamera && HasSecondaryLens &&
            CameraPose.IsEqualApprox(Transform3D.Identity) && SecondaryCameraPose.Origin.LengthSquared() > 1e-12f &&
            (!(PairPoseEstimated || PairInlierCount > 0) || PairInlierCount >= 12 &&
                double.IsFinite(PairReprojectionRms) && PairReprojectionRms >= 0)) &&
        (!HasSecondaryCamera || HasAlignedCamera && double.IsFinite(SecondarySourceTime) && SecondarySourceTime >= 0 &&
            FootageCameraCalibration.ValidCamera(SecondaryCameraPose));

    internal static bool IsResourcePath(string path) =>
        path.GetExtension().Equals("res", StringComparison.OrdinalIgnoreCase) ||
        path.GetExtension().Equals("tres", StringComparison.OrdinalIgnoreCase);

    internal static KiwiFootageDepthMap? LoadAsset(string path, ResourceLoader.CacheMode cacheMode = ResourceLoader.CacheMode.Replace)
    {
        if (!IsResourcePath(path) || !ResourceLoader.Exists(path)) return null;
        var resource = ResourceLoader.Load(path, cacheMode: cacheMode);
        if (resource is KiwiFootageDepthMap { IsUsable: true } asset) return asset;
        if (cacheMode == ResourceLoader.CacheMode.IgnoreDeep) resource?.Dispose();
        return null;
    }

    internal Image? CopySamples() => IsUsable && Samples is { } image ? (Image)image.Duplicate() : null;
}
