using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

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
        if (!FootageCameraCalibration.Valid(lens) || !FootageCameraCalibration.ValidCamera(camera) ||
            !basePoint.IsFinite() || !shadowPoint.IsFinite() ||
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

    // A directional light is only identifiable as a shared estimate when
    // independent, calibrated observations agree. This is not photometric
    // reconstruction or a claim that lighting stays constant across a shot.
    internal static Vector3? ConsensusShadowDirection(IReadOnlyList<Vector3> observations,
        out int inliers, out double residualDegrees)
    {
        inliers = 0;
        residualDegrees = double.NaN;
        var directions = observations.Where(d => d.IsFinite() && d.LengthSquared() > 1e-8f)
            .Take(64).Select(d => d.Normalized()).ToArray();
        if (directions.Length == 0) return null;
        float threshold = MathF.Cos(Mathf.DegToRad(8f));
        int best = -1;
        double bestScore = double.NegativeInfinity;
        for (int i = 0; i < directions.Length; i++)
        {
            int count = 0;
            double agreement = 0;
            foreach (var direction in directions)
            {
                float dot = directions[i].Dot(direction);
                if (dot < threshold) continue;
                count++;
                agreement += dot;
            }
            if (count > inliers || (count == inliers && agreement > bestScore))
            { best = i; inliers = count; bestScore = agreement; }
        }
        // Disagreeing directions may indicate changing lights, bad markers,
        // or an incorrect reference height. Do not average unrelated lights.
        if (best < 0 || inliers * 2 <= directions.Length) return null;
        Vector3 total = Vector3.Zero;
        foreach (var direction in directions)
            if (directions[best].Dot(direction) >= threshold) total += direction;
        if (!total.IsFinite() || total.LengthSquared() < 1e-8f) return null;
        Vector3 result = total.Normalized();
        double squared = 0;
        foreach (var direction in directions)
        {
            if (directions[best].Dot(direction) < threshold) continue;
            double angle = Math.Acos(Math.Clamp(result.Dot(direction), -1f, 1f)) * 180 / Math.PI;
            squared += angle * angle;
        }
        residualDegrees = Math.Sqrt(squared / inliers);
        return result;
    }

    private readonly record struct ShadowObservation(Transform3D Camera, Vector2 Base, Vector2 Tip);

    private static ShadowObservation[] NearbyShadowObservations(MotionTrackingDocument project,
        Godot.Collections.Dictionary baseTrack, Godot.Collections.Dictionary shadowTrack, double time, double fps)
    {
        double tolerance = .35 / fps;
        var bounds = FootageShotCuts.Bounds(project.shot_cuts, time);
        bool Eligible(Sample sample) => !sample.Lost && sample.Point.IsFinite() && double.IsFinite(sample.Time) &&
            sample.Time >= bounds.Start && sample.Time < bounds.End && Math.Abs(sample.Time - time) <= 1.5 &&
            (sample.Manual || sample.Quality >= .5f);
        var bases = ReadSamples(baseTrack).Where(Eligible).OrderBy(s => s.Time).ToArray();
        var tips = ReadSamples(shadowTrack).Where(Eligible).OrderBy(s => s.Time).ToArray();
        if (bases.Length == 0 || tips.Length == 0) return Array.Empty<ShadowObservation>();
        var result = new List<ShadowObservation>(Math.Min(64, bases.Length));
        int stride = Math.Max(1, (bases.Length + 63) / 64), next = 0;
        for (int index = 0; index < bases.Length && result.Count < 64; index += stride)
        {
            var sample = bases[index];
            while (next + 1 < tips.Length &&
                Math.Abs(tips[next + 1].Time - sample.Time) < Math.Abs(tips[next].Time - sample.Time)) next++;
            var tip = tips[next];
            if (Math.Abs(tip.Time - sample.Time) > tolerance) continue;
            if (CameraAt(project, sample.Time, .75 / fps) is not { } camera) continue;
            result.Add(new ShadowObservation(camera, sample.Point, tip.Point));
        }
        return result.ToArray();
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
            (Track: track, Title: track.GetValueOrDefault("title", "Point").AsString(),
                Points: ReadSamples(track).Where(sample => !sample.Lost && sample.Point.IsFinite() &&
                    Math.Abs(sample.Time - time) <= tolerance).OrderBy(sample => Math.Abs(sample.Time - time)).ToArray()))
            .Where(item => item.Points.Length > 0).Select(item => (item.Track, item.Title, item.Points[0].Point)).ToArray();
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
        var combine = new CheckButton { Name = "LightCombineFrames", Text = "Combine nearby tracked frames",
            TooltipText = "Optional constant-light assumption: use reliable same-shot samples within ±1.5 seconds, reject inconsistent directions. Disable for changing lighting." };
        form.AddChild(combine);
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
        // Estimate color and relative strength from user-authored patches of
        // the same neutral matte receiver, not from arbitrary objects.
        var litTrack = new OptionButton { FitToLongestItem = false };
        var shadedTrack = new OptionButton { FitToLongestItem = false };
        foreach (var observation in observations)
        {
            litTrack.AddItem(observation.Title);
            shadedTrack.AddItem(observation.Title);
        }
        litTrack.Select(0); shadedTrack.Select(1);
        var radius = new SpinBox { MinValue = 2, MaxValue = 32, Step = 1, Value = 6, Suffix = " px" };
        var ambientReference = new SpinBox { MinValue = .001, MaxValue = 16, Step = .01, Value = .25 };
        var estimate = new Button { Text = "Estimate tint and relative energy from plate" };
        var estimateStatus = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Text = "Choose tracked patches on the same neutral matte surface (lit and shadowed). Relative energy uses your ambient reference; absolute intensity cannot be recovered." };
        Setting(form, "Lit patch center", litTrack);
        Setting(form, "Shadow patch center", shadedTrack);
        Setting(form, "Sample radius (preview)", radius);
        Setting(form, "Scene ambient reference", ambientReference);
        form.AddChild(estimate);
        form.AddChild(estimateStatus);
        CancellationTokenSource? estimateWork = null;
        void StopEstimate() { estimateWork?.Cancel(); }
        dialog.TreeExiting += StopEstimate;
        estimate.Pressed += async () =>
        {
            if (estimateWork != null || document != project || litTrack.Selected == shadedTrack.Selected)
            { estimateStatus.Text = "Choose two distinct patch centers."; return; }
            var lit = observations[litTrack.Selected].Point;
            var shaded = observations[shadedTrack.Selected].Point;
            var size = DecodeDimensions();
            // Preserve source aspect while bounding the image used for lighting.
            double scale = Math.Min(1, 640.0 / Math.Max(size.X, size.Y));
            size = new Vector2I(Math.Max(1, (int)Math.Round(size.X * scale)), Math.Max(1, (int)Math.Round(size.Y * scale)));
            int patchRadius = (int)radius.Value;
            double ambient = ambientReference.Value;
            string path = ProjectSettings.GlobalizePath(project.footage);
            string probe = ActorVideo.executable("ffprobe"), decoder = ActorVideo.executable("ffmpeg");
            using var request = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            estimateWork = request; estimate.Disabled = true;
            estimateStatus.Text = "Decoding and measuring the original presentation frame…";
            try
            {
                var match = await Task.Run(async () =>
                {
                    var index = await CompositeFootageDecoder.ReadIndex(probe, path, request.Token).ConfigureAwait(false);
                    byte[] image = await CompositeFootageDecoder.Decode(decoder, path, index.At(time), size.X, size.Y,
                        request.Token, index.Color).ConfigureAwait(false);
                    return FootageLightPhotometry.Estimate(image, size, index.Color.LinearDecode, lit, shaded, patchRadius, ambient);
                }, request.Token);
                if (!GodotObject.IsInstanceValid(dialog) || dialog.IsQueuedForDeletion() || document != project) return;
                if (match == null)
                {
                    estimateStatus.Text = "No reliable photometric difference. Avoid saturated, textured, overlapping or very dark patches.";
                    return;
                }
                tint.Color = match.Value.Tint;
                energy.Value = Math.Clamp(match.Value.Energy, energy.MinValue, energy.MaxValue);
                estimateStatus.Text = $"Direct / ambient luminance ≈ {match.Value.Contrast:F2} · relative scene energy {match.Value.Energy:F2}. Review tint and exposure manually.";
            }
            catch (Exception error)
            {
                if (GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion())
                    estimateStatus.Text = error is OperationCanceledException ? "Plate sample canceled or timed out." : error.Message;
            }
            finally
            {
                if (estimateWork == request) estimateWork = null;
                if (GodotObject.IsInstanceValid(estimate)) estimate.Disabled = false;
            }
        };
        var summary = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        form.AddChild(summary);
        var lens = Lens(project);
        Vector3? solution = null;
        ShadowObservation[] nearby = Array.Empty<ShadowObservation>();
        void RefreshObservations()
        {
            nearby = combine.ButtonPressed && baseTrack.Selected != shadowTrack.Selected
                ? NearbyShadowObservations(project, observations[baseTrack.Selected].Track,
                    observations[shadowTrack.Selected].Track, time, FrameRate())
                : Array.Empty<ShadowObservation>();
            Update();
        }
        void Update()
        {
            var normal = new Vector3((float)normalX.Value, (float)normalY.Value, (float)normalZ.Value);
            var axis = objectAxis.Selected == 1 ? Vector3.Up : normal;
            solution = baseTrack.Selected == shadowTrack.Selected ? null :
                LightFromShadow(lens, camera, observations[baseTrack.Selected].Point, observations[shadowTrack.Selected].Point,
                    ground.Value, height.Value, normal, axis);
            int accepted = 0, total = 0;
            double residual = double.NaN;
            if (combine.ButtonPressed && baseTrack.Selected != shadowTrack.Selected)
            {
                var estimates = new List<Vector3>(nearby.Length);
                foreach (var observation in nearby)
                    if (LightFromShadow(lens, observation.Camera, observation.Base, observation.Tip,
                        ground.Value, height.Value, normal, axis) is { } estimate) estimates.Add(estimate);
                total = estimates.Count;
                // At least two independent samples are necessary in this mode.
                solution = total >= 2 ? ConsensusShadowDirection(estimates, out accepted, out residual) : null;
            }
            dialog.GetOkButton().Disabled = solution == null;
            summary.Text = solution is { } direction
                ? $"Surface-constrained direction · {Mathf.RadToDeg(Mathf.Asin(Math.Clamp(direction.Y, -1f, 1f))):F1}° elevation" +
                    (combine.ButtonPressed ? $"\nSame-shot consensus: {accepted}/{total} directions · {residual:F1}° RMS spread." : "")
                : combine.ButtonPressed
                    ? $"No consistent multi-frame solution ({total} usable observations). Check marker quality, geometry or changing light, or disable combining."
                    : "Choose distinct markers whose rays meet the surface, and an object direction above it.";
        }
        baseTrack.ItemSelected += _ => RefreshObservations();
        shadowTrack.ItemSelected += _ => RefreshObservations();
        combine.Toggled += _ => RefreshObservations();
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
        dialog.CloseRequested += dialog.QueueFree;
        Update();
        dialog.PopupCentered();
    }

    private void MatchLightFromSphere(bool visibleSource = false)
    {
        var project = document;
        double time = project.cursor;
        if (CameraAt(project, time, .75 / FrameRate()) is not { } camera)
        {
            _status.Text = "Move to a frame with a calibrated camera to place the estimated light.";
            return;
        }
        var lens = Lens(project);
        _playing = false;
        _play.Text = "Play";
        var dialog = new ConfirmationDialog { Name = "FootageSphereLightMatch", Title = visibleSource ? "Estimate Light from Footage" : "Match Light from a Matte Sphere",
            OkButtonText = "Add scene light" };
        AddChild(dialog);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(390, 0) };
        dialog.AddChild(form);
        var help = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Text = visibleSource
                ? "Looks for a single compact bright region that could be a distant light source. Check that the region is an actual emitter before adding the estimate."
                : "Use a neutral matte sphere in the current frame. Enter its center from the top left and its radius as a percentage of frame width. Choose a small sphere with a visible outline and minimal glare." };
        form.AddChild(help);
        var x = new SpinBox { MinValue = 0, MaxValue = 100, Step = .1, Value = 50, Suffix = "%" };
        var y = new SpinBox { MinValue = 0, MaxValue = 100, Step = .1, Value = 50, Suffix = "%" };
        var radius = new SpinBox { MinValue = .1, MaxValue = 50, Step = .1, Value = 10, Suffix = "%" };
        var ambient = new SpinBox { MinValue = .001, MaxValue = 16, Step = .01, Value = .25 };
        var tint = new ColorPickerButton { Color = Colors.White };
        var energy = new SpinBox { MinValue = 0, MaxValue = 16, Step = .01, Value = 1 };
        Setting(form, "Center X", x);
        Setting(form, "Center Y", y);
        Setting(form, "Radius", radius);
        if (visibleSource)
        {
            x.GetParent<Control>().Hide();
            y.GetParent<Control>().Hide();
            radius.GetParent<Control>().Hide();
        }
        Setting(form, "Scene ambient reference", ambient);
        var estimate = new Button { Text = "Estimate from current frame" };
        form.AddChild(estimate);
        var summary = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        form.AddChild(summary);
        Setting(form, "Light tint", tint);
        Setting(form, "Light energy", energy);

        Vector3? direction = null;
        CancellationTokenSource? pending = null;
        void Invalidate()
        {
            pending?.Cancel();
            direction = null;
            dialog.GetOkButton().Disabled = true;
            summary.Text = "";
        }

        x.ValueChanged += _ => Invalidate();
        y.ValueChanged += _ => Invalidate();
        radius.ValueChanged += _ => Invalidate();
        ambient.ValueChanged += _ => Invalidate();
        dialog.TreeExiting += () => pending?.Cancel();
        dialog.GetOkButton().Disabled = true;
        estimate.Pressed += async () =>
        {
            if (pending != null || document != project) return;
            Invalidate();
            var uv = new Vector2((float)x.Value / 100, (float)y.Value / 100);
            float fraction = (float)radius.Value / 100;
            double reference = ambient.Value;
            var size = DecodeDimensions();
            double scale = Math.Min(1, 640.0 / Math.Max(1, Math.Max(size.X, size.Y)));
            size = new Vector2I(Math.Max(1, (int)Math.Round(size.X * scale)),
                Math.Max(1, (int)Math.Round(size.Y * scale)));
            string path = ProjectSettings.GlobalizePath(project.footage);
            string probe = ActorVideo.executable("ffprobe"), decoder = ActorVideo.executable("ffmpeg");
            using var request = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            pending = request;
            estimate.Disabled = true;
            summary.Text = "Measuring the presentation frame…";
            try
            {
                var match = await Task.Run(async () =>
                {
                    var index = await CompositeFootageDecoder.ReadIndex(probe, path, request.Token).ConfigureAwait(false);
                    var pixels = await CompositeFootageDecoder.Decode(decoder, path, index.At(time), size.X, size.Y,
                        request.Token, index.Color).ConfigureAwait(false);
                    var sphere = visibleSource ? null : FootageSphereLighting.Estimate(pixels, size,
                        index.Color.LinearDecode, uv * new Vector2(size.X, size.Y), fraction * size.X, reference);
                    var source = visibleSource ? FootageVisibleLighting.Estimate(pixels, size,
                        index.Color.LinearDecode, reference) : null;
                    return (Sphere: sphere, Source: source);
                }, request.Token);
                if (!DialogOpen() || request.IsCancellationRequested || document != project) return;
                if (match.Sphere == null && match.Source == null)
                {
                    summary.Text = visibleSource ? "No single compact bright emitter candidate was found."
                        : "No reliable single-light fit. Check the sphere outline, glare, exposure and size.";
                    return;
                }
                var sourceUv = match.Source?.Source ?? uv;
                var ray = FootageCameraCalibration.WorldRay(lens, Transform3D.Identity, sourceUv);
                if (!ray.IsFinite() || ray.IsZeroApprox())
                {
                    summary.Text = "The camera lens could not map the sphere center.";
                    return;
                }
                if (match.Sphere is { } sphere)
                {
                    var rotation = new Basis(new Quaternion(Vector3.Back, -ray.Normalized()));
                    direction = (camera.Basis * (rotation * sphere.CameraDirection)).Normalized();
                    tint.Color = sphere.Tint;
                    energy.Value = Math.Clamp(sphere.Energy, energy.MinValue, energy.MaxValue);
                    summary.Text = $"Sphere fit error {sphere.RelativeError:P0}";
                }
                else if (match.Source is { } source)
                {
                    direction = (camera.Basis * ray).Normalized();
                    tint.Color = source.Tint;
                    energy.Value = source.Energy;
                    summary.Text = $"Image-based estimate · bright region at {source.Source.X:P0}, {source.Source.Y:P0}";
                }
                if (direction == null) return;
                summary.Text += " · elevation " +
                    $"{Mathf.RadToDeg(Mathf.Asin(Math.Clamp(direction.Value.Y, -1f, 1f))):F1}°. " +
                    "Review tint and relative energy in the scene.";
                dialog.GetOkButton().Disabled = false;
            }
            catch (Exception error)
            {
                if (DialogOpen())
                    summary.Text = error is OperationCanceledException ? "Plate measurement canceled or timed out." : error.Message;
            }
            finally
            {
                pending = null;
                if (DialogOpen()) estimate.Disabled = false;
            }
        };
        dialog.Confirmed += () =>
        {
            if (document == project && direction is { } light)
                EmitSignal(SignalName.use_light_in_scene, project, light, tint.Color, energy.Value);
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        dialog.PopupCentered();

        bool DialogOpen() => GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion();
    }
}
