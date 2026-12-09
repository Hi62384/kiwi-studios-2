using Godot;
using System;
using System.Buffers.Binary;
using System.Linq;

public partial class AudioSourcesTest : Node
{
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private static AudioStreamWav Wave(int rate, int seconds, short value)
    {
        var bytes = new byte[rate * seconds * 2];
        for (int offset = 0; offset < bytes.Length; offset += 2)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset), value);
        return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = rate, Data = bytes };
    }

    private async void Run()
    {
        ActorTimelineEditor? editor = null;
        try
        {
            var preferences = EditorAudioSettings.read();
            Check(preferences.ContainsKey("record_mic") && preferences.ContainsKey("record_system")
                && preferences.ContainsKey("record_timeline"), "Recording sources have independent saved preferences");
            using var mic = Wave(22050, 1, 4096);
            using var system = Wave(48000, 2, 8192);
            Check(ActorAudioRecorder.mix_streams(mic, null) == mic, "Mic-only recording retains its source");
            Check(ActorAudioRecorder.mix_streams(null, system) == system, "System-only recording retains its source");
            using var mixed = ActorAudioRecorder.mix_streams(mic, system)
                ?? throw new InvalidOperationException("No mixed stream was returned.");
            Check(mixed.Stereo && mixed.MixRate == 48000 && Mathf.IsEqualApprox(mixed.GetLength(), 2),
                "Mixed sources resample and preserve the full duration");
            byte[] mixedData = mixed.Data;
            Check(BinaryPrimitives.ReadInt16LittleEndian(mixedData) == 12288, "Both selected sources contribute");
            Check(BinaryPrimitives.ReadInt16LittleEndian(mixedData.AsSpan(48000 * 4 + 100)) == 8192,
                "The shorter source contributes silence after ending");

            byte[] stereoData = new byte[48000 * 30 * 4];
            BinaryPrimitives.WriteInt16LittleEndian(stereoData, 12000);
            BinaryPrimitives.WriteInt16LittleEndian(stereoData.AsSpan(2), -4000);
            using var stereo = new AudioStreamWav
            {
                Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 48000, Stereo = true, Data = stereoData
            };
            ulong started = Time.GetTicksMsec();
            ActorAudioRecorder.convert_to_mono(stereo);
            Check(!stereo.Stereo && Mathf.IsEqualApprox(stereo.GetLength(), 30), "Mono finalization preserves recording duration");
            Check(BinaryPrimitives.ReadInt16LittleEndian(stereo.Data) == 4000, "Mono conversion averages both channels");
            Check(Time.GetTicksMsec() - started < 5000, "Thirty-second mono finalization finishes within five seconds");

            editor = new ActorTimelineEditor();
            AddChild(editor);
            var button = editor.mic_button ?? throw new InvalidOperationException("The Record button is missing.");
            var options = editor.mic_options_button as RecordingOptionsButton
                ?? throw new InvalidOperationException("The recording options are missing.");
            Check(options.GetParent() == button, "Recording dropdown is part of the mic split button");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(options.GetRect().End.X <= button.Size.X, "Dropdown fits within the record button outline");
            options.open_settings();
            var popup = options.popup ?? throw new InvalidOperationException("The options popup did not open.");
            var children = popup.GetChild(0).GetChildren();
            var sources = children.OfType<CheckBox>().ToArray();
            Check(sources.Length == 3 && sources.All(source => source.ButtonGroup == null), "Recording sources can be enabled together");
            Check(popup.FindChild("RecordTimelineAudio", owned: false) != null, "Recording options expose timeline audio");
            var gain = popup.FindChild("InputGain", owned: false) as DragNumber;
            Check(gain != null, "Input gain supports dragging");
            if (gain != null)
            {
                double original = gain.Value;
                gain.drag_pixels(8, false, false);
                Check(Mathf.IsEqualApprox(gain.Value, original + .2), "Input gain previews drag changes");
                Check(Mathf.IsEqualApprox(options.preferences["gain_db"].AsDouble(), gain.Value),
                    "Dragging gain previews the new preferences");
            }
            Check(children.OfType<Label>().All(label => !label.Text.Contains("Changes apply", StringComparison.Ordinal)),
                "Recording dropdown has no instruction footer");
            var main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
            try
            {
                Check(main.GetNode("MainUI/ColorRect/VBoxContainer/HBoxContainer/EditorButton").GetScript().VariantType == Variant.Type.Nil,
                    "Recording options are available from the Record button");
            }
            finally { main.Free(); }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            editor?.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GD.Print($"Recording source checks: {_failures} failures");
            GetTree().Quit(_failures);
        }
    }
}
