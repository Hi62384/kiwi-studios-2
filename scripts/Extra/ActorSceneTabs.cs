using Godot;
using System.Collections.Generic;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ActorSceneTabs : TabBar
{
    private readonly SceneTabsOperations _operations = new();

    public Control? timeline { get; set; }
    public Control? scene_workspace { get; set; }
    public Control? shader_workspace { get; set; }
    public Control? audio_workspace { get; set; }
    public string _audio_scene_id { get; set; } = "";
    public Control? image_workspace { get; set; }
    public Control? model_workspace { get; set; }
    public Control? environment_workspace { get; set; }
    public KiwiTransformationWorkspace? transformation_workspace { get; set; }
    public Control? compositing_workspace { get; set; }
    public MotionTrackingWorkspace? tracking_workspace { get; set; }
    public bool open_tracking(Variant source) => _operations.open_simple_workspace(this, "tracking", source);
    internal bool OpenActorVfxGraph(ActorTimeline model, ActorData actor) => _operations.OpenActorVfxGraph(this, model, actor);
    public bool open_video_tracking(ActorData actor) => _operations.open_video_tracking(this, actor);
    public void _active_tracking_changed() => _operations.active_workspace_changed(this, "tracking");
    public void _tracking_saved(string saved_path, Resource document) => _operations.tracking_saved(this, saved_path, document);
    public void _tracking_to_scene(Resource document, string id) => _operations.tracking_to_scene(this, document, id);
    public void _tracking_proxy_to_scene(Resource document, Mesh mesh) => _operations.tracking_proxy_to_scene(this, document, mesh);
    public void _tracking_light_to_scene(Resource document, Vector3 towardLight, Color tint, double energy)
        => _operations.tracking_light_to_scene(this, document, towardLight, tint, energy,
            Get("tracking_workspace").As<MotionTrackingWorkspace>()?.MatchedShadowSoftness ?? 1,
            Get("tracking_workspace").As<MotionTrackingWorkspace>()?.MatchedAngularSize ?? .5);

    public Godot.Collections.Array<Settings> documents { get; set; } = new();
    public bool _switching { get; set; } = false;
    public int _untitled_counter { get; set; } = 1;
    public int _active_index { get; set; } = -1;

    public override void _Ready() => _operations.ready(this);
    public void _initialize_tabs() => _operations.initialize_tabs(this);
    public void new_scene() => _operations.new_scene(this);
    public void new_shader() => _operations.new_shader(this);
    public void new_image() => _operations.new_image(this);
    public void new_model() => _operations.new_model(this);
    public void new_environment() => _operations.new_environment(this);
    public void new_composition() => _operations.new_composition(this);
    public bool open_composition(Variant value) => _operations.open_simple_workspace(this, "compositing", value);
    public bool open_video_footage(ActorData actor) => _operations.open_footage(this, actor);
    internal bool OpenFootageSource(string source) => _operations.OpenFootageSource(this, source);
    public void _active_compositing_changed() => _operations.active_workspace_changed(this, "compositing");
    public void _compositing_saved(string saved_path, Resource saved_document) => _operations.compositing_saved(this, saved_path, saved_document);
    public bool open_environment(Variant value) => _operations.open_simple_workspace(this, "environment", value);
    public void _active_environment_changed() => _operations.active_workspace_changed(this, "environment");
    public void _environment_saved(string saved_path, RefCounted saved_session) => _operations.environment_saved(this, saved_path, saved_session);
    public void _environment_to_scene(string saved_path) => _operations.workspace_asset_to_scene(this, "environment", saved_path);
    public void _confirm_environment_close(int index) => _operations.confirm_workspace_close(this, index, "environment");
    public void new_transformation() => _operations.new_transformation(this);
    public bool open_transformation(Variant value) => _operations.open_transformation(this, value);
    public void _active_transformation_changed() => _operations.active_workspace_changed(this, "transformation");
    public void _transformation_saved(string path, KiwiTransformationSession edit_session) => _operations.transformation_saved(this, path, edit_session);
    public void _confirm_transformation_close(int index) => _operations.confirm_workspace_close(this, index, "transformation");
    public bool open_model(Variant value) => _operations.open_simple_workspace(this, "model", value);
    public void _active_model_changed() => _operations.active_workspace_changed(this, "model");
    public void _model_saved(string saved_path, RefCounted saved_session) => _operations.model_saved(this, saved_path, saved_session);
    public void _model_to_scene(string saved_path) => _operations.workspace_asset_to_scene(this, "model", saved_path);
    public void _confirm_model_close(int index) => _operations.confirm_workspace_close(this, index, "model");
    public bool open_image(Variant source) => _operations.open_simple_workspace(this, "image", source);
    public bool open_shader(Variant source, Variant parameters) => _operations.open_shader(this, source, parameters);
    public bool open_shader(Variant source) => open_shader(source, default);
    public void load_shader_into_current_tab(string path) => _operations.load_shader_into_current_tab(this, path);
    public Settings _synchronized_shader_state(Settings previous, Variant source, Variant parameters) => _operations.synchronized_shader_state(previous, source, parameters);
    public Settings _synchronized_shader_state(Settings previous, Variant source) => _synchronized_shader_state(previous, source, default);
    public void _connect_compact_shader_editor() => _operations.connect_compact_shader_editor(this);
    public void _external_shader_changed(Variant source) => _operations.external_shader_changed(this, source);
    public bool open_scene(string path) => _operations.open_scene(this, path);
    public void _confirm_image_close(int index) => _operations.confirm_workspace_close(this, index, "image");
    public void _confirm_compositing_close(int index) => _operations.confirm_workspace_close(this, index, "compositing");
    public Error save_current(string path) => (Error)_operations.save_current(this, path);
    public Error save_current() => save_current("");
    public string current_scene_path() => _operations.current_scene_path(this);
    public string current_scene_name() => _operations.current_scene_name(this);
    public void _tab_selected(int index) => _operations.tab_selected(this, index);
    public void _open_index(int index) => _operations.open_index(this, index);
    public void _release_document_history(Settings document) => _operations.release_document_history(this, document);
    public override void _ExitTree() => _operations.exit_tree(this);
    public void _capture_current() => _operations.capture_current(this);
    public void _active_scene_changed() => _operations.active_scene_changed(this);
    public void _add_document(ActorSceneData scene, string path, string title, UndoRedo history) => _operations.add_document(this, scene, path, title, history);
    public void _ensure_new_tab() => _operations.ensure_new_tab(this);
    public ActorSceneData _blank_scene() => (ActorSceneData)_operations.blank_scene();
    public string _new_untitled_name() => _operations.new_untitled_name(this);
    public void _refresh_titles() => _operations.refresh_titles(this);
    public void _filesystem_resource_opened(string path) => _operations.filesystem_resource_opened(this, path);
    public void _file_path_moved(string previous_path,string destination_path) => _operations.file_path_moved(this,previous_path,destination_path);
    public void _show_new_tab_menu() => _operations.show_new_tab_menu(this);
    public Button _new_tab_choice(string label, string description) => _operations.new_tab_choice(label, description);
    public string _shader_identity(Variant source) => _operations.shader_identity(source);
    public string _image_identity(Variant value) => _operations.image_identity(value);
    public string _compositing_identity(Variant value) => _operations.compositing_identity(value);
    public void _active_image_changed() => _operations.active_workspace_changed(this, "image");
    public void _image_saved(Variant source) => _operations.image_saved(this, source);
    public void _active_shader_changed() => _operations.active_workspace_changed(this, "shader");
    public void _shader_saved(Variant source) => _operations.shader_saved(this, source);
    public StyleBoxFlat _tab_style(Color background, Color border) => _operations.tab_style(background, border);
    public void new_audio() => _operations.new_audio(this);
    public bool open_audio(Variant value, Settings binding) => _operations.open_audio(this, value, binding);
    public bool open_audio(Variant value) => open_audio(value, new Settings());
    public string _audio_identity(Variant value) => _operations.audio_identity(value);
    public void _background_audio_changed(KiwiAudioEditSession changed_session) => _operations.background_audio_changed(this, changed_session);
    public void _active_audio_changed() => _operations.active_audio_changed(this);
    public void _audio_saved(Variant value) => _operations.audio_saved(this, value);
    public int _audio_document_index(string id) => _operations.audio_document_index(this, id);
    public int _audio_scene_index_for_id(string id) => _operations.audio_scene_index_for_id(this, id);
    public void _confirm_audio_close(int index) => _operations.confirm_audio_close(this, index);
    public void _audio_to_scene(AudioStream stream, string label) => _operations.audio_to_scene(this, stream, label);
    public void _choose_audio_destination(AudioStream stream, string label, string source_id, string reason) => _operations.choose_audio_destination(this, stream, label, source_id, reason);
    public void _place_audio_in_scene(AudioStream stream, string label, string source_id, string scene_id, Settings binding, bool _rebind) => _operations.place_audio_in_scene(this, stream, label, source_id, scene_id, binding, _rebind);
    public void _place_audio_in_scene(AudioStream stream, string label, string source_id, string scene_id, Settings binding) => _place_audio_in_scene(stream, label, source_id, scene_id, binding, false);
    public static string _association_path(string path)
    {
        using var operations = new SceneTabsOperations();
        return operations.association_path(path);
    }
    public KiwiAudioEditSession? _audio_session_for_index(int index) => _operations.audio_session_for_index(this, index) as KiwiAudioEditSession;
    public int _scene_index_for_association(Settings association) => _operations.scene_index_for_association(this, association);
    public void _set_audio_scene_association(string source_id, string scene_id, string actor_id) => _operations.set_audio_scene_association(this, source_id, scene_id, actor_id);
    public void _relocate_audio_associations(string uid, string previous_path, string destination) => _operations.relocate_audio_associations(this, uid, previous_path, destination);
    public static string _stored_scene_path(string path)
    {
        using var operations = new SceneTabsOperations();
        return operations.stored_scene_path(path);
    }
    public string _audio_saved_document_path(string source_id) => _operations.audio_saved_document_path(this, source_id);
    public bool open_audio_actor(ActorData actor) => _operations.open_audio_actor(this, actor);

    public Settings _shader_binding(Variant context)
    {
        if (context.VariantType != Variant.Type.Dictionary)
            return new Settings();
        var binding = context.AsGodotDictionary();
        var reader = binding.GetValueOrDefault("reader");
        var writer = binding.GetValueOrDefault("writer");
        return EngineVariantDispatch.CallableValid(reader) && EngineVariantDispatch.CallableValid(writer)
            ? new Settings { ["reader"] = reader, ["writer"] = writer }
            : new Settings();
    }

    public void close_scene(int index) => close_scene(index, false);

    public async void close_scene(int index, bool discard_changes)
    {
        var plan = _operations.prepare_close(this, index);
        if (plan.Count == 0)
            return;
        if (plan["recording"].AsBool() && audio_workspace is KiwiAudioWorkspace audio)
            await WaitFor(audio.finish_recording());
        if (ProjectFileThumbnailRequest.Current(this))
            _operations.finish_close(this, plan, discard_changes);
    }

    public Variant _read_linked_shader_parameters(Settings binding)
    {
        using var arguments = new GArray();
        return EngineVariantDispatch.InvokeCallable(binding.GetValueOrDefault("reader"), arguments);
    }

    public async void _save_workspace_close_driver(Settings closing, string kind)
    {
        var plan = _operations.prepare_workspace_close_save(this, closing, kind);
        if (plan.Count == 0)
            return;

        switch (kind)
        {
            case "image" when image_workspace is KiwiImageWorkspace image:
                await WaitFor(image.save());
                break;
            case "model" when model_workspace != null:
                using (var model = new ModelWorkspaceOperations())
                    await WaitFor(Variant.From(model.save(model_workspace)));
                break;
            case "environment" when environment_workspace != null:
                var job = new EnvironmentWorkspaceSaveJob();
                environment_workspace.AddChild(job);
                job.start_mode(environment_workspace, "save");
                if (!job.finished)
                    await ToSignal(job, EnvironmentWorkspaceSaveJob.SignalName.completed);
                break;
            case "transformation" when transformation_workspace != null:
                await WaitFor(transformation_workspace.save());
                break;
        }

        if (ProjectFileThumbnailRequest.Current(this))
            _operations.finish_workspace_close_save(this, plan);
    }

    public async void _save_audio_close_driver(string id)
    {
        if (_operations.prepare_audio_close_save(this, id) is not KiwiAudioEditSession session ||
            audio_workspace is not KiwiAudioWorkspace audio)
            return;
        await WaitFor(audio.save());
        if (ProjectFileThumbnailRequest.Current(this))
            _operations.finish_audio_close_save(this, id, session);
    }

    private async Task WaitFor(Variant request)
    {
        if (request.VariantType == Variant.Type.Signal)
        {
            var completion = request.AsSignal();
            await ToSignal(completion.Owner, completion.Name);
        }
    }
}
