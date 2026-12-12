using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class EnvironmentAnimatedOcclusion
{
    internal const int MaximumBoxes = 16; // Shared budget for every supported shape.
    private const int MaximumTriangles = 512;
    private const int MaximumTotalTriangles = 2048;
    internal enum ShapeKind { Box, Sphere, Cylinder, Capsule, Convex, Triangles }
    internal readonly record struct HullPlane(Vector3 Normal, float Distance);

    internal readonly record struct BoxFrame(Transform3D EnvironmentToBox, Vector3 Up, Vector3 Half)
    {
        internal ShapeKind Kind { get; init; }
        internal HullPlane[]? Planes { get; init; }
        internal Vector3[]? Faces { get; init; }

        internal bool Covers(Vector3 probe)
        {
            var origin = EnvironmentToBox * probe;
            if (!origin.IsFinite() || !Up.IsFinite()) return false;
            double start = .0001, end = 4096;
            // Cheap local AABB broadphase; never report rounded or concave
            // geometry as a box if the actual analytic/triangle ray misses.
            if (!ClipBox(origin, Up, Half, ref start, ref end)) return false;
            return Kind switch
            {
                ShapeKind.Sphere => Sphere(origin, Up, Vector3.Zero, Half.X, start, end),
                ShapeKind.Cylinder => Cylinder(origin, Up, Half.X, Half.Y, start, end),
                ShapeKind.Capsule => Capsule(origin, Up, Half.X, Half.Y, start, end),
                ShapeKind.Convex => Convex(origin, Up, Planes, start, end),
                ShapeKind.Triangles => TriangleMesh(origin, Up, Faces, start, end),
                _ => true
            };
        }

        private static bool ClipBox(Vector3 origin, Vector3 direction, Vector3 half, ref double start, ref double end)
        {
            for (int axis = 0; axis < 3; axis++)
            {
                if (!Slab(origin[axis], direction[axis], half[axis], ref start, ref end)) return false;
            }
            return true;
        }

        private static bool Slab(double origin, double direction, double extent, ref double start, ref double end)
        {
            if (Math.Abs(direction) < 1e-10) return Math.Abs(origin) <= extent;
            double a = (-extent - origin) / direction, b = (extent - origin) / direction;
            start = Math.Max(start, Math.Min(a, b)); end = Math.Min(end, Math.Max(a, b));
            return start <= end;
        }

        private static bool Sphere(Vector3 origin, Vector3 direction, Vector3 center, double radius, double start, double end)
        {
            var offset = origin - center;
            return Quadratic(direction.LengthSquared(), offset.Dot(direction), offset.LengthSquared() - radius * radius, ref start, ref end);
        }

        private static bool Cylinder(Vector3 origin, Vector3 direction, double radius, double halfHeight, double start, double end)
        {
            if (!Slab(origin.Y, direction.Y, halfHeight, ref start, ref end)) return false;
            return Quadratic((double)direction.X * direction.X + (double)direction.Z * direction.Z,
                (double)origin.X * direction.X + (double)origin.Z * direction.Z,
                (double)origin.X * origin.X + (double)origin.Z * origin.Z - radius * radius, ref start, ref end);
        }

        private static bool Capsule(Vector3 origin, Vector3 direction, float radius, float halfHeight, double start, double end)
        {
            float segment = Math.Max(0, halfHeight - radius);
            return Cylinder(origin, direction, radius, segment, start, end) ||
                Sphere(origin, direction, Vector3.Up * segment, radius, start, end) ||
                Sphere(origin, direction, Vector3.Down * segment, radius, start, end);
        }

        // Clip a line segment against a*t*t + 2*b*t + c <= 0.
        private static bool Quadratic(double a, double b, double c, ref double start, ref double end)
        {
            if (a <= 1e-18) return c <= 0;
            double discriminant = b*b - a*c;
            if (discriminant < 0) return false;
            double root = Math.Sqrt(Math.Max(0, discriminant));
            start = Math.Max(start, (-b-root)/a); end = Math.Min(end, (-b+root)/a);
            return start <= end;
        }

        private static bool Convex(Vector3 origin, Vector3 direction, HullPlane[]? planes, double start, double end)
        {
            if (planes == null || planes.Length < 4) return false;
            foreach (var plane in planes)
            {
                double offset = plane.Distance - plane.Normal.Dot(origin);
                double speed = plane.Normal.Dot(direction);
                if (Math.Abs(speed) < 1e-9) { if (offset < -1e-5) return false; continue; }
                if (speed > 0) end = Math.Min(end, offset/speed);
                else start = Math.Max(start, offset/speed);
                if (start > end + 1e-6) return false;
            }
            return start <= end + 1e-6;
        }

        private static bool TriangleMesh(Vector3 origin, Vector3 direction, Vector3[]? faces, double start, double end)
        {
            if (faces == null) return false;
            for (int i = 0; i + 2 < faces.Length; i += 3)
            {
                var edge1 = faces[i+1] - faces[i]; var edge2 = faces[i+2] - faces[i];
                var cross = direction.Cross(edge2);
                double determinant = edge1.Dot(cross);
                if (Math.Abs(determinant) < 1e-10) continue;
                double inv = 1/determinant;
                var relative = origin - faces[i];
                double u = relative.Dot(cross) * inv;
                if (u < -1e-6 || u > 1+1e-6) continue;
                var q = relative.Cross(edge1);
                double v = direction.Dot(q) * inv;
                if (v < -1e-6 || u+v > 1+1e-6) continue;
                double hit = edge2.Dot(q) * inv;
                if (hit >= start-1e-5 && hit <= end+1e-5) return true;
            }
            return false;
        }
    }

    internal static HullPlane[] ConvexPlanes(Vector3[] points)
    {
        // Small authored convex shapes only. Planes are computed once during
        // capture and shared by all timeline intervals, not rebuilt per ray.
        if (points.Length is < 4 or > 32 || points.Any(p=>!p.IsFinite())) return Array.Empty<HullPlane>();
        float extent = Math.Max(.001f, points.Max(p=>p.Abs().Length()));
        float epsilon = Math.Max(1e-6f, extent*1e-5f);
        var planes = new List<HullPlane>(64);
        for (int a=0;a<points.Length-2;a++)
        for (int b=a+1;b<points.Length-1;b++)
        for (int c=b+1;c<points.Length;c++)
        {
            var normal = (points[b]-points[a]).Cross(points[c]-points[a]);
            if (normal.LengthSquared() < epsilon*epsilon*epsilon*epsilon) continue;
            normal = normal.Normalized();
            float distance = normal.Dot(points[a]);
            bool positive=false,negative=false;
            foreach (var point in points)
            {
                float side=normal.Dot(point)-distance;
                positive |= side>epsilon; negative |= side < -epsilon;
                if (positive && negative) break;
            }
            if (positive==negative) continue;
            if (positive) { normal=-normal;distance=-distance; }
            if (planes.Any(p=>p.Normal.Dot(normal)>.99999f && Math.Abs(p.Distance-distance)<epsilon*2)) continue;
            if (planes.Count>=128) return Array.Empty<HullPlane>();
            planes.Add(new HullPlane(normal,distance));
        }
        return planes.Count>=4?planes.ToArray():Array.Empty<HullPlane>();
    }

    private readonly record struct BakedSource(EnvironmentBakedShelterTrack Track,ActorClip Clip,Transform3D Relative,
        Vector3 Half,ShapeKind Kind,HullPlane[]? Planes,Vector3[]? Faces,int[]? ClothIndices);

    private readonly record struct Source(string ActorId, ActorClip Clip, Transform3D Relative, Vector3 Half,
        ShapeKind Kind, HullPlane[]? Planes, Vector3[]? Faces);

    private static bool TryShape(Shape3D? shape, int remainingTriangles, out Vector3 half,
        out ShapeKind kind, out HullPlane[]? planes, out Vector3[]? faces)
    {
        half=Vector3.Zero;kind=ShapeKind.Box;planes=null;faces=null;
        switch(shape)
        {
            case BoxShape3D box: half=box.Size*.5f;break;
            case SphereShape3D sphere: kind=ShapeKind.Sphere;half=Vector3.One*sphere.Radius;break;
            case CylinderShape3D cylinder: kind=ShapeKind.Cylinder;half=new Vector3(cylinder.Radius,cylinder.Height*.5f,cylinder.Radius);break;
            case CapsuleShape3D capsule: kind=ShapeKind.Capsule;half=new Vector3(capsule.Radius,Math.Max(capsule.Radius,capsule.Height*.5f),capsule.Radius);break;
            case ConvexPolygonShape3D convex:
                var points=convex.Points;
                planes=ConvexPlanes(points);
                if(planes.Length==0)return false;
                kind=ShapeKind.Convex;
                foreach(var point in points)half=half.Max(point.Abs());
                break;
            case ConcavePolygonShape3D mesh:
                if(remainingTriangles<=0)return false;
                var triangles=mesh.GetFaces();
                if(triangles.Length==0 || triangles.Length%3!=0 ||
                    triangles.Length/3>Math.Min(MaximumTriangles,remainingTriangles) || triangles.Any(p=>!p.IsFinite()))return false;
                kind=ShapeKind.Triangles;faces=triangles;
                foreach(var point in triangles)half=half.Max(point.Abs());
                half=half.Max(Vector3.One*.0001f);
                break;
            default:return false;
        }
        return half.IsFinite() && half.X>0 && half.Y>0 && half.Z>0;
    }

    private readonly Func<double, BoxFrame[]> _sample;
    private BoxFrame[][] _frames = Array.Empty<BoxFrame[]>();
    internal int Signature { get; }
    internal double[] Events { get; }
    internal Rid[] Exclusions { get; }

    internal EnvironmentAnimatedOcclusion(int signature, double[] events, Func<double, BoxFrame[]> sample, Rid[] exclusions)
    { Signature = signature; Events = events; _sample = sample; Exclusions = exclusions; }

    internal void Prepare(IReadOnlyList<double> times)
    {
        _frames = new BoxFrame[times.Count][];
        for (int i = 0; i < times.Count; i++) _frames[i] = _sample(times[i]);
    }

    internal bool Covers(int interval, Vector3 point)
    {
        if ((uint)interval >= (uint)_frames.Length || !point.IsFinite()) return false;
        foreach (var box in _frames[interval]) if (box.Covers(point)) return true;
        return false;
    }

    internal static EnvironmentAnimatedOcclusion? Capture(KiwiEnvironmentRuntime environment, IEnumerable<PhysicsBody3D> bodies,
        EnvironmentBakedShelterCache bakedCache)
    {
        if (environment.GetParent() is not EnvironmentActorRuntime { actor: { } environmentActor } owner) return null;
        var viewport = environment.GetViewport();
        var editor = environment.GetTree().GetNodesInGroup("actor_timeline_editors").OfType<ActorTimelineEditor>()
            .FirstOrDefault(candidate => candidate.runtime_holder?.GetViewport() == viewport && candidate.physics._model != null);
        if (editor == null || editor.runtime_holder is not { } holder || !Valid(owner.GlobalTransform)) return null;
        var sources = new List<Source>(MaximumBoxes);
        var bakedSources=new List<BakedSource>(MaximumBoxes);
        var exclusions = new List<Rid>(MaximumBoxes);
        int triangleCount=0;
        var relativeEnvironment = owner.GlobalTransform.AffineInverse() * environment.GlobalTransform;
        var hash = new HashCode();
        hash.Add(relativeEnvironment); hash.Add(holder.GlobalTransform);
        hash.Add(editor.physics.signature);
        // Do not allocate/sort thousands of generated terrain body paths.
        // Only scene-actor collider candidates can supply authored history.
        var authoredBodies = bodies.Where(body => GodotObject.IsInstanceValid(body) && body.IsInsideTree() &&
                body is StaticBody3D && (body.CollisionLayer & EnvironmentPrecipitationSurfaces.CollisionMask) != 0)
            .Select(body => (Body: body, Actor: FindActor(body)))
            .Where(candidate => candidate.Actor != null && candidate.Actor is not EnvironmentActorRuntime)
            .OrderBy(candidate => candidate.Body.GetPath().ToString(), StringComparer.Ordinal);
        foreach (var candidateBody in authoredBodies)
        {
            // Authored rigid primitives and bounded mesh shapes are sampled
            // exactly in their local space. Live simulated bodies and deformers
            // retain the existing current-time physics query fallback.
            var body = candidateBody.Body;
            if (body.ProcessMode == Node.ProcessModeEnum.Disabled || !body.CanProcess()) continue;
            var actor = candidateBody.Actor;
            if (actor is null || actor is EnvironmentActorRuntime || actor.actor is not { } data ||
                !Valid(actor.GlobalTransform) || editor.model.clip_for_actor_id(data.id) is not { } clip ||
                !double.IsFinite(clip.start_time) || !double.IsFinite(clip.duration) || clip.duration <= 0) continue;
            using var physics = data.get_value("physics", new Godot.Collections.Dictionary()).AsGodotDictionary();
            if (physics.GetValueOrDefault("enabled", false).AsBool()) continue;
            var candidates = new List<Source>();
            bool unsupported = false;
            int candidateTriangles=0;
            foreach (var child in body.GetChildren())
            {
                if (child is CollisionPolygon3D) { unsupported = true; break; }
                if (child is not CollisionShape3D shape || shape.Disabled) continue;
                if (!Valid(shape.GlobalTransform) || !TryShape(shape.Shape,MaximumTotalTriangles-triangleCount-candidateTriangles,
                    out var half,out var kind,out var planes,out var faces))
                { unsupported = true; break; }
                var relative = actor.GlobalTransform.AffineInverse() * shape.GlobalTransform;
                candidates.Add(new Source(data.id, clip, relative, half,kind,planes,faces));
                candidateTriangles += (faces?.Length??0)/3;
                if (sources.Count + candidates.Count > MaximumBoxes) { unsupported = true; break; }
            }
            if (unsupported || candidates.Count == 0) continue;
            sources.AddRange(candidates); exclusions.Add(body.GetRid()); triangleCount+=candidateTriangles;
            hash.Add(body.GetInstanceId());
            foreach (var candidate in candidates)
            {
                hash.Add(candidate.ActorId); hash.Add(candidate.Relative); hash.Add(candidate.Half); hash.Add(candidate.Kind);
                if(candidate.Planes!=null)foreach(var plane in candidate.Planes)hash.Add(plane);
                if(candidate.Faces!=null)foreach(var point in candidate.Faces)hash.Add(point);
            }
            if (sources.Count >= MaximumBoxes) break;
        }
        // Physics runs in a separate collision world. Project already baked
        // motion into weather history without stepping that world or mutating it.
        bakedCache.Begin();
        var physicsEngine=editor.physics;
        int movingTriangles=0,clothActors=0;
        var capturedBakedIds=new HashSet<string>(StringComparer.Ordinal);
        if(!physicsEngine.pending&&!physicsEngine.dirty&&!string.IsNullOrEmpty(physicsEngine.signature))
        foreach(var data in editor.model.actors.OrderBy(a=>a.id,StringComparer.Ordinal))
        {
            if(sources.Count+bakedSources.Count>=MaximumBoxes)break;
            if(data.id==environmentActor.id||physicsEngine.is_baking(data.id)||
                !physicsEngine.prototypes.TryGetValue(data.id,out var prototypeValue)||
                editor.model.clip_for_actor_id(data.id) is not { } clip||
                !double.IsFinite(clip.start_time)||!double.IsFinite(clip.duration)||clip.duration<=0||
                data.animation_tracks.Any(track=>track.path.Length>0&&track.path[0]=="physics")||
                data.animation_previews.Count>0||
                data.get_value("destruction_enabled",false).AsBool()||data.get_value("structure_enabled",false).AsBool())continue;
            using var config=KiwiPhysicsSettings.authored(data);
            if(!config["enabled"].AsBool()||!config["collision"].AsBool()||
                (unchecked((uint)config["layer"].AsInt32())&EnvironmentPrecipitationSurfaces.CollisionMask)==0||
                config["mode"].AsInt32()!=4)continue;
            int type=config["type"].AsInt32();
            if(type is not (0 or 4))continue;
            using var bake=config["bake"].AsGodotDictionary();
            int[]? indices=null;
            int pointCount=0;
            if(type==4)
            {
                if(clothActors>=4)continue;
                using var prototype=prototypeValue.AsGodotDictionary();
                using var graph=prototype["graph"].AsGodotDictionary();
                if(!graph.TryGetValue("contact_faces",out var rawIndices)||!graph.TryGetValue("rest",out var rest))continue;
                indices=rawIndices.AsInt32Array();pointCount=rest.AsVector3Array().Length;
                if(pointCount is <3 or >256||indices.Length<3||indices.Length%3!=0||
                    indices.Length/3>Math.Min(256-movingTriangles,128)||
                    indices.Any(index=>index<0||index>=pointCount))continue;
            }
            var track=bakedCache.Get(data,clip,physicsEngine,bake,pointCount);
            if(track==null)continue;
            var candidates=new List<BakedSource>();
            int candidateTriangles=0;
            if(indices!=null)
                candidates.Add(new BakedSource(track,clip,Transform3D.Identity,Vector3.Zero,ShapeKind.Triangles,null,null,indices));
            else
            {
                if(!physicsEngine.world.bodies.TryGetValue(data.id,out var collider))continue;
                using var body=collider.AsGodotDictionary();
                bool AddShape(Godot.Collections.Dictionary entry)
                {
                    if(sources.Count+bakedSources.Count+candidates.Count>=MaximumBoxes||
                        !TryShape(entry.GetValueOrDefault("shape").As<Shape3D>(),MaximumTotalTriangles-triangleCount-candidateTriangles,
                        out var half,out var kind,out var planes,out var faces))return false;
                    var relative=entry.GetValueOrDefault("offset",Transform3D.Identity).AsTransform3D();
                    if(!Valid(relative))return false;
                    candidateTriangles+=(faces?.Length??0)/3;
                    candidates.Add(new BakedSource(track,clip,relative,half,kind,planes,faces,null));
                    return true;
                }
                bool supported=true;
                if(body.TryGetValue("compound",out var compound))
                {
                    using var parts=compound.AsGodotArray();
                    foreach(var item in parts)
                    {using var part=item.AsGodotDictionary();if(!AddShape(part)){supported=false;break;}}
                }
                else supported=AddShape(body);
                if(!supported)continue;
            }
            if(candidates.Count==0)continue;
            bakedSources.AddRange(candidates);
            capturedBakedIds.Add(data.id);
            triangleCount+=candidateTriangles;movingTriangles+=(indices?.Length??0)/3;
            if(indices!=null)clothActors++;
            hash.Add(data.id);hash.Add(track.Signature);
            foreach(var candidate in candidates)
            {
                hash.Add(candidate.Relative);hash.Add(candidate.Half);hash.Add(candidate.Kind);
                if(candidate.Planes!=null)foreach(var plane in candidate.Planes)hash.Add(plane);
                if(candidate.Faces!=null)foreach(var point in candidate.Faces)hash.Add(point);
                if(candidate.ClothIndices!=null)foreach(int index in candidate.ClothIndices)hash.Add(index);
            }
        }
        bakedCache.End();
        // Only replace current-time scene collision for actors whose entire
        // supported physical shape and active clip were successfully sampled.
        if(capturedBakedIds.Count>0)
            foreach(var body in bodies)
            {
                if(!GodotObject.IsInstanceValid(body)||!body.IsInsideTree()||
                    FindActor(body)?.actor is not { } actor||!capturedBakedIds.Contains(actor.id))continue;
                var rid=body.GetRid();if(!exclusions.Contains(rid))exclusions.Add(rid);
                hash.Add(body.GetInstanceId());
            }
        if (sources.Count == 0 && bakedSources.Count==0) return null;

        // Include every transform/remote-driver track that can change the
        // captured actors' authored poses (including parents). No live
        // simulation state is read for historical timestamps.
        var events = new SortedSet<double>();
        void Event(double at)
        {
            if (!double.IsFinite(at) || at < 0) return;
            events.Add(at);
            if (events.Count > 160) events.Remove(events.Min);
        }
        foreach(var source in bakedSources)
        {
            var times=source.Track.Times;
            for(int i=0;i<times.Length;i+=Math.Max(1,(times.Length-1)/8))Event(times[i]);
            Event(times[^1]);
        }
        foreach (var data in editor.model.actors)
        {
            if (editor.model.clip_for_actor_id(data.id) is not { } clip ||
                !double.IsFinite(clip.playback_speed) || clip.playback_speed == 0) continue;
            hash.Add(data.id); hash.Add(data.parent_id); hash.Add(clip.start_time); hash.Add(clip.duration);
            hash.Add(clip.source_offset); hash.Add(clip.playback_speed);
            Event(clip.start_time); Event(clip.start_time + clip.duration);
            foreach (string property in new[] { "position", "rotation", "scale", "remote_actor", "set_position", "set_rotation", "set_scale", "model_basis_residual" })
                hash.Add(GD.Hash(data.get_value(new StringName(property))));
            foreach (var track in data.animation_tracks)
            {
                if (track.path.Length != 1 || track.path[0] is not ("position" or "rotation" or "scale" or "remote_actor" or "set_position" or "set_rotation" or "set_scale")) continue;
                hash.Add(track.path[0]); hash.Add(track.component); hash.Add(GD.Hash(track.component_base));
                foreach (var key in track.keys)
                {
                    hash.Add(key.time); hash.Add(GD.Hash(key.value)); hash.Add(key.interpolation); hash.Add(key.attenuation);
                    hash.Add(key.curve_template); hash.Add(key.curve_adjustment);
                    if (key.value_curve is { } curve)
                        for (int p = 0; p < curve.PointCount; p++)
                        { hash.Add(curve.GetPointPosition(p)); hash.Add(curve.GetPointLeftTangent(p)); hash.Add(curve.GetPointRightTangent(p)); }
                    Event(clip.start_time + (key.time - clip.source_offset) / clip.playback_speed);
                }
            }
        }

        return new EnvironmentAnimatedOcclusion(hash.ToHashCode(), events.ToArray(), At, exclusions.ToArray());

        BoxFrame[] At(double time)
        {
            var environmentPose = holder.GlobalTransform * editor.physics.animated_world(environmentActor.id, time, false) * relativeEnvironment;
            if (!Valid(environmentPose)) return Array.Empty<BoxFrame>();
            var boxes = new List<BoxFrame>(sources.Count+bakedSources.Count);
            var poses = new Dictionary<string, Transform3D>(StringComparer.Ordinal);
            foreach (var source in sources)
            {
                if (!source.Clip.contains_time(time)) continue;
                if (!poses.TryGetValue(source.ActorId, out var actorPose))
                {
                    actorPose = holder.GlobalTransform * editor.physics.animated_world(source.ActorId, time, false);
                    poses[source.ActorId] = actorPose;
                }
                var pose = actorPose * source.Relative;
                if (!Valid(pose)) continue;
                var inverse = pose.AffineInverse();
                boxes.Add(new BoxFrame(inverse * environmentPose, inverse.Basis * Vector3.Up, source.Half)
                    {Kind=source.Kind,Planes=source.Planes,Faces=source.Faces});
            }
            var sceneToWorld=holder.GlobalTransform;
            if(Valid(sceneToWorld))
            {
                var worldToScene=sceneToWorld.AffineInverse();
                foreach(var source in bakedSources)
                {
                    if(!source.Clip.contains_time(time)||!source.Track.TrySample(time,out var sample))continue;
                    if(source.ClothIndices!=null)
                    {
                        var deformed=EnvironmentBakedShelterTrack.TriangleFrame(sample,source.ClothIndices,
                            worldToScene*environmentPose,worldToScene.Basis*Vector3.Up);
                        if(deformed is { } frame)boxes.Add(frame);
                    }
                    else
                    {
                        // Match the physics collision world's absolute scale and orthonormal basis.
                        var bodyPose=new Transform3D(sample.Pose.Basis.Orthonormalized()*Basis.FromScale(sample.Pose.Basis.Scale.Abs()),sample.Pose.Origin);
                        var pose=sceneToWorld*bodyPose*source.Relative;
                        if(!Valid(pose))continue;
                        var inverse=pose.AffineInverse();
                        boxes.Add(new BoxFrame(inverse*environmentPose,inverse.Basis*Vector3.Up,source.Half)
                            {Kind=source.Kind,Planes=source.Planes,Faces=source.Faces});
                    }
                }
            }
            return boxes.ToArray();
        }
    }

    private static ActorRuntime? FindActor(PhysicsBody3D body)
    {
        for (Node? parent = body.GetParent(); parent != null; parent = parent.GetParent())
            if (parent is ActorRuntime actor) return actor;
        return null;
    }

    private static bool Valid(Transform3D pose) => pose.IsFinite() && Math.Abs(pose.Basis.Determinant()) > 1e-8f;
}
