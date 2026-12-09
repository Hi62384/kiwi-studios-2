using Godot;
using System;
using System.Collections.Generic;

/// <summary>Projects a source-space selection through the same triangle map used by the morph shader.</summary>
internal static class TransformationSplitProjection
{
    private readonly record struct Triangle(int A, int B, int C, Vector2 P, Vector2 Q, Vector2 R,
        float Denominator, int Left, int Right, int Top, int Bottom);
    internal static Image? ProjectView(KiwiTransformationRenderer renderer, string componentId, Image selection)
    {
        if (!renderer.views.TryGetValue(componentId, out var raw) || raw.VariantType != Variant.Type.Dictionary) return null;
        using var view = raw.AsGodotDictionary();
        if (!view.TryGetValue("node", out var nodeValue) || nodeValue.AsGodotObject() is not MeshInstance2D node ||
            !node.Visible || node.Mesh is not ArrayMesh mesh || mesh.GetSurfaceCount() != 1 ||
            node.Material is not ShaderMaterial material) return null;
        using var arrays = mesh.SurfaceGetArrays(0);
        if (arrays.Count <= (int)Mesh.ArrayType.Index || arrays[(int)Mesh.ArrayType.TexUV].VariantType != Variant.Type.PackedVector2Array ||
            arrays[(int)Mesh.ArrayType.Color].VariantType != Variant.Type.PackedColorArray ||
            arrays[(int)Mesh.ArrayType.Index].VariantType != Variant.Type.PackedInt32Array) return null;
        var source = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
        var colors = arrays[(int)Mesh.ArrayType.Color].AsColorArray();
        if (source.Length != colors.Length) return null;
        var target = new Vector2[colors.Length];
        if(!mesh.HasMeta("morph_delta_scale"))return null;
        var scaleValue=mesh.GetMeta("morph_delta_scale");
        if(scaleValue.VariantType!=Variant.Type.Vector2)return null;
        var deltaScale=scaleValue.AsVector2();
        if(!deltaScale.IsFinite()||deltaScale.X<0||deltaScale.Y<0)return null;
        for (int i = 0; i < colors.Length; i++)
        {
            float x=Mathf.Round(colors[i].R*255)*256+Mathf.Round(colors[i].B*255)-32768;
            float y=Mathf.Round(colors[i].G*255)*256+Mathf.Round(colors[i].A*255)-32768;
            target[i]=(source[i]+new Vector2(x*deltaScale.X,y*deltaScale.Y)/32767f).Clamp(Vector2.Zero,Vector2.One);
        }
        var yawValue=material.GetShaderParameter("yaw");
        Vector2 yaw=yawValue.VariantType==Variant.Type.Vector2?yawValue.AsVector2():Vector2.Zero;
        return Project(selection, source, target, arrays[(int)Mesh.ArrayType.Index].AsInt32Array(), node.Transform,
            material.GetShaderParameter("dimensions").AsVector2(), material.GetShaderParameter("morph").AsSingle(),
            material.GetShaderParameter("progress").AsSingle(), renderer.viewport.Size, yaw);
    }

