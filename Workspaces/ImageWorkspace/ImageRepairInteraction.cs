using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ImageRepairInteraction : RefCounted
{
    [Signal] public delegate void settings_changedEventHandler();

    public KiwiImageCanvas? canvas { get; set; }
    public ImageRepairEngine engine { get; set; } = new();
    public Control? workspace { get; set; }
    public string mode { get; set; } = "spot";
    public string main_mode { get; set; } = "repair";
    public string repair_source { get; set; } = "nearby";
    public string repair_method { get; set; } = "natural";
    public string texture_source { get; set; } = "procedural";
    public KiwiTextureMaterial? material { get; set; }
    public Settings material_instances { get; set; } = new();
    public Settings custom_materials { get; set; } = new();
    public Settings mode_settings { get; set; } = new();
    public string[] favorites { get; set; } = Array.Empty<string>();
    public string[] recent { get; set; } = Array.Empty<string>();
    public long _material_generation { get; set; } = 0;
    public bool _editable_texture { get; set; } = false;
    public Image? _coverage_base { get; set; }
    public Rect2I _fill_bounds { get; set; } = new Rect2I();
    public Image? _fill_mask { get; set; }
    public Settings config { get; set; } = new() { ["size"] = 40.0,["hardness"] = .3,["strength"] = 1.0,["opacity"] = 1.0,["selection_only"] = true,["aligned"] = true,["sample_mode"] = "current",["source_mode"] = "nearby",["sample_shape"] = "rectangle",["sample_size"] = 64.0,["healing_blend"] = "texture",["texture_preservation"] = 1.0,["patch_size"] = 16,["quality"] = 1,["search_radius"] = 3,["variation"] = .3,["scale"] = 1.0,["rotation"] = 0.0,["offset"] = Vector2.Zero,["spacing"] = 0.0,["density"] = 1.0,["random_rotation"] = 15.0,["random_scale"] = .15,["color_variation"] = .1,["seed"] = 0,["layout"] = "tiled",["behavior"] = "exact",["new_layer"] = false,["clip_alpha"] = false };
    public KiwiImageTextureRecipe recipe { get; set; } = new();
    public bool active { get; set; } = false;
    public bool ending { get; set; } = false;
    public bool sampling { get; set; } = false;
    public Rect2I source_area { get; set; } = new Rect2I();
    public Vector2 source_point { get; set; } = Vector2.Zero;
    public Vector2 sample_document_point { get; set; } = Vector2.Zero;
    public Image? source_image { get; set; }
    public Vector2[] source_points { get; set; } = Array.Empty<Vector2>();
    public string pattern_path { get; set; } = "";
    public KiwiImageLayer? _owner { get; set; }
    public KiwiImageDocument? _document { get; set; }
    public Image? _original { get; set; }
    public Image? _editing { get; set; }
    public Vector2[] _points { get; set; } = Array.Empty<Vector2>();
    public Vector2 _last { get; set; } = Vector2.Zero;
    public Vector2 _anchor { get; set; } = Vector2.Zero;
    public Vector2 _aligned_offset { get; set; } = Vector2.Zero;
    public bool _has_alignment { get; set; } = false;
    public Rect2I _area { get; set; } = new Rect2I();
    public long _latest { get; set; } = 0;
    public long _completed { get; set; } = 0;
    public bool _changed { get; set; } = false;
    public bool _pending { get; set; } = false;
    public Vector2 _sample_start { get; set; } = Vector2.Zero;
    public string _generation_target { get; set; } = "";
    public KiwiImageDocument? _generation_document { get; set; }
    public long _generation_sequence { get; set; } = 0;
    public bool _sample_down { get; set; } = false;
    public Image? _cached_procedural { get; set; }
    public long _procedural_key { get; set; } = 0;
    public Image? _selection { get; set; }
    public float[] _pressures { get; set; } = Array.Empty<float>();
    public Image? _layer_mask { get; set; }
    public bool selection_preview { get; set; } = false;
    public bool _patch_drag { get; set; } = false;
    public Rect2I _patch_rect { get; set; } = new Rect2I();
    public bool _repair_new_layer { get; set; } = false;
    public Vector2 _stroke_source_anchor { get; set; } = Vector2.Zero;
    public Godot.Collections.Array<string> _selected_before { get; set; } = new();
    public bool pick_source { get; set; } = false;
    public bool _sample_region_dragged { get; set; } = false;

    private readonly ImageRepairInteractionOperations _operations = new();

    public void initialize(Control studio) => _operations.initialize(this, studio);
    public Settings settings() => _operations.settings(this);
    public void restore_settings(Settings state) => _operations.restore_settings(this, state);
    public KiwiImageLayer? layer() => _operations.layer(this) as KiwiImageLayer;
    public Vector2 to_pixel(Vector2 document_point, KiwiImageLayer item) => _operations.to_pixel(this, document_point, item);
    public Vector2 to_screen(Vector2 pixel, KiwiImageLayer item) => _operations.to_screen(this, pixel, item);
    public bool handle(InputEvent input) => _operations.handle(this, input);
    public void begin(KiwiImageLayer item, Vector2 point, bool fill) => _operations.begin(this, item, point, fill);
    public void begin(KiwiImageLayer item, Vector2 point) => begin(item, point, false);
    public void process() => _operations.process(this);
    public void _queue(bool fill, bool final) => _operations.queue(this, fill, final);
    public void _queue() => _queue(false, false);
    public void _queue(bool fill) => _queue(fill, false);
    public void finish() => _operations.finish(this);
    public void cancel() => _operations.cancel(this);
    public void _on_preview(Settings result) => _operations.on_preview(this, result);
    public void _on_idle() => _operations.on_idle(this);
    public void refresh_selection_preview() => _operations.refresh_selection_preview(this);
    public void configure(string key, Variant value) => _operations.configure(this, key, value);
    public void choose_material(string id) => _operations.choose_material(this, id);
    public void switch_mode(string next) => _operations.switch_mode(this, next);
    public void apply_material_settings(bool live) => _operations.apply_material_settings(this, live);
    public void apply_material_settings() => apply_material_settings(false);
    public void begin_patch_source(Vector2 at, KiwiImageLayer item) => _operations.begin_patch_source(this, at, item);
    public void generate(string target_id) => _operations.generate(this, target_id);
    public void generate() => generate("");
    public void draw() => _operations.draw(this);

    public static string NAMES_MODE_LABEL(string kind) => kind.Replace('_', ' ').Capitalize();

    public bool _has_selection_inverse() => canvas?._has_selection_warp(true) ?? false;
    public Vector2 _selection_forward_point(Vector2 point) => canvas?._map_selection_point(point) ?? point;

    private bool HostAvailable(Control? host) =>
        IsInstanceValid(this) && IsInstanceValid(host) && host!.IsInsideTree() && !host.IsQueuedForDeletion();

    public async void sample_source(Vector2 document_point)
    {
        try { await SampleSource(document_point); }
        catch (Exception error) { GD.PushError(error.ToString()); }
    }

    private async Task SampleSource(Vector2 position)
    {
        var host = workspace;
        if (!HostAvailable(host) || !_operations.prepare_sample(this, position) || layer() is not { } item)
            return;

        var document = host!.Get("document").As<KiwiImageDocument>();
        var renderer = host.Get("renderer").As<KiwiImageRenderer>();
        renderer.sync(document);
        Image? pixels;
        if (config["sample_mode"].AsString() == "group" && item.parent_id.Length > 0)
        {
            using var editing = new ImageWorkspaceOperations();
            editing.prepare_render_layers(host, new GArray { item.parent_id });
            try { pixels = await renderer.ReadFlattened(); }
            finally { if (HostAvailable(host)) editing.restore_render_layers(host); }
        }
        else pixels = await renderer.ReadFlattened();

        if (!HostAvailable(host) || host.Get("document").AsGodotObject() != document)
            return;
        source_image = pixels;
        source_point = position;
        _operations.complete_sample(this, position);
    }

    public Variant fill_selection() => GodotAsyncResult.StartVariant(FillSelection());

    internal async void FillAndFinish()
    {
        try
        {
            await FillSelection();
            if (HostAvailable(workspace)) finish();
        }
        catch (Exception error) { GD.PushError(error.ToString()); }
    }

    private async Task<Variant> FillSelection()
    {
        var host = workspace;
        if (!HostAvailable(host)) return default;
        var item = _operations.prepare_fill(this) as KiwiImageLayer;
        var document = canvas?.document;
        if (item == null || document == null) return default;
        var localMask = await ImageSelectionFill.Capture(host!, item);
        if (!HostAvailable(host) || !_operations.accept_fill_mask(this, item, document, localMask.As<Texture2D>()))
            return default;
        if (main_mode == "texture" && source_image == null)
            await RefreshMaterial();
        if (HostAvailable(host))
            _operations.complete_fill(this, item);
        return default;
    }

    public Variant refresh_material() => GodotAsyncResult.StartVariant(RefreshMaterial());

    private async Task<Variant> RefreshMaterial()
    {
        var target = canvas;
        if (!IsInstanceValid(target)) return default;
        var request = _operations.prepare_material(this);
        if (request.Count == 0) return default;

        var result = await TextureMaterialRenderer.ReadPreview(target!, request["value"].As<Resource>(),
            request["size"].AsVector2I(), request["extent"].AsVector2(), request["frame"].AsTransform2D(),
            null, new Rect2(0, 0, 1, 1));
        if (HostAvailable(workspace)) _operations.complete_material(this, request, result);
        return default;
    }
}
