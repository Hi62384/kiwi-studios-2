using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiPowderFluid : RefCounted
{
    private static readonly PowderFluidOperations Operations = new();

    public static Godot.Collections.Array<Settings> fluids(KiwiTimelinePhysics controller, Settings batch, double time) => new(Operations.fluids(controller, batch, time));

    public static int[] near(Settings fluid, Vector3 point) => Operations.near(fluid, point);

    public static void forces(KiwiTimelinePhysics controller, GArray batches, double time) => Operations.forces(controller, batches, time);

    public static void contacts(KiwiTimelinePhysics controller, GArray batches, double time) => Operations.contacts(controller, batches, time);
}
