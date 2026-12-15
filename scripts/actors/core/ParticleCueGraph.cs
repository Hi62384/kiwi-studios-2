using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

internal sealed partial class ParticleCueGraph
{
    internal const int MaximumNodes = 64;
    // A linked graph has the highest input count, including its resource connection.
    internal const int MaximumEdges = MaximumNodes * 18;
    internal const int NativeSubEmitterKind = 7;
    internal const int LinkedGraphKind = 8, GraphInputKind = 9, GraphOutputKind = 10,
        SecondsInputKind = 11, SecondsOutputKind = 12, ScalarKind = 13, MathKind = 14,
        TimeScaleKind = 15, CompareKind = 16, BranchKind = 17, ClampKind = 18,
        CombineVectorKind = 19, SplitVectorKind = 20, VectorMathKind = 21, ScaleVectorKind = 22,
        EventEnergyKind = 23, ProbabilityGateKind = 24, ColorKind = 25, MixColorKind = 26, RandomAmountKind = 27,
        EventDirectionKind = 28, RandomDirectionKind = 29, GradientSampleKind = 30, CurveSampleKind = 31,
        RemapKind = 32, DistanceFalloffKind = 33, TimeCurveKind = 34, MergeEventsKind = 35,
        InterpolateKind = 36, VectorMeasureKind = 37, RotateVectorKind = 38, ImpactSpeedGateKind = 39,
        ComposeTransformKind = 40, TransformVectorKind = 41, EventRerouteKind = 42, LastRerouteKind = 51, RandomTintKind = 52, RandomTintRerouteKind = 53,
        TintInputKind = 54, TintOutputKind = 55, RandomOffsetKind = 56, RandomOffsetRerouteKind = 57,
        OffsetInputKind = 58, OffsetOutputKind = 59, AmountInputKind = 60, AmountOutputKind = 61,
        NumberInputKind = 62, NumberOutputKind = 63, VectorInputKind = 64, VectorOutputKind = 65,
        ColorInputKind = 66, ColorOutputKind = 67, BooleanInputKind = 68, BooleanOutputKind = 69,
        DirectionInputKind = 70, DirectionOutputKind = 71, TransformInputKind = 72, TransformOutputKind = 73,
        EnergyInputKind = 74, EnergyOutputKind = 75, BooleanLogicKind = 76, SelectNumberKind = 77,
        SelectVectorKind = 78, SelectColorKind = 79, SelectSecondsKind = 80, SelectTransformKind = 81,
        SelectDirectionKind = 82, SelectEnergyKind = 83,
        SelectAmountVariationKind = 84, SelectTintVariationKind = 85, SelectOffsetVariationKind = 86,
        EventValueKind = 87, EventMathKind = 88, EventBranchKind = 89, EventNumberRerouteKind = 90,
        EventNumberInputKind = 91, EventNumberOutputKind = 92, EventVectorKind = 93, EventColorKind = 94,
        EventVectorRerouteKind = 95, EventColorRerouteKind = 96, EventVectorInputKind = 97, EventVectorOutputKind = 98,
        EventColorInputKind = 99, EventColorOutputKind = 100, StaticToEventNumberKind = 101,
        SplitEventVectorKind = 102, SplitEventColorKind = 103,
        OnceKind = 104, CooldownKind = 105, CounterKind = 106, RateLimitKind = 107,
        ActorReferenceKind = 108, EmitterReferenceKind = 109, ActorRerouteKind = 110,
        EmitterRerouteKind = 111, TransformEventVectorKind = 112, GraphResourceReferenceKind = 113, ResourceRerouteKind = 114,
        EventCurveKind = 115, EventRemapKind = 116, EventRandomNumberKind = 117,
        EventRandomVectorKind = 118, EventRandomColorKind = 119,
        EventVectorMathKind = 120, EventVectorMeasureKind = 121, EventColorMathKind = 122,
        EventSelectNumberKind = 123, EventSelectVectorKind = 124, EventSelectColorKind = 125,
        StaticToEventVectorKind = 126, StaticToEventColorKind = 127, EventGradientKind = 128,
        MaterialGateKind = 129, EventWeightedChoiceKind = 130,
        IntegerKind = 131, NumberToIntegerKind = 132, IntegerToNumberKind = 133, IntegerRerouteKind = 134,
        CombineVector2Kind = 135, SplitVector2Kind = 136, Vector2ToVector3Kind = 137, Vector3ToVector2Kind = 138,
        Vector2RerouteKind = 139, IntegerInputKind = 140, IntegerOutputKind = 141,
        Vector2InputKind = 142, Vector2OutputKind = 143,
        EventActorReferenceKind = 144, EventResourceReferenceKind = 145,
        EventActorMatchesKind = 146, EventResourceMatchesKind = 147,
        MaximumLinkedNodes = 512;
    internal const int IntegerPort = 19, Vector2Port = 20, EventActorPort = 21, EventResourcePort = 22;
    internal static readonly string[] Names = { "Clip start", "Delay", "Repeat", "Emit", "Seconds", "Gate", "Scene event",
        "GPU Sub-emitter", "Linked subgraph", "Subgraph event input", "Subgraph event output",
        "Subgraph seconds input", "Subgraph seconds output", "Number", "Math", "Scale time", "Compare", "Branch", "Clamp",
        "Combine Vector3", "Split Vector3", "Vector Math", "Scale Vector3", "Remap Event Energy", "Probability Gate",
        "Color", "Mix Colors", "Random Event Amount", "Impact Direction", "Random Direction", "Sample Gradient",
        "Evaluate Curve", "Remap Value", "Distance Falloff", "Time Curve", "Merge Events",
        "Interpolate", "Measure Vector", "Rotate Vector", "Impact Speed Gate", "Compose Transform", "Transform Vector",
        "Reroute Event", "Reroute Seconds", "Reroute Number", "Reroute Boolean", "Reroute Vector3",
        "Reroute Event Energy", "Reroute Color", "Reroute Random Amount", "Reroute Direction", "Reroute Transform", "Random Tint", "Reroute Random Tint", "Subgraph random tint input", "Subgraph random tint output", "Random Offset", "Reroute Random Offset", "Subgraph random offset input", "Subgraph random offset output", "Subgraph random amount input", "Subgraph random amount output", "Subgraph number input", "Subgraph number output", "Subgraph vector input", "Subgraph vector output", "Subgraph color input", "Subgraph color output", "Subgraph boolean input", "Subgraph boolean output", "Subgraph direction input", "Subgraph direction output", "Subgraph transform input", "Subgraph transform output", "Subgraph energy input", "Subgraph energy output", "Boolean Logic", "Select Number", "Select Vector3", "Select Color", "Select Seconds", "Select Transform", "Select Direction", "Select Event Energy", "Select Random Amount", "Select Random Tint", "Select Random Offset",
        "Event Value", "Event Math", "Event Branch", "Reroute Event Number", "Subgraph event number input", "Subgraph event number output",
        "Combine Event Vector", "Combine Event Color", "Reroute Event Vector", "Reroute Event Color",
        "Subgraph event vector input", "Subgraph event vector output", "Subgraph event color input", "Subgraph event color output",
        "Number to Event Number", "Split Event Vector", "Split Event Color", "Once", "Cooldown", "Counter", "Rate Limit", "Actor Reference", "Emitter Reference",
        "Reroute Actor", "Reroute Emitter", "Transform Event Vector", "VFX Graph Resource", "Reroute Resource", "Evaluate Event Curve", "Remap Event Value", "Random Event Number Range", "Random Event Vector Range", "Random Event Color Range", "Event Vector Math", "Measure Event Vector", "Event Color Math", "Select Per-event Number", "Select Per-event Vector", "Select Per-event Color", "Vector to Event Vector", "Color to Event Color", "Sample Event Gradient", "Material Event Gate", "Weighted Event Number Choice",
        "Integer", "Number to Integer", "Integer to Number", "Reroute Integer",
        "Combine Vector2", "Split Vector2", "Vector2 to Vector3", "Vector3 to Vector2", "Reroute Vector2",
        "Subgraph integer input", "Subgraph integer output", "Subgraph Vector2 input", "Subgraph Vector2 output",
        "Event Source Actor", "Event Resource", "Event Actor Matches", "Event Resource Matches" };
    internal static readonly string[] MathOperations = { "Add", "Subtract", "Multiply", "Divide", "Minimum", "Maximum", "Power", "Absolute A",
        "Modulo", "Square root A", "Natural logarithm A", "Sine A (radians)", "Cosine A (radians)", "Floor A", "Ceiling A", "Round A",
        "Tangent A (radians)", "Arctangent2 A, B (radians)", "Exponential A", "Fractional part A", "Sign A",
        "Wrap A by B", "Ping-pong A by B", "Step at B", "Smoothstep A (0–1)", "Degrees to radians", "Radians to degrees" };
    internal static readonly string[] CompareOperations = { "Less than", "At most", "Greater than", "At least", "Equals", "Differs" };
    // Append operations to preserve serialized indices in existing graphs.
    internal static readonly string[] VectorOperations = { "Add", "Subtract", "Cross product", "Normalize A", "Direction A to B",
        "Multiply components", "Minimum components", "Maximum components", "Project A onto B", "Reflect A across B",
        "Divide components", "Absolute A", "Negate A", "Slide A along B", "Limit A by length of B",
        "Floor components of A", "Ceiling components of A", "Round components of A", "Sign of A" };
    internal static readonly string[] VectorMeasurements = { "Length of A", "Distance A to B", "Dot product",
        "Length squared of A", "Distance squared A to B", "Angle A to B (degrees)" };
    internal static readonly string[] EventVectorOperations = { "Add", "Subtract", "Multiply components", "Divide components",
        "Cross product", "Normalize A", "Scale A", "Mix A and B", "Minimum components", "Maximum components",
        "Reflect A across B", "Project A onto B", "Slide A along B", "Negate A", "Absolute A",
        "Floor components", "Ceiling components", "Round components", "Sign of A" };
    internal static readonly string[] EventColorOperations = { "Mix colors", "Multiply RGBA", "Add RGBA", "Subtract RGBA" };
    internal readonly record struct SpeedRange(double Minimum, double Maximum)
    {
        internal bool Valid => double.IsFinite(Minimum) && double.IsFinite(Maximum) && Minimum >= 0 &&
            (Maximum == -1 || Maximum >= Minimum);
        internal bool Accepts(double? speed) => speed is { } value && double.IsFinite(value) &&
            value >= Minimum && (Maximum < 0 || value <= Maximum);
    }

    internal readonly record struct Source(string Actor, string Kind, double MinimumEnergy, bool UsePosition,
        double MaximumEnergy = -1, SpeedRange? Speed = null, string PropertyPath = "", MaterialFilter? Material = null)
    {
        internal bool Accepts(double energy) => double.IsFinite(energy) && energy >= MinimumEnergy &&
            (MaximumEnergy < 0 || energy <= MaximumEnergy);
        internal bool Accepts(SceneCue cue) => Accepts(cue.Energy) &&
            (Speed is not { } speed || speed.Accepts(cue.ImpactSpeed)) &&
            (Material is not { } material || material.Accepts(cue.Info?.Material));
    }
    // Append new values so existing baked graphs retain their serialized meaning.
    internal enum DirectionSource { Authored, Normal, Velocity, Random, ReflectedVelocity, VelocityWithSpeed }
    internal readonly record struct SceneEventInfo(string Id, string Actor, string Fragment, string Kind, long? Seed,
        SceneMaterial? Material = null);
    internal readonly record struct SceneCue(double Time, Vector3 Point, double Energy = 0,
        Vector3? Normal = null, Vector3? Velocity = null, double? Speed = null, Vector3? ImpactVelocity = null,
        SceneEventInfo? Info = null, SceneEventPayload? Payload = null)
    {
        internal double? ImpactSpeed => Speed ?? (double?)((ImpactVelocity ?? Velocity)?.Length());
    }
    internal readonly record struct CueInspection(double Start, double Duration, Vector3? Position, float Amount,
        Vector3? Offset, Color? Tint, Vector3? Direction, CuePath? Path, Source? Trigger, SceneCue? Event);
    internal readonly record struct SceneQuery(Source Source, double Earliest, double Latest, bool LatestOnly);
    internal readonly record struct WaveWindow(int Route, double Start, double Lifetime, float Amount,
        Vector3? Position, Vector3 Offset, string EventId, Color? Tint = null, Vector3? Direction = null, Vector3? ProjectionPoint = null,
        Vector3? InheritedVelocity = null);

