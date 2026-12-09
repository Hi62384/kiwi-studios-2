using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class ActorRegistry : RefCounted
{
    public Settings _definitions { get; set; } = new();
    public Settings _object_definitions { get; set; } = new();
    private readonly ActorDefinitionOperations _operations = new();
    public bool register(ActorDefinition? definition) => _operations.register(this, definition);
    public ActorDefinition? get_definition(StringName type_id) =>
        _definitions.TryGetValue(type_id, out var definition) ? definition.As<ActorDefinition>() : null;
    public Godot.Collections.Array<ActorDefinition> get_definitions()
    {
        var result = new Godot.Collections.Array<ActorDefinition>();
        foreach (var value in _definitions.Values) result.Add(value.As<ActorDefinition>());
        return result;
    }
    public bool register_object(ActorObjectDefinition? definition) => _operations.register_object(this, definition);
    public ActorObjectDefinition? get_object_definition(StringName type_id) =>
        _object_definitions.TryGetValue(type_id, out var definition) ? definition.As<ActorObjectDefinition>() : null;
    public Godot.Collections.Array<ActorObjectDefinition> object_definitions_for(StringName base_type)
    {
        var result = new Godot.Collections.Array<ActorObjectDefinition>();
        foreach (var value in _operations.object_definitions_for(this, base_type)) result.Add((ActorObjectDefinition)value.As<Resource>());
        return result;
    }
    public bool object_type_matches(StringName type_id, StringName base_type) =>
        type_id == base_type || get_object_definition(type_id) is { } definition && definition.base_type == base_type;
}
