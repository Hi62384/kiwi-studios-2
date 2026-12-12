using Godot;
using System;

internal sealed class EnvironmentRainSplashes
{
    private const int Capacity = 256;
    private readonly MultiMesh _mesh;
    private int _count;
    private readonly float[] _buffer = new float[Capacity*16];
    private Vector3 _center;
    private bool _dirty;
    private readonly bool _hail;
    internal MultiMeshInstance3D Node { get; }

    internal EnvironmentRainSplashes(bool hail=false)
    {
        _hail=hail;
        using var material = new StandardMaterial3D
        {
            AlbedoColor = hail?new Color(.84f,.93f,1):new Color(.68f, .82f, .92f),
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            VertexColorUseAsAlbedo = true,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
        };
        using Mesh ring=hail?new SphereMesh{Radius=1,Height=2,RadialSegments=6,Rings=3,Material=material}:
            new TorusMesh { InnerRadius = .84f, OuterRadius = 1, Rings = 12, RingSegments = 5, Material = material };
        _mesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true,
            Mesh = ring, InstanceCount = Capacity, VisibleInstanceCount = 0,
            CustomAabb = new Aabb(-EnvironmentWeatherBatch.Extent / 2, EnvironmentWeatherBatch.Extent).Grow(5)
        };
        Node = new MultiMeshInstance3D
        {
            Name = hail?"Climate Hail Impacts":"Climate Rain Splashes", Multimesh = _mesh, TopLevel = true,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
    }

    internal void Begin(Vector3 center)
    {
        Node.GlobalPosition = center;
        _center = center;
        _count = 0;
        _dirty = true;
    }

    internal void Add(Vector3 impact, float elapsed, float variation, float strength)
    {
        float duration=_hail?.34f:.22f;
        if (_count >= Capacity || !impact.IsFinite() || !float.IsFinite(elapsed) || elapsed < 0 || elapsed >= duration || strength<=0) return;
        float age = elapsed / duration;
        if(_hail)
        {
            float pelletRadius=.037f*Mathf.Lerp(.65f,1.4f,variation);
            float angle=variation*Mathf.Tau*3.17f;
            float rise=Math.Max(0,4*age*(1-age)*.23f*strength);
            var offset=new Vector3(Mathf.Cos(angle)*elapsed*.9f,rise+pelletRadius,Mathf.Sin(angle)*elapsed*.9f);
            Write(Basis.FromScale(Vector3.One*pelletRadius),impact-_center+offset,Math.Clamp(strength,0,1)*(1-age));
            return;
        }
        float radius = Mathf.Lerp(.04f, .21f, age) * Mathf.Lerp(.7f, 1.3f, variation);
        var basis = Basis.FromScale(new Vector3(radius, .025f, radius));
        Write(basis,impact-_center+Vector3.Up*.025f,Math.Clamp(strength,0,1)*(1-age)*.8f);
    }

    private void Write(Basis basis,Vector3 position,float alpha)
    {
        int at=_count++*16;
        EnvironmentWeatherBatch.WriteTransform(_buffer,at,basis,position);
        _buffer[at+12]=_buffer[at+13]=_buffer[at+14]=1;
        _buffer[at+15]=alpha;
    }

    internal void Finish()
    {
        if(_dirty)
        {
            if(_count>0)
            {
                Array.Clear(_buffer,_count*16,_buffer.Length-_count*16);
                _mesh.Buffer=_buffer;
            }
            _dirty=false;
        }
        _mesh.VisibleInstanceCount = _count;
        Node.Visible = _count > 0;
    }

    internal void Hide() => Node.Hide();
}
