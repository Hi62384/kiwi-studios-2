using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

internal sealed partial class ParticleCueGraph
{
    internal const string BakeProperty = "event_bake";
    private const int BakeVersion = 4;

    private static void WriteCurve(BinaryWriter output, Curve? curve)
    {
        output.Write(curve?.PointCount ?? 0);
        if (curve == null) return;
        for (int index = 0; index < curve.PointCount; index++)
        {
            var point = curve.GetPointPosition(index);
            output.Write(point.X);
            output.Write(point.Y);
            output.Write(curve.GetPointLeftTangent(index));
            output.Write(curve.GetPointRightTangent(index));
            output.Write((int)curve.GetPointLeftMode(index));
            output.Write((int)curve.GetPointRightMode(index));
        }
    }

    internal static string AuthoredSignature(Settings graph)
    {
        using var buffer = new MemoryStream();
        using var input = new BinaryWriter(buffer, Encoding.UTF8, true);
        int remaining = MaximumLinkedNodes;
        WriteSignature(input, graph, new HashSet<string>(StringComparer.OrdinalIgnoreCase), ref remaining);
        input.Flush();
        return Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
    }

    private static void WriteSignature(BinaryWriter input, Settings graph, HashSet<string> parents, ref int remaining)
    {
        using var nodes = Nodes(graph);
        var inputs = ParticleLinkedSubgraph.ValidInputs(graph, nodes);
        int count = 0;
        foreach (var (id, raw) in nodes.OrderBy(entry => entry.Key.AsString(), StringComparer.Ordinal))
        {
            if (raw.VariantType != Variant.Type.Dictionary) continue;
            if (count++ == MaximumNodes || remaining <= 0) break;
            remaining--;
            using var node = raw.AsGodotDictionary();
            input.Write(true);
            input.Write(id.AsString());
            int kind = node.GetValueOrDefault("kind", 0).AsInt32();
            input.Write(kind);
            var seconds = node.GetValueOrDefault("seconds", default(Variant));
            input.Write(seconds.VariantType == Variant.Type.Nil ? double.NaN : Math.Round(seconds.AsDouble(), 9));
            input.Write(node.GetValueOrDefault("count", kind is OnceKind or CooldownKind or CounterKind or RateLimitKind ? 1 : 8).AsInt32());
            input.Write(node.GetValueOrDefault("enabled", true).AsBool());
            input.Write(node.GetValueOrDefault("emitter", "").AsString());
            input.Write(node.GetValueOrDefault("source_actor", "").AsString());
            input.Write(node.GetValueOrDefault("event_kind", "").AsString());
            if (kind == 6 && node.GetValueOrDefault("event_kind", "").AsString() == "timeline_marker")
                input.Write(node.GetValueOrDefault("marker_id", "").AsString());
            input.Write(Math.Round(node.GetValueOrDefault("minimum_energy", 0.0).AsDouble(), 9));
            input.Write(node.GetValueOrDefault("use_position", true).AsBool());
            if (kind is ScalarKind or NumberInputKind or MathKind or TimeScaleKind or CompareKind or ClampKind)
            {
                input.Write(node.GetValueOrDefault("a", 0.0).AsDouble());
                input.Write(node.GetValueOrDefault("b", 1.0).AsDouble());
                input.Write(node.GetValueOrDefault("operation", 0).AsInt32());
            }
            // CPU and historical motion caches depend on lifecycle route
            // semantics as well as the event schedule itself. These fields
            // were previously omitted from the shared authored signature.
            if (kind == NativeSubEmitterKind)
            {
                input.Write(node.GetValueOrDefault("source_emitter", "").AsString());
                // Native routes default to one particle, whereas the generic
                // repeat-node count in the signature defaults to eight.
                input.Write(Math.Clamp(node.GetValueOrDefault("count", 1).AsInt32(), 1, 32));
                input.Write(Math.Clamp(node.GetValueOrDefault("trigger", 4).AsInt32(), 1, 4));
                input.Write(node.GetValueOrDefault("inherit_velocity", false).AsBool());
            }
            if (kind == EventValueKind)
            {
                input.Write(node.GetValueOrDefault("event_metric", 0).AsInt32());
                input.Write(node.GetValueOrDefault("event_value", 1.0).AsDouble());
                input.Write(node.GetValueOrDefault("seed", 1L).AsInt64());
            }
            if (kind == EventMathKind)
            {
                input.Write(node.GetValueOrDefault("operation", 0).AsInt32());
                input.Write(node.GetValueOrDefault("a", 0.0).AsDouble());
                input.Write(node.GetValueOrDefault("b", 1.0).AsDouble());
            }
            if (kind == EventBranchKind) input.Write(node.GetValueOrDefault("event_value", 1.0).AsDouble());
            if (kind == EventNumberInputKind) input.Write(node.GetValueOrDefault("event_value", 0.0).AsDouble());
            if (kind == StaticToEventNumberKind) input.Write(node.GetValueOrDefault("a", 0.0).AsDouble());
            if (kind is EventVectorKind or EventVectorInputKind or EventColorKind or EventColorInputKind)
            {
                bool color = kind is EventColorKind or EventColorInputKind;
                foreach (char field in color ? "abcd" : "abc")
                    input.Write(node.GetValueOrDefault(field.ToString(), color ? 1.0 : 0.0).AsDouble());
            }
            if (kind is IntegerKind or IntegerInputKind or NumberToIntegerKind or CombineVector2Kind or Vector2InputKind)
                input.Write(node.GetValueOrDefault("a", 0.0).AsDouble());
            if (kind is CombineVector2Kind or Vector2InputKind)
                input.Write(node.GetValueOrDefault("b", 0.0).AsDouble());
            if (kind == Vector2ToVector3Kind) input.Write(node.GetValueOrDefault("c", 0.0).AsDouble());
            if (kind == ClampKind) input.Write(node.GetValueOrDefault("c", 1.0).AsDouble());
            if (kind is CombineVectorKind or VectorInputKind)
            {
                input.Write(node.GetValueOrDefault("a", 0.0).AsDouble());
                input.Write(node.GetValueOrDefault("b", 0.0).AsDouble());
                input.Write(node.GetValueOrDefault("c", 0.0).AsDouble());
            }
            if (kind == ScaleVectorKind) input.Write(node.GetValueOrDefault("b", 1.0).AsDouble());
            if (kind == VectorMathKind) input.Write(node.GetValueOrDefault("operation", 0).AsInt32());
            if (kind == VectorMeasureKind) input.Write(node.GetValueOrDefault("operation", 0).AsInt32());
            if (kind == RotateVectorKind) input.Write(node.GetValueOrDefault("degrees", 0.0).AsDouble());
            if (kind is ComposeTransformKind or TransformInputKind)
                foreach (string component in new[] { "translate", "rotation", "scale" })
                    foreach (char axis in "xyz")
                        input.Write(node.GetValueOrDefault(component + "_" + axis, component == "scale" ? 1.0 : 0.0).AsDouble());
            if (kind is TransformVectorKind or TransformEventVectorKind)
            {
                input.Write(node.GetValueOrDefault("is_direction", false).AsBool());
                input.Write(node.GetValueOrDefault("inverse", false).AsBool());
            }
            if (kind == MaterialGateKind)
            {
                var filter = MaterialFilter.FromNode(node);
                input.Write(filter.Id); input.Write(filter.Name);
                input.Write(filter.Family); input.Write(filter.Surface);
            }
            if (kind == ImpactSpeedGateKind)
            {
                input.Write(node.GetValueOrDefault("minimum_speed", .5).AsDouble());
                input.Write(node.GetValueOrDefault("maximum_speed", -1.0).AsDouble());
            }
            if (kind == InterpolateKind)
            {
                input.Write(node.GetValueOrDefault("operation", 0).AsInt32());
                input.Write(node.GetValueOrDefault("a", 0.0).AsDouble());
                input.Write(node.GetValueOrDefault("b", 1.0).AsDouble());
                input.Write(node.GetValueOrDefault("c", .5).AsDouble());
            }
            if (kind is EventEnergyKind or EnergyInputKind)
            {
                input.Write(node.GetValueOrDefault("energy_from", 0.0).AsDouble());
                input.Write(node.GetValueOrDefault("energy_to", 10.0).AsDouble());
                input.Write(node.GetValueOrDefault("energy_curve", 1.0).AsDouble());
                if (ReadCurve(node) is { } response) WriteCurve(input, response);
                if (node.GetValueOrDefault("energy_input_speed", false).AsBool()) input.Write("impact speed");
            }
            if (kind == ProbabilityGateKind)
            {
                input.Write(node.GetValueOrDefault("chance", .5).AsDouble());
                input.Write(node.GetValueOrDefault("seed", 1L).AsInt64());
            }
            if (kind is ColorKind or ColorInputKind)
            {
                Color tint = node.GetValueOrDefault("color", Colors.White).AsColor();
                input.Write(tint.R); input.Write(tint.G); input.Write(tint.B); input.Write(tint.A);
            }
            if (kind == MixColorKind) input.Write(node.GetValueOrDefault("mix", .5).AsDouble());
            if (kind == BooleanInputKind) input.Write(node.GetValueOrDefault("value", false).AsBool());
            if (kind == BooleanLogicKind)
            {
                input.Write(node.GetValueOrDefault("operation", 0).AsInt32());
                input.Write(node.GetValueOrDefault("bool_a", false).AsBool());
                input.Write(node.GetValueOrDefault("bool_b", false).AsBool());
            }
            if (kind == SelectNumberKind)
            {
                input.Write(node.GetValueOrDefault("condition", false).AsBool());
                input.Write(node.GetValueOrDefault("a", 0.0).AsDouble());
                input.Write(node.GetValueOrDefault("b", 0.0).AsDouble());
            }
            if (kind == SelectSecondsKind)
            {
                input.Write(node.GetValueOrDefault("condition", false).AsBool());
                input.Write(node.GetValueOrDefault("seconds_a", 0.0).AsDouble());
                input.Write(node.GetValueOrDefault("seconds_b", 0.0).AsDouble());
            }
            if (kind == SelectTransformKind) input.Write(node.GetValueOrDefault("condition", false).AsBool());
            if (kind == SelectDirectionKind) input.Write(node.GetValueOrDefault("condition", false).AsBool());
            if (kind == SelectEnergyKind) input.Write(node.GetValueOrDefault("condition", false).AsBool());
            if (kind is SelectAmountVariationKind or SelectTintVariationKind or SelectOffsetVariationKind)
                input.Write(node.GetValueOrDefault("condition", false).AsBool());
            if (kind is SelectVectorKind or SelectColorKind)
            {
                input.Write(node.GetValueOrDefault("condition", false).AsBool());
                if (kind == SelectVectorKind)
                    foreach (string field in new[] { "first", "second" })
                        foreach (char axis in "xyz") input.Write(node.GetValueOrDefault(field + "_" + axis, 0f).AsSingle());
                else
                    foreach (string field in new[] { "color_a", "color_b" })
                    {
                        Color value = node.GetValueOrDefault(field, Colors.White).AsColor();
                        input.Write(value.R); input.Write(value.G); input.Write(value.B); input.Write(value.A);
                    }
            }
            if (kind is CurveSampleKind or EventCurveKind)
            {
                input.Write(node.GetValueOrDefault("curve_position", .5).AsDouble());
                WriteCurve(input, ReadCurve(node));
            }
            if (kind == TimeCurveKind)
            {
                input.Write(node.GetValueOrDefault("curve_input_length", 1.0).AsDouble());
                input.Write(node.GetValueOrDefault("curve_output_length", 1.0).AsDouble());
                WriteCurve(input, ReadCurve(node));
            }
            if (kind is RemapKind or EventRemapKind or DistanceFalloffKind)
            {
                input.Write(node.GetValueOrDefault("a", 0.0).AsDouble());
                input.Write(node.GetValueOrDefault("b", 0.0).AsDouble());
                input.Write(node.GetValueOrDefault("c", kind is RemapKind or EventRemapKind ? 1.0 : 10.0).AsDouble());
                input.Write(node.GetValueOrDefault("d", kind is RemapKind or EventRemapKind ? 0.0 : 1.0).AsDouble());
                if (kind is RemapKind or EventRemapKind)
                {
                    input.Write(node.GetValueOrDefault("e", 1.0).AsDouble());
                    input.Write(node.GetValueOrDefault("clamp_range", true).AsBool());
                }
            }
            if (kind is GradientSampleKind or EventGradientKind)
            {
                input.Write(node.GetValueOrDefault("gradient_position", .5).AsDouble());
                var gradient = ReadGradient(node);
                input.Write(gradient?.GetPointCount() ?? 0);
                if (gradient != null)
                {
                    input.Write((int)gradient.InterpolationMode);
                    input.Write((int)gradient.InterpolationColorSpace);
                    for (int index = 0; index < gradient.GetPointCount(); index++)
                    {
                        input.Write(gradient.GetOffset(index));
                        var point = gradient.GetColor(index);
                        input.Write(point.R); input.Write(point.G); input.Write(point.B); input.Write(point.A);
                    }
                }
            }
            if (kind is EventSelectNumberKind or EventSelectVectorKind or EventSelectColorKind)
            {
                input.Write(node.GetValueOrDefault("condition", 0.0).AsDouble());
                if (kind == EventSelectNumberKind)
                {
                    input.Write(node.GetValueOrDefault("a", 1.0).AsDouble());
                    input.Write(node.GetValueOrDefault("b", 0.0).AsDouble());
                }
            }
            if (kind is EventVectorMathKind or EventVectorMeasureKind or EventColorMathKind)
            {
                int operation = node.GetValueOrDefault("operation", 0).AsInt32();
                input.Write(operation);
                if (kind != EventVectorMeasureKind)
                    input.Write(node.GetValueOrDefault("factor", kind == EventColorMathKind || operation == 7 ? .5 : 1.0).AsDouble());
            }
            if (kind == EventWeightedChoiceKind)
            {
                input.Write(node.GetValueOrDefault("seed", 1L).AsInt64());
                for (int index = 0; index < 4; index++)
                {
                    input.Write(node.GetValueOrDefault("choice_" + index, (index + 1) / 4.0).AsDouble());
                    input.Write(node.GetValueOrDefault("weight_" + index, 1.0).AsDouble());
                }
            }
            if (kind is EventRandomNumberKind or EventRandomVectorKind or EventRandomColorKind)
            {
                input.Write(node.GetValueOrDefault("seed", 1L).AsInt64());
                input.Write(node.GetValueOrDefault("levels", 0).AsInt32());
                if (kind == EventRandomNumberKind)
                {
                    input.Write(node.GetValueOrDefault("random_min", 0.0).AsDouble());
                    input.Write(node.GetValueOrDefault("random_max", 1.0).AsDouble());
                }
                else
                {
                    bool color = kind == EventRandomColorKind;
                    input.Write(node.GetValueOrDefault("independent_channels", !color).AsBool());
                    if (color)
                    {
                        var first = node.GetValueOrDefault("color_a", Colors.Black).AsColor();
                        var last = node.GetValueOrDefault("color_b", Colors.White).AsColor();
                        foreach (var value in new[] { first, last })
                        { input.Write(value.R); input.Write(value.G); input.Write(value.B); input.Write(value.A); }
                    }
                    else
                        foreach (char axis in "xyz")
                        {
                            input.Write(node.GetValueOrDefault("first_" + axis, 0.0).AsDouble());
                            input.Write(node.GetValueOrDefault("last_" + axis, 1.0).AsDouble());
                        }
                }
            }
            if (kind == RandomAmountKind)
            {
                input.Write(node.GetValueOrDefault("seed", 1L).AsInt64());
                input.Write(node.GetValueOrDefault("random_min", .5).AsDouble());
                input.Write(node.GetValueOrDefault("random_max", 1.0).AsDouble());
                input.Write(node.GetValueOrDefault("levels", 0).AsInt32());
            }
            if (kind == RandomTintKind)
            {
                input.Write(node.GetValueOrDefault("seed", 1L).AsInt64());
                input.Write(node.GetValueOrDefault("independent_channels", false).AsBool());
                foreach (string key in new[] { "color_a", "color_b" })
                {
                    var color = node.GetValueOrDefault(key, Colors.White).AsColor();
                    input.Write(color.R); input.Write(color.G); input.Write(color.B); input.Write(color.A);
                }
            }
            if (kind == RandomOffsetKind)
            {
                input.Write(node.GetValueOrDefault("seed", 1L).AsInt64());
                input.Write(node.GetValueOrDefault("shape", 0).AsInt32());
                foreach (string key in new[] { "first_x", "first_y", "first_z", "last_x", "last_y", "last_z" })
                    input.Write(node.GetValueOrDefault(key, 0f).AsSingle());
            }
            if (kind == EventDirectionKind) input.Write(node.GetValueOrDefault("direction_source", 0).AsInt32());
            if (kind == DirectionInputKind) input.Write(node.GetValueOrDefault("direction_source", -1).AsInt32());
            if (kind == RandomDirectionKind)
            {
                input.Write(node.GetValueOrDefault("seed", 1L).AsInt64());
                input.Write(node.GetValueOrDefault("cone_angle", 180.0).AsDouble());
                input.Write(node.GetValueOrDefault("axis_x", 0f).AsSingle());
                input.Write(node.GetValueOrDefault("axis_y", 1f).AsSingle());
                input.Write(node.GetValueOrDefault("axis_z", 0f).AsSingle());
            }
            if (kind == 3 && node.TryGetValue("amount_ratio", out var amount)) input.Write(amount.AsDouble());
            if (kind == 6 && node.TryGetValue("maximum_energy", out var maximum)) input.Write(maximum.AsDouble());
            if (kind == 6 && node.GetValueOrDefault("keyframe_path", "").AsString() is { Length: > 0 } keyPath) input.Write(keyPath);
            if (kind is GraphResourceReferenceKind or EventResourceMatchesKind) input.Write(node.GetValueOrDefault("resource_path", "").AsString());
            if (kind == LinkedGraphKind)
            {
                // Linked random streams now include their full call path. Old
                // linked schedules must be rebuilt; unrelated root graphs keep
                // their previous signature and random samples.
                input.Write(1);
                string path = ParticleLinkedSubgraph.EffectivePath(nodes, inputs, id.AsString(), node.GetValueOrDefault("graph_path", "").AsString());
                input.Write(path);
                ParticleLinkedSubgraph.WriteBindings(input, node);
                string identity = ParticleLinkedSubgraph.Identity(path);
                if (identity.Length == 0 || parents.Count >= 8 || remaining <= 0 || !parents.Add(identity))
                    input.Write(false);
                else
                {
                    try
                    {
                        using var child = ParticleLinkedSubgraph.Load(path);
                        input.Write(child != null);
                        if (child != null) WriteSignature(input, child.graph, parents, ref remaining);
                    }
                    finally { parents.Remove(identity); }
                }
            }
        }
        input.Write(false);
        foreach (var edge in Edges(graph))
        {
            input.Write(edge.From);
            input.Write(edge.Output);
            input.Write(edge.To);
            input.Write(edge.Input);
        }
    }

