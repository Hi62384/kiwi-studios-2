using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ShaderCodeEditor : PanelContainer
{
    private readonly ShaderCodeEditorOperations _operations = new();

    [Signal] public delegate void shader_changedEventHandler(Variant source);
    [Signal] public delegate void save_shortcut_requestedEventHandler(bool save_as);
    internal static readonly string[] Completions = { "shader_type spatial;", "shader_type canvas_item;", "shader_type fog;", "render_mode", "uniform", "group_uniforms",
	"void vertex()", "void fragment()", "void light()", "void fog()", "float", "int", "bool",
	"vec2", "vec3", "vec4", "mat2", "mat3", "mat4", "sampler2D", "samplerCube",
	"if", "else", "for", "while", "break", "continue", "return", "discard", "struct", "mix", "clamp", "smoothstep",
	"normalize", "dot", "cross", "reflect", "refract", "texture", "sin", "cos", "pow",
	"VERTEX", "NORMAL", "UV", "COLOR", "ALBEDO", "ALPHA", "ROUGHNESS", "METALLIC",
	"SPECULAR", "EMISSION", "NORMAL_MAP", "NORMAL_MAP_DEPTH", "DENSITY", "WORLD_POSITION",
	"OBJECT_POSITION", "UVW", "SIZE", "SDF", "TIME", "SCREEN_UV" };
    public CodeEdit code { get; set; } = null!;
    public Label title { get; set; } = null!;
    public Label diagnostics { get; set; } = null!;
    public Button documentation_button { get; set; } = null!;
    public ShaderDocumentationPopup? documentation { get; set; }
    public OptionButton workspace_picker { get; set; } = null!;
    public ActorSceneTree scene_tree { get; set; } = null!;
    public VBoxContainer shader_workspace { get; set; } = null!;
    public string current_path { get; set; } = "";
    public Shader? current_shader { get; set; }
    public Timer save_timer { get; set; } = null!;
    public bool _loading { get; set; } = false;
    public bool auto_save_enabled { get; set; } = true;
    public bool dedicated_mode { get; set; } = false;

    public override void _Ready() => _operations.ready(this);
    public void _connect_filesystem() => _operations.connect_filesystem(this);
    public void _open_library_sample(Settings entry) => _operations.open_library_sample(this, entry);
    public void _connect_timeline() => _operations.connect_timeline(this);
    public void _workspace_selected(int index) => _operations.workspace_selected(this, index);
    public StyleBoxFlat _workspace_switcher_panel() => _operations.workspace_switcher_panel();
    public void _style_workspace_picker() => _operations.style_workspace_picker(this);
    public void open_shader(Variant source) => _operations.open_shader(this, source);
    public void save() => _operations.save(this);
    public void _notify_shader_changed(Variant source) => _operations.notify_shader_changed(this, source);
    public void _text_changed() => _operations.text_changed(this);
    public void _validate_syntax() => _operations.validate_syntax(this);
    public string[] _lines_without_comments() => _operations.lines_without_comments(this);
    public void _code_input(InputEvent input) => _operations.code_input(this, input);
    public override void _Input(InputEvent input) => _operations.input(this, input);
    public void _complete_code() => _operations.complete_code(this);
    public CodeHighlighter _make_highlighter() => _operations.make_highlighter();
}
