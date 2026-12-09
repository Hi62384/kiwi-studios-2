using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class RigBindingWorker : Node
{
    [Signal] public delegate void updatedEventHandler();
    [Signal] public delegate void finishedEventHandler();
    public RigWeightJob? job { get; private set; }
    public Godot.GodotThread? worker { get; private set; }
    private Godot.GodotThread? _retiringWorker;
    private Control? _workspace;
    private RigEditor? _activeEditor;
    private int _generation;
    private readonly RigBindingImport _importer = new();
    public void configure(Control workspace) => _workspace = workspace;
    public override void _ExitTree() => cancel_job();
    private bool Live() => GodotObject.IsInstanceValid(this) && IsInsideTree() && GodotObject.IsInstanceValid(_workspace);
    private void Refresh() { if (Live()) EmitSignal(SignalName.updated); }
    private RigEditor? CurrentEditor()
    {
        if (_workspace == null || !GodotObject.IsInstanceValid(_workspace)) return null;
        var canvas = _workspace.Get("canvas").As<Control>(); if (!GodotObject.IsInstanceValid(canvas)) return null;
        var tool = canvas.Get("rig_tool").AsGodotObject() as RefCounted;
        if(!GodotObject.IsInstanceValid(tool))return null;
        var proxy = tool!.Get("editor").AsGodotObject() as RefCounted;
        if(!GodotObject.IsInstanceValid(proxy))return null;
        var editor=proxy!.Get("_native").AsGodotObject() as RigEditor;
        return GodotObject.IsInstanceValid(editor)?editor:null;
    }
    public bool start_binding(RigEditor editor, string style)
    {
        if (worker != null || _retiringWorker != null || !Live() || _workspace == null || !GodotObject.IsInstanceValid(editor)) return false;
        if(!RigUiToolbar.BindingMethods.Contains(style))
        {editor.message="Unknown binding method.";Refresh();return false;}
        string automaticNote=style=="Automatic"?"Automatic uses rigid links for mechanical templates, Heat diffusion for elongated meshes aligned to a deforming chain, and Smooth for other triangle meshes. Line, point, and mixed-surface components use rigid attachment.":"";
        if (style == "Rigid")
        {
            string result=editor.bind(style,editor.selected_bone);
            if(result.Length>0)editor.message=result;
            else if(automaticNote.Length>0)editor.message=automaticNote+" "+editor.message;
            Refresh();return false;
        }
        var session = _workspace.Get("session").AsGodotObject() as RefCounted;
        if(!GodotObject.IsInstanceValid(session)){editor.message="The model session is unavailable.";Refresh();return false;}
        var document = session!.Get("document").AsGodotObject() as Resource;
        if(!GodotObject.IsInstanceValid(document)){editor.message="The model document is unavailable.";Refresh();return false;}
        var armature = editor.rig();
        var targets = editor.meshes();
        KiwiRigBinding? donor = null;
        if (style == "Transfer")
        {
            var source = session.Call("primary").As<KiwiModelComponent>();
            targets = editor.selected_meshes();
            if (source == null || source.binding is not KiwiRigBinding { rigid_bone_id.Length: 0 } binding || targets.Count < 2 ||
                !targets.Remove(source) || (armature = document.Call("component", source.skeleton_id).As<Resource>()) == null)
            {
                editor.message = "Select the target meshes first, then the soft-bound mesh to copy weights from.";
                Refresh();
                return false;
            }
            donor = binding.copy_binding();
            editor.rig_id = source.skeleton_id;
        }
        if (armature == null || armature.Get("bones").AsGodotArray().Count == 0) { editor.message = "Create bones first."; Refresh(); return false; }
        if (targets.Count == 0) { editor.message = "Select meshes to bind."; Refresh(); return false; }
        long revision = session.Get("revision").AsInt64(), signature = session.Call("_signature", document).AsInt64(); string rigId = armature.Get("id").AsString();
        var prepared = _importer.PrepareTasks(document, armature,
            new Godot.Collections.Array(targets.Select(value => Variant.From(value))), donor != null,style,editor.selected_bone);
        if (prepared["message"].AsString().Length > 0) { editor.message = prepared["message"].AsString(); Refresh(); return false; }
        var precomputed=prepared["bindings"].AsGodotDictionary();
        var tasks=prepared["tasks"].AsGodotArray<Settings>();
        if(tasks.Count==0)
        {
            string result=editor.install_bindings(rigId,precomputed);
            if(result.Length>0)editor.message=result;
            else if(automaticNote.Length>0)editor.message=automaticNote+" "+editor.message;
            Refresh();return false;
        }
        job = new RigWeightJob { method = style, TransferSource = donor, tasks = tasks }; worker = new Godot.GodotThread();
        var ownedJob = job;
        Error error = worker.Start(Callable.From(ownedJob.run));
        if (error != Error.Ok) { editor.message = "Could not start weight calculation (" + (int)error + ")."; worker.Dispose(); worker = null; job = null; Refresh(); return false; }
        _activeEditor = editor; editor.busy = true; editor.message = (automaticNote.Length>0?automaticNote+" ":"")+"Calculating weights… Cancel is available."; int generation = ++_generation; Refresh();
        _ = Complete(job, worker, editor, session, revision, signature, rigId, generation, GetTree(),precomputed,automaticNote); return true;
    }
    internal static void DiscardComputed(Variant returned)
    {
        if(returned.VariantType!=Variant.Type.Dictionary)return;
        using var bindings=returned.AsGodotDictionary();
        foreach(var entry in bindings)
            if(entry.Value.VariantType==Variant.Type.Object && entry.Value.AsGodotObject() is KiwiRigBinding binding && GodotObject.IsInstanceValid(binding))
                binding.Dispose();
        bindings.Clear();
    }
    private async Task Complete(RigWeightJob task, Godot.GodotThread started, RigEditor ownedEditor, RefCounted ownedSession, long revision, long signature, string rigId, int generation, SceneTree tree,Settings precomputed,string automaticNote)
    {
        bool joined=false;
        try
        {
            // Let callers subscribe even for tiny jobs. Join only after the thread exits,
            // since the renderer can require a main-thread frame while the worker unwinds.
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            while (started.IsAlive()) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            var returned = started.WaitToFinish();
            joined=true;
            if (ReferenceEquals(_retiringWorker,started)) _retiringWorker = null;
            started.Dispose();
            if (generation != _generation || !Live()) { DiscardComputed(returned); return; }
            worker = null;if(GodotObject.IsInstanceValid(ownedEditor))ownedEditor.busy = false;
            var bindings = returned.VariantType == Variant.Type.Dictionary ? returned.AsGodotDictionary() : new Settings();
            var current = CurrentEditor() ?? (GodotObject.IsInstanceValid(ownedEditor)?ownedEditor:null);
            if(current==null){DiscardComputed(returned);job=null;_activeEditor=null;Refresh();EmitSignal(SignalName.finished);return;}
            current.busy=false;bool discard=true;
            if (task.is_cancelled()) current.message = "Weight calculation canceled. Nothing changed.";
            else if (task.Failure.Length > 0) current.message = task.Failure;
            else if(returned.VariantType!=Variant.Type.Dictionary)current.message="Weight calculation returned no usable result. Nothing changed.";
            else if (!GodotObject.IsInstanceValid(ownedSession)||_workspace!.Get("session").AsGodotObject() is not RefCounted currentSession||
                !GodotObject.IsInstanceValid(currentSession)||currentSession.GetInstanceId() != ownedSession.GetInstanceId()
                || ownedSession.Get("revision").AsInt64() != revision || ownedSession.Get("_gesture").AsGodotDictionary().Count > 0
                || ownedSession.Call("_signature", ownedSession.Get("document")).AsInt64() != signature) current.message = "Model changed during calculation; stale weights discarded.";
            else
            {
                // Installation may retain the result even if it reports an
                // error, so only discard before entering this branch.
                discard=false;
                foreach(var binding in precomputed)bindings[binding.Key]=binding.Value;
                string result = current.install_bindings(rigId, bindings);
                if (result.Length > 0) current.message = result;
                else if(automaticNote.Length>0)current.message=automaticNote+" "+current.message;
                else if (task.TransferSource != null) current.message = $"Transferred weights to {bindings.Count} mesh(es).";
            }
            if(discard)DiscardComputed(returned);
            if (generation != _generation || !Live()) return;
            job = null; _activeEditor = null; Refresh(); EmitSignal(SignalName.finished);
        }
        catch (Exception error)
        {
            task.cancel(); if (!joined&&started.IsStarted()) started.WaitToFinish(); if(!joined)started.Dispose();
            if(ReferenceEquals(_retiringWorker,started))_retiringWorker=null;
            if (generation != _generation) return;
            worker = null; job = null;if(GodotObject.IsInstanceValid(ownedEditor))ownedEditor.busy = false; _activeEditor = null;
            if (Live()) { var current=CurrentEditor() ?? (GodotObject.IsInstanceValid(ownedEditor)?ownedEditor:null);if(current!=null){current.busy=false;current.message = "Weight calculation failed: " + error.Message;} Refresh(); EmitSignal(SignalName.finished); }
            GD.PushError(error.ToString());
        }
    }
    public void cancel_job()
    {
        bool pending = worker != null; ++_generation; job?.cancel();
        if (worker != null) _retiringWorker = worker;
        worker = null; job = null;
        if (GodotObject.IsInstanceValid(_activeEditor)){_activeEditor!.busy = false;if(pending)_activeEditor.message="Weight calculation canceled. Nothing changed.";} _activeEditor = null;
        if(Live()&&CurrentEditor() is { } current){current.busy=false;if(pending)current.message="Weight calculation canceled. Nothing changed.";}
        if(pending)Refresh();
        if (pending && GodotObject.IsInstanceValid(this) && IsInsideTree()) EmitSignal(SignalName.finished);
    }
}
