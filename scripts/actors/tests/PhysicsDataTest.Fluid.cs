using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;
using VectorFrames = System.Collections.Generic.List<Godot.Vector3[]>;

public partial class PhysicsDataTest
{
    private void FluidSolver()
    {
        using var definition = KiwiFluidDefinition.create();
        using var actor = definition.create_actor();
        using var settings = KiwiFluidSettings.effective(actor.values);
        var motion = Callable.From<Vector3, Vector3, double, Vector3, Settings>((_, to, _, _) =>
            new Settings { ["position"] = to, ["hits"] = new GArray() });
        using var dense = new Settings { ["v"] = Vector3.Zero };
        KiwiFluidSolver.initialize(dense, settings, new Vector3[] { Vector3.Zero, new(0.01f, 0, 0), new(0, 0.01f, 0), new(0, 0, 0.01f) });
        KiwiFluidSolver.step(dense, settings, Vector3.Zero, Vector3.Zero, 1.0 / 60, motion);
        var projected = dense["points"].AsVector3Array();
        Check(projected[0].DistanceTo(projected[1]) > 0.01, "Density projection separates compressed particles");
        using var water = new Settings { ["v"] = Vector3.Zero };
        using var honey = new Settings { ["v"] = Vector3.Zero };
        var pair = new[] { Vector3.Zero, new Vector3(settings["spacing"].AsSingle(), 0, 0) };
        KiwiFluidSolver.initialize(water, settings, pair);
        KiwiFluidSolver.initialize(honey, settings, pair);
        water["velocities"] = new[] { Vector3.Up, Vector3.Down };
        honey["velocities"] = new[] { Vector3.Up, Vector3.Down };
        using var sticky = settings.Duplicate();
        sticky.Merge(KiwiFluidSettings.preset_values(2), true);
        KiwiFluidSolver.step(water, settings, Vector3.Zero, Vector3.Zero, 1.0 / 60, motion);
        KiwiFluidSolver.step(honey, sticky, Vector3.Zero, Vector3.Zero, 1.0 / 60, motion);
        var waterV = water["velocities"].AsVector3Array();
        var honeyV = honey["velocities"].AsVector3Array();
        Check(honeyV[0].DistanceTo(honeyV[1]) < waterV[0].DistanceTo(waterV[1]), "Honey damps velocity shear more strongly than water");

        using var mesh = new BoxMesh();
        using var surface = mesh.SurfaceGetArrays(0);
        using var geometry = new Settings { ["meshes"] = new GArray { new Settings {
            ["local"] = Transform3D.Identity, ["surfaces"] = new GArray { surface }
        } } };
        using var volume = settings.Duplicate();
        volume["fluid_shape"] = 3;
        using var filled = KiwiFluidVolume.generate(volume, Transform3D.Identity, geometry);
        Check(filled["points"].AsVector3Array().Length > 0, "Closed triangle volumes fill using mesh containment");
        surface[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2 };
        using var open = KiwiFluidVolume.generate(volume, Transform3D.Identity, geometry);
        Check(open["error"].AsString().Length > 0, "Open shapes are rejected with an error");

        using var compute = new KiwiFluidCompute();
        try
        {
            bool gpuRenderer = RenderingServer.GetCurrentRenderingMethod() is "forward_plus" or "mobile" &&
                DisplayServer.GetName() != "headless";
            bool gpuActive = compute.available();
            Check(gpuActive == gpuRenderer, gpuRenderer ? "The renderer supports spatial-hashed GPU fluid projection" :
                "The renderer selects the CPU fallback when compute is unavailable");
            Check(definition.find_property("fluid_vorticity")?.can_keyframe() == true,
                "Vortex strength is available as an animated fluid property");
            var whirlpool = Enumerable.Range(-2, 5).SelectMany(x => Enumerable.Range(-2, 5)
                .Select(z => new Vector3(x, 0, z) * settings["spacing"].AsSingle())).ToArray();
            var swirl = whirlpool.Select(point => Vector3.Up.Cross(point) * (4 / (1 + 20 * point.LengthSquared()))).ToArray();
            using var vortexSettings = settings.Duplicate();
            vortexSettings["fluid_vorticity"] = 6.0;
            Vector3[] SampleVortex(Settings config, Vector3[] velocity, KiwiFluidCompute? backend)
            {
                using var state = new Settings { ["v"] = Vector3.Zero };
                KiwiFluidSolver.initialize(state, config, whirlpool);
                state["velocities"] = velocity;
                KiwiFluidSolver.step(state, config, Vector3.Zero, Vector3.Zero, 1.0 / 60, motion, backend);
                return state["velocities"].AsVector3Array();
            }
            void CheckVortex(KiwiFluidCompute? backend, string label)
            {
                var stable = SampleVortex(vortexSettings, swirl, backend);
                var baseline = SampleVortex(settings, swirl, backend);
                float addedSpin = Enumerable.Range(0, swirl.Length).Sum(i => (stable[i] - baseline[i]).Dot(swirl[i]));
                Check(stable.All(velocity => velocity.IsFinite()) && addedSpin > .0001f &&
                    stable.Zip(SampleVortex(vortexSettings, swirl, backend), (a, b) => a.DistanceTo(b)).Max() < .0001f,
                    "Vortex strength reinforces a localized whirlpool consistently on " + label);
                var constant = Enumerable.Repeat(Vector3.Back, swirl.Length).ToArray();
                Check(SampleVortex(settings, constant, backend).Zip(SampleVortex(vortexSettings, constant, backend),
                    (a, b) => a.DistanceTo(b)).Max() < .0001f, "Vortex confinement leaves uniform flow alone on " + label);
            }
            void CheckAbsorption(KiwiFluidCompute? backend, string label)
            {
                using var config = settings.Duplicate();
                using var state = new Settings { ["v"] = Vector3.Zero, ["fluid_time"] = 0.0 };
                KiwiFluidSolver.initialize(state, config, new[] { Vector3.Zero, Vector3.Right * 3, Vector3.Right * 6 });
                double mass = state["fluid_masses"].AsFloat32Array()[0];
                config["fluid_absorb_actor"] = "sponge";
                config["fluid_absorption_rate"] = mass * 60 * 1.01;
                config["fluid_absorption_capacity"] = mass * 2;
                for (int tick = 1; tick <= 3; tick++)
                {
                    state["fluid_time"] = tick / 60.0;
                    var absorber = FluidContactAbsorption.Create(state, config)!;
                    KiwiFluidSolver.Solve(state, config, Vector3.Zero, Vector3.Zero, 1.0 / 60,
                        (_, to, _, _) => new Settings { ["position"] = to, ["hits"] = new GArray {
                            new Settings { ["normal"] = Vector3.Up, ["actor"] = tick == 3 || to.X < 4 ? "sponge" : "unrelated" } } }, backend, null, absorber);
                    using var before = state.Duplicate(true);
                    absorber.Apply(1.0 / 60);
                    if (tick == 1)
                    {
                        before["fluid_time"] = 0.0;
                        using var sampled = before.Duplicate(true);
                        FluidContactAbsorption.Sample(sampled, before, state, .5);
                        Check(sampled["fluid_ids"].AsInt32Array().Length == 3 &&
                            sampled["fluid_absorbed_mass"].AsDouble() == 0,
                            "Seeking before a removal retains the particle and reservoir on " + label);
                    }
                    if (tick == 2)
                        Check(state["fluid_ids"].AsInt32Array().SequenceEqual(new[] { 2 }),
                            "Absorption ignores a different collision actor on " + label);
                }
                Check(state["fluid_ids"].AsInt32Array().SequenceEqual(new[] { 2 }) &&
                    Math.Abs(state["fluid_absorbed_mass"].AsDouble() - 2 * mass) < 1e-5 &&
                    state["fluid_birth_times"].AsFloat64Array().Length == 1 &&
                    state["fluid_texture_origins"].AsVector3Array().Length == 1 &&
                    state["fluid_next_id"].AsInt64() == 3,
                    "Contact absorption preserves stable particle arrays and capacity on " + label);
            }
            CheckAbsorption(null, "CPU");
            if (gpuActive) CheckAbsorption(compute, "GPU");
            using var surfaceOps = new FluidSurfaceOperations();
            using var limited = surfaceOps.Build(new[] { Vector3.Zero }, new[] { 0f }, settings, null, vertexBudget: 3);
            Check(limited["error"].AsString().Length > 0, "Surface reconstruction stops at a strict vertex budget");
            var column = new FluidSurfaceCoupling.FluidColumns(Vector3.Up, .41f, 8);
            foreach (float height in new[] { 0f, .2f, .4f, 5f, 5.2f }) column.Add(Vector3.Up * height, 1);
            float depth = column.Depth(Vector3.Zero, Vector3.Zero, .2f);
            Check(depth > .3f && depth < .6f, "Buoyancy excludes disconnected pools above an air gap");
            Check(Math.Abs(FluidSurfaceCoupling.ReactionScale(Vector3.Right * 8, Vector3.Right * 4, 10) - .5f) < 1e-6 &&
                FluidSurfaceCoupling.ReactionScale(Vector3.Right * 10, Vector3.Right, 10) == 0 &&
                FluidSurfaceCoupling.ReactionScale(Vector3.Right * 10, Vector3.Left, 10) == 1,
                "Surface impulses share a bounded reaction scale without discarding reciprocal momentum");
            CheckVortex(null, "the CPU solver");
            if (gpuActive) CheckVortex(compute, "the GPU projection path");
            using var reports = new GArray();
            foreach (int side in new[] { 4, 6, 8, 10 })
            {
                var samples = new Vector3[side * side * side];
                float spacing = settings["spacing"].AsSingle();
                int cursor = 0;
                for (int x = 0; x < side; x++)
                    for (int y = 0; y < side; y++)
                        for (int z = 0; z < side; z++) samples[cursor++] = new Vector3(x, y, z) * spacing;
                using var state = new Settings { ["v"] = Vector3.Zero };
                KiwiFluidSolver.initialize(state, settings, samples);
                ulong start = Time.GetTicksUsec();
                for (int step = 0; step < 3; step++)
                    KiwiFluidSolver.step(state, settings, Vector3.Down * 9.8f, Vector3.Zero, 1.0 / 60, motion, compute);
                double milliseconds = (Time.GetTicksUsec() - start) / 3000.0;
                using var reconstructed = KiwiFluidSurface.build(state["points"].AsVector3Array(), state["fluid_foam"].AsFloat32Array(), settings);
                using var result = reconstructed["mesh"].As<ArrayMesh>();
                var report = new Settings { ["particles"] = samples.Length, ["step_ms"] = milliseconds,
                    ["surface_ms"] = reconstructed["microseconds"].AsDouble() / 1000,
                    ["grid"] = reconstructed.GetValueOrDefault("grid", 0), ["vertices"] = reconstructed.GetValueOrDefault("vertices", 0),
                    ["state_bytes"] = GD.VarToBytes(state).Length, ["neighbor_checks"] = state["fluid_checks"] };
                reports.Add(report);
                GD.Print("FLUID_BENCHMARK ", Json.Stringify(report));
                Check(result.GetSurfaceCount() == 1 && reconstructed["error"].AsString().Length == 0 &&
                    state["points"].AsVector3Array().Length == samples.Length &&
                    (gpuActive || state["fluid_checks"].AsInt64() > 0),
                    $"Native surface reconstructs {samples.Length} samples");
            }
            using var summary = FileAccess.Open("user://fluid_benchmark.json", FileAccess.ModeFlags.Write);
            summary.StoreString(Json.Stringify(new Settings {
                ["backend"] = gpuActive ? "GPU density projection and CPU boundary handling" : "CPU density and boundaries",
                ["cpu"] = OS.GetProcessorName(),
                ["renderer"] = RenderingServer.GetVideoAdapterName(), ["samples"] = reports
            }, "  "));
        }
        finally { compute.dispose(); }
    }

