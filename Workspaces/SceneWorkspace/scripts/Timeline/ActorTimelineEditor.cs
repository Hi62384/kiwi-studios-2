using Godot;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ActorTimelineEditor : VBoxContainer
{
    private readonly TimelineEditorOperations _operations = new();

    public static int menu_duplicate() => 101;
    public static int menu_copy() => 102;
    public static int menu_paste() => 103;
    public static int menu_parent() => 104;
    public static int menu_unparent() => 105;
    public static int menu_delete() => 106;
    public static int menu_focus_actor() => 108;
    public static int menu_timing() => 109;
    public ActorTimeline model { get; set; } = new();
    public ActorRegistry registry { get; set; } = new();
    public ActorTimelineCanvas? canvas { get; set; }
    public Button? add_button { get; set; }
    public ActorPicker? actor_picker { get; set; }
    public Button? undo_button { get; set; }
    public Button? redo_button { get; set; }
    public PopupMenu? context_menu { get; set; }
    public DragNumber? start_input { get; set; }
    public DragNumber? end_input { get; set; }
    public HSlider? x_zoom { get; set; }
    public HSlider? y_zoom { get; set; }
    public Label? time_label { get; set; }
    public HScrollBar? h_scroll { get; set; }
    public VScrollBar? v_scroll { get; set; }
    public Godot.Collections.Array<ActorDefinition> _definitions { get; set; } = new();
    public ActorInspector? inspector { get; set; }
    public InteractionHints hints { get; set; } = new();
    public Label? hint_label { get; set; }
    public Node3D? runtime_holder { get; set; }
    public Settings _runtimes { get; set; } = new();
    public KiwiTimelinePhysics physics { get; set; } = new();
    public Settings _particle_seek_states { get; set; } = new();
    public ActorUIGizmo? viewport_gizmo { get; set; }
    public ActorInspectorState inspector_ui_state { get; set; } = new();
    public int _ui_save_revision { get; set; } = 0;
    public string _displayed_section_id { get; set; } = "";
    public string _displayed_focus_id { get; set; } = "";
    public HBoxContainer? breadcrumb_row { get; set; }
    public string _breadcrumb_signature { get; set; } = "";
    public Settings _timeline_section_states { get; set; } = new();
    public CheckButton? snap_button { get; set; }
    public ActorKeyframeEditor? keyframe_editor { get; set; }
    public Button? keyframes_button { get; set; }
    public Control? keyframe_view { get; set; }
    public PanelContainer? breadcrumb_panel { get; set; }
    public HBoxContainer? actor_view { get; set; }
    public ActorKeyframeCanvas? property_overlay { get; set; }
    public Button? play_button { get; set; }
    public Button? magnet_button { get; set; }
    public Button? split_button { get; set; }
    public bool playing { get; set; } = false;
    public bool exporting { get; set; } = false;
    public double _video_duration_override { get; set; } = -1.0;
    public ActorAudioSystem? audio_system { get; set; }
    public ActorAudioRecorder? audio_recorder { get; set; }
    public Button? mic_button { get; set; }
    public Button? mic_options_button { get; set; }
    public Button? screen_button { get; set; }
    public ActorScreenRecorder? screen_recorder { get; set; }
    public double _record_start { get; set; } = 0.0;
    public double _record_elapsed { get; set; } = 0.0;
    public int _record_layer { get; set; } = 0;
    public bool _record_busy { get; set; } = false;
    public SubViewport? _recording_viewport { get; set; }
    public int _saved_viewport_update { get; set; } = 0;
    public int _saved_scene_process { get; set; } = 0;
    public AcceptDialog? timing_dialog { get; set; }
    public Godot.Collections.Array<Settings> _actor_clipboard { get; set; } = new();
    public double _context_time { get; set; } = 0.0;
    public int _context_layer { get; set; } = 0;
    public bool _context_on_actor { get; set; } = false;
    public string _context_section_id { get; set; } = "";
    public Settings _timing_drag_original { get; set; } = new();
    public string _timing_drag_kind { get; set; } = "";
    public Timer? _ui_state_save_timer { get; set; }
    public Project? _ui_state_save_project { get; set; }

    public void set_video_duration(double value) => _operations.set_video_duration(this, value);
    public void reset_video_duration() => _operations.reset_video_duration(this);
    public override void _Ready() => _operations.ready(this);
    public void _inspect_project_resource(string path) => _operations.inspect_project_resource(this, path);
    public Texture2D? _toolbar_icon(string kind) => _operations.toolbar_icon(kind);
    public void _pause_recording_scene(bool paused) => _operations.pause_recording_scene(this, paused);
    public ActorAudioRecorder? _active_recording_audio() => _operations.active_recording_audio(this) as ActorAudioRecorder;
    public bool _recording_timeline_audio() => _operations.recording_timeline_audio(this);
    public void _route_timeline_audio() => _operations.route_timeline_audio(this);
    public ActorClip? _create_recording(AudioStreamWav stream) => _operations.create_recording(this, stream) as ActorClip;
    public void _audio_notice(string message) => _operations.audio_notice(this, message);
    public void toggle_playback() => _operations.toggle_playback(this);
    internal event Action? PreviewFrameAdvanced;
    public override void _Process(double delta)
    {
        if (PreviewFrameAdvanced == null)
        {
            _operations.process(this, delta);
            return;
        }
        double before = canvas?.playhead ?? 0;
        _operations.process(this, delta);
        if (playing && !exporting && !physics.pending && canvas?.playhead > before &&
            audio_recorder?.recording != true && screen_recorder?.recording != true)
            PreviewFrameAdvanced?.Invoke();
    }
    public void set_keyframe_view(bool enabled) => _operations.set_keyframe_view(this, enabled);
    public DragNumber _timing_input(Control parent, string label_text) => (DragNumber)_operations.timing_input(parent, label_text);
    public HSlider _zoom_slider(Control parent, string axis, double minimum, double maximum, double initial, string tooltip) => _operations.zoom_slider(parent, axis, minimum, maximum, initial, tooltip);
    public void _connect_timing_input(DragNumber input, string kind) => _operations.connect_timing_input(this, input, kind);
    public Settings _capture_clip_states() => _operations.capture_clip_states(this);
    public Settings _timing_states(double value, string kind, Settings originals) => _operations.timing_states(this, value, kind, originals);
    public void delete_selected() => _operations.delete_selected(this);
    public void unparent_selected() => _operations.unparent_selected(this);
    public void parent_selected() => _operations.parent_selected(this);
    public void copy_selected() => _operations.copy_selected(this);
    public void duplicate_selected() => _operations.duplicate_selected(this);
    public void paste_copied(bool as_children, double time, int layer) => _operations.paste_copied(this, as_children, time, layer);
    public Godot.Collections.Array<Settings> _capture_selected_snapshots() => _operations.capture_selected_snapshots(this);
    public void _show_context_menu(Vector2 screen_position, bool actor_clicked, double timeline_time, int layer, string root_label, string section_id) => _operations.show_context_menu(this, screen_position, actor_clicked, timeline_time, layer, root_label, section_id);
    public void _show_context_menu(Vector2 screen_position) => _show_context_menu(screen_position, true, -1.0, -1, "", "");
    public void _show_context_menu(Vector2 screen_position, bool actor_clicked) => _show_context_menu(screen_position, actor_clicked, -1.0, -1, "", "");
    public void _show_context_menu(Vector2 screen_position, bool actor_clicked, double timeline_time) => _show_context_menu(screen_position, actor_clicked, timeline_time, -1, "", "");
    public void _show_context_menu(Vector2 screen_position, bool actor_clicked, double timeline_time, int layer) => _show_context_menu(screen_position, actor_clicked, timeline_time, layer, "", "");
    public void _show_context_menu(Vector2 screen_position, bool actor_clicked, double timeline_time, int layer, string root_label) => _show_context_menu(screen_position, actor_clicked, timeline_time, layer, root_label, "");
    public void _context_action_selected(int id) => _operations.context_action_selected(this, id);
    public void focus_selected_actor() => _operations.focus_selected_actor(this);
    public void _update_breadcrumbs() => _operations.update_breadcrumbs(this);
    public void _confirm_delete_section(string section_id) => _operations.confirm_delete_section(this, section_id);
    public void undo() => _operations.undo(this);
    public void redo() => _operations.redo(this);
    public ActorSceneData capture_scene_data(bool duplicate_resources) => (ActorSceneData)_operations.capture_scene_data(this, duplicate_resources);
    public ActorSceneData capture_scene_data() => capture_scene_data(true);
    public void restore_scene_data(ActorSceneData scene, bool retain_previous_history) => _operations.restore_scene_data(this, scene, retain_previous_history);
    public void restore_scene_data(ActorSceneData scene) => restore_scene_data(scene, false);
    public void _setup_runtime_holder() => _operations.setup_runtime_holder(this);
    public void _connect_shader_editor() => _operations.connect_shader_editor(this);
    public void refresh_saved_shader(Variant source) => _operations.refresh_saved_shader(this, source);
    public void _recreate_runtimes() => _operations.recreate_runtimes(this);
    public void _on_model_changed() => _operations.on_model_changed(this);
    public void _sync_runtimes() => _operations.sync_runtimes(this);
    public ActorRuntime? _runtime_for_clip(string clip_id) => _operations.runtime_for_clip(this, clip_id) as ActorRuntime;
    public void _evaluate_runtimes() => _operations.evaluate_runtimes(this);
    public void _update_camera_overlays() => _operations.update_camera_overlays(this);
    public void _sync_particle_seeks() => _operations.sync_particle_seeks(this);
    public void _apply_remote_transforms() => _operations.apply_remote_transforms(this);
    public int _actor_depth(ActorData actor) => _operations.actor_depth(this, actor);
    public void _flush_ui_state_save() => _operations.flush_ui_state_save(this);
    public void _schedule_ui_state_save() => _operations.schedule_ui_state_save(this);
    public override void _Input(InputEvent input) => _operations.input(this, input);
    public override void _UnhandledKeyInput(InputEvent input) => _operations.unhandled_key_input(this, input);
    public bool handle_actor_shortcut(InputEventKey input, bool selection_shortcuts) => _operations.handle_actor_shortcut(this, input, selection_shortcuts);
    public bool handle_actor_shortcut(InputEventKey input) => handle_actor_shortcut(input, true);
    public void _refresh() => _operations.refresh(this);
    public void _update_idle_hint() => _operations.update_idle_hint(this);
    public StyleBoxFlat _box(Color background, Color border) => _operations.box(background, border);
    public void _style_context_menu() => _operations.style_context_menu(this);
    public void _apply_theme() => _operations.apply_theme(this);
    public void _sync_property_overlay() => _operations.sync_property_overlay(this);
}