    internal static Settings Bake(Settings graph)
    {
        var schedule = CompileLive(graph);
        using var entries = new Settings();
        foreach (var (id, cues) in schedule._emitters)
        {
            using var values = new GArray();
            foreach (var cue in cues)
            {
                using var entry = WriteCue(cue);
                values.Add(entry);
            }
            entries[id] = values;
        }
        using var state = new GArray();
        foreach (var plan in schedule._statePlans)
        {
            using var inputs = new GArray();
            foreach (var cue in plan.Inputs)
            {
                using var value = WriteCue(cue);
                inputs.Add(value);
            }
            using var item = new Settings { ["mode"] = (int)plan.Mode, ["seconds"] = plan.Seconds, ["count"] = plan.Count, ["inputs"] = inputs };
            state.Add(item);
        }
        return new Settings { ["version"] = BakeVersion, ["signature"] = AuthoredSignature(graph), ["cues"] = entries, ["state_plans"] = state };
    }

    private static Settings WriteCue(Cue cue)
    {
        var entry = new Settings
        {
            ["time"] = cue.Time, ["interval"] = cue.Interval, ["count"] = cue.Count, ["duration"] = cue.Duration
        };
        if (cue.Amount != 1) entry["amount_ratio"] = cue.Amount;
        if (cue.StateChecks is { Length: > 0 } checks) entry["state_checks"] = checks.SelectMany(check => new[] { check.Plan, check.Route }).ToArray();
        if (cue.EventAmount is { } program) entry["event_amount"] = program.ToData();
        if (cue.EventOffset is { } eventOffset)
        {
            using var data = eventOffset.ToData(); entry["event_offset"] = data;
        }
        if (cue.EventTint is { } eventTint)
        {
            using var data = eventTint.ToData(); entry["event_tint"] = data;
        }
        if (cue.EventHeading is { } eventHeading)
        {
            using var data = eventHeading.ToData(); entry["event_heading"] = data;
        }
        if (cue.EventConditions is { Length: > 0 } conditions)
        {
            using var saved = new GArray();
            foreach (var condition in conditions)
            {
                using var item = new Settings { ["program"] = condition.Program.ToData(), ["accepted"] = condition.Accepted };
                item["stage"] = (condition.Stage ?? cue.Stage).Data();
                saved.Add(item);
            }
            entry["event_conditions"] = saved;
        }
        if (cue.LocalOffset is { } offset) entry["local_offset"] = offset;
        if (cue.OffsetVariation is { } offsetVariation)
        {
            entry["random_offset_seed"] = unchecked((long)offsetVariation.Seed);
            entry["random_offset_first"] = offsetVariation.First;
            entry["random_offset_last"] = offsetVariation.Last;
            if (offsetVariation.Shape != 0) entry["random_offset_shape"] = offsetVariation.Shape;
        }
        if (cue.Tint is { } tint) entry["tint"] = tint;
        if (cue.TintVariation is { } tintVariation)
        {
            entry["tint_seed"] = unchecked((long)tintVariation.Seed);
            entry["tint_first"] = tintVariation.First;
            entry["tint_last"] = tintVariation.Last;
            if (tintVariation.Independent) entry["tint_independent"] = true;
        }
        if (cue.Energy is { } energy)
        {
            entry["energy_map"] = new[] { energy.Minimum, energy.Maximum, energy.Exponent };
            if (energy.Response != null) entry["energy_response"] = energy.Response;
            if (energy.UseSpeed) entry["energy_input_speed"] = true;
        }
        if (cue.Variation is { } variation)
        {
            entry["variation_seed"] = unchecked((long)variation.Seed);
            entry["variation_range"] = new[] { variation.Minimum, variation.Maximum };
            if (variation.Levels > 0) entry["variation_levels"] = variation.Levels;
        }
        if (cue.Direction != DirectionSource.Authored) entry["impact_direction"] = (int)cue.Direction;
        if (cue.Cone is { } cone)
        {
            entry["direction_seed"] = unchecked((long)cone.Seed);
            entry["direction_cone"] = new[] { cone.Axis.X, cone.Axis.Y, cone.Axis.Z, cone.Cosine };
        }
        if (cue.Gates is { Length: > 0 } gates)
        {
            entry["probability_seeds"] = gates.Select(gate => unchecked((long)gate.Seed)).ToArray();
            entry["probability_chances"] = gates.Select(gate => gate.Chance).ToArray();
            entry["probability_stages"] = gates.SelectMany(gate => (gate.Stage ?? cue.Stage).Data()).ToArray();
        }
        if (cue.Trigger is { } trigger)
        {
            entry["source_actor"] = trigger.Actor;
            entry["event_kind"] = trigger.Kind;
            entry["minimum_energy"] = trigger.MinimumEnergy;
            if (trigger.MaximumEnergy >= 0) entry["maximum_energy"] = trigger.MaximumEnergy;
            if (trigger.Speed is { } speed) entry["speed_range"] = new[] { speed.Minimum, speed.Maximum };
            if (trigger.Material is { } material)
            {
                using var filter = new Settings { ["material_id"] = material.Id, ["material_name"] = material.Name,
                    ["material_family"] = material.Family, ["material_surface"] = material.Surface };
                entry["material_filter"] = filter;
            }
            if (!string.IsNullOrEmpty(trigger.PropertyPath)) entry["keyframe_path"] = trigger.PropertyPath;
            entry["use_position"] = trigger.UsePosition;
        }
        return entry;
    }

