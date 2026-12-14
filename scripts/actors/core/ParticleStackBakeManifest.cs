using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

// A version-2 manifest references each CPU cache and one compiled event
// schedule exactly once. Other layers keep their existing evaluators;
// native GPU replay and group physics are not mislabelled state captures.
[GlobalClass]
public partial class ParticleStackBakeManifest : Resource
{
    [Export] public int version { get; set; } = 1;
    [Export] public string actor_id { get; set; } = "";
    [Export] public string dependency { get; set; } = "";
    [Export] public double from { get; set; }
    [Export] public double to { get; set; }
    [Export] public bool base_emitter { get; set; }
    [Export] public string graph_mode { get; set; } = "";
    [Export] public Settings layers { get; set; } = new();
    [Export] public Settings bakes { get; set; } = new();
    [Export] public Settings graph_bake { get; set; } = new();

    internal static bool CanCapture(Settings stack)
    {
        if (Eligible(stack).Length > 0) return true;
        using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        using var nodes = ParticleCueGraph.Nodes(graph);
        return nodes.Count > 0;
    }

    internal static Settings PrepareGraph(Settings stack)
    {
        using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        using var nodes = ParticleCueGraph.Nodes(graph);
        if (nodes.Count == 0) return new Settings();
        var bake = ParticleCueGraph.Bake(graph);
        using var check = graph.Duplicate(false);
        check[ParticleCueGraph.BakeProperty] = bake;
        if (ParticleCueGraph.HasCurrentBake(check)) return bake;
        bake.Dispose();
        throw new InvalidOperationException("The event schedule cannot be baked within the supported graph limits.");
    }

    internal static long GraphBytes(Settings bake) => bake.Count == 0 ? 0 : GD.VarToBytes(bake).LongLength;

    internal static bool IsSnapshot(Settings row) =>
        row.GetValueOrDefault("render_mode", 0).AsInt32() == 0 &&
        row.GetValueOrDefault("backend", 0).AsInt32() == 1;

    internal static string[] Eligible(Settings stack)
    {
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        var eligible = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in stack.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray())
        {
            if (!seen.Add(id)) continue;
            if (seen.Count > ParticleEmitterStack.MaximumEmitters) break;
            if (!rows.TryGetValue(id, out var raw) || raw.VariantType != Variant.Type.Dictionary) continue;
            using var row = raw.AsGodotDictionary();
            if (IsSnapshot(row)) eligible.Add(id);
        }
        return eligible.ToArray();
    }

    internal static string Mode(Settings row, bool canvas)
    {
        int mode = row.GetValueOrDefault("render_mode", 0).AsInt32();
        if (mode == ParticleBolt.LayerKind) return "Procedural lightning / timeline";
        if (mode is 1 or 2) return "Procedural wave / timeline";
        int backend = row.GetValueOrDefault("backend", 0).AsInt32();
        if (backend == 1) return "CPU motion cache";
        if (backend == 2 && !canvas) return "Historical timeline / group physics";
        return "Native GPU replay (bounded)";
    }

    internal static ParticleStackBakeManifest Create(string id, Settings stack, bool canvas, string signature,
        double start, double end, IReadOnlyDictionary<string, ParticleCpuBake> captured, Settings? preparedGraph = null)
    {
        using var bakedGraph = preparedGraph?.Duplicate(true) ?? PrepareGraph(stack);
        if (GraphBytes(bakedGraph) + captured.Values.Sum(item => (long)item.payload.Length) > ParticleCpuBake.MaximumBytes)
            throw new InvalidOperationException("Event and motion caches exceed the shared 8 MiB stack budget.");
        var manifest = new ParticleStackBakeManifest
        {
            version = 2, actor_id = id, dependency = signature, from = start, to = end,
            base_emitter = stack.GetValueOrDefault("base_enabled", true).AsBool()
        };
        manifest.graph_bake = bakedGraph.Duplicate(true);
        manifest.graph_mode = bakedGraph.Count == 0 ? "No event graph" : "Baked event schedule (scene sources remain live)";
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        foreach (string layer in stack.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray().Distinct().Take(ParticleEmitterStack.MaximumEmitters))
        {
            if (!rows.TryGetValue(layer, out var raw) || raw.VariantType != Variant.Type.Dictionary) continue;
            using var row = raw.AsGodotDictionary();
            bool cached = captured.TryGetValue(layer, out var bake);
            using var info = new Settings
            {
                ["title"] = row.GetValueOrDefault("title", layer).AsString(), ["mode"] = Mode(row, canvas),
                ["captured"] = cached, ["bytes"] = cached ? bake!.payload.Length : 0,
                ["fog_target"] = row.GetValueOrDefault("cpu_fog_actor", "").AsString()
            };
            manifest.layers[layer] = info;
            if (cached) manifest.bakes[layer] = bake!;
        }
        return manifest;
    }

    // Validate every cache before making any change. A manifest belongs to
    // its original scene actor and simulation fingerprint; it is not a
    // portable arbitrary-state particle preset.
    internal bool TryAttach(Settings stack, string id, string signature)
    {
        if (version is not (1 or 2) || actor_id != id || id.Length == 0 || dependency.Length == 0 ||
            dependency != signature || !double.IsFinite(from) || !double.IsFinite(to) ||
            to <= from || to - from > ParticleCpuBake.MaximumDuration) return false;
        string[] expected = Eligible(stack);
        if (bakes.Count != expected.Length || version == 1 && expected.Length == 0) return false;
        using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        using var nodes = ParticleCueGraph.Nodes(graph);
        using var candidateGraph = graph.Duplicate(false);
        long bytes = 0;
        if (version == 2)
        {
            if ((nodes.Count > 0) != (graph_bake.Count > 0) || expected.Length == 0 && graph_bake.Count == 0) return false;
            if (graph_bake.Count > 0)
            {
                candidateGraph[ParticleCueGraph.BakeProperty] = graph_bake;
                if (!ParticleCueGraph.HasCurrentBake(candidateGraph) || (bytes = GraphBytes(graph_bake)) > ParticleCpuBake.MaximumBytes) return false;
            }
        }
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        foreach (string layer in expected)
        {
            if (!bakes.TryGetValue(layer, out var raw) || raw.VariantType != Variant.Type.Object ||
                raw.AsGodotObject() is not ParticleCpuBake bake ||
                bake.dependency != dependency || bake.from != from || bake.to != to || !bake.ValidLayout() ||
                (bytes += bake.payload.Length) > ParticleCpuBake.MaximumBytes) return false;
        }
        // Only after every CPU layout and compiled graph has validated do
        // we attach anything. Existing v1 manifests retain their old behavior.
        if (version == 2 && graph_bake.Count > 0)
        {
            using var copy = graph_bake.Duplicate(true);
            graph[ParticleCueGraph.BakeProperty] = copy;
            stack["graph"] = graph;
        }
        foreach (string layer in expected)
        {
            using var row = rows[layer].AsGodotDictionary();
            row[ParticleCpuBake.Field] = bakes[layer];
        }
        return true;
    }
}
