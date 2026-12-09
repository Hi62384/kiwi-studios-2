using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

internal sealed class PowderBulkSurface
{
    private const int MaximumGrains = 4096;
    private readonly FluidSurfaceOperations _mesher = new();
    private MeshInstance3D? _view;
    private (long State, double Reach, double Level)? _key;
    private bool _showGrains = true;
    private string _warning = "";
    internal string Warning => _warning;
    internal bool GrainsVisible => _showGrains;

    internal ArrayMesh? Snapshot()
    {
        if (_view is not { Visible: true, Mesh: ArrayMesh source } ||
            source.GetSurfaceCount() == 0 || source.SurfaceGetArrayLen(0) > KiwiPhysicsMeshSnapshot.MaxVertices)
            return null;
        var output = (ArrayMesh)source.Duplicate();
        if (_view.MaterialOverride is { } material)
        {
            var finish = (Material)material.Duplicate(true);
            for (int surface = 0; surface < output.GetSurfaceCount(); surface++)
                output.SurfaceSetMaterial(surface, finish);
        }
        return output;
    }

    internal void SetMaterial(Material? material)
    {
        if (GodotObject.IsInstanceValid(_view)) _view!.MaterialOverride = material;
    }

    internal void Clear(KiwiPowderRuntime owner)
    {
        _key = null;
        _warning = "";
        if (GodotObject.IsInstanceValid(_view))
        {
            _view!.Mesh = null;
            _view.Hide();
        }
        SetGrainsVisible(owner, true);
    }

    internal void Update(KiwiPowderRuntime owner, Vector3[] points, float[] radii, Settings visual, long state, byte[]? phase = null)
    {
        int mode = visual.TryGetValue("powder_bulk_mode", out var selected) ? selected.AsInt32() : 0;
        if (mode is not (1 or 2) || points.Length == 0)
        {
            if (_key.HasValue || _warning.Length > 0) Clear(owner);
            return;
        }
        double reach = FiniteSetting(visual, "powder_bulk_reach", 2.2, 1.2, 3.2);
        double level = FiniteSetting(visual, "powder_bulk_level", .3, .05, 1.5);
        var key = (state, reach, level);
        if (_key != key)
        {
            _key = key;
            _warning = "";
            int airborne = 0;
            if (phase != null) foreach (byte value in phase) if (value == 2) airborne++;
            if (airborne > 0 && phase!.Length == points.Length && radii.Length == points.Length)
            {
                int solidCount = points.Length - airborne;
                // Airborne particles should not become a floating liquid-like surface.
                if (solidCount == 0)
                {
                    if (GodotObject.IsInstanceValid(_view)) _view!.Hide();
                }
                else if (solidCount <= MaximumGrains)
                {
                    var settledPoints = new Vector3[solidCount];
                    var settledRadii = new float[solidCount];
                    for (int i = 0, next = 0; i < points.Length; i++)
                    {
                        if (phase[i] == 2) continue;
                        settledPoints[next] = points[i];
                        settledRadii[next++] = radii[i];
                    }
                    Rebuild(owner, settledPoints, settledRadii, (float)reach, level);
                }
                else Rebuild(owner, points, radii, (float)reach, level);
            }
            else Rebuild(owner, points, radii, (float)reach, level);
        }
        // Retain particle instances while a dust plume is present, including
        // in surface-only mode. The bulk mesh contains only supported grains.
        SetGrainsVisible(owner, mode != 1 || _view?.Visible != true || phase != null && Array.IndexOf(phase, (byte)2) >= 0);
    }

    private void Rebuild(KiwiPowderRuntime owner, Vector3[] points, float[] radii, float reach, double level)
    {
        if (GodotObject.IsInstanceValid(_view)) _view!.Hide();
        if (points.Length > MaximumGrains || points.Length != radii.Length)
        {
            _warning = $"Bulk surface supports up to {MaximumGrains:N0} grains. Showing individual grains.";
            return;
        }
        var support = new float[radii.Length];
        float largest = 0;
        double sum = 0;
        for (int i = 0; i < radii.Length; i++)
        {
            if (!points[i].IsFinite() || !float.IsFinite(radii[i]) || radii[i] <= 0) return;
            support[i] = radii[i] * reach;
            largest = Math.Max(largest, support[i]);
            sum += radii[i];
        }
        double cell = Math.Max(.001, Math.Max(sum / radii.Length * .8, largest / 5));
        using var settings = new Settings { ["cell"] = cell, ["spacing"] = cell, ["fluid_surface_level"] = level };
        using var sampled = _mesher.Build(points, Array.Empty<float>(), settings, support, 48000);
        var mesh = sampled["mesh"].As<ArrayMesh>();
        if (mesh == null || mesh.GetSurfaceCount() == 0)
        {
            if (sampled["error"].AsString().Length > 0)
                _warning = "Bulk surface exceeded its mesh budget. Showing individual grains.";
            return;
        }
        if (!GodotObject.IsInstanceValid(_view))
        {
            _view = new MeshInstance3D { Name = "PowderBulkSurface", TopLevel = true };
            _view.SetMeta("kiwi_physics_excluded", true);
            owner.content!.AddChild(_view);
            _view.GlobalTransform = Transform3D.Identity;
            _view.MaterialOverride = owner.grains?.MaterialOverride ?? owner.grain_material;
        }
        _view!.Mesh = mesh;
        _view.Show();
    }

    private void SetGrainsVisible(KiwiPowderRuntime owner, bool visible)
    {
        if (_showGrains == visible) return;
        _showGrains = visible;
        foreach (var batch in owner.batches) batch.Visible = visible;
    }

    private static double FiniteSetting(Settings values, string key, double fallback, double minimum, double maximum)
    {
        double value = values.TryGetValue(key, out var setting) ? setting.AsDouble() : fallback;
        return double.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;
    }
}
