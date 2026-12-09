using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiAudioWorkspace
{
    private static bool Is<T>(Variant value) where T : GodotObject =>
        value.VariantType == Variant.Type.Object && value.AsGodotObject() is T;

    public void _connect_control(Control control, string signal_name, Variant callback) =>
        EngineVariantDispatch.Call(control, "connect", new GArray { signal_name, callback });

    public void _invoke_value(Variant callback, Variant value) =>
        EngineVariantDispatch.InvokeCallable(callback, new GArray { value });

    public void _invoke_action(Variant callback) =>
        EngineVariantDispatch.InvokeCallable(callback, new GArray());

    public RefCounted _new_parameter_gesture() => new KiwiAudioEditGesture();
    public KiwiAudioEditSession _new_audio_session() => new();

    public void _refresh_project_filesystem()
    {
        using var filesystem = new LocalProjectFilesystemOperations();
        filesystem.update_root_folder();
    }

    public void provider_status() => _optional_tools.configure();

    private bool RequestOwnerAvailable => IsInstanceValid(this) && IsInsideTree() && !IsQueuedForDeletion();

    private async Task<Variant> AwaitValue(Variant value)
    {
        if (value.VariantType != Variant.Type.Signal)
            return value;

        Signal signal = value.AsSignal();
        Variant[] args = await ToSignal(signal.Owner, signal.Name);
        return args.Length > 0 ? args[0] : default;
    }

    private Variant RunRequest(Task task)
    {
        if (task.IsCompleted)
        {
            ReportResult(task);
            return default;
        }

        var completion = new AudioWorkspaceCompletion();
        FinishRequest(task, completion);
        return Variant.From(new Signal(completion, AudioWorkspaceCompletion.SignalName.finished));
    }

    private static async void FinishRequest(Task task, AudioWorkspaceCompletion completion)
    {
        try
        {
            await task;
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
        }
        finally
        {
            completion.EmitSignal(AudioWorkspaceCompletion.SignalName.finished);
        }
    }

    private static void ReportResult(Task task)
    {
        if (task.IsFaulted)
            GD.PushError(task.Exception!.GetBaseException().ToString());
    }

    private async Task<string> PickFile(Node owner, ActorProperty property, string title) =>
        (await AwaitValue(ActorProjectFilePicker.pick(owner, property, title, false))).AsString();

    private async Task<Settings> PickDestination(string title, string name, string extension, string[] formats, Variant snapshot = default) =>
        (await AwaitValue(ActorProjectResourceSaveDialog.pick(this, title, name, extension, false, formats, snapshot))).AsGodotDictionary();

    public void choose_effect_impulse(Settings effect) => RunRequest(ChooseEffectImpulse(effect));

    private async Task ChooseEffectImpulse(Settings effect)
    {
        var context = _operations.picker_context(this);
        string chosen = await PickFile(this, _audio_property()!, "Choose convolution impulse response");
        if (RequestOwnerAvailable)
            _operations.complete_effect_impulse(this, context, effect, chosen, chosen == ActorProjectFilePicker.EMPTY_RESOURCE);
    }

    public void import_audio() => RunRequest(ImportAudio());

    private async Task ImportAudio()
    {
        var context = _operations.picker_context(this);
        string chosen = await PickFile(this, _audio_property()!, "Import project audio");
        if (RequestOwnerAvailable)
            _operations.complete_import(this, context, chosen, chosen == ActorProjectFilePicker.EMPTY_RESOURCE);
    }

    public void open_dialog() => RunRequest(OpenDialog());

    private async Task OpenDialog()
    {
        var property = _operations.file_property(new[] { "tres", "res", "wav", "mp3", "ogg", "flac" });
        string chosen = await PickFile(this, (ActorProperty)property, "Open audio composition or source");
        if (RequestOwnerAvailable)
            _operations.complete_open(this, chosen, chosen == ActorProjectFilePicker.EMPTY_RESOURCE);
    }

    public void _pick_audio_relink(Settings context, GArray ids) => RunRequest(PickAudioRelink(context, ids));

    private async Task PickAudioRelink(Settings context, GArray ids)
    {
        if (!_relink_context_current(context))
        {
            notice("The composition or selection changed. Start relinking again.");
            return;
        }

        string chosen = await PickFile(this, _audio_property()!, "Choose replacement audio (preserve source windows)");
        if (RequestOwnerAvailable && chosen != ActorProjectFilePicker.EMPTY_RESOURCE)
            _operations.complete_relink_pick(this, context, ids, chosen);
    }

    public Variant save() => RunRequest(Save());

    private async Task Save()
    {
        var request = _operations.prepare_save(this);
        Settings target = new();
        if (request["pick"].AsBool())
        {
            string extension = request["extension"].AsString();
            target = await PickDestination("Save editable audio composition", request["title"].AsString() + ".audio",
                extension, new[] { extension }, new Callable(this, nameof(_save_snapshot)));
        }
        if (RequestOwnerAvailable)
            _operations.complete_save(this, request, target);
    }

    public void _choose_export(Settings options) => RunRequest(ChooseExport(options));

    private async Task ChooseExport(Settings options)
    {
        var request = _operations.prepare_export(this, options);
        if (request.Count == 0)
            return;

        var target = await PickDestination("Export audio", request["title"].AsString(), "wav", AUDIO_EXTENSIONS);
        if (RequestOwnerAvailable)
            _operations.complete_export(this, request, target, options);
    }

    public void save_preview_audio() => RunRequest(SavePreviewAudio());

    private async Task SavePreviewAudio()
    {
        var request = _operations.prepare_preview_save(this);
        if (request.Count == 0)
            return;

        var target = await PickDestination("Save generated audio", request["payload"].AsGodotDictionary()["label"].AsString(), "wav", AUDIO_EXTENSIONS);
        if (RequestOwnerAvailable)
            _operations.complete_preview_save(this, request, target);
    }

    public void export_native_preset(KiwiAudioPreset preset) => RunRequest(ExportNativePreset(preset));

    private async Task ExportNativePreset(KiwiAudioPreset preset)
    {
        var copy = _operations.prepare_native_preset_export(preset);
        if (copy == null)
            return;

        var target = await PickDestination("Export native audio preset", copy.Get("label").AsString(), "tres", new[] { "tres" });
        if (RequestOwnerAvailable)
            _operations.complete_native_preset_export(this, copy, target);
    }

    public void choose_instrument_sample() => RunRequest(ChooseInstrumentSample());

    private async Task ChooseInstrumentSample()
    {
        var context = _operations.prepare_instrument_sample(this);
        if (context.Count == 0)
            return;

        string chosen = await PickFile(this, _audio_property()!, "Choose sampler source");
        if (RequestOwnerAvailable)
            _operations.complete_instrument_sample(this, context, chosen, chosen == ActorProjectFilePicker.EMPTY_RESOURCE);
    }

    public void import_midi() => RunRequest(ImportMidi());

    private async Task ImportMidi()
    {
        var context = new Settings { ["session"] = session, ["revision"] = session.revision };
        var property = new ActorProperty { options = new Settings { ["extensions"] = new[] { "mid", "midi" } } };
        string chosen = await PickFile(this, property, "Import MIDI");
        if (RequestOwnerAvailable)
            _operations.complete_midi_import(this, context, chosen);
    }

    public void export_midi() => _save_midi_export(_midi_source_export(), false);

    public void _save_midi_export(Settings midi, bool timeline_notes) => RunRequest(SaveMidiExport(midi, timeline_notes));

    private async Task SaveMidiExport(Settings midi, bool timelineNotes)
    {
        if (midi.TryGetValue("error", out Variant error) && !string.IsNullOrEmpty(error.AsString()))
        {
            notice(error.AsString());
            return;
        }

        var context = new Settings { ["session"] = session, ["revision"] = session.revision };
        var target = await PickDestination(timelineNotes ? "Export timeline notes MIDI" : "Export source patterns MIDI",
            session.document.title, "mid", new[] { "mid" });
        if (RequestOwnerAvailable)
            _operations.complete_midi_export(this, context, target, midi, timelineNotes);
    }

    public void _begin_record_capture_owned(long token, long prepared_id) => RunRequest(BeginRecordCapture(token, prepared_id));

    private async Task<int> WaitForRecordPhase(Settings context, Func<Control, Settings, int> poll)
    {
        while (RequestOwnerAvailable)
        {
            int state = poll(this, context);
            if (state != 0)
                return state;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        return -1;
    }

    private async Task BeginRecordCapture(long token, long preparedId)
    {
        var context = _operations.begin_record_startup(this, token, preparedId);
        if (context.Count == 0)
            return;
        if (await WaitForRecordPhase(context, _operations.poll_record_priming) < 0 ||
            !_operations.begin_record_countdown(this, context))
            return;
        if (await WaitForRecordPhase(context, _operations.poll_record_countdown) < 0 ||
            !_operations.prepare_record_device(this, context))
            return;

        string error = (await AwaitValue(recorder.start())).AsString();
        if (!RequestOwnerAvailable)
            return;
        var result = _operations.complete_record_device(this, context, error);
        if (!result.ContainsKey("abort"))
            return;
        if (result.TryGetValue("stop", out Variant stopCapture) && stopCapture.AsBool())
            await AwaitValue(recorder.stop());
        if (RequestOwnerAvailable)
            _operations.abort_record_device(this, context, result);
    }

    public void _finish_recorded_take(bool restart_next) => RunRequest(FinishRecordedTake(restart_next));

    private async Task FinishRecordedTake(bool restartNext)
    {
        var context = _operations.prepare_take_stop(this, restartNext);
        var capture = (await AwaitValue(recorder.stop_to_files())).AsGodotDictionary();
        if (RequestOwnerAvailable)
            _operations.complete_take_stop(this, context, capture);
    }

    public Variant finish_recording() => RunRequest(FinishRecording());

    private async Task FinishRecording()
    {
        stop();
        while (RequestOwnerAvailable && (_record_busy || recorder.recording))
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    public void choose_generator_sample() => RunRequest(ChooseGeneratorSample());

    private async Task ChooseGeneratorSample()
    {
        string chosen = await PickFile(this, _audio_property()!, "Choose source for granular synthesis");
        if (RequestOwnerAvailable)
            _operations.complete_generator_sample(this, chosen, chosen == ActorProjectFilePicker.EMPTY_RESOURCE);
    }

    public void _pick_media_replacement(Settings data, string source_path, Window dialog_window) =>
        RunRequest(PickMediaReplacement(data, source_path, dialog_window));

    private async Task PickMediaReplacement(Settings data, string sourcePath, Window dialogWindow)
    {
        if (!_media_context_current(data))
        {
            notice("The composition changed. Reopen Missing media.");
            return;
        }

        string chosen = await PickFile(dialogWindow, _audio_property()!, "Repair linked media");
        if (RequestOwnerAvailable && IsInstanceValid(dialogWindow))
            _operations.complete_media_pick(this, data, sourcePath, chosen, dialogWindow);
    }
}

internal partial class AudioWorkspaceCompletion : RefCounted
{
    [Signal] public delegate void finishedEventHandler();
}
