using Godot;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ActorInspector : VBoxContainer
{
    private readonly ActorInspectorOperations _operations = new();

    [Signal] public delegate void ui_state_changedEventHandler();
    public ActorTimeline? model { get; set; }
    public ActorRegistry? registry { get; set; }
    public VBoxContainer fields { get; set; } = new();
    public ActorData? _actor { get; set; }
    public bool _syncing { get; set; } = false;
    public GArray _updaters { get; set; } = new();
    public RefCounted? hints { get; set; }
    public ActorInspectorState? ui_state { get; set; }
    public bool _restoring_scroll { get; set; } = false;
    public bool _rebuild_queued { get; set; } = false;
    public string _animation_layout_signature { get; set; } = "";
    public ActorPropertyBatch property_batch { get; set; } = new();
    public bool _inspecting_file { get; set; } = false;
    public string _file_selection { get; set; } = "";
    public ScrollContainer content_scroll { get; set; } = new();
    public HBoxContainer main_tabs { get; set; } = new();
    public ScrollContainer section_scroll { get; set; } = new();
    public VBoxContainer section_tabs { get; set; } = new();
    public VBoxContainer identity_fields { get; set; } = new();
    public Settings _sections { get; set; } = new();
    public Settings _main_buttons { get; set; } = new();
    public string _main_tab { get; set; } = "Properties";
    public string _section { get; set; } = "";
    public int _navigation_revision { get; set; } = 0;
    public int _resource_depth { get; set; } = 0;
    public Label? _empty_section { get; set; }

    public void setup(ActorTimeline document, ActorRegistry types, ActorInspectorState? state) => _operations.setup(this, document, types, state);
    public void setup(ActorTimeline document, ActorRegistry types) => setup(document, types, null);
    public void _build_navigation() => _operations.build_navigation(this);
    public void _style_navigation_button(Button button, bool side) => _operations.style_navigation_button(button, side);
    public void _clear_fields() => _operations.clear_fields(this);
    public VBoxContainer _section_page(string title, string main_tab) => _operations.section_page(this, title, main_tab);
    public void _save_page_scroll() => _operations.save_page_scroll(this);
    public void select_main_tab(string title) => _operations.select_main_tab(this, title);
    public void select_section(string title) => _operations.select_section(this, title);
    public void _apply_navigation() => _operations.apply_navigation(this);
    public static string _property_main_tab(ActorProperty property)
    {
        using var operations = new ActorInspectorOperations();
        return operations.property_main_tab(property);
    }
    public bool _inspect_media(string path) => _operations.inspect_media(this, path);
    public void inspect_file_resource(string path) => _operations.inspect_file_resource(this, path);
    public void _add_file_object_value(ActorObjectData obj, ActorObjectDefinition definition, ActorProperty property, VBoxContainer parent, ActorObjectData? save_owner) => _operations.add_file_object_value(this, obj, definition, property, parent, save_owner);
    public void _add_file_object_value(ActorObjectData obj, ActorObjectDefinition definition, ActorProperty property, VBoxContainer parent) => _add_file_object_value(obj, definition, property, parent, null);
    public void _assign_file_object_value(ActorObjectData obj, StringName key, Variant value, ActorObjectData root) => _operations.assign_file_object_value(this, obj, key, value, root);
    public void _add_file_object_reference(ActorObjectData obj, ActorProperty property, VBoxContainer parent, ActorObjectData root) => _operations.add_file_object_reference(this, obj, property, parent, root);
    public void _add_file_shader_uniforms(ActorObjectData obj, VBoxContainer parent) => _operations.add_file_shader_uniforms(this, obj, parent);
    public void _add_file_shader_uniform_value(ActorObjectData obj, VBoxContainer parent, StringName uniform_name, Variant value, Variant default_value, Settings info) => _operations.add_file_shader_uniform_value(this, obj, parent, uniform_name, value, default_value, info);
    public void refresh() => _operations.refresh(this);
    public void _add_transformation_editor(ActorProperty property, ActorDefinition definition, VBoxContainer parent) => _operations.add_transformation_editor(this, property, definition, parent);
    public void _add_skeleton_editor(ActorData actor) => _operations.add_skeleton_editor(this, actor);
    public void _prepare_buttons() => _operations.prepare_buttons(this);
    public Button _font_editor(Control parent, string value, Variant commit) => _operations.font_editor(this, parent, value, commit);
    public void _add_label(Control parent, string text) => _operations.add_label(parent, text);
    public VBoxContainer _stateful_category(string text, string state_id, VBoxContainer parent, string state_key) => _operations.stateful_category(this, text, state_id, parent, state_key);
    public VBoxContainer _stateful_category(string text, string state_id, VBoxContainer parent) => _stateful_category(text, state_id, parent, "");
    public void _scroll_changed(double value) => _operations.scroll_changed(this, value);
    public SpinBox _number(double value, double step) => _operations.number(this, value, step);
    public DragNumber _number_editor(Control parent, double value, ActorProperty property) => (DragNumber)_operations.number_editor(this, parent, value, property);
    public void _set_number_silent(DragNumber input, double value) => _operations.set_number_silent(input, value);
    public OptionButton _choice_editor(Control parent, ActorProperty property, int selected) => _operations.choice_editor(parent, property, selected);
    public void _add_property(ActorProperty property, ActorDefinition definition, VBoxContainer parent) => _operations.add_property(this, property, definition, parent);
    public void _add_object_reference(ActorProperty property, ActorDefinition actor_definition, VBoxContainer parent) => _operations.add_object_reference(this, property, actor_definition, parent);
    public void _add_image_object_preview(ActorObjectData obj, VBoxContainer parent) => _operations.add_image_object_preview(this, obj, parent);
    public void _add_image_editor_button(VBoxContainer parent, ActorObjectData obj) => _operations.add_image_editor_button(this, parent, obj);
    public void _open_image_workspace(Variant value) => _operations.open_image_workspace(this, value);
    public void _object_menu_action(int id, ActorData actor, ActorDefinition actor_definition, ActorProperty property, ActorObjectDefinition object_definition, Godot.Collections.Array<ActorObjectDefinition> creatable_definitions) => _operations.object_menu_action(this, id, actor, null, actor_definition, property, object_definition, (GArray)creatable_definitions);
    public bool _file_path_allowed(string path, ActorProperty property) => _operations.file_path_allowed(this, path, property);
    public void _add_actor_reference(ActorProperty property, ActorDefinition definition, VBoxContainer parent) => _operations.add_actor_reference(this, property, definition, parent);
    public bool _actor_reference_candidate(ActorProperty property, ActorData candidate) => _operations.actor_reference_candidate(this, property, candidate);
    public void _add_file_resource_slot(Control parent, ActorProperty property, Variant get_value, Variant set_value, Variant expand_action, Variant workspace_parameters) => _operations.add_file_resource_slot(this, parent, property, get_value, set_value, expand_action, workspace_parameters);
    public void _add_file_resource_slot(Control parent, ActorProperty property, Variant get_value, Variant set_value) => _add_file_resource_slot(parent, property, get_value, set_value, default, default);
    public void _add_file_resource_slot(Control parent, ActorProperty property, Variant get_value, Variant set_value, Variant expand_action) => _add_file_resource_slot(parent, property, get_value, set_value, expand_action, default);
    public Settings _shader_texture_options() => _operations.shader_texture_options();
    public ActorObjectData? _noise_object_from_value(Variant value) => _operations.noise_object_from_value(this, value) as ActorObjectData;
    public void _add_shader_texture_uniform(VBoxContainer parent, ActorProperty property, Variant get_value, Variant set_value, ActorData? actor, ActorObjectData? file_owner) => _operations.add_shader_texture_uniform(this, parent, property, get_value, set_value, actor, file_owner);
    public void _add_shader_texture_uniform(VBoxContainer parent, ActorProperty property, Variant get_value, Variant set_value) => _add_shader_texture_uniform(parent, property, get_value, set_value, null, null);
    public void _add_shader_texture_uniform(VBoxContainer parent, ActorProperty property, Variant get_value, Variant set_value, ActorData? actor) => _add_shader_texture_uniform(parent, property, get_value, set_value, actor, null);
    public string _file_resource_type_name(ActorProperty property) => _operations.file_resource_type_name(property);
    public bool _is_shader_property(ActorProperty property) => _operations.is_shader_property(property);
    public bool _is_mesh_property(ActorProperty property) => _operations.is_mesh_property(property);
    public string _file_resource_display_name(Variant value) => _operations.file_resource_display_name(value);
    public string _file_resource_tooltip(Variant value) => _operations.file_resource_tooltip(value);
    public Resource? _file_resource_to_embedded(Variant value, ActorProperty property) => _operations.file_resource_to_embedded(value, property);
    public bool _write_file_resource(Variant value, string path) => _operations.write_file_resource(value, path);
    public void _open_shader_resource(Variant value, bool full_workspace, Variant parameters) => _operations.open_shader_resource(this, value, full_workspace, parameters);
    public void _open_shader_resource(Variant value) => _open_shader_resource(value, false, default);
    public void _open_shader_resource(Variant value, bool full_workspace) => _open_shader_resource(value, full_workspace, default);
    public bool _same_value(Variant left, Variant right) => _operations.same_value(left, right);
    public void _add_keyframe_button(Control parent, ActorData actor, ActorProperty property, string[] path, Variant fallback) => _operations.add_keyframe_button(this, parent, actor, property, path, fallback);
    public void _add_keyframe_button(Control parent, ActorData actor, ActorProperty property, string[] path) => _add_keyframe_button(parent, actor, property, path, default);
    public bool _object_resource_path_allowed(string path, ActorProperty property) => _operations.object_resource_path_allowed(this, path, property);
    public bool _property_accepts_image(ActorProperty property) => _operations.property_accepts_image(property);
    public bool _is_raw_image_path(string path) => _operations.is_raw_image_path(path);
    public ActorProperty _object_picker_property(ActorProperty property) => (ActorProperty)_operations.object_picker_property(property);
    public void _assign_object_resource_path(ActorData actor, ActorDefinition actor_definition, ActorProperty property, string path) => _operations.assign_object_resource_path(this, actor, actor_definition, property, path);
    public ActorObjectData? _resolve_object(ActorObjectReference reference) => _operations.resolve_object(reference) as ActorObjectData;
    public StyleBoxFlat _resource_box() => _operations.resource_box();
    public bool _property_is_visible(ActorProperty property, GodotObject owner) => _operations.property_is_visible(this, property, owner);
    public string _animated_layout_signature(ActorData actor) => _operations.animated_layout_signature(this, actor);
    public void _add_nested_object_reference(ActorData actor, ActorObjectData owner, ActorObjectDefinition owner_definition, ActorProperty property, VBoxContainer parent) => _operations.add_nested_object_reference(this, actor, owner, owner_definition, property, parent);
    public void _nested_object_menu_action(int id, ActorData actor, ActorObjectData owner, ActorObjectDefinition owner_definition, ActorProperty property, ActorObjectDefinition object_definition, Godot.Collections.Array<ActorObjectDefinition> creatable_definitions) => _operations.object_menu_action(this, id, actor, owner, owner_definition, property, object_definition, (GArray)creatable_definitions);
    public void _assign_nested_object_resource_path(string path, ActorData actor, ActorObjectData owner, ActorObjectDefinition owner_definition, ActorProperty property) => _operations.assign_nested_object_resource_path(this, path, actor, owner, owner_definition, property);
    public Variant _animated_object_value(ActorData actor, ActorObjectData obj, ActorObjectDefinition definition, ActorProperty property) => _operations.animated_object_value(this, actor, obj, definition, property);
    public void _edit_detached_shader_uniform(ActorObjectData obj, ActorObjectDefinition definition, UndoRedo history, StringName name, Variant value, string mode, Variant original) => _operations.edit_detached_shader_uniform(this, obj, definition, history, name, value, mode, original);
    public void _set_detached_object_property(ActorObjectData obj, StringName key, Variant value) => _operations.set_detached_object_property(obj, key, value);
    public void _add_natural_material_editor(ActorData actor, ActorObjectData obj, ActorObjectDefinition definition, ActorProperty property, VBoxContainer parent, ActorObjectData? save_owner) => _operations.add_natural_material_editor(this, actor, obj, definition, property, parent, save_owner);
    public void _add_natural_material_editor(ActorData actor, ActorObjectData obj, ActorObjectDefinition definition, ActorProperty property, VBoxContainer parent) => _add_natural_material_editor(actor, obj, definition, property, parent, null);
    public void _add_object_value(ActorData actor, ActorObjectData obj, ActorObjectDefinition definition, ActorProperty property, VBoxContainer parent) => _operations.add_object_value(this, actor, obj, definition, property, parent);
    public void _add_shader_uniforms(ActorData actor, ActorObjectData obj, ActorObjectDefinition definition, VBoxContainer parent) => _operations.add_shader_uniforms(this, actor, obj, definition, parent);
    public Godot.Collections.Array<Settings> _shader_uniform_layout(Shader shader, VBoxContainer parent, string state_id, string scope) => _operations.shader_uniform_layout(this, shader, parent, state_id, scope);
    public Shader? _shader_from_value(Variant value) => _operations.shader_from_value(value);
    public Variant _shader_uniform_default(Shader shader, StringName uniform_name, int value_type) => _operations.shader_uniform_default(shader, uniform_name, value_type);
    public void _add_shader_uniform_value(ActorData actor, ActorObjectData obj, ActorObjectDefinition definition, VBoxContainer parent, StringName uniform_name, Variant value, Variant default_value, Settings info) => _operations.add_shader_uniform_value(this, actor, obj, definition, parent, uniform_name, value, default_value, info);
    public bool _add_special_property(ActorProperty property, ActorDefinition definition, VBoxContainer parent) => _operations.add_special_property(this, property, definition, parent);
    public void _add_property_file_slot(Control parent, ActorProperty property, ActorData actor, ActorDefinition definition) => _operations.add_property_file_slot(this, parent, property, actor, definition);
    public void _dispatch_object_menu(int id, ActorData actor, ActorObjectData owner, Resource owner_definition, ActorProperty property, ActorObjectDefinition definition, GArray choices) => _operations.object_menu_action(this, id, actor, owner, owner_definition, property, definition, choices);
    public bool _add_special_object_value(ActorData actor, ActorObjectData obj, ActorObjectDefinition definition, ActorProperty property, VBoxContainer parent) => _operations.add_special_object_value(this, actor, obj, definition, property, parent);
    public void _add_object_file_slot(ActorData actor, ActorObjectData obj, ActorObjectDefinition definition, ActorProperty property, VBoxContainer parent) => _operations.add_object_file_slot(this, actor, obj, definition, property, parent);
    public void _add_object_font(ActorData actor, ActorObjectData obj, ActorObjectDefinition definition, ActorProperty property, VBoxContainer parent) => _operations.add_object_font(this, actor, obj, definition, property, parent);
    public void _add_uniform_texture_slot(ActorData actor, ActorObjectData obj, ActorObjectDefinition definition, VBoxContainer parent, StringName uniform_name, string title) => _operations.add_uniform_texture_slot(this, actor, obj, definition, parent, uniform_name, title);
    public bool _add_special_file_value(ActorObjectData obj, ActorObjectDefinition definition, ActorProperty property, VBoxContainer parent, ActorObjectData save_owner) => _operations.add_special_file_value(this, obj, definition, property, parent, save_owner);
    public void _add_saved_object_file_slot(ActorObjectData obj, ActorObjectDefinition definition, ActorProperty property, VBoxContainer parent, ActorObjectData save_owner) => _operations.add_saved_object_file_slot(this, obj, definition, property, parent, save_owner);
    public void _add_file_uniform_texture(ActorObjectData obj, VBoxContainer parent, StringName uniform_name, string title) => _operations.add_file_uniform_texture(this, obj, parent, uniform_name, title);
    public void _selection_requested() => _operations.selection_requested(this);
}
