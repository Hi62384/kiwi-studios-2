using Godot;
using System;
using System.Linq;

internal static class FootageCameraCalibration
{
    internal enum ProjectionModel { Rectilinear, Fisheye }

    internal readonly record struct Intrinsics(double VerticalFov, double Aspect, Vector2 Principal,
        double K1 = 0, double K2 = 0, double P1 = 0, double P2 = 0, ProjectionModel Model = ProjectionModel.Rectilinear)
    {
        public double Fy => .5 / Math.Tan(VerticalFov * Math.PI / 360);
        public double Fx => Fy / Aspect;
        public bool HasDistortion => Model == ProjectionModel.Fisheye || K1 != 0 || K2 != 0 || P1 != 0 || P2 != 0;
    }

    internal readonly record struct Calibration(Transform3D Camera, double ReprojectionError);
    private static readonly Basis OpticalToGodot = new(Vector3.Right, Vector3.Down, Vector3.Forward);
    private static readonly Vector2 InvalidPixel = new(float.NaN, float.NaN);

    internal static bool Valid(Intrinsics lens) => lens.VerticalFov is >= 5 and <= 170 && lens.Aspect is >= .05 and <= 20
        && lens.Principal.IsFinite() && double.IsFinite(lens.K1) && double.IsFinite(lens.K2) &&
        double.IsFinite(lens.P1) && double.IsFinite(lens.P2) &&
        (lens.Model == ProjectionModel.Rectilinear || lens.Model == ProjectionModel.Fisheye && lens.P1 == 0 && lens.P2 == 0);

    // Camera-Z depths are expressed in world units only for a rigid, right-handed
    // camera frame. A scaled, reflected or sheared basis silently changes depth.
    internal static bool ValidCamera(Transform3D camera)
    {
        if (!camera.IsFinite()) return false;
        var b = camera.Basis;
        const float tolerance = .005f;
        return Math.Abs(b.Determinant() - 1) < tolerance &&
            Math.Abs(b.X.LengthSquared() - 1) < tolerance &&
            Math.Abs(b.Y.LengthSquared() - 1) < tolerance &&
            Math.Abs(b.Z.LengthSquared() - 1) < tolerance &&
            Math.Abs(b.X.Dot(b.Y)) < tolerance &&
            Math.Abs(b.X.Dot(b.Z)) < tolerance &&
            Math.Abs(b.Y.Dot(b.Z)) < tolerance;
    }

    private static Vector2 Ray(Intrinsics lens, Vector2 point)
    {
        var distorted = (point - lens.Principal) / new Vector2((float)lens.Fx, (float)lens.Fy);
        if (lens.Model == ProjectionModel.Fisheye) return InverseFisheye(lens, distorted);
        if (lens.P1 != 0 || lens.P2 != 0) return InverseOffsetLens(lens, distorted);
        return InverseRadial(lens, distorted);
    }

    private static Vector2 InverseRadial(Intrinsics lens, Vector2 distorted)
    {
        if (lens.K1 == 0 && lens.K2 == 0) return distorted;
        double observed = distorted.Length();
        if (!double.IsFinite(observed)) return InvalidPixel;
        if (observed < 1e-8) return distorted;
        double maximum = Math.Sqrt(MonotonicRadiusSquared(lens));
        double low = 0, high = Math.Min(Math.Max(1, observed), maximum);
        while (high < maximum && high < 1e6 && RadialDistance(lens, high) < observed)
            high = Math.Min(maximum, high * 2);
        if (RadialDistance(lens, high) < observed - 1e-8) return InvalidPixel;

        // Newton converges quickly for ordinary lenses. The bracket keeps the
        // inverse on the physical branch of a strongly distorted lens.
        double radius = Math.Min(observed, high);
        for (int step = 0; step < 30; step++)
        {
            double error = RadialDistance(lens, radius) - observed;
            if (Math.Abs(error) <= 1e-8 * Math.Max(1, observed)) break;
            if (error > 0) high = radius; else low = radius;
            double square = radius * radius;
            double derivative = 1 + 3 * lens.K1 * square + 5 * lens.K2 * square * square;
            double next = radius - error / derivative;
            radius = next > low && next < high ? next : (low + high) * .5;
        }
        return distorted * (float)(radius / observed);
    }

