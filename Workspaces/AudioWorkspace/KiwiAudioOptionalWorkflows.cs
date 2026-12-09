using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioOptionalWorkflows : Node
{
    public const string CONFIG = "user://audio_workspace/optional_tools.cfg";
    public KiwiAudioJobs jobs { get; set; } = new();
    public Settings settings { get; set; } = new() { ["whisper"]="", ["model"]="", ["voice_id"]="" };
    public Settings contexts { get; set; } = new();
    public KiwiAudioProviderService service { get; set; } = new();
    private readonly AudioOptionalWorkflowOperations _operations = new();

    public override void _Ready() => _operations.ready(this);
    public void _initialize_provider()
    {
        service.register(new KiwiAudioElevenLabsProvider());
        service.credential_reader = Callable.From<string, string>(AudioCredentialVault.read);
    }

    public string _remember(string kind, Settings context) => _operations.remember(this, kind, context);
    public Settings _context() => _operations.context(this);
    public bool _current(Settings context) => _operations.current(this, context);
    public LineEdit _field(Node parent, string label, string text) => _field(parent, label, text, false);
    public LineEdit _field(Node parent, string label, string text, bool secret) => _operations.field(this, parent, label, text, secret);
    public LineEdit _path(Node parent, string label, string key, string[] filters) => _operations.path(this, parent, label, key, filters);
    public void configure() => _operations.configure(this);
    public void transcribe() => _operations.transcribe(this);
    public void review_saved_transcript() => _operations.review_saved_transcript(this);
    public void speech() => _operations.speech(this);
    public void _completed(string kind, long generation, Variant result) => _operations.completed(this, kind, result);
    public void _review(Settings context, Settings result) => _operations.review(this, context, result);
    public void cancel() => _operations.cancel(this);

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete && GodotObject.IsInstanceValid(jobs) && jobs.GetParent() == null)
            jobs.Free();
    }
}
