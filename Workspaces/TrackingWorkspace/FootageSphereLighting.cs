using Godot;
using System;
using System.Runtime.InteropServices;

internal static class FootageSphereLighting
{
    internal readonly record struct Match(Vector3 CameraDirection, Color Tint, double Energy, double RelativeError);

    // Fit ambient plus one distant light to a neutral matte sphere under weak
    // perspective. The inner disk avoids the silhouette and background.
    internal static Match? Estimate(byte[] frame, Vector2I size, bool linearHalf,
        Vector2 center, float radius, double ambientEnergy)
    {
        int stride = linearHalf ? 8 : 4;
        if (size.X <= 0 || size.Y <= 0 || (long)size.X * size.Y * stride != frame.LongLength ||
            !center.IsFinite() || !float.IsFinite(radius) || radius < 12 ||
            center.X < radius || center.Y < radius || center.X + radius >= size.X ||
            center.Y + radius >= size.Y || !double.IsFinite(ambientEnergy) || ambientEnergy <= 0)
            return null;

        var matrix = new double[4, 7];
        Span<double> basis = stackalloc double[4];
        Vector3 ambient = default, direction = default, direct = default;
        for (int iteration = 0; iteration < 5; iteration++)
        {
            Array.Clear(matrix);
            int total = 0, usable = 0;
            double squared = 0, sum = 0, sumSquared = 0;
            for (int row = -14; row <= 14; row++)
            for (int column = -14; column <= 14; column++)
            {
                int x = (int)MathF.Floor(center.X + column * radius / 16);
                int y = (int)MathF.Floor(center.Y + row * radius / 16);
                float nx = (x + .5f - center.X) / radius;
                float ny = (center.Y - y - .5f) / radius;
                float radial = nx * nx + ny * ny;
                if (radial > .80f) continue;
                total++;
                int offset = (y * size.X + x) * stride;
                Vector3 rgb;
                if (linearHalf)
                {
                    var channels = MemoryMarshal.Cast<byte, Half>(frame.AsSpan(offset, 8));
                    if (!Half.IsFinite(channels[3]) || (float)channels[3] < .95f) continue;
                    rgb = new Vector3((float)channels[0], (float)channels[1], (float)channels[2]);
                    if (!rgb.IsFinite() || rgb.X < 0 || rgb.Y < 0 || rgb.Z < 0 ||
                        Math.Max(rgb.X, Math.Max(rgb.Y, rgb.Z)) >= .99f) continue;
                }
                else
                {
                    if (frame[offset + 3] < 242 || frame[offset] >= 250 ||
                        frame[offset + 1] >= 250 || frame[offset + 2] >= 250) continue;
                    var color = new Color(frame[offset] / 255f, frame[offset + 1] / 255f,
                        frame[offset + 2] / 255f).SrgbToLinear();
                    rgb = new Vector3(color.R, color.G, color.B);
                }

                var normal = new Vector3(nx, ny, MathF.Sqrt(1 - radial));
                float luminance = Luminance(rgb);
                usable++;
                if (iteration == 4)
                {
                    Vector3 predicted = ambient + direct * Math.Max(0, normal.Dot(direction));
                    squared += (rgb - predicted).LengthSquared();
                    sum += luminance;
                    sumSquared += luminance * luminance;
                    continue;
                }

                // Estimate the ambient floor from the predicted unlit part.
                if (iteration > 0 && normal.Dot(direction) <= 0) normal = Vector3.Zero;
                basis[0] = 1;
                basis[1] = normal.X;
                basis[2] = normal.Y;
                basis[3] = normal.Z;
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j < 4; j++) matrix[i, j] += basis[i] * basis[j];
                    matrix[i, 4] += basis[i] * rgb.X;
                    matrix[i, 5] += basis[i] * rgb.Y;
                    matrix[i, 6] += basis[i] * rgb.Z;
                }
            }

            if (usable < total * .80 || usable < 64) return null;
            if (iteration == 4)
            {
                double variance = Math.Max(0, sumSquared / usable - Math.Pow(sum / usable, 2));
                double error = Math.Sqrt(squared / (usable * 3 * variance));
                float floor = Luminance(ambient);
                float peak = Math.Max(direct.X, Math.Max(direct.Y, direct.Z));
                if (variance < .000025 || !double.IsFinite(error) || error > .35 ||
                    floor < .004f || peak < .015f) return null;
                var tint = direct / peak;
                return new Match(direction, new Color(tint.X, tint.Y, tint.Z, 1).LinearToSrgb(),
                    ambientEnergy * Luminance(direct) / floor, error);
            }

            if (!Reduce(matrix)) return null;
            ambient = Row(0);
            var gradient = new Vector3(Luminance(Row(1)), Luminance(Row(2)), Luminance(Row(3)));
            if (gradient.LengthSquared() < .0001f || !gradient.IsFinite()) return null;
            direction = gradient.Normalized();
            direct = Row(1) * direction.X + Row(2) * direction.Y + Row(3) * direction.Z;
            if (iteration == 3 && (Math.Min(ambient.X, Math.Min(ambient.Y, ambient.Z)) < -.005f ||
                Math.Min(direct.X, Math.Min(direct.Y, direct.Z)) < -.005f)) return null;
            ambient = ambient.Max(Vector3.Zero);
            direct = direct.Max(Vector3.Zero);
        }

        return null;

        Vector3 Row(int i) => new((float)matrix[i, 4], (float)matrix[i, 5], (float)matrix[i, 6]);
    }

    private static float Luminance(Vector3 rgb) => rgb.Dot(new Vector3(.2126f, .7152f, .0722f));

    private static bool Reduce(double[,] matrix)
    {
        for (int column = 0; column < 4; column++)
        {
            int pivot = column;
            for (int row = column + 1; row < 4; row++)
                if (Math.Abs(matrix[row, column]) > Math.Abs(matrix[pivot, column])) pivot = row;
            double divisor = matrix[pivot, column];
            if (Math.Abs(divisor) < 1e-8) return false;
            for (int j = column; j < 7; j++)
            {
                (matrix[pivot, j], matrix[column, j]) = (matrix[column, j], matrix[pivot, j]);
                matrix[column, j] /= divisor;
            }
            for (int row = 0; row < 4; row++)
            {
                if (row == column) continue;
                double factor = matrix[row, column];
                for (int j = column; j < 7; j++) matrix[row, j] -= factor * matrix[column, j];
            }
        }
        return true;
    }
}
