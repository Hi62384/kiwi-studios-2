using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal static class ParticleLinkedSubgraph
{
    internal const string MissingSource = "!missing-scene-source";
    internal const string MarkerField = "marker_bindings";
    internal static long Revision { get; private set; }
    internal static void Updated() => Revision++;

    private static string ResolvePath(string path)
    {
        if (path.StartsWith("uid://", StringComparison.Ordinal))
        {
            long id = ResourceUid.TextToId(path);
            if (ResourceUid.HasId(id)) path = ResourceUid.GetIdPath(id);
        }
        return ProjectAssetReference.Resolve(path, ProjectAssetReference.Root());
    }

    internal static string Identity(string path) => path.Length == 0 ? "" : ResolvePath(path);

    internal static ParticleEventGraphAsset? Load(string path)
    {
        path = ResolvePath(path);
        if (path.Length == 0 || !Godot.FileAccess.FileExists(path)) return null;
        using var file = ResourceLoader.Load<ParticleEventGraphAsset>(ProjectSettings.LocalizePath(path), cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        return file?.Resolve();
    }

    internal static string Field(bool source) => source ? "scene_bindings" : "emitter_bindings";

    internal static Settings Bindings(Settings node, bool source) => Bindings(node, Field(source));

    internal static Settings Bindings(Settings node, string field)
    {
        var value = node.GetValueOrDefault(field);
        return value.VariantType == Variant.Type.Dictionary ? value.AsGodotDictionary() : new Settings();
    }

    // Resource wires are resolved by every graph consumer (including validation,
    // signatures and secondary-route collection), not just live event compilation.
    internal static Dictionary<(string, int), ParticleCueGraph.Edge> ValidInputs(Settings graph, Settings nodes)
    {
        var accepted = new List<ParticleCueGraph.Edge>();
        foreach (var edge in ParticleCueGraph.Edges(graph))
            if (ParticleCueGraph.CanConnect(nodes, accepted, edge)) accepted.Add(edge);
        return accepted.ToDictionary(edge => (edge.To, edge.Input));
    }

    internal static string EffectivePath(Settings nodes, IReadOnlyDictionary<(string, int), ParticleCueGraph.Edge> inputs,
        string id, string fallback)
    {
        if (!inputs.TryGetValue((id, 15), out var edge)) return fallback;
        for (int depth = 0; depth < ParticleCueGraph.MaximumNodes; depth++)
        {
            if (!nodes.TryGetValue(edge.From, out var raw) || raw.VariantType != Variant.Type.Dictionary) return "";
            using var row = raw.AsGodotDictionary();
            int kind = row.GetValueOrDefault("kind", -1).AsInt32();
            if (kind == ParticleCueGraph.GraphResourceReferenceKind)
                return row.GetValueOrDefault("resource_path", "").AsString();
            if (kind != ParticleCueGraph.ResourceRerouteKind || !inputs.TryGetValue((edge.From, 0), out edge)) return "";
        }
        return "";
    }

    internal static Settings Match(Settings expected, IReadOnlyDictionary<string, string> candidates, string fallback)
    {
        var result = new Settings();
        foreach (var (key, title) in expected)
        {
            string original = key.AsString(), name = title.AsString();
            if (candidates.ContainsKey(original)) { result[original] = original; continue; }
            var matches = candidates.Where(pair => pair.Value.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            result[original] = matches.Length == 1 ? matches[0].Key : fallback;
        }
        return result;
    }

    internal static bool Acyclic(Settings graph, string destination = "")
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (destination.Length > 0) visited.Add(Identity(destination));
        int remaining = ParticleCueGraph.MaximumLinkedNodes;
        return Acyclic(graph, visited, ref remaining);
    }

    private static bool Acyclic(Settings graph, HashSet<string> parents, ref int remaining)
    {
        using var nodes = ParticleCueGraph.Nodes(graph);
        remaining -= nodes.Count;
        if (remaining < 0) return false;
        var inputs = ValidInputs(graph, nodes);
        foreach (var (id, value) in nodes)
        {
            if (value.VariantType != Variant.Type.Dictionary) continue;
            using var node = value.AsGodotDictionary();
            if (node.GetValueOrDefault("kind", -1).AsInt32() != ParticleCueGraph.LinkedGraphKind) continue;
            string path = EffectivePath(nodes, inputs, id.AsString(), node.GetValueOrDefault("graph_path", "").AsString());
            var identity = Identity(path);
            if (identity.Length == 0) continue;
            if (parents.Count >= 8 || !parents.Add(identity)) return false;
            using var child = Load(path);
            if (child != null && !Acyclic(child.graph, parents, ref remaining)) return false;
            parents.Remove(identity);
        }
        return true;
    }

    internal static void WriteBindings(BinaryWriter input, Settings node)
    {
        foreach (bool source in new[] { false, true })
        {
            using var bindings = Bindings(node, source);
            input.Write(bindings.Count);
            foreach (var (key, value) in bindings.OrderBy(pair => pair.Key.AsString(), StringComparer.Ordinal))
            {
                input.Write(key.AsString());
                input.Write(value.AsString());
            }
        }
        using var markers = Bindings(node, MarkerField);
        if (markers.Count == 0) return;
        input.Write(MarkerField);
        input.Write(markers.Count);
        foreach (var (key, value) in markers.OrderBy(pair => pair.Key.AsString(), StringComparer.Ordinal))
        {
            input.Write(key.AsString());
            input.Write(value.AsString());
        }
    }
}
