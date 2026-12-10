using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class ParticleVfxRegressionTest : Node
{
    private int _checks, _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool ok, string message)
    {
        _checks++;
        if (!ok) _failures++;
        GD.Print(ok ? "PASS " : "FAIL ", message);
    }

    private async void Run()
    {
        try
        {
            foreach (bool canvas in new[] { false, true })
            {
                var view = new SubViewport { Size = new Vector2I(96, 96), OwnWorld3D = true, World2D = new World2D() };
                AddChild(view);
                using var data = new ActorData { id = "vfx_regression", type_id = canvas ? "particles_2d" : "particles_3d" };
                ActorRuntime owner = canvas ? new ActorUIRuntime { actor = data } : new ActorRuntime { actor = data };
                view.AddChild(owner);
                Node parent = owner is ActorUIRuntime ui ? ui.anchor : owner;
                var stack = new ParticleEmitterStack(owner);
                using var row = ParticleEmitterStack.NewEmitter(canvas, "Editable emitter");
                row["amount"] = 100;
                row["lifetime"] = 2.0;
                row["rate"] = 15.0;
                row["seed"] = 42;
                row["shape"] = 3;
                row["box_extents"] = new Vector3(1, 2, 3);
                row["velocity"] = 10.0;
                row["speed_randomness"] = .5;
                row["size_randomness"] = .25;
                row["lifetime_randomness"] = .3;
                row["emission_randomness"] = .4;
                row["gravity"] = Vector3.Zero;
                row["force"] = Vector3.Zero;
                row["physical_force"] = Vector3.Right * 8;
                row["mass"] = 2.0;
                row["angle_min"] = -20.0;
                row["angle_max"] = 40.0;
                row["spin_min"] = -60.0;
                row["spin_max"] = 90.0;
                row["radial_accel"] = -2.0;
                row["tangential_accel"] = 3.0;
                using var rows = new Settings { ["test"] = row };
                using var arrangement = new Settings { ["rows"] = rows, ["order"] = new[] { "test" } };
                using var values = new Settings { [ParticleEmitterStack.Property] = arrangement };
                stack.Update(values, .25);
                Node node = parent.GetChildren().Single(n => n.HasMeta("kiwi_particle_emitter_id"));
                var material = (ParticleProcessMaterial)node.Get("process_material").AsGodotObject();
                bool Equal(float a, float b) => Math.Abs(a - b) < .001;
                Check(Equal(node.Get("amount_ratio").AsSingle(), .3f) && node.Get("seed").AsUInt32() == 42 &&
                    Equal(node.Get("randomness").AsSingle(), .4f), $"{canvas}: independent rate, seed, timing variation");
                Check(material.EmissionBoxExtents.IsEqualApprox(new Vector3(1, 2, canvas ? 0 : 3)) &&
                    Equal(material.InitialVelocityMin, 5) && Equal(material.InitialVelocityMax, 10) &&
                    Equal(material.ScaleMin / material.ScaleMax, .75f) && Equal(material.LifetimeRandomness, .3f),
                    $"{canvas}: editable shape and per-particle variations");
                Check(material.Gravity.IsEqualApprox(Vector3.Right * 4) && Equal(material.AngleMin, -20) &&
                    Equal(material.AngleMax, 40) && Equal(material.AngularVelocityMin, -60) &&
                    Equal(material.AngularVelocityMax, 90) && Equal(material.RadialAccelMin, -2) &&
                    Equal(material.TangentialAccelMax, 3), $"{canvas}: force/mass, rotation and radial/tangential forces");
                row["shape"] = canvas ? 4 : 8;
                row["line_length"] = 6.0;
                stack.Update(values, .25);
                Check(material.EmissionBoxExtents.IsEqualApprox(Vector3.Right * 3),
                    $"{canvas}: line emission shape");
                if (!canvas)
                {
                    row["shape"] = 7;
                    row["ring_axis"] = Vector3.Up;
                    row["ring_height"] = 5.0;
                    stack.Update(values, .25);
                    Check(material.EmissionShape == ParticleProcessMaterial.EmissionShapeEnum.Ring &&
                        material.EmissionRingAxis.IsEqualApprox(Vector3.Up) && Equal(material.EmissionRingHeight, 5),
                        "Cylinder shape uses native ring volume with authored axis and height");
                }
                row["velocity"] = double.NaN;
                row["gravity"] = new Vector3(float.NaN, 0, 0);
                row["direction"] = new Vector3(float.NaN, 0, 0);
                row["size"] = double.PositiveInfinity;
                row["mass"] = 0.0;
                row["lifetime"] = double.NaN;
                row["color"] = new Color(float.NaN, 1, 1, 1);
                stack.Update(values, .25);
                Check(material.Gravity.IsFinite() && material.Direction.IsFinite() &&
                    float.IsFinite(material.InitialVelocityMax) && float.IsFinite(material.ScaleMax) &&
                    double.IsFinite(node.Get("lifetime").AsDouble()) && float.IsFinite(material.Color.R),
                    $"{canvas}: malformed imported or keyframed numeric settings remain finite");
                row["burst"] = true;
                row["lifetime"] = .2;
                row["rate"] = 0.0;
                stack.Update(values, .25);
                Check(Equal(node.Get("amount_ratio").AsSingle(), 1), $"{canvas}: burst count is independent of continuous rate");
                stack.Seek(4, false);
                Check(!node.Get("visible").AsBool(), $"{canvas}: expired one-shot remains hidden on far seek");
                stack.Seek(.1, false, true);
                Check(node.Get("visible").AsBool(), $"{canvas}: rewinding reactivates burst");
                // All built-ins use the same editable stack; recipe indices remain stable.
                for (int index = 0; index < ParticleEffectRecipes.Titles.Length; index++)
                {
                    var recipe = ParticleEffectRecipes.Create(index, canvas);
                    Check(recipe.Length > 0 && recipe.Length <= ParticleEmitterStack.MaximumEmitters &&
                        recipe.All(r => r.ContainsKey("lifetime") && r.ContainsKey("amount") && r.ContainsKey("title")),
                        $"{canvas}: recipe {ParticleEffectRecipes.Titles[index]} has editable layers");
                    foreach (var item in recipe) item.Dispose();
                }
                stack.Hide();
                view.QueueFree();
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
        }
        catch (Exception error) { _failures++; GD.PushError(error.ToString()); }
        GD.Print($"PARTICLE_VFX_REGRESSION checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }
}
