using System;
using System.Linq;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class PhysicsDataTest
{
    private static Settings GrainState(Settings batch) => batch["state"].AsGodotDictionary();
    private static Vector3[] GrainPoints(Settings batch) => GrainState(batch)["points"].AsVector3Array();
    private static Vector3[] GrainVelocities(Settings batch) => GrainState(batch)["velocities"].AsVector3Array();

    private void VerifyGrainSampleIdentity(ActorDefinition definition)
    {
        using var physics = new TimelinePhysicsOperations();
        using var actor = definition.create_actor();
        Settings Sample(double time, params (int Id, float Position, double Birth, float BirthX)[] grains)
        {
            var frame = new Settings { ["initialized"] = true, ["initial_time"] = 0.0 };
            KiwiPowderSource.initialize(frame);
            frame["powder_time"] = time;
            foreach (var grain in grains)
            {
                frame["powder_next_id"] = grain.Id;
                KiwiPowderSource.append(frame, new Vector3(grain.BirthX, 0, 0), Vector3.Zero,
                    actor.values, Transform3D.Identity, grain.Birth, 0);
            }
            frame["points"] = grains.Select(grain => new Vector3(grain.Position, 0, 0)).ToArray();
            return frame;
        }
        using var left = Sample(0, (1, 0, 0, 0), (2, 10, 0, 10), (3, 20, 0, 20));
        using var right = Sample(1, (3, 24, 0, 20), (1, 4, 0, 0), (4, 104, .25, 100));
        using var result = new Settings();
        physics.interpolate_points(result, left, right, .5);
        var points = result["points"].AsVector3Array();
        Check(result["powder_ids"].AsInt32Array().SequenceEqual(new[] { 1, 2, 3, 4 }) &&
            points.Length == 4 && points[0].X == 2 && points[1].X == 10 && points[2].X == 22 &&
            Math.Abs(points[3].X - (100 + 4.0 * (3.0 / 9 - 2.0 / 27))) < .0001 && result["powder_radii"].AsFloat32Array().Length == 4,
            "Granular scrubbing follows stable identities and zero-tangent Hermite newborn trajectories");
        // A legacy bake without a recorded birth velocity must still use
        // linear motion, and recover the corresponding linear velocity.
        var birthVelocities = right["powder_birth_velocities"];
        right.Remove("powder_birth_velocities");
        physics.interpolate_points(result, left, right, .5);
        Check(Math.Abs(result["points"].AsVector3Array()[3].X - (100 + 4.0 / 3)) < .0001 &&
            Math.Abs(result["velocities"].AsVector3Array()[3].X - 4.0 / .75) < .0001,
            "Legacy granular playback interpolates newborns linearly without inventing birth velocity");
        right["powder_birth_velocities"] = birthVelocities;
        physics.interpolate_points(result, left, right, .125);
        Check(result["powder_ids"].AsInt32Array().Length == 3, "A substep before birth shows no future grain");
        physics.interpolate_points(result, left, right, 1);
        Check(result["powder_ids"].AsInt32Array().SequenceEqual(new[] { 3, 1, 4 }) &&
            result["points"].AsVector3Array().SequenceEqual(right["points"].AsVector3Array()),
            "The exact next frame retires the removed grain and uses the committed order");
        left.Remove("powder_phase");
        left.Remove("powder_settle");
        right.Remove("powder_phase");
        right.Remove("powder_settle");
        physics.interpolate_points(result, left, right, .5);
        Check(result["powder_phase"].AsByteArray().SequenceEqual(new byte[4]) &&
            result["powder_settle"].AsFloat32Array().SequenceEqual(new float[4]),
            "Legacy granular bakes without deposition arrays interpolate with active defaults");
        static Vector4 Rotation(float radians) => PowderAngularMotion.Pack(new Quaternion(Vector3.Up, radians));
        left[PowderAngularMotion.Orientations] = new[] { Rotation(0), Rotation(.4f), Rotation(.2f) };
        right[PowderAngularMotion.Orientations] = new[] { Rotation(.6f), Rotation(.8f), Rotation(.9f) };
        left[PowderAngularMotion.Spins] = new[] { Vector3.Up, Vector3.Zero, Vector3.Down };
        right[PowderAngularMotion.Spins] = new[] { Vector3.Up, Vector3.Up * 3, Vector3.Up * 6 };
        physics.interpolate_points(result, left, right, .5);
        var angles = result[PowderAngularMotion.Orientations].AsVector4Array();
        Check(angles.Length == 4 && angles.Take(3).All(angle => angle.IsEqualApprox(Rotation(.4f))) &&
            angles[3].IsEqualApprox(Rotation(.3f)) &&
            result[PowderAngularMotion.Spins].AsVector3Array().SequenceEqual(new[] { Vector3.Up * 2, Vector3.Zero, Vector3.Zero, Vector3.Up * 2 }),
            "Angular playback matches grain IDs and blends newborn rotation only after birth");
        using var frame = new Settings { ["powder"] = result };
        using var stored = physics.snapshot(frame);
        using var cache = new KiwiPhysicsBakeCache();
        string error = cache.append(stored);
        if (error.Length == 0) error = cache.finish_stream();
        using var decoded = cache.frame(0);
        using var savedGrains = decoded.TryGetValue("powder", out var powder) ? powder.AsGodotDictionary() : new Settings();
        Check(error.Length == 0 && savedGrains.TryGetValue(PowderAngularMotion.Orientations, out var savedAngles) &&
            savedAngles.AsVector4Array().SequenceEqual(angles) &&
            savedGrains[PowderAngularMotion.Spins].AsVector3Array().SequenceEqual(result[PowderAngularMotion.Spins].AsVector3Array()),
            "The native bake codec preserves packed grain rotations and angular velocities");
    }

    private void PowderSolver()
    {
        using var solver = new KiwiPowderSolver();
        using var definition = KiwiPowderDefinition.create();
        VerifyGrainSampleIdentity(definition);
        using (var wear = new Settings())
        using (var rule = KiwiPhysicsSettings.defaults())
        {
            rule["powder_erodible"] = true;
            rule["body_mode"] = 1;
            rule["shape"] = 6;
            rule["powder_wear_cell"] = .2;
            rule["powder_wear_limit"] = .1;
            rule["powder_wear_rate"] = .05;
            var contact = Vector3.One * .1f;
            Check(PowderSurfaceWear.Add(wear, "surface", contact, Vector3.Down, 1, rule) &&
                PowderSurfaceWear.SampleForTest(wear, "surface", contact).IsEqualApprox(Vector3.Down * .05f),
                "Real contact energy accumulates inward local surface wear");
            for (int i = 0; i < 10; i++) PowderSurfaceWear.Add(wear, "surface", contact, Vector3.Down, 1, rule);
            Check(PowderSurfaceWear.SampleForTest(wear, "surface", contact).IsEqualApprox(Vector3.Down * .1f) &&
                PowderSurfaceWear.SampleForTest(wear, "surface", Vector3.One * 10) == Vector3.Zero,
                "Wear remains local and clamps to the authored maximum depth");
            rule["powder_erodible"] = false;
            Check(!PowderSurfaceWear.Add(wear, "other", contact, Vector3.Down, 1, rule), "Non-erodible colliders reject surface wear");
            using var frame = new Settings { ["powder"] = wear };
            using var cache = new KiwiPhysicsBakeCache();
            string error = cache.append(frame);
            if (error.Length == 0) error = cache.finish_stream();
            using var decoded = cache.frame(0);
            Check(error.Length == 0 && decoded.ContainsKey("powder") &&
                PowderSurfaceWear.SampleForTest(decoded["powder"].AsGodotDictionary(), "surface", contact).IsEqualApprox(Vector3.Down * .1f),
                "The native bake codec preserves sparse abrasion cells");
        }
        double axialArea = PowderGrainContactShape.ProjectedArea(.05, 3, Vector3.Up, Vector3.Up);
        double broadsideArea = PowderGrainContactShape.ProjectedArea(.05, 3, Vector3.Up, Vector3.Right);
        Check(Math.Abs(axialArea - Math.PI * .05 * .05) < 1e-8 &&
            Math.Abs(broadsideArea - axialArea - .02) < 1e-8 &&
            PowderGrainContactShape.ClosestPoint(Vector3.Zero, Vector3.Up * .1f, Vector3.Up * .2f).IsEqualApprox(Vector3.Up * .1f),
            "Capsule aerodynamic area and nearest point use the actual oriented spine");
        Settings Batch(Vector3[] points, Settings? extra = null, double radius = 0.05, double density = 1600)
        {
            using var actor = definition.create_actor();
            var settings = actor.values;
            if (extra != null) settings.Merge(extra, true);
            settings["powder_radius"] = radius;
            settings["powder_density"] = density;
            settings["powder_air_drag"] = 0.0;
            var state = new Settings { ["v"] = Vector3.Zero, ["powder_time"] = 0.0 };
            KiwiPowderSource.initialize(state);
            state["powder_time"] = 0.0;
            foreach (var point in points) KiwiPowderSource.append(state, point, Vector3.Zero, settings, Transform3D.Identity, 0, 0);
            return new Settings
            {
                ["id"] = ActorData.new_id(), ["state"] = state, ["settings"] = KiwiPowderSettings.effective(settings),
                ["config"] = KiwiPhysicsSettings.defaults(), ["h"] = 1.0 / 60, ["moving"] = true,
                ["gravity"] = Vector3.Down * 9.8f, ["wind"] = Vector3.Zero, ["force"] = Vector3.Zero, ["impulse"] = Vector3.Zero
            };
        }
        Callable Plane(Vector3 normal) => Callable.From<string, Vector3, Vector3, double, double, Settings>((id, start, point, radius, step) =>
        {
            double depth = radius - normal.Dot(point);
            return depth < -0.002
                ? new Settings { ["position"] = point, ["hits"] = new GArray() }
                : new Settings
                {
                    ["position"] = point + normal * (float)Math.Max(0, depth),
                    ["hits"] = new GArray { new Settings { ["normal"] = normal, ["point"] = point - normal * normal.Dot(point),
                        ["actor"] = "floor", ["friction"] = 1.0, ["velocity"] = Vector3.Zero, ["restitution"] = 1.0 } }
                };
        });
        var empty = Callable.From<string, Vector3, Vector3, double, double, Settings>((id, start, point, radius, h) =>
            new Settings { ["position"] = point, ["hits"] = new GArray() });
        void Advance(int steps, Callable collision, params Settings[] batches)
        {
            using var array = new GArray(batches.Select(batch => (Variant)batch));
            for (int step = 0; step < steps; step++)
            {
                foreach (var batch in batches)
                {
                    var state = GrainState(batch);
                    state["powder_time"] = state["powder_time"].AsDouble() + batch["h"].AsDouble();
                }
                solver.solve(array, collision, default);
            }
        }
        var floor = Plane(Vector3.Up);
        using (var roll = Batch(new[] { Vector3.Up * .05f }, new Settings { [PowderAngularMotion.Enabled] = true }))
        {
            using var state = GrainState(roll);
            state["velocities"] = new[] { Vector3.Right * .7f };
            Advance(15, floor, roll);
            var spin = state[PowderAngularMotion.Spins].AsVector3Array()[0];
            var orientation = state[PowderAngularMotion.Orientations].AsVector4Array()[0];
            double energy = GrainVelocities(roll)[0].LengthSquared() + .4 * .05 * .05 * spin.LengthSquared();
            Check(spin.Z < -2 && Math.Abs(orientation.Z) > .08 && Math.Abs(orientation.Length() - 1) < .0001 && energy < .5,
                $"Friction rolls a grain about the contact tangent without adding kinetic energy ({spin.Z:F2}, {energy:F3})");
            using var actor = definition.create_actor();
            var runtime = (KiwiPowderRuntime)definition.create_runtime(actor)!;
            AddChild(runtime);
            try
            {
                runtime.show_state(state);
                Basis Current() => runtime.batches.First(batch => batch.Multimesh.InstanceCount > 0)
                    .Multimesh.GetInstanceTransform(0).Basis;
                var rotated = Current();
                state[PowderAngularMotion.Orientations] = new[] { PowderAngularMotion.Identity };
                runtime.show_state(state);
                Check(!Current().IsEqualApprox(rotated) && runtime.instance_count() == 1,
                    "An angular-only change updates the actual MultiMesh grain orientation");
            }
            finally { runtime.QueueFree(); }
        }
        using (var elongated = new Settings { [PowderGrainContactShape.AspectProperty] = 3.0 })
        using (var standing = Batch(new[] { Vector3.Up * .5f }, elongated))
        using (var lying = Batch(new[] { Vector3.Up * .5f }, elongated))
        using (var endContact = Batch(new[] { Vector3.Zero, Vector3.Up * .24f }, elongated))
        using (var sideGap = Batch(new[] { Vector3.Zero, Vector3.Right * .15f }, elongated))
        {
            using var lyingState = GrainState(lying);
            lyingState[PowderAngularMotion.Orientations] = new[]
                { PowderAngularMotion.Pack(new Quaternion(Vector3.Back, Mathf.Pi / 2)) };
            Advance(95, floor, standing);
            Advance(95, floor, lying);
            Check(Math.Abs(GrainPoints(standing)[0].Y - .15f) < .003f &&
                Math.Abs(GrainPoints(lying)[0].Y - .05f) < .003f,
                "Capsule boundary sweeps use the ends and sides of the oriented grain");
            endContact["gravity"] = sideGap["gravity"] = Vector3.Zero;
            Advance(1, empty, endContact);
            Advance(1, empty, sideGap);
            var ends = GrainPoints(endContact);
            var sides = GrainPoints(sideGap);
            Check(ends[0].DistanceTo(ends[1]) > .285f && sides[0].DistanceTo(sides[1]) < .151f,
                "Capsule pairs contact end to end without using an oversized spherical contact envelope");
            using var standingState = GrainState(standing);
            var geometry = KiwiPowderGeometry.variants(elongated);
            Check(standingState["powder_masses"].AsFloat32Array()[0] > 3,
                "Elongated grains include the extra cylinder volume in their mass");
            Check(geometry[0] is CapsuleMesh { Radius: 1, Height: 6 },
                "The capsule preview matches the collision aspect");
            using var actor = definition.create_actor();
            actor.values.Merge(elongated, true);
            actor.values["powder_shape"] = 0;
            actor.values["powder_spacing"] = .12;
            actor.values["powder_radius"] = .05;
            actor.values["powder_jitter"] = 0.0;
            actor.values["powder_dimensions"] = new Vector3(.36f, .8f, .36f);
            var turned = new Transform3D(new Basis(Vector3.Back, Mathf.Pi / 2), Vector3.Zero);
            using var volume = KiwiPowderSource.volume(actor.values, turned);
            var centers = volume.TryGetValue("points", out var samples) ? samples.AsVector3Array() : Array.Empty<Vector3>();
            Check(centers.Length > 0 && centers.Select(center => MathF.Round(center.X, 2)).Distinct().Count() == 2,
                "Finite capsule sources space their layers along the elongated axis");
            using var turnedState = new Settings();
            KiwiPowderSource.initialize(turnedState);
            KiwiPowderSource.append(turnedState, Vector3.Zero, Vector3.Zero, actor.values, turned, 0, 0);
            var born = turnedState[PowderAngularMotion.Orientations].AsVector4Array();
            Check(born.Length == 1 && (PowderAngularMotion.Orientation(born[0]) * Vector3.Up).IsEqualApprox(turned.Basis.Y),
                "New capsule grains inherit their source axis before the first simulation step");
        }
        var points = Enumerable.Range(0, 64).Select(i => new Vector3((i / 16) * 0.105f - 0.1575f,
            1 + (i / 4 % 4) * 0.105f, (i % 4) * 0.105f - 0.1575f)).ToArray();
        using var sand = Batch(points);
        Advance(180, floor, sand);
        var piled = GrainPoints(sand);
        float overlap = 0;
        for (int i = 0; i < piled.Length; i++)
        for (int j = i + 1; j < piled.Length; j++)
            overlap = Math.Max(overlap, 0.1f - piled[i].DistanceTo(piled[j]));
        Check(piled.Min(point => point.Y) >= 0.049 && piled.Max(point => point.Y) is > 0.14f and < 1, "Grains form a supported pile");
        Check(overlap < 0.012, "Dense contacts avoid substantial interpenetration");
        Advance(60, floor, sand);
        Check(piled.Zip(GrainPoints(sand)).Max(pair => pair.First.DistanceTo(pair.Second)) < 0.08, "Resting pile does not spread indefinitely");
        float supported = GrainPoints(sand)[0].Y;
        Advance(15, empty, sand);
        Check(GrainPoints(sand)[0].Y < supported - 0.03, "Removing support wakes sleeping grains");
        var slope = new Vector3(0.57f, 0.82f, 0).Normalized();
        var inclined = Plane(slope);
        var origin = slope * 0.06f;
        using var loose = Batch(new[] { origin }, new Settings { [new StringName("powder_friction")] = 0.01 });
        using var rough = Batch(new[] { origin }, new Settings { [new StringName("powder_friction")] = 2.0 });
        Advance(90, inclined, loose);
        Advance(90, inclined, rough);
        float Travel(Settings batch) => GrainPoints(batch)[0].DistanceTo(origin);
        Check(Travel(loose) > Travel(rough) + 0.3, "Friction changes sliding on a slope");
        Settings Flow(double amount) => Batch(new[] { origin }, new Settings
            { [new StringName("powder_friction")] = 0.4, [new StringName("powder_flowability")] = amount });
        using var lowFlow = Flow(0);
        using var highFlow = Flow(1);
        Advance(90, inclined, lowFlow);
        Advance(90, inclined, highFlow);
        Check(Travel(highFlow) > Travel(lowFlow) + 0.2, "Flowability changes contact flow with the same base friction");

        using var pair = Batch(new[] { Vector3.Left * 0.05f, Vector3.Right * 0.05f });
        using var bound = Batch(GrainPoints(pair), new Settings { [new StringName("powder_cohesion")] = 2.0 });
        foreach (var batch in new[] { pair, bound })
        {
            batch["gravity"] = Vector3.Zero;
            GrainState(batch)["velocities"] = new[] { Vector3.Left * 0.1f, Vector3.Right * 0.1f };
            Advance(30, empty, batch);
        }
        float Separation(Settings batch) => GrainPoints(batch)[0].DistanceTo(GrainPoints(batch)[1]);
        int Bonds(Settings batch) => GrainState(batch)["powder_bonds"].AsGodotDictionary().Count;
        Check(Separation(bound) < Separation(pair) - 0.04 && Bonds(bound) > 0, "Cohesion creates breakable tensile bonds");
        GrainState(bound)["velocities"] = new[] { Vector3.Left * 15, Vector3.Right * 15 };
        Advance(15, empty, bound);
        Check(Bonds(bound) == 0, "Strong separation breaks cohesive bonds");
        Settings Contact(double stiffness) => Batch(new[] { Vector3.Zero, Vector3.Right * 0.07f },
            new Settings { [new StringName("powder_compaction")] = stiffness });
        using var soft = Contact(0.05);
        using var firm = Contact(1.0);
        foreach (var batch in new[] { soft, firm })
        {
            batch["gravity"] = Vector3.Zero;
            Advance(1, empty, batch);
        }
        Check(Separation(firm) > Separation(soft) + 0.001 &&
            GrainState(soft)["powder_radii"].AsFloat32Array()[0] == GrainState(firm)["powder_radii"].AsFloat32Array()[0],
            "Compaction changes contact stiffness without shrinking grains");
        using var light = Batch(new[] { Vector3.Zero }, density: 500);
        using var heavy = Batch(new[] { Vector3.Zero }, density: 5000);
        foreach (var batch in new[] { light, heavy })
        {
            batch["force"] = Vector3.Right * 0.01f;
            Advance(12, empty, batch);
        }
        Check(GrainVelocities(light)[0].X > GrainVelocities(heavy)[0].X * 8 &&
            Math.Abs(GrainVelocities(light)[0].Y - GrainVelocities(heavy)[0].Y) < 0.0001, "Density scales force response without changing gravity");
        using var small = Batch(new[] { Vector3.Zero }, radius: 0.02);
        using var large = Batch(new[] { Vector3.Zero }, radius: 0.08);
        foreach (var batch in new[] { small, large })
        {
            batch["settings"].AsGodotDictionary()["air_drag"] = 0.47;
            batch["wind"] = Vector3.Right * 8;
            batch["gravity"] = Vector3.Zero;
            Advance(30, empty, batch);
        }
        Check(GrainVelocities(small)[0].X > GrainVelocities(large)[0].X * 2, "Fine grains accelerate faster in wind");
        Settings Bounce(Vector3[] initial, double restitution) => Batch(initial, new Settings { [new StringName("powder_restitution")] = restitution });
        using var bounce = Bounce(new[] { Vector3.Up * 0.07f }, 0.9);
        using var dead = Bounce(GrainPoints(bounce), 0);
        foreach (var batch in new[] { bounce, dead })
        {
            GrainState(batch)["velocities"] = new[] { Vector3.Down * 3 };
            Advance(1, floor, batch);
        }
        Check(GrainVelocities(bounce)[0].Y > GrainVelocities(dead)[0].Y + 0.3, "Restitution changes measured rebound speed");
        using var impact = Bounce(new[] { Vector3.Left * 0.055f, Vector3.Right * 0.055f }, 0.8);
        impact["gravity"] = Vector3.Zero;
        GrainState(impact)["velocities"] = new[] { Vector3.Right, Vector3.Left };
        Advance(1, empty, impact);
        Check(GrainVelocities(impact)[0].X < -0.2 && GrainVelocities(impact)[1].X > 0.2, "Grain impact preserves pre-projection speed for rebound");
        // A deposited grain may be dislodged by another grain, not only by
        // rigid bodies or wind. Its stable identity and mass must survive.
        foreach (bool canMove in new[] { true, false })
        {
            using var coating = Batch(new[] { Vector3.Zero }, new Settings
            {
                ["powder_deposition"] = true, ["powder_displacement"] = canMove,
                ["powder_displacement_resistance"] = .05
            });
            using var striker = Batch(new[] { Vector3.Right * .103f });
            coating["gravity"] = striker["gravity"] = Vector3.Zero;
            using var coatingState = GrainState(coating);
            int id = coatingState["powder_ids"].AsInt32Array()[0];
            coatingState["powder_phase"] = new byte[] { 1 };
            coatingState["powder_deposits"] = new Settings { [id] = new Settings { ["actor"] = "floor" } };
            GrainState(striker)["velocities"] = new[] { Vector3.Left * 2 };
            float mass = coatingState["powder_masses"].AsFloat32Array()[0];
            Advance(1, empty, coating, striker);
            Check(coatingState["powder_ids"].AsInt32Array()[0] == id &&
                Math.Abs(coatingState["powder_masses"].AsFloat32Array()[0] - mass) < 1e-6 &&
                coatingState["powder_phase"].AsByteArray()[0] == (canMove ? 0 : 1) &&
                coatingState["powder_deposits"].AsGodotDictionary().Count == (canMove ? 0 : 1),
                $"Grain impacts respect deposit displacement and preserve grain mass/identity ({canMove})");
        }
        using var first = Batch(new[] { Vector3.Zero });
        using var other = Batch(new[] { Vector3.Right * 0.05f });
        first["gravity"] = other["gravity"] = Vector3.Zero;
        Advance(1, empty, first, other);
        float Distance() => GrainPoints(first)[0].DistanceTo(GrainPoints(other)[0]);
        Check(Distance() > 0.095, "Separate powder actors exchange contact corrections");
        GrainState(first)["points"] = new[] { Vector3.Zero };
        GrainState(other)["points"] = new[] { Vector3.Right * 0.05f };
        GrainState(first)["velocities"] = GrainState(other)["velocities"] = new[] { Vector3.Zero };
        first["config"].AsGodotDictionary()["mask"] = 2;
        Advance(1, empty, first, other);
        Check(Distance() < 0.06, "Cross-actor collision masks suppress unwanted contacts");
        using var dense = Batch(Enumerable.Range(0, 512).Select(i => new Vector3(i / 64, i / 8 % 8, i % 8) * 0.105f).ToArray());
        dense["gravity"] = Vector3.Zero;
        ulong start = Time.GetTicksUsec();
        Advance(3, empty, dense);
        Check(solver.error.Length == 0 && solver.checks < 512 * 512, "Broadphase evaluates neighborhoods instead of every pair");
        GD.Print($"POWDER_SOLVER grains=512 mean_step_ms={(Time.GetTicksUsec() - start) / 3000.0:F3} neighbor_checks={solver.checks}");
    }
}