    // Impulses need every wave intersecting the step, including one ending within it.
    internal bool TryWaveWindows(string id, double before, double after, double startOffset, double lifetime,
        Func<SceneQuery, IReadOnlyList<SceneCue>>? sceneEvents, List<WaveWindow> windows)
    {
        windows.Clear();
        if (!_emitters.TryGetValue(id, out var cues)) return false;
        if (!double.IsFinite(before) || !double.IsFinite(after) || after < before ||
            !double.IsFinite(startOffset) || !double.IsFinite(lifetime) || lifetime <= 0) return true;
        var state = _statePlans.Count == 0 ? null : new StateEvaluation(this, sceneEvents, after - startOffset);
        const int maxWindows = 128;
        double oldest = double.NegativeInfinity;
        static int CompareWindow(WaveWindow a, WaveWindow b)
        {
            int order = a.Start.CompareTo(b.Start);
            if (order == 0) order = a.Route.CompareTo(b.Route);
            return order != 0 ? order : string.CompareOrdinal(a.EventId, b.EventId);
        }
        void Keep(WaveWindow candidate)
        {
            if (windows.Count < maxWindows) windows.Add(candidate);
            else
            {
                int first = 0;
                for (int i = 1; i < windows.Count; i++) if (CompareWindow(windows[i], windows[first]) < 0) first = i;
                if (CompareWindow(candidate, windows[first]) <= 0) return;
                windows[first] = candidate;
            }
            if (windows.Count == maxWindows)
            {
                oldest = windows[0].Start;
                for (int i = 1; i < windows.Count; i++) oldest = Math.Min(oldest, windows[i].Start);
            }
        }
        for (int route = 0; route < cues.Length; route++)
        {
            var cue = cues[route];
            double duration = cue.Duration < 0 ? lifetime : Math.Min(lifetime, cue.Duration);
            if (!double.IsFinite(duration) || duration <= 0 || !double.IsFinite(cue.Time) ||
                !double.IsFinite(cue.Interval) || cue.Interval < 0 || cue.Count <= 0) continue;

            void Include(double origin, SceneCue? entry, bool usePosition)
            {
                double baseTime = origin + cue.Time + startOffset;
                if (!double.IsFinite(baseTime) || baseTime > after) return;
                float level = cue.Amount;
                if (entry is { } context && cue.Energy is { } mapping)
                    level *= mapping.Evaluate(mapping.UseSpeed ? context.ImpactSpeed ?? double.NaN : context.Energy);
                if (!float.IsFinite(level) || level <= 0) return;
                int last = cue.Interval > 0 ? (int)Math.Min(cue.Count - 1, Math.Floor((after - baseTime) / cue.Interval)) : 0;
                for (int repeat = last; repeat >= 0; repeat--)
                {
                    double eventTime = origin + cue.Time + cue.Interval * repeat;
                    double start = eventTime + startOffset;
                    if (start + duration <= before) break;
                    // Repetitions are visited newest first. Once all retained
                    // windows are newer, older repetitions cannot displace one.
                    if (windows.Count == maxWindows && start < oldest) break;
                    if (state != null && !state.Accepts(cue, origin, repeat, entry)) continue;
                    float ratio = level * cue.EventFactor(eventTime, repeat, entry, origin);
                    if (!float.IsFinite(ratio) || ratio <= 0) continue;
                    var tint = cue.TintAt(eventTime, repeat, entry);
                    var offset = cue.OffsetAt(eventTime, repeat, entry) ?? Vector3.Zero;
                    var direction = cue.DirectionAt(eventTime, repeat, entry);
                    Keep(new WaveWindow(route, start, duration, ratio, usePosition ? entry?.Point : null,
                        offset, entry?.Info?.Id ?? "", tint, direction, entry?.Point));
                }
            }

            if (cue.Trigger is not { } source) Include(0, null, false);
            else if (sceneEvents != null)
            {
                if(cue.Energy is { UseSpeed:true } && source.Speed==null)
                    source=source with { Speed=new SpeedRange(0,-1) };
                double earliest = before - startOffset - cue.Time - duration - cue.Interval * (cue.Count - 1);
                double latest = after - startOffset - cue.Time;
                if (!double.IsFinite(earliest) || !double.IsFinite(latest) || earliest > latest) continue;
                HashSet<StateOccurrence>? seen = cue.StateChecks != null ? new() : null;
                foreach (var entry in sceneEvents(new SceneQuery(source, earliest, latest, false)))
                {
                    if (seen != null && !seen.Add(StateKey(route, entry.Time, 0, entry))) continue;
                    if (!source.Accepts(entry)) continue;
                    Include(entry.Time, entry, source.UsePosition);
                }
            }
        }
        windows.Sort(CompareWindow);
        return true;
    }
    internal readonly record struct EnergyMapping(double Minimum, double Maximum, double Exponent, float[]? Response = null,
        bool UseSpeed = false)
    {
        internal const int ResponseSamples = 257;
        internal bool Valid => double.IsFinite(Minimum) && double.IsFinite(Maximum) &&
            Minimum >= 0 && Maximum > Minimum && Maximum <= 1e12 && Exponent is >= .05 and <= 8 &&
            (Response == null || Response.Length == ResponseSamples && Response.All(sample => sample is >= 0 and <= 1));
        internal float Evaluate(double value)
        {
            if (!double.IsFinite(value)) return 0;
            var fraction = Math.Clamp((value - Minimum) / (Maximum - Minimum), 0, 1);
            if (Response == null) return (float)Math.Pow(fraction, Exponent);
            double position = fraction * (ResponseSamples - 1);
            int index = Math.Min(ResponseSamples - 2, (int)position);
            return Mathf.Lerp(Response[index], Response[index + 1], (float)(position - index));
        }
    }
    internal readonly record struct ProbabilityGate(ulong Seed, double Chance, EventStage? Stage = null)
    {
        internal bool Accepts(double occurrence, int repetition, SceneEventInfo? context = null, double? origin = null) =>
            EventRandom(Seed ^ ContextSeed(context), Stage is { } stage && origin.HasValue ? stage.Occurrence(origin.Value, repetition) : occurrence,
                Stage?.Repetition(repetition) ?? repetition) < Chance;
    }

    internal readonly record struct RandomAmount(ulong Seed, double Minimum, double Maximum, int Levels = 0)
    {
        internal bool Valid => Minimum is >= 0 and <= 1 && Maximum is >= 0 and <= 1 && Minimum <= Maximum &&
            (Levels == 0 || Levels is >= 2 and <= 256);
        internal float Evaluate(double occurrence, int repetition, SceneEventInfo? context = null)
        {
            double sample = EventRandom(Seed ^ ContextSeed(context), occurrence, repetition);
            if (Levels >= 2) sample = Math.Min(Levels - 1, (int)(sample * Levels)) / (double)(Levels - 1);
            return (float)(Minimum + (Maximum - Minimum) * sample);
        }
    }

    internal readonly record struct RandomTint(ulong Seed, Color First, Color Last, bool Independent = false)
    {
        internal bool Valid => ValidTint(First) && ValidTint(Last);
        internal Color Evaluate(double occurrence, int repetition, SceneEventInfo? context = null)
        {
            ulong seed = Seed ^ ContextSeed(context);
            float Sample(ulong salt) => (float)EventRandom(seed ^ salt, occurrence, repetition);
            if (!Independent) return First.Lerp(Last, Sample(0));
            return new Color(Mathf.Lerp(First.R, Last.R, Sample(0)),
                Mathf.Lerp(First.G, Last.G, Sample(0xAEF17502108EF2D9UL)),
                Mathf.Lerp(First.B, Last.B, Sample(0x9E3779B97F4A7C15UL)),
                Mathf.Lerp(First.A, Last.A, Sample(0xD1B54A32D192ED03UL)));
        }
    }

    internal readonly record struct RandomOffset(ulong Seed, Vector3 First, Vector3 Last, int Shape = 0)
    {
        internal bool Valid => First.IsFinite() && Last.IsFinite() &&
            First.LengthSquared() <= 3e10f && Last.LengthSquared() <= 3e10f && Shape is >= 0 and <= 5;
        internal Vector3 Evaluate(double occurrence, int repetition, SceneEventInfo? context = null)
        {
            ulong seed = Seed ^ ContextSeed(context);
            double a = EventRandom(seed, occurrence, repetition);
            double b = EventRandom(seed ^ 0xAEF17502108EF2D9UL, occurrence, repetition);
            double c = EventRandom(seed ^ 0x9E3779B97F4A7C15UL, occurrence, repetition);
            if (Shape == 0) return new Vector3(Mathf.Lerp(First.X, Last.X, (float)a),
                Mathf.Lerp(First.Y, Last.Y, (float)b), Mathf.Lerp(First.Z, Last.Z, (float)c));
            var center = (First + Last) * .5f;
            var extent = (Last - First).Abs() * .5f;
            if (Shape == 5)
            {
                // Select faces in proportion to their area, then sample the
                // selected face uniformly, including degenerate flat boxes.
                double xArea = (double)extent.Y * extent.Z, yArea = (double)extent.X * extent.Z, zArea = (double)extent.X * extent.Y;
                double total = 2 * (xArea + yArea + zArea);
                if (!(total > 0)) return center;
                double selected = a * total;
                Vector3 point = new((float)(2 * b - 1) * extent.X, (float)(2 * c - 1) * extent.Y, 0);
                if (selected < 2 * xArea)
                    point = new Vector3(selected < xArea ? -extent.X : extent.X, (float)(2 * b - 1) * extent.Y, (float)(2 * c - 1) * extent.Z);
                else if ((selected -= 2 * xArea) < 2 * yArea)
                    point = new Vector3((float)(2 * b - 1) * extent.X, selected < yArea ? -extent.Y : extent.Y, (float)(2 * c - 1) * extent.Z);
                else
                {
                    selected -= 2 * yArea;
                    point.Z = selected < zArea ? -extent.Z : extent.Z;
                }
                return center + point;
            }
            double angle = Math.Tau * a;
            if (Shape is 2 or 4)
            {
                float radius = Shape == 4 ? 1 : (float)Math.Sqrt(b);
                return center + new Vector3((float)Math.Cos(angle) * radius * extent.X,
                    (float)Math.Sin(angle) * radius * extent.Y, 0);
            }
            double z = 2 * b - 1, ring = Math.Sqrt(Math.Max(0, 1 - z * z)), volume = Shape == 3 ? 1 : Math.Pow(c, 1.0 / 3);
            return center + new Vector3((float)(Math.Cos(angle) * ring * volume) * extent.X,
                (float)(Math.Sin(angle) * ring * volume) * extent.Y, (float)(z * volume) * extent.Z);
        }
    }

    internal readonly record struct RandomCone(ulong Seed, Vector3 Axis, float Cosine)
    {
        internal bool Valid => Axis.IsFinite() && !Axis.IsZeroApprox() && float.IsFinite(Axis.LengthSquared()) && Cosine is >= -1 and <= 1;

        internal Vector3 Sample(double occurrence, int repetition, SceneEventInfo? context = null)
        {
            ulong seed = Seed ^ ContextSeed(context);
            float y = Mathf.Lerp(Cosine, 1, (float)EventRandom(seed, occurrence, repetition));
            float angle = (float)(Math.Tau * EventRandom(seed ^ 0xE1B387A45720C92DUL, occurrence, repetition));
            float radius = Mathf.Sqrt(Math.Max(0, 1 - y * y));
            var point = new Vector3(radius * Mathf.Cos(angle), y, radius * Mathf.Sin(angle));
            return new Quaternion(Vector3.Up, Axis.Normalized()) * point;
        }
    }

    private static ulong SeedFor(string id, long seed)
    {
        unchecked
        {
            ulong hash = (ulong)seed ^ 0xcbf29ce484222325UL;
            foreach (char value in id) hash = (hash ^ value) * 0x100000001b3UL;
            return hash;
        }
    }

    private static ulong ContextSeed(SceneEventInfo? context)
    {
        if (context is not { } entry || string.IsNullOrEmpty(entry.Id) && !entry.Seed.HasValue) return 0;
        return SeedFor(entry.Actor + "\u001f" + entry.Id + "\u001f" + entry.Fragment + "\u001f" + entry.Kind,
            entry.Seed ?? 0);
    }

    private static double EventRandom(ulong seed, double occurrence, int repetition)
    {
        unchecked
        {
            ulong hash = (ulong)BitConverter.DoubleToInt64Bits(occurrence) + seed + (ulong)repetition * 0x9E3779B97F4A7C15UL;
            hash = (hash ^ (hash >> 30)) * 0xBF58476D1CE4E5B9UL;
            hash = (hash ^ (hash >> 27)) * 0x94D049BB133111EBUL;
            hash ^= hash >> 31;
            return (hash >> 11) * (1.0 / (1UL << 53));
        }
    }

    internal readonly record struct Edge(string From, int Output, string To, int Input)
    {
        public Settings ToData() => new() { ["from"] = From, ["output"] = Output, ["to"] = To, ["input"] = Input };
    }

    internal sealed record CuePath(Edge Edge, CuePath? Previous);

    internal readonly record struct Cue(double Time, double Interval = 0, int Count = 1, double Duration = -1,
        Source? Trigger = null, float Amount = 1, Vector3? LocalOffset = null, EnergyMapping? Energy = null,
        ProbabilityGate[]? Gates = null, Color? Tint = null, RandomAmount? Variation = null,
        DirectionSource Direction = DirectionSource.Authored, RandomCone? Cone = null, CuePath? Path = null, RandomTint? TintVariation = null,
        RandomOffset? OffsetVariation = null, EventNumberProgram? EventAmount = null, EventCondition[]? EventConditions = null,
        EventTupleProgram? EventOffset = null, EventTupleProgram? EventTint = null, EventTupleProgram? EventHeading = null, StateCheck[]? StateChecks = null)
    {
        internal EventStage Stage => new(Time, Interval, Count);
        internal float EventFactor(double occurrence, int repetition, SceneCue? context, double? origin = null)
        {
            if (Gates != null)
                foreach (var gate in Gates)
                    if (!gate.Accepts(occurrence, repetition, context?.Info, origin ?? occurrence - Time - Interval * repetition)) return 0;
            if (EventConditions != null)
                foreach (var condition in EventConditions)
                    if (!condition.Matches(occurrence, repetition, context, origin ?? occurrence - Time - Interval * repetition)) return 0;
            double factor = EventAmount?.Evaluate(occurrence, repetition, context) ?? 1;
            if (!double.IsFinite(factor) || factor <= 0) return 0;
            if (Variation is { } variation) factor = Math.Clamp(factor, 0, 1) * variation.Evaluate(occurrence, repetition, context?.Info);
            return (float)Math.Clamp(factor, 0, 1);
        }

        internal Vector3? OffsetAt(double at, int repetition, SceneCue? scene)
        {
            Vector3? value = LocalOffset;
            if (OffsetVariation is { } random) value = (value ?? Vector3.Zero) + random.Evaluate(at, repetition, scene?.Info);
            if (EventOffset?.VectorAt(at, repetition, scene) is { } offset) value = (value ?? Vector3.Zero) + offset;
            return value;
        }
        internal Color? TintAt(double at, int repetition, SceneCue? scene)
        {
            Color? value = Tint;
            if (TintVariation is { } random)
            {
                var sampled = random.Evaluate(at, repetition, scene?.Info);
                value = value is { } authored ? authored * sampled : sampled;
            }
            if (EventTint?.ColorAt(at, repetition, scene) is { } tint)
                value = value is { } authored ? authored * tint : tint;
            return value;
        }
        internal Vector3? DirectionAt(double at, int repetition, SceneCue? scene)
        {
            if (EventHeading?.VectorAt(at, repetition, scene) is { } vector && !vector.IsZeroApprox())
                return vector.Normalized();
            return Direction switch
            {
                DirectionSource.Normal => scene?.Normal,
                DirectionSource.Velocity => scene?.Velocity,
                DirectionSource.ReflectedVelocity => ReflectImpact(scene),
                DirectionSource.VelocityWithSpeed => scene?.ImpactVelocity,
                DirectionSource.Random => Cone?.Sample(at, repetition, scene?.Info),
                _ => null
            };
        }

        public double Latest(double time, double origin, out int repetition, SceneEventInfo? context = null)
        {
            repetition = 0;
            if (time < Time) return double.NegativeInfinity;
            int step = Interval <= 0 ? 0 : (int)Math.Min(Count - 1, Math.Floor((time - Time) / Interval));
            if (Gates is not { Length: > 0 })
            {
                repetition = step;
                return Time + Interval * step;
            }
            for (; step >= 0; step--)
            {
                double occurrence = Time + Interval * step;
                if (Duration >= 0 && time >= occurrence + Duration) break;
                bool accepted = true;
                foreach (var gate in Gates)
                    if (!gate.Accepts(origin + occurrence, step, context, origin)) { accepted = false; break; }
                if (accepted)
                {
                    repetition = step;
                    return occurrence;
                }
            }
            return double.NegativeInfinity;
        }
    }

    private readonly Dictionary<string, Cue[]> _emitters = new(StringComparer.Ordinal);
    private Cue[] _output = [];
    private double? _secondsOutput;
    private RandomTint? _tintOutput;
    private RandomOffset? _offsetOutput;
    private RandomAmount? _amountOutput;
    private double? _numberOutput;
    private Vector3? _vectorOutput;
    private Color? _colorOutput;
    private bool? _booleanOutput;
    private (DirectionSource Source, RandomCone? Cone)? _directionOutput;
    private Transform3D? _transformOutput;
    private EnergyMapping? _energyOutput;
    private int? _integerOutput;
    private Vector2? _vector2Output;
    private EventNumberProgram? _eventNumberOutput;
    private EventTupleProgram? _eventVectorOutput, _eventColorOutput;

