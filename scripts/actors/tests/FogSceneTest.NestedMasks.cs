using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class FogSceneTest
{
    private void NestedMasks()
    {
        using var ops = new FogFieldOperations();
        using var main = FogField.definition().create_object();
        using var outer = FogField.definition().create_object();
        using var inner = FogField.definition().create_object();
        using var deepest = FogField.definition().create_object();
        foreach (var field in new[] { main, outer, inner, deepest })
            field.set_value("resolution", 0);
        outer.set_value("value", .5);
        inner.set_value("value", .4);
        deepest.set_value("value", .25);
        inner.set_value("mask", ActorObjectReference.from_object(deepest));
        outer.set_value("mask", ActorObjectReference.from_object(inner));
        main.set_value("mask", ActorObjectReference.from_object(outer));
        var center = Vector3.One * .5f;
        using var prepared = ops.prepare_cpu(main.values, 0);
        using var mask = prepared["mask"].AsGodotDictionary();
        double amount = ops.sample_prepared(mask, center, center);
        Check(prepared["error"].AsString().Length == 0 && Math.Abs(amount - .05) < .00001,
            "Three local mask levels multiply into the same CPU/GPU field");
        var actualOuter = ActorAnimation.resolve_reference(main.get_value("mask").As<ActorObjectReference>())!;
        var actualInner = ActorAnimation.resolve_reference(actualOuter.get_value("mask").As<ActorObjectReference>())!;
        var actualDeep = ActorAnimation.resolve_reference(actualInner.get_value("mask").As<ActorObjectReference>())!;
        var first = ops.texture(actualOuter.values, true);
        Check(first != null && ops.texture(actualOuter.values, true) == first, "Nested masks reuse their generated texture");
        actualDeep.set_value("value", .5);
        var changed = ops.texture(actualOuter.values, true);
        using var updated = ops.prepare_cpu(main.values, 0);
        using var changedMask = updated["mask"].AsGodotDictionary();
        Check(changed != null && changed != first && Math.Abs(ops.sample_prepared(changedMask, center, center) - .1) < .00001,
            "Editing a nested mask invalidates its parent texture and CPU evaluation");
        using var extra = FogField.definition().create_object();
        actualDeep.set_value("mask", ActorObjectReference.from_object(extra));
        using var excessive = ops.prepare_cpu(main.values, 0);
        Check(excessive["error"].AsString().Length > 0, "Excessive nested mask depth is reported instead of silently ignored");
    }
}
