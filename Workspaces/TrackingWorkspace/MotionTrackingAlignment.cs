using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class MotionTrackingWorkspace
{
    private void DetectGroundDialog()
    {
        if (_work != null) return;
        var project = document;
        var points = project.reconstructed_points.Select(row => row["position"].AsVector3())
            .Where(point => point.IsFinite()).ToArray();
        if (points.Length < 4 || project.camera_samples.Count == 0)
        {
            _status.Text = "Reconstruct at least four points on the ground first.";
            return;
        }
        var origin = points.Aggregate(Vector3.Zero, (sum, point) => sum + point) / points.Length;
        var distances = points.Select(point => point.DistanceTo(origin)).OrderBy(distance => distance).ToArray();
        var dialog = new ConfirmationDialog { Name = "DetectGroundPlane", Title = "Detect ground plane", OkButtonText = "Align ground" };
        AddChild(dialog);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(360, 0) };
        dialog.AddChild(form);
        var tolerance = new SpinBox { Name = "PlaneTolerance", MinValue = .000001, MaxValue = 10000, Step = .000001,
            Value = Math.Clamp(distances[points.Length / 2] * .015, .000001, 10000), Suffix = " units" };
        var tilt = new SpinBox { MinValue = 1, MaxValue = 89, Step = 1, Value = 45, Suffix = "°" };
        Setting(form, "Maximum point distance", tolerance);
        Setting(form, "Maximum tilt from current up", tilt);
        var status = new Label { Name = "GroundFitStatus", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        form.AddChild(status);
        var detect = new Button { Text = "Check fit" };
        form.AddChild(detect);
        FootageGroundPlane.Plane? fit = null;
        long sourceSignature = ReconstructionSource(project);
        void ClearFit()
        {
            fit = null;
            dialog.GetOkButton().Disabled = true;
            status.Text = "Check the fit before applying it.";
        }
        void Preview()
        {
            fit = FootageGroundPlane.Find(points, (float)tolerance.Value, (float)tilt.Value);
            dialog.GetOkButton().Disabled = fit == null;
            status.Text = fit is { } plane
                ? $"Fits {plane.Inliers} of {points.Length} points · RMS {plane.Rms:G3} units"
                : "No ground plane fits these limits. Choose three ground points manually or adjust the limits.";
        }
        tolerance.ValueChanged += _ => ClearFit();
        tilt.ValueChanged += _ => ClearFit();
        detect.Pressed += Preview;
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            if (document == project && _work == null && ReconstructionSource(project) == sourceSignature && fit is { } plane)
            {
                Vector3 right = (Vector3.Right - plane.Normal * plane.Normal.X).Normalized();
                var rotation = new Basis(right, plane.Normal, right.Cross(plane.Normal)).Transposed();
                ApplyAlignment(rotation, plane.Normal * plane.Offset, Vector3.Zero, 1, $"Ground aligned · {plane.Inliers} points");
            }
            dialog.QueueFree();
        };
        Preview();
        dialog.PopupCentered();
    }

    private void AlignGroundDialog()
    {
        if (_work != null) return;
        var points = document.reconstructed_points;
        if (points.Count < 3)
        {
            _status.Text = "Reconstruct three or more points on the ground first.";
            return;
        }

        var dialog = new ConfirmationDialog { Title = "Align reconstruction to ground", OkButtonText = "Align ground" };
        AddChild(dialog);
        var form = new VBoxContainer { Name = "GroundAlignmentFields", CustomMinimumSize = new Vector2(360, 0) };
        dialog.AddChild(form);
        string[] roles = { "Origin", "Point to the right (+X)", "Point toward the front (−Z)" };
        var picks = roles.Select((role, index) =>
        {
            var picker = new OptionButton { FitToLongestItem = false, CustomMinimumSize = new Vector2(160, 0) };
            foreach (var point in points)
            {
                picker.AddItem(point.GetValueOrDefault("title", "Point").AsString());
                picker.SetItemMetadata(picker.ItemCount - 1, point["track_id"]);
            }
            picker.Select(index);
            Setting(form, role, picker);
            return picker;
        }).ToArray();
        var measure = new CheckButton { Text = "Set a known origin-to-right distance" };
        form.AddChild(measure);
        var distance = new SpinBox { MinValue = .001, MaxValue = 100000, Step = .001, Value = 1, Suffix = " m", Editable = false };
        Setting(form, "Known distance", distance);
        measure.Toggled += enabled => distance.Editable = enabled;
        var project = document;
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            var ids = picks.Select(picker => picker.GetItemMetadata(picker.Selected).AsString()).ToArray();
            if (document == project) AlignReconstruction(ids, measure.ButtonPressed ? distance.Value : null);
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }

    internal bool AlignReconstruction(string[] anchors, double? knownDistance = null)
    {
        if (_work != null || anchors.Length != 3 || anchors.Distinct().Count() != 3 || document.camera_samples.Count == 0)
            return AlignmentError("Choose three different reconstructed ground points.");

        var anchorPoints = anchors.Select(id =>
            document.reconstructed_points.FirstOrDefault(row => row["track_id"].AsString() == id)).ToArray();
        if (anchorPoints.Any(row => row == null)) return AlignmentError("One of the ground points is missing.");
        Vector3 origin = anchorPoints[0]!["position"].AsVector3();
        Vector3 delta = anchorPoints[1]!["position"].AsVector3() - origin;
        Vector3 front = anchorPoints[2]!["position"].AsVector3() - origin;
        float separation = delta.Length();
        Vector3 right = delta.Normalized();
        Vector3 normal = right.Cross(front.Normalized());
        if (!origin.IsFinite() || !delta.IsFinite() || !front.IsFinite() ||
            separation < .000001f || front.LengthSquared() < 1e-12f || normal.LengthSquared() < .0001f)
            return AlignmentError("Spread the three ground points out so they form a triangle.");

        double scale = knownDistance.HasValue ? knownDistance.Value / separation : 1;
        if (!double.IsFinite(scale) || scale is < 1e-6 or > 1e6)
            return AlignmentError("Choose a finite positive distance close to the reconstruction's scale.");
        Vector3 up = normal.Normalized();
        Basis rotation = new Basis(right, up, right.Cross(up)).Transposed();
        if (origin.IsZeroApprox() && rotation.IsEqualApprox(Basis.Identity) && Math.Abs(scale - 1) < 1e-6)
        {
            if (knownDistance.HasValue && !document.metric_scale_known)
            {
                var before = document.Snapshot();
                document.metric_scale_known = true;
                Commit(before, keepSolutions: true);
            }
            _status.Text = "The reconstruction is already aligned to this ground plane.";
            return true;
        }

        return ApplyAlignment(rotation, origin, Vector3.Zero, scale, $"Ground aligned · scale ×{scale:G4}",
            knownDistance.HasValue ? true : null);
    }

    private bool ApplyAlignment(Basis rotation, Vector3 origin, Vector3 destination, double scale, string status, bool? measuredScale = null)
    {
        Vector3 AlignPoint(Vector3 point) => rotation * (point - origin) * (float)scale + destination;
        Transform3D AlignPose(Transform3D pose) => new(rotation * pose.Basis, AlignPoint(pose.Origin));
        var points = document.reconstructed_points.Select(row => AlignPoint(row["position"].AsVector3())).ToArray();
        var cameras = document.camera_samples.Select(row => AlignPose(row["pose"].AsTransform3D())).ToArray();
        var originalPoints = document.camera_original_points.Select(row => AlignPoint(row["position"].AsVector3())).ToArray();
        var originalCameras = document.camera_original_samples.Select(row => AlignPose(row["pose"].AsTransform3D())).ToArray();
        Transform3D plane = AlignPose(document.calibration_plane);
        Vector2 size = document.calibration_size * (float)scale;
        if (points.Any(point => !point.IsFinite()) || cameras.Any(pose => !pose.IsFinite()) ||
            originalPoints.Any(point => !point.IsFinite()) || originalCameras.Any(pose => !pose.IsFinite()) || !plane.IsFinite() || !size.IsFinite())
            return AlignmentError("The requested alignment is outside the supported coordinate range.");

        var before = document.Snapshot();
        for (int i = 0; i < points.Length; i++) document.reconstructed_points[i]["position"] = points[i];
        for (int i = 0; i < cameras.Length; i++) document.camera_samples[i]["pose"] = cameras[i];
        for (int i = 0; i < originalPoints.Length; i++) document.camera_original_points[i]["position"] = originalPoints[i];
        for (int i = 0; i < originalCameras.Length; i++) document.camera_original_samples[i]["pose"] = originalCameras[i];
        document.calibration_plane = plane;
        document.calibration_size = size;
        if (measuredScale.HasValue) document.metric_scale_known = measuredScale.Value;
        var draft = document.planar_proxy_draft;
        if (draft.Count > 0 && draft.GetValueOrDefault("footage", "").AsString() == document.footage)
        {
            var aligned = draft.Duplicate(false);
            foreach (string dimension in new[] { "gap", "thickness", "manual_depth" })
                if (aligned.TryGetValue(dimension, out var distance)) aligned[dimension] = distance.AsDouble() * scale;
            if (aligned.TryGetValue("offset", out var offset)) aligned["offset"] = offset.AsVector3() * (float)scale;
            if (aligned.TryGetValue("surface_points", out var surface) && surface.VariantType == Variant.Type.PackedVector3Array)
                aligned["surface_points"] = surface.AsVector3Array().Select(AlignPoint).ToArray();
            document.planar_proxy_draft = aligned;
        }
        Commit(before, true);
        _status.Text = status;
        return true;
    }

    private bool AlignmentError(string message)
    {
        _status.Text = message;
        return false;
    }
}
