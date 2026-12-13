using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

internal static class FootageLightPhotometry
{
    internal readonly record struct Match(Color Tint, double Energy, double Contrast);
    private static float Luminance(Vector3 rgb) => rgb.Dot(new Vector3(.2126f,.7152f,.0722f));
    private static float Linear(float s) => s <= .04045f ? s / 12.92f : MathF.Pow((s + .055f) / 1.055f, 2.4f);

    internal static Match? Estimate(byte[] image, Vector2I size, bool linearHalf, Vector2 lit, Vector2 shade,
        int radius, double ambientEnergy)
    {
        int stride = linearHalf ? 8 : 4;
        if (size.X <= 0 || size.Y <= 0 || (long)size.X * size.Y * stride != image.LongLength ||
            !lit.IsFinite() || !shade.IsFinite() || !double.IsFinite(ambientEnergy) || ambientEnergy <= 0) return null;
        radius = Math.Clamp(radius, 2, 32);
        var a = new Vector2I((int)MathF.Floor(lit.X * size.X), (int)MathF.Floor(lit.Y * size.Y));
        var b = new Vector2I((int)MathF.Floor(shade.X * size.X), (int)MathF.Floor(shade.Y * size.Y));
        if (Math.Abs(a.X-b.X) <= radius*2 && Math.Abs(a.Y-b.Y) <= radius*2) return null;
        var bright = Patch(a); var dark = Patch(b);
        if (bright == null || dark == null) return null;
        var direct = bright.Value - dark.Value;
        float ambient = Luminance(dark.Value), change = Luminance(direct);
        if (ambient < .004f || change <= Math.Max(.003f, ambient*.05f)) return null;
        // Negative channels indicate inconsistent materials, exposure or
        // strongly contaminated shadow measurements, not a negative light.
        if (Math.Min(direct.X, Math.Min(direct.Y,direct.Z)) < -change*.1f) return null;
        direct = new Vector3(Math.Max(0,direct.X),Math.Max(0,direct.Y),Math.Max(0,direct.Z));
        float peak = Math.Max(direct.X,Math.Max(direct.Y,direct.Z));
        if (peak <= 1e-6f) return null;
        double contrast = change/ambient;
        double energy = ambientEnergy*contrast;
        if (!double.IsFinite(energy)) return null;
        var color = direct/peak;
        return new Match(new Color(color.X,color.Y,color.Z,1).LinearToSrgb(),energy,contrast);

        Vector3? Patch(Vector2I center)
        {
            if (center.X-radius < 0 || center.Y-radius < 0 || center.X+radius >= size.X || center.Y+radius >= size.Y)
                return null;
            var reds = new List<float>(); var greens = new List<float>(); var blues = new List<float>();
            var luminance = new List<float>();
            int total = (radius*2+1)*(radius*2+1);
            for(int y=center.Y-radius;y<=center.Y+radius;y++)
            for(int x=center.X-radius;x<=center.X+radius;x++)
            {
                int at=(y*size.X+x)*stride;
                Vector3 rgb;
                if(linearHalf)
                {
                    var half = MemoryMarshal.Cast<byte,Half>(image.AsSpan(at,8));
                    if((float)half[3]<.95f)continue;
                    rgb = new Vector3((float)half[0],(float)half[1],(float)half[2]);
                    if(!rgb.IsFinite() || Math.Min(rgb.X,Math.Min(rgb.Y,rgb.Z))<0 ||
                        Math.Max(rgb.X,Math.Max(rgb.Y,rgb.Z))>=.97f)continue;
                }
                else
                {
                    if(image[at+3]<242 || image[at]>=250 || image[at+1]>=250 || image[at+2]>=250)continue;
                    rgb=new Vector3(Linear(image[at]/255f),Linear(image[at+1]/255f),Linear(image[at+2]/255f));
                }
                reds.Add(rgb.X); greens.Add(rgb.Y); blues.Add(rgb.Z); luminance.Add(Luminance(rgb));
            }
            if(reds.Count < total*.8) return null;
            reds.Sort();greens.Sort();blues.Sort();luminance.Sort();
            int mid=reds.Count/2;
            // Reject highly textured/mixed patches using a robust central
            // spread. A minority of outliers does not dominate the estimate.
            if(luminance[reds.Count*4/5]-luminance[reds.Count/5] > Math.Max(.012f,luminance[mid]*.20f)) return null;
            return new Vector3(reds[mid],greens[mid],blues[mid]);
        }
    }
}
