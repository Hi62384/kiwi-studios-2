using Godot;
using System;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class PhysicsCollisionWorldOperations:RefCounted
{
    private static Variant Get(Settings data,Variant key,Variant fallback=default)=>data.TryGetValue(key,out var value)?value:fallback;
    public void remove(RefCounted owner, string id)
    {
        var bodies = ((KiwiPhysicsCollisionWorld)owner).bodies;
        if (!bodies.TryGetValue(id, out var value)) return;
        using var entry = value.AsGodotDictionary();
        var owners = ((KiwiPhysicsCollisionWorld)owner).owners;
        Rid rid = entry["rid"].AsRid();
        owners.Remove(rid);
        ReleaseBody(entry);
        bodies.Remove(id);
    }

    public void reset(RefCounted owner)
    {
        var bodies = ((KiwiPhysicsCollisionWorld)owner).bodies;
        var owners = ((KiwiPhysicsCollisionWorld)owner).owners;
        foreach (var pair in bodies)
        {
            using var entry = pair.Value.AsGodotDictionary();
            ReleaseBody(entry);
        }
        bodies.Clear();
        owners.Clear();
        var space = ((KiwiPhysicsCollisionWorld)owner).space;
        if (space.IsValid) PhysicsServer3D.FreeRid(space);
        ((KiwiPhysicsCollisionWorld)owner).space = default;
    }
    internal static void ReleaseBody(Settings entry)
    {
        PhysicsServer3D.FreeRid(entry["rid"].AsRid());
        if (!entry.TryGetValue("owned_shape", out var owned) || !owned.AsBool())
        {
            // The world only borrows these shapes. Drop our retained Variant
            // without disposing the caller-owned resource, even when another
            // temporary dictionary wrapper still references this entry.
            entry.Clear();
            return;
        }
        if (entry.TryGetValue("compound", out var compound))
        {
            using var shapes = compound.AsGodotArray();
            foreach (var value in shapes)
            {
                using var part = value.AsGodotDictionary();
                using var shape = part["shape"];
                shape.As<Shape3D>()?.Dispose();
                part.Clear();
            }
            shapes.Clear();
        }
        else
        {
            using var shape = entry["shape"];
            shape.As<Shape3D>()?.Dispose();
        }
        entry.Clear();
    }
    public void create(RefCounted owner){reset(owner);var space=PhysicsServer3D.SpaceCreate();((KiwiPhysicsCollisionWorld)owner).space=space;PhysicsServer3D.SpaceSetActive(space,false);}
    public void add(RefCounted owner, string id, Shape3D shape, Transform3D offset, int layer, int mask)
        => AddBody(owner, id, shape, offset, layer, mask, false);

    internal void AddOwnedShape(RefCounted owner, string id, Shape3D shape, Transform3D offset, int layer, int mask)
        => AddBody(owner, id, shape, offset, layer, mask, true);

    private void AddBody(RefCounted owner, string id, Shape3D shape, Transform3D offset, int layer, int mask, bool ownsShape)
    {
        if (!((KiwiPhysicsCollisionWorld)owner).space.IsValid) create(owner);
        remove(owner, id);
        var rid = PhysicsServer3D.BodyCreate();
        PhysicsServer3D.BodySetMode(rid, PhysicsServer3D.BodyMode.Static);
        PhysicsServer3D.BodySetSpace(rid, ((KiwiPhysicsCollisionWorld)owner).space);
        PhysicsServer3D.BodyAddShape(rid, shape.GetRid(), offset);
        PhysicsServer3D.BodySetCollisionLayer(rid, unchecked((uint)layer));
        PhysicsServer3D.BodySetCollisionMask(rid, unchecked((uint)mask));
        var bodies = ((KiwiPhysicsCollisionWorld)owner).bodies;
        var owners = ((KiwiPhysicsCollisionWorld)owner).owners;
        using var retainedShape = Variant.From(shape);
        using var entry = new Settings { ["rid"] = rid, ["shape"] = retainedShape, ["offset"] = offset, ["owned_shape"] = ownsShape };
        bodies[id] = entry;
        owners[rid] = id;
    }

    public void add_compound(RefCounted owner, string id, GArray shapes, int layer, int mask)
        => AddCompound(owner, id, shapes, layer, mask, false);

    internal void AddOwnedCollider(RefCounted owner, string id, Settings collider, int layer, int mask)
    {
        if (collider.TryGetValue("compound", out var compound))
        {
            using var shapes = compound.AsGodotArray();
            AddCompound(owner, id, shapes, layer, mask, true);
        }
        else AddBody(owner, id, collider["shape"].As<Shape3D>(), collider["offset"].AsTransform3D(), layer, mask, true);
    }

    internal void AddCompound(RefCounted owner, string id, GArray shapes, int layer, int mask, bool ownsShape)
    {
        if (shapes.Count == 0)
        {
            AddBody(owner, id, new SphereShape3D { Radius = .0001f }, Transform3D.Identity, 0, 0, true);
            return;
        }
        using var first = shapes[0].AsGodotDictionary();
        AddBody(owner, id, first["shape"].As<Shape3D>(), first["offset"].AsTransform3D(), layer, mask, ownsShape);
        var bodies = ((KiwiPhysicsCollisionWorld)owner).bodies;
        using var entry = bodies[id].AsGodotDictionary();
        entry["compound"] = shapes;
        var rid = entry["rid"].AsRid();
        for (int index = 1; index < shapes.Count; index++)
        {
            using var item = shapes[index].AsGodotDictionary();
            PhysicsServer3D.BodyAddShape(rid, item["shape"].As<Shape3D>().GetRid(), item["offset"].AsTransform3D());
        }
    }
    public void place(RefCounted owner, string id, Transform3D transform, bool enabled)
    {
        var bodies = ((KiwiPhysicsCollisionWorld)owner).bodies;
        if (!bodies.TryGetValue(id, out var value)) return;
        using var body = value.AsGodotDictionary();
        bool placed = body.TryGetValue("pose", out var previousPose);
        bool poseChanged = !placed || previousPose.AsTransform3D() != transform;
        bool enabledChanged = !placed || body["enabled"].AsBool() != enabled;
        if (!poseChanged && !enabledChanged) return;

        var rid = body["rid"].AsRid();
        var scale = transform.Basis.Scale.Abs().Max(Vector3.One * .0001f);
        bool scaleChanged = !body.TryGetValue("placed_scale", out var previousScale) ||
            !previousScale.AsVector3().IsEqualApprox(scale);
        if (scaleChanged)
        {
            var scaling = new Transform3D(Basis.FromScale(scale), Vector3.Zero);
            if (body.TryGetValue("compound", out var compound))
            {
                using var shapes = compound.AsGodotArray();
                for (int index = 0; index < shapes.Count; index++)
                {
                    using var item = shapes[index].AsGodotDictionary();
                    PhysicsServer3D.BodySetShapeTransform(rid, index, scaling * item["offset"].AsTransform3D());
                }
            }
            else PhysicsServer3D.BodySetShapeTransform(rid, 0, scaling * body["offset"].AsTransform3D());
            body["placed_scale"] = scale;
        }
        if (poseChanged)
            PhysicsServer3D.BodySetState(rid, PhysicsServer3D.BodyState.Transform, new Transform3D(transform.Basis.Orthonormalized(), transform.Origin));
        if (enabledChanged)
            for (int index = 0; index < PhysicsServer3D.BodyGetShapeCount(rid); index++)
                PhysicsServer3D.BodySetShapeDisabled(rid, index, !enabled);
        body["pose"] = transform;
        body["enabled"] = enabled;
    }
    public Settings move(RefCounted owner, string id, Transform3D from, Vector3 motion, GArray exclude)
    {
        var world = (KiwiPhysicsCollisionWorld)owner;
        var bodies = world.bodies;
        if (!bodies.TryGetValue(id, out var bodyValue))
            return new Settings { ["travel"] = motion, ["hits"] = new GArray() };
        using var retainedBody = bodyValue;
        using var body = retainedBody.AsGodotDictionary();
        using var excluded = new Godot.Collections.Array<Rid>();
        foreach (var other in exclude)
        {
            if (!bodies.TryGetValue(other, out var otherValue)) continue;
            using var retainedOther = otherValue;
            using var otherBody = retainedOther.AsGodotDictionary();
            excluded.Add(otherBody["rid"].AsRid());
        }
        using var parameters = new PhysicsTestMotionParameters3D
        {
            From = new Transform3D(from.Basis.Orthonormalized(), from.Origin),
            Motion = motion.IsZeroApprox() ? Vector3.Down * .0001f : motion,
            Margin = .002f, MaxCollisions = 4, RecoveryAsCollision = true, ExcludeBodies = excluded
        };
        using var result = new PhysicsTestMotionResult3D();
        world.query_count++;
        if (!PhysicsServer3D.BodyTestMotion(body["rid"].AsRid(), parameters, result))
            return new Settings { ["travel"] = motion, ["hits"] = new GArray() };
        using var hits = new GArray();
        for (int i = 0; i < result.GetCollisionCount(); i++)
        {
            using var hit = new Settings
            {
                ["normal"] = result.GetCollisionNormal(i), ["point"] = result.GetCollisionPoint(i),
                ["depth"] = result.GetCollisionDepth(i), ["actor"] = Get(world.owners, result.GetColliderRid(i), "")
            };
            hits.Add(hit);
        }
        return new Settings { ["travel"] = result.GetTravel(), ["hits"] = hits };
    }
    public Settings point_motion(RefCounted owner,string id,Vector3 from,Vector3 to,double radius,int layer,int mask,GArray exclude)
    {
        string probe="@probe:"+mask;var bodies=((KiwiPhysicsCollisionWorld)owner).bodies;if(!bodies.ContainsKey(probe))AddBody(owner,probe,new SphereShape3D{Radius=(float)Math.Max(.0001,radius)},Transform3D.Identity,0,mask,true);else{var shape=bodies[probe].AsGodotDictionary()["shape"].As<SphereShape3D>();if(!Mathf.IsEqualApprox(shape.Radius,radius))shape.Radius=(float)Math.Max(.0001,radius);}using var ignored=exclude.Duplicate();ignored.Add(id);var result=move(owner,probe,new Transform3D(Basis.Identity,from),to-from,ignored);var hits=result["hits"].AsGodotArray();if(from.IsEqualApprox(to)&&hits.Count==0){var body=bodies[probe].AsGodotDictionary();var excluded=new Godot.Collections.Array<Rid>{body["rid"].AsRid()};foreach(var other in ignored)if(bodies.ContainsKey(other))excluded.Add(bodies[other].AsGodotDictionary()["rid"].AsRid());using var query=new PhysicsShapeQueryParameters3D{Shape=body["shape"].As<Shape3D>(),Transform=new Transform3D(Basis.Identity,from),CollisionMask=unchecked((uint)mask),Margin=.001f,Exclude=excluded};using var info=PhysicsServer3D.SpaceGetDirectState(((KiwiPhysicsCollisionWorld)owner).space).GetRestInfo(query);((KiwiPhysicsCollisionWorld)owner).query_count++;if(info.Count>0){var normal=info["normal"].AsVector3();double depth=Math.Max(.001,radius-(from-info["point"].AsVector3()).Dot(normal));hits.Add(new Settings{["normal"]=normal,["point"]=info["point"],["depth"]=depth,["actor"]=Get(((KiwiPhysicsCollisionWorld)owner).owners,info["rid"],"")});result["travel"]=normal*(float)Math.Min(depth,radius*2);}}return new Settings{["position"]=from+result["travel"].AsVector3(),["hits"]=hits};
    }
}
