using Godot;
using System;
using System.Collections.Generic;
using System.Threading;

internal partial class CompositeGeometryCapture : CompositorEffect
{
    private const string Source = """
        layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;
        layout(set = 0, binding = 0) uniform sampler2D scene_depth;
        #if CAPTURE_DATA != 0
        layout(set = 0, binding = 2) uniform sampler2D scene_data;
        layout(set = 0, binding = 1, std430) restrict writeonly buffer Output { vec4 data[]; } output_data;
        #else
        layout(set = 0, binding = 1, std430) restrict writeonly buffer Output { float data[]; } output_data;
        #endif
        void main() {
            ivec2 p = ivec2(gl_GlobalInvocationID.xy);
            ivec2 extent = textureSize(scene_depth, 0);
            if (any(greaterThanEqual(p, extent))) return;
            int index = p.y * extent.x + p.x;
            float depth = texelFetch(scene_depth, p, 0).r;
            #if CAPTURE_DATA == 1
            vec4 surface = texelFetch(scene_data, p, 0);
            vec3 direction = surface.xyz * 2.0 - 1.0;
            float roughness = min(surface.w, 1.0 - surface.w) * (255.0 / 127.0);
            output_data.data[index] = depth > 0.0 && dot(direction, direction) > 0.0001
                ? vec4(normalize(direction), roughness) : vec4(0.0, 0.0, 0.0, -1.0);
            #elif CAPTURE_DATA == 2
            vec2 velocity = texelFetch(scene_data, p, 0).rg;
            output_data.data[index] = depth > 0.0 && all(lessThan(abs(velocity), vec2(1.999)))
                ? vec4(velocity * vec2(extent), 0.0, 1.0) : vec4(0.0);
            #elif CAPTURE_DATA == 3
            vec3 specular = texelFetch(scene_data, p, 0).rgb;
            output_data.data[index] = depth > 0.0 ? vec4(specular, 1.0) : vec4(0.0);
            #elif CAPTURE_DATA == 4
                vec4 emission = texelFetch(scene_data, p, 0);
                output_data.data[index] = emission.a > 0.000001 && any(greaterThan(emission.rgb, vec3(0.000001)))
                    ? vec4(emission.rgb / emission.a, emission.a) : vec4(0.0);
            #elif CAPTURE_DATA == 5
                output_data.data[index] = texelFetch(scene_data, p, 0);
            #else
            output_data.data[index] = depth;
            #endif
        }
        """;

    // A workspace owns this pool. Its handles are accessed only on Godot's render thread.
    internal sealed class CaptureResources
    {
        private const uint MaximumRetainedBytes = 32 * 1024 * 1024;
        private readonly Dictionary<Data, (Rid Shader, Rid Pipeline)> _kernels = new();
        private ulong _deviceId;
        private Rid _sampler, _idleBuffer;
        private uint _idleLength;
        private bool _closed;

        internal (Rid Shader, Rid Pipeline, Rid Sampler) Kernel(RenderingDevice device, Data data)
        {
            if (_closed) throw new InvalidOperationException("The scene capture has been closed.");
            SelectDevice(device);
            if (!_kernels.TryGetValue(data, out var kernel))
            {
                using var code = new RDShaderSource { SourceCompute = $"#version 450\n#define CAPTURE_DATA {(int)data}\n" + Source };
                using var spirv = device.ShaderCompileSpirVFromSource(code);
                if (spirv.CompileErrorCompute.Length > 0) throw new InvalidOperationException(spirv.CompileErrorCompute);
                Rid shader = device.ShaderCreateFromSpirV(spirv);
                if (!shader.IsValid) throw new InvalidOperationException("Could not create the scene capture shader.");
                try
                {
                    Rid pipeline = device.ComputePipelineCreate(shader);
                    if (!pipeline.IsValid) throw new InvalidOperationException("Could not create the scene capture pipeline.");
                    _kernels.Add(data, kernel = (shader, pipeline));
                }
                catch
                {
                    device.FreeRid(shader);
                    throw;
                }
            }
            if (!_sampler.IsValid)
            {
                using var sampling = new RDSamplerState();
                _sampler = device.SamplerCreate(sampling);
                if (!_sampler.IsValid) throw new InvalidOperationException("Could not create the scene capture sampler.");
            }
            return (kernel.Shader, kernel.Pipeline, _sampler);
        }

