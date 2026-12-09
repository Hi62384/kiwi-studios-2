using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

internal sealed class ParticleForceVolume
{
    private GpuParticlesAttractor3D? _native;
    private int _shape = -1;
    private string _texturePath = "";
    private ulong _textureStamp;
    private ulong _textureChecked;
    private ulong _textureRetryAt;
    private bool _textureExists;
    private (float Angular, float Radial, float Rise)? _vortex;

    internal void Apply(Node3D holder, Settings values)
    {
        if (RenderingServer.GetCurrentRenderingMethod() != "forward_plus") return;
        float Field(string key, float fallback, float minimum, float maximum)
        {
            float value = values.GetValueOrDefault(key, fallback).AsSingle();
            return float.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;
        }
        int type = Math.Clamp(values.GetValueOrDefault("force_shape", 0).AsInt32(), 0, 3);
        if (type != _shape || _native == null || !GodotObject.IsInstanceValid(_native))
        {
            if (_native is { } old && GodotObject.IsInstanceValid(old))
            {
                holder.RemoveChild(old);
                old.QueueFree();
            }
            _native = type switch
            {
                0 => new GpuParticlesAttractorSphere3D(),
                1 => new GpuParticlesAttractorBox3D(),
                _ => new GpuParticlesAttractorVectorField3D()
            };
            _native.Name = "ParticleForce";
            holder.AddChild(_native);
            _shape = type;
            _texturePath = "";
            _textureStamp = 0;
            _textureChecked = 0;
            _textureRetryAt = 0;
            _textureExists = false;
            _vortex = null;
        }
        var dimensions = values.GetValueOrDefault("force_size", Vector3.One * 4).AsVector3();
        Vector3 size = dimensions.IsFinite() ? dimensions.Abs().Clamp(Vector3.One * .01f, Vector3.One * 10000) : Vector3.One * 4;
        _native.Strength = Field("force_strength", 5, -10000, 10000);
        _native.Attenuation = Field("force_falloff", 1, 0, 16);
        _native.Directionality = type < 2 ? Field("force_directional", 0, 0, 1) : 0;
        bool enabled = values.GetValueOrDefault("force_enabled", true).AsBool();
        switch (_native)
        {
            case GpuParticlesAttractorSphere3D sphere:
                sphere.Radius = Field("force_radius", 3, .01f, 10000);
                break;
            case GpuParticlesAttractorBox3D box:
                box.Size = size;
                break;
            case GpuParticlesAttractorVectorField3D vector:
                vector.Size = size;
                vector.Attenuation = Math.Max(.01f, vector.Attenuation);
                if (type == 2)
                {
                    string path = values.GetValueOrDefault("force_texture", "").AsString();
                    ulong now = Time.GetTicksMsec();
                    if (path != _texturePath || now - _textureChecked >= 500)
                    {
                        bool exists = path.Length > 0 && ResourceLoader.Exists(path);
                        ulong stamp = exists && Godot.FileAccess.FileExists(path) ? Godot.FileAccess.GetModifiedTime(path) : 0;
                        if (path != _texturePath || exists != _textureExists || stamp != _textureStamp ||
                            exists && vector.Texture == null && now >= _textureRetryAt)
                        {
                            _texturePath = path;
                            _textureExists = exists;
                            _textureStamp = stamp;
                            vector.Texture = exists ? ResourceLoader.Load(path, "", ResourceLoader.CacheMode.Ignore) as Texture3D : null;
                            _textureRetryAt = now + 3000;
                        }
                        _textureChecked = now;
                    }
                }
                else
                {
                    var profile = (Field("force_angular", 1, -1, 1), Field("force_radial", .1f, -1, 1), Field("force_rise", 0, -1, 1));
                    if (_vortex != profile)
                    {
                        vector.Texture = Vortex(profile.Item1, profile.Item2, profile.Item3, vector.Texture as ImageTexture3D);
                        _vortex = profile;
                    }
                }
                enabled &= vector.Texture != null;
                break;
        }
        _native.Visible = enabled;
    }

    private static Texture3D? Vortex(float angular, float radial, float vertical, ImageTexture3D? reusable)
    {
        const int resolution = 24;
        var slices = new Godot.Collections.Array<Image>();
        try
        {
            for (int z = 0; z < resolution; z++)
            {
                byte[] bytes = new byte[resolution * resolution * 4 * sizeof(float)];
                var colors = MemoryMarshal.Cast<byte, float>(bytes);
                float depth = (z + .5f) / resolution * 2 - 1;
                for (int y = 0; y < resolution; y++)
                for (int x = 0; x < resolution; x++)
                {
                    Vector3 side = new((x + .5f) / resolution * 2 - 1, 0, depth);
                    float radius = side.Length();
                    var direction = side.Normalized();
                    Vector3 tangent = new(-direction.Z, 0, direction.X);
                    float coverage = Mathf.SmoothStep(0, .15f, radius) * (1 - Mathf.SmoothStep(.7f, 1, radius));
                    Vector3 force = (tangent * angular - direction * radial + Vector3.Up * vertical).LimitLength() * coverage;
                    int pixel = (y * resolution + x) * 4;
                    colors[pixel] = force.X * .5f + .5f;
                    colors[pixel + 1] = force.Y * .5f + .5f;
                    colors[pixel + 2] = force.Z * .5f + .5f;
                    colors[pixel + 3] = 1;
                }
                slices.Add(Image.CreateFromData(resolution, resolution, false, Image.Format.Rgbaf, bytes));
            }
            if (reusable != null)
            {
                // Preserve the texture binding already used by the renderer's particle collision buffer.
                reusable.Update(slices);
                return reusable;
            }
            var texture = new ImageTexture3D();
            if (texture.Create(Image.Format.Rgbaf, resolution, resolution, resolution, false, slices) == Error.Ok) return texture;
            texture.Dispose();
            return null;
        }
        finally { foreach (var image in slices) image.Dispose(); }
    }
}
