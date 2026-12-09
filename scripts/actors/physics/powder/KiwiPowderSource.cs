using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiPowderSource : RefCounted
{
    private static readonly PowderSourceOperations Operations = new();

    internal static readonly GArray Appearance = new GArray { "powder_color", "powder_roughness", "powder_show_source" };

    // Birth times, positions, velocities and orientations are immutable packed arrays after
    // publication. Checkpoints keep their copy-on-write references instead of
    // making a full copy every time; emission replaces them when appending.
    internal static readonly GArray Arrays = new GArray
    {
        "powder_ids",
        "powder_radii",
        "powder_masses",
        "powder_sources",
        "powder_compaction",
        "powder_sleep",
        "powder_contacts",
        "powder_phase",
        "powder_settle",
        PowderAngularMotion.Orientations,
        PowderAngularMotion.Spins
    };

    public static string validate(Settings values) => Operations.validate(values);

    public static Settings volume(Settings values, Transform3D pose, Settings geometry) => Operations.volume(values, pose, geometry);
    public static Settings volume(Settings values, Transform3D pose) => volume(values, pose, new Settings());

    public static void initialize(Settings state) => Operations.initialize(state);

    public static void append(Settings state, Vector3 point, Vector3 velocity, Settings values, Transform3D pose, double birth, int source) => Operations.append(state, point, velocity, values, pose, birth, source);

    public static RandomNumberGenerator rng_for(int seed, int id) => Operations.rng_for(seed, id);

    public static void spawn(Settings state, Settings values, Transform3D pose, Vector3 velocity, double birth) => Operations.spawn(state, values, pose, velocity, birth);
}
