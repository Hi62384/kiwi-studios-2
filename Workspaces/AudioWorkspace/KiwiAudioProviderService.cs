using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioProviderService : RefCounted
{
    public Settings providers { get; set; } = new();
    public Variant credential_reader { get; set; }
    private readonly AudioProviderServiceOperations _operations = new();

    public Error register(KiwiAudioProvider provider) => _operations.register(this, provider);
    public GArray catalog() => _operations.catalog(this);
    public Settings run(string provider_id, Settings request, Settings consent) => run(provider_id, request, consent, null);
    public Settings run(string provider_id, Settings request, Settings consent, RefCounted? job)
        => _operations.run(this, provider_id, request, consent, job);

    public bool _has_credential_reader() => EngineVariantDispatch.CallableValid(credential_reader);
    public string _read_credential(string id)
    {
        using var arguments = new GArray { id };
        return EngineVariantDispatch.InvokeCallable(credential_reader, arguments).AsString();
    }
}
