using Godot;

internal enum CompositeEditableSource { Image, Footage, Scene, Composition, Tracking }

public partial class CompositingWorkspace
{
    internal void AddSourceLaunchControl(Control parent, string sourcePath, CompositeEditableSource kind)
    {
        if (sourcePath.Length == 0) return;
        if (ProjectAssetReference.IsProjectRelative(sourcePath))
            sourcePath = ProjectAssetReference.Rebase(sourcePath, ProjectAssetReference.Root());
        bool resource = kind is CompositeEditableSource.Scene or CompositeEditableSource.Composition or CompositeEditableSource.Tracking;
        var button = new Button
        {
            Text = kind switch
            {
                CompositeEditableSource.Image => "Open source image",
                CompositeEditableSource.Footage => "Open source footage",
                CompositeEditableSource.Scene => "Open source scene",
                CompositeEditableSource.Tracking => "Open tracking project",
                _ => "Open source composition"
            },
            TooltipText = sourcePath,
            Disabled = resource ? !ResourceLoader.Exists(sourcePath) : !Godot.FileAccess.FileExists(sourcePath)
        };
        parent.AddChild(button);
        button.Pressed += () =>
        {
            if (GetTree().GetFirstNodeInGroup("actor_scene_tabs") is not ActorSceneTabs tabs) return;
            string path = ProjectSettings.LocalizePath(sourcePath);
            bool opened = kind switch
            {
                CompositeEditableSource.Image => tabs.open_image(path),
                CompositeEditableSource.Footage => tabs.OpenFootageSource(path),
                CompositeEditableSource.Scene => tabs.open_scene(path),
                CompositeEditableSource.Tracking => tabs.open_tracking(path),
                _ => tabs.open_composition(path)
            };
            if (!opened) status.Text = "Could not open the source · " + path;
        };
    }
}
