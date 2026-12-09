using Godot;

[GlobalClass]
public partial class ProjectFolderEntry : ProjectFileEntry
{
    public Godot.Collections.Array<ProjectFileEntry> contains { get; set; } = new();
}
