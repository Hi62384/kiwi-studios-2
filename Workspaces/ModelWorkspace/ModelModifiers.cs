using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;

public partial class ModelModifiers : RefCounted
{
    private const int BooleanBudget = 16;
    private readonly ModelMeshOperations _mesh=new();
    private readonly ModelGeometryOperations _geometry=new();
    private static Variant Value(Settings values,string key,Variant fallback)=>values.TryGetValue(key,out var value)?value:fallback;
    private static Resource Empty()=>new KiwiModelMesh();
    private static float DeformationExtent(Aabb bounds, int axis)
    {
        float extent = bounds.Size[axis];
        return float.IsFinite(extent) && extent > 0 ? Math.Max(extent, 1e-30f) : 0;
    }
    internal readonly record struct DeformationStage(string Kind, int Axis, float Amount, Aabb Bounds);
    internal sealed class DeformationFixedBounds
    {
        internal readonly DeformationStage[] Stages;
        internal readonly Aabb[] OtherBounds;
        internal readonly HashSet<int> Indices;
        internal DeformationFixedBounds(DeformationStage[] stages, Aabb[] bounds, HashSet<int> indices)
        { Stages = stages; OtherBounds = bounds; Indices = indices; }
    }

    internal static DeformationFixedBounds? PrepareFixedBounds(Vector3[] source, DeformationStage[] stages, int[] indices)
    {
        var selected = new HashSet<int>(indices);
        if (selected.Count == 0 || selected.Count != indices.Length || selected.Count >= source.Length ||
            selected.Any(index => (uint)index >= (uint)source.Length)) return null;
        var points = (Vector3[])source.Clone();
        var bounds = new Aabb[stages.Length];
        for (int stage = 0; stage < stages.Length; stage++)
        {
            bool first = true; Aabb other = default;
            for (int index = 0; index < points.Length; index++)
                if (!selected.Contains(index))
                { other = first ? new Aabb(points[index], Vector3.Zero) : other.Expand(points[index]); first = false; }
            if (first) return null;
            bounds[stage] = other;
            if (stage + 1 < stages.Length)
                for (int index = 0; index < points.Length; index++)
                    points[index] = DeformPosition(stages[stage].Kind, points[index], stages[stage].Axis,
                        stages[stage].Amount, stages[stage].Bounds);
        }
        return new DeformationFixedBounds(stages, bounds, selected);
    }

    internal static bool TrySolveFixedBounds(Vector3[] source, int[] indices, Vector3[] targets,
        DeformationFixedBounds baseline, out Vector3[] solved)
    {
        solved = (Vector3[])source.Clone();
        if (indices.Length != targets.Length || indices.Length != baseline.Indices.Count) return false;
        var selected = new HashSet<int>();
        for (int i = 0; i < indices.Length; i++)
        {
            if (!baseline.Indices.Contains(indices[i]) || !selected.Add(indices[i]) ||
                !targets[i].IsFinite() || !TryInvertDeformation(targets[i], baseline.Stages, out var point)) return false;
            solved[indices[i]] = point;
        }
        var current = new Vector3[indices.Length];
        for (int i = 0; i < indices.Length; i++) current[i] = solved[indices[i]];
        for (int stage = 0; stage < baseline.Stages.Length; stage++)
        {
            Aabb bounds = baseline.OtherBounds[stage];
            foreach (var point in current) bounds = bounds.Expand(point);
            var original = baseline.Stages[stage];
            if (bounds.Position != original.Bounds.Position || bounds.Size != original.Bounds.Size) return false;
            for (int index = 0; index < current.Length; index++)
                current[index] = DeformPosition(original.Kind, current[index], original.Axis, original.Amount, original.Bounds);
        }
        for (int i = 0; i < current.Length; i++)
        {
            Vector3 difference = current[i] - targets[i];
            Vector3 magnitude = current[i].Abs().Max(targets[i].Abs());
            float tolerance = Math.Max(1e-20f, magnitude[(int)magnitude.MaxAxisIndex()] * 5e-7f);
            if (!difference.IsFinite() || Math.Abs(difference.X) > tolerance || Math.Abs(difference.Y) > tolerance || Math.Abs(difference.Z) > tolerance) return false;
        }
        return true;
    }

    // Record the same input bounds used by each live deformation. Inverting
    // the stack in reverse order maps a displayed point back to its editable
    // source without discarding the modifier or its parameters.
    internal static bool TryDeformationStages(Vector3[] source, Godot.Collections.Array<Settings> modifiers,
        out Vector3[] displayed, out DeformationStage[] stages)
    {
        displayed = new Vector3[source.Length];
        var result = new List<DeformationStage>();
        bool success = TryDeformationStagesInto(source, modifiers, displayed, result);
        stages = success ? result.ToArray() : Array.Empty<DeformationStage>();
        return success;
    }

