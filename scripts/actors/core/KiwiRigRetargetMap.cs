using Godot;
using System;

[GlobalClass]
public partial class KiwiRigRetargetMap : Resource
{
    [Export] public string source_signature { get; set; } = "";
    [Export] public string target_signature { get; set; } = "";
    [Export] public int[] source_bones { get; set; } = Array.Empty<int>();
    [Export] public int[] target_bones { get; set; } = Array.Empty<int>();
    [Export] public string[] source_paths { get; set; } = Array.Empty<string>();
    [Export] public string[] target_paths { get; set; } = Array.Empty<string>();
    [Export] public string[] source_names { get; set; } = Array.Empty<string>();
    [Export] public string[] target_names { get; set; } = Array.Empty<string>();
}