    private async Task PhysicsFrames(int count)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private static KiwiTimelinePhysics Physics(ActorTimelineEditor editor) => (KiwiTimelinePhysics)editor.physics;
    private static Settings State(ActorTimelineEditor editor, ActorData actor) => Physics(editor).display_states[actor.id].AsGodotDictionary();
    private static Vector3[] Points(ActorTimelineEditor editor, ActorData actor) => State(editor, actor)["points"].AsVector3Array();

    private async Task PhysicsSeek(ActorTimelineEditor editor, double time, ulong timeoutMs = 30000)
    {
        var physics = Physics(editor);
        editor.canvas!.playhead = time;
        editor._evaluate_runtimes();
        ulong deadline = Time.GetTicksMsec() + timeoutMs;
        while (physics.pending && Time.GetTicksMsec() < deadline)
        {
            await PhysicsFrames(1);
            editor._evaluate_runtimes();
        }
        if (physics.pending) throw new TimeoutException($"Physics seek timed out at {time} ({physics.status}, step {physics.step}).");
    }

    private static ActorData AddActor(ActorTimelineEditor editor, string kind, Settings values)
    {
        var clip = editor.model.create_actor(editor.registry.get_definition(kind)!, 0, values)!;
        clip.start_time = 0;
        clip.duration = 3;
        clip.layer = editor.model.clips.Count - 1;
        return editor.model.actor_for_id(clip.actor_id)!;
    }

