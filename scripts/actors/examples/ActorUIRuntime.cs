using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ActorUIRuntime : ActorRuntime
{
    public CanvasLayer? canvas_layer { get; set; }
    public Node2D anchor { get; set; } = new();
    public ActorUIVisual visual { get; set; } = new();
    public Label label { get; set; } = new();
    public Settings _values { get; set; } = new();
    public double _time { get; set; }
    public string _image_signature { get; set; } = "";
    public string _video_path { get; set; } = "";
    public string _footage_path { get; set; } = "";
    public long _text_signature { get; set; } = -1;
    public GpuParticles2D? particles_2d { get; set; }
    public ParticleProcessMaterial? particle_material_2d { get; set; }
    public bool _particles_emitting { get; set; } = true;
    public long _particle_settings_hash { get; set; } = -1;
    public ShaderMaterial? canvas_shader_material { get; set; }
    public string _canvas_shader_key { get; set; } = "";
    private readonly UiActorOperations _operations = new();
    private string _spriteSheetPath = "";
    private KiwiSpriteSheet? _spriteSheet;
    private AtlasTexture? _spriteFrame;
    private int _spriteFrameIndex = -1;
    private LightOccluder2D? _particleCollider;
    private (int Shape, Vector2 Size) _particleColliderGeometry;

    internal void SyncParticleCollider(int shape, Vector2 size, bool enabled)
    {
        if (!ParticleEmitterStack.SupportsCanvasCollision) return;
        if (enabled && _particleCollider == null)
        {
            _particleCollider = new LightOccluder2D
            {
                Name = "ParticleCollider", SdfCollision = true, OccluderLightMask = 0,
                Occluder = new OccluderPolygon2D { Closed = true }
            };
            visual.AddChild(_particleCollider);
        }
        if (_particleCollider == null) return;
        if (_particleCollider.Visible != enabled) _particleCollider.Visible = enabled;
        if (!enabled || _particleColliderGeometry == (shape, size)) return;
        _particleCollider.Occluder!.Polygon = UiActorOperations.ShapePolygon(shape, size);
        _particleColliderGeometry = (shape, size);
    }

    internal bool ApplySpriteSheet(string path, double time)
    {
        if (path != _spriteSheetPath)
        {
            _spriteSheetPath = path;
            _spriteFrame = null;
            _spriteFrameIndex = -1;
            _image_signature = "";
            var loaded = path.Length > 0 && ResourceLoader.Exists(path)
                ? ResourceLoader.Load<KiwiSpriteSheet>(path, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
            _spriteSheet = loaded is { IsUsable: true } ? loaded : null;
        }
        if (_spriteSheet == null)
        {
            visual.TexturePivot = Vector2.One / 2;
            return false;
        }
        int frame = _spriteSheet.FrameAt(time);
        if (frame != _spriteFrameIndex)
        {
            var region = _spriteSheet.Region(frame);
            if (!region.HasArea()) return false;
            _spriteFrame ??= new AtlasTexture { Atlas = _spriteSheet.Atlas, FilterClip = true };
            _spriteFrame.Region = (Rect2)region;
            _spriteFrameIndex = frame;
        }
        visual.TexturePivot = _spriteSheet.Pivot;
        visual.texture = _spriteFrame;
        return true;
    }
    public override void _Ready()
    {
        _operations.ready(this);
    }
    public Rect2 bounds()
    {
        return _operations.bounds(this);
    }
    public override void evaluate_transform(Settings values)
    {
        _operations.evaluate_transform(this,values);
    }
    public override void set_active(bool value)
    {
        base.set_active(value);
        _operations.set_active(this,value);
    }
    public override void evaluate(double time, Settings values)
    {
        _operations.evaluate(this,time,values);
    }
    public void _apply_canvas_material(Variant value)
    {
        _operations.apply_canvas_material(this,value);
    }
    public bool _is_canvas_shader(string code)
    {
        return _operations.is_canvas_shader(code);
    }
    public ActorObjectData? _load_object_resource(string path)
    {
        return _operations.load_object_resource(path) as ActorObjectData;
    }
    public string _resource_path(string path)
    {
        return _operations.resource_path(path);
    }
    public Texture2D? _texture_for_value(Variant value)
    {
        return _operations.texture_for_value(value);
    }
    public void refresh_saved_image(Variant _source)
    {
        _operations.refresh_saved_image(this,_source);
    }
    public void _apply_particles_2d(Settings values)
    {
        _operations.apply_particles_2d(this,values);
    }
    public override void _Process(double _delta)
    {
        _operations.process(this,_delta);
    }
    public override void set_timeline_time(double timeline_time)
    {
        _operations.set_timeline_time(this,timeline_time);
    }
    public void refresh_saved_shader(Variant _source)
    {
        _operations.refresh_saved_shader(this,_source);
    }
}
