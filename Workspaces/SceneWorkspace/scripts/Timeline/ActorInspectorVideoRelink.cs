using Godot;
using System;
using System.Collections.Generic;

public partial class ActorInspectorOperations
{
    private static void AddFootageLink(Control owner, VBoxContainer parent, ActorTimeline timeline, ActorData actor,
        ActorDefinition definition, ActorProperty property)
    {
        var row = new HBoxContainer();
        parent.AddChild(row);
        var link = new Button
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        var clear = new Button { Text = "↺", TooltipText = "Use the original video" };
        row.AddChild(link);
        row.AddChild(clear);
        var message = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        parent.AddChild(message);
        var statusPoll = new Timer { WaitTime = .8 };
        parent.AddChild(statusPoll);
        ulong noticeUntil = 0;
        string ReadSource() => actor.get_value("video").AsString();
        bool Current() => GodotObject.IsInstanceValid(owner) && owner.IsVisibleInTree() &&
            owner.Get("_actor").As<ActorData>() == actor && timeline.actor_for_id(actor.id) == actor;

        void Refresh()
        {
            string path = actor.get_value(property.id).AsString();
            link.Disabled = ReadSource().Length == 0;
            link.Text = path.Length == 0 ? "Link Footage Edit…" : path.GetFile();
            link.TooltipText = path.Length == 0 ? "Choose a saved edit of this actor’s source video." : path;
            clear.Visible = path.Length > 0;
            if (Time.GetTicksMsec() < noticeUntil) return;
            string loaded = CompositeSourceAssets.Resolve(path, ProjectAssetReference.Root());
            message.Text = path.Length == 0 ? "" : !Godot.FileAccess.FileExists(loaded) ? "Missing footage edit" :
                ActorVideo.FootagePreviewError(actor.id, path, ReadSource());
            message.Visible = message.Text.Length > 0;
        }
        Refresh();
        owner.Get("_updaters").AsGodotArray().Add(Callable.From(Refresh));
        statusPoll.Timeout += () =>
        {
            if (Current() && actor.get_value(property.id).AsString().Length > 0) Refresh();
        };
        statusPoll.Start();
        clear.Pressed += () =>
        {
            if (!Current()) return;
            noticeUntil = 0;
            timeline.edit_property(actor, definition, property.id, "");
            Refresh();
        };
        link.Pressed += () =>
        {
            string source = ReadSource();
            var picker = ActorProjectFilePicker.open(owner, property, "Link Footage Edit", false);
            picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(chosen =>
            {
                if (!Current() || !GodotObject.IsInstanceValid(row) || row.IsQueuedForDeletion() ||
                    source != ReadSource() || chosen.Length == 0) return;
                noticeUntil = 0;
                if (chosen == ActorProjectFilePicker.EMPTY_RESOURCE)
                {
                    timeline.edit_property(actor, definition, property.id, "");
                    Refresh();
                    return;
                }
                using var loaded = ResourceLoader.Load(chosen, cacheMode: ResourceLoader.CacheMode.Ignore);
                string problem = loaded is CompositingDocument document ? ActorFootagePlayback.Check(document, source) :
                    "Choose a saved document from Footage Editing.";
                if (problem.Length == 0 && loaded is CompositingDocument edit &&
                    timeline.clip_for_actor_id(actor.id) is { } clip && !ActorFootagePlayback.CoversClip(edit, source, clip))
                    problem = "The saved edit does not cover this whole clip. Extend the edit or trim the clip.";
                if (problem.Length > 0)
                {
                    message.Text = problem;
                    message.Show();
                    noticeUntil = Time.GetTicksMsec() + 5000;
                    return;
                }
                timeline.edit_property(actor, definition, property.id, ProjectSettings.LocalizePath(chosen));
                Refresh();
            }), (uint)(GodotObject.ConnectFlags.OneShot | GodotObject.ConnectFlags.Deferred));
        };
    }

    private static void AddVideoRelink(Control owner, VBoxContainer parent, ActorTimeline timeline, ActorData actor)
    {
        var status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        parent.AddChild(status);
        var button = new Button { Text = "Relink footage…" };
        parent.AddChild(button);
        var poll = new Timer { WaitTime = 1 };
        parent.AddChild(poll);

        void RefreshAvailability()
        {
            if (!owner.IsVisibleInTree()) return;
            string path = actor.get_value("video").AsString();
            bool missing = path.Length > 0 && !Godot.FileAccess.FileExists(path);
            button.Visible = path.Length > 0;
            button.Text = missing ? "Locate footage…" : "Relink footage…";
            button.TooltipText = path;
            status.Visible = missing;
            status.Text = missing ? "Missing footage · " + path.GetFile() : "";
        }

        poll.Timeout += RefreshAvailability;
        poll.Start();
        RefreshAvailability();
        button.Pressed += () =>
        {
            string current = actor.get_value("video").AsString();
            if (current.Length == 0) return;
            bool Current() => GodotObject.IsInstanceValid(owner) && owner.IsVisibleInTree() &&
                owner.Get("_actor").As<ActorData>() == actor && timeline.actor_for_id(actor.id) == actor &&
                actor.get_value("video").AsString() == current;
            var chooser = new FileDialog
            {
                Title = "Locate the original footage", Access = FileDialog.AccessEnum.Filesystem,
                FileMode = FileDialog.FileModeEnum.OpenFile
            };
            string folder = ProjectAssetReference.Normalize(current).GetBaseDir();
            chooser.CurrentDir = DirAccess.DirExistsAbsolute(folder) ? folder : ProjectAssetReference.Root();
            using var formats = ActorVideo.extensions();
            var patterns = new List<string>();
            foreach (var format in formats) patterns.Add("*." + format.AsString());
            chooser.AddFilter(string.Join(", ", patterns), "Video");
            owner.AddChild(chooser);
            chooser.Canceled += chooser.QueueFree;
            chooser.FileSelected += chosen =>
            {
                chooser.QueueFree();
                if (!Current() || timeline.clip_for_actor_id(actor.id) is not { } clip) return;
                string replacement = ProjectSettings.LocalizePath(chosen);
                using var media = ActorVideo.info(replacement);
                string error = media.Count == 0 ? "The selected file does not contain readable video."
                    : ActorTimelineOperations.VideoRelinkTimingError(clip, media);
                if (error.Length > 0)
                {
                    ShowError(error);
                    return;
                }
                var confirm = new ConfirmationDialog
                {
                    Title = "Relink footage", OkButtonText = "Relink footage",
                    DialogText = current.GetFile() + " → " + replacement.GetFile() +
                        "\nClip timing, animation, and linked audio will be preserved. Choose the original footage to keep tracking aligned."
                };
                owner.AddChild(confirm);
                confirm.Canceled += confirm.QueueFree;
                confirm.Confirmed += () =>
                {
                    confirm.QueueFree();
                    if (!Current()) return;
                    string result = timeline.RelinkVideo(actor, replacement);
                    if (result.Length > 0) ShowError(result);
                    else owner.CallDeferred("_rebuild_selected");
                };
                confirm.PopupCentered(new Vector2I(490, 170));
            };
            chooser.PopupCenteredRatio(.7f);

            void ShowError(string error)
            {
                var dialog = new AcceptDialog { Title = "Cannot relink footage", DialogText = error };
                owner.AddChild(dialog);
                dialog.Confirmed += dialog.QueueFree;
                dialog.Canceled += dialog.QueueFree;
                dialog.PopupCentered(new Vector2I(440, 132));
            }
        };
    }
}