    private static Vector2 InverseOffsetLens(Intrinsics lens, Vector2 observed)
    {
        if (!observed.IsFinite()) return InvalidPixel;
        double maximum = MonotonicRadiusSquared(lens);
        var seed = InverseRadial(lens, observed);
        if (!seed.IsFinite()) seed = observed.LimitLength((float)Math.Sqrt(maximum) * .9f);
        double x = seed.X, y = seed.Y;
        for (int i = 0; i < 20; i++)
        {
            Offset(lens, x, y, out double u, out double v, out double du, out double cross, out double dv);
            double errorX = u - observed.X, errorY = v - observed.Y;
            double error = errorX * errorX + errorY * errorY;
            double determinant = du * dv - cross * cross;
            if (determinant <= 1e-10 || du <= 0 || dv <= 0 || !double.IsFinite(error)) return InvalidPixel;
            if (error < 1e-16) return new Vector2((float)x, (float)y);
            double stepX = (dv * errorX - cross * errorY) / determinant;
            double stepY = (du * errorY - cross * errorX) / determinant;
            bool moved = false;
            for (double amount = 1; amount >= .03125; amount *= .5)
            {
                double a = x - stepX * amount, b = y - stepY * amount;
                if (a * a + b * b > maximum) continue;
                Offset(lens, a, b, out double nextU, out double nextV, out double nextDu, out double nextCross, out double nextDv);
                if (nextDu <= 0 || nextDv <= 0 || nextDu * nextDv <= nextCross * nextCross) continue;
                double deltaX = nextU - observed.X, deltaY = nextV - observed.Y;
                if (deltaX * deltaX + deltaY * deltaY >= error) continue;
                x = a;
                y = b;
                moved = true;
                break;
            }
            if (!moved) return InvalidPixel;
        }
        return InvalidPixel;
    }

    private static void Offset(Intrinsics lens, double x, double y, out double u, out double v,
        out double du, out double cross, out double dv)
    {
        double radius = x * x + y * y;
        double scale = 1 + lens.K1 * radius + lens.K2 * radius * radius;
        double slope = lens.K1 + 2 * lens.K2 * radius;
        u = x * scale + 2 * lens.P1 * x * y + lens.P2 * (radius + 2 * x * x);
        v = y * scale + lens.P1 * (radius + 2 * y * y) + 2 * lens.P2 * x * y;
        du = scale + 2 * x * x * slope + 2 * lens.P1 * y + 6 * lens.P2 * x;
        cross = 2 * x * y * slope + 2 * lens.P1 * x + 2 * lens.P2 * y;
        dv = scale + 2 * y * y * slope + 6 * lens.P1 * y + 2 * lens.P2 * x;
    }

    private static double RadialDistance(Intrinsics lens, double radius)
    {
        double square = radius * radius;
        return radius * (1 + lens.K1 * square + lens.K2 * square * square);
    }

    private static double MonotonicRadiusSquared(Intrinsics lens)
    {
        double linear = 3 * lens.K1, quadratic = 5 * lens.K2;
        double discriminant = linear * linear - 4 * quadratic;
        if (quadratic < 0 || linear < 0 && discriminant > 0)
            return 2 / (Math.Sqrt(discriminant) - linear);
        return double.PositiveInfinity;
    }

    // The angular fisheye polynomial uses theta in place of pinhole radius.
    // https://docs.opencv.org/4.9.0/db/d58/group__calib3d__fisheye.html
    private static double MaximumFisheyeAngle(Intrinsics lens) =>
        Math.Min(Math.PI / 2 - 1e-5, Math.Sqrt(MonotonicRadiusSquared(lens)));

    private static Vector2 InverseFisheye(Intrinsics lens, Vector2 point)
    {
        double measured = point.Length();
        if (!double.IsFinite(measured)) return InvalidPixel;
        if (measured < 1e-8) return point;
        if (lens.K1 == 0 && lens.K2 == 0)
            return measured < MaximumFisheyeAngle(lens) ? point * (float)(Math.Tan(measured) / measured) : InvalidPixel;
        double low = 0, high = MaximumFisheyeAngle(lens);
        if (measured >= RadialDistance(lens, high)) return InvalidPixel;
        double angle = Math.Clamp(measured, low, high);
        for (int i = 0; i < 24; i++)
        {
            double error = RadialDistance(lens, angle) - measured;
            if (Math.Abs(error) <= 1e-8) break;
            if (error < 0) low = angle;
            else high = angle;
            double squared = angle * angle;
            double candidate = angle - error / (1 + 3 * lens.K1 * squared + 5 * lens.K2 * squared * squared);
            angle = candidate > low && candidate < high ? candidate : (low + high) * .5;
        }
        return point * (float)(Math.Tan(angle) / measured);
    }

    internal static Vector2 Project(Intrinsics lens, Transform3D camera, Vector3 world)
        => ProjectCameraSpace(lens, camera.AffineInverse() * world);

    internal static Vector2 ProjectCameraSpace(Intrinsics lens, Vector3 cameraPoint)
    {
        var view = OpticalToGodot * cameraPoint;
        if (view.Z <= .00001f) return new Vector2(float.NaN, float.NaN);
        var ray = new Vector2(view.X, view.Y) / view.Z;
        return Distort(lens, lens.Principal + ray * new Vector2((float)lens.Fx, (float)lens.Fy));
    }

    internal static Vector3 WorldRay(Intrinsics lens, Transform3D camera, Vector2 pixel)
    {
        var point = Ray(lens, pixel);
        return (camera.Basis * new Vector3(point.X, -point.Y, -1)).Normalized();
    }

