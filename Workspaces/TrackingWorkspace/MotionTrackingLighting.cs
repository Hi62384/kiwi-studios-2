using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class MotionTrackingWorkspace
{
    [Signal]
    public delegate void use_light_in_sceneEventHandler(Resource document, Vector3 towardLight, Color tint, double energy);
    internal double MatchedShadowSoftness { get; private set; } = 1;
    internal double MatchedAngularSize { get; private set; } = .5;

    internal static Vector3? LightFromShadow(FootageCameraCalibration.Intrinsics lens, Transform3D camera,
        Vector2 basePoint, Vector2 shadowPoint, double ground, double height) =>
        LightFromShadow(lens, camera, basePoint, shadowPoint, ground, height, Vector3.Up);

    internal static Vector3? LightFromShadow(FootageCameraCalibration.Intrinsics lens, Transform3D camera,
        Vector2 basePoint, Vector2 shadowPoint, double ground, double height, Vector3 surfaceNormal) =>
        LightFromShadow(lens, camera, basePoint, shadowPoint, ground, height, surfaceNormal, surfaceNormal);

    internal static Vector3? LightFromShadow(FootageCameraCalibration.Intrinsics lens, Transform3D camera,
        Vector2 basePoint, Vector2 shadowPoint, double ground, double height, Vector3 surfaceNormal, Vector3 objectDirection)
    {
        if (!camera.IsFinite() || !basePoint.IsFinite() || !shadowPoint.IsFinite() ||
            !double.IsFinite(ground) || !double.IsFinite(height) || height <= 0 ||
            !surfaceNormal.IsFinite() || surfaceNormal.LengthSquared() < 1e-10f ||
            !objectDirection.IsFinite() || objectDirection.LengthSquared() < 1e-10f) return null;
        surfaceNormal = surfaceNormal.Normalized();
        objectDirection = objectDirection.Normalized();
        // The top must lie above the receiving plane for the shadow geometry
        // to represent a physical light direction.
        if (objectDirection.Dot(surfaceNormal) <= .0001f) return null;
        var from = Intersect(basePoint);
        var to = Intersect(shadowPoint);
        if (from == null || to == null) return null;
        var direction = from.Value + objectDirection * (float)height - to.Value;
        return direction.IsFinite() && !direction.IsZeroApprox() ? direction.Normalized() : null;

        Vector3? Intersect(Vector2 point)
        {
            if (point.X is < 0 or > 1 || point.Y is < 0 or > 1) return null;
            var ray = FootageCameraCalibration.WorldRay(lens, camera, point);
            double denominator = ray.Dot(surfaceNormal);
            if (!ray.IsFinite() || Math.Abs(denominator) <= .0001f) return null;
            double distance = (ground - camera.Origin.Dot(surfaceNormal)) / denominator;
            return distance > .0001 && distance < 1e7 ? camera.Origin + ray * (float)distance : null;
        }
    }

    private void MatchDirectionalLight()
    {
        var project = document;
        double time = project.cursor;
        double tolerance = .75 / FrameRate();
        if (CameraAt(project, time, tolerance) is not { } camera)
        {
            _status.Text = "Move to a frame with a calibrated camera.";
            return;
        }
        var observations = project.tracks.Select(track =>
            (Title: track.GetValueOrDefault("title", "Point").AsString(),
                Points: ReadSamples(track).Where(sample => !sample.Lost && sample.Point.IsFinite() &&
                    Math.Abs(sample.Time - time) <= tolerance).OrderBy(sample => Math.Abs(sample.Time - time)).ToArray()))
            .Where(item => item.Points.Length > 0).Select(item => (item.Title, item.Points[0].Point)).ToArray();
        if (observations.Length < 2)
        {
            _status.Text = "Track the base of a vertical object and the tip of its shadow at this frame.";
            return;
        }
        _playing = false;
        _play.Text = "Play";
        var dialog = new ConfirmationDialog { Name = "ShadowLightMatch", Title = "Match Light to Shadow", OkButtonText = "Add scene light" };
        AddChild(dialog);
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(385, 420),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        dialog.AddChild(scroll);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(345, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scroll.AddChild(form);
        var baseTrack = new OptionButton { Name = "LightBaseTrack", FitToLongestItem = false };
        var shadowTrack = new OptionButton { Name = "LightShadowTrack", FitToLongestItem = false };
        foreach (var observation in observations)
        {
            baseTrack.AddItem(observation.Title);
            shadowTrack.AddItem(observation.Title);
        }
        baseTrack.Select(0);
        shadowTrack.Select(1);
        Setting(form, "Object base", baseTrack);
        Setting(form, "Shadow tip", shadowTrack);
        var ground = new SpinBox { Name = "LightGroundY", MinValue = -100000, MaxValue = 100000, Step = .01, Value = 0,
            TooltipText = "Signed distance from the world origin along the surface normal." };
        var height = new SpinBox { Name = "LightObjectHeight", MinValue = .001, MaxValue = 100000, Step = .001, Value = 1 };
        var tint = new ColorPickerButton { Name = "LightTint", Color = Colors.White };
        var energy = new SpinBox { Name = "LightEnergy", MinValue = 0, MaxValue = 16, Step = .01, Value = 1 };
        var softness = new SpinBox { Name = "LightSoftness", MinValue = 0, MaxValue = 8, Step = .05, Value = 1,
            TooltipText = "Adjust the softness of the matched light's shadows." };
        var angularSize = new SpinBox { Name = "LightAngularSize", MinValue = 0, MaxValue = 90, Step = .05, Value = .5,
            TooltipText = "Apparent angular size of the light, in degrees." };
        Setting(form, "Surface offset", ground);
        Setting(form, "Object height", height);
        var normalX = new SpinBox { Name = "LightSurfaceNormalX", MinValue = -1, MaxValue = 1, Step = .01, Value = 0 };
        var normalY = new SpinBox { Name = "LightSurfaceNormalY", MinValue = -1, MaxValue = 1, Step = .01, Value = 1 };
        var normalZ = new SpinBox { Name = "LightSurfaceNormalZ", MinValue = -1, MaxValue = 1, Step = .01, Value = 0 };
        Setting(form, "Surface normal X", normalX);
        Setting(form, "Surface normal Y", normalY);
        Setting(form, "Surface normal Z", normalZ);
        var objectAxis = new OptionButton { Name = "LightObjectAxis" };
        objectAxis.AddItem("Perpendicular to surface");
        objectAxis.AddItem("World up");
        Setting(form, "Object direction", objectAxis);
        Setting(form, "Light tint", tint);
        Setting(form, "Light energy", energy);
        Setting(form, "Shadow softness", softness);
        Setting(form, "Light size (degrees)", angularSize);
        var summary = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        form.AddChild(summary);
        var lens = Lens(project);
        Vector3? solution = null;
        void Update()
        {
            var normal = new Vector3((float)normalX.Value, (float)normalY.Value, (float)normalZ.Value);
            var axis = objectAxis.Selected == 1 ? Vector3.Up : normal;
            solution = baseTrack.Selected == shadowTrack.Selected ? null :
                LightFromShadow(lens, camera, observations[baseTrack.Selected].Point, observations[shadowTrack.Selected].Point,
                    ground.Value, height.Value, normal, axis);
            dialog.GetOkButton().Disabled = solution == null;
            summary.Text = solution is { } direction
                ? $"Surface-constrained direction · {Mathf.RadToDeg(Mathf.Asin(Math.Clamp(direction.Y, -1f, 1f))):F1}° elevation"
                : "Choose distinct markers whose rays meet the surface, and an object direction above it.";
        }
        baseTrack.ItemSelected += _ => Update();
        shadowTrack.ItemSelected += _ => Update();
        ground.ValueChanged += _ => Update();
        height.ValueChanged += _ => Update();
        normalX.ValueChanged += _ => Update();
        normalY.ValueChanged += _ => Update();
        normalZ.ValueChanged += _ => Update();
        objectAxis.ItemSelected += _ => Update();
        dialog.Confirmed += () =>
        {
            if (project == document && solution is { } direction)
            {
                MatchedShadowSoftness = softness.Value;
                MatchedAngularSize = angularSize.Value;
                try { EmitSignal(SignalName.use_light_in_scene, project, direction, tint.Color, energy.Value); }
                finally { MatchedShadowSoftness = 1; MatchedAngularSize = .5; }
            }
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        Update();
        dialog.PopupCentered();
    }
}
