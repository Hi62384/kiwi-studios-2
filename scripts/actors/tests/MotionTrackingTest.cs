using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GodotArray = Godot.Collections.Array;

public partial class MotionTrackingTest : Node
{
    private int _checks, _failures;
    private const int Width = 112, Height = 84;
    private static readonly Vector2 Feature = new(50, 36);

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool value, string label)
    {
        _checks++;
        if (!value) _failures++;
        GD.Print(value ? "PASS " : "FAIL ", label);
    }

    private static FootageLumaFrame Frame(int dx, int dy, int exposure = 0, double zoom = 1, double rotation = 0,
        int otherObjectY = -1)
    {
        var pixels = new byte[Width * Height];
        double cosine = Math.Cos(rotation), sine = Math.Sin(rotation);
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                double horizontal = (x - 50 - dx) / zoom, vertical = (y - 36 - dy) / zoom;
                double u = horizontal * cosine + vertical * sine, v = -horizontal * sine + vertical * cosine;
                double first = 140 * Math.Exp(-((u + 5) * (u + 5) + (v - 4) * (v - 4)) * .045);
                double second = 103 * Math.Exp(-((u - 7) * (u - 7) + (v + 5) * (v + 5)) * .085);
                double corner = u >= -9 && u < 1 && v >= -10 && v < 1 ? 62 : 0;
                double ox = x - 93, oy = y - otherObjectY;
                double other = otherObjectY < 0 ? 0 : 145 * Math.Exp(-(ox * ox + oy * oy) * .09)
                    + (ox is > -7 and < -2 && oy is > -6 and < 4 ? 70 : 0);
                pixels[y * Width + x] = (byte)Math.Clamp((int)(18 + first + second + corner + exposure + other), 0, 255);
            }
        return new FootageLumaFrame(Width, Height, pixels);
    }

    private void CheckLightPhotometry()
    {
        var size = new Vector2I(48,24);
        var image = new byte[size.X*size.Y*8];
        var half = System.Runtime.InteropServices.MemoryMarshal.Cast<byte,Half>(image.AsSpan());
        for(int y=0;y<size.Y;y++)
        for(int x=0;x<size.X;x++)
        {
            int i=(y*size.X+x)*4;
            half[i]=(Half)(x<24?.45f:.15f);
            half[i+1]=(Half)(x<24?.30f:.15f);
            half[i+2]=(Half)(x<24?.225f:.15f);
            half[i+3]=(Half)1;
        }
        var lit=new Vector2(.25f,.5f); var shade=new Vector2(.75f,.5f);
        var match=FootageLightPhotometry.Estimate(image,size,true,lit,shade,4,.5);
        Check(match is { } light && light.Tint.R > light.Tint.G && light.Tint.G > light.Tint.B &&
            Math.Abs(light.Energy - .5*(.3*.2126+.15*.7152+.075*.0722)/.15)<.005,
            "Neutral patch photometry estimates warm tint and relative direct-light energy in linear space");
        Check(FootageLightPhotometry.Estimate(image,size,true,shade,lit,4,.5)==null &&
            FootageLightPhotometry.Estimate(image,size,true,lit,lit,4,.5)==null,
            "Photometry rejects reversed and overlapping patch measurements");
        for(int y=8;y<17;y++)
        for(int x=8;x<17;x++) half[(y*size.X+x)*4]=(Half)1;
        Check(FootageLightPhotometry.Estimate(image,size,true,lit,shade,4,.5)==null,
            "Clipped plate samples do not produce false light estimates");
    }
    private void CheckVisibleLighting()
    {
        var size = new Vector2I(96, 80);
        var bytes = new byte[size.X * size.Y * 4];
        void Paint(int x, int y, byte r, byte g, byte b)
        {
            int i = (y * size.X + x) * 4;
            bytes[i] = r;
            bytes[i + 1] = g;
            bytes[i + 2] = b;
            bytes[i + 3] = 255;
        }
        void Source(int x0)
        {
            for (int y = 18; y < 26; y++)
            for (int x = x0; x < x0 + 8; x++) Paint(x, y, 238, 206, 147);
        }
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++) Paint(x, y, 80, 80, 80);
        Check(FootageVisibleLighting.Estimate(bytes, size, false, .25) == null,
            "Visible-source estimation rejects a uniformly lit frame");
        Source(20);
        var estimate = FootageVisibleLighting.Estimate(bytes, size, false, .25);
        Check(estimate is { } result && result.Source.DistanceTo(new Vector2(24f / 96, 22f / 80)) < .015f &&
            result.Tint.R > result.Tint.G && result.Tint.G > result.Tint.B && result.Energy > .25,
            "Image-only estimation locates a warm visible source without a sphere");
        Source(65);
        Check(FootageVisibleLighting.Estimate(bytes, size, false, .25) == null,
            "Separate bright sources do not produce a fictitious midpoint light");
    }
    private void CheckSphereLighting()
    {
        var size = new Vector2I(96, 80);
        var center = new Vector2(47.4f, 38.8f);
        const float radius = 30;
        var expected = new Vector3(.62f, .45f, .65f).Normalized();
        var strength = new Vector3(.42f, .28f, .13f);
        const float floor = .12f;
        var image = new byte[size.X * size.Y * 4];
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            Vector2 q = (new Vector2(x + .5f, y + .5f) - center) / radius;
            var normal = new Vector3(q.X, -q.Y, MathF.Sqrt(Math.Max(0, 1 - q.LengthSquared())));
            var rgb = Vector3.One * floor + strength * Math.Max(0, normal.Dot(expected));
            var srgb = new Color(rgb.X, rgb.Y, rgb.Z).LinearToSrgb();
            int offset = (y * size.X + x) * 4;
            image[offset] = (byte)MathF.Round(srgb.R * 255);
            image[offset + 1] = (byte)MathF.Round(srgb.G * 255);
            image[offset + 2] = (byte)MathF.Round(srgb.B * 255);
            image[offset + 3] = 255;
        }

        var estimate = FootageSphereLighting.Estimate(image, size, false, center, radius, .25);
        double expectedEnergy = .25 * strength.Dot(new Vector3(.2126f, .7152f, .0722f)) / floor;
        Check(estimate is { } match && match.CameraDirection.DistanceTo(expected) < .04f &&
            Math.Abs(match.Energy - expectedEnergy) < .06 &&
            match.Tint.R > match.Tint.G && match.Tint.G > match.Tint.B && match.RelativeError < .06,
            "Matte sphere plate pixels recover image-only direction, warm tint and relative energy");
        Check(FootageSphereLighting.Estimate(image, size, false, new Vector2(0, 0), radius, .25) == null,
            "Sphere measurement rejects a cropped silhouette");
        Array.Fill(image, (byte)255);
        Check(FootageSphereLighting.Estimate(image, size, false, center, radius, .25) == null,
            "Clipped sphere pixels cannot produce a light estimate");
        for (int i = 0; i < image.Length; i += 4)
            image[i] = image[i + 1] = image[i + 2] = 120;
        Check(FootageSphereLighting.Estimate(image, size, false, center, radius, .25) == null,
            "A uniformly lit plate cannot identify a dominant light direction");
    }

    private void CheckShadowLight()
    {
        var calibration = new FootageCameraCalibration.Intrinsics(54, 1.5, new Vector2(.47f, .53f), -.03, .01, .002, -.003);
        var position = new Vector3(0, 4, 5);
        var camera = new Transform3D(Basis.LookingAt(-position, Vector3.Up), position);
        var foot = new Vector3(-.4f, 0, 0);
        var shadow = new Vector3(1.5f, 0, -1.1f);
        const float objectHeight = 1.25f;
        var toward = MotionTrackingWorkspace.LightFromShadow(calibration, camera,
            FootageCameraCalibration.Project(calibration, camera, foot),
            FootageCameraCalibration.Project(calibration, camera, shadow), 0, objectHeight);
        Check(toward is { } direction && direction.DistanceTo((foot + Vector3.Up * objectHeight - shadow).Normalized()) < .001f,
            "The shadow light solver recovers a known direction with a calibrated off-center lens");
        var normal = new Vector3(.2f, 1, .3f).Normalized();
        const float offset = .3f;
        var tiltedBase = normal * offset + new Vector3(-.4f, 0, .1f).Slide(normal);
        var tiltedTip = normal * offset + new Vector3(1.1f, 0, -.6f).Slide(normal);
        var tilted = MotionTrackingWorkspace.LightFromShadow(calibration, camera,
            FootageCameraCalibration.Project(calibration, camera, tiltedBase),
            FootageCameraCalibration.Project(calibration, camera, tiltedTip),
            offset, objectHeight, normal, Vector3.Up);
        Check(tilted is { } tiltedDirection &&
            tiltedDirection.DistanceTo((tiltedBase + Vector3.Up * objectHeight - tiltedTip).Normalized()) < .002f,
            "Shadow matching handles tilted receivers, signed offsets and world-vertical reference objects");
        Check(MotionTrackingWorkspace.LightFromShadow(calibration, camera,
            FootageCameraCalibration.Project(calibration, camera, tiltedBase),
            FootageCameraCalibration.Project(calibration, camera, tiltedTip),
            offset, objectHeight, normal, -normal) == null,
            "A reference object directed into the receiver cannot produce a physical shadow solve");
        Vector3 expected = new Vector3(.5f, .8f, -.2f).Normalized();
        var consensus = MotionTrackingWorkspace.ConsensusShadowDirection(new[]
        {
            expected, expected.Rotated(Vector3.Up, .025f), expected.Rotated(Vector3.Up, -.025f),
            -expected, new Vector3(float.NaN, 0, 0)
        }, out int agreed, out double spread);
        Check(consensus is { } robust && robust.DistanceTo(expected) < .01f && agreed == 3 && spread < 2,
            "Same-shot shadow consensus rejects a disagreeing observation and nonfinite directions");
        var ambiguous = MotionTrackingWorkspace.ConsensusShadowDirection(new[] { expected, -expected },
            out _, out _);
        Check(ambiguous == null, "Incompatible shadow observations are not averaged into invented lighting");
        var level = new Transform3D(Basis.Identity, position);
        Check(MotionTrackingWorkspace.LightFromShadow(calibration, level, calibration.Principal,
            new Vector2(.6f, .7f), 0, 1) == null, "Camera rays parallel to the ground cannot estimate a sun direction");
    }

    private void CheckObjectRecovery()
    {
        var source = Frame(0, 0);
        var returned = Frame(6, 3, 21);
        var bounds = new Rect2(34, 20, 34, 34);
        var translation = new[] { 1d, 0d, 6d, 0d, 1d, 3d, 0d, 0d, 1d };
        var decoy = Frame(6, 3, 21);
        for (int y = 23; y < 57; y++)
        for (int x = 55; x < 75; x++)
            decoy.Pixels[y * Width + x] = (byte)(255 - decoy.Read(x, y));
        Check(FootageObjectAppearance.Matches(source, returned, bounds, translation, .8) &&
            !FootageObjectAppearance.Matches(source, decoy, bounds, translation, .8),
            "Object recovery checks the larger appearance even when a decoy retains part of the original texture");

        var copies = new FootageLumaFrame(Width, Height, Enumerable.Repeat((byte)18, Width * Height).ToArray());
        for (int y = 19; y < 55; y++)
        for (int x = 33; x < 69; x++)
        {
            copies.Pixels[y * Width + x - 24] = source.Read(x, y);
            copies.Pixels[y * Width + x + 24] = source.Read(x, y);
        }
        var left = new[] { 1d, 0d, -24d, 0d, 1d, 0d, 0d, 0d, 1d };
        var center = bounds.GetCenter();
        Check(FootageObjectAppearance.Ambiguous(source, copies, bounds, left, center - Vector2.Right * 24, center, 36, .8) &&
            !FootageObjectAppearance.Ambiguous(source, copies, bounds, left, center - Vector2.Right * 24, center - Vector2.Right * 24, 36, .8),
            "Two equally likely copies flag uncertainty while a clear motion prediction disambiguates the return");

        var distant = Frame(27, 7, 8, 1.2, Math.PI / 6);
        var wide = FootageObjectAppearance.RecoverWide(source, distant, bounds, .86, default,
            out bool wideAmbiguous, allowScale:true, allowRotation:true);
        Check(wide is { } recoveredWide && !wideAmbiguous &&
            FootagePlanarSolver.Map(recoveredWide.Matrix, Feature).DistanceTo(Feature + new Vector2(27,7)) < 3,
            "Wide recovery finds a displaced scaled and rotated reference with bounded full-frame search");
        var wideCopies = FootageObjectAppearance.RecoverWide(source,copies,bounds,.86,default,out bool duplicateWide);
        Check(wideCopies == null && duplicateWide, "Wide recovery rejects two equally convincing returns");
        var blank = new FootageLumaFrame(Width, Height, new byte[Width * Height]);
        var input = new FootageTrackingDecode.TimedFrame[]
        {
            new(0, source), new(.1, Frame(2, 1)), new(.2, blank), new(.3, returned), new(.4, Frame(8, 4, 11))
        };
        var dimensions = new Vector2(Width, Height);
        var samples = MotionTrackingWorkspace.ObjectFrames(input, 0, 1, new Rect2(bounds.Position / dimensions, bounds.Size / dimensions),
            dimensions, FootageObjectMotion.Model.Translation, 9, 16, .76, true, default);
        Check(samples.Length == input.Length && samples[1].Fit.HasValue && !samples[2].Fit.HasValue &&
            samples[3].Fit is { } resumed && FootagePlanarSolver.Map(resumed.Matrix, Feature).DistanceTo(Feature + new Vector2(6, 3)) < .8,
            "A hidden object remains lost for the occluded frame and resumes only after matching its motion and appearance");
    }

    private void CheckAtlasVisibility()
    {
        var size = new Vector2I(24, 24);
        int pixels = size.X * size.Y;
        FootageDepthConsistency.DepthView View(Vector3 offset, float depth, int channel, byte value = 255)
        {
            var rgba = new byte[pixels * 4];
            for (int pixel = 0; pixel < pixels; pixel++)
            {
                if (channel < 0)
                {
                    rgba[pixel * 4] = value;
                    rgba[pixel * 4 + 1] = value;
                    rgba[pixel * 4 + 2] = value;
                }
                else rgba[pixel * 4 + channel] = value;
                rgba[pixel * 4 + 3] = 255;
            }
            return new FootageDepthConsistency.DepthView(new FootageDepthSweep.View(
                new Transform3D(Basis.Identity, offset), new byte[pixels], rgba),
                new FootageDepthSweep.Result(Enumerable.Repeat(depth, pixels).ToArray(),
                    Enumerable.Repeat((byte)255, pixels).ToArray(), pixels), .002f);
        }
        Vector3[] points = { new(-.5f, .5f, -4), new(.5f, .5f, -4), new(-.5f, -.5f, -4) };
        var geometry = new FootageDepthMesher.Geometry(points, Enumerable.Repeat(Vector3.Back, 3).ToArray(),
            new Vector2[3], new[] { 0, 1, 2 });
        var calibration = new FootageCameraCalibration.Intrinsics(55, 1, Vector2.One * .5f);
        var result = FootageTextureAtlas.Bake(new FootageDepthFusion.Cloud(geometry,
            Enumerable.Repeat(Colors.Red, 3).ToArray(), 3),
            new[] { View(Vector3.Zero, 2, 0), View(Vector3.Left * .15f, 4, 1), View(Vector3.Right * .15f, 4, 2) },
            size, calibration, .07f, default);
        var center = (result.Geometry.UV[0] + result.Geometry.UV[1] + result.Geometry.UV[2]) / 3;
        int texel = ((int)(center.Y * result.Size) * result.Size + (int)(center.X * result.Size)) * 4;
        Check(result.Pixels[texel] == 0 && result.Pixels[texel + 1] > 165 && result.Pixels[texel + 2] > 165,
            "Atlas baking blends the visible views and rejects a nearer foreground occluder");
        var calibrationPoints = points.Concat(Enumerable.Range(1, 21).Select(index =>
            points[0] + new Vector3(index % 6 * .13f, -(index / 6) * .14f, 0))).ToArray();
        var exposure = FootageTextureAtlas.Bake(new FootageDepthFusion.Cloud(
            geometry with { Vertices = calibrationPoints, Normals = Enumerable.Repeat(Vector3.Back, calibrationPoints.Length).ToArray(),
                UV = new Vector2[calibrationPoints.Length] }, Enumerable.Repeat(Colors.White, calibrationPoints.Length).ToArray(), 2),
            new[] { View(Vector3.Zero, 4, -1, 120), View(Vector3.Right * .15f, 4, -1, 150) }, size, calibration, .07f, default);
        Check(Math.Abs(exposure.Pixels[texel] - 120) <= 1 && exposure.Pixels[texel] == exposure.Pixels[texel + 1] &&
            exposure.Pixels[texel] == exposure.Pixels[texel + 2],
            "Overlapping views match exposure before the atlas blends color");
    }

    private async void Run()
    {
        string folder = ProjectSettings.GlobalizePath("user://tracking-" + ActorData.new_id());
        DirAccess.MakeDirRecursiveAbsolute(folder);
        var written = new List<string>();
        MotionTrackingWorkspace? workspace = null;
        try
        {
            CheckShadowLight();
            CheckLightPhotometry();
            CheckSphereLighting();
            CheckVisibleLighting();
            CheckObjectRecovery();
            CheckLongPointRecovery();
            CheckPointEdits();
            CheckMultiPose();
            await CheckRealTrackingFootage();
            await CheckLearnedObject();
            await CheckFaceExpressions();
            CheckExpressionCurves();
            await CheckPretrainedBodyFootage();
            await CheckRealCameraMotion();
            var before = Frame(0, 0);
            var after = Frame(7, -4, 29);
            var match = FootagePointTracker.Track(before, after, Feature, Feature, 12, 24, .7);
            Check(match.Found && match.Position.DistanceTo(Feature + new Vector2(7, -4)) < .25f && match.Quality > .96,
                "Point tracking recovers the real two-axis motion across a brightness change");
            var enlargement = Frame(7, -4, 12, 1.39);
            var sameSize = FootagePointTracker.Track(before, enlargement, Feature, Feature, 14, 22, .91);
            var larger = FootagePointTracker.Track(before, enlargement, Feature, Feature, 14, 22, .91, adaptScale: true);
            var smaller = FootagePointTracker.Track(enlargement, before, Feature + new Vector2(7, -4), Feature, 19, 22, .91, adaptScale: true);
            Check(!sameSize.Found && larger.Found && smaller.Found && larger.Position.DistanceTo(Feature + new Vector2(7, -4)) < 1 &&
                smaller.Position.DistanceTo(Feature) < 1,
                $"Scale-aware tracking follows zoom in both directions ({larger.Position} {larger.Quality:F3}/{smaller.Position} {smaller.Quality:F3})");
            var turn = Frame(7, -4, 12, rotation: Math.PI / 4);
            var shifted = Feature + new Vector2(7, -4);
            var translationOnly = FootagePointTracker.Track(before, turn, Feature, Feature, 14, 22, .91);
            var turnForward = FootagePointTracker.Track(before, turn, Feature, Feature, 14, 22, .91, adaptRotation: true);
            var turnBackward = FootagePointTracker.Track(turn, before, shifted, Feature, 14, 22, .91, adaptRotation: true);
            Check(!translationOnly.Found && turnForward.Found && turnBackward.Found &&
                turnForward.Position.DistanceTo(shifted) < .5 && turnBackward.Position.DistanceTo(Feature) < .5,
                $"Rotation recovery follows a 45-degree turn in both directions ({turnForward.Position} {turnForward.Quality:F3}/{turnBackward.Position} {turnBackward.Quality:F3})");
            var zoomAndTurn = Frame(7, -4, 12, 1.39, -Math.PI / 6);
            var combined = FootagePointTracker.Track(before, zoomAndTurn, Feature, Feature, 14, 22, .91,
                adaptScale: true, adaptRotation: true);
            Check(combined.Found && combined.Position.DistanceTo(shifted) < .75,
                $"Tracking recovers a simultaneous 30-degree turn and 39 percent zoom ({combined.Position} {combined.Quality:F3})");
            var blank = new FootageLumaFrame(Width, Height, new byte[Width * Height]);
            Check(!FootagePointTracker.Track(before, blank, Feature, Feature, 12, 22, .65).Found,
                "The tracker stops at an occluded or empty feature");
            var dimensions = new Vector2(Width, Height);
            var gapFrames = new[] { before, Frame(2, 1), blank, blank, Frame(8, 4), Frame(10, 5) }
                .Select((frame, index) => new FootageTrackingDecode.TimedFrame(index / 24.0, frame)).ToArray();
            var start = new MotionTrackingWorkspace.Sample(0, Feature / dimensions, 1, true, false);
            var recovered = MotionTrackingWorkspace.TrackFrames(gapFrames, 0, 1, start, Array.Empty<MotionTrackingWorkspace.Sample>(),
                dimensions, 12, 18, .68, true, default);
            Check(recovered.Count == 6 && recovered[2].Lost && recovered[3].Lost && !recovered[4].Lost &&
                (recovered[^1].Point * dimensions).DistanceTo(Feature + new Vector2(10, 5)) < .3f,
                "The point tracker recovers after a short occlusion while preserving the lost frame markers");
            var stopped = MotionTrackingWorkspace.TrackFrames(gapFrames, 0, 1, start, Array.Empty<MotionTrackingWorkspace.Sample>(),
                dimensions, 12, 18, .68, false, default);
            Check(stopped.Count == 3 && stopped[^1].Lost, "Tracking can stop at the first lost frame");
            var corrected = new MotionTrackingWorkspace.Sample(gapFrames[4].Seconds, (Feature + new Vector2(8, 4)) / dimensions, 1, true, false);
            var reverse = MotionTrackingWorkspace.TrackFrames(gapFrames, 4, -1, corrected, new[] { start },
                dimensions, 12, 18, .68, true, default);
            Check(reverse.Count == 5 && reverse[1].Lost && reverse[2].Lost && !reverse[3].Lost && reverse[^1] == start,
                "Backward recovery rejoins a manual source frame with its authored position");
            Check(FootagePointTracker.Detect(before, 4).Length >= 2 && FootagePointTracker.Detect(blank, 4).Length == 0,
                "Automatic feature detection finds distinct corners and rejects flat regions");
            var points = new[] { new Vector2(.1f, .1f), new Vector2(.8f, .1f), new Vector2(.8f, .7f),
                new Vector2(.1f, .75f), new Vector2(.4f, .52f), new Vector2(.4f, .2f) };
            double[] knownPlane = { .8, .12, .12, .03, .9, .055, .25, -.15, 1 };
            var pairs = points.Select(point => new FootagePlanarSolver.PointPair(point, FootagePlanarSolver.Map(knownPlane, point))).ToList();
            pairs.Add(new FootagePlanarSolver.PointPair(new Vector2(.3f, .35f), new Vector2(.95f, .91f)));
            var projected = FootagePlanarSolver.Solve(pairs);
            Check(projected is { Inliers: 6 } && FootagePlanarSolver.Map(projected.Value.Matrix, Vector2.One * .5f)
                .DistanceTo(FootagePlanarSolver.Map(knownPlane, Vector2.One * .5f)) < .001,
                "Planar reconstruction recovers perspective while rejecting a mismatched feature");
            var subject = points.Select(point => point * 100).ToArray();
            var direction = new Vector2(21, -6);
            var rotation = Mathf.DegToRad(27);
            var imageTransforms = new Func<Vector2, Vector2>[]
            {
                point => point + direction,
                point => point * 1.26f + direction,
                point => point.Rotated(rotation) * 1.26f + direction,
                point => new Vector2(point.X * 1.27f + point.Y * .23f, point.X * .14f + point.Y * .86f) + direction,
                point => FootagePlanarSolver.Map(knownPlane, point / 100) * 100
            };
            Check(imageTransforms.Select((transform, index) =>
            {
                var objectPairs = subject.Select(point => new FootagePlanarSolver.PointPair(point, transform(point)))
                    .Append(new FootagePlanarSolver.PointPair(new Vector2(36, 48), new Vector2(96, 4))).ToArray();
                var fit = FootageObjectMotion.Solve(objectPairs, (FootageObjectMotion.Model)index, .3);
                return fit is { Inliers: 6 } && FootagePlanarSolver.Map(fit.Value.Matrix, new Vector2(40, 40))
                    .DistanceTo(transform(new Vector2(40, 40))) < .01;
            }).All(ok => ok), "Object fitting follows translation, zoom, rotation, shear and perspective while rejecting a mismatch");
            var cameraPosition = new Vector3(.55f, .3f, 4);
            var cameraPose = new Transform3D(Basis.LookingAt(-cameraPosition, Vector3.Up), cameraPosition);
            var lens = new FootageCameraCalibration.Intrinsics(50, (double)Width / Height, new Vector2(.46f, .55f),
                .064, -.014, .006, -.009);
            var physicalSize = new Vector2(2.4f, 1.5f);
            Vector3[] board = { new(-1.2f, .75f, 0), new(1.2f, .75f, 0), new(1.2f, -.75f, 0), new(-1.2f, -.75f, 0) };
            var referenceCorners = board.Select(point => FootageCameraCalibration.Project(lens, cameraPose, point)).ToArray();
            var solved = FootageCameraCalibration.Solve(lens, physicalSize, referenceCorners);
            var camerasForLens = new[]
            {
                Transform3D.Identity, new Transform3D(Basis.Identity, new Vector3(.32f, .09f, .04f)),
                new Transform3D(Basis.FromEuler(new Vector3(.045f, -.07f, .015f)), new Vector3(-.32f, -.11f, .08f))
            };
            var lensPoints = Enumerable.Range(0, 25).Select(i =>
                new Vector3((i % 5 - 2) * .58f, (i / 5 - 2) * .45f, -3.4f - (i % 3) * .22f)).ToArray();
            var lensObservations = camerasForLens.SelectMany((camera, index) => lensPoints.Select((point, landmark) =>
                new FootageBundleRefinement.Observation(index, landmark, FootageCameraCalibration.Project(lens, camera, point)))).ToArray();
            lensObservations[^1] = lensObservations[^1] with { Pixel = new Vector2(.07f, .94f) };
            var correction = FootageBundleRefinement.Solve(lens with { P1 = 0, P2 = 0 }, camerasForLens, lensPoints,
                new[] { true, true, true }, lensObservations, .015, default, refineTangential: true);
            Check(correction is { } opticalFit && Math.Abs(opticalFit.Lens.P1 - lens.P1) < .001 &&
                Math.Abs(opticalFit.Lens.P2 - lens.P2) < .001 && opticalFit.After < opticalFit.Before &&
                opticalFit.Cameras.SequenceEqual(camerasForLens),
                "Tangential refinement recovers known lens offsets from several views and preserves anchored cameras");
            Check(solved is { } metric && metric.Camera.Origin.DistanceTo(cameraPosition) < .002f
                && metric.Camera.Basis.Z.Dot(cameraPose.Basis.Z) > .9999 && metric.ReprojectionError < .0001,
                "Known surface dimensions recover the camera in world units");
            var relativeCamera = new Transform3D(Basis.FromEuler(new Vector3(.025f, -.11f, .03f)), new Vector3(.8f, .14f, -.06f));
            var random = new Random(42);
            var cloud = Enumerable.Range(0, 24).Select(_ => new Vector3(
                (float)random.NextDouble() * 3 - 1.5f, (float)random.NextDouble() * 2 - 1, -(float)random.NextDouble() * 5 - 3)).ToArray();
            var pairs3d = cloud.Select((point, index) => new FootageRelativePose.Pair(index.ToString(),
                FootageCameraCalibration.Project(lens, Transform3D.Identity, point),
                index < 2 ? new Vector2(.83f, .82f - index * .4f) : FootageCameraCalibration.Project(lens, relativeCamera, point))).ToArray();
            var relative = FootageRelativePose.Solve(lens, pairs3d, relativeCamera.Origin.Length(), .002);
            Check(relative is { } view && view.Points.Length == 22 && view.Camera.Origin.DistanceTo(relativeCamera.Origin) < .02f &&
                view.Camera.Basis.Z.Dot(relativeCamera.Basis.Z) > .9999f &&
                view.Points.All(point => point.World.DistanceTo(cloud[int.Parse(point.Id)]) < .08f),
                $"Two-view reconstruction recovers a non-planar camera move and rejects two mismatches ({relative?.Points.Length ?? 0} points)");
            var staticPairs = pairs3d.Skip(2).Select(pair => pair with { Second = pair.First });
            Check(FootageRelativePose.Solve(lens, staticPairs, 1, .002) == null, "Two-view reconstruction declines footage without parallax");
            var rotationOnly = new Transform3D(relativeCamera.Basis, Vector3.Zero);
            var rotational = cloud.Select((point, index) => pairs3d[index] with
                { Second = FootageCameraCalibration.Project(lens, rotationOnly, point) });
            Check(FootageRelativePose.Solve(lens, rotational, 1, .002) == null,
                "Rotating in place does not invent translation or metric depth");
            var noisyPlane = Enumerable.Range(0, 24).Select(i =>
            {
                var point = new Vector3((i % 6 - 2.5f) * .45f, (i / 6 - 1.5f) * .45f, -4);
                return new FootageRelativePose.Pair("plane-" + i,
                    FootageCameraCalibration.Project(lens, Transform3D.Identity, point),
                    FootageCameraCalibration.Project(lens, relativeCamera, point) +
                        new Vector2((i % 3 - 1) * .0003f, (i % 5 - 2) * .00015f));
            }).ToArray();
            Check(FootageRelativePose.Solve(lens, noisyPlane, 1, .002) == null,
                "A nearly planar scene with measurement noise does not produce unsupported 3D depth");
            var middleCamera = new Transform3D(Basis.FromEuler(new Vector3(-.055f, -.04f, .12f)), new Vector3(.27f, -.21f, .23f));
            var earlyCamera = new Transform3D(Basis.FromEuler(new Vector3(-.02f, -.035f, .04f)), new Vector3(.13f, -.08f, .12f));
            var wideLens = new FootageCameraCalibration.Intrinsics(75, 2.2, new Vector2(.42f, .54f), .43, .12);
            var barrelLens = wideLens with { K1 = -.32, K2 = .02 };
            var edge = new Vector2(.72f, .33f);
            bool RoundTrip(FootageCameraCalibration.Intrinsics optics) =>
                FootageCameraCalibration.Undistort(optics, FootageCameraCalibration.Distort(optics, edge))
                    .DistanceTo(edge) < .00001f;
            Check(RoundTrip(wideLens) && RoundTrip(barrelLens), "Strong wide-angle pincushion and barrel distortion round-trip near the frame edge");
            var folded = wideLens with { K1 = -1, K2 = 0 };
            Check(!FootageCameraCalibration.Undistort(folded, new Vector2(.99f, .99f)).IsFinite(),
                "An observation beyond the physical lens range cannot produce a false ray");
            var depthGrid = new[] { 1f, 1f, 4f, 4f, 1f, 1f, 4f, 4f, 1f, 1f, 4f, 0f };
            var surface = FootageDepthMesher.Build(depthGrid, new Vector2I(4, 3), lens, Transform3D.Identity, 32, .2f);
            var sparsePatch = new[]
            {
                new Vector3(-.3f, -.13f, -2), new Vector3(-.11f, -.13f, -2),
                new Vector3(-.3f, .13f, -2), new Vector3(-.11f, .13f, -2), new Vector3(1.2f, 0, -7)
            };
            var connectedSurface = FootageDepthMesher.BuildSparse(sparsePatch, lens, Transform3D.Identity, .45f, .35f);
            Check(connectedSurface != null && connectedSurface.Indices.Length == 6 && connectedSurface.Vertices.Length == 4 &&
                connectedSurface.Vertices.All(point => Math.Abs(point.Z + 2) < .0001),
                "Sparse reconstruction removes the disconnected depth outlier from triangles and mesh bounds");
            using var nativeSurface = surface?.Mesh();
            bool bridged = surface != null && Enumerable.Range(0, surface.Indices.Length / 3).Any(triangle =>
                Math.Abs(surface.Vertices[surface.Indices[triangle * 3]].Z - surface.Vertices[surface.Indices[triangle * 3 + 1]].Z) > .001 ||
                Math.Abs(surface.Vertices[surface.Indices[triangle * 3]].Z - surface.Vertices[surface.Indices[triangle * 3 + 2]].Z) > .001);
            Check(nativeSurface?.GetSurfaceCount() == 1 && surface!.Vertices.Length == 11 && !bridged &&
                surface.Normals.Any(normal => normal.Dot(Vector3.Back) > .98f),
                "Metric depth back-projects into an editable mesh while preserving holes and depth discontinuities");
            const int disparity = 7;
            var left = new byte[Width * Height];
            new Random(34).NextBytes(left);
            var right = new byte[left.Length];
            for (int row = 0; row < Height; row++)
                System.Array.Copy(left, row * Width + disparity, right, row * Width, Width - disparity);
            var stereo = StereoDepth.Estimate(left, right, new Vector2I(Width, Height), 100, .21, 18, .7f, default);
            Check(stereo != null && stereo.ValidPixels > left.Length / 2 &&
                Math.Abs(stereo.Depth[(Height / 2) * Width + Width / 2] - 3) < .001f &&
                stereo.Depth[(Height / 2) * Width + 2] == 0, "Stereo depth recovers the measured distance and rejects unmatched border pixels");

            string footage = folder.PathJoin("motion.mkv");
            written.Add(footage);
            for (int frame = 0; frame < 9; frame++)
            {
                var picture = Frame(frame * 2, frame, frame * 2, otherObjectY: 65 - frame);
                using var image = Image.CreateFromData(Width, Height, false, Image.Format.L8, picture.Pixels);
                string name = folder.PathJoin($"frame{frame:D2}.png");
                written.Add(name);
                if (image.SavePng(name) != Error.Ok) throw new InvalidOperationException("Could not write a synthetic tracking frame.");
            }
            using var output = new GodotArray();
            string ffmpeg = ActorVideo.executable("ffmpeg");
            if (ffmpeg.Length == 0) throw new InvalidOperationException("FFmpeg is required for the tracking test.");
            int encoded = OS.Execute(ffmpeg, new[]
            {
                "-nostdin", "-v", "error", "-framerate", "12", "-i", folder.PathJoin("frame%02d.png"),
                "-vf", "setpts=(N+floor(N/3))/(12*TB)", "-fps_mode", "vfr", "-c:v", "ffv1", footage
            }, output, true);
            if (encoded != 0) throw new InvalidOperationException("Synthetic video failed: " + string.Join("", output.Select(value => value.AsString())));

            string cacheWindow = folder.PathJoin("window_0");
            DirAccess.MakeDirRecursiveAbsolute(cacheWindow);
            string cachedFrame = cacheWindow.PathJoin("000001.jpg");
            using (var fixtureImage = Image.CreateEmpty(8, 8, false, Image.Format.Rgb8))
            {
                fixtureImage.Fill(Colors.Orange);
                if (fixtureImage.SaveJpg(cachedFrame) != Error.Ok) throw new InvalidOperationException("Could not write a preview frame.");
            }
            var videoWorker = new ActorVideo();
            try
            {
                using var frameSource = new Godot.Collections.Dictionary { ["duration"] = 1.0, ["directory"] = folder };
                using var frameCache = new Godot.Collections.Dictionary();
                using var videoOperations = new ActorVideoOperations();
                using (System.IO.File.Open(cachedFrame, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
                    Check(videoOperations.frame(frameSource, frameCache, videoWorker, 0, true) == null,
                        "A video preview waits quietly while the published frame is locked");
                using var retried = videoOperations.frame(frameSource, frameCache, videoWorker, 0, true);
                Check(retried?.GetSize() == new Vector2(8, 8), "The video preview retries successfully after the frame is released");
            }
            finally
            {
                videoWorker.Free();
                DirAccess.RemoveAbsolute(cachedFrame);
                DirAccess.RemoveAbsolute(cacheWindow);
            }

            var decoded = await FootageTrackingDecode.Read(ffmpeg, footage, Width, Height, .2, .65, default);
            Check(decoded.Count == 3 && Math.Abs(decoded[0].Seconds - .333) <= .002 &&
                Math.Abs(decoded[^1].Seconds - .5) <= .002, $"Original variable frame timestamps survive interval decoding ({string.Join(", ", decoded.Select(frame => frame.Seconds))})");
            var footageIndex = await CompositeFootageDecoder.ReadIndex(ActorVideo.executable("ffprobe"), footage, default);
            double held = footageIndex.At(.38), next = footageIndex.At(.45);
            var heldFrame = await CompositeFootageDecoder.Decode(ffmpeg, footage, held, Width, Height, default);
            var nextFrame = await CompositeFootageDecoder.Decode(ffmpeg, footage, next, Width, Height, default);
            Check(footageIndex.Times.Length == 9 && Math.Abs(held - .333) < .002 && Math.Abs(next - .417) < .002 &&
                heldFrame.Length == Width * Height * 4 && !heldFrame.SequenceEqual(nextFrame),
                "The compositor reads full RGBA video frames held at their actual presentation times");
            using (var jitter = new MotionTrackingDocument())
            {
                for (int index = 0; index < 13; index++)
                    jitter.planar_samples.Add(new Godot.Collections.Dictionary
                    {
                        ["time"] = index / 12.0,
                        ["matrix"] = new[] { 1d, 0, index * .01 + (index == 6 ? .08 : 0), 0, 1, 0, 0, 0, 1 }
                    });
                var lockFrame = CompositingEvaluator.StabilizedProjection(jitter, .5, 12, 2, 0, 1);
                var smoothed = CompositingEvaluator.StabilizedProjection(jitter, .5, 12, 2, .35, 1.2);
                var centered = FootagePlanarSolver.Map(smoothed!, Vector2.One / 2);
                Check(Math.Abs(lockFrame![2] - .14) < .001 && centered.X is > .545f and < .59f && Math.Abs(centered.Y - .5) < .001,
                    "Stabilization smooths short shake without locking the underlying pan, and crop zoom stays centered");
                var cropped = CompositingEvaluator.StabilizedProjection(jitter, .5, 12, 2, 0, 1, automaticCrop: true);
                using var plate = Image.CreateEmpty(32, 24, false, Image.Format.Rgba8);
                plate.Fill(Colors.Cyan);
                using var filters = new CompositePixelFilters();
                var pivot = (Vector2)plate.GetSize() / 2;
                using var uncropped = filters.Transform(plate, plate.GetSize(), pivot, 0, Vector2.One, Vector2.One / 2, false, lockFrame);
                using var fillFrame = filters.Transform(plate, plate.GetSize(), pivot, 0, Vector2.One, Vector2.One / 2, false, cropped);
                Check(uncropped.GetPixel(31, 12).A == 0 &&
                    new[] { Vector2I.Zero, new Vector2I(31, 0), new Vector2I(0, 23), new Vector2I(31, 23) }
                        .All(pixel => fillFrame.GetPixelv(pixel).IsEqualApprox(Colors.Cyan)),
                    "Automatic crop removes exposed stabilization borders in rendered pixels");
                var perspective = new[] { 1d, .15, .83, -.2, .95, .11, .18, -.16, 1 };
                var recentered = CompositingEvaluator.CropStabilizedFrame(perspective);
                var safe = new[] { Vector2.Zero, Vector2.Right, Vector2.One, Vector2.Down }
                    .Select(corner => FootagePlanarSolver.Map(recentered, corner)).ToArray();
                Check(safe.All(point => point.IsFinite() && point.X is >= 0 and <= 1 && point.Y is >= 0 and <= 1),
                    "Automatic crop recenters a perspective frame whose original center lies outside the footage");
                var previousCrop = CompositingEvaluator.StabilizedProjection(jitter, 5 / 12.0, 12, 2, 0, 1, true);
                var easedCrop = CompositingEvaluator.StabilizedProjection(jitter, 5 / 12.0, 12, 2, 0, 1, true, .35);
                Check(easedCrop![0] < previousCrop![0] - .08 && easedCrop[0] > cropped![0],
                    "Crop smoothing anticipates a tight frame and spreads the zoom change over nearby frames");
                var limitedCrop = CompositingEvaluator.StabilizedProjection(jitter, .5, 12, 2, 0, 1.1, true, .35, 1.2);
                Check(Math.Abs(limitedCrop![0] - 1 / 1.2) < .0001 &&
                    FootagePlanarSolver.Map(limitedCrop, Vector2.Right).X > 1,
                    "Maximum zoom limits manual and automatic zoom together, leaving a border when necessary");
            }

            workspace = new MotionTrackingWorkspace();
            AddChild(workspace);
            Check(workspace.SetFootage(footage), "Motion Tracking opens ordinary project footage");
            workspace.document.cursor = .38;
            await workspace.StepFrameAsync(1);
            bool steppedForward = Math.Abs(workspace.document.cursor - .417) < .002;
            await workspace.StepFrameAsync(-1);
            Check(steppedForward && Math.Abs(workspace.document.cursor - .333) < .002 &&
                workspace.document.tracks.Count == 0 &&
                Math.Abs(MotionTrackingWorkspace.StepPresentation(footageIndex, .38, -1) - .333) < .002,
                "Frame stepping follows actual VFR presentation timestamps before any point is tracked");
            workspace.document.cursor = 0;
            if (System.Environment.GetEnvironmentVariable("KIWI_TEST_BODY_MODEL") is { Length: > 0 } poseModel)
                await VerifyBodyLandmarks(workspace, poseModel);
            if (System.Environment.GetEnvironmentVariable("KIWI_TEST_FACE_MODEL") is { Length: > 0 } faceModel)
                await VerifyFaceLandmarks(footage, folder, faceModel);
            if (System.Environment.GetEnvironmentVariable("KIWI_TEST_MULTI_MODEL") is { Length: > 0 } multiModel)
                await VerifyMultiPoseModel(workspace, multiModel);
            workspace.ClickPoint(Feature / new Vector2(Width, Height));
            await workspace.TrackAsync(1);
            var samples = MotionTrackingWorkspace.ReadSamples(workspace.document.tracks[0]);
            Check(samples.Count == 9 && samples.All(sample => !sample.Lost) &&
                (samples[^1].Point * new Vector2(Width, Height)).DistanceTo(Feature + new Vector2(16, 8)) < 1.2f,
                "The workspace tracks decoded frames into saved normalized positions");
            await workspace.TrackAsync(-1);
            samples = MotionTrackingWorkspace.ReadSamples(workspace.document.tracks[0]);
            Check(samples.Count == 9 && samples.All(sample => !sample.Lost) && samples[0].Manual,
                "Backward tracking preserves the manually placed reference frame");
            string authoredTrack = workspace.document.tracks[0]["id"].AsString();
            await workspace.TrackAsync(1, detectAndTrack: true);
            Check(workspace.document.tracks.Count >= 3 && workspace.document.tracks[0]["id"].AsString() == authoredTrack &&
                workspace.document.tracks.Skip(1).All(track => MotionTrackingWorkspace.ReadSamples(track).Count(sample => !sample.Lost) > 1),
                $"Auto-track creates multiple independent tracks over decoded frames and preserves the original ({workspace.document.tracks.Count} tracks)");
            var lockedPoint = workspace.document.tracks[1];
            lockedPoint["locked"] = true;
            var lockedBefore = MotionTrackingWorkspace.ReadSamples(lockedPoint).ToArray();
            workspace.document.cursor = .417;
            await workspace.TrackAllAsync(0);
            Check(workspace.document.tracks.Count >= 3 &&
                MotionTrackingWorkspace.ReadSamples(workspace.document.tracks[1]).SequenceEqual(lockedBefore) &&
                MotionTrackingWorkspace.ReadSamples(workspace.document.tracks[0]).Count == 9 &&
                MotionTrackingWorkspace.ReadSamples(workspace.document.tracks[0]).First().Manual,
                "Shared-window bidirectional batch tracking preserves locked tracks and original manual keys");
            workspace.FindChildren("*", "Button", true, false).OfType<Button>()
                .Single(button => button.Text == "Undo").EmitSignal(Button.SignalName.Pressed);
            Check(workspace.document.tracks.Count >= 3, "Batch tracking is a separate undo operation");
            workspace.FindChildren("*", "Button", true, false).OfType<Button>()
                .Single(button => button.Text == "Undo").EmitSignal(Button.SignalName.Pressed);
            Check(workspace.document.tracks.Count == 1 && workspace.document.tracks[0]["id"].AsString() == authoredTrack,
                "Undo removes the entire automatic tracking batch");
            workspace.document.cursor = 0;
            workspace.document.object_model = (int)FootageObjectMotion.Model.Translation;
            var objectRegion = new Rect2(new Vector2(33f / Width, 18f / Height), new Vector2(34f / Width, 36f / Height));
            var objectCanvas = workspace.FindChildren("*", "Control", true, false).OfType<MotionTrackCanvas>().Single();
            void PressObjectTool(string name) => workspace.FindChildren("*", "Button", true, false).OfType<Button>()
                .Single(button => button.Text == name).EmitSignal(Button.SignalName.Pressed);
            PressObjectTool("Object tracking");
            for (int attempt = 0; attempt < 180 && (objectCanvas.Frame == null || objectCanvas.Size.X < 20); attempt++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(objectCanvas.Frame != null && objectCanvas.Size.X >= 20, "Object tracking uses the original footage preview");
            void DrawObjectBounds(Rect2 bounds)
            {
                if (objectCanvas.Frame is not { } preview) return;
                Vector2 sourceSize = preview.GetSize();
                float fit = Math.Min(objectCanvas.Size.X / sourceSize.X, objectCanvas.Size.Y / sourceSize.Y);
                var fitted = sourceSize * fit;
                var canvasOffset = (objectCanvas.Size - fitted) / 2;
                using var drawStart = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true,
                    Position = canvasOffset + fitted * bounds.Position };
                using var drawEnd = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false,
                    Position = canvasOffset + fitted * bounds.End };
                objectCanvas._GuiInput(drawStart);
                objectCanvas._GuiInput(drawEnd);
            }
            PressObjectTool("Draw region");
            DrawObjectBounds(objectRegion);
            Check(workspace.document.ObjectTrack()?.region.IsEqualApprox(objectRegion) == true,
                "The object selection rectangle maps from the canvas into source coordinates");
            await workspace.TrackObject(1);
            string objectId = workspace.document.ObjectTrack()?.id ?? "";
            var objectTrack = workspace.document.ObjectTrack()?.samples ?? new();
            var farPosition = objectTrack.Count == 0 ? Vector2.Zero : objectTrack[^1]["position"].AsVector2();
            Check(objectTrack.Count == 9 && objectTrack.All(row => row["valid"].AsBool()) &&
                ((farPosition - objectRegion.GetCenter()) * new Vector2(Width, Height)).DistanceTo(new Vector2(16, 8)) < 1.2f &&
                workspace.document.tracks.Count == 1,
                $"A rectangle tracks its own motion on decoded footage while independent point tracks remain intact ({objectTrack.Count} frames)");
            if (objectTrack.Count >= 5 && objectTrack.All(row => row["valid"].AsBool()))
            {
                workspace.document.cursor = objectTrack[^1]["time"].AsDouble();
                workspace.SetObjectRegion(objectTrack[^1]["bounds"].AsRect2());
                await workspace.TrackObject(-1);
                var backward = workspace.document.ObjectTrack()!.samples;
                Check(backward.Count == 9 && backward[0]["valid"].AsBool() &&
                    ((backward[0]["position"].AsVector2() - objectRegion.GetCenter()) * new Vector2(Width, Height)).Length() < 1.5,
                    "Tracking the object backward reaches its original source position");
                if (backward.Count > 0) PressObjectTool("Undo");
                PressObjectTool("Undo");
                objectTrack = workspace.document.ObjectTrack()!.samples;
                workspace.document.cursor = objectTrack[4]["time"].AsDouble();
                var originalBounds = objectTrack[4]["bounds"].AsRect2();
                var adjustedBounds = new Rect2(originalBounds.Position + new Vector2(.025f, -.013f), originalBounds.Size * 1.1f);
                PressObjectTool("Correct frame");
                DrawObjectBounds(adjustedBounds);
                Check(workspace.document.ObjectTrack()!.samples[4]["bounds"].AsRect2().IsEqualApprox(adjustedBounds),
                    "The viewport correction updates the selected tracking frame");
                PressObjectTool("Undo");
                Check(workspace.document.ObjectTrack()!.samples[4]["bounds"].AsRect2().IsEqualApprox(originalBounds),
                    "Undo restores the original object bounds");
                PressObjectTool("Redo");
                await workspace.TrackObject(1);
                Check(workspace.document.ObjectTrack()!.samples[4].TryGetValue("manual", out var manualFrame) && manualFrame.AsBool() &&
                    workspace.document.ObjectTrack()!.samples[4]["bounds"].AsRect2().IsEqualApprox(adjustedBounds),
                    "Retracking preserves a manually corrected frame");
                var source = workspace.document.ObjectTrack()!;
                var earlyFrame = source.samples[1]["position"].AsVector2();
                var originalEnd = source.samples[^1]["position"].AsVector2();
                double referenceTime = source.reference_time;
                workspace.document.cursor = source.samples[4]["time"].AsDouble();
                await workspace.TrackObject(1, true);
                var repaired = workspace.document.ObjectTrack()!;
                var frameSize = new Vector2(Width, Height);
                var expectedOffset = (adjustedBounds.GetCenter() - originalBounds.GetCenter()) * frameSize;
                var actualOffset = (repaired.samples[^1]["position"].AsVector2() - originalEnd) * frameSize;
                Check(repaired.samples.Count == 9 && repaired.samples[^1]["valid"].AsBool() &&
                    actualOffset.DistanceTo(expectedOffset) < 1.5f && repaired.reference_time == referenceTime &&
                    repaired.samples[1]["position"].AsVector2().IsEqualApprox(earlyFrame),
                    "Continuing forward from a correction propagates its transform only into the following range");
                PressObjectTool("Undo");
                Check(workspace.document.ObjectTrack()!.samples[^1]["position"].AsVector2().IsEqualApprox(originalEnd) &&
                    workspace.document.ObjectTrack()!.samples[4]["bounds"].AsRect2().IsEqualApprox(adjustedBounds),
                    "Undo restores the replaced object samples and keeps the manual anchor");
                workspace.document.cursor = workspace.document.ObjectTrack()!.samples[4]["time"].AsDouble();
                PressObjectTool("Clear correction");
                Check(workspace.document.ObjectTrack()!.samples[4]["bounds"].AsRect2().IsEqualApprox(originalBounds) &&
                    !workspace.document.ObjectTrack()!.samples[4].ContainsKey("manual"),
                    "Clearing the correction restores the original tracked observation");
                PressObjectTool("Undo");
                Check(workspace.document.ObjectTrack()!.samples[4]["bounds"].AsRect2().IsEqualApprox(adjustedBounds),
                    "Undo restores a cleared correction");
                workspace.document.cursor = 0;
            }
            PressObjectTool("+");
            var otherTrack = workspace.document.ObjectTrack()!;
            var subjectName = workspace.FindChild("ObjectTrackName", true, false) as LineEdit;
            subjectName?.EmitSignal(LineEdit.SignalName.TextSubmitted, "Second subject");
            otherTrack.model = (int)FootageObjectMotion.Model.Similarity;
            var otherRegion = new Rect2(81f / Width, 52f / Height, 25f / Width, 27f / Height);
            workspace.SetObjectRegion(otherRegion);
            await workspace.TrackObject(1);
            var otherEnd = otherTrack.samples.LastOrDefault(row => row["valid"].AsBool());
            Check(workspace.document.object_tracks.Count == 2 && otherTrack.id != objectId && otherTrack.title == "Second subject" &&
                workspace.document.ObjectTrack(objectId)?.samples.Count == 9 && otherEnd != null &&
                ((otherEnd["position"].AsVector2() - otherRegion.GetCenter()) * new Vector2(Width, Height)).DistanceTo(new Vector2(0, -8)) < 1.5f,
                "Two object tracks keep separate models, IDs and trajectories through the same footage");
            workspace.document.selected_object_id = objectId;
            var motionTimes = MotionTrackingWorkspace.ReadSamples(workspace.document.tracks[0]).Select(sample => sample.Time).ToArray();
            workspace.document.tracks.Add(new Godot.Collections.Dictionary
            {
                ["id"] = "static-selection-fixture", ["title"] = "Static background", ["times"] = motionTimes,
                ["points"] = Enumerable.Repeat(new Vector2(.08f, .08f), motionTimes.Length).ToArray()
            });
            PressObjectTool("Exclude points from camera");
            var excludeDialog = workspace.GetNode<ConfirmationDialog>("ObjectCameraExclusions");
            Check(excludeDialog.DialogText.Contains("Exclude 1 "), "A tracked object's moving boundary previews only points that follow it");
            excludeDialog.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
            Check(workspace.document.tracks[0]["exclude_camera"].AsBool() &&
                !workspace.document.tracks[1].ContainsKey("exclude_camera") &&
                MotionTrackingWorkspace.ReadSamples(workspace.document.tracks[0]).Count == motionTimes.Length,
                "Camera exclusions from a tracked object protect independent background tracks and keep motion samples");
            PressObjectTool("Undo");
            Check(!workspace.document.tracks[0].ContainsKey("exclude_camera"), "Undo restores the object-based bulk camera exclusions");
            workspace.document.tracks.Clear();
            workspace.document.cursor = 0;
            foreach (var pair in pairs.Take(6))
                workspace.document.tracks.Add(new Godot.Collections.Dictionary
                {
                    ["id"] = ActorData.new_id(), ["title"] = "Plane marker",
                    ["times"] = new[] { 0.0, .5 }, ["points"] = new[] { pair.Reference, pair.Observed }
                });
            var authoredRegion = new Rect2(.05f, .05f, .8f, .75f);
            workspace.document.feature_region = authoredRegion;
            for (int i = 0; i < 8; i++)
            {
                var background = new Vector2(.88f + .03f * (i % 3), .12f + .2f * (i / 3));
                workspace.document.tracks.Add(new Godot.Collections.Dictionary
                {
                    ["id"] = ActorData.new_id(), ["title"] = "Unrelated background",
                    ["times"] = new[] { 0.0, .5 }, ["points"] = new[] { background, background + new Vector2(-.12f, .07f) }
                });
            }
            await workspace.SolvePlaneAsync();
            var savedProjection = MotionTrackingWorkspace.ProjectionAt(workspace.document, .5, .01);
            Check(savedProjection != null && FootagePlanarSolver.Map(savedProjection, Vector2.One * .5f)
                .DistanceTo(FootagePlanarSolver.Map(knownPlane, Vector2.One * .5f)) < .001,
                "The workspace stores a perspective solve for the authored surface, excluding unrelated background tracks");
            var grid = savedProjection == null ? Array.Empty<Vector2>() :
                MotionTrackingWorkspace.PlaneGrid(authoredRegion, savedProjection);
            Check(workspace.document.planar_reference == authoredRegion && grid.Length == 12 &&
                grid[0].DistanceTo(FootagePlanarSolver.Map(knownPlane,
                    authoredRegion.Position + new Vector2(authoredRegion.Size.X / 4, 0))) < .001f,
                "The authored surface boundary and perspective-correct interior grid use the solved homography");
            while (workspace.document.tracks.Count > 6) workspace.document.tracks.RemoveAt(workspace.document.tracks.Count - 1);
            workspace.document.feature_region = default;
            var compositor = new CompositePixelFilters();
            using var pixel = Image.CreateEmpty(32, 32, false, Image.Format.Rgbaf);
            pixel.SetPixel(10, 12, Colors.Red);
            double[] translation = { 1, 0, .25, 0, 1, 0, 0, 0, 1 };
            using var warped = compositor.Transform(pixel, pixel.GetSize(), new Vector2(16, 16), 0,
                Vector2.One, Vector2.One * .5f, false, FootagePlanarSolver.Inverse(translation));
            Check(warped.GetPixel(18, 12).R > .99 && warped.GetPixel(10, 12).A < .01,
                "The compositor inverse-maps tracked planes without moving the source image");
            using var trackedObject = new MotionTrackingDocument { footage = footage };
            using var wrongSubject = new MotionObjectTrack { region = objectRegion };
            using var linkedSubject = new MotionObjectTrack { region = objectRegion };
            trackedObject.object_tracks.Add(wrongSubject);
            trackedObject.object_tracks.Add(linkedSubject);
            trackedObject.selected_object_id = wrongSubject.id;
            linkedSubject.samples.Add(new Godot.Collections.Dictionary { ["time"] = .25, ["valid"] = true, ["matrix"] = translation });
            linkedSubject.samples.Add(new Godot.Collections.Dictionary { ["time"] = .5, ["valid"] = false });
            using var trackedTexture = ImageTexture.CreateFromImage(pixel);
            using var trackedLayer = new CompositeLayer { kind = (int)CompositeLayer.Kind.Image, position = new Vector2(16, 16),
                source_image = trackedTexture, start_time = .125, source_time_offset = .25, playback_speed = 2,
                settings = new Godot.Collections.Dictionary { ["tracking_mode"] = CompositingEvaluator.FollowObject,
                    ["tracking_document"] = trackedObject, ["tracking_object_id"] = linkedSubject.id } };
            using var trackedComposition = new CompositingDocument { canvas_size = new Vector2I(32, 32), duration = 1 };
            trackedComposition.layers.Add(trackedLayer);
            using var trackedEvaluator = new CompositingEvaluator();
            using var trackedImage = trackedEvaluator.evaluate(trackedComposition, .125, true);
            using var lostImage = trackedEvaluator.evaluate(trackedComposition, .25, true);
            Check(trackedImage?.image is { } followed && followed.GetPixel(18, 12).R > .99 && followed.GetPixel(10, 12).A < .01 &&
                lostImage?.image is { } lost && lost.GetPixel(18, 12).A < .01,
                "Follow Object renders the chosen stable ID at retimed source frames and hides the layer when tracking is lost");

            workspace.document.tracks.Clear();
            var cornerIds = new string[4];
            var cameraTimes = new[] { 0.0, .125, .25, .375, .5 };
            var cameras = cameraTimes.Select(time => new Transform3D(cameraPose.Basis,
                cameraPosition + Vector3.Right * (float)(time * .6))).ToArray();
            for (int i = 0; i < board.Length; i++)
            {
                cornerIds[i] = ActorData.new_id();
                workspace.document.tracks.Add(new Godot.Collections.Dictionary
                {
                    ["id"] = cornerIds[i], ["title"] = "Corner " + i, ["times"] = cameraTimes,
                    ["points"] = cameras.Select(camera => FootageCameraCalibration.Project(lens, camera, board[i])).ToArray()
                });
            }
            await workspace.SolveCameraAsync(cornerIds, physicalSize, 50, false, lens.Principal,
                new Vector2((float)lens.K1, (float)lens.K2), new Vector2((float)lens.P1, (float)lens.P2),
                measuredScale: true);
            Check(workspace.document.metric_scale_known && workspace.document.camera_samples.Count == 5 &&
                MotionTrackingWorkspace.CameraAt(workspace.document, .5, .01) is { } endCamera &&
                endCamera.Origin.DistanceTo(cameraPosition + Vector3.Right * .3f) < .002f,
                "Metric camera motion with an off-center distorted lens stays attached to the source timestamps");
            var known = new Vector3(.15f, -.12f, .74f);
            var positions = cameras.Select(camera => FootageCameraCalibration.Project(lens, camera, known)).ToArray();
            positions[1] += new Vector2(.24f, .08f);
            string staticId = ActorData.new_id();
            workspace.document.tracks.Add(new Godot.Collections.Dictionary
            {
                ["id"] = staticId, ["title"] = "Raised feature", ["times"] = cameraTimes, ["points"] = positions
            });
            await workspace.ReconstructPoints();
            var sourcePoint = workspace.document.reconstructed_points.FirstOrDefault(row => row["track_id"].AsString() == staticId);
            Check(MotionTrackingWorkspace.ReconstructionCurrent(workspace.document) &&
                sourcePoint != null && sourcePoint["position"].AsVector3().DistanceTo(known) < .004f &&
                sourcePoint["inliers"].AsInt32() == 4,
                "Multi-view reconstruction recovers a static point off the calibration plane and rejects an outlier");

            using var composition = new CompositingDocument { canvas_size = new Vector2I(64, 48) };
            using var graph = new CompositeGraph();
            using var colorNode = new CompositeGraphNode { kind = "Solid Color" };
            using var depthNode = new CompositeGraphNode { kind = "Reference Plane Depth" };
            depthNode.settings["tracking_document"] = workspace.document;
            using var compare = new CompositeGraphNode { kind = "Depth Compare" };
            compare.settings["subject_depth"] = 6.5;
            using var outputNode = new CompositeGraphNode { kind = "Output" };
            graph.nodes.Add(colorNode);
            graph.nodes.Add(depthNode);
            graph.nodes.Add(compare);
            graph.nodes.Add(outputNode);
            graph.output_node = outputNode.id;
            void Connect(CompositeGraphNode from, string fromPort, CompositeGraphNode to, string toPort) =>
                graph.connections.Add(new CompositeGraphConnection { from_node = from.id, from_port = fromPort, to_node = to.id, to_port = toPort });
            Connect(colorNode, "image", compare, "image");
            Connect(depthNode, "depth", compare, "depth");
            Connect(compare, "image", outputNode, "image");
            using var evaluator = new CompositingEvaluator();
            using var occluded = evaluator.evaluate_graph(composition, graph, 0, true);
            Check(occluded?.image != null && occluded.image.GetPixel(32, 24).A < .01 && occluded.image.GetPixel(0, 0).A > .99,
                "Calibrated geometry creates a typed depth pass and a real occlusion matte · " + evaluator.last_error);

            string destination = folder.PathJoin("Motion.tres");
            written.Add(destination);
            using var state = workspace.capture_state();
            Check(workspace.save_to(destination) == (int)Error.Ok && !workspace.dirty, "Tracking projects save without rewriting the source video");
            using var reopened = ResourceLoader.Load<MotionTrackingDocument>(destination, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(reopened != null && reopened.footage == footage && reopened.planar_samples.Count == 2 &&
                reopened.camera_samples.Count == 5 && MotionTrackingWorkspace.ReconstructionCurrent(reopened) &&
                reopened.camera_principal.IsEqualApprox(lens.Principal) && Math.Abs(reopened.camera_radial.X - lens.K1) < .000001 &&
                reopened.camera_tangential.IsEqualApprox(new Vector2((float)lens.P1, (float)lens.P2)) &&
                MotionTrackingWorkspace.ReadSamples(reopened.tracks[0]).Select(sample => sample.Time).SequenceEqual(cameraTimes),
                "Tracking timestamps, plane solutions, and file linkage reopen from the resource");
            Check(reopened?.object_tracks.Count == 2 && reopened.ObjectTrack(objectId) is { } reopenedTrack &&
                reopenedTrack.samples.Count == 9 && reopenedTrack.region.IsEqualApprox(objectRegion) &&
                reopened.ObjectTrack(otherTrack.id) is { title: "Second subject", samples.Count: 9 },
                "Both object regions, independent models and tracked bounds reopen with the tracking resource");
            workspace.document.tracks.Clear();
            foreach (var pair in pairs3d)
            {
                int index = int.Parse(pair.Id);
                workspace.document.tracks.Add(new Godot.Collections.Dictionary
                {
                    ["id"] = pair.Id, ["title"] = "Feature " + pair.Id, ["times"] = new[] { 0d, .125, .25, .375, .5 },
                    ["points"] = new[] { pair.First, index is 1 or 6 or 10 or 19 ? new Vector2(.83f, .93f - index * .025f)
                        : FootageCameraCalibration.Project(lens, earlyCamera, cloud[index]), index is 3 or 8 or 15
                        ? new Vector2(.85f, .82f - index * .035f)
                        : FootageCameraCalibration.Project(lens, middleCamera, cloud[index]), Vector2.One / 2, pair.Second }
                });
            }
            await workspace.SolveRelativeCamera(0, .5, relativeCamera.Origin.Length(), lens.VerticalFov);
            var relativePose = MotionTrackingWorkspace.CameraAt(workspace.document, .5, .01);
            Check(workspace.document.camera_samples.Count == 2 && workspace.document.reconstructed_points.Count == 22 &&
                relativePose is { } recoveredView &&
                recoveredView.Origin.DistanceTo(relativeCamera.Origin) < .03f,
                $"The workspace stores both source timestamps and their reconstructed points without a reference surface " +
                $"({workspace.document.camera_samples.Count} views, {workspace.document.reconstructed_points.Count} points, {relativePose?.Origin})");
            void Press(string text) => workspace.FindChildren("*", "Button", true, false).OfType<Button>()
                .Single(button => button.Text == text).EmitSignal(Button.SignalName.Pressed);
            Press("Undo");
            Check(workspace.document.camera_samples.Count == 5, "Undo restores the previous camera solve");
            Press("Redo");
            Check(workspace.document.camera_samples.Count == 2, "Redo reinstates the relative camera solve");
            string excludedId = workspace.document.reconstructed_points[0]["track_id"].AsString();
            var trackList = workspace.FindChildren("*", "ItemList", true, false).OfType<ItemList>()
                .Single(list => Enumerable.Range(0, list.ItemCount).Any(i => list.GetItemMetadata(i).AsString() == excludedId));
            int trackIndex = Enumerable.Range(0, trackList.ItemCount).Single(i => trackList.GetItemMetadata(i).AsString() == excludedId);
            trackList.Select(trackIndex);
            trackList.EmitSignal(ItemList.SignalName.ItemSelected, (long)trackIndex);
            var useInCamera = (CheckButton)workspace.FindChild("UseStaticTrack", true, false);
            useInCamera.ButtonPressed = false;
            Check(workspace.document.tracks.First(track => track["id"].AsString() == excludedId)["exclude_camera"].AsBool() &&
                workspace.document.camera_samples.Count == 2 && workspace.document.reconstructed_points.Count == 21,
                "Marking a point as moving keeps its track and camera poses and removes its static landmark");
            await workspace.SolveRelativeCamera(0, .5, relativeCamera.Origin.Length(), lens.VerticalFov);
            Check(workspace.document.camera_samples.Count == 2 && workspace.document.reconstructed_points.Count == 21 &&
                workspace.document.reconstructed_points.All(point => point["track_id"].AsString() != excludedId),
                "A point with a valid match stays out of the next static camera solve when marked moving");
            Press("Undo");
            Press("Undo");
            Check(workspace.document.reconstructed_points.Count == 22 && useInCamera.ButtonPressed,
                "Undo restores the motion classification and reconstructed landmark");
            await workspace.ExtendCameraTrack();
            var extended = MotionTrackingWorkspace.CameraAt(workspace.document, .25, .001);
            var early = MotionTrackingWorkspace.CameraAt(workspace.document, .125, .001);
            Check(workspace.document.camera_samples.Count == 4 && extended is { } actual && early is { } preceding &&
                preceding.Origin.DistanceTo(earlyCamera.Origin) < .07f &&
                actual.Origin.DistanceTo(middleCamera.Origin) < .07f && actual.Basis.Z.Dot(middleCamera.Basis.Z) > .999,
                $"Camera extension recovers nonlinear in-between motion, rejects mismatches and leaves the degenerate frame unsolved ({extended?.Origin})");
            Press("Undo");
            Check(workspace.document.camera_samples.Count == 2, "Undo removes the new camera poses and preserves the anchors");
            Press("Redo");
            string extendedPath = folder.PathJoin("extended.tres");
            written.Add(extendedPath);
            Check(workspace.save_to(extendedPath) == (int)Error.Ok, "The extended camera solve saves as a tracking document");
            using var extendedDocument = ResourceLoader.Load<MotionTrackingDocument>(extendedPath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(extendedDocument?.camera_samples.Count == 4 &&
                extended is { } savedPose && MotionTrackingWorkspace.CameraAt(extendedDocument, .25, .001) is { } reopenedPose &&
                savedPose.IsEqualApprox(reopenedPose),
                "Camera extension survives undo, redo and reopening");
            using var trackingExport = System.Text.Json.JsonDocument.Parse(MotionTrackingWorkspace.ExportTrackingJson(workspace.document));
            var exported = trackingExport.RootElement;
            var exportedTracks = exported.GetProperty("object_tracks");
            var exportedObjects = exportedTracks[0].GetProperty("samples");
            Check(exported.GetProperty("version").GetInt32() == 1 && exported.GetProperty("camera").GetProperty("samples").GetArrayLength() == 4 &&
                exported.GetProperty("reconstructed_points").GetArrayLength() == 22 && exportedTracks.GetArrayLength() == 2 && exportedObjects.GetArrayLength() == 9 &&
                exportedObjects[4].GetProperty("manual").GetBoolean() && exportedObjects[4].GetProperty("matrix").GetArrayLength() == 9,
                "Tracking JSON preserves solved cameras, reconstructed landmarks, object matrices and manual corrections");
            workspace.document.cursor = .25;
            var overlayToggle = workspace.FindChildren("*", "CheckButton", true, false).OfType<CheckButton>()
                .Single(button => button.Text == "Show 3D reprojection");
            overlayToggle.ButtonPressed = true;
            var overlay = workspace.FindChildren("*", "Control", true, false).OfType<MotionTrackCanvas>().Single();
            Check(overlay.Reconstructed.Length == 22 &&
                overlay.Reconstructed.Count(point => point.Observed is { } observed && observed.DistanceTo(point.Predicted) > .1) == 3 &&
                workspace.FindChildren("*", "Label", true, false).OfType<Label>().Any(label => label.Text.Contains("Reprojection RMS")),
                "The camera overlay pairs predicted landmarks with measured points and shows residuals for rejected observations");
            overlayToggle.ButtonPressed = false;
            Check(overlay.Reconstructed.Length == 0, "Turning off the reprojection overlay clears its data");
            var trackCamera = workspace.document.camera_samples.Single(row => row["time"].AsDouble() == .25);
            var initialPose = trackCamera["pose"].AsTransform3D();
            var perturbed = new Transform3D(initialPose.Basis, initialPose.Origin + new Vector3(.052f, -.033f, .061f));
            trackCamera["pose"] = perturbed;
            var cameraAnchor = workspace.document.camera_samples[^1]["pose"].AsTransform3D();
            foreach (var landmark in workspace.document.reconstructed_points)
                landmark["position"] = landmark["position"].AsVector3() + new Vector3(.015f, -.007f, .06f);
            await workspace.RefineCameraSolve();
            var bundlePose = MotionTrackingWorkspace.CameraAt(workspace.document, .25, .001);
            Check(bundlePose is { } polished && polished.Origin.DistanceTo(middleCamera.Origin) <
                perturbed.Origin.DistanceTo(middleCamera.Origin) * .45 &&
                workspace.document.camera_samples[^1]["pose"].AsTransform3D().IsEqualApprox(cameraAnchor),
                $"Refinement recovers a perturbed camera and landmarks while freezing the world-scale anchors ({bundlePose?.Origin})");
            Press("Undo");
            Check(MotionTrackingWorkspace.CameraAt(workspace.document, .25, .001) is { } reverted && reverted.IsEqualApprox(perturbed),
                "Camera and landmark refinement is one undo action");
            await workspace.SolveRelativeCamera(0, 0, relativeCamera.Origin.Length(), lens.VerticalFov, automatic: true);
            Check(workspace.document.camera_samples.Count == 2 && workspace.document.reconstructed_points.Count == 22 &&
                workspace.document.camera_samples[0]["time"].AsDouble() == 0 &&
                workspace.document.camera_samples[1]["time"].AsDouble() == .5,
                "Automatic view selection finds the strongest pair and skips an intervening degenerate frame");
            var landmarks = workspace.document.reconstructed_points.Select((row, index) =>
                (Index: index, Point: row["position"].AsVector3(), Id: row["track_id"].AsString())).ToArray();
            var origin = landmarks[0];
            var rightAnchor = landmarks.MaxBy(item => item.Point.DistanceSquaredTo(origin.Point));
            var front = landmarks.MaxBy(item => (item.Point - origin.Point).Cross(rightAnchor.Point - origin.Point).LengthSquared());
            var previousCamera = workspace.document.camera_samples[1]["pose"].AsTransform3D();
            Check(!workspace.AlignReconstruction(new[] { origin.Id, origin.Id, front.Id }, 3) &&
                workspace.document.camera_samples[1]["pose"].AsTransform3D() == previousCamera,
                "Duplicate ground anchors are rejected before changing the solve");
            Press("Align ground…");
            var alignment = workspace.GetChildren().OfType<ConfirmationDialog>().Single(dialog => dialog.Title == "Align reconstruction to ground");
            var form = alignment.GetNode<VBoxContainer>("GroundAlignmentFields");
            var anchorPicks = form.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>().ToArray();
            anchorPicks[0].Select(origin.Index);
            anchorPicks[1].Select(rightAnchor.Index);
            anchorPicks[2].Select(front.Index);
            form.GetChildren().OfType<CheckButton>().Single().ButtonPressed = true;
            form.FindChildren("*", "SpinBox", true, false).OfType<SpinBox>().Single().Value = 3;
            alignment.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
            Vector3 PointAt(int index) => workspace.document.reconstructed_points[index]["position"].AsVector3();
            var alignedCamera = workspace.document.camera_samples[1]["pose"].AsTransform3D();
            Check(PointAt(origin.Index).IsZeroApprox() && PointAt(rightAnchor.Index).DistanceTo(new Vector3(3, 0, 0)) < .0001f &&
                Math.Abs(PointAt(front.Index).Y) < .0001f && PointAt(front.Index).Z < 0,
                "The ground dialog sets the origin, axes and known metric distance from reconstructed points");
            Check(landmarks.All(item => FootageCameraCalibration.Project(lens, previousCamera, item.Point).DistanceTo(
                FootageCameraCalibration.Project(lens, alignedCamera, PointAt(item.Index))) < .0001f),
                "Ground alignment preserves every projected landmark position");
            Press("Undo");
            Check(workspace.document.camera_samples[1]["pose"].AsTransform3D().IsEqualApprox(previousCamera) &&
                landmarks.All(item => item.Point.IsEqualApprox(PointAt(item.Index))),
                "Undo restores the entire pre-alignment reconstruction");
            Press("Redo");
            string alignedPath = folder.PathJoin("Aligned.tres");
            written.Add(alignedPath);
            Check(workspace.save_to(alignedPath) == (int)Error.Ok, "Aligned tracking document saves");
            using var alignedDocument = ResourceLoader.Load<MotionTrackingDocument>(alignedPath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(alignedDocument.camera_samples[1]["pose"].AsTransform3D().IsEqualApprox(alignedCamera) &&
                alignedDocument.reconstructed_points[rightAnchor.Index]["position"].AsVector3().DistanceTo(new Vector3(3, 0, 0)) < .0001f,
                "Ground alignment survives redo and reopening");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var shotRotation = Basis.FromEuler(new Vector3(.34f, 2.7f, -.9f));
            var shotOffset = new Vector3(8, -2, 4);
            Vector3 ShotPoint(Vector3 input) => shotRotation * input * 1.75f + shotOffset;
            using var reference = alignedDocument.Snapshot();
            reference.title = "Reference shot";
            foreach (var point in reference.reconstructed_points)
                point["position"] = ShotPoint(point["position"].AsVector3());
            var calibrationPairs = Enumerable.Range(0, 7).Select(index => new FootageShotAlignment.Pair(PointAt(index),
                reference.reconstructed_points[index]["position"].AsVector3() +
                (index == 2 ? new Vector3(.6f, .2f, -.5f) : Vector3.Zero))).ToArray();
            var robustFit = FootageShotAlignment.Match(calibrationPairs, true, .01);
            Check(robustFit is { Inliers: 6 } consensus && consensus.Rms < .0001f &&
                consensus.Map(alignedCamera.Origin).DistanceTo(ShotPoint(alignedCamera.Origin)) < .0001f,
                "Shot alignment reports the six agreeing correspondences and rejects the bad match");
            string referencePath = folder.PathJoin("Reference.tres");
            written.Add(referencePath);
            Check(ResourceSaver.Save(reference, referencePath) == Error.Ok, "Reference shot saves as a tracking project");
            Press("Align to shot…");
            var referencePicker = workspace.GetChildren().OfType<ActorProjectFilePicker>().Single();
            Check(referencePicker.allowed_native_types.SequenceEqual(new[] { nameof(MotionTrackingDocument) }),
                "Shot registration asks for a tracking project");
            referencePicker._resolve(referencePath);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var registration = workspace.GetChildren().OfType<ConfirmationDialog>().Single(dialog => dialog.Title == "Align to reference shot");
            var registrationForm = registration.GetNode<VBoxContainer>("ShotAlignmentFields");
            var matches = registrationForm.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>().ToArray();
            int[] requested = { origin.Index, rightAnchor.Index, front.Index };
            for (int i = 0; i < requested.Length; i++)
            {
                matches[2 * i].Select(requested[i]);
                matches[2 * i + 1].Select(requested[i]);
            }
            matches[^1].EmitSignal(OptionButton.SignalName.ItemSelected, (long)requested[^1]);
            Check(!registration.GetOkButton().Disabled, "Three distinct shared landmarks produce a valid reference-shot fit");
            registration.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
            var registeredCamera = workspace.document.camera_samples[1]["pose"].AsTransform3D();
            Check(registeredCamera.Origin.DistanceTo(ShotPoint(alignedCamera.Origin)) < .0001f &&
                registeredCamera.Basis.IsEqualApprox(shotRotation * alignedCamera.Basis) &&
                reference.reconstructed_points.Select((point, index) =>
                    point["position"].AsVector3().DistanceTo(PointAt(index))).Max() < .0001f,
                "Registering to a reference shot recovers its scale, orientation and offset for cameras and landmarks");
            Press("Undo");
            Check(workspace.document.camera_samples[1]["pose"].AsTransform3D().IsEqualApprox(alignedCamera) &&
                PointAt(rightAnchor.Index).DistanceTo(new Vector3(3, 0, 0)) < .0001f,
                "Undo restores the previous coordinate system after shot registration");
            workspace.document.cursor = .5;
            async Task<ActorProjectResourceSaveDialog> MeshPicker()
            {
                ulong deadline = Time.GetTicksMsec() + 50_000;
                while (Time.GetTicksMsec() < deadline)
                {
                    var picker = workspace.GetChildren().OfType<ActorProjectResourceSaveDialog>().FirstOrDefault(dialog => dialog.Visible);
                    if (picker != null) return picker;
                    var preview = workspace.GetChildren().OfType<ConfirmationDialog>().FirstOrDefault(dialog =>
                        dialog.Visible && !dialog.IsQueuedForDeletion() && dialog.Title == "Reconstruction Preview");
                    if (preview != null)
                    {
                        Check(preview.OkButtonText == "Continue to Save…", "The reconstruction offers an explicit preview confirmation before saving");
                        preview.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
                    }
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                }
                string details = (workspace.FindChild("TrackingStatus", true, false) as Label)?.Text ?? "";
                details += " · " + workspace.document.title + " · source " + workspace.document.footage.GetFile();
                throw new InvalidOperationException("The reconstructed mesh save dialog did not open. " + details);
            }
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            string sparsePath = folder.PathJoin("Tracked Surface.res");
            written.Add(sparsePath);
            Press("Mesh from 3D Points…");
            var meshDialog = workspace.GetNode<ConfirmationDialog>("BuildSparseMesh");
            foreach (var input in meshDialog.FindChildren("*", "SpinBox", true, false).OfType<SpinBox>()) input.Value = 100;
            var textureProjection = meshDialog.FindChild("FootageTexture", true, false) as CheckButton;
            Check(textureProjection is { Disabled: false }, "A calibrated frame offers a footage texture when building a mesh");
            textureProjection!.ButtonPressed = true;
            meshDialog.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
            (await MeshPicker())._resolve(sparsePath);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            using var sparseMesh = ResourceLoader.Load<ArrayMesh>(sparsePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            using var sparseSurface = sparseMesh.SurfaceGetArrays(0);
            var meshPoints = sparseSurface[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var uv = sparseSurface[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            var alignedLens = MotionTrackingWorkspace.Lens(workspace.document);
            Check(sparseSurface[(int)Mesh.ArrayType.Index].AsInt32Array().Length >= 3 &&
                meshPoints.Zip(uv).All(point => FootageCameraCalibration.Project(alignedLens, alignedCamera, point.First)
                    .DistanceTo(point.Second) < .0001f),
                "The sparse surface dialog saves editable triangles with camera-aligned texture coordinates");
            var material = sparseMesh.SurfaceGetMaterial(0) as StandardMaterial3D;
            using var projectedPixels = material?.AlbedoTexture?.GetImage();
            var sourceBytes = await CompositeFootageDecoder.Decode(ffmpeg, footage, footageIndex.At(.5), Width, Height, default);
            using var sourceFrame = Image.CreateFromData(Width, Height, false, Image.Format.Rgba8, sourceBytes);
            Check(projectedPixels != null && projectedPixels.GetSize() == sourceFrame.GetSize() && projectedPixels.HasMipmaps() &&
                material!.ShadingMode == BaseMaterial3D.ShadingModeEnum.Unshaded &&
                projectedPixels.GetPixel(50, 36).IsEqualApprox(sourceFrame.GetPixel(50, 36)),
                "The saved mesh embeds the selected native-resolution footage frame as an editable material");

            string depthImage = folder.PathJoin("Depth Plane.exr"), depthSurface = folder.PathJoin("Depth Plane.tres");
            written.Add(depthImage);
            written.Add(depthSurface);
            using var depthPixels = Image.CreateEmpty(8, 6, false, Image.Format.Rf);
            depthPixels.Fill(new Color(4, 0, 0, 1));
            Check(depthPixels.SaveExr(ProjectSettings.GlobalizePath(depthImage), true) == Error.Ok,
                "The test depth map saves with a linear depth channel");
            var depthSave = workspace.BuildDepthMesh(depthImage, workspace.document, .5, false, false, .1f, 20, 32, .25f);
            (await MeshPicker())._resolve(depthSurface);
            await depthSave;
            using var depthMesh = ResourceLoader.Load<ArrayMesh>(depthSurface, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(depthMesh.GetSurfaceCount() == 1 && depthMesh.SurfaceGetArrayIndexLen(0) > 0,
                "Building a surface from a depth map follows the project picker and saves a reusable mesh");
            string relativeDepth = folder.PathJoin("Approximate Relative Depth.res");
            written.Add(relativeDepth);
            await CheckMonocularDepth(workspace, relativeDepth);
            if (Godot.FileAccess.FileExists(relativeDepth))
            {
                string pointsPath = folder.PathJoin("Approximate Depth Points.res");
                written.Add(pointsPath);
                var fromAsset = workspace.BuildDepthMesh(relativeDepth, workspace.document, -50, true, false, 10, 2, 32, .25f,
                    pointCloud: true);
                (await MeshPicker())._resolve(pointsPath);
                await fromAsset;
                using var storedCloud = ResourceLoader.Load<ArrayMesh>(pointsPath, cacheMode: ResourceLoader.CacheMode.Ignore);
                Check(storedCloud.GetSurfaceCount() == 1 && storedCloud.SurfaceGetPrimitiveType(0) == Mesh.PrimitiveType.Points &&
                    storedCloud.SurfaceGetArrayLen(0) > 100,
                    "A saved depth resource builds a point cloud from its own camera and range");
                Check(storedCloud.GetMeta("reconstruction_depth_units", 0).AsInt32() == 3,
                    "The saved learned-depth point cloud retains its approximate units");
                using var composite = new CompositingDocument();
                using var depthGraph = new CompositeGraph();
                using var depth = new CompositeGraphNode { kind = "Depth Map", settings = new Godot.Collections.Dictionary
                    { ["path"] = relativeDepth } };
                depthGraph.nodes.Add(depth);
                using var depthEvaluator = new CompositingEvaluator();
                using var data = depthEvaluator.evaluate_node_output(composite, depthGraph, depth.id, 0);
                Check(data?.depth_units == "approximate" && data.image?.GetSize() == new Vector2I(Width, Height),
                    "Compositing reads the saved depth samples and preserves their approximate scale label. " + depthEvaluator.last_error);
            }

            var groundTilt = Basis.FromEuler(new Vector3(.3f, 0, -.18f));
            var floorPoints = Enumerable.Range(0, 24).Select(i => groundTilt * new Vector3(
                (i % 6 - 2.5f) * .7f, 1.4f + .002f * Mathf.Sin(i * 3), -.9f * (1 + i / 6))).ToArray();
            var wallPoints = Enumerable.Range(0, 18).Select(i => new Vector3(4.3f, 2.7f + i % 6 * .5f, -1 - i / 6)).ToArray();
            var groundCloud = floorPoints.Concat(wallPoints).ToArray();
            Check(FootageGroundPlane.Find(groundCloud, .012f, 40) is { Inliers: 24 } ground &&
                ground.Normal.Dot(groundTilt.Y) > .9999f && ground.Rms < .003,
                "Ground detection recovers a noisy tilted floor and rejects points on a nearby wall");
            Check(FootageGroundPlane.Find(Enumerable.Range(0, 12).Select(i => new Vector3(i, i, i)).ToArray(),
                .01f, 40) == null, "Collinear landmarks cannot define a ground surface");
            workspace.document.reconstructed_points.Clear();
            for (int i = 0; i < groundCloud.Length; i++)
                workspace.document.reconstructed_points.Add(new Godot.Collections.Dictionary
                    { ["position"] = groundCloud[i], ["track_id"] = $"ground-fixture-{i}" });
            var groundCamera = Transform3D.Identity;
            workspace.document.camera_samples[1]["pose"] = groundCamera;
            Press("Detect ground…");
            var groundDialog = workspace.GetNode<ConfirmationDialog>("DetectGroundPlane");
            var planeTolerance = groundDialog.FindChild("PlaneTolerance", true, false) as SpinBox;
            planeTolerance!.Value = .012;
            Check(groundDialog.GetOkButton().Disabled, "Changing the fit limits requires a new fit preview");
            groundDialog.FindChildren("*", "Button", true, false).OfType<Button>().Single(button => button.Text == "Check fit")
                .EmitSignal(BaseButton.SignalName.Pressed);
            Check(!groundDialog.GetOkButton().Disabled && ((Label)groundDialog.FindChild("GroundFitStatus", true, false))
                .Text.Contains("24 of 42"), "The ground dialog previews the actual inlier count");
            groundDialog.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
            var leveledCamera = workspace.document.camera_samples[1]["pose"].AsTransform3D();
            float levelError = floorPoints.Select((_, i) => Math.Abs(PointAt(i).Y)).Max();
            float projectionError = floorPoints.Select((point, i) => FootageCameraCalibration.Project(alignedLens, groundCamera, point)
                .DistanceTo(FootageCameraCalibration.Project(alignedLens, leveledCamera, PointAt(i)))).Max();
            Check(levelError < .004 && projectionError < .0001f,
                $"Automatic alignment levels the ground while keeping footage projections fixed ({levelError:G3}, {projectionError:G3})");
            Press("Undo");
            Check(workspace.document.camera_samples[1]["pose"].AsTransform3D().IsEqualApprox(groundCamera) &&
                groundCloud.Select((point, i) => point.IsEqualApprox(PointAt(i))).All(value => value),
                "Undo restores the camera and landmarks after automatic ground alignment");

            var sweepSize = new Vector2I(Width, Height);
            byte[] highlight = new[] { (Half)4, (Half)2, (Half).5f, (Half)1 }.SelectMany(BitConverter.GetBytes).ToArray();
            byte[] projection = MotionTrackingWorkspace.LinearProjectionBytes(highlight, 1, 1, default);
            Check(projection[0] == 255 && projection[1] is > 180 and < 195 && projection[2] is > 90 and < 105 &&
                projection[3] == 255, "HDR projection keeps highlight channel ratios in display color");
            byte[] PlanePixels(Transform3D camera)
            {
                var pixels = new byte[Width * Height];
                for (int y = 0; y < Height; y++)
                    for (int x = 0; x < Width; x++)
                    {
                        var pixel = new Vector2((x + .5f) / Width, (y + .5f) / Height);
                        var ray = FootageCameraCalibration.WorldRay(lens, camera, pixel);
                        var world = camera.Origin + ray * ((-4 - camera.Origin.Z) / ray.Z);
                        double shade = world.X < -1.38 ? 140 :
                            128 + Math.Sin(13.1 * world.X + 16.8 * world.Y) * 43 +
                            Math.Sin(21.3 * world.X - 9.3 * world.Y) * 33 +
                            Math.Sin(15.3 * world.X + 31.9 * world.Y) * 30;
                        pixels[y * Width + x] = (byte)Math.Round(shade);
                    }
                return pixels;
            }
            var sweepViews = new[] { Transform3D.Identity,
                new Transform3D(Basis.FromEuler(new Vector3(.019f, .063f, -.01f)), new Vector3(.46f, -.08f, .02f)),
                new Transform3D(Basis.FromEuler(new Vector3(-.035f, -.045f, .018f)), new Vector3(-.35f, .12f, .14f)) };
            var sweepInputs = sweepViews.Select(camera => new FootageDepthSweep.View(camera, PlanePixels(camera))).ToArray();
            var occludedSweepView = new FootageDepthSweep.View(new Transform3D(Basis.Identity, new Vector3(.36f, -.2f, 0)),
                new byte[Width * Height]);
            var sweep = await Task.Run(() => FootageDepthSweep.Estimate(sweepInputs[0], new[] { sweepInputs[1], sweepInputs[2], occludedSweepView },
                sweepSize, lens, 2.5f, 6.5f, 56, default));
            const int samplePixel = (Height / 2) * Width + Width / 2;
            Check(sweep != null && sweep.ValidPixels > Width * Height / 4 &&
                Math.Abs(sweep.Depth[samplePixel] - 4) < .12 && sweep.Confidence[samplePixel] > 0 &&
                sweep.Depth[(Height / 2) * Width + 3] == 0,
                $"Calibrated depth combines two rotated views, ignores an occluded view and avoids a textureless patch " +
                $"({sweep?.ValidPixels} matched, {sweep?.Depth[samplePixel]:F3} units)");
            if (sweep == null) throw new InvalidOperationException("The synthetic depth solve did not produce a map.");
            int falseMatch = samplePixel + 12;
            var challenged = sweep with { Depth = (float[])sweep.Depth.Clone() };
            challenged.Depth[falseMatch] = 5.65f;
            var checkedSweep = await Task.Run(() => FootageDepthConsistency.Verify(challenged, sweepInputs[0],
                new[] { sweepInputs[1], sweepInputs[2] }, sweepSize, lens, 2.5f, 6.5f, 56, default));
            Check(checkedSweep.ValidPixels > sweep.ValidPixels / 2 &&
                Math.Abs(checkedSweep.Depth[samplePixel] - 4) < .12 &&
                checkedSweep.Depth[falseMatch] == 0 && checkedSweep.Confidence[falseMatch] == 0,
                $"Depth reprojected into independently solved views keeps the real surface and rejects a false match ({checkedSweep.ValidPixels} matched)");
            for (int i = 0; i < sweepInputs.Length; i++)
            {
                string frame = folder.PathJoin($"sweep{i:D2}.png");
                written.Add(frame);
                using var picture = Image.CreateFromData(Width, Height, false, Image.Format.L8, sweepInputs[i].Pixels);
                if (picture.SavePng(frame) != Error.Ok) throw new InvalidOperationException("Could not save the depth fixture.");
            }
            string sweepFile = folder.PathJoin("depth_sweep.mkv");
            string sweptExr = folder.PathJoin("sweep_result.exr");
            written.Add(sweepFile);
            written.Add(sweptExr);
            using var encodeLog = new GodotArray();
            if (OS.Execute(ffmpeg, new[] { "-nostdin", "-v", "error", "-framerate", "4", "-i", folder.PathJoin("sweep%02d.png"),
                "-c:v", "ffv1", sweepFile }, encodeLog, true) != 0 || !workspace.SetFootage(sweepFile))
                throw new InvalidOperationException("Could not load the calibrated depth fixture.");
            workspace.document.metric_scale_known = true;
            workspace.document.camera_fov = lens.VerticalFov;
            workspace.document.camera_aspect = lens.Aspect;
            workspace.document.camera_principal = lens.Principal;
            workspace.document.camera_radial = new Vector2((float)lens.K1, (float)lens.K2);
            workspace.document.camera_tangential = new Vector2((float)lens.P1, (float)lens.P2);
            for (int viewIndex = 0; viewIndex < sweepViews.Length; viewIndex++)
                workspace.document.camera_samples.Add(new Godot.Collections.Dictionary
                    { ["time"] = viewIndex / 4.0, ["pose"] = sweepViews[viewIndex] });
            workspace.document.cursor = 0;
            Press("Estimate Depth from Footage…");
            var sweepDialog = workspace.GetNode<ConfirmationDialog>("DepthSweepDialog");
            ((SpinBox)sweepDialog.FindChild("DepthSweepNear", true, false)).Value = 2.5;
            ((SpinBox)sweepDialog.FindChild("DepthSweepFar", true, false)).Value = 6.5;
            ((SpinBox)sweepDialog.FindChild("DepthSweepSize", true, false)).Value = Width;
            sweepDialog.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
            (await MeshPicker())._resolve(sweptExr);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            using var reconstructedDepth = Image.LoadFromFile(sweptExr) ?? throw new InvalidOperationException("Could not reopen the saved depth map.");
            Check(reconstructedDepth.GetSize() == sweepSize &&
                Math.Abs(reconstructedDepth.GetPixel(Width / 2, Height / 2).R - 4) < .12 &&
                reconstructedDepth.GetPixel(Width / 2, Height / 2).G > 0 &&
                reconstructedDepth.GetPixel(3, Height / 2).G == 0,
                "The footage depth tool saves metric depth and confidence in separate EXR channels");
            string sweptMesh = folder.PathJoin("sweep_mesh.res");
            written.Add(sweptMesh);
            const float confidenceLimit = .3f;
            var mapBuild = workspace.BuildDepthMesh(sweptExr, workspace.document, 0, false, false, 2.5f, 6.5f, 64, .5f,
                minimumConfidence: confidenceLimit);
            (await MeshPicker())._resolve(sweptMesh);
            await mapBuild;
            using var sweptSurface = ResourceLoader.Load<ArrayMesh>(sweptMesh, cacheMode: ResourceLoader.CacheMode.Ignore);
            using var sweptArrays = sweptSurface.SurfaceGetArrays(0);
            var sweptVertices = sweptArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var sweptUv = sweptArrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            Check(sweptVertices.Length > 100 && sweptVertices.Count(point => Math.Abs(point.Z + 4) < .25) > sweptVertices.Length * .85,
                "The mesh builder reads the exported depth channel and keeps the reconstructed surface at its measured distance");
            Check(sweptUv.All(point => reconstructedDepth.GetPixel((int)(point.X * Width), (int)(point.Y * Height)).G >= confidenceLimit),
                "The mesh builder excludes vertices whose saved match confidence is below the threshold");

            string cloudPath = folder.PathJoin("depth_points.res");
            written.Add(cloudPath);
            var cloudBuild = workspace.BuildDepthMesh(sweptExr, workspace.document, 0, false, false, 2.5f, 6.5f, 64, .001f,
                textured: true, minimumConfidence: confidenceLimit, pointCloud: true);
            (await MeshPicker())._resolve(cloudPath);
            await cloudBuild;
            using var depthCloud = ResourceLoader.Load<ArrayMesh>(cloudPath, cacheMode: ResourceLoader.CacheMode.Ignore);
            using var pointArrays = depthCloud.SurfaceGetArrays(0);
            var colors = pointArrays[(int)Mesh.ArrayType.Color].AsColorArray();
            var cloudUv = pointArrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            int xColor = (int)(cloudUv[cloudUv.Length / 2].X * Width), yColor = (int)(cloudUv[cloudUv.Length / 2].Y * Height);
            float sourceGray = sweepInputs[0].Pixels[yColor * Width + xColor] / 255f;
            Check(depthCloud.SurfaceGetPrimitiveType(0) == Mesh.PrimitiveType.Points &&
                depthCloud.SurfaceGetMaterial(0) is StandardMaterial3D { UsePointSize: true, VertexColorUseAsAlbedo: true } &&
                cloudUv.Length > 100 && colors.Length == cloudUv.Length && Math.Abs(colors[colors.Length / 2].R - sourceGray) < .01,
                "A saved point cloud preserves independent depth samples and source-frame colors");

            string fusedCloudPath = folder.PathJoin("fused_points.res");
            written.Add(fusedCloudPath);
            Press("Estimate Depth from Footage…");
            var fusionDialog = workspace.GetNode<ConfirmationDialog>("DepthSweepDialog");
            ((SpinBox)fusionDialog.FindChild("DepthSweepNear", true, false)).Value = 2.5;
            ((SpinBox)fusionDialog.FindChild("DepthSweepFar", true, false)).Value = 6.5;
            ((SpinBox)fusionDialog.FindChild("DepthSweepSize", true, false)).Value = Width;
            var fusionOutput = (OptionButton)fusionDialog.FindChild("DepthSweepOutput", true, false);
            fusionOutput.Select(1);
            fusionOutput.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
            const float spacing = .07f;
            ((SpinBox)fusionDialog.FindChild("DepthFusionSpacing", true, false)).Value = spacing;
            fusionDialog.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
            (await MeshPicker())._resolve(fusedCloudPath);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            using var fusedCloud = ResourceLoader.Load<ArrayMesh>(fusedCloudPath, cacheMode: ResourceLoader.CacheMode.Ignore);
            using var fusedArrays = fusedCloud.SurfaceGetArrays(0);
            var fusedPoints = fusedArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var fusedColors = fusedArrays[(int)Mesh.ArrayType.Color].AsColorArray();
            Check(fusedCloud.SurfaceGetPrimitiveType(0) == Mesh.PrimitiveType.Points &&
                fusedPoints.Length > 400 && fusedPoints.Length < checkedSweep.ValidPixels &&
                fusedPoints.Count(point => Math.Abs(point.Z + 4) < .15) > fusedPoints.Length * .95 &&
                fusedColors.Length == fusedPoints.Length && fusedColors.Max(color => color.R) - fusedColors.Min(color => color.R) > .3f,
                $"Multi-view fusion saves a deduplicated, colored surface in calibrated world space ({fusedPoints.Length} points)");

            string fusedMeshPath = folder.PathJoin("fused_surface.res");
            written.Add(fusedMeshPath);
            Press("Estimate Depth from Footage…");
            var surfaceDialog = workspace.GetNode<ConfirmationDialog>("DepthSweepDialog");
            ((SpinBox)surfaceDialog.FindChild("DepthSweepNear", true, false)).Value = 2.5;
            ((SpinBox)surfaceDialog.FindChild("DepthSweepFar", true, false)).Value = 6.5;
            ((SpinBox)surfaceDialog.FindChild("DepthSweepSize", true, false)).Value = Width;
            var surfaceOutput = (OptionButton)surfaceDialog.FindChild("DepthSweepOutput", true, false);
            surfaceOutput.Select(2);
            surfaceOutput.EmitSignal(OptionButton.SignalName.ItemSelected, 2);
            ((SpinBox)surfaceDialog.FindChild("DepthFusionSpacing", true, false)).Value = spacing;
            surfaceDialog.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
            (await MeshPicker())._resolve(fusedMeshPath);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            using var fusedMesh = ResourceLoader.Load<ArrayMesh>(fusedMeshPath, cacheMode: ResourceLoader.CacheMode.Ignore);
            using var surfaceArrays = fusedMesh.SurfaceGetArrays(0);
            var surfacePoints = surfaceArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var surfaceNormals = surfaceArrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
            var surfaceIndices = surfaceArrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            var surfaceColors = surfaceArrays[(int)Mesh.ArrayType.Color].AsColorArray();
            Check(fusedMesh.SurfaceGetPrimitiveType(0) == Mesh.PrimitiveType.Triangles &&
                fusedMesh.SurfaceGetMaterial(0) is StandardMaterial3D { VertexColorUseAsAlbedo: true } &&
                surfaceIndices.Length > 600 && surfaceIndices.Distinct().Count() < surfaceIndices.Length &&
                surfacePoints.Count(point => Math.Abs(point.Z + 4) < .12) > surfacePoints.Length * .95 &&
                surfaceNormals.Count(normal => normal.Dot(Vector3.Back) > .8f) > surfacePoints.Length * .85 &&
                surfaceColors.Length == surfacePoints.Length && surfaceColors.Max(color => color.R) - surfaceColors.Min(color => color.R) > .25f,
                $"Fused depth samples produce a welded, colored triangle surface with calibrated normals ({surfaceIndices.Length / 3} triangles)");

            CheckAtlasVisibility();
            CheckAlignedDepthFusion();
            string texturedPath = folder.PathJoin("fused_texture.res");
            written.Add(texturedPath);
            Press("Estimate Depth from Footage…");
            var atlasDialog = workspace.GetNode<ConfirmationDialog>("DepthSweepDialog");
            ((SpinBox)atlasDialog.FindChild("DepthSweepNear", true, false)).Value = 2.5;
            ((SpinBox)atlasDialog.FindChild("DepthSweepFar", true, false)).Value = 6.5;
            ((SpinBox)atlasDialog.FindChild("DepthSweepSize", true, false)).Value = Width;
            var atlasOutput = (OptionButton)atlasDialog.FindChild("DepthSweepOutput", true, false);
            atlasOutput.Select(3);
            atlasOutput.EmitSignal(OptionButton.SignalName.ItemSelected, 3);
            ((SpinBox)atlasDialog.FindChild("DepthFusionSpacing", true, false)).Value = spacing;
            atlasDialog.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
            (await MeshPicker())._resolve(texturedPath);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            using var texturedMesh = ResourceLoader.Load<ArrayMesh>(texturedPath, cacheMode: ResourceLoader.CacheMode.Ignore);
            using var texturedArrays = texturedMesh.SurfaceGetArrays(0);
            var atlasUv = texturedArrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            var atlasVertices = texturedArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            using var bakedImage = (texturedMesh.SurfaceGetMaterial(0) as StandardMaterial3D)?.AlbedoTexture?.GetImage();
            bool sameSurface = atlasVertices.Length == surfaceIndices.Length &&
                atlasVertices.Where((point, index) => point.IsEqualApprox(surfacePoints[surfaceIndices[index]])).Count() ==
                atlasVertices.Length;
            Check(texturedMesh.SurfaceGetPrimitiveType(0) == Mesh.PrimitiveType.Triangles && sameSurface &&
                atlasUv.Length == atlasVertices.Length && bakedImage is { } && bakedImage.GetWidth() is > 512 and <= 4096,
                "The textured output saves the reconstructed geometry, unique atlas UV islands and an embedded texture");
            if (bakedImage != null)
            {
                var imageSize = (Vector2)bakedImage.GetSize();
                Color AtlasColor(Vector2 coord) => bakedImage.GetPixelv((Vector2I)(coord * imageSize));
                var colorsAtIslands = atlasUv.Where((_, index) => index % 3 == 0).Select(AtlasColor).ToArray();
                Check(colorsAtIslands.All(color => color.A > .99f) &&
                    colorsAtIslands.Max(color => color.R) - colorsAtIslands.Min(color => color.R) > .25f,
                    "Saved atlas islands carry opaque, varied projected footage colors");
            }

            await CheckAlignedDepthWorkflow(workspace, folder, written, MeshPicker);
            for (int i = 0; i < sparsePatch.Length; i++)
                workspace.document.reconstructed_points.Add(new Godot.Collections.Dictionary
                    { ["position"] = sparsePatch[i], ["track_id"] = $"proxy-fixture-{i}" });
            Press("Fit Planar Proxy…");
            var proxyDialog = workspace.GetNode<ConfirmationDialog>("FitPlaneProxy");
            Check(!proxyDialog.GetOkButton().Disabled && ((Label)proxyDialog.FindChild("ProxyPlaneFit", true, false))
                .Text.Contains("Fits 4 points"), "The planar proxy tool fits a wall and excludes an off-plane landmark");
            string proxyFile = folder.PathJoin("reference_plane.tres");
            written.Add(proxyFile);
            proxyDialog.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
            ulong previewDeadline = Time.GetTicksMsec() + 50_000;
            ConfirmationDialog? proxyPreview = null;
            while (Time.GetTicksMsec() < previewDeadline)
            {
                proxyPreview = workspace.GetChildren().OfType<ConfirmationDialog>()
                    .FirstOrDefault(window => window.Visible && !window.IsQueuedForDeletion() && window.Title == "Reconstruction Preview");
                if (proxyPreview != null) break;
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            Check(proxyPreview != null, "The fitted proxy opens its editable reconstruction preview");
            if (proxyPreview == null) throw new InvalidOperationException("The proxy preview did not open.");
            proxyPreview.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
            (await MeshPicker())._resolve(proxyFile);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            using var proxyMesh = ResourceLoader.Load<ArrayMesh>(proxyFile, cacheMode: ResourceLoader.CacheMode.Ignore);
            using var planeArrays = proxyMesh.SurfaceGetArrays(0);
            var planeVertices = planeArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            Check(planeVertices.Length == 4 && planeVertices.All(vertex => Math.Abs(vertex.Z + 2) < .0001f) &&
                planeArrays[(int)Mesh.ArrayType.Normal].AsVector3Array().All(normal => normal.Z > .999),
                "The reusable proxy is a camera-facing plane at the fitted location");
        }
        catch (Exception error) { _failures++; GD.PushError(error.ToString()); }
        finally
        {
            if (GodotObject.IsInstanceValid(workspace)) workspace!.QueueFree();
            // Let dialog continuations and native deferred deletions finish
            // before the renderer and its subviewports are shut down.
            for (int cleanup = 0; cleanup < 4; cleanup++)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            foreach (string path in written) DirAccess.RemoveAbsolute(path);
            DirAccess.RemoveAbsolute(folder);
            GD.Print($"MOTION_TRACKING checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }
}
