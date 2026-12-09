using Godot;
using System;

public partial class AudioCaptureBudgetTest : Node
{
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private async void Run()
    {
        int failures = 0;
        void Check(bool result, string description)
        {
            if (!result) failures++;
            GD.Print(result ? "PASS " : "FAIL ", description);
        }

        string directory = ProjectSettings.GlobalizePath("user://audio_workspace/jobs/" + ActorData.new_id());
        using var writer = new NativeAudioTakeWriter();
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(directory);
            Check(writer.start(directory.PathJoin("two_minutes.wav"), 48000, false).Length == 0, "Budget writer starts");
            var block = new Vector2[8192];
            Array.Fill(block, new Vector2(.125f, -.125f));
            int seconds = Math.Clamp(int.TryParse(OS.GetEnvironment("KIWI_CAPTURE_STRESS_SECONDS"), out int requested) ? requested : 120, 120, 7200);
            int targetFrames = 48000 * seconds;
            ulong startMemory = OS.GetStaticMemoryUsage();
            ulong peakMemory = startMemory;
            int peakQueue = 0;
            int written = 0;
            ulong deadline = Time.GetTicksMsec() + (ulong)Math.Max(60000, seconds * 300);
            while (written < targetFrames && Time.GetTicksMsec() < deadline)
            {
                while (writer.pending_bytes() > 512 * 1024 && Time.GetTicksMsec() < deadline)
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (writer.error().Length > 0 || Time.GetTicksMsec() >= deadline)
                    break;
                int count = Math.Min(block.Length, targetFrames - written);
                writer.append_frames(count == block.Length ? block : block[..count]);
                written += count;
                peakQueue = Math.Max(peakQueue, writer.pending_bytes());
                peakMemory = Math.Max(peakMemory, OS.GetStaticMemoryUsage());
            }
            writer.request_finish();
            while (writer.busy())
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var result = writer.finish();
            Check(written == targetFrames && result["error"].AsString().Length == 0,
                "Long equivalent capture finalizes without loading it");
            var info = KiwiAudioPCMFile.inspect(result["path"].AsString());
            Check(info.TryGetValue("frames", out var frames) && frames.AsInt64() == targetFrames,
                "Long capture keeps all frames");
            Check(peakQueue <= NativeAudioTakeWriter.max_pending_bytes(), "Capture queue stays within two MiB");
            Check(peakMemory - startMemory < 16 * 1024 * 1024, "Writer working memory does not grow with the take");

            Check(writer.start(directory.PathJoin("reused.wav"), 48000, false).Length == 0, "Writer can be reused after Stop");
            writer.append_frames(block);
            writer.request_finish();
            while (writer.busy())
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(writer.finish()["frames"].AsInt64() == block.Length, "Reused writer starts a fresh frame count");
            GD.Print($"AUDIO_CAPTURE_BUDGET failures={failures} audio_seconds={seconds} peak_queue={peakQueue} delta_static_bytes={peakMemory - startMemory}");
        }
        catch (Exception error)
        {
            failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            writer.finish();
            KiwiAudioRenderer._remove_owned(directory);
            GetTree().Quit(failures);
        }
    }
}
