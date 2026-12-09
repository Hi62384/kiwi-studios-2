using Godot;

[GlobalClass]
public partial class SceneTimelineMarker : Resource
{
    [Export] public string id { get; set; } = "";
    [Export] public string caption { get; set; } = "";
    [Export] public double time { get; set; }
    [Export] public string anchor_actor_id { get; set; } = "";
}