    private static void KeyPosition(ActorData actor, Vector3 start, Vector3 end)
    {
        var track = new ActorAnimationTrack { path = new[] { "position" } };
        track.keys.Add(new ActorKeyframe { time = 0, value = start });
        track.keys.Add(new ActorKeyframe { time = 1, value = end });
        actor.animation_tracks.Add(track);
    }

    private async Task FluidBoundaries()
    {
        var editor = new ActorTimelineEditor();
        var viewport = new SubViewport { Size = new Vector2I(320, 240) };
        AddChild(editor);
        AddChild(viewport);
        editor.runtime_holder = new Node3D();
        viewport.AddChild(editor.runtime_holder);
        try
        {
            var walls = new (Vector3 Position, Vector3 Size)[] {
                (new(0, -0.15f, 0), new(2.4f, 0.3f, 2.4f)), (new(-1.1f, 0.6f, 0), new(0.2f, 1.5f, 2.4f)),
                (new(1.1f, 0.6f, 0), new(0.2f, 1.5f, 2.4f)), (new(0, 0.6f, -1.1f), new(2.4f, 1.5f, 0.2f)),
                (new(0, 0.6f, 1.1f), new(2.4f, 1.5f, 0.2f))
            };
            foreach (var wall in walls)
            {
                var actor = AddActor(editor, "basic_shape", new Settings { [new StringName("position")] = wall.Position, [new StringName("box_size")] = wall.Size });
                actor.values["physics"] = new Settings { ["enabled"] = true, ["body_mode"] = 1 };
            }
            var liquid = AddActor(editor, "fluid", new Settings {
                [new StringName("position")] = new Vector3(0, 0.8f, 0),
                [new StringName("fluid_dimensions")] = new Vector3(0.88f, 1.144f, 0.88f), [new StringName("fluid_quality")] = 0
            });
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            await PhysicsSeek(editor, 1);
            var settled = Points(editor, liquid);
            Check(settled.Length > 0 && settled.All(point => Math.Abs(point.X) <= 1.01 && Math.Abs(point.Z) <= 1.01 && point.Y >= 0.04),
                "Liquid fills and stays inside a five-wall container");
            var start = new Vector3(-0.8f, 0.3f, 0);
            var mover = AddActor(editor, "basic_shape", new Settings {
                [new StringName("position")] = start, [new StringName("box_size")] = new Vector3(0.3f, 0.7f, 1.7f)
            });
            mover.values["physics"] = new Settings { ["enabled"] = true, ["body_mode"] = 2 };
            KeyPosition(mover, start, new Vector3(0.7f, 0.3f, 0));
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            await PhysicsSeek(editor, 0.8);
            float x = State(editor, mover)["pose"].AsTransform3D().Origin.X;
            Check(Points(editor, liquid).All(point => Math.Abs(point.X - x) >= 0.15 || Math.Abs(point.Z) >= 0.85 || point.Y >= 0.65),
                "An animated cube displaces liquid instead of leaving particles in its interior");

            var parent = AddActor(editor, "point_3d", new Settings { [new StringName("position")] = new Vector3(5, 2, 0) });
            KeyPosition(parent, new Vector3(5, 2, 0), new Vector3(7, 2, 0));
            var emitter = AddActor(editor, "fluid", new Settings {
                [new StringName("fluid_source_mode")] = 1, [new StringName("fluid_emit_rate")] = 10.0,
                [new StringName("fluid_emit_speed")] = 0.0, [new StringName("fluid_emit_radius")] = 0.01, [new StringName("fluid_quality")] = 0
            });
            emitter.parent_id = parent.id;
            emitter.values["physics"] = new Settings { ["enabled"] = true, ["type"] = 6, ["gravity"] = 0.0, ["inherit_velocity"] = false, ["collision"] = false };
            editor._recreate_runtimes();
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            await PhysicsSeek(editor, 0.3);
            float oldX = Points(editor, emitter)[0].X;
            await PhysicsSeek(editor, 0.8);
            var original = Points(editor, emitter);
            Check(Math.Abs(original[0].X - oldX) < 0.03, "Previously emitted liquid stays in world space when its parent moves");
            Check(original[^1].X > 6.4, "New particles follow the animated source");
            Physics(editor).signature = "";
            Physics(editor).mark_dirty();
            await PhysicsSeek(editor, 0.8);
            Check(Points(editor, emitter).SequenceEqual(original), "A fresh replay reproduces emission and density projection");
            await MeshEmitters(editor);
            await FluidBodyFeedback(editor);
            await FluidRopeFeedback(editor);
            await FluidClothFeedback(editor);
            await FluidFlowDragFeedback(editor);
            await FluidPressureBuoyancy(editor);
        }
        finally
        {
            Physics(editor).dispose();
            editor.model.history.ClearHistory();
            editor.QueueFree();
            viewport.QueueFree();
            await PhysicsFrames(2);
        }
    }

