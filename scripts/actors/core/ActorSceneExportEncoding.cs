using Godot;
using System;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
public partial class ActorSceneExportOperations
{
    public string[] encoding_arguments(Control editor, Settings job)
    {
        int fps = job["fps"].AsInt32();
        int samples = job["samples"].AsInt32();
        int frameCount = job["frame_count"].AsInt32();
        string directory = job["frame_directory"].AsString();
        double duration = editor.Get("video_duration").AsDouble();
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
            "-framerate", Number(fps * samples), "-i", directory.PathJoin("frame_%06d.png") };
        var filters = new List<string>();
        var actors = Actors(editor);
        var clips = Clips(editor);
        using var mute = new StringName("muted");
        int audioCount = 0;
        for (int i = 0; i < Math.Min(actors.Count, clips.Count); i++)
        {
            if (actors[i].AsGodotObject() is not ActorData actor || actor.type_id.ToString() != "audio") continue;
            if (actor.animation_track(new[] { "muted" })?.keys.Count is not > 0 &&
                actor.values.GetValueOrDefault(mute, false).AsBool()) continue;
            if (clips[i].AsGodotObject() is not ActorClip clip || clip.start_time >= duration ||
                clip.start_time + clip.duration <= 0) continue;
            double active = Math.Min(clip.duration, duration - clip.start_time);
            if (active <= 0) continue;
            string source = audio_source(actor.values.GetValueOrDefault("audio", ""), directory, audioCount);
            if (source.Length == 0) continue;
            args.AddRange(new[] { "-i", source });
            filters.Add(audio_filter(actor, clip, audioCount, active));
            audioCount++;
        }

        int actorAudioCount = audioCount;
        audioCount = append_thunder_audio(args, filters, directory, audioCount);
        if (audioCount > 0)
        {
            string Labels(int first, int count) =>
                string.Concat(Enumerable.Range(first, count).Select(i => "[a" + i + "]"));
            string Mix(int count, bool normalize) => count == 1 ? "" :
                "amix=inputs=" + count + ":duration=longest:dropout_transition=0:normalize=" + (normalize ? 1 : 0) + ",";
            string labels;
            string mix;
            if (actorAudioCount > 0 && audioCount > actorAudioCount)
            {
                filters.Add(Labels(0, actorAudioCount) + Mix(actorAudioCount, true) + "anull[actors]");
                labels = "[actors]" + Labels(actorAudioCount, audioCount - actorAudioCount);
                mix = Mix(audioCount - actorAudioCount + 1, false);
            }
            else
            {
                labels = Labels(0, audioCount);
                mix = Mix(audioCount, actorAudioCount > 0);
            }
            filters.Add(labels + mix + "atrim=duration=" + Number(duration) + ",asetpts=PTS-STARTPTS[aout]");
            string graph = string.Join(';', filters);
            if (graph.Length > 8000)
            {
                string graphPath = directory.PathJoin("mix.ffgraph");
                using var file = Godot.FileAccess.Open(graphPath, Godot.FileAccess.ModeFlags.Write);
                if (file == null) throw new InvalidOperationException("Could not stage the scene audio mix.");
                file.StoreString(graph);
                args.AddRange(new[] { "-filter_complex_script", graphPath });
            }
            else args.AddRange(new[] { "-filter_complex", graph });
        }
        args.AddRange(new[] { "-map", "0:v:0" });
        if (audioCount > 0) args.AddRange(new[] { "-map", "[aout]" });
        if (samples > 1)
            args.AddRange(new[] { "-vf", "tmix=frames=" + samples + ":weights='" +
                string.Join(' ', Enumerable.Repeat("1", samples)) + "',select='not(mod(n+1," + samples + "))',setpts=N/(" + fps + "*TB)" });
        args.AddRange(new[] { "-frames:v", Number(frameCount), "-r", Number(fps), "-c:v", "libx264",
            "-preset", "medium", "-crf", "18", "-pix_fmt", "yuv420p", "-movflags", "+faststart" });
        if (audioCount > 0) args.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" });
        args.Add(job["output"].AsString());
        return args.ToArray();
    }

    public string start_encoding(Control editor, Settings job)
    {
        string[] arguments;
        try { arguments = encoding_arguments(editor, job); }
        catch (InvalidOperationException error)
        {
            cleanup_frames(job["frame_directory"].AsString(), job["input_count"].AsInt32());
            return error.Message;
        }
        var process = OS.ExecuteWithPipe(job["encoder"].AsString(), arguments, false);
        if (process.Count == 0)
        {
            cleanup_frames(job["frame_directory"].AsString(), job["input_count"].AsInt32());
            return "FFmpeg could not start.";
        }
        job["process"] = process;
        job["stderr"] = "";
        return "";
    }
    private static int ReadError(Settings job){var process=job["process"].AsGodotDictionary();var bytes=process["stderr"].As<Godot.FileAccess>().GetBuffer(4096);if(bytes.Length==0)return 0;string value=job["stderr"].AsString()+Encoding.UTF8.GetString(bytes);job["stderr"]=value.Length>16384?value[^16384..]:value;return bytes.Length;}
    public bool encoding_running(Settings job){bool running=OS.IsProcessRunning(job["process"].AsGodotDictionary()["pid"].AsInt32());if(running)ReadError(job);return running;}
    public string finish_encoding(Settings job)
    {
        var process=job["process"].AsGodotDictionary();for(int i=0;i<32;i++)if(ReadError(job)==0)break;int code=OS.GetProcessExitCode(process["pid"].AsInt32());foreach(string key in new[]{"stderr","stdio"})if(process.TryGetValue(key,out var value)&&value.VariantType==Variant.Type.Object&&value.AsGodotObject() is Godot.FileAccess file)file.Close();cleanup_frames(job["frame_directory"].AsString(),job["input_count"].AsInt32());if(code==0&&Godot.FileAccess.FileExists(job["output"].AsString()))return "";string error=job["stderr"].AsString();return "Video encoding failed. "+(error.Length>500?error[^500..]:error);
    }
}
