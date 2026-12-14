using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class PhysicsDataTest : Node
{
    [Export(PropertyHint.Enum, "Bake Storage,Destruction Geometry,Debris Fluid,Fluid Solver,Fluid Boundaries,Fluid Workspace,Powder Fluid,Powder Materials,Destruction Impacts,Destruction Timeline,Physical Materials,Structural Physics,Debris Effects,Architecture Destruction,Structural Constraints,Directed Destruction,Destruction Workspace,Powder Transport,Fluid Timeline,Powder Interactions,Powder Attachments,Powder Sources,Powder Inspector,Structure Inspector,Powder Solver,Powder Recipes,Powder Workspace,Powder Collision Timeline,Powder Source Timeline,Rigid and Cloth Workspace,Timeline Simulation,Timeline Physics Integration")] public int Suite { get; set; }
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
                case 0: BakeStorage(); break;
                case 1: DestructionGeometry(); break;
                case 2: DebrisFluid(); break;
                case 3: FluidSolver(); break;
                case 4: await FluidBoundaries(); break;
                case 5: await FluidWorkspace(); break;
                case 6: PowderFluid(); break;
                case 7: await PowderMaterialFiles(); break;
                case 8: await DestructionScene(true); break;
                case 9: await DestructionScene(false); break;
                case 10: DestructionMaterials(); break;
                case 11: await StructurePhysics(); break;
                case 12: await DebrisEffects(); break;
                case 13: await ArchitectureDestruction(); break;
                case 14: await StructuralConstraints(); break;
                case 15: await DirectedDestruction(); break;
                case 16: await DestructionWorkspace(); break;
                case 17: await GranularTimeline(true); break;
                case 18: await GranularTimeline(false); break;
                case 19: await PowderInteractions(); break;
                case 20: await PowderAttachments(); break;
                case 21: await PowderSources(); break;
                case 22: await PhysicsInspector((editor, _) => PowderInspector(editor)); break;
                case 23: await PhysicsInspector(StructuralInspector); break;
                case 24: PowderSolver(); break;
                case 25: await PowderRecipes(); break;
                case 26: await PhysicsInspector(PowderWorkspace); break;
                case 27: await PowderScenario(simulate: true); break;
                case 28: await PowderScenario(simulate: false); break;
                case 29: await PhysicsInspector(RigidAndClothWorkspace); break;
                case 30: await TimelineSimulation(); break;
                case 31: await TimelinePhysicsIntegration(); break;
                default: throw new InvalidOperationException("Unknown physics data fixture.");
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
        GD.Print($"PHYSICS_DATA suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private void BakeStorage()
    {
        var shortened = TimelinePhysicsOperations.BakeFrame(0, .075, 20, 3, .0625);
        Check(shortened.Frame == 1 && Math.Abs(shortened.Fraction - .5) < 1e-8,
            "Bake interpolation uses the actual duration of the shortened final sample");
        var final = TimelinePhysicsOperations.BakeFrame(0, .075, 20, 3, .075);
        Check(final.Frame == 2 && final.Fraction == 0, "Bake end seeks the exact last frame");
        var exact = TimelinePhysicsOperations.BakeFrame(2, 2.15, 20, 4, 2.05);
        Check(exact.Frame == 1 && exact.Fraction == 0, "Exact bake frame seeks do not decode the following frame");

        using var cache = new KiwiPhysicsBakeCache();
        Check(cache.begin_stream("user://bakes").Length == 0, "Stream starts a new owned transaction");
        using var mesh = new BoxMesh();
        try
        {
            for (int frame = 0; frame < 97; frame++)
                Check(cache.append(new Settings { ["actor"] = new Settings {
                    ["pose"] = new Transform3D(Basis.Identity, new Vector3(frame, 0, 0)), ["mesh"] = mesh
                } }).Length == 0, $"Append frame {frame}");
            Check(cache.finish_stream().Length == 0 && cache.complete, "Manifest commits after all chunks finish");
            Check(cache.chunks.Count == 4 && cache.resources.Count == 1, "Shared resources intern once across chunks");
            using var loaded = ResourceLoader.Load<KiwiPhysicsBakeCache>(cache.storage_root.PathJoin("cache.res"), cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded?.frame(96)["actor"].AsGodotDictionary()["pose"].AsTransform3D().Origin.X == 96, "Reopening seeks the final external chunk");
            Check(loaded!.frame(0)["actor"].AsGodotDictionary()["mesh"].AsGodotObject() is BoxMesh &&
                loaded.decoded.Count <= 2, "External seeks recover resources within the decoded cache budget");
            string chunk = cache.chunks[0]["file"].AsString();
            using (var file = FileAccess.Open(chunk, FileAccess.ModeFlags.Write))
                file.StoreBuffer(new byte[] { 1, 2, 3 });
            loaded.decoded.Clear();
            Check(loaded.frame(0).Count == 0 && loaded.error.Contains("integrity", StringComparison.Ordinal), "Corrupt chunks fail with an integrity status");
            DirAccess.RemoveAbsolute(chunk);
            loaded.error = "";
            Check(loaded.frame(0).Count == 0 && loaded.error.Contains("Missing", StringComparison.Ordinal), "Missing chunks fail with an actionable status");
        }
        finally
        {
            string root = cache.storage_root;
            cache.abort_stream();
            Check(!DirAccess.DirExistsAbsolute(root), "Rollback removes the stream's owned files");
        }
        using var embedded = new KiwiPhysicsBakeCache();
        embedded.append(new Settings { ["x"] = 42 });
        Check(embedded.finish_stream().Length == 0 && embedded.frame(0)["x"].AsInt32() == 42, "Embedded caches remain readable");
        using var adaptive = new KiwiPhysicsBakeCache();
        var grid = Enumerable.Repeat(0.25f, 350000).ToArray();
        for (int frame = 0; frame < 15; frame++)
            adaptive.append(new Settings { ["frame"] = frame, ["fog_density"] = grid });
        Check(adaptive.finish_stream().Length == 0 && adaptive.chunks.Count == 2 && adaptive.chunks[1]["first"].AsInt32() < 32,
            "Large volumetric frames split before the 16 MiB chunk limit");
        Check(adaptive.frame(14)["frame"].AsInt32() == 14 && adaptive.frame(0)["fog_density"].AsFloat32Array().Length == 350000,
            "Adaptive chunk lookup seeks across variable-size boundaries");
    }

    private static KiwiModelMesh[] Parts(Settings result) => result["parts"].AsGodotArray().Select(value => value.As<KiwiModelMesh>()).ToArray();
    private static bool Success(Settings result) => result["error"].AsString().Length == 0;

    private void DestructionGeometry()
    {
        using var cube = KiwiModelPrimitives.box(Vector3.One);
        var original = (Vector3[])cube.vertices.Clone();
        using var cut = KiwiDestructionDefinition.operation(0);
        using var split = KiwiDestructionGeometry.evaluate(cube, new Settings { ["cut"] = cut }, 1);
        var parts = Parts(split);
        Check(Success(split) && parts.Length == 2, "Plane fracture creates two real meshes");
        Check(parts.All(KiwiDestructionGeometry.closed) && Math.Abs(parts.Sum(KiwiDestructionGeometry.volume) - 1) < 0.00001,
            "Cut solids are closed and conserve volume");
        Check(parts.All(part => part.materials.Contains(1)), "Fresh cut surfaces use the interior material");
        Check(parts.All(part=>Math.Abs(Math.Abs(KiwiDestructionGeometry.center_of_mass(part).X)-.25f)<1e-5), "Half-cube fragments have their volume centroid at the correct position");
        using var shifted=KiwiModelPrimitives.box(Vector3.One);
        using var smaller=KiwiModelPrimitives.box(Vector3.One*.5f);
        new ModelMeshOperations().append_mesh(shifted,smaller,new Transform3D(Basis.Identity,Vector3.Right*2),0);
        Check(KiwiDestructionGeometry.center_of_mass(shifted).DistanceTo(new Vector3(2f/9f,0,0))<1e-5f,"Unequal disconnected volumes use a mass-weighted centroid, not a bounds midpoint");
        cut["type"] = 1;
        cut["pieces"] = 7;
        using var multi = KiwiDestructionGeometry.evaluate(cube, new Settings { ["multi"] = cut }, 1);
        parts = Parts(multi);
        Check(Success(multi) && parts.Length == 7 && parts.All(KiwiDestructionGeometry.closed), "Deterministic multi-plane fracture creates seven closed pieces");

        foreach (int kind in new[] { 3, 6, 7, 8 })
        {
            using var carve = KiwiDestructionDefinition.operation(kind);
            carve["radius"] = 0.16;
            carve["amount"] = 1.5;
            carve["position"] = Vector3.Zero;
            using var result = KiwiDestructionGeometry.evaluate(cube, new Settings { ["carve"] = carve }, 1);
            parts = Parts(result);
            Check(Success(result) && parts.Length > 0 && parts.All(KiwiDestructionGeometry.closed) &&
                parts.Sum(KiwiDestructionGeometry.volume) < 0.999, $"{KiwiDestructionGeometry.item_name(kind)} removes material with closed interior walls ({result["error"]})");
        }
        foreach (int kind in new[] { 4, 9, 10, 11 })
        {
            using var deform = KiwiDestructionDefinition.operation(kind);
            using var result = KiwiDestructionGeometry.evaluate(cube, new Settings { ["deform"] = deform }, 1);
            parts = Parts(result);
            Check(Success(result) && parts.Length > 0 && !parts[0].vertices.SequenceEqual(original),
                $"{KiwiDestructionGeometry.item_name(kind)} changes real vertices");
        }
        using var denseSphere = KiwiModelPrimitives.create("Sphere", new Settings
        {
            ["radius"] = 1.0, ["segments"] = 64, ["rings"] = 48
        });
        using var strongBend = KiwiDestructionDefinition.operation(4);
        strongBend["direction"] = Vector3.Right;
        strongBend["radius"] = 0.1;
        strongBend["amount"] = 2.0;
        using var denseResult = KiwiDestructionGeometry.evaluate(denseSphere, new Settings { ["bend"] = strongBend }, 1);
        var denseParts = Parts(denseResult);
        var incoming = denseSphere.vertices;
        double curvature = .85 / (incoming.Aggregate(
            new Aabb(incoming[0], Vector3.Zero), (bounds, vertex) => bounds.Expand(vertex)).Size.Length() * .5);
        Vector3 ExpectedBend(Vector3 vertex)
        {
            double angle = curvature * vertex.X;
            return new Vector3((float)((1 / curvature - vertex.Z) * Math.Sin(angle)), vertex.Y,
                (float)((1 - Math.Cos(angle)) / curvature + vertex.Z * Math.Cos(angle)));
        }
        Check(Success(denseResult) && denseParts.Length == 1 && incoming.Length >= 2000 &&
            denseParts[0].vertices.Zip(incoming).All(pair => pair.First.DistanceTo(ExpectedBend(pair.Second)) < 0.00001f),
            "Dense bends use one curvature limit for all vertices");
        using var sheet = KiwiModelPrimitives.create("Plane", new Settings { ["width"] = 2.0, ["depth"] = 2.0 });
        using var tear = KiwiDestructionGeometry.evaluate(sheet, new Settings { ["tear"] = KiwiDestructionDefinition.operation(5) }, 1);
        Check(Success(tear) && Parts(tear).Length == 2, "Tear separates a sheet into independently movable regions");
        using var concave = KiwiModelPrimitives.create("Torus");
        using var torusCut = KiwiDestructionDefinition.operation(0);
        torusCut["position"] = new Vector3(.07f,0,0);
        torusCut["direction"] = Vector3.Right;
        using var torusSplit = KiwiDestructionGeometry.evaluate(concave,new Settings { ["torus"] = torusCut },1);
        var torusParts=Parts(torusSplit);
        double torusVolume=KiwiDestructionGeometry.volume(concave);
        Check(Success(torusSplit)&&torusParts.Length>=2&&torusParts.All(KiwiDestructionGeometry.closed)&&
            Math.Abs(torusParts.Sum(KiwiDestructionGeometry.volume)-torusVolume)<torusVolume*.002,
            "Concave torus fracture follows separate cap contours and conserves volume");
        torusCut["direction"]=Vector3.Up;
        torusCut["position"]=new Vector3(0,.03f,0);
        using var annularSplit=KiwiDestructionGeometry.evaluate(concave,new Settings { ["annulus"] = torusCut },1);
        var rings=Parts(annularSplit);
        Check(Success(annularSplit)&&rings.Length==2&&rings.All(KiwiDestructionGeometry.closed)&&
            Math.Abs(rings.Sum(KiwiDestructionGeometry.volume)-torusVolume)<torusVolume*.002,
            "Annular fracture caps preserve the central hole");
        // An enclosed cutter in the torus tube makes a single closed
        // cavity; a cutter in the central void changes no material.
        using var embedded=KiwiModelPrimitives.box(Vector3.One*.04f);
        var embeddedCenter=new Vector3(.4125f,0,0);
        embedded.vertices=embedded.vertices.Select(v=>v+embeddedCenter).ToArray();
        var hollow=KiwiDestructionGeometry.subtract(concave,embedded,1);
        double expectedVolume=torusVolume-KiwiDestructionGeometry.volume(embedded);
        Check(hollow.Count==1&&KiwiDestructionGeometry.closed(hollow[0])&&
            Math.Abs(KiwiDestructionGeometry.volume(hollow[0])-expectedVolume)<1e-6&&
            hollow[0].materials.Contains(1)&&
            !DestructionGeometryOperations.ContainsPoint(hollow[0],embeddedCenter,1e-6)&&
            DestructionGeometryOperations.ContainsPoint(hollow[0],new Vector3(.46f,0,0),1e-6),
            "An enclosed convex cutter in a concave torus creates one intact cavity with correct volume");
        using var inVoid=KiwiModelPrimitives.box(Vector3.One*.04f);
        var untouched=KiwiDestructionGeometry.subtract(concave,inVoid,1);
        Check(untouched.Count==1&&untouched[0].vertices.SequenceEqual(concave.vertices)&&
            Math.Abs(KiwiDestructionGeometry.volume(untouched[0])-torusVolume)<1e-8,
            "Carving entirely inside the torus void preserves the authored solid");
        NestedDestructionShells();
        using var openFracture=KiwiDestructionGeometry.evaluate(sheet,new Settings { ["invalid"]=torusCut },1);
        Check(!Success(openFracture)&&Parts(openFracture).Length==0,"Open solids fail safely; sheet tearing remains available");
        torusCut["position"]=Vector3.One*100;
        using var missed=KiwiDestructionGeometry.evaluate(cube,new Settings { ["miss"]=torusCut },1);
        Check(Success(missed)&&Parts(missed).Length==1&&!missed["detached"].AsBool()&&
            Parts(missed)[0].materials.SequenceEqual(cube.materials),"Missed cut does not detach or repaint a solid");
        var colored=KiwiModelPrimitives.box(Vector3.One);
        colored.corner_colors=new Godot.Collections.Array<Color[]>(colored.faces.Select(face=>face.Select(index=>new Color(.2f+index*.05f,.3f,.7f,1)).ToArray()));
        using var colorCut=KiwiDestructionDefinition.operation(0);
        using var coloredSplit=KiwiDestructionGeometry.evaluate(colored,new Settings{["color"]=colorCut},1);
        Check(Success(coloredSplit)&&Parts(coloredSplit).All(piece=>piece.corner_colors.Any(colors=>colors.Any(color=>color!=Colors.White))),
            "Fracture retains imported exterior vertex colors");
        using var missCarve=KiwiDestructionDefinition.operation(7);
        missCarve["position"]=Vector3.One*5;
        using var missedCarve=KiwiDestructionGeometry.evaluate(cube,new Settings{["miss"]=missCarve},1);
        Check(Success(missedCarve)&&Parts(missedCarve).Length==1&&Parts(missedCarve)[0].vertices.SequenceEqual(original),
            "A missed carving leaves source geometry intact");
        var assembly=KiwiModelPrimitives.box(Vector3.One);
        new ModelMeshOperations().append_mesh(assembly,cube,new Transform3D(Basis.Identity,Vector3.Right*2),1);
        using var localized=KiwiDestructionDefinition.operation(1);
        localized["pieces"]=6;localized["region_surface"]=0;
        using var localResult=KiwiDestructionGeometry.evaluate(assembly,new Settings{["local"]=localized},2);
        Check(Success(localResult)&&Parts(localResult).Count(piece=>piece.materials.Contains(1))==1&&
            Math.Abs(Parts(localResult).Single(piece=>piece.materials.Contains(1)).vertices.Min(v=>v.X)-1.5f)<.0001,
            "Surface-targeted fracture preserves the neighboring material component");
        using var pathCut=KiwiDestructionDefinition.operation(7);
        pathCut["radius"]=.15;pathCut["amount"]=1.2;pathCut["direction"]=Vector3.Up;
        pathCut["path"]=new[]{new Vector3(-.15f,0,0),new Vector3(.15f,0,0)};pathCut["path_spacing"]=.1;
        using var pathResult=KiwiDestructionGeometry.evaluate(cube,new Settings{["path"]=pathCut},1);
        Check(Success(pathResult)&&!pathResult["detached"].AsBool()&&Parts(pathResult).Sum(KiwiDestructionGeometry.volume)<.9,
            $"Drawn cutter path removes material instead of detaching plane fragments ({pathResult["error"]})");
        Check(cube.vertices.SequenceEqual(original), "All operations preserve the original source mesh");
    }

    private void NestedDestructionShells()
    {
        using var outer=KiwiModelPrimitives.box(Vector3.One*6);
        using var hole=KiwiModelPrimitives.box(Vector3.One*4);
        using var island=KiwiModelPrimitives.box(Vector3.One*2);
        using var islandHole=KiwiModelPrimitives.box(Vector3.One);
        static void Reverse(KiwiModelMesh mesh)
        {
            for(int f=0;f<mesh.faces.Count;f++)
            {
                var face=mesh.faces[f];Array.Reverse(face);mesh.faces[f]=face;
                var uv=mesh.uv[f];Array.Reverse(uv);mesh.uv[f]=uv;
                if(f<mesh.corner_normals.Count)
                {
                    var normals=mesh.corner_normals[f];Array.Reverse(normals);
                    for(int i=0;i<normals.Length;i++)normals[i]=-normals[i];
                    mesh.corner_normals[f]=normals;
                }
                if(f<mesh.corner_colors.Count)
                {
                    var colors=mesh.corner_colors[f];Array.Reverse(colors);mesh.corner_colors[f]=colors;
                }
            }
        }
        Reverse(hole);Reverse(islandHole);
        using var meshes=new ModelMeshOperations();
        foreach(bool reverse in new[]{false,true})
        {
            var shells=reverse?new[]{islandHole,island,hole,outer}:new[]{outer,hole,island,islandHole};
            using var nested=shells[0].copy_mesh();
            for(int i=1;i<shells.Length;i++)meshes.append_mesh(nested,shells[i],Transform3D.Identity,0);
            var components=KiwiDestructionGeometry._solid_islands(nested);
            var volumes=components.Select(KiwiDestructionGeometry.volume).OrderBy(v=>v).ToArray();
            Check(volumes.Length==2&&components.All(KiwiDestructionGeometry.closed)&&
                Math.Abs(volumes[0]-7)<1e-5&&Math.Abs(volumes[1]-152)<1e-5&&
                Math.Abs(volumes.Sum()-KiwiDestructionGeometry.volume(nested))<1e-5,
                $"Nested voids retain independent material islands regardless of shell order ({reverse})");
            Check(components.Count==2&&components.Count(part=>DestructionGeometryOperations.ContainsPoint(part,new Vector3(.75f,0,0),1e-6))==1&&
                components.All(part=>!DestructionGeometryOperations.ContainsPoint(part,Vector3.Zero,1e-6))&&
                components.All(part=>!DestructionGeometryOperations.ContainsPoint(part,new Vector3(1.5f,0,0),1e-6)),
                "Nested solid and cavity winding classify occupied and empty regions correctly");
        }
    }

    private static (KiwiTimelinePhysics Controller, ActorTimeline Model, Settings Fragment, Settings Fluid) FluidFixture(double gravity)
    {
        var model = new ActorTimeline();
        var controller = new KiwiTimelinePhysics { _model = model };
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        var actor = registry.get_definition("basic_shape")!.create_actor(new Settings { [new StringName("debris_enabled")] = true });
        actor.values["physics"] = new Settings { ["enabled"] = true, ["gravity"] = gravity, ["damping"] = 0.0, ["angular_damping"] = 0.0 };
        var fluid = KiwiFluidDefinition.create().create_actor(new Settings {
            [new StringName("fluid_spacing")] = 0.2, [new StringName("fluid_quality")] = 1
        });
        model.actors.Add(actor);
        model.actors.Add(fluid);
        foreach (var item in model.actors)
        {
            var clip = ActorClip.create(item);
            model.clips.Add(clip);
            controller.prototypes[item.id] = new Settings {
                ["actor"] = item, ["clip"] = clip,
                ["geometry"] = new Settings { ["meshes"] = new GArray(), ["bounds"] = new Aabb(-Vector3.One * 0.05f, Vector3.One * 0.1f) }
            };
        }
        var state = new Settings { ["type"] = 6, ["active"] = true, ["initialized"] = true, ["pose"] = Transform3D.Identity, ["v"] = Vector3.Zero };
        var points = new System.Collections.Generic.List<Vector3>();
        for (int x = -2; x <= 2; x++)
            for (int y = -2; y <= 2; y++)
                for (int z = -2; z <= 2; z++) points.Add(new Vector3(x, y, z) * 0.2f);
        KiwiFluidSolver.initialize(state, KiwiFluidSettings.effective(fluid.values), points.ToArray());
        var fragment = new Settings {
            ["id"] = $"{actor.id}:fragment:0", ["pose"] = new Transform3D(Basis.Identity, new Vector3(0.03f, 0.01f, 0.02f)),
            ["v"] = Vector3.Down * 2, ["w"] = Vector3.Zero, ["mass"] = 0.1, ["mesh"] = KiwiModelPrimitives.box(Vector3.One * 0.1f),
            ["sleep"] = 0.0
        };
        controller.states[fluid.id] = state;
        controller.states[actor.id] = new Settings {
            ["active"] = true, ["initialized"] = true, ["type"] = 0, ["pose"] = Transform3D.Identity, ["v"] = Vector3.Zero,
            ["destruction_fragments"] = new GArray { fragment }
        };
        return (controller, model, fragment, state);
    }

    private static Vector3 Momentum(Settings fragment, Settings fluid)
    {
        Vector3 total = fragment["v"].AsVector3() * fragment["mass"].AsSingle();
        var velocities = fluid["velocities"].AsVector3Array();
        var masses = fluid["fluid_masses"].AsFloat32Array();
        for (int index = 0; index < velocities.Length; index++) total += velocities[index] * masses[index];
        return total;
    }

    private void DebrisFluid()
    {
        var first = FluidFixture(0);
        var light = FluidFixture(9.8);
        var heavy = FluidFixture(9.8);
        void Step(KiwiTimelinePhysics controller) => ((KiwiDebrisBridge)controller.debris).step(controller, 0, 1.0 / 60);
        try
        {
            Vector3 initial = Momentum(first.Fragment, first.Fluid);
            Step(first.Controller);
            Check(first.Fragment["v"].AsVector3().Y > -2, "Fluid drag slows rigid fragments");
            Check(Momentum(first.Fragment, first.Fluid).DistanceTo(initial) < 0.00001, "Fluid and fragment exchange equal and opposite momentum");
            light.Fragment["v"] = Vector3.Zero;
            heavy.Fragment["v"] = Vector3.Zero;
            heavy.Fragment["mass"] = 10.0;
            Step(light.Controller);
            Step(heavy.Controller);
            Check(light.Fragment["v"].AsVector3().Y > heavy.Fragment["v"].AsVector3().Y, "Fragment mass and displaced volume affect buoyancy");
        }
        finally
        {
            foreach (var item in new[] { first, light, heavy })
            {
                item.Controller.dispose();
                item.Controller.Dispose();
                item.Model.Dispose();
                item.Fragment.Dispose();
                item.Fluid.Dispose();
            }
        }
    }
}
