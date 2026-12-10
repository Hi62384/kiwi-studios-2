using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using GArray = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

public partial class FogGroundSamplerOperations : RefCounted
{
    private readonly ActorAnimationOperations _animation = new();
    private Settings Cache => FogGroundSampler.cache;
    private const int Resolution = 16, LayerCount = 5;
    private sealed class ShapeRevision { internal long Value; internal void Changed() => Value++; }
    private static readonly ConditionalWeakTable<Shape3D, ShapeRevision> Revisions = new();

    internal static bool UsesGround(Settings values) =>
        values.GetValueOrDefault("enabled", true).AsBool() &&
        values.GetValueOrDefault("mode", 0).AsInt32() == 8 &&
        values.GetValueOrDefault("cloud_type", 0).AsInt32() is 4 or 5 &&
        values.GetValueOrDefault("cloud_follow_ground", false).AsBool();

    private static GArray ShapeKey(Shape3D shape, Transform3D offset)
    {
        var revision = Revisions.GetValue(shape, source =>
        {
            var tracker = new ShapeRevision(); source.Changed += tracker.Changed; return tracker;
        });
        return new GArray { shape.GetRid(), revision.Value, offset };
    }

    public Settings prepare(RefCounted? controller, Transform3D pose, Vector3 size, Settings settings)
    {
        var world = controller?.Get("world").AsGodotObject();
        var spaceRid = world?.Get("space").AsRid() ?? default;
        if (world == null || !spaceRid.IsValid)
            return new Settings { ["error"] = "Enable the terrain's normal physics collider to sample its surface." };
        if (!pose.IsFinite() || !size.IsFinite() || size.X <= 0 || size.Z <= 0 ||
            Math.Abs(pose.Basis.Determinant()) < 1e-12 ||
            Mathf.Abs(pose.Basis.Orthonormalized().Y.Dot(Vector3.Up)) < .99f)
            return new Settings { ["error"] = "Terrain-following mist needs a finite upright domain. Use world elevation for tilted volumes." };
        double fallback = settings.GetValueOrDefault("cloud_ground_height", 0.0).AsDouble();
        double reach = settings.GetValueOrDefault("cloud_ground_search", 1000.0).AsDouble();
        fallback = double.IsFinite(fallback) ? Math.Clamp(fallback, -1e7, 1e7) : 0;
        reach = double.IsFinite(reach) ? Math.Clamp(reach, 1, 1e7) : 1000;
        uint mask = unchecked((uint)settings.GetValueOrDefault("cloud_ground_mask", 1).AsInt64());
        using var rows = new GArray();
        using var bodies = world.Get("bodies").AsGodotDictionary();
        foreach (var pair in bodies)
        {
            if (pair.Key.AsString().StartsWith("@probe:", StringComparison.Ordinal)) continue;
            using var entry = pair.Value.AsGodotDictionary();
            if (!entry.GetValueOrDefault("enabled", false).AsBool()) continue;
            var rid = entry["rid"].AsRid();
            if ((PhysicsServer3D.BodyGetCollisionLayer(rid) & mask) == 0) continue;
            using var shapes = new GArray();
            if (entry.TryGetValue("compound", out var raw))
            {
                using var pieces = raw.AsGodotArray();
                foreach (var piece in pieces)
                {
                    using var part = piece.AsGodotDictionary();
                    if (part["shape"].AsGodotObject() is Shape3D shape)
                        shapes.Add(ShapeKey(shape, part["offset"].AsTransform3D()));
                }
            }
            else if (entry["shape"].AsGodotObject() is Shape3D shape)
                shapes.Add(ShapeKey(shape, entry["offset"].AsTransform3D()));
            rows.Add(new GArray { pair.Key, entry.GetValueOrDefault("pose", Transform3D.Identity), shapes });
        }
        using var keyParts = new GArray { spaceRid, pose, size, rows, fallback, reach, (long)mask };
        long key = GD.Hash(keyParts);
        var cache = Cache;
        if (cache.TryGetValue(key, out var cached)) return cached.AsGodotDictionary();

        ulong started = Time.GetTicksUsec();
        const int n = Resolution;
        var image = Image.CreateEmpty(n, n, false, Image.Format.Rf);
        int hits = 0;
        var space = PhysicsServer3D.SpaceGetDirectState(spaceRid);
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
        {
            var point = pose * (new Vector3((x+.5f)/n-.5f, 0, (y+.5f)/n-.5f) * size);
            using var query = PhysicsRayQueryParameters3D.Create(point + Vector3.Up*(float)reach, point - Vector3.Up*(float)reach, mask);
            query.CollideWithAreas = false;
            using var hit = space.IntersectRay(query);
            float height = (float)fallback;
            if (hit.Count > 0)
            {
                float actual = hit["position"].AsVector3().Y;
                if (float.IsFinite(actual)) { height = actual; hits++; }
            }
            image.SetPixel(x, y, new Color(height, 0, 0, 1));
        }
        var result = new Settings { ["image"] = image, ["texture"] = ImageTexture.CreateFromImage(image),
            ["key"] = key, ["hits"] = hits, ["milliseconds"] = (Time.GetTicksUsec()-started)/1000.0,
            ["error"] = hits > 0 ? "" : "No collision surface was found; using the configured ground elevation." };
        if (cache.Count >= 16) cache.Remove(cache.Keys.First());
        cache[key] = result;
        return result;
    }

