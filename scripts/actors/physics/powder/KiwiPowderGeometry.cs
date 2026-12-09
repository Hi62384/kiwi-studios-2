using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiPowderGeometry : RefCounted
{
    private static readonly PowderGeometryOperations Operations = new();

    internal static Settings Cache { get; } = new();
    internal static long Builds { get; private set; }
    public static long build_count() => Builds;
    internal static void RecordBuild() => Builds++;

    public static Godot.Collections.Array<Mesh> variants(Settings values) => new(Operations.variants(values, Cache));

    public static Mesh normalized(Mesh mesh) => Operations.normalized(mesh);

    public static Mesh deform(Mesh mesh, double amount, int seed) => Operations.deform(mesh, amount, seed);
}
