using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class BuildingFoundation : RefCounted
{
    private static readonly BuildingFoundationOperations Operations = new();

    public static string set_modifier(KiwiEnvironmentSession session, string id, string terrain_id, double feather, bool remove) => Operations.set_modifier(session, id, terrain_id, feather, remove);
    public static string set_modifier(KiwiEnvironmentSession session, string id, string terrain_id) => set_modifier(session, id, terrain_id, 1.0, false);
    public static string set_modifier(KiwiEnvironmentSession session, string id, string terrain_id, double feather) => set_modifier(session, id, terrain_id, feather, false);

    public static void remove_for_owners(KiwiEnvironmentSession session, Settings removed) => Operations.remove_for_owners(session, removed);

    public static void refresh_links(KiwiEnvironmentSession session) => Operations.refresh_links(session);
}
