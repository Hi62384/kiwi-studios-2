using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class GeneratorCacheTest : Node
{
    [Export(PropertyHint.Enum, "Architecture,Natural,Cluster")] public int Suite { get; set; }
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
                case 0: Architecture(); break;
                case 1: await Natural(); break;
                case 2: Cluster(); break;
                default: throw new InvalidOperationException("Unknown generator test suite.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        if (Suite == 1)
        {
            ModelNaturalGenerator.ClearCache();
            for (int pass = 0; pass < 3; pass++)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        GD.Print($"GENERATOR_CACHE suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private static bool HasNoErrors(Settings result) => result["errors"].AsStringArray().Length == 0;

    private void Architecture()
    {
        BuildingMeshes.clear();
        using var source = BuildingSource.rectangular(8, 10, 3);
        var first = BuildingGeometry.generate(source);
        var initial = BuildingMeshes.statistics();
        var repeat = BuildingGeometry.generate(source);
        var warm = BuildingMeshes.statistics();
        Check(HasNoErrors(first) && HasNoErrors(repeat) && warm["hits"].AsInt64() > initial["hits"].AsInt64() &&
            warm["misses"].AsInt64() == initial["misses"].AsInt64(), "Repeat generation reuses bounded geometry");
        string id = source.source_id + ":floor0:wall:wall0";
        var original = repeat["document"].As<KiwiModelDocument>().component(id)!.mesh!;
        var changedMesh = first["document"].As<KiwiModelDocument>().component(id)!.mesh!;
        var points = changedMesh.vertices.ToArray();
        points[0] += Vector3.One;
        changedMesh.vertices = points;
        Check(!original.vertices.SequenceEqual(changedMesh.vertices), "Editable meshes own independent topology");
        using var next = BuildingSource.copy(source);
        var wall = next.floors[0]["walls"].AsGodotArray()[0].AsGodotDictionary();
        wall["openings"].AsGodotArray()[0].AsGodotDictionary()["width"] = 1.2;
        var changed = BuildingGeometry.generate(next);
        var after = BuildingMeshes.statistics();
        Check(HasNoErrors(changed) && after["misses"].AsInt64() == warm["misses"].AsInt64() + 1 &&
            after["hits"].AsInt64() > warm["hits"].AsInt64(), "Editing an opening rebuilds just the changed wall");
        long bytes = after["bytes"].AsInt64();
        Check(bytes > 0 && bytes <= BuildingMeshes.memory_limit() && after["entries"].AsInt64() <= 256,
            "Geometry cache stays within its memory and entry budgets");
        ulong started = Time.GetTicksUsec();
        BuildingGeometry.generate(next);
        GD.Print($"Warm architecture generation took {(Time.GetTicksUsec() - started) / 1000.0:F2} ms");
    }

    private static KiwiModelMesh Mesh(Settings result) => result["mesh"].As<KiwiModelMesh>();
    private static Settings Branch(Settings result) => result["branches"].AsGodotArray()[0].AsGodotDictionary();

    private async Task Natural()
    {
        var settings = new Settings { ["levels"] = 1, ["seed"] = 115 };
        var first = KiwiNaturalGenerator.generate("Tree / Oak", settings);
        var mesh = Mesh(first);
        var vertices = mesh.vertices.ToArray();
        var mutated = vertices.ToArray();
        mutated[0] += Vector3.One;
        mesh.vertices = mutated;
        var branch = Branch(first);
        var points = branch["points"].AsVector3Array();
        points[0] += Vector3.One;
        branch["points"] = points;
        ulong started = Time.GetTicksUsec();
        var second = KiwiNaturalGenerator.generate("Tree / Oak", settings);
        double elapsed = (Time.GetTicksUsec() - started) / 1000.0;
        Check(Mesh(second).vertices.SequenceEqual(vertices) && Branch(second)["points"].AsVector3Array()[0] == Vector3.Zero,
            "Cached artifacts own independent mesh and graph data");
        var cache = KiwiNaturalGenerator.cache_info();
        Check(cache["bytes"].AsInt64() <= KiwiNaturalGenerator.cache_byte_limit() && cache["entries"].AsInt64() <= 24,
            "Artifact cache stays within its byte and entry budgets");
        using var surface = KiwiModelPrimitives.box(Vector3.One);
        var source = new Settings
        {
            ["growth_path"] = new Vector3[] { new(0, -.2f, 1), new(0, .2f, 1) }, ["growth_surface"] = surface
        };
        var vine = KiwiNaturalGenerator.generate("Plant / Vine", source);
        using var duplicate = surface.copy_mesh();
        source["growth_surface"] = duplicate;
        var repeatedVine = KiwiNaturalGenerator.generate("Plant / Vine", source);
        Check(vine["signature"].Equals(repeatedVine["signature"]) && Mesh(vine).vertices.SequenceEqual(Mesh(repeatedVine).vertices),
            "Cache keys describe the attachment geometry independently of resource identity");

        using var job = new NaturalGenerationJob();
        job.start("Tree / Oak", settings);
        while (!job.complete())
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        Check(Mesh(job.collect()).vertices.SequenceEqual(vertices), "Worker reuses CPU artifacts without rendering access");
        GD.Print($"Warm tree generation took {elapsed:F2} ms with {cache["bytes"]} cached bytes");
    }

    private void Cluster()
    {
        using var session = new KiwiModelSession();
        var group = session.add("Cluster / River stones", new Settings { ["count"] = 5, ["seed"] = 34 }, new Vector3(3, 0, 2));
        string parentId = group.id;
        var child = session.document.components[1];
        string childId = child.id;
        var original = child.mesh!.vertices.ToArray();
        var pose = child.transform;
        Check(session.document.components.Count == 6 && session.document.validate().Length == 0,
            "Clusters generate editable parented components");
        void Regenerate(string label, int seed) => session.action(label, Callable.From(() =>
        {
            group.parameters["seed"] = seed;
            KiwiNaturalCluster.regenerate(session, group);
        }));

        Regenerate("Change cluster", 35);
        var changed = session.document.component(childId);
        Check(changed != null && !changed.mesh!.vertices.SequenceEqual(original),
            "Changing seed retains child identity and updates real geometry");
        session.undo();
        child = session.document.component(childId)!;
        Check(child.mesh!.vertices.SequenceEqual(original) && child.transform == pose, "Undo restores source, geometry and placement together");
        group = session.document.component(parentId)!;
        var edited = child.transform;
        edited.Origin += new Vector3(1, 2, 3);
        child.transform = edited;
        var manual = child.mesh.vertices.ToArray();
        manual[0] += new Vector3(.3f, 0, 0);
        child.mesh.vertices = manual;
        Regenerate("Regenerate with edits", 71);
        Regenerate("Regenerate again", 72);
        var current = session.document.component(childId)!;
        Check(current.transform == edited && current.mesh!.vertices.SequenceEqual(manual), "Repeated regeneration preserves manual overrides");
        const string path = "user://natural_cluster.res";
        var saved = ResourceSaver.Save(session.document, path);
        using var loaded = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
        Check(saved == Error.Ok && loaded != null && loaded.validate().Length == 0 && loaded.component(childId)?.parent_id == parentId,
            "Cluster source and hierarchy survive save and reopen");
        using var constrained = new KiwiModelSession();
        var dense = constrained.add("Cluster / Boulder field", new Settings { ["count"] = 20, ["spread"] = .1, ["spacing"] = 5.0 });
        Check(constrained.document.components.Count == 2 && dense.parameters.TryGetValue("_cluster_warning", out var warning) &&
            warning.AsString().Length != 0, "Impossible spacing warns and avoids overlapping placements");
    }
}
