using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiFluidSettings : RefCounted
{
    private static readonly FluidSettingsOperations Operations = new();

    internal static readonly string[] Appearance = { "fluid_material","fluid_color","fluid_opacity","fluid_roughness","fluid_metallic","fluid_specular","fluid_emission","fluid_texture","fluid_normal","fluid_opacity_texture","fluid_opacity_channel","fluid_opacity_invert","fluid_opacity_blend","fluid_texture_coordinates","fluid_texture_scale","fluid_texture_offset","fluid_texture_rotation","fluid_texture_flow","fluid_texture_blend","fluid_normal_strength","fluid_surface_scale","fluid_surface_level","fluid_foam","fluid_foam_color","fluid_foam_duration","fluid_foam_size","fluid_bubble_amount","fluid_splash_detail" };
    internal static readonly GArray Presets = new GArray
    {
        new Settings { ["fluid_density"] = 1000.0, ["fluid_viscosity"] = .15, ["fluid_cohesion"] = .8, ["fluid_tension"] = .4, ["fluid_boundary_friction"] = .08, ["fluid_color"] = new Color(.12f, .46f, .8f), ["fluid_roughness"] = .16, ["fluid_foam"] = .45, ["fluid_emission"] = 0.0, ["fluid_opacity"] = .96 },
        new Settings { ["fluid_density"] = 870.0, ["fluid_viscosity"] = 6.0, ["fluid_cohesion"] = 1.5, ["fluid_tension"] = .7, ["fluid_boundary_friction"] = .2, ["fluid_color"] = new Color(.16f, .11f, .025f), ["fluid_roughness"] = .2, ["fluid_foam"] = .03, ["fluid_emission"] = 0.0, ["fluid_opacity"] = .99 },
        new Settings { ["fluid_density"] = 1420.0, ["fluid_viscosity"] = 60.0, ["fluid_cohesion"] = 4.0, ["fluid_tension"] = 1.5, ["fluid_boundary_friction"] = .5, ["fluid_color"] = new Color(.85f, .33f, .025f), ["fluid_roughness"] = .21, ["fluid_foam"] = 0.0, ["fluid_emission"] = 0.0, ["fluid_opacity"] = .99 },
        new Settings { ["fluid_density"] = 1100.0, ["fluid_viscosity"] = 35.0, ["fluid_cohesion"] = 7.0, ["fluid_tension"] = 2.5, ["fluid_boundary_friction"] = .35, ["fluid_color"] = new Color(.25f, .8f, .12f), ["fluid_roughness"] = .3, ["fluid_foam"] = .1, ["fluid_emission"] = 0.0, ["fluid_opacity"] = .97 },
        new Settings { ["fluid_density"] = 2700.0, ["fluid_viscosity"] = 90.0, ["fluid_cohesion"] = 5.0, ["fluid_tension"] = 1.8, ["fluid_boundary_friction"] = .6, ["fluid_color"] = new Color(1f, .15f, .015f), ["fluid_roughness"] = .6, ["fluid_foam"] = 0.0, ["fluid_emission"] = 2.0, ["fluid_temperature"] = 1100.0, ["fluid_opacity"] = 1.0 }
    };

    public static Settings preset_values(int index) =>
        Presets[System.Math.Clamp(index, 0, Presets.Count - 1)].AsGodotDictionary().Duplicate(true);

    public static Settings effective(Settings values) => Operations.effective(values);
    public static void preset(RefCounted model, ActorData actor, int index) => Operations.preset(model, actor, index);
    public static void assign(RefCounted model, ActorData actor, Settings values) => Operations.assign(model, actor, values);
}
