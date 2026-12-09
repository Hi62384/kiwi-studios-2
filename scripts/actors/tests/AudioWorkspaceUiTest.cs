using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

public partial class AudioWorkspaceUiTest : Node
{
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task WaitJobs(KiwiAudioWorkspace workspace)
    {
        ulong deadline = Time.GetTicksMsec() + 15000;
        while (workspace.jobs.busy() && Time.GetTicksMsec() < deadline)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (workspace.jobs.busy())
            throw new TimeoutException("An audio workspace job did not finish.");
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async void Run()
    {
        var workspace = new KiwiAudioWorkspace();
        AudioStreamWav? source = null;
        string path = $"user://functional_{ActorData.new_id()}.audio.tres";
        try
        {
            GetTree().Root.Size = new Vector2I(1440, 1000);
            GetTree().Root.GuiEmbedSubwindows = true;
            AddChild(workspace);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(workspace.library.entries.Count >= 80, "The audio library loads its presets");
            var first = KiwiAudioDocument.from_source(default, "First composition");
            workspace.open_source(first);
            var samples = new Vector2[4410];
            for (int index = 0; index < samples.Length; index++)
            {
                double phase = Math.Tau * index / 44100;
                samples[index] = new Vector2((float)(.1 * Math.Sin(440 * phase)), (float)(.08 * Math.Sin(660 * phase)));
            }
            source = KiwiAudioSourceCache.to_wav(samples, 44100);
            var clip = workspace.session.insert_source(source, 0, workspace.session.selected_track, "Stereo test")
                ?? throw new InvalidOperationException("Could not insert the test audio.");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var firstState = workspace.capture_state();
            var firstSession = workspace.session;
            workspace.open_source(KiwiAudioDocument.from_source(default, "Second composition"));
            Check(firstSession.document.title == "First composition" && firstSession.document.clips.Count == 1,
                "Tabs retain independent documents");
            workspace.open_source(first, firstState);
            Check(workspace.session == firstSession, "Reopening a tab restores its session and history");
            workspace.session.select(clip.id);
            workspace.edit_clip(clip.id);
            workspace.waveform.selection = new Vector2I(100, 1000);
            workspace._perform_wave_edit("reverse", 0);
            await WaitJobs(workspace);
            var alerts = workspace.GetChildren().OfType<AcceptDialog>().ToArray();
            Check(workspace.session.document.clips.Count == 1 && workspace.session.primary_actor()?.values["audio"].As<AudioStream>() == source
                && alerts.Any(dialog => dialog.DialogText.Contains("fade", StringComparison.OrdinalIgnoreCase)),
                "Selection crossing a fade is refused without changing the source");
            foreach (var alert in alerts)
                alert.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            workspace.waveform.selection = new Vector2I(400, 2000);
            workspace._perform_wave_edit("reverse", 0);
            await WaitJobs(workspace);
            var edited = workspace.session.primary_actor()?.values["audio"].As<AudioStream>();
            Check(edited != null && edited != source, "Waveform edit uses a new, immutable source");
            if (edited == null || edited == source)
                return;
            workspace.undo();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(workspace.session.primary_actor()?.values["audio"].As<AudioStream>() == source, "Waveform undo restores the original shared source");

            workspace._refresh_all();
            foreach (string action in new[]
            {
                "command_palette", "customize_shortcuts", "add_track_dialog", "add_effect_dialog", "effect_chain_dialog",
                "music_dialog", "automation_dialog", "send_dialog", "recording_options", "take_dialog", "ducking_dialog", "export_dialog"
            })
            {
                GD.Print("DIALOG ", action);
                workspace.Call(action);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                foreach (var dialog in workspace.GetChildren().OfType<Window>())
                    dialog.QueueFree();
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            workspace.new_pattern(false);
            await WaitJobs(workspace);
            using var click = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = new Vector2(100, 60) };
            workspace.piano._GuiInput(click);
            await WaitJobs(workspace);
            var pattern = workspace.session.primary_actor();
            Check(pattern != null && pattern.values.TryGetValue("notes", out var notes) && notes.AsGodotArray().Count > 0,
                "The piano roll creates a new editable instrument pattern");
            workspace.humanize_notes();
            workspace.arpeggiate_notes();
            await WaitJobs(workspace);
            workspace.analyze_clip();
            await WaitJobs(workspace);
            Check(workspace._analysis_result.Count > 0, "Background analysis returns a result");
            Check(KiwiAudioWorkspace.save_document(workspace.session.document, path) == Error.Ok,
                "Native composition saves atomically");
            var loaded = ResourceLoader.Load<KiwiAudioDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded != null && loaded.clips.Count == workspace.session.document.clips.Count, "Native composition reopens");
            workspace.stop();
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            workspace.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree().CreateTimer(.1), SceneTreeTimer.SignalName.Timeout);
            source?.Dispose();
            DirAccess.RemoveAbsolute(path);
            GD.Print("AUDIO_UI_FUNCTIONAL failures=", _failures);
            GetTree().Quit(_failures);
        }
    }
}
