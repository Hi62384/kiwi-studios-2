using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class BuildingCollision : RefCounted
{
    private static readonly BuildingCollisionOperations Operations = new();

    public static GArray parts(KiwiModelMesh mesh) => Operations.parts(mesh);

    public static int _root(int[] parents, int index) => Operations.root(parents, index);
}
