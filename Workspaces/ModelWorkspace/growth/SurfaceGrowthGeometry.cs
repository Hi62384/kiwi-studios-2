using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class SurfaceGrowthGeometry : RefCounted
{
    private readonly SurfaceGrowthSettings _settings = new();
    private static Settings Dict(GodotObject data, string key) => data.Get(key).AsGodotDictionary();
    private static Variant Get(Settings values, Variant key, Variant fallback = default) => values.TryGetValue(key, out var value) ? value : fallback;
    private static Vector3 GrowthUnit(double x, double y, double z)
    {
        double length = Math.Sqrt(x*x+y*y+z*z);
        return length > 0 && double.IsFinite(length)
            ? new Vector3((float)(x/length),(float)(y/length),(float)(z/length)) : Vector3.Zero;
    }
    private static double GrowthDistance(Vector3 a, Vector3 b)
    {
        double x=(double)a.X-b.X,y=(double)a.Y-b.Y,z=(double)a.Z-b.Z;
        return Math.Sqrt(x*x+y*y+z*z);
    }
    public Transform3D point_frame(GodotObject data, Settings root, Vector3[] positions)
    {
        Vector3I ids = root["triangle"].AsVector3I(); Vector3 bary = root["bary"].AsVector3();
        bool valid = (uint)ids.X < (uint)positions.Length && (uint)ids.Y < (uint)positions.Length && (uint)ids.Z < (uint)positions.Length;
        Vector3 a = valid ? positions[ids.X] : Vector3.Zero, b = valid ? positions[ids.Y] : Vector3.Zero,
            c = valid ? positions[ids.Z] : Vector3.Zero;
        valid &= a.IsFinite() && b.IsFinite() && c.IsFinite();
        double ux=(double)c.X-a.X,uy=(double)c.Y-a.Y,uz=(double)c.Z-a.Z;
        double vx=(double)b.X-a.X,vy=(double)b.Y-a.Y,vz=(double)b.Z-a.Z;
        Vector3 normal = valid ? GrowthUnit(uy*vz-uz*vy,uz*vx-ux*vz,ux*vy-uy*vx) : Vector3.Zero;
        if (!normal.IsFinite() || normal.IsZeroApprox()) normal = Get(root,"normal",Vector3.Up).AsVector3();
        if (!normal.IsFinite() || normal.IsZeroApprox()) normal = Vector3.Up;
        normal = normal.Normalized();
        double dot=vx*normal.X+vy*normal.Y+vz*normal.Z;
        Vector3 tangent = valid ? GrowthUnit(vx-normal.X*dot,vy-normal.Y*dot,vz-normal.Z*dot) : Vector3.Zero;
        if (!tangent.IsFinite() || tangent.IsZeroApprox())
            tangent = (Math.Abs(normal.Y) < .9f ? Vector3.Up : Vector3.Right).Cross(normal);
        tangent = tangent.Normalized();
        float total = bary.X + bary.Y + bary.Z;
        if (!bary.IsFinite() || !float.IsFinite(total) || Math.Abs(total) < 1e-6f) bary = Vector3.One / 3;
        else bary /= total;
        Vector3 position = valid ? a * bary.X + b * bary.Y + c * bary.Z : Get(root,"position",Vector3.Zero).AsVector3();
        if (!position.IsFinite()) position = Vector3.Zero;
        return new Transform3D(new Basis(tangent, normal, tangent.Cross(normal).Normalized()), position);
    }
    public Vector3[] posed_points(GodotObject resource, Skeleton3D? skeleton)
    {
        var data = (KiwiSurfaceGrowthData)resource;
        var source = data.source_points;
        var skin = data.source_skin;
        var weights = data.source_weights;
        if (!GodotObject.IsInstanceValid(skeleton) || skin == null || weights.Count == 0 || data.rigid_bone >= 0) return source;
        var matrices = new Transform3D[skin.GetBindCount()];
        for (int i = 0; i < matrices.Length; i++)
        {
            int bone = skin.GetBindBone(i); StringName name = skin.GetBindName(i);
            if (!name.IsEmpty) bone = skeleton.FindBone(name);
            matrices[i] = bone >= 0 && bone < skeleton.GetBoneCount() ? skeleton.GetBoneGlobalPose(bone) * skin.GetBindPose(i) : Transform3D.Identity;
        }
        var result = new Vector3[source.Length];
        for (int i = 0; i < result.Length; i++)
        {
            if (i >= weights.Count) { result[i] = source[i]; continue; }
            double sum = 0; Vector3 point = Vector3.Zero;
            foreach (var pair in weights[i])
            {
                int bone = pair.Key.AsInt32(); if (bone < 0 || bone >= matrices.Length) continue;
                float weight = pair.Value.AsSingle();
                if (!float.IsFinite(weight) || weight <= 0 || !matrices[bone].IsFinite()) continue;
                var candidate = matrices[bone] * source[i];
                if (!candidate.IsFinite()) continue;
                double next = sum + weight;
                point = point.Lerp(candidate, (float)(weight / next));
                sum = next;
            }
            var posed = sum > 0 && double.IsFinite(sum) ? point : source[i];
            result[i] = posed.IsFinite() ? posed : source[i];
        }
        return result;
    }
    public Settings style(GodotObject data, Settings root)
        => Style(data, root, _settings.root_settings(data, root));
    private Settings Style(GodotObject source, Settings root, Settings basis)
    {
        var data = (KiwiSurfaceGrowthData)source;
        RefreshEffectiveGroom(data);
        string id = root["id"].AsInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var result = data.groom_enabled && data.effective.TryGetValue(id, out var edit)
            ? edit.AsGodotDictionary().Duplicate(true) : new Settings();
        if (data.individual.TryGetValue(id, out var individual))
        {
            // Individual edits normally take precedence over groom layers.
            // During a reset stroke, temporarily mask the affected fields so
            // the live preview matches the result committed on mouse release.
            if (data.groom_enabled && data.pending.TryGetValue(id, out var pending) && pending.AsGodotDictionary().TryGetValue("reset_channel", out var reset))
            {
                using var overrides = individual.AsGodotDictionary().Duplicate(true);
                int channel = Math.Clamp(reset.AsInt32(), 0, ResetChannels.Length - 1);
                int first = channel == 0 ? 1 : channel, last = channel == 0 ? ResetChannels.Length - 1 : channel;
                for (int index = first; index <= last; index++) foreach (string field in ResetChannels[index].Fields) overrides.Remove(field);
                result.Merge(overrides, true);
            }
            else result.Merge(individual.AsGodotDictionary(), true);
            if (data.pending.TryGetValue(id, out var pendingDirect))
            {
                using var dab = pendingDirect.AsGodotDictionary();
                foreach (string field in Get(dab, "_direct_fields", Array.Empty<string>()).AsStringArray())
                    if (dab.TryGetValue(field, out var value)) result[field] = value;
            }
        }
        result["length"] = Math.Max(0, Get(result, "length", Get(basis, "length", .5)).AsDouble());
        result["density"] = Math.Clamp(Get(result, "density", 1.0 / Get(basis, "candidate_multiplier", 2).AsDouble()).AsDouble(), 0, 1);
        return result;
    }

    private static void RefreshEffectiveGroom(KiwiSurfaceGrowthData data)
    {
        if (data.effective_revision != data.revision)
        {
            var effective = data.groom.Duplicate(true);
            void Merge(Settings changes)
            {
                foreach (var pair in changes)
                {
                    using var adjustment = pair.Value.AsGodotDictionary();
                    if (adjustment.TryGetValue("reset_channel", out var reset))
                    {
                        if (effective.TryGetValue(pair.Key, out var previous))
                        {
                            using var previousFields = previous.AsGodotDictionary();
                            int channel = Math.Clamp(reset.AsInt32(), 0, ResetChannels.Length - 1);
                            int first = channel == 0 ? 1 : channel;
                            int last = channel == 0 ? ResetChannels.Length - 1 : channel;
                            for (int index = first; index <= last; index++)
                                foreach (string field in ResetChannels[index].Fields) previousFields.Remove(field);
                            if (previousFields.Count == 0) effective.Remove(pair.Key);
                        }
                        // A later dab can add new fields to the same pending
                        // entry. Apply those after resetting the old channel.
                        if (adjustment.Count == 1) continue;
                    }
                    if (!effective.ContainsKey(pair.Key)) effective[pair.Key] = new Settings();
                    using var entry = effective[pair.Key].AsGodotDictionary();
                    foreach (var field in adjustment)
                        if (field.Key.AsString() is not ("reset_channel" or "_direct_fields")) entry[field.Key] = field.Value;
                }
            }
            foreach (var layer in data.groom_layers)
            {
                if (Get(layer, "enabled", true).AsBool()) Merge(layer["changes"].AsGodotDictionary());
            }
            Merge(data.pending);
            data.effective = effective;
            data.effective_revision = data.revision;
        }
    }

    internal Settings FlattenedGroom(KiwiSurfaceGrowthData data)
    {
        RefreshEffectiveGroom(data);
        return data.effective.Duplicate(true);
    }
    public Vector3 motion_delta(GodotObject resource, Settings root, double t)
    {
        if (!double.IsFinite(t)) return Vector3.Zero;
        var data = (KiwiSurfaceGrowthData)resource;
        string id = root["id"].AsInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var weights = Get(data.motion_weights, id, new Settings()).AsGodotDictionary();
        var guides = data.motion_guides;
        Vector3 result = Vector3.Zero; double total = 0; int accepted = 0;
        foreach (var pair in weights)
        {
            if (accepted >= 4) break;
            if (!guides.ContainsKey(pair.Key)) continue;
            var points = Get(guides[pair.Key].AsGodotDictionary(), "delta_points", Array.Empty<Vector3>()).AsVector3Array();
            if (points.Length < 2 || Array.Exists(points, static point => !point.IsFinite())) continue;
            float weight = pair.Value.AsSingle(); if (!float.IsFinite(weight) || weight <= 0) continue;
            double at = Math.Clamp(t, 0, 1) * (points.Length - 1); int index = Math.Min((int)at, points.Length - 2);
            double next = total + weight;
            var sample = points[index].Lerp(points[index + 1], (float)(at - index));
            result = result.Lerp(sample, (float)(weight / next));
            total = next;
            accepted++;
        }
        var delta = result * (float)Math.Min(1, total / .00001);
        return delta.IsFinite() ? delta : Vector3.Zero;
    }
    public Vector3[] curve(GodotObject resource, Settings root, int segments)
    {
        var data = (KiwiSurfaceGrowthData)resource;
        var basis = _settings.root_settings(data, root); var edit = Style(data, root, basis);
        return Curve(data, root, segments, basis, edit, data.source_points);
    }
    private Vector3[] Curve(GodotObject resource, Settings root, int segments, Settings basis, Settings edit, Vector3[] source)
    {
        var data = (KiwiSurfaceGrowthData)resource;
        float B(string key, double fallback) => (float)Get(basis, key, fallback).AsDouble();
        float E(string key, double fallback) => (float)Get(edit, key, fallback).AsDouble();
        int type = (int)B("type", 0), shape = (int)B("shape", 0), lod = (int)data.lod_detail;
        bool final = data.render_final;
        int count = new[] { 3, 6, 10, 16 }[Math.Clamp((int)B("quality", 1), 0, 3)];
        Vector4 random = root["random"].AsVector4();
        float nominal = E("length", .5);
        float trimFraction = Get(edit, "trim_fraction", 1).AsSingle();
        if (!float.IsFinite(trimFraction)) trimFraction = 1;
        trimFraction = Math.Clamp(trimFraction, 0, 1);
        bool nominalTrim = Get(edit, "trim_nominal", false).AsBool();
        // New plane cuts store the visible nominal length as well as the
        // fraction of the live uncut curve. Legacy cuts keep their old
        // untrimmed length semantics. No baked geometry is required.
        float uncut = nominalTrim && trimFraction > 1e-7f ? nominal / trimFraction : nominal;
        if (!float.IsFinite(uncut)) uncut = nominal;
        float length = uncut * (1 + (random.X * 2 - 1) * B("variation", .25));
        Vector3 direction = Get(edit, "direction", Vector3.Up).AsVector3();
        if (type == 2) length *= (int)B("feather_type", 1) == 0 ? .45f : (int)B("feather_type", 1) == 2 ? 1.5f : 1;
        if (type == 1 && random.W < B("guard_hairs", .12)) length *= 1.6f;
        if (segments > 0) count = segments; else if (final) count = 16; else if (lod > 0) count = Math.Max(2, count / (lod + 1));
        if (!edit.ContainsKey("direction"))
        {
            var frame = point_frame(data, root, source);
            Vector3 preferred = Get(basis, "direction", Vector3.Down).AsVector3(); int mode = (int)B("direction_mode", 0);
            if (mode == 0) direction = Vector3.Up;
            else
            {
                if (mode == 1) preferred = data.source_to_rig.Basis.Inverse() * preferred;
                if (mode == 3) preferred -= frame.Basis.Y * preferred.Dot(frame.Basis.Y);
                direction = Vector3.Up.Lerp(frame.Basis.Inverse() * preferred, Math.Clamp(B("direction_blend", .4), 0, 1)).Normalized();
            }
        }
        direction = (direction + new Vector3(random.Y - .5f, 0, random.Z - .5f) * B("orientation_variation", .15)).Normalized();
        float curl = E("curl", B("curl", shape == 2 || shape == 3 ? 1 : 0)), frequency = E("frequency", B("frequency", 3)), bend = B("curvature", .15);
        Vector3 offset = Get(edit, "offset", Vector3.Zero).AsVector3(); float frizz = E("frizz", B("frizz", 0)), frizzFrequency = B("frizz_frequency", 8);
        if (segments <= 0 && (Math.Abs(curl) > .0001f || frizz > .0001f))
        {
            int quality = final ? 3 : Math.Clamp((int)B("quality", 1) - lod, 0, 3);
            count = Math.Max(count, Math.Min(new[] { 12, 32, 64, 96 }[quality], (int)Math.Ceiling(Math.Max(frequency, frizz > 0 ? frizzFrequency : 0) * new[] { 3, 6, 8, 12 }[quality])));
        }
        var result = new Vector3[count + 1];
        for (int i = 0; i <= count; i++)
        {
            float t = (float)i / count;
            Vector3 point = direction * length * t + new Vector3(0, -bend * length * t * t, 0) + offset * t * t;
            if (shape == 1) point.X += Mathf.Sin(t * Mathf.Pi) * length * bend;
            if (curl != 0) point += new Vector3(Mathf.Sin(t * Mathf.Tau * frequency), 0, shape == 3 ? 1 - Mathf.Cos(t * Mathf.Tau * frequency) : 0) * length * .12f * curl * t;
            if (frizz > 0)
            {
                float phase = random.Z * Mathf.Tau, wave = t * Mathf.Tau * frizzFrequency + phase;
                point += new Vector3(Mathf.Sin(wave) - Mathf.Sin(phase), 0, Mathf.Cos(wave * .83f) - Mathf.Cos(phase * .83f)) * length * frizz * .1f * t;
            }
            if (edit.ContainsKey("clump_target"))
            {
                float clumping = Mathf.SmoothStep(E("clump_start", 0), Math.Max(.001f + E("clump_start", 0), E("clump_end", 1)), t);
                clumping *= Math.Clamp(E("clump", 0) * (1 - E("clump_variation", 0) * random.Y), 0, 1);
                point = point.Lerp(edit["clump_target"].AsVector3() * t, clumping);
            }
            result[i] = point;
        }
        if (!Mathf.IsZeroApprox(curl) || frizz > 0)
        {
            // Preserve the authored tangent of each original segment, not
            // the vector from an already-rescaled previous point.
            Vector3 originalPrevious = result[0];
            for (int i = 1; i < result.Length; i++)
            {
                var current = result[i];
                var directionAlong = GrowthUnit((double)current.X-originalPrevious.X,
                    (double)current.Y-originalPrevious.Y,(double)current.Z-originalPrevious.Z);
                if (directionAlong.IsZeroApprox()) directionAlong = direction.IsZeroApprox() ? Vector3.Up : direction;
                result[i] = result[i - 1] + directionAlong * length / count;
                originalPrevious = current;
            }
        }
        var weights = Get(edit, "guide_weights", new Settings()).AsGodotDictionary().Duplicate();
        string single = Get(edit, "guide", "").AsString(); if (weights.Count == 0 && single.Length > 0) weights[single] = 1.0;
        var guides = data.guides; float total = 0, influence = 0; var blended = new Vector3[result.Length];
        foreach (var pair in weights)
        {
            if (!guides.ContainsKey(pair.Key)) continue;
            var guide = guides[pair.Key].AsGodotDictionary(); var points = guide["points"].AsVector3Array(); float weight = pair.Value.AsSingle();
            float strength = Get(guide, "influence", 1).AsSingle();
            Vector3 angles = Get(guide, "rotation", Vector3.Zero).AsVector3();
            float scale = Get(guide, "length_scale", 1).AsSingle();
            if (points.Length < 2 || Array.Exists(points, static point => !point.IsFinite()) ||
                !float.IsFinite(weight) || weight <= 0 || !float.IsFinite(strength) || !angles.IsFinite() || !float.IsFinite(scale)) continue;
            total += weight;
            float contribution = weight * Math.Clamp(strength, 0, 1);
            influence += contribution;
            if (contribution <= 0) continue;
            var rotation = Basis.FromEuler(angles); scale = Math.Max(.001f, scale);
            for (int i = 0; i < result.Length; i++)
            {
                float at = (float)i / (result.Length - 1) * (points.Length - 1); int index = Math.Min((int)at, points.Length - 2);
                blended[i] += rotation * (points[index].Lerp(points[index + 1], at - index) - points[0]) * scale * contribution;
            }
        }
        if (total > 0 && influence > 0)
        {
            float reference = Get(edit, "trim_guide_reference", uncut).AsSingle();
            float guideScale = nominalTrim && float.IsFinite(reference) && reference > 1e-7f
                ? uncut / reference : 1;
            if (!float.IsFinite(guideScale)) guideScale = 1;
            for (int i = 1; i < result.Length; i++)
                result[i] = result[i].Lerp(blended[i] * guideScale / influence, Math.Clamp(influence / total, 0, 1));
        }
        var trimmed = Get(edit, "trim_curve", Array.Empty<Vector3>()).AsVector3Array();
        if (trimmed.Length > 1)
        {
            double desiredLength = E("length", .5), savedLength = E("trim_length", desiredLength);
            double ratio = savedLength > 0 && double.IsFinite(savedLength) && double.IsFinite(desiredLength)
                ? desiredLength / savedLength : 1;
            float factor = double.IsFinite(ratio) && Math.Abs(ratio) <= float.MaxValue ? (float)ratio : 1;
            for (int i = 0; i < trimmed.Length; i++) trimmed[i] *= factor;
            result = resample_curve(trimmed, count + 1);
        }
        else
        {
            // Keep a plane cut as a fraction of the live curve, rather than
            // freezing its points. Later combing, guide edits and length
            // changes can then continue to shape the cut strand.
            float fraction = trimFraction;
            if (fraction < 1)
            {
                double fullLength = 0;
                for (int i = 1; i < result.Length; i++) fullLength += GrowthDistance(result[i], result[i - 1]);
                double remaining = fullLength * fraction;
                var prefix = new System.Collections.Generic.List<Vector3> { result[0] };
                for (int i = 1; i < result.Length && remaining > 0; i++)
                {
                    double segment = GrowthDistance(result[i], result[i - 1]);
                    if (segment > remaining && segment > 0)
                    { prefix.Add(result[i - 1].Lerp(result[i], (float)(remaining / segment))); break; }
                    prefix.Add(result[i]); remaining -= segment;
                }
                result = resample_curve(prefix.ToArray(), count + 1);
            }
        }
        if (!data.gpu_motion && data.motion_guides.Count > 0)
            for (int i = 1; i < result.Length; i++) result[i] += motion_delta(data, root, (double)i / (result.Length - 1)) * (float)data.motion_influence;
        return result;
    }
    public Vector3[] resample_curve(Vector3[] points, int count)
    {
        if (count <= 0) return Array.Empty<Vector3>();
        var result = new Vector3[count]; if (points.Length == 0) return result;
        if (points.Length == 1) { Array.Fill(result, points[0]); return result; }
        var distances = new double[points.Length]; double length = 0;
        for (int i = 1; i < points.Length; i++) { length += GrowthDistance(points[i], points[i - 1]); distances[i] = length; }
        int segment = 0;
        for (int i = 0; i < count; i++)
        {
            double target = length * i / Math.Max(1, count - 1);
            while (segment < points.Length - 2 && distances[segment + 1] < target) segment++;
            double span = distances[segment + 1] - distances[segment];
            float amount = span > 0 && double.IsFinite(span) ? (float)Math.Clamp((target - distances[segment]) / span, 0, 1) : 0;
            result[i] = points[segment].Lerp(points[segment + 1], amount);
        }
        return result;
    }
    public int cut_plane(GodotObject data, Plane plane, GodotObject? tool = null)
    {
        _settings.prepare_regions(data); var source = data.Get("source_points").AsVector3Array(); int changed = 0;
        var protectedFaces = new System.Collections.Generic.HashSet<int>(data.Get("protected_faces").AsInt32Array());
        var allowed = tool is KiwiGroomTool groomTool && data is KiwiSurfaceGrowthData growth ? groomTool.MaskFor(growth) : null;
        foreach (var row in data.Get("roots").AsGodotArray())
        {
            var root = row.AsGodotDictionary(); var basis = ResolvedSettings(data, root); var edit = Style(data, root, basis);
            if (protectedFaces.Contains(Get(root, "face", -1).AsInt32()) ||
                (allowed != null && !allowed.Contains(root["id"].AsInt64())) || Get(edit, "locked", false).AsBool()) continue;
            var frame = point_frame(data, root, source); var points = Curve(data, root, -1, basis, edit, source);
            var clipped = new System.Collections.Generic.List<Vector3> { Vector3.Zero }; double length = 0;
            for (int i = 1; i < points.Length; i++)
            {
                Vector3? hit = plane.IntersectsSegment(frame * points[i - 1], frame * points[i]);
                if (hit.HasValue)
                {
                    Vector3 point = frame.AffineInverse() * hit.Value; length += GrowthDistance(clipped[^1], point); clipped.Add(point);
                    string id = root["id"].AsInt64().ToString(System.Globalization.CultureInfo.InvariantCulture); var individual = Dict(data, "individual");
                    if (!individual.ContainsKey(id)) individual[id] = new Settings();
                    var target = individual[id].AsGodotDictionary();
                    var oldCurve = Get(edit, "trim_curve", Array.Empty<Vector3>()).AsVector3Array();
                    if (oldCurve.Length > 1)
                        target.Merge(new Settings { ["trim_curve"] = clipped.ToArray(), ["trim_length"] = length, ["length"] = length }, true);
                    else
                    {
                        double fullLength = 0;
                        for (int segment = 1; segment < points.Length; segment++) fullLength += GrowthDistance(points[segment], points[segment - 1]);
                        float previous = Get(edit, "trim_fraction", 1).AsSingle();
                        if (!float.IsFinite(previous)) previous = 1;
                        previous = Math.Clamp(previous, 0, 1);
                        double ratio = fullLength > 0 && double.IsFinite(fullLength) ? Math.Clamp(length / fullLength, 0, 1) : 0;
                        double currentLength = edit["length"].AsDouble();
                        bool alreadyNominal = Get(edit, "trim_nominal", false).AsBool();
                        double uncutLength = alreadyNominal && previous > 1e-7f ? currentLength / previous : currentLength;
                        target["length"] = uncutLength * previous * ratio;
                        target["trim_fraction"] = previous * ratio;
                        target["trim_nominal"] = true;
                        if (!target.ContainsKey("trim_guide_reference"))
                            target["trim_guide_reference"] = uncutLength;
                    }
                    changed++; break;
                }
                length += GrowthDistance(points[i - 1], points[i]); clipped.Add(points[i]);
            }
        }
        data.Set("revision", data.Get("revision").AsInt64() + 1); return changed;
    }
}