        internal Rid TakeBuffer(RenderingDevice device, uint length)
        {
            if (_idleBuffer.IsValid)
            {
                Rid buffer = _idleBuffer;
                uint capacity = _idleLength;
                _idleBuffer = default;
                _idleLength = 0;
                if (capacity == length) return buffer;
                device.FreeRid(buffer);
            }
            return device.StorageBufferCreate(length);
        }

        internal void ReturnBuffer(RenderingDevice device, Rid buffer, uint length, bool complete)
        {
            if (!buffer.IsValid || device.GetInstanceId() != _deviceId) return;
            if (_closed || !complete || length > MaximumRetainedBytes)
            {
                device.FreeRid(buffer);
                return;
            }
            if (_idleBuffer.IsValid) device.FreeRid(_idleBuffer);
            _idleBuffer = buffer;
            _idleLength = length;
        }

        private void SelectDevice(RenderingDevice device)
        {
            ulong current = device.GetInstanceId();
            if (_deviceId == current) return;
            // Any previous device owned its handles and released them with its renderer.
            _kernels.Clear();
            _sampler = _idleBuffer = default;
            _idleLength = 0;
            _deviceId = current;
        }

        internal void Close()
        {
            RenderingServer.CallOnRenderThread(Callable.From(() =>
            {
                if (_closed) return;
                _closed = true;
                var device = RenderingServer.GetRenderingDevice();
                if (device != null && device.GetInstanceId() == _deviceId)
                {
                    if (_idleBuffer.IsValid) device.FreeRid(_idleBuffer);
                    if (_sampler.IsValid) device.FreeRid(_sampler);
                    foreach (var (shader, pipeline) in _kernels.Values)
                    {
                        device.FreeRid(pipeline);
                        device.FreeRid(shader);
                    }
                }
                _kernels.Clear();
                _sampler = _idleBuffer = default;
            }));
        }
    }

    private Rid _buffer, _uniformSet;
    private uint _bufferLength;
    private ulong _deviceId;
    private readonly CaptureResources _resources;
    private int _started;
    private RenderBytes? _result;
    private string? _failure;
    internal enum Data { Depth, Normals, Motion, Specular, Emission, Color }
    private readonly Data _data;
    private int _armed;
    private int _primed;
    internal bool Primed => Volatile.Read(ref _primed) != 0;
    internal sealed record RenderBytes(byte[] Data, Vector2I Size);
    internal RenderBytes? Result => Volatile.Read(ref _result);
    internal string? Failure => Volatile.Read(ref _failure);

    internal CompositeGeometryCapture(Data data, CaptureResources resources)
    {
        _resources = resources;
        _data = data;
        _armed = data == Data.Motion ? 0 : 1;
        bool finalColor = data is Data.Emission or Data.Color;
        EffectCallbackType = finalColor ? EffectCallbackTypeEnum.PostTransparent : EffectCallbackTypeEnum.PostOpaque;
        AccessResolvedDepth = true;
        AccessResolvedColor = finalColor;
        NeedsNormalRoughness = data == Data.Normals;
        NeedsMotionVectors = data == Data.Motion;
        NeedsSeparateSpecular = data == Data.Specular;
    }

    internal void Arm() => Volatile.Write(ref _armed, 1);

