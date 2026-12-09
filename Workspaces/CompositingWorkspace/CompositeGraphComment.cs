using Godot;
using System;

public partial class CompositeGraphComment : Resource
{
    [Export] public string id { get; set; } = Guid.NewGuid().ToString("N");
    [Export] public string title { get; set; } = "Comment";
    [Export] public Color tint { get; set; } = new("29586c");
    [Export] public Vector2 position { get; set; }
    [Export] public string[] members { get; set; } = Array.Empty<string>();
}
