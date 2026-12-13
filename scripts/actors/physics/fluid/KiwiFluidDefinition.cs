using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiFluidDefinition : RefCounted
{
    private static readonly FluidDefinitionOperations Operations = new();

    internal static readonly GArray PropertyRows = new GArray
    {
        new GArray { "position", "Position", Vector3.Zero, "Transform" },
        new GArray { "rotation", "Rotation", Vector3.Zero, "Transform" },
        new GArray { "scale", "Scale", Vector3.One, "Transform" },
        new GArray
        {
            "physics",
            "Physics",
            new Settings { ["enabled"] = true, ["type"] = 6, ["damping"] = .02 },
            "Fluid",
            new Settings { ["inspector_hidden"] = true }
        },
        new GArray
        {
            "fluid_preset",
            "Material preset",
            0,
            "Fluid",
            new Settings { ["choices"] = new GArray { "Water", "Oil", "Honey / Syrup", "Slime", "Lava" }, ["refresh_inspector"] = true }
        },
        new GArray
        {
            "fluid_density",
            "Density (kg/mÂ³)",
            1000.0,
            "Fluid",
            new Settings { ["min"] = 1.0, ["max"] = 20000.0, ["step"] = 1.0 }
        },
        new GArray { "fluid_viscosity", "Viscosity", .15, "Fluid", new Settings { ["min"] = 0.0, ["max"] = 150.0, ["step"] = .1 } },
        new GArray { "fluid_cohesion", "Cohesion", .8, "Fluid", new Settings { ["min"] = 0.0, ["max"] = 15.0 } },
        new GArray { "fluid_tension", "Surface tension", .4, "Fluid", new Settings { ["min"] = 0.0, ["max"] = 8.0 } },
        new GArray { "fluid_vorticity", "Vortex strength", 0.0, "Fluid", new Settings { ["min"] = 0.0, ["max"] = 8.0, ["step"] = .05 } },
        new GArray
        {
            "fluid_quality",
            "Quality",
            1,
            "Quality",
            new Settings { ["choices"] = new GArray { "Fast", "Balanced", "Detailed" }, ["refresh_inspector"] = true }
        },
        new GArray
        {
            "fluid_spacing",
            "Base particle spacing (m)",
            .22,
            "Quality",
            new Settings { ["min"] = .025, ["max"] = 2.0, ["step"] = .01 }
        },
        new GArray
        {
            "fluid_budget",
            "Maximum particles",
            1024,
            "Quality",
            new Settings { ["min"] = 16, ["max"] = 4096, ["step"] = 1 }
        },
        new GArray
        {
            "fluid_iterations",
            "Base pressure iterations",
            3,
            "Quality",
            new Settings { ["min"] = 1, ["max"] = 8, ["step"] = 1 }
        },
        new GArray { "fluid_substeps", "Minimum substeps", 1, "Quality", new Settings { ["min"] = 1, ["max"] = 4, ["step"] = 1 } },
        new GArray
        {
            "fluid_compliance",
            "Pressure compliance",
            .02,
            "Quality",
            new Settings { ["min"] = .0001, ["max"] = 1.0, ["step"] = .001 }
        },
        new GArray { "fluid_max_speed", "Maximum speed (m/s)", 20.0, "Quality", new Settings { ["min"] = .1, ["max"] = 100.0 } },
        new GArray
        {
            "fluid_source_mode",
            "Source",
            0,
            "Source",
            new Settings { ["choices"] = new GArray { "Finite volume", "Emitter", "Volume + emitter" }, ["refresh_inspector"] = true }
        },
        new GArray
        {
            "fluid_shape",
            "Volume shape",
            0,
            "Source",
            new Settings { ["choices"] = new GArray { "Box", "Sphere / ellipsoid", "Cylinder", "Closed mesh actor" }, ["refresh_inspector"] = true }
        },
        new GArray { "fluid_dimensions", "Dimensions (m)", new Vector3(1f, 1.2f, 1f), "Source" },
        new GArray
        {
            "fluid_mesh_actor",
            "Closed mesh actor",
            "",
            "Source",
            new Settings { ["actor_reference"] = true, ["visible_when"] = new Settings { ["property"] = "fluid_shape", ["values"] = new GArray { 3 } } }
        },
        new GArray
        {
            "fluid_emit_shape",
            "Nozzle shape",
            0,
            "Source",
            new Settings { ["choices"] = new GArray { "Disk", "Box", "Sphere", "Mesh surface", "Closed mesh volume" }, ["refresh_inspector"] = true, ["visible_when"] = new Settings { ["property"] = "fluid_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "fluid_emission_mesh", "Emission mesh actor", "", "Source",
            new Settings { ["actor_reference"] = true, ["visible_when"] = new Settings { ["property"] = "fluid_emit_shape", ["values"] = new GArray { 3, 4 } } }
        },
        new GArray
        {
            "fluid_mesh_normals", "Emit along surface normals", true, "Source",
            new Settings { ["visible_when"] = new Settings { ["property"] = "fluid_emit_shape", ["values"] = new GArray { 3 } } }
        },
        new GArray
        {
            "fluid_emission_mask", "Emission mask image", "", "Source",
            new Settings { ["file_picker"] = true,
                ["extensions"] = new GArray { "png", "jpg", "jpeg", "webp" },
                ["visible_when"] = new Settings { ["property"] = "fluid_emit_shape", ["values"] = new GArray { 3 } } }
        },
        new GArray
        {
            "fluid_emission_threshold", "Emission mask threshold", .5, "Source",
            new Settings { ["min"] = .01, ["max"] = 1.0, ["step"] = .01,
                ["visible_when"] = new Settings { ["property"] = "fluid_emit_shape", ["values"] = new GArray { 3 } } }
        },
        new GArray
        {
            "fluid_emission_region", "Limit to mesh region", false, "Source",
            new Settings { ["refresh_inspector"] = true,
                ["visible_when"] = new Settings { ["property"] = "fluid_emit_shape", ["values"] = new GArray { 3 } } }
        },
        new GArray
        {
            "fluid_region_center", "Region center (mesh local)", Vector3.Zero, "Source",
            new Settings { ["visible_when"] = new Settings { ["property"] = "fluid_emission_region", ["values"] = new GArray { true } } }
        },
        new GArray
        {
            "fluid_region_size", "Region size (m)", Vector3.One, "Source",
            new Settings { ["visible_when"] = new Settings { ["property"] = "fluid_emission_region", ["values"] = new GArray { true } } }
        },
        new GArray
        {
            "fluid_emit_rate",
            "Particles / source second",
            40.0,
            "Source",
            new Settings { ["min"] = 0.0, ["max"] = 2000.0, ["visible_when"] = new Settings { ["property"] = "fluid_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "fluid_weather_emission",
            "Weather-driven emission",
            0,
            "Source",
            new Settings { ["choices"] = new GArray { "Independent", "Rain" }, ["visible_when"] = new Settings { ["property"] = "fluid_source_mode", ["values"] = new GArray { 1, 2 } },
                ["tooltip"] = "Multiplies the authored emission rate by the local scene weather and shelter coverage. Independent preserves the original source." }
        },
        new GArray
        {
            "fluid_emit_start",
            "Emission start (s)",
            0.0,
            "Source",
            new Settings { ["min"] = 0.0, ["max"] = 86400.0, ["visible_when"] = new Settings { ["property"] = "fluid_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "fluid_emit_end",
            "Emission end (-1 = ongoing)",
            -1.0,
            "Source",
            new Settings { ["min"] = -1.0, ["max"] = 86400.0, ["visible_when"] = new Settings { ["property"] = "fluid_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "fluid_supply",
            "Total emitted particles (0 = unlimited)",
            0,
            "Source",
            new Settings { ["min"] = 0, ["max"] = 1000000, ["step"] = 1, ["visible_when"] = new Settings { ["property"] = "fluid_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "fluid_emit_radius",
            "Nozzle radius (m)",
            .12,
            "Source",
            new Settings { ["min"] = .01, ["max"] = 5.0, ["visible_when"] = new Settings { ["property"] = "fluid_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "fluid_emit_direction",
            "Nozzle direction",
            Vector3.Down,
            "Source",
            new Settings { ["visible_when"] = new Settings { ["property"] = "fluid_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "fluid_emit_speed",
            "Nozzle speed (m/s)",
            1.0,
            "Source",
            new Settings { ["min"] = 0.0, ["max"] = 100.0, ["visible_when"] = new Settings { ["property"] = "fluid_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "fluid_spread",
            "Nozzle spread",
            .08,
            "Source",
            new Settings { ["min"] = 0.0, ["max"] = 1.0, ["visible_when"] = new Settings { ["property"] = "fluid_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray { "fluid_characters", "Animated bone collision proxies", true, "Interactions" },
        new GArray { "fluid_deformables", "Soft / cloth point proxies", false, "Interactions" },
        new GArray { "fluid_body_reaction", "Push dynamic rigid bodies", false, "Interactions" },
        new GArray { "fluid_flow_drag", "Flow drag on rigid bodies", 0.0, "Interactions", new Settings { ["min"] = 0.0, ["max"] = 4.0, ["step"] = .01 } },
        new GArray { "fluid_buoyancy", "Pressure buoyancy", 0.0, "Interactions", new Settings { ["min"] = 0.0, ["max"] = 2.0, ["step"] = .01 } },
        new GArray { "fluid_primitive_surfaces", "Sample curved collision shapes", false, "Interactions",
            new Settings { ["tooltip"] = "Use sphere, capsule and cylinder surfaces for flow drag and pressure buoyancy." } },
        new GArray { "fluid_mesh_surfaces", "Sample rigid mesh surfaces", false, "Interactions",
            new Settings { ["tooltip"] = "Approximate flow drag and pressure on the captured mesh surface. Dense or unavailable meshes fall back to the collider approximation and show a simulation warning." } },
        new GArray { "fluid_deformable_reaction", "Push soft bodies, cloth and ropes", false, "Interactions" },
        new GArray { "fluid_absorb_actor", "Absorbing collider", "", "Interactions", new Settings { ["actor_reference"] = true, ["tooltip"] = "Remove whole liquid particles contacting this collider. Enable deformable proxies for cloth or soft bodies." } },
        new GArray { "fluid_absorption_rate", "Absorption (kg/s)", 0.0, "Interactions", new Settings { ["min"] = 0.0, ["max"] = 10000.0, ["step"] = .1 } },
        new GArray { "fluid_absorption_capacity", "Absorption capacity (kg)", 100.0, "Interactions", new Settings { ["min"] = 0.0, ["max"] = 1000000.0, ["step"] = 1.0, ["tooltip"] = "Maximum mass stored by the liquid actor; zero disables absorption." } },
        new GArray
        {
            "fluid_boundary_friction",
            "Boundary friction",
            .08,
            "Interactions",
            new Settings { ["min"] = 0.0, ["max"] = 1.0 }
        },
        new GArray { "fluid_restitution", "Boundary bounce", .02, "Interactions", new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "fluid_material", "Custom material", default(Variant), "Appearance", new Settings(), "material" },
        new GArray { "fluid_color", "Color", new Color(.12f, .46f, .8f, 1f), "Appearance" },
        new GArray { "fluid_opacity", "Opacity", .96, "Appearance", new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "fluid_roughness", "Roughness", .16, "Appearance", new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "fluid_metallic", "Metallic", 0.0, "Appearance", new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "fluid_specular", "Specular", .7, "Appearance", new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "fluid_emission", "Glow", 0.0, "Appearance", new Settings { ["min"] = 0.0, ["max"] = 8.0 } },
        new GArray { "fluid_texture", "Color / pattern image", default(Variant), "Texture", new Settings(), "image" },
        new GArray { "fluid_normal", "Normal detail image", default(Variant), "Texture", new Settings(), "image" },
        new GArray { "fluid_opacity_texture", "Opacity / mask image", default(Variant), "Texture", new Settings(), "image" },
        new GArray { "fluid_opacity_channel", "Opacity mask channel", 0, "Texture",
            new Settings { ["choices"] = new GArray { "Luminance × alpha", "Alpha" } } },
        new GArray { "fluid_opacity_invert", "Invert opacity mask", false, "Texture" },
        new GArray { "fluid_opacity_blend", "Opacity mask strength", 1.0, "Texture", new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "fluid_texture_coordinates", "Texture coordinates", 0, "Texture",
            new Settings { ["choices"] = new GArray { "World triplanar", "Actor-relative triplanar", "World planar (XZ)", "Actor-relative planar (XZ)", "Follow particles (approximate)" },
                ["tooltip"] = "Actor-relative mapping follows the actor. Particle-following mapping uses stored birth positions and is approximate when liquid mixes; older bakes may need recalculation." } },
        new GArray { "fluid_texture_scale", "Texture scale", 1.0, "Texture", new Settings { ["min"] = .01, ["max"] = 100.0 } },
        new GArray { "fluid_texture_offset", "Texture offset", Vector3.Zero, "Texture" },
        new GArray { "fluid_texture_rotation", "Texture rotation (degrees)", 0.0, "Texture" },
        new GArray { "fluid_texture_flow", "Texture flow (m/s)", new Vector3(.03f, -.05f, .02f), "Texture" },
        new GArray { "fluid_texture_blend", "Texture blend", 1.0, "Texture", new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "fluid_normal_strength", "Normal strength", .25, "Texture", new Settings { ["min"] = 0.0, ["max"] = 2.0 } },
        new GArray { "fluid_surface_scale", "Surface cell scale", 1.0, "Surface", new Settings { ["min"] = .6, ["max"] = 1.6 } },
        new GArray { "fluid_surface_level", "Surface level", .65, "Surface", new Settings { ["min"] = .2, ["max"] = 1.3 } },
        new GArray { "fluid_foam", "Foam amount", .45, "Surface", new Settings { ["min"] = 0.0, ["max"] = 2.0 } },
        new GArray { "fluid_foam_color", "Foam color", new Color(.94f, .98f, 1f), "Surface" },
        new GArray { "fluid_foam_duration", "Foam duration (s)", 1.2, "Surface", new Settings { ["min"] = .05, ["max"] = 10.0 } },
        new GArray { "fluid_foam_size", "Foam detail size (m)", 0.0, "Surface", new Settings { ["min"] = 0.0, ["max"] = 2.0, ["step"] = .005 } },
        new GArray { "fluid_bubble_amount", "Surface bubbles", 0.0, "Surface", new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "fluid_splash_detail", "Splash droplets", 0.0, "Surface", new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray
        {
            "fluid_temperature",
            "Temperature (Â°C)",
            20.0,
            "Fluid",
            new Settings { ["min"] = -100.0, ["max"] = 2000.0, ["visible_when"] = new Settings { ["property"] = "fluid_preset", ["values"] = new GArray { 4 } } }
        }
    };

    public static ActorDefinition create() => (ActorDefinition)Operations.create(PropertyRows);

    public static void add(ActorDefinition definition, string key, string title, Variant value, string group) =>
        add(definition, key, title, value, group, new Settings(), new StringName(""));
    public static void add(ActorDefinition definition, string key, string title, Variant value, string group, Settings hints) =>
        add(definition, key, title, value, group, hints, new StringName(""));
    public static void add(ActorDefinition definition, string key, string title, Variant value, string group, Settings hints, StringName object_type) =>
        Operations.add(definition, key, title, value, group, hints, object_type);
}
