using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class AudioDiskCaptureNativeTest : Node
{
    [Export] public bool PrivateDevices { get; set; }
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool value, string label)
    {
        if (!value) _failures++;
        GD.Print(value ? "PASS " : "FAIL ", label);
    }

    private async Task<Variant> AwaitResult(Variant result)
    {
        if (result.VariantType != Variant.Type.Signal)
            return result;
        var signal = result.AsSignal();
        return (await ToSignal(signal.Owner, signal.Name))[0];
    }

    private async void Run()
    {
        if (PrivateDevices && OS.GetEnvironment("KIWI_TEST_PRIVATE_CAPTURE") != "1")
        {
            GD.Print("SKIP private capture: requires explicit permission and KIWI_TEST_PRIVATE_CAPTURE=1");
            GetTree().Quit();
            return;
        }
        if (DisplayServer.GetName() == "headless")
        {
            GD.Print("AUDIO_DISK_CAPTURE_NATIVE SKIP: native display/audio driver required");
            GetTree().Quit(2);
            return;
        }
        var recorder = new ActorAudioRecorder
        {
            disk_backed = true,
            preferences_override = new Settings
            {
                ["record_mic"] = PrivateDevices, ["record_system"] = PrivateDevices, ["record_timeline"] = !PrivateDevices,
                ["monitor_timeline"] = false, ["device"] = "Default", ["gain_db"] = 0.0, ["mono"] = false
            }
        };
        AddChild(recorder);
        var player = new AudioStreamPlayer();
        AddChild(player);
        string takeDirectory = "";
        try
        {
            string error = (await AwaitResult(recorder.start())).AsString();
            Check(error.Length == 0, "Requested inputs start on the native audio driver " + error);
            if (error.Length > 0)
                return;
            takeDirectory = recorder._take_directory;
            if (PrivateDevices)
            {
                await CheckPrivateDevices(recorder, player);
                return;
            }
            Check(recorder.timeline_effect == null && recorder._timeline_writer != null,
                "Native recording uses the incremental PCM writer");
            var tone = new Vector2[96000];
            for (int index = 0; index < tone.Length; index++)
            {
                double phase = Math.Tau * index / 48000;
                tone[index] = new Vector2((float)(.2 * Math.Sin(440 * phase)), (float)(.1 * Math.Sin(660 * phase)));
            }
            player.Bus = recorder.timeline_bus_name;
            player.Stream = KiwiAudioSourceCache.to_wav(tone, 48000);
            player.Play();
            await ToSignal(GetTree().CreateTimer(1.25), SceneTreeTimer.SignalName.Timeout);
            player.Stop();
            var captured = (await AwaitResult(recorder.stop_to_files())).AsGodotDictionary();
            var paths = captured["paths"].AsGodotArray();
            Check(captured["error"].AsString().Length == 0 && paths.Count == 1, "Native Stop produces a recoverable disk WAV");
            if (paths.Count == 0)
                return;
            string capturedPath = paths[0].AsString();
            var info = KiwiAudioPCMFile.inspect(capturedPath);
            bool valid = info["error"].AsString().Length == 0 && info["duration"].AsDouble() > 1;
            Check(valid, "Captured WAV has finalized timing and header");
            using var file = FileAccess.Open(capturedPath, FileAccess.ModeFlags.Read);
            var samples = KiwiAudioPCMFile.read_frames(file, info, 0, Math.Min(48000, info["frames"].AsInt64()));
            float peak = 0;
            foreach (var value in samples)
                peak = Math.Max(peak, Math.Max(Math.Abs(value.X), Math.Abs(value.Y)));
            Check(peak > .05f, "Checkpointed disk capture contains the native routed signal");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            player.QueueFree();
            recorder.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (takeDirectory.Length > 0)
                KiwiAudioRenderer._remove_owned(takeDirectory);
            string suite = PrivateDevices ? "AUDIO_PRIVATE_DEVICE" : "AUDIO_DISK_CAPTURE_NATIVE";
            GD.Print($"{suite} failures={_failures} driver={AudioServer.GetDriverName()}");
            GetTree().Quit(_failures);
        }
    }

    private async Task CheckPrivateDevices(ActorAudioRecorder recorder, AudioStreamPlayer player)
    {
        Check(AudioServer.IsBusMute(AudioServer.GetBusIndex(recorder.bus_name)),
            "Microphone monitoring is muted during capture");
        const int rate = 48000;
        var samples = new Vector2[rate * 3];
        for (int index = 0; index < samples.Length; index++)
        {
            double fade = Math.Min(1, index / 480.0) * Math.Min(1, (samples.Length - index) / 480.0);
            samples[index] = Vector2.One * (float)(.08 * fade * Math.Sin(Math.Tau * 440 * index / rate));
        }
        player.Stream = KiwiAudioSourceCache.to_wav(samples, rate);
        player.Play();
        await ToSignal(GetTree().CreateTimer(3), SceneTreeTimer.SignalName.Timeout);
        player.Stop();
        var capture = (await AwaitResult(recorder.stop_to_files())).AsGodotDictionary();
        Check(capture["error"].AsString().Length == 0, "Physical capture stops and finalizes " + capture["error"].AsString());
        var paths = capture["paths"].AsGodotArray();
        Check(paths.Count == 2, "Microphone and system inputs have independent disk sources");
        foreach (var source in paths)
        {
            string path = source.AsString();
            var info = KiwiAudioPCMFile.inspect(path);
            bool valid = info["error"].AsString().Length == 0 && info["duration"].AsDouble() >= 2.5;
            Check(valid, "Physical source has a valid header and at least 2.5 seconds " + path.GetFile());
            if (!valid)
                continue;
            using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
            int inputRate = info["rate"].AsInt32();
            var data = KiwiAudioPCMFile.read_frames(file, info, 0, Math.Min(info["frames"].AsInt64(), inputRate * 4L));
            double peak = 0, energy = 0, real = 0, imaginary = 0;
            for (int index = 0; index < data.Length; index++)
            {
                double value = (data[index].X + data[index].Y) * .5;
                double phase = Math.Tau * 440 * index / inputRate;
                peak = Math.Max(peak, Math.Abs(value));
                energy += value * value;
                real += value * Math.Cos(phase);
                imaginary += value * Math.Sin(phase);
            }
            double count = Math.Max(1, data.Length);
            double tone = 2 * Math.Sqrt(real * real + imaginary * imaginary) / count;
            GD.Print($"DEVICE_SIGNAL {path.GetFile()} peak={peak:F6} rms={Math.Sqrt(energy / count):F6} tone={tone:F6}");
            if (path.GetFile() == "system.wav")
                Check(tone > .001, "System loopback contains the known 440 Hz tone");
            else
                Check(peak > .0000001, "Physical microphone receives nonzero input");
        }
    }
}
