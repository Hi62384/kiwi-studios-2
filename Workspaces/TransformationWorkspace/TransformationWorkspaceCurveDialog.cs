using Godot;

public partial class TransformationWorkspaceOperations
{
    private const string TransitionTemplate = "transition_template";
    private const string TransitionParameter = "transition_parameter";

    public void curve_dialog(Control owner)
    {
        finish_pending(owner);
        if(Session(owner).Get("pending").AsGodotDictionary().Count>0)
        {
            Status(owner,"Finish the current edit before editing the curve.");
            return;
        }
        using var selected = selected_key(owner);
        if (selected.Count == 0 || selected["component"].AsGodotObject().Get("locked").AsBool()) return;
        var key = selected["key"].As<Resource>();
        var sourceSession = Session(owner);
        bool CurrentSession() => GodotObject.IsInstanceValid(sourceSession) && Session(owner) == sourceSession;
        var popup = new PopupPanel();
        style_popup(popup);
        owner.AddChild(popup);
        var column = Attach(popup, new VBoxContainer { CustomMinimumSize = new Vector2(430, 280) });
        var graph = new ActorValueCurve { CustomMinimumSize = new Vector2(430, 230) };
        var curve = key.Get("curve").As<Curve>();
        string mode = key.Get("mode").AsString();
        bool stepMode=mode=="Step";
        graph.Set("editable",!stepMode);
        graph.Set("stepped",stepMode);
        graph.Set("curve", curve != null ? (Curve)curve.Duplicate() : ActorValueCurve.preset(
            mode == "Smooth morph" ? "Smoothstep" : "Linear"));
        column.AddChild(graph);
        if(stepMode)Caption(column,"Step holds the current state until the next key. Choose another transition mode to edit easing.");
        bool curveChanged = false;
        bool curveTransaction = false;
        bool blockedCurveEdit = false;
        string transactionId = "";
        Curve? beforeEdit = null;
        bool OwnsTransaction()
        {
            if(!curveTransaction||!GodotObject.IsInstanceValid(sourceSession)||transactionId.Length==0)return false;
            var pending=sourceSession.Get("pending").AsGodotDictionary();
            return pending.TryGetValue("curve_transaction_id",out var id)&&id.AsString()==transactionId;
        }
        graph.Connect("edit_started", Callable.From(() =>
        {
            if (!CurrentSession()) return;
            beforeEdit = (Curve)graph.Get("curve").As<Curve>().Duplicate();
            if(sourceSession.Get("pending").AsGodotDictionary().Count>0)
            {
                blockedCurveEdit = true;
                Status(owner,"Finish the current edit before editing the curve.");
                return;
            }
            blockedCurveEdit = false;
            curveChanged = false;
            sourceSession.Call("begin");
            curveTransaction = true;
            transactionId = System.Guid.NewGuid().ToString("N");
            sourceSession.Get("pending").AsGodotDictionary()["curve_transaction_id"] = transactionId;
        }));
        graph.Connect("preview_changed", Callable.From<Curve>(value =>
        {
            if (!OwnsTransaction() || !CurrentSession()) return;
            curveChanged = true;
            ApplySelectedKeys(owner, (_, frame) =>
            {
                var custom = (Curve)value.Duplicate();
                custom.RemoveMeta(TransitionTemplate);
                custom.RemoveMeta(TransitionParameter);
                frame.Set("curve", custom);
                frame.Set("curve_template", "");
                frame.Set("curve_parameter", 0.0);
            });
            owner.Set("_render_pending", true);
        }));
        graph.Connect("edit_cancelled", Callable.From(() =>
        {
            if (OwnsTransaction()) sourceSession.Call("cancel");
            curveTransaction = false;
            transactionId = "";
            blockedCurveEdit = false;
        }));

        var presets = Attach(column, new HBoxContainer());
        var picker = new OptionButton();
        picker.Disabled=stepMode;
        string[] names = ["Linear", "Ease", "Smoothstep", "Sin wave", "Step"];
        foreach (string name in names) picker.AddItem(name);
        picker.Select(-1);
        presets.AddChild(picker);
        var parameter = new SpinBox { Visible = false, Editable = !stepMode, CustomMinimumSize = new Vector2(140, 0) };
        presets.AddChild(parameter);
        string template = "";
        void Apply()
        {
            if (template.Length == 0 || !CurrentSession()) return;
            using var engine = new ValueCurveOperations();
            var next = engine.template(template, parameter.Value);
            next.SetMeta(TransitionTemplate, template);
            next.SetMeta(TransitionParameter, parameter.Value);
            if(!ChangeKeys(owner, "Apply " + template + " timing", (_, frame) =>
            {
                frame.Set("curve", next.Duplicate());
                frame.Set("curve_template", template);
                frame.Set("curve_parameter", parameter.Value);
            }))return;
            graph.Set("curve", next);
            graph.QueueRedraw();
        }
        void Configure(string choice, double amount)
        {
            template = "";
            parameter.Visible = choice != "Linear";
            parameter.Prefix = choice switch { "Step" => "Steps ", "Sin wave" => "Frequency ", _ => "Adjustment " };
            parameter.MinValue = choice switch { "Ease" => -10, "Step" => 1, "Sin wave" => .1, _ => 0 };
            parameter.MaxValue = choice switch { "Ease" => 10, "Step" => 64, "Sin wave" => 16, _ => 1 };
            parameter.Step = choice == "Step" ? 1 : .01;
            parameter.SetValueNoSignal(amount);
            template = choice;
        }
        picker.ItemSelected += index =>
        {
            string choice = names[(int)index];
            Configure(choice, choice == "Step" ? 4 : choice == "Linear" ? 0 : 1);
            Apply();
        };
        parameter.ValueChanged += _ => Apply();
        string savedTemplate = key.Get("curve_template").AsString();
        double savedParameter = key.Get("curve_parameter").AsDouble();
        if (savedTemplate.Length == 0 && curve != null && curve.HasMeta(TransitionTemplate))
        {
            savedTemplate = curve.GetMeta(TransitionTemplate).AsString();
            savedParameter = curve.HasMeta(TransitionParameter)
                ? curve.GetMeta(TransitionParameter).AsDouble()
                : 0;
        }
        if (savedTemplate.Length > 0)
        {
            int index = System.Array.IndexOf(names, savedTemplate);
            if (index >= 0)
            {
                picker.Select(index);
                Configure(savedTemplate, savedParameter);
            }
        }
        graph.Connect("edit_committed", Callable.From(() =>
        {
            if(blockedCurveEdit)
            {
                blockedCurveEdit=false;
                if(beforeEdit!=null){graph.Set("curve",beforeEdit);graph.QueueRedraw();}
                return;
            }
            if (!OwnsTransaction())
            {
                curveTransaction=false;transactionId="";
                if(beforeEdit!=null){graph.Set("curve",beforeEdit);graph.QueueRedraw();}
                return;
            }
            curveTransaction = false;
            transactionId = "";
            if (!CurrentSession())
            {
                if (GodotObject.IsInstanceValid(sourceSession)) sourceSession.Call("cancel");
                return;
            }
            if (!curveChanged)
            {
                sourceSession.Call("cancel");
                return;
            }
            var errors = Document(owner).Call("validate").AsStringArray();
            if (errors.Length > 0)
            {
                sourceSession.Call("cancel");
                graph.Set("curve", beforeEdit);
                graph.QueueRedraw();
                Status(owner, errors[0]);
                return;
            }
            sourceSession.Call("commit", "Edit transition curve");
            template = "";
            picker.Select(-1);
            parameter.Hide();
        }));

        var actions = Attach(column, new HBoxContainer());
        Action(actions, "Reset tangents", () => graph.Call("reset_tangents")).Disabled=stepMode;
        Action(actions, "Done", () => popup.Hide());
        popup.PopupHide += () => { graph.Call("cancel_edit"); popup.QueueFree(); };
        popup.PopupCentered();
    }
}
