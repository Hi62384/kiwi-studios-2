using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

public partial class ModelWorkspaceBooleanJob : Node
{
    [Signal] public delegate void completedEventHandler();
    private Control? _workspace;
    private KiwiModelSession? _ownedSession;
    private KiwiModelDocument? _ownedDocument;
    private string[] _ownedSelection=Array.Empty<string>();
    private string _ownedMode="";
    private long _ownedRevision, _ownedHistoryRevision;
    private bool _running;
    internal bool Running => _running;
    private Control.MouseFilterEnum? _savedMouseFilter;
    private readonly ModelModifiers _modifiers = new();
    private readonly ModelMeshOperations _meshes = new();
    private bool Live() => GodotObject.IsInstanceValid(this) && IsInsideTree() && !IsQueuedForDeletion() && GodotObject.IsInstanceValid(_workspace) && _workspace!.IsInsideTree() && !_workspace.IsQueuedForDeletion();
    public void start(Control workspace, string command)
    {
        if(_running)return;
        _workspace=workspace;_ownedSession=workspace.Get("session").As<KiwiModelSession>();
        if(_ownedSession!=null)
        {
            _ownedDocument=_ownedSession.document;_ownedRevision=_ownedSession.revision;
            _ownedHistoryRevision=_ownedSession.history_revision;_ownedMode=_ownedSession.mode;
            _ownedSelection=_ownedSession.selected.ToArray();
        }
        _running=true;_ = Run(command,GetTree());
    }
    private bool OwnsEdit(KiwiModelSession session)
        => Live() && _workspace!.Get("session").As<KiwiModelSession>()==session &&
           session.document==_ownedDocument && session.revision==_ownedRevision &&
           session.history_revision==_ownedHistoryRevision && session.mode==_ownedMode &&
           session.selected.SequenceEqual(_ownedSelection) && session._gesture.Count==0 &&
           !session._pending_source_valid();
    private void Status(string text) { if (Live()) _workspace!.Get("status").As<Label>().Text = text; }
    private void Finish() { if (!_running) return; _running = false; EmitSignal(SignalName.completed); if (Live()) QueueFree(); }
    private void RestoreMouseFilter()
    {
        if (_savedMouseFilter is { } filter && GodotObject.IsInstanceValid(_workspace)) _workspace!.MouseFilter = filter;
        _savedMouseFilter = null;
    }
    public override void _ExitTree() { if (_running) { _running = false; EmitSignal(SignalName.completed); } RestoreMouseFilter(); _workspace = null; _ownedSession = null; _ownedDocument=null;_ownedSelection=Array.Empty<string>(); }
    private async Task Run(string command, SceneTree tree)
    {
        try
        {
            await ToSignal(tree,SceneTree.SignalName.ProcessFrame);
            if(_ownedSession is not { } session||!OwnsEdit(session))
            {Status("Boolean canceled because the selection or another edit changed.");return;}
            var workspace=_workspace!;var selected=session.selected;
            if(selected.Count!=2||session.mode!="Object"){Status("In Object mode, select the target, then the cutter.");return;}
            var document=session.document;var lookup=ModelDocumentOperations.Lookup(document);
            if (!lookup.TryGetValue(selected[0], out var a) || session.Call("primary").As<Resource>() is not Resource b ||
                a == b || a.Get("mesh").As<Resource>() == null || b.Get("mesh").As<Resource>() == null ||
                !ModelDocumentOperations.Accessible(lookup, a, true) || !ModelDocumentOperations.Accessible(lookup, b, true))
            { Status("Choose two visible, unlocked mesh components."); return; }
            if(ModelDocumentOperations.Descendant(lookup,a.Get("id").AsString(),b.Get("id").AsString()))
            {Status("The cutter is an ancestor of the target. Unparent the target before baking, so hiding the cutter does not hide the result.");return;}
            // Baking replaces the target topology and evaluates the cutter's
            // undeformed mesh. Neither operation transfers skin weights or a
            // posed skeleton, so accepting a bound component here would leave
            // its binding pointing at obsolete geometry (or cut the wrong
            // shape). Keep both sources intact until that transfer is supported.
            if (a.Get("binding").As<Resource>() != null || a.Get("skin_mesh").As<Mesh>() != null ||
                b.Get("binding").As<Resource>() != null || b.Get("skin_mesh").As<Mesh>() != null)
            { Status("Boolean baking requires unbound meshes. Detach or duplicate the skinned components first."); return; }
            if (a.Get("geometry_source").AsGodotObject() is ArrayMesh imported && imported.GetBlendShapeCount() > 0)
            { Status("This Boolean cannot preserve the target's imported blend shapes."); return; }
            var targetWorld=ModelDocumentOperations.WorldTransform(lookup,a);
            var cutterWorld=ModelDocumentOperations.WorldTransform(lookup,b);
            if (!RigBindingGeometry.ValidTransform(targetWorld) || !RigBindingGeometry.ValidTransform(cutterWorld))
            { Status("Both Boolean components need invertible transforms."); return; }
            var relativeCutter = targetWorld.AffineInverse() * cutterWorld;
            if (!RigBindingGeometry.ValidTransform(relativeCutter))
            { Status("The cutter transform is invalid relative to the target."); return; }
            using var first = _modifiers.EvaluateInDocument(a, lookup);
            using var second = _modifiers.EvaluateInDocument(b, lookup);
            if (first.HasMeta("boolean_error") || second.HasMeta("boolean_error"))
            {
                Status("Resolve the existing Boolean modifiers before baking these meshes.");
                return;
            }
            if (first.Get("faces").AsGodotArray().Count + second.Get("faces").AsGodotArray().Count > 2500) { Status("Boolean limited to 2,500 evaluated input faces for responsive editing."); return; }
            string inputError=ModelBooleanOperation.InputError(first,second,relativeCutter,_meshes);
            if(inputError.Length>0){Status(inputError);return;}
            // Do not hold a second full document snapshot while CSG runs. A
            // history transaction is created only after the result is ready,
            // and only if the document still belongs to this exact request.
            long signature=session._signature(document);
            string aId=a.Get("id").AsString(),bId=b.Get("id").AsString();
            Status("Evaluating Boolean…");_savedMouseFilter=workspace.MouseFilter;workspace.MouseFilter=Control.MouseFilterEnum.Stop;
            int mode = (int)(command == "Boolean difference" ? CsgShape3D.OperationEnum.Subtraction : command == "Boolean union" ? CsgShape3D.OperationEnum.Union : CsgShape3D.OperationEnum.Intersection); var operation = new ModelBooleanOperation(); AddChild(operation);
            if (!operation.start(first, second, relativeCutter, mode, ModelModifiers.Materials(a, first), ModelModifiers.Materials(b, second))) { Status("Boolean failed or produced an empty result; sources kept."); return; }
            await ToSignal(operation,ModelBooleanOperation.SignalName.completed);
            if(!Live()||!workspace.IsVisibleInTree())return;
            if(!OwnsEdit(session)||session._signature(document)!=signature)
            {Status("Boolean canceled because the model or selection changed while evaluating; sources kept.");return;}
            var mesh=operation.result;
            if(mesh==null||_meshes.validate(mesh,true).Length>0)
            {Status("Boolean failed or produced an empty result; sources kept.");return;}
            session.begin();
            try
            {
                var current = ModelDocumentOperations.Lookup(session.Get("document").As<Resource>()); var target = current[aId]; target.Set("mesh", mesh); var materials = target.Get("surface_materials").AsGodotArray<Material>(); materials.Clear(); foreach (Variant material in mesh.GetMeta("boolean_materials", new Godot.Collections.Array()).AsGodotArray()) materials.Add(material.As<Material>()); mesh.RemoveMeta("boolean_materials"); target.Set("generator", ""); target.Get("modifiers").AsGodotArray().Clear();
                // The bake is now the authoritative editable geometry. Do
                // not allow a stale imported render source or live fit to
                // replace/deform it again on the next preview refresh.
                target.Set("geometry_source",default(Variant));target.Set("geometry_source_hash",-1L);
                if(target is KiwiModelComponent nativeTarget)nativeTarget.parameters.Remove(ModelRetopologyFit.Enabled);
                current[bId].Set("visible", false); selected = session.Get("selected").AsGodotArray<string>(); selected.Clear(); selected.Add(aId); session.Set("elements", Array.Empty<int>()); session.Call("commit", command);
            }
            catch { session.Call("cancel"); throw; }
            Status("Boolean baked to editable geometry. Cutter kept hidden.");
        }
        catch (Exception error) { if (Live()) { Status("Boolean failed; sources kept."); GD.PushError(error.ToString()); } }
        finally { RestoreMouseFilter(); _ownedSession=null;_ownedDocument=null;_ownedSelection=Array.Empty<string>();if(GodotObject.IsInstanceValid(this))Finish(); }
    }
}
