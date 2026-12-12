using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using Geometry = ModelNaturalGeometry;

public partial class ModelNaturalGenerator
{
    private static void Branch(Build build, Settings p, string id, string parent, Vector3 origin, Vector3 direction, float length, float radius, int level, string name)
    {
        // GDScript hash() exposes the unsigned 32-bit hash as a positive int64.
        // Sign-extending the C# int changes the random stream for half the IDs.
        if (build.Stop()) return; using var rng = new RandomNumberGenerator { Seed = unchecked((uint)GD.Hash(new Godot.Collections.Array { p["seed"], id })) };
        var overrides = p.TryGetValue("branch_overrides", out var all) ? all.AsGodotDictionary() : new Settings(); var local = overrides.TryGetValue(id, out var found) ? found.AsGodotDictionary() : new Settings(); if (local.TryGetValue("pruned", out var pruned) && pruned.AsBool()) return;
        direction = Basis.FromEuler((local.TryGetValue("rotation", out var r) ? r.AsVector3() : Vector3.Zero) * Mathf.Pi / 180) * direction; length *= Mathf.Clamp(F(local, "length", 1), .05f, 3); radius *= Mathf.Clamp(F(local, "radius", 1), .1f, 2);
        var junction = Geometry.Junction(build.Mesh, build.Graph, parent, origin, direction, length); if (junction.Count > 0) origin = junction["point"].AsVector3() + direction * radius * .3f;
        var path = new Vector3[9]; var radii = new float[9]; Vector3 sideways = direction.Cross(Vector3.Up).Normalized();
        for (int i = 0; i <= 8; i++) { float t = i / 8f, bend = F(p, "curve") * length * Mathf.Sin(t * Mathf.Pi * .5f); path[i] = origin + direction * length * t + sideways * bend + Vector3.Up * (length * .22f * Mathf.Sin(t * Mathf.Pi) - F(p, "droop") * length * t * t); radii[i] = Mathf.Max(.001f, radius * (1 - F(p, "taper") * t)); }
        var topology = Geometry.Tube(build.Mesh, path, radii, I(p, "segments")); Geometry.Stitch(build.Mesh, junction, topology, (path[1] - path[0]).Normalized());
        build.Graph.Add(new Settings { ["id"] = id, ["parent"] = parent, ["points"] = path, ["radii"] = radii, ["level"] = level, ["topology"] = topology, ["joined"] = junction.Count > 0 });
        if (level < I(p, "levels"))
        {
            int count = Math.Max(2, I(p, "branches") / (int)Math.Pow(2, level + 1));
            for (int j = 0; j < count; j++) { if (build.Stop()) return; int index = Mathf.Clamp(3 + (int)((float)j / count * 5), 1, 7); float angle = Mathf.Tau * j / count + rng.RandfRange(-.3f, .3f); Vector3 d = (direction * .35f + new Vector3(Mathf.Cos(angle), .4f, Mathf.Sin(angle)) * F(p, "angle")).Normalized(); Branch(build, p, id + "/" + j, id, path[index], d, length * .58f, radius * .4f, level + 1, name); }
        }
        else if (F(p, "foliage") > 0)
        {
            bool conifer = Conifer(name); int count = Math.Max(1, (int)((conifer ? 72 : 36) * F(p, "foliage")));
            float tipBias = Mathf.Clamp(F(p, "leaf_tip_bias"), 0, 1);
            float alignment = Mathf.Clamp(F(p, "leaf_branch_alignment"), 0, 1);
            float pitchVariation = Mathf.Clamp(F(p, "leaf_pitch_variation", 1), 0, 2);
            float baseWidth = conifer ? .09f : name == "Willow" ? .12f : .45f;
            int baseStyle = name == "Maple" ? 1 : name == "Oak" ? 2 : name == "Birch" ? 3 : 0;
            var profile = LeafProfile(p, baseWidth, baseStyle);
            for (int j = 0; j < count; j++)
            {
                if (build.Stop()) return;
                int index = Mathf.RoundToInt(Mathf.Lerp(2 + j % 7, 8, tipBias));
                float angle = j * 2.39996f;
                float pitch = rng.RandfRange(-.15f, .55f);
                if (pitchVariation != 1) pitch = .2f + (pitch - .2f) * pitchVariation;
                var leafDirection = new Vector3(Mathf.Cos(angle), pitch, Mathf.Sin(angle)).Normalized();
                if (alignment > 0)
                {
                    var tangent = (path[Math.Min(index + 1, 8)] - path[index - 1]).Normalized();
                    var blended = leafDirection.Lerp(tangent, alignment);
                    if (!blended.IsZeroApprox()) leafDirection = blended.Normalized();
                }
                float size = F(p, "leaf_size") * rng.RandfRange(.75f, 1.25f) * (conifer ? .8f : 1);
                build.AddLeaf(p, path[index], leafDirection, size, profile);
                build.Leaves.Add(new Settings { ["branch"] = id, ["t"] = index / 8f, ["position"] = path[index] });
            }
        }
    }

