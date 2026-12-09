using Godot;
using System.Runtime.CompilerServices;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogMesh : RefCounted
{
    private static readonly FogMeshOperations Operations = new();
    internal static Settings cache { get; set; } = new();
    internal sealed class MeshRevision
    {
        internal long Value;
        internal void Changed() => Value++;
    }
    internal static readonly ConditionalWeakTable<Mesh, MeshRevision> revisions = new();
    internal static Settings stamps { get; set; } = new();

    public static Settings prepare(string path) => Operations.prepare(path);
    public static Settings prepare_mesh(Mesh mesh) => Operations.prepare_mesh(mesh);
}
