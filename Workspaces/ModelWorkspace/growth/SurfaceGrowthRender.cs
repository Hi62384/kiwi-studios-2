using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class SurfaceGrowthGeometry
{
    private const int MaxVertices = 1000000;
    private const Mesh.ArrayFormat GrowthFormat = (Mesh.ArrayFormat)((ulong)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift | (ulong)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom1Shift | (ulong)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom2Shift);
    private Settings ResolvedSettings(GodotObject source, Settings root)
    {
        var data = (KiwiSurfaceGrowthData)source;
        return data.root_regions.TryGetValue(root["id"], out var index) &&
            data.region_settings.TryGetValue(index, out var region) ? region.AsGodotDictionary() : data.base_cache;
    }
    // Callers preparing a whole buffer validate region/style caches once, then
    // use these helpers without hashing the same settings for every strand.
    internal Settings PreparedSettings(GodotObject data, Settings root) => ResolvedSettings(data, root);
    internal Settings PreparedStyle(GodotObject data, Settings root) => Style(data, root, ResolvedSettings(data, root));
    public ArrayMesh render_roots(GodotObject resource, Vector3[] positions, int first, int last, int region)
    {
        var data = (KiwiSurfaceGrowthData)resource;
        _settings.prepare_regions(data);
        return RenderRoots(data, positions, first, last, region, data.source_points);
    }
    private ArrayMesh RenderRoots(KiwiSurfaceGrowthData data, Vector3[] positions, int first, int last, int region, Vector3[] source)
    {
        var vertices = new List<Vector3>(); var normals = new List<Vector3>(); var uv = new List<Vector2>(); var colors = new List<Color>(); var indices = new List<int>();
        var tangents = new List<float>(); var attributes = new List<float>(); var centers = new List<float>(); var attachments = new List<float>();
        var roots = data.roots; var rootRegions = data.root_regions;
        bool feather = Get(data.base_cache, "type", 0).AsInt32() == 2;
        float lodUpper = (float)data.lod_upper;
        void Four(List<float> buffer, Vector3 vector, float fourth) { buffer.Add(vector.X); buffer.Add(vector.Y); buffer.Add(vector.Z); buffer.Add(fourth); }
        void Quad(int a, int b, int c, int d) { indices.Add(a); indices.Add(b); indices.Add(c); indices.Add(c); indices.Add(b); indices.Add(d); }
        for (int index = first; index < last; index++)
        {
            var root = roots[index]; if (Get(rootRegions, root["id"], -1).AsInt32() != region) continue;
            var settings = ResolvedSettings(data, root); Vector4 random = root["random"].AsVector4(); if (random.Z > lodUpper) continue;
            var edit = Style(data, root, settings);
            double strandLength = edit["length"].AsDouble();
            if (root["density_rank"].AsDouble() > edit["density"].AsDouble() || !double.IsFinite(strandLength) || strandLength <= 0) continue;
            float S(string key, double fallback) => Get(settings, key, fallback).AsSingle();
            float E(string key, double fallback) => Get(edit, key, fallback).AsSingle();
            var frame = point_frame(data, root, positions); var points = Curve(data, root, -1, settings, edit, source);
            float width = feather ? E("width", S("width", .14)) : E("thickness", S("thickness", .012)); width *= Mathf.Lerp(.8f, 1.2f, random.W);
            if (feather) { width *= 1 + S("overlap", .3); if ((int)S("feather_type", 1) == 0) width *= 1.3f; }
            if (!feather && Get(settings, "type", 0).AsInt32() == 1 && random.W < S("guard_hairs", .12))
                width *= 1.45f; // longer guard hairs also have a coarser silhouette
            if (!float.IsFinite(width) || width <= 0) continue;
            float cup = feather ? Mathf.Clamp(S("vane_cup", 0), -1, 1) : 0;
            float shaftWidth = feather ? Mathf.Clamp(S("shaft_width", .05), 0, .3f) : 0;
            int offset = vertices.Count, section = (int)S("cross_section", 0);
            int sides = feather ? (Mathf.Abs(cup) > .0001f ? 5 : 2) : section == 0 ? 2 : section == 1 ? 4 : section == 2 ? 6 : 8;
            int requestedBarbs = feather ? Math.Clamp(Get(settings, "barb_geometry", 0).AsInt32(), 0, 24) : 0;
            int barbCount = requestedBarbs > 0 && (data.render_final || data.lod_detail < 2)
                ? Math.Max(4, requestedBarbs / (data.render_final ? 1 : (int)data.lod_detail + 1)) : 0;
            // Twelve vertices per paired three-sample barb. Budget against
            // reserved roots (not just visible ones) for stable LOD decisions.
            int perRootBudget = MaxVertices / Math.Max(1, data.roots.Count);
            barbCount = Math.Min(barbCount, Math.Max(0, (perRootBudget - (shaftWidth > 0 ? points.Length * 4 : 0)) / 12));
            if (barbCount < 4) barbCount = 0;
            var shaftSides = shaftWidth > 0 || barbCount > 0 ? new Vector3[points.Length] : Array.Empty<Vector3>();
            var shaftNormals = shaftWidth > 0 ? new Vector3[points.Length] : Array.Empty<Vector3>();
            float asymmetry = S("feather_asymmetry", 0);
            asymmetry = float.IsFinite(asymmetry) ? Math.Clamp(asymmetry, -.95f, .95f) : 0;
            float flatten = S("flatten", .6);
            flatten = float.IsFinite(flatten) ? Math.Clamp(flatten, .05f, 4f) : .6f;
            Vector3 sideDirection = Vector3.Right; Color color = Get(edit, "color", Colors.White).AsColor(); Vector3 rootPosition = root["position"].AsVector3(), bary = root["bary"].AsVector3();
            for (int i = 0; i < points.Length; i++)
            {
                float t = (float)i / (points.Length - 1), tipRatio = S("tip_thickness", -1) / width;
                if (!float.IsFinite(tipRatio)) tipRatio = -1;
                if (tipRatio < 0) tipRatio = 1 - S("taper", .9);
                float profile = feather ? Mathf.Pow(Math.Max(0, Mathf.Sin(Mathf.Pow(t, .65f) * Mathf.Pi)), S("feather_tip", 1)) * .5f : Math.Max(.001f, Mathf.Lerp(1, tipRatio, t)) * .5f;
                var next = points[Math.Min(i + 1, points.Length - 1)];
                var previous = points[Math.Max(0, i - 1)];
                Vector3 tangent = GrowthUnit((double)next.X-previous.X,(double)next.Y-previous.Y,(double)next.Z-previous.Z);
                if (tangent.IsZeroApprox()) tangent = Vector3.Up;
                sideDirection -= tangent * sideDirection.Dot(tangent);
                if (sideDirection.LengthSquared() < .00001f)
                {
                    Vector3 axis = Math.Abs(tangent.Y) < .9f ? Vector3.Up : Vector3.Right;
                    sideDirection = axis - tangent * axis.Dot(tangent);
                }
                sideDirection = sideDirection.Normalized();
                Vector3 rotatedSide = sideDirection.Rotated(tangent, S("twist", 0) * t + Mathf.DegToRad(E("roll", 0))), binormal = rotatedSide.Cross(tangent).Normalized();
                Vector3 side = rotatedSide * width * Math.Max(.01f, profile), worldTangent = (frame.Basis * tangent).Normalized(), normal = (frame.Basis * binormal).Normalized(), center = frame * points[i];
                if (shaftSides.Length > 0) shaftSides[i] = rotatedSide;
                if (shaftNormals.Length > 0) shaftNormals[i] = binormal;
                if (barbCount > 0) continue;
                for (int edge = 0; edge < sides; edge++)
                {
                    float u = (float)edge / (sides - 1), across = 2 * u - 1;
                    Vector3 displacement, surfaceNormal;
                    if (feather)
                    {
                        float fraction = 1 + Mathf.Sign(across) * asymmetry;
                        displacement = side * (across * fraction) + binormal * (cup * side.Length() * across * across);
                        Vector3 crosswise = rotatedSide * fraction + binormal * (2 * cup * across);
                        surfaceNormal = (frame.Basis * crosswise.Cross(tangent)).Normalized();
                    }
                    else
                    {
                        float angle = (float)edge / sides * Mathf.Tau;
                        float cosine = Mathf.Cos(angle), sine = Mathf.Sin(angle);
                        Vector3 radial = rotatedSide * cosine + binormal * sine * flatten;
                        displacement = sides == 2 ? side * across * (1 + across * asymmetry) : radial * width * Math.Max(.01f, profile);
                        // An elliptical tube's normal is inverse-scaled;
                        // ribbons must follow their authored twist as well.
                        surfaceNormal = sides == 2 ? normal :
                            (frame.Basis * (rotatedSide * cosine + binormal * (sine / flatten))).Normalized();
                    }
                    vertices.Add(frame * (points[i] + displacement)); normals.Add(surfaceNormal); uv.Add(new Vector2(u, t)); colors.Add(color);
                    Four(tangents, worldTangent, 1); Four(attributes, rootPosition, random.Z + (feather ? 1 : 0)); Four(centers, center, 1); Four(attachments, bary, index);
                }
            }
            if (barbCount == 0)
            {
                for (int i = 0; i < points.Length - 1; i++)
                    for (int edge = 0; edge < (feather || sides == 2 ? sides - 1 : sides); edge++)
                    {
                        int at = offset + i * sides + edge, next = offset + i * sides + (edge + 1) % sides;
                        Quad(at, at + sides, next, next + sides);
                    }
            }
            else
            {
                // Real separate swept barb ribbons, not texture lines on a
                // solid vane. The same root, center and longitudinal UV data
                // make them follow GPU skinning and guide motion.
                float gap = S("barb_gap", .12), sweep = S("barb_sweep", .22);
                gap = float.IsFinite(gap) ? Math.Clamp(gap, 0, .8f) : .12f;
                sweep = float.IsFinite(sweep) ? Math.Clamp(sweep, 0, .45f) : .22f;
                float exponent = S("feather_tip", 1);
                exponent = float.IsFinite(exponent) ? Math.Clamp(exponent, .05f, 6) : 1;
                for (int barb = 0; barb < barbCount; barb++)
                {
                    float along = (barb + .5f) / barbCount;
                    float half = (1 - gap) * .5f / barbCount;
                    for (int wing = -1; wing <= 1; wing += 2)
                    {
                        int strip = vertices.Count;
                        for (int cross = 0; cross <= 2; cross++)
                        {
                            float across = cross * .5f * wing;
                            float tCenter = along + sweep * Math.Abs(across) * Mathf.Sin(along * Mathf.Pi) * (1 - along);
                            for (int edge = -1; edge <= 1; edge += 2)
                            {
                                float v = Math.Clamp(tCenter + edge * half, 0, 1);
                                float sample = v * (points.Length - 1);
                                int segment = Math.Min((int)sample, points.Length - 2);
                                float blend = sample - segment;
                                Vector3 centerLocal = points[segment].Lerp(points[segment + 1], blend);
                                Vector3 tangent = (points[segment + 1] - points[segment]).Normalized();
                                if (tangent.IsZeroApprox()) tangent = Vector3.Up;
                                Vector3 axis = shaftSides[segment].Lerp(shaftSides[segment + 1], blend);
                                axis -= tangent * axis.Dot(tangent);
                                if (axis.IsZeroApprox())
                                {
                                    Vector3 helper = Math.Abs(tangent.Y) < .9f ? Vector3.Up : Vector3.Right;
                                    axis = helper - tangent * helper.Dot(tangent);
                                }
                                axis = axis.Normalized();
                                Vector3 binormal = axis.Cross(tangent).Normalized();
                                float profile = .5f * Mathf.Pow(Math.Max(0, Mathf.Sin(Mathf.Pow(v, .65f) * Mathf.Pi)), exponent);
                                float span = width * Math.Max(.01f, profile);
                                float fraction = 1 + wing * asymmetry;
                                Vector3 displacement = axis * (span * across * fraction) +
                                    binormal * (cup * span * across * across);
                                Vector3 normal = (axis * fraction + binormal * (2 * cup * across)).Cross(tangent).Normalized();
                                vertices.Add(frame * (centerLocal + displacement));
                                normals.Add((frame.Basis * normal).Normalized());
                                uv.Add(new Vector2((1 + across) * .5f, v)); colors.Add(color);
                                Four(tangents, (frame.Basis * tangent).Normalized(), 1);
                                Four(attributes, rootPosition, random.Z + 1);
                                Four(centers, frame * centerLocal, 1); Four(attachments, bary, index);
                            }
                        }
                        for (int cross = 0; cross < 2; cross++)
                        {
                            int at = strip + cross * 2;
                            if (wing > 0) Quad(at, at + 1, at + 2, at + 3);
                            else Quad(at + 2, at + 3, at, at + 1);
                        }
                    }
                }
            }
            if (shaftWidth > 0)
            {
                int shaft = vertices.Count;
                float taper = Mathf.Clamp(S("shaft_taper", 0), 0, 1);
                for (int i = 0; i < points.Length; i++)
                {
                    Vector3 tangent = (frame.Basis * (points[Math.Min(i + 1, points.Length - 1)] - points[Math.Max(0, i - 1)])).Normalized(), center = frame * points[i];
                    float t = (float)i / (points.Length - 1);
                    float radius = width * shaftWidth * .5f * Math.Max(.025f, 1 - taper * t);
                    for (int edge = 0; edge < 4; edge++)
                    {
                        float angle = Mathf.Pi * .5f * edge;
                        Vector3 radial = shaftSides[i] * Mathf.Cos(angle) + shaftNormals[i] * Mathf.Sin(angle);
                        vertices.Add(frame * (points[i] + radial * radius)); normals.Add((frame.Basis * radial).Normalized());
                        uv.Add(new Vector2(edge / 3f, t)); colors.Add(Colors.White);
                        Four(tangents, tangent, 1); Four(attributes, rootPosition, -1 - random.Z); Four(centers, center, 1); Four(attachments, bary, index);
                    }
                }
                for (int i = 0; i < points.Length - 1; i++)
                    for (int edge = 0; edge < 4; edge++)
                    {
                        int at = shaft + i * 4 + edge, next = shaft + i * 4 + (edge + 1) % 4;
                        Quad(at, next, at + 4, next + 4);
                    }
            }
            if (vertices.Count > MaxVertices) { data.error = "Growth exceeded the one-million-vertex budget. Reduce quality or density."; return new ArrayMesh(); }
        }
        var result = new ArrayMesh(); if (vertices.Count == 0) return result;
        using var arrays = new GArray(); arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray(); arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray(); arrays[(int)Mesh.ArrayType.Tangent] = tangents.ToArray();
        arrays[(int)Mesh.ArrayType.Custom0] = attributes.ToArray(); arrays[(int)Mesh.ArrayType.Custom1] = centers.ToArray(); arrays[(int)Mesh.ArrayType.Custom2] = attachments.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uv.ToArray(); arrays[(int)Mesh.ArrayType.Color] = colors.ToArray(); arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        result.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, flags: GrowthFormat); return result;
    }
    public ArrayMesh render_chunk(GodotObject resource, Vector3[] positions, int first, int last)
    {
        var data = (KiwiSurfaceGrowthData)resource;
        _settings.prepare_regions(data);
        return RenderChunk(data, positions, first, last, data.source_points);
    }
    private ArrayMesh RenderChunk(KiwiSurfaceGrowthData data, Vector3[] positions, int first, int last, Vector3[] source)
    {
        var groups = new HashSet<int>(); var roots = data.roots; var rootRegions = data.root_regions;
        for (int i = first; i < last; i++) groups.Add(Get(rootRegions, roots[i]["id"], -1).AsInt32());
        var result = new ArrayMesh(); var regions = new List<int>();
        foreach (int region in groups)
        {
            var geometry = RenderRoots(data, positions, first, last, region, source);
            if (groups.Count == 1) { geometry.SetMeta("growth_regions", new[] { region }); return geometry; }
            if (geometry.GetSurfaceCount() == 0) continue;
            result.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, geometry.SurfaceGetArrays(0), flags: GrowthFormat);
            result.SurfaceSetMaterial(result.GetSurfaceCount() - 1, _settings.region_material(data, region)); regions.Add(region);
        }
        result.SetMeta("growth_regions", regions.ToArray()); return result;
    }
    public ArrayMesh render(GodotObject resource, Vector3[] positions)
    {
        var data = (KiwiSurfaceGrowthData)resource;
        if (!data.source_valid) return new ArrayMesh();
        var appearance = data.appearance;
        if (appearance == null)
        {
            appearance = new KiwiGrowthMaterial();
            Color color = Get(data.settings, "color", new Color(.28f, .12f, .055f)).AsColor();
            appearance.root_color = color; appearance.tip_color = color.Lightened(.15f); data.appearance = appearance;
        }
        data.material = appearance.material(); _settings.prepare_regions(data);
        foreach (var row in data.regions)
            if (Get(row, "material").AsGodotObject() is KiwiGrowthMaterial material) material.material();
        var cached = data.render_cache;
        if (cached != null)
            for (int surface = 0; surface < cached.GetSurfaceCount(); surface++) cached.SurfaceSetMaterial(surface, _settings.region_material(data, Get(data.surface_regions, surface, -1).AsInt32()));
        var geometrySettings = _settings.base_settings(data).Duplicate(); geometrySettings.Remove("color");
        var motion = data.gpu_motion ? new Settings() : data.motion_guides;
        using var keyInputs = new GArray { data.generation_key, geometrySettings, data.region_signature, data.revision,
            data.groom_enabled, data.guides, motion, data.gpu_motion, data.lod_upper, data.lod_detail, data.render_final,
            data.gpu_motion ? 0 : data.motion_binding, data.gpu_motion ? 0 : data.motion_influence };
        long key = unchecked((uint)GD.Hash(keyInputs));
        if (positions.Length == 0 && cached != null && data.render_key == key) return cached;
        bool deformed = positions.Length != 0; Vector3[] source = data.source_points; if (!deformed) positions = source;
        using var baseInputs = new GArray { data.generation_key, geometrySettings, data.region_signature, data.groom_enabled,
            data.guides, motion, data.gpu_motion, data.lod_upper, data.lod_detail, data.render_final, positions,
            data.gpu_motion ? 0 : data.motion_binding, data.gpu_motion ? 0 : data.motion_influence };
        long signature = unchecked((uint)GD.Hash(baseInputs));
        var dirty = data.dirty_chunks; var chunks = data.chunks; var surfaceChunks = data.surface_chunks;
        bool rebuild = deformed || cached == null || data.chunk_signature != signature || (data.chunk_revision != data.revision && dirty.Count == 0);
        if (rebuild) { chunks.Clear(); surfaceChunks.Clear(); data.surface_regions.Clear(); }
        data.chunk_signature = signature; var result = rebuild ? new ArrayMesh() : cached!; int vertices = 0, rootCount = data.roots.Count;
        for (int chunk = 0; chunk < (rootCount + 127) / 128; chunk++)
        {
            bool changed = !chunks.ContainsKey(chunk) || dirty.ContainsKey(chunk);
            if (changed)
            {
                data.chunk_builds++;
                chunks[chunk] = RenderChunk(data, positions, chunk * 128, Math.Min((chunk + 1) * 128, rootCount), source);
                if (surfaceChunks.ContainsKey(chunk))
                {
                    var removals = new List<int>(); foreach (var index in surfaceChunks[chunk].AsGodotArray()) removals.Add(index.AsInt32()); removals.Sort(); removals.Reverse(); surfaceChunks.Remove(chunk);
                    foreach (int removed in removals)
                    {
                        result.SurfaceRemove(removed);
                        foreach (var pair in surfaceChunks)
                        {
                            var surfaces = pair.Value.AsGodotArray(); for (int i = 0; i < surfaces.Count; i++) if (surfaces[i].AsInt32() > removed) surfaces[i] = surfaces[i].AsInt32() - 1;
                        }
                        var shifted = new Settings(); foreach (var pair in data.surface_regions) { int index = pair.Key.AsInt32(); if (index != removed) shifted[index > removed ? index - 1 : index] = pair.Value; } data.surface_regions = shifted;
                    }
                }
            }
            var mesh = chunks[chunk].As<ArrayMesh>(); if (mesh.GetSurfaceCount() == 0) continue;
            for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++) vertices += mesh.SurfaceGetArrayLen(surface);
            if (vertices > MaxVertices) { data.error = "Growth exceeds the one-million-vertex budget. Reduce quality/density."; return new ArrayMesh(); }
            if (changed)
            {
                var surfaces = new GArray(); surfaceChunks[chunk] = surfaces; int[] regions = mesh.GetMeta("growth_regions").AsInt32Array();
                for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
                {
                    int index = result.GetSurfaceCount(), region = regions[surface]; surfaces.Add(index); data.surface_regions[index] = region;
                    result.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, mesh.SurfaceGetArrays(surface), flags: GrowthFormat); result.SurfaceSetMaterial(index, _settings.region_material(data, region));
                }
            }
        }
        dirty.Clear(); data.chunk_revision = data.revision;
        if (!deformed) { data.render_cache = result; data.render_key = key; }
        else
        {
            // A CPU-posed frame is rebuilt when its pose changes. Keeping
            // all intermediate chunk meshes and the old rest mesh doubles
            // native geometry memory without a reusable cache.
            chunks.Clear(); surfaceChunks.Clear(); data.render_cache = null;
        }
        return result;
    }
}
