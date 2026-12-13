using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiTimelinePhysics : RefCounted
{
    private const int SeekBudget = 240;
    private readonly TimelinePhysicsOperations _operations = new();

    [Signal] public delegate void status_changedEventHandler(string message);
    [Signal] public delegate void fluid_contactsEventHandler(string actor_id, double scene_time, GArray contacts);
    [Signal] public delegate void mesh_damageEventHandler(string actor_id, double scene_time, Settings impact);
    [Signal] public delegate void mesh_fracturedEventHandler(string actor_id, double scene_time, int pieces);
    [Signal] public delegate void connection_brokenEventHandler(string actor_id, string connection_id, double scene_time);
    [Signal] public delegate void destruction_eventEventHandler(Settings record);

    public KiwiPhysicsCollisionWorld world { get; set; } = new();
    public KiwiFluidBridge fluid { get; set; } = new();
    public KiwiPowderBridge powder { get; set; } = new();
    public KiwiDestructionBridge destruction { get; set; } = new();
    public KiwiStructureBridge structure { get; set; } = new();
    public KiwiDebrisBridge debris { get; set; } = new();
    public KiwiDestructionVFX vfx { get; set; } = new();
    public Settings prototypes { get; set; } = new();
    public Settings states { get; set; } = new();
    public Settings checkpoints { get; set; } = new();
    public Settings display_states { get; set; } = new();
    public Settings base_display_states { get; set; } = new();
    public string signature { get; set; } = "";
    public bool dirty { get; set; } = true;
    public bool pending { get; set; } = false;
    public string status { get; set; } = "";
    public int steps_taken { get; set; } = 0;
    public int generation { get; set; } = 0;
    public int rate { get; set; } = 60;
    public double origin { get; set; } = 0.0;
    public int step { get; set; } = 0;
    public double requested_time { get; set; } = double.NaN;
    public RefCounted? _model { get; set; }
    public Settings _runtimes { get; set; } = new();
    public Settings _floor_states { get; set; } = new();
    public int _floor_step { get; set; } = -1;
    public double _applied_time { get; set; } = double.NaN;
    public Godot.Collections.Array<string> _warnings { get; set; } = new();
    public string _baking_actor { get; set; } = "";
    public Settings _baking_actors { get; set; } = new();
    public bool bake_cancelled { get; set; } = false;
    public double bake_progress { get; set; } = 0.0;

    public bool is_baking(string id) => _operations.is_baking(this, id);

    public void cancel_bake() => _operations.cancel_bake(this);

    public void mark_dirty() => _operations.mark_dirty(this);

    public void invalidate_asset(string path) => _operations.invalidate_asset(this, path);

    public void dispose(bool keep_prepared) => _operations.dispose(this, keep_prepared);
    public void dispose() => dispose(false);

    public void restore_visuals() => _operations.restore_visuals(this);

    public ActorRuntime? _runtime(string actor_id) => _operations.runtime(this, actor_id) as ActorRuntime;

    public double _local(ActorData actor, double time) => _operations.local(this, actor, time);

    public Transform3D animated_world(string actor_id, double time, bool simulated_parent, Settings visited) => _operations.animated_world(this, actor_id, time, simulated_parent, visited);
    public Transform3D animated_world(string actor_id, double time) => animated_world(actor_id, time, false, new Settings());
    public Transform3D animated_world(string actor_id, double time, bool simulated_parent) => animated_world(actor_id, time, simulated_parent, new Settings());

    public Transform3D bone_world(string actor_id, string bone_name, double time) => _operations.bone_world(this, actor_id, bone_name, time);

    public Vector3 attachment(string actor_id, string bone, Vector3 offset, double time, Transform3D fallback) => _operations.attachment(this, actor_id, bone, offset, time, fallback);

    public Transform3D source_transform(string actor_id, Settings config, double time) => _operations.source_transform(this, actor_id, config, time);

    public void _warn(string message) => _operations.warn(this, message);

    public void _setup(RefCounted model, Settings runtimes, string new_signature) => _operations.setup(this, model, runtimes, new_signature);

    public Settings _snapshot(Settings value) => _operations.snapshot(value);

    public int _depth(string id) => _operations.depth(this, id);

    public void _cache() => _operations.cache(this);

    public void evaluate(RefCounted model, Settings runtimes, double time, int budget) => _operations.evaluate(this, model, runtimes, time, budget);
    public void evaluate(RefCounted model, Settings runtimes, double time) => evaluate(model, runtimes, time, SeekBudget);

    public void _initialize(string id, Settings state, Settings config, double time) => _operations.initialize(this, id, state, config, time);

    public Settings _simulation_geometry(string id, Settings state, Settings captured) => _operations.simulation_geometry(this, id, state, captured);
    public Settings _simulation_geometry(string id, Settings state) => _simulation_geometry(id, state, new Settings());

    public void _ensure_graph(string id, Settings state, Settings config) => _operations.ensure_graph(this, id, state, config);

    public void _step(double time, double dt) => _operations.step(this, time, dt);

    public Vector3 _gravity(Settings config) => _operations.gravity(config);

    public Vector3 _environment_wind(ActorData? actor, double time) => _operations.environment_wind(this, actor, time);
    internal double WeatherEmission(Vector3 position,double time,int channel,string sourceId) => _operations.WeatherEmission(this,position,time,channel,sourceId);

    public Settings _events(Settings config, double local, double h) => _operations.events(config, local, h);

    public void _rigid(string id, Settings state, Settings config, Transform3D target, double time, double h) => _operations.rigid(this, id, state, config, target, time, h);

    public Settings _pin_positions(string id, Settings state, Settings config, double time) => _operations.pin_positions(this, id, state, config, time);

    public void _particles(string id, Settings state, Settings config, double time, double h) => _operations.particles(this, id, state, config, time, h);

    public void _skeleton(string id, Settings state, Settings config, double time, double h) => _operations.skeleton(this, id, state, config, time, h);

    public Settings _baked(Settings bake, double time) => _operations.baked(this, bake, time);

    public void _interpolate_points(Settings result, Settings left, Settings right, double fraction) => _operations.interpolate_points(result, left, right, fraction);

    public void _apply(double time) => _operations.apply(this, time);

    public void freeze(RefCounted model, ActorData actor) => _operations.freeze(this, model, actor);

    public Variant bake(Control editor, ActorData actor, double start, double end) =>
        GodotAsyncResult.StartVariant(BakeActor(editor, actor, start, end));

    private async Task<Variant> BakeActor(Control editor, ActorData actor, double start, double end)
    {
        var job = _operations.bake_begin(this, editor, actor, start, end);
        string error = job["error"].AsString();
        if (error.Length > 0) return error;
        var tree = editor.GetTree();
        int count = job["count"].AsInt32();

        try
        {
            for (int index = 0; index < count; index++)
            {
                if (!_operations.bake_valid(editor, job)) break;
                _operations.bake_seek(this, editor, job, index);
                while (pending)
                {
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    if (!_operations.bake_valid(editor, job)) break;
                    editor.Call("_evaluate_runtimes");
                }
                if (!_operations.bake_valid(editor, job)) break;
                error = _operations.bake_sample(this, job);
                if (error.Length > 0) break;
                if (index % 12 == 0) await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
        }
        catch (Exception exception)
        {
            GD.PushError(exception.ToString());
            error = "Could not complete the physics bake. " + exception.Message;
        }
        return _operations.bake_finish(this, editor, job, error);
    }

    public Variant bake_group(ActorTimelineEditor editor, double start, double end) =>
        bake_group(editor, start, end, 60);
    public Variant bake_group(ActorTimelineEditor editor, double start, double end, int sample_rate) =>
        bake_group(editor, start, end, sample_rate, default);
    public Variant bake_group(ActorTimelineEditor editor, double start, double end, int sample_rate, Variant progress) =>
        bake_group(editor, start, end, sample_rate, progress, new Settings());
    public Variant bake_group(ActorTimelineEditor editor, double start, double end, int sample_rate, Variant progress, Settings options) =>
        GodotAsyncResult.StartVariant(BakeScene(editor, start, end, sample_rate, progress, options));

    private async Task<Variant> BakeScene(ActorTimelineEditor editor, double start, double end, int sampleRate, Variant progress, Settings options)
    {
        var job = _operations.group_bake_begin(this, editor, start, end, sampleRate, options);
        if (!job.ContainsKey("cache")) return job["error"];
        var tree = editor.GetTree();
        int count = job["count"].AsInt32();
        string error = job["error"].AsString();

        try
        {
            for (int index = 0; index < count && error.Length == 0; index++)
            {
                var result = _operations.group_bake_seek(this, editor, job, index);
                error = result["error"].AsString();
                if (error.Length > 0) break;

                if (!result["reused"].AsBool())
                {
                    while (pending && !bake_cancelled)
                    {
                        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                        if (!_operations.group_bake_valid(editor, job)) break;
                        editor._evaluate_runtimes();
                    }
                    error = _operations.group_bake_sample(this, editor, job, index);
                    if (error.Length > 0) break;
                }

                if (progress.VariantType == Variant.Type.Callable)
                    EngineVariantDispatch.InvokeCallable(progress, new GArray { index + 1, count, job["cache"].AsGodotObject().Get("bytes") });
                if (index % 8 == 0) await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
        }
        catch (Exception exception)
        {
            GD.PushError(exception.ToString());
            error = "Could not complete the group physics bake. " + exception.Message;
        }
        return _operations.group_bake_finish(this, editor, job, error);
    }
}

