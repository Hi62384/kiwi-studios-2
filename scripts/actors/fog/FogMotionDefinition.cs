using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogMotionDefinition : RefCounted
{
    internal const int SlotLimit = 16;
    internal static readonly string[] SourceSlots = SlotNames("fog_source_");
    internal static readonly string[] VelocitySlots = SlotNames("fog_velocity_");
    // Closed posed mesh occupancy is more expensive than primitive proxies.
    internal static readonly string[] MeshObstacleSlots = { "fog_mesh_obstacle_0", "fog_mesh_obstacle_1" };
    internal const string AddSource = "fog_add_emission_source";
    internal const string AddVelocity = "fog_add_velocity_field";

    private static string[] SlotNames(string prefix)
    {
        var names = new string[SlotLimit];
        for (int slot = 0; slot < names.Length; slot++) names[slot] = prefix + slot;
        return names;
    }

    private static readonly FogMotionDefinitionOperations Operations = new();
    internal static readonly GArray RESOLUTIONS = new GArray { 8, 12, 16, 24 };
    internal static readonly GArray MOTION_ROWS = new GArray
    {
        new GArray { "fog_wind", "Wind velocity (m/s)", Vector3.Zero, "Wind", new Settings() },
        new GArray { "fog_wind_influence", "Wind influence", 1.0, "Wind", new Settings { ["min"] = 0.0, ["max"] = 8.0 } },
        new GArray { "fog_gust_strength", "Gust strength", 0.0, "Wind", new Settings { ["min"] = 0.0, ["max"] = 8.0 } },
        new GArray { "fog_gust_frequency", "Gust frequency", 1.0, "Wind", new Settings { ["min"] = 0.0, ["max"] = 16.0 } },
        new GArray { "fog_turbulence", "Turbulence acceleration", 0.0, "Turbulence", new Settings { ["min"] = 0.0, ["max"] = 32.0 } },
        new GArray { "fog_turbulence_detail", "Turbulence detail", 1, "Turbulence", new Settings { ["min"] = 1, ["max"] = 4 } },
        new GArray { "fog_turbulence_bias", "Directional turbulence bias", Vector3.Zero, "Turbulence", new Settings() },
        new GArray { "fog_vorticity", "Vorticity influence", 0.0, "Turbulence", new Settings { ["min"] = 0.0, ["max"] = 16.0 } },
        new GArray
        {
            "fog_turbulence_scale",
            "Turbulence scale (m)",
            1.0,
            "Turbulence",
            new Settings { ["min"] = .01, ["max"] = 1000.0 }
        },
        new GArray
        {
            "fog_turbulence_frequency",
            "Turbulence frequency",
            1.0,
            "Turbulence",
            new Settings { ["min"] = 0.0, ["max"] = 16.0 }
        },
        new GArray { "fog_seed", "Motion seed", 1, "Turbulence", new Settings { ["no_keyframes"] = true } },
        new GArray { "fog_procedural_rotation", "Procedural rotation (°/s)", Vector3.Zero, "Procedural detail", new Settings() },
        new GArray { "fog_expansion", "Expansion acceleration", 0.0, "Transport", new Settings { ["min"] = 0.0, ["max"] = 32.0 } },
        new GArray { "fog_expansion_direction", "Expansion direction", Vector3.Zero, "Transport", new Settings { ["tooltip"] = "Adds a directional bias to outward expansion. Zero expands evenly." } },
        new GArray { "fog_diffusion", "Diffusion / mixing (m²/s)", 0.0, "Transport", new Settings { ["min"] = 0.0, ["max"] = 4.0 } },
        new GArray { "fog_dissipation", "Density decay (1/s)", 0.0, "Transport", new Settings { ["min"] = 0.0, ["max"] = 32.0 } },
        new GArray { "fog_dissipation_enabled", "Dissipation enabled", true, "Transport", new Settings() },
        new GArray { "fog_dissipation_variation", "Dissipation variation", 0.0, "Transport", new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "fog_buoyancy", "Buoyancy acceleration", 0.0, "Transport", new Settings { ["min"] = -32.0, ["max"] = 32.0 } },
        new GArray { "fog_thermal_cooling", "Fire / smoke cooling (1/s)", 1.0, "Transport", new Settings { ["min"] = 0.0, ["max"] = 32.0 } },
        new GArray { "fog_thermal_buoyancy", "Hot smoke buoyancy (m/s²)", 4.0, "Transport", new Settings { ["min"] = 0.0, ["max"] = 32.0 } },
        new GArray { "fog_thermal_emission", "Fire volume emission", 4.0, "Transport", new Settings { ["min"] = 0.0, ["max"] = 16.0 } },
        new GArray { "fog_velocity_damping", "Velocity damping", .1, "Transport", new Settings { ["min"] = 0.0, ["max"] = 16.0 } },
        new GArray
        {
            "fog_quality",
            "Simulation quality",
            0,
            "Domain",
            new Settings { ["choices"] = new GArray { "Fast · 8³", "Balanced · 12³", "Detailed · 16³", "Final · 24³", "Custom" }, ["no_keyframes"] = true, ["refresh_inspector"] = true }
        },
        new GArray
        {
            "fog_resolution",
            "Custom resolution",
            16,
            "Domain",
            new Settings { ["min"] = 4, ["max"] = 32, ["no_keyframes"] = true }
        },
        new GArray
        {
            "fog_initial",
            "Initial concentration",
            0,
            "Domain",
            new Settings { ["choices"] = new GArray { "Authored density field", "Empty · use sources" }, ["no_keyframes"] = true }
        },
        new GArray
        {
            "fog_domain_behavior",
            "Domain behavior",
            0,
            "Domain",
            new Settings { ["choices"] = new GArray { "Fixed world domain", "Move domain with actor", "Moving window · world-space fog" }, ["no_keyframes"] = true, ["tooltip"] = "Fixed: keep the grid in world space. Attached: carry existing fog with the actor. Moving window: follow the actor but preserve world-space concentration and flow; fog outside the window is lost." }
        },
        new GArray
        {
            "fog_boundaries",
            "Domain boundaries",
            0,
            "Domain",
            new Settings { ["choices"] = new GArray { "Open · concentration can leave", "Sealed" }, ["no_keyframes"] = true, ["tooltip"] = "Open primitive regions seed density inside a rectangular simulation window. Sealed primitives also constrain transport to their authored surface. Closed mesh enclosures always constrain transport. A moving world-space window can discard concentration outside its extent." }
        },
        new GArray
        {
            "fog_pressure_iterations",
            "Pressure iterations",
            2,
            "Domain",
            new Settings { ["min"] = 0, ["max"] = 24, ["no_keyframes"] = true }
        },
        new GArray { "fog_max_density", "Concentration maximum", 32.0, "Domain", new Settings { ["min"] = .1, ["max"] = 256.0 } },
        new GArray { "fog_obstacles", "Obstacle interaction", true, "Obstacles", new Settings() },
        new GArray { "fog_boundary_drag", "Surface drag", 0.0, "Obstacles", new Settings { ["min"] = 0.0, ["max"] = 1.0, ["tooltip"] = "Controls how strongly fog follows an obstacle along its surface. Zero allows free slip." } },
        new GArray
        {
            "fog_obstacle_motion",
            "Moving boundary influence",
            1.0,
            "Obstacles",
            new Settings { ["min"] = 0.0, ["max"] = 4.0 }
        },
        new GArray { "fog_character_proxies", "Character / deformable proxies", true, "Obstacles", new Settings() },
        new GArray { "fog_character_radius", "Character limb radius (m)", .12, "Obstacles",
            new Settings { ["min"] = .01, ["max"] = 2.0, ["tooltip"] = "Approximate the body with capsules joining animated bones. Change radius to suit the character's size." } }
    };
    internal static readonly GArray EMITTER_ROWS = new GArray
    {
        new GArray { "enabled", "Enabled", true, new Settings() },
        new GArray { "mode", "Emission", 0, new Settings { ["choices"] = new GArray { "Continuous", "Burst" } } },
        new GArray
        {
            "shape",
            "Source shape",
            1,
            new Settings { ["choices"] = new GArray { "Point", "Sphere", "Box", "Disk", "Cone", "Closed mesh volume" } }
        },
        new GArray { "position", "Source position", Vector3.Zero, new Settings() },
        new GArray { "size", "Source size (m)", Vector3.One * .5f, new Settings() },
        new GArray { "direction", "Direction", Vector3.Up, new Settings() },
        new GArray { "spread", "Spread (°)", 0.0, new Settings { ["min"] = 0.0, ["max"] = 180.0 } },
        new GArray { "rate", "Concentration volume / second", .2, new Settings { ["min"] = 0.0, ["max"] = 1000.0 } },
        new GArray { "density_scale", "Source density multiplier", 1.0, new Settings { ["min"] = 0.0, ["max"] = 100.0 } },
        new GArray { "burst", "Burst concentration volume", 1.0, new Settings { ["min"] = 0.0, ["max"] = 1000.0 } },
        new GArray { "start", "Start (source seconds)", 0.0, new Settings() },
        new GArray { "end", "End (-1 = no stop)", -1.0, new Settings() },
        new GArray { "velocity", "Initial velocity (m/s)", Vector3.Up, new Settings() },
        new GArray { "inherit_velocity", "Inherit source movement", true, new Settings() },
        new GArray { "seed", "Seed", 1, new Settings { ["no_keyframes"] = true } },
        new GArray
        {
            "source_actor",
            "Follow actor",
            "",
            new Settings { ["fog_actor_link"] = true, ["no_keyframes"] = true, ["refresh_inspector"] = true }
        },
        new GArray { "source_bone", "Bone (optional)", "", new Settings { ["no_keyframes"] = true } }
    };
    internal static readonly GArray VELOCITY_ROWS = new GArray
    {
        new GArray { "enabled", "Enabled", true, new Settings() },
        new GArray
        {
            "type",
            "Influence",
            0,
            new Settings { ["choices"] = new GArray { "Directional", "Radial outward", "Radial inward", "Vortex", "Coherent turbulence" } }
        },
        new GArray { "position", "Center", Vector3.Zero, new Settings() },
        new GArray { "direction", "Direction / vortex axis", Vector3.Up, new Settings() },
        new GArray { "radius", "Radius (m)", 2.0, new Settings { ["min"] = .01, ["max"] = 10000.0 } },
        new GArray { "strength", "Acceleration (m/s²)", 1.0, new Settings { ["min"] = -100.0, ["max"] = 100.0 } },
        new GArray { "falloff", "Falloff", 1.0, new Settings { ["min"] = 0.0, ["max"] = 16.0 } },
        new GArray { "vortex_height", "Vortex height (0 = spherical)", 0.0, new Settings { ["min"] = 0.0, ["max"] = 20000.0 } },
        new GArray { "vortex_axial_ratio", "Vortex axial flow", 0.0, new Settings { ["min"] = -4.0, ["max"] = 4.0 } },
        new GArray { "vortex_radial_ratio", "Vortex radial flow", 0.0, new Settings { ["min"] = -4.0, ["max"] = 4.0 } },
        new GArray
        {
            "source_actor",
            "Follow actor",
            "",
            new Settings { ["fog_actor_link"] = true, ["no_keyframes"] = true, ["refresh_inspector"] = true }
        },
        new GArray { "source_bone", "Bone (optional)", "", new Settings { ["no_keyframes"] = true } }
    };

    public static void extend_actor(ActorDefinition d) => Operations.extend_actor(d);

    public static ActorObjectDefinition emitter_definition() => (ActorObjectDefinition)Operations.emitter_definition();

    public static ActorObjectDefinition velocity_definition() => (ActorObjectDefinition)Operations.velocity_definition();

    public static void add_rows(ActorObjectDefinition d, GArray rows) => Operations.add_rows(d, rows);

    public static int resolution(Settings values) => Operations.resolution(values);

    public static bool physical_path(string[] path) => Operations.physical_path(path);

    public static Variant content(Variant value, int depth) => Operations.content(value, depth);
    public static Variant content(Variant value) => content(value, 0);

    public static Godot.Collections.Array<string> dependencies(ActorData actor) => new Godot.Collections.Array<string>(Operations.dependencies(actor));

    public static void remap_actor(ActorData actor, Settings ids, bool clear_external) => Operations.remap_actor(actor, ids, clear_external);
    public static void remap_actor(ActorData actor, Settings ids) => remap_actor(actor, ids, false);
}
