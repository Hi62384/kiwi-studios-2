using Godot;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class NaturalMaterialEngine : RefCounted
{
    public static Godot.Collections.Array<Settings> definitions()
    {
        using var operations = new NaturalMaterialEngineOperations();
        var result = new Godot.Collections.Array<Settings>();
        foreach (var value in operations.definitions()) result.Add(value.AsGodotDictionary());
        return result;
    }

    public static Settings defaults(string id)
    {
        using var operations = new NaturalMaterialEngineOperations();
        return operations.defaults(id);
    }

    public static Settings defaults() => defaults("wood/oak");

    public static Settings normalize(Settings settings)
    {
        using var operations = new NaturalMaterialEngineOperations();
        return operations.normalize(settings);
    }

    public static KiwiTextureMaterial material_from_settings(Settings settings)
    {
        using var operations = new NaturalMaterialEngineOperations();
        return (KiwiTextureMaterial)operations.material_from_settings(settings);
    }

    public static Settings settings_from_material(KiwiTextureMaterial value)
    {
        using var operations = new NaturalMaterialEngineOperations();
        return operations.settings_from_material(value);
    }

    public static ShaderMaterial canvas_material(KiwiTextureMaterial value, Vector2 extent, Transform2D frame, bool straight_output)
    {
        using var operations = new NaturalMaterialEngineOperations();
        return operations.canvas_material(value, extent, frame, straight_output);
    }

    public static ShaderMaterial canvas_material(KiwiTextureMaterial value, Vector2 extent) => canvas_material(value, extent, Transform2D.Identity, false);

    public static ShaderMaterial canvas_material(KiwiTextureMaterial value, Vector2 extent, Transform2D frame) => canvas_material(value, extent, frame, false);

    public static ShaderMaterial create_spatial_material(Settings settings)
    {
        using var operations = new NaturalMaterialEngineOperations();
        return operations.create_spatial_material(settings);
    }

    public static ShaderMaterial spatial_material(KiwiTextureMaterial value)
    {
        using var operations = new NaturalMaterialEngineOperations();
        return operations.spatial_material(value);
    }

    public static void configure_spatial(ShaderMaterial material, Settings settings)
    {
        using var operations = new NaturalMaterialEngineOperations();
        operations.configure_spatial(material, settings);
    }

    public static string _spatial_source(KiwiTextureMaterial value)
    {
        using var operations = new NaturalMaterialEngineOperations();
        return operations.spatial_source(value);
    }

    public static void clear_cache()
    {
        using var operations = new NaturalMaterialEngineOperations();
        operations.clear_cache();
    }


    public static Variant render_maps(Node host, KiwiTextureMaterial value, Vector2I size, GArray outputs) =>
        GodotAsyncResult.StartVariant(RenderMaps(host, value, size, outputs));

    public static Variant render_maps(Node host, KiwiTextureMaterial value, Vector2I size) =>
        render_maps(host, value, size, new GArray { "albedo" });

    public static Variant render_maps(Node host, KiwiTextureMaterial value) =>
        render_maps(host, value, new Vector2I(256, 256));

    private static async Task<Variant> RenderMaps(Node host, KiwiTextureMaterial value, Vector2I size, GArray outputs)
    {
        var result = new Settings();
        if (DisplayServer.GetName() == "headless" || !host.IsInsideTree())
            return result;

        using var operations = new NaturalMaterialEngineOperations();
        var request = operations.map_request(value, size);
        var server = Engine.GetSingleton("RenderingServer");
        foreach (var output in outputs)
        {
            var state = operations.prepare_map(host, value, request, output.AsString());
            if (state.Count == 0) continue;
            if (state.TryGetValue("image", out var alreadyRendered))
            {
                result[output] = alreadyRendered;
                continue;
            }

            var viewport = state["viewport"].As<SubViewport>();
            for (int frame = 0; frame < 3; frame++)
            {
                await host.ToSignal(server, RenderingServer.SignalName.FramePostDraw);
                if (!IsInstanceValid(viewport) || viewport.IsQueuedForDeletion()) return result;
                if (!IsInstanceValid(host) || !host.IsInsideTree() || host.IsQueuedForDeletion())
                {
                    viewport.QueueFree();
                    return result;
                }
            }
            var image = operations.complete_map(state);
            if (image != null) result[output] = image;
        }
        return result;
    }
}
