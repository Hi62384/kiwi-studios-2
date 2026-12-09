using System;
using System.Collections.Generic;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

internal sealed class FluidSecondaryVisual
{
    private const int Budget = 96;
    private MultiMeshInstance3D? _node;
    private StandardMaterial3D? _material;
    private long _signature = -1;

    private static Variant Get(Settings values, string key, Variant fallback = default) =>
        values.TryGetValue(key, out var value) ? value : fallback;

    internal void Clear()
    {
        _signature = -1;
        if (GodotObject.IsInstanceValid(_node))
            _node!.Multimesh.VisibleInstanceCount = 0;
    }

    internal void Update(KiwiFluidRuntime owner, Settings state, Settings values, float spacing)
    {
        float rawStrength = Get(values, "fluid_splash_detail", 0).AsSingle();
        float strength = float.IsFinite(rawStrength) ? Mathf.Clamp(rawStrength, 0, 1) : 0;
        if (strength <= 0 || !float.IsFinite(spacing) || spacing <= 0 || owner.content == null)
        {
            Clear();
            return;
        }

        long signature = GD.Hash(new GArray { state["points"], Get(state, "velocities"), Get(state, "fluid_ids"), Get(state, "fluid_foam"),
            Get(state, "fluid_density"), spacing, strength, Get(values, "fluid_color"), Get(values, "fluid_opacity") });
        if (_signature == signature)
            return;
        _signature = signature;
        var points = state["points"].AsVector3Array();
        var velocity = Get(state, "velocities", Array.Empty<Vector3>()).AsVector3Array();
        var ids = Get(state, "fluid_ids", Array.Empty<int>()).AsInt32Array();
        var foam = Get(state, "fluid_foam", Array.Empty<float>()).AsFloat32Array();
        var density = Get(state, "fluid_density", Array.Empty<float>()).AsFloat32Array();
        int limit = Math.Clamp((int)Math.Ceiling(Budget * strength), 1, Budget);
        var samples = new PriorityQueue<int, (float Score, long Tie)>();
        for (int i = 0; i < Math.Min(points.Length, velocity.Length); i++)
        {
            float speed = velocity[i].Length();
            float packing = i < density.Length ? density[i] : 1;
            float impact = i < foam.Length ? foam[i] : 0;
            if (!points[i].IsFinite() || !velocity[i].IsFinite() || !float.IsFinite(speed) ||
                !float.IsFinite(packing) || !float.IsFinite(impact)) continue;
            if (speed < .8f || (packing > .9f && impact < .22f))
                continue;
            float score = speed * Mathf.Max(1 - packing, impact * .6f);
            if (!float.IsFinite(score) || score <= 0) continue;
            samples.Enqueue(i, (score, -(long)(i < ids.Length ? ids[i] : i)));
            if (samples.Count > limit)
                samples.Dequeue();
        }
        if (samples.Count == 0)
        {
            if (GodotObject.IsInstanceValid(_node))
                _node!.Multimesh.VisibleInstanceCount = 0;
            return;
        }

        if (!GodotObject.IsInstanceValid(_node))
        {
            var geometry = new MultiMesh
            {
                Mesh = new SphereMesh { Radius = .5f, Height = 1, RadialSegments = 8, Rings = 4 },
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                InstanceCount = Budget
            };
            _material = new StandardMaterial3D { Roughness = .22f, Transparency = BaseMaterial3D.TransparencyEnum.Alpha };
            _node = new MultiMeshInstance3D
            {
                Name = "LiquidSplash", Multimesh = geometry, MaterialOverride = _material, TopLevel = true
            };
            owner.content.AddChild(_node);
            _node.GlobalTransform = Transform3D.Identity;
        }
        var color = Get(values, "fluid_color", new Color(.12f, .46f, .8f)).AsColor();
        _material!.AlbedoColor = new Color(color, color.A * Mathf.Clamp(Get(values, "fluid_opacity", .96).AsSingle(), 0, 1));
        var multi = _node!.Multimesh;
        int count = samples.Count;
        while (samples.TryDequeue(out int index, out var priority))
        {
            float diameter = spacing * (.10f + .15f * strength) * Mathf.Clamp(priority.Score, .45f, 1.5f);
            Vector3 size = new(diameter, diameter * Mathf.Clamp(velocity[index].Length() * .45f, 1, 2.5f), diameter);
            var basis = new Basis(new Quaternion(Vector3.Up, velocity[index].Normalized())) * Basis.FromScale(size);
            multi.SetInstanceTransform(samples.Count, new Transform3D(basis, points[index]));
        }
        multi.VisibleInstanceCount = count;
    }
}