    public double sample_height(Image image, Vector3 unit)
    {
        if (image.IsEmpty() || !unit.IsFinite()) return 0;
        var p = new Vector2(unit.X,unit.Z).Clamp(Vector2.Zero,Vector2.One) *
            new Vector2(image.GetWidth(),image.GetHeight())-Vector2.One*.5f;
        var floor=p.Floor();var f=p-floor;double height=0;
        for(int y=0;y<2;y++)for(int x=0;x<2;x++)
        {
            int cx=Math.Clamp((int)floor.X+x,0,image.GetWidth()-1),cy=Math.Clamp((int)floor.Y+y,0,image.GetHeight()-1);
            height+=image.GetPixel(cx,cy).R*(x==1?f.X:1-f.X)*(y==1?f.Y:1-f.Y);
        }
        return height;
    }

    public void sync(Node runtime, ShaderMaterial material)
    {
        var fog = runtime.Get("content").As<FogVolume>();
        var actor = runtime.Get("actor").As<Resource>();
        double time = actor.Get("animation_time").AsDouble();
        using var values = _animation.sampled_values(actor, double.IsFinite(time) ? time : 0);
        Resource? Resolve(Variant value) => value.VariantType == Variant.Type.Object && value.AsGodotObject() is Resource resource ?
            resource is ActorObjectData ? resource : resource is ActorObjectReference ? _animation.resolve_reference(resource) : null : null;
        var fields = new List<Resource>();
        if (Resolve(values.GetValueOrDefault("field", default(Variant))) is Resource field) fields.Add(field);
        if (Resolve(values.GetValueOrDefault("appearance", default(Variant))) is Resource appearance)
        {
            using var appearanceValues = appearance.Get("values").AsGodotDictionary();
            for (int i=0; i<4; i++)
                if (Resolve(appearanceValues.GetValueOrDefault("layer_"+i, default(Variant))) is Resource layer) fields.Add(layer);
        }
        var flags = new float[LayerCount];
        using var keys = new GArray();
        using var images = new GArray();
        var warnings = new HashSet<string>(StringComparer.Ordinal);
        RefCounted? controller = null;
        bool searched = false;
        for (int i=0; i<LayerCount; i++)
        {
            images.Add(default(Variant)); keys.Add(0L);
            if (i >= fields.Count) continue;
            using var settings = fields[i].Get("values").AsGodotDictionary();
            if (!UsesGround(settings)) continue;
            if (!searched)
            {
                searched = true;
                foreach (var editor in runtime.GetTree().GetNodesInGroup("actor_timeline_editors"))
                {
                    var model = editor.Get("model").AsGodotObject();
                    if (model?.Call("actor_for_id", actor.Get("id")).AsGodotObject() == actor)
                    { controller = editor.Get("physics").As<RefCounted>(); break; }
                }
            }
            using var map = prepare(controller, fog.GlobalTransform, fog.Size, settings);
            string warning = map.GetValueOrDefault("error", "").AsString();
            if (warning.Length > 0) warnings.Add(warning);
            if (map.GetValueOrDefault("image", default(Variant)).AsGodotObject() is not Image image) continue;
            flags[i] = 1; images[i] = image; keys[i] = map["key"];
        }
        fog.SetMeta("fog_ground_error", string.Join(" ", warnings));
        bool enabled = flags.Any(flag => flag != 0);
        material.SetShaderParameter("scene_ground", enabled);
        material.SetShaderParameter("scene_ground_flags", flags);
        if (!enabled)
        {
            if (fog.HasMeta("kiwi_fog_ground_images")) fog.RemoveMeta("kiwi_fog_ground_images");
            if (fog.HasMeta("kiwi_fog_ground_key")) fog.RemoveMeta("kiwi_fog_ground_key");
            return;
        }
        long key = GD.Hash(keys);
        var texture = material.GetShaderParameter("scene_ground_height").AsGodotObject() as ImageTexture;
        if (texture == null || texture.GetWidth() != Resolution * LayerCount || texture.GetHeight() != Resolution ||
            fog.GetMeta("kiwi_fog_ground_key", -1L).AsInt64() != key)
        {
            // Five tiny height maps share one sampler. Clamp to each tile's
            // texel centers in the shader so bilinear filtering cannot bleed.
            using var atlas = Image.CreateEmpty(Resolution * LayerCount, Resolution, false, Image.Format.Rf);
            for (int i=0; i<LayerCount; i++)
                if (images[i].AsGodotObject() is Image image)
                    atlas.BlitRect(image, new Rect2I(0,0,Resolution,Resolution), new Vector2I(i*Resolution,0));
            if (texture == null || texture.GetWidth() != atlas.GetWidth() || texture.GetHeight() != atlas.GetHeight())
                texture = ImageTexture.CreateFromImage(atlas);
            else texture.Update(atlas);
            material.SetShaderParameter("scene_ground_height", texture);
            fog.SetMeta("kiwi_fog_ground_key", key);
            fog.SetMeta("kiwi_fog_ground_images", images);
        }
    }
}
