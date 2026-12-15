using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

internal sealed class LocalOnnxSession : IDisposable
{
    // Stable slots in ONNX Runtime's OrtApi v14 C table.
    private enum Slot
    {
        ErrorMessage = 2, CreateEnv = 3, DisableTelemetry = 6, CreateSessionFromArray = 8, Run = 9,
        CreateSessionOptions = 10, DisableCpuMemArena = 19, IntraOpThreads = 24,
        InputCount = 30, OutputCount = 31, InputType = 33, InputName = 36,
        OutputName = 37, CreateRunOptions = 39, TerminateRun = 46, CreateTensor = 49, TensorData = 51,
        TensorInfo = 55, ElementType = 60, DimensionCount = 61, Dimensions = 62, TensorShape = 65,
        CpuMemory = 69, FreeAllocation = 76, DefaultAllocator = 78, ReleaseEnv = 92, ReleaseStatus = 93,
        ReleaseMemory = 94, ReleaseSession = 95, ReleaseValue = 96, ReleaseRunOptions = 97,
        ReleaseType = 98, ReleaseShape = 99, ReleaseSessionOptions = 100
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint GetBase();
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint GetApi(uint version);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint Message(nint status);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void Release(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint Create(out nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint Operation(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint SetInt(nint handle, int value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint ReadInt(nint handle, out int value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint ReadSize(nint handle, out nuint value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint ReadPointer(nint handle, out nint value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint ReadIndex(nint handle, nuint index, out nint value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint Name(nint session, nuint index, nint allocator, out nint value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint Free(nint allocator, nint pointer);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint Env(int severity, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, out nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint Session(nint env, byte[] model, nuint length, nint options, out nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint Memory(int allocator, int memory, out nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint Shape(nint info, [Out] long[] shape, nuint length);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint Tensor(nint memory, nint data, nuint bytes, long[] shape,
        nuint rank, int type, out nint value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint RunModel(nint session, nint options,
        nint inputNames, nint inputValues, nuint inputs, nint outputNames, nuint count, nint outputs);

    private nint _library, _table, _environment, _session, _cpu, _allocator;
    private nint[] _inputs = Array.Empty<nint>();
    private nint[] _outputs = Array.Empty<nint>();
    internal const int Float32 = 1, UInt8 = 2, Int32 = 6, Int64 = 7;
    internal readonly record struct TensorDescription(int Type, long[] Dimensions);
    internal TensorDescription[] Inputs { get; private set; } = Array.Empty<TensorDescription>();
    internal TensorDescription Input => Inputs[0];

    private static string RuntimeLibrary()
    {
        string? runtime = System.Environment.GetEnvironmentVariable("KIWI_ONNX_RUNTIME");
        return !string.IsNullOrWhiteSpace(runtime) ? runtime :
            OperatingSystem.IsWindows() ? "onnxruntime.dll" : OperatingSystem.IsMacOS() ? "libonnxruntime.dylib" : "libonnxruntime.so";
    }

    // Probe only the ABI. Do not create an environment, load weights or
    // allocate inference tensors just to populate a capability report.
    internal static bool RuntimeAvailable(string? library = null)
    {
        nint handle = 0;
        try
        {
            if (!NativeLibrary.TryLoad(library ?? RuntimeLibrary(), typeof(LocalOnnxSession).Assembly,
                DllImportSearchPath.SafeDirectories, out handle)) return false;
            if (!NativeLibrary.TryGetExport(handle, "OrtGetApiBase", out nint entry)) return false;
            nint apiBase = Marshal.GetDelegateForFunctionPointer<GetBase>(entry)();
            return apiBase != 0 && Marshal.GetDelegateForFunctionPointer<GetApi>(Marshal.ReadIntPtr(apiBase))(14) != 0;
        }
        catch (Exception error) when (error is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException
            or ArgumentException or InvalidOperationException)
        { return false; }
        finally { if (handle != 0) NativeLibrary.Free(handle); }
    }

    internal LocalOnnxSession(string path, params string[] outputNames)
        : this(path, 1, 0, outputNames) { }

    internal LocalOnnxSession(string path, bool useCpuMemoryArena)
        : this(path, 1, 0, Array.Empty<string>(), useCpuMemoryArena) { }

    // Explicit indexed output selection for models with multiple image inputs
    // and intermediate outputs. Existing single-image callers are unchanged.
    internal LocalOnnxSession(string path, int expectedInputs, int outputIndex)
        : this(path, expectedInputs, outputIndex, Array.Empty<string>()) { }

    internal LocalOnnxSession(string path, int expectedInputs, params string[] outputNames)
        : this(path, expectedInputs, 0, outputNames) { }

    private LocalOnnxSession(string path, int expectedInputs, int outputIndex, string[] outputNames,
        bool useCpuMemoryArena = true)
    {
        if (expectedInputs is < 1 or > 2 || outputIndex < 0 || outputIndex >= 64)
            throw new ArgumentException("Unsupported local ONNX input/output contract.");
        string runtime = RuntimeLibrary();
        if (!NativeLibrary.TryLoad(runtime, typeof(LocalOnnxSession).Assembly, DllImportSearchPath.SafeDirectories, out _library))
            throw new InvalidOperationException("Local ONNX Runtime is unavailable. Set KIWI_ONNX_RUNTIME to the installed runtime library.");
        try
        {
            var apiBase = Marshal.GetDelegateForFunctionPointer<GetBase>(NativeLibrary.GetExport(_library, "OrtGetApiBase"))();
            if (apiBase == 0) throw new InvalidOperationException("The ONNX Runtime could not be initialized.");
            _table = Marshal.GetDelegateForFunctionPointer<GetApi>(Marshal.ReadIntPtr(apiBase))(14);
            if (_table == 0) throw new InvalidOperationException("This ONNX Runtime does not support API version 14.");
            Check(Function<Env>(Slot.CreateEnv)(3, "KiwiVision", out _environment));
            Check(Function<Operation>(Slot.DisableTelemetry)(_environment));
            Check(Function<Create>(Slot.CreateSessionOptions)(out var options));
            try
            {
                Check(Function<SetInt>(Slot.IntraOpThreads)(options, Math.Clamp(System.Environment.ProcessorCount / 2, 1, 4)));
                if (!useCpuMemoryArena) Check(Function<Operation>(Slot.DisableCpuMemArena)(options));
                var file = new FileInfo(path);
                if (!file.Exists || file.Length is < 1 or > 512 * 1024 * 1024)
                    throw new InvalidDataException("Choose a self-contained ONNX model under 512 MB.");
                byte[] model = File.ReadAllBytes(path);
                Check(Function<Session>(Slot.CreateSessionFromArray)(_environment, model, (nuint)model.Length, options, out _session));
            }
            finally { Drop(Slot.ReleaseSessionOptions, options); }
            Check(Function<ReadSize>(Slot.InputCount)(_session, out var count));
            if (count != (nuint)expectedInputs)
                throw new InvalidDataException($"This model must have {expectedInputs} tensor input(s).");
            _inputs = new nint[expectedInputs];
            Inputs = new TensorDescription[expectedInputs];
            Check(Function<Create>(Slot.DefaultAllocator)(out _allocator));
            for (int i = 0; i < expectedInputs; i++)
            {
                Check(Function<ReadIndex>(Slot.InputType)(_session, (nuint)i, out var type));
                try
                {
                    Check(Function<ReadPointer>(Slot.TensorInfo)(type, out var info));
                    Inputs[i] = Describe(info);
                }
                finally { Drop(Slot.ReleaseType, type); }
                Check(Function<Name>(Slot.InputName)(_session, (nuint)i, _allocator, out _inputs[i]));
            }
            ChooseOutputs(outputNames, outputIndex);
            Check(Function<Memory>(Slot.CpuMemory)(0, 0, out _cpu));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void ChooseOutputs(string[] names, int outputIndex)
    {
        _outputs = new nint[Math.Max(1, names.Length)];
        Check(Function<ReadSize>(Slot.OutputCount)(_session, out var count));
        if (count is < 1 or > 64) throw new InvalidDataException("Choose a model with one to 64 outputs.");
        if (names.Length == 0)
        {
            if ((nuint)outputIndex >= count) throw new InvalidDataException("The selected output index is not available.");
            Check(Function<Name>(Slot.OutputName)(_session, (nuint)outputIndex, _allocator, out _outputs[0]));
            return;
        }
        for (nuint i = 0; i < count; i++)
        {
            Check(Function<Name>(Slot.OutputName)(_session, i, _allocator, out var candidate));
            int index = Array.IndexOf(names, Marshal.PtrToStringUTF8(candidate));
            if (index >= 0 && _outputs[index] == 0) _outputs[index] = candidate;
            else Drop(Slot.ReleaseStatus, Function<Free>(Slot.FreeAllocation)(_allocator, candidate));
        }
        for (int index = 0; index < names.Length; index++)
            if (_outputs[index] == 0) throw new InvalidDataException($"The model is missing its {names[index]} output.");
    }

    internal (float[] Values, long[] Dimensions) Predict(Array pixels, long[] dimensions, CancellationToken cancellation) =>
        PredictOutputs(pixels, dimensions, cancellation)[0];

    internal (float[] Values, long[] Dimensions)[] PredictOutputs(Array pixels, long[] dimensions, CancellationToken cancellation)
        => PredictMany(new[] { pixels }, new[] { dimensions }, cancellation);

    internal (float[] Values, long[] Dimensions) PredictInputs(float[][] pixels, long[][] dimensions, CancellationToken cancellation)
        => PredictMany(Array.ConvertAll(pixels, p => (Array)p), dimensions, cancellation)[0];

    internal (float[] Values, long[] Dimensions)[] PredictInputOutputs(float[][] pixels, long[][] dimensions,
        CancellationToken cancellation) => PredictMany(Array.ConvertAll(pixels, p => (Array)p), dimensions, cancellation);

    private (float[] Values, long[] Dimensions)[] PredictMany(Array[] pixels, long[][] dimensions, CancellationToken cancellation)
    {
        if (pixels.Length != Inputs.Length || dimensions.Length != Inputs.Length)
            throw new ArgumentException("The number of tensors does not match the model.");
        var elementBytes = new int[pixels.Length];
        for (int i = 0; i < pixels.Length; i++)
        {
            var description = Inputs[i];
            elementBytes[i] = pixels[i] switch
            {
                float[] when description.Type == Float32 => sizeof(float),
                byte[] when description.Type == UInt8 => 1,
                int[] when description.Type == Int32 => sizeof(int),
                long[] when description.Type == Int64 => sizeof(long),
                _ => throw new ArgumentException("The input buffer type does not match the model.")
            };
            if (ElementCount(dimensions[i]) != pixels[i].Length || dimensions[i].Length != description.Dimensions.Length)
                throw new ArgumentException("The input buffer size does not match the model.");
            for (int axis = 0; axis < dimensions[i].Length; axis++)
                if (description.Dimensions[axis] > 0 && dimensions[i][axis] != description.Dimensions[axis])
                    throw new ArgumentException("The input dimensions do not match the model.");
        }
        cancellation.ThrowIfCancellationRequested();
        nint options = 0;
        var inputs = new nint[pixels.Length];
        var outputs = new nint[_outputs.Length];
        var pins = new GCHandle[pixels.Length];
        GCHandle inputNames = default, inputValues = default, outputNames = default, outputValues = default;
        try
        {
            inputNames = GCHandle.Alloc(_inputs, GCHandleType.Pinned);
            inputValues = GCHandle.Alloc(inputs, GCHandleType.Pinned);
            outputNames = GCHandle.Alloc(_outputs, GCHandleType.Pinned);
            outputValues = GCHandle.Alloc(outputs, GCHandleType.Pinned);
            Check(Function<Create>(Slot.CreateRunOptions)(out options));
            for (int i = 0; i < pixels.Length; i++)
            {
                pins[i] = GCHandle.Alloc(pixels[i], GCHandleType.Pinned);
                Check(Function<Tensor>(Slot.CreateTensor)(_cpu, pins[i].AddrOfPinnedObject(),
                    (nuint)(pixels[i].Length * elementBytes[i]), dimensions[i], (nuint)dimensions[i].Length, Inputs[i].Type, out inputs[i]));
            }
            var terminate = Function<Operation>(Slot.TerminateRun);
            var releaseStatus = Function<Release>(Slot.ReleaseStatus);
            nint activeOptions = options;
            nint status;
            using (cancellation.Register(() =>
            {
                nint result = terminate(activeOptions);
                if (result != 0) releaseStatus(result);
            }))
                status = Function<RunModel>(Slot.Run)(_session, options, inputNames.AddrOfPinnedObject(),
                    inputValues.AddrOfPinnedObject(), (nuint)inputs.Length, outputNames.AddrOfPinnedObject(),
                    (nuint)outputs.Length, outputValues.AddrOfPinnedObject());
            if (cancellation.IsCancellationRequested)
            {
                Drop(Slot.ReleaseStatus, status);
                cancellation.ThrowIfCancellationRequested();
            }
            Check(status);
            return Array.ConvertAll(outputs, ReadOutput);
        }
        finally
        {
            foreach (var output in outputs) Drop(Slot.ReleaseValue, output);
            foreach (var input in inputs) Drop(Slot.ReleaseValue, input);
            Drop(Slot.ReleaseRunOptions, options);
            foreach (var pin in pins) if (pin.IsAllocated) pin.Free();
            if (inputNames.IsAllocated) inputNames.Free();
            if (inputValues.IsAllocated) inputValues.Free();
            if (outputNames.IsAllocated) outputNames.Free();
            if (outputValues.IsAllocated) outputValues.Free();
        }
    }

    private (float[] Values, long[] Dimensions) ReadOutput(nint output)
    {
        nint info = 0;
        try
        {
            Check(Function<ReadPointer>(Slot.TensorShape)(output, out info));
            var tensor = Describe(info);
            if (tensor.Type != Float32) throw new InvalidDataException("Model outputs must use float32 values.");
            var values = new float[ElementCount(tensor.Dimensions)];
            Check(Function<ReadPointer>(Slot.TensorData)(output, out var data));
            Marshal.Copy(data, values, 0, values.Length);
            return (values, tensor.Dimensions);
        }
        finally { Drop(Slot.ReleaseShape, info); }
    }

    private TensorDescription Describe(nint info)
    {
        if (info == 0) throw new InvalidDataException("The model must use a tensor input and output.");
        Check(Function<ReadInt>(Slot.ElementType)(info, out var type));
        Check(Function<ReadSize>(Slot.DimensionCount)(info, out var rank));
        if (rank is < 1 or > 4) throw new InvalidDataException("The model must use one- to four-dimensional tensors.");
        var dimensions = new long[(int)rank];
        Check(Function<Shape>(Slot.Dimensions)(info, dimensions, rank));
        return new TensorDescription(type, dimensions);
    }

    private static int ElementCount(long[] dimensions)
    {
        const int limit = 4 * 1024 * 1024;
        int count = 1;
        foreach (long size in dimensions)
        {
            if (size < 1 || size > limit / count) throw new InvalidDataException("The model output or input is too large.");
            count *= (int)size;
        }
        return count;
    }

    private T Function<T>(Slot slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(_table, (int)slot * IntPtr.Size));

    private void Check(nint status)
    {
        if (status == 0) return;
        string message = Marshal.PtrToStringUTF8(Function<Message>(Slot.ErrorMessage)(status)) ?? "Unknown inference error.";
        Drop(Slot.ReleaseStatus, status);
        throw new InvalidDataException(message);
    }

    private void Drop(Slot slot, nint handle)
    {
        if (handle != 0) Function<Release>(slot)(handle);
    }

    public void Dispose()
    {
        if (_library == 0) return;
        foreach (var input in _inputs)
            if (input != 0) Drop(Slot.ReleaseStatus, Function<Free>(Slot.FreeAllocation)(_allocator, input));
        foreach (var output in _outputs)
            if (output != 0) Drop(Slot.ReleaseStatus, Function<Free>(Slot.FreeAllocation)(_allocator, output));
        Drop(Slot.ReleaseMemory, _cpu);
        Drop(Slot.ReleaseSession, _session);
        Drop(Slot.ReleaseEnv, _environment);
        NativeLibrary.Free(_library);
        _library = 0;
    }
}
