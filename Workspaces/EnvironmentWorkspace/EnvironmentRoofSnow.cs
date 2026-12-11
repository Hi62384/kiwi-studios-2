using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class EnvironmentRoofSnow
{
    internal const string RoofTag = "kiwi_weather_roof";
    private const int MaximumMeshes = 256;
    private readonly Dictionary<ulong, Entry> _entries = new();
    private readonly HashSet<ulong> _active = new();

    private sealed record Entry(MeshInstance3D Overlay, ShaderMaterial Material)
    {
        internal int Coverage = -1;
        internal Color Color;
        internal double Roughness = -1;
        internal double Thickness = -1;
    }

    internal void Begin() => _active.Clear();

    internal void Trim()
    {
        foreach (ulong key in _entries.Keys.Where(key => !_active.Contains(key)).ToArray())
        {
            var entry = _entries[key];
            if (GodotObject.IsInstanceValid(entry.Overlay)) entry.Overlay.Free();
            _entries.Remove(key);
        }
    }

    internal void Reset()
    {
        Begin();
        Trim();
    }

    internal static Vector3 ExposureProbe(MeshInstance3D roof, Vector3 center)
    {
        var pose = roof.GlobalTransform;
        var bounds = roof.GetAabb();
        float top = center.Y;
        for (int index = 0; index < 8; index++)
            top = Mathf.Max(top, (pose * bounds.GetEndpoint(index)).Y);
        return new Vector3(center.X, top + .05f, center.Z);
    }

    internal void Apply(MeshInstance3D source, Mesh mesh, int coverage, EnvironmentClimate climate)
    {
        if (coverage <= 0 || _active.Count >= MaximumMeshes) return;
        ulong id = source.GetInstanceId();
        if (!_entries.TryGetValue(id, out var entry) || !GodotObject.IsInstanceValid(entry.Overlay))
        {
            var overlay = new MeshInstance3D
            {
                Name = "Weather Snow", CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            overlay.SetMeta("kiwi_physics_excluded", true);
            var material = new ShaderMaterial { Shader = GD.Load<Shader>("res://Workspaces/EnvironmentWorkspace/roof_snow.gdshader") };
            overlay.MaterialOverride = material;
            source.AddChild(overlay);
            _entries[id] = entry = new Entry(overlay, material);
        }
        _active.Add(id);
        var snow = entry.Overlay;
        if (snow.Mesh != mesh) snow.Mesh = mesh;
        snow.Layers = source.Layers;
        snow.VisibilityRangeBegin = source.VisibilityRangeBegin;
        snow.VisibilityRangeBeginMargin = source.VisibilityRangeBeginMargin;
        snow.VisibilityRangeEnd = source.VisibilityRangeEnd;
        snow.VisibilityRangeEndMargin = source.VisibilityRangeEndMargin;
        snow.VisibilityRangeFadeMode = source.VisibilityRangeFadeMode;
        if (entry.Coverage == coverage && entry.Color == climate.ground_snow_color &&
            entry.Roughness == climate.ground_snow_roughness && entry.Thickness == climate.snow_shell_thickness) return;
        entry.Coverage = coverage;
        entry.Color = climate.ground_snow_color;
        entry.Roughness = climate.ground_snow_roughness;
        entry.Thickness = climate.snow_shell_thickness;
        entry.Material.SetShaderParameter("cover", coverage / 100f);
        entry.Material.SetShaderParameter("thickness", Mathf.Clamp(entry.Thickness, 0, .5));
        snow.ExtraCullMargin = (float)Math.Clamp(entry.Thickness, 0, .5);
        entry.Material.SetShaderParameter("snow_color", entry.Color);
        entry.Material.SetShaderParameter("snow_roughness", Mathf.Clamp(entry.Roughness, 0, 1));
    }
}