    internal static bool IsReroute(int kind) => kind is >= EventRerouteKind and <= LastRerouteKind || kind is RandomTintRerouteKind or RandomOffsetRerouteKind or EventNumberRerouteKind or EventVectorRerouteKind or EventColorRerouteKind or ActorRerouteKind or EmitterRerouteKind or ResourceRerouteKind or IntegerRerouteKind or Vector2RerouteKind;

    internal static int InputType(int kind, int port) => (kind, port) switch
    {
        (ResourceRerouteKind, 0) or (LinkedGraphKind, 15) or (EventResourceMatchesKind, 1) => 18,
        (EventActorMatchesKind, 0) => EventActorPort,
        (EventActorMatchesKind, 1) => 16,
        (EventResourceMatchesKind, 0) => EventResourcePort,
        (IntegerToNumberKind or IntegerRerouteKind or IntegerOutputKind, 0) or
            (2 or RateLimitKind, 2) or (CounterKind, 1) or (LinkedGraphKind, 16) => IntegerPort,
        (SplitVector2Kind or Vector2RerouteKind or Vector2OutputKind or Vector2ToVector3Kind, 0) or
            (LinkedGraphKind, 17) => Vector2Port,
        (NumberToIntegerKind, 0) or (CombineVector2Kind, 0 or 1) or (Vector2ToVector3Kind, 1) => 3,
        (Vector3ToVector2Kind, 0) => 5,
        (EventWeightedChoiceKind, >= 0 and <= 7) => 13,
        (EventCurveKind, 0) or (EventRemapKind, >= 0 and <= 4) or (EventRandomNumberKind, 0 or 1) => 13,
        (EventRandomVectorKind, 0 or 1) => 14,
        (EventRandomColorKind or EventColorMathKind, 0 or 1) => 15,
        (EventVectorMathKind or EventVectorMeasureKind, 0 or 1) => 14,
        (EventVectorMathKind or EventColorMathKind, 2) => 13,
        (EventSelectNumberKind, 0 or 1 or 2) or (EventSelectVectorKind or EventSelectColorKind or EventGradientKind, 0) => 13,
        (EventSelectVectorKind, 1 or 2) => 14,
        (EventSelectColorKind, 1 or 2) => 15,
        (StaticToEventVectorKind, 0) => 5,
        (StaticToEventColorKind, 0) => 7,
        (ActorRerouteKind, 0) or (6, 0) => 16,
        (EmitterRerouteKind, 0) or (3, 14) or (NativeSubEmitterKind, 0 or 1) => 17,
        (TransformEventVectorKind, 0) => 14,
        (TransformEventVectorKind, 1) => 10,
        (>= EventRerouteKind and <= LastRerouteKind, 0) => kind - EventRerouteKind + 1,
        (EventNumberRerouteKind or EventNumberOutputKind, 0) or (EventMathKind, 0 or 1) or (EventBranchKind, 1)
            or (3, 10) or (LinkedGraphKind, 12) or (EventVectorKind, 0 or 1 or 2) or (EventColorKind, 0 or 1 or 2 or 3) => 13,
        (EventVectorRerouteKind or EventVectorOutputKind or SplitEventVectorKind, 0) or (3, 11 or 13) or (LinkedGraphKind, 13) => 14,
        (EventColorRerouteKind or EventColorOutputKind or SplitEventColorKind, 0) or (3, 12) or (LinkedGraphKind, 14) => 15,
        (StaticToEventNumberKind, 0) => 3,
        (EventBranchKind or OnceKind or CooldownKind or CounterKind or RateLimitKind, 0) => 1,
        (CooldownKind or RateLimitKind, 1) => 2,
        (RandomTintRerouteKind, 0) => 11,
        (TintOutputKind, 0) or (LinkedGraphKind, 2) => 11,
        (RandomOffsetRerouteKind, 0) or (OffsetOutputKind, 0) or (LinkedGraphKind, 3) => 12,
        (AmountOutputKind, 0) or (LinkedGraphKind, 4) => 8,
        (NumberOutputKind, 0) or (LinkedGraphKind, 5) => 3,
        (VectorOutputKind, 0) or (LinkedGraphKind, 6) => 5,
        (ColorOutputKind, 0) or (LinkedGraphKind, 7) => 7,
        (BooleanOutputKind, 0) or (LinkedGraphKind, 8) => 4,
        (DirectionOutputKind, 0) or (LinkedGraphKind, 9) => 9,
        (TransformOutputKind, 0) or (LinkedGraphKind, 10) => 10,
        (EnergyOutputKind, 0) or (LinkedGraphKind, 11) => 6,
        (BooleanLogicKind, 0 or 1) => 4,
        (SelectNumberKind, 0) => 4,
        (SelectNumberKind, 1 or 2) => 3,
        (SelectVectorKind or SelectColorKind, 0) => 4,
        (SelectVectorKind, 1 or 2) => 5,
        (SelectColorKind, 1 or 2) => 7,
        (SelectSecondsKind, 0) => 4,
        (SelectSecondsKind, 1 or 2) => 2,
        (SelectTransformKind, 0) => 4,
        (SelectTransformKind, 1 or 2) => 10,
        (SelectDirectionKind, 0) => 4,
        (SelectDirectionKind, 1 or 2) => 9,
        (SelectEnergyKind, 0) => 4,
        (SelectEnergyKind, 1 or 2) => 6,
        (SelectAmountVariationKind or SelectTintVariationKind or SelectOffsetVariationKind, 0) => 4,
        (SelectAmountVariationKind, 1 or 2) => 8,
        (SelectTintVariationKind, 1 or 2) => 11,
        (SelectOffsetVariationKind, 1 or 2) => 12,
        (MergeEventsKind, 0 or 1) => 1,
        (ImpactSpeedGateKind or MaterialGateKind, 0) => 1,
        (ImpactSpeedGateKind, 1 or 2) => 3,
        (1 or 2 or 3 or 5 or LinkedGraphKind or GraphOutputKind or BranchKind or ProbabilityGateKind, 0) => 1,
        (1 or 2 or 3 or LinkedGraphKind, 1) or (SecondsOutputKind or TimeScaleKind or TimeCurveKind, 0) => 2,
        (MathKind or CompareKind, 0 or 1) or (TimeScaleKind or ScaleVectorKind, 1) or (3, 2) or
            (ClampKind or CombineVectorKind, 0 or 1 or 2) => 3,
        (BranchKind, 1) => 4,
        (3, 3) or (SplitVectorKind or ScaleVectorKind, 0) or (VectorMathKind, 0 or 1) => 5,
        (3, 4) => 6,
        (3, 5) or (MixColorKind, 0 or 1) => 7,
        (MixColorKind, 2) => 3,
        (GradientSampleKind or CurveSampleKind, 0) => 3,
        (RemapKind, >= 0 and <= 4) or (DistanceFalloffKind, >= 0 and <= 3) => 3,
        (InterpolateKind, 0 or 1 or 2) or (RotateVectorKind, 2) => 3,
        (VectorMeasureKind or RotateVectorKind, 0 or 1) => 5,
        (ComposeTransformKind, 0 or 1 or 2) or (TransformVectorKind, 0) => 5,
        (TransformVectorKind, 1) => 10,
        (3, 6) => 8,
        (3, 7) => 9,
        (3, 8) => 11,
        (3, 9) => 12,
        _ => 0
    };
    internal static int OutputType(int kind, int port) => (kind, port) switch
    {
        (GraphResourceReferenceKind or ResourceRerouteKind, 0) => 18,
        (EventActorReferenceKind, 0) => EventActorPort,
        (EventResourceReferenceKind, 0) => EventResourcePort,
        (EventActorMatchesKind or EventResourceMatchesKind, 0) => 13,
        (>= EventActorReferenceKind and <= EventResourceMatchesKind, _) => 0,
        (IntegerKind or NumberToIntegerKind or IntegerRerouteKind or IntegerInputKind, 0) or
            (LinkedGraphKind, 15) => IntegerPort,
        (CombineVector2Kind or Vector3ToVector2Kind or Vector2RerouteKind or Vector2InputKind, 0) or
            (LinkedGraphKind, 16) => Vector2Port,
        (IntegerToNumberKind, 0) or (SplitVector2Kind, 0 or 1) => 3,
        (Vector2ToVector3Kind, 0) => 5,
        (>= IntegerKind and <= Vector2OutputKind, _) => 0,
        (EventCurveKind or EventRemapKind or EventRandomNumberKind or EventWeightedChoiceKind, 0) => 13,
        (EventRandomVectorKind, 0) => 14,
        (EventRandomColorKind or EventColorMathKind, 0) => 15,
        (EventVectorMathKind, 0) => 14,
        (EventVectorMeasureKind, 0) => 13,
        (EventSelectNumberKind, 0) => 13,
        (EventSelectVectorKind or StaticToEventVectorKind, 0) => 14,
        (EventSelectColorKind or StaticToEventColorKind or EventGradientKind, 0) => 15,
        (>= EventCurveKind and <= EventGradientKind, _) => 0,
        (MaterialGateKind, 0) => 1,
        (MaterialGateKind or EventWeightedChoiceKind, _) => 0,
        (ActorReferenceKind or ActorRerouteKind, 0) => 16,
        (EmitterReferenceKind or EmitterRerouteKind, 0) => 17,
        (TransformEventVectorKind, 0) => 14,
        (>= ActorReferenceKind and <= ResourceRerouteKind, _) => 0,
        (>= EventRerouteKind and <= LastRerouteKind, 0) => kind - EventRerouteKind + 1,
        (EventNumberRerouteKind or EventValueKind or EventMathKind or EventNumberInputKind or StaticToEventNumberKind, 0)
            or (LinkedGraphKind, 12) or (SplitEventVectorKind, 0 or 1 or 2) or (SplitEventColorKind, 0 or 1 or 2 or 3) => 13,
        (EventVectorKind or EventVectorRerouteKind or EventVectorInputKind, 0) or (LinkedGraphKind, 13) => 14,
        (EventColorKind or EventColorRerouteKind or EventColorInputKind, 0) or (LinkedGraphKind, 14) => 15,
        (EventBranchKind, 0 or 1) => 1,
        (>= EventValueKind and <= SplitEventColorKind, _) => 0,
        (RandomTintRerouteKind, 0) => 11,
        (RandomTintRerouteKind, _) => 0,
        (TintInputKind, 0) or (LinkedGraphKind, 2) => 11,
        (TintInputKind or TintOutputKind, _) => 0,
        (RandomOffsetRerouteKind, 0) or (OffsetInputKind, 0) or (LinkedGraphKind, 3) => 12,
        (RandomOffsetRerouteKind or OffsetInputKind or OffsetOutputKind, _) => 0,
        (AmountInputKind, 0) or (LinkedGraphKind, 4) => 8,
        (AmountInputKind or AmountOutputKind, _) => 0,
        (NumberInputKind, 0) or (LinkedGraphKind, 5) => 3,
        (NumberInputKind or NumberOutputKind, _) => 0,
        (VectorInputKind, 0) or (LinkedGraphKind, 6) => 5,
        (VectorInputKind or VectorOutputKind, _) => 0,
        (ColorInputKind, 0) or (LinkedGraphKind, 7) => 7,
        (ColorInputKind or ColorOutputKind, _) => 0,
        (BooleanInputKind, 0) or (LinkedGraphKind, 8) => 4,
        (BooleanInputKind or BooleanOutputKind, _) => 0,
        (DirectionInputKind, 0) or (LinkedGraphKind, 9) => 9,
        (DirectionInputKind or DirectionOutputKind, _) => 0,
        (TransformInputKind, 0) or (LinkedGraphKind, 10) => 10,
        (TransformInputKind or TransformOutputKind, _) => 0,
        (EnergyInputKind, 0) or (LinkedGraphKind, 11) => 6,
        (EnergyInputKind or EnergyOutputKind, _) => 0,
        (BooleanLogicKind, 0) => 4,
        (BooleanLogicKind, _) => 0,
        (SelectNumberKind, 0) => 3,
        (SelectNumberKind, _) => 0,
        (SelectVectorKind, 0) => 5,
        (SelectColorKind, 0) => 7,
        (SelectVectorKind or SelectColorKind, _) => 0,
        (SelectSecondsKind, 0) => 2,
        (SelectSecondsKind, _) => 0,
        (SelectTransformKind, 0) => 10,
        (SelectTransformKind, _) => 0,
        (SelectDirectionKind, 0) => 9,
        (SelectDirectionKind, _) => 0,
        (SelectEnergyKind, 0) => 6,
        (SelectEnergyKind, _) => 0,
        (SelectAmountVariationKind, 0) => 8,
        (SelectTintVariationKind, 0) => 11,
        (SelectOffsetVariationKind, 0) => 12,
        (SelectAmountVariationKind or SelectTintVariationKind or SelectOffsetVariationKind, _) => 0,
        (LinkedGraphKind, 1) or (4 or SecondsInputKind or TimeScaleKind or TimeCurveKind, 0) => 2,
        (ScalarKind or MathKind or ClampKind or CurveSampleKind or RemapKind or DistanceFalloffKind, 0) => 3,
        (InterpolateKind or VectorMeasureKind, 0) => 3,
        (RotateVectorKind or TransformVectorKind, 0) => 5,
        (ComposeTransformKind, 0) => 10,
        (InterpolateKind or VectorMeasureKind or RotateVectorKind or ComposeTransformKind or TransformVectorKind, _) => 0,
        (CurveSampleKind or RemapKind or DistanceFalloffKind, _) => 0,
        (SplitVectorKind, 0 or 1 or 2) => 3,
        (CompareKind, 0) => 4,
        (CombineVectorKind or VectorMathKind or ScaleVectorKind, 0) => 5,
        (EventEnergyKind, 0) => 6,
        (EventEnergyKind, _) => 0,
        (ColorKind or MixColorKind or GradientSampleKind, 0) => 7,
        (ColorKind or MixColorKind or GradientSampleKind, _) => 0,
        (RandomAmountKind, 0) => 8,
        (RandomAmountKind, _) => 0,
        (EventDirectionKind or RandomDirectionKind, 0) => 9,
        (EventDirectionKind or RandomDirectionKind, _) => 0,
        (RandomTintKind, 0) => 11,
        (RandomTintKind, _) => 0,
        (RandomOffsetKind, 0) => 12,
        (RandomOffsetKind, _) => 0,
        (BranchKind, 1) => 1,
        (3 or NativeSubEmitterKind or GraphOutputKind or SecondsOutputKind, _) => 0,
        (_, 0) => 1,
        _ => 0
    };
    internal static Settings Nodes(Settings graph) => graph.GetValueOrDefault("nodes", new Settings()).AsGodotDictionary();

    internal static List<Edge> Edges(Settings graph, string field = "edges")
    {
        using var data = graph.GetValueOrDefault(field, new GArray()).AsGodotArray();
        var edges = new List<Edge>();
        foreach (var value in data)
        {
            if (value.VariantType != Variant.Type.Dictionary) continue;
            using var wire = value.AsGodotDictionary();
            edges.Add(new Edge(wire.GetValueOrDefault("from", "").AsString(), wire.GetValueOrDefault("output", 0).AsInt32(),
                wire.GetValueOrDefault("to", "").AsString(), wire.GetValueOrDefault("input", 0).AsInt32()));
            if (edges.Count == MaximumEdges) break;
        }
        return edges;
    }

