using Godot;
using GArray = Godot.Collections.Array;

public partial class ActorDefinitionOperations
{
    public bool register_basic_actors(RefCounted registry)
    {
        if (registry.HasMeta("kiwi_basic_catalog_registered")) return false;
        using var catalog = ResourceLoader.Load<ActorCatalog>("res://scripts/actors/examples/basic_actor_catalog.tres",
            cacheMode: ResourceLoader.CacheMode.Ignore);
        if (catalog == null) return false;

        bool ok = true;
        foreach (var definition in catalog.object_definitions) ok &= register_object(registry, definition);
        foreach (var definition in catalog.definitions) ok &= register(registry, definition);
        ok &= register_object(registry, KiwiPowderMaterial.definition());
        ok &= register_object(registry, KiwiDestructionMaterial.definition());
        ok &= register_object(registry, KiwiDestructionMaterial.region_definition());
        ok &= register(registry, KiwiFluidDefinition.create());
        ok &= register(registry, KiwiPowderDefinition.create());
        if (get_definition(registry, "environment_asset") == null)
            ok &= get_definition(registry, "point_3d") is ActorDefinition basis &&
                register(registry, EnvironmentActorDefinition.create(basis));
        if (get_definition(registry, "point_3d") is ActorDefinition point)
        {
            var trigger = (ActorDefinition)point.Duplicate(true);
            trigger.type_id = "timeline_trigger";
            trigger.display_name = "Timeline Trigger";
            trigger.icon = GD.Load<Texture2D>("res://resources/Images/ActorIcons/TimelineTrigger.svg");
            trigger.category = "Effects";
            trigger.description = "A timeline event source. Keyframe Pulse on to send events to a particle graph.";
            var pulse = ActorProperty.create("trigger_pulse", "Pulse", false, true);
            pulse.options["group"] = "Trigger";
            trigger.properties.Add(pulse);
            ok &= register(registry, trigger);
        }

        using var structure = new StructureDefinitionOperations();
        using var debris = new DebrisDefinitionOperations();
        using var definitions = get_definitions(registry);
        foreach (var entry in definitions)
        {
            if (entry.As<ActorDefinition>() is not { } definition) continue;
            KiwiDestructionDefinition.extend_actor(definition);
            structure.extend_actor(definition);
            debris.extend_actor(definition);
            KiwiDestructionAuthoring.extend_actor(definition);
            KiwiGrowthActor.extend_actor(definition);
            FogActor.extend_actor(definition);
            FogMotionDefinition.extend_actor(definition);
            FogLighting.extend_actor(definition);
        }
        if (get_object_definition(registry, "environment") is ActorObjectDefinition environment)
            FogLighting.extend_environment(environment);
        ok &= register_object(registry, FogAppearance.definition());
        ok &= register_object(registry, FogField.definition());
        ok &= register_object(registry, FogMotionDefinition.emitter_definition());
        ok &= register_object(registry, FogMotionDefinition.velocity_definition());
        if (get_definition(registry, "global_fog") == null)
            ok &= get_definition(registry, "fog_volume") is ActorDefinition local &&
                register(registry, FogActor.global_definition(local));
        ok &= register_object(registry, debris.preset_definition());
        ok &= register_object(registry, KiwiDestructionAuthoring.definition());

        foreach (string type in new[] { "material", "shader_material", "natural_material" })
        {
            var definition = get_object_definition(registry, type);
            if (definition == null || find_property(definition, "damage_material") != null) continue;
            var property = _properties.create("damage_material", "Associated physical damage material", default, false);
            property.Set("object_type", new StringName("destruction_material"));
            using var options = property.Get("options").AsGodotDictionary();
            options["group"] = "Physical association";
            using GArray properties = definition.Get("properties").AsGodotArray();
            properties.Add(property);
        }

        registry.SetMeta("kiwi_basic_catalog_registered", true);
        return ok;
    }
}
