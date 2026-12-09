using Godot;

// Keep undo callbacks as Godot methods rather than custom delegate callables:
// UndoRedo needs a method identity and retains this action with the history.
public partial class ActorModelShapeHistoryAction : RefCounted
{
    private readonly WeakRef? _model;
    private readonly ActorData? _actor;
    private readonly Variant _before, _after;
    public ActorModelShapeHistoryAction() { }
    public ActorModelShapeHistoryAction(ActorTimeline model, ActorData actor, Variant before, Variant after)
    {
        _model = GodotObject.WeakRef(model);
        _actor = actor;
        _before = before;
        _after = after;
    }
    private void Restore(Variant value)
    {
        if (_model == null || !GodotObject.IsInstanceValid(_actor)) return;
        using var reference = _model.GetRef();
        if (reference.AsGodotObject() is ActorTimeline model && GodotObject.IsInstanceValid(model))
            model.Call("_set_property", _actor, new StringName("model_shape_weights"), value);
    }
    public void restore_before() => Restore(_before);
    public void restore_after() => Restore(_after);
}
