using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiTransformationMorphCache : Node
{
    [Signal] public delegate void preparedEventHandler();

    public Settings entries { get; set; } = new();
    public Godot.Collections.Array<Settings> requests { get; set; } = new();
    public GodotThread? worker { get; set; }
    public string active { get; set; } = "";
    public long analysis_count { get; set; }
    public long preparation_usec { get; set; }
    public long field_analysis_count { get; set; }
    public Settings basis_cache { get; set; } = new();
    public string active_basis { get; set; } = "";
    public Settings active_task { get; set; } = new();
    public Settings active_basis_data { get; set; } = new();

    private readonly TransformationMorphCacheOperations _operations = new();
    private bool _textureRefreshPending;
    private long _textureRefreshGeneration;

    public override void _EnterTree()
    {
        _textureRefreshGeneration++;
        _operations.TextureChanged += RequestTextureRefresh;
    }
    private void RequestTextureRefresh()
    {
        if (_textureRefreshPending || !IsInsideTree()) return;
        _textureRefreshPending = true;
        long generation = _textureRefreshGeneration;
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(this) || generation != _textureRefreshGeneration) return;
            _textureRefreshPending = false;
            if (IsInsideTree()) EmitSignal(SignalName.prepared);
        }).CallDeferred();
    }

    internal void BeginTextureFrame() => _operations.BeginTextureFrame();
    internal void EndTextureFrame() => _operations.EndTextureFrame();
    internal string TextureRevision(Texture2D? texture) => _operations.TextureRevision(texture);

    public string signature(KiwiTransformationState a, KiwiTransformationState b, KiwiTransformationKey? key) =>
        _operations.signature(a, b, key);

    public Settings get_pair(KiwiTransformationState a, KiwiTransformationState b, KiwiTransformationKey? key) =>
        _operations.get_pair(this, a, b, key);

    public static Image? analysis_image(Texture2D texture) => analysis_image(texture, 128);
    public static Image? analysis_image(Texture2D texture, int limit)
    {
        using var cache = new TransformationMorphCacheOperations();
        return cache.analysis_image(texture, limit);
    }

    public override void _Process(double delta) => _operations.process(this);
    public override void _ExitTree()
    {
        _operations.TextureChanged -= RequestTextureRefresh;
        _textureRefreshGeneration++;
        _textureRefreshPending = false;
        _operations.exit_tree(this);
    }
}
