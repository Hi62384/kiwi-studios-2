using Godot;
using System;
using System.Buffers.Binary;
using System.Linq;
using System.Threading.Tasks;
using GArray = Godot.Collections.Array;

public partial class CompositorProjectWorkflowTest
{
    private async Task VerifyLinkedSceneAudio(CompositingWorkspace workspace)
    {
        string encoder = ActorVideo.executable("ffmpeg");
        if (encoder.Length == 0) return;
        string prefix = $"user://composition_scene_audio_{ActorData.new_id()}";
        string path = prefix + ".tres", output = prefix + ".mp4", decoded = prefix + ".wav";
        string childPath = prefix + "_child.tres";
        try
        {
            using var registry = new ActorRegistry();
            BasicActors.register_all(registry);
            using var stream = KiwiAudioSourceCache.to_wav(Enumerable.Range(0, 48000)
                .Select(sample => Vector2.One * (.35f * MathF.Sin(sample * Mathf.Tau * 440 / 48000))).ToArray(), 48000, true);
            using var audio = registry.get_definition("audio")!.create_actor();
            audio.set_value("audio", stream);
            audio.set_value("pan", 1.0);
            using var muted = registry.get_definition("audio")!.create_actor();
            muted.set_value("audio", stream);
            muted.set_value("muted", true);
            muted.set_value("pan", -1.0);
            using var audibleClip = ActorClip.create(audio, .25, .5);
            using var silentClip = ActorClip.create(muted, .65, .5);
            using var scene = new ActorSceneData { actors = { audio, muted }, clips = { audibleClip, silentClip } };
            Check(ResourceSaver.Save(scene, path) == Error.Ok, "Saved a linked scene with audible and muted timeline clips");
            using var composition = new CompositingDocument { canvas_size = new Vector2I(32, 24), duration = .75, frame_rate = 8 };
            var layer = Add(composition, CompositeLayer.Kind.Cgi, "Linked scene");
            layer.source_path = path;
            layer.settings["live_scene"] = true;
            layer.start_time = .125;
            layer.source_time_offset = .125;
            layer.playback_speed = 2;
            layer.end_time = .425;
            var group = Add(composition, CompositeLayer.Kind.Group, "Scene timing");
            group.start_time = .22;
            layer.parent_id = group.id;
            bool started = workspace.media_exporter.start_export(composition, output, "mp4", encoder);
            bool saved = started && await Finished(new Signal(workspace.media_exporter, CompositeWorkspaceExporter.SignalName.completed));
            using var diagnostics = new GArray();
            int code = saved ? OS.Execute(encoder, new[]
            {
                "-nostdin", "-v", "error", "-i", ProjectSettings.GlobalizePath(output), "-vn", "-ac", "2", "-ar", "48000",
                ProjectSettings.GlobalizePath(decoded)
            }, diagnostics) : -1;
            Check(code == 0, $"The composition includes the linked scene's native timeline audio · {workspace.status.Text}");
            if (code != 0) return;
            using var wav = AudioStreamWav.LoadFromFile(decoded);
            byte[] samples = wav.Data;
            double Mean(double from, double to, int channel)
            {
                int first = (int)(from * 48000), last = Math.Min(samples.Length / 4, (int)(to * 48000));
                if (last <= first) return 0;
                long sum = 0;
                for (int i = first; i < last; i++)
                    sum += Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(samples.AsSpan(i * 4 + channel * 2, 2)));
                return (double)sum / (last - first);
            }
            double before = Mean(.19, .201, 1), left = Mean(.25, .32, 0), right = Mean(.25, .32, 1);
            double mutedChannel = Mean(.396, .418, 0), after = Mean(.46, .51, 1);
            Check(before < 75 && left < 300 && right > 1000 && mutedChannel < 300 && after < 150,
                $"Linked scene audio follows offset, playback rate, group trim, actor pan and mute ({before:F0}/{left:F0}/{right:F0}/{mutedChannel:F0}/{after:F0})");
            layer.settings["audio_enabled"] = false;
            started = workspace.media_exporter.start_export(composition, output, "mp4", encoder);
            saved = started && await Finished(new Signal(workspace.media_exporter, CompositeWorkspaceExporter.SignalName.completed));
            using var media = ActorVideo.info(output);
            Check(saved && media.TryGetValue("audio", out var hasAudio) && !hasAudio.AsBool(), "A linked scene can be rendered without its audio");
            layer.settings["audio_enabled"] = true;
            Check(ResourceSaver.Save(composition, childPath) == Error.Ok, "Saved an audio-bearing composition for nesting");
            using var parent = new CompositingDocument { canvas_size = new Vector2I(32, 24), duration = .75, frame_rate = 8 };
            var nested = Add(parent, CompositeLayer.Kind.LinkedComposition, "Nested audio");
            nested.source_path = childPath;
            nested.source_time_offset = .125;
            nested.start_time = .25;
            nested.end_time = .625;
            nested.settings["audio_gain_db"] = -6.0;
            started = workspace.media_exporter.start_export(parent, output, "mp4", encoder);
            saved = started && await Finished(new Signal(workspace.media_exporter, CompositeWorkspaceExporter.SignalName.completed));
            code = saved ? OS.Execute(encoder, new[]
            {
                "-nostdin", "-y", "-v", "error", "-i", ProjectSettings.GlobalizePath(output), "-vn", "-ac", "2", "-ar", "48000",
                ProjectSettings.GlobalizePath(decoded)
            }, diagnostics) : -1;
            Check(code == 0, $"A linked composition carries audio into the parent · {workspace.status.Text}");
            if (code != 0) return;
            using var nestedWave = AudioStreamWav.LoadFromFile(decoded);
            samples = nestedWave.Data;
            double front = Mean(.29, .32, 1), nestedLeft = Mean(.39, .46, 0), nestedRight = Mean(.39, .46, 1), tail = Mean(.59, .62, 1);
            Check(front < 75 && nestedLeft < 150 && nestedRight > right * .4 && nestedRight < right * .65 && tail < 150,
                $"Linked compositions apply their own timing, gain and channel balance ({front:F0}/{nestedLeft:F0}/{nestedRight:F0}/{tail:F0})");

            audio.set_value("muted", true);
            void SetKeys(string property, params (double Time, Variant Value)[] points)
            {
                var track = new ActorAnimationTrack { path = new[] { property } };
                foreach (var point in points)
                    track.keys.Add(new ActorKeyframe { time = point.Time, value = point.Value, interpolation = ActorKeyframe.Interpolation.STEP });
                audio.animation_tracks.Add(track);
            }
            SetKeys("muted", (0, true), (.085, false), (.28, true));
            SetKeys("volume_db", (0, -12.0), (.18, 0.0));
            SetKeys("pan", (0, -1.0), (.18, 1.0));
            Check(ResourceSaver.Save(scene, path) == Error.Ok, "A linked scene saves its keyed audio properties");
            started = workspace.media_exporter.start_export(parent, output, "mp4", encoder);
            saved = started && await Finished(new Signal(workspace.media_exporter, CompositeWorkspaceExporter.SignalName.completed));
            code = saved ? OS.Execute(encoder, new[]
            {
                "-nostdin", "-y", "-v", "error", "-i", ProjectSettings.GlobalizePath(output), "-vn", "-ac", "2", "-ar", "48000",
                ProjectSettings.GlobalizePath(decoded)
            }, diagnostics) : -1;
            Check(code == 0, $"Nested scene audio with automation encodes successfully · {workspace.status.Text}");
            if (code == 0)
            {
                using var keyedWave = AudioStreamWav.LoadFromFile(decoded);
                samples = keyedWave.Data;
                double quietLeft = Mean(.370, .392, 0), loudRight = Mean(.421, .440, 1);
                Check(quietLeft > 300 && Mean(.370, .392, 1) < 120 && loudRight > quietLeft * 3 &&
                    Mean(.421, .440, 0) < 140 && Mean(.477, .496, 1) < 100,
                    $"Nested audio applies keyed gain, stereo pan and mute at retimed source positions ({quietLeft:F0}/{loudRight:F0})");
            }
            nested.settings["audio_enabled"] = false;
            started = workspace.media_exporter.start_export(parent, output, "mp4", encoder);
            saved = started && await Finished(new Signal(workspace.media_exporter, CompositeWorkspaceExporter.SignalName.completed));
            using var mutedNested = ActorVideo.info(output);
            Check(saved && mutedNested.TryGetValue("audio", out var nestedAudio) && !nestedAudio.AsBool(), "Muting a linked composition silences its descendants");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            DirAccess.RemoveAbsolute(childPath);
            DirAccess.RemoveAbsolute(output);
            DirAccess.RemoveAbsolute(decoded);
        }
    }
}
