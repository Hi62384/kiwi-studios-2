using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class ArchitectureAuthoringTest : Node
{
    [Export(PropertyHint.Enum, "Trim,Components,Undo,Styles,Simulation,Finishes,Module Runtime,Uploads,Large Building,Building Stream,Background Design,Floor Layout,Linked Modules,Portability,Module Anchors,Foundations,Workspace,Geometry")] public int Suite { get; set; }
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async void Run()
    {
        try
        {
            switch (Suite)
            {
                case 0: Trim(); break;
                case 1: Components(); break;
                case 2: History(); break;
                case 3: Styles(); break;
                case 4: await Simulation(); break;
                case 5: Finishes(); break;
                case 6: await ModuleRuntime(); break;
                case 7: await Uploads(); break;
                case 8: await Scale(); break;
                case 9: await BuildingStream(); break;
                case 10: await AsyncDesign(); break;
                case 11: FloorLayout(); break;
                case 12: LinkedModules(); break;
                case 13: Portability(); break;
                case 14: ModuleAnchors(); break;
                case 15: Foundations(); break;
                case 16: await PlanWorkspace(); break;
                case 17: BuildingGeometryFixture(); break;
                default: throw new InvalidOperationException("Unknown architecture authoring fixture.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        for (int frame = 0; frame < 3; frame++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"ARCHITECTURE_AUTHORING suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private static bool Valid(Settings result) => result["errors"].AsStringArray().Length == 0;
    private static BuildingSource Source(KiwiModelComponent item) => (BuildingSource)BuildingSession.source(item)!;
    private static Settings Wall(BuildingSource source) => source.floors[0]["walls"].AsGodotArray()[0].AsGodotDictionary();
    private static Settings Opening(BuildingSource source) => Wall(source)["openings"].AsGodotArray()[0].AsGodotDictionary();

    private void Trim()
    {
        using var source = BuildingSource.rectangular(6, 8, 1);
        source.baseboard_height = .12;
        source.crown_height = .09;
        var result = BuildingGeometry.generate(source);
        var document = result["document"].As<KiwiModelDocument>();
        string wall = source.source_id + ":floor0:wall:wall0";
        var trim = document.component(wall + ":baseboard");
        var crown = document.component(wall + ":crown");
        Check(Valid(result) && trim != null && crown != null, "Optional finishes generate native profile geometry");
        var mesh = trim!.mesh!;
        var vertices = mesh.vertices;
        Check(mesh.faces.All(face =>
        {
            var positions = face.Select(vertex => vertices[vertex]).ToArray();
            return positions.All(point => point.Z > 0) &&
                !(positions.Min(point => point.X) < 3.4999f && positions.Max(point => point.X) > 2.5001f);
        }), "Baseboards stop at the doorway and remain on the interior");
        Check(crown!.mesh!.bounds().Size.X > 5.9 && trim.surface_materials[0] == source.materials[3],
            "Crown spans the door and trim uses its independent material");

        using var session = new KiwiModelSession();
        var root = BuildingSession.add(session)!;
        using var edited = BuildingSource.copy(Source(root));
        edited.baseboard_height = .12;
        edited.crown_height = .09;
        BuildingSession.update(session, root.id, edited);
        string id = root.id + ":floor0:wall:wall0:baseboard";
        Check(session.document.component(id) != null, "Parametric trim installs under stable component IDs");
        session.undo();
        Check(session.document.component(id) == null, "Undo removes the trim and source change together");
        session.redo();
        const string path = "user://architecture_trim.res";
        try
        {
            var saved = ResourceSaver.Save(session.document, path);
            using var reopened = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && reopened != null && Mathf.IsEqualApprox(Source(reopened.component(root.id)!).baseboard_height, .12) &&
                reopened.validate().Length == 0, "Save and reopen preserve trim settings and geometry");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }

        source.baseboard_height = -1;
        Check(source.validate().Length > 0, "Invalid profiles are rejected before generation");
    }

    private void Components()
    {
        using var session = new KiwiModelSession();
        foreach (var raw in KiwiArchitecturalComponent.kinds())
        {
            string kind = raw.AsString();
            var item = session.add(kind);
            string id = item.id;
            Check(item.mesh?.faces.Count > 0 && session.document.validate().Length == 0, $"{kind} creates editable native geometry");
            int count = session.document.components.Count;
            session.undo();
            bool removed = session.document.component(id) == null;
            session.redo();
            Check(removed && session.document.components.Count == count, $"Undo and redo keep the complete {kind} hierarchy");
        }

        var door = session.add("Architecture / Door");
        string leafId = door.id + ":leaf";
        Transform3D LeafPose() => session.document.component(leafId)!.transform;
        var closed = LeafPose();
        KiwiArchitecturalComponent.set_parameter(session, door.id, "angle", 75.0);
        Check(LeafPose().Basis != closed.Basis && session.document.component(leafId)!.parent_id == door.id, "Door leaf rotates around its independent hinge");
        session.undo();
        Check(LeafPose() == closed, "Undo restores leaf and frame atomically");
        var window = session.add("Architecture / Window");
        string glass = window.id + ":glass";
        Check(session.document.component(glass)?.surface_materials[0] is StandardMaterial3D pane &&
            pane.Transparency == BaseMaterial3D.TransparencyEnum.Alpha, "Window has separately editable glass");

        const string path = "user://architectural_components.res";
        try
        {
            var saved = ResourceSaver.Save(session.document, path);
            using var loaded = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && loaded != null && loaded.validate().Length == 0 &&
                loaded.component(leafId) != null, "Save and reopen preserve parametric components and hierarchy");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }

        using var solid = KiwiModelPrimitives.prism(new Vector2[] { new(2, 1), new(5, 1), new(5, 3), new(2, 3) }, .2);
        Check(KiwiDestructionGeometry.closed(solid) && KiwiModelGeometry.convex(solid), "Offset prism profiles have consistent outward geometry");
        KiwiArchitecturalComponent.set_parameter(session, window.id, "width", .01);
        var tiny = session.document.component(glass)!.mesh!;
        Check(tiny.validate().Length == 0 && tiny.bounds().Size.X > 0, "Minimum window dimensions keep glass geometry valid");
    }

    private void History()
    {
        using var session = new KiwiEnvironmentSession();
        var building = BuildingSession.add(session, new Vector3(5, 0, 3), 2)!;
        string id = building.id;
        string wallId = id + ":floor0:wall:wall0";
        KiwiModelComponent Component(string suffix) => session.document.component(id + suffix)!;
        KiwiModelComponent WallPart() => session.document.component(wallId)!;
        BuildingSource Current() => Source(Component(""));
        var vertices = WallPart().mesh!.vertices.ToArray();
        var material = WallPart().surface_materials[0];
        var original = Current();
        Check(session.document.validate().Length == 0 && session.document.world_transform(building).Origin == new Vector3(5, 0, 3),
            "Building keeps its placed pose in the shared hierarchy");
        var neighbor = Component(":floor0:wall:wall1").mesh;
        var edit = BuildingSource.copy(original);
        Opening(edit)["width"] = 1.6;
        var result = BuildingSession.update(session, id, edit, "Resize opening");
        Check(Component(":floor0:wall:wall1").mesh == neighbor, "Opening edits retain the unrelated neighboring mesh");
        Check(Valid(result) && !WallPart().mesh!.vertices.SequenceEqual(vertices) && WallPart().surface_materials[0] == material,
            "Updated opening geometry retains component identities and native materials");
        Check(Opening(original)["width"].AsDouble() == 1, "Editing preserves the original source snapshot");
        session.undo();
        Check(WallPart().mesh!.vertices.SequenceEqual(vertices) && Opening(Current())["width"].AsDouble() == 1,
            "Undo restores source and geometry exactly");
        session.redo();
        Check(Opening(Current())["width"].AsDouble() == 1.6, "Redo restores the edited source");
        var wall = WallPart();
        var mesh = wall.mesh!;
        var authored = mesh.vertices.ToArray();
        authored[0] += new Vector3(0, .05f, 0);
        mesh.vertices = authored;
        var pose = wall.transform;
        pose.Origin += Vector3.Up * .2f;
        wall.transform = pose;
        edit = BuildingSource.copy(Current());
        edit.roof_pitch = 40;
        BuildingSession.update(session, id, edit);
        edit.roof_pitch = 45;
        BuildingSession.update(session, id, edit);
        Check(WallPart().mesh!.vertices.SequenceEqual(authored) && WallPart().transform == pose,
            "Procedural regeneration retains manual mesh and transform overrides");
        const string path = "user://architecture_environment.res";
        try
        {
            var saved = ResourceSaver.Save(session.document, path);
            using var opened = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && opened != null && opened.validate().Length == 0 && Source(opened.component(id)!).roof_pitch == 45,
                "Save and reopen preserve editable source, hierarchy and overrides");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }

        var invalid = BuildingSource.copy(Current());
        Opening(invalid)["width"] = 100.0;
        int count = session.document.components.Count;
        Check(!Valid(BuildingSession.update(session, id, invalid)) && session.document.components.Count == count &&
            WallPart().mesh!.vertices.SequenceEqual(authored), "Failed generation leaves the previous building intact");
        var retained = WallPart().mesh;
        var replacement = new StandardMaterial3D { AlbedoColor = new Color(.3f, .2f, .1f) };
        BuildingSession.set_material(session, id, 0, replacement);
        Check(WallPart().mesh == retained && WallPart().surface_materials[0] == replacement, "Material edits preserve authored mesh objects");
        session.undo();
        Check(WallPart().surface_materials[0] == material, "Material edits are undoable");
    }

    private void Styles()
    {
        using var rectangular = BuildingSource.rectangular(8, 12);
        using var source = BuildingLayout.generate(rectangular, 5)["source"].As<BuildingSource>();
        var fingerprints = new HashSet<int>();
        foreach (string name in BuildingStyles.preset_names())
        {
            using var styled = (BuildingSource)BuildingStyles.apply(source, name)!;
            var result = BuildingGeometry.generate(styled);
            bool valid = Valid(result);
            int details = 0;
            var shape = new GArray();
            if (valid)
            {
                foreach (var item in result["document"].As<KiwiModelDocument>().components)
                {
                    if (item.mesh == null) continue;
                    shape.Add(GD.Hash(new GArray { item.mesh.vertices, item.mesh.faces }));
                    valid &= item.mesh.validate().Length == 0;
                    if (item.parameters.TryGetValue("architecture_type", out var type) && type.AsString() == "facade")
                        details += item.mesh.faces.Count;
                }
            }
            var oldRooms = source.floors[0]["rooms"].AsGodotArray();
            Check(valid && styled.floors[0]["rooms"].AsGodotArray().RecursiveEqual(oldRooms), $"{name} keeps room regions with valid geometry");
            Check(styled.facade_detail == 0 || details > 0, $"{name} generates editable facade details when enabled");
            fingerprints.Add(GD.Hash(shape));
        }
        Check(fingerprints.Count >= 9, "Architecture styles change actual geometry");
        Check(source.style == "Custom" && source.facade_detail == 0, "Presets preserve the original source");
        using var medieval = (BuildingSource)BuildingStyles.apply(source, "Medieval")!;
        using var facade = BuildingStyles.facade(medieval, medieval.floors[0], Wall(medieval));
        Check(facade.bounds().End.Z < 0, "Exterior facades stay outside the footprint");
        using var session = new KiwiModelSession();
        var root = BuildingSession.add(session)!;
        BuildingSession.update(session, root.id, BuildingStyles.apply(Source(root), "Fantasy")!, "Apply style");
        session.undo();
        Check(Source(session.document.component(root.id)!).style == "Custom", "Style applications undo through normal source history");
    }
}
