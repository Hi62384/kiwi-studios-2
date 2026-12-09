using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal static class FluidSurfaceCoupling
{
    internal static void Apply(KiwiTimelinePhysics physics, string fluidId, Settings state, Settings fluid, Settings config,
        RigidContactFeedback feedback, double time, double step, Vector3 gravity)
    {
        float drag = Math.Clamp(fluid.GetValueOrDefault("fluid_flow_drag", 0f).AsSingle(), 0, 4);
        float buoyancy = Math.Clamp(fluid.GetValueOrDefault("fluid_buoyancy", 0f).AsSingle(), 0, 2);
        float density = fluid["fluid_density"].AsSingle();
        float spacing = fluid["spacing"].AsSingle();
        float maximumSpeed = fluid.GetValueOrDefault("fluid_max_speed", 100f).AsSingle();
        bool samplePrimitives = fluid.GetValueOrDefault("fluid_primitive_surfaces", false).AsBool();
        bool sampleMeshes = fluid.GetValueOrDefault("fluid_mesh_surfaces", false).AsBool();
        if (!(density > 0 && spacing > 0) || !float.IsFinite(density) || !float.IsFinite(spacing) ||
            !double.IsFinite(step) || step <= 0) return;
        float radius = spacing * 2.05f;
        float radiusSquared = radius * radius;
        if (!float.IsFinite(radius) || !float.IsFinite(radiusSquared) || radiusSquared <= 0) return;
        float normalization = 315 / (64 * Mathf.Pi * radius * radiusSquared);
        if (!float.IsFinite(normalization)) return;
        float gravityMagnitude = gravity.IsFinite() ? gravity.Length() : 0;
        if (!float.IsFinite(gravityMagnitude)) gravityMagnitude = 0;
        if (!(drag > 0) && !(buoyancy > 0 && gravityMagnitude > 1e-4f)) return;
        var points = state["points"].AsVector3Array();
        if (points.Length == 0) return;
        var velocities = state["velocities"].AsVector3Array();
        var masses = state["fluid_masses"].AsFloat32Array();
        var births = state.GetValueOrDefault("fluid_birth_times", Array.Empty<double>()).AsFloat64Array();
        double fluidTime = state.GetValueOrDefault("fluid_time", double.NaN).AsDouble();
        if (velocities.Length != points.Length || masses.Length != points.Length) return;
        var columns = buoyancy > 0 && gravityMagnitude > 1e-4f
            ? new FluidColumns(gravity / -gravityMagnitude, radius, points.Length) : null;
        if (!(drag > 0) && columns == null) return;

        bool TryCell(Vector3 point, out Vector3I cell)
        {
            double x = Math.Floor((double)point.X / radius), y = Math.Floor((double)point.Y / radius), z = Math.Floor((double)point.Z / radius);
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z) ||
                x <= int.MinValue || x >= int.MaxValue || y <= int.MinValue || y >= int.MaxValue || z <= int.MinValue || z >= int.MaxValue)
            { cell = default; return false; }
            cell = new Vector3I((int)x, (int)y, (int)z);
            return true;
        }
        // Most occupied cells are sparse. Flat linked indices avoid allocating
        // a separate List for each cell while retaining insertion order.
        var grid = new Dictionary<Vector3I, (int First, int Last)>();
        var next = new int[points.Length];
        var active = new float[points.Length];
        Array.Fill(next, -1);
        var liquidBounds = new Aabb();
        bool hasBounds = false;
        for (int index = 0; index < points.Length; index++)
        {
            if (!points[index].IsFinite() || !velocities[index].IsFinite() ||
                !float.IsFinite(masses[index]) || !(masses[index] > 0)) continue;
            active[index] = index < births.Length && double.IsFinite(births[index]) && double.IsFinite(fluidTime)
                ? (float)Math.Clamp((fluidTime - births[index]) / step, 0, 1) : 1;
            if (active[index] <= 0) continue;
            if (!TryCell(points[index], out var cell)) continue;
            liquidBounds = hasBounds ? liquidBounds.Expand(points[index]) : new Aabb(points[index], Vector3.Zero);
            hasBounds = true;
            if (grid.TryGetValue(cell, out var bucket))
            {
                next[bucket.Last] = index;
                grid[cell] = (bucket.First, index);
            }
            else grid[cell] = (index, index);
            columns?.Add(points[index], active[index]);
        }
        if (!hasBounds) return;
        liquidBounds = liquidBounds.Grow(radius * 1.2f);
        var candidates = new List<(int Index, float Weight)>();
        var pressureWeights = new Dictionary<int, float>();
        var surface = new List<FluidContactSurfaces.Sample>(72);
        bool changed = false;
        foreach (var entry in physics.prototypes)
        {
            string id = entry.Key.AsString();
            if (id == fluidId || !physics.states.TryGetValue(id, out var rawBody)) continue;
            using var body = rawBody.AsGodotDictionary();
            if (!body.GetValueOrDefault("active", false).AsBool() || !body.GetValueOrDefault("responds", false).AsBool() ||
                body.GetValueOrDefault("destruction_detached", false).AsBool()) continue;
            using var prototype = entry.Value.AsGodotDictionary();
            using var geometry = prototype["geometry"].AsGodotDictionary();
            var local = geometry.GetValueOrDefault("collision_bounds", geometry["bounds"]).AsAabb();
            var meshBounds = geometry["bounds"].AsAabb();
            var pose = body["pose"].AsTransform3D();
            Shape3D? shape = null;
            var offset = Transform3D.Identity;
            if (samplePrimitives && FluidContactSurfaces.TryPrimitive(physics.world, id, out shape, out offset, out var bounds))
                local = bounds;
            else shape = null;
            // Mesh sampling can extend beyond an actor's simplified collision
            // shape. Include its visual bounds in the broad-phase query.
            var broadBounds = local;
            bool validLocal = local.Position.IsFinite() && local.Size.IsFinite() &&
                local.Size.X > 0 && local.Size.Y > 0 && local.Size.Z > 0;
            if (sampleMeshes && meshBounds.Position.IsFinite() && meshBounds.Size.IsFinite() &&
                meshBounds.Size.X > 0 && meshBounds.Size.Y > 0 && meshBounds.Size.Z > 0)
                broadBounds = validLocal ? local.Merge(meshBounds) : meshBounds;
            if (!broadBounds.Position.IsFinite() || !broadBounds.Size.IsFinite() || !pose.IsFinite() ||
                Math.Abs(pose.Basis.Determinant()) < 1e-8 || !liquidBounds.Intersects(pose * broadBounds) ||
                broadBounds.Size.X <= 0 || broadBounds.Size.Y <= 0 || broadBounds.Size.Z <= 0) continue;
            using var target = physics.debris.settings(physics, id, time);
            if (!target.GetValueOrDefault("collision", false).AsBool() ||
                (config["layer"].AsInt32() & target["mask"].AsInt32()) == 0 ||
                (config["mask"].AsInt32() & target["layer"].AsInt32()) == 0) continue;

            using var hit = new Settings { ["actor"] = id };
            surface.Clear();
            bool meshSampled = sampleMeshes && FluidContactSurfaces.MeshSurface(geometry, pose, surface);
            if (sampleMeshes && !meshSampled)
                physics._warn("Fluid mesh-surface sampling is unavailable for " + prototype["actor"].As<ActorData>().display_name + "; using its collision bounds or curved primitive.");
            if (!meshSampled && shape != null) FluidContactSurfaces.Primitive(shape, pose * offset, surface);
            else if (!meshSampled && validLocal)
                FluidContactSurfaces.Box(local, pose, radius, surface);
            pressureWeights.Clear();
            var pressure = Vector3.Zero;
            var torque = Vector3.Zero;
            foreach (var (face, normal, area) in surface)
            {
                var sample = face + normal * (spacing * .18f);
                if (!TryCell(sample, out var cell)) continue;
                candidates.Clear();
                float coverage = 0;
                var flow = Vector3.Zero;
                for (int iz = -1; iz <= 1; iz++)
                for (int iy = -1; iy <= 1; iy++)
                for (int ix = -1; ix <= 1; ix++)
                {
                    if (!grid.TryGetValue(cell + new Vector3I(ix, iy, iz), out var bucket)) continue;
                    for (int index = bucket.First; index >= 0; index = next[index])
                    {
                        float distance = sample.DistanceSquaredTo(points[index]);
                        if (distance >= radiusSquared || normal.Dot(points[index] - face) < -spacing * .1f) continue;
                        float kernel = 1 - distance / radiusSquared;
                        float weight = kernel * kernel * kernel * masses[index] * active[index];
                        coverage += weight;
                        flow += velocities[index] * weight;
                        candidates.Add((index, weight));
                    }
                }
                if (!float.IsFinite(coverage) || coverage <= 1e-6f || !flow.IsFinite()) continue;
                hit["point"] = face;
                if (!feedback.Prepare(hit, body)) continue;
                float water = Math.Min(1, coverage * normalization / density);
                if (columns != null)
                {
                    float depth = columns.Depth(sample, face, spacing);
                    float surfacePressure = density * gravityMagnitude * depth * Math.Min(1, water * 2);
                    var pressureImpulse = -normal * (surfacePressure * area * buoyancy * (float)step);
                    if (pressureImpulse.IsFinite() && !pressureImpulse.IsZeroApprox())
                    {
                        pressure += pressureImpulse;
                        torque += (face - pose.Origin).Cross(pressureImpulse);
                        foreach (var (index, support) in candidates)
                            pressureWeights[index] = pressureWeights.GetValueOrDefault(index) + support;
                    }
                }
                if (!(drag > 0)) continue;
                var relative = flow / coverage - hit["velocity"].AsVector3();
                float slip = relative.Length();
                if (!float.IsFinite(slip) || slip <= 1e-4f) continue;
                var direction = relative / slip;
                float incidence = Math.Clamp(.2f + Math.Max(0, -normal.Dot(direction)), 0, 1);
                float inverseMass = hit["fluid_body_inverse_mass"].AsSingle() +
                    hit["fluid_body_inverse_inertia"].AsSingle() * (face - pose.Origin).Cross(direction).LengthSquared();
                foreach (var (index, weight) in candidates)
                {
                    float share = weight / coverage;
                    inverseMass += share * share / masses[index];
                }
                float desired = .5f * density * drag * area * incidence * water * slip * slip * (float)step;
                var impulse = direction * Math.Min(desired, .5f * slip / Math.Max(1e-7f, inverseMass));
                if (!impulse.IsFinite() || impulse.IsZeroApprox()) continue;
                var dragTorque = (face - pose.Origin).Cross(impulse);
                if (!feedback.PreviewNet(id, impulse, dragTorque, out impulse, out dragTorque) ||
                    impulse.IsZeroApprox() && dragTorque.IsZeroApprox()) continue;
                Vector3 dragCenter = Vector3.Zero, dragMoment = Vector3.Zero;
                foreach (var (index, weight) in candidates)
                {
                    float share = weight / coverage;
                    dragCenter += points[index] * share;
                    dragMoment += (points[index] - pose.Origin).Cross(-impulse * share);
                }
                Vector3 dragAngular = Vector3.Zero;
                if (dragCenter.IsFinite() && dragMoment.IsFinite())
                {
                    float xx = 0, yy = 0, zz = 0, xy = 0, xz = 0, yz = 0;
                    foreach (var (index, weight) in candidates)
                    {
                        var r = points[index] - dragCenter;
                        float share = weight / coverage;
                        xx += share * (r.Y * r.Y + r.Z * r.Z); yy += share * (r.X * r.X + r.Z * r.Z);
                        zz += share * (r.X * r.X + r.Y * r.Y); xy -= share * r.X * r.Y;
                        xz -= share * r.X * r.Z; yz -= share * r.Y * r.Z;
                    }
                    var inertia = new Basis(new Vector3(xx, xy, xz), new Vector3(xy, yy, yz), new Vector3(xz, yz, zz));
                    double mean = ((double)xx + yy + zz) / 3, determinant = inertia.Determinant();
                    if (inertia.IsFinite() && double.IsFinite(mean) && mean > 0 &&
                        double.IsFinite(determinant) && determinant > mean * mean * mean * 1e-6)
                    {
                        dragAngular = inertia.Inverse() * (-dragTorque - dragMoment);
                        if (!dragAngular.IsFinite()) dragAngular = Vector3.Zero;
                    }
                }
                Vector3 DragReaction(int index, float weight)
                {
                    float share = weight / coverage;
                    return -impulse * share + dragAngular.Cross(points[index] - dragCenter) * share;
                }
                float dragScale = 1;
                foreach (var (index, weight) in candidates)
                    dragScale = Math.Min(dragScale, ReactionScale(velocities[index], DragReaction(index, weight) / masses[index], maximumSpeed));
                if (dragScale <= 0) continue;
                feedback.ApplyNet(id, impulse * dragScale, dragTorque * dragScale);
                foreach (var (index, weight) in candidates)
                    velocities[index] += DragReaction(index, weight) / masses[index] * dragScale;
                changed = true;
            }
            if (pressureWeights.Count == 0 || !pressure.IsFinite() || !torque.IsFinite() ||
                pressure.IsZeroApprox() && torque.IsZeroApprox()) continue;
            float totalSupport = 0;
            foreach (float support in pressureWeights.Values) totalSupport += support;
            if (!float.IsFinite(totalSupport) || totalSupport <= 0) continue;
            if (!feedback.PreviewNet(id, pressure, torque, out pressure, out torque) ||
                pressure.IsZeroApprox() && torque.IsZeroApprox()) continue;
            // The linear reaction alone can have a different moment from the
            // pressure torque applied to the body. Distribute the remaining
            // angular impulse around the weighted particle center; this adds
            // zero net linear impulse when the support geometry is usable.
            Vector3 center = Vector3.Zero;
            Vector3 fluidMoment = Vector3.Zero;
            foreach (var (index, support) in pressureWeights)
            {
                float share = support / totalSupport;
                center += points[index] * share;
                fluidMoment += (points[index] - pose.Origin).Cross(-pressure * share);
            }
            Vector3 angularCorrection = Vector3.Zero;
            if (center.IsFinite() && fluidMoment.IsFinite())
            {
                float xx = 0, yy = 0, zz = 0, xy = 0, xz = 0, yz = 0;
                foreach (var (index, support) in pressureWeights)
                {
                    var r = points[index] - center;
                    float share = support / totalSupport;
                    xx += share * (r.Y * r.Y + r.Z * r.Z);
                    yy += share * (r.X * r.X + r.Z * r.Z);
                    zz += share * (r.X * r.X + r.Y * r.Y);
                    xy -= share * r.X * r.Y; xz -= share * r.X * r.Z; yz -= share * r.Y * r.Z;
                }
                var inertia = new Basis(new Vector3(xx, xy, xz), new Vector3(xy, yy, yz), new Vector3(xz, yz, zz));
                double mean = ((double)xx + yy + zz) / 3;
                double determinant = inertia.Determinant();
                // Compare with the matrix's own scale: an absolute determinant
                // threshold rejects small valid regions and accepts large but
                // nearly singular ones.
                if (inertia.IsFinite() && double.IsFinite(mean) && mean > 0 &&
                    double.IsFinite(determinant) && determinant > mean * mean * mean * 1e-6)
                {
                    angularCorrection = inertia.Inverse() * (-torque - fluidMoment);
                    if (!angularCorrection.IsFinite()) angularCorrection = Vector3.Zero;
                }
            }
            Vector3 Reaction(int index, float support)
            {
                float share = support / totalSupport;
                return -pressure * share + angularCorrection.Cross(points[index] - center) * share;
            }
            float pressureScale = 1;
            foreach (var (index, support) in pressureWeights)
                pressureScale = Math.Min(pressureScale, ReactionScale(velocities[index], Reaction(index, support) / masses[index], maximumSpeed));
            if (pressureScale <= 0) continue;
            feedback.ApplyNet(id, pressure * pressureScale, torque * pressureScale);
            foreach (var (index, support) in pressureWeights)
                velocities[index] += Reaction(index, support) / masses[index] * pressureScale;
            changed = true;
        }
        if (changed) state["velocities"] = velocities;
    }

    // Choose the largest common impulse fraction that does not accelerate
    // any supporting particle past its speed limit. Scaling the body impulse
    // too avoids a post-reaction clamp silently losing momentum.
    internal static float ReactionScale(Vector3 velocity, Vector3 delta, float maximumSpeed)
    {
        if (!velocity.IsFinite() || !delta.IsFinite() || !float.IsFinite(maximumSpeed) || maximumSpeed <= 0) return 0;
        static double Dot(Vector3 a, Vector3 b) => (double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z;
        double v2 = Dot(velocity, velocity), d2 = Dot(delta, delta), vd = Dot(velocity, delta);
        double limit = Math.Max(v2, (double)maximumSpeed * maximumSpeed);
        if (d2 <= 0 || v2 + 2 * vd + d2 <= limit) return 1;
        double discriminant = vd * vd + d2 * (limit - v2);
        if (!double.IsFinite(discriminant) || discriminant < 0) return 0;
        // Stable form avoids subtracting nearly equal numbers for outward impulses.
        double root = vd > 0 ? (limit - v2) / (Math.Sqrt(discriminant) + vd)
            : (Math.Sqrt(discriminant) - vd) / d2;
        return double.IsFinite(root) ? (float)Math.Clamp(root, 0, 1) : 0;
    }

    internal sealed class FluidColumns
    {
        private readonly Vector3 _up, _a, _b;
        private readonly float _radius;
        private readonly Dictionary<Vector2I, (int First, int Last)> _cells = new();
        private readonly Vector2[] _positions;
        private readonly float[] _heights;
        private readonly float[] _weights;
        private readonly int[] _next;
        // Reuse bounded scratch across all surface samples in this step.
        private readonly float[] _depthHeights, _depthWeights;
        private int _count;

        internal FluidColumns(Vector3 up, float radius, int capacity)
        {
            _up = up;
            _a = up.Cross(Math.Abs(up.Y) < .9f ? Vector3.Up : Vector3.Right).Normalized();
            _b = up.Cross(_a);
            _radius = radius;
            _positions = new Vector2[capacity];
            _heights = new float[capacity];
            _weights = new float[capacity];
            _next = new int[capacity];
            _depthHeights = new float[capacity];
            _depthWeights = new float[capacity];
        }

        private Vector2 Project(Vector3 point) => new(_a.Dot(point), _b.Dot(point));
        private bool TryCell(Vector2 point, out Vector2I cell)
        {
            double x = Math.Floor((double)point.X / _radius), y = Math.Floor((double)point.Y / _radius);
            if (!double.IsFinite(x) || !double.IsFinite(y) || x <= int.MinValue || x >= int.MaxValue ||
                y <= int.MinValue || y >= int.MaxValue) { cell = default; return false; }
            cell = new Vector2I((int)x, (int)y);
            return true;
        }

        internal void Add(Vector3 point, float weight)
        {
            var horizontal = Project(point);
            float height = _up.Dot(point);
            if (!float.IsFinite(height) || !TryCell(horizontal, out var cell)) return;
            if (_count >= _positions.Length) return;
            int index = _count++;
            _positions[index] = horizontal;
            _heights[index] = height;
            _weights[index] = Math.Clamp(weight, 0, 1);
            _next[index] = -1;
            if (_cells.TryGetValue(cell, out var column))
            {
                _next[column.Last] = index;
                _cells[cell] = (column.First, index);
            }
            else _cells[cell] = (index, index);
        }

        internal float Depth(Vector3 sample, Vector3 face, float spacing)
        {
            var horizontal = Project(sample);
            float faceHeight = _up.Dot(face);
            if (!float.IsFinite(faceHeight) || !TryCell(horizontal, out var cell)) return 0;
            if (!float.IsFinite(spacing) || spacing <= 0) return 0;
            int count = 0;
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                if (!_cells.TryGetValue(cell + new Vector2I(x, y), out var column)) continue;
                for (int index = column.First; index >= 0; index = _next[index])
                {
                    if (_positions[index].DistanceSquaredTo(horizontal) >= _radius * _radius) continue;
                    float height = _heights[index], weight = _weights[index];
                    if (height < faceHeight - _radius || !float.IsFinite(weight) || weight <= 0) continue;
                    _depthHeights[count] = height;
                    _depthWeights[count++] = weight;
                }
            }
            if (count < 2) return 0;
            Array.Sort(_depthHeights, _depthWeights, 0, count);
            // Only a connected local column contributes hydrostatic depth.
            // A separate pool or airborne spray above an air gap must not
            // increase pressure at this surface.
            if (_depthHeights[0] > faceHeight + _radius) return 0;
            float highest = _depthHeights[0], second = float.NegativeInfinity;
            float highestWeight = _depthWeights[0], totalWeight = highestWeight;
            for (int index = 1; index < count; index++)
            {
                if (_depthHeights[index] - highest > _radius) break;
                second = highest;
                highest = _depthHeights[index];
                highestWeight = _depthWeights[index];
                totalWeight += highestWeight;
            }
            if (totalWeight < 2 || !float.IsFinite(second)) return 0;
            // Ignore the single highest point in a dense connected column.
            float top = totalWeight >= 4 ? second : Mathf.Lerp(second, highest, highestWeight);
            return Math.Max(0, top + spacing * .5f - faceHeight);
        }
    }
}
