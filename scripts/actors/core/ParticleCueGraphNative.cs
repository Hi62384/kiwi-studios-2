using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal sealed partial class ParticleCueGraph
{
    internal static bool SupportsSubEmitters => RenderingServer.GetCurrentRenderingMethod() != "gl_compatibility";
    internal static readonly string[] SubEmitterTriggers = { "Interval", "On death", "On collision", "On spawn" };

    internal readonly record struct NativeLink(string Source, string Target,
        ParticleProcessMaterial.SubEmitterModeEnum Mode, int Count, float Interval, bool InheritVelocity);

    internal static NativeLink[] NativeLinks(Settings graph)
    {
        var result = new List<NativeLink>();
        int remaining = MaximumLinkedNodes;
        var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Collect(graph, value => value, parents, ref remaining, result);
        return result.ToArray();
    }

    private static void Collect(Settings graph, Func<string, string> map, HashSet<string> parents,
        ref int remaining, List<NativeLink> result)
    {
        using var nodes = Nodes(graph);
        foreach (var entry in nodes.OrderBy(entry => entry.Key.AsString(), StringComparer.Ordinal).Take(MaximumNodes))
        {
            if (remaining-- <= 0) return;
            if (entry.Value.VariantType != Variant.Type.Dictionary) continue;
            using var data = entry.Value.AsGodotDictionary();
            int kind = data.GetValueOrDefault("kind", 0).AsInt32();
            if (kind == LinkedGraphKind)
            {
                string path = data.GetValueOrDefault("graph_path", "").AsString();
                string identity = ParticleLinkedSubgraph.Identity(path);
                if (identity.Length == 0 || parents.Count >= 8 || !parents.Add(identity)) continue;
                try
                {
                    using var child = ParticleLinkedSubgraph.Load(path);
                    if (child == null) continue;
                    using var bindings = ParticleLinkedSubgraph.Bindings(data, false);
                    Collect(child.graph, original => map(bindings.GetValueOrDefault(original, "").AsString()),
                        parents, ref remaining, result);
                }
                finally { parents.Remove(identity); }
                continue;
            }
            if (kind != NativeSubEmitterKind) continue;
            string source = map(data.GetValueOrDefault("source_emitter", "").AsString());
            string target = map(data.GetValueOrDefault("emitter", "").AsString());
            if (source.Length == 0 || target.Length == 0 || source == target) continue;
            int mode = Math.Clamp(data.GetValueOrDefault("trigger", 4).AsInt32(), 1, 4);
            int count = Math.Clamp(data.GetValueOrDefault("count", 1).AsInt32(), 1, 32);
            float interval = Math.Clamp((float)Finite(data.GetValueOrDefault("seconds", .15).AsDouble(), .15), .0167f, 60);
            result.Add(new NativeLink(source, target, (ParticleProcessMaterial.SubEmitterModeEnum)mode,
                count, interval, data.GetValueOrDefault("inherit_velocity", false).AsBool()));
        }
    }
}
