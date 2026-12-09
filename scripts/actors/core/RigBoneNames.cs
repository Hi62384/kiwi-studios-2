using System;
using System.Linq;

// Shared matching for rig pose and scene animation transfer. Never remove side
// indicators: an uncertain match is safer left for the user to choose.
internal static class RigBoneNames
{
    internal static string Normalized(string name)
    {
        name = name.Trim();
        int separator = Math.Max(Math.Max(name.LastIndexOf(':'), name.LastIndexOf('/')), name.LastIndexOf('|'));
        if (separator >= 0) name = name[(separator + 1)..];
        if (name.StartsWith("mixamorig", StringComparison.OrdinalIgnoreCase)) name = name[9..];
        // Common FBX/3ds Max Biped prefix. Strip only the literal skeleton
        // prefix so names such as Bip01_L_UpperArm normalize to the same
        // anatomy as upperarm.L without removing a meaningful body segment.
        if (name.StartsWith("Bip001", StringComparison.OrdinalIgnoreCase)) name = name[6..];
        else if (name.StartsWith("Bip01", StringComparison.OrdinalIgnoreCase)) name = name[5..];
        // Blender's deform-bone prefix is a role marker, not anatomy.
        if (name.StartsWith("DEF-", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("DEF_", StringComparison.OrdinalIgnoreCase)) name = name[4..];

        // Treat explicit left/right prefixes and suffixes as equivalent (e.g.
        // LeftHand, hand_left and hand.L). A bare initial or final letter is a
        // side marker only when separated, so "leg" and "tail" stay intact.
        var parts = name.Split(new[] { '_', '-', '.', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        string side = "";
        if (parts.Length > 1 && Side(parts[0]) is { Length: > 0 } leading)
        {
            side = leading;
            parts = parts.Skip(1).ToArray();
        }
        else if (parts.Length > 1 && Side(parts[^1]) is { Length: > 0 } trailing)
        {
            side = trailing;
            parts = parts.Take(parts.Length - 1).ToArray();
        }
        else if (parts.Length > 2 && parts[^1].All(char.IsDigit) &&
                 Side(parts[^2]) is { Length: > 0 } beforeIndex)
        {
            // Blender can append a duplicate index after the side suffix,
            // e.g. finger.L.001. Preserve the index to avoid conflating bones.
            side = beforeIndex;
            parts = parts.Take(parts.Length - 2).Append(parts[^1]).ToArray();
        }
        string key = new(string.Concat(parts).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        if (side.Length == 0)
        {
            if (key.StartsWith("left", StringComparison.Ordinal) && key.Length > 4) { side = "left"; key = key[4..]; }
            else if (key.StartsWith("right", StringComparison.Ordinal) && key.Length > 5) { side = "right"; key = key[5..]; }
            else if (key.EndsWith("left", StringComparison.Ordinal) && key.Length > 4) { side = "left"; key = key[..^4]; }
            else if (key.EndsWith("right", StringComparison.Ordinal) && key.Length > 5) { side = "right"; key = key[..^5]; }
        }
        // DCCs commonly pad numbered bone segments differently (spine.001
        // versus spine1). Preserve the number itself and let the callers'
        // uniqueness checks reject any aliases that become ambiguous.
        var normalized = new System.Text.StringBuilder(key.Length);
        for (int index = 0; index < key.Length;)
        {
            if (!char.IsDigit(key[index])) { normalized.Append(key[index++]); continue; }
            int end = index;
            while (end < key.Length && char.IsDigit(key[end])) end++;
            int first = index;
            while (first < end - 1 && key[first] == '0') first++;
            normalized.Append(key, first, end - first);
            index = end;
        }
        key = normalized.ToString();
        // Animal templates use the word order "leg_upper" / "leg_lower",
        // while common DCC skeletons use "thigh" / "shin". Canonicalize only
        // the leading anatomical phrase and retain any segment ordinal and
        // side suffix so front/rear legs and repeated segments stay distinct.
        if (key.StartsWith("legupper", StringComparison.Ordinal)) key = "thigh" + key[8..];
        else if (key.StartsWith("leglower", StringComparison.Ordinal)) key = "shin" + key[8..];
        else if (key.StartsWith("upperleg", StringComparison.Ordinal)) key = "thigh" + key[8..];
        else if (key.StartsWith("lowerleg", StringComparison.Ordinal)) key = "shin" + key[8..];
        else if (key.StartsWith("upleg", StringComparison.Ordinal)) key = "thigh" + key[5..];
        else if (key.StartsWith("lowleg", StringComparison.Ordinal)) key = "shin" + key[6..];
        else if (key.StartsWith("calf", StringComparison.Ordinal)) key = "shin" + key[4..];
        else if (key.StartsWith("thighbone", StringComparison.Ordinal)) key = "thigh" + key[9..];
        else if (key.StartsWith("shinbone", StringComparison.Ordinal)) key = "shin" + key[8..];
        else if (key.StartsWith("toebase", StringComparison.Ordinal)) key = "toe" + key[7..];
        else if (key.StartsWith("upperarm", StringComparison.Ordinal)) key = "arm" + key[8..];
        else if (key.StartsWith("uparm", StringComparison.Ordinal)) key = "arm" + key[5..];
        else if (key.StartsWith("armupper", StringComparison.Ordinal)) key = "arm" + key[8..];
        else if (key.StartsWith("lowerarm", StringComparison.Ordinal)) key = "forearm" + key[8..];
        else if (key.StartsWith("lowarm", StringComparison.Ordinal)) key = "forearm" + key[6..];
        else if (key.StartsWith("armlower", StringComparison.Ordinal)) key = "forearm" + key[8..];
        // Match a small set of widely used anatomical synonyms. Callers only
        // use aliases that are unique on both rigs, so duplicate or ambiguous
        // skeleton layouts remain available for explicit mapping.
        key = key switch
        {
            "hips" or "hip" or "pelvisbone" => "pelvis",
            "upperarm" or "uparm" or "armupper" => "arm",
            "lowerarm" or "lowarm" or "armlower" => "forearm",
            "wrist" or "palm" => "hand",
            "upperleg" or "upleg" or "thighbone" => "thigh",
            "lowerleg" or "lowleg" or "calf" or "shinbone" => "shin",
            "ankle" => "foot",
            "toebase" or "toes" => "toe",
            "cranium" => "head",
            "collar" => "clavicle",
            _ => key
        };
        return key.Length == 0 ? "" : key + side;
    }

    private static string Side(string part) => part.ToLowerInvariant() switch
    {
        "l" or "left" => "left",
        "r" or "right" => "right",
        _ => ""
    };
}