    private static (float Width, int Style, float Curvature) LeafProfile(Settings settings, float width, int style)
    {
        switch (I(settings, "leaf_shape"))
        {
            case 1: width = .45f; style = 3; break;
            case 2: width = .12f; style = 0; break;
            case 3: width = .45f; style = 1; break;
            case 4: width = .45f; style = 2; break;
            case 5: width = .45f; style = 0; break;
            case 6: width = .45f; style = 4; break;
        }
        return (width * Mathf.Clamp(F(settings, "leaf_width", 1), .05f, 3), style,
            Mathf.Clamp(F(settings, "leaf_curvature", 1), -3, 3));
    }
    // Derive effective morphology without mutating authored source settings:
    // saving/reopening or regenerating must not apply age multipliers twice.
    private static void Tree(Build build, string name, Settings authored, RandomNumberGenerator rng)
    {
        using var p = authored.Duplicate();
        int stage = Math.Clamp(I(p, "growth_stage"), 0, 4);
        if (stage != 0)
        {
            float[] heightScale = { 1, .32f, .65f, 1.12f, 1 };
            float[] radiusScale = { 1, .25f, .58f, 1.65f, 1.1f };
            p["height"] = F(p, "height") * heightScale[stage];
            p["radius"] = F(p, "radius") * radiusScale[stage];
            if (stage is 1 or 2)
            {
                p["branches"] = Math.Max(2, Mathf.RoundToInt(I(p, "branches") * (stage == 1 ? .45f : .75f)));
                p["levels"] = Math.Max(0, I(p, "levels") - (stage == 1 ? 2 : 1));
                p["roots"] = Math.Max(0, Mathf.RoundToInt(I(p, "roots") * .5f));
                p["length"] = F(p, "length") * (stage == 1 ? .65f : .85f);
            }
            if (stage == 3)
            {
                p["roots"] = Math.Min(16, I(p, "roots") + 3);
                p["irregularity"] = Math.Min(.8f, F(p, "irregularity") + .2f);
            }
            if (stage == 4) p["foliage"] = 0f;
        }
        p["foliage"] = Mathf.Clamp(F(p, "foliage") * F(p, "crown_density", 1), 0, 3);
        p["leaf_size"] = F(p, "leaf_size") * F(p, "canopy_clump_size", 1);
        float height = F(p, "height"), radius = F(p, "radius"); var path = new Vector3[17]; var radii = new float[17]; bool fallen = name == "Log" || name == "Driftwood" || name == "Root", stump = name == "Stump"; if (stump) height *= .2f;
        for (int i = 0; i < 17; i++)
        {
            double t = i / 16.0, phase = p["seed"].AsDouble() * .713, preciseRadius = p["radius"].AsDouble(), curve = p["curve"].AsDouble();
            Vector3 lean = new((float)(p["lean"].AsDouble() * height * t * t), 0, (float)(Math.Sin(t * 3) * curve * height * .15 + (Math.Sin(t * 6 + phase) - Math.Sin(phase)) * height * .03 * p["irregularity"].AsDouble()));
            path[i] = !fallen ? new Vector3(0, (float)(height * t), 0) + lean : new Vector3((float)(height * t), (float)(preciseRadius + (Math.Sin(t * 3 + phase) - Math.Sin(phase)) * preciseRadius * .12), (float)((Math.Sin(t * 4 + phase) - Math.Sin(phase)) * height * curve * .4)); radii[i] = (float)(preciseRadius * (1 - p["taper"].AsDouble() * t) * (1 + .7 * Math.Pow(1 - t, 8)));
        }
        var topology = Geometry.Tube(build.Mesh, path, radii, I(p, "segments")); build.Graph.Add(new Settings { ["id"] = "trunk", ["parent"] = "", ["points"] = path, ["radii"] = radii, ["level"] = 0, ["topology"] = topology }); if (fallen || stump || name=="Root cluster")
        {
            build.Mesh.Materials[topology["cap"].AsInt32()]=2;
            build.Mesh.Materials[topology["face_end"].AsInt32()-1]=2;
        }
        if(fallen)return;
        for (int root = 0; root < I(p, "roots"); root++)
        {
            float angle = Mathf.Tau * root / Math.Max(1, I(p, "roots")); Vector3 d = new(Mathf.Cos(angle), 0, Mathf.Sin(angle)); float reach = radius * (name is "Mangrove" or "Root cluster" ? 6 : 3); var points = new[] { path[1], d * reach * .45f + Vector3.Up * radius * .3f, d * reach + Vector3.Down * radius * .5f }; Vector3 direction = (points[1] - points[0]).Normalized(); var junction = Geometry.Junction(build.Mesh, build.Graph, "trunk", points[0], direction, reach); if (junction.Count > 0) points[0] = junction["point"].AsVector3() + direction * radius * .1f;
            var rootTopology = Geometry.Tube(build.Mesh, points, new[] { radius * .8f, radius * .35f, .005f }, I(p, "segments")); Geometry.Stitch(build.Mesh, junction, rootTopology, (points[1] - points[0]).Normalized());
        }
        if(stump||name=="Root cluster")return;
        for (int j = 0; j < I(p, "branches"); j++)
        {
            if (build.Stop()) return; bool conifer = Conifer(name), palm = name == "Palm", acacia = name == "Acacia";
            float t = conifer ? .2f + .7f * (j / 3) / Math.Max(1, Mathf.CeilToInt(I(p, "branches") / 3f) - 1) : rng.RandfRange(.4f, .88f); if (palm) t = .95f; if (acacia) t = .7f + rng.Randf() * .15f;

            float speciesStart = conifer ? .2f : palm ? .95f : acacia ? .7f : .4f;
            float originalT = t, start = F(p, "crown_start", -1);
            float crownHeight = F(p, "crown_height", 1);
            if (start >= 0 || crownHeight != 1)
            {
                start = start < 0 ? speciesStart : start;
                t = Mathf.Clamp(start + (t - speciesStart) * crownHeight *
                    (1 - start) / Math.Max(.05f, 1 - speciesStart), .0625f, .99f);
            }
            int index = Mathf.Clamp(Mathf.RoundToInt(t * 16), 1, 16);
            float angle = j * 2.39996f + rng.RandfRange(-.2f, .2f);
            Vector3 direction = new Vector3(Mathf.Cos(angle) * F(p, "angle"), palm || acacia ? .1f : .6f, Mathf.Sin(angle) * F(p, "angle")).Normalized();
            float length = height * F(p, "length") * (conifer ? (1 - originalT) * 1.5f : rng.RandfRange(.65f, 1));
            int shape = I(p, "crown_shape");
            if (shape != 0)
            {
                float u = Mathf.Clamp((originalT - speciesStart) / Math.Max(.05f, 1 - speciesStart), 0, 1);
                float profile = shape switch
                {
                    1 => .35f + .65f * Mathf.Sin(Mathf.Pi * u), // rounded
                    2 => .25f + .55f * Mathf.Sin(Mathf.Pi * u), // oval
                    3 => 1.1f - .85f * u,                     // conical
                    4 => .42f + .12f * Mathf.Sin(Mathf.Pi * u), // columnar
                    5 => .75f + .5f * u,                      // spreading
                    6 => .6f + .55f * Mathf.SmoothStep(0, .7f, u), // flat top
                    7 => .75f + .3f * Mathf.Sin(Mathf.Pi * u), // weeping
                    _ => .8f + .3f * Mathf.Sin(angle * 3 + F(p, "seed") * .713f)
                };
                length = height * F(p, "length") * profile;
            }
            float asymmetry = F(p, "crown_asymmetry");
            float variation = F(p, "crown_variation");
            length *= F(p, "crown_width", 1) *
                (1 + asymmetry * Mathf.Cos(angle - Mathf.DegToRad(F(p, "crown_direction")))) *
                (1 + variation * Mathf.Sin(angle * 5.3f + F(p, "seed") * .37f));
            using var q = p.Duplicate();
            q["levels"] = palm ? 0 : I(p, "levels");
            if (palm) { q["droop"] = .5f; q["foliage"] = 0f; }
            if (acacia) { q["droop"] = 0f; q["curve"] = .1f; }
            if (shape == 7) q["droop"] = Math.Max(.7f, F(q, "droop"));
            if (shape == 6) q["droop"] = 0f;
            Branch(build, q, "b" + j, "trunk", path[index], direction, length, radius * .32f, 0, name);
            if (palm && build.Graph[^1]["id"].AsString() == "b" + j)
            {
                var frond = build.Graph[^1];
                var points = frond["points"].AsVector3Array();
                var profile = LeafProfile(p, .07f, 0);
                float lengthMultiplier = F(p, "leaf_size") / .28f;
                float density = Mathf.Clamp(F(p, "foliage"), 0, 3);
                int pairs = density <= 0 ? 0 : Math.Max(1, Mathf.RoundToInt(7 * density));
                for (int k = 1; k <= pairs; k++)
                {
                    float pathIndex = pairs == 7 ? k : 8f * k / (pairs + 1);
                    int sample = Math.Min(7, Mathf.FloorToInt(pathIndex));
                    var position = points[sample].Lerp(points[sample + 1], pathIndex - sample);
                    var tangent = (points[sample + 1] - points[Math.Max(0, sample - 1)]).Normalized();
                    var side = tangent.Cross(Vector3.Up).Normalized();
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        if (build.Stop()) return;
                        build.AddLeaf(p, position, side * sign + tangent * .4f + Vector3.Down * .2f,
                            length * .3f * Mathf.Sin(Mathf.Pi * pathIndex / 9) * lengthMultiplier, profile);
                        build.Leaves.Add(new Settings { ["branch"] = frond["id"], ["t"] = pathIndex / 8f, ["position"] = position });
                    }
                }
            }
        }
    }
}
