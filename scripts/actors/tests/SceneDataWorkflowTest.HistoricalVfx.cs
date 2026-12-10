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
        Check(visual.Multimesh.VisibleInstanceCount == 1 && visual.Multimesh.GetInstanceTransform(0).Origin.X < 1.8f,
            "Historical renderer consumes solver state instead of resimulating at the playhead");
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
        var pair = new ParticleCpuMotion(new ParticleCpuMotion.Options
        { Capacity = 2, Lifetime = 2, Size = .2f, Speed = 0, Gravity = Vector3.Zero, Bounce = 1, Spread = 0 });
        pair.BirthHistorical(1, 0, Vector3.Zero, Vector3.Right, Transform3D.Identity, null, 1, 0, null);
        pair.BirthHistorical(2, 0, new Vector3(.3f, 0, 0), Vector3.Left, Transform3D.Identity, null, 1, 0, null);
        pair.Particles[0].Velocity = Vector3.Right; pair.Particles[1].Velocity = Vector3.Left;
        pair.TickHistorical(1f / 30, null, true);
        Check(pair.Particles[0].Position.DistanceTo(pair.Particles[1].Position) >= .399f &&
            pair.Particles[0].Velocity.X < 0 && pair.Particles[1].Velocity.X > 0,
            "Particle pair contacts separate overlap and exchange equal-and-opposite momentum");
    }
}
