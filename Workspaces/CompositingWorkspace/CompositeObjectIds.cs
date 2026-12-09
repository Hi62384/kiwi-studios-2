using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

internal static class CompositeObjectIds
{
    internal const string Layout = "object_id_rgb24";

    internal static Dictionary<string, int> Palette(IEnumerable<ActorData> actors)
        => Palette(actors.Select(source => source.id));

    internal static Dictionary<string, int> Palette(IEnumerable<string> identities)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        var used = new HashSet<int> { 0 };
        foreach (string actor in identities.Where(id => id.Length > 0)
                     .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(actor));
            int id = hash[0] | hash[1] << 8 | hash[2] << 16;
            while (!used.Add(id)) id = (id + 1) & 0xFFFFFF;
            result.Add(actor, id);
        }
        return result;
    }

    internal static Color Encode(int id) => new((id & 255) / 255f, (id >> 8 & 255) / 255f, (id >> 16 & 255) / 255f);

    internal static int Decode(float red, float green, float blue)
    {
        static int Channel(float value) => Math.Clamp(Mathf.RoundToInt(value * 255), 0, 255);
        return Channel(red) | Channel(green) << 8 | Channel(blue) << 16;
    }

    internal static int ForGeometry(GeometryInstance3D geometry, IReadOnlyDictionary<string, int> ids)
    {
        string? owner = ActorFor(geometry)?.actor?.id;
        return owner != null && ids.TryGetValue(owner, out int id) ? id : 0;
    }

    internal static ActorRuntime? ActorFor(Node geometry)
    {
        for (Node? parent = geometry; parent != null; parent = parent.GetParent())
            if (parent is ActorRuntime { actor: not null } runtime) return runtime;
        return null;
    }
}