    private async Task FluidBodyFeedback(ActorTimelineEditor editor)
    {
        var origin = new Vector3(24, 3, 0);
        var body = AddActor(editor, "basic_shape", new Settings
        {
            [new StringName("position")] = origin, [new StringName("box_size")] = Vector3.One * .6f
        });
        body.values["physics"] = new Settings
        {
            ["enabled"] = true, ["mass"] = 10.0, ["gravity"] = 0.0, ["angular_damping"] = 0.0,
            ["damping"] = 0.0, ["friction"] = 0.0
        };
        var fluid = AddActor(editor, "fluid", new Settings
        {
            [new StringName("position")] = origin + new Vector3(-.95f, .18f, 0),
            [new StringName("fluid_source_mode")] = 1, [new StringName("fluid_emit_rate")] = 60.0,
            [new StringName("fluid_supply")] = 1, [new StringName("fluid_emit_radius")] = .01,
            [new StringName("fluid_emit_direction")] = Vector3.Right, [new StringName("fluid_emit_speed")] = 3.0,
            [new StringName("fluid_spread")] = 0.0, [new StringName("fluid_quality")] = 0,
            [new StringName("fluid_restitution")] = 0.0, [new StringName("fluid_boundary_friction")] = 0.0
        });
        fluid.values["physics"] = new Settings
        {
            ["enabled"] = true, ["type"] = 6, ["gravity"] = 0.0, ["inherit_velocity"] = false, ["damping"] = 0.0
        };
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await PhysicsSeek(editor, .45);
        Check(State(editor, body)["v"].AsVector3().IsZeroApprox(),
            "Liquid contacts leave a dynamic body stationary until feedback is enabled");
        editor.model.edit_property(fluid, editor.registry.get_definition("fluid")!, "fluid_body_reaction", true);
        await PhysicsSeek(editor, .1);
        using var before = State(editor, fluid);
        float mass = before["fluid_masses"].AsFloat32Array().Single();
        float momentum = before["velocities"].AsVector3Array().Single().X * mass;
        await PhysicsSeek(editor, .45);
        using var after = State(editor, fluid);
        using var bodyAfter = State(editor, body);
        var velocity = bodyAfter["v"].AsVector3();
        var spin = bodyAfter["w"].AsVector3();
        var particle = after["velocities"].AsVector3Array().Single();
        Check(velocity.X > .05f && spin.Z < -.05f && bodyAfter["pose"].AsTransform3D().Origin.X > origin.X,
            $"An off-center fluid hit pushes and spins a native rigid body ({velocity.X:F3}, {spin.Z:F3})");
        Check(Math.Abs(momentum - (particle.X * mass + velocity.X * 10)) < .025 * momentum,
            "The one-particle contact conserves linear momentum across both solvers");
        await PhysicsSeek(editor, .05);
        await PhysicsSeek(editor, .45);
        Check(State(editor, body)["v"].AsVector3().IsEqualApprox(velocity),
            "Rewind reproduces the same coupled body velocity");
        editor.model.undo();
        await PhysicsSeek(editor, .45);
        Check(State(editor, body)["v"].AsVector3().IsZeroApprox(), "Undo restores one-way fluid contacts");
    }

