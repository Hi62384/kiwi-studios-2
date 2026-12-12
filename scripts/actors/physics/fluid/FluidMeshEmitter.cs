using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FluidBridgeOperations
{
    private void EmitFromMesh(KiwiFluidBridge owner, KiwiTimelinePhysics controller, string id, Settings state,
        Settings settings, Settings config, int shape, double at, double time, double dt, double clipSpeed, double stateTime)
    {
        if (settings["fluid_source_mode"].AsInt32() == 0) return;
        string source = Get(settings, "fluid_emission_mesh", "").AsString();
        if (source.Length == 0 || source == id || controller._model is not ActorTimeline model ||
            model.clip_for_actor_id(source) is not { } sourceClip || controller._runtime(source) is not { } runtime)
        {
            controller._warn($"{Actor(controller, id).display_name}: Choose a mesh actor for continuous emission.");
            return;
        }
        if (!double.IsFinite(time) || !double.IsFinite(dt) || dt <= 0 || !double.IsFinite(clipSpeed) || clipSpeed <= 0 ||
            !double.IsFinite(sourceClip.start_time) || !double.IsFinite(sourceClip.duration) || sourceClip.duration <= 0 ||
            !double.IsFinite(sourceClip.start_time + sourceClip.duration)) return;
        double sourceEnd = sourceClip.start_time + sourceClip.duration;
        double first = Math.Max(time - dt / clipSpeed, sourceClip.start_time);
        double last = Math.Min(time, sourceEnd);
        if (!(last > first)) return;
        // The source clip's end is exclusive, but the preceding part of this
        // simulation step may still emit from it.
        double sampledEnd = last >= sourceEnd ? Math.BitDecrement(sourceEnd) : last;
        if (!(sampledEnd > first)) return;
        at -= (time - sampledEnd) * clipSpeed;
        dt = (sampledEnd - first) * clipSpeed;
        time = sampledEnd;
        int weatherChannel=Get(settings,"fluid_weather_emission",0).AsInt32();
        using var weatherSettings=weatherChannel!=0?settings.Duplicate(false):null;
        if(weatherSettings!=null)
        {
            if(weatherChannel!=1)return;
            double midpoint=time-dt/(2*clipSpeed);
            double strength=controller.WeatherEmission(controller.animated_world(source,midpoint,true).Origin,midpoint,weatherChannel,source);
            if(strength<=0)return;
            weatherSettings["fluid_emit_rate"]=settings["fluid_emit_rate"].AsDouble()*strength;
            settings=weatherSettings;
        }
        Aabb? region = null;
        if (shape == 3 && Get(settings, "fluid_emission_region", false).AsBool())
        {
            var center = Get(settings, "fluid_region_center", Vector3.Zero).AsVector3();
            var size = Get(settings, "fluid_region_size", Vector3.One).AsVector3().Abs();
            if (!center.IsFinite() || !size.IsFinite() || size[(int)size.MinAxisIndex()] < .001f)
            {
                controller._warn($"{Actor(controller, id).display_name}: The mesh emission region needs a positive size.");
                return;
            }
            region = new Aabb(center - size / 2, size);
        }
        string maskPath = shape == 3 ? Get(settings, "fluid_emission_mask", "").AsString().Trim() : "";
        if (maskPath.StartsWith("uid://", StringComparison.Ordinal))
        {
            long uid = ResourceUid.TextToId(maskPath);
            if (!ResourceUid.HasId(uid))
            {
                controller._warn($"{Actor(controller, id).display_name}: The emission mask resource cannot be found.");
                return;
            }
            maskPath = ResourceUid.GetIdPath(uid);
        }
        else if (ProjectAssetReference.IsProjectRelative(maskPath))
        {
            maskPath = ProjectAssetReference.Resolve(maskPath, ProjectAssetReference.Root());
            if (maskPath.Length == 0)
            {
                controller._warn($"{Actor(controller, id).display_name}: The emission mask path is outside the project.");
                return;
            }
        }
        ulong stamp = maskPath.Length > 0 && Godot.FileAccess.FileExists(maskPath)
            ? Godot.FileAccess.GetModifiedTime(maskPath) : 0;
        float threshold = Get(settings, "fluid_emission_threshold", .5).AsSingle();
        threshold = maskPath.Length == 0 ? 0 : float.IsFinite(threshold) ? Math.Clamp(threshold, .01f, 1) : .5f;
        var sourceActor = model.actor_for_id(source);
        using Settings? shapeValues = sourceActor != null && sourceActor.type_id.ToString() == "basic_shape"
            ? _animation.sampled_values(sourceActor, _clips.local_time(sourceClip, time)) : null;
        if (shapeValues != null)
        {
            ClearEmissionWatches(owner, source);
            using var signatureValues = new GArray();
            foreach (string property in shapeValues.Keys.Select(value => value.AsString()).OrderBy(value => value, StringComparer.Ordinal))
                if (property == "shape" || property is "flip_faces" or "add_uv2" or "uv2_padding" ||
                    new[] { "box_", "sphere_", "cylinder_", "capsule_", "plane_", "prism_", "torus_" }.Any(property.StartsWith))
                    signatureValues.Add(new GArray { property, shapeValues[property] });
            long signature = GD.Hash(signatureValues);
            if (!owner.EmissionShapeSignatures.TryGetValue(source, out long previousSignature) || previousSignature != signature)
            {
                foreach (var old in owner.EmissionSamples.Keys.Where(item => item.Source == source).ToArray())
                    owner.EmissionSamples.Remove(old);
                owner.EmissionShapeSignatures[source] = signature;
            }
        }
        else if (sourceActor != null)
        {
            // Replacing a mesh or changing a source actor's authored settings
            // must invalidate cached emission points, even for non-primitives.
            using var exclude = new Settings();
            foreach (var actor in model.actors) if (actor.id != source) exclude[actor.id] = true;
            using var nodes = _geometry.meshes(runtime, exclude);
            if (!owner.EmissionMeshWatches.TryGetValue(source, out var watches))
            {
                if (owner.EmissionMeshWatches.Count >= 32)
                    ClearEmissionWatches(owner, owner.EmissionMeshWatches.Keys.First());
                owner.EmissionMeshWatches[source] = watches = new Dictionary<ulong, (Mesh Mesh, Action Changed)>();
            }
            var seen = new HashSet<ulong>();
            using var signatureValues = new GArray { sourceActor.values, unchecked((long)runtime.GetInstanceId()) };
            Transform3D inverse = runtime.remote_transform().AffineInverse();
            foreach (Variant value in nodes)
            {
                var node = value.As<MeshInstance3D>();
                if (node?.Mesh is not { } mesh) continue;
                ulong meshId = mesh.GetInstanceId(); seen.Add(meshId);
                using var descriptor = new GArray { unchecked((long)meshId), inverse * node.GlobalTransform, node.Visible, (long)node.Layers };
                signatureValues.Add(descriptor);
                if (watches.ContainsKey(meshId)) continue;
                var weakOwner = new WeakReference<KiwiFluidBridge>(owner);
                Action changed = () =>
                {
                    if (!weakOwner.TryGetTarget(out var bridge) || !GodotObject.IsInstanceValid(bridge)) return;
                    bridge.DirtyEmissionSources[source] = 0;
                };
                mesh.Changed += changed;
                watches[meshId] = (mesh, changed);
            }
            foreach (ulong old in watches.Keys.Where(key => !seen.Contains(key)).ToArray())
            {
                var watch = watches[old];
                if (GodotObject.IsInstanceValid(watch.Mesh)) watch.Mesh.Changed -= watch.Changed;
                watches.Remove(old);
            }
            long signature = GD.Hash(signatureValues);
            if (!owner.EmissionShapeSignatures.TryGetValue(source, out long previousSignature) || previousSignature != signature)
            {
                foreach (var old in owner.EmissionSamples.Keys.Where(item => item.Source == source).ToArray())
                    owner.EmissionSamples.Remove(old);
                owner.EmissionShapeSignatures[source] = signature;
            }
        }
        if (owner.DirtyEmissionSources.TryRemove(source, out _))
            foreach (var old in owner.EmissionSamples.Keys.Where(item => item.Source == source).ToArray())
                owner.EmissionSamples.Remove(old);
        var key = (source, shape, region, maskPath, stamp, threshold);
        if (!owner.EmissionSamples.TryGetValue(key, out var samples))
        {
            samples = PrepareEmissionGeometry(model, runtime, source, shape, region, maskPath, threshold, shapeValues);
            if (owner.EmissionSamples.Count >= 32) owner.EmissionSamples.Remove(owner.EmissionSamples.Keys.First());
            owner.EmissionSamples[key] = samples;
        }
        if (samples.Points.Length == 0)
        {
            controller._warn($"{Actor(controller, id).display_name}: {samples.Error}");
            return;
        }
        var current = controller.animated_world(source, time, true);
        var previous = controller.animated_world(source, time - dt / clipSpeed, true);
        if (controller.states.TryGetValue(source, out var sampled))
        {
            using var sourceState = sampled.AsGodotDictionary();
            if (sourceState["active"].AsBool() && sourceState["initialized"].AsBool() &&
                sourceState["type"].AsInt32() is 0 or 2 && double.IsFinite(stateTime) &&
                double.IsFinite(sourceClip.playback_speed) && sourceClip.playback_speed > 0)
            {
                var statePose = sourceState["pose"].AsTransform3D();
                var linear = sourceState["v"].AsVector3();
                var angular = sourceState["w"].AsVector3();
                double sinceSample = Math.Max(0, stateTime - time) * sourceClip.playback_speed;
                double span = dt / clipSpeed * sourceClip.playback_speed;
                if (statePose.IsFinite() && linear.IsFinite() && angular.IsFinite() && double.IsFinite(sinceSample) && double.IsFinite(span))
                {
                    Transform3D Rewind(double elapsed)
                    {
                        var result = statePose;
                        result.Origin -= linear * (float)elapsed;
                        if (angular.LengthSquared() > .000001f)
                            result.Basis = new Basis(angular.Normalized(), -(float)elapsed * angular.Length()) * statePose.Basis;
                        return result;
                    }
                    current = Rewind(sinceSample);
                    previous = Rewind(sinceSample + span);
                }
            }
        }
        if (Math.Abs(current.Basis.Determinant()) < .000001) return;
        KiwiFluidSolver.EmitMesh(state, settings, current, previous,
            config["velocity"].AsVector3(), samples, at, dt, config["inherit_velocity"].AsBool());
    }

    private static void ClearEmissionWatches(KiwiFluidBridge owner, string source)
    {
        if (!owner.EmissionMeshWatches.Remove(source, out var watches)) return;
        foreach (var watch in watches.Values)
            if (GodotObject.IsInstanceValid(watch.Mesh)) watch.Mesh.Changed -= watch.Changed;
        // Samples must be rebuilt if this source is encountered again without
        // the listener that would otherwise invalidate them.
        foreach (var key in owner.EmissionSamples.Keys.Where(item => item.Source == source).ToArray())
            owner.EmissionSamples.Remove(key);
        owner.EmissionShapeSignatures.Remove(source);
        owner.DirtyEmissionSources.TryRemove(source, out _);
    }

    private ParticleMeshEmission.Samples PrepareEmissionGeometry(ActorTimeline model, ActorRuntime runtime, string source,
        int shape, Aabb? region, string maskPath, float threshold, Settings? shapeValues)
    {
        using var exclude = new Settings();
        foreach (var actor in model.actors)
            if (actor.id != source) exclude[actor.id] = true;
        using var geometry = _geometry.capture(runtime, exclude);
        if (shapeValues != null)
        {
            using var primitive = _geometry.primitive(runtime, shapeValues);
            using var shapeMeshes = geometry["meshes"].AsGodotArray();
            foreach (var value in shapeMeshes)
            {
                using var item = value.AsGodotDictionary();
                if (!Get(item, "primitive", false).AsBool() || Get(item, "actor_id", "").AsString() != source) continue;
                using var surfaces = new GArray();
                for (int surface = 0; surface < primitive.GetSurfaceCount(); surface++)
                    surfaces.Add(primitive.SurfaceGetArrays(surface));
                item["surfaces"] = surfaces;
            }
        }
        uint seed = unchecked((uint)GD.Hash(source));
        if (shape == 4) return ParticleMeshEmission.VolumeSamples(geometry, seed);
        using var mask = maskPath.Length > 0 && Godot.FileAccess.FileExists(maskPath) ? Image.LoadFromFile(maskPath) : null;
        if (maskPath.Length > 0 && (mask == null || mask.IsEmpty()))
            return new(Array.Empty<Vector3>(), Array.Empty<Vector3>(), "Choose a readable emission mask image.");
        int maskWidth = 0, maskHeight = 0;
        if (mask != null)
        {
            maskWidth = mask.GetWidth();
            maskHeight = mask.GetHeight();
            float scale = 2048f / Math.Max(maskWidth, maskHeight);
            if (scale < 1)
            {
                maskWidth = Math.Max(1, Mathf.RoundToInt(maskWidth * scale));
                maskHeight = Math.Max(1, Mathf.RoundToInt(maskHeight * scale));
                mask.Resize(maskWidth, maskHeight, Image.Interpolation.Bilinear);
            }
        }
        var faces = new List<Vector3>();
        var faceUv = mask == null ? null : new List<Vector2>();
        bool mappedSurface = false;
        int examined = 0;
        using var meshes = geometry["meshes"].AsGodotArray();
        foreach (var item in meshes)
        {
            using var mesh = item.AsGodotDictionary();
            var transform = mesh["local"].AsTransform3D();
            using var surfaces = mesh["surfaces"].AsGodotArray();
            foreach (var value in surfaces)
            {
                using var arrays = value.AsGodotArray();
                var positions = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                Vector2[]? uv = null;
                if (faceUv != null)
                {
                    var coordinates = arrays[(int)Mesh.ArrayType.TexUV];
                    if (coordinates.VariantType != Variant.Type.PackedVector2Array) continue;
                    uv = coordinates.AsVector2Array();
                    if (uv.Length != positions.Length) continue;
                    mappedSurface = true;
                }
                var indexData = arrays[(int)Mesh.ArrayType.Index];
                var indices = indexData.VariantType == Variant.Type.PackedInt32Array ? indexData.AsInt32Array() : Array.Empty<int>();
                int count = indices.Length == 0 ? positions.Length : indices.Length;
                examined += count;
                if (examined > 300000 || count % 3 != 0) return InvalidSurface();
                for (int index = 0; index < count; index += 3)
                {
                    int a = indices.Length == 0 ? index : indices[index];
                    int b = indices.Length == 0 ? index + 1 : indices[index + 1];
                    int c = indices.Length == 0 ? index + 2 : indices[index + 2];
                    if ((uint)a >= positions.Length || (uint)b >= positions.Length || (uint)c >= positions.Length)
                        return InvalidSurface();
                    var first = new NozzleVertex(transform * positions[a], uv?[a] ?? Vector2.Zero);
                    var second = new NozzleVertex(transform * positions[b], uv?[b] ?? Vector2.Zero);
                    var third = new NozzleVertex(transform * positions[c], uv?[c] ?? Vector2.Zero);
                    if (region is { } bounds) ClipFace(first, second, third, bounds, faces, faceUv);
                    else
                    {
                        faces.Add(first.Position); faces.Add(second.Position); faces.Add(third.Position);
                        if (faceUv != null) { faceUv.Add(first.Uv); faceUv.Add(second.Uv); faceUv.Add(third.Uv); }
                    }
                    if (faces.Count > 300000) return InvalidSurface();
                }
            }
        }
        if (faceUv != null && !mappedSurface)
            return new(Array.Empty<Vector3>(), Array.Empty<Vector3>(), "The emission mask needs UV coordinates on the mesh.");
        return faces.Count == 0 && region.HasValue
            ? new(Array.Empty<Vector3>(), Array.Empty<Vector3>(), "No mesh surface crosses the emission region.")
            : ParticleMeshEmission.SurfaceSamples(faces.ToArray(), seed, faceUv?.ToArray(), mask == null ? null : Allows);

        bool Allows(Vector2 uv)
        {
            if (!uv.IsFinite() || uv.X < 0 || uv.Y < 0 || uv.X > 1 || uv.Y > 1) return false;
            // Sample coverage bilinearly in UV space so painted soft edges and
            // small masks do not become blocky emission boundaries.
            float x = Math.Clamp(uv.X * maskWidth - .5f, 0, maskWidth - 1);
            float y = Math.Clamp(uv.Y * maskHeight - .5f, 0, maskHeight - 1);
            int x0 = (int)x, y0 = (int)y;
            int x1 = Math.Min(maskWidth - 1, x0 + 1), y1 = Math.Min(maskHeight - 1, y0 + 1);
            float Coverage(int px, int py)
            {
                var color = mask!.GetPixel(px, py);
                float coverage = color.A * color.Luminance;
                return float.IsFinite(coverage) ? Math.Clamp(coverage, 0, 1) : 0;
            }
            float top = Mathf.Lerp(Coverage(x0, y0), Coverage(x1, y0), x - x0);
            float bottom = Mathf.Lerp(Coverage(x0, y1), Coverage(x1, y1), x - x0);
            return Mathf.Lerp(top, bottom, y - y0) >= threshold;
        }
    }

    private readonly record struct NozzleVertex(Vector3 Position, Vector2 Uv)
    {
        internal NozzleVertex Lerp(NozzleVertex other, float weight) =>
            new(Position.Lerp(other.Position, weight), Uv.Lerp(other.Uv, weight));
    }

    private static void ClipFace(NozzleVertex a, NozzleVertex b, NozzleVertex c, Aabb bounds, List<Vector3> faces, List<Vector2>? uv)
    {
        Span<NozzleVertex> polygon = stackalloc NozzleVertex[10];
        Span<NozzleVertex> clipped = stackalloc NozzleVertex[10];
        polygon[0] = a;
        polygon[1] = b;
        polygon[2] = c;
        int count = 3;
        for (int plane = 0; plane < 6; plane++)
        {
            int axis = plane / 2;
            bool minimum = plane % 2 == 0;
            float edge = (minimum ? bounds.Position : bounds.End)[axis];
            float Signed(NozzleVertex point) => minimum ? point.Position[axis] - edge : edge - point.Position[axis];
            int written = 0;
            var previous = polygon[count - 1];
            float distance = Signed(previous);
            for (int i = 0; i < count; i++)
            {
                var next = polygon[i];
                float side = Signed(next);
                if (distance < 0 && side > 0 || distance > 0 && side < 0)
                    clipped[written++] = previous.Lerp(next, distance / (distance - side));
                if (side >= 0) clipped[written++] = next;
                previous = next;
                distance = side;
            }
            if (written < 3) return;
            clipped[..written].CopyTo(polygon);
            count = written;
        }
        for (int i = 1; i < count - 1; i++)
        {
            faces.Add(polygon[0].Position);
            faces.Add(polygon[i].Position);
            faces.Add(polygon[i + 1].Position);
            if (uv != null)
            {
                uv.Add(polygon[0].Uv);
                uv.Add(polygon[i].Uv);
                uv.Add(polygon[i + 1].Uv);
            }
        }
    }

    private static ParticleMeshEmission.Samples InvalidSurface() =>
        new(Array.Empty<Vector3>(), Array.Empty<Vector3>(), "Emission needs valid triangle geometry within the face budget.");
}
