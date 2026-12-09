using System.Linq;
using System.Threading.Tasks;
using Godot;

public partial class WorldWorkspaceTest
{
    private async Task SettlementWorkspace()
    {
        using var starter = new KiwiEnvironmentDocument();
        string terrainId = starter.add_terrain().id;
        _workspace.open_source(starter);
        await Settle();
        var createWorld = Button<Button>("Button", button => button.Text == "◎ World");
        Check(createWorld != null, "World creation is available from the environment toolbar");
        if (createWorld == null) return;
        createWorld.EmitSignal(BaseButton.SignalName.Pressed);
        var world = Session.primary()!;
        string id = world.id;
        string owned = Source(world).owned_terrain_id;
        Check(owned.Length > 0, "Toolbar world creation adds a native ground reference");
        Check(owned == terrainId && Terrain(owned).dimensions == new Vector2(256, 256), "World creation upgrades the existing terrain");
        await Settle();
        var createCity = Button<MenuButton>("MenuButton", menu => menu.Text == "＋ Settlement ▾");
        Check(createCity != null, "The active world exposes a settlement menu");
        if (createCity == null) return;
        createCity.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 2);
        await Settle();
        var source = Source(id);
        Check(source.settlements.Count == 1 && source.settlements[0]["profile"].AsString() == "City", "Choosing City creates a real editable settlement");
        long Section() => _workspace.GetMeta("world_section", 0).AsInt64();
        Check(Section() == 2, "Creating a city opens its settlement settings");
        bool VisibleLabel(string name) => _workspace.FindChildren("*", "Label", owned: false).OfType<Label>()
            .Any(label => label.Text == name && label.IsVisibleInTree() && !label.IsQueuedForDeletion());
        Check(!VisibleLabel("World width") && VisibleLabel("Radius"), "Only the active settlement controls appear");
        _workspace.canvas.frame(true);
        const string path = "user://world_city_workspace.res";
        try
        {
            Check(await Save(path) && Renderer.pending_assets.Count == 0 && Renderer.errors.Length == 0, "Workspace save waits for complete city geometry uploads");
            var original = Session;
            using var state = _workspace.capture_state();
            using var empty = new KiwiEnvironmentDocument();
            _workspace.open_source(empty);
            await Settle();
            _workspace.open_source(path);
            await Settle();
            Check(Section() == 2 && Source(id).settlements.Count == 1, "Reopen restores the settlement and its inspector mode");
            _workspace.open_source(original.environment()!, state);
            await Settle();
            Check(Session == original && Section() == 2, "Tab restoration preserves editor session and selected inspector section");
            var document = Session.environment()!;
            var expected = document.components.Where(item => item.mesh != null && document.component_kind(item.id) == "asset" &&
                document.visible_component(item)).ToArray();
            int rendered = expected.Sum(item => Renderer.nodes.TryGetValue(item.id, out Variant value) &&
                value.AsGodotObject() is Node node
                ? node.FindChildren("*", "MeshInstance3D", owned: false).OfType<MeshInstance3D>().Count(mesh => mesh.Mesh != null) : 0);
            Check(expected.Length > 100 && expected.Length == rendered, "Reopen uploads every authored city mesh");
            await Capture("world_city_workspace", _workspace.canvas.distance * 0.55);
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }
}