    private async Task FluidRopeFeedback(ActorTimelineEditor editor)
    {
        var origin = new Vector3(48, 3, 0);
        var rope = AddActor(editor, "point_3d", new Settings { [new StringName("position")] = origin });
        rope.values["physics"] = new Settings
        {
            ["enabled"] = true, ["type"] = 5, ["rope_length"] = 1.0, ["rope_points"] = 5,
            ["rope_start"] = true, ["rope_end"] = false, ["gravity"] = 0.0, ["mass"] = 4.0,
            ["stretch"] = 0.0, ["damping"] = 0.0
        };
        var nozzle = FluidPointJet(editor, origin + new Vector3(-.9f, -1, 0), Vector3.Right);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await PhysicsSeek(editor, .43);
        var baseline = Points(editor, rope);
        Check(baseline.Length == 5 && baseline[^1].IsEqualApprox(origin + Vector3.Down),
            "One-way liquid contacts leave the rope motion unchanged");
        editor.model.edit_property(nozzle, editor.registry.get_definition("fluid")!, "fluid_deformable_reaction", true);
        await PhysicsSeek(editor, .09);
        using var before = State(editor, nozzle);
        float mass = before["fluid_masses"].AsFloat32Array().Single();
        float momentum = before["velocities"].AsVector3Array().Single().X * mass;
        await PhysicsSeek(editor, .43);
        var moved = Points(editor, rope);
        using var ropeState = State(editor, rope);
        using var fluidState = State(editor, nozzle);
        var ropeVelocities = ropeState["velocities"].AsVector3Array();
        // The authored mass belongs to the entire rope, not each proxy point.
        float ropePointMass = 4f / ropeVelocities.Length;
        float total = ropeVelocities.Sum(value => value.X * ropePointMass) +
            fluidState["velocities"].AsVector3Array().Single().X * mass;
        Check(moved[^1].X > baseline[^1].X + .025f && moved[0].IsEqualApprox(origin),
            "Liquid pushes the free rope points while the fixed point stays in place");
        Check(Mathf.Abs(total - momentum) < momentum * .04f,
            $"The fluid and live rope exchange opposite contact momentum ({total:F3} / {momentum:F3})");
        await PhysicsSeek(editor, .03);
        await PhysicsSeek(editor, .43);
        Check(Points(editor, rope).SequenceEqual(moved), "Deformable contact replay is deterministic");
        editor.model.undo();
        await PhysicsSeek(editor, .43);
        Check(Points(editor, rope).SequenceEqual(baseline), "Undo restores the original one-way proxy contact");
    }

    private async Task FluidFlowDragFeedback(ActorTimelineEditor editor)
    {
        var center = new Vector3(86, 3, 0);
        var body = AddActor(editor, "basic_shape", new Settings
        {
            [new StringName("position")] = center, [new StringName("box_size")] = Vector3.One * .45f
        });
        const float bodyMass = 10;
        body.values["physics"] = new Settings
        {
            ["enabled"] = true, ["type"] = 0, ["shape"] = 1, ["gravity"] = 0.0, ["mass"] = bodyMass, ["damping"] = 0.0
        };
        var nozzle = FluidPointJet(editor, center + new Vector3(-.9f, .4f, 0), Vector3.Right);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await PhysicsSeek(editor, .46);
        using var control = State(editor, nozzle);
        var undisturbed = control["velocities"].AsVector3Array().Single();
        float fluidMass = control["fluid_masses"].AsFloat32Array().Single();
        using var controlBody = State(editor, body);
        Check(controlBody["v"].AsVector3().IsZeroApprox() && undisturbed.X > 2.9f,
            "A liquid particle passing above the box makes no hard contact or motion by default");
        editor.model.edit_property(nozzle, editor.registry.get_definition("fluid")!, "fluid_flow_drag", 2.0);
        await PhysicsSeek(editor, .46);
        using var liquid = State(editor, nozzle);
        using var dragged = State(editor, body);
        var velocity = dragged["v"].AsVector3();
        var flow = liquid["velocities"].AsVector3Array().Single();
        Check(velocity.X > .025f && flow.X < undisturbed.X && dragged["w"].AsVector3().Z < -.025f,
            $"Flow drag transfers liquid momentum and torque without requiring a collision ({velocity.X:F3}, {dragged["w"].AsVector3().Z:F3})");
        Check((flow * fluidMass + velocity * bodyMass).DistanceTo(undisturbed * fluidMass) < .02f * fluidMass,
            "Flow drag applies equal and opposite impulses to the rigid body and liquid");
        await PhysicsSeek(editor, .05);
        await PhysicsSeek(editor, .46);
        using var replay = State(editor, body);
        Check(replay["v"].AsVector3().IsEqualApprox(velocity), "Flow drag reproduces the same motion after rewind");
        editor.model.undo();
        await PhysicsSeek(editor, .46);
        using var undone = State(editor, body);
        Check(undone["v"].AsVector3().IsZeroApprox(), "Undo removes the flow-drag change");
    }

