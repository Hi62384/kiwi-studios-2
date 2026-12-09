using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioElevenLabsProvider : KiwiAudioProvider
{
    public Variant transport { get; set; }

    public override Settings descriptor()
    {
        using var operations = new AudioElevenLabsOperations();
        return operations.descriptor();
    }

    public override Settings generate(Settings request, string credential, RefCounted? job)
    {
        using var operations = new AudioElevenLabsOperations();
        return operations.generate(this, request, credential, job);
    }

    public Settings _request(string voice, byte[] body, string key, RefCounted? job)
    {
        using var operations = new AudioElevenLabsOperations();
        return operations.request_audio(voice, body, key, job);
    }

    public bool _has_transport() => EngineVariantDispatch.CallableValid(transport);
    public Settings _dispatch_transport(string voice, byte[] body, string key, RefCounted? job)
    {
        using var arguments = new GArray { voice, body, key, Variant.From(job) };
        return EngineVariantDispatch.InvokeCallable(transport, arguments).AsGodotDictionary();
    }
}
