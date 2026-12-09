using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class ArchitectureAuthoringTest
{
    private static GArray TerrainLayers(KiwiEnvironmentTerrain terrain) =>
        ((KiwiTerrainGenerator?)terrain.generation)?.layers ?? new GArray();

    private static string FoundationOwner(KiwiEnvironmentTerrain terrain) =>
        TerrainLayers(terrain)[0].AsGodotDictionary()["foundation_owner"].AsString();

    private void Portability()
    {
        using var session = new KiwiEnvironmentSession();
        string terrain = session.add_terrain()!.id;
        string building = BuildingSession.add(session)!.id;
        BuildingFoundation.set_modifier(session, building, terrain);
        if (!session.selected.Contains(building)) session.selected.Add(building);
        if (!session.selected.Contains(terrain)) session.selected.Add(terrain);
        session.duplicate_selected(false);
        var model = session.document;
        var copies = session.selected.Select(id => model.component(id)!).ToArray();
        var copyRoot = copies.SingleOrDefault(component => BuildingSession.source(component) != null);
        var copyTerrain = copies.SingleOrDefault(component => session.environment()!.terrain(component.id) != null);
        Check(copyRoot != null && copyTerrain != null && Source(copyRoot).source_id == copyRoot.id, "Copy duplicates and remaps native building source identity");
        if (copyRoot == null || copyTerrain == null) return;
        Check(FoundationOwner((KiwiEnvironmentTerrain)session.environment()!.terrain(copyTerrain.id)!) == copyRoot.id &&
            FoundationOwner((KiwiEnvironmentTerrain)session.environment()!.terrain(terrain)!) == building, "Copied ground refers to the copied building and leaves the original intact");
        var descendants = model.components.Where(item => model.is_descendant(item.id, copyRoot.id)).ToArray();
        Check(descendants.Length > 0 && descendants.All(item =>
            item.parameters.GetValueOrDefault("architecture_owner").AsString() == copyRoot.id &&
            item.structural.GetValueOrDefault(new StringName("structure_connections")).AsGodotDictionary().Values.All(link =>
                model.is_descendant(link.AsGodotDictionary()["target"].AsString(), copyRoot.id))),
            "Copied procedural components and structural links stay within their new hierarchy");
        using var change = BuildingSource.copy(Source(copyRoot));
        change.roof_pitch = 47;
        Check(Valid(BuildingSession.update(session, copyRoot.id, change)) && Source(model.component(building)!).roof_pitch == 30,
            "A copy can regenerate independently");
        using var store = KiwiClipboardStore.open_store($"user://architecture_clipboard_{ActorData.new_id()}");
        string entry = store.save(session.environment()!, "Editable architecture");
        using var stored = ResourceLoader.Load<KiwiEnvironmentDocument>(store.entry_path(entry), cacheMode: ResourceLoader.CacheMode.Ignore);
        Check(entry.Length > 0 && stored != null && stored.validate().Length == 0, "Clipboard stores editable architecture and terrain");
        if (stored != null)
        {
            using var destination = new KiwiEnvironmentSession();
            string status = destination.insert_environment(stored, Vector3.Right * 20);
            var foundations = destination.document.components
                .Select(item => destination.environment()!.terrain(item.id))
                .OfType<KiwiEnvironmentTerrain>().SelectMany(TerrainLayers)
                .Select(layer => layer.AsGodotDictionary()).Where(layer => layer["type"].AsString() == "Foundation").ToArray();
            Check(status.Length == 0 && foundations.Length == 2 && foundations.All(layer =>
            {
                string owner = layer["foundation_owner"].AsString();
                return destination.document.component(owner) is { } root &&
                    BuildingSession.source(root) != null && model.component(owner) != root;
            }), "Clipboard insertion remaps all foundations to imported buildings");
        }
        store.close();
        using var single = new KiwiModelSession();
        var root = BuildingSession.add(single)!;
        string wallId = root.id + ":floor0:wall:wall0";
        single.select(wallId);
        single.duplicate_selected();
        string extra = single.selected[0];
        using var edit = BuildingSource.copy(Source(root));
        edit.roof_pitch = 42;
        BuildingSession.update(single, root.id, edit);
        var retained = single.document.component(extra);
        Check(retained != null && !retained.parameters.ContainsKey("architecture_key") && single.document.component(wallId) != null,
            "Duplicated wall detaches its procedural identity and survives regeneration");
    }

    private void ModuleAnchors()
    {
        using var source = new KiwiModelDocument();
        var basis = new KiwiModelComponent { id = "base", mesh = KiwiModelPrimitives.box(Vector3.One) };
        var child = new KiwiModelComponent
        {
            id = "child", parent_id = basis.id, mesh = KiwiModelPrimitives.box(Vector3.One * 0.2f),
            transform = new Transform3D(Basis.Identity, Vector3.Up),
            structural = new Settings { [new StringName("structure_connections")] = new Settings { ["parent"] = KiwiStructure.connection(basis.id) } }
        };
        source.components.Add(basis);
        source.components.Add(child);
        const string module = "user://furniture_module.res", target = "user://building_with_furniture.res";
        try
        {
            if (ResourceSaver.Save(source, module) != Error.Ok) throw new InvalidOperationException("Module fixture save failed.");
            using var session = new KiwiEnvironmentSession();
            var root = BuildingSession.add(session)!;
            root.transform = new Transform3D(Basis.FromEuler(new Vector3(0.1f, 0.7f, 0)).Scaled(new Vector3(1.5f, 1, 0.8f)), new Vector3(7, 2, -3));
            int before = session.document.components.Count;
            var placement = BuildingModules.insert(session, root.id, module, new Transform3D(new Basis(Vector3.Up, 0.3f), new Vector3(2, 0, 1)));
            bool placed = placement["error"].AsString().Length == 0;
            Check(placed && session.document.components.Count == before + 3, "A model inserts as a complete editable hierarchy");
            if (!placed) return;
            var group = session.document.component(placement["id"].AsString())!;
            var baseCopy = session.document.components.Single(item => item.parent_id == group.id);
            var childCopy = session.document.components.Single(item => item.parent_id == baseCopy.id);
            string baseId = baseCopy.id, childId = childCopy.id;
            Check(baseId != basis.id && childCopy.structural[new StringName("structure_connections")].AsGodotDictionary()["parent"]
                .AsGodotDictionary()["target"].AsString() == baseId, "Attachment targets are remapped to imported identities");
            var expected = session.document.world_transform(root) * group.transform * basis.transform * child.transform;
            Check(session.document.world_transform(childCopy).IsEqualApprox(expected), "Nested transforms compose under scaled and rotated buildings");
            using var change = BuildingSource.copy(Source(root));
            change.roof_pitch = 42;
            BuildingSession.update(session, root.id, change);
            KiwiModelComponent Moving() => session.document.component(childId)!;
            KiwiModelComponent Fixed() => session.document.component(baseId)!;
            Check(session.document.component(group.id) != null && session.document.world_transform(Moving()).IsEqualApprox(expected),
                "Procedural updates retain inserted custom furniture");
            var movingAnchor = BuildingModules.anchors(Moving())[1]["pose"].AsTransform3D();
            var fixedAnchor = BuildingModules.anchors(Fixed())[2]["pose"].AsTransform3D();
            var last = Moving().transform;
            string status = BuildingModules.snap(session, childId, movingAnchor, baseId, fixedAnchor);
            var aligned = session.document.world_transform(Moving()) * movingAnchor;
            var destination = session.document.world_transform(Fixed()) * fixedAnchor * new Transform3D(new Basis(Vector3.Up, Mathf.Pi), Vector3.Zero);
            Check(status.Length == 0 && aligned.IsEqualApprox(destination), "Anchors mate exactly under nonuniform parent scaling");
            session.undo();
            Check(Moving().transform.IsEqualApprox(last), "One undo restores the previous local transform");
            Check(BuildingModules.snap(session, baseId, Transform3D.Identity, childId, Transform3D.Identity).Length > 0,
                "Descendants cannot serve as snap targets for their ancestors");
            Error saved = ResourceSaver.Save(session.document, target);
            using var loaded = ResourceLoader.Load<KiwiEnvironmentDocument>(target, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && loaded?.component(childId) != null && loaded.validate().Length == 0, "Environment save retains editable modules");
            before = session.document.components.Count;
            Check(BuildingModules.insert(session, "missing", module)["error"].AsString().Length > 0 &&
                session.document.components.Count == before, "Invalid insertions leave the document intact");
        }
        finally
        {
            DirAccess.RemoveAbsolute(target);
            DirAccess.RemoveAbsolute(module);
        }
    }

    private void Foundations()
    {
        using var session = new KiwiEnvironmentSession();
        string terrainId = session.add_terrain()!.id;
        KiwiEnvironmentTerrain Ground() => (KiwiEnvironmentTerrain)session.environment()!.terrain(terrainId)!;
        Ground().amplitude = 3;
        Ground().prepare();
        var original = Ground()._base.ToArray();
        string building = BuildingSession.add(session, Vector3.Up * 2)!.id;
        KiwiModelComponent Building() => session.document.component(building)!;
        string Set(bool remove = false) => BuildingFoundation.set_modifier(session, building, terrainId, 1, remove);
        double Center()
        {
            using var sample = Ground().sample(Vector2.Zero);
            return sample["height"].AsDouble();
        }
        string status = Set();
        Check(status.Length == 0 && Math.Abs(Center() - 1.85) < 0.001, "Foundation flattens terrain to the slab underside");
        Check(Mathf.IsEqualApprox(Ground().height(0, 0), original[0]), "Terrain beyond the foundation retains its original height");
        using var layers = TerrainLayers(Ground());
        Check(layers.Count == 1 && FoundationOwner(Ground()) == building &&
            layers[0].AsGodotDictionary()["polygon"].AsVector2Array().Length == 4, "Foundation is an editable polygon owned by its building");
        Check(Math.Abs(Ground().height(39, 32) - Mathf.Lerp(original[39 + 32 * 65], 1.85f, 0.5f)) < 0.001,
            "The foundation edge feathers into the surrounding terrain");
        session.undo();
        Ground().prepare();
        Check(Ground()._base.SequenceEqual(original), "Undo restores the exact procedural terrain samples");
        session.redo();
        var samples = Ground().edits.ToArray();
        samples[0] = 0.75f;
        Ground().edits = samples;
        var pose = Building().transform;
        pose.Origin.X = 3;
        Building().transform = pose;
        status = Set();
        Check(status.Length == 0 && Ground().edits.SequenceEqual(samples) && TerrainLayers(Ground()).Count == 1,
            "Moving a building replaces its foundation while preserving sculpted offsets");
        Check(Set(true).Length == 0 && TerrainLayers(Ground()).Count == 0 &&
            Mathf.IsEqualApprox(Ground().height(0, 0), original[0] + 0.75), "Removing the modifier restores terrain plus authored sculpt edits");
        var terrainComponent = session.document.component(terrainId)!;
        terrainComponent.transform = new Transform3D(new Basis(Vector3.Up, 0.4f), new Vector3(4, 1, -2));
        Building().transform = terrainComponent.transform * new Transform3D(new Basis(Vector3.Up, 0.3f), Vector3.Up * 3);
        Check(Set().Length == 0 && Math.Abs(Center() - 2.85) < 0.001, "Foundations evaluate in the terrain's own coordinates");
        const string path = "user://building_foundation.res";
        try
        {
            Error saved = ResourceSaver.Save(session.document, path);
            using var stored = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && stored?.validate().Length == 0 && FoundationOwner((KiwiEnvironmentTerrain)stored.terrain(terrainId)!) == building,
                "Foundation ownership survives save and reopen");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        double height = Center();
        session.action("Move building", Callable.From(() =>
        {
            var transform = Building().transform;
            transform.Origin += Vector3.Up;
            Building().transform = transform;
        }));
        Check(Math.Abs(Center() - height - 1) < 0.001, "Committed building transforms automatically update linked foundations");
        session.undo();
        Check(Math.Abs(Center() - height) < 0.001, "Undo restores the building and terrain together");
        session.select(building);
        session.delete_selected();
        Check(TerrainLayers(Ground()).Count == 0, "Deleting a building removes its owned foundation");
        session.undo();
        Check(session.document.component(building) != null && TerrainLayers(Ground()).Count == 1, "Undo restores the removed foundation and building");
        session._undo.Clear();
        session._redo.Clear();
    }
}
