using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

// A manifest references each CPU cache exactly once. Other layers keep
// their existing evaluators: it never pretends GPU replay or group physics
// is a particle state capture. The cache budget is shared across the stack.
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
        double start, double end, IReadOnlyDictionary<string, ParticleCpuBake> captured)
    {
        var manifest = new ParticleStackBakeManifest
        {
            actor_id = id, dependency = signature, from = start, to = end,
            base_emitter = stack.GetValueOrDefault("base_enabled", true).AsBool()
        };
        using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        using var nodes = ParticleCueGraph.Nodes(graph);
        manifest.graph_mode = nodes.Count == 0 ? "No event graph" :
            ParticleCueGraph.HasCurrentBake(graph) ? "Baked event schedule" : "Live event schedule";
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
        if (version != 1 || actor_id != id || id.Length == 0 || dependency.Length == 0 ||
            dependency != signature || !double.IsFinite(from) || !double.IsFinite(to) ||
            to <= from || to - from > ParticleCpuBake.MaximumDuration) return false;
        string[] expected = Eligible(stack);
        if (expected.Length == 0 || bakes.Count != expected.Length) return false;
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        long bytes = 0;
        foreach (string layer in expected)
        {
            if (!bakes.TryGetValue(layer, out var raw) || raw.VariantType != Variant.Type.Object ||
                raw.AsGodotObject() is not ParticleCpuBake bake ||
                bake.dependency != dependency || bake.from != from || bake.to != to || !bake.ValidLayout() ||
                (bytes += bake.payload.Length) > ParticleCpuBake.MaximumBytes) return false;
        }
        foreach (string layer in expected)
        {
            using var row = rows[layer].AsGodotDictionary();
            row[ParticleCpuBake.Field] = bakes[layer];
        }
        return true;
    }
}
