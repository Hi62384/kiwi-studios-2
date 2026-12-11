using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class ArchitectureAuthoringTest
{
    private async Task AsyncDesign()
    {
        var workspace = new KiwiModelWorkspace();
        AddChild(workspace);
        await Frames();
        var session = workspace.session;
        const string path = "user://async_building.res";
        try
        {
            string id = BuildingSession.add(session, Vector3.Zero, 3)!.id;
            BuildingSource Current() => Source(session.document.component(id)!);
            BuildingSource Pending() => BuildingSource.copy(BuildingEdit.source(session, id)!);
            void Send(BuildingSource source) => BuildingEdit.request(session, id, source, "Async building");
            int history = session._undo.Count;
            var first = BuildingSource.copy(Current());
            first.roof_pitch = 42;
            Send(first);
            var next = Pending();
            next.wall_thickness = 0.3;
            Send(next);
            Check(Current().roof_pitch == 30, "Pending workers preserve the live document");
            await BuildingEdit.Flush(session);
            Check(Current().roof_pitch == 42 && Current().wall_thickness == 0.3 && session._undo.Count == history + 1,
                "Superseding edits merge into one completed history action");
            session.undo();
            Check(Current().roof_pitch == 30, "Generation undoes through normal history");
            session.redo();
            Check(Current().wall_thickness == 0.3, "Generation redoes authored settings");
            next = Pending();
            next.roof_pitch = 51;
            Send(next);
            session.undo();
            await BuildingEdit.Flush(session);
            Check(Current().roof_pitch == 42 && session._undo.Count == history + 1, "Undo cancels a pending edit before stepping back history");

            session.dirty = false;
            next = Pending();
            next.roof_pitch = 53;
            Send(next);
            BuildingEdit.cancel(session);
            await Frames(10);
            Check(!session.dirty && Current().roof_pitch == 42, "Cancellation preserves saved status and prevents late installation");
            next = Pending();
            next.roof_pitch = 54;
            Send(next);
            Variant saved = workspace.save_to(path);
            if (saved.VariantType == Variant.Type.Signal)
            {
                var signal = saved.AsSignal();
                saved = (await ToSignal(signal.Owner, signal.Name))[0];
            }
            using var loaded = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved.AsInt32() == (int)Error.Ok && Source(loaded.component(id)!).roof_pitch == 54,
                "Save waits for native geometry generation");

            next = Pending();
            next.roof_pitch = 55;
            Send(next);
            workspace.capture_state();
            using var empty = new KiwiModelDocument();
            workspace.open_source(empty);
            await BuildingEdit.Flush(session);
            Check(workspace.session != session && workspace.session.document.components.Count == 0 && Current().roof_pitch == 55,
                "Switching documents keeps work attached to the original session");
            next = Pending();
            next.roof_pitch = 57;
            Send(next);
            session.action("Rename", Callable.From(() => { session.document.component(id)!.title = "Changed while generating"; }));
            await BuildingEdit.Flush(session);
            Check(session.document.component(id)!.title == "Changed while generating" && Current().roof_pitch == 55,
                "A newer history edit cancels unfinished generation");
            using var job = new BuildingGenerationJob();
            job.cancel();
            job.start(Pending());
            for (int frame = 0; frame < 900 && !job.complete(); frame++) await Frames();
            Check(job.complete() && job.collect()["cancelled"].AsBool(), "Cancelled generation returns no partial document");
        }
        finally
        {
            await BuildingEdit.Flush(session);
            session._undo.Clear();
            session._redo.Clear();
            workspace.session._undo.Clear();
            workspace.session._redo.Clear();
            workspace.QueueFree();
            await Frames();
            DirAccess.RemoveAbsolute(path);
        }
    }

    private static float Area(Vector2[] polygon)
    {
        float area = 0;
        for (int index = 0; index < polygon.Length; index++)
            area += polygon[index].Cross(polygon[(index + 1) % polygon.Length]);
        return Math.Abs(area) * 0.5f;
    }

    private void FloorLayout()
    {
        using var plan = BuildingSource.rectangular(8, 12);
        plan.seed = 42;
        using var layout = BuildingLayout.generate(plan, 5, 1.2);
        Check(Valid(layout), "Constrained house generates usable rooms and door walls");
        var source = layout["source"].As<BuildingSource>();
        using var graph = BuildingLayout.connectivity(source);
        var rooms = source.floors[0]["rooms"].AsGodotArray();
        Check(rooms.Count == 6 && graph["warnings"].AsStringArray().Length == 0 && graph["reachable"].AsGodotDictionary().Count == 7,
            "Five rooms and a central hall connect to the exterior");
        Vector2[][] polygons = rooms.Select(room => room.AsGodotDictionary()["polygon"].AsVector2Array()).ToArray();
        bool overlap = false;
        for (int index = 0; index < polygons.Length; index++)
            for (int other = index + 1; other < polygons.Length; other++)
                overlap |= Geometry2D.IntersectPolygons(polygons[index], polygons[other]).Any(region => Area(region) > 0.0001);
        Check(!overlap && Mathf.IsEqualApprox(polygons.Sum(Area), 96), "Rooms partition the footprint without gaps or overlap");
        bool SameFloors(BuildingSource a, BuildingSource b) => ((GArray)a.floors).RecursiveEqual((GArray)b.floors);
        using var repeat = BuildingLayout.generate(plan, 5, 1.2);
        Check(SameFloors(source, repeat["source"].As<BuildingSource>()) && plan.floors[0]["rooms"].AsGodotArray().Count == 1,
            "Repeated seed deterministically preserves the previous plan");
        using var changed = BuildingSource.copy(plan);
        changed.seed = 43;
        using var varied = BuildingLayout.generate(changed, 5, 1.2);
        Check(!SameFloors(source, varied["source"].As<BuildingSource>()), "Changing seed changes the room proportions");
        using var blocked = BuildingSource.copy(source);
        var doorWall = blocked.floors[0]["walls"].AsGodotArray().Select(row => row.AsGodotDictionary())
            .First(wall => wall["id"].AsString().StartsWith("layout:doorwall", StringComparison.Ordinal));
        doorWall["openings"] = new GArray();
        Check(BuildingLayout.connectivity(blocked)["warnings"].AsStringArray().Length > 0, "Removing a door reports inaccessible rooms");

        using var geometry = BuildingGeometry.generate(source);
        var model = geometry["document"].As<KiwiModelDocument>();
        Settings Navigation(KiwiModelDocument document) => document.components[0].parameters["architecture_navigation"].AsGodotDictionary();
        Check(Valid(geometry) && Navigation(model)["reachable"].AsGodotDictionary().Count == 7, "Editable hierarchy carries circulation metadata");
        using var unsupported = BuildingSource.rectangular();
        unsupported.footprint = new Vector2[] { Vector2.Zero, new(5, 0), new(4, 4), new(0, 4) };
        Check(!Valid(BuildingLayout.generate(unsupported)), "Unsupported footprints are explicitly rejected");
        // A consistent authored perimeter is required. Exercise rotated, trapezoid
        // and L-shaped outlines rather than accepting a mismatched rectangle.
        foreach (var outline in new[]
        {
            new Vector2[] { new(-6,-5), new(6,-5), new(5,5), new(-5,5) },
            new Vector2[] { new(-6,-6), new(6,-6), new(6,2), new(2,2), new(2,6), new(-6,6) },
            new Vector2[] {new(-8,-8),new(8,-8),new(8,8),new(3,8),new(3,-3),new(-3,-3),new(-3,8),new(-8,8)},
            new Vector2[] {new(-8,-8),new(-3,-8),new(-3,-2.5f),new(3,-2.5f),new(3,-8),new(8,-8),new(8,8),new(3,8),new(3,2.5f),new(-3,2.5f),new(-3,8),new(-8,8)},
            new Vector2[] {new(-8,-8),new(8,-8),new(8,8),new(3,8),new(3,-3),new(-3,-3),new(-3,8),new(-8,8)}.Select(p=>new Vector2(p.X+p.Y*.12f,p.Y)).ToArray(),
            new Vector2[] { new(-5,-6), new(5,-6), new(5,6), new(-5,6) }.Select(p => p.Rotated(.43f)).ToArray()
        })
        {
            using var irregular = BuildingSource.rectangular();
            irregular.footprint = outline;
            var floor = irregular.floors[0];
            var walls = new GArray();
            for (int i = 0; i < outline.Length; i++)
                walls.Add(new Settings { ["id"] = "perimeter" + i, ["a"] = outline[i],
                    ["b"] = outline[(i+1)%outline.Length], ["height_mode"] = "level", ["openings"] = new GArray() });
            floor["walls"] = walls;
            floor["rooms"] = new GArray { new Settings { ["id"] = "original", ["name"] = "Original", ["polygon"] = outline } };
            using var generatedPlan = BuildingLayout.generate(irregular, 4, 1.2);
            Check(Valid(generatedPlan), "Consistent nonrectangular outline generates a connected corridor plan");
            if (!Valid(generatedPlan)) continue;
            var generatedSource = generatedPlan["source"].As<BuildingSource>();
            using var navigation = BuildingLayout.connectivity(generatedSource);
            var polygons2 = generatedSource.floors[0]["rooms"].AsGodotArray()
                .Select(row => row.AsGodotDictionary()["polygon"].AsVector2Array()).ToArray();
            Check(polygons2.Length == 5 && Math.Abs(polygons2.Sum(Area) - Area(outline)) < .02 &&
                navigation["reachable"].AsGodotDictionary().Count == 6 &&
                navigation["warnings"].AsStringArray().Length == 0,
                "Irregular rooms tile their original footprint and have real door connections");
            using var regenerated = BuildingLayout.generate(irregular, 4, 1.2);
            Check(SameFloors(generatedSource, regenerated["source"].As<BuildingSource>()) &&
                irregular.floors[0]["rooms"].AsGodotArray().Count == 1,
                "Irregular generation is deterministic and leaves the source intact");
            Check(generatedSource.floors[0]["walls"].AsGodotArray().SelectMany(row=>row.AsGodotDictionary()["openings"].AsGodotArray())
                .Count(row=>row.AsGodotDictionary()["type"].AsString()=="window")>0,
                "Irregular layout creates exterior windows without overwriting authored openings");
            using var irregularGeometry = BuildingGeometry.generate(generatedSource);
            Check(Valid(irregularGeometry) && irregularGeometry["document"].As<KiwiModelDocument>().validate().Length == 0,
                "Irregular layouts generate native editable wall and slab geometry");
        }
        Check(!Valid(BuildingLayout.generate(plan, 5, double.NaN)), "Nonfinite hallway widths fail without mutating the plan");
        const string path = "user://connected_building.res";
        try
        {
            Error saved = ResourceSaver.Save(model, path);
            using var reopened = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && reopened != null &&
                Navigation(reopened)["connections"].AsGodotArray().RecursiveEqual(Navigation(model)["connections"].AsGodotArray()),
                "The room graph survives save and reopen");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        using var session = new KiwiModelSession();
        string id = BuildingSession.add(session)!.id;
        var before = Source(session.document.component(id)!);
        var generated = BuildingLayout.generate(before, 4, 1.2)["source"].As<BuildingSource>();
        BuildingSession.update(session, id, generated, "Generate rooms");
        session.undo();
        Check(SameFloors(Source(session.document.component(id)!), before), "Layout generation is one undoable source and geometry edit");
        session._undo.Clear();
        session._redo.Clear();
    }

    private void LinkedModules()
    {
        using var original = new KiwiModelSession();
        using var session = new KiwiModelSession();
        using var container = new KiwiModelSession();
        var box = original.add("Box")!;
        var mesh = box.mesh!;
        string owner = session.add("Box")!.id;
        const string source = "user://linked_piece.res";
        const string nestedSource = "user://nested_pieces.res";
        void Save(KiwiModelSession target, string path)
        {
            if (ResourceSaver.Save(target.document, path) != Error.Ok) throw new InvalidOperationException("Could not save linked asset.");
            KiwiModelSourceLink.invalidate(path);
            KiwiEnvironmentAssets.invalidate(path);
        }
        KiwiModelComponent Part(string group) => session.document.components.First(item => item.mesh != null &&
            item.parameters.TryGetValue("_module_bindings", out Variant bindings) && bindings.AsGodotDictionary().ContainsKey(group));
        void MoveVertex(KiwiModelMesh target, int vertex, Vector3 delta)
        {
            var points = (Vector3[])target.vertices.Clone();
            points[vertex] += delta;
            target.vertices = points;
        }
        try
        {
            Save(original, source);
            string one = BuildingModules.insert(session, owner, source)["id"].AsString();
            string two = BuildingModules.insert(session, owner, source, new Transform3D(Basis.Identity, Vector3.Right * 3))["id"].AsString();
            var first = Part(one);
            var second = Part(two);
            string firstId = first.id, secondId = second.id;
            var before = (Vector3[])second.mesh!.vertices.Clone();
            first.transform = new Transform3D(first.transform.Basis, Vector3.Up * 2);
            MoveVertex(mesh, 0, Vector3.Left * 0.5f);
            Save(original, source);
            string error = ModuleLinks.refresh_changed(session, source);
            Check(error.Length == 0 && Part(one).id == firstId && Part(two).id == secondId &&
                !Part(two).mesh!.vertices.SequenceEqual(before), "Source refresh updates geometry and preserves both component IDs");
            Check(Part(one).transform.Origin == Vector3.Up * 2, "Source refresh preserves manual component placement");
            session.undo();
            Check(Part(two).mesh!.vertices.SequenceEqual(before), "Refreshing all instances undoes as one action");
            session.redo();

            MoveVertex(Part(two).mesh!, 0, Vector3.Back * 0.2f);
            var overridden = (Vector3[])Part(two).mesh!.vertices.Clone();
            MoveVertex(mesh, 1, Vector3.Right * 0.2f);
            Save(original, source);
            Check(ModuleLinks.refresh_changed(session, source).Length == 0 && Part(two).mesh!.vertices.SequenceEqual(overridden),
                "A local mesh override survives source refresh");
            Check(ModuleLinks.refresh(session, two, true).Length == 0 && Part(two).mesh!.vertices.SequenceEqual(mesh.vertices),
                "Resetting overrides explicitly restores the current source mesh");

            string parent = container.add("Box")!.id;
            BuildingModules.insert(container, parent, source);
            Save(container, nestedSource);
            string outer = BuildingModules.insert(session, owner, nestedSource)["id"].AsString();
            MoveVertex(mesh, 2, Vector3.Up * 0.3f);
            Save(original, source);
            error = ModuleLinks.refresh_changed(session, source);
            Check(error.Length == 0 && session.document.components.Any(item => item.mesh != null &&
                session.document.is_descendant(item.id, outer) && item.mesh.vertices.SequenceEqual(mesh.vertices)),
                "Nested links resolve updated dependency geometry");
            Check(ModuleLinks.depends_on(nestedSource, source) &&
                BuildingModules.insert(session, owner, nestedSource, Transform3D.Identity, source)["id"].AsString().Length == 0,
                "Dependency cycles are rejected before adding assets");

            ModuleLinks.make_unique(session, one);
            var frozen = (Vector3[])session.document.component(firstId)!.mesh!.vertices.Clone();
            MoveVertex(mesh, 3, Vector3.Up * 0.2f);
            Save(original, source);
            ModuleLinks.refresh_changed(session, source);
            Check(session.document.component(firstId)!.mesh!.vertices.SequenceEqual(frozen) &&
                !session.document.component(one)!.parameters.ContainsKey("architecture_module_source"),
                "Making a module unique preserves its snapshot and ends source updates");
            long key = KiwiEnvironmentAssets.load_parts(nestedSource)["key"].AsInt64();
            MoveVertex(mesh, 4, Vector3.Right * 0.2f);
            Save(original, source);
            var refreshed = KiwiEnvironmentAssets.load_parts(nestedSource);
            Check(refreshed["key"].AsInt64() != key && refreshed["parts"].AsGodotArray().Count > 0,
                "Renderer invalidates nested dependency caches");
        }
        finally
        {
            foreach (var model in new[] { original, session, container })
            {
                model._undo.Clear();
                model._redo.Clear();
            }
            DirAccess.RemoveAbsolute(source);
            DirAccess.RemoveAbsolute(nestedSource);
        }
    }
}
