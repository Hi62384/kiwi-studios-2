using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiPowderTransport : RefCounted
{
    private static readonly PowderTransportOperations Operations = new();

    internal static readonly GArray Fields = new GArray
    {
        new GArray { "powder_deposition", "Deposition enabled", false, new Settings() },
        new GArray
        {
            "powder_adhesion",
            "Surface adhesion (N/grain)",
            0.0,
            new Settings { ["min"] = 0.0, ["max"] = 2.0, ["step"] = .001 }
        },
        new GArray { "powder_settling", "Settling speed (m/s)", .08, new Settings { ["min"] = .001, ["max"] = 2.0 } },
        new GArray { "powder_coating", "Maximum attached coating (m)", .25, new Settings { ["min"] = .001, ["max"] = 5.0 } },
        new GArray { "powder_deposit_compaction", "Deposit compaction rate", .3, new Settings { ["min"] = 0.0, ["max"] = 5.0 } },
        new GArray { "powder_displacement", "Collision displacement", true, new Settings() },
        new GArray
        {
            "powder_displacement_resistance",
            "Displacement resistance",
            .2,
            new Settings { ["min"] = 0.0, ["max"] = 10.0 }
        },
        new GArray { "powder_reactivation", "Detachment exposure (s)", .15, new Settings { ["min"] = .01, ["max"] = 5.0 } },
        new GArray { "powder_erosion", "Erosion enabled", true, new Settings() },
        new GArray { "powder_erosion_resistance", "Erosion resistance", 1.0, new Settings { ["min"] = .01, ["max"] = 20.0 } },
        new GArray { "powder_wind_erosion", "Wind erosion influence", 1.0, new Settings { ["min"] = 0.0, ["max"] = 10.0 } },
        new GArray { "powder_fluid_erosion", "Fluid erosion influence", 1.0, new Settings { ["min"] = 0.0, ["max"] = 10.0 } },
        new GArray { "powder_restore_surface_at", "Restore eroded surface at (-1 = never)", -1.0, new Settings { ["min"] = -1.0, ["max"] = 86400.0 } },
        new GArray { "powder_airborne", "Airborne classification", true, new Settings() },
        new GArray { "powder_airborne_threshold", "Airborne speed (m/s)", .2, new Settings { ["min"] = .01, ["max"] = 10.0 } },
        new GArray
        {
            "powder_clear_at",
            "Reactivate deposits at (-1 = never)",
            -1.0,
            new Settings { ["min"] = -1.0, ["max"] = 86400.0 }
        }
    };

    public enum Phase { ACTIVE, DEPOSITED, AIRBORNE }

    public static void fields(ActorDefinition d) => Operations.fields(d, Fields);

    public static void release(Settings state, int index, Vector3 velocity) => Operations.release(state, index, velocity);

    public static void before(KiwiTimelinePhysics controller, GArray batches, double time, Settings motions) => Operations.before(controller, batches, time, motions);

    public static void after(KiwiTimelinePhysics controller, GArray batches, double time) => Operations.after(controller, batches, time);

    public static Settings inventory(Settings state) => Operations.inventory(state);
}