    internal static bool CanConnect(Settings nodes, List<Edge> edges, Edge proposal)
    {
        if (proposal.From == proposal.To || !nodes.TryGetValue(proposal.From, out var from) ||
            !nodes.TryGetValue(proposal.To, out var to) || from.VariantType != Variant.Type.Dictionary ||
            to.VariantType != Variant.Type.Dictionary) return false;
        using var source = from.AsGodotDictionary();
        using var destination = to.AsGodotDictionary();
        int output = OutputType(source.GetValueOrDefault("kind", 0).AsInt32(), proposal.Output);
        int input = InputType(destination.GetValueOrDefault("kind", 0).AsInt32(), proposal.Input);
        if (output == 0 || output != input || edges.Any(edge => edge.To == proposal.To && edge.Input == proposal.Input)) return false;

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(proposal.To);
        while (pending.TryPop(out string? current))
        {
            if (current == proposal.From) return false;
            if (!visited.Add(current)) continue;
            foreach (var edge in edges)
                if (edge.From == current) pending.Push(edge.To);
        }
        return true;
    }

    internal static ParticleCueGraph Compile(Settings graph)
        => ReadBake(graph) ?? CompileLive(graph);

    internal static ParticleCueGraph CompileForMonitor(Settings graph, bool inspectPorts = false) =>
        CompileLive(graph, [], null, null, null, null, null, null, null, null, null, null, null, new Compilation { TrackPaths = true, InspectPorts = inspectPorts },
            static id => id, static id => id, static id => id);

    private sealed class Compilation
    {
        internal readonly HashSet<string> Parents = new(StringComparer.OrdinalIgnoreCase);
        internal int Remaining = MaximumLinkedNodes;
        internal readonly List<StatePlan> StatePlans = new();
        internal int StateRoutes;
        internal bool TrackPaths;
        internal bool InspectPorts;
    }

    internal readonly record struct PortInspection(string Node, int Port, bool Input, object? Value);
    internal IReadOnlyList<PortInspection> InspectedPorts { get; private set; } = [];

    private static ParticleCueGraph CompileLive(Settings graph) =>
        CompileLive(graph, [], null, null, null, null, null, null, null, null, null, null, null, new Compilation(), static id => id, static id => id, static id => id);

