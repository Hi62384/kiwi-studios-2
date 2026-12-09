using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class ModelWorkspaceOperations
{
    private readonly ModelDocumentOperations _documents = new();
    private readonly ModelPrimitives _primitives = new();
    private string _tubeInspectorId = "";
    private int _tubeInspectorPoint;
    private Control Number(Control workspace, Node parent, string label, double value, double minimum, double maximum, double step, Action<double> setter, Action? release = null)
    {
        var row = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; parent.AddChild(row); var caption = new Label { Text = label }; caption.AddThemeFontSizeOverride("font_size", 11); row.AddChild(caption);
        var number = new DragNumber(); number.MinValue = minimum; number.MaxValue = maximum; number.Step = step; number.Value = value; row.AddChild(number); var session = Session(workspace); bool began = false, closed = false; double lastValid = number.Value, dragStart = number.Value;
        var nativeSession=session as KiwiModelSession;
        var displayedDocument=nativeSession?.document;
        Godot.Collections.Dictionary? ownedGesture=null;
        bool Current() => !closed && GodotObject.IsInstanceValid(workspace) && workspace.IsInsideTree() &&
            Session(workspace) == session && (nativeSession==null||nativeSession.document==displayedDocument);
        bool OwnsGesture()=>began&&nativeSession!=null&&ownedGesture!=null&&
            ReferenceEquals(nativeSession._gesture,ownedGesture)&&ownedGesture.Count>0;
        bool CanBegin()
        {
            if (!Current()) return false;
            if(began)return OwnsGesture();
            // A queued asynchronous source operation has its own cancellation
            // callback, invoked by begin(). An ordinary active gesture does
            // not: borrowing it would commit or cancel another tool's work.
            if(session.Call("_pending_source_valid").AsBool())
            {
                session.Call("_invoke_pending_source_cancel");
                if(!Current())return false;
            }
            if (session.Get("_gesture").AsGodotDictionary().Count == 0) return true;
            Status(workspace, "Finish the current modeling gesture before changing this value.");
            return false;
        }
        void Finish(bool cancel)
        {
            bool owned = began;
            bool rollback = cancel || !Current();
            if (OwnsGesture() && GodotObject.IsInstanceValid(session))
            {
                if (rollback) session.Call("cancel");
                else session.Call("commit", "Change " + label);
            }
            began = false;ownedGesture=null;
            if (owned && rollback) lastValid = dragStart;
            if(!owned||rollback)number.SetValueNoSignal(lastValid);
            if (owned && GodotObject.IsInstanceValid(workspace) && Session(workspace)==session)
            { workspace.Set("_property_gesture", false); workspace.Set("_refresh_pending", true); }
        }
        number.Connect("interaction_started", Callable.From(() => {
            if(began||!CanBegin()){number.SetValueNoSignal(lastValid);return;}
            dragStart=lastValid;session.Call("begin");
            if(!Current()||nativeSession==null){number.SetValueNoSignal(lastValid);return;}
            ownedGesture=nativeSession._gesture;began=ownedGesture.Count>0;
            if(began)workspace.Set("_property_gesture",true);
        }));
        number.Connect("preview_changed", Callable.From<double>(next => { if (!Current() || !OwnsGesture()) { number.SetValueNoSignal(lastValid); return; } setter(next); lastValid=next; session.EmitSignal("changed"); }));
        number.Connect("drag_committed", Callable.From<double>(_ => Finish(false))); number.Connect("drag_cancelled", Callable.From(() => Finish(true)));
        number.ValueChanged += next => {
            if(!Current()){number.SetValueNoSignal(lastValid);return;}
            if(workspace.Get("_syncing").AsBool())return;
            if(!CanBegin()){number.SetValueNoSignal(lastValid);return;}
            if(number.Get("dragging").AsBool()||began)return;
            session.Call("begin");
            if(!Current()){number.SetValueNoSignal(lastValid);return;}
            try{setter(next);session.Call("commit","Change "+label);lastValid=next;}
            catch{session.Call("cancel");throw;}
        };
        number.TreeExiting += () => { if (began) Finish(true); closed = true; release?.Invoke(); }; return number;
    }
    public Control number(Control workspace, Node parent, string label, double value, double minimum, double maximum, double step, RefCounted setter)
    { return Number(workspace, parent, label, value, minimum, maximum, step, next => setter.Call("invoke", next), () => setter.Call("release")); }
    public void sync_transform_fields(Control workspace)
    {
        var item = Session(workspace).Call("primary").As<Resource>(); if (item == null) return; var affine = _documents.transform_values(item.Get("transform").AsTransform3D()); var fields = workspace.Get("_transform_fields").AsGodotDictionary();
        foreach (var (kind, key) in new[] { ("Position", "position"), ("Rotation", "rotation"), ("Scale", "scale") })
        {
            Vector3 value = affine[key].AsVector3(); for (int i = 0; i < 3; i++) if (fields.TryGetValue(kind + i, out var saved) && saved.As<SpinBox>() is SpinBox control && GodotObject.IsInstanceValid(control) && !control.Get("dragging").AsBool() && !control.GetLineEdit().HasFocus()) control.SetValueNoSignal(value[i]);
        }
    }
    public void transform_value(Control workspace, double value, string kind, int axis)
    {
        if(!double.IsFinite(value)||(uint)axis>=3)return;
        var session = Session(workspace); var lookup = ModelDocumentOperations.Lookup(session.Get("document").As<Resource>());
        var gesture=session.Get("_gesture").AsGodotDictionary();
        var before=gesture.TryGetValue("document",out var saved)?saved.As<Resource>():null;
        var changed=new System.Collections.Generic.Dictionary<Resource,Transform3D>();
        foreach (string id in session.Get("selected").AsGodotArray<string>())
        {
            if (!lookup.TryGetValue(id, out var item) || !ModelDocumentOperations.Accessible(lookup,item,true)) continue;
            if(item.Get("binding").As<Resource>() is { } binding&&binding.Get("rigid_bone_id").AsString().Length==0)
            {Status(workspace,"Move the armature or detach this soft-bound mesh before changing its rest transform.");continue;}
            if(item.Get("binding").As<Resource>()!=null&&before==null)
            {Status(workspace,"The attachment transform could not start safely.");continue;}
            Transform3D transform = item.Get("transform").AsTransform3D(); if (kind == "Position") transform.Origin[axis] = (float)value;
            else { var affine = _documents.transform_values(transform); Vector3 angles = affine["rotation"].AsVector3() * Mathf.Pi / 180, scale = affine["scale"].AsVector3(); if (kind == "Rotation") angles[axis] = Mathf.DegToRad((float)value); else scale[axis] = Mathf.Abs((float)value) > .0001f ? (float)value : .0001f; transform.Basis = Basis.FromEuler(angles) * Basis.FromScale(scale) * affine["model_basis_residual"].AsBasis(); }
            if(!transform.IsFinite()){Status(workspace,"The requested transform is invalid.");continue;}
            changed[item]=item.Get("transform").AsTransform3D();
            item.Set("transform", transform);
        }
        if(before!=null&&changed.Count>0)
        {
            string error=session.Call("complete_rigid_object_transforms",before).AsString();
            if(error.Length>0)
            {
                foreach(var pair in changed)pair.Key.Set("transform",pair.Value);
                Status(workspace,error);
            }
        }
    }
    public void parameter_value(Control workspace, double value, string id, string field, bool dimensions)
    {
        var session = Session(workspace); var document = session.Get("document").As<Resource>(); var item = document.Call("component", id).As<Resource>(); if (item == null || !ModelDocumentOperations.Accessible(ModelDocumentOperations.Lookup(document), item, true) || item.Get("skin_mesh").As<Mesh>() != null || item.Get("binding").As<Resource>() != null) return; var parameters = item.Get("parameters").AsGodotDictionary(); int axis = Array.IndexOf(new[] { "width", "height", "depth" }, field);
        if(item.Get("generator").AsString()=="Bolt"&&field=="segments")value=Math.Clamp(Math.Round(value/6)*6,6,126);
        if (dimensions && axis >= 0) { Vector3 size = parameters.TryGetValue("size", out var saved) ? saved.AsVector3() : Vector3.One; size[axis] = (float)value; parameters["size"] = size; if (item.Get("generator").AsString() == "Rounded box") parameters["radius"] = Math.Min(parameters.GetValueOrDefault("radius", .12).AsDouble(), .5 * Math.Min(size.X, Math.Min(size.Y, size.Z))); } else parameters[field] = value;
        if(item.Get("generator").AsString()=="Capsule"&&field is "radius" or "height")
        {
            // CapsuleMesh requires a height of at least two radii. Keep the
            // authored parameter in sync with the visible geometry so neither
            // the inspector nor a saved model advertises an impossible size.
            double radius=parameters.GetValueOrDefault("radius",.5).AsDouble();
            double height=parameters.GetValueOrDefault("height",1.0).AsDouble();
            parameters["height"]=Math.Max(height,2*radius);
        }
        item.Set("mesh", _primitives.create(item.Get("generator").AsString(), parameters)); if (session.Call("primary").As<Resource>() == item) session.Set("elements", Array.Empty<int>());
    }

    private void TubePathFields(Control workspace, Node parent, string id, Vector3[] path)
    {
        if (path.Length < 2)
            return;

        var points = new OptionButton();
        Label(parent, "Tube path");
        for (int index = 0; index < path.Length; index++)
            points.AddItem($"Point {index + 1}");
        if (_tubeInspectorId != id)
        {
            _tubeInspectorId = id;
            _tubeInspectorPoint = 0;
        }
        points.Select(Math.Clamp(_tubeInspectorPoint, 0, path.Length - 1));
        parent.AddChild(points);
        var row = new HBoxContainer();
        parent.AddChild(row);
        var numberFields = new SpinBox[3];
        for (int axis = 0; axis < 3; axis++)
        {
            int component = axis;
            Control field = Number(workspace, row, "XYZ"[axis].ToString(), path[points.Selected][axis], -10000, 10000, .01, value =>
            {
                var session = Session(workspace) as KiwiModelSession;
                var item = session?.document.component(id);
                if (item == null || !ModelDocumentOperations.Accessible(ModelDocumentOperations.Lookup(session!.document), item, true) || item.generator != "Tube")
                    return;
                var edited = item.parameters["path"].AsVector3Array();
                int point = points.Selected;
                if (point < 0 || point >= edited.Length)
                    return;
                edited[point][component] = (float)value;
                item.parameters["path"] = edited;
                item.mesh = (KiwiModelMesh)_primitives.create("Tube", item.parameters);
                session!.elements = Array.Empty<int>();
            });
            numberFields[axis] = (DragNumber)field;
        }
        var pathActions = new HBoxContainer();
        parent.AddChild(pathActions);
        var addPoint = new Button { Text = "＋ Add point", TooltipText = "Insert a control point after the selected point" };
        var removePoint = new Button { Text = "− Remove point", Disabled = path.Length <= 2, TooltipText = "Remove the selected point; tubes need at least two" };
        pathActions.AddChild(addPoint); pathActions.AddChild(removePoint);
        void CommitPath(string label, Func<Vector3[], Vector3[]> edit)
        {
            var session = Session(workspace) as KiwiModelSession;
            var item = session?.document.component(id);
            if (session == null || item == null || !ModelDocumentOperations.Accessible(ModelDocumentOperations.Lookup(session.document), item, true) || item.generator != "Tube") return;
            Action(session, label, () =>
            {
                var current = session.document.component(id);
                if (current == null || !ModelDocumentOperations.Accessible(ModelDocumentOperations.Lookup(session.document), current, true) || current.generator != "Tube") return;
                Vector3[] after = edit(current.parameters["path"].AsVector3Array());
                if (after.Length < 2 || after.Length > 128) return;
                current.parameters["path"] = after;
                current.mesh = (KiwiModelMesh)_primitives.create("Tube", current.parameters);
                if (session.primary() == current) session.elements = Array.Empty<int>();
            });
        }
        addPoint.Pressed += () => CommitPath("Add tube path point", current =>
        {
            int selected = Math.Clamp(points.Selected, 0, current.Length - 1);
            int insert = selected + 1;
            Vector3 position = insert < current.Length
                ? current[selected].Lerp(current[insert], .5f)
                : current.Length > 1 ? current[^1] + (current[^1] - current[^2]) : current[^1] + Vector3.Up * .25f;
            var next = current.ToList(); next.Insert(insert, position); return next.ToArray();
        });
        removePoint.Pressed += () => CommitPath("Remove tube path point", current =>
        {
            if (current.Length <= 2) return current;
            var next = current.ToList(); next.RemoveAt(Math.Clamp(points.Selected, 0, current.Length - 1)); return next.ToArray();
        });
        points.ItemSelected += index =>
        {
            _tubeInspectorPoint = (int)index;
            var item = (Session(workspace) as KiwiModelSession)?.document.component(id);
            Vector3[] positions = item?.parameters["path"].AsVector3Array() ?? path;
            for (int axis = 0; axis < 3; axis++)
                numberFields[axis].SetValueNoSignal(positions[(int)index][axis]);
        };
    }
}