    internal static bool HasCurrentBake(Settings graph) => ReadBake(graph) != null;

    internal static void RemapSources(ActorData actor, Settings ids, bool clearExternal, Settings? markerIds = null)
    {
        var raw = actor.get_value(ParticleEmitterStack.Property);
        if (raw.VariantType != Variant.Type.Dictionary) return;
        using var stack = raw.AsGodotDictionary();
        using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        using var nodes = Nodes(graph);
        bool changed = false;
        foreach (var pair in nodes)
        {
            if (pair.Value.VariantType != Variant.Type.Dictionary) continue;
            using var node = pair.Value.AsGodotDictionary();
            int kind = node.GetValueOrDefault("kind", 0).AsInt32();
            if (kind == LinkedGraphKind)
            {
                using var bindings = ParticleLinkedSubgraph.Bindings(node, true);
                foreach (var key in bindings.Keys)
                {
                    string old = bindings[key].AsString();
                    if (ids.TryGetValue(old, out var mapped)) bindings[key] = mapped;
                    else if (clearExternal && old != ParticleLinkedSubgraph.MissingSource)
                        bindings[key] = ParticleLinkedSubgraph.MissingSource;
                    else continue;
                    changed = true;
                }
                if (markerIds != null)
                {
                    using var markers = ParticleLinkedSubgraph.Bindings(node, ParticleLinkedSubgraph.MarkerField);
                    foreach (var key in markers.Keys)
                    {
                        string old = markers[key].AsString();
                        if (old.Length == 0) continue;
                        markers[key] = markerIds.GetValueOrDefault(old, clearExternal ? "" : old);
                        changed = true;
                    }
                }
            }
            if (kind is not (6 or ActorReferenceKind)) continue;
            if (node.GetValueOrDefault("event_kind", "").AsString() == "timeline_marker")
            {
                string id = node.GetValueOrDefault("marker_id", "").AsString();
                if (id.Length == 0 || markerIds == null) continue;
                node["marker_id"] = markerIds.GetValueOrDefault(id, clearExternal ? "" : id);
                changed = true;
                continue;
            }
            string source = node.GetValueOrDefault("source_actor", "").AsString();
            if (source.Length == 0) continue;
            if (ids.TryGetValue(source, out var replacement)) node["source_actor"] = replacement;
            else if (clearExternal) node["source_actor"] = "";
            else continue;
            changed = true;
        }
        bool graphChanged = changed;
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        foreach (var pair in rows)
        {
            if (pair.Value.VariantType != Variant.Type.Dictionary) continue;
            using var row = pair.Value.AsGodotDictionary();
            foreach (string field in new[] { "bolt_start_actor", "bolt_end_actor", "emission_actor", "cpu_fog_actor", "cpu_fluid_actor", "cpu_powder_actor", "cpu_deformable_actor" })
            {
                string id = row.GetValueOrDefault(field, "").AsString();
                if (id.Length == 0) continue;
                if (ids.TryGetValue(id, out var mapped)) row[field] = mapped;
                else if (clearExternal) row[field] = "";
                else continue;
                changed = true;
            }
            string[] targets = row.GetValueOrDefault("bolt_targets", Array.Empty<string>()).AsStringArray();
            if (targets.Length > 0)
            {
                var mapped = new List<string>(Math.Min(32, targets.Length));
                foreach (string target in targets)
                {
                    if (mapped.Count >= 32) break;
                    string next = ids.TryGetValue(target, out var replacement) ? replacement.AsString() : clearExternal ? "" : target;
                    if (next.Length > 0 && !mapped.Contains(next)) mapped.Add(next);
                }
                if (!targets.SequenceEqual(mapped))
                {
                    row["bolt_targets"] = mapped.ToArray();
                    changed = true;
                }
            }
        }
        if (!changed) return;
        if (graphChanged && graph.ContainsKey(BakeProperty))
        {
            using var baked = Bake(graph);
            graph[BakeProperty] = baked;
        }
        if (graphChanged) stack["graph"] = graph;
        actor.set_value(ParticleEmitterStack.Property, stack);
    }

