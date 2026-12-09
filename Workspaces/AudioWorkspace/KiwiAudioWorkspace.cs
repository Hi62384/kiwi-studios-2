using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioWorkspace : Control
{
    private readonly AudioWorkspaceOperations _operations = new();
    public static readonly string[] AUDIO_EXTENSIONS = {"wav", "mp3", "ogg", "flac"};
    public const string RECORDING_OPTIONS_PATH = "user://audio_workspace_recording.cfg";
    public bool _dirty => session.dirty;
    [Signal] public delegate void document_changedEventHandler();
    [Signal] public delegate void background_document_changedEventHandler(KiwiAudioEditSession changed_session);
    [Signal] public delegate void audio_savedEventHandler(Variant source);
    [Signal] public delegate void use_in_sceneEventHandler(AudioStream stream, string label);
    public KiwiAudioEditSession session { get; set; } = new();
    public Variant source { get; set; }
    public string path { get; set; } = "";
    public string document_path { get; set; } = "";
    public KiwiAudioSourceCache cache { get; set; } = new();
    public KiwiAudioJobs jobs { get; set; } = new();
    public KiwiAudioPlayback playback { get; set; } = new();
    public KiwiAudioAutomationRecording automation_recording { get; set; } = new();
    public OptionButton? _automation_mode { get; set; }
    public Label _automation_target_label { get; set; } = new();
    public Label _automation_status { get; set; } = new();
    public HSlider _automation_fader { get; set; } = new();
    public Timer _automation_release_timer { get; set; } = new();
    public bool _automation_gesture_held { get; set; } = false;
    public Godot.Collections.Array<Settings> _automation_mixer_controls { get; set; } = new();
    public ActorAudioRecorder recorder { get; set; } = new();
    public Settings _record_finalize_context { get; set; } = new();
    public AudioStreamPlayer preview_player { get; set; } = new();
    public KiwiAudioFilePreview asset_file_preview { get; set; } = new();
    public KiwiAudioLibrary library { get; set; } = new();
    public KiwiAudioTimelineCanvas canvas { get; set; } = new();
    public KiwiAudioWaveformCanvas waveform { get; set; } = new();
    public KiwiAudioPatternCanvas piano { get; set; } = new();
    public KiwiAudioPatternCanvas steps { get; set; } = new();
    public VBoxContainer inspector { get; set; } = new();
    public VBoxContainer effects_panel { get; set; } = new();
    public HBoxContainer mixer_panel { get; set; } = new();
    public VBoxContainer analysis_panel { get; set; } = new();
    public TabContainer bottom { get; set; } = new();
    public Settings _pattern_lengths { get; set; } = new();
    public KiwiAudioStepControls step_controls { get; set; } = new();
    public HSplitContainer main_split { get; set; } = new();
    public HSplitContainer right_split { get; set; } = new();
    public VSplitContainer vertical_split { get; set; } = new();
    public Label title_label { get; set; } = new();
    public Label status { get; set; } = new();
    public Label time_label { get; set; } = new();
    public ProgressBar progress { get; set; } = new();
    public Button? play_button { get; set; }
    public Button? record_button { get; set; }
    public Button? send_scene_button { get; set; }
    public CheckButton? loop_button { get; set; }
    public OptionButton? meter_input { get; set; }
    public CheckButton? snap_button { get; set; }
    public SpinBox? tempo_input { get; set; }
    public Timer _edit_timer { get; set; } = new();
    public KiwiAudioEditGesture _parameter_gesture { get; set; } = new();
    public long _parameter_control_id { get; set; } = 0;
    public long _edit_control_id { get; set; } = 0;
    public Godot.Collections.Array<Settings> _mixer_gestures { get; set; } = new();
    public long _interaction_epoch { get; set; } = 0;
    public long _controls_generation { get; set; } = 0;
    public Timer _preview_timer { get; set; } = new();
    public bool _refresh_pending { get; set; } = false;
    public bool _syncing { get; set; } = false;
    public Settings _library_entry { get; set; } = new();
    public Settings _generator_settings { get; set; } = new();
    public long _generator_seed { get; set; } = 1;
    public AudioStreamWav? _preview_stream { get; set; }
    public Godot.Collections.Array<Settings> _variations { get; set; } = new();
    public Settings _preview_payload { get; set; } = new();
    public long _generation { get; set; } = 0;
    public Settings _preview_cache { get; set; } = new();
    public string _wave_clip_id { get; set; } = "";
    public long _relink_generation { get; set; } = 0;
    public Vector2[] _wave_clipboard { get; set; } = System.Array.Empty<Vector2>();
    public long _wave_clipboard_rate { get; set; } = 44100;
    public Settings _analysis_result { get; set; } = new();
    public double _silence_threshold { get; set; } = -42.0;
    public double _silence_minimum { get; set; } = 0.25;
    public double _silence_keep { get; set; } = 0.12;
    public long _silence_generation { get; set; } = 0;
    public Settings _silence_review { get; set; } = new();
    public long _silence_check_at { get; set; } = 0;
    public double _record_start { get; set; } = 0;
    public string _record_track { get; set; } = "";
    public double _record_elapsed { get; set; } = 0;
    public bool _record_busy { get; set; } = false;
    public KiwiAudioEditSession? _record_session { get; set; }
    public bool _record_cancel_requested { get; set; } = false;
    public long _countdown { get; set; } = 0;
    public double _latency_ms { get; set; } = 0;
    public string _last_command { get; set; } = "";
    public Settings _shortcuts { get; set; } = new();
    public Settings _commands { get; set; } = new();
    public Settings _meter_controls { get; set; } = new();
    public Settings _export_options { get; set; } = new() { ["sample_rate"] =44100,["bit_depth"] =24,["bitrate"] =192,["quality"] =6,["include_tail"] =true,["normalize"] =false,["mono"] =false };
    public string _pending_export_action { get; set; } = "";
    public long _render_generation { get; set; } = 0;
    public bool _record_loop { get; set; } = false;
    public long _record_generation { get; set; } = 0;
    public string _record_phase { get; set; } = "idle";
    public Settings _record_preferences { get; set; } = new();
    public KiwiAudioDocument? _record_document { get; set; }
    public KiwiAudioDocument? _record_owner_document { get; set; }
    public string _record_signature { get; set; } = "";
    public bool _record_processed_capture { get; set; } = false;
    public bool _record_previous_loop_enabled { get; set; } = false;
    public double _record_cycle_duration { get; set; } = 0.0;
    public KiwiAudioRecordingBacking? _record_loop_preview { get; set; }
    public KiwiAudioRecordingBacking? _record_prepared { get; set; }
    public string _record_failure { get; set; } = "";
    public string _record_loop_signature { get; set; } = "";
    public KiwiAudioJobs _portable_jobs { get; set; } = new();
    public long _portable_generation { get; set; } = 0;
    public Settings _portable_context { get; set; } = new();
    public KiwiAudioJobs _recovery_jobs { get; set; } = new();
    public KiwiAudioRecovery _recovery_store { get; set; } = new();
    public Label _recovery_status { get; set; } = new();
    public KiwiAudioEditSession? _recovery_seen_session { get; set; }
    public KiwiAudioDocument? _recovery_seen_document { get; set; }
    public long _recovery_seen_revision { get; set; } = -1;
    public long _recovery_quiet_since { get; set; } = 0;
    public long _recovery_last_at { get; set; } = -15000;
    public Settings _recovery_attempts { get; set; } = new();
    public Settings _recovery_checkpoint_context { get; set; } = new();
    public long _recovery_review_generation { get; set; } = 0;
    public Window? _recovery_window { get; set; }
    public long _transport_token { get; set; } = 0;
    public bool _transport_requested { get; set; } = false;
    public KiwiAudioOptionalWorkflows _optional_tools { get; set; } = new();
    public KiwiAudioWorkspaceLayout _layout { get; set; } = new();

    public override void _Ready()
    {
        _operations.ready(this);
    }

    public void _theme()
    {
        _operations.theme(this);
    }

    public StyleBoxFlat _box(Color fill, Color border, long radius)
    {
        return _operations.box(fill, border, (int)radius);
    }
    public StyleBoxFlat _box(Color fill, Color border) => _box(fill, border, 5);

    public Button _button(Node parent, string text, Variant callback, string tooltip)
    {
        return _operations.button(this, parent, text, callback, tooltip);
    }
    public Button _button(Node parent, string text, Variant callback) => _button(parent, text, callback, "");

    public Label _label(Node parent, string text)
    {
        return _operations.label(parent, text);
    }

    public void _clear(Node parent)
    {
        _operations.clear(parent);
    }

    public void _heading(Node parent, string text)
    {
        _operations.heading(parent, text);
    }

    public SpinBox _number(Node parent, string label, double value, double minimum, double maximum, double step, Variant callback, bool live_context)
    {
        return _operations.number(this, parent, label, value, minimum, maximum, step, callback, live_context);
    }
    public SpinBox _number(Node parent, string label, double value, double minimum, double maximum, double step, Variant callback) => _number(parent, label, value, minimum, maximum, step, callback, false);

    public CheckBox _check(Node parent, string label, bool value, Variant callback)
    {
        return _operations.check(this, parent, label, value, callback);
    }

    public OptionButton _choice(Node parent, string label, GArray items, string current, Variant callback)
    {
        return _operations.choice(this, parent, label, items, current, callback);
    }

    public void _edit(string label, Variant callback)
    {
        _operations.edit(this, label, callback);
    }

    public void _commit_parameter_edit()
    {
        _operations.commit_parameter_edit(this);
    }

    public void _discard_parameter_handle()
    {
        _operations.discard_parameter_handle(this);
    }

    public void _finish_control_edits()
    {
        _operations.finish_control_edits(this);
    }

    public bool _mixer_context_current(Control control, KiwiAudioEditSession owner, KiwiAudioDocument document)
    {
        return _operations.mixer_context_current(this, control, owner, document);
    }

    public void _finish_mixer_gesture(Settings state, bool keep)
    {
        _operations.finish_mixer_gesture(this, state, keep);
    }

    public void _bind_mixer_slider(Slider slider, Settings target, Settings track)
    {
        _operations.bind_mixer_slider(this, slider, target, track);
    }

    public void _build_ui()
    {
        _operations.build_ui(this);
    }

    public void _pattern_tab(KiwiAudioPatternCanvas pattern, string label, bool sequencer)
    {
        _operations.pattern_tab(this, pattern, label, sequencer);
    }

    public void _session_changed()
    {
        _operations.session_changed(this);
    }

    public void _refresh_all()
    {
        _operations.refresh_all(this);
    }

    public void _sync_pattern_lengths()
    {
        _operations.sync_pattern_lengths(this);
    }

    public void _selection_changed()
    {
        _operations.selection_changed(this);
    }

    public static Settings resolve_document(Variant value)
    {
        using var operations = new AudioWorkspaceOperations();
        return operations.resolve_document(value, Is<KiwiAudioDocument>(value));
    }

    public void open_source(Variant value, Settings state)
    {
        _operations.open_source(this, value, state, Is<KiwiAudioDocument>(value), state.TryGetValue("session", out var current) && Is<KiwiAudioEditSession>(current));
    }
    public void open_source(Variant value) => open_source(value, new Settings());

    public Settings capture_state()
    {
        var state = _operations.capture_state(this);
        session.CapturedForReuse = true;
        return state;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            if (IsInstanceValid(session)) session.ReleaseHistory();
            return;
        }
        _operations.workspace_notification(this, what);
    }

    public void toggle_playback()
    {
        _operations.toggle_playback(this);
    }

    public void stop()
    {
        _operations.stop(this);
    }

    public void notice(string message)
    {
        _operations.notice(this, message);
    }

    public void _refresh_inspector()
    {
        _operations.refresh_inspector(this);
    }

    public void _instrument_inspector(ActorData actor, Settings track)
    {
        _operations.instrument_inspector(this, actor, track);
    }

    public Settings _effect_owner()
    {
        return _operations.effect_owner(this);
    }

    public bool _effect_editable()
    {
        return _operations.effect_editable(this);
    }

    public void _refresh_effects()
    {
        _operations.refresh_effects(this);
    }

    public void batch_effects()
    {
        _operations.batch_effects(this);
    }

    public void add_effect_dialog()
    {
        _operations.add_effect_dialog(this);
    }

    public void effect_chain_dialog()
    {
        _operations.effect_chain_dialog(this);
    }

    public void _refresh_mixer()
    {
        _operations.refresh_mixer(this);
    }

    public override void _Process(double delta)
    {
        _operations.process(this, delta);
    }

    public Settings _window(string title, Vector2I dimensions)
    {
        return _operations.window(this, title, dimensions);
    }
    public Settings _window(string title) => _window(title, new Vector2I(520, 400));

    public void _name_dialog(string title, string suggested, Variant callback, bool allow_empty)
    {
        _operations.name_dialog(this, title, suggested, callback, allow_empty);
    }
    public void _name_dialog(string title, string suggested, Variant callback) => _name_dialog(title, suggested, callback, false);

    public void _library_selected(Settings entry)
    {
        _operations.library_selected(this, entry);
    }

    public void _generator_inspector()
    {
        _operations.generator_inspector(this);
    }

    public void _edit_preset_tags(Settings entry)
    {
        _operations.edit_preset_tags(this, entry);
    }

    public string _save_preset_tags(string location, string digest, string identity, string[] tags)
    {
        return _operations.save_preset_tags(location, digest, identity, tags);
    }

    public void _library_preview(Settings entry)
    {
        _operations.library_preview(this, entry);
    }

    public void _library_add(Settings entry)
    {
        _operations.library_add(this, entry);
    }

    public void _generate_preview()
    {
        _operations.generate_preview(this);
    }

    public void _set_preview(AudioStreamWav stream, Settings payload)
    {
        _operations.set_preview(this, stream, payload);
    }
    public void _set_preview(AudioStreamWav stream) => _set_preview(stream, new Settings());

    public void _add_preview()
    {
        _operations.add_preview(this);
    }

    public void _asset_dropped(Variant data, double seconds, string track_id)
    {
        _operations.asset_dropped(this, data, seconds, track_id);
    }

    public void add_track_dialog()
    {
        _operations.add_track_dialog(this);
    }

    public void new_pattern(bool drums)
    {
        _operations.new_pattern(this, drums);
    }
    public void new_pattern() => new_pattern(false);

    public void audition_note(long pitch, Settings patch)
    {
        _operations.audition_note(this, (int)pitch, patch);
    }
    public void audition_note(long pitch) => audition_note(pitch, new Settings());

    public void _render_dirty_notes()
    {
        _operations.render_dirty_notes(this);
    }

    public void linked_drums_dialog()
    {
        _operations.linked_drums_dialog(this);
    }

    public void music_dialog()
    {
        _operations.music_dialog(this);
    }

    public void _compose(Settings settings, string role, string section_id)
    {
        _operations.compose(this, settings, role, section_id);
    }
    public void _compose(Settings settings) => _compose(settings, "", "");
    public void _compose(Settings settings, string role) => _compose(settings, role, "");

    public void chord_dialog()
    {
        _operations.chord_dialog(this);
    }

    public void humanize_notes()
    {
        _operations.humanize_notes(this);
    }

    public void arpeggiate_notes()
    {
        _operations.arpeggiate_notes(this);
    }

    public ActorProperty _audio_property()
    {
        return (ActorProperty)_operations.audio_property();
    }

    public void _queue_import(string chosen, double at, string track_id)
    {
        _operations.queue_import(this, chosen, at, track_id);
    }

    public void relink_source()
    {
        _operations.relink_source(this);
    }

    public bool _relink_context_current(Settings context)
    {
        return _operations.relink_context_current(this, context);
    }

    public void _review_audio_relink(Settings data)
    {
        _operations.review_audio_relink(this, data);
    }

    public bool _complete_audio_relink(Settings data)
    {
        return _operations.complete_audio_relink(this, data);
    }

    public void missing_media_dialog()
    {
        _operations.missing_media_dialog(this);
    }

    public bool _media_context_current(Settings data)
    {
        return _operations.media_context_current(this, data);
    }

    public void _show_media_review(Settings data)
    {
        _operations.show_media_review(this, data);
    }

    public void _confirm_media_repair(Settings data)
    {
        _operations.confirm_media_repair(this, data);
    }

    public static Error save_document(KiwiAudioDocument document, string destination)
    {
        using var operations = new AudioWorkspaceOperations();
        return operations.save_document(document, destination);
    }

    public void export_dialog()
    {
        _operations.export_dialog(this);
    }

    public void _start_render(string destination, Settings options, string action)
    {
        _operations.start_render(this, destination, options, action);
    }

    public string _temporary_audio(string label)
    {
        return _operations.temporary_audio(label);
    }

    public void render_preview()
    {
        _operations.render_preview(this);
    }

    public void play_selection()
    {
        _operations.play_selection(this);
    }

    public void render_in_place()
    {
        _operations.render_in_place(this);
    }

    public void bounce_track()
    {
        _operations.bounce_track(this);
    }

    public void freeze_track()
    {
        _operations.freeze_track(this);
    }

    public void unfreeze_track()
    {
        _operations.unfreeze_track(this);
    }

    public void send_to_scene()
    {
        _operations.send_to_scene(this);
    }

    public void save_preset(string kind)
    {
        _operations.save_preset(this, kind);
    }

    public void import_native_preset()
    {
        _operations.import_native_preset(this);
    }

    public void preset_recovery_dialog()
    {
        _operations.preset_recovery_dialog(this);
    }

    public void save_layer_bundle()
    {
        _operations.save_layer_bundle(this);
    }

    public void _audition_native_preset(KiwiAudioPreset preset)
    {
        _operations.audition_native_preset(this, preset);
    }

    public void _persist_preset(KiwiAudioPreset preset)
    {
        _operations.persist_preset(this, preset);
    }

    public void export_timeline_midi()
    {
        _operations.export_timeline_midi(this);
    }

    public Settings _midi_source_export()
    {
        return _operations.midi_source_export(this);
    }

    public void edit_clip(string id)
    {
        _operations.edit_clip(this, id);
    }

    public void _wave_detail(double start, double duration)
    {
        _operations.wave_detail(this, start, duration);
    }

    public void _wave_action(string operation)
    {
        _operations.wave_action(this, operation);
    }

    public void _perform_wave_edit(string operation, double amount)
    {
        _operations.perform_wave_edit(this, operation, amount);
    }

    public void set_sample_value_dialog()
    {
        _operations.set_sample_value_dialog(this);
    }

    public void _spectrogram()
    {
        _operations.spectrogram(this);
    }

    public void sample_noise_profile()
    {
        _operations.sample_noise_profile(this);
    }

    public void analyze_clip()
    {
        _operations.analyze_clip(this);
    }

    public void _refresh_analysis()
    {
        _operations.refresh_analysis(this);
    }

    public void _apply_silences(double keep)
    {
        _operations.apply_silences(this, keep);
    }

    public void review_breaths()
    {
        _operations.review_breaths(this);
    }

    public void _breath_review_ready(Settings result)
    {
        _operations.breath_review_ready(this, result);
    }

    public void review_dialogue_batch()
    {
        _operations.review_dialogue_batch(this);
    }

    public void _dialogue_batch_ready(Settings result)
    {
        _operations.dialogue_batch_ready(this, result);
    }

    public bool _silence_review_current(long token)
    {
        return _operations.silence_review_current(this, token);
    }

    public GArray _silence_choices()
    {
        return _operations.silence_choices(this);
    }

    public void _set_silence_choices(long token, bool value)
    {
        _operations.set_silence_choices(this, token, value);
    }

    public void _refresh_silence_review(long token)
    {
        _operations.refresh_silence_review(this, token);
    }

    public void _apply_silence_review(long token)
    {
        _operations.apply_silence_review(this, token);
    }

    public void _audition_silence_review(long token)
    {
        _operations.audition_silence_review(this, token);
    }

    public void _silence_audition_completed(long token, Settings result)
    {
        _operations.silence_audition_completed(this, token, result);
    }

    public void _stop_silence_audition(long token)
    {
        _operations.stop_silence_audition(this, token);
    }

    public void _close_silence_review(long token)
    {
        _operations.close_silence_review(this, token);
    }
    public void _close_silence_review() => _close_silence_review(-1);

    public string _smart_track_problem(string track_id)
    {
        return _operations.smart_track_problem(this, track_id);
    }

    public string _alignment_problem(GArray ids)
    {
        return _operations.alignment_problem(this, ids);
    }

    public void align_selected()
    {
        _operations.align_selected(this);
    }

    public void match_levels()
    {
        _operations.match_levels(this);
    }

    public void ducking_dialog()
    {
        _operations.ducking_dialog(this);
    }

    public void automation_dialog()
    {
        _operations.automation_dialog(this);
    }

    public void send_dialog()
    {
        _operations.send_dialog(this);
    }

    public void loop_selection()
    {
        _operations.loop_selection(this);
    }

    public void add_marker()
    {
        _operations.add_marker(this);
    }

    public void fit_timeline()
    {
        _operations.fit_timeline(this);
    }

    public Settings _requested_recording_preferences()
    {
        return _operations.requested_recording_preferences(this);
    }

    public bool _save_recording_backing(bool override_shared, bool monitor, bool include)
    {
        return _operations.save_recording_backing(this, override_shared, monitor, include);
    }

    public void recording_options()
    {
        _operations.recording_options(this);
    }

    public void toggle_recording(bool restart_next)
    {
        _operations.toggle_recording(this, restart_next);
    }
    public void toggle_recording() => toggle_recording(false);

    public bool _record_request_owned(long token)
    {
        return _operations.record_request_owned(this, token);
    }

    public bool _record_request_current(long token)
    {
        return _operations.record_request_current(this, token);
    }

    public void _abort_record_preparation(long token, string message)
    {
        _operations.abort_record_preparation(this, token, message);
    }
    public void _abort_record_preparation(long token) => _abort_record_preparation(token, "");

    public void _cancel_record_preparation()
    {
        _operations.cancel_record_preparation(this);
    }

    public void _record_preparation_finished(long token, Settings data)
    {
        _operations.record_preparation_finished(this, token, data);
    }

    public void _begin_record_capture(long token, KiwiAudioRecordingBacking prepared)
    {
        _operations.begin_record_capture(this, token, prepared);
    }

    public bool _record_backing_ready(long id)
    {
        return _operations.record_backing_ready(this, id);
    }

    public void _record_finalized(long token, Settings data)
    {
        _operations.record_finalized(this, token, data);
    }

    public void _restart_record_loop(WeakRef owner, long generation, WeakRef document)
    {
        _operations.restart_record_loop(this, owner, generation, document);
    }

    public void take_dialog()
    {
        _operations.take_dialog(this);
    }

    public void recover_disk_takes()
    {
        _operations.recover_disk_takes(this);
    }

    public void _apply_midi(Settings result)
    {
        _operations.apply_midi(this, result);
    }

    public void _job_completed(string kind, long generation, Variant result)
    {
        _operations.job_completed(this, kind, generation, result);
    }

    public void _apply_composer(Settings data)
    {
        _operations.apply_composer(this, data);
    }

    public void _render_finished(Settings data, long generation)
    {
        _operations.render_finished(this, data, generation);
    }

    public void undo()
    {
        _operations.undo(this);
    }

    public void redo()
    {
        _operations.redo(this);
    }

    public void _register_commands()
    {
        _operations.register_commands(this);
    }

    public void _run_command(string name)
    {
        _operations.run_command(this, name);
    }

    public void command_palette()
    {
        _operations.command_palette(this);
    }

    public void customize_shortcuts()
    {
        _operations.customize_shortcuts(this);
    }

    public void _context_menu(Vector2 at)
    {
        _operations.context_menu(this, at);
    }

    public override void _UnhandledKeyInput(InputEvent input)
    {
        _operations.unhandled_key_input(this, input);
    }

    public bool _requires_exact_preview()
    {
        return _operations.requires_exact_preview(this);
    }

    public AudioStream? _workspace_source(Variant value)
    {
        return _operations.workspace_source(value);
    }

    public string _note_render_key(ActorData actor)
    {
        return _operations.note_render_key(this, actor);
    }

    public void harmonize_notes()
    {
        _operations.harmonize_notes(this);
    }

    public void arrangement_dialog()
    {
        _operations.arrangement_dialog(this);
    }

    public void _transform_section(string id, double start, double duration)
    {
        _operations.transform_section(this, id, start, duration);
    }

    public void sample_map_dialog()
    {
        _operations.sample_map_dialog(this);
    }

    public void fit_notes_to_conductor_dialog()
    {
        _operations.fit_notes_to_conductor_dialog(this);
    }

    public void modulation_matrix_dialog()
    {
        _operations.modulation_matrix_dialog(this);
    }

    public void modulator_dialog(bool generator)
    {
        _operations.modulator_dialog(this, generator);
    }

    public void set_scene_binding(bool bound)
    {
        _operations.set_scene_binding(this, bound);
    }

    public void _remove_preview_file(string file)
    {
        _operations.remove_preview_file(file);
    }

    public void measure_loudness()
    {
        _operations.measure_loudness(this);
    }

    public void effect_automation_dialog(long index)
    {
        _operations.effect_automation_dialog(this, (int)index);
    }

    public void _toggle_loop_transport(bool enabled)
    {
        _operations.toggle_loop_transport(this, enabled);
    }

    public void _set_record_loop(bool enabled)
    {
        _operations.set_record_loop(this, enabled);
    }

    public void _preview_failed(string message)
    {
        _operations.preview_failed(this, message);
    }

    public void _exact_requested(double _seconds)
    {
        _operations.exact_requested(this);
    }

    public void _cancel_exact_playback()
    {
        _operations.cancel_exact_playback(this);
    }

    public void cancel_background_jobs()
    {
        _operations.cancel_background_jobs(this);
    }

    public Settings _generator_payload(Settings entry, Settings settings, long seed_value)
    {
        return _operations.generator_payload(entry, settings, seed_value);
    }

    public bool _preview_matches_controls()
    {
        return _operations.preview_matches_controls(this);
    }

    public void _select_variation(Settings payload)
    {
        _operations.select_variation(this, payload);
    }

    public void _insert_generator_payload(Settings payload, double seconds, string track_id)
    {
        _operations.insert_generator_payload(this, payload, seconds, track_id);
    }

    public void _queue_generator_drop(Settings entry, Settings settings, long seed_value, double seconds, string track_id)
    {
        _operations.queue_generator_drop(this, entry, settings, seed_value, seconds, track_id);
    }

    public Settings _generator_drag_payload(Settings entry)
    {
        return _operations.generator_drag_payload(this, entry);
    }

    public Settings _capture_pattern_view(KiwiAudioPatternCanvas pattern)
    {
        return _operations.capture_pattern_view(pattern);
    }

    public void _restore_pattern_view(KiwiAudioPatternCanvas pattern, Settings state)
    {
        _operations.restore_pattern_view(this, pattern, state);
    }

    public void _toggle_effect_bypass()
    {
        _operations.toggle_effect_bypass(this);
    }

    public string _analysis_identity(ActorData actor)
    {
        return _operations.analysis_identity(actor);
    }

    public bool _analysis_provenance_current(Settings data, long generation)
    {
        return _operations.analysis_provenance_current(this, data, generation);
    }

    public void _accept_analysis_result(Settings data, long generation, bool loudness)
    {
        _operations.accept_analysis_result(this, data, generation, loudness);
    }
    public void _accept_analysis_result(Settings data, long generation) => _accept_analysis_result(data, generation, false);

    public bool _analysis_current()
    {
        return _operations.analysis_current(this);
    }

    public void _add_attack_markers()
    {
        _operations.add_attack_markers(this);
    }

    public void pattern_tags_dialog()
    {
        _operations.pattern_tags_dialog(this);
    }

    public void import_pattern_json()
    {
        _operations.import_pattern_json(this);
    }

    public void export_pattern_json()
    {
        _operations.export_pattern_json(this);
    }

    public void _build_automation_controls(Node parent)
    {
        _operations.build_automation_controls(this, parent);
    }

    public void _bind_automation_fader(Slider fader)
    {
        _operations.bind_automation_fader(this, fader);
    }

    public void _arm_automation_mode(string mode, KiwiAudioEditSession owner_session, long epoch)
    {
        _operations.arm_automation_mode(this, mode, owner_session, epoch);
    }

    public void _automation_status_changed(string message)
    {
        _operations.automation_status_changed(this, message);
    }

    public void _refresh_automation_controls()
    {
        _operations.refresh_automation_controls(this);
    }

    public bool _mixer_target_editable(Settings target)
    {
        return _operations.mixer_target_editable(this, target);
    }

    public bool _automation_consumes(Settings target)
    {
        return _operations.automation_consumes(this, target);
    }

    public void _automation_gesture_start()
    {
        _operations.automation_gesture_start(this);
    }

    public void _automation_control_changed(double value)
    {
        _operations.automation_control_changed(this, value);
    }

    public void _automation_gesture_end()
    {
        _operations.automation_gesture_end(this);
    }

    public void _finish_automation_pass(string reason)
    {
        _operations.finish_automation_pass(this, reason);
    }

    public void _automation_seek(double seconds, bool scrub)
    {
        _operations.automation_seek(this, seconds, scrub);
    }
    public void _automation_seek(double seconds) => _automation_seek(seconds, false);

    public void _choose_automation_record_target(Settings target, string lane_id)
    {
        _operations.choose_automation_record_target(this, target, lane_id);
    }
    public void _choose_automation_record_target(Settings target) => _choose_automation_record_target(target, "");

    public void automation_record_target_dialog()
    {
        _operations.automation_record_target_dialog(this);
    }

    public void _update_automation_readouts()
    {
        _operations.update_automation_readouts(this);
    }

    public override void _ExitTree()
    {
        _operations.exit_tree(this);
    }

    public void _automation_lane_inspector(Settings track)
    {
        _operations.automation_lane_inspector(this, track);
    }

    public void automation_lane_target_dialog(string lane_id, Settings initial)
    {
        _operations.automation_lane_target_dialog(this, lane_id, initial);
    }
    public void automation_lane_target_dialog() => automation_lane_target_dialog("", new Settings());
    public void automation_lane_target_dialog(string lane_id) => automation_lane_target_dialog(lane_id, new Settings());

    public void _show_automation_editor_in_lane(KiwiAudioAutomationCanvas editor)
    {
        _operations.show_automation_editor_in_lane(this, editor);
    }

    public void automation_lane_editor(string lane_id)
    {
        _operations.automation_lane_editor(this, lane_id);
    }

    public void conductor_dialog()
    {
        _operations.conductor_dialog(this);
    }

    public void retime_notes_dialog()
    {
        _operations.retime_notes_dialog(this);
    }

    public static string _stem_destination(string destination, Settings track, Settings used)
    {
        using var operations = new AudioWorkspaceOperations();
        return operations.stem_destination(destination, track, used);
    }

    public string _recovery_id()
    {
        return _operations.recovery_id(this);
    }

    public bool _recovery_safe()
    {
        return _operations.recovery_safe(this);
    }

    public void _recovery_tick()
    {
        _operations.recovery_tick(this);
    }

    public void _queue_recovery_checkpoint(bool manual)
    {
        _operations.queue_recovery_checkpoint(this, manual);
    }
    public void _queue_recovery_checkpoint() => _queue_recovery_checkpoint(false);

    public void _recovery_completed(string kind, long _generation, Variant result)
    {
        _operations.recovery_completed(this, kind, _generation, result);
    }

    public bool _recovery_context_current(Settings context)
    {
        return _operations.recovery_context_current(this, context);
    }

    public void _close_recovery_review()
    {
        _operations.close_recovery_review(this);
    }

    public void review_recovery()
    {
        _operations.review_recovery(this);
    }

    public void _show_recovery_entries(Settings context, GArray entries)
    {
        _operations.show_recovery_entries(this, context, entries);
    }

    public void _request_recovery_restore(Settings context, Settings entry)
    {
        _operations.request_recovery_restore(this, context, entry);
    }

    public bool _portable_current(long token)
    {
        return _operations.portable_current(this, token);
    }

    public void _close_portable_review(long token)
    {
        _operations.close_portable_review(this, token);
    }
    public void _close_portable_review() => _close_portable_review(-1);

    public void review_portable_copy()
    {
        _operations.review_portable_copy(this);
    }

    public void _portable_completed(string kind, long token, Variant result)
    {
        _operations.portable_completed(this, kind, token, result);
    }

    public void _show_portable_inventory(long token)
    {
        _operations.show_portable_inventory(this, token);
    }

    public void _choose_portable_parent(long token)
    {
        _operations.choose_portable_parent(this, token);
    }

    public void _prepare_portable_copy(long token)
    {
        _operations.prepare_portable_copy(this, token);
    }

    public void open_collected_copy()
    {
        _operations.open_collected_copy(this);
    }

    public KiwiAudioDocument _save_snapshot()
    {
        return (KiwiAudioDocument)_operations.save_snapshot(this);
    }
}
