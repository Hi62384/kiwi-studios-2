using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiPhysicsCollisionWorld : RefCounted
{
    private readonly PhysicsCollisionWorldOperations _operations = new();

    public Rid space { get; set; }
    public Settings bodies { get; set; } = new();
    public Settings owners { get; set; } = new();
    public long query_count { get; set; }

    public void remove(string id) => _operations.remove(this, id);
    public void add_compound(string id, GArray shapes, int layer, int mask) => _operations.add_compound(this, id, shapes, layer, mask);
    public void reset() => _operations.reset(this);
    public void create() => _operations.create(this);
    public void add(string id, Shape3D shape, Transform3D offset, int layer, int mask) => _operations.add(this, id, shape, offset, layer, mask);
    public void place(string id, Transform3D transform) => place(id, transform, true);
    public void place(string id, Transform3D transform, bool enabled) => _operations.place(this, id, transform, enabled);
    public Settings move(string id, Transform3D from, Vector3 motion)
    {
        using var exclude = new GArray();
        return move(id, from, motion, exclude);
    }
    public Settings move(string id, Transform3D from, Vector3 motion, GArray exclude) => _operations.move(this, id, from, motion, exclude);
    public Settings point_motion(string id, Vector3 from, Vector3 to, double radius, int layer, int mask, GArray exclude) =>
        _operations.point_motion(this, id, from, to, radius, layer, mask, exclude);

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete) return;
        foreach (var entry in bodies.Values)
        {
            using var body = entry.AsGodotDictionary();
            PhysicsCollisionWorldOperations.ReleaseBody(body);
        }
        if (space.IsValid) PhysicsServer3D.FreeRid(space);
    }
}
