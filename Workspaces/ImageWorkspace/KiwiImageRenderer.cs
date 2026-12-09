using Godot;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiImageRenderer : Node
{
    internal const string EffectCode = """
shader_type canvas_item;
render_mode unshaded, blend_disabled;
uniform int mode = 0;
uniform float amount = 0.0;
uniform vec4 tint : source_color = vec4(0.0, 0.0, 0.0, 0.7);
uniform vec4 tint2 : source_color = vec4(1.0);
uniform vec2 offset = vec2(8.0);
uniform sampler2D layer_mask : hint_default_white;
uniform bool masked = false;
uniform vec2 content_size = vec2(1280.0, 720.0);
uniform bool clipped = false;
uniform sampler2D clip_texture;
uniform vec2 clip_origin;
uniform vec2 clip_axis_x = vec2(1.0,0.0);
uniform vec2 clip_axis_y = vec2(0.0,1.0);
uniform vec2 clip_size = vec2(1280.0,720.0);
uniform float clip_opacity = 1.0;
uniform sampler2D curve_lut;
uniform vec2 yaw = vec2(0.0);
uniform int mirror_side = 0;
uniform float mirror_position = 0.5;
uniform float effect_angle = 0.0;
uniform float spacing = 12.0;
uniform vec2 blur_direction=vec2(1.0,0.0);
uniform bool preserve_color=false;
uniform sampler2D effect_original;
uniform sampler2D effect_selection;
uniform bool effects_selection_only = false;
uniform bool has_effect_selection = false;
void fragment() {
 vec2 sample_uv = UV;
 bool outside = false;
 if (mode == 23) {
  vec2 p = (UV / TEXTURE_PIXEL_SIZE - vec2(48.0)) / content_size;
  if (mirror_side == 0) p.x = mirror_position - abs(p.x - mirror_position);
  else if (mirror_side == 1) p.x = mirror_position + abs(p.x - mirror_position);
  else if (mirror_side == 2) p.y = mirror_position - abs(p.y - mirror_position);
  else p.y = mirror_position + abs(p.y - mirror_position);
  outside = any(lessThan(p,vec2(0.0))) || any(greaterThan(p,vec2(1.0)));
  sample_uv = (p * content_size + vec2(48.0)) * TEXTURE_PIXEL_SIZE;
 }
 if (mode == 12 && length(yaw) > 0.00001) {
  float cy=cos(yaw.y), sy=sin(yaw.y), cx=cos(yaw.x), sx=sin(yaw.x);
  vec2 depth=vec2(-sy,cy*sx)/2.0;
  float fit=1.0+dot(abs(depth),vec2(0.5));
  vec2 q=((UV/TEXTURE_PIXEL_SIZE-vec2(48.0))/content_size-vec2(0.5))*fit;
  mat2 solve=mat2(vec2(cy,0.0)-q*depth.x,vec2(sy*sx,cx)-q*depth.y);
  vec2 p=inverse(solve)*q;
  sample_uv=((p+vec2(0.5))*content_size+vec2(48.0))*TEXTURE_PIXEL_SIZE;
  outside=any(lessThan(sample_uv,vec2(0.0))) || any(greaterThan(sample_uv,vec2(1.0)));
 }
 vec4 c = outside ? vec4(0.0) : texture(TEXTURE, sample_uv);
 c.rgb /= max(c.a, .00001);
 if (mode == 25 || mode == 26) {
  vec2 px=TEXTURE_PIXEL_SIZE;
  vec3 dx=texture(TEXTURE,UV+vec2(px.x,0.0)).rgb-texture(TEXTURE,UV-vec2(px.x,0.0)).rgb;
  vec3 dy=texture(TEXTURE,UV+vec2(0.0,px.y)).rgb-texture(TEXTURE,UV-vec2(0.0,px.y)).rgb;
  if(mode==25 && preserve_color){float relief=dot(dx+dy,vec3(.2126,.7152,.0722))*amount; c.rgb=clamp(c.rgb*(1.0+relief*2.0),vec3(0.0),vec3(1.0));}
  else{c.rgb=mode==25 ? clamp(vec3(.5)+(dx+dy)*amount,vec3(0.0),vec3(1.0)) : clamp(sqrt(dx*dx+dy*dy)*amount*4.0,vec3(0.0),vec3(1.0));}
 } else if (mode == 27 || mode == 31) {
  vec2 direction=mode==27 ? vec2(cos(effect_angle),sin(effect_angle))*TEXTURE_PIXEL_SIZE*amount : (UV-vec2(.5))*amount*.015;
  vec4 sum=vec4(0.0);
  for(int i=-6;i<=6;i++){sum+=texture(TEXTURE,UV+direction*float(i)/6.0);}
  c=sum/13.0; c.rgb/=max(c.a,.00001);
 } else if (mode == 28 || mode == 29) {
  vec2 p=(UV/TEXTURE_PIXEL_SIZE-vec2(48.0))/content_size-vec2(.5);
  if(mode==28){float sector=6.2831853/max(2.0,floor(amount)); float a=atan(p.y,p.x)+effect_angle; a=abs(mod(a,sector)-sector*.5); p=length(p)*vec2(cos(a),sin(a));}
  else{float r=length(p); p+=normalize(p+vec2(.00001))*sin(r*spacing*6.2831853)*amount/content_size;}
  vec2 mapped=((p+vec2(.5))*content_size+vec2(48.0))*TEXTURE_PIXEL_SIZE;
  c=texture(TEXTURE,mapped); c.rgb/=max(c.a,.00001);
 } else if(mode==30){float line=step(.5,fract((UV.y/TEXTURE_PIXEL_SIZE.y-48.0)/max(1.0,spacing))); c.rgb*=1.0-line*amount;
 } else if (mode == 0 && masked) {
  vec2 p = (UV / TEXTURE_PIXEL_SIZE - vec2(48.0)) / content_size;
  c.a *= texture(layer_mask, clamp(p, vec2(0.0), vec2(1.0))).r;
 } else if (mode == 1) { c.rgb = clamp(c.rgb + amount, vec3(0.0), vec3(1.0));
 } else if (mode == 2) { c.rgb = clamp((c.rgb - .5) * amount + .5, vec3(0.0), vec3(1.0));
 } else if (mode == 3) { float l = dot(c.rgb, vec3(.2126,.7152,.0722)); c.rgb = clamp(mix(vec3(l), c.rgb, amount), vec3(0.0), vec3(1.0));
 } else if (mode == 4) {
  vec4 sum=vec4(0.0); float total=0.0; float sigma=max(.001,amount*.4); float stride=max(1.0,amount/16.0);
  for(int i=-16;i<=16;i++){float sample_offset=float(i)*stride; float weight=exp(-.5*sample_offset*sample_offset/(sigma*sigma)); sum+=texture(TEXTURE,UV+blur_direction*TEXTURE_PIXEL_SIZE*sample_offset)*weight; total+=weight;}
  c=sum/max(.00001,total); c.rgb/=max(c.a,.00001);
 } else if (mode == 5 || mode == 6 || mode == 9) {
  float a = 0.0;
  for(int x=-2; x<=2; x++) { for(int y=-2; y<=2; y++) {
   vec2 delta = vec2(float(x),float(y)) * amount * .5 - (mode == 6 ? offset : vec2(0.0));
   float sample_alpha = texture(TEXTURE, UV + delta * TEXTURE_PIXEL_SIZE).a;
   a = mode == 9 ? a + sample_alpha / 25.0 : max(a, sample_alpha);
  }}
  float behind = a * tint.a * (1.0-c.a); float total = c.a + behind;
  c = vec4((c.rgb*c.a + tint.rgb*behind)/max(total,.00001),total);
 } else if (mode == 7) { c.rgb = vec3(dot(c.rgb,vec3(.2126,.7152,.0722)));
 } else if (mode == 8) { c.rgb = vec3(1.0)-c.rgb;
 } else if (mode == 10) {
  c = texture(TEXTURE,UV+vec2(sin(UV.y*20.0)*amount*TEXTURE_PIXEL_SIZE.x,0.0));
  c.rgb /= max(c.a,.00001);
 } else if (mode == 11) {
  c=vec4(texture(curve_lut,vec2(c.r,.5)).r,texture(curve_lut,vec2(c.g,.5)).g,texture(curve_lut,vec2(c.b,.5)).b,texture(curve_lut,vec2(c.a,.5)).a);
  vec2 p=UV/TEXTURE_PIXEL_SIZE-vec2(48.0);
  if(any(lessThan(p,vec2(0.0))) || any(greaterThan(p,content_size))) c.a=0.0;
 } else if (mode == 13) {
  vec3 n=texture(TEXTURE,UV+vec2(0.0,-1.0)*TEXTURE_PIXEL_SIZE).rgb;
  vec3 s=texture(TEXTURE,UV+vec2(0.0,1.0)*TEXTURE_PIXEL_SIZE).rgb;
  vec3 e=texture(TEXTURE,UV+vec2(1.0,0.0)*TEXTURE_PIXEL_SIZE).rgb;
  vec3 w=texture(TEXTURE,UV+vec2(-1.0,0.0)*TEXTURE_PIXEL_SIZE).rgb;
  c.rgb=clamp(c.rgb*(1.0+4.0*amount)-(n+s+e+w)*amount,vec3(0.0),vec3(1.0));
 } else if (mode == 14) {
  vec2 block=max(vec2(1.0),vec2(amount))*TEXTURE_PIXEL_SIZE;
  c=texture(TEXTURE,(floor(UV/block)+.5)*block); c.rgb/=max(c.a,.00001);
 } else if (mode == 15) {
  float noise=fract(sin(dot(FRAGCOORD.xy,vec2(12.9898,78.233)))*43758.5453)-.5;
  c.rgb=clamp(c.rgb+noise*amount,vec3(0.0),vec3(1.0));
 } else if (mode == 16) {
  vec2 shift=vec2(amount,0.0)*TEXTURE_PIXEL_SIZE;
  c.r=texture(TEXTURE,UV+shift).r/max(texture(TEXTURE,UV+shift).a,.00001);
  c.b=texture(TEXTURE,UV-shift).b/max(texture(TEXTURE,UV-shift).a,.00001);
 } else if (mode == 17) {
  float l=dot(c.rgb,vec3(.2126,.7152,.0722));
  vec2 cell=fract(FRAGCOORD.xy/max(2.0,amount))-.5;
  c.rgb=vec3(step(length(cell),sqrt(clamp(l,0.0,1.0))*.7));
 } else if (mode == 18) {
  c.rgb=floor(c.rgb*max(2.0,amount))/(max(2.0,amount)-1.0);
 } else if (mode == 19) {
  vec2 p=UV*2.0-1.0; c.rgb*=1.0-clamp(dot(p,p)*amount,0.0,.95);
 } else if (mode == 20) {
  float l=dot(c.rgb,vec3(.2126,.7152,.0722)); c.rgb=mix(tint.rgb,tint2.rgb,l);
 } else if (mode == 21) {
  float similarity=1.0-smoothstep(max(.001,amount),max(.002,amount*1.6),distance(c.rgb,tint.rgb));
  c.rgb=mix(c.rgb,tint2.rgb,similarity*tint2.a);
 } else if (mode == 22) {
  vec2 p=UV-.5; float radius=length(p); float angle=atan(p.y,p.x)+amount*(.5-radius);
  c=texture(TEXTURE,vec2(cos(angle),sin(angle))*radius+.5); c.rgb/=max(c.a,.00001);
 }
 if (mode == 0 && clipped) {
  vec2 p = UV / TEXTURE_PIXEL_SIZE - vec2(48.0);
  vec2 uv = (clip_origin + clip_axis_x*p.x + clip_axis_y*p.y + vec2(48.0))/clip_size;
  c.a *= (uv.x>=0.0 && uv.y>=0.0 && uv.x<=1.0 && uv.y<=1.0) ? texture(clip_texture,uv).a * clip_opacity : 0.0;
 }
 vec4 result = vec4(c.rgb*c.a,c.a);
 if (mode == 24 && effects_selection_only) {
  vec2 p = (UV / TEXTURE_PIXEL_SIZE - vec2(48.0)) / content_size;
  float selected = has_effect_selection && all(greaterThanEqual(p,vec2(0.0))) && all(lessThanEqual(p,vec2(1.0))) ? texture(effect_selection,p).a : 0.0;
  result = mix(texture(effect_original,UV),result,selected);
 }
 COLOR = result;
}

""";

    public SubViewport viewport { get; set; } = new();
    public SubViewport export_viewport { get; set; } = new();
    public SubViewport composition_viewport { get; set; } = new();
    public bool _composition_enabled { get; set; } = false;
    public Shader _warp_shader { get; set; } = new();
    public TextureRect _export_display { get; set; } = new();
    public KiwiImageDocument? document { get; set; }
    public Settings views { get; set; } = new();
    public string _topology { get; set; } = "";
    public Settings _live_signatures { get; set; } = new();
    public Settings _dirty_layers { get; set; } = new();
    public bool _enabled { get; set; } = true;
    public long _settling_frames { get; set; } = 10;
    public Shader _shader { get; set; } = new();
    public Shader _straight_shader { get; set; } = new();
    public double render_scale { get; set; } = 1.0;
    public bool exporting { get; set; } = false;
    public Vector2I preview_size { get; set; } = Vector2I.Zero;
    public Transform2D preview_transform { get; set; } = Transform2D.Identity;
    public long preview_interactive_limit { get; set; } = 2048;
    public double _preview_zoom { get; set; } = 1.0;
    public Vector2 _preview_origin { get; set; } = Vector2.Zero;
    public bool _interactive_preview { get; set; } = false;
    public long _refine_at_usec { get; set; } = 0;

    public int layer_padding() => ImageRendererOperations.Pad;

    private readonly ImageRendererOperations _operations = new();
    private readonly Dictionary<(ulong Id, string Layer), Callable> _sourceWatches = new();

    public override void _Ready() => _operations.ready(this);
    public override void _Process(double delta) => _operations.process(this);

    public SubViewport _surface(Vector2I dimensions) => _operations.surface(this, dimensions);
    public void sync(KiwiImageDocument value) => _operations.sync(this, value);
    public GArray _effect_stages(KiwiImageLayer layer) => _operations.effect_stages(layer);
    public void _build_layer(KiwiImageLayer layer, Node parent) => _operations.build_layer(this, layer, parent);
    public void _update_layer(KiwiImageLayer layer, Settings view) => _operations.update_layer(this, layer, view);
    public void invalidate_layer(string layer_id) => _operations.invalidate_layer(this, layer_id);

    public void _watch_source(Resource? resource, string layer_id)
    {
        if (resource == null) return;
        var key = (resource.GetInstanceId(), layer_id);
        if (_sourceWatches.ContainsKey(key)) return;
        var callback = Callable.From(() =>
        {
            if (IsInstanceValid(this) && IsInsideTree()) invalidate_layer(layer_id);
        });
        resource.Connect("changed", callback);
        _sourceWatches[key] = callback;
    }

    public override void _ExitTree()
    {
        foreach (var (key, callback) in _sourceWatches)
        {
            var resource = InstanceFromId(key.Id);
            if (IsInstanceValid(resource) && resource.IsConnected("changed", callback))
                resource.Disconnect("changed", callback);
        }
        _sourceWatches.Clear();
        var server = Engine.GetSingleton("RenderingServer");
        var settle = new Callable(this, nameof(_settle_cached_layers));
        if (server.IsConnected(RenderingServer.SignalName.FramePostDraw, settle))
            server.Disconnect(RenderingServer.SignalName.FramePostDraw, settle);
    }

    public Variant _source_stamp(Variant value, string layer_id) => _operations.source_stamp(this, value, layer_id);
    public long _layer_source_stamp(KiwiImageLayer layer) => _operations.layer_source_stamp(this, layer);
    public bool _animated_source(Variant value) => _operations.animated_source(value);
    public bool _layer_needs_time(KiwiImageLayer layer) => _operations.layer_needs_time(this, layer);
    public void _propagate_render_dependencies(Settings affected) => _operations.propagate_render_dependencies(this, affected);
    public void _schedule_cached_layers() => _operations.schedule_cached_layers(this);
    public int _render_dependency_frames(KiwiImageLayer layer, Settings memo, Settings seen) => _operations.render_dependency_frames(this, layer, memo, seen);
    public void _set_layer_update_mode(Settings view, int mode) => _operations.set_layer_update_mode(view, mode);
    public void _settle_cached_layers() => _operations.settle_cached_layers(this);
    public void sync_transforms(KiwiImageDocument value) => _operations.sync_transforms(this, value);
    public Texture2D texture() => _operations.texture(this);
    public Texture2D composition_texture() => _operations.composition_texture(this);
    public void set_composition_preview_enabled(bool enabled) => _operations.set_composition_preview_enabled(this, enabled);
    public Vector2 _content_dimensions(KiwiImageLayer layer) => _operations.content_dimensions(layer);
    public void _update_live_paint(KiwiImageLayer layer, Settings view) => _operations.update_live_paint(this, layer, view);
    public long _live_material_signature(KiwiTextureMaterial material) => _operations.live_material_signature(material);
    public void _collapse_baked_paint(KiwiImageLayer layer) => _operations.collapse_baked_paint(layer);
    public void set_enabled(bool enabled) => _operations.set_enabled(this, enabled);
    public void set_preview_scale(double requested) => _operations.set_preview_scale(this, requested);
    public void set_interactive_preview(bool active) => _operations.set_interactive_preview(this, active);
    public void _apply_preview_resolution() => _operations.apply_preview_resolution(this);
    public double _requested_preview_resolution() => _operations.requested_preview_resolution(this);
    public void set_preview_camera(Vector2 dimensions, Vector2 origin, double zoom) => _operations.set_preview_camera(this, dimensions, origin, zoom);

    public void _connect_frame() =>
        Engine.GetSingleton("RenderingServer").Connect(RenderingServer.SignalName.FramePostDraw, new Callable(this, nameof(_settle_cached_layers)));

    public Node2D _new_drawing(KiwiImageLayer layer) => _new_drawing(layer, true);

    public Node2D _new_drawing(KiwiImageLayer layer, bool source)
    {
        var drawing = new ImageLayerDrawing();
        if (source)
        {
            drawing.layer = layer;
            drawing.source_changed += () => invalidate_layer(layer.id);
        }
        return drawing;
    }

    private async Task<bool> RenderFrames(int frames)
    {
        if (!IsInsideTree() || DisplayServer.GetName() == "headless")
            return false;

        var server = Engine.GetSingleton("RenderingServer");
        for (int frame = 0; frame < frames; frame++)
        {
            await ToSignal(server, RenderingServer.SignalName.FramePostDraw);
            if (!IsInstanceValid(this) || !IsInsideTree() || IsQueuedForDeletion())
                return false;
        }
        return true;
    }

    internal async Task<Image?> ReadSource(KiwiImageLayer? layer)
    {
        var request = _operations.prepare_source_image(this, layer);
        if (request.Count == 0)
            return null;

        string kind = request["kind"].AsString();
        if (kind == "image")
            return request["image"].As<Image>();
        if (kind == "nested")
        {
            var renderer = request["renderer"].As<KiwiImageRenderer>();
            try { return await renderer.ReadSource(request["layer"].As<KiwiImageLayer>()); }
            finally { if (IsInstanceValid(renderer)) renderer.QueueFree(); }
        }
        return await RenderFrames(3) ? _operations.complete_source_image(this, request) : null;
    }

    internal async Task<bool> BakeLiveMaterial(string id)
    {
        var request = _operations.prepare_bake(this, id);
        if (request.Count == 0)
            return false;

        using var materials = new ImageTextureMaterialRendererOperations();
        foreach (var value in request["jobs"].AsGodotArray())
        {
            var job = value.AsGodotDictionary();
            var surface = materials.prepare_preview(this, job["material"].As<Resource>(), job["size"].AsVector2I(),
                job["extent"].AsVector2(), job["mapping"].AsTransform2D(), job["coordinates"].As<Texture2D>(), job["rect"].AsRect2());
            if (!await RenderFrames(3))
            {
                if (IsInstanceValid(surface)) surface.QueueFree();
                return false;
            }
            using var pixels = materials.complete_preview(surface);
            if (!_operations.accept_bake(this, request, job, pixels))
                return false;
        }
        return _operations.complete_bake(this, request);
    }

    internal async Task<Image?> ReadFlattened()
    {
        var request = _operations.prepare_flattened(this);
        return await RenderFrames(request["frames"].AsInt32()) ? _operations.complete_flattened(this, request) : null;
    }

    public Variant source_image(KiwiImageLayer? layer) => GodotAsyncResult.Start(ReadSource(layer));
    public Variant bake_live_material(string template_id) => GodotAsyncResult.Start(BakeLiveMaterial(template_id));
    public Variant flattened() => GodotAsyncResult.Start(ReadFlattened());
}

internal partial class ImageLayerDrawing : Node2D
{
    [Signal] public delegate void source_changedEventHandler();

    public KiwiImageLayer? layer { get; set; }
    public double text_detail { get; set; } = 1;
    public Font? font { get; set; }
    public string font_key { get; set; } = "";
    public GradientTexture2D? gradient { get; set; }
    public NoiseTexture2D? noise { get; set; }
    public long noise_key { get; set; }

    private readonly ImageLayerDrawingOperations _operations = new();

    public override void _Draw() => _operations.draw(this);
}

