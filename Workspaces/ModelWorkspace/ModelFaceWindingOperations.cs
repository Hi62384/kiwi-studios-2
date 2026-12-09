using Godot;
using System;
using System.Collections.Generic;

internal static class ModelFaceWindingOperations
{
    internal static void Flip(Resource mesh, HashSet<int>? selectedFaces = null)
    {
        var rawFaces = mesh.Get("faces");
        var rawUv = mesh.Get("uv");
        if (rawFaces.VariantType != Variant.Type.Array || rawUv.VariantType != Variant.Type.Array) return;
        var faces = rawFaces.AsGodotArray();
        var uv = rawUv.AsGodotArray();
        var rawNormals = mesh.Get("corner_normals");
        var normals = rawNormals.VariantType == Variant.Type.Array ? rawNormals.AsGodotArray() : null;
        var rawColors = mesh.Get("corner_colors");
        var colors = rawColors.VariantType == Variant.Type.Array ? rawColors.AsGodotArray() : null;
        var rawPins = mesh.Get("uv_pins");
        byte[] pins = rawPins.VariantType == Variant.Type.PackedByteArray ? rawPins.AsByteArray() : Array.Empty<byte>();
        int pinOffset = 0;
        for (int faceIndex = 0; faceIndex < faces.Count; faceIndex++)
        {
            int[] indices = faces[faceIndex].AsInt32Array();
            int cornerCount = indices.Length;
            if (selectedFaces == null || selectedFaces.Contains(faceIndex))
            {
                Array.Reverse(indices);
                faces[faceIndex] = indices;
                if (faceIndex < uv.Count && uv[faceIndex].VariantType == Variant.Type.PackedVector2Array)
                {
                    Vector2[] coordinates = uv[faceIndex].AsVector2Array();
                    Array.Reverse(coordinates);
                    uv[faceIndex] = coordinates;
                }
                if (normals != null && faceIndex < normals.Count && normals[faceIndex].VariantType == Variant.Type.PackedVector3Array)
                {
                    Vector3[] values = normals[faceIndex].AsVector3Array();
                    if (values.Length == cornerCount)
                    {
                        Array.Reverse(values);
                        for (int corner = 0; corner < values.Length; corner++) values[corner] = -values[corner];
                        normals[faceIndex] = values;
                    }
                }
                if (colors != null && faceIndex < colors.Count && colors[faceIndex].VariantType == Variant.Type.PackedColorArray)
                {
                    Color[] values = colors[faceIndex].AsColorArray();
                    if (values.Length == cornerCount)
                    {
                        Array.Reverse(values);
                        colors[faceIndex] = values;
                    }
                }
                if (pinOffset >= 0 && pinOffset + cornerCount <= pins.Length)
                {
                    Array.Reverse(pins, pinOffset, cornerCount);
                }
            }
            pinOffset = checked(pinOffset + cornerCount);
        }
        if (rawPins.VariantType == Variant.Type.PackedByteArray) mesh.Set("uv_pins", pins);
    }
}
