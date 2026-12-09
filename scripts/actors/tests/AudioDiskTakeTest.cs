using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class AudioDiskTakeTest : Node
{
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool result, string description)
    {
        _checks++;
        if (!result) _failures++;
        GD.Print(result ? "PASS " : "FAIL ", description);
    }

    private async Task<Settings> Finish(NativeAudioTakeWriter writer)
    {
        writer.request_finish();
        ulong deadline = Time.GetTicksMsec() + 5000;
        while (writer.busy() && Time.GetTicksMsec() < deadline)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (writer.busy())
            throw new TimeoutException("Disk take writer did not finish.");
        return writer.finish();
    }

    private static Vector2[] Read(string path, int frame)
    {
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
        return KiwiAudioPCMFile.read_frames(file, KiwiAudioPCMFile.inspect(path), frame, 1);
    }

    private async void Run()
    {
        string directory = ProjectSettings.GlobalizePath(AudioTakeFinalize.root().PathJoin(ActorData.new_id()));
        string stopDirectory = ProjectSettings.GlobalizePath(AudioTakeFinalize.root().PathJoin(ActorData.new_id()));
        ActorAudioRecorder? diskRecorder = null;
        using var writer = new NativeAudioTakeWriter();
        using var second = new NativeAudioTakeWriter();
        using var recorderWriter = new NativeAudioTakeWriter();
        try
        {
            if (DirAccess.MakeDirRecursiveAbsolute(directory) != Error.Ok)
                throw new InvalidOperationException("Could not create the take fixture.");
            Check(writer.start(directory.PathJoin("microphone.wav"), 48000, false).Length == 0, "Disk writer starts");
            var block = new Vector2[4096];
            Array.Fill(block, new Vector2(.25f, -.5f));
            for (int index = 0; index < 24; index++)
            {
                writer.append_frames(block);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            var result = await Finish(writer);
            Check(result["error"].AsString().Length == 0, "Disk writer completes");
            string source = result["path"].AsString();
            var info = KiwiAudioPCMFile.inspect(source);
            Check(info["frames"].AsInt64() == 24 * 4096, "Finalized WAV preserves every accepted frame");
            Check(info["align"].AsInt32() == 4 && info["rate"].AsInt32() == 48000, "Disk take retains sample rate and stereo format");
            var sample = Read(source, 100);
            Check(sample.Length == 1 && sample[0].DistanceTo(new Vector2(.25f, -.5f)) < .0001f, "PCM amplitudes match the input");
            var paths = new GArray { source };
            var capture = new Settings { ["directory"] = directory, ["paths"] = paths, ["mono"] = false, ["error"] = "" };
            var single = AudioTakeFinalize.finalize(capture);
            Check(single["path"].AsString() == source, "A dry take reuses its disk source");
            using var duplicate = new NativeAudioTakeWriter();
            Check(duplicate.start(source, 48000, false).Length > 0, "Capture refuses to overwrite an existing source");
            Check(second.start(directory.PathJoin("timeline.wav"), 44100, true).Length == 0, "Second source supports a distinct sample rate and mono");
            second.append_frames(block);
            string other = (await Finish(second))["path"].AsString();
            if (ActorVideo.executable("ffmpeg").Length > 0)
            {
                paths.Add(other);
                var mixed = await Task.Run(() => AudioTakeFinalize.finalize(capture));
                string mixedPath = mixed["path"].AsString();
                Check(mixed["error"].AsString().Length == 0 && mixedPath.Length > 0, "Multiple sources mix through FFmpeg");
                Check(FileAccess.FileExists(source) && FileAccess.FileExists(other), "Mixing retains separate capture sources");
                var output = Read(mixedPath, 480);
                Check(output.Length == 1 && output[0].DistanceTo(new Vector2(.125f, -.625f)) < .001f,
                    "Disk mix preserves summed amplitude across rates");
            }

            using var session = new KiwiAudioEditSession { document = KiwiAudioDocument.from_source(source) };
            int count = session.document.clips.Count;
            string track = session.document.tracks[0]["id"].AsString();
            session.action("Insert disk take", Callable.From(() => session.insert_source(source, 2, track, "Disk take")));
            Check(session.document.clips.Count == count + 1, "A disk take inserts into the existing document");
            session.undo();
            Check(session.document.clips.Count == count && FileAccess.FileExists(source), "Undo removes metadata and keeps the take");
            string normalized = directory.Replace('\\', '/');
            Check(AudioTakeFinalize.recoverable().Any(entry => entry["directory"].AsString().Replace('\\', '/') == normalized),
                "Finalized files are available for recovery");
            var legacy = new ActorAudioRecorder();
            Check(!legacy.disk_backed, "Scene recorder keeps its original API by default");
            legacy.Free();

            DirAccess.MakeDirRecursiveAbsolute(stopDirectory);
            diskRecorder = new ActorAudioRecorder { disk_backed = true };
            AddChild(diskRecorder);
            diskRecorder._take_directory = stopDirectory;
            diskRecorder._mic_writer = recorderWriter;
            if (recorderWriter.start(stopDirectory.PathJoin("microphone.wav"), 48000, false).Length != 0)
                throw new InvalidOperationException("Could not start the synthetic recorder fixture.");
            recorderWriter.append_frames(block);
            diskRecorder.recording = true;
            Variant stopped = diskRecorder.stop_to_files();
            if (stopped.VariantType == Variant.Type.Signal)
            {
                var signal = stopped.AsSignal();
                stopped = (await ToSignal(signal.Owner, signal.Name))[0];
            }
            var stoppedFiles = stopped.AsGodotDictionary();
            Check(stoppedFiles["paths"].AsGodotArray().Count == 1 && stoppedFiles["error"].AsString().Length == 0,
                "Recorder Stop finalizes the disk take");
            Check(diskRecorder._mic_writer == null && !diskRecorder.recording, "Disk Stop releases writer ownership");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            diskRecorder?.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            writer.finish();
            second.finish();
            recorderWriter.finish();
            KiwiAudioRenderer._remove_owned(directory);
            KiwiAudioRenderer._remove_owned(stopDirectory);
            GD.Print($"AUDIO_DISK_TAKE checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }
}
