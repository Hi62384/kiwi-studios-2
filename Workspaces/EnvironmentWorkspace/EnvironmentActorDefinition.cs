using Godot;

public partial class EnvironmentActorDefinition : RefCounted
{
    private static readonly EnvironmentActorDefinitionOperations Operations = new();

    public static ActorDefinition create(ActorDefinition basis) => (ActorDefinition)Operations.create(basis);
}
