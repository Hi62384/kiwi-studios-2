using Godot;
using Settings = Godot.Collections.Dictionary;

internal interface IParticleVisualLayer
{
    int Kind { get; }
    double Start { get; }
    void Configure(Settings row, bool emitting);
    void Sample(double time, double start, float amount, Vector3? worldHit, Vector3 localOffset = default);
    void Hide();
    void Remove();
}