    private static ParticleCueGraph? ReadBake(Settings graph)
    {
        if (!graph.TryGetValue(BakeProperty, out var value) || value.VariantType != Variant.Type.Dictionary) return null;
        using var baked = value.AsGodotDictionary();
        if (baked.GetValueOrDefault("version", 0).AsInt32() != BakeVersion ||
            baked.GetValueOrDefault("signature", "").AsString() != AuthoredSignature(graph) ||
            !baked.TryGetValue("cues", out var raw) || raw.VariantType != Variant.Type.Dictionary) return null;
        using var entries = raw.AsGodotDictionary();
        if (entries.Count > MaximumLinkedNodes) return null;
        var result = new ParticleCueGraph();
        if (!baked.TryGetValue("state_plans", out var rawPlans) || rawPlans.VariantType != Variant.Type.Array) return null;
        using var plans = rawPlans.AsGodotArray();
        if (plans.Count > 64) return null;
        int routeCount = 0;
        foreach (var rawPlan in plans)
        {
            if (rawPlan.VariantType != Variant.Type.Dictionary) return null;
            using var planData = rawPlan.AsGodotDictionary();
            if (!planData.TryGetValue("inputs", out var rawInputs) || rawInputs.VariantType != Variant.Type.Array) return null;
            using var inputs = rawInputs.AsGodotArray();
            if (inputs.Count == 0 || (routeCount += inputs.Count) > MaximumLinkedNodes) return null;
            var parsedInputs = new Cue[inputs.Count];
            for (int i = 0; i < inputs.Count; i++)
            {
                if (inputs[i].VariantType != Variant.Type.Dictionary) return null;
                using var inputData = inputs[i].AsGodotDictionary();
                if (ReadCue(inputData, result._statePlans) is not { } parsed) return null;
                parsedInputs[i] = parsed;
            }
            var plan = new StatePlan((StateMode)planData.GetValueOrDefault("mode", -1).AsInt32(),
                planData.GetValueOrDefault("seconds", 0.0).AsDouble(), planData.GetValueOrDefault("count", 0).AsInt32(), parsedInputs);
            if (!plan.Valid) return null;
            result._statePlans.Add(plan);
        }
        int total = 0;
        foreach (var (key, entry) in entries)
        {
            if (entry.VariantType != Variant.Type.Array || key.AsString().Length == 0) return null;
            using var data = entry.AsGodotArray();
            if ((total += data.Count) > MaximumLinkedNodes) return null;
            var cues = new Cue[data.Count];
            for (int index = 0; index < cues.Length; index++)
            {
                if (data[index].VariantType != Variant.Type.Dictionary) return null;
                using var cue = data[index].AsGodotDictionary();
                if (ReadCue(cue, result._statePlans) is not { } parsed) return null;
                cues[index] = parsed;
            }
            result._emitters[key.AsString()] = cues;
        }
        return result;
    }