    private static ParticleCueGraph CompileLive(Settings graph, Cue[] inlet, double? secondsInlet, RandomTint? tintInlet, RandomOffset? offsetInlet, RandomAmount? amountInlet, double? numberInlet, Vector3? vectorInlet, Color? colorInlet, bool? booleanInlet, (DirectionSource Source, RandomCone? Cone)? directionInlet, Transform3D? transformInlet, EnergyMapping? energyInlet, Compilation compilation,
        Func<string, string> emitterId, Func<string, string> sourceId, Func<string, string> markerId,
        EventNumberProgram? eventNumberInlet = null, EventTupleProgram? eventVectorInlet = null,
        EventTupleProgram? eventColorInlet = null, string eventSeedScope = "", int? integerInlet = null, Vector2? vector2Inlet = null)
    {
        using var authored = Nodes(graph);
        using var nodes = new Settings();
        foreach (var entry in authored.OrderBy(entry => entry.Key.AsString(), StringComparer.Ordinal))
        {
            if (nodes.Count == MaximumNodes || compilation.Remaining <= 0) break;
            if (entry.Value.VariantType == Variant.Type.Dictionary)
            {
                nodes[entry.Key] = entry.Value;
                compilation.Remaining--;
            }
        }
        var edges = new List<Edge>();
        foreach (var edge in Edges(graph))
            if (CanConnect(nodes, edges, edge)) edges.Add(edge);
        var inputs = edges.ToDictionary(edge => (edge.To, edge.Input));
        var cached = new Dictionary<(string Id, int Port), Cue[]>();
        var integers = new Dictionary<string, int?>(StringComparer.Ordinal);
        var vectors2 = new Dictionary<string, Vector2?>(StringComparer.Ordinal);
        var linkedIntegers = new Dictionary<string, int?>(StringComparer.Ordinal);
        var linkedVectors2 = new Dictionary<string, Vector2?>(StringComparer.Ordinal);
        var numbers = new Dictionary<(string Id, int Port), double?>();
        var vectors = new Dictionary<string, Vector3?>(StringComparer.Ordinal);
        var transforms = new Dictionary<string, Transform3D>(StringComparer.Ordinal);
        var colors = new Dictionary<string, Color>(StringComparer.Ordinal);
        var linkedOutputs = new Dictionary<string, double?>(StringComparer.Ordinal);
        var linkedTintOutputs = new Dictionary<string, RandomTint?>(StringComparer.Ordinal);
        var linkedOffsetOutputs = new Dictionary<string, RandomOffset?>(StringComparer.Ordinal);
        var linkedAmountOutputs = new Dictionary<string, RandomAmount?>(StringComparer.Ordinal);
        var linkedNumberOutputs = new Dictionary<string, double?>(StringComparer.Ordinal);
        var linkedVectorOutputs = new Dictionary<string, Vector3?>(StringComparer.Ordinal);
        var linkedColorOutputs = new Dictionary<string, Color?>(StringComparer.Ordinal);
        var linkedBooleanOutputs = new Dictionary<string, bool?>(StringComparer.Ordinal);
        var linkedDirectionOutputs = new Dictionary<string, (DirectionSource Source, RandomCone? Cone)?>(StringComparer.Ordinal);
        var linkedTransformOutputs = new Dictionary<string, Transform3D?>(StringComparer.Ordinal);
        var linkedEnergyOutputs = new Dictionary<string, EnergyMapping?>(StringComparer.Ordinal);
        var linkedEventNumbers = new Dictionary<string, EventNumberProgram?>(StringComparer.Ordinal);
        var linkedEventVectors = new Dictionary<string, EventTupleProgram?>(StringComparer.Ordinal);
        var linkedEventColors = new Dictionary<string, EventTupleProgram?>(StringComparer.Ordinal);
        var cues = new Dictionary<string, List<Cue>>(StringComparer.Ordinal);
        var result = new ParticleCueGraph();
        var portValues = compilation.InspectPorts && compilation.Parents.Count == 0
            ? new Dictionary<(string Node, int Port), object?>() : null;

        bool TryDataInput(string id, int port, out Edge source)
        {
            if (!inputs.TryGetValue((id, port), out source)) return false;
            // Follow routing points back to the actual producer. Event routing keeps its
            // own nodes so the monitor can highlight every edge taken by a live cue.
            while (true)
            {
                using var node = nodes[source.From].AsGodotDictionary();
                int kind = node.GetValueOrDefault("kind", -1).AsInt32();
                if (!IsReroute(kind) || kind == EventRerouteKind) return true;
                if (!inputs.TryGetValue((source.From, 0), out source)) return false;
            }
        }

        string Reference(string id, int port, int referenceKind, string field, string fallback)
        {
            if (!inputs.ContainsKey((id, port))) return fallback;
            string missing = referenceKind == ActorReferenceKind ? ParticleLinkedSubgraph.MissingSource : "";
            if (!TryDataInput(id, port, out var source)) return missing;
            using var reference = nodes[source.From].AsGodotDictionary();
            if (reference.GetValueOrDefault("kind", -1).AsInt32() != referenceKind) return missing;
            string value = reference.GetValueOrDefault(field, "").AsString();
            if (value.Length == 0) value = missing;
            if (portValues != null) portValues[(source.From, source.Output)] = value;
            return value;
        }

        var eventPrograms = new Dictionary<(string Id, int Port), EventNumberProgram?>();
        var eventTuples = new Dictionary<(string Id, int Port), EventTupleProgram?>();
        EventNumberProgram? ExternalNumber(Edge source, int kind, Settings node)
        {
            switch (kind)
            {
                case EventActorMatchesKind:
                case EventResourceMatchesKind:
                    bool matchResource = kind == EventResourceMatchesKind;
                    int reader = matchResource ? EventResourceReferenceKind : EventActorReferenceKind;
                    if (!TryDataInput(source.From, 0, out var context)) return EventNumberProgram.Missing;
                    using (var contextNode = nodes[context.From].AsGodotDictionary())
                        if (contextNode.GetValueOrDefault("kind", -1).AsInt32() != reader)
                            return EventNumberProgram.Missing;
                    string reference = matchResource
                        ? ResourceIdentity(Reference(source.From, 1, GraphResourceReferenceKind, "resource_path",
                            node.GetValueOrDefault("resource_path", "").AsString()))
                        : sourceId(Reference(source.From, 1, ActorReferenceKind, "source_actor", ""));
                    return EventNumberProgram.CompareReference(reference, matchResource);
                case EventNumberInputKind:
                    return eventNumberInlet ?? EventNumberProgram.Constant(Finite(node.GetValueOrDefault("event_value", 0.0).AsDouble(), 0));
                case StaticToEventNumberKind:
                    return EventNumberProgram.Constant(Operand(source.From, 0, node, "a", 0));
                case LinkedGraphKind:
                    _ = Evaluate(source.From);
                    return linkedEventNumbers.GetValueOrDefault(source.From) ?? EventNumberProgram.Missing;
                case EventSelectNumberKind:
                    return EventNumberProgram.Choose(
                        ConnectedEventNumber(source.From, 0) ?? EventNumberProgram.Constant(node.GetValueOrDefault("condition", 0.0).AsDouble()),
                        ConnectedEventNumber(source.From, 1) ?? EventNumberProgram.Constant(node.GetValueOrDefault("a", 1.0).AsDouble()),
                        ConnectedEventNumber(source.From, 2) ?? EventNumberProgram.Constant(node.GetValueOrDefault("b", 0.0).AsDouble()))
                        ?? EventNumberProgram.Missing;
                case EventVectorMeasureKind:
                    return EventTupleProgram.MeasureVector(ConnectedEventTuple(source.From, 0), ConnectedEventTuple(source.From, 1),
                        Math.Clamp(node.GetValueOrDefault("operation", 0).AsInt32(), 0, VectorMeasurements.Length - 1))
                        ?? EventNumberProgram.Missing;
                case SplitEventVectorKind:
                case SplitEventColorKind:
                    return ConnectedEventTuple(source.From, 0)?.Component(source.Output) ?? EventNumberProgram.Missing;
                default: return null;
            }
        }
        EventNumberProgram? ConnectedEventNumber(string id, int port)
        {
            if (eventPrograms.TryGetValue((id, port), out var known)) return known;
            if (!TryDataInput(id, port, out var root))
                return inputs.ContainsKey((id, port)) ? EventNumberProgram.Missing : null;
            var program = EventNumberProgram.Compile(nodes, root,
                (sourceId, sourcePort) => TryDataInput(sourceId, sourcePort, out var wire) ? wire : null,
                ExternalNumber, eventSeedScope) ?? EventNumberProgram.Missing;
            eventPrograms[(id, port)] = program;
            if (portValues != null) portValues[(root.From, root.Output)] = program;
            return program;
        }
        EventTupleProgram? ConnectedEventTuple(string id, int port)
        {
            if (!TryDataInput(id, port, out var root)) return null;
            if (eventTuples.TryGetValue((root.From, root.Output), out var known)) return known;
            using var node = nodes[root.From].AsGodotDictionary();
            int kind = node.GetValueOrDefault("kind", -1).AsInt32();
            EventTupleProgram? value = null;
            if (kind == LinkedGraphKind)
            {
                _ = Evaluate(root.From);
                value = (root.Output == 13 ? linkedEventVectors : linkedEventColors).GetValueOrDefault(root.From);
            }
            else if (kind == TransformEventVectorKind)
            {
                var vector = ConnectedEventTuple(root.From, 0);
                var transform = ConnectedTransform(root.From, 1) ?? Transform3D.Identity;
                bool inverse = node.GetValueOrDefault("inverse", false).AsBool();
                if (vector != null && (!inverse || Math.Abs(transform.Basis.Determinant()) >= 1e-12f))
                    value = EventTupleProgram.Transform(vector, inverse ? transform.AffineInverse() : transform,
                        node.GetValueOrDefault("is_direction", false).AsBool());
                // An invalid connection or singular inverse stays missing rather
                // than silently becoming a zero vector.
            }
            else if (kind is EventSelectVectorKind or EventSelectColorKind)
            {
                int dimensions = kind == EventSelectColorKind ? 4 : 3;
                var condition = ConnectedEventNumber(root.From, 0) ??
                    EventNumberProgram.Constant(node.GetValueOrDefault("condition", 0.0).AsDouble());
                value = EventTupleProgram.Select(condition, ConnectedEventTuple(root.From, 1),
                    ConnectedEventTuple(root.From, 2), dimensions);
                value ??= EventTupleProgram.Create(Enumerable.Repeat(EventNumberProgram.Missing, dimensions).ToArray());
            }
            else if (kind is StaticToEventVectorKind or StaticToEventColorKind)
            {
                bool color = kind == StaticToEventColorKind;
                var parts = Enumerable.Repeat(EventNumberProgram.Missing, color ? 4 : 3).ToArray();
                if (color && ConnectedColor(root.From, 0) is { } tint && ValidTint(tint))
                    for (int i = 0; i < 4; i++) parts[i] = EventNumberProgram.Constant(tint[i]);
                else if (!color && ConnectedVector(root.From, 0) is { } vector && vector.IsFinite())
                    for (int i = 0; i < 3; i++) parts[i] = EventNumberProgram.Constant(vector[i]);
                value = EventTupleProgram.Create(parts);
            }
            else if (kind == EventGradientKind)
            {
                var input = ConnectedEventNumber(root.From, 0) ??
                    EventNumberProgram.Constant(node.GetValueOrDefault("gradient_position", .5).AsDouble());
                value = EventTupleProgram.GradientAt(input, ReadGradient(node)) ??
                    EventTupleProgram.Create(Enumerable.Repeat(EventNumberProgram.Missing, 4).ToArray());
            }
            else if (kind is EventVectorMathKind or EventColorMathKind)
            {
                bool color = kind == EventColorMathKind;
                int operation = Math.Clamp(node.GetValueOrDefault("operation", 0).AsInt32(), 0,
                    (color ? EventColorOperations : EventVectorOperations).Length - 1);
                var first = ConnectedEventTuple(root.From, 0);
                var second = ConnectedEventTuple(root.From, 1);
                double fallback = Finite(node.GetValueOrDefault("factor", color || operation == 7 ? .5 : 1.0).AsDouble(),
                    color || operation == 7 ? .5 : 1.0);
                var factor = ConnectedEventNumber(root.From, 2) ?? EventNumberProgram.Constant(fallback);
                value = color ? EventTupleProgram.ColorMath(first, second, factor, operation) :
                    EventTupleProgram.VectorMath(first, second, factor, operation);
                value ??= EventTupleProgram.Create(Enumerable.Repeat(EventNumberProgram.Missing, color ? 4 : 3).ToArray());
            }
            else if (kind is EventRandomVectorKind or EventRandomColorKind)
            {
                bool color = kind == EventRandomColorKind;
                int dimensions = color ? 4 : 3;
                var first = ConnectedEventTuple(root.From, 0);
                var last = ConnectedEventTuple(root.From, 1);
                // A wired but unresolved tuple must not turn into an authored
                // fallback. That would silently randomize unrelated effects.
                if ((!inputs.ContainsKey((root.From, 0)) || first?.Count == dimensions) &&
                    (!inputs.ContainsKey((root.From, 1)) || last?.Count == dimensions))
                {
                    var parts = new EventNumberProgram[dimensions];
                    var firstColor = node.GetValueOrDefault("color_a", Colors.Black).AsColor();
                    var lastColor = node.GetValueOrDefault("color_b", Colors.White).AsColor();
                    ulong seed = SeedFor(eventSeedScope.Length == 0 ? root.From : eventSeedScope + "/" + root.From,
                        node.GetValueOrDefault("seed", 1L).AsInt64());
                    bool independent = node.GetValueOrDefault("independent_channels", !color).AsBool();
                    int levels = Math.Clamp(node.GetValueOrDefault("levels", 0).AsInt32(), 0, 256);
                    bool complete = true;
                    for (int channel = 0; channel < dimensions; channel++)
                    {
                        char axis = "xyz"[Math.Min(channel, 2)];
                        double a = color ? firstColor[channel] : node.GetValueOrDefault("first_" + axis, 0.0).AsDouble();
                        double b = color ? lastColor[channel] : node.GetValueOrDefault("last_" + axis, 1.0).AsDouble();
                        ulong stream = independent ? seed ^ EventNumberProgram.ChannelSalt(channel) : seed;
                        var part = EventNumberProgram.RandomBetween(
                            first?.Component(channel) ?? EventNumberProgram.Constant(a),
                            last?.Component(channel) ?? EventNumberProgram.Constant(b), stream, levels);
                        if (part == null) { complete = false; break; }
                        parts[channel] = part;
                    }
                    if (complete) value = EventTupleProgram.Create(parts);
                }
                // An invalid connected range evaluates as missing for all
                // consumers, including a downstream split or transform.
                value ??= EventTupleProgram.Create(Enumerable.Repeat(EventNumberProgram.Missing, dimensions).ToArray());
            }
            else if (kind == EventVectorInputKind && eventVectorInlet != null) value = eventVectorInlet;
            else if (kind == EventColorInputKind && eventColorInlet != null) value = eventColorInlet;
            else if (kind is EventVectorKind or EventColorKind or EventVectorInputKind or EventColorInputKind)
            {
                bool color = kind is EventColorKind or EventColorInputKind;
                var parts = new EventNumberProgram[color ? 4 : 3];
                for (int i = 0; i < parts.Length; i++)
                    parts[i] = ConnectedEventNumber(root.From, i) ??
                        EventNumberProgram.Constant(Finite(node.GetValueOrDefault("abcd"[i].ToString(), color ? 1.0 : 0.0).AsDouble(), color ? 1 : 0));
                value = EventTupleProgram.Create(parts);
            }
            eventTuples[(root.From, root.Output)] = value;
            if (portValues != null) portValues[(root.From, root.Output)] = value;
            return value;
        }
        Cue[] ApplyEventBranch(string id, Settings node, Cue[] prior, int port)
        {
            var program = ConnectedEventNumber(id, 1) ?? EventNumberProgram.Constant(node.GetValueOrDefault("event_value", 1.0).AsDouble());
            return prior.Where(cue => (cue.EventConditions?.Sum(item => item.Program.Count) ?? 0) + program.Count <= EventNumberProgram.MaximumConditionInstructions)
                .Select(cue => cue with { EventConditions = [.. cue.EventConditions ?? [], new EventCondition(program, port == 0, cue.Stage)] }).ToArray();
        }

        Cue[] ApplyStateGate(string id, Settings node, Cue[] input, int kind)
        {
            if (input.Length == 0) return [];
            if (compilation.StatePlans.Count >= 64 || compilation.StateRoutes + input.Length > MaximumLinkedNodes)
            {
                GD.PushWarning("VFX state gate compilation exceeded the bounded route budget.");
                return [];
            }
            var plan = new StatePlan((StateMode)(kind - OnceKind), Math.Clamp(Seconds(id, node, 1), .016, 86400),
                Count(id, node, 1, 4096, kind == CounterKind ? 1 : 2), input);
            int index = compilation.StatePlans.Count;
            compilation.StatePlans.Add(plan);
            compilation.StateRoutes += input.Length;
            return input.Select((cue, route) => cue with { StateChecks = [.. cue.StateChecks ?? [], new StateCheck(index, route)] }).ToArray();
        }

        double Seconds(string id, Settings node, double fallback)
        {
            if (ConnectedSeconds(id, 1) is { } connected) return connected;
            return Finite(node.GetValueOrDefault("seconds", fallback).AsDouble(), fallback);
        }

        double? ConnectedSeconds(string id, int port)
        {
            if (!TryDataInput(id, port, out var input)) return null;
            double? resolved = ReadSeconds(input);
            if (portValues != null) portValues[(input.From, input.Output)] = resolved;
            return resolved;
        }

        double? ReadSeconds(Edge input)
        {
            using var source = nodes[input.From].AsGodotDictionary();
            int kind = source.GetValueOrDefault("kind", -1).AsInt32();
            if (kind == LinkedGraphKind)
            {
                _ = Evaluate(input.From);
                return linkedOutputs.GetValueOrDefault(input.From);
            }
            if (kind == SecondsInputKind && secondsInlet.HasValue) return secondsInlet;
            if (kind == SelectSecondsKind)
            {
                bool first = ConnectedBoolean(input.From, 0) ?? source.GetValueOrDefault("condition", false).AsBool();
                double fallback = Finite(source.GetValueOrDefault(first ? "seconds_a" : "seconds_b", 0.0).AsDouble(), 0);
                return ConnectedSeconds(input.From, first ? 1 : 2) ?? fallback;
            }
            if (kind == TimeScaleKind)
            {
                double duration = ConnectedSeconds(input.From, 0) ?? Finite(source.GetValueOrDefault("seconds", 1.0).AsDouble(), 1);
                double factor = Operand(input.From, 1, source, "b", 1);
                double scaled = duration * factor;
                return double.IsFinite(scaled) ? scaled : null;
            }
            if (kind == TimeCurveKind)
            {
                double time = ConnectedSeconds(input.From, 0) ?? Finite(source.GetValueOrDefault("seconds", .5).AsDouble(), .5);
                double inputLength = Math.Clamp(Finite(source.GetValueOrDefault("curve_input_length", 1.0).AsDouble(), 1), .001, 86400);
                double outputLength = Math.Clamp(Finite(source.GetValueOrDefault("curve_output_length", 1.0).AsDouble(), 1), 0, 86400);
                return SampleCurve(source, time / inputLength) * outputLength;
            }
            double value = source.GetValueOrDefault("seconds", double.NaN).AsDouble();
            return double.IsFinite(value) ? value : null;
        }

        EnergyMapping? ConnectedEnergy(string id, int port)
        {
            if (!TryDataInput(id, port, out var input)) return null;
            using var node = nodes[input.From].AsGodotDictionary();
            int kind = node.GetValueOrDefault("kind", -1).AsInt32();
            EnergyMapping? Trace(EnergyMapping? value)
            {
                if (portValues != null) portValues[(input.From, input.Output)] = value;
                return value;
            }
            if (kind == EnergyInputKind && energyInlet.HasValue) return Trace(energyInlet);
            if (kind == SelectEnergyKind)
            {
                bool first = ConnectedBoolean(input.From, 0) ?? node.GetValueOrDefault("condition", false).AsBool();
                return Trace(ConnectedEnergy(input.From, first ? 1 : 2));
            }
            if (kind == LinkedGraphKind)
            {
                _ = Evaluate(input.From);
                return Trace(linkedEnergyOutputs.GetValueOrDefault(input.From));
            }
            if (kind is not (EventEnergyKind or EnergyInputKind)) return null;
            float[]? response = null;
            if (ReadCurve(node) is { } curve)
            {
                response = new float[EnergyMapping.ResponseSamples];
                for (int index = 0; index < response.Length; index++)
                    response[index] = Mathf.Clamp(curve.Sample((float)index / (response.Length - 1)), 0, 1);
            }
            var range = new EnergyMapping(node.GetValueOrDefault("energy_from", 0.0).AsDouble(),
                node.GetValueOrDefault("energy_to", 10.0).AsDouble(), node.GetValueOrDefault("energy_curve", 1.0).AsDouble(),
                response, node.GetValueOrDefault("energy_input_speed", false).AsBool());
            return Trace(range.Valid ? range : null);
        }

        Color? ConnectedColor(string id, int port)
        {
            if (!TryDataInput(id, port, out var input)) return null;
            using var node = nodes[input.From].AsGodotDictionary();
            Color? color;
            if (node.GetValueOrDefault("kind", -1).AsInt32() == LinkedGraphKind)
            {
                _ = Evaluate(input.From);
                color = linkedColorOutputs.GetValueOrDefault(input.From);
                if (portValues != null) portValues[(input.From, input.Output)] = color;
            }
            else color = EvaluateColor(input.From);
            return color;
        }

        RandomAmount? ConnectedVariation(string id, int port)
        {
            if (!TryDataInput(id, port, out var input)) return null;
            using var node = nodes[input.From].AsGodotDictionary();
            int kind = node.GetValueOrDefault("kind", -1).AsInt32();
            RandomAmount? amountResult = null;
            if (kind == AmountInputKind) amountResult = amountInlet;
            else if (kind == SelectAmountVariationKind)
            {
                bool first = ConnectedBoolean(input.From, 0) ?? node.GetValueOrDefault("condition", false).AsBool();
                amountResult = ConnectedVariation(input.From, first ? 1 : 2);
            }
            else if (kind == LinkedGraphKind)
            {
                _ = Evaluate(input.From);
                amountResult = linkedAmountOutputs.GetValueOrDefault(input.From);
            }
            else if (kind == RandomAmountKind)
            {
                double first = Math.Clamp(Finite(node.GetValueOrDefault("random_min", .5).AsDouble(), .5), 0, 1);
                double last = Math.Clamp(Finite(node.GetValueOrDefault("random_max", 1.0).AsDouble(), 1), 0, 1);
                int levels = node.GetValueOrDefault("levels", 0).AsInt32();
                levels = levels < 2 ? 0 : Math.Min(levels, 256);
                amountResult = new RandomAmount(SeedFor(eventSeedScope.Length == 0 ? input.From : eventSeedScope + "/" + input.From,
                    node.GetValueOrDefault("seed", 1L).AsInt64()),
                    Math.Min(first, last), Math.Max(first, last), levels);
            }
            if (portValues != null) portValues[(input.From, input.Output)] = amountResult;
            return amountResult;
        }

        RandomOffset? ConnectedOffsetVariation(string id, int port)
        {
            if (!TryDataInput(id, port, out var input)) return null;
            using var node = nodes[input.From].AsGodotDictionary();
            int kind = node.GetValueOrDefault("kind", -1).AsInt32();
            RandomOffset? offsetResult = null;
            if (kind == OffsetInputKind) offsetResult = offsetInlet;
            else if (kind == SelectOffsetVariationKind)
            {
                bool first = ConnectedBoolean(input.From, 0) ?? node.GetValueOrDefault("condition", false).AsBool();
                offsetResult = ConnectedOffsetVariation(input.From, first ? 1 : 2);
            }
            else if (kind == LinkedGraphKind)
            {
                _ = Evaluate(input.From);
                offsetResult = linkedOffsetOutputs.GetValueOrDefault(input.From);
            }
            else if (kind == RandomOffsetKind)
            {
                var variation = new RandomOffset(SeedFor(eventSeedScope.Length == 0 ? input.From : eventSeedScope + "/" + input.From,
                    node.GetValueOrDefault("seed", 1L).AsInt64()),
                    new Vector3(node.GetValueOrDefault("first_x", 0f).AsSingle(), node.GetValueOrDefault("first_y", 0f).AsSingle(), node.GetValueOrDefault("first_z", 0f).AsSingle()),
                    new Vector3(node.GetValueOrDefault("last_x", 0f).AsSingle(), node.GetValueOrDefault("last_y", 0f).AsSingle(), node.GetValueOrDefault("last_z", 0f).AsSingle()),
                    node.GetValueOrDefault("shape", 0).AsInt32());
                if (variation.Valid) offsetResult = variation;
            }
            if (portValues != null) portValues[(input.From, input.Output)] = offsetResult;
            return offsetResult;
        }

        RandomTint? ConnectedTintVariation(string id, int port)
        {
            if (!TryDataInput(id, port, out var input)) return null;
            using var node = nodes[input.From].AsGodotDictionary();
            int kind = node.GetValueOrDefault("kind", -1).AsInt32();
            RandomTint? tintResult = null;
            if (kind == TintInputKind) tintResult = tintInlet;
            else if (kind == SelectTintVariationKind)
            {
                bool first = ConnectedBoolean(input.From, 0) ?? node.GetValueOrDefault("condition", false).AsBool();
                tintResult = ConnectedTintVariation(input.From, first ? 1 : 2);
            }
            else if (kind == LinkedGraphKind)
            {
                _ = Evaluate(input.From);
                tintResult = linkedTintOutputs.GetValueOrDefault(input.From);
            }
            else if (kind == RandomTintKind)
            {
                var variation = new RandomTint(SeedFor(eventSeedScope.Length == 0 ? input.From : eventSeedScope + "/" + input.From,
                    node.GetValueOrDefault("seed", 1L).AsInt64()),
                    node.GetValueOrDefault("color_a", Colors.White).AsColor(),
                    node.GetValueOrDefault("color_b", Colors.White).AsColor(),
                    node.GetValueOrDefault("independent_channels", false).AsBool());
                if (variation.Valid) tintResult = variation;
            }
            if (portValues != null) portValues[(input.From, input.Output)] = tintResult;
            return tintResult;
        }

        (DirectionSource Source, RandomCone? Cone)? ConnectedDirectionValue(string id, int port)
        {
            if (!TryDataInput(id, port, out var input)) return null;
            using var node = nodes[input.From].AsGodotDictionary();
            int kind = node.GetValueOrDefault("kind", 0).AsInt32();
            (DirectionSource Source, RandomCone? Cone)? Trace((DirectionSource Source, RandomCone? Cone)? value)
            {
                if (portValues != null) portValues[(input.From, input.Output)] = value;
                return value;
            }
            if (kind == DirectionInputKind && directionInlet.HasValue) return Trace(directionInlet);
            if (kind == SelectDirectionKind)
            {
                bool first = ConnectedBoolean(input.From, 0) ?? node.GetValueOrDefault("condition", false).AsBool();
                return Trace(ConnectedDirectionValue(input.From, first ? 1 : 2) ?? (DirectionSource.Authored, null));
            }
            if (kind == LinkedGraphKind)
            {
                _ = Evaluate(input.From);
                return Trace(linkedDirectionOutputs.GetValueOrDefault(input.From));
            }
            if (kind == RandomDirectionKind)
            {
                var axis = new Vector3(node.GetValueOrDefault("axis_x", 0f).AsSingle(), node.GetValueOrDefault("axis_y", 1f).AsSingle(),
                    node.GetValueOrDefault("axis_z", 0f).AsSingle());
                if (!axis.IsFinite() || axis.IsZeroApprox()) axis = Vector3.Up;
                axis = axis.Clamp(Vector3.One * -100, Vector3.One * 100);
                double angle = Math.Clamp(Finite(node.GetValueOrDefault("cone_angle", 180.0).AsDouble(), 180), 0, 180);
                var cone = new RandomCone(SeedFor(eventSeedScope.Length == 0 ? input.From : eventSeedScope + "/" + input.From,
                    node.GetValueOrDefault("seed", 1L).AsInt64()), axis, (float)Math.Cos(angle * Math.PI / 180));
                return Trace((DirectionSource.Random, cone));
            }
            if (kind is not (EventDirectionKind or DirectionInputKind)) return null;
            return Trace((node.GetValueOrDefault("direction_source", kind == DirectionInputKind ? -1 : 0).AsInt32() switch
            {
                -1 => DirectionSource.Authored,
                1 => DirectionSource.Velocity,
                2 => DirectionSource.ReflectedVelocity,
                3 => DirectionSource.VelocityWithSpeed,
                _ => DirectionSource.Normal
            }, null));
        }

        (DirectionSource Source, RandomCone? Cone) ConnectedDirection(string id, bool hasTrigger)
        {
            var direction = ConnectedDirectionValue(id, 7);
            if (!direction.HasValue || !hasTrigger && direction.Value.Source != DirectionSource.Random)
                return (DirectionSource.Authored, null);
            return direction.Value;
        }

        Color EvaluateColor(string id)
        {
            if (colors.TryGetValue(id, out var cachedColor)) return cachedColor;
            using var node = nodes[id].AsGodotDictionary();
            int kind = node.GetValueOrDefault("kind", 0).AsInt32();
            Color authored = node.GetValueOrDefault("color", Colors.White).AsColor();
            if (kind == ColorInputKind && colorInlet.HasValue) authored = colorInlet.Value;
            if (kind == SelectColorKind)
            {
                bool chooseFirst = ConnectedBoolean(id, 0) ?? node.GetValueOrDefault("condition", false).AsBool();
                authored = chooseFirst ? ConnectedColor(id, 1) ?? node.GetValueOrDefault("color_a", Colors.White).AsColor()
                    : ConnectedColor(id, 2) ?? node.GetValueOrDefault("color_b", Colors.White).AsColor();
            }
            if (kind == MixColorKind)
            {
                Color first = ConnectedColor(id, 0) ?? Colors.White;
                Color second = ConnectedColor(id, 1) ?? Colors.White;
                authored = first.Lerp(second, (float)Math.Clamp(Operand(id, 2, node, "mix", .5), 0, 1));
            }
            if (kind == GradientSampleKind)
            {
                float position = (float)Math.Clamp(Operand(id, 0, node, "gradient_position", .5), 0, 1);
                authored = ReadGradient(node)?.Sample(position) ?? Colors.Black.Lerp(Colors.White, position);
                authored = new Color(Math.Clamp(authored.R, 0, 16), Math.Clamp(authored.G, 0, 16),
                    Math.Clamp(authored.B, 0, 16), Math.Clamp(authored.A, 0, 1));
            }
            return colors[id] = ValidTint(authored) ? authored : Colors.White;
        }

        Cue[] ApplyProbability(Cue[] input, string id, Settings node)
        {
            if (input.Length == 0) return input;
            double chance = Math.Clamp(Finite(node.GetValueOrDefault("chance", .5).AsDouble(), .5), 0, 1);
            if (chance == 0) return [];
            if (chance == 1) return input;
            ulong seed = SeedFor(eventSeedScope.Length == 0 ? id : eventSeedScope + "/" + id,
                node.GetValueOrDefault("seed", 1L).AsInt64());
            return input.Select(cue => cue with
            {
                Gates = (cue.Gates ?? Array.Empty<ProbabilityGate>()).Append(new ProbabilityGate(seed, chance, cue.Stage)).ToArray()
            }).ToArray();
        }

        double Operand(string id, int port, Settings node, string field, double fallback)
        {
            double authoredValue = Finite(node.GetValueOrDefault(field, fallback).AsDouble(), fallback);
            return TryDataInput(id, port, out var source) ? Number(source.From, source.Output) ?? authoredValue : authoredValue;
        }

        double? ConnectedNumber(string id, int port) =>
            TryDataInput(id, port, out var input) ? Number(input.From, input.Output) : null;

        static double Wrap(double value, double period)
        {
            period = Math.Abs(period);
            if (!(period > 0) || !double.IsFinite(period)) return double.NaN;
            double remainder = value % period;
            return remainder < 0 ? remainder + period : remainder;
        }
        static double Smooth01(double value)
        {
            double x = Math.Clamp(value, 0, 1);
            return x * x * (3 - 2 * x);
        }

        int? ConnectedInteger(string id, int port)
        {
            if (!TryDataInput(id, port, out var input)) return null;
            if (integers.TryGetValue(input.From, out var known)) return known;
            using var producer = nodes[input.From].AsGodotDictionary();
            int kind = producer.GetValueOrDefault("kind", -1).AsInt32();
            int? value;
            if (kind == LinkedGraphKind)
            {
                _ = Evaluate(input.From);
                value = linkedIntegers.GetValueOrDefault(input.From);
            }
            else if (kind == IntegerInputKind && integerInlet.HasValue) value = integerInlet;
            else
            {
                double number = kind == NumberToIntegerKind ? Operand(input.From, 0, producer, "a", 0) :
                    producer.GetValueOrDefault("a", 0).AsDouble();
                value = double.IsFinite(number)
                    ? (int)Math.Clamp(Math.Truncate(number), int.MinValue, int.MaxValue) : null;
            }
            if (portValues != null) portValues[(input.From, input.Output)] = value;
            return integers[input.From] = value;
        }

        int Count(string id, Settings node, int fallback, int maximum, int port = 2) =>
            Math.Clamp(ConnectedInteger(id, port) ?? node.GetValueOrDefault("count", fallback).AsInt32(), 1, maximum);

        Vector2? ConnectedVector2(string id, int port)
        {
            if (!TryDataInput(id, port, out var input)) return null;
            if (vectors2.TryGetValue(input.From, out var known)) return known;
            using var producer = nodes[input.From].AsGodotDictionary();
            Vector2? value = producer.GetValueOrDefault("kind", -1).AsInt32() switch
            {
                LinkedGraphKind => ReadLinkedVector2(input.From),
                Vector2InputKind => vector2Inlet ?? new Vector2(producer.GetValueOrDefault("a", 0).AsSingle(),
                    producer.GetValueOrDefault("b", 0).AsSingle()),
                Vector3ToVector2Kind => ConnectedVector(input.From, 0) is { } v ? new Vector2(v.X, v.Y) : null,
                _ => new Vector2((float)Operand(input.From, 0, producer, "a", 0),
                    (float)Operand(input.From, 1, producer, "b", 0))
            };
            value = value is { } vector && vector.IsFinite()
                ? vector.Clamp(Vector2.One * -100000, Vector2.One * 100000) : null;
            if (portValues != null) portValues[(input.From, input.Output)] = value;
            return vectors2[input.From] = value;
        }

        Vector2? ReadLinkedVector2(string id)
        {
            _ = Evaluate(id);
            return linkedVectors2.GetValueOrDefault(id);
        }

        double? Number(string id, int port)
        {
            if (numbers.TryGetValue((id, port), out var cachedValue)) return cachedValue;
            using var node = nodes[id].AsGodotDictionary();
            double value = node.GetValueOrDefault("a", 0.0).AsDouble();
            int kind = node.GetValueOrDefault("kind", -1).AsInt32();
            if (kind == NumberInputKind && numberInlet.HasValue) value = numberInlet.Value;
            if (kind == LinkedGraphKind && port == 5)
            {
                _ = Evaluate(id);
                return numbers[(id, port)] = linkedNumberOutputs.GetValueOrDefault(id);
            }
            if (kind == SelectNumberKind)
            {
                bool condition = ConnectedBoolean(id, 0) ?? node.GetValueOrDefault("condition", false).AsBool();
                value = condition ? Operand(id, 1, node, "a", 0) : Operand(id, 2, node, "b", 0);
            }
            else if (kind == MathKind)
            {
                double a = Operand(id, 0, node, "a", 0), b = Operand(id, 1, node, "b", 1);
                value = node.GetValueOrDefault("operation", 0).AsInt32() switch
                {
                    1 => a - b, 2 => a * b, 3 => b == 0 ? double.NaN : a / b,
                    4 => Math.Min(a, b), 5 => Math.Max(a, b), 6 => Math.Pow(a, b), 7 => Math.Abs(a),
                    8 => b == 0 ? double.NaN : a % b, 9 => a < 0 ? double.NaN : Math.Sqrt(a),
                    10 => a <= 0 ? double.NaN : Math.Log(a), 11 => Math.Sin(a), 12 => Math.Cos(a),
                    13 => Math.Floor(a), 14 => Math.Ceiling(a), 15 => Math.Round(a, MidpointRounding.AwayFromZero),
                    16 => Math.Tan(a), 17 => Math.Atan2(a, b), 18 => Math.Exp(a), 19 => a - Math.Floor(a), 20 => Math.Sign(a),
                    21 => Wrap(a, b),
                    22 => double.IsFinite(Math.Abs(b) * 2) ? Math.Abs(b) - Math.Abs(Math.Abs(b) - Wrap(a, Math.Abs(b) * 2)) : double.NaN,
                    23 => a >= b ? 1 : 0,
                    24 => Smooth01(a),
                    25 => a * (Math.PI / 180), 26 => a * (180 / Math.PI),
                    _ => a + b
                };
            }
            else if (kind == ClampKind)
            {
                double x = Operand(id, 0, node, "a", 0), first = Operand(id, 1, node, "b", 0);
                double last = Operand(id, 2, node, "c", 1);
                value = Math.Clamp(x, Math.Min(first, last), Math.Max(first, last));
            }
            else if (kind == IntegerToNumberKind) value = ConnectedInteger(id, 0) is { } integer ? integer : double.NaN;
            else if (kind == SplitVector2Kind) value = ConnectedVector2(id, 0) is { } vector ? vector[port] : double.NaN;
            else if (kind == SplitVectorKind)
                value = (ConnectedVector(id, 0) ?? Vector3.Zero)[port];
            else if (kind == VectorMeasureKind)
            {
                var first = ConnectedVector(id, 0) ?? Vector3.Zero;
                var second = ConnectedVector(id, 1) ?? Vector3.Zero;
                value = node.GetValueOrDefault("operation", 0).AsInt32() switch
                {
                    1 => first.DistanceTo(second),
                    2 => first.Dot(second),
                    3 => first.LengthSquared(),
                    4 => first.DistanceSquaredTo(second),
                    5 => first.IsZeroApprox() || second.IsZeroApprox() ? double.NaN : Mathf.RadToDeg(first.AngleTo(second)),
                    _ => first.Length()
                };
            }
            else if (kind == InterpolateKind)
            {
                double start = Operand(id, 0, node, "a", 0), end = Operand(id, 1, node, "b", 1);
                double progress = Math.Clamp(Operand(id, 2, node, "c", .5), 0, 1);
                if (node.GetValueOrDefault("operation", 0).AsInt32() == 1)
                    progress *= progress * (3 - 2 * progress);
                value = start + (end - start) * progress;
            }
            else if (kind == CurveSampleKind)
            {
                value = SampleCurve(node, Operand(id, 0, node, "curve_position", .5));
            }
            else if (kind == RemapKind)
            {
                double input = Operand(id, 0, node, "a", 0);
                double first = Operand(id, 1, node, "b", 0), last = Operand(id, 2, node, "c", 1);
                double start = Operand(id, 3, node, "d", 0), end = Operand(id, 4, node, "e", 1);
                double fraction = first == last ? 0 : (input - first) / (last - first);
                if (node.GetValueOrDefault("clamp_range", true).AsBool()) fraction = Math.Clamp(fraction, 0, 1);
                value = start + (end - start) * fraction;
            }
            else if (kind == DistanceFalloffKind)
            {
                double distance = Math.Max(0, Operand(id, 0, node, "a", 0));
                double near = Math.Max(0, Operand(id, 1, node, "b", 0));
                double far = Math.Max(near, Operand(id, 2, node, "c", 10));
                double exponent = Math.Clamp(Operand(id, 3, node, "d", 1), .05, 16);
                value = distance <= near ? 1 : distance >= far ? 0 : Math.Pow((far - distance) / (far - near), exponent);
            }
            return numbers[(id, port)] = double.IsFinite(value) ? value : null;
        }

        Vector3? ConnectedVector(string id, int port) =>
            TryDataInput(id, port, out var source) ? Vector(source.From) : null;

        Transform3D? ConnectedTransform(string id, int port)
        {
            if (!TryDataInput(id, port, out var source)) return null;
            Transform3D? value = Transform(source.From);
            if (portValues != null) portValues[(source.From, source.Output)] = value;
            return value;
        }

        Transform3D? Transform(string id)
        {
            if (transforms.TryGetValue(id, out var cachedTransform)) return cachedTransform;
            using var node = nodes[id].AsGodotDictionary();
            int kind = node.GetValueOrDefault("kind", -1).AsInt32();
            if (kind == TransformInputKind && transformInlet.HasValue) return transformInlet;
            if (kind == SelectTransformKind)
            {
                bool first = ConnectedBoolean(id, 0) ?? node.GetValueOrDefault("condition", false).AsBool();
                return transforms[id] = ConnectedTransform(id, first ? 1 : 2) ?? Transform3D.Identity;
            }
            if (kind == LinkedGraphKind)
            {
                _ = Evaluate(id);
                return linkedTransformOutputs.GetValueOrDefault(id);
            }
            if (kind is not (ComposeTransformKind or TransformInputKind)) return null;
            Vector3 Read(int port, string field, Vector3 fallback)
            {
                var value = ConnectedVector(id, port) ?? new Vector3(
                    node.GetValueOrDefault(field + "_x", fallback.X).AsSingle(),
                    node.GetValueOrDefault(field + "_y", fallback.Y).AsSingle(),
                    node.GetValueOrDefault(field + "_z", fallback.Z).AsSingle());
                return value.IsFinite() ? value.Clamp(-Vector3.One * 100000, Vector3.One * 100000) : fallback;
            }
            var degrees = Read(1, "rotation", Vector3.Zero);
            var rotation = Basis.FromEuler(degrees * (Mathf.Pi / 180));
            var scale = Read(2, "scale", Vector3.One);
            return transforms[id] = new Transform3D(rotation * Basis.FromScale(scale), Read(0, "translate", Vector3.Zero));
        }

        Vector3? Vector(string id)
        {
            if (vectors.TryGetValue(id, out var cachedValue)) return cachedValue;
            using var node = nodes[id].AsGodotDictionary();
            int kind = node.GetValueOrDefault("kind", -1).AsInt32();
            if (kind == LinkedGraphKind)
            {
                _ = Evaluate(id);
                return vectors[id] = linkedVectorOutputs.GetValueOrDefault(id);
            }
            Vector3 value;
            if (kind == VectorInputKind)
                value = vectorInlet ?? new Vector3(node.GetValueOrDefault("a", 0f).AsSingle(),
                    node.GetValueOrDefault("b", 0f).AsSingle(), node.GetValueOrDefault("c", 0f).AsSingle());
            else if (kind == SelectVectorKind)
            {
                bool chooseFirst = ConnectedBoolean(id, 0) ?? node.GetValueOrDefault("condition", false).AsBool();
                string field = chooseFirst ? "first" : "second";
                value = ConnectedVector(id, chooseFirst ? 1 : 2) ?? new Vector3(
                    node.GetValueOrDefault(field + "_x", 0f).AsSingle(), node.GetValueOrDefault(field + "_y", 0f).AsSingle(),
                    node.GetValueOrDefault(field + "_z", 0f).AsSingle());
            }
            else if (kind == Vector2ToVector3Kind)
            {
                if (ConnectedVector2(id, 0) is not { } plane) return vectors[id] = null;
                value = new Vector3(plane.X, plane.Y, (float)Operand(id, 1, node, "c", 0));
            }
            else if (kind == CombineVectorKind)
                value = new Vector3((float)Operand(id, 0, node, "a", 0), (float)Operand(id, 1, node, "b", 0),
                    (float)Operand(id, 2, node, "c", 0));
            else
            {
                var first = ConnectedVector(id, 0) ?? Vector3.Zero;
                if (kind == ScaleVectorKind) value = first * (float)Operand(id, 1, node, "b", 1);
                else if (kind == RotateVectorKind)
                {
                    var axis = ConnectedVector(id, 1) ?? Vector3.Up;
                    double degrees = Operand(id, 2, node, "degrees", 0) % 360;
                    value = axis.IsZeroApprox() ? first : first.Rotated(axis.Normalized(), (float)(degrees * Math.PI / 180));
                }
                else if (kind == TransformVectorKind)
                {
                    var transform = ConnectedTransform(id, 1) ?? Transform3D.Identity;
                    if (node.GetValueOrDefault("inverse", false).AsBool())
                    {
                        if (Math.Abs(transform.Basis.Determinant()) < 1e-12f) return vectors[id] = null;
                        transform = transform.AffineInverse();
                    }
                    value = node.GetValueOrDefault("is_direction", false).AsBool()
                        ? transform.Basis * first : transform * first;
                }
                else
                {
                    var second = ConnectedVector(id, 1) ?? Vector3.Zero;
                    value = node.GetValueOrDefault("operation", 0).AsInt32() switch
                    {
                        1 => first - second, 2 => first.Cross(second), 3 => first.Normalized(),
                        4 => (second - first).Normalized(), 5 => first * second,
                        6 => first.Min(second), 7 => first.Max(second),
                        8 => second.IsZeroApprox() ? Vector3.Zero : second * (first.Dot(second) / second.LengthSquared()),
                        9 => second.IsZeroApprox() ? first : first - 2f * first.Dot(second.Normalized()) * second.Normalized(),
                        10 => second.X == 0 || second.Y == 0 || second.Z == 0 ? new Vector3(float.NaN, float.NaN, float.NaN) : first / second,
                        11 => first.Abs(), 12 => -first,
                        13 => second.IsZeroApprox() ? first : first - first.Dot(second.Normalized()) * second.Normalized(),
                        14 => first.LimitLength(second.Length()),
                        15 => new Vector3(Mathf.Floor(first.X), Mathf.Floor(first.Y), Mathf.Floor(first.Z)),
                        16 => new Vector3(Mathf.Ceil(first.X), Mathf.Ceil(first.Y), Mathf.Ceil(first.Z)),
                        17 => new Vector3(Mathf.Round(first.X), Mathf.Round(first.Y), Mathf.Round(first.Z)),
                        18 => new Vector3(Math.Sign(first.X), Math.Sign(first.Y), Math.Sign(first.Z)),
                        _ => first + second
                    };
                }
            }
            return vectors[id] = value.IsFinite() ? value.Clamp(Vector3.One * -100000, Vector3.One * 100000) : null;
        }

        bool? ConnectedBoolean(string id, int port)
        {
            if (!TryDataInput(id, port, out var source)) return null;
            using var comparison = nodes[source.From].AsGodotDictionary();
            int kind = comparison.GetValueOrDefault("kind", 0).AsInt32();
            if (kind == BooleanInputKind)
            {
                bool inputValue = booleanInlet ?? comparison.GetValueOrDefault("value", false).AsBool();
                if (portValues != null) portValues[(source.From, source.Output)] = inputValue;
                return inputValue;
            }
            if (kind == LinkedGraphKind)
            {
                _ = Evaluate(source.From);
                bool? outputValue = linkedBooleanOutputs.GetValueOrDefault(source.From);
                if (portValues != null) portValues[(source.From, source.Output)] = outputValue;
                return outputValue;
            }
            if (kind == BooleanLogicKind)
            {
                bool first = ConnectedBoolean(source.From, 0) ?? comparison.GetValueOrDefault("bool_a", false).AsBool();
                bool second = ConnectedBoolean(source.From, 1) ?? comparison.GetValueOrDefault("bool_b", false).AsBool();
                bool logicValue = comparison.GetValueOrDefault("operation", 0).AsInt32() switch
                {
                    1 => first || second,
                    2 => first != second,
                    3 => !first,
                    4 => !(first && second),
                    5 => !(first || second),
                    6 => first == second,
                    _ => first && second
                };
                if (portValues != null) portValues[(source.From, source.Output)] = logicValue;
                return logicValue;
            }
            if (kind != CompareKind) return null;
            double a = Operand(source.From, 0, comparison, "a", 0);
            double b = Operand(source.From, 1, comparison, "b", 1);
            bool value = comparison.GetValueOrDefault("operation", 0).AsInt32() switch
            {
                1 => a <= b, 2 => a > b, 3 => a >= b, 4 => Math.Abs(a - b) <= 1e-9,
                5 => Math.Abs(a - b) > 1e-9, _ => a < b
            };
            if (portValues != null) portValues[(source.From, source.Output)] = value;
            return value;
        }

        bool Condition(string id, Settings branch) => ConnectedBoolean(id, 1) ?? branch.GetValueOrDefault("enabled", true).AsBool();

        Cue[] FilterImpactSpeed(string id, Settings node, Cue[] incoming)
        {
            double minimum = Math.Max(0, Operand(id, 1, node, "minimum_speed", .5));
            double maximum = Operand(id, 2, node, "maximum_speed", -1);
            if (maximum < 0) maximum = double.PositiveInfinity;
            var output = new List<Cue>();
            foreach (var cue in incoming)
            {
                if (cue.Trigger is not { } source) continue;
                double lower = Math.Max(minimum, source.Speed?.Minimum ?? 0);
                double upper = source.Speed is { Maximum: >= 0 } previous ? Math.Min(previous.Maximum, maximum) : maximum;
                var filter = new SpeedRange(lower, double.IsPositiveInfinity(upper) ? -1 : upper);
                if (filter.Valid) output.Add(cue with { Trigger = source with { Speed = filter } });
            }
            return output.ToArray();
        }

        Cue[] FilterMaterial(Settings node, Cue[] incoming)
        {
            var filter = MaterialFilter.FromNode(node);
            if (!filter.Valid) return [];
            var output = new List<Cue>();
            foreach (var cue in incoming)
            {
                if (cue.Trigger is not { } source) continue;
                MaterialFilter? combined = source.Material is { } prior ? prior.Intersect(filter) : filter;
                if (combined.HasValue) output.Add(cue with { Trigger = source with { Material = combined } });
            }
            return output.ToArray();
        }

        Cue[] CallGraph(string id, Settings node, Cue[] triggers)
        {
            double? supplied = ConnectedSeconds(id, 1);
            RandomTint? suppliedTint = ConnectedTintVariation(id, 2);
            RandomOffset? suppliedOffset = ConnectedOffsetVariation(id, 3);
            RandomAmount? suppliedAmount = ConnectedVariation(id, 4);
            double? suppliedNumber = ConnectedNumber(id, 5);
            Vector3? suppliedVector = ConnectedVector(id, 6);
            Color? suppliedColor = ConnectedColor(id, 7);
            bool? suppliedBoolean = ConnectedBoolean(id, 8);
            var suppliedDirection = ConnectedDirectionValue(id, 9);
            Transform3D? suppliedTransform = ConnectedTransform(id, 10);
            EnergyMapping? suppliedEnergy = ConnectedEnergy(id, 11);
            var suppliedEventNumber = ConnectedEventNumber(id, 12);
            var suppliedEventVector = ConnectedEventTuple(id, 13);
            var suppliedEventColor = ConnectedEventTuple(id, 14);
            int? suppliedInteger = ConnectedInteger(id, 16);
            Vector2? suppliedVector2 = ConnectedVector2(id, 17);
            string path = ParticleLinkedSubgraph.EffectivePath(nodes, inputs, id, node.GetValueOrDefault("graph_path", "").AsString());
            string identity = ParticleLinkedSubgraph.Identity(path);
            var parents = compilation.Parents;
            if (identity.Length == 0 || parents.Count >= 8 || compilation.Remaining <= 0 || !parents.Add(identity)) return [];
            try
            {
                using var asset = ParticleLinkedSubgraph.Load(path);
                if (asset == null) return [];
                using var emitters = ParticleLinkedSubgraph.Bindings(node, false);
                using var sources = ParticleLinkedSubgraph.Bindings(node, true);
                using var markers = ParticleLinkedSubgraph.Bindings(node, ParticleLinkedSubgraph.MarkerField);
                var child = CompileLive(asset.graph, triggers, supplied, suppliedTint, suppliedOffset, suppliedAmount, suppliedNumber, suppliedVector, suppliedColor, suppliedBoolean, suppliedDirection, suppliedTransform, suppliedEnergy, compilation,
                    original => emitterId(emitters.GetValueOrDefault(original, "").AsString()),
                    original => original.Length == 0 ? "" : sourceId(sources.GetValueOrDefault(original,
                        ParticleLinkedSubgraph.MissingSource).AsString()),
                    original => original.Length == 0 ? "" : markerId(markers.GetValueOrDefault(original, original).AsString()),
                    suppliedEventNumber, suppliedEventVector, suppliedEventColor, eventSeedScope + "/" + id, suppliedInteger, suppliedVector2);
                foreach (var (mapped, schedule) in child._emitters)
                {
                    if (!cues.TryGetValue(mapped, out var merged)) cues[mapped] = merged = new List<Cue>();
                    merged.AddRange(schedule.Take(Math.Max(0, MaximumLinkedNodes - merged.Count)));
                }
                linkedOutputs[id] = child._secondsOutput;
                linkedTintOutputs[id] = child._tintOutput;
                linkedOffsetOutputs[id] = child._offsetOutput;
                linkedAmountOutputs[id] = child._amountOutput;
                linkedNumberOutputs[id] = child._numberOutput;
                linkedVectorOutputs[id] = child._vectorOutput;
                linkedColorOutputs[id] = child._colorOutput;
                linkedBooleanOutputs[id] = child._booleanOutput;
                linkedDirectionOutputs[id] = child._directionOutput;
                linkedTransformOutputs[id] = child._transformOutput;
                linkedEnergyOutputs[id] = child._energyOutput;
                linkedEventNumbers[id] = child._eventNumberOutput;
                linkedEventVectors[id] = child._eventVectorOutput;
                linkedEventColors[id] = child._eventColorOutput;
                linkedIntegers[id] = child._integerOutput;
                linkedVectors2[id] = child._vector2Output;
                return child._output;
            }
            finally { parents.Remove(identity); }
        }

        Cue[] ConnectedEvents(string id, int port)
        {
            if (!inputs.TryGetValue((id, port), out var wire)) return [];
            var incoming = Evaluate(wire.From, wire.Output);
            if (!compilation.TrackPaths || compilation.Parents.Count != 0) return incoming;
            return incoming.Select(cue => cue with { Path = new CuePath(wire, cue.Path) }).ToArray();
        }

        Cue[] Evaluate(string id, int port = 0)
        {
            if (cached.TryGetValue((id, port), out var value)) return value;
            using var node = nodes[id].AsGodotDictionary();
            int kind = node.GetValueOrDefault("kind", 0).AsInt32();
            Cue[] prior = InputType(kind, 0) == 1 ? ConnectedEvents(id, 0) : [];
            value = kind switch
            {
                0 => [new Cue(0)],
                1 when prior.Length > 0 => prior.Select(cue => cue with
                {
                    Time = cue.Time + Math.Clamp(Seconds(id, node, .25), 0, 86400)
                }).ToArray(),
                2 when prior.Length > 0 => prior.Where(cue => cue.Interval == 0).Select(cue => cue with
                {
                    Interval = Math.Clamp(Seconds(id, node, 1), .016, 86400),
                    Count = Count(id, node, 8, 16384)
                }).ToArray(),
                5 when node.GetValueOrDefault("enabled", true).AsBool() => prior,
                BranchKind when Condition(id, node) == (port == 0) => prior,
                EventBranchKind => ApplyEventBranch(id, node, prior, port),
                OnceKind or CooldownKind or CounterKind or RateLimitKind => ApplyStateGate(id, node, prior, kind),
                ProbabilityGateKind => ApplyProbability(prior, id, node),
                ImpactSpeedGateKind => FilterImpactSpeed(id, node, prior),
                MaterialGateKind => FilterMaterial(node, prior),
                6 => [new Cue(0, Trigger: new Source(
                    node.GetValueOrDefault("event_kind", "").AsString() == "timeline_marker"
                        ? markerId(node.GetValueOrDefault("marker_id", "").AsString())
                        : sourceId(Reference(id, 0, ActorReferenceKind, "source_actor", node.GetValueOrDefault("source_actor", "").AsString())),
                    node.GetValueOrDefault("event_kind", "").AsString(),
                    Math.Max(0, Finite(node.GetValueOrDefault("minimum_energy", 0.0).AsDouble(), 0)),
                    node.GetValueOrDefault("use_position", true).AsBool(),
                    Math.Max(-1, Finite(node.GetValueOrDefault("maximum_energy", -1.0).AsDouble(), -1)), null,
                    node.GetValueOrDefault("keyframe_path", "").AsString().Trim()))],
                MergeEventsKind => prior.Concat(ConnectedEvents(id, 1))
                    .DistinctBy(cue => cue with { Path = null }).Take(MaximumLinkedNodes).ToArray(),
                GraphInputKind => inlet,
                LinkedGraphKind => CallGraph(id, node, prior),
                GraphOutputKind or EventRerouteKind => prior,
                _ => []
            };
            cached[(id, port)] = value;
            return value;
        }

        foreach (var (key, entry) in nodes)
        {
            string id = key.AsString();
            using var node = entry.AsGodotDictionary();
            int kind = node.GetValueOrDefault("kind", 0).AsInt32();
            if (kind == LinkedGraphKind) { _ = Evaluate(id); continue; }
            if (kind == GraphOutputKind) { if (result._output.Length == 0) result._output = Evaluate(id); continue; }
            if (kind == SecondsOutputKind) { result._secondsOutput ??= ConnectedSeconds(id, 0); continue; }
            if (kind == TintOutputKind) { result._tintOutput ??= ConnectedTintVariation(id, 0); continue; }
            if (kind == OffsetOutputKind) { result._offsetOutput ??= ConnectedOffsetVariation(id, 0); continue; }
            if (kind == AmountOutputKind) { result._amountOutput ??= ConnectedVariation(id, 0); continue; }
            if (kind == IntegerOutputKind) { result._integerOutput ??= ConnectedInteger(id, 0); continue; }
            if (kind == Vector2OutputKind) { result._vector2Output ??= ConnectedVector2(id, 0); continue; }
            if (kind == NumberOutputKind) { result._numberOutput ??= ConnectedNumber(id, 0); continue; }
            if (kind == VectorOutputKind) { result._vectorOutput ??= ConnectedVector(id, 0); continue; }
            if (kind == ColorOutputKind) { result._colorOutput ??= ConnectedColor(id, 0); continue; }
            if (kind == BooleanOutputKind) { result._booleanOutput ??= ConnectedBoolean(id, 0); continue; }
            if (kind == DirectionOutputKind) { result._directionOutput ??= ConnectedDirectionValue(id, 0); continue; }
            if (kind == TransformOutputKind) { result._transformOutput ??= ConnectedTransform(id, 0); continue; }
            if (kind == EnergyOutputKind) { result._energyOutput ??= ConnectedEnergy(id, 0); continue; }
            if (kind == EventNumberOutputKind) { result._eventNumberOutput ??= ConnectedEventNumber(id, 0); continue; }
            if (kind == EventVectorOutputKind) { result._eventVectorOutput ??= ConnectedEventTuple(id, 0); continue; }
            if (kind == EventColorOutputKind) { result._eventColorOutput ??= ConnectedEventTuple(id, 0); continue; }
            if (kind != 3) continue;
            string emitter = emitterId(Reference(id, 14, EmitterReferenceKind, "emitter", node.GetValueOrDefault("emitter", "").AsString()));
            if (emitter.Length == 0) continue;
            if (!cues.TryGetValue(emitter, out var list))
            {
                list = new List<Cue>();
                cues.Add(emitter, list);
            }
            var eventAmount = ConnectedEventNumber(id, 10);
            var eventOffset = ConnectedEventTuple(id, 11);
            var eventTint = ConnectedEventTuple(id, 12);
            var eventHeading = ConnectedEventTuple(id, 13);
            foreach (var cue in ConnectedEvents(id, 0).Take(Math.Max(0, MaximumLinkedNodes - list.Count)))
            {
                var direction = ConnectedDirection(id, cue.Trigger.HasValue);
                list.Add(cue with
                {
                    Duration = Math.Clamp(Seconds(id, node, -1), -1, 86400),
                    Amount = (float)Math.Clamp(Operand(id, 2, node, "amount_ratio", 1), 0, 1),
                    LocalOffset = ConnectedVector(id, 3),
                    Energy = cue.Trigger.HasValue ? ConnectedEnergy(id, 4) : null,
                    Tint = ConnectedColor(id, 5),
                    TintVariation = ConnectedTintVariation(id, 8),
                    OffsetVariation = ConnectedOffsetVariation(id, 9),
                    Variation = ConnectedVariation(id, 6),
                    EventAmount = eventAmount,
                    EventOffset = eventOffset,
                    EventTint = eventTint,
                    EventHeading = eventHeading,
                    Direction = direction.Source,
                    Cone = direction.Cone
                });
            }
        }
        result._statePlans = compilation.StatePlans;
        int remaining = MaximumLinkedNodes;
        foreach (var (id, list) in cues)
        {
            var bounded = list.Take(remaining).ToArray();
            result._emitters[id] = bounded;
            remaining -= bounded.Length;
        }
        if (portValues != null)
        {
            foreach (var (port, value) in numbers) portValues[port] = value;
            foreach (var (id, value) in vectors)
                portValues[(id, nodes[id].AsGodotDictionary().GetValueOrDefault("kind", -1).AsInt32() == LinkedGraphKind ? 6 : 0)] = value;
            foreach (var (id, value) in transforms) portValues[(id, 0)] = value;
            foreach (var (id, value) in colors) portValues[(id, 0)] = value;
            foreach (var edge in edges)
                if (TryDataInput(edge.To, edge.Input, out var source) && source.From != edge.From &&
                    portValues.TryGetValue((source.From, source.Output), out var routed))
                    portValues[(edge.From, edge.Output)] = routed;
            var traced = new List<PortInspection>();
            foreach (var ((node, port), value) in portValues) traced.Add(new(node, port, false, value));
            foreach (var edge in edges)
                if (portValues.TryGetValue((edge.From, edge.Output), out var value))
                    traced.Add(new(edge.To, edge.Input, true, value));
            result.InspectedPorts = traced;
        }
        return result;
    }

