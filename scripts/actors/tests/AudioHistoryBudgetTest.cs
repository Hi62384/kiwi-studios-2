using Godot;

public partial class AudioHistoryBudgetTest : Node
{
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Run()
    {
        int failures = 0;
        void Check(bool result, string description)
        {
            if (!result) failures++;
            GD.Print(result ? "PASS " : "FAIL ", description);
        }

        var samples = new Vector2[4800];
        using var stream = KiwiAudioSourceCache.to_wav(samples, 48000);
        using var session = new KiwiAudioEditSession();
        session.open(KiwiAudioDocument.from_source(stream));
        session.history_limit = 3;
        for (int index = 0; index < 7; index++)
        {
            string title = index.ToString();
            session.action("change", Callable.From(() => session.document.title = title));
        }
        Check(session.history.GetHistoryCount() == 3, "History count is limited to three edits");
        session.history_byte_budget = 50000;
        for (int index = 0; index < 7; index++)
        {
            session.action("source", Callable.From(() =>
            {
                session.document.actors[0].values["audio"] = KiwiAudioSourceCache.to_wav(samples, 48000);
            }));
        }
        Check(session.history.GetHistoryCount() == 1 && session.history_pruned_actions >= 1,
            "History prunes previous audio sources to stay within its byte budget");
        var latest = session.document.actors[0].values["audio"].As<AudioStream>();
        session.undo();
        Check(session.document.actors[0].values["audio"].As<AudioStream>() != latest, "Undo restores the prior stream");
        session.redo();
        Check(session.document.actors[0].values["audio"].As<AudioStream>() == latest, "Redo restores the latest stream");
        session.undo();
        session.action("branched", Callable.From(() => session.document.title = "branch"));
        Check(!session.history.HasRedo(), "A new edit discards the previous redo branch");
        GD.Print("UNDO_BUDGET failures=", failures);
        GetTree().Quit(failures);
    }
}