    private async Task FluidPressureBuoyancy(ActorTimelineEditor editor)
    {
        var center = new Vector3(104, 4, 0);
        ActorData Box(Vector3 offset, double mass)
        {
            var box = AddActor(editor, "basic_shape", new Settings
            {
                [new StringName("position")] = center + offset, [new StringName("box_size")] = Vector3.One * .36f
            });
            box.values["physics"] = new Settings
            {
                ["enabled"] = true, ["type"] = 0, ["shape"] = 1, ["gravity"] = 9.8, ["mass"] = mass, ["damping"] = 0.0
            };
            return box;
        }
        var light = Box(Vector3.Left * .43f, 5);
        var heavy = Box(Vector3.Right * .43f, 120);
        var dry = Box(Vector3.Right * 3, 5);
        var liquid = AddActor(editor, "fluid", new Settings
        {
            [new StringName("position")] = center,
            [new StringName("fluid_dimensions")] = new Vector3(1.72f, 1.12f, 1.12f),
            [new StringName("fluid_spacing")] = .18,
            [new StringName("fluid_quality")] = 0
        });
        liquid.values["physics"] = new Settings
        {
            ["enabled"] = true, ["type"] = 6, ["gravity"] = 9.8, ["damping"] = 0.0, ["inherit_velocity"] = false
        };
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        const double capture = .15;
        float Vertical(ActorData body)
        {
            using var snapshot = State(editor, body);
            return snapshot["v"].AsVector3().Y;
        }
        await PhysicsSeek(editor, capture);
        float fall = Vertical(light);
        Check(fall < -.8f && Math.Abs(Vertical(heavy) - fall) < .01f && Math.Abs(Vertical(dry) - fall) < .01f,
            "Disabling pressure buoyancy leaves wet and dry bodies falling together");
        editor.model.edit_property(liquid, editor.registry.get_definition("fluid")!, "fluid_buoyancy", 1.0);
        await PhysicsSeek(editor, capture);
        float lift = Vertical(light), sink = Vertical(heavy);
        Check(lift > .05f && sink is < -.15f && sink > fall && Math.Abs(Vertical(dry) - fall) < .01f,
            $"Local liquid pressure raises the light box, slows the heavier sinking box and leaves the dry box alone ({lift:F3}, {sink:F3}, baseline {fall:F3})");
        await PhysicsSeek(editor, .025);
        await PhysicsSeek(editor, capture);
        Check(Mathf.IsEqualApprox(Vertical(light), lift) && Mathf.IsEqualApprox(Vertical(heavy), sink),
            "Pressure buoyancy repeats the same submerged motion after rewinding");
        editor.model.undo();
        await PhysicsSeek(editor, capture);
        Check(Mathf.IsEqualApprox(Vertical(light), fall), "Undo restores the uncoupled liquid and rigid bodies");
    }

    private ActorData FluidPointJet(ActorTimelineEditor editor, Vector3 position, Vector3 direction)
    {
        var nozzle = AddActor(editor, "fluid", new Settings
        {
            [new StringName("position")] = position,
            [new StringName("fluid_source_mode")] = 1, [new StringName("fluid_emit_rate")] = 60.0,
            [new StringName("fluid_supply")] = 1, [new StringName("fluid_emit_radius")] = .01,
            [new StringName("fluid_emit_direction")] = direction, [new StringName("fluid_emit_speed")] = 3.0,
            [new StringName("fluid_spread")] = 0.0, [new StringName("fluid_quality")] = 0,
            [new StringName("fluid_restitution")] = 0.0, [new StringName("fluid_boundary_friction")] = 0.0,
            [new StringName("fluid_deformables")] = true
        });
        nozzle.values["physics"] = new Settings
        {
            ["enabled"] = true, ["type"] = 6, ["gravity"] = 0.0, ["inherit_velocity"] = false, ["damping"] = 0.0
        };
        return nozzle;
    }

    private async Task FluidClothFeedback(ActorTimelineEditor editor)
    {
        var origin = new Vector3(66, 3, 0);
        var cloth = AddActor(editor, "basic_shape", new Settings
        {
            [new StringName("position")] = origin, [new StringName("shape")] = 4,
            [new StringName("plane_size")] = Vector2.One * 1.2f, [new StringName("plane_orientation")] = 2,
            [new StringName("plane_subdivide_width")] = 3, [new StringName("plane_subdivide_depth")] = 3
        });
        cloth.values["physics"] = new Settings
        {
            ["enabled"] = true, ["type"] = 4, ["pin_region"] = 1, ["collision"] = false, ["gravity"] = 0.0,
            ["particles"] = 64, ["stretch"] = .8, ["bend"] = .05, ["mass"] = 3.0, ["damping"] = 0.0
        };
        var nozzle = FluidPointJet(editor, origin + new Vector3(0, -.3f, .8f), Vector3.Forward);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await PhysicsSeek(editor, .43);
        var baseline = Points(editor, cloth);
        editor.model.edit_property(nozzle, editor.registry.get_definition("fluid")!, "fluid_deformable_reaction", true);
        await PhysicsSeek(editor, .43);
        var moved = Points(editor, cloth);
        var pinned = baseline.Zip(moved).Where(pair => pair.First.Y > origin.Y + .54f).ToArray();
        Check(baseline.Length > 12 && moved.Min(point => point.Z) < -.015f && pinned.Length > 0 &&
            pinned.All(pair => pair.First.DistanceTo(pair.Second) < .001f),
            "The liquid contact bends a native cloth sheet without moving its pinned top edge");
    }

