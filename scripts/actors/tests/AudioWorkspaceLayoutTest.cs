using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class AudioWorkspaceLayoutTest : Node
{
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Settle()
    {
        for (int index = 0; index < 12; index++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task Capture(string label)
    {
        if (DisplayServer.GetName() == "headless")
            return;
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        const string folder = "res://.godot/verification/audio_layout";
        DirAccess.MakeDirRecursiveAbsolute(folder);
        using var image = GetTree().Root.GetTexture().GetImage();
        Check(image.SavePng(folder.PathJoin(label + ".png")) == Error.Ok, "Layout screenshot saves: " + label);
    }

    private async void Run()
    {
        var workspace = new KiwiAudioWorkspace();
        AudioStreamWav? source = null;
        try
        {
            var root = GetTree().Root;
            root.Size = new Vector2I(1440, 900);
            root.GuiEmbedSubwindows = true;
            AddChild(workspace);
            await Settle();
            var layout = workspace._layout;
            var automation = layout.automation_panel ?? throw new InvalidOperationException("No automation panel.");
            var empty = layout.empty_state ?? throw new InvalidOperationException("No empty-state actions.");
            var clipActions = layout.clip_actions ?? throw new InvalidOperationException("No clip actions.");
            var busy = layout.busy_button ?? throw new InvalidOperationException("No job status.");

            Check(!workspace.bottom.Visible && !automation.Visible, "Editors and automation start collapsed");
            Check(empty.Visible && !clipActions.Visible, "Empty timeline gives a clear starting action");
            Check(!workspace.library._filters.Visible && !workspace.library._folders.Visible,
                "Advanced library filters and folder indexing start collapsed");
            Check(workspace.canvas.Size.Y > workspace.GetViewportRect().Size.Y * .65f, "Arrangement receives most of the empty workspace height");
            Check(layout.inspector_view == "track", "Empty workspace opens basic track controls");
            Check(!workspace.progress.Visible && !busy.Visible, "Idle workspace hides job and cancellation controls");
            await Capture("empty_1440");
            root.Size = new Vector2I(960, 720);
            await Settle();
            float right = workspace.GetViewportRect().End.X;
            Check(workspace.GetGlobalRect().End.X <= right + .1f && workspace.canvas.GetGlobalRect().End.X <= right + .1f,
                "Narrow layout keeps the timeline inside the window");
            await Capture("empty_960");
            root.Size = new Vector2I(1440, 900);
            await Settle();

            var samples = new Vector2[48000];
            for (int index = 0; index < samples.Length; index++)
                samples[index] = Vector2.One * (float)(.2 * Math.Sin(Math.Tau * 220 * index / 48000));
            source = KiwiAudioSourceCache.to_wav(samples, 48000);
            var clip = workspace.session.insert_source(source, 0, workspace.session.selected_track, "Voice take")
                ?? throw new InvalidOperationException("Could not insert the test audio.");
            workspace.session.select(clip.id);
            await Settle();
            Check(!empty.Visible && clipActions.Visible, "Selected clips expose their timeline actions");
            Check(layout.inspector_view == "clip", "Clip selection switches inspector to clip properties");
            PressInspectorTab(workspace, 1);
            await Settle();
            Check(layout.inspector_view == "track", "Track tab shows track properties");
            PressInspectorTab(workspace, 2);
            await Settle();
            Check(layout.inspector_view == "project", "Project tab shows project properties");
            PressInspectorTab(workspace, 0);
            await Settle();
            Check(layout.folds.TryGetValue("clip_timing", out var timing) && !timing.AsBool(), "Detailed timing controls start collapsed");
            await Capture("clip_selected");
            layout.show_detail(0);
            await Settle();
            Check(workspace.bottom.Visible && workspace.bottom.CurrentTab == 0 && workspace.waveform.stream != null,
                "Audio editor opens with the selected clip");
            await Capture("audio_editor");

            layout.inspector_view = "project";
            workspace._refresh_inspector();
            automation.Show();
            layout.folds["clip_timing"] = true;
            var state = workspace.capture_state();
            var original = workspace.session;
            workspace.open_source(KiwiAudioDocument.from_source(default, "Other tab"));
            await Settle();
            workspace.open_source(original.document, state);
            await Settle();
            Check(workspace.session == original && workspace.bottom.Visible && automation.Visible
                && layout.inspector_view == "project" && layout.folds["clip_timing"].AsBool(),
                "Editor, automation and inspector navigation restore independently per tab");
            layout.show_detail(4);
            await Settle();
            Check(workspace.bottom.CurrentTab == 4, "Advanced mixer is reachable from View");
            layout.toggle_automation();
            Check(!automation.Visible, "Read-mode automation can be collapsed");
            workspace._choose_automation_record_target(new Settings
            {
                ["owner_kind"] = "master", ["owner_id"] = "", ["effect_id"] = "", ["parameter"] = "volume_db"
            });
            Check(automation.Visible, "Choosing an automation target reveals its controls");
            var view = layout._menus["view"].As<MenuButton>().GetPopup();
            view.EmitSignal(PopupMenu.SignalName.IdPressed, 0);
            Check(!workspace.library.Visible, "View menu can collapse the sounds library");
            view.EmitSignal(PopupMenu.SignalName.IdPressed, 0);
            Check(workspace.library.Visible, "View menu can restore the sounds library");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            workspace.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            source?.Dispose();
            GD.Print("AUDIO_WORKSPACE_LAYOUT failures=", _failures);
            GetTree().Quit(_failures);
        }
    }

    private static void PressInspectorTab(KiwiAudioWorkspace workspace, int index) =>
        workspace.inspector.GetChild(0).GetChild<Button>(index).EmitSignal(BaseButton.SignalName.Pressed);
}