    private static bool TryDeformationStagesInto(Vector3[] source, Godot.Collections.Array<Settings> modifiers,
        Vector3[] displayed, List<DeformationStage> result)
    {
        Array.Copy(source, displayed, source.Length);
        result.Clear();
        foreach (var modifier in modifiers)
        {
            if (!modifier.GetValueOrDefault("enabled", true).AsBool()) continue;
            string kind = modifier.GetValueOrDefault("type", "").AsString();
            if (kind is not ("Twist" or "Taper") || displayed.Length == 0) return false;
            int axis = Math.Clamp(modifier.GetValueOrDefault("axis", 0).AsInt32(), 0, 2);
            float amount = modifier.GetValueOrDefault("amount", 1.0).AsSingle();
            if (!float.IsFinite(amount) || !displayed[0].IsFinite()) return false;
            var bounds = new Aabb(displayed[0], Vector3.Zero);
            foreach (var point in displayed)
            {
                if (!point.IsFinite()) return false;
                bounds = bounds.Expand(point);
            }
            result.Add(new DeformationStage(kind, axis, amount, bounds));
            for (int index = 0; index < displayed.Length; index++)
            {
                displayed[index] = DeformPosition(kind, displayed[index], axis, amount, bounds);
                if (!displayed[index].IsFinite()) return false;
            }
        }
        return result.Count > 0;
    }

    internal static bool TryInvertDeformation(Vector3 displayed, IReadOnlyList<DeformationStage> stages, out Vector3 source)
    {
        source = displayed;
        for (int index = stages.Count - 1; index >= 0; index--)
        {
            var stage = stages[index];
            float extent = DeformationExtent(stage.Bounds, stage.Axis);
            if (extent == 0) continue;
            float t = (source[stage.Axis] - stage.Bounds.Position[stage.Axis]) / extent;
            if (stage.Kind == "Twist")
            {
                Vector3 direction = Vector3.Zero; direction[stage.Axis] = 1;
                source = new Basis(direction, -Mathf.DegToRad(stage.Amount) * t) * source;
            }
            else if (stage.Kind == "Taper")
            {
                float scale = Mathf.Max(.02f, 1 + stage.Amount * t);
                for (int component = 0; component < 3; component++)
                    if (component != stage.Axis) source[component] /= scale;
            }
            else return false;
            if (!source.IsFinite()) return false;
        }
        return source.IsFinite();
    }