    private static double Finite(double value, double fallback) => double.IsFinite(value) ? value : fallback;
    internal const int MaximumStops = 16;
    internal const int MaximumCurvePoints = 128;

    private static float SampleCurve(Settings node, double value)
    {
        float position = (float)Math.Clamp(value, 0, 1);
        return Math.Clamp(ReadCurve(node)?.Sample(position) ?? position, 0, 1);
    }

    internal static Curve? ReadCurve(Settings node)
    {
        if (!node.TryGetValue("curve", out var raw) || raw.VariantType != Variant.Type.Object ||
            raw.AsGodotObject() is not Curve curve || curve.PointCount is < 2 or > MaximumCurvePoints) return null;
        for (int index = 0; index < curve.PointCount; index++)
        {
            var point = curve.GetPointPosition(index);
            if (!point.IsFinite() || point.X is < 0 or > 1 ||
                !float.IsFinite(curve.GetPointLeftTangent(index)) || !float.IsFinite(curve.GetPointRightTangent(index))) return null;
        }
        return curve;
    }
    internal static Gradient? ReadGradient(Settings node)
    {
        if (!node.TryGetValue("gradient", out var raw) || raw.VariantType != Variant.Type.Object ||
            raw.AsGodotObject() is not Gradient gradient || gradient.GetPointCount() is < 2 or > MaximumStops) return null;
        float previous = -1;
        for (int index = 0; index < gradient.GetPointCount(); index++)
        {
            float offset = gradient.GetOffset(index);
            if (offset is not (>= 0 and <= 1) || offset <= previous || !ValidTint(gradient.GetColor(index))) return null;
            previous = offset;
        }
        return gradient;
    }
    private static bool ValidTint(Color color) => color.R is >= 0 and <= 16 && color.G is >= 0 and <= 16 &&
        color.B is >= 0 and <= 16 && color.A is >= 0 and <= 1;