    private async Task MeshEmitters(ActorTimelineEditor editor)
    {
        var start = new Vector3(12, 2, 0);
        var mesh = AddActor(editor, "basic_shape", new Settings
        {
            [new StringName("position")] = start, [new StringName("box_size")] = new Vector3(1.2f, 1, 1)
        });
        KeyPosition(mesh, start, start + Vector3.Right * 3);
        ActorData Emitter(int shape)
        {
            var source = AddActor(editor, "fluid", new Settings
            {
                [new StringName("fluid_source_mode")] = 1, [new StringName("fluid_emit_shape")] = shape,
                [new StringName("fluid_emission_mesh")] = mesh.id, [new StringName("fluid_emit_rate")] = 16.0,
                [new StringName("fluid_emit_speed")] = 0.0, [new StringName("fluid_quality")] = 0
            });
            source.values["physics"] = new Settings
            {
                ["enabled"] = true, ["type"] = 6, ["gravity"] = 0.0, ["inherit_velocity"] = false, ["collision"] = false
            };
            return source;
        }
        var surface = Emitter(3);
        var volume = Emitter(4);
        editor._recreate_runtimes();
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await PhysicsSeek(editor, .3);
        var startSurface = Points(editor, surface);
        await PhysicsSeek(editor, .8);
        var endSurface = Points(editor, surface);
        var endVolume = Points(editor, volume);
        var cache = Physics(editor).fluid.EmissionSamples;
        Check(cache.TryGetValue((mesh.id, 3, null, "", 0UL, 0f), out var shell) && shell.Points.Length == 1024 &&
            shell.Points.All(point => Mathf.IsEqualApprox(Math.Max(Math.Abs(point.X) / .6f,
                Math.Max(Math.Abs(point.Y), Math.Abs(point.Z)) * 2), 1)) &&
            cache.TryGetValue((mesh.id, 4, null, "", 0UL, 0f), out var fill) && fill.Points.Length > 1000 &&
            fill.Points.All(point => Math.Abs(point.X) < .6f && Math.Abs(point.Y) < .5f && Math.Abs(point.Z) < .5f),
            "Continuous sources sample the chosen mesh surface and closed interior separately");
        Check(startSurface.Length >= 3 && endSurface.Length >= 10 &&
            endSurface[0].DistanceTo(startSurface[0]) < .15f && endSurface[^1].X > 13.5 &&
            endVolume.Length >= 10 && endVolume.All(point => point.X > 10.8f),
            "Following a moving mesh affects newly emitted fluid and keeps earlier particles in world space");
        await PhysicsSeek(editor, .1);
        await PhysicsSeek(editor, .8);
        Check(Points(editor, surface).SequenceEqual(endSurface) && Points(editor, volume).SequenceEqual(endVolume),
            "Rewinding reproduces the same continuous mesh emission");
        var original = KiwiPhysicsSettings.fingerprint(editor.model);
        editor.model.edit_property(mesh, editor.registry.get_definition("basic_shape")!, "box_size", new Vector3(1.2f, 2, 1));
        await PhysicsSeek(editor, .8);
        Check(original != KiwiPhysicsSettings.fingerprint(editor.model) && cache[(mesh.id, 3, null, "", 0UL, 0f)].Points.Any(point => Math.Abs(point.Y) > .9f),
            "Editing the source mesh invalidates its emission samples");
        editor.model.undo();
        await PhysicsSeek(editor, .8);
        Check(Points(editor, surface).SequenceEqual(endSurface), "Undo restores the earlier mesh emission without changing the linked actor");
        KiwiPhysicsSettings.edit(editor.model, volume, "inherit_velocity", true);
        KiwiPhysicsSettings.edit(editor.model, volume, "damping", 0.0);
        await PhysicsSeek(editor, .3);
        using var volumeState = State(editor, volume);
        var flow = volumeState["velocities"].AsVector3Array();
        Check(flow.Length >= 3 && Math.Abs(flow.Average(velocity => velocity.X) - 3) < .15,
            "The mesh emitter can pass its source motion to the new particles");
        var regionDefinition = editor.registry.get_definition("fluid")!;
        var center = Vector3.Right * .58f;
        var size = new Vector3(.12f, .4f, .4f);
        editor.model.edit_property(surface, regionDefinition, "fluid_region_center", center);
        editor.model.edit_property(surface, regionDefinition, "fluid_region_size", size);
        editor.model.edit_property(surface, regionDefinition, "fluid_emission_region", true);
        await PhysicsSeek(editor, .8);
        var box = new Aabb(center - size / 2, size);
        Check(cache.TryGetValue((mesh.id, 3, box, "", 0UL, 0f), out var clipped) && clipped.Points.Length == 1024 &&
            clipped.Points.All(point => Mathf.IsEqualApprox(point.X, .6f) && Math.Abs(point.Y) <= .201f && Math.Abs(point.Z) <= .201f),
            "An emission region clips the interior of mesh triangles and never emits from the other faces");
        var bounded = Points(editor, surface);
        await PhysicsSeek(editor, .2);
        await PhysicsSeek(editor, .8);
        Check(bounded.Length >= 10 && bounded.SequenceEqual(Points(editor, surface)),
            "The limited source emits a filled patch consistently across rewind");
        editor.model.undo();
        await PhysicsSeek(editor, .8);
        Check(Points(editor, surface).SequenceEqual(endSurface), "Undo restores full-mesh emission");
    }