    // The bounds of a live modifier are themselves affected by edits. Solve
    // against successively updated bounds rather than using a stale inverse;
    // callers can reject a gesture if it cannot be represented accurately.
    internal static bool TrySolveDeformedTargets(Vector3[] source, Godot.Collections.Array<Settings> modifiers,
        int[] indices, Vector3[] targets, out Vector3[] solved,
        Vector3[]? initialDisplayed = null, IReadOnlyList<DeformationStage>? initialStages = null)
    {
        solved = (Vector3[])source.Clone();
        if (indices.Length != targets.Length || indices.Length == 0) return false;
        var seen = new HashSet<int>();
        for (int i = 0; i < indices.Length; i++)
            if ((uint)indices[i] >= (uint)source.Length || !seen.Add(indices[i]) || !targets[i].IsFinite()) return false;
        var displayed = new Vector3[source.Length];
        var stages = new List<DeformationStage>();
        if (initialDisplayed != null && initialDisplayed.Length == source.Length && initialStages != null && initialStages.Count > 0)
        {
            Array.Copy(initialDisplayed, displayed, source.Length);
            stages.AddRange(initialStages);
        }
        else if (!TryDeformationStagesInto(solved, modifiers, displayed, stages)) return false;
        double scale = 0;
        foreach (var point in displayed)
            scale = Math.Max(scale, Math.Max(Math.Abs((double)point.X), Math.Max(Math.Abs((double)point.Y), Math.Abs((double)point.Z))));
        foreach (var point in targets)
            scale = Math.Max(scale, Math.Max(Math.Abs((double)point.X), Math.Max(Math.Abs((double)point.Y), Math.Abs((double)point.Z))));
        double tolerance = Math.Max(1e-20, scale * 5e-7);
        // Try the fast fixed-point solve first. Stronger cross-axis stacks
        // can oscillate as their bounds change, so retry from the original
        // mesh with damping instead of accepting an inaccurate result.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0)
            {
                Array.Copy(source, solved, source.Length);
                if (!TryDeformationStagesInto(solved, modifiers, displayed, stages)) return false;
            }
            int limit = attempt == 0 ? 12 : 48;
            for (int iteration = 0; iteration <= limit; iteration++)
            {
                bool converged = true;
                for (int i = 0; i < indices.Length; i++)
                {
                    Vector3 difference = displayed[indices[i]] - targets[i];
                    if (Math.Max(Math.Abs((double)difference.X), Math.Max(Math.Abs((double)difference.Y), Math.Abs((double)difference.Z))) > tolerance)
                    { converged = false; break; }
                }
                if (converged) return true;
                if (iteration == limit) break;
                for (int i = 0; i < indices.Length; i++)
                {
                    if (!TryInvertDeformation(targets[i], stages, out var point)) return false;
                    solved[indices[i]] = attempt == 0 ? point : solved[indices[i]].Lerp(point, .5f);
                }
                if (!TryDeformationStagesInto(solved, modifiers, displayed, stages)) return false;
            }
        }
        return false;
    }
    internal static Vector3 DeformPosition(string kind, Vector3 position, int axis, float amount, Aabb bounds)
    {
        float extent = DeformationExtent(bounds, axis);
        if (extent == 0) return position;
        float t = (position[axis] - bounds.Position[axis]) / extent;
        if (kind == "Twist")
        {
            Vector3 direction = Vector3.Zero; direction[axis] = 1;
            return new Basis(direction, Mathf.DegToRad(amount) * t) * position;
        }
        float scale = Mathf.Max(.02f, 1 + amount * t);
        for (int component = 0; component < 3; component++)
            if (component != axis) position[component] *= scale;
        return position;
    }

    internal static Vector3 DeformTangent(string kind, Vector3 position, Vector3 tangent, int axis, float amount, Aabb bounds)
    {
        float extent = DeformationExtent(bounds, axis);
        if (extent == 0) return tangent;
        float t = (position[axis] - bounds.Position[axis]) / extent;
        if (kind == "Twist")
        {
            Vector3 direction = Vector3.Zero; direction[axis] = 1;
            float slope = Mathf.DegToRad(amount) / extent;
            return new Basis(direction, Mathf.DegToRad(amount) * t) *
                (tangent + direction.Cross(position) * (slope * tangent[axis]));
        }
        float rawScale = 1 + amount * t, scale = Mathf.Max(.02f, rawScale);
        float slopeTaper = rawScale > .02f ? amount / extent : 0;
        Vector3 result = tangent;
        for (int component = 0; component < 3; component++)
            if (component != axis) result[component] = tangent[component] * scale + position[component] * slopeTaper * tangent[axis];
        return result;
    }

    internal static Vector3 DeformNormal(string kind,Vector3 position,Vector3 normal,int axis,float amount,Aabb bounds)
    {
        if(!position.IsFinite()||!normal.IsFinite()||normal.IsZeroApprox())return normal;
        float extent=DeformationExtent(bounds, axis);
        if (extent == 0) return normal;
        if(kind=="Twist")
        {
            Vector3 direction=Vector3.Zero;direction[axis]=1;
            float theta=Mathf.DegToRad(amount)*(position[axis]-bounds.Position[axis])/extent;
            float twistSlope=Mathf.DegToRad(amount)/extent;
            Vector3 twistShear=direction.Cross(position)*twistSlope;
            Vector3 adjusted=normal-direction*twistShear.Dot(normal);
            Vector3 transformed=new Basis(direction,theta)*adjusted;
            return transformed.IsFinite()&&!transformed.IsZeroApprox()?transformed.Normalized():normal.Normalized();
        }

        float t=(position[axis]-bounds.Position[axis])/extent;
        float rawScale=1+amount*t;
        float scale=Mathf.Max(.02f,rawScale);
        float taperSlope=rawScale>.02f?amount/extent:0;
        Vector3 shear=Vector3.Zero,scales=Vector3.One;
        for(int component=0;component<3;component++)
        {
            if(component==axis)continue;
            scales[component]=scale;
            shear[component]=taperSlope*position[component]/scale;
        }
        Vector3 axisVector=Vector3.Zero;axisVector[axis]=1;
        Vector3 adjustedNormal=normal-axisVector*shear.Dot(normal);
        for(int component=0;component<3;component++)adjustedNormal[component]/=scales[component];
        return adjustedNormal.IsFinite()&&!adjustedNormal.IsZeroApprox()?adjustedNormal.Normalized():normal.Normalized();
    }
    public Resource evaluate(Resource component)
        => EvaluateInDocument(component, null);

    internal Resource EvaluateInDocument(Resource component, Dictionary<string, Resource>? lookup, int count = int.MaxValue)
    {
        int remaining = BooleanBudget;
        return Evaluate(component, lookup, count, new HashSet<ulong>(), ref remaining);
    }

    private Resource Evaluate(Resource component, Dictionary<string, Resource>? lookup, int count, HashSet<ulong> parents,
        ref int remaining)
    {
        var source = component.Get("mesh").As<Resource>();
        var mesh = source == null ? Empty() : _mesh.copy_mesh(source);
        ulong identity = component.GetInstanceId();
        if (!parents.Add(identity))
        {
            mesh.SetMeta("boolean_error", "A model modifier depends on its own result.");
            return mesh;
        }
        try
        {
            var evaluated = EvaluateStack(component, lookup, count, parents, ref remaining, mesh);
            if (count == int.MaxValue && lookup != null && evaluated is KiwiModelMesh fit &&
                !fit.HasMeta("boolean_error") && ModelRetopologyFit.Active(component))
            {
                var reference = ModelRetopologyFit.FindReference(component, lookup);
                if (reference == null)
                    fit.SetMeta("boolean_error", "The live retopology reference is missing or no longer a supported reference surface. Choose a new reference or disable live fitting.");
                else if (remaining-- <= 0)
                    fit.SetMeta("boolean_error", "The model modifier dependency chain exceeds 16 operations.");
                else if (reference.Get("binding").As<KiwiRigBinding>() != null ||
                    ModelRetopologyFit.UnboundShapeSource(reference) != null)
                {
                    using var posed = ModelRetopologyFit.PosedReference(reference,lookup,out var world,out var error);
                    if (posed != null) error = ModelRetopologyFit.Apply(component,lookup,fit,reference,posed,world);
                    if (error.Length > 0) fit.SetMeta("boolean_error",error);
                }
                else
                {
                    using var target = Evaluate(reference, lookup, int.MaxValue, parents, ref remaining);
                    if (target.HasMeta("boolean_error")) fit.SetMeta("boolean_error", target.GetMeta("boolean_error"));
                    else if (target is KiwiModelMesh sourceMesh)
                    {
                        string fitError=ModelRetopologyFit.Apply(component,lookup,fit,reference,sourceMesh);
                        if(fitError.Length>0)fit.SetMeta("boolean_error",fitError);
                    }
                }
            }
            return evaluated;
        }
        finally { parents.Remove(identity); }
    }

    private Resource EvaluateStack(Resource component, Dictionary<string, Resource>? lookup, int count, HashSet<ulong> parents,
        ref int remaining, Resource mesh)
    {
        var modifiers = component.Get("modifiers").AsGodotArray<Settings>();
        Godot.Collections.Array<Material>? materialOverride = null;
        string? booleanError = null;
        int index = 0;
        for (; index < Math.Min(count, modifiers.Count); index++)
        {
            var settings = modifiers[index];
            if (!Value(settings, "enabled", true).AsBool())
                continue;
            if (mesh.Get("vertices").AsVector3Array().Length > 100000 || mesh.Get("faces").AsGodotArray().Count > 100000)
            {
                booleanError = "The modifier stack exceeds the interactive mesh limit before this operation. Reduce earlier modifier complexity or simplify the mesh.";
                break;
            }
            if (Value(settings, "type", "").AsString() != "Boolean")
            {
                var evaluated = apply(mesh, settings);
                if (evaluated.HasMeta("boolean_error"))
                    booleanError = evaluated.GetMeta("boolean_error").AsString();
                mesh.Dispose();
                mesh = evaluated;
                // Later modifiers must not operate on a fallback mesh as if
                // the failed operation had succeeded.
                if (booleanError != null) break;
                continue;
            }

            var cutter = FindCutter(component, settings, lookup);
            if (cutter == null || lookup == null)
            {
                booleanError = "Choose an unbound cutter mesh.";
                break;
            }
            if (remaining-- <= 0)
            {
                booleanError = "This Boolean chain exceeds 16 operations. Bake one of its intermediate meshes.";
                break;
            }
            using var operand = Evaluate(cutter, lookup, int.MaxValue, parents, ref remaining);
            if (operand.HasMeta("boolean_error"))
            {
                booleanError = $"{cutter.Get("title").AsString()}: {operand.GetMeta("boolean_error").AsString()}";
                break;
            }
            if (mesh.Get("faces").AsGodotArray().Count + operand.Get("faces").AsGodotArray().Count > 2500)
            {
                booleanError = "The live Boolean is limited to 2,500 input faces.";
                break;
            }
            Transform3D targetPose = ModelDocumentOperations.WorldTransform(lookup, component);
            if (!RigBindingGeometry.ValidTransform(targetPose))
            {
                booleanError = "The Boolean target has a collapsed transform.";
                break;
            }
            var relative = targetPose.AffineInverse() * ModelDocumentOperations.WorldTransform(lookup, cutter);
            var operation = (CsgShape3D.OperationEnum)Math.Clamp(Value(settings, "operation", 2).AsInt32(), 0, 2);
            string inputError=ModelBooleanOperation.InputError(mesh,operand,relative,_mesh);
            if(inputError.Length>0){booleanError=inputError;break;}
            var output = ModelBooleanOperation.BakeImmediately(mesh, operand, relative, operation,
                materialOverride ?? Materials(component, mesh), Materials(cutter, operand), _mesh);
            if (output == null || _mesh.validate(output, true).Length > 0)
            {
                output?.Dispose();
                booleanError = "The Boolean failed or returned an empty result. Source geometry is retained.";
                break;
            }
            mesh.Dispose();
            mesh = output;
            materialOverride = Materials(component, output);
        }
        if (materialOverride != null)
            mesh.SetMeta("boolean_materials", materialOverride);
        if (booleanError != null)
        {
            if (index < Math.Min(count, modifiers.Count))
                booleanError = $"Modifier {index + 1} ({Value(modifiers[index], "type", "Unknown").AsString()}): {booleanError}";
            if (Enumerable.Range(index + 1, Math.Max(0, Math.Min(count, modifiers.Count) - index - 1))
                .Any(next => Value(modifiers[next], "enabled", true).AsBool()))
                booleanError += " Later modifiers were not evaluated.";
            mesh.SetMeta("boolean_error", booleanError);
        }
        return mesh;
    }

    internal static Godot.Collections.Array<Material> Materials(Resource component, Resource mesh) =>
        mesh.HasMeta("boolean_materials")
            ? mesh.GetMeta("boolean_materials").AsGodotArray<Material>()
            : component.Get("surface_materials").AsGodotArray<Material>();

    internal static bool HasBoolean(Resource component) =>
        component.Get("modifiers").AsGodotArray<Settings>().Any(settings =>
            Value(settings, "type", "").AsString() == "Boolean" && Value(settings, "enabled", true).AsBool());

    private static bool IsCutter(Resource target, Resource candidate) => candidate != target
        && candidate.Get("mesh").As<Resource>() != null && candidate.Get("binding").As<Resource>() == null
        && candidate.Get("skin_mesh").As<Mesh>() == null;

    internal static bool CanCut(Resource target, Resource candidate, Dictionary<string, Resource> lookup)
    {
        if (!IsCutter(target, candidate)) return false;
        var parents = new HashSet<ulong> { target.GetInstanceId() };
        int remaining = BooleanBudget - 1;
        return Acyclic(candidate, lookup, parents, ref remaining);
    }

    private static bool Acyclic(Resource component, Dictionary<string, Resource> lookup, HashSet<ulong> parents,
        ref int remaining)
    {
        ulong identity = component.GetInstanceId();
        if (!parents.Add(identity)) return false;
        try
        {
            foreach (var settings in component.Get("modifiers").AsGodotArray<Settings>())
            {
                if (Value(settings, "type", "").AsString() != "Boolean" || !Value(settings, "enabled", true).AsBool())
                    continue;
                if (--remaining < 0) return false;
                if (lookup.TryGetValue(Value(settings, "cutter_id", "").AsString(), out var cutter)
                    && !Acyclic(cutter, lookup, parents, ref remaining)) return false;
            }
            return true;
        }
        finally { parents.Remove(identity); }
    }

    private static Resource? FindCutter(Resource component, Settings settings, Dictionary<string, Resource>? lookup) =>
        lookup != null && lookup.TryGetValue(Value(settings, "cutter_id", "").AsString(), out var candidate)
            && IsCutter(component, candidate) ? candidate : null;

    internal static long BooleanSignature(Resource component, Dictionary<string, Resource> lookup)
    {
        using var entries = new Godot.Collections.Array();
        int remaining = BooleanBudget;
        AppendDependencies(component, lookup, entries, new HashSet<ulong>(), ref remaining);
        return GD.Hash(entries);
    }

    private static void AppendDependencies(Resource component, Dictionary<string, Resource> lookup,
        Godot.Collections.Array entries, HashSet<ulong> visited, ref int remaining)
    {
        if (remaining <= 0 || !visited.Add(component.GetInstanceId())) return;
        foreach (var settings in component.Get("modifiers").AsGodotArray<Settings>())
        {
            if (Value(settings, "type", "").AsString() != "Boolean" || !Value(settings, "enabled", true).AsBool())
                continue;
            var cutter = FindCutter(component, settings, lookup);
            if (cutter?.Get("mesh").As<Resource>() is not Resource mesh)
                continue;
            using var entry = new Godot.Collections.Array
            {
                component.Get("id"), cutter.Get("id"), ModelDocumentOperations.WorldTransform(lookup, component),
                ModelDocumentOperations.WorldTransform(lookup, cutter),
                mesh.Get("vertices"), mesh.Get("faces"), mesh.Get("materials"), mesh.Get("uv"), mesh.Get("smooth"), mesh.Get("hard_edges"), mesh.Get("corner_normals"), mesh.Get("corner_colors"),
                cutter.Get("modifiers"), cutter.Get("surface_materials")
            };
            entries.Add(entry);
            if (--remaining <= 0) break;
            AppendDependencies(cutter, lookup, entries, visited, ref remaining);
        }
        if (remaining <= 0 || !ModelRetopologyFit.Active(component) ||
            ModelRetopologyFit.FindReference(component, lookup) is not { } reference ||
            reference.Get("mesh").As<Resource>() is not { } referenceMesh) return;
        using var fitSettings = component.Get("parameters").AsGodotDictionary();
        using var fit = new Godot.Collections.Array
        {
            component.Get("id"), reference.Get("id"), ModelDocumentOperations.WorldTransform(lookup, component),
            ModelDocumentOperations.WorldTransform(lookup, reference), referenceMesh.Get("vertices"),
            referenceMesh.Get("faces"), referenceMesh.Get("uv"), referenceMesh.Get("materials"),
            referenceMesh.Get("smooth"), referenceMesh.Get("hard_edges"), referenceMesh.Get("corner_normals"), referenceMesh.Get("corner_colors"), reference.Get("modifiers"),
            reference.Get("geometry_source"), reference.Get("geometry_source_hash"), reference.Get("parameters"),
            Value(fitSettings, ModelRetopologyFit.Distance, .25f), Value(fitSettings, ModelRetopologyFit.Offset, 0f),
            Value(fitSettings, ModelRetopologyFit.Strength, 1f), Value(fitSettings, ModelRetopologyFit.Direction, 0),
            Value(fitSettings, ModelRetopologyFit.Angle, 90f)
        };
        entries.Add(fit);
        --remaining;
        if (ModelRetopologyFit.NativeReferenceRig(reference, lookup) is { } rig &&
            reference.Get("binding").As<KiwiRigBinding>() is { } binding)
        {
            using var posed = new Godot.Collections.Array
            {
                binding.signature(), binding.revision, rig.Get("bones"),
                ModelDocumentOperations.WorldTransform(lookup,rig), reference.Get("parameters")
            };
            entries.Add(posed);
        }
        else AppendDependencies(reference, lookup, entries, visited, ref remaining);
    }
    public Resource apply(Resource mesh,Settings settings)
    {
        var result=_mesh.copy_mesh(mesh);int axis=Math.Clamp(Value(settings,"axis",0).AsInt32(),0,2);float amount=(float)Value(settings,"amount",1.0).AsDouble();string kind=Value(settings,"type","").AsString();
        // A corrupt or externally edited resource must not propagate NaNs or
        // infinities through a live modifier stack into the editable mesh.
        if(!float.IsFinite(amount))
        {
            result.SetMeta("boolean_error", "The modifier amount is not finite. Set a valid value; the input was retained.");
            return result;
        }
        switch(kind)
        {
            case "Mirror":
            {
                Vector3 normal = Vector3.Zero;
                normal[axis] = 1;
                if (Value(settings, "axis", 0).AsInt32() == 3)
                {
                    var custom = Value(settings, "plane_normal", Vector3.Right).AsVector3();
                    normal = custom.IsFinite() && custom.LengthSquared() > 1e-8f ? custom.Normalized() : Vector3.Right;
                }
                float offset = Value(settings, "plane_offset", 0.0).AsSingle();
                if (!float.IsFinite(offset)) offset = 0;
                Resource half = mesh;
                HashSet<Vector3>? cutSeam = null;
                if (Value(settings, "bisect", true).AsBool())
                {
                    float side = normal.Dot(_mesh.bounds(mesh).GetCenter()) >= offset ? -1 : 1;
                    using var cut = _geometry.clip_plane(mesh, normal * side, offset * side);
                    if (cut.HasMeta("clip_plane_cap_complete") && !cut.GetMeta("clip_plane_cap_complete").AsBool())
                    {
                        string reason = cut.HasMeta("clip_plane_cap_error")
                            ? cut.GetMeta("clip_plane_cap_error").AsString() : "A cut boundary could not be capped.";
                        result.SetMeta("boolean_error", "Mirror could not cap the cut: " + reason);
                        return result;
                    }
                    var cap = cut.GetMeta("clip_plane_faces", Array.Empty<int>()).AsInt32Array();
                    var cutPoints = cut.Get("vertices").AsVector3Array();
                    cutSeam = new HashSet<Vector3>();
                    foreach (int index in cut.GetMeta("clip_plane_vertices", Array.Empty<int>()).AsInt32Array())
                        if ((uint)index < (uint)cutPoints.Length) cutSeam.Add(cutPoints[index]);
                    half = _geometry.remove_faces(cut, cap);
                }
                result.Dispose();
                using var mirrored = _mesh.copy_mesh(half);
                var reflection = new Basis(Vector3.Right - 2 * normal.X * normal,
                    Vector3.Up - 2 * normal.Y * normal, Vector3.Back - 2 * normal.Z * normal);
                _mesh.append_mesh(mirrored, half, new Transform3D(reflection, 2 * offset * normal), 0);
                var mirrorBounds = _mesh.bounds(mesh);
                double mirrorExtent = Math.Max((double)mirrorBounds.Size.X, Math.Max((double)mirrorBounds.Size.Y, mirrorBounds.Size.Z));
                double weldDistance = mirrorExtent > 0 && double.IsFinite(mirrorExtent) ? Math.Min(.0001, mirrorExtent * 1e-6) : .0001;
                // Only weld at the mirror plane. Welding the entire result
                // also merges unrelated close vertices in the original mesh.
                var halfPoints = half.Get("vertices").AsVector3Array();
                var originalSeam = Enumerable.Range(0, halfPoints.Length).Where(index =>
                {
                    var point = halfPoints[index];
                    if (cutSeam != null) return cutSeam.Contains(point);
                    double planeDistance = (double)normal.X * point.X + (double)normal.Y * point.Y + (double)normal.Z * point.Z - offset;
                    return double.IsFinite(planeDistance) && Math.Abs(planeDistance) <= weldDistance * 2;
                }).ToArray();
                var seam = originalSeam.Concat(originalSeam.Select(index => index + halfPoints.Length)).ToArray();
                result = _geometry.WeldSelected(mirrored, weldDistance, seam);
                if (half != mesh) half.Dispose();
                break;
            }
            case "Linear array":case "Radial array":
            {
                int count=Math.Clamp(Value(settings,"count",3).AsInt32(),1,64);Vector3 direction=Vector3.Zero;direction[axis]=1;
                int vertices=mesh.Get("vertices").AsVector3Array().Length;
                // A partial array looks like a valid result and could be baked
                // accidentally. Keep the complete input and report the budget
                // limit instead of silently dropping the remaining instances.
                if((long)vertices*count>150000)
                {
                    result.SetMeta("boolean_error", "Array exceeds the 150,000 vertex limit. Reduce the count or simplify the source mesh.");
                    break;
                }
                using var sourceFaces=mesh.Get("faces").AsGodotArray();
                long outputFaces=(long)sourceFaces.Count*count;
                long sourceCorners=0;
                foreach(var face in sourceFaces)
                {
                    if(outputFaces>400000)break;
                    sourceCorners+=face.AsInt32Array().Length;
                    if(sourceCorners*count>1600000)break;
                }
                if(outputFaces>400000 || sourceCorners*count>1600000)
                {
                    result.SetMeta("boolean_error", "Array exceeds the face or corner budget. Reduce the count or simplify the source mesh.");
                    break;
                }
                // Append into one in-memory topology and build once. Repeated
                // append_mesh calls copied every previous instance on each
                // iteration, making larger arrays quadratic in memory traffic.
                var sourceTopology=new ModelGeometryOperations.Topology(new ModelMeshOperations.Snapshot(mesh));
                var assembled=new ModelGeometryOperations.Topology { Smooth=mesh.Get("smooth").AsBool() };
                double sweep=Math.Clamp(Value(settings,"sweep_degrees",360.0).AsDouble(),-360,360);
                double phase=Value(settings,"phase_degrees",0.0).AsDouble();
                if(!double.IsFinite(sweep))sweep=360;
                if(!double.IsFinite(phase))phase=0;
                bool includeEnd=Value(settings,"include_end",false).AsBool();
                bool rotateCopies=Value(settings,"rotate_copies",true).AsBool();
                Vector3 center=Value(settings,"center",Vector3.Zero).AsVector3();
                if(!center.IsFinite())center=Vector3.Zero;
                Vector3 linearStep=direction*amount;
                if(kind=="Linear array" && Value(settings,"custom_step_enabled",false).AsBool())
                {
                    Vector3 custom=Value(settings,"custom_step",linearStep).AsVector3();
                    if(custom.IsFinite())linearStep=custom;
                }
                for(int i=0;i<count;i++)
                {
                    var transform=new Transform3D(Basis.Identity,linearStep*i);
                    if(kind=="Radial array")
                    {
                        double divisor=includeEnd && count>1 ? count-1 : count;
                        float angle=(float)Mathf.DegToRad(phase+sweep*i/divisor);
                        var basis=new Basis(direction,angle);Vector3 offset=axis!=0?Vector3.Right:Vector3.Forward;
                        // The source geometry is expressed in local space.
                        // Rotate the position around the chosen center while
                        // optionally keeping the copy's original orientation.
                        Vector3 destination=center+basis*(offset*amount-center);
                        transform=new Transform3D(rotateCopies?basis:Basis.Identity,destination);
                    }
                    assembled.Append(sourceTopology,transform);
                }
                result.Dispose(); result=assembled.Build();
                break;
            }
            case "Subdivision":
                for (int i = 0, count = Math.Clamp(Value(settings, "count", 1).AsInt32(), 1, 3); i < count; i++)
                {
                    if (result.Get("faces").AsGodotArray().Count > 20000)
                    {
                        result.Dispose(); result=_mesh.copy_mesh(mesh);
                        result.SetMeta("boolean_error", "Subdivision exceeds the interactive face limit. Reduce the level or simplify the source mesh; the input was retained.");
                        break;
                    }
                    var previous = result;
                    result = _geometry.catmull_clark(previous);
                    previous.Dispose();
                    if (result.HasMeta("boolean_error"))
                    {
                        string error=result.GetMeta("boolean_error").AsString();
                        result.Dispose();result=_mesh.copy_mesh(mesh);result.SetMeta("boolean_error",error);
                        break;
                    }
                }
                break;
            case "Smooth":
            {
                var previous=result;
                result=_geometry.smooth_mesh(previous,Mathf.Clamp(amount,0,1),Math.Clamp(Value(settings,"count",1).AsInt32(),1,8));
                previous.Dispose();
                result.Set("smooth",true);
                break;
            }
            case "Solidify":
            {
                // A zero thickness is the identity operation. Generating two
                // coincident shells and zero-area walls breaks later edits.
                if(amount==0)break;
                var data=new ModelMeshOperations.Snapshot(mesh);var normals=new Vector3[data.Vertices.Length];for(int f=0;f<data.Faces.Length;f++){Vector3 normal=data.Normal(f);foreach(int index in data.Faces[f])normals[index]+=normal;}
                int offset=data.Vertices.Length;var points=new Vector3[offset*2];Array.Copy(data.Vertices,points,offset);for(int i=0;i<offset;i++)points[offset+i]=data.Vertices[i]-normals[i].Normalized()*amount;result.Set("vertices",points);
                if (result is KiwiModelMesh solid && data.HardEdges.Length > 0)
                    solid.hard_edges = data.HardEdges.Concat(data.HardEdges.Select(index => index + offset)).ToArray();
                var pinOutput=new List<byte>(data.UvPins.Length*2+data.Faces.Sum(face=>face.Length*4));
                var normalOutput=new Godot.Collections.Array<Vector3[]>();
                var colorOutput=new Godot.Collections.Array<Color[]>();
                bool preserveCornerNormals=data.CornerNormals.Length>0;
                bool preserveCornerColors=data.CornerColors.Length>0;
                if(preserveCornerNormals)
                    for(int f=0;f<data.Faces.Length;f++)
                        normalOutput.Add(f<data.CornerNormals.Length&&data.CornerNormals[f].Length==data.Faces[f].Length
                            ?(Vector3[])data.CornerNormals[f].Clone():new Vector3[data.Faces[f].Length]);
                if(preserveCornerColors)
                    for(int f=0;f<data.Faces.Length;f++)
                        colorOutput.Add(f<data.CornerColors.Length&&data.CornerColors[f].Length==data.Faces[f].Length
                            ?(Color[])data.CornerColors[f].Clone():Enumerable.Repeat(Colors.White,data.Faces[f].Length).ToArray());
                int originalPinOffset=0;
                foreach(int[] originalFace in data.Faces)
                {
                    for(int corner=0;corner<originalFace.Length;corner++)
                    {int sourcePin=originalPinOffset+corner;pinOutput.Add((uint)sourcePin<(uint)data.UvPins.Length?data.UvPins[sourcePin]:(byte)0);}
                    originalPinOffset+=originalFace.Length;
                }
                int pinOffset=0;
                for(int f=0;f<data.Faces.Length;f++)
                {
                    int[] face=data.Faces[f].Select(index=>index+offset).ToArray();Vector2[] uv=(Vector2[])data.Uv[f].Clone();
                    var facePins=new byte[face.Length];
                    for(int corner=0;corner<face.Length;corner++)
                    {int sourcePin=pinOffset+corner;if((uint)sourcePin<(uint)data.UvPins.Length)facePins[corner]=data.UvPins[sourcePin];}
                    pinOffset+=face.Length;Array.Reverse(face);Array.Reverse(uv);Array.Reverse(facePins);
                    result.Call("add_face",face,uv,data.Materials[f]);pinOutput.AddRange(facePins);
                    if(preserveCornerNormals)
                    {
                        Vector3[] sourceNormals=f<data.CornerNormals.Length&&data.CornerNormals[f].Length==face.Length
                            ?(Vector3[])data.CornerNormals[f].Clone():new Vector3[face.Length];
                        Array.Reverse(sourceNormals);
                        for(int corner=0;corner<sourceNormals.Length;corner++)sourceNormals[corner]=-sourceNormals[corner];
                        normalOutput.Add(sourceNormals);
                    }
                    if(preserveCornerColors)
                    {
                        Color[] sourceColors=f<data.CornerColors.Length&&data.CornerColors[f].Length==face.Length
                            ?(Color[])data.CornerColors[f].Clone():Enumerable.Repeat(Colors.White,face.Length).ToArray();
                        Array.Reverse(sourceColors);colorOutput.Add(sourceColors);
                    }
                }
                var seams=new HashSet<(int A,int B)>();
                for(int seam=0;seam+1<data.UvSeams.Length;seam+=2)
                {
                    int a=data.UvSeams[seam],b=data.UvSeams[seam+1];
                    if((uint)a>=(uint)offset||(uint)b>=(uint)offset||a==b)continue;
                    seams.Add((Math.Min(a,b),Math.Max(a,b)));
                    seams.Add((Math.Min(a+offset,b+offset),Math.Max(a+offset,b+offset)));
                }
                foreach(Variant value in mesh.Call("edges").AsGodotArray())
                {
                    var edge=value.AsGodotDictionary();int[] adjacent=edge["faces"].AsInt32Array();if(adjacent.Length!=1)continue;int[] face=data.Faces[adjacent[0]];int a=edge["a"].AsInt32(),b=edge["b"].AsInt32();if(face[(Array.IndexOf(face,a)+1)%face.Length]!=b)(a,b)=(b,a);int[] wallFace={b,a,a+offset,b+offset};
                    // A boundary wall belongs to the source face beside it.
                    // Defaulting every wall to slot zero changes the appearance
                    // of solidified meshes that use other material slots.
                    result.Call("add_face",wallFace,Array.Empty<Vector2>(),data.Materials[adjacent[0]]);
                    pinOutput.AddRange(new byte[4]);
                    if(preserveCornerNormals)
                    {
                        Vector3 wallNormal=ModelGeometryOperations.Normal(points,wallFace);
                        normalOutput.Add(Enumerable.Repeat(wallNormal,wallFace.Length).ToArray());
                    }
                    if(preserveCornerColors)
                    {
                        Color[] sourceColors=adjacent[0]<data.CornerColors.Length&&data.CornerColors[adjacent[0]].Length==face.Length
                            ?data.CornerColors[adjacent[0]]:Enumerable.Repeat(Colors.White,face.Length).ToArray();
                        int aCorner=Array.IndexOf(face,a),bCorner=Array.IndexOf(face,b);
                        Color colorA=aCorner>=0?sourceColors[aCorner]:Colors.White,colorB=bCorner>=0?sourceColors[bCorner]:Colors.White;
                        colorOutput.Add(new[]{colorB,colorA,colorA,colorB});
                    }
                }
                result.Set("uv_pins",pinOutput.Any(value=>value!=0)?pinOutput.ToArray():Array.Empty<byte>());
                result.Set("uv_seams",seams.OrderBy(edge=>edge.A).ThenBy(edge=>edge.B).SelectMany(edge=>new[]{edge.A,edge.B}).ToArray());
                if(preserveCornerNormals)result.Set("corner_normals",normalOutput);
                if(preserveCornerColors)result.Set("corner_colors",colorOutput);
                // Negative thickness puts the displaced shell outside the
                // original one. Reverse the complete shell (including its
                // authored corner data) so its outward face remains outward.
                if(amount<0)ModelFaceWindingOperations.Flip(result);
                break;
            }
            case "Twist":case "Taper":
            {
                var box=_mesh.bounds(mesh);var points=result.Get("vertices").AsVector3Array();var sourcePoints=(Vector3[])points.Clone();
                for(int i=0;i<points.Length;i++)points[i]=DeformPosition(kind,points[i],axis,amount,box);result.Set("vertices",points);
                if(result is KiwiModelMesh authored&&authored.corner_normals.Count==authored.faces.Count)
                {
                    for(int face=0;face<authored.faces.Count;face++)
                    {
                        int[] vertices=authored.faces[face];Vector3[] normals=authored.corner_normals[face];
                        if(normals.Length!=vertices.Length)continue;
                        for(int corner=0;corner<normals.Length;corner++)
                        {
                            int vertex=vertices[corner];
                            if((uint)vertex>=(uint)sourcePoints.Length)continue;
                            normals[corner]=DeformNormal(kind,sourcePoints[vertex],normals[corner],axis,amount,box);
                        }
                        authored.corner_normals[face]=normals;
                    }
                }
                break;
            }
            case "Bevel":
            {
                if(amount==0)break;
                var bevel=_geometry.bevel(mesh,Array.Empty<int>(),amount,Math.Clamp(settings.GetValueOrDefault("segments",3).AsInt32(),1,16),Math.Clamp(settings.GetValueOrDefault("shape",.5).AsDouble(),0,1));
                if(bevel==null)
                    result.SetMeta("boolean_error", "Bevel could not produce valid geometry at this width. Adjust the width or simplify the mesh; the input was retained.");
                else { result.Dispose();result=bevel; }
                break;
            }
        }
        return result;
    }
}
