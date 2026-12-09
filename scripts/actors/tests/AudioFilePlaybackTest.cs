using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class AudioFilePlaybackTest : Node
{
    [Export] public bool WorkspaceWorkflow { get; set; }
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool result, string description)
    {
        _checks++;
        if (!result) _failures++;
        GD.Print(result ? "PASS " : "FAIL ", description);
    }

    private async Task<bool> Wait(Func<bool> finished, ulong timeout = 5000)
    {
        ulong deadline = Time.GetTicksMsec() + timeout;
        while (!finished() && Time.GetTicksMsec() < deadline)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        return finished();
    }

    private async Task Delay(double seconds) =>
        await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);

    private async void Run()
    {
        string directory = $"user://audio_verification_{ActorData.new_id()}";
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(directory);
            if (WorkspaceWorkflow) await Workspace(directory);
            else await Reader(directory);
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            KiwiAudioRenderer._remove_owned(directory);
            string suite = WorkspaceWorkflow ? "AUDIO_NATIVE_WORKFLOW" : "AUDIO_ASYNC_PREVIEW";
            GD.Print($"{suite} checks={_checks} failures={_failures} renderer={DisplayServer.GetName()} driver={AudioServer.GetDriverName()}");
            GetTree().Quit(_failures);
        }
    }

    private async Task Reader(string directory)
    {
        string path = directory.PathJoin("source.wav");
        var samples = new Vector2[44100 * 4];
        Array.Fill(samples, new Vector2(.125f, -.25f), 0, samples.Length / 2);
        Array.Fill(samples, new Vector2(-.5f, .75f), samples.Length / 2, samples.Length / 2);
        using var stream = KiwiAudioSourceCache.to_wav(samples, 44100);
        Check(stream.SaveToWav(path) == Error.Ok, "PCM fixture writes");
        var info = KiwiAudioPCMFile.inspect(path);
        using var reader = new AudioFilePreviewReader { path = path, info = info };
        long generation = reader.seek_to(0, false);
        var worker = new System.Threading.Thread(reader.run) { IsBackground = true };
        worker.Start();
        Check(worker.IsAlive, "Dedicated PCM reader starts");
        int chunk = KiwiAudioFilePreview.chunk_frames();
        int capacity = KiwiAudioFilePreview.queue_chunks();
        bool Queued(int count) => reader.status()["queued"].AsInt32() >= count;
        try
        {
            Check(await Wait(() => Queued(capacity)), "Read-ahead fills its bounded queue");
            await Delay(.03);
            Check(reader.status()["queued"].AsInt32() == capacity, "Read-ahead stops at the queue capacity");
            var packet = reader.take(chunk);
            var pcm = packet["samples"].AsVector2Array();
            Check(packet["generation"].AsInt64() == generation && pcm.Length > 0 && Math.Abs(pcm[0].X - .125) < .001,
                "Initial queue contains original source samples");
            generation = reader.seek_to(100000, false);
            Check(await Wait(() => Queued(1)), "Reader prepares a new seek generation");
            packet = reader.take(chunk);
            pcm = packet["samples"].AsVector2Array();
            Check(packet["generation"].AsInt64() == generation && pcm.Length > 0 && Math.Abs(pcm[0].X + .5) < .001,
                "Seek discards old PCM and delivers the requested half");
            reader.seek_to(samples.Length - 7, false);
            Check(await Wait(() => Queued(1)), "Reader reaches a short tail");
            packet = reader.take(chunk);
            pcm = packet["samples"].AsVector2Array();
            Check(pcm.Length == 7 && packet["final"].AsBool(), "Final packet stops at the declared frame boundary");
            reader.seek_to(samples.Length - 7, true);
            Check(await Wait(() => Queued(2)), "Loop queues the tail and source start");
            var tail = reader.take(chunk);
            pcm = reader.take(chunk)["samples"].AsVector2Array();
            Check(!tail["final"].AsBool() && pcm.Length > 0 && Math.Abs(pcm[0].X - .125) < .001,
                "Loop crosses the source boundary without stale tail repetition");
        }
        finally
        {
            reader.cancel();
            if (!worker.Join(5000))
                throw new TimeoutException("The canceled PCM reader did not exit.");
        }
        Check(reader.status()["queued"].AsInt32() == 0, "Cancellation clears queued PCM and joins the reader");

        var preview = new KiwiAudioFilePreview();
        AddChild(preview);
        var releases = new List<string>();
        var errors = new List<string>();
        preview.released += releases.Add;
        preview.failed += errors.Add;
        try
        {
            Check(preview.open_file(path, "Master", info, true).Length == 0, "File preview accepts prepared PCM");
            await Wait(() => !preview.active || !preview._priming);
            Check(preview.active && !preview._priming, "File preview primes asynchronously");
            preview.seek_file(3.0);
            preview.seek_file(.25);
            preview.seek_file(2.25);
            await Wait(() => !preview.active || !preview._priming);
            Check(preview.active && Math.Abs(preview.position_seconds() - 2.25) < .3, "Rapid seeks use only the final target");
            preview.close_file();
            await Wait(() => preview._readers.Count == 0);
            Check(releases.SequenceEqual(new[] { path }) && preview._readers.Count == 0, "Owned source releases once after the reader closes");
            Check(errors.Count == 0, "Normal queued playback emits no failure");
            var stale = info.Duplicate();
            stale["file_bytes"] = info["file_bytes"].AsInt64() + 1;
            preview.open_file(path, "Master", stale);
            await Wait(() => !preview.active);
            Check(!preview.active && errors.Count > 0 && errors[^1].Contains("changed", StringComparison.Ordinal),
                "Changed prepared source fails visibly on the worker");
        }
        finally
        {
            preview.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        Check(DirAccess.RemoveAbsolute(path) == Error.Ok, "Teardown leaves no reader holding the file");
    }

    private async Task Workspace(string directory)
    {
        var root = GetTree().Root;
        root.Size = new Vector2I(1440, 960);
        root.GuiEmbedSubwindows = true;
        root.Title = "Kiwi Audio Workspace verification";
        AudioServer.SetBusVolumeDb(0, -18);
        var workspace = new KiwiAudioWorkspace();
        AudioStreamWav? source = null;
        AudioEffectCapture? capture = null;
        AddChild(workspace);
        try
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(workspace._automation_mode!.Size.Y < 60 && workspace.play_button!.Size.Y < 60,
                "Transport and automation rows remain compact");
            var data = new Vector2[44100];
            for (int index = 0; index < data.Length; index++)
            {
                double phase = Math.Tau * index / 44100;
                data[index] = new Vector2((float)Math.Sin(440 * phase), (float)Math.Sin(660 * phase)) * .1f;
            }
            source = KiwiAudioSourceCache.to_wav(data, 44100);
            workspace.open_source(KiwiAudioDocument.from_source(source, "Native audio workflow"));
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            string composition = directory.PathJoin("composition.tres");
            Check(KiwiAudioWorkspace.save_document(workspace.session.document, composition) == Error.Ok, "Native composition saves");
            var loaded = ResourceLoader.Load<KiwiAudioDocument>(composition, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded?.clips.Count == 1 && loaded.title == "Native audio workflow", "Composition reopens with its native audio clip");
            if (loaded == null) return;
            workspace.open_source(loaded);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            string output = directory.PathJoin("mix.wav");
            var options = new Settings { ["sample_rate"] = 44100, ["bit_depth"] = 16 };
            workspace._start_render(output, options, "export");
            Check(await Wait(() => !workspace.jobs.busy(), 20000), "First audio render finishes within the bounded deadline");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var info = KiwiAudioPCMFile.inspect(output);
            Check(info["error"].AsString().Length == 0 && Math.Abs(info["duration"].AsDouble() - 1) < .01,
                "Rendered WAV has a valid PCM header and duration");
            byte[] before = FileAccess.GetFileAsBytes(output);
            workspace._start_render(output, options, "export");
            Check(await Wait(() => !workspace.jobs.busy(), 20000), "Overwrite check finishes within the bounded deadline");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(FileAccess.GetFileAsBytes(output).SequenceEqual(before), "Repeated export preserves existing bytes");
            foreach (var dialog in workspace.GetChildren().OfType<AcceptDialog>())
                dialog.QueueFree();
            capture = new AudioEffectCapture { BufferLength = .5f };
            var playback = workspace.playback;
            AudioServer.AddBusEffect(AudioServer.GetBusIndex(playback._exact_bus), capture);
            var released = new List<string>();
            playback.preview_file_released += released.Add;
            workspace.render_preview();
            Check(await Wait(() => !workspace.jobs.busy(), 20000), "Preview render finishes within the bounded deadline");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var preview = playback.file_preview;
            Check(preview.active && playback.exact_preview.Stream == null, "Rendered preview uses bounded file playback");
            await Wait(() => !preview.active || !preview._priming);
            Check(preview.active && !preview._priming, "Background PCM reader primes its bounded buffer");
            float capturedPeak = 0;
            bool heardPreview = await Wait(() =>
            {
                int frames = capture.GetFramesAvailable();
                if (frames > 0)
                    foreach (var sample in capture.GetBuffer(frames))
                        capturedPeak = Math.Max(capturedPeak, Math.Max(Math.Abs(sample.X), Math.Abs(sample.Y)));
                return capturedPeak > .01f;
            }, 2000);
            GD.Print($"FILE_PREVIEW peak={capturedPeak:F5} discarded_frames={capture.GetDiscardedFrames()}");
            Check(heardPreview,
                "Native mixer receives non-silent file-backed PCM");
            foreach (double at in new[] { .4, .6, .2 })
            {
                playback.seek(at);
                await Wait(() => !preview.active || !preview._priming);
                await Delay(.04);
                GD.Print($"FILE_SEEK target={at:F2} active={preview.active} position={playback.position:F5} error={preview._last_error}");
                Check(preview.active && playback.position >= at - .01 && playback.position < at + .35,
                    "Repeated seek resumes in the prepared range");
            }
            workspace.stop();
            await Wait(() => preview._readers.Count == 0);
            Check(!preview.active && released.Count > 0, "Stop closes playback and releases owned paths");
            foreach (string file in released)
                Check(!FileAccess.FileExists(file), "Released preview is removed after closing its file handle");
            if (DisplayServer.GetName() != "headless")
            {
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var image = root.GetTexture().GetImage();
                const string folder = "res://.godot/verification/audio_authorized_execution";
                DirAccess.MakeDirRecursiveAbsolute(folder);
                Check(image.SavePng(folder.PathJoin("native_audio_workspace.png")) == Error.Ok, "Rendered audio workspace screenshot saves");
            }
        }
        finally
        {
            workspace.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await Delay(.05);
            source?.Dispose();
            capture?.Dispose();
        }
    }
}
