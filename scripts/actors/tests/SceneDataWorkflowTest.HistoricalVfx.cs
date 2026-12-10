using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class SceneDataWorkflowTest
{
    private async Task VerifyHistoricalVfx()
    {
        ActorData Create(string type, Vector3 position)
        {
            Model.selected_layer = Model.clips.Count;
            using var initial = new Settings { ["position"] = position };
            var clip = Model.create_actor(ActorType(type), 0, initial)!;
            clip.start_time = 0; clip.duration = 3;
            return Model.actor_for_id(clip.actor_id)!;
        }
        var source = Create("particles_3d", new Vector3(100, 100, 100));
        var target = Create("basic_shape", new Vector3(102, 100, 100));
        target.set_value("box_size", new Vector3(.5f, 2, 2));
        target.values["physics"] = new Settings
        {
            ["enabled"] = true, ["body_mode"] = 0, ["mass"] = 2.0, ["gravity"] = 0.0,
            ["damping"] = 0.0, ["angular_damping"] = 0.0
        };
        using var row = ParticleEmitterStack.NewEmitter(false, "Historical contact");
        row["backend"] = 2; row["burst"] = true; row["amount"] = 1;
        row["velocity"] = 10.0; row["speed_randomness"] = 0.0; row["direction"] = Vector3.Right;
        row["spread"] = 0.0; row["gravity"] = Vector3.Zero; row["lifetime"] = 2.0;
        row["collision"] = 1; row["bounce"] = 1.0; row["mass"] = .5; row["cpu_rigid_feedback"] = true;
        row["trail"] = 1; row["trail_time"] = .3;
        using var rows = new Settings { ["motion"] = row };
        using var stack = new Settings { ["order"] = new[] { "motion" }, ["rows"] = rows, ["base_enabled"] = false };
        var definition = ActorType("particles_3d");
        Model.edit_property(source, definition, ParticleEmitterStack.Property, stack);
        async Task Seek(double at)
        {
            _editor.canvas!.playhead = at; _editor._evaluate_runtimes();
            ulong deadline = Time.GetTicksMsec() + 20000;
            while (_editor.physics.pending && Time.GetTicksMsec() < deadline)
            { await Frames(1); _editor._evaluate_runtimes(); }
            if (_editor.physics.pending) throw new TimeoutException("Historical VFX seek timeout");
        }
        Vector3 Velocity()
        {
            using var state = _editor.physics.display_states[target.id].AsGodotDictionary();
            return state["v"].AsVector3();
        }
        byte[] Frame()
        {
            using var state = _editor.physics.display_states[source.id].AsGodotDictionary();
            using var frames = state[ParticleHistoricalSimulation.StateKey].AsGodotDictionary();
            using var saved = frames["motion"].AsGodotDictionary();
            return saved["frame"].AsByteArray();
        }
        await Seek(.1);
        Check(Velocity().IsZeroApprox(), "Historical particle has not transferred momentum before contact");
        await Seek(.4);
        Vector3 impact = Velocity();
        byte[] frame = Frame();
        Check(impact.X > 1 && frame.Length > 4, $"Historical particle transfers momentum to a real rigid body ({impact})");
        var runtime = _editor._runtime_for_clip(Model.clip_for_actor_id(source.id)!.id)!;
        var visual = runtime.GetChildren().OfType<MultiMeshInstance3D>().Single(node =>
            node.GetMeta("kiwi_particle_emitter_id", "").AsString() == "motion");
        var decoded = new ParticleCpuMotion(ParticleCpuLayer.OptionsFor(row, false, 0, 1, 1));
        bool validFrame = decoded.LoadMotion(frame);
        var live = decoded.Particles.Where(p => p.Visible).ToArray();
        await Frames(2);
        var rendered = visual.GlobalTransform * visual.Multimesh.GetInstanceTransform(0).Origin;
        Check(validFrame && live.Length == 1 && visual.Multimesh.VisibleInstanceCount == live.Length &&
            rendered.DistanceTo(live[0].Position) < .001f,
            $"Historical renderer consumes the exact world-space solver sample (count {visual.Multimesh.VisibleInstanceCount}, expected {live.Length}, rendered {rendered}, solved {(live.Length > 0 ? live[0].Position : Vector3.Zero)})");
        await Seek(.05); await Seek(.4);
        Check(Velocity().IsEqualApprox(impact) && Frame().SequenceEqual(frame),
            "Physics checkpoints reproduce particle motion and two-way impulses after rewind");
        string before = KiwiPhysicsSettings.fingerprint(Model);
        using var changed = stack.Duplicate(true);
        using var changedRows = changed["rows"].AsGodotDictionary();
        using var changedRow = changedRows["motion"].AsGodotDictionary();
        changedRow["cpu_rigid_feedback"] = false;
        Model.edit_property(source, definition, ParticleEmitterStack.Property, changed);
        await Seek(.4);
        Check(KiwiPhysicsSettings.fingerprint(Model) != before && Velocity().IsZeroApprox(),
            "Disabling feedback invalidates the coupled physics history");
        Model.undo(); await Seek(.4);
        Check(Velocity().IsEqualApprox(impact), "Undo restores historical particle feedback");
        using var fog = new FogTransportOperations().initialize(4, Vector3.One * 4, new float[64]);
        fog["fog_pose"] = new Transform3D(Basis.Identity, new Vector3(30, 0, 0));
        ParticleFogInjection.Inject(fog, new[] { new ParticleFogInjection.Sample(new Vector3(30, 0, 0), Vector3.Up * 2, 1),
            new ParticleFogInjection.Sample(Vector3.Zero, Vector3.Right, 5) }, .5f);
        var densities = fog["fog_density"].AsFloat32Array();
        Check(Math.Abs(densities.Sum() - 1) < .0001f &&
            fog["fog_velocity"].AsVector3Array().Where((v, index) => densities[index] > 0).All(v => v.IsEqualApprox(Vector3.Up)),
            "VFX smoke injects conserved mass and retimed momentum only inside the selected moving fog domain");
        using var hotFog = new FogTransportOperations().initialize(4, Vector3.One * 4, new float[64]);
        hotFog["fog_pose"] = Transform3D.Identity;
        ParticleFogInjection.Inject(hotFog, new[] {
            new ParticleFogInjection.Sample(Vector3.Zero, Vector3.Zero, 2, 1),
            new ParticleFogInjection.Sample(Vector3.Zero, Vector3.Zero, 2, 0) }, 1);
        Check(Math.Abs(hotFog["fog_heat"].AsFloat32Array().Sum() - 2) < 1e-5 &&
            Math.Abs(hotFog["fog_density"].AsFloat32Array().Sum() - 4) < 1e-5,
            "Hot and cold particle sources mix temperature by conserved smoke mass");
        var fogSolver = new FogTransportOperations();
        using var thermalConfig = new Settings { ["closed"] = true, ["pressure_iterations"] = 0,
            ["thermal_cooling"] = 2.0, ["thermal_buoyancy"] = 3.0, ["diffusion"] = .2, ["max_density"] = 32.0 };
        fogSolver.step(hotFog, thermalConfig, .1);
        var cooled = hotFog["fog_heat"].AsFloat32Array();
        Check(Math.Abs(cooled.Sum() - 2 * Math.Exp(-.2)) < .001 &&
            Math.Abs(fogSolver.total_mass(hotFog) - 4) < .001 &&
            hotFog["fog_velocity"].AsVector3Array().Any(v => v.Y > .001f),
            "Closed thermal smoke cools, advects and rises without losing smoke mass");
        var obstacles = hotFog["fog_heat"].AsFloat32Array().Select(h => h > 0 ? (byte)1 : (byte)0).ToArray();
        fogSolver.set_obstacles(hotFog, obstacles, new Vector3[64]);
        var displacedHeat = hotFog["fog_heat"].AsFloat32Array();
        Check(displacedHeat.Where((h, i) => obstacles[i] != 0).All(h => h == 0) &&
            Math.Abs(displacedHeat.Sum() - cooled.Sum()) < .001,
            "Moving solid cells displace hot smoke without deleting its heat");
        Check(fogSolver.Resize(hotFog, 8, Vector3.One * 4) &&
            Math.Abs(hotFog["fog_heat"].AsFloat32Array().Sum() / 8 - cooled.Sum()) < .001,
            "Thermal smoke resizes conservatively with the density domain");
        var pair = new ParticleCpuMotion(new ParticleCpuMotion.Options
        { Capacity = 2, Lifetime = 2, Size = .2f, Speed = 0, Gravity = Vector3.Zero, Bounce = 1, Spread = 0 });
        pair.BirthHistorical(1, 0, Vector3.Zero, Vector3.Right, Transform3D.Identity, null, 1, 0, null);
        pair.BirthHistorical(2, 0, new Vector3(.3f, 0, 0), Vector3.Left, Transform3D.Identity, null, 1, 0, null);
        pair.Particles[0].Velocity = Vector3.Right; pair.Particles[1].Velocity = Vector3.Left;
        pair.TickHistorical(1f / 30, null, true);
        Check(pair.Particles[0].Position.DistanceTo(pair.Particles[1].Position) >= .399f &&
            pair.Particles[0].Velocity.X < 0 && pair.Particles[1].Velocity.X > 0,
            "Particle pair contacts separate overlap and exchange equal-and-opposite momentum");

        ParticleCpuMotion SingleParticle(Vector3 position, Vector3 velocity)
        {
            var m = new ParticleCpuMotion(new ParticleCpuMotion.Options
            { Capacity = 1, Lifetime = 2, Size = .2f, Speed = 0, Gravity = Vector3.Zero, Bounce = 1, Spread = 0 });
            m.BirthHistorical(1, 0, position, Vector3.Right, Transform3D.Identity, null, 1, 0, null);
            m.Particles[0].Velocity = velocity;
            return m;
        }
        var light = SingleParticle(Vector3.Zero, Vector3.Right);
        var heavy = SingleParticle(Vector3.Right * .3f, Vector3.Left * 2);
        var contactLayers = new[] { new ParticleHistoricalSimulation.ContactLayer(light, 1, 2),
            new ParticleHistoricalSimulation.ContactLayer(heavy, 3, .5f) };
        ParticleHistoricalSimulation.ResolveLayerContacts(contactLayers);
        var lightParticle = light.Particles[0]; var heavyParticle = heavy.Particles[0];
        Vector3 sceneMomentum = lightParticle.Velocity * 2 + heavyParticle.Velocity * 1.5f;
        Check(lightParticle.Position.DistanceTo(heavyParticle.Position) >= .399f &&
            sceneMomentum.IsEqualApprox(Vector3.Left) && Mathf.IsEqualApprox(lightParticle.Velocity.X, -1.25f) &&
            Mathf.IsEqualApprox(heavyParticle.Velocity.X, 1),
            "Cross-emitter particle contacts conserve scene-time momentum across different masses and clip speeds");

        ActorData ContactActor(Vector3 position, Vector3 direction)
        {
            var contactActor = Create("particles_3d", position);
            using var contactRow = row.Duplicate(true);
            contactRow["direction"] = direction; contactRow["velocity"] = 1.0;
            contactRow["size"] = .2; contactRow["collision"] = 0;
            contactRow["cpu_self_collision"] = true; contactRow["cpu_rigid_feedback"] = false;
            contactRow["trail"] = 0; contactRow["bounce"] = 1.0;
            using var contactRows = new Settings { ["cross"] = contactRow };
            using var contactStack = new Settings { ["order"] = new[] { "cross" }, ["rows"] = contactRows, ["base_enabled"] = false };
            Model.edit_property(contactActor, definition, ParticleEmitterStack.Property, contactStack);
            return contactActor;
        }
        var firstContact = ContactActor(new Vector3(150, 100, 100), Vector3.Right);
        var secondContact = ContactActor(new Vector3(150.3f, 100, 100), Vector3.Left);
        byte[] ContactFrame(ActorData a)
        {
            using var state = _editor.physics.display_states[a.id].AsGodotDictionary();
            using var frames = state[ParticleHistoricalSimulation.StateKey].AsGodotDictionary();
            using var saved = frames["cross"].AsGodotDictionary();
            return saved["frame"].AsByteArray();
        }
        Vector3 ContactVelocity(byte[] data)
        {
            var m = new ParticleCpuMotion(new ParticleCpuMotion.Options { Capacity = 1 });
            return m.LoadMotion(data) && m.Particles[0].Visible ? m.Particles[0].Velocity : Vector3.Zero;
        }
        await Seek(.1);
        byte[] contactA = ContactFrame(firstContact), contactB = ContactFrame(secondContact);
        Check(ContactVelocity(contactA).X < -.5f && ContactVelocity(contactB).X > .5f,
            "Independent historical VFX actors exchange impulses through their saved timeline frames");
        await Seek(.01); await Seek(.1);
        Check(ContactFrame(firstContact).SequenceEqual(contactA) && ContactFrame(secondContact).SequenceEqual(contactB),
            "Cross-emitter contacts survive deterministic checkpoint rewind");

        var liquidPoints = new System.Collections.Generic.List<Vector3>();
        for (int z = -1; z <= 1; z++)
        for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++) liquidPoints.Add(new Vector3(x, y, z) * .2f);
        var liquid = ParticleFluidInfluence.Create(liquidPoints.ToArray(),
            Enumerable.Repeat(Vector3.Right * 2, liquidPoints.Count).ToArray(),
            Enumerable.Repeat(8f, liquidPoints.Count).ToArray(), .2f, 1000, 2, Vector3.Down * 10)!;
        Check(liquid.TrySample(Vector3.Zero, out var submerged, out var flow) && submerged > .8f &&
            flow.IsEqualApprox(Vector3.Right * 2), "Particle liquid adapter samples density and real local flow");
        var dry = Vector3.Up;
        Check(liquid.Advance(Vector3.One * 10, dry, .1f, 1, 4, 2) == dry,
            "Liquid drag and buoyancy do not affect particles outside the sampled water");
        Vector3 wet = liquid.Advance(Vector3.Zero, Vector3.Down, .1f, 1, 4, 2);
        Check(wet.X > .8f && wet.Y > 1,
            "Submerged bubbles rise and drift with the retimed liquid flow");
        var bubble = SingleParticle(Vector3.Zero, Vector3.Zero);
        bubble.Config.Gravity = Vector3.Down * 10;
        bubble.TickHistorical(1f / 30, null, false,
            (position, velocity, delta) => liquid.Advance(position, velocity, delta, 1, 4, 2));
        Check(bubble.Particles[0].Position.Y > 0 && bubble.Particles[0].Position.X > 0,
            "Fixed-step historical motion uses liquid forces before integrating position");

        var reactionVelocities = Enumerable.Repeat(Vector3.Zero, liquidPoints.Count).ToArray();
        var reactionMasses = Enumerable.Repeat(8f, liquidPoints.Count).ToArray();
        var reactive = ParticleFluidInfluence.Create(liquidPoints.ToArray(), reactionVelocities, reactionMasses,
            .2f, 1000, 2, Vector3.Zero, true, .05f)!;
        var initialVelocity = Vector3.Right * 5;
        var afterExchange = reactive.Advance(Vector3.Zero, initialVelocity, .1f, .5f, 100, 0, 20, true);
        Vector3 momentum = afterExchange * 10;
        for (int n = 0; n < reactionVelocities.Length; n++)
            momentum += reactionVelocities[n] * reactionMasses[n] * 2;
        Check(reactive.Changed && afterExchange.X < initialVelocity.X && afterExchange.X > 0 &&
            reactionVelocities.All(v => v.Length() <= .05001f) && momentum.DistanceTo(initialVelocity * 10) < .001f,
            "Two-way liquid coupling conserves scene-time momentum even under a liquid speed limit");
        var unchanged = (Vector3[])reactionVelocities.Clone();
        reactive.Advance(Vector3.One * 10, initialVelocity, .1f, .5f, 100, 0, 20, true);
        Check(reactionVelocities.SequenceEqual(unchanged), "Dry particles do not transfer momentum to the liquid");
        reactive.Advance(Vector3.Zero, initialVelocity, .1f, .5f, 100, 0, 20, false);
        Check(reactionVelocities.SequenceEqual(unchanged), "Liquid feedback remains opt-in");

        var pointVelocities = new[] { Vector3.Zero, Vector3.Zero };
        var pointContact = ParticlePointContacts.Create(new[] { Vector3.Zero, Vector3.Right * 3 }, pointVelocities,
            new[] { .2f, .2f }, new[] { 2f, 2f }, 2, 100, 1, true,
            new System.Collections.Generic.HashSet<int> { 1 })!;
        bool contactHit = pointContact.Sweep(Vector3.Left * 5, Vector3.Right * 5, .1f, out var pointHit);
        var particleVelocity = pointContact.Resolve(pointHit, Vector3.Right * 10, 1, .5f, 1, 0, true, .01f);
        Check(contactHit && pointHit.Index == 0 && pointHit.Fraction > .46f && pointHit.Fraction < .48f &&
            particleVelocity.X < 0 && (particleVelocity * .5f + pointVelocities[0] * 4).DistanceTo(Vector3.Right * 5) < .001f,
            "Swept deformable point contacts prevent tunneling and conserve retimed momentum");
        bool pinnedHit = pointContact.Sweep(Vector3.Right, Vector3.Right * 5, .1f, out var pinnedContact);
        var pinnedBounce = pointContact.Resolve(pinnedContact, Vector3.Right * 5, 1, 1, 1, 0, true, .01f);
        Check(pinnedHit && pinnedContact.Index == 1 && pinnedBounce.X < 0 && pointVelocities[1].IsZeroApprox(),
            "Pinned deformable solver points collide without receiving impulses");

        var grainVelocity = new[] { Vector3.Zero };
        using var grainState = new Settings
        {
            ["points"] = new[] { Vector3.Zero }, ["velocities"] = grainVelocity,
            ["powder_deposits"] = new Settings { [1] = new Settings() },
            ["powder_ids"] = new[] { 1 }, ["powder_phase"] = new byte[] { 1 },
            ["powder_radii"] = new[] { .2f }, ["powder_masses"] = new[] { 1f },
            ["powder_compaction"] = new[] { 0f }, ["powder_sleep"] = new[] { 1f },
            ["powder_settle"] = new[] { 1f }
        };
        var grainContact = ParticlePointContacts.Create(new[] { Vector3.Zero }, grainVelocity, new[] { .2f },
            new[] { 1f }, 1, 100, 1, true, phase: new byte[] { 1 }, compaction: new[] { 0f },
            displacement: true, resistance: .2f)!;
        bool grainHit = grainContact.Sweep(Vector3.Left, Vector3.Right, .1f, out var grain);
        grainContact.Resolve(grain, Vector3.Right * .1f, 1, 1, 1, 0, true, .01f);
        grainContact.Commit(grainState);
        Check(grainHit && grainState["powder_phase"].AsByteArray()[0] == 1 &&
            grainState["velocities"].AsVector3Array()[0].IsZeroApprox(),
            "Weak VFX impacts respect powder displacement resistance");
        var grainBounce = grainContact.Resolve(grain, Vector3.Right * 4, 1, 1, 1, 0, true, .01f);
        grainContact.Commit(grainState);
        Check(grainState["powder_phase"].AsByteArray()[0] == 0 && grainState["powder_deposits"].AsGodotDictionary().Count == 0 &&
            grainState["powder_releases"].AsInt64() == 1 && grainState["powder_sleep"].AsFloat32Array()[0] == 0 &&
            (grainBounce + grainState["velocities"].AsVector3Array()[0]).IsEqualApprox(Vector3.Right * 4),
            "Strong VFX impacts release deposited powder with a conserved impulse and stable grain identity");

        // Real timeline route chain, including delayed spawn and inherited
        // velocity, in intentionally reverse-authored order.
        var routedActor = Create("particles_3d", new Vector3(175, 100, 100));
        using var parentRow = row.Duplicate(true);
        parentRow["collision"] = 0; parentRow["trail"] = 0; parentRow["lifetime"] = .2;
        parentRow["velocity"] = 2.0; parentRow["cpu_rigid_feedback"] = false;
        using var childRow = parentRow.Duplicate(true);
        childRow["start"] = .15; childRow["lifetime"] = 1.0; childRow["velocity"] = 0.0; childRow["amount"] = 2;
        using var grandRow = childRow.Duplicate(true);
        grandRow["start"] = 0.0;
        using var routeRows = new Settings { ["parent"] = parentRow, ["child"] = childRow, ["grand"] = grandRow };
        using var routeNodes = new Settings
        {
            ["a"] = new Settings { ["kind"] = ParticleCueGraph.NativeSubEmitterKind, ["source_emitter"] = "parent",
                ["emitter"] = "child", ["trigger"] = 2, ["count"] = 2, ["inherit_velocity"] = true },
            ["b"] = new Settings { ["kind"] = ParticleCueGraph.NativeSubEmitterKind, ["source_emitter"] = "child",
                ["emitter"] = "grand", ["trigger"] = 4, ["count"] = 1, ["inherit_velocity"] = true },
            ["c"] = new Settings { ["kind"] = ParticleCueGraph.NativeSubEmitterKind, ["source_emitter"] = "grand",
                ["emitter"] = "parent", ["trigger"] = 4, ["count"] = 1 }
        };
        using var routeGraph = new Settings { ["nodes"] = routeNodes };
        using var routeStack = new Settings { ["order"] = new[] { "grand", "child", "parent" }, ["rows"] = routeRows,
            ["base_enabled"] = false, ["graph"] = routeGraph };
        Model.edit_property(routedActor, definition, ParticleEmitterStack.Property, routeStack);
        byte[] RoutedFrame(string emitter)
        {
            using var state = _editor.physics.display_states[routedActor.id].AsGodotDictionary();
            using var frames = state[ParticleHistoricalSimulation.StateKey].AsGodotDictionary();
            using var frame = frames[emitter].AsGodotDictionary();
            return frame["frame"].AsByteArray();
        }
        int RoutedCount(string emitter, out Vector3 velocity)
        {
            var motion = new ParticleCpuMotion(new ParticleCpuMotion.Options { Capacity = 2 });
            bool loaded = motion.LoadMotion(RoutedFrame(emitter));
            var live = motion.Particles.Where(p => p.Visible).ToArray();
            velocity = live.Length == 0 ? Vector3.Zero : live[0].Velocity;
            return loaded ? live.Length : -1;
        }
        await Seek(.3);
        Check(RoutedCount("child", out _) == 0 && RoutedCount("grand", out _) == 0,
            "Delayed historical graph births do not leak before their authored event");
        await Seek(.45);
        byte[] routedChild = RoutedFrame("child"), routedGrand = RoutedFrame("grand");
        Check(RoutedCount("child", out var inheritedChild) == 2 &&
            RoutedCount("grand", out var inheritedGrand) == 2 &&
            inheritedChild.X > 1.5f && inheritedGrand.X > 1.5f,
            "Historical graph routes death into delayed children and nested spawn with inherited velocity");
        await Seek(.1); await Seek(.45);
        Check(RoutedFrame("child").SequenceEqual(routedChild) && RoutedFrame("grand").SequenceEqual(routedGrand),
            "Historical event chains and pending births reproduce exactly after rewind");

        // The live evaluator initially clones the future sample whereas a
        // bake starts from the earlier sample; both must agree on discrete
        // destruction state and preserve independent snapshots.
        using (var beforeDamage = new Settings())
        using (var afterDamage = new Settings
        {
            ["destruction_geometry"] = new Settings { ["key"] = 42 },
            ["destruction_damage_serial"] = 1L,
            ["destruction_damage"] = new Settings { ["impact:0"] = new Settings { ["amount"] = .2 } },
            ["destruction_events"] = new Godot.Collections.Array { new Settings { ["time"] = .5 } }
        })
        using (var liveDisplay = afterDamage.Duplicate(true))
        using (var bakeDisplay = beforeDamage.Duplicate(true))
        {
            KiwiDestructionBridge.interpolate(liveDisplay, beforeDamage, afterDamage, .9);
            KiwiDestructionBridge.interpolate(bakeDisplay, beforeDamage, afterDamage, .9);
            Check(!liveDisplay.ContainsKey("destruction_geometry") && !liveDisplay.ContainsKey("destruction_damage_serial") &&
                !liveDisplay.ContainsKey("destruction_damage") && !liveDisplay.ContainsKey("destruction_events") &&
                !bakeDisplay.ContainsKey("destruction_damage_serial") && afterDamage["destruction_damage_serial"].AsInt64() == 1,
                "Fractional live and baked samples do not expose future damage geometry or event history");
            KiwiDestructionBridge.interpolate(bakeDisplay, beforeDamage, afterDamage, 1);
            Check(bakeDisplay["destruction_damage_serial"].AsInt64() == 1 &&
                bakeDisplay["destruction_geometry"].AsGodotDictionary()["key"].AsInt32() == 42 &&
                bakeDisplay["destruction_events"].AsGodotArray().Count == 1,
                "The exact right sample exposes the new destruction state coherently");
        }

        var lightning = Create("particles_3d", new Vector3(200, 100, 100));
        var struck = Create("basic_shape", new Vector3(204, 100, 100));
        struck.set_value("box_size", Vector3.One * 2);
        struck.set_value("destruction_enabled", true);
        struck.set_value("destruction_mode", 1);
        struck.set_value("destruction_resistance", .1);
        // Explicit severe permanent dent: the first impact can push the
        // centerline surface past the actor pivot. Repeating a linked bolt
        // must still hit the actual remaining target geometry.
        struck.set_value("destruction_impact_type", 9);
        struck.set_value("destruction_strength", .2);
        struck.set_value("destruction_permanent", true);
        struck.values["physics"] = new Settings { ["enabled"] = true, ["body_mode"] = 1, ["gravity"] = 0.0 };
        using var bolt = ParticleEmitterStack.NewEmitter(false, "Physical lightning");
        bolt["render_mode"] = ParticleBolt.LayerKind; bolt["start"] = .5; bolt["bolt_repeat"] = .5;
        bolt["bolt_end_actor"] = struck.id; bolt["bolt_damage_energy"] = 10.0;
        using var boltRows = new Settings { ["strike"] = bolt };
        using var boltStack = new Settings { ["order"] = new[] { "strike" }, ["rows"] = boltRows, ["base_enabled"] = false };
        Model.edit_property(lightning, definition, ParticleEmitterStack.Property, boltStack);
        long DamageSerial()
        {
            using var state = _editor.physics.display_states[struck.id].AsGodotDictionary();
            return state.GetValueOrDefault("destruction_damage_serial", 0L).AsInt64();
        }
        await Seek(.4);
        Check(DamageSerial() == 0, "Physical lightning cannot damage before the authored onset");
        await Seek(.49);
        Check(DamageSerial() == 0, $"Fractional seek just before the first strike shows no future damage ({DamageSerial()})");
        await Seek(.5);
        Check(DamageSerial() == 1, $"First strike is visible at its exact fixed-step time ({DamageSerial()})");
        await Seek(.8);
        long firstDamage = DamageSerial();
        Check(firstDamage == 1, $"Lightning applies persistent destruction damage once per strike ({firstDamage})");
        await Seek(.99);
        Check(DamageSerial() == 1, $"Repeated lightning does not deposit another impact between authored pulses ({DamageSerial()})");
        await Seek(1);
        Check(DamageSerial() == 2, $"Second strike is visible at its exact fixed-step time ({DamageSerial()})");
        await Seek(.99);
        Check(DamageSerial() == 1, $"Rewind inside the strike's fixed-step bracket restores the previous damage state ({DamageSerial()})");
        await Seek(1.2);
        long secondDamage = DamageSerial();
        Check(secondDamage == 2, $"A repeated bolt deposits a second impact, not damage every frame ({secondDamage})");
        await Seek(.4); await Seek(1.2);
        Check(DamageSerial() == secondDamage, "Rewinding and replaying lightning preserves deterministic damage history");
    }
}
