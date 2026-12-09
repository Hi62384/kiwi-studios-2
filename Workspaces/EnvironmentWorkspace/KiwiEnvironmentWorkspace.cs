using Godot;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiEnvironmentWorkspace : Control
{
    private readonly EnvironmentWorkspaceOperations _operations = new();
    private readonly EnvironmentHierarchyOperations _environment_hierarchy = new();
    private readonly EnvironmentScatterInspector _environment_scatter_ui = new();
    private readonly EnvironmentLightingInspector _environment_lighting_ui = new();
    private readonly EnvironmentClimateInspector _environment_climate_ui = new();

    [Signal] public delegate void document_changedEventHandler();
    [Signal] public delegate void environment_savedEventHandler(string path, KiwiEnvironmentSession saved_session);
    [Signal] public delegate void use_in_sceneEventHandler(string path);
    public KiwiEnvironmentSession session { get; set; } = new();
    public KiwiEnvironmentViewport canvas { get; set; } = new();
    public string path { get; set; } = "";
    public Label title { get; set; } = new();
    public Label status { get; set; } = new();
    public ModelHierarchy hierarchy { get; set; } = new();
    public VBoxContainer properties { get; set; } = new();
    public LineEdit search { get; set; } = new();
    public HSplitContainer _split { get; set; } = new();
    public HSplitContainer _right_split { get; set; } = new();
    public VBoxContainer _left { get; set; } = new();
    public ScrollContainer _right { get; set; } = new();
    public HBoxContainer _context { get; set; } = new();
    public bool _building { get; set; } = false;
    public bool _refresh_pending { get; set; } = false;
    public string _last_selection { get; set; } = "";
    public Godot.Collections.Array<string> _recent_assets { get; set; } = new();
    public Button _asset_name { get; set; } = new();
    public Settings _transform_inputs { get; set; } = new();
    public bool _settings_mode { get; set; } = false;
    public bool _climate_mode { get; set; } = false;
    public Settings _collapsed { get; set; } = new();
    public Settings _property_scrolls { get; set; } = new();
    public Godot.Collections.Array<Settings> _generation_jobs { get; set; } = new();
    public Button _generation_cancel { get; set; } = new();
    public RefCounted? _terrain_bake { get; set; }
    public EnvironmentLibrary library { get; set; } = new();
    public Settings _expanded_landforms { get; set; } = new();
    public bool _advanced_generation { get; set; } = false;
    public Settings _failed_volumes { get; set; } = new();

    public override void _Ready() => _operations.ready(this);
    public void _changed() => _operations.changed(this);
    public override void _Process(double _delta) => _operations.process(this);
    public void _refresh_tree() => _environment_hierarchy.refresh(this);
    public void _store_collapsed(TreeItem row) => _environment_hierarchy.store_collapsed(this, row);
    public void _tree_selected(TreeItem item, int column, bool selected) => _environment_hierarchy.selected(this, item, column, selected);
    public void _tree_edited() => _environment_hierarchy.edited(this);
    public void _refresh_context() => _operations.refresh_context(this);
    public void _choose_stamp() => _operations.choose_file(this, "stamp", "", 0);
    public double _transform_value(KiwiModelComponent item, string kind, int axis) => _operations.transform_value(item, kind, axis);
    public void _edit_transform(KiwiModelComponent item, string kind, int axis, double value) => _operations.edit_transform(this, item, kind, axis, value);
    public void _refresh_properties() => _operations.refresh_properties(this);
    public void _restore_property_scroll(string id) => _operations.restore_property_scroll(this, id);
    public void _scatter_instances(KiwiModelComponent item, Resource scatter) => _environment_scatter_ui.instances(this, item, scatter);
    public void _set_scatter_biome(Resource scatter, string id, bool enabled) => _environment_scatter_ui.set_biome(this, scatter, id, enabled);
    public void _biome_properties(KiwiModelComponent item, Resource terrain) => _operations.biome_properties(this, item, terrain);
    public void _water_properties(KiwiModelComponent item, Resource terrain) => _operations.water_properties(this, item, terrain);
    public void _replace_cave(string id, KiwiTerrainCave cave) => _operations.replace_cave(this, id, cave);
    public void _add_cave(int kind) => _operations.add_cave(this, kind);
    public void _add_cave() => _add_cave(0);
    public void _cave_properties(KiwiModelComponent item, Resource terrain) => _operations.cave_properties(this, item, terrain);
    public void _erosion_properties(KiwiModelComponent item, Resource terrain) => _operations.erosion_properties(this, item, terrain);
    public void _generation_properties(KiwiModelComponent item, Resource terrain) => _operations.generation_properties(this, item, terrain);
    public void _library_asset(string asset) => _operations.library_asset(this, asset);
    public void _add_palette_asset(string id) => _operations.choose_file(this, "palette", id, 0);
    internal void RelinkPaletteModel(string id, int index) => _operations.choose_file(this, "replace_palette", id, index);
    public void _environment_properties() => _environment_lighting_ui.properties(this);
    public void _climate_properties() => _environment_climate_ui.properties(this);
    public void _local_weather_properties(Resource source) => _environment_climate_ui.local_properties(this, source);
    public void _choose_world() => _operations.choose_file(this, "world", "", 0);
    public void _add_scatter() => _operations.add_scatter(this);
    public void _command(string command) => _operations.command(this, command);
    public void _place_tool() => _operations.place_tool(this);
    public void _open_model(string source) => _operations.open_model(this, source);
    public void _open_library_source(string source) => _operations.open_library_source(this, source);
    public bool open_source(Variant value, Settings state) => _operations.open_source(this, value, state);
    public bool open_source(Variant value) => open_source(value, new Settings());
    public Settings capture_state() => _operations.capture_state(this);
    public Settings _editor_state() => _operations.editor_state(this);
    public void open_dialog() => _operations.choose_file(this, "open", "", 0);
    public override void _UnhandledKeyInput(InputEvent input) => _operations.unhandled_key_input(this, input);
    public void _regenerate_terrain(string id, Settings settings, bool reset_edits, bool derived_only) => _operations.regenerate_terrain(this, id, settings, reset_edits, derived_only);
    public void _regenerate_terrain(string id, Settings settings) => _regenerate_terrain(id, settings, false, false);
    public void _regenerate_terrain(string id, Settings settings, bool reset_edits) => _regenerate_terrain(id, settings, reset_edits, false);
    public void _cancel_generation(bool suspend_worlds) => _operations.cancel_generation(this, suspend_worlds);
    public void _cancel_generation() => _cancel_generation(true);
    public void _poll_generation() => _operations.poll_generation(this);
    public override void _ExitTree() => _operations.exit_tree(this);
    public Button _button(Node parent, string text, Variant action) => _button(parent, text, action, "");
    public Button _button(Node parent, string text, Variant action, string tooltip)
    {
        var button = new Button { Text = text, TooltipText = tooltip };
        parent.AddChild(button);
        button.Pressed += () =>
        {
            using var arguments = new GArray();
            EngineVariantDispatch.InvokeCallable(action, arguments);
        };
        return button;
    }

    public void _clear(Node parent)
    {
        foreach (Node child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    public DragNumber _value(Node parent, string label, double value, double low, double high, double step, Variant write)
    {
        var row = new HBoxContainer();
        parent.AddChild(row);
        row.AddChild(new Label { Text = label, SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var input = new DragNumber { MinValue = low, MaxValue = high, Step = step, CustomMinimumSize = new Vector2(85, 0) };
        input.SetValueNoSignal(value);
        row.AddChild(input);
        void Commit(double next)
        {
            using var arguments = new GArray { next };
            EngineVariantDispatch.InvokeCallable(write, arguments);
        }
        input.ValueChanged += Commit;
        input.drag_committed += Commit;
        return input;
    }

    public void _heading(string text)
    {
        var label = new Label { Text = text };
        label.AddThemeColorOverride("font_color", new Color("7edbc4"));
        properties.AddChild(label);
    }

    public void _invoke_source_edit(Settings state, Variant value)
    {
        using var arguments = new GArray { value };
        EngineVariantDispatch.InvokeCallable(state["callback"], arguments);
    }

    public void _edit_generation(string id, Variant edit) => _operations.edit_generation(this, id, new Settings { ["callback"] = edit });
    public void _edit_erosion(string id, Variant edit) => _operations.edit_erosion(this, id, new Settings { ["callback"] = edit });
    public void _edit_biomes(string id, Variant edit) => _operations.edit_biomes(this, id, new Settings { ["callback"] = edit });
    public void _edit_water(string id, Variant edit) => _operations.edit_water(this, id, new Settings { ["callback"] = edit });
    public void _edit_caves(string id, Variant edit) => _operations.edit_caves(this, id, new Settings { ["callback"] = edit });

    public void _choose_biome_material(string id, int index) => _operations.choose_file(this, "biome", id, index);
    public void _choose_material(string id) => _choose_material(id, false);
    public void _choose_material(string id, bool paint) => _operations.choose_file(this, paint ? "paint" : "ground", id, 0);

    public Variant choose_asset() => GodotAsyncResult.StartVariant(ChooseAsset());

    private async Task<Variant> ChooseAsset()
    {
        var job = _operations.choose_file(this, "asset", "", 0);
        if (!job.finished)
            await ToSignal(job, EnvironmentWorkspaceFileJob.SignalName.completed);
        return job.result;
    }

    public void _save_component() => StartComponentJob("component", "");
    public void _bake_terrain(string id) => StartComponentJob("bake", id);

    private void StartComponentJob(string mode, string id)
    {
        var job = new EnvironmentWorkspaceComponentJob();
        AddChild(job);
        job.start(this, mode, id);
    }

    public Variant _to_scene() => _save_mode("to_scene");
    public Variant save() => _save_mode("save");
    public Variant save_as() => _save_mode("save_as");
    public Variant _save_mode(string mode) => GodotAsyncResult.StartVariant(SaveRequest(mode, ""));
    public Variant save_to(string destination) => GodotAsyncResult.StartVariant(SaveRequest("", destination));

    private async Task<Variant> SaveRequest(string mode, string destination)
    {
        var job = new EnvironmentWorkspaceSaveJob();
        AddChild(job);
        if (mode.Length > 0)
            job.start_mode(this, mode);
        else
            job.start(this, destination);
        if (!job.finished)
            await ToSignal(job, EnvironmentWorkspaceSaveJob.SignalName.completed);
        return (int)job.result;
    }
}