    internal bool TryWindow(string id, double localTime, double startOffset, out double start, out double duration)
        => TryWindow(id, localTime, startOffset, null, out start, out duration, out _, out _);

    internal bool HasSceneSource(string id)
        => _emitters.TryGetValue(id, out var cues) && Array.Exists(cues, cue => cue.Trigger != null);

    internal string[] SceneSourceActors() => _emitters.Values.SelectMany(cues => cues)
        .Where(cue => cue.Trigger is { Actor.Length: > 0, Kind: not "timeline_marker" }).Select(cue => cue.Trigger!.Value.Actor)
        .Distinct(StringComparer.Ordinal).ToArray();

    internal bool TryWindow(string id, double localTime, double startOffset,
        Func<SceneQuery, IReadOnlyList<SceneCue>>? sceneEvents, out double start, out double duration,
        out Vector3? position, out float amount) =>
        TryWindow(id, localTime, startOffset, sceneEvents, out start, out duration, out position, out amount, out _);

    internal bool TryWindow(string id, double localTime, double startOffset,
        Func<SceneQuery, IReadOnlyList<SceneCue>>? sceneEvents, out double start, out double duration,
        out Vector3? position, out float amount, out Vector3? localOffset) =>
        TryWindow(id, localTime, startOffset, sceneEvents, out start, out duration, out position, out amount, out localOffset, out _);

