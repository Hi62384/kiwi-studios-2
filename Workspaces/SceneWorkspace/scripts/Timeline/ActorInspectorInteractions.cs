using Godot;
using System.Collections.Generic;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class ActorInspector
{
    public int scroll_vertical
    {
        get => content_scroll.ScrollVertical;
        set => content_scroll.ScrollVertical = value;
    }

    public VScrollBar get_v_scroll_bar() => content_scroll.GetVScrollBar();
    public HScrollBar get_h_scroll_bar() => content_scroll.GetHScrollBar();

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete)
            return;
        foreach (var control in new Control[] { fields, content_scroll, main_tabs, section_scroll, section_tabs, identity_fields })
            if (IsInstanceValid(control) && control.GetParent() == null)
                control.Free();
    }

    public override void _Input(InputEvent input)
    {
        if (input is InputEventMouseButton { Pressed: true } mouse && GetGlobalRect().HasPoint(mouse.Position))
            FocusableKeyInput.set_focused_instance(null);
    }

    public void _edit_property(ActorData actor, ActorDefinition definition, StringName key, Variant value) =>
        property_batch.edit(actor, key, value);

    public void _preview_property(ActorData actor, ActorDefinition definition, StringName key, Variant value) =>
        property_batch.preview(actor, key, value);

    public void _commit_property_preview(ActorData actor, ActorDefinition definition, StringName key, Variant original, Variant value) =>
        property_batch.finish(actor, key, original, value);

    public void _label(string text) => _add_label(fields, text);
    public VBoxContainer _category(string text, ActorData actor) => _category(text, actor, "Properties");
    public VBoxContainer _category(string text, ActorData actor, string main_tab) => _section_page(text, main_tab);

    public void _restore_scroll(string actor_id) => _restore_scroll(actor_id, -1);

    public async void _restore_scroll(string actor_id, int revision)
    {
        if (!IsInsideTree())
            return;
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (ProjectFileThumbnailRequest.Current(this))
            _operations.restore_scroll(this, actor_id, revision);
    }

    public void _shader_code_changed(Variant source)
    {
        model?.EmitSignal(ActorTimeline.SignalName.changed);
        CallDeferred(nameof(_rebuild_selected));
    }

    public void _rebuild_selected()
    {
        _actor = null;
        refresh();
    }

    public void _queue_rebuild_selected()
    {
        if (_rebuild_queued)
            return;
        _rebuild_queued = true;
        CallDeferred(nameof(_finish_queued_rebuild));
    }

    public void _finish_queued_rebuild()
    {
        _rebuild_queued = false;
        _rebuild_selected();
    }

    public void refresh_shader_source(Variant source) => _rebuild_selected();

    public Settings shader_workspace_parameter_binding(string actor_id, string[] object_path) =>
        shader_workspace_parameter_binding(actor_id, object_path, null);

    public Settings shader_workspace_parameter_binding(string actor_id, string[] object_path, ActorData? origin_actor)
    {
        var history = model!.history!;
        var reader = Callable.From(() => _operations.read_shader_binding(this, actor_id, object_path, origin_actor));
        var writer = Callable.From<StringName, Variant, string, Variant>((name, value, mode, original) =>
            _operations.write_shader_binding(this, actor_id, object_path, origin_actor, history, name, value, mode, original));
        return new Settings { ["values"] = reader.Call(), ["reader"] = reader, ["writer"] = writer };
    }

    public void _run_inspector_updaters()
    {
        using var args = new GArray();
        foreach (var callback in _updaters)
            EngineVariantDispatch.InvokeCallable(callback, args);
    }

    public void _add_powder_preset_browser(VBoxContainer parent, ActorData actor)
    {
        var browser = new PowderMaterialControl();
        parent.AddChild(browser);
        browser.setup(model!, actor, Variant.From(Callable.From(_queue_rebuild_selected)));
    }

    public void _invoke_font_commit(Variant callback, string family)
    {
        using var args = new GArray { family };
        EngineVariantDispatch.InvokeCallable(callback, args);
    }

    public void _configure_object_slot(ActorResourceSlot slot, ActorProperty property) =>
        slot.accepts_file = Variant.From(Callable.From<string, bool>(path => _object_resource_path_allowed(path, property)));

    public void _configure_file_slot_validation(ActorResourceSlot slot, ActorProperty property) =>
        slot.accepts_file = Variant.From(Callable.From<string, bool>(path => _file_path_allowed(path, property)));

    public void _emit_ui_state_changed() => EmitSignal(SignalName.ui_state_changed);

    public Variant _invoke_inspector_callback(Variant callback, GArray args) =>
        EngineVariantDispatch.InvokeCallable(callback, args);

    public Variant _choose_object_resource(ActorData actor, ActorDefinition definition, ActorProperty property, ActorObjectDefinition objectDefinition) =>
        _choose_object_resource(actor, definition, property, objectDefinition, false);

    public Variant _choose_object_resource(ActorData actor, ActorDefinition definition, ActorProperty property,
        ActorObjectDefinition objectDefinition, bool from_clipboard) =>
        RunRequest(ChooseObjectResource(actor, definition, property, objectDefinition, from_clipboard));

    private async Task ChooseObjectResource(ActorData actor, ActorDefinition definition, ActorProperty property,
        ActorObjectDefinition objectDefinition, bool fromClipboard)
    {
        string path = await Choose(_object_picker_property(property), "Choose " + objectDefinition.display_name, fromClipboard);
        if (!ProjectFileThumbnailRequest.Current(this))
            return;
        if (path == ActorProjectFilePicker.EMPTY_RESOURCE)
        {
            _edit_property(actor, definition, property.id, default);
            _rebuild_selected();
        }
        else if (path.Length > 0)
            _assign_object_resource_path(actor, definition, property, path);
    }

    public Variant _file_resource_menu_action(int id, ActorProperty property, Variant get_value, Variant set_value, Variant update_slot) =>
        RunRequest(FileResourceMenuAction(id, property, get_value, set_value, update_slot));

    private async Task FileResourceMenuAction(int id, ActorProperty property, Variant getter, Variant setter, Variant update)
    {
        if (id is 1 or 7)
        {
            string path = await Choose(property, "Choose " + property.label, id == 7);
            if (!ProjectFileThumbnailRequest.Current(this))
                return;
            if (path == ActorProjectFilePicker.EMPTY_RESOURCE)
            {
                using var values = new GArray { default(Variant) };
                EngineVariantDispatch.InvokeCallable(setter, values);
            }
            else
                _operations.picked_file_resource(this, property, setter, path);
        }
        else if (id == 3)
        {
            using var args = new GArray();
            await SaveFileResource(property, EngineVariantDispatch.InvokeCallable(getter, args), setter);
        }
        else
            _operations.file_resource_menu_action(this, id, property, getter, setter);

        if (ProjectFileThumbnailRequest.Current(this))
        {
            using var args = new GArray();
            EngineVariantDispatch.InvokeCallable(update, args);
        }
    }

    public Variant _save_file_resource(ActorProperty property, Variant value, Variant set_value) =>
        RunRequest(SaveFileResource(property, value, set_value));

    private async Task SaveFileResource(ActorProperty property, Variant value, Variant setter)
    {
        var plan = _operations.prepare_file_save(property, value);
        if (plan.Count == 0)
            return;
        var destination = await ChooseDestination(plan["title"].AsString(), plan["suggested"].AsString(),
            plan["extension"].AsString(), plan["embed"].AsBool(), plan["formats"].AsStringArray(), value);
        if (!ProjectFileThumbnailRequest.Current(this))
            return;
        var request = _operations.begin_file_save(this, property, value, setter, destination);
        if (request.Count == 0)
            return;
        string path = request["path"].AsString();
        bool success = request["media"].AsBool()
            ? await ActorMediaExport.WriteAsync(request["value"], path, property)
            : _write_file_resource(request["value"], path);
        if (ProjectFileThumbnailRequest.Current(this))
            _operations.finish_file_save(this, property, setter, request, success);
    }

    public Variant _save_object_resource(ActorData actor, ActorDefinition definition, ActorProperty property,
        ActorObjectDefinition object_definition, ActorObjectData obj) =>
        _save_actor_object_driver(actor, null, definition, property, object_definition, obj);

    public Variant _save_nested_object_resource(ActorData actor, ActorObjectData owner, ActorObjectDefinition definition,
        ActorProperty property, ActorObjectDefinition object_definition, ActorObjectData obj) =>
        _save_actor_object_driver(actor, owner, definition, property, object_definition, obj);

    public Variant _save_actor_object_driver(ActorData actor, ActorObjectData? owner, Resource definition,
        ActorProperty property, ActorObjectDefinition object_definition, ActorObjectData obj) =>
        RunRequest(SaveActorObject(actor, owner, definition, property, object_definition, obj));

    private async Task SaveActorObject(ActorData actor, ActorObjectData? owner, Resource definition,
        ActorProperty property, ActorObjectDefinition objectDefinition, ActorObjectData obj)
    {
        var plan = _operations.prepare_object_save(actor, property, objectDefinition, obj);
        var result = await ChooseDestination(plan["title"].AsString(), plan["suggested"].AsString(),
            "tres", true, plan["formats"].AsStringArray(), obj);
        if (!ProjectFileThumbnailRequest.Current(this))
            return;
        var request = _operations.begin_object_save(this, actor, owner, definition, property, obj, result);
        if (request.Count == 0)
            return;
        bool success = await ActorMediaExport.WriteAsync(request["value"], request["path"].AsString(), property);
        if (ProjectFileThumbnailRequest.Current(this))
            _operations.finish_object_save(this, actor, owner, definition, property, request, success);
    }

    public Variant _create_project_file(ActorProperty property, string title) =>
        GodotAsyncResult.StartVariant(CreateProjectFile(property, title));

    private async Task<Variant> CreateProjectFile(ActorProperty property, string title)
    {
        var plan = _operations.prepare_project_file(property);
        if (plan.Count == 0)
            return "";
        var result = await ChooseDestination(title, plan["suggested"].AsString(), plan["extension"].AsString(),
            false, System.Array.Empty<string>(), default);
        return ProjectFileThumbnailRequest.Current(this) ? _operations.finish_project_file(property, result) : "";
    }

    public Variant _pick_transformation_asset(ActorData actor, ActorProperty property) =>
        RunRequest(PickTransformationAsset(actor, property));

    private async Task PickTransformationAsset(ActorData actor, ActorProperty property)
    {
        string path = await Choose(property, "Choose Transformation Image 2D", false);
        if (ProjectFileThumbnailRequest.Current(this) && path.Length > 0)
            _operations.assign_transformation_asset(this, actor, property,
                path == ActorProjectFilePicker.EMPTY_RESOURCE ? "" : path);
    }

    public Variant _make_model_unique(Variant get_value, Variant set_value) =>
        RunRequest(MakeModelUnique(get_value, set_value));

    private async Task MakeModelUnique(Variant getter, Variant setter)
    {
        var plan = _operations.prepare_model_unique(this, getter);
        if (plan.Count == 0)
            return;
        var result = await ChooseDestination("Make model unique", plan["suggested"].AsString(), "tres", false,
            System.Array.Empty<string>(), default);
        if (ProjectFileThumbnailRequest.Current(this))
            _operations.finish_model_unique(this, setter, plan, result);
    }

    public Variant _pick_file_reference(ActorObjectData obj, ActorProperty property, ActorObjectData root, bool clipboard) =>
        RunRequest(PickFileReference(obj, property, root, clipboard));

    private async Task PickFileReference(ActorObjectData obj, ActorProperty property, ActorObjectData root, bool clipboard)
    {
        string path = await Choose(_object_picker_property(property), "Choose " + property.label, clipboard);
        if (ProjectFileThumbnailRequest.Current(this))
            _operations.load_file_reference(this, obj, property, root, path);
    }

    public Variant _pick_actor_object_resource(ActorData actor, ActorObjectData? owner, Resource definition,
        ActorProperty property, ActorObjectDefinition object_definition, bool clipboard) =>
        RunRequest(PickActorObject(actor, owner, definition, property, object_definition, clipboard));

    private async Task PickActorObject(ActorData actor, ActorObjectData? owner, Resource definition,
        ActorProperty property, ActorObjectDefinition objectDefinition, bool clipboard)
    {
        string path = await Choose(_object_picker_property(property), "Choose " + objectDefinition.display_name, clipboard);
        if (ProjectFileThumbnailRequest.Current(this))
            _operations.actor_object_resource_chosen(this, actor, owner, definition, property, path);
    }

    private async Task<string> Choose(ActorProperty property, string title, bool clipboard) =>
        (await GodotRequest.Resolve(this, ActorProjectFilePicker.pick(this, property, title, clipboard))).AsString();

    private async Task<Settings> ChooseDestination(string title, string suggested, string extension, bool canEmbed,
        string[] formats, Variant snapshot)
    {
        var result = await GodotRequest.Resolve(this,
            ActorProjectResourceSaveDialog.pick(this, title, suggested, extension, canEmbed, formats, snapshot));
        return result.VariantType == Variant.Type.Dictionary ? result.AsGodotDictionary() : new Settings { ["cancelled"] = true };
    }

    private static Variant RunRequest(Task operation) => GodotAsyncResult.Start(Complete(operation));

    private static async Task<bool> Complete(Task operation)
    {
        await operation;
        return true;
    }
}