    internal static Vector2 Distort(Intrinsics lens, Vector2 pixel)
    {
        if (!lens.HasDistortion) return pixel;
        var focal = new Vector2((float)lens.Fx, (float)lens.Fy);
        var offset = (pixel - lens.Principal) / focal;
        if (lens.Model == ProjectionModel.Fisheye)
        {
            double radius = offset.Length();
            if (!double.IsFinite(radius)) return InvalidPixel;
            if (radius < 1e-8) return pixel;
            double angle = Math.Atan(radius);
            if (angle >= MaximumFisheyeAngle(lens)) return InvalidPixel;
            return lens.Principal + offset * (float)(RadialDistance(lens, angle) / radius) * focal;
        }
        double r2 = offset.LengthSquared();
        if (r2 > MonotonicRadiusSquared(lens)) return InvalidPixel;
        if (lens.P1 != 0 || lens.P2 != 0)
        {
            Offset(lens, offset.X, offset.Y, out double u, out double v, out double du, out double cross, out double dv);
            return du > 0 && dv > 0 && du * dv > cross * cross && double.IsFinite(u) && double.IsFinite(v) ?
                lens.Principal + new Vector2((float)u, (float)v) * focal : InvalidPixel;
        }
        float factor = (float)(1 + lens.K1 * r2 + lens.K2 * r2 * r2);
        return factor > 0 && float.IsFinite(factor) ? lens.Principal + offset * focal * factor : new Vector2(float.NaN, float.NaN);
    }

    internal static Vector2 Undistort(Intrinsics lens, Vector2 pixel) =>
        lens.Principal + Ray(lens, pixel) * new Vector2((float)lens.Fx, (float)lens.Fy);

    internal static Calibration? Solve(Intrinsics lens, Vector2 dimensions, Vector2[] corners)
    {
        if (!Valid(lens) || !dimensions.IsFinite() || dimensions.X <= .001f || dimensions.Y <= .001f
            || corners.Length != 4 || corners.Any(point => !point.IsFinite())) return null;
        var half = dimensions * .5f;
        var board = new[] { new Vector2(-half.X, half.Y), half, new Vector2(half.X, -half.Y), -half };
        var pairs = board.Zip(corners, (point, observed) => new FootagePlanarSolver.PointPair(point, Ray(lens, observed)));
        if (FootagePlanarSolver.Solve(pairs, .001) is not { } solved) return null;
        return CameraFromHomography(lens, solved.Matrix, board, corners);
    }

    internal static Calibration? SolveGrid(Intrinsics lens, Vector2[] positions, Vector2[] pixels)
    {
        if (!Valid(lens) || positions.Length != pixels.Length || pixels.Length < 6) return null;
        var pairs = new FootagePlanarSolver.PointPair[pixels.Length];
        for (int i = 0; i < pixels.Length; i++)
        {
            var ray = Ray(lens, pixels[i]);
            if (!ray.IsFinite() || !positions[i].IsFinite()) return null;
            pairs[i] = new FootagePlanarSolver.PointPair(positions[i], ray);
        }
        var fit = FootagePlanarSolver.Fit(pairs);
        return fit == null ? null : CameraFromHomography(lens, fit, positions, pixels);
    }

    private static Calibration? CameraFromHomography(Intrinsics lens, double[] h, Vector2[] board, Vector2[] corners)
    {
        var x = new Vector3((float)h[0], (float)h[3], (float)h[6]);
        var y = new Vector3((float)h[1], (float)h[4], (float)h[7]);
        var t = new Vector3((float)h[2], (float)h[5], (float)h[8]);
        float scale = 2 / Math.Max(.00001f, x.Length() + y.Length());
        if (t.Z < 0) scale = -scale;
        t *= scale;
        x = (x * scale).Normalized();
        y = (y * scale - x * (x.Dot(y) * scale)).Normalized();
        var z = x.Cross(y).Normalized();
        if (z.LengthSquared() < .9f || t.Z < .001f) return null;
        var camera = new Transform3D(OpticalToGodot * new Basis(x, y, z), OpticalToGodot * t).AffineInverse();
        double error = Math.Sqrt(board.Zip(corners, (point, pixel) =>
            Project(lens, camera, new Vector3(point.X, point.Y, 0)).DistanceSquaredTo(pixel)).Average());
        return double.IsFinite(error) && error < .025 ? new Calibration(camera, error) : null;
    }

    internal static float DepthAt(Intrinsics lens, Transform3D camera, Vector2 pixel)
    {
        var unit = Ray(lens, pixel);
        var direction = camera.Basis * new Vector3(unit.X, -unit.Y, -1);
        if (Math.Abs(direction.Z) < 1e-6f) return float.PositiveInfinity;
        float depth = -camera.Origin.Z / direction.Z;
        return depth > 0 ? depth : float.PositiveInfinity;
    }
}
