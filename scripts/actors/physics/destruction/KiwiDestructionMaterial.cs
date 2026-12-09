using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiDestructionMaterial : RefCounted
{
    private static readonly DestructionMaterialOperations Operations = new();

    internal static readonly GArray Names = new GArray { "Glass", "Steel", "Aluminum", "Wood", "Stone", "Concrete", "Plastic", "Ceramic", "Rubber" };

    internal static readonly GArray Visual = new GArray { "material_name", "material_id", "interior", "exterior", "vfx_family", "vfx_preset" };

    internal static readonly GArray FieldRows = new GArray
    {
        new GArray { "material_name", "Name", "Glass", new Settings() },
        new GArray { "material_id", "Material ID", "", new Settings { ["no_keyframes"] = true } },
        new GArray { "strength", "Strength (J reference energy)", 8.0, new Settings { ["min"] = .01, ["max"] = 1000.0 } },
        new GArray { "toughness", "Toughness (J)", 3.0, new Settings { ["min"] = .01, ["max"] = 1000.0 } },
        new GArray { "bendability", "Bendability", .03, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "hardness", "Indentation resistance (J)", 12.0, new Settings { ["min"] = .01, ["max"] = 1000.0 } },
        new GArray { "brittleness", "Brittleness", .98, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "density", "Density (kg/m³)", 2500.0, new Settings { ["min"] = 1.0, ["max"] = 30000.0 } },
        new GArray { "debris_friction", "Debris friction", .35, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "debris_restitution", "Debris restitution", .45, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "grain_direction", "Preferred direction (local)", Vector3.Up, new Settings() },
        new GArray { "anisotropy", "Directional weakness", 0.0, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "branching", "Fracture branching", .9, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "irregularity", "Split-plane irregularity", .1, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "fragment_size", "Fragment size bias", .4, new Settings { ["min"] = .1, ["max"] = 2.0 } },
        new GArray { "accumulation", "Local damage accumulation", .7, new Settings { ["min"] = 0.0, ["max"] = 2.0 } },
        new GArray { "fatigue", "Fatigue resistance", .4, new Settings { ["min"] = .01, ["max"] = 5.0 } },
        new GArray { "rate_sensitivity", "Strain-rate sensitivity", .0, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "seed", "Fracture seed", 31, new Settings { ["no_keyframes"] = true } },
        new GArray { "advanced", "Explicit yield / failure energies", false, new Settings { ["refresh_inspector"] = true } },
        new GArray { "yield_energy", "Yield energy (J)", 3.0, new Settings { ["min"] = .01, ["max"] = 10000.0 } },
        new GArray { "fracture_energy", "Fracture energy (J)", 14.0, new Settings { ["min"] = .01, ["max"] = 10000.0 } },
        new GArray { "stiffness", "Elastic stiffness", 1.0, new Settings { ["min"] = .01, ["max"] = 20.0 } },
        new GArray { "tensile", "Tensile resistance multiplier", 1.0, new Settings { ["min"] = .01, ["max"] = 10.0 } },
        new GArray { "compressive", "Compressive resistance multiplier", 1.0, new Settings { ["min"] = .01, ["max"] = 10.0 } },
        new GArray { "shear", "Shear resistance multiplier", 1.0, new Settings { ["min"] = .01, ["max"] = 10.0 } },
        new GArray { "plastic_limit", "Plastic deformation limit (m)", .3, new Settings { ["min"] = .001, ["max"] = 5.0 } }
    };
    public static string item_name(int index) => Names[index].AsString();

    public static ActorObjectDefinition definition() => (ActorObjectDefinition)Operations.definition();

    public static ActorObjectData preset(int index) => (ActorObjectData)Operations.preset(index);

    public static ActorObjectData? resolve(Settings values, Vector3 point) => (ActorObjectData?)Operations.resolve(values, point);
    public static ActorObjectData? resolve(Settings values) => resolve(values, Vector3.Zero);

    public static ActorObjectDefinition region_definition() => (ActorObjectDefinition)Operations.region_definition();

    public static Variant physical(Variant value) => Operations.physical(value);

    public static Settings response(ActorObjectData material, Settings event_data, Settings cell, double thickness) => Operations.response(material, event_data, cell, thickness);
}
