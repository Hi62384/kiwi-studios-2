using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class AudioWorkspaceExtendedTest : Node
{
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Settle(Func<bool> busy)
    {
        ulong deadline = Time.GetTicksMsec() + 15000;
        while (busy() && Time.GetTicksMsec() < deadline)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (busy())
            throw new TimeoutException("Audio workspace operation exceeded its deadline.");
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async void Run()
    {
        var workspace = new KiwiAudioWorkspace();
        workspace.recorder.Free();
        var recorder = new SimulatedAudioRecorder();
        workspace.recorder = recorder;
        var samples = new Vector2[4410];
        for (int index = 0; index < samples.Length; index++)
            samples[index] = Vector2.One * (float)(.1 * Math.Sin(Math.Tau * 400 * index / 44100));
        using var source = KiwiAudioSourceCache.to_wav(samples, 44100);
        recorder.recorded = source;
        try
        {
            GetTree().Root.Size = new Vector2I(1440, 1000);
            GetTree().Root.GuiEmbedSubwindows = true;
            AddChild(workspace);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var document = KiwiAudioDocument.from_source(default, "Recording target");
            document.time_signature = new Vector2I(6, 8);
            document.loop_enabled = true;
            workspace.open_source(document);
            var meter = workspace.meter_input ?? throw new InvalidOperationException("Meter input is missing");
            Check(workspace.loop_button?.ButtonPressed == true && meter.GetItemText(meter.Selected) == "6/8",
                "Toolbar restores document meter and loop");
            int initialTracks = workspace.session.document.tracks.Count;
            workspace._library_add(new Settings { ["kind"] = "instrument", ["id"] = "piano", ["label"] = "Test piano" });
            Check(workspace.session.document.tracks.Count == initialTracks + 1 && workspace.session.document.clips.Count == 1,
                "Library instrument creates a track and editable pattern");
            workspace.undo();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(workspace.session.document.tracks.Count == initialTracks && workspace.session.document.clips.Count == 0,
                "Instrument creation undoes in one action");
            workspace.redo();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var clip = workspace.session.document.clips[0];
            workspace.session.select(clip.id);
            var pattern = workspace.session.primary_actor() ?? throw new InvalidOperationException("Instrument pattern is missing");
            pattern.values["effects"] = new GArray { KiwiAudioEffects.create("lowpass") };
            workspace.effect_automation_dialog(0);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var controls = workspace.FindChildren("*", owned: false).OfType<KiwiAudioAutomationCanvas>().ToArray();
            Check(controls.Length == 1, "Effect automation opens the parameter editor");
            if (controls.Length > 0)
            {
                var editor = controls[0];
                editor.modulate(new Settings { ["center"] = 1000, ["depth"] = 500, ["rate"] = 1, ["sync"] = false });
                var current = workspace.session.primary_actor()!;
                var automation = current.values["effects"].AsGodotArray()[0].AsGodotDictionary()["automation"].AsGodotDictionary();
                Check(automation.Count > 0, "Modulation writes editable parameter points");
                workspace.session.document.track_for_clip(clip.id)["locked"] = true;
                string before = GD.VarToStr(editor.points());
                editor.clear_points();
                editor.modulate(new Settings { ["center"] = 500 });
                Check(GD.VarToStr(editor.points()) == before, "A locked track blocks automation edits");
            }
            foreach (var child in workspace.GetChildren().OfType<Window>())
                child.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            workspace.open_source(KiwiAudioDocument.from_source(default, "Recording A"));
            var target = workspace.session;
            var notifications = new List<KiwiAudioEditSession>();
            workspace.background_document_changed += notifications.Add;
            workspace.toggle_recording();
            Check(recorder.recording, "Simulated recorder starts");
            workspace.open_source(KiwiAudioDocument.from_source(default, "Recording B"));
            await ToSignal(GetTree().CreateTimer(.1), SceneTreeTimer.SignalName.Timeout);
            await Settle(() => workspace._record_busy);
            Check(target.document.clips.Count == 1 && target.document.takes.Count == 1, "The asynchronous take stays with its starting document");
            Check(workspace.session.document.clips.Count == 0, "The take stays out of other tabs");
            Check(notifications.Count > 0 && notifications[0] == target, "Background recording marks the original tab dirty");
            target.undo();
            Check(target.document.clips.Count == 0 && target.document.takes.Count == 0, "One undo removes the recorded clip and metadata");

            workspace.open_source(KiwiAudioDocument.from_source(source, "Freeze source"));
            string trackId = workspace.session.selected_track;
            var original = workspace.session.document.actors[0].values["audio"].As<AudioStream>();
            workspace.session.document.tracks[0]["solo"] = true;
            workspace.freeze_track();
            await Settle(workspace.jobs.busy);
            var originalTrack = workspace.session.document.track_for_id(trackId);
            Check(originalTrack.ContainsKey("frozen_track") && originalTrack["locked"].AsBool() && originalTrack["mute"].AsBool(),
                "Freeze renders a replacement and locks the source");
            var frozen = workspace.session.document.track_for_id(originalTrack["frozen_track"].AsString());
            Check(frozen["solo"].AsBool() && !originalTrack["solo"].AsBool(), "Freeze transfers solo to the audible replacement");
            Check(workspace.session.document.actors[0].values["audio"].As<AudioStream>() == original,
                "Freeze preserves the authored source");
            workspace.session.selected_track = frozen["id"].AsString();
            workspace.unfreeze_track();
            await Settle(workspace.jobs.busy);
            Check(workspace.session.document.tracks.Count == 1 && workspace.session.document.clips.Count == 1,
                "Unfreeze removes only the frozen replacement");
            originalTrack = workspace.session.document.track_for_id(trackId);
            Check(!originalTrack["mute"].AsBool() && !originalTrack["locked"].AsBool() && originalTrack["solo"].AsBool(),
                "Unfreeze restores authored track state");
            workspace.undo();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(workspace.session.document.tracks.Count == 2, "Unfreeze is undoable");
            workspace.redo();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(workspace.session.document.tracks.Count == 1, "Unfreeze redo restores the editable track");
            workspace._countdown = 1;
            int starts = recorder.starts;
            workspace.toggle_recording();
            workspace.open_source(KiwiAudioDocument.from_source(default, "Cancelled countdown"));
            await ToSignal(GetTree().CreateTimer(1.1), SceneTreeTimer.SignalName.Timeout);
            Check(recorder.starts == starts && !workspace._record_busy, "Tab switch cancels recording countdown");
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
            GD.Print("AUDIO_UI_EXTENDED failures=", _failures);
            GetTree().Quit(_failures);
        }
    }
}
