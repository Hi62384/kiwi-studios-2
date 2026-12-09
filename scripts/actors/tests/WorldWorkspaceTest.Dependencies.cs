using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;

public partial class WorldWorkspaceTest
{
    private async Task LiveDependencies()
    {
        var world = KiwiWorldSession.add(Session, Vector3.Zero, true)!;
        string id = world.id;
        var authored = (WorldSource)KiwiWorldSettlement.create(Source(world), Vector3.Zero);
        var settlement = authored.settlements[0];
        settlement["radius"] = 16.0;
        settlement["blocks"] = 1;
        settlement["height_max"] = 1;
        var input = KiwiWorldSession.add_road(authored, new Vector3(-25, 0.03f, -40), new Vector3(25, 0.03f, -40));
        var result = (await WorldEdit.Request(Session, id, input, "Create terrain-following town")).AsGodotDictionary();
        string terrainId = Source(id).terrain_id;
        var building = Session.document.components.FirstOrDefault(item => item.parameters.ContainsKey("architecture_source"));
        Check(Good(result) && building != null, "The workspace creates a native town, terrain and road");
        if (building == null) return;
        string buildingId = building.id;
        double Height() => Session.document.component(buildingId)!.transform.Origin.Y;
        bool Pending() => WorldEdit.Pending.ContainsKey(unchecked((long)Session.GetInstanceId()));
        async Task<bool> Refresh(Func<bool> ready)
        {
            KiwiWorldDependencies.state(_workspace)["time"] = -1000.0;
            ulong end = Time.GetTicksMsec() + 15000;
            do
            {
                await Frame();
                if (!Pending() && _workspace._generation_jobs.Count == 0 && ready()) return true;
            } while (Time.GetTicksMsec() < end);
            return false;
        }
        async Task WaitHistory()
        {
            ulong end = Time.GetTicksMsec() + 450;
            while (Time.GetTicksMsec() < end) await Frame();
        }
        bool Ready() => Source(id).terrain_field is WorldTerrainField field && field.valid(Session);
        int undo = Session._undo.Count;
        double original = Height();
        Session.action("Raise ground", Callable.From(() =>
        {
            var terrain = Terrain(terrainId);
            terrain.base_height = 1;
            terrain.prepare();
            Session.document.component(terrainId)!.mesh = terrain.editable_mesh();
        }));
        bool refreshed = await Refresh(Ready);
        double shifted = Height();
        Check(refreshed && Math.Abs(shifted - original - 1) < 0.01, "Terrain height automatically updates native building elevation");
        Check(Session._undo.Count == undo + 1, "Dependency updates merge into the originating terrain action");
        Check(Math.Abs(Source(id).roads[0]["points"].AsVector3Array()[0].Y - 1.03) < 0.01, "The same update raises authored road controls");
        Session.undo();
        await WaitHistory();
        Check(Math.Abs(Terrain(terrainId).base_height) < 0.01 && Math.Abs(Height() - original) < 0.01 && Session._undo.Count == undo,
            "Undo restores terrain and its dependent world without reapplying the edit");
        Session.redo();
        await WaitHistory();
        Check(Math.Abs(Terrain(terrainId).base_height - 1) < 0.01 && Math.Abs(Height() - shifted) < 0.01, "Redo restores the combined state");

        undo = Session._undo.Count;
        double before = Terrain(terrainId).height(64, 64);
        Session.begin_terrain(terrainId);
        Session.sculpt(Vector2.Zero, 50, 0.3, 0.4, 0);
        Session.finish_terrain();
        refreshed = await Refresh(Ready);
        double sculpted = Height();
        Check(refreshed && sculpted > shifted + 0.1 && Session._undo.Count == undo + 1 &&
            Session._undo[^1]["custom"].AsBool(), "A sparse sculpt retains one custom action for terrain and world geometry");
        Session.undo();
        await WaitHistory();
        Check(Math.Abs(Terrain(terrainId).height(64, 64) - before) < 0.001 && Math.Abs(Height() - shifted) < 0.01,
            "Sculpt undo restores samples and building elevation");
        Session.redo();
        await WaitHistory();
        Check(Math.Abs(Height() - sculpted) < 0.01, "Sculpt redo restores the dependent pose");

        undo = Session._undo.Count;
        var house = BuildingSession.add(Session, new Vector3(70, 1, 50))!;
        bool Reserved() => Source(id).occupied.Any(area => area["owner"].AsString() == house.id);
        refreshed = await Refresh(Reserved);
        Check(refreshed && Reserved() && Session._undo.Count == undo + 1, "Independent building creation reserves its footprint in the same action");
        Session.undo();
        await WaitHistory();
        Check(Session.document.component(house.id) == null && Source(id).occupied.Count == 0, "Undo removes the building and its placement mask");
        await WorldEdit.Flush(Session);
    }
}
