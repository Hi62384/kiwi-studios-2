using Godot;

[GlobalClass]
public partial class ProjectFileEntry : RefCounted
{
    public string path { get; set; } = "";
}
