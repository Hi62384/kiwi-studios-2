using System;
using System.Linq;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class SceneDataWorkflowTest
{
    private void VerifyImpactSpeedGate()
    {
        using var nodes = new Settings
        {
            ["collision"] = new Settings { ["kind"] = 6, ["source_actor"] = "body", ["event_kind"] = "impact" },
            ["speed"] = new Settings { ["kind"] = ParticleCueGraph.ImpactSpeedGateKind, ["minimum_speed"] = 2.0,
                ["maximum_speed"] = 8.0 },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "sparks" }
        };
        using var wires = new Godot.Collections.Array
        {
            new ParticleCueGraph.Edge("collision", 0, "speed", 0).ToData(),
            new ParticleCueGraph.Edge("speed", 0, "emit", 0).ToData()
        };
        using var graph = new Settings { ["nodes"] = nodes, ["edges"] = wires };
        using var clip = new ActorClip { start_time = 1, duration = 2, playback_speed = 2 };
        using var collisions = new Godot.Collections.Array
        {
            new Settings { ["time"] = 1.1, ["type"] = "impact", ["velocity"] = Vector3.Left * 4, ["point"] = Vector3.Left },
            new Settings { ["time"] = 1.2, ["type"] = "impact", ["velocity"] = Vector3.Right, ["point"] = Vector3.Right },
            new Settings { ["time"] = 1.3, ["type"] = "impact", ["velocity"] = Vector3.Up * 10, ["point"] = Vector3.Up },
            new Settings { ["time"] = 1.4, ["type"] = "impact", ["point"] = Vector3.Forward }
        };
        using var state = new Settings { ["destruction_events"] = collisions };
        using var states = new Settings { ["body"] = state };
        bool Resolves(ParticleCueGraph plan) => plan.TryWindow("sparks", 1, 0,
            query => TimelineEditorOperations.DestructionCues(states, clip, 1.5, query.Source, query),
            out var cue, out _, out var position, out _) &&
            System.Math.Abs(cue - .2) < 1e-7 && position == Vector3.Left;
        Check(Resolves(ParticleCueGraph.Compile(graph)),
            "Impact Speed Gate filters native collision records before choosing the latest retimed event");
        using var bake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = bake;
        Check(ParticleCueGraph.HasCurrentBake(graph) && Resolves(ParticleCueGraph.Compile(graph)),
            "Baked effects retain the collision speed range");
        using var speed = nodes["speed"].AsGodotDictionary();
        speed["minimum_speed"] = 5.0;
        Check(!ParticleCueGraph.HasCurrentBake(graph) && !Resolves(ParticleCueGraph.Compile(graph)),
            "Raising the minimum speed invalidates the bake and removes the earlier qualifying cue");
    }

    private void VerifyMergedEvents()
    {
        using var nodes = new Settings
        {
            ["start"] = new Settings { ["kind"] = 0 },
            ["impact"] = new Settings { ["kind"] = 6, ["source_actor"] = "target", ["event_kind"] = "Impact" },
            ["merge"] = new Settings { ["kind"] = ParticleCueGraph.MergeEventsKind },
            ["delay"] = new Settings { ["kind"] = 1, ["seconds"] = .1 },
            ["repeat"] = new Settings { ["kind"] = 2, ["seconds"] = .15, ["count"] = 2 },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "test", ["seconds"] = .03 }
        };
        using var edges = new Godot.Collections.Array
        {
            new ParticleCueGraph.Edge("start", 0, "merge", 0).ToData(),
            new ParticleCueGraph.Edge("impact", 0, "merge", 1).ToData(),
            new ParticleCueGraph.Edge("merge", 0, "delay", 0).ToData(),
            new ParticleCueGraph.Edge("delay", 0, "repeat", 0).ToData(),
            new ParticleCueGraph.Edge("repeat", 0, "emit", 0).ToData()
        };
        using var graph = new Settings { ["nodes"] = nodes, ["edges"] = edges };
        var impact = new Vector3(2, 3, 4);
        bool Emits(ParticleCueGraph plan, double time, bool expectsImpact)
        {
            return plan.TryWindow("test", time + .01, 0, request => request.Source.Actor == "target"
                ? [new ParticleCueGraph.SceneCue(.6, impact)] : [], out double start, out _, out var position, out _) &&
                Math.Abs(start - time) < 1e-6 && position == (expectsImpact ? impact : (Vector3?)null);
        }
        bool All(ParticleCueGraph plan) =>
            Emits(plan, .85, true) && Emits(plan, .7, true) && Emits(plan, .25, false) && Emits(plan, .1, false);
        Check(All(ParticleCueGraph.Compile(graph)), "Merge Events preserves both event streams through shared delay and repetition nodes");
        using var bake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = bake;
        Check(ParticleCueGraph.HasCurrentBake(graph) && All(ParticleCueGraph.Compile(graph)),
            "A baked merged stream retains both timing and scene-event positions during a backward seek");
        var monitor = ParticleCueGraph.CompileForMonitor(graph);
        bool Route(double time, string origin)
        {
            if (!monitor.InspectWindow("test", time, 0, query => query.Latest >= .6
                    ? [new ParticleCueGraph.SceneCue(.6, impact)] : [], out var cue) ||
                !double.IsFinite(cue.Start)) return false;
            var path = cue.Path;
            return path?.Edge.From == "repeat" && path.Previous?.Edge.From == "delay" &&
                path.Previous.Previous?.Edge.From == "merge" && path.Previous.Previous.Previous?.Edge.From == origin;
        }
        Check(Route(.86, "impact") && Route(.26, "start"),
            "The monitor follows only the active branch through merged events, including after rewind");
    }

    private void VerifyGradientTint()
    {
        var midpoint = new Color(.3f, .8f, .15f, .4f);
        using var gradient = new Gradient { Offsets = new[] { 0f, .4f, 1f }, Colors = new[] { Colors.Red, midpoint, Colors.Blue } };
        using var nodes = new Settings
        {
            ["start"] = new Settings { ["kind"] = 0 },
            ["position"] = new Settings { ["kind"] = ParticleCueGraph.ScalarKind, ["a"] = .2 },
            ["gradient"] = new Settings { ["kind"] = ParticleCueGraph.GradientSampleKind, ["gradient"] = gradient },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "color-test" }
        };
        using var edges = new Godot.Collections.Array
        {
            new ParticleCueGraph.Edge("start", 0, "emit", 0).ToData(),
            new ParticleCueGraph.Edge("position", 0, "gradient", 0).ToData(),
            new ParticleCueGraph.Edge("gradient", 0, "emit", 5).ToData()
        };
        using var graph = new Settings { ["nodes"] = nodes, ["edges"] = edges };
        Color? Tint(ParticleCueGraph plan)
        {
            plan.TryWindow("color-test", .5, 0, null, out _, out _, out _, out _, out _, out var tint);
            return tint;
        }
        var expected = Colors.Red.Lerp(midpoint, .5f);
        Check(Tint(ParticleCueGraph.Compile(graph))?.IsEqualApprox(expected) == true,
            "Sample Gradient evaluates a multicolor ramp from the connected number, including alpha");
        using var bake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = bake;
        Check(ParticleCueGraph.HasCurrentBake(graph) && Tint(ParticleCueGraph.Compile(graph))?.IsEqualApprox(expected) == true,
            "Gradient tint survives an event bake");
        gradient.SetColor(0, Colors.Yellow);
        Check(!ParticleCueGraph.HasCurrentBake(graph) && Tint(ParticleCueGraph.Compile(graph))?.IsEqualApprox(Colors.Yellow.Lerp(midpoint, .5f)) == true,
            "Editing a gradient stop invalidates its stale tint bake");

        using var curve = ActorValueCurve.preset("Quadratic");
        using var remap = new Settings { ["kind"] = ParticleCueGraph.RemapKind, ["b"] = 1.0, ["c"] = 0.0, ["e"] = 2.0 };
        nodes["distance"] = new Settings { ["kind"] = ParticleCueGraph.DistanceFalloffKind, ["a"] = 3.0, ["b"] = 1.0, ["c"] = 9.0 };
        nodes["remap"] = remap;
        nodes["curve"] = new Settings { ["kind"] = ParticleCueGraph.CurveSampleKind, ["curve"] = curve };
        edges.Add(new ParticleCueGraph.Edge("distance", 0, "remap", 0).ToData());
        edges.Add(new ParticleCueGraph.Edge("remap", 0, "curve", 0).ToData());
        edges.Add(new ParticleCueGraph.Edge("curve", 0, "emit", 2).ToData());
        static float Amount(ParticleCueGraph plan)
        {
            plan.TryWindow("color-test", .5, 0, null, out _, out _, out _, out float amount);
            return amount;
        }
        Check(Mathf.IsEqualApprox(Amount(ParticleCueGraph.Compile(graph)), .25f),
            "Distance Falloff, reversed-range Remap and Evaluate Curve drive an emitter's amount");
        using var curveBake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = curveBake;
        Check(ParticleCueGraph.HasCurrentBake(graph) && Mathf.IsEqualApprox(Amount(ParticleCueGraph.Compile(graph)), .25f),
            "A numeric curve chain keeps the same emission amount after baking");
        curve.SetPointLeftTangent(1, 0f);
        Check(!ParticleCueGraph.HasCurrentBake(graph) && Mathf.IsEqualApprox(Amount(ParticleCueGraph.Compile(graph)), .5f),
            "Changing a tangent immediately replaces the baked response");
        remap["b"] = 0.0;
        var collapsed=ParticleCueGraph.CompileForMonitor(graph,inspectPorts:true);
        var hasWindow=collapsed.TryWindow("color-test",.5,0,null,out double collapsedStart,out _,out _,out _);
        Check(collapsed.InspectedPorts.Contains(new ParticleCueGraph.PortInspection("remap",0,false,0.0))&&
            (!hasWindow||double.IsNegativeInfinity(collapsedStart)),
            "A collapsed input range maps to the first output, with zero amount producing no active emission window");

        using var timing = ActorValueCurve.preset("Quadratic");
        nodes["source"] = new Settings { ["kind"] = 6 };
        nodes["seconds"] = new Settings { ["kind"] = 4, ["seconds"] = 1.0 };
        nodes["timing"] = new Settings { ["kind"] = ParticleCueGraph.TimeCurveKind, ["curve"] = timing,
            ["curve_input_length"] = 2.0, ["curve_output_length"] = 4.0 };
        nodes["delay"] = new Settings { ["kind"] = 1 };
        nodes["energy"] = new Settings { ["kind"] = ParticleCueGraph.EventEnergyKind, ["curve"] = timing };
        edges[0] = new ParticleCueGraph.Edge("delay", 0, "emit", 0).ToData();
        edges.RemoveAt(edges.Count - 1);
        edges.Add(new ParticleCueGraph.Edge("source", 0, "delay", 0).ToData());
        edges.Add(new ParticleCueGraph.Edge("seconds", 0, "timing", 0).ToData());
        edges.Add(new ParticleCueGraph.Edge("timing", 0, "delay", 1).ToData());
        edges.Add(new ParticleCueGraph.Edge("energy", 0, "emit", 4).ToData());
        bool DelayedResponse(ParticleCueGraph plan, double expectedTime, float expectedStrength) =>
            plan.TryWindow("color-test", 2.1, 0, _ => [new ParticleCueGraph.SceneCue(.5, Vector3.Zero, 5)],
                out double start, out _, out _, out float amount) &&
            Math.Abs(start - expectedTime) < 1e-6 && Mathf.IsEqualApprox(amount, expectedStrength);
        Check(DelayedResponse(ParticleCueGraph.Compile(graph), 1.5, .25f),
            "Time Curve shapes a scene event delay and the custom Impact Strength curve shapes its emitted response");
        using var responseBake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = responseBake;
        Check(ParticleCueGraph.HasCurrentBake(graph) && DelayedResponse(ParticleCueGraph.Compile(graph), 1.5, .25f),
            "Curved timing and sampled scene-event strength survive an event bake");
        timing.SetPointLeftTangent(1, 0);
        Check(!ParticleCueGraph.HasCurrentBake(graph) && !DelayedResponse(ParticleCueGraph.Compile(graph), 1.5, .25f),
            "Editing the response invalidates the cached time and impact-strength curves");

        using var response = new Curve();
        response.AddPoint(Vector2.Zero);
        response.AddPoint(new Vector2(.25f, .8f));
        response.AddPoint(new Vector2(.5f, 0));
        response.AddPoint(Vector2.One);
        using var energy = nodes["energy"].AsGodotDictionary();
        energy["curve"] = response;
        using var delay = nodes["delay"].AsGodotDictionary();
        delay["seconds"] = 0.0;
        edges.RemoveAt(edges.Count - 2);
        var newest = new ParticleCueGraph.SceneCue(.55, Vector3.Right, 5);
        var older = new ParticleCueGraph.SceneCue(.5, Vector3.Left, 2.5);
        var notched = ParticleCueGraph.Compile(graph);
        Check(notched.TryWindow("color-test", .6, 0, query => query.LatestOnly ? [newest] : [newest, older],
            out double active, out _, out _, out float strength) && Mathf.IsEqualApprox(active, .5) && strength > .79f,
            "A zero in the impact response leaves an earlier eligible event active");
    }

    private void VerifyProbabilityGate()
    {
        using var gate = new Settings { ["kind"] = ParticleCueGraph.ProbabilityGateKind, ["chance"] = .25, ["seed"] = 401 };
        using var emit = new Settings { ["kind"] = 3, ["emitter"] = "test", ["seconds"] = .03 };
        using var nodes = new Settings
        {
            ["start"] = new Settings { ["kind"] = 0 },
            ["repeat"] = new Settings { ["kind"] = 2, ["seconds"] = .125, ["count"] = 64 },
            ["gate"] = gate,
            ["emit"] = emit
        };
        using var edges = new Godot.Collections.Array
        {
            new ParticleCueGraph.Edge("start", 0, "repeat", 0).ToData(),
            new ParticleCueGraph.Edge("repeat", 0, "gate", 0).ToData(),
            new ParticleCueGraph.Edge("gate", 0, "emit", 0).ToData()
        };
        using var graph = new Settings { ["nodes"] = nodes, ["edges"] = edges };
        bool Pass(ParticleCueGraph plan, int i) =>
            plan.TryWindow("test", i * .125 + .01, 0, out var window, out _) && double.IsFinite(window);
        var plan = ParticleCueGraph.Compile(graph);
        bool[] initial = Enumerable.Range(0, 64).Select(i => Pass(plan, i)).ToArray();
        Check(initial.Count(passed => passed) is >= 8 and <= 27, "A 25% gate independently samples each repetition at a stable rate");
        using var bake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = bake;
        var rebuilt = ParticleCueGraph.Compile(graph);
        Check(ParticleCueGraph.HasCurrentBake(graph) &&
            Enumerable.Range(0, 64).Reverse().All(i => Pass(rebuilt, i) == initial[i]),
            "A baked probability gate reproduces the accepted events after a backward seek");
        gate["seed"] = 402;
        var changed = ParticleCueGraph.Compile(graph);
        Check(!ParticleCueGraph.HasCurrentBake(graph) && Enumerable.Range(0, 64).Any(i => Pass(changed, i) != initial[i]),
            "Changing a probability seed updates the schedule and invalidates its stale bake");
        emit["seconds"] = .25;
        gate["seed"] = 401;
        var overlapping = ParticleCueGraph.Compile(graph);
        int skipped = Enumerable.Range(1, 63).First(i => initial[i - 1] && !initial[i]);
        Check(overlapping.TryWindow("test", skipped * .125 + .01, 0, out var older, out _) && Math.Abs(older - (skipped - 1) * .125) < 1e-6,
            "A skipped event leaves a previously accepted overlapping window active");

        using var variation = new Settings { ["kind"] = ParticleCueGraph.RandomAmountKind,
            ["seed"] = 58, ["random_min"] = .2, ["random_max"] = .65 };
        nodes["random"] = variation;
        edges.Add(new ParticleCueGraph.Edge("random", 0, "emit", 6).ToData());
        gate["chance"] = 1.0;
        emit["seconds"] = .03;
        float Amount(ParticleCueGraph compiled, int i)
        {
            compiled.TryWindow("test", i * .125 + .01, 0, null, out _, out _, out _, out var amount);
            return amount;
        }
        var live = ParticleCueGraph.Compile(graph);
        float[] amounts = Enumerable.Range(0, 64).Select(i => Amount(live, i)).ToArray();
        Check(amounts.All(value => value is >= .2f and <= .65f) && amounts.Distinct().Count() > 50,
            "Random Event Amount varies repeated events within the authored bounds");
        using var variationBake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = variationBake;
        var baked = ParticleCueGraph.Compile(graph);
        Check(ParticleCueGraph.HasCurrentBake(graph) && Enumerable.Range(0, 64).Reverse().All(i => Amount(baked, i) == amounts[i]),
            "Baked event variation reproduces the live amounts when seeking backward");
        variation["seed"] = 59;
        var reseeded = ParticleCueGraph.Compile(graph);
        Check(!ParticleCueGraph.HasCurrentBake(graph) && Enumerable.Range(0, 64).Any(i => Amount(reseeded, i) != amounts[i]),
            "Changing the event variation seed invalidates its bake and regenerates the amounts");

        using var cone = new Settings { ["kind"] = ParticleCueGraph.RandomDirectionKind, ["seed"] = 68,
            ["cone_angle"] = 25.0, ["axis_x"] = 1f, ["axis_y"] = 0f };
        nodes["cone"] = cone;
        edges.Add(new ParticleCueGraph.Edge("cone", 0, "emit", 7).ToData());
        Vector3 Direction(ParticleCueGraph compiled, int i)
        {
            compiled.TryWindow("test", i * .125 + .01, 0, null, out _, out _, out _, out _, out _, out _, out var heading);
            return heading ?? Vector3.Zero;
        }
        var scattered = ParticleCueGraph.Compile(graph);
        var headings = Enumerable.Range(0, 64).Select(i => Direction(scattered, i)).ToArray();
        Check(headings.All(heading => Mathf.IsEqualApprox(heading.Length(), 1f) && heading.X >= Math.Cos(25 * Math.PI / 180) - .0001) &&
            headings.Distinct().Count() == 64, "Random Direction generates unit directions inside the authored world-space cone");
        using var coneBake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = coneBake;
        var recordedCone = ParticleCueGraph.Compile(graph);
        Check(ParticleCueGraph.HasCurrentBake(graph) && Enumerable.Range(0, 64).Reverse().All(i => Direction(recordedCone, i) == headings[i]),
            "Seeded cone directions reproduce exactly on a baked backward seek");
    }
}
