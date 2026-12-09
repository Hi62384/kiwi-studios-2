using Godot;
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class ModelSourceRegressionTest : Node
{
    [Export] public bool ShaderTime { get; set; }
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async void Run()
    {
        string path = $"user://model_source_{ActorData.new_id()}.res";
        try
        {
            using var model = new KiwiModelSession();
            var item = model.add("Box");
            using var registry = new ActorRegistry();
            BasicActors.register_all(registry);
            if (ShaderTime) await Shader(model, item, registry, path);
            else Defaults(model, item, registry, path);
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            string suite = ShaderTime ? "MODEL SOURCE SHADER TIME" : "MODEL SOURCE DEFAULTS";
            GD.Print($"{suite}: {_checks} checks, {_failures} failures");
            GetTree().Quit(_failures);
        }
    }

    private static Settings Support(Settings values) =>
        values["structure_connections"].AsGodotDictionary()["support"].AsGodotDictionary();

    private void Defaults(KiwiModelSession model, KiwiModelComponent item, ActorRegistry registry, string path)
    {
        item.transform = new Transform3D(Basis.Identity, new Vector3(1, 2, 3));
        item.structural = new Settings
        {
            ["structure_connections"] = new Settings { ["support"] = KiwiStructure.connection(item.id, Vector3.Zero, Vector3.Right) },
            ["structure_enabled"] = true
        };
        if (ResourceSaver.Save(model.document, path) != Error.Ok)
            throw new InvalidOperationException("The original model did not save.");
        using var scene = model.document.actor_scene(registry, path);
        var first = scene.actors[0];
        first.values["model_component_instance_id"] = "one";
        first.id = "first_instance";
        Support(first.values)["target"] = first.id;
        using var second = first.copy_actor();
        second.id = "second_instance";
        second.values["model_component_instance_id"] = "two";
        Support(second.values)["target"] = second.id;
        KiwiModelSourceLink.register_actor(first);
        KiwiModelSourceLink.register_actor(second);
        first.values["position"] = new Vector3(99, 2, 3);
        Support(first.values)["strength"] = .3;
        var original = KiwiModelSourceLink.load_resource(path);
        Check(original != null && original == KiwiModelSourceLink.load_resource(ProjectSettings.GlobalizePath(path)),
            "Equivalent model paths share an immutable source snapshot");

        item.transform = new Transform3D(Basis.Identity, new Vector3(4, 5, 6));
        Support(item.structural)["target_pivot"] = new Vector3(2, 0, 0);
        Support(item.structural)["strength"] = .7;
        if (ResourceSaver.Save(model.document, path) != Error.Ok)
            throw new InvalidOperationException("The updated source did not save.");
        KiwiModelSourceLink.invalidate(path);
        KiwiModelSourceLink.refresh(first, path);
        KiwiModelSourceLink.refresh(second, path);
        Check(first.values["position"].AsVector3() == new Vector3(99, 2, 3) && second.values["position"].AsVector3() == new Vector3(4, 5, 6),
            "Source pose updates preserve the local scene position override");
        var firstSupport = Support(first.values);
        var secondSupport = Support(second.values);
        Check(Mathf.IsEqualApprox(firstSupport["strength"].AsDouble(), .3) && Mathf.IsEqualApprox(secondSupport["strength"].AsDouble(), .7),
            "Source structural defaults preserve a local joint override");
        Check(firstSupport["target"].AsString() == first.id && secondSupport["target"].AsString() == second.id,
            "Independent model instances keep their own remapped structural targets");
        Check(firstSupport["target_pivot"].AsVector3() == new Vector3(2, 0, 0), "Unmodified pivots update within an overridden joint");
        Check(KiwiModelSourceLink.load_resource(path) != original, "Saved-source invalidation replaces the cached model");
    }

    private static string Clock(ShaderMaterial material) => material.GetMeta("kiwi_time_uniform", "").AsString();
    private static double Number(ShaderMaterial material, string key) => material.GetShaderParameter(key).AsDouble();
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Variant Material, Variant Binding) ReleasePreview(ShaderMaterial source)
    {
        using var transient = (ShaderMaterial)KiwiEnvironmentAssets.timeline_material(source)!;
        using var value = Variant.From(transient);
        using var binding = transient.GetMeta("kiwi_timeline_link");
        return (EngineVariantDispatch.Weak(value), EngineVariantDispatch.Weak(binding));
    }

    private async Task Shader(KiwiModelSession model, KiwiModelComponent item, ActorRegistry registry, string path)
    {
        var source = new Shader
        {
            Code = "shader_type spatial; uniform float strength=0.7; void vertex(){VERTEX.y+=sin(TIME)*strength*.1;} void fragment(){ALBEDO=vec3(.4,.7,.2);}"
        };
        var authoring = new ShaderMaterial { Shader = source };
        authoring.SetShaderParameter("strength", .42);
        item.surface_materials.Clear();
        item.surface_materials.Add(authoring);
        var definition = registry.get_definition("basic_mesh") ?? throw new InvalidOperationException("Missing actor definition.");
        using var actor = definition.create_actor();
        actor.set_value("mesh_path", model.document);
        var runtime = definition.create_runtime(actor) ?? throw new InvalidOperationException("Missing runtime actor.");
        AddChild(runtime);
        using var clip = ActorClip.create(actor);
        try
        {
            runtime.evaluate_clip(clip, 0);
            var material = runtime.FindChildren("*", "MeshInstance3D", owned: false).OfType<MeshInstance3D>()
                .Where(mesh => mesh.Mesh?.GetSurfaceCount() > 0).Select(mesh => mesh.GetActiveMaterial(0)).OfType<ShaderMaterial>().LastOrDefault();
            Check(material != null && Clock(material).Length > 0 && !material.Shader.Code.Contains("TIME", StringComparison.Ordinal),
                "Native model shader receives controlled timeline time");
            if (material == null) return;
            runtime.set_timeline_time(1.25);
            Check(Mathf.IsEqualApprox(Number(material, Clock(material)), 1.25), "The runtime applies evaluated timeline time to its shader uniforms");
            Check(source.Code.Contains("TIME", StringComparison.Ordinal) && Mathf.IsEqualApprox(Number(authoring, "strength"), .42)
                && Mathf.IsEqualApprox(Number(material, "strength"), .42), "Runtime material preserves author code and parameter values");
            authoring.SetShaderParameter("strength", .81);
            runtime.set_timeline_time(1.25);
            Check(Mathf.IsEqualApprox(Number(material, "strength"), .81), "Parameters synchronize even without an emitted resource-change signal");
            source.Code = "shader_type spatial; uniform float strength=0.7; void fragment(){ALBEDO=vec3(strength,.2,.1);}";
            runtime.set_timeline_time(2);
            Check(Clock(material).Length == 0 && material.Shader.Code == source.Code, "Removing TIME clears the runtime clock uniform");
            source.Code = "shader_type spatial; uniform float strength=0.7; void fragment(){ALBEDO=vec3(abs(sin(TIME)),strength,.1);}";
            Check(Clock(material).Length > 0 && Mathf.IsEqualApprox(Number(material, Clock(material)), 2),
                "Adding TIME keeps the evaluated time at a paused playhead");
            var saved = ResourceSaver.Save(material, path);
            var reopened = ResourceLoader.Load<ShaderMaterial>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && reopened?.Shader != null, "Runtime shader metadata remains serializable");
            using var copy = (ShaderMaterial)material.Duplicate(false);
            using var prepared = KiwiEnvironmentAssets.timeline_material(copy) as ShaderMaterial;
            Check(prepared != null && prepared != copy && prepared.GetMeta("kiwi_timeline_link").As<TimelineMaterialBinding>().active_for(prepared),
                "Duplicated materials receive independent runtime bindings");
            var released = ReleasePreview(authoring);
            using var weakMaterial = released.Material;
            using var weakBinding = released.Binding;
            // Native Variants and the managed binding may release in different
            // finalizer passes. Keep the source live to catch a signal cycle.
            bool materialReleased = false;
            bool bindingReleased = false;
            for (int attempt = 0; attempt < 3 && !bindingReleased; attempt++)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                using var remainingMaterial = weakMaterial.As<WeakRef>().GetRef();
                using var remainingBinding = weakBinding.As<WeakRef>().GetRef();
                materialReleased = remainingMaterial.VariantType == Variant.Type.Nil;
                bindingReleased = remainingBinding.VariantType == Variant.Type.Nil;
            }
            Check(materialReleased && bindingReleased,
                $"Releasing a runtime material releases its binding without a signal cycle (material released={materialReleased}, binding released={bindingReleased})");
            GC.KeepAlive(authoring);
            using var independent = new ShaderMaterial { Shader = source };
            independent.SetShaderParameter("strength", .2);
            using var second = (ShaderMaterial)KiwiEnvironmentAssets.timeline_material(independent)!;
            string clock = Clock(second);
            second.SetShaderParameter(clock, 7.0);
            Check(second.Shader == material.Shader && second != material, "Equal source code shares compiled shaders across independent materials");
            Check(Mathf.IsEqualApprox(Number(second, "strength"), .2) && Mathf.IsEqualApprox(Number(material, "strength"), .81)
                && Mathf.IsEqualApprox(Number(second, clock), 7) && Mathf.IsEqualApprox(Number(material, clock), 2),
                "Shared compilation keeps independent uniforms and timeline clocks");
        }
        finally
        {
            runtime.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }
}