    public override void _RenderCallback(int effectCallbackType, RenderData renderData)
    {
        if (Volatile.Read(ref _armed) == 0)
        {
            Volatile.Write(ref _primed, 1);
            return;
        }
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        // Release the managed reference on the render thread. A finalizer may
        // otherwise become the last owner and try to free GPU buffers off-thread.
        using var buffers = renderData.GetRenderSceneBuffers();
        if (buffers is not RenderSceneBuffersRD scene)
        {
            Volatile.Write(ref _failure, "The renderer does not expose scene buffers.");
            return;
        }
        try
        {
            var device = RenderingServer.GetRenderingDevice() ?? throw new InvalidOperationException("The renderer does not expose a depth buffer.");
            var size = scene.GetInternalSize();
            var depth = scene.GetDepthLayer(0);
            if (size.X < 1 || size.Y < 1 || !depth.IsValid) throw new InvalidOperationException("No scene depth texture was available.");
            _deviceId = device.GetInstanceId();
            var (shader, pipeline, sampler) = _resources.Kernel(device, _data);
            uint length = checked((uint)(size.X * size.Y * sizeof(float) * (_data == Data.Depth ? 1 : 4)));
            _buffer = _resources.TakeBuffer(device, length);
            _bufferLength = length;
            if (!_buffer.IsValid) throw new InvalidOperationException("Could not allocate the scene capture buffer.");
            using var textureUniform = new RDUniform { UniformType = RenderingDevice.UniformType.SamplerWithTexture, Binding = 0 };
            textureUniform.AddId(sampler);
            textureUniform.AddId(depth);
            using var outputUniform = new RDUniform { UniformType = RenderingDevice.UniformType.StorageBuffer, Binding = 1 };
            outputUniform.AddId(_buffer);
            var bindings = new Godot.Collections.Array<RDUniform> { textureUniform, outputUniform };
            using var normalUniform = new RDUniform { UniformType = RenderingDevice.UniformType.SamplerWithTexture, Binding = 2 };
            if (_data != Data.Depth)
            {
                Rid auxiliary;
                if (_data == Data.Motion) auxiliary = scene.GetVelocityLayer(0);
                else if (_data is Data.Emission or Data.Color) auxiliary = scene.GetColorLayer(0);
                else
                {
                    string attachment = _data == Data.Specular ? "specular" : "normal_roughness";
                    if (!scene.HasTexture("forward_clustered", attachment))
                        throw new InvalidOperationException("The renderer did not produce the " + attachment + " attachment.");
                    auxiliary = scene.GetTextureSlice("forward_clustered", attachment, 0, 0, 1, 1);
                }
                if (!auxiliary.IsValid) throw new InvalidOperationException("The requested geometry attachment was unavailable.");
                normalUniform.AddId(sampler);
                normalUniform.AddId(auxiliary);
                bindings.Add(normalUniform);
            }
            _uniformSet = device.UniformSetCreate(bindings, shader, 0);
            if (!_uniformSet.IsValid) throw new InvalidOperationException("Could not configure the scene geometry pass.");
            long list = device.ComputeListBegin();
            device.ComputeListBindComputePipeline(list, pipeline);
            device.ComputeListBindUniformSet(list, _uniformSet, 0);
            device.ComputeListDispatch(list, (uint)(size.X + 7) / 8, (uint)(size.Y + 7) / 8, 1);
            device.ComputeListEnd();
            Error read = device.BufferGetDataAsync(_buffer, Callable.From<byte[]>(data =>
            {
                if (data.Length == length) Volatile.Write(ref _result, new RenderBytes(data, size));
                else Volatile.Write(ref _failure, "Scene geometry readback returned incomplete data.");
            }), 0, length);
            if (read != Error.Ok) throw new InvalidOperationException("Scene geometry readback failed: " + read);
        }
        catch (Exception error) { Volatile.Write(ref _failure, error.ToString()); }
    }

    internal void Release()
    {
        Enabled = false;
        RenderingServer.CallOnRenderThread(Callable.From(() =>
        {
            var device = RenderingServer.GetRenderingDevice();
            if (device == null || device.GetInstanceId() != _deviceId) return;
            if (_uniformSet.IsValid && device.UniformSetIsValid(_uniformSet)) device.FreeRid(_uniformSet);
            _resources.ReturnBuffer(device, _buffer, _bufferLength, Result != null);
            _uniformSet = _buffer = default;
        }));
    }
}
