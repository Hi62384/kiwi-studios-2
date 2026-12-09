using Godot;

[GlobalClass]
public partial class KiwiTransformationComponents : Tree
{
    [Signal] public delegate void reorder_requestedEventHandler(string id, int index);
    public KiwiTransformationSession? session { get; set; }

    private readonly TransformationMatchOperations _operations = new();

    public override Variant _GetDragData(Vector2 atPosition) => _operations.drag_data(this, atPosition);
    public override bool _CanDropData(Vector2 atPosition, Variant data) => _operations.can_drop(this, data);
    public override void _DropData(Vector2 atPosition, Variant data) => _operations.drop(this, atPosition, data.AsGodotDictionary());
}
