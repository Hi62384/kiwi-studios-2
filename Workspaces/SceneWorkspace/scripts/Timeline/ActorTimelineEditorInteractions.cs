using Godot;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class ActorTimelineEditor
{
    public override Variant _Get(StringName property) =>
        property == "video_duration" ? Variant.From(_operations.video_duration(this)) : base._Get(property);
    public bool video_duration_is_custom() => _video_duration_override > 0;

    public void _apply_video_duration(double value)
    {
        _video_duration_override = value;
        model.EmitSignal(ActorTimeline.SignalName.changed);
    }

    public override void _ExitTree()
    {
        physics.Call("dispose");
        _flush_ui_state_save();
        _pause_recording_scene(false);
        if (IsInstanceValid(viewport_gizmo))
            viewport_gizmo!.QueueFree();
        model.ReleaseHistory();
        if (IsInstanceValid(runtime_holder))
            runtime_holder!.QueueFree();
        _runtimes.Clear();
        _particle_seek_states.Clear();
    }

    public Variant toggle_recording() => GodotAsyncResult.StartVariant(ToggleRecording());

    private async Task<Variant> ToggleRecording()
    {
        int operation = _operations.begin_audio_recording_toggle(this);
        if (operation == 1)
        {
            var error = await GodotRequest.Resolve(this, audio_recorder!.start());
            if (ProjectFileThumbnailRequest.Current(this))
                _operations.audio_recording_started(this, error.AsString());
        }
        else if (operation == 2)
        {
            var stream = await GodotRequest.Resolve(this, audio_recorder!.stop());
            if (ProjectFileThumbnailRequest.Current(this))
                _operations.audio_recording_stopped(this, stream.As<AudioStreamWav>());
        }
        return default;
    }

    public Variant _start_screen_recording(Settings options, Settings target) =>
        GodotAsyncResult.StartVariant(StartScreenRecording(options, target));

    private async Task<Variant> StartScreenRecording(Settings options, Settings target)
    {
        if (!_operations.begin_screen_recording(this))
            return default;
        var error = await GodotRequest.Resolve(this, screen_recorder!.start(options, target));
        if (ProjectFileThumbnailRequest.Current(this))
            _operations.screen_recording_started(this, error.AsString());
        return default;
    }

    public Variant _stop_screen_recording() => GodotAsyncResult.StartVariant(StopScreenRecording());

    private async Task<Variant> StopScreenRecording()
    {
        if (!_operations.begin_screen_stop(this))
            return default;
        string path = (await GodotRequest.Resolve(this, screen_recorder!.stop())).AsString();
        if (!ProjectFileThumbnailRequest.Current(this))
            return default;
        _operations.screen_recording_stopped(this, path);
        if (path.Length > 0)
        {
            var dimension = await GodotRequest.Resolve(this, ActorDimensionDialog.choose(this, "Screen Recording"));
            if (ProjectFileThumbnailRequest.Current(this))
                _operations.create_screen_recording(this, path, dimension.AsStringName());
        }
        return default;
    }

    public Button _button(Control parent, string label, Variant action)
    {
        var button = new Button { Text = label };
        button.Pressed += () =>
        {
            using var arguments = new GArray();
            EngineVariantDispatch.InvokeCallable(action, arguments);
        };
        parent.AddChild(button);
        return button;
    }

    public Variant create_actor(int type_index) => GodotAsyncResult.StartVariant(CreateActor(type_index));

    private async Task<Variant> CreateActor(int typeIndex)
    {
        var plan = _operations.prepare_actor_creation(this, typeIndex);
        if (plan.Count == 0)
            return default;

        foreach (var value in plan["prompts"].AsGodotArray())
        {
            var prompt = value.AsGodotDictionary();
            var chosen = await GodotRequest.Resolve(this, ActorProjectFilePicker.pick(this,
                prompt["picker"].As<ActorProperty>(), prompt["title"].AsString(), false));
            if (!ProjectFileThumbnailRequest.Current(this) ||
                !_operations.actor_creation_choice(this, plan, prompt, chosen.AsString()))
                return default;
        }

        _operations.finish_actor_creation(this, plan);
        return default;
    }

    public Variant _create_dropped_actors(string[] paths, double time, int layer) =>
        GodotAsyncResult.StartVariant(CreateDroppedActors(paths, time, layer));

    private async Task<Variant> CreateDroppedActors(string[] paths, double time, int layer)
    {
        canvas!.cancel_drag();
        foreach (string path in paths)
        {
            var plan = _operations.prepare_drop(this, path, time, layer);
            if (plan.Count == 0)
                continue;
            var dimension = new StringName();
            if (plan["dimension"].AsBool())
                dimension = (await GodotRequest.Resolve(this, ActorDimensionDialog.choose(this, plan["title"].AsString()))).AsStringName();
            if (!ProjectFileThumbnailRequest.Current(this))
                return default;
            _operations.finish_drop(this, path, time, layer, plan, dimension);
        }
        _operations.finish_drops(this);
        return default;
    }

    public void _on_shader_source_changed(Variant source) => _recreate_runtimes();

    public void _set_hint_text(string text)
    {
        if (IsInstanceValid(hint_label))
            hint_label!.Text = text;
    }
}