    private async Task FluidWorkspace()
    {
        var window = GetTree().Root;
        window.Size = new Vector2I(1600, 1000);
        window.GuiEmbedSubwindows = true;
        string folder = ProjectSettings.GlobalizePath($"user://fluid_workspace_{ActorData.new_id()}");
        string projectPath = folder.PathJoin(".proj/Project.tres");
        DirAccess.MakeDirRecursiveAbsolute(projectPath.GetBaseDir().PathJoin(".trash"));
        using var project = Project.create("Fluid verification");
        if (ResourceSaver.Save(project, projectPath) != Error.Ok) throw new InvalidOperationException("Could not save test project.");
        project.TakeOverPath(projectPath);
        StaticData.set_loaded_project(project);
        var main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
        AddChild(main);
        ActorTimelineEditor? editor = null;
        try
        {
            await PhysicsFrames(12);
            editor = (ActorTimelineEditor)((ActorSceneTabs)GetTree().GetFirstNodeInGroup("actor_scene_tabs")).timeline!;
            var liquid = AddActor(editor, "fluid", new Settings {
                [new StringName("fluid_dimensions")] = Vector3.One * 0.8f, [new StringName("fluid_quality")] = 0
            });
            editor.model.clip_for_actor_id(liquid.id)!.duration = 2;
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            await PhysicsFrames(4);
            var lens = editor.runtime_holder!.GetViewport().GetCamera3D();
            lens.GlobalPosition = new Vector3(2, 1.5f, 3);
            lens.LookAt(Vector3.Zero);
            var inspector = editor.inspector!;
            inspector.select_main_tab("Properties");
            inspector.select_section("Fluid");
            await PhysicsFrames(4);
            Check(inspector.FindChild("FluidPreset", owned: false) != null, "Scene Workspace exposes Fluid presets");
            inspector.select_main_tab("Actor");
            inspector.select_section("Physics");
            await PhysicsFrames(4);
            Check(inspector.FindChild("Physics_type", owned: false) == null && inspector.FindChild("Physics_enabled", owned: false) != null,
                "Fluid exposes specialized timeline physics settings");
            await PhysicsSeek(editor, 0.1);
            VerifyFluidDetails(editor, liquid);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = window.GetTexture().GetImage();
            image.SavePng("user://fluid_workspace.png");
            editor.set_video_duration(0.25);
            var frames = new VectorFrames[] { new(), new() };
            for (int pass = 0; pass < 2; pass++)
            {
                await PhysicsSeek(editor, pass == 0 ? 0.8 : 0.1);
                var samples = frames[pass];
                var progress = Callable.From<int, int, string>((_, _, stage) =>
                {
                    if (stage == "Rendering") samples.Add(Points(editor, liquid));
                });
                string path = folder.PathJoin($"synthetic-fluid-{pass}.mp4");
                try
                {
                    Variant result = ActorSceneExporter.render(editor, path, 192, 108, 12, progress);
                    if (result.VariantType == Variant.Type.Signal)
                    {
                        var signal = result.AsSignal();
                        result = (await ToSignal(signal.Owner, signal.Name))[0];
                    }
                    Check(result.AsString().Length == 0 && FileAccess.FileExists(path), $"Synthetic fluid scene clip {pass + 1} renders");
                }
                finally { DirAccess.RemoveAbsolute(path); }
            }
            Check(frames[0].Count > 0 && frames[0].Count == frames[1].Count &&
                frames[0].Zip(frames[1]).All(pair => pair.First.SequenceEqual(pair.Second)),
                "Scene frames use the same liquid state regardless of prior scrubbing");
        }
        finally
        {
            if (editor != null)
            {
                Physics(editor).dispose();
                editor.model.history.ClearHistory();
            }
            main.QueueFree();
            await PhysicsFrames(4);
            StaticData.set_loaded_project(null);
        }
    }

    private void VerifyFluidDetails(ActorTimelineEditor editor, ActorData liquid)
    {
        string signature = KiwiPhysicsSettings.fingerprint(editor.model);
        var runtime = (KiwiFluidRuntime)editor._runtime_for_clip(editor.model.clip_for_actor_id(liquid.id)!.id)!;
        using var state = State(editor, liquid).Duplicate(true);
        var points = state["points"].AsVector3Array();
        state["velocities"] = Enumerable.Repeat(Vector3.Up * 2, points.Length).ToArray();
        state["fluid_density"] = Enumerable.Repeat(.35f, points.Length).ToArray();
        state["fluid_foam"] = Enumerable.Repeat(.65f, points.Length).ToArray();
        runtime.show_state(state, liquid.values);
        Mesh? body = runtime.surface!.Mesh;
        Check(runtime.content!.FindChild("LiquidSplash", owned: false) == null,
            "Optional splash geometry has zero overhead with default settings");
        liquid.set_value("fluid_foam_size", .08);
        liquid.set_value("fluid_bubble_amount", .9);
        liquid.set_value("fluid_splash_detail", .75);
        runtime.evaluate(.1, liquid.values);
        runtime.show_state(state, liquid.values);
        var droplets = runtime.content.GetNodeOrNull<MultiMeshInstance3D>("LiquidSplash")?.Multimesh;
        Check(droplets != null && droplets.VisibleInstanceCount == Math.Min(96, points.Length)
            && points.Contains(droplets.GetInstanceTransform(0).Origin), "Visible droplets follow real solver points and respect their draw budget");
        Check(body != null && runtime.surface.Mesh == body
            && Mathf.IsEqualApprox(runtime.liquid_material!.GetShaderParameter("bubble_amount").AsDouble(), .9)
            && Mathf.IsEqualApprox(runtime.liquid_material.GetShaderParameter("foam_size").AsDouble(), .08)
            && KiwiPhysicsSettings.fingerprint(editor.model) == signature,
            "Bubble and foam details update the material without recooking the surface or simulation");
        liquid.set_value("fluid_splash_detail", 0.0);
        liquid.set_value("fluid_bubble_amount", 0.0);
        liquid.set_value("fluid_foam_size", 0.0);
        runtime.show_state(state, liquid.values);
        Check(droplets?.VisibleInstanceCount == 0, "Disabling splash details clears the displayed droplets");
    }
}
