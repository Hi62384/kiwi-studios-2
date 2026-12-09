using Godot;

[GlobalClass]
public partial class BasicActors : RefCounted
{
    public static ActorCatalog catalog() =>
        GD.Load<ActorCatalog>("res://scripts/actors/examples/basic_actor_catalog.tres");

    public static bool register_all(ActorRegistry registry)
    {
        using var definitions = new ActorDefinitionOperations();
        return definitions.register_basic_actors(registry);
    }
}
