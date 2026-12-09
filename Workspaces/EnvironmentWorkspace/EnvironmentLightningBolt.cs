using Godot;
using System;

internal sealed class EnvironmentLightningBolt
{
    private const int MainSegments = 16;
    private const int ForkSegments = 6;
    private readonly StandardMaterial3D _material = new() { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
    private readonly MultiMesh _mesh;
    private (long Seed, float Height)? _shape;
    internal MultiMeshInstance3D Node { get; }

    internal EnvironmentLightningBolt()
    {
        _mesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new CylinderMesh { TopRadius = 1, BottomRadius = 1, Height = 1, RadialSegments = 5, Rings = 0, Material = _material },
            InstanceCount = MainSegments + 3 * ForkSegments
        };
        Node = new MultiMeshInstance3D
        {
            Name = "Climate Bolt", Multimesh = _mesh, TopLevel = true,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
    }

    internal void Show(long seed, float height, Transform3D pose, Color color, float brightness)
    {
        if (_shape != (seed, height))
        {
            Build(seed, height);
            _shape = (seed, height);
        }
        Node.GlobalTransform = pose;
        float amount = Mathf.Clamp(.6f * brightness + .4f, .4f, 3);
        _material.AlbedoColor = new Color(color.R * amount, color.G * amount, color.B * amount);
        Node.Show();
    }

    private void Build(long seed, float height)
    {
        using var random = new RandomNumberGenerator { Seed = unchecked((ulong)seed) };
        var trunk = new Vector3[MainSegments + 1];
        Vector3 crown = new(height * random.RandfRange(-.17f, .17f), height, height * random.RandfRange(-.17f, .17f));
        float radius = Math.Max(.015f, height * .0024f);
        for (int i = 0; i <= MainSegments; i++)
        {
            float t = i / (float)MainSegments;
            float scatter = Math.Max(0, Mathf.Sin(t * Mathf.Pi)) * height * .063f;
            trunk[i] = crown.Lerp(Vector3.Zero, t) + new Vector3(random.RandfRange(-scatter, scatter), 0, random.RandfRange(-scatter, scatter));
            if (i > 0) Segment(i - 1, trunk[i - 1], trunk[i], radius * Mathf.Lerp(1, .3f, t));
        }
        for (int branch = 0; branch < 3; branch++)
        {
            var start = trunk[4 + branch * 3];
            float azimuth = random.RandfRange(0, Mathf.Tau);
            Vector3 finish = start + new Vector3(Mathf.Cos(azimuth), -.9f, Mathf.Sin(azimuth)) * (height * .18f);
            var last = start;
            for (int i = 1; i <= ForkSegments; i++)
            {
                float t = i / (float)ForkSegments;
                float scatter = Math.Max(0, Mathf.Sin(t * Mathf.Pi)) * height * .021f;
                var next = start.Lerp(finish, t) + new Vector3(random.RandfRange(-scatter, scatter), 0, random.RandfRange(-scatter, scatter));
                Segment(MainSegments + branch * ForkSegments + i - 1, last, next, radius * Mathf.Lerp(.45f, .1f, t));
                last = next;
            }
        }
    }

    private void Segment(int index, Vector3 start, Vector3 end, float radius)
        => _mesh.SetInstanceTransform(index, SegmentTransform(start, end, radius));

    internal static Transform3D SegmentTransform(Vector3 start, Vector3 end, float radius)
    {
        Vector3 direction = end - start;
        var basis = new Basis(new Quaternion(Vector3.Up, direction.Normalized())) *
            Basis.FromScale(new Vector3(radius, direction.Length() + radius, radius));
        return new Transform3D(basis, (start + end) * .5f);
    }
}
