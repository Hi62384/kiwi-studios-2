using System;
using System.Buffers.Binary;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class SceneMediaTest
{
    private async Task PreviewAndRecording()
    {
        var editor = new ActorTimelineEditor();
        AddChild(editor);
        var inspector = new ActorInspector();
        AddChild(inspector);
        inspector.setup(editor.model, editor.registry);
        const string source = "user://media_preview.png";
        const string copy = "user://media_preview_copy.png";
        const string converted = "user://media_preview.webp";
        const string wavPath = "user://media_preview.wav";
        const string clipPath = "user://media_preview.mp4";
        using var audio = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 48000, Data = new byte[96000] };
        ActorMediaPreview? Preview() => inspector.fields.GetChildren().OfType<ActorMediaPreview>().FirstOrDefault();
        SubViewport? view = null;
        try
        {
            using var image = Image.CreateEmpty(16, 8, false, Image.Format.Rgba8);
            image.Fill(Colors.Tomato);
            if (image.SavePng(source) != Error.Ok) throw new InvalidOperationException("Could not save image fixture.");
            inspector.inspect_file_resource(source);
            var preview = Preview();
            Check(preview?.image.Texture != null, "Image inspection displays the image");
            inspector.refresh();
            Check(preview != null && Preview() == preview, "The file preview survives timeline refresh");
            using var property = ActorProperty.create("image", "Image", "");
            property.options["extensions"] = new[] { "png", "webp" };
            Check((await Result(ActorMediaExport.write_async(editor, source, copy, property))).AsBool(), "Async same-format save succeeds");
            Check(FileAccess.GetFileAsBytes(source).SequenceEqual(FileAccess.GetFileAsBytes(copy)), "Same-format save preserves bytes");
            Check((await Result(ActorMediaExport.write_async(editor, source, converted, property))).AsBool(), "Async image format conversion succeeds");

            audio.SaveToWav(wavPath);
            inspector.inspect_file_resource(wavPath);
            preview = Preview();
            Check(preview?.player.Stream != null && preview.duration > 0, "Audio inspector exposes playable audio");
            using var output = new GArray();
            int status = OS.Execute(ActorVideo.executable("ffmpeg"), new[] {
                "-nostdin", "-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=12", "-f", "lavfi", "-i",
                "sine=frequency=440:sample_rate=48000", "-t", "1", "-c:v", "libx264", "-preset", "ultrafast",
                "-c:a", "aac", ProjectSettings.GlobalizePath(clipPath)
            }, output, true);
            Check(status == 0, "Synthetic video fixture encodes");
            inspector.inspect_file_resource(clipPath);
            preview = Preview();
            ulong deadline = Time.GetTicksMsec() + 5000;
            while (preview != null && (preview.image.Texture == null || preview.player.Stream == null) && Time.GetTicksMsec() < deadline)
                await Frames();
            Check(preview?.video == true && preview.image.Texture != null, "Video inspection displays decoded frames");
            Check(preview?.player.Stream != null, "Video inspection has an audio preview");
            if (preview != null)
            {
                preview.transport.EmitSignal(BaseButton.SignalName.Pressed);
                preview._Process(0.2);
                Check(preview.playing && preview.time >= 0.2, "Video preview transport advances independently");
            }

            var clip = editor.model.create_actor(editor.registry.get_definition("audio")!, 0,
                new Settings { [new StringName("audio")] = audio })!;
            var canvas = editor.canvas!;
            canvas.playhead = 0.1;
            editor.playing = true;
            editor._evaluate_runtimes();
            var actor = editor.model.actor_for_id(clip.actor_id)!;
            double previous = actor.animation_time;
            AudioStreamPlayer Player() => editor.audio_system!.players[clip.id].As<AudioStreamPlayer>();
            Check(Player().Playing, "Normal transport starts timeline audio");
            var recorder = editor.audio_recorder!;
            recorder.recording = true;
            canvas.recording_preview = new Settings { ["start"] = 0.1, ["duration"] = 0.0, ["layer"] = 1 };
            editor._Process(0.2);
            Check(CloseTo(canvas.playhead, 0.3), "Recording advances the playhead");
            Check(CloseTo(actor.animation_time, previous), "Recording leaves actor animation frozen");
            Check(!Player().Playing, "Recording suppresses timeline audio by default");
            recorder.record_timeline = true;
            editor._evaluate_runtimes();
            Check(Player().Playing, "Timeline audio can play as a recording source");
            Check(CloseTo(actor.animation_time, previous), "Recording timeline audio keeps animation frozen");
            recorder.record_timeline = false;
            recorder.recording = false;
            editor.playing = false;
            view = new SubViewport { RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            AddChild(view);
            editor.runtime_holder = new Node3D();
            view.AddChild(editor.runtime_holder);
            editor._pause_recording_scene(true);
            Check(view.RenderTargetUpdateMode == SubViewport.UpdateMode.Disabled && view.ProcessMode == ProcessModeEnum.Disabled,
                "Recording pauses rendering and node processing");
            editor._pause_recording_scene(false);
            Check(view.RenderTargetUpdateMode == SubViewport.UpdateMode.Always && view.ProcessMode == ProcessModeEnum.Inherit,
                "Stopping restores the viewport modes");
            var arguments = ActorScreenRecorder.capture_arguments(new Settings { ["input"] = "desktop" }, 30, true, 2160);
            Check(arguments.Contains("scale=-2:2160:flags=lanczos,pad=ceil(iw/2)*2:ceil(ih/2)*2"), "Screen resolution preserves aspect ratio");
        }
        finally
        {
            editor.runtime_holder = null;
            view?.QueueFree();
            editor.model.history.ClearHistory();
            inspector.QueueFree();
            editor.QueueFree();
            await Frames();
            foreach (string path in new[] { source, copy, converted, wavPath, clipPath }) DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task SaveFormatsAndScreen()
    {
        var editor = new ActorTimelineEditor();
        AddChild(editor);
        string id = ActorData.new_id();
        var paths = new System.Collections.Generic.List<string>();
        var screen = new ActorScreenRecorder();
        AddChild(screen);
        var save = new ActorProjectResourceSaveDialog();
        AddChild(save);
        var row = GD.Load<PackedScene>("res://CustomNodes/ExpandableButton/ExpandableButton.tscn").Instantiate<ExpandableButtonControl>();
        AddChild(row);
        string directory = ProjectSettings.GlobalizePath($"user://screen_test_{id}");
        using var stream = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 48000 };
        try
        {
            var button = (ScreenRecordingOptionsButton)editor.screen_button!;
            var mic = editor.mic_button!;
            Check(button.GetParent() == mic.GetParent() && button.GetIndex() == mic.GetIndex() + 1, "Screen capture sits beside the microphone");
            button.open_settings();
            var popup = button.popup!;
            Check(popup.FindChild("CaptureTarget", owned: false) != null, "Screen options expose capture targets");
            Check(popup.FindChild("RecordMicrophone", owned: false) != null && popup.FindChild("RecordSystemAudio", owned: false) != null,
                "Microphone and system audio have independent options");
            Check(popup.FindChild("RecordTimelineAudio", owned: false) != null, "Screen capture can include timeline audio");
            var targets = ActorScreenRecorder.targets();
            Check(targets.Count > 0 && targets[0]["input"].AsString() == "desktop" &&
                targets.All(target => target["label"].AsString().Length > 0), "Screen targets retain a usable desktop fallback");

            var bytes = new byte[192000];
            for (int frame = 0; frame < 96000; frame++)
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(frame * 2, 2), (short)(Math.Sin(frame * 0.05) * 12000));
            stream.Data = bytes;
            var audio = editor.registry.get_definition("audio")!.find_property("audio")!;
            foreach (string extension in new[] { "wav", "mp3", "ogg", "flac" })
            {
                string path = $"user://saved_audio_{id}.{extension}";
                paths.Add(path);
                Check(ActorMediaExport.write(stream, path, audio), $"Audio Save As encodes {extension}");
                Check(ActorAudio.source(path) != null, $"Saved {extension} can be loaded");
            }
            using var image = Image.CreateEmpty(8, 4, false, Image.Format.Rgba8);
            image.Fill(Colors.CornflowerBlue);
            using var bitmap = ImageTexture.CreateFromImage(image);
            using var imageProperty = ActorProperty.create("image", "Image", "");
            imageProperty.options["extensions"] = new[] { "png", "jpg", "webp" };
            foreach (string extension in new[] { "png", "jpg", "webp", "tres" })
            {
                string path = $"user://saved_image_{id}.{extension}";
                paths.Add(path);
                Check(ActorMediaExport.write(bitmap, path, imageProperty), $"Image Save As encodes {extension}");
            }
            save._build("Save Audio", "Audio", "wav", true, new[] { "wav", "mp3", "ogg" });
            var choices = save.format_picker!;
            Check(choices.ItemCount == 3, "Save browser provides format choices");
            choices.Select(1);
            choices.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
            Check(save._target_path().EndsWith(".mp3", StringComparison.Ordinal), "Format controls the output path");

            using var large = Image.CreateEmpty(1000, 10, false, Image.Format.Rgb8);
            row.icon = ImageTexture.CreateFromImage(large);
            row.text = string.Concat(Enumerable.Repeat("A long filename ", 20));
            Check(row.GetNode<TextureRect>("Panel/HBoxContainer/MainIcon").ExpandMode == TextureRect.ExpandModeEnum.IgnoreSize,
                "Thumbnail dimensions cannot resize a browser row");
            Check(row.GetNode<Label>("Panel/HBoxContainer/Text").ClipText, "Long file labels are clipped");
            row.expanded = true;
            row.expanded = false;
            Check(!row.GetNode<Control>("HBoxContainer/ChildrenContainer").Visible, "Collapse hides the folder contents");

            var arguments = ActorScreenRecorder.capture_arguments(new Settings { ["input"] = "desktop",
                ["position"] = new Vector2I(-1920, 0), ["size"] = new Vector2I(1920, 1080) }, 30, true);
            Check(arguments.Contains("-1920") && arguments.Contains("1920x1080"), "Capture preserves monitor offsets");
            screen.directory = directory;
            DirAccess.MakeDirRecursiveAbsolute(directory);
            screen.output_path = directory.PathJoin("capture.mp4");
            screen.process = OS.ExecuteWithPipe(ActorVideo.executable("ffmpeg"), new[] {
                "-v", "error", "-re", "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=24", "-c:v", "libx264",
                "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-movflags", "+frag_keyframe+empty_moov", screen.output_path
            }, false);
            ulong deadline = Time.GetTicksMsec() + 8000;
            while (!FileAccess.FileExists(screen.output_path) && Time.GetTicksMsec() < deadline) await Frames();
            await ToSignal(GetTree().CreateTimer(0.5), SceneTreeTimer.SignalName.Timeout);
            var fake = new MediaTestAudioRecorder { output = stream };
            screen.AddChild(fake);
            screen.audio_recorder = fake;
            screen.recording = true;
            string recorded = (await Result(screen.stop())).AsString();
            Check(recorded.Length > 0 && ActorVideo.info(recorded).TryGetValue("audio", out Variant hasAudio) && hasAudio.AsBool(),
                "Finalization combines synthetic screen frames and configured audio");
            string transcode = $"user://screen_transcoded_{id}.webm";
            paths.Add(transcode);
            var video = editor.registry.get_definition("video")!.find_property("video")!;
            Check(ActorMediaExport.write(recorded, transcode, video), "Video Save As transcodes codecs and containers");
        }
        finally
        {
            row.QueueFree();
            save.QueueFree();
            screen.QueueFree();
            editor.model.history.ClearHistory();
            editor.QueueFree();
            await Frames();
            foreach (string path in paths) DirAccess.RemoveAbsolute(path);
            foreach (string name in new[] { "capture.mp4", "recording.mp4" }) DirAccess.RemoveAbsolute(directory.PathJoin(name));
            DirAccess.RemoveAbsolute(directory);
        }
    }
}
