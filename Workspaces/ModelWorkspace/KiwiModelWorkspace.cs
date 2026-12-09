using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiModelWorkspace : Control
{
    private readonly ModelWorkspaceOperations _operations = new();

    [Signal] public delegate void document_changedEventHandler();
    [Signal] public delegate void model_savedEventHandler(string path, KiwiModelSession saved_session);
    [Signal] public delegate void use_in_sceneEventHandler(string path);
    public KiwiModelSession session { get; set; } = new();
    public KiwiModelViewport canvas { get; set; } = new();
    public string path { get; set; } = "";
    public Variant source { get; set; } = default;
    public Label title { get; set; } = new();
    public Label status { get; set; } = new();
    public ModelHierarchy hierarchy { get; set; } = new();
    public VBoxContainer properties { get; set; } = new();
    public HBoxContainer context { get; set; } = new();
    public Settings mode_buttons { get; set; } = new();
    public bool _refresh_pending { get; set; } = false;
    public bool _property_gesture { get; set; } = false;
    public bool _syncing { get; set; } = false;
    public string _last_geometry { get; set; } = "";
    public double _last_amount { get; set; } = .2;
    public int _last_bevel_segments { get; set; } = 3;
    public double _last_bevel_shape { get; set; } = .5;
    public Godot.Collections.Array<string> _recent { get; set; } = new();
    public TabContainer _inspector_tabs { get; set; } = new();
    public VBoxContainer _modifiers { get; set; } = new();
    public VBoxContainer _surfaces { get; set; } = new();
    public HSplitContainer? _main_split { get; set; }
    public HSplitContainer? _left_split { get; set; }
    public Settings _transform_fields { get; set; } = new();
    public Settings _tool_buttons { get; set; } = new();
    public CheckButton? _snap_button { get; set; }
    public OptionButton? _space_picker { get; set; }
    public bool _layout_ready { get; set; } = false;
    public Settings _pending_panels { get; set; } = new();
    public RefCounted? rig_ui { get; set; }
    private static readonly string[] OperationNames = { "Extrude","Extrude individual","Inset","Bevel","Bridge edges","Collapse edges","Slide edge","Subdivide","Connect vertices","Connect edges","Weld","Smooth","Shade smooth","Shade flat","Flip normals","Make winding consistent","Mark hard edges","Mark smooth edges","Unwrap UV (seams)","Unwrap UV (face atlas)","Triangles to Quads","Quadrangulate","Voxel Remesh","Quad Remesh","Open UV Editor","Separate faces","Join meshes","Duplicate","Mirror duplicate…","Delete","Group","Ungroup","Parent","Unparent","Center origin","Align and distribute","Align face to surface","Project vertices to surface","Retopology face","Retopology surface offset","Refit retopology mesh","Live retopology fit","Select all","Invert selection","Select connected","Select edge loop","Select edge ring","Select boundary edges","Select hard edges","Select non-manifold edges","Select winding conflicts","Grow selection","Shrink selection","Select similar normals","Select material","Frame selected","Frame all","Boolean difference","Boolean union","Boolean intersection","Repeat operation" };
    public static string[] operations() => (string[])OperationNames.Clone();

    public override void _Ready() => _operations.setup(this);
    public Settings _capture_panels() => _operations.capture_panels(this);
    public void _restore_panels(Settings state) => _operations.restore_panels(this, state);
    public override void _Draw() => _operations.draw(this);
    public void _build_theme() => _operations.build_theme(this);
    public void _separator(Node parent) => _operations.separator(parent);
    public void _label(Node parent, string text) => _operations.label(parent, text);
    public void _clear(Node parent) => _operations.clear(parent);
    public void _changed() => _operations.changed(this);
    public override void _Process(double _delta) => _operations.process(this);
    public void _refresh() => _operations.refresh(this);
    public void _sync_transform_fields() => _operations.sync_transform_fields(this);
    public void _transform_value(double value, string kind, int axis) => _operations.transform_value(this, value, kind, axis);
    public void _parameter_value(double value, string id, string field, bool dimensions) => _operations.parameter_value(this, value, id, field, dimensions);
    public void _rebuild_tree() => _operations.rebuild_tree(this);
    public void _tree_input(InputEvent input) => _operations.tree_input(this, input);
    public void _tree_button(TreeItem row, int _column, int _id, int _mouse_button) => _operations.tree_button(this, row);
    public void _tree_selected(TreeItem _row, int _column, bool _selected) => _operations.tree_selected(this, _row, _column, _selected);
    public void _rename() => _operations.rename(this);
    public void _build_modifiers(KiwiModelComponent item) => _operations.build_modifiers(this, item);
    public void _build_surfaces(KiwiModelComponent item) => _operations.build_surfaces(this, item);
    public Variant _load_material() => Variant.From(_operations.load_material(this));
    public Variant _save_material(string component_id, int slot) => Variant.From(_operations.save_material(this, component_id, slot));
    public void create_menu() => _operations.create_menu(this);
    public void _deform_menu() => _operations.deform_menu(this);
    public static bool _matches(string query, string label)
    {
        using var operations = new ModelWorkspaceOperations();
        return operations.matches(query, label);
    }
    public void command_search() => _operations.command_search(this);
    public void run_command(string command) => _operations.run_command(this, command);
    public void _operation_dialog(string kind) => _operations.operation_dialog(this, kind);
    public void _selection(string command) => _operations.selection(this, command);
    public void _separate() => _operations.separate(this);
    public void _center_origin() => _operations.center_origin(this);
    public Variant _boolean(string command) => Variant.From(_operations.boolean(this, command));
    public void _view_command(int index) => _operations.view_command(this, index);
    public void open_source(Variant value, Settings state) => _operations.open_source(this, value, state);
    public void open_source(Variant value) => open_source(value, new Settings());
    public virtual Settings capture_state() => _operations.capture_state(this);
    public override void _ExitTree() => _operations.exit_tree(this);
    public Settings _rig_state() => _operations.rig_state(this);
    public Variant _to_scene_after_save() => Variant.From(_operations.to_scene_after_save(this));
    public Variant open_dialog() => Variant.From(_operations.open_dialog(this));
    public Variant save() => Variant.From(_operations.save(this));
    public Variant save_as() => Variant.From(_operations.save_as(this));
    public Variant save_to_clipboard() => Variant.From(_operations.save_to_clipboard(this));
    public Variant save_to(string destination) => Variant.From(_operations.save_to(this, destination));
    public override void _UnhandledKeyInput(InputEvent input) => _operations.key_input(this, input);
    public async void _initial_layout()
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (ProjectFileThumbnailRequest.Current(this))
            _operations.initial_layout(this);
    }

    public Button _button(Node parent, string label, Variant action) => _button(parent, label, action, "");
    public Button _button(Node parent, string label, Variant action, string tooltip) =>
        _operations.button(parent, label, new ModelChoiceCallback { callback = action }, tooltip);

    public DragNumber _number(Node parent, string label, double value, double minimum, double maximum, double step, Variant setter) =>
        (DragNumber)_operations.number(this, parent, label, value, minimum, maximum, step, new ModelChoiceCallback { callback = setter });

    public Settings _command_choices() => new()
    {
        ["operations"] = new Godot.Collections.Array<string>(OperationNames),
        ["shapes"] = new Godot.Collections.Array<string>(KiwiModelPrimitives.shapes()),
        ["modifiers"] = new Godot.Collections.Array<string>(ModelBooleanOperation.CanBakeImmediately
            ? KiwiModelModifiers.types().Append("Boolean") : KiwiModelModifiers.types()),
    };


    public void _choice_menu(string heading, GArray choices, Variant chosen) =>
        _operations.choice_menu(this, heading, choices, new ModelChoiceCallback { callback = chosen });
}