    internal static Image? Project(Image selection, Vector2[] source, Vector2[] target, int[] triangles,
        Transform2D transform, Vector2 dimensions, float geometryProgress, float maskProgress, Vector2I canvas, Vector2 yaw=default)
    {
        if (selection == null || selection.IsEmpty() || source.Length < 3 || source.Length != target.Length ||
            triangles.Length < 3 || triangles.Length % 3 != 0 || canvas.X < 1 || canvas.Y < 1 ||
            (long)canvas.X * canvas.Y > 16777216 || !dimensions.IsFinite() || dimensions.X <= 0 || dimensions.Y <= 0 ||
            !transform.IsFinite() || !yaw.IsFinite() || !float.IsFinite(geometryProgress) || !float.IsFinite(maskProgress) ||
            source.Length>65536 || triangles.Length>393216) return null;
        foreach (int index in triangles) if ((uint)index >= (uint)source.Length) return null;
        static bool ValidUv(Vector2 point) => point.IsFinite() && point.X >= 0 && point.X <= 1 && point.Y >= 0 && point.Y <= 1;
        foreach (var point in source) if (!ValidUv(point)) return null;
        foreach (var point in target) if (!ValidUv(point)) return null;
        geometryProgress = Math.Clamp(geometryProgress, 0, 1);
        maskProgress = Math.Clamp(maskProgress, 0, 1);
        if((long)selection.GetWidth()*selection.GetHeight()>16777216)return null;
        using var converted=selection.GetFormat()==Image.Format.Rgba8?null:(Image)selection.Duplicate();
        converted?.Convert(Image.Format.Rgba8);
        var rgba=converted??selection;
        if (rgba.GetFormat() != Image.Format.Rgba8) return null;
        int width = rgba.GetWidth(), height = rgba.GetHeight();
        byte[] input = rgba.GetData();
        if (input.LongLength != (long)width * height * 4) return null;
        long candidatePixels = 0;
        var prepared = new List<Triangle>(triangles.Length / 3);

        float Coverage(Vector2 uv)
        {
            float x = uv.X * width - .5f, y = uv.Y * height - .5f;
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            float fx = x - x0, fy = y - y0;
            int ax = Math.Clamp(x0, 0, width - 1), bx = Math.Clamp(x0 + 1, 0, width - 1);
            int ay = Math.Clamp(y0, 0, height - 1), by = Math.Clamp(y0 + 1, 0, height - 1);
            float top = Mathf.Lerp(input[(ay * width + ax) * 4 + 3], input[(ay * width + bx) * 4 + 3], fx);
            float bottom = Mathf.Lerp(input[(by * width + ax) * 4 + 3], input[(by * width + bx) * 4 + 3], fx);
            return Mathf.Lerp(top, bottom, fy);
        }

        // Mirror the shader's yaw projection and perspective-correct
        // interpolation. Plain screen barycentrics select the wrong region
        // on a rotated drawing, especially near the foreshortened edge.
        var vertices=new Vector2[source.Length];
        var weights=new float[source.Length];
        double cy=Math.Cos(yaw.Y),sy=Math.Sin(yaw.Y),cx=Math.Cos(yaw.X),sx=Math.Sin(yaw.X);
        double dx=-sy*.5,dy=cy*sx*.5,fit=1+(Math.Abs(dx)+Math.Abs(dy))*.5;
        for(int i=0;i<vertices.Length;i++)
        {
            var p=source[i].Lerp(target[i],geometryProgress)-Vector2.One*.5f;
            double w=1+dx*p.X+dy*p.Y;
            if(!double.IsFinite(w)||w<=0)return null;
            weights[i]=(float)(1/w);
            var projected=new Vector2((float)((cy*p.X+sy*sx*p.Y)/w/fit+.5),
                (float)(cx*p.Y/w/fit+.5))*dimensions;
            vertices[i]=transform*projected;
            if(!vertices[i].IsFinite())return null;
        }

        for (int triangle = 0; triangle < triangles.Length; triangle += 3)
        {
            int ia = triangles[triangle], ib = triangles[triangle + 1], ic = triangles[triangle + 2];
            Vector2 a=vertices[ia],b=vertices[ib],c=vertices[ic];
            if (!a.IsFinite() || !b.IsFinite() || !c.IsFinite()) return null;
            float denominator = (b - a).Cross(c - a);
            if (!float.IsFinite(denominator) || Math.Abs(denominator) < 1e-12f) continue;
            int left = (int)Math.Clamp(Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X))), 0, canvas.X - 1);
            int right = (int)Math.Clamp(Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X))), 0, canvas.X);
            int top = (int)Math.Clamp(Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))), 0, canvas.Y - 1);
            int bottom = (int)Math.Clamp(Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y))), 0, canvas.Y);
            // Most triangles cover only a handful of pixels. A severely folded
            // mesh can instead make thousands of triangle bounds cover the
            // entire canvas; cap that pathological work before it locks the UI.
            candidatePixels += (long)Math.Max(0, right - left) * Math.Max(0, bottom - top);
            if (candidatePixels > 100_000_000) return null;
            prepared.Add(new Triangle(ia, ib, ic, a, b, c, denominator, left, right, top, bottom));
        }
        // Check the entire work budget before rasterizing any pixels; a
        // heavily folded mapping should fail promptly instead of spending
        // the budget on earlier triangles and only then reporting failure.
        byte[] output = new byte[canvas.X * canvas.Y * 4];
        foreach (var triangle in prepared)
        {
            int ia = triangle.A, ib = triangle.B, ic = triangle.C;
            Vector2 a = triangle.P, b = triangle.Q, c = triangle.R;
            float denominator = triangle.Denominator;
            for (int y = triangle.Top; y < triangle.Bottom; y++) for (int x = triangle.Left; x < triangle.Right; x++)
            {
                Vector2 p = new(x + .5f, y + .5f);
                float wb = (p - a).Cross(c - a) / denominator;
                float wc = (b - a).Cross(p - a) / denominator;
                float wa = 1 - wb - wc;
                if (wa < -1e-5f || wb < -1e-5f || wc < -1e-5f) continue;
                wa*=weights[ia];wb*=weights[ib];wc*=weights[ic];
                float total=wa+wb+wc;
                if(total<=0||!float.IsFinite(total))continue;
                Vector2 uvA = (source[ia] * wa + source[ib] * wb + source[ic] * wc)/total;
                Vector2 uvB = (target[ia] * wa + target[ib] * wb + target[ic] * wc)/total;
                int offset = (y * canvas.X + x) * 4;
                output[offset] = output[offset + 1] = output[offset + 2] = 255;
                output[offset + 3] = (byte)Math.Clamp((int)Math.Round(Mathf.Lerp(Coverage(uvA), Coverage(uvB), maskProgress)), 0, 255);
            }
        }
        return Image.CreateFromData(canvas.X, canvas.Y, false, Image.Format.Rgba8, output);
    }
}