    private static Cue? ReadCue(Settings cue, IReadOnlyList<StatePlan> plans)
    {
        double time = cue.GetValueOrDefault("time", 0.0).AsDouble(), interval = cue.GetValueOrDefault("interval", 0.0).AsDouble();
        int count = cue.GetValueOrDefault("count", 1).AsInt32();
        double duration = cue.GetValueOrDefault("duration", -1.0).AsDouble();
        float amount = cue.GetValueOrDefault("amount_ratio", 1.0).AsSingle();
        if (!double.IsFinite(time) || time < 0 || !double.IsFinite(interval) || interval is < 0 or > 86400 ||
            count is < 1 or > 16384 ||
            !double.IsFinite(duration) || duration is < -1 or > 86400 ||
            !float.IsFinite(amount) || amount is < 0 or > 1) return null;
        Source? trigger = null;
        if (cue.ContainsKey("source_actor"))
        {
            double energy = cue.GetValueOrDefault("minimum_energy", 0.0).AsDouble();
            double ceiling = cue.GetValueOrDefault("maximum_energy", -1.0).AsDouble();
            if (!double.IsFinite(energy) || energy < 0 || !double.IsFinite(ceiling) || ceiling < -1) return null;
            SpeedRange? speed = null;
            if (cue.TryGetValue("speed_range", out var packedSpeed))
            {
                if (packedSpeed.VariantType != Variant.Type.PackedFloat64Array ||
                    packedSpeed.AsFloat64Array() is not [double lower, double upper]) return null;
                speed = new SpeedRange(lower, upper);
                if (!speed.Value.Valid) return null;
            }
            MaterialFilter? material = null;
            if (cue.TryGetValue("material_filter", out var rawMaterial))
            {
                if (rawMaterial.VariantType != Variant.Type.Dictionary) return null;
                using var filter = rawMaterial.AsGodotDictionary();
                if (filter.GetValueOrDefault("material_id", "").VariantType != Variant.Type.String ||
                    filter.GetValueOrDefault("material_name", "").VariantType != Variant.Type.String ||
                    filter.GetValueOrDefault("material_family", 0).VariantType != Variant.Type.Int ||
                    filter.GetValueOrDefault("material_surface", -1).VariantType != Variant.Type.Int) return null;
                long family = filter.GetValueOrDefault("material_family", 0).AsInt64();
                long surface = filter.GetValueOrDefault("material_surface", -1).AsInt64();
                if (family is < 0 or > 4 || surface is < -1 or > int.MaxValue) return null;
                material = MaterialFilter.FromNode(filter);
                if (!material.Value.Valid) return null;
            }
            trigger = new Source(cue["source_actor"].AsString(), cue.GetValueOrDefault("event_kind", "").AsString(),
                energy, cue.GetValueOrDefault("use_position", true).AsBool(), ceiling, speed,
                cue.GetValueOrDefault("keyframe_path", "").AsString(), material);
        }
        Vector3? localOffset = null;
        if (cue.TryGetValue("local_offset", out var authored))
        {
            if (authored.VariantType != Variant.Type.Vector3) return null;
            var offset = authored.AsVector3();
            if (!offset.IsFinite() || offset.Abs() != offset.Abs().Min(Vector3.One * 100000)) return null;
            localOffset = offset;
        }
        EnergyMapping? mapping = null;
        if (cue.TryGetValue("energy_map", out var rawMapping))
        {
            if (rawMapping.VariantType != Variant.Type.PackedFloat64Array || !trigger.HasValue ||
                rawMapping.AsFloat64Array() is not [double minimum, double maximum, double exponent]) return null;
            float[]? response = null;
            if (cue.TryGetValue("energy_response", out var rawResponse))
            {
                if (rawResponse.VariantType != Variant.Type.PackedFloat32Array) return null;
                response = rawResponse.AsFloat32Array();
            }
            var energy = new EnergyMapping(minimum, maximum, exponent, response,
                cue.GetValueOrDefault("energy_input_speed", false).AsBool());
            if (!energy.Valid) return null;
            mapping = energy;
        }
        ProbabilityGate[]? gates = null;
        if (cue.TryGetValue("probability_seeds", out var seedValues))
        {
            if (seedValues.VariantType != Variant.Type.PackedInt64Array ||
                !cue.TryGetValue("probability_chances", out var chanceValues) ||
                chanceValues.VariantType != Variant.Type.PackedFloat64Array) return null;
            var seeds = seedValues.AsInt64Array();
            var chances = chanceValues.AsFloat64Array();
            if (seeds.Length == 0 || seeds.Length > MaximumLinkedNodes || seeds.Length != chances.Length ||
                chances.Any(chance => !double.IsFinite(chance) || chance is <= 0 or >= 1)) return null;
            if (!cue.TryGetValue("probability_stages", out var packedStages) || packedStages.VariantType != Variant.Type.PackedFloat64Array) return null;
            var stages = packedStages.AsFloat64Array();
            if (stages.Length != seeds.Length * 3) return null;
            gates = new ProbabilityGate[seeds.Length];
            for (int i = 0; i < gates.Length; i++)
            {
                if (EventStage.Read(stages.AsSpan(i * 3, 3).ToArray()) is not { } stage) return null;
                gates[i] = new ProbabilityGate(unchecked((ulong)seeds[i]), chances[i], stage);
            }
        }
        Color? tint = null;
        if (cue.TryGetValue("tint", out var tintValue))
        {
            if (tintValue.VariantType != Variant.Type.Color || !ValidTint(tintValue.AsColor())) return null;
            tint = tintValue.AsColor();
        }
        RandomTint? tintVariation = null;
        if (cue.TryGetValue("tint_seed", out var tintSeed))
        {
            if (tintSeed.VariantType != Variant.Type.Int || !cue.TryGetValue("tint_first", out var first) ||
                first.VariantType != Variant.Type.Color || !cue.TryGetValue("tint_last", out var last) ||
                last.VariantType != Variant.Type.Color) return null;
            tintVariation = new RandomTint(unchecked((ulong)tintSeed.AsInt64()), first.AsColor(), last.AsColor(),
                cue.GetValueOrDefault("tint_independent", false).AsBool());
            if (!tintVariation.Value.Valid) return null;
        }
        RandomOffset? offsetVariation = null;
        if (cue.TryGetValue("random_offset_seed", out var offsetSeed))
        {
            if (offsetSeed.VariantType != Variant.Type.Int || !cue.TryGetValue("random_offset_first", out var firstOffset) ||
                firstOffset.VariantType != Variant.Type.Vector3 || !cue.TryGetValue("random_offset_last", out var lastOffset) ||
                lastOffset.VariantType != Variant.Type.Vector3) return null;
            offsetVariation = new RandomOffset(unchecked((ulong)offsetSeed.AsInt64()), firstOffset.AsVector3(), lastOffset.AsVector3(),
                cue.GetValueOrDefault("random_offset_shape", 0).AsInt32());
            if (!offsetVariation.Value.Valid) return null;
        }
        RandomAmount? variation = null;
        if (cue.TryGetValue("variation_seed", out var seed))
        {
            if (seed.VariantType != Variant.Type.Int || !cue.TryGetValue("variation_range", out var range) ||
                range.VariantType != Variant.Type.PackedFloat64Array || range.AsFloat64Array() is not [double low, double high]) return null;
            variation = new RandomAmount(unchecked((ulong)seed.AsInt64()), low, high,
                cue.GetValueOrDefault("variation_levels", 0).AsInt32());
            if (!variation.Value.Valid) return null;
        }
        var direction = (DirectionSource)cue.GetValueOrDefault("impact_direction", 0).AsInt32();
        if (direction is not (DirectionSource.Authored or DirectionSource.Normal or DirectionSource.Velocity or DirectionSource.Random or DirectionSource.ReflectedVelocity or DirectionSource.VelocityWithSpeed) ||
            direction is DirectionSource.Normal or DirectionSource.Velocity or DirectionSource.ReflectedVelocity or DirectionSource.VelocityWithSpeed && !trigger.HasValue) return null;
        RandomCone? cone = null;
        if (direction == DirectionSource.Random)
        {
            if (!cue.TryGetValue("direction_seed", out var coneSeed) || coneSeed.VariantType != Variant.Type.Int ||
                !cue.TryGetValue("direction_cone", out var parameters) || parameters.VariantType != Variant.Type.PackedFloat32Array ||
                parameters.AsFloat32Array() is not [float x, float y, float z, float cosine]) return null;
            cone = new RandomCone(unchecked((ulong)coneSeed.AsInt64()), new Vector3(x, y, z), cosine);
            if (!cone.Value.Valid) return null;
        }
        EventNumberProgram? eventAmount = null;
        if (cue.TryGetValue("event_amount", out var rawAmount))
        {
            if (rawAmount.VariantType != Variant.Type.PackedFloat64Array ||
                (eventAmount = EventNumberProgram.Read(rawAmount.AsFloat64Array())) == null) return null;
        }
        EventTupleProgram? eventOffset = null, eventTint = null, eventHeading = null;
        if (cue.TryGetValue("event_offset", out var rawOffset) && (eventOffset = EventTupleProgram.Read(rawOffset, 3)) == null) return null;
        if (cue.TryGetValue("event_tint", out var rawTint) && (eventTint = EventTupleProgram.Read(rawTint, 4)) == null) return null;
        if (cue.TryGetValue("event_heading", out var rawHeading) && (eventHeading = EventTupleProgram.Read(rawHeading, 3)) == null) return null;
        EventCondition[]? conditions = null;
        if (cue.TryGetValue("event_conditions", out var rawConditions))
        {
            if (rawConditions.VariantType != Variant.Type.Array) return null;
            using var dataConditions = rawConditions.AsGodotArray();
            if (dataConditions.Count is < 1 or > MaximumLinkedNodes) return null;
            conditions = new EventCondition[dataConditions.Count];
            int instructions = 0;
            for (int slot = 0; slot < conditions.Length; slot++)
            {
                if (dataConditions[slot].VariantType != Variant.Type.Dictionary) return null;
                using var item = dataConditions[slot].AsGodotDictionary();
                if (!item.TryGetValue("program", out var rawProgram) || rawProgram.VariantType != Variant.Type.PackedFloat64Array ||
                    EventNumberProgram.Read(rawProgram.AsFloat64Array()) is not { } program ||
                    !item.TryGetValue("accepted", out var accepted) || accepted.VariantType != Variant.Type.Bool ||
                    (instructions += program.Count) > EventNumberProgram.MaximumConditionInstructions) return null;
                if (!item.TryGetValue("stage", out var rawStage) || rawStage.VariantType != Variant.Type.PackedFloat64Array ||
                    EventStage.Read(rawStage.AsFloat64Array()) is not { } stage) return null;
                conditions[slot] = new EventCondition(program, accepted.AsBool(), stage);
            }
        }
        StateCheck[]? checks = null;
        if (cue.TryGetValue("state_checks", out var rawChecks))
        {
            if (rawChecks.VariantType != Variant.Type.PackedInt32Array) return null;
            var packed = rawChecks.AsInt32Array();
            if (packed.Length == 0 || packed.Length > 128 || packed.Length % 2 != 0) return null;
            checks = new StateCheck[packed.Length / 2];
            int previous = -1;
            for (int i = 0; i < checks.Length; i++)
            {
                int plan = packed[2 * i], route = packed[2 * i + 1];
                if (plan <= previous || plan >= plans.Count || route < 0 || route >= plans[plan].Inputs.Length) return null;
                checks[i] = new StateCheck(plan, route);
                previous = plan;
            }
        }
        return new Cue(time, interval, count, duration, trigger, amount, localOffset, mapping, gates, tint, variation, direction, cone,
            TintVariation: tintVariation, OffsetVariation: offsetVariation, EventAmount: eventAmount, EventConditions: conditions,
            EventOffset: eventOffset, EventTint: eventTint, EventHeading: eventHeading, StateChecks: checks);
    }
}