    internal bool TryWindow(string id, double localTime, double startOffset,
        Func<SceneQuery, IReadOnlyList<SceneCue>>? sceneEvents, out double start, out double duration,
        out Vector3? position, out float amount, out Vector3? localOffset, out Color? tint) =>
        TryWindow(id, localTime, startOffset, sceneEvents, out start, out duration, out position, out amount, out localOffset, out tint, out _);

    internal bool TryWindow(string id, double localTime, double startOffset,
        Func<SceneQuery, IReadOnlyList<SceneCue>>? sceneEvents, out double start, out double duration,
        out Vector3? position, out float amount, out Vector3? localOffset, out Color? tint, out Vector3? direction) =>
        ResolveWindow(id, localTime, startOffset, sceneEvents, out start, out duration, out position,
            out amount, out localOffset, out tint, out direction, out _, out _, out _);

    internal bool InspectWindow(string id, double localTime, double startOffset,
        Func<SceneQuery, IReadOnlyList<SceneCue>>? sceneEvents, out CueInspection result)
    {
        bool connected = ResolveWindow(id, localTime, startOffset, sceneEvents, out var start, out var duration,
            out var point, out var amount, out var offset, out var tint, out var direction, out var path,
            out var trigger, out var context);
        result = new(start, duration, point, amount, offset, tint, direction, path, trigger, context);
        return connected;
    }

    private bool ResolveWindow(string id, double localTime, double startOffset,
        Func<SceneQuery, IReadOnlyList<SceneCue>>? sceneEvents, out double start, out double duration,
        out Vector3? position, out float amount, out Vector3? localOffset, out Color? tint, out Vector3? direction,
        out CuePath? path, out Source? trigger, out SceneCue? context)
    {
        start = double.NegativeInfinity;
        duration = -1;
        position = null;
        amount = 1;
        localOffset = null;
        tint = null;
        direction = null;
        path = null;
        trigger = null;
        context = null;
        if (!_emitters.TryGetValue(id, out var cues)) return false;
        var state = _statePlans.Count == 0 ? null : new StateEvaluation(this, sceneEvents, localTime - startOffset);
        double best = start, window = duration;
        // Connected routes with no surviving cue must report no emission.
        // Unconnected emitters retain the authored fallback ratio of one.
        float ratio = 0;
        Vector3? point = null, offset = null, heading = null;
        Color? color = null;
        CuePath? route = null;
        Source? sceneSource = null;
        SceneCue? sceneContext = null;
        void Include(Cue cue, double origin, Vector3? candidate, SceneCue? recorded = null)
        {
            double relative = localTime - origin - startOffset;
            if (!double.IsFinite(relative) || relative < cue.Time) return;
            int last = cue.Interval > 0 ? (int)Math.Min(cue.Count - 1, Math.Floor((relative - cue.Time) / cue.Interval)) : 0;
            float baseLevel = cue.Amount;
            if (recorded is { } entry && cue.Energy is { } map)
            {
                double metric = map.UseSpeed ? entry.ImpactSpeed ?? double.NaN : entry.Energy;
                baseLevel *= map.Evaluate(metric);
            }
            if (!float.IsFinite(baseLevel) || baseLevel <= 0) return;
            // Rejected or zero-amount repetitions must not mask an earlier
            // accepted repetition whose window is still active.
            for (int repetition = last; repetition >= 0; repetition--)
            {
            double eventTime = origin + cue.Time + cue.Interval * repetition;
            double time = eventTime + startOffset;
            if (time <= best || cue.Duration >= 0 && localTime >= time + cue.Duration) break;
            if (state != null && !state.Accepts(cue, origin, repetition, recorded)) continue;
            float level = baseLevel * cue.EventFactor(eventTime, repetition, recorded, origin);
            if (!float.IsFinite(level) || level <= 0) continue;
            best = time;
            window = cue.Duration;
            point = candidate;
            ratio = level;
            offset = cue.OffsetAt(eventTime, repetition, recorded);
            color = cue.TintAt(eventTime, repetition, recorded);
            route = cue.Path;
            sceneSource = cue.Trigger;
            sceneContext = recorded;
            heading = cue.DirectionAt(eventTime, repetition, recorded);
            break;
            }
        }
        foreach (var cue in cues)
        {
            if (cue.Trigger is not { } source) Include(cue, 0, null);
            else if (sceneEvents != null)
            {
                if (cue.Energy is { } map)
                {
                    // Below-range values clamp to the first sample. They can
                    // only be pruned when that sample evaluates to zero.
                    bool pruneBelow = map.Response == null || map.Response[0] <= 0;
                    double minimum = pruneBelow ? Math.BitIncrement(map.Minimum) : 0;
                    if (map.UseSpeed)
                    {
                        // Speed-based curves require a measured speed even when
                        // the response at zero is nonzero.
                        var speed = new SpeedRange(Math.Max(source.Speed?.Minimum ?? 0, minimum), source.Speed?.Maximum ?? -1);
                        if (!speed.Valid) continue;
                        source = source with { Speed = speed };
                    }
                    else if(pruneBelow) source = source with { MinimumEnergy = Math.Max(source.MinimumEnergy, minimum) };
                }
                if (source.MaximumEnergy >= 0 && source.MinimumEnergy > source.MaximumEnergy) continue;
                double latest = localTime - startOffset - cue.Time;
                double earliest = cue.Duration < 0 ? double.NegativeInfinity :
                    latest - cue.Interval * (cue.Count - 1) - cue.Duration;
                // A later event with zero random amount must not hide an earlier
                // still-active event, so inspect the available event range when
                // an amount node is connected.
                bool latestIsEnough = cue.Count == 1 && cue.Gates == null && cue.Variation == null &&
                    cue.Energy?.Response == null && source.Speed == null && source.Material == null &&
                    cue.EventAmount == null && cue.EventConditions == null && cue.StateChecks == null;
                foreach (var entry in sceneEvents(new SceneQuery(source, earliest, latest, latestIsEnough)))
                {
                    if (!source.Accepts(entry)) continue;
                    Include(cue, entry.Time, source.UsePosition ? entry.Point : null, entry);
                }
            }
        }
        start = best;
        duration = window;
        position = point;
        amount = ratio;
        localOffset = offset;
        tint = color;
        direction = heading;
        path = route;
        trigger = sceneSource;
        context = sceneContext;
        return true;
    }

    private static Vector3? ReflectImpact(SceneCue? cue)
    {
        if (cue?.Velocity is not { } velocity || cue?.Normal is not { } normal ||
            !velocity.IsFinite() || !normal.IsFinite() || velocity.IsZeroApprox() || normal.IsZeroApprox()) return null;
        normal = normal.Normalized();
        var reflected = velocity - 2f * velocity.Dot(normal) * normal;
        return reflected.IsFinite() && !reflected.IsZeroApprox() ? reflected.Normalized() : null;
    }
}
