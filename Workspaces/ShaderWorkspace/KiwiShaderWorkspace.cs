using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiShaderWorkspace : Control
{
    private readonly ShaderWorkspaceOperations _nativeOperations = new();

    public const string STUDIO_PANORAMA_PATH = "res://resources/environments/ShaderStudioPanorama.png";
    [Signal] public delegate void document_changedEventHandler();
    [Signal] public delegate void shader_savedEventHandler(Variant source);
    public Control editor { get; set; } = new ShaderCodeEditor();
    public SubViewport viewport { get; set; } = new();
    public TextureRect viewport_display { get; set; } = new();
    public Node3D preview_root { get; set; } = new();
    public Node3D mesh_holder { get; set; } = new();
    public Node3D camera_rig { get; set; } = new();
    public Camera3D camera { get; set; } = new();
    public WorldEnvironment environment_node { get; set; } = new();
    public Shader preview_shader { get; set; } = new();
    public ShaderMaterial spatial_material { get; set; } = new();
    public ShaderMaterial sky_material { get; set; } = new();
    public ShaderMaterial canvas_material { get; set; } = new();
    public ShaderMaterial fog_preview_material { get; set; } = new();
    public FogVolume fog_preview { get; set; } = new();
    public GpuParticles3D particle_preview { get; set; } = new();
    public ShaderMaterial particle_material { get; set; } = new();
    public MeshInstance3D fog_preview_guide { get; set; } = new();
    public TextureRect canvas_preview { get; set; } = new();
    public TextureRect canvas_preview_background { get; set; } = new();
    public Variant current_source { get; set; }
    public string current_path { get; set; } = "";
    public string shader_kind { get; set; } = "spatial";
    public OptionButton shape_picker { get; set; } = new();
    public Label mesh_label { get; set; } = new();
    public VBoxContainer? mesh_group { get; set; }
    public VBoxContainer? environment_group { get; set; }
    public VBoxContainer? canvas_image_group { get; set; }
    public Label canvas_image_label { get; set; } = new();
    public Label shader_type_label { get; set; } = new();
    public Button? save_button { get; set; }
    public Button? save_as_button { get; set; }
    public Button? load_shader_button { get; set; }
    public Label status { get; set; } = new();
    public PanelContainer parameters_panel { get; set; } = new();
    public VBoxContainer parameters_list { get; set; } = new();
    public VSplitContainer parameter_code_split { get; set; } = new();
    public Settings parameter_values { get; set; } = new();
    public CheckButton parameter_link { get; set; } = new();
    public Variant linked_parameter_reader { get; set; }
    public Variant linked_parameter_writer { get; set; }
    public bool parameters_linked { get; set; } = false;
    public Settings parameter_expanded { get; set; } = new();
    public ActorRegistry registry { get; set; } = new();
    public bool _loading { get; set; } = false;
    public bool _looking { get; set; } = false;
    public Vector2 _last_mouse { get; set; } = Vector2.Zero;
    public string _mesh_mode { get; set; } = "shape";
    public string _mesh_path { get; set; } = "";
    public string _environment_path { get; set; } = "";
    public string _canvas_image_path { get; set; } = "";
    public bool requires_path { get; set; } = false;
    public double camera_speed { get; set; } = 3.0;
    public Texture2D? _studio_panorama_texture { get; set; }

    public void _build_ui() => _nativeOperations.build_ui(this);
    public void _build_preview() => _nativeOperations.build_preview(this);
    public void open_source(Variant source, Settings state, Settings binding) => _nativeOperations.open_source(this,source,state,binding);
    public void open_source(Variant source) => open_source(source, new Settings(), new Settings());
    public void open_source(Variant source, Settings state) => open_source(source, state, new Settings());
    public Settings capture_state() => _nativeOperations.capture_state(this);
    public void _commit_linked_parameters() => _nativeOperations.commit_linked_parameters(this);
    public void _code_changed() => _nativeOperations.code_changed(this);
    public void _rebind_preview_materials() => _nativeOperations.rebind_preview_materials(this);
    public Variant _preview_parameter_value(Variant value) => _nativeOperations.preview_parameter_value(value);
    public string _shader_type(string source) => _nativeOperations.shader_type(source);
    public void _apply_materials() => _nativeOperations.apply_materials(this);
    public void _update_preview_mode() => _nativeOperations.update_preview_mode(this);
    public void _sync_preview_visibility() => _nativeOperations.sync_preview_visibility(this);
    public void _apply_environment() => _nativeOperations.apply_environment(this);
    public Texture2D? _studio_panorama() => _nativeOperations.studio_panorama(this);
    public void _rebuild_mesh() => _nativeOperations.rebuild_mesh(this);
    public void _update_canvas_texture() => _nativeOperations.update_canvas_texture(this);
    public void _fit_canvas_preview() => _nativeOperations.fit_canvas_preview(this);
    public string _godot_project_path(string path) => _nativeOperations.godot_project_path(path);
    public Texture2D _default_canvas_texture() => _nativeOperations.default_canvas_texture(this);
    public void _build_parameters_section(Control parent) => _nativeOperations.build_parameters_section(this, parent);
    public void _rebuild_parameters() => _nativeOperations.rebuild_parameters(this);
    public void _add_parameter_row(StringName name, int value_type, string hint) => _nativeOperations.add_parameter_row(this, name, value_type, hint);
    public void _add_texture_parameter(VBoxContainer parent, StringName name, Variant value) => _nativeOperations.add_texture_parameter(this, parent, name, value);
    public void _add_noise_property(VBoxContainer parent, StringName parameter_name, ActorObjectData noise, ActorObjectDefinition definition, ActorProperty property, TextureRect preview) => _nativeOperations.add_noise_property(this, parent, parameter_name, noise, definition, property, preview);
    public ActorObjectData? _noise_from_parameter(Variant value) => _nativeOperations.noise_from_parameter(value) as ActorObjectData;
    public void _set_parameter_image_path(StringName name, string path) => _nativeOperations.set_parameter_image_path(this, name, path);
    public Variant _shader_uniform_default(StringName name, int value_type) => _nativeOperations.shader_uniform_default(this,name,value_type);
    public Settings _declared_uniform_default(StringName name, int value_type) => _nativeOperations.declared_uniform_default(editor.Get("code").As<CodeEdit>().Text,name,value_type);
    public void _add_parameter_number(Control parent, StringName name, double value, int value_type, string hint) => _nativeOperations.add_parameter_number(this, parent, name, value, value_type, hint);
    public float[] _hint_range(string hint) => _nativeOperations.hint_range(hint);
    public void _vector_parameter_changed(double next, StringName name, int component, int value_type, string mode, Variant original) => _nativeOperations.vector_parameter_changed(this,next,name,component,value_type,mode,original);
    public void _vector_parameter_changed(double next, StringName name, int component, int value_type) => _vector_parameter_changed(next, name, component, value_type, "edit", default);
    public void _vector_parameter_changed(double next, StringName name, int component, int value_type, string mode) => _vector_parameter_changed(next, name, component, value_type, mode, default);
    public void _set_preview_parameter(StringName name, Variant value, string mode, Variant original) => _nativeOperations.set_preview_parameter(this,name,value,mode,original);
    public void _set_preview_parameter(StringName name, Variant value) => _set_preview_parameter(name, value, "edit", default);
    public void _set_preview_parameter(StringName name, Variant value, string mode) => _set_preview_parameter(name, value, mode, default);
    public void _reset_preview_parameter(StringName name) => _nativeOperations.reset_preview_parameter(this,name);
    public int _uniform_type(StringName name) => _nativeOperations.uniform_type(this,name);
    public Settings _current_parameter_values() => _nativeOperations.current_parameter_values(this);
    public void _parameter_link_toggled(bool enabled) => _nativeOperations.parameter_link_toggled(this,enabled);
    public void _reset_all_preview_parameters() => _nativeOperations.reset_all_preview_parameters(this);
    public void _style_parameter_color(ColorPickerButton button, Color value) => _nativeOperations.style_parameter_color(button,value);
    public void _viewport_input(InputEvent input) => _nativeOperations.viewport_input(this,input);
    public override void _UnhandledKeyInput(InputEvent input) => _nativeOperations.unhandled_key_input(this,input);
    public override void _Process(double delta) => _nativeOperations.process(this,delta);
    public string _viewport_help() => _nativeOperations.viewport_help(this);
    public string _document_title() => _nativeOperations.document_title(this);
    public Button _button(string text, bool accent) => _nativeOperations.button(text,accent);
    public StyleBoxFlat _box(Color background, Color border, int radius) => _nativeOperations.box(background,border,radius);
    public override void _Ready()
    {
        using var definitions = new ActorDefinitionOperations();
        definitions.register_basic_actors(registry);
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _build_ui();
        _build_preview();
        VisibilityChanged += _sync_preview_visibility;
        _sync_preview_visibility();
        SetProcess(true);
    }

    public bool _parameter_binding_valid(string which) => which switch
    {
        "reader" => EngineVariantDispatch.CallableValid(linked_parameter_reader),
        "writer" => EngineVariantDispatch.CallableValid(linked_parameter_writer),
        _ => EngineVariantDispatch.CallableValid(linked_parameter_reader) && EngineVariantDispatch.CallableValid(linked_parameter_writer),
    };

    public Variant _read_linked_parameters() =>
        _parameter_binding_valid("reader") ? EngineVariantDispatch.InvokeCallable(linked_parameter_reader, new GArray()) : default;

    public void _write_linked_parameter(StringName name, Variant value, string mode, Variant original)
    {
        if (!_parameter_binding_valid("writer")) return;
        using var args = new GArray { name, value, mode, original };
        EngineVariantDispatch.InvokeCallable(linked_parameter_writer, args);
    }

    private static Variant WaitFor(ShaderWorkspaceFileJob? job) =>
        job == null || job.finished ? default : Variant.From(new Signal(job, ShaderWorkspaceFileJob.SignalName.completed));

    public Variant save() => WaitFor(_nativeOperations.save(this));
    public Variant save_as() => FileAction("save_as");
    public Variant _choose_mesh() => FileAction("mesh");
    public Variant _choose_shader_file() => FileAction("shader");
    public Variant _choose_environment() => FileAction("environment");
    public Variant _choose_canvas_image() => FileAction("canvas");
    public Variant _choose_parameter_texture(StringName name) => _choose_parameter_texture(name, false);
    public Variant _choose_parameter_texture(StringName name, bool from_clipboard) =>
        WaitFor(_nativeOperations.file_action(this, "parameter", name, from_clipboard));

    private Variant FileAction(string action) => WaitFor(_nativeOperations.file_action(this, action, new StringName(), false));

    private static Node? ClipboardService
    {
        get
        {
            var instance = Variant.From(KiwiSuperClipboardService.active());
            return instance.VariantType == Variant.Type.Object ? instance.AsGodotObject() as Node : null;
        }
    }

    public void _clipboard_action(int id)
    {
        var service = ClipboardService;
        if (!IsInstanceValid(service)) return;
        if (id == 0)
        {
            var shader = new Shader { Code = editor.Get("code").As<CodeEdit>().Text };
            service!.Call("quick_save", shader, _document_title(), "default");
        }
        else service!.Call("toggle");
    }

    public void _copy_parameter_to_clipboard(StringName name)
    {
        var service = ClipboardService;
        if (IsInstanceValid(service))
            service!.Call("quick_save", parameter_values.TryGetValue(name, out var value) ? value : default, name.ToString(), "default");
    }
}
