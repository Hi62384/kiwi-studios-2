using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class AudioOptionalToolsTest : Node
{
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string description)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", description);
    }

    private static bool Success(Settings result) => result.TryGetValue("success", out var value) && value.AsBool();
    private static string ErrorText(Settings result) => result.TryGetValue("error", out var value) ? value.AsString() : "";

    private async void Run()
    {
        string directory = ProjectSettings.GlobalizePath($"user://optional_tool_fixture_{ActorData.new_id()}");
        string saved = $"user://transcript_{ActorData.new_id()}.tres";
        var samples = new Vector2[48000];
        Array.Fill(samples, new Vector2(.05f, .05f));
        using var stream = KiwiAudioSourceCache.to_wav(samples, 16000);
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(directory);
            GetTree().Root.Size = new Vector2I(1440, 1000);
            GetTree().Root.GuiEmbedSubwindows = true;
            CheckTranscript(stream, saved);
            await CheckProvider(stream, directory);
            await CheckOptionalDependencies();
            await CheckControls();
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            DirAccess.RemoveAbsolute(saved);
            KiwiAudioRenderer._remove_owned(directory);
            GD.Print($"AUDIO_OPTIONAL_TOOLS checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private static Settings Segment(int from, int to, string text = "") =>
        new() { ["offsets"] = new Settings { ["from"] = from, ["to"] = to }, ["text"] = text };

    private static Settings Parse(params Settings[] segments) =>
        AudioTranscription.parse(new Settings { ["transcription"] = new GArray(segments.Select(item => Variant.From(item))) }, 3);

    private void CheckTranscript(AudioStream stream, string saved)
    {
        using var parsed = Parse(Segment(0, 1000, "hello"), Segment(1000, 2000, "world"));
        Check(ErrorText(parsed).Length == 0 && parsed["text"].AsString() == "hello world" && parsed["segments"].AsGodotArray().Count == 2,
            "Whisper JSON preserves timestamps and text");
        Check(ErrorText(Parse(Segment(-1, 0))).Length > 0, "Invalid transcript timing is rejected");
        Check(ErrorText(Parse(Segment(4000, 5000))).Length > 0, "Out-of-clip transcript timing is rejected");
        Check(ErrorText(AudioTranscription.parse(new Settings { ["transcription"] = "invalid" }, 3)).Length > 0,
            "Malformed recognizer output is rejected");
        using var session = new KiwiAudioEditSession();
        session.open(KiwiAudioDocument.from_source(stream));
        string id = session.document.clips[0].id;
        Check(AudioTranscription.apply(session, id, parsed, "Reviewed wording", true).Length == 0, "Reviewed transcript and markers apply");
        var actor = session.document.actor_for_clip(id)!;
        Check(session.document.markers.Count == 2 && actor.values["transcript"].AsGodotDictionary()["text"].AsString() == "Reviewed wording",
            "Transcript is editable metadata");
        session.undo();
        Check(session.document.markers.Count == 0 && !session.document.actor_for_clip(id)!.values.ContainsKey("transcript"),
            "Transcript and markers undo together");
        session.redo();
        Check(session.document.markers.Count == 2, "Transcript and markers redo together");
        Check(ResourceSaver.Save(session.document, saved) == Error.Ok, "Transcript composition saves");
        using var reopened = ResourceLoader.Load<KiwiAudioDocument>(saved, cacheMode: ResourceLoader.CacheMode.Ignore);
        Check(reopened?.actor_for_clip(id)?.values["transcript"].AsGodotDictionary()["segments"].AsGodotArray().Count == 2,
            "Transcript segments survive reopen");
        session.history.ClearHistory();
    }

    private async Task CheckProvider(AudioStream stream, string directory)
    {
        using var provider = new KiwiAudioElevenLabsProvider();
        using var service = new KiwiAudioProviderService();
        int reads = 0, sends = 0;
        Check(service.register(provider) == Error.Ok && service.register(provider) == Error.InvalidParameter,
            "Provider adapter can register once");
        service.credential_reader = Callable.From((string _) => { reads++; return "fixture-secret"; });
        provider.transport = Callable.From((string voice, byte[] body, string key, RefCounted job) =>
        {
            sends++;
            return new Settings { ["success"] = false, ["error"] = "Fixture refusal" };
        });
        using var request = new Settings { ["task"] = "speech", ["model"] = "eleven_multilingual_v2", ["voice_id"] = "test-voice", ["prompt"] = "Fixture" };
        Check(!Success(service.run("elevenlabs", request, new Settings())) && reads == 0 && sends == 0,
            "Without consent there is no credential access or network request");
        Check(!Success(service.run("elevenlabs", request, new Settings { ["send_request"] = true, ["voice_authorized"] = true })) && reads == 0,
            "Unknown cost requires approval before credential access");
        Check(!Success(service.run("elevenlabs", request, new Settings { ["send_request"] = true, ["unknown_cost"] = true })) && reads == 0,
            "Voice authorization is required");
        using var consent = new Settings { ["send_request"] = true, ["unknown_cost"] = true, ["voice_authorized"] = true };
        Check(!Success(service.run("elevenlabs", request, consent)) && sends == 1, "Approved mock request reaches the adapter");
        using var invalid = request.Duplicate();
        invalid["voice_id"] = "../bad";
        Check(!Success(service.run("elevenlabs", invalid, consent)) && sends == 1, "Invalid voice path is refused before transport");
        using var cancelled = new AudioWorkToken();
        cancelled.cancel();
        int before = reads;
        Check(!Success(service.run("elevenlabs", request, consent, cancelled)) && reads == before, "Canceled jobs avoid credential access");
        Check(AudioCredentialVault.valid_id("elevenlabs") && !AudioCredentialVault.valid_id("../other-service")
            && !AudioCredentialVault.valid_id("UPPERCASE"), "Credential IDs are strictly namespaced");
        if (ActorVideo.executable("ffmpeg").Length == 0)
            return;
        string mp3 = directory.PathJoin("fixture.mp3");
        using var document = KiwiAudioDocument.from_source(stream);
        using var rendered = await Task.Run(() => KiwiAudioRenderer.render(document, mp3, new Settings { ["include_tail"] = false }));
        Check(Success(rendered), "Synthetic provider-response MP3 renders");
        if (!Success(rendered))
            return;
        byte[] bytes = FileAccess.GetFileAsBytes(mp3);
        provider.transport = Callable.From((string voice, byte[] body, string key, RefCounted job) =>
            new Settings { ["success"] = true, ["data"] = bytes });
        using var result = service.run("elevenlabs", request, consent);
        Check(Success(result) && result["stream"].As<AudioStream>().GetLength() > 0, "Adapter decodes provider-format MP3");
        using var metadata = result["metadata"].AsGodotDictionary();
        Check(metadata["provider"].AsString() == "elevenlabs" && !Json.Stringify(metadata).Contains("fixture-secret", StringComparison.Ordinal),
            "Only safe origin metadata is retained");
        service.providers.Clear();
        service.credential_reader = default;
        provider.transport = default;
    }

    private async Task CheckOptionalDependencies()
    {
        string root = ProjectSettings.GlobalizePath("res://.godot/optional_speech_test");
        string binary = root.PathJoin("bin/Release/whisper-cli.exe");
        string model = root.PathJoin("ggml-tiny.en.bin");
        string input = root.PathJoin("jfk.wav");
        if (FileAccess.FileExists(binary) && FileAccess.FileExists(model) && FileAccess.FileExists(input))
        {
            using var document = KiwiAudioDocument.from_source(input);
            var result = await Task.Run(() => AudioTranscription.run(document, document.clips[0].id, binary, model));
            Check(ErrorText(result).Length == 0, "Local whisper.cpp completes");
            Check(result.TryGetValue("text", out var text) && text.AsString().Contains("country", StringComparison.OrdinalIgnoreCase),
                "Public fixture speech yields recognized words");
        }
        else GD.Print("SKIP optional local recognizer: test executable, model or audio fixture is unavailable");

        if (OS.GetEnvironment("KIWI_TEST_VAULT") != "1" || !AudioCredentialVault.available())
            return;
        string target = "test-" + ActorData.new_id();
        string secret = "synthetic-test-é-" + ActorData.new_id();
        bool removed = false;
        try
        {
            Check(Success(await Task.Run(() => AudioCredentialVault.request("write", target, secret))), "Vault saves a uniquely named synthetic credential");
            var read = await Task.Run(() => AudioCredentialVault.request("read", target));
            Check(Success(read) && read["secret"].AsString() == secret, "Vault reads the matching synthetic credential");
            removed = Success(await Task.Run(() => AudioCredentialVault.request("delete", target)));
            Check(removed, "Vault removes the synthetic credential");
            var empty = await Task.Run(() => AudioCredentialVault.request("read", target));
            Check(!empty.TryGetValue("secret", out var value) || value.AsString().Length == 0, "Deleted credential is unavailable");
        }
        finally
        {
            if (!removed)
                await Task.Run(() => AudioCredentialVault.request("delete", target));
        }
    }

    private async Task CheckControls()
    {
        var workspace = new KiwiAudioWorkspace();
        AddChild(workspace);
        try
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(workspace._commands.ContainsKey("Transcribe Selected Clip Locally")
                && workspace._commands.ContainsKey("Generate Cloud Speech (Opt-in)"), "Commands expose optional workflows");
            workspace._optional_tools.configure();
            await Capture("optional_tool_setup");
            foreach (var child in workspace.GetChildren().OfType<Window>())
                child.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            workspace._optional_tools.speech();
            await Capture("optional_speech_consent");
            Check(workspace._optional_tools.contexts.Count == 0, "Opening settings and consent sends no request");
        }
        finally
        {
            workspace.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    private async Task Capture(string name)
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (DisplayServer.GetName() == "headless") return;
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var image = GetTree().Root.GetTexture().GetImage();
        Check(image.SavePng($"res://.godot/verification/{name}.png") == Error.Ok, "Optional workflow screenshot saves");
    }
}
