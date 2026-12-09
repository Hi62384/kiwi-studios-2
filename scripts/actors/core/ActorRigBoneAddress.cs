using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using GArray = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

/// <summary>Stable scene-animation addressing for rig bones, with legacy index compatibility.</summary>
internal static class ActorRigBoneAddress
{
    internal static string Key(GArray bones, int index)
    {
        if ((uint)index >= (uint)bones.Count) return index.ToString(CultureInfo.InvariantCulture);
        using var bone = bones[index].AsGodotDictionary();
        string id = bone.GetValueOrDefault("id", "").AsString();
        return id.Length > 0 ? id : index.ToString(CultureInfo.InvariantCulture);
    }

    internal static int Index(GArray bones, string key)
    {
        for (int i = 0; i < bones.Count; i++)
        {
            using var bone = bones[i].AsGodotDictionary();
            if (bone.GetValueOrDefault("id", "").AsString() == key && key.Length > 0) return i;
        }
        return int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int index) &&
            (uint)index < (uint)bones.Count ? index : -1;
    }

    internal static string[] Path(GArray bones, int index, string channel) =>
        new[] { "bone_poses", Key(bones, index), channel };

    internal static Settings Pose(GArray bones, Settings poses, int index)
    {
        string id = Key(bones, index);
        string numeric = index.ToString(CultureInfo.InvariantCulture);
        Settings? stable = poses.TryGetValue(id, out var value) && value.VariantType == Variant.Type.Dictionary
            ? value.AsGodotDictionary() : null;
        Settings? legacy = id != numeric && poses.TryGetValue(numeric, out value) && value.VariantType == Variant.Type.Dictionary
            ? value.AsGodotDictionary() : null;
        Settings definition = (uint)index < (uint)bones.Count ? bones[index].AsGodotDictionary() : new Settings();
        if (stable == null && legacy == null) return definition;
        var chosen = stable ?? legacy!;
        if (chosen.ContainsKey("position") && chosen.ContainsKey("rotation") && chosen.ContainsKey("scale")) return chosen;
        // Stable-addressed tracks can contain only the edited channel while
        // an older scene still stores the other channels under the old index.
        // Overlay both on the rig's initial pose without mutating scene data.
        var combined = definition.Duplicate();
        if (legacy != null) combined.Merge(legacy, true);
        if (stable != null) combined.Merge(stable, true);
        return combined;
    }

    internal static bool HasTrack(Resource actor, string[] path, bool requireKeys = false)
    {
        foreach (var item in actor.Get("animation_tracks").AsGodotArray())
        {
            var track=item.As<Resource>();
            if(requireKeys&&track.Get("keys").AsGodotArray().Count==0)continue;
            var candidate = track.Get("path").AsStringArray();
            if (candidate.Length != path.Length) continue;
            bool same = true;
            for (int i = 0; i < path.Length; i++) if (candidate[i] != path[i]) { same = false; break; }
            if (same) return true;
        }
        return false;
    }

    internal static string[] ReadPath(Resource actor, GArray bones, int index, string channel)
    {
        var stable = Path(bones, index, channel);
        var legacy = new[] { "bone_poses", index.ToString(CultureInfo.InvariantCulture), channel };
        bool stableExists=false,legacyExists=false,legacyHasKeys=false;
        foreach(var item in actor.Get("animation_tracks").AsGodotArray())
        {
            var track=item.As<Resource>();var candidate=track.Get("path").AsStringArray();
            if(candidate.Length!=3||candidate[0]!="bone_poses"||candidate[2]!=channel)continue;
            bool isStable=candidate[1]==stable[1],isLegacy=candidate[1]==legacy[1];
            if(!isStable&&!isLegacy)continue;
            bool hasKeys=track.Get("keys").AsGodotArray().Count>0;
            if(isStable){stableExists=true;if(hasKeys)return stable;}
            if(isLegacy){legacyExists=true;legacyHasKeys|=hasKeys;}
        }
        if(legacyHasKeys)return legacy;
        return stableExists||!legacyExists?stable:legacy;
    }

    internal static Settings NormalizePoses(GArray bones, Settings poses)
    {
        var result = poses.Duplicate(true);
        for (int i = 0; i < bones.Count; i++)
        {
            string key = Key(bones, i);
            string numeric = i.ToString(CultureInfo.InvariantCulture);
            if (key == numeric || result.ContainsKey(key) || !result.ContainsKey(numeric)) continue;
            result[key] = result[numeric];
            result.Remove(numeric);
        }
        return result;
    }

    internal static GArray EnsureIds(GArray source, string scope)
    {
        var bones = source.Duplicate(true);
        var paths = new string[bones.Count]; var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < bones.Count; i++)
        {
            var hierarchy = new Stack<string>(); var seen = new HashSet<int>(); int index = i;
            while (index >= 0 && index < bones.Count && seen.Add(index))
            {
                using var bone = bones[index].AsGodotDictionary();
                string name = bone.GetValueOrDefault("name", "").AsString();
                var rest = bone.GetValueOrDefault("rest", Transform3D.Identity).AsTransform3D();
                double length = bone.GetValueOrDefault("length", .25).AsDouble();
                static string Number(float value) => value.ToString("R", CultureInfo.InvariantCulture);
                string restKey = string.Join(",", new[]
                {
                    rest.Origin.X, rest.Origin.Y, rest.Origin.Z,
                    rest.Basis.X.X, rest.Basis.X.Y, rest.Basis.X.Z,
                    rest.Basis.Y.X, rest.Basis.Y.Y, rest.Basis.Y.Z,
                    rest.Basis.Z.X, rest.Basis.Z.Y, rest.Basis.Z.Z
                }.Select(Number));
                string segment = $"{name.Length.ToString(CultureInfo.InvariantCulture)}:{name}|{restKey}|{Number((float)length)}";
                hierarchy.Push(segment);
                index = bone.GetValueOrDefault("parent", -1).AsInt32();
            }
            paths[i] = scope + "/" + string.Join("/", hierarchy);
            counts[paths[i]] = counts.GetValueOrDefault(paths[i]) + 1;
        }
        var existingIds = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < bones.Count; i++)
        {
            using var bone = bones[i].AsGodotDictionary();
            string id = bone.GetValueOrDefault("id", "").AsString();
            if (id.Length > 0) existingIds[id] = existingIds.GetValueOrDefault(id) + 1;
        }
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        // Reserve every unique authored ID before assigning generated IDs.
        // Otherwise a generated ID encountered earlier in the array could
        // steal a later bone's explicit identity and break its keyed tracks.
        var reservedIds = existingIds.Where(pair => pair.Value == 1).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        string StableId(string identity) => "bone_" + Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
        for (int i = 0; i < bones.Count; i++)
        {
            using var bone = bones[i].AsGodotDictionary();
            string id = bone.GetValueOrDefault("id", "").AsString();
            if (id.Length > 0 && existingIds.GetValueOrDefault(id) == 1 && usedIds.Add(id)) continue;
            // Rest-space identity keeps same-named siblings stable if their
            // serialized bone array is reordered. Exact duplicate bones have
            // no authored distinction, so use their current index only as a
            // deterministic tie-breaker for that genuinely ambiguous case.
            string identity = counts[paths[i]] > 1
                ? paths[i] + "#indistinguishable:" + i.ToString(CultureInfo.InvariantCulture)
                : paths[i];
            string generated = StableId(identity);
            int collision = 0;
            while (reservedIds.Contains(generated) || !usedIds.Add(generated))
                generated = StableId(identity + "#collision:" + (++collision).ToString(CultureInfo.InvariantCulture));
            bone["id"] = generated;
        }
        return bones;
    }
}
