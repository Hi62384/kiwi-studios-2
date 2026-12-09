using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

public partial class TransformationInteractionTest : Node
{
    private int _checks;
    private int _failures;
    private KiwiTransformationWorkspace _workspace = null!;
    private KiwiTransformationCanvas Canvas => _workspace.canvas;
    private KiwiTransformationSession Session => _workspace.session;
    private KiwiTransformationState State => Session.active_state()!;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Settle()
    {
        for (int frame = 0; frame < 6; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private void Click(Control control, Vector2 point, bool pressed)
    {
        var position = control.GetGlobalTransformWithCanvas() * point;
        using var input = new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left, Pressed = pressed, Position = position, GlobalPosition = position
        };
        GetTree().Root.PushInput(input, true);
    }

    private void Drag(Control control, Vector2 from, Vector2 to)
    {
        Click(control, from, true);
        var end = control.GetGlobalTransformWithCanvas() * to;
        using var motion = new InputEventMouseMotion { ButtonMask = MouseButtonMask.Left, Position = end, GlobalPosition = end };
        GetTree().Root.PushInput(motion, true);
        Click(control, to, false);
    }

    private Vector2 Point(float x, float y) => Canvas.origin() + new Vector2(x, y) * (float)Canvas.zoom;

    private async Task Tool(string name)
    {
        var result = _workspace.set_tool(name);
        if (result.VariantType == Variant.Type.Signal)
        {
            var signal = result.AsSignal();
            await ToSignal(signal.Owner, signal.Name);
        }
        await Settle();
    }

    private async void Run()
    {
        try
        {
            GetTree().Root.Size = new Vector2I(1440, 960);
            GetTree().Root.GuiEmbedSubwindows = true;
            _workspace = new KiwiTransformationWorkspace();
            AddChild(_workspace);
            await Settle();
            var emptyWorkspace = new KiwiTransformationWorkspace();
            emptyWorkspace.session.document.components.Clear();
            AddChild(emptyWorkspace);
            await Settle();
            Check(emptyWorkspace.session.selected.Count==0, "An empty transformation document opens without selecting a missing component");
            var addComponent=emptyWorkspace._component_panel.FindChildren("*",owned:false).OfType<Button>()
                .Single(button=>button.Text=="＋");
            addComponent.EmitSignal(Button.SignalName.Pressed);
            Check(emptyWorkspace.session.document.components.Count==1 && emptyWorkspace.session.selected.Count==1,
                "An empty transformation document can create and select a new component");
            emptyWorkspace.session.undo();
            Check(emptyWorkspace.session.document.components.Count==0,
                "Creating a component in an empty document can be undone");
            emptyWorkspace.QueueFree();
            _workspace.open_source(KiwiTransformationImage2D.blank(new Vector2I(320, 240)));
            Canvas.fit();
            await DroppedImageComponents();
            await CanvasPendingIsolation();
            await BrushCorrectionControls();
            await ShapesAndPivots();
            await PerspectiveShapeDrawing();
            ParentedPerspectivePivot();
            await PixelSelection();
            await StatePaintIsolation();
            await MultiComponentPaintIsolation();
            await OnionSkinLivePaint();
            await ExtractLivePaint();
            await CanvasComponentSelection();
            await TimelineEdits();
            await MultiComponentKeySelection();
            await RevealPathDragCancel();
            await CurveSessionIsolation();
            await MatchPendingIsolation();
            await MorphOptionsSessionIsolation();
            await TransferSessionIsolation();
            await MenuSessionIsolation();
            await MissingArtworkInspector();
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            _workspace?.QueueFree();
            await Settle();
            GD.Print($"TRANSFORMATION_INTERACTION checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private void ParentedPerspectivePivot()
    {
        using var document = new KiwiImageDocument();
        using var parent = new KiwiImageLayer { id = "parent", position = new Vector2(70, 40), rotation = .7 };
        parent.set_linear_basis(new Transform2D(new Vector2(2, 0), new Vector2(0, .5f), Vector2.Zero));
        using var child = new KiwiImageLayer { id = "child", parent_id = parent.id, position = new Vector2(20, 30), dimensions = new Vector2(100, 60) };
        child.properties["yaw_up_down"] = 25.0;
        child.properties["yaw_left_right"] = 35.0;
        document.layers.Add(parent);
        document.layers.Add(child);
        var canvas = new KiwiTransformationCanvas { document = document, _drag = "rotate", snapping = false, pivot_uv = new Vector2(.2f, .7f) };
        AddChild(canvas);
        try
        {
        var projectedPivot = child.project_point(child.dimensions * canvas.pivot_uv);
        var world = document.world_transform(child);
        var parentWorld = document.world_transform(parent);
        var center = world * projectedPivot;
        canvas._start = center + parentWorld.BasisXform(new Vector2(60, 0));
        canvas._originals.Add(new Godot.Collections.Dictionary { ["layer"] = child, ["dimensions"] = child.dimensions, ["world"] = world, ["rotation"] = child.rotation });
        canvas._transform(center + parentWorld.BasisXform(new Vector2(0, 60)), false, false);
        Check((document.world_transform(child) * projectedPivot).DistanceTo(center) < .001f &&
            Math.Abs(child.rotation - Math.PI / 2) < .0001,
            "A perspective layer rotates around its pivot under a non-uniformly scaled parent");
        }
        finally {canvas.Free();}
    }

    private async Task DroppedImageComponents()
    {
        string prefix = "user://transformation_drop_" + Guid.NewGuid().ToString("N");
        string first = prefix + "_first.png";
        string second = prefix + "_second.png";
        using (var image = Image.CreateEmpty(24, 16, false, Image.Format.Rgba8))
        {
            image.Fill(Colors.Red);
            image.SavePng(first);
            image.Fill(Colors.Blue);
            image.SavePng(second);
        }
        try
        {
            var original = Session.document.components[0];
            var originalTexture = original.states[0].artwork!.texture;
            Canvas.EmitSignal("files_dropped", new[] { first, second }, new Vector2(100, 80));
            await Settle();
            Check(Session.document.components.Count == 3 && Session.selected.Count == 2,
                "Dropping multiple images creates and selects separate components");
            if (Session.document.components.Count == 3)
            {
                var a = Session.document.components[1].states[0].artwork!;
                var b = Session.document.components[2].states[0].artwork!;
                Check(a.position == new Vector2(88, 72) && b.position == new Vector2(108, 92),
                    "Dropped images are centered at the drop position and offset from each other");
                Check(original.states[0].artwork!.texture == originalTexture,
                    "Dropping images preserves the selected state's artwork");
            }
            Session.undo();
            Check(Session.document.components.Count == 1, "One undo removes the entire image drop");
            Session.redo();
            Check(Session.document.components.Count == 3, "Redo restores every dropped image component");
            Session.undo();
            await Settle();
        }
        finally
        {
            DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(first));
            DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(second));
        }
    }

    private async Task CurveSessionIsolation()
    {
        _workspace.open_source(KiwiTransformationExamples.create("Blinking eye"));
        await Settle();
        var original=Session;
        var component=original.document.components[0];
        var key=component.keys[0];
        original.selected.Clear();original.selected.Add(component.id);
        original.selected_keys.Clear();original.selected_keys.Add(key.id);
        original.begin();
        int visibleBefore=_workspace.GetChildren().OfType<PopupPanel>().Count(item=>item.Visible);
        _workspace.curve_dialog();
        Check(original.pending.Count>0&&_workspace.GetChildren().OfType<PopupPanel>().Count(item=>item.Visible)==visibleBefore,
            "A curve editor does not consume an unrelated pending edit");
        _workspace.match_dialog();
        Check(original.pending.Count>0&&_workspace.GetChildren().OfType<PopupPanel>().Count(item=>item.Visible)==visibleBefore,
            "A correspondence editor does not consume an unrelated pending edit");
        _workspace.morph_options();
        Check(original.pending.Count>0&&_workspace.GetChildren().OfType<PopupPanel>().Count(item=>item.Visible)==visibleBefore,
            "Morph options do not consume an unrelated pending edit");
        original.cancel();
        component=original.document.components[0];key=component.keys[0];
        _workspace.curve_dialog();
        var popup=_workspace.GetChildren().OfType<PopupPanel>().Last(item=>item.Visible);
        var graph=popup.GetChild<VBoxContainer>(0).GetChildren().OfType<ActorValueCurve>().Single();
        original.begin();
        var originalCurve=key.curve;
        graph.EmitSignal("edit_started");
        graph.EmitSignal("preview_changed",ActorValueCurve.preset("Smoothstep"));
        graph.EmitSignal("edit_committed");
        Check(original.pending.Count>0&&key.curve==originalCurve,
            "A curve edit started while another transaction is pending leaves it untouched");
        original.cancel();
        popup.Hide();
        await Settle();
        component=original.document.components[0];key=component.keys[0];
        _workspace.curve_dialog();
        popup=_workspace.GetChildren().OfType<PopupPanel>().Last(item=>item.Visible);
        graph=popup.GetChild<VBoxContainer>(0).GetChildren().OfType<ActorValueCurve>().Single();
        graph.EmitSignal("edit_started");
        original.cancel();
        original.begin();
        graph.EmitSignal("edit_cancelled");
        Check(original.pending.Count>0,
            "A stale curve drag cannot cancel a newer edit in the same session");
        original.cancel();
        popup.Hide();
        await Settle();
        component=original.document.components[0];key=component.keys[0];
        _workspace.curve_dialog();
        popup=_workspace.GetChildren().OfType<PopupPanel>().Last(item=>item.Visible);
        graph=popup.GetChild<VBoxContainer>(0).GetChildren().OfType<ActorValueCurve>().Single();
        graph.EmitSignal("edit_started");
        Check(original.pending.Count>0,"Curve editing starts a transaction on its original session");
        using var replacement=new KiwiTransformationSession {document=original.document.snapshot()};
        replacement.selected.Add(component.id);replacement.selected_keys.Add(key.id);
        replacement.begin();
        var replacementKey=replacement.document.components[0].keys[0];
        var before=replacementKey.curve;
        _workspace.session=replacement;
        graph.EmitSignal("preview_changed",ActorValueCurve.preset("Smoothstep"));
        graph.EmitSignal("edit_cancelled");
        Check(replacement.pending.Count>0&&replacementKey.curve==before&&original.pending.Count==0,
            "A stale curve editor neither changes nor cancels the replacement session");
        _workspace.session=original;
        popup.Hide();
        await Settle();
    }

    private async Task CanvasPendingIsolation()
    {
        var state=State;
        var pivot=state.pivot;
        Session.begin();
        Canvas.EmitSignal("gesture_started");
        Canvas.EmitSignal("pivot_changed",new Vector2(.1f,.9f));
        Canvas.EmitSignal("gesture_changed");
        Canvas.EmitSignal("gesture_cancelled");
        Check(Session.pending.Count>0 && state.pivot==pivot && !_workspace._gesture,
            "A canvas gesture cannot change a state or cancel another pending edit");
        Session.cancel();
        var original=Session;
        Canvas.EmitSignal("gesture_started");
        Check(_workspace._gesture && original.pending.Count>0,"A canvas gesture starts its own transaction");
        original.cancel();
        original.begin();
        var currentState=original.active_state()!;
        var currentPivot=currentState.pivot;
        Canvas.EmitSignal("pivot_changed",new Vector2(.15f,.85f));
        Canvas.EmitSignal("gesture_cancelled");
        Check(original.pending.Count>0 && currentState.pivot==currentPivot && !_workspace._gesture,
            "A stale canvas gesture cannot change or cancel a newer edit in the same session");
        original.cancel();
        await Settle();
        Canvas.EmitSignal("gesture_started");
        using var replacement=new KiwiTransformationSession {document=original.document.snapshot()};
        replacement.selected.Add(replacement.document.components[0].id);
        var replacementState=replacement.active_state()!;
        var replacementPivot=replacementState.pivot;
        replacement.begin();
        _workspace.session=replacement;
        Canvas.EmitSignal("pivot_changed",new Vector2(.2f,.8f));
        Canvas.EmitSignal("gesture_finished");
        Check(original.pending.Count==0 && replacement.pending.Count>0 && replacementState.pivot==replacementPivot,
            "Switching sessions rolls back the old canvas gesture without touching the new session");
        replacement.cancel();
        _workspace.session=original;
        await Settle();
    }

    private async Task MorphOptionsSessionIsolation()
    {
        _workspace.open_source(KiwiTransformationExamples.create("Blinking eye"));
        await Settle();
        var original=Session;var component=original.document.components[0];var key=component.keys[0];
        original.selected.Clear();original.selected.Add(component.id);
        original.selected_keys.Clear();original.selected_keys.Add(key.id);
        _workspace.morph_options();
        var popup=_workspace.GetChildren().OfType<PopupPanel>().Last(item=>item.Visible&&item.Name=="MorphOptions");
        var toggle=popup.FindChildren("*",owned:false).OfType<CheckButton>().Single(item=>item.Text.StartsWith("Custom morph origin"));
        var number=FirstNumber(popup);
        toggle.EmitSignal(BaseButton.SignalName.Toggled,true);
        Check(key.origin_enabled,"Morph options still edit their original active session");
        toggle.EmitSignal(BaseButton.SignalName.Toggled,false);
        using var replacement=new KiwiTransformationSession {document=original.document.snapshot()};
        replacement.selected.Add(component.id);replacement.selected_keys.Add(key.id);
        var replacementKey=replacement.document.components[0].keys[0];bool before=replacementKey.origin_enabled;
        _workspace.session=replacement;
        var overrideToggle=popup.FindChildren("*",owned:false).OfType<CheckButton>().First(item=>item.Text.StartsWith("Override "));
        overrideToggle.EmitSignal(BaseButton.SignalName.Toggled,true);
        toggle.EmitSignal(BaseButton.SignalName.Toggled,!before);
        number.EmitSignal("interaction_started");number.EmitSignal("preview_changed",.4);number.EmitSignal("interaction_ended");number.EmitSignal("drag_committed",.4);
        Check(replacement.pending.Count==0&&replacementKey.origin_enabled==before,
            "Stale morph options cannot edit or open a transaction in a replacement session");
        _workspace.session=original;popup.Hide();await Settle();
    }

    private async Task MatchPendingIsolation()
    {
        _workspace.open_source(KiwiTransformationExamples.create("Blinking eye"));
        await Settle();
        var session = Session;
        var component = session.document.components[0];
        var key = component.keys[0];
        key.points_a = new[] { new Vector2(.3f, .3f) };
        key.points_b = new[] { new Vector2(.4f, .4f) };
        key.points_paired = new byte[] { 1 };
        session.selected.Clear(); session.selected.Add(component.id);
        session.selected_keys.Clear(); session.selected_keys.Add(key.id);
        var ordered=component.sorted_keys();
        var next=ordered[1];
        double originalEnd=next.time;
        session.playhead=key.time+(originalEnd-key.time)*.25;
        _workspace.playing=true;
        _workspace.match_dialog();
        var popup = _workspace.GetChildren().OfType<KiwiTransformationMatchEditor>().Single(item => item.Visible);
        var previewSlider=popup.FindChildren("*",owned:false).OfType<HSlider>().Single();
        Check(Math.Abs(previewSlider.Value-.25)<.002&&
            Math.Abs(session.playhead-(key.time+(originalEnd-key.time)*.25))<.002&&
            _workspace.previewing&&!_workspace.playing,
            "Opening match points pauses on the current transition percentage in animation preview");
        next.time=key.time+(originalEnd-key.time)*.75;
        previewSlider.Value=.5;
        Check(Math.Abs(session.playhead-(key.time+next.time)*.5)<.002,
            "The match preview follows the current key times after retiming");
        next.time=originalEnd;
        var surface = popup.surface!;
        surface.Set("selected_pair", 0);
        session.begin();
        int undoCount = session.undo_stack.Count;
        var buttons = popup.FindChildren("*", owned:false).OfType<Button>().ToArray();
        buttons.Single(button => button.Text == "Unpair").EmitSignal(Button.SignalName.Pressed);
        buttons.Single(button => button.Text == "Reset automatic").EmitSignal(Button.SignalName.Pressed);
        Check(session.pending.Count > 0 && session.undo_stack.Count == undoCount &&
              key.points_a.Length == 1 && key.points_paired[0] == 1,
            "Correspondence actions do not consume an unrelated pending edit");
        session.cancel();
        await Settle();
        var box=surface.Call("rect",0).AsRect2();
        var point=box.Position+box.Size*new Vector2(.3f,.3f);
        using(var down=new InputEventMouseButton {ButtonIndex=MouseButton.Left,Pressed=true,Position=point})surface._GuiInput(down);
        Check(surface.Get("drag").AsInt32()>=0 && session.pending.Count>0,
            "Dragging a correspondence starts its own transaction");
        session.cancel();
        session.begin();
        using(var cancelDrag=new InputEventKey {Keycode=Key.Escape,Pressed=true})surface._GuiInput(cancelDrag);
        Check(session.pending.Count>0 && surface.Get("drag").AsInt32()<0,
            "A stale correspondence drag cannot cancel a newer edit");
        session.cancel();
        popup.Hide();
        await Settle();
    }

    private async Task TransferSessionIsolation()
    {
        _workspace.open_source(KiwiTransformationImage2D.blank(new Vector2I(16,16)));
        await Settle();
        var original = Session;
        original.begin();
        int visibleBefore = _workspace.GetChildren().OfType<PopupPanel>().Count(item => item.Visible);
        _workspace.events_dialog();
        Check(original.pending.Count > 0 && _workspace.GetChildren().OfType<PopupPanel>().Count(item => item.Visible) == visibleBefore,
            "Transfer editing does not consume an unrelated pending edit");
        original.cancel();
        _workspace.events_dialog();
        var popup = _workspace.GetChildren().OfType<PopupPanel>().Last(item => item.Visible);
        var number = FirstNumber(popup);
        var setEnd = popup.FindChildren("*", owned: false).OfType<Button>().Single(item => item.Text == "Set end");
        double displayed = number.Value;
        double originalStart = original.document.components[0].visible_from;
        original.begin();
        number.EmitSignal("interaction_started");
        number.SetValueNoSignal(.4);
        number.EmitSignal("preview_changed", .4);
        number.EmitSignal("interaction_ended");
        number.EmitSignal("drag_committed", .4);
        Check(original.pending.Count > 0 && original.document.components[0].visible_from == originalStart && number.Value == displayed,
            "A transfer field rejects a drag during an unrelated edit and restores its displayed value");
        original.cancel();
        number.EmitSignal("interaction_started");
        number.SetValueNoSignal(.1);
        number.EmitSignal("preview_changed", .1);
        number.EmitSignal("interaction_ended");
        number.EmitSignal("drag_committed", .1);
        number.EmitSignal("interaction_started");
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        Check(original.pending.Count > 0, "Cleanup from a completed drag does not cancel the next drag");
        number.EmitSignal("interaction_ended");
        number.EmitSignal("drag_cancelled");
        using var replacement = new KiwiTransformationSession { document = original.document.snapshot() };
        replacement.selected.Add(replacement.document.components[0].id);
        var component = replacement.document.components[0];
        double start = component.visible_from, end = component.visible_until;
        _workspace.session = replacement;
        number.EmitSignal("interaction_started"); number.EmitSignal("preview_changed", .4);
        number.EmitSignal("interaction_ended"); number.EmitSignal("drag_committed", .4);
        setEnd.EmitSignal(BaseButton.SignalName.Pressed);
        Check(replacement.pending.Count == 0 && component.visible_from == start && component.visible_until == end,
            "A stale transfer dialog cannot modify a replacement session");
        _workspace.session = original; popup.Hide(); await Settle();
    }

    private async Task MissingArtworkInspector()
    {
        _workspace.open_source(KiwiTransformationImage2D.blank(new Vector2I(16,16)));
        await Settle();
        var state=Session.document.components[0].states[0];
        state.artwork=null;
        Session.reset_state();
        Check(Session.message.Contains("no usable artwork"),
            "Resetting an incomplete state reports missing artwork instead of crashing");
        _workspace._sync_edit_document();
        _workspace._refresh_properties();
        Check(_workspace.properties.GetChildren().OfType<Label>().Any(label=>label.Text=="This state has no artwork."),
            "An incomplete state does not crash the canvas or property inspector");
        _workspace._shape_created("shape",new Rect2(0,0,4,4),Array.Empty<Vector2>());
        Check(_workspace.status.Text.Contains("no usable artwork"),
            "Drawing a shape on an incomplete state reports the missing artwork");
        Canvas.selection=Image.CreateEmpty(16,16,false,Image.Format.Rgba8);
        _workspace.extract_selection();
        Check(_workspace.status.Text.Contains("no usable artwork"),
            "Extracting from an incomplete state reports the missing artwork");
        string path=ProjectSettings.GlobalizePath("user://recovered_state_"+ActorData.new_id()+".png");
        using(var image=Image.CreateEmpty(4,4,false,Image.Format.Rgba8))
        {
            image.Fill(Colors.Blue);
            if(image.SavePng(path)!=Error.Ok)throw new InvalidOperationException("Could not create recovery test image.");
        }
        try
        {
            Session.begin();
            _workspace.import_image(path);
            Check(Session.pending.Count>0&&Session.document.components[0].states[0].artwork==null,
                "Import does not consume an unrelated pending edit");
            Session.cancel();
            _workspace.import_image(path);
            var repaired=Session.document.components[0].states[0];
            using var image=repaired.artwork?.texture?.GetImage();
            Check(image!=null&&image.GetPixel(0,0).B>.9f,
                "Importing an image repairs a state with missing artwork");
            Session.undo();
            Check(Session.document.components[0].states[0].artwork==null,
                "Repairing missing artwork is undoable");
            Session.redo();
            using var redone=Session.document.components[0].states[0].artwork?.texture?.GetImage();
            Check(redone!=null&&redone.GetPixel(0,0).B>.9f,
                "Redo restores the imported recovery artwork");
        }
        finally{DirAccess.RemoveAbsolute(path);}
        await Settle();
    }

    private async Task MenuSessionIsolation()
    {
        _workspace.open_source(KiwiTransformationExamples.create("Blinking eye"));
        await Settle();
        var original=Session;
        var component=original.document.components[0];
        original.selected.Clear();original.selected.Add(component.id);
        _workspace.state_menu();
        var popup=_workspace.GetChildren().OfType<PopupPanel>().Last(item=>item.Visible);
        var duplicate=popup.GetChild<VBoxContainer>(0).GetChildren().OfType<Button>().Single(button=>button.Text=="Duplicate state");
        using var replacement=new KiwiTransformationSession {document=original.document.snapshot()};
        replacement.selected.Add(component.id);
        int before=replacement.document.components[0].states.Count;
        _workspace.session=replacement;
        duplicate.EmitSignal(Button.SignalName.Pressed);
        Check(replacement.document.components[0].states.Count==before,
            "A state menu opened in another session cannot modify the replacement document");
        _workspace.session=original;
        await Settle();
        _workspace.state_menu();
        popup=_workspace.GetChildren().OfType<PopupPanel>().Last(item=>item.Visible);
        duplicate=popup.GetChild<VBoxContainer>(0).GetChildren().OfType<Button>().Single(button=>button.Text=="Duplicate state");
        int stateCount=original.document.components[0].states.Count;
        original.begin();
        duplicate.EmitSignal(Button.SignalName.Pressed);
        Check(original.pending.Count>0 && original.document.components[0].states.Count==stateCount,
            "The state menu leaves an unrelated edit open and unchanged");
        var activeState=original.active_state()!;
        string originalName=activeState.title;
        bool originalVisible=activeState.artwork!.visible;
        var nameField=_workspace.properties.FindChildren("*",owned:false).OfType<LineEdit>()
            .Single(field=>field.PlaceholderText=="State name");
        var visibility=_workspace.properties.FindChildren("*",owned:false).OfType<CheckButton>()
            .Single(button=>button.Text=="State visible");
        var positionField=FirstNumber(_workspace.properties);
        Vector2 originalPosition=activeState.artwork.position;
        var addState=_workspace.properties.FindChildren("*",owned:false).OfType<Button>()
            .Single(button=>button.Text=="＋ State");
        addState.EmitSignal(Button.SignalName.Pressed);
        nameField.Text="Changed during edit";
        nameField.EmitSignal(LineEdit.SignalName.TextSubmitted,nameField.Text);
        visibility.ButtonPressed=!originalVisible;
        positionField.EmitSignal("interaction_started");positionField.EmitSignal("preview_changed",42.0);
        positionField.EmitSignal("interaction_ended");positionField.EmitSignal("drag_committed",42.0);
        Check(original.pending.Count>0 && original.document.components[0].states.Count==stateCount && activeState.title==originalName && activeState.artwork.visible==originalVisible &&
            activeState.artwork.position==originalPosition,
            "State inspector controls leave an unrelated edit and state properties unchanged");
        original.cancel();
        _workspace.component_menu();
        popup=_workspace.GetChildren().OfType<PopupPanel>().Last(item=>item.Visible);
        var duplicateComponent=popup.GetChild<VBoxContainer>(0).GetChildren().OfType<Button>().Single(button=>button.Text=="Duplicate");
        int componentCount=original.document.components.Count;
        original.begin();
        duplicateComponent.EmitSignal(Button.SignalName.Pressed);
        Check(original.pending.Count>0 && original.document.components.Count==componentCount,
            "The component menu leaves an unrelated edit open and unchanged");
        var row=_workspace.components.GetRoot().GetFirstChild();
        bool visible=original.document.components[0].visible;
        bool locked=original.document.components[0].locked;
        _workspace._component_button(row,0,0,0);
        _workspace._component_button(row,0,1,0);
        Check(original.pending.Count>0 && original.document.components[0].visible==visible && original.document.components[0].locked==locked,
            "Component tree buttons leave an unrelated edit and component flags unchanged");
        Check(original.add_component()==null && original.pending.Count>0 && original.document.components.Count==componentCount,
            "The component creation API also preserves an unrelated edit");
        int keyCount=original.document.components[0].keys.Count;
        var insert=_workspace.FindChildren("*",owned:false).OfType<Button>().Single(button=>button.Text=="◆ Insert state");
        insert.EmitSignal(Button.SignalName.Pressed);
        Check(original.pending.Count>0 && original.document.components[0].keys.Count==keyCount &&
            _workspace.status.Text.Contains("Finish the current edit"),
            "Key insertion preserves an unrelated edit and explains why insertion was blocked");
        int dialogs=_workspace.GetChildren().OfType<AcceptDialog>().Count(item=>item.Visible);
        _workspace.duration_dialog();
        Check(original.pending.Count>0 && _workspace.GetChildren().OfType<AcceptDialog>().Count(item=>item.Visible)==dialogs,
            "The duration dialog does not consume an unrelated edit");
        double duration=original.document.duration;
        original.set_duration(duration+1);
        Check(original.pending.Count>0 && original.document.duration==duration,
            "The duration API also preserves an unrelated edit");
        original.cancel();
        await Settle();
    }

    private async Task RevealPathDragCancel()
    {
        using var document=new KiwiImageDocument {canvas_size=new Vector2I(100,100)};
        var layer=KiwiImageLayer.create("basic",document.canvas_size);document.layers.Add(layer);
        var parent=new KiwiImageLayer {id="path-parent",position=new Vector2(15,8),rotation=.25};
        parent.set_linear_basis(new Transform2D(new Vector2(1.2f,.1f),new Vector2(.2f,.8f),Vector2.Zero));
        document.layers.Add(parent);layer.parent_id=parent.id;
        layer.properties["yaw_up_down"]=20.0;layer.properties["yaw_left_right"]=35.0;
        var canvas=new KiwiTransformationCanvas {document=document,tool="reveal_path",Size=new Vector2(300,300),zoom=1};
        canvas.selected.Add(layer.id);canvas.RevealPath=new[]{new Vector2(.1f,.1f),new Vector2(.9f,.9f)};
        AddChild(canvas);await Settle();
        int removed=0,moved=0,inserted=0;Vector2 insertedUv=default;
        canvas.reveal_point_remove_requested+=_=>removed++;canvas.move_reveal_point+=(_,_)=>moved++;
        canvas.insert_reveal_point+=(index,point)=>{if(index==1){inserted++;insertedUv=point;}};
        Vector2 Screen(Vector2 uv)=>canvas.origin()+document.world_transform(layer)*layer.project_point(uv*layer.dimensions)*(float)canvas.zoom;
        Vector2 first=Screen(canvas.RevealPath[0]);
        using(var down=new InputEventMouseButton {ButtonIndex=MouseButton.Left,Pressed=true,Position=first})canvas._input_canvas(down);
        using(var move=new InputEventMouseMotion {Position=first+Vector2.One*10})canvas._input_canvas(move);
        using(var cancel=new InputEventMouseButton {ButtonIndex=MouseButton.Right,Pressed=true,Position=first})canvas._input_canvas(cancel);
        using(var up=new InputEventMouseButton {ButtonIndex=MouseButton.Left,Pressed=false,Position=first+Vector2.One*10})canvas._input_canvas(up);
        Check(removed==0&&moved==0,"Right-click cancels an active reveal-path drag without removing a point");
        using(var remove=new InputEventMouseButton {ButtonIndex=MouseButton.Right,Pressed=true,Position=first})canvas._input_canvas(remove);
        Check(removed==1,"Right-click still removes a reveal point when no drag is active");
        var midpoint=first.Lerp(Screen(canvas.RevealPath[1]),.5f);
        using(var insert=new InputEventMouseButton {ButtonIndex=MouseButton.Left,Pressed=true,ShiftPressed=true,Position=midpoint})canvas._input_canvas(insert);
        Check(inserted==1&&Screen(insertedUv).DistanceTo(midpoint)<.01f,
            "Reveal-path insertion follows the displayed segment under perspective and a transformed parent");
        // Finish deferred drawing before the using-owned document is disposed.
        canvas.document=null;
        canvas.QueueFree();
        await Settle();
    }

    private async Task ShapesAndPivots()
    {
        await Tool("shape");
        Canvas.color = new Color("e84772");
        Drag(Canvas, Point(90, 70), Point(220, 170));
        await Settle();
        using (var image = State.artwork!.texture!.GetImage())
            Check(image.GetPixel(150, 100).R > .8, "Shape drag paints state artwork");
        await Tool("pivot");
        var texture = State.artwork.texture;
        Vector2 position = State.artwork.position;
        Drag(Canvas, Point(160, 120), Point(60, 80));
        await Settle();
        Check(State.pivot.IsEqualApprox(new Vector2(60f / 320, 80f / 240)), "Pivot drag edits the normalized anchor");
        Check(State.artwork!.position == position && State.artwork.texture == texture, "Editing the pivot leaves the drawing intact");
        Session.undo();
        await Settle();
        Check(State.pivot.IsEqualApprox(new Vector2(.5f, .5f)), "Pivot edit is one undoable action");
        Session.redo();
        await Settle();
        await Tool("move");
        Vector2 anchor = State.anchor();
        var bounds = Canvas.selection_bounds();
        float zoom = (float)Canvas.zoom;
        var handle = Canvas._rotation_handle(new Rect2(Canvas.origin() + bounds.Position * zoom, bounds.Size * zoom));
        var center = Canvas.origin() + anchor * zoom;
        var target = center + Vector2.FromAngle((handle - center).Angle() + .7f) * (handle - center).Length();
        Drag(Canvas, handle, target);
        await Settle();
        Check(Math.Abs(State.artwork!.rotation) > .2 && State.anchor().IsEqualApprox(anchor),
            $"Rotation uses the selected pivot (angle={State.artwork.rotation:F4}, start={anchor}, end={State.anchor()})");
        Session.undo();
        await Settle();
    }

    private async Task BrushCorrectionControls()
    {
        await Tool("brush");
        var choice = _workspace.tool_context.GetChildren().OfType<OptionButton>().First();
        choice.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
        await Settle();
        var button = _workspace.tool_context.GetChildren().OfType<Button>().FirstOrDefault(item => item.Text == "Correction…");
        Check(Canvas.stroke_correct && button != null, "Stroke correction exposes its controls when selected");
        if (button != null)
        {
            button.EmitSignal(BaseButton.SignalName.Pressed);
            var popup = _workspace.GetChildren().OfType<PopupPanel>().FirstOrDefault(item => item.Visible);
            Check(popup != null && popup.GetChild<VBoxContainer>(0).GetChildren().OfType<Control>().Count() >= 3,
                "Stroke correction opens strength and scale controls");
            popup?.Hide();
        }
    }

    private async Task PixelSelection()
    {
        // The previous perspective fixture deliberately ends with two layers.
        // Use independent visible artwork so this test actually exercises an
        // extraction, rather than mistaking that preexisting layer for a cut.
        _workspace.open_source(KiwiTransformationImage2D.blank(new Vector2I(320,240)));
        await Settle();
        Canvas.fit();
        Canvas.color=Colors.Red;
        _workspace.shape_kind="rectangle";
        _workspace._shape_created("shape",new Rect2(100,80,100,100),Array.Empty<Vector2>());
        await Settle();
        await Tool("pixel_select");
        var selector = _workspace.tool_context.GetChildren().OfType<OptionButton>().First();
        selector.EmitSignal(OptionButton.SignalName.ItemSelected, 2L);
        await Settle();
        DragNumber? Field(string caption) => _workspace.tool_context.GetChildren().OfType<VBoxContainer>()
            .FirstOrDefault(column => column.GetChildren().OfType<Label>().Any(label => label.Text == caption))?
            .GetChildren().OfType<DragNumber>().FirstOrDefault();
        var threshold=Field("Threshold · Shift+wheel");
        var strength=Field("Selection strength");
        var falloff=Field("Edge falloff");
        Check(threshold!=null&&strength!=null&&falloff!=null,
            "Pixel selection exposes fill threshold, strength and falloff controls");
        if(strength!=null&&falloff!=null)
        {
            strength.Value=.5;falloff.Value=.25;
            Check(Math.Abs(Canvas.selection_alpha-.5)<.001&&Math.Abs(Canvas.selection_falloff-.25)<.001,
                "Selection controls update the shared pixel selection engine");
            strength.Value=1;falloff.Value=0;
        }
        selector = _workspace.tool_context.GetChildren().OfType<OptionButton>().First();
        selector.EmitSignal(OptionButton.SignalName.ItemSelected, 3L);
        await Settle();
        Canvas.pixel_box_select = true;
        await Settle();
        long artworkRevision=State.revision;
        var artworkBeforeSelection=State.artwork;
        var selectionDocument=Session.document;
        bool dirtyBeforeSelection=Session.dirty;
        Drag(Canvas, Point(110, 90), Point(180, 150));
        await Settle();
        Check(Session.pixel_mask != null && Canvas.selection_coverage(new Vector2(150, 110)) > .9
            && Canvas.selection_coverage(new Vector2(30, 30)) < .1, "Box select covers only the chosen region");
        Check(State.revision==artworkRevision&&State.artwork==artworkBeforeSelection,
            "Selecting pixels preserves the artwork instance and morph revision");
        Check(Session.dirty==dirtyBeforeSelection,"A selection-only edit does not mark artwork as changed");
        Session.undo();
        await Settle();
        Check(Canvas.selection == null && Session.document==selectionDocument, "Selection undo restores an empty mask without replacing the document");
        Session.redo();
        await Settle();
        Check(Canvas.selection != null && Session.document==selectionDocument, "Selection redo restores the mask without replacing the document");
        int componentCount = Session.document.components.Count;
        long revisionBeforeBlockedEdit = State.revision;
        Session.begin();
        _workspace._shape_created("shape", new Rect2(110, 90, 30, 30), Array.Empty<Vector2>());
        _workspace.extract_selection();
        Check(Session.pending.Count > 0 && Session.document.components.Count == componentCount &&
            State.revision == revisionBeforeBlockedEdit,
            "Shape drawing and extraction do not consume or modify an unrelated edit");
        Session.cancel();
        await Settle();
        string sourceId=Session.primary()!.id;
        using var originalPixels=State.artwork!.texture!.GetImage();
        int undoCount=Session.undo_stack.Count;
        _workspace.extract_selection();
        await Settle();
        var extracted=Session.primary()!;
        using (var image = State.artwork!.texture!.GetImage())
        using (var remainder=Session.document.component(sourceId)!.states[0].artwork!.texture!.GetImage())
            Check(Session.document.components.Count==componentCount+1&&extracted.id!=sourceId&&
                image.GetPixel(150,110).A>.9f&&remainder.GetPixel(150,110).A<.1f&&
                remainder.GetPixel(105,85).A>.9f&&Session.undo_stack.Count==undoCount+1,
                "Extraction creates one editable component and transfers only selected pixels in one history action");
        Session.undo();
        await Settle();
        using(var restored=Session.document.component(sourceId)!.states[0].artwork!.texture!.GetImage())
            Check(Session.document.components.Count==componentCount&&Session.primary()!.id==sourceId&&
                restored.GetData().SequenceEqual(originalPixels.GetData())&&Canvas.selection!=null,
                "Extraction undo restores the source component, original artwork and selection");
        Session.redo();
        await Settle();
        Check(Session.document.components.Count==componentCount+1&&Session.primary()!.id==extracted.id&&Canvas.selection==null,
            "Extraction redo restores the same independently editable component");
        // An empty selection must never be confused with a successful extraction.
        using var emptyMask=Image.CreateEmpty(320,240,false,Image.Format.Rgba8);
        Canvas.selection=emptyMask;
        int beforeEmpty=Session.undo_stack.Count;
        _workspace.extract_selection();
        Check(Session.document.components.Count==componentCount+1&&Session.undo_stack.Count==beforeEmpty&&Session.pending.Count==0,
            "Empty extraction neither creates components nor changes undo history");
        Canvas.clear_selection();
    }

    private async Task PerspectiveShapeDrawing()
    {
        _workspace.open_source(KiwiTransformationImage2D.blank(new Vector2I(320, 240)));
        await Settle();
        var art=State.artwork!;
        art.properties["yaw_up_down"]=25.0;
        art.properties["yaw_left_right"]=50.0;
        var projection=new ImageLayerProjection(art);
        var frame=art.local_transform();
        var crossing=new Rect2(-200,-200,800,800);
        var region=TransformationWorkspaceOperations.ShapePixelBounds(projection,frame,art.dimensions,
            new Vector2I(320,240),crossing);
        foreach(var corner in new[]{new Vector2(1,1),new Vector2(318,1),new Vector2(318,238),new Vector2(1,238)})
            Check(region.HasPoint(corner),"A shape crossing the layer boundary retains the projected corner pixels");
        var pixel=new Vector2I(50,70);
        var point=frame*projection.Project((Vector2)pixel+Vector2.One*.5f,new Vector2(-1,-1));
        Canvas.color=Colors.Red;
        _workspace.shape_kind="rectangle";
        _workspace._shape_created("shape",new Rect2(point-Vector2.One*2,Vector2.One*4),Array.Empty<Vector2>());
        using var image=State.artwork!.texture!.GetImage();
        Check(image.GetPixelv(pixel).A>.9f,"A shape drawn over perspective-rotated artwork paints the corresponding source pixels");
        var source=Session.document.components[0];
        using var selection=Image.CreateEmpty(320,240,false,Image.Format.Rgba8);
        selection.Fill(Colors.Transparent);
        var selectedPoint=(Vector2I)point.Floor();
        for(int y=Math.Max(0,selectedPoint.Y-3);y<Math.Min(240,selectedPoint.Y+4);y++)
            for(int x=Math.Max(0,selectedPoint.X-3);x<Math.Min(320,selectedPoint.X+4);x++)selection.SetPixel(x,y,Colors.White);
        Canvas.selection=(Image)selection.Duplicate();
        _workspace.extract_selection();
        Check(Session.document.components.Count==2,"A selection extracts from perspective-rotated artwork");
        if(Session.document.components.Count==2)
        {
            using var remaining=source.states[0].artwork!.texture!.GetImage();
            using var extracted=Session.document.components[1].states[0].artwork!.texture!.GetImage();
            Check(remaining.GetPixelv(pixel).A<.1f&&extracted.GetPixelv(pixel).A>.9f,
                "Extraction follows the projected pixels and preserves their source coordinates");
        }
    }

    private async Task StatePaintIsolation()
    {
        _workspace.open_source(KiwiTransformationImage2D.blank(new Vector2I(320, 240)));
        await Settle();
        Canvas.fit();
        var component=Session.document.components[0];
        string originalId=component.states[0].id;
        string duplicateId=Session.add_state()!.id;
        await Settle();
        var originalKey=new KiwiTransformationKey {id=ActorData.new_id(),state_id=originalId,time=0};
        Session.document.components[0].keys.Add(originalKey);
        Session.selected_keys.Clear();Session.selected_keys.Add(originalKey.id);
        Session.pixel_mask=Image.CreateEmpty(320,240,false,Image.Format.Rgba8);
        Session.pixel_reference["pixel_selection_owner"]=component.id;
        Canvas.selection=Session.pixel_mask;
        _workspace.edit_key_state();
        Check(Session.active_state()!.id==originalId&&Session.pixel_mask==null&&
              Session.pixel_reference.Count==0&&Canvas.selection==null,
            "Editing a different key state clears the previous artwork's pixel selection");
        Session.document.components[0].keys.Remove(originalKey);Session.selected_keys.Clear();
        await Settle();
        var statePicker = _workspace.properties.GetChildren().OfType<OptionButton>().First();
        statePicker.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
        await Settle();
        // A state change discards the old selection, including its mapping.
        // Otherwise a selection created on the new drawing inherits the old
        // component's transform even though its mask is no longer visible.
        Canvas.selection = Image.CreateEmpty(320, 240, false, Image.Format.Rgba8);
        Canvas.selection_transform = new Transform2D(0, new Vector2(20, 30));
        Canvas.selection_inverse = Canvas.selection_transform.AffineInverse();
        statePicker = _workspace.properties.GetChildren().OfType<OptionButton>().First();
        statePicker.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
        Check(Canvas.selection != null && Session.active_state()!.id == duplicateId,
            "Reselecting the active state preserves its pixel selection");
        Session.begin();
        statePicker.EmitSignal(OptionButton.SignalName.ItemSelected, 0L);
        Check(Session.pending.Count > 0 && Session.active_state()!.id == duplicateId && Canvas.selection != null,
            "A state picker does not switch artwork or discard selection during another edit");
        Session.cancel();
        await Settle();
        Canvas.selection = Image.CreateEmpty(320, 240, false, Image.Format.Rgba8);
        Canvas.selection_transform = new Transform2D(0, new Vector2(20, 30));
        Canvas.selection_inverse = Canvas.selection_transform.AffineInverse();
        statePicker = _workspace.properties.GetChildren().OfType<OptionButton>().First();
        statePicker.EmitSignal(OptionButton.SignalName.ItemSelected, 0L);
        await Settle();
        Check(Canvas.selection == null && Canvas.selection_transform == Transform2D.Identity &&
              Canvas.selection_inverse == Transform2D.Identity,
            "Switching states clears the old pixel selection and its mapping");
        statePicker = _workspace.properties.GetChildren().OfType<OptionButton>().First();
        statePicker.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
        await Settle();
        await Tool("brush");
        Canvas.brush_type="normal";Canvas.brush_size=20;Canvas.color=Colors.Red;
        KiwiTransformationState Find(string id)=>Session.document.components[0].states.First(state=>state.id==id);
        float AlphaAt(string id,int x,int y)
        {
            using var pixels=Find(id).artwork!.texture!.GetImage();
            return pixels.GetPixel(x,y).A;
        }
        Click(Canvas,Point(60,60),true);
        await Settle();
        Check(AlphaAt(originalId,60,60)<.01f&&AlphaAt(duplicateId,60,60)>.5f,
            "A live brush stroke updates only the active duplicated state");
        Canvas.cancel_gesture();Click(Canvas,Point(60,60),false);await Settle();
        Check(AlphaAt(originalId,60,60)<.01f&&AlphaAt(duplicateId,60,60)<.01f,
            "Canceling a live stroke restores both independently shared states");
        Drag(Canvas,Point(100,100),Point(160,100));
        await Settle();
        float Alpha(string id)=>AlphaAt(id,130,100);
        Check(Alpha(originalId)<.01f&&Alpha(duplicateId)>.5f,
            "Painting a duplicated state leaves the original artwork unchanged");
        Session.undo();await Settle();
        Check(Alpha(originalId)<.01f&&Alpha(duplicateId)<.01f,
            "Undo restores the duplicated state without changing the original");
        Session.redo();await Settle();
        Check(Alpha(originalId)<.01f&&Alpha(duplicateId)>.5f,
            "Redo restores the duplicated state's paint independently");
        await Tool("eraser");
        Drag(Canvas,Point(100,100),Point(160,100));await Settle();
        Check(Alpha(originalId)<.01f&&Alpha(duplicateId)<.5f,
            "Erasing a duplicated state leaves the original artwork unchanged");
        Session.undo();await Settle();
        Check(Alpha(duplicateId)>.5f,"Undo restores erased state artwork");
        await Tool("fill");Canvas.color=Colors.Blue;
        Click(Canvas,Point(20,20),true);Click(Canvas,Point(20,20),false);await Settle();
        using(var original=Find(originalId).artwork!.texture!.GetImage())
        using(var duplicate=Find(duplicateId).artwork!.texture!.GetImage())
            Check(original.GetPixel(20,20).A<.01f&&duplicate.GetPixel(20,20).B>.5f,
                "Filling a duplicated state leaves the original artwork unchanged");
        Session.undo();await Settle();
        using var livePixels=Image.CreateEmpty(320,240,false,Image.Format.Rgba8);
        livePixels.Fill(Colors.Transparent);
        livePixels.FillRect(new Rect2I(90,90,90,20),Colors.Blue);
        Session.begin();
        Find(duplicateId).artwork!.live_paint.Add(new KiwiLivePaintRegion
        {
            id=Guid.NewGuid().ToString("N"),raster=ImageTexture.CreateFromImage(livePixels)
        });
        Session.commit("Add paint region");
        string liveCopyId=Session.add_state()!.id;
        await Settle();await Tool("eraser");
        Drag(Canvas,Point(100,100),Point(160,100));await Settle();
        float LiveAlpha(string id)
        {
            using var pixels=Find(id).artwork!.live_paint[0].raster!.GetImage();
            return pixels.GetPixel(130,100).A;
        }
        Check(LiveAlpha(duplicateId)>.9f&&LiveAlpha(liveCopyId)<.5f,
            "Erasing live paint in a duplicated state leaves its source region unchanged");
        Session.undo();await Settle();
        Check(LiveAlpha(duplicateId)>.9f&&LiveAlpha(liveCopyId)>.9f,
            "Undo restores live-paint regions independently");
    }

    private async Task MultiComponentPaintIsolation()
    {
        _workspace.open_source(KiwiTransformationImage2D.blank(new Vector2I(160,120)));
        var first=Session.document.components[0];
        var second=KiwiTransformationImage2D.make_component(new Vector2I(160,120),"Second");
        Session.document.components.Add(second);
        Session.selected.Clear();Session.selected.Add(first.id);Session.selected.Add(second.id);
        Session.EmitSignal("changed");await Settle();Canvas.fit();await Tool("brush");
        Canvas.brush_type="normal";Canvas.brush_size=14;Canvas.color=Colors.Red;
        var untouched=first.states[0];var artwork=untouched.artwork;long revision=untouched.revision;
        long paintedRevision=second.states[0].revision;
        Drag(Canvas,Point(50,50),Point(90,50));await Settle();
        Check(untouched.artwork==artwork&&untouched.revision==revision&&second.states[0].revision>paintedRevision,
            "Painting the primary component leaves other selected components and their morph revisions unchanged");
    }

    private async Task OnionSkinLivePaint()
    {
        _workspace.open_source(KiwiTransformationImage2D.blank(new Vector2I(320, 240)));
        await Settle();
        using var pixels=Image.CreateEmpty(320,240,false,Image.Format.Rgba8);
        pixels.Fill(Colors.Transparent);
        pixels.FillRect(new Rect2I(70,60,30,30),Colors.Red);
        var previous=State;
        previous.artwork!.live_paint.Add(new KiwiLivePaintRegion
            { id=Guid.NewGuid().ToString("N"),raster=ImageTexture.CreateFromImage(pixels) });
        previous.revision++;
        Session.add_state(true);
        _workspace.onion=true;
        _workspace._render_pending=true;
        await Settle();
        for(int frame=0;frame<120&&_workspace.animation_renderer.HasPendingLiveArtwork;frame++)
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
        await Settle();
        using var ghost=Canvas.onion?.texture?.GetImage();
        using var baseImage=previous.artwork.texture!.GetImage();
        Check(ghost!=null&&ghost.GetPixel(80,70).R>.8f&&ghost.GetPixel(80,70).A>.8f&&baseImage.GetPixel(80,70).A<.01f,
            "Onion skin shows live-painted details without changing the previous state's source artwork");
        pixels.FillRect(new Rect2I(70,60,30,30),Colors.Blue);
        ((ImageTexture)previous.artwork.live_paint[0].raster!).Update(pixels);
        await Settle();
        for(int frame=0;frame<120&&_workspace.animation_renderer.HasPendingLiveArtwork;frame++)
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
        await Settle();
        using var updatedGhost=Canvas.onion?.texture?.GetImage();
        Check(updatedGhost!=null&&updatedGhost.GetPixel(80,70).B>.8f,
            "Onion skin refreshes when a live-paint source changes");
        _workspace.onion=false;
    }

    private async Task ExtractLivePaint()
    {
        foreach (float opacity in new[] { .4f, 1f })
        foreach (float alpha in new[] { .3f, 1f })
        foreach (float coverage in new[] { .25f, .5f, .75f })
        {
            float moved = alpha * coverage;
            float remaining = TransformationWorkspaceOperations.ExtractionRemainder(alpha, moved, opacity);
            float recombined = moved * opacity + remaining * opacity * (1 - moved * opacity);
            Check(Math.Abs(recombined - alpha * opacity) < .00001f,
                "Soft live-paint extraction preserves the source-over alpha");
        }
        _workspace.open_source(KiwiTransformationImage2D.blank(new Vector2I(320, 240)));
        await Settle();
        Canvas.fit();
        using var pixels = Image.CreateEmpty(320, 240, false, Image.Format.Rgba8);
        pixels.Fill(Colors.Transparent);
        pixels.FillRect(new Rect2I(90, 70, 130, 100), new Color(0.9f, 0.2f, 0.4f, 1));
        Session.begin();
        var material = new KiwiLiveMaterialTemplate
        {
            id = Guid.NewGuid().ToString("N"),
            material = new KiwiTextureMaterial()
        };
        Session.document.live_materials.Add(material);
        State.artwork!.live_paint.Add(new KiwiLivePaintRegion
        {
            id = Guid.NewGuid().ToString("N"),
            raster = ImageTexture.CreateFromImage(pixels)
        });
        State.artwork.live_paint.Add(new KiwiLivePaintRegion
        {
            id = Guid.NewGuid().ToString("N"),
            template_id = material.id,
            coverage = ImageTexture.CreateFromImage(pixels)
        });
        Session.commit("Add live-painted artwork");
        await Settle();
        await Tool("pixel_select");
        Canvas.pixel_box_select = true;
        Drag(Canvas, Point(110, 90), Point(180, 150));
        await Settle();
        _workspace.extract_selection();
        await Settle();
        bool extracted = Session.document.components.Count == 2 && State.artwork!.live_paint.Count == 2;
        if (extracted)
        {
            using var moved = State.artwork!.live_paint[0].raster!.GetImage();
            using var remaining = Session.document.components[0].states[0].artwork!.live_paint[0].raster!.GetImage();
            using var movedCoverage = State.artwork.live_paint[1].coverage!.GetImage();
            using var remainingCoverage = Session.document.components[0].states[0].artwork!.live_paint[1].coverage!.GetImage();
            extracted = moved.GetPixel(150, 110).A > .9f && moved.GetPixel(100, 80).A < .1f &&
                remaining.GetPixel(150, 110).A < .1f && remaining.GetPixel(100, 80).A > .9f &&
                movedCoverage.GetPixel(150, 110).A > .9f && movedCoverage.GetPixel(100, 80).A < .1f &&
                remainingCoverage.GetPixel(150, 110).A < .1f && remainingCoverage.GetPixel(100, 80).A > .9f;
        }
        Check(extracted, "Extraction preserves and separates artwork drawn only in live-paint regions");
        Session.undo();
        await Settle();
        Check(Session.document.components.Count == 1 &&
            Session.document.components[0].states[0].artwork!.live_paint.Count == 2,
            "Undo restores the live-painted source after extraction");
    }

    private async Task CanvasComponentSelection()
    {
        _workspace.open_source(KiwiTransformationImage2D.blank(new Vector2I(320, 240)));
        await Settle();
        var other = Session.add_component()!;
        other.states[0].pivot = new Vector2(.2f, .8f);
        Session.select(Session.document.components[0].id);
        await Settle();
        Session.selected_keys.Add("old-key");
        Canvas.selected.Clear();
        Canvas.selected.Add(other.id);
        Canvas.EmitSignal("selection_changed");
        Check(_workspace._render_pending && Session.selected_keys.Count == 0,
            "Selecting a component on the canvas schedules a redraw and clears stale key selection");
        await Settle();
        Check(Session.primary()?.id == other.id && Canvas.pivot_uv.IsEqualApprox(other.states[0].pivot),
            "Canvas selection updates the active component and its pivot");
        Session.selected_keys.Add("retained-key");
        Canvas.EmitSignal("selection_changed");
        Check(Session.selected_keys.Contains("retained-key"),
            "Clicking the already-selected component preserves the timeline selection");
        Session.selected_keys.Clear();
    }

    private async Task MultiComponentKeySelection()
    {
        _workspace.open_source(KiwiTransformationExamples.create("Layered face"));
        await Settle();
        var timeline = _workspace.timeline;
        var components = Session.document.components;
        var first = components[4];
        var second = components[5];
        void Select(KiwiTransformationComponent component, int row, bool additive)
        {
            var point = new Vector2((float)timeline.x(component.keys[0].time), (float)timeline.row_y(row) + 13);
            using var down = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, CtrlPressed = additive, Position = point };
            timeline._GuiInput(down);
            using var up = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, CtrlPressed = additive, Position = point };
            timeline._GuiInput(up);
        }
        var originalDocument = Session.document;
        int history = Session.undo_stack.Count;
        Select(first, 4, false);
        Select(second, 5, true);
        Check(ReferenceEquals(Session.document, originalDocument) && Session.undo_stack.Count == history && Session.pending.Count == 0,
            "Clicking keys does not clone the document or add undo history");
        Check(Session.selected_keys.Count == 2 && Session.selected.Count == 2
            && Session.selected[0] == first.id && Session.selected[1] == second.id && Session.primary()?.id == second.id,
            "Selecting keys on different tracks keeps both components selected and the latest key primary");
        string firstId=first.id,secondId=second.id,firstKeyId=first.keys[0].id,secondKeyId=second.keys[0].id;
        bool firstOrigin=first.keys[0].origin_enabled,secondOrigin=second.keys[0].origin_enabled;
        _workspace.morph_options();
        var morphPopup=_workspace.GetChildren().OfType<PopupPanel>().Last(item=>item.Visible&&item.Name=="MorphOptions");
        var originToggle=morphPopup.FindChildren("*",owned:false).OfType<CheckButton>().Single(item=>item.Text.StartsWith("Custom morph origin"));
        originToggle.EmitSignal(BaseButton.SignalName.Toggled,true);
        Check(first.keys[0].origin_enabled&&second.keys[0].origin_enabled,
            "Morph options apply a change to selected keys on both components");
        morphPopup.Hide();Session.undo();await Settle();
        first=Session.document.component(firstId)!;second=Session.document.component(secondId)!;
        Check(first.key_for_id(firstKeyId)!.origin_enabled==firstOrigin&&second.key_for_id(secondKeyId)!.origin_enabled==secondOrigin,
            "One undo restores morph options on all selected components");
        Session.duplicate_keys();
        using (var duplicatedPrimary = _workspace.selected_key())
            Check(duplicatedPrimary.Count > 0 && duplicatedPrimary["component"].As<KiwiTransformationComponent>()?.id == second.id &&
                Session.primary()?.id == second.id,
                "Duplicating keys across tracks preserves the primary key and component");
        Session.undo();
        Select(second, 5, true);
        Check(Session.selected_keys.Count == 1 && Session.selected.Count == 1
            && Session.selected[0] == first.id,
            "Removing a key from a multi-track selection restores the remaining primary component");
        var start = new Vector2((float)timeline.label_width, (float)timeline.row_y(5));
        var end = new Vector2((float)timeline.label_width + 15, (float)timeline.row_y(4) + 25);
        using (var down = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, ShiftPressed = true, Position = start }) timeline._GuiInput(down);
        using (var up = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, ShiftPressed = true, Position = end }) timeline._GuiInput(up);
        using var primaryKey = _workspace.selected_key();
        Check(Session.selected_keys.Count >= 2 && primaryKey.Count > 0 &&
            primaryKey["component"].As<KiwiTransformationComponent>() == Session.primary(),
            "Box-selecting keys keeps the primary component aligned with the primary key");
        string primaryId = Session.primary()!.id;
        using (var selectAll = new InputEventKey { Keycode = Key.A, Pressed = true, CtrlPressed = true }) timeline._GuiInput(selectAll);
        using var selectedAllPrimary = _workspace.selected_key();
        Check(Session.primary()?.id == primaryId && selectedAllPrimary.Count > 0 &&
            selectedAllPrimary["component"].As<KiwiTransformationComponent>()?.id == primaryId,
            "Selecting all keys keeps the active component and primary key together");
        // Undo restores a snapshot with new component and key instances.
        components=Session.document.components;
        int savedVertical=timeline.vertical;double savedOffset=timeline.offset;
        timeline.vertical=int.MaxValue;
        timeline.offset=double.MaxValue;
        using(var move=new InputEventMouseMotion {Position=new Vector2((float)timeline.label_width+5,30)})timeline._GuiInput(move);
        int visibleRows=Math.Max(1,(int)Math.Floor(Math.Max(0,timeline.Size.Y-28)/26));
        int maximumScroll=Math.Max(0,components.Count-visibleRows);
        Check(timeline.vertical==maximumScroll&&
            (components.Count==0||timeline.row_y(0)+26<=timeline.Size.Y),
            "Timeline scroll is clamped to its visible rows and keeps the last track accessible");
        if (components.Count > 0 && components[0].keys.Count > 0)
        {
            double scrolledOffset=timeline.offset;
            timeline.offset=0;
            var lastKey = components[0].keys[0];
            var position = new Vector2((float)timeline.x(lastKey.time), (float)timeline.row_y(0) + 13);
            using var hit = timeline.hit(position);
            Check(hit.Count > 0 && hit["key"].As<KiwiTransformationKey>() == lastKey,
                "Key hit testing selects the correct track after vertical scrolling");
            timeline.offset=scrolledOffset;
        }
        double maximumOffset=Math.Max(0,Session.document.duration*timeline.pixels_per_second-
            Math.Max(0,timeline.Size.X-timeline.label_width));
        Check(Math.Abs(timeline.offset-maximumOffset)<.001,
            "Timeline horizontal scroll stays within the animation after resizing or shortening it");
        timeline.vertical=savedVertical;timeline.offset=savedOffset;
    }
    private async Task TimelineEdits()
    {
        using (var historySession = new KiwiTransformationSession { document = KiwiTransformationImage2D.blank(new Vector2I(16, 16)) })
        {
            historySession.selected.Add(historySession.document.components[0].id);
            historySession.selected_keys.Add("old-key");
            historySession.pixel_mask = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
            historySession.pixel_reference["pixel_selection_owner"] = historySession.document.components[0].id;
            historySession.add_component();
            Check(historySession.selected_keys.Count == 0 && historySession.pixel_mask == null && historySession.pixel_reference.Count == 0,
                "Adding a component clears the old component's key and pixel selections");
            historySession.undo();
            Check(historySession.selected_keys.Count == 1 && historySession.pixel_mask != null && historySession.pixel_reference.Count > 0,
                "Undo restores the selections belonging to the original component");
            string title = historySession.document.components[0].title;
            historySession.begin();
            historySession.document.components[0].title = "Unfinished gesture";
            historySession.redo();
            Check(historySession.pending.Count == 0 && historySession.redo_stack.Count == 1 &&
                historySession.document.components.Count == 1 && historySession.document.components[0].title == title,
                "Redo first cancels an active transformation gesture without consuming history");
            historySession.redo();
            Check(historySession.document.components.Count == 2,
                "Transformation redo remains available after canceling the gesture");
        }
        using (var selectionSession = new KiwiTransformationSession { document = KiwiTransformationExamples.create("Talking mouth") })
        {
            var firstComponent = selectionSession.document.components[0];
            selectionSession.selected.Add(firstComponent.id);
            var otherComponent = selectionSession.add_component()!;
            var otherKey = new KiwiTransformationKey { id = Guid.NewGuid().ToString("N"), state_id = otherComponent.default_state_id };
            otherComponent.keys.Add(otherKey);
            var removedKey = firstComponent.keys[0];
            selectionSession.selected.Clear();
            selectionSession.selected.Add(firstComponent.id);
            selectionSession.edit_states[firstComponent.id] = removedKey.state_id;
            selectionSession.selected_keys.Add(removedKey.id);
            selectionSession.selected_keys.Add(otherKey.id);
            selectionSession.delete_state();
            Check(selectionSession.selected_keys.Count == 1 && selectionSession.selected_keys[0] == otherKey.id &&
                selectionSession.primary()?.id == otherComponent.id,
                "Deleting a state promotes the remaining selected key's component");
            selectionSession.undo();
            Check(selectionSession.selected_keys.Count == 2 && selectionSession.selected_keys[0] == removedKey.id &&
                selectionSession.primary()?.id == firstComponent.id,
                "Undo restores the state deletion's original active selection");
            selectionSession.pixel_mask = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
            selectionSession.pixel_reference["pixel_selection_owner"] = firstComponent.id;
            selectionSession.delete_components();
            Check(selectionSession.document.component(firstComponent.id) == null &&
                selectionSession.primary()?.id == otherComponent.id && selectionSession.pixel_mask == null &&
                selectionSession.pixel_reference.Count == 0,
                "Deleting a component clears its pixel mask and promotes the remaining selected key");
            selectionSession.undo();
            Check(selectionSession.document.component(firstComponent.id) != null && selectionSession.pixel_mask != null &&
                selectionSession.pixel_reference["pixel_selection_owner"].AsString() == firstComponent.id,
                "Undo restores a deleted component and its pixel mask");
            selectionSession.select(firstComponent.id);
            Check(selectionSession.pixel_mask!=null,"Reselecting the primary component preserves its pixel mask");
            selectionSession.select(otherComponent.id);
            Check(selectionSession.pixel_mask==null&&selectionSession.pixel_reference.Count==0,
                "Selecting another primary component clears the previous component's pixel mask");
        }
        _workspace.open_source(KiwiTransformationExamples.create("Talking mouth"));
        await Settle();
        using (var selectionOperations = new TransformationWorkspaceOperations())
        {
            Session.pixel_mask = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
            Session.pixel_reference["pixel_selection_owner"] = Session.document.components[0].id;
            Session.begin();
            Session.document.components[0].title = "Pending edit";
            selectionOperations.clear_pixel_selection(_workspace);
            Check(Session.pending.Count > 0 && Session.pixel_mask != null && Session.document.components[0].title == "Pending edit",
                "Clearing a pixel selection does not commit or overwrite an unrelated edit");
            Session.cancel();
            selectionOperations.clear_pixel_selection(_workspace);
            int selectionHistory = Session.undo_stack.Count;
            selectionOperations.clear_pixel_selection(_workspace);
            Check(Session.pixel_mask == null && Session.undo_stack.Count == selectionHistory,
                "Clearing an empty pixel selection does not add undo history");
        }
        await Settle();
        var timeline = _workspace.timeline;
        var component = Session.document.components[0];
        double time = component.keys[1].time;
        var point = new Vector2((float)timeline.x(time), (float)timeline.row_y(0) + 13);
        Session.begin();
        Drag(timeline, point, point + new Vector2(25, 0));
        Check(Session.pending.Count>0 && Math.Abs(Session.document.components[0].keys[1].time-time)<.000001 &&
            _workspace.status.Text.Contains("Finish the current edit"),
            "Dragging a key preserves an unrelated edit and explains why the key did not move");
        Session.cancel();
        await Settle();
        Drag(timeline, point, point + new Vector2(25, 0));
        await Settle();
        Check(Session.document.components[0].keys[1].time > time && Session.document.validate().Length == 0,
            "Timeline drag moves and snaps the state key");
        Session.undo();
        await Settle();
        component = Session.document.components[0];
        Check(Mathf.IsEqualApprox(component.keys[1].time, time), "Timeline key movement is undoable");
        timeline.pixels_per_second = 100;
        timeline.offset = 0;
        var keyStart = new Vector2((float)timeline.x(component.keys[1].time), (float)timeline.row_y(0) + 13);
        var validMove = keyStart + new Vector2(30, 0);
        var collision = new Vector2((float)timeline.x(component.keys[2].time), keyStart.Y);
        using (var down = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = keyStart }) timeline._GuiInput(down);
        using (var move = new InputEventMouseMotion { Position = validMove, ButtonMask = MouseButtonMask.Left }) timeline._GuiInput(move);
        double lastValid = component.keys[1].time;
        using (var move = new InputEventMouseMotion { Position = collision, ButtonMask = MouseButtonMask.Left }) timeline._GuiInput(move);
        using (var up = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = collision }) timeline._GuiInput(up);
        Check(lastValid > time && Math.Abs(component.keys[1].time - lastValid) < .000001 && Session.document.validate().Length == 0,
            "Dragging onto another key keeps the last valid time instead of canceling the edit");
        Session.undo();
        await Settle();
        component = Session.document.components[0];
        Check(Math.Abs(component.keys[1].time - time) < .000001, "Undo restores a collision-limited key drag");
        using (var down = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = keyStart }) timeline._GuiInput(down);
        using (var move = new InputEventMouseMotion { Position = collision, ButtonMask = MouseButtonMask.Left }) timeline._GuiInput(move);
        var pastCollision = collision + new Vector2(30, 0);
        using (var move = new InputEventMouseMotion { Position = pastCollision, ButtonMask = MouseButtonMask.Left }) timeline._GuiInput(move);
        using (var up = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = pastCollision }) timeline._GuiInput(up);
        Check(component.keys[1].time > component.keys[2].time && Session.document.validate().Length == 0,
            "A key can be dragged past another key after crossing its time");
        Session.undo();
        await Settle();
        component = Session.document.components[0];
        var originalSession = Session;
        using (var down = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = keyStart }) timeline._GuiInput(down);
        using (var move = new InputEventMouseMotion { Position = validMove, ButtonMask = MouseButtonMask.Left }) timeline._GuiInput(move);
        var replacement = new KiwiTransformationSession();
        replacement.begin();
        timeline.session = replacement;
        Check(originalSession.pending.Count == 0 && Math.Abs(originalSession.document.components[0].keys[1].time - time) < .000001 &&
            replacement.pending.Count > 0 && timeline.drag == "" && !timeline.key_gesture_started,
            "Switching sessions cancels the original key drag without touching the replacement transaction");
        replacement.cancel();
        timeline.session = originalSession;
        component = Session.document.components[0];
        using (var down = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = keyStart }) timeline._GuiInput(down);
        using (var move = new InputEventMouseMotion { Position = validMove, ButtonMask = MouseButtonMask.Left }) timeline._GuiInput(move);
        Session.cancel();
        Session.begin();
        component = Session.document.components[0];
        using (var move = new InputEventMouseMotion { Position = validMove + new Vector2(10, 0), ButtonMask = MouseButtonMask.Left }) timeline._GuiInput(move);
        Check(Session.pending.Count > 0 && timeline.drag == "" && Math.Abs(component.keys[1].time - time) < .000001,
            "A stale timeline drag cannot change or cancel a newer edit in the same session");
        Session.cancel();
        component = Session.document.components[0];
        _workspace.duration_dialog();
        var durationDialog = _workspace.GetChildren().OfType<AcceptDialog>().Single(dialog => dialog.Title == "Animation duration");
        durationDialog.GetChildren().OfType<SpinBox>().Single().Value = .1;
        durationDialog.EmitSignal(AcceptDialog.SignalName.Confirmed);
        Check(Session.document.duration >= component.keys.Max(key => key.time) && _workspace.status.Text.Contains("preserve"),
            "Duration dialog explains when later keys prevent a shorter animation");
        Session.selected_keys.Clear();
        Session.selected_keys.Add(component.keys[1].id);
        _workspace._key_selected();
        await Settle();
        int count = Session.undo_stack.Count;
        var number = FirstNumber(_workspace.key_fields!);
        var staleDelete = _workspace.key_fields!.FindChildren("*", owned:false).OfType<Button>().Single(button=>button.Text=="⌫");
        double otherTime = component.keys[2].time;
        Session.selected_keys.Clear();Session.selected_keys.Add(component.keys[2].id);
        number.Value = Math.Min(Session.document.duration, otherTime + .1);
        int keyCount=component.keys.Count;
        staleDelete.EmitSignal(Button.SignalName.Pressed);
        Check(Math.Abs(component.keys[2].time-otherTime)<.000001 && component.keys.Count==keyCount && Session.undo_stack.Count==count,
            "Stale key controls cannot edit or delete a newly selected key");
        Session.selected_keys.Clear();Session.selected_keys.Add(component.keys[1].id);
        _workspace._key_selected();
        await Settle();
        number = FirstNumber(_workspace.key_fields!);
        Session.begin();
        number.Value = Math.Min(Session.document.duration, time + .1);
        Check(Session.pending.Count > 0 && Math.Abs(Session.document.components[0].keys[1].time-time)<.000001,
            "Typing a key time cannot commit an unrelated pending edit");
        Session.cancel();
        await Settle();
        component = Session.document.components[0];
        Session.selected_keys.Clear();Session.selected_keys.Add(component.keys[1].id);
        _workspace._key_selected();
        await Settle();
        number = FirstNumber(_workspace.key_fields!);
        number.EmitSignal("interaction_started");
        Session.cancel();
        Session.begin();
        number.EmitSignal("preview_changed",time+.1);
        number.EmitSignal("drag_committed",time+.1);
        Check(Session.pending.Count>0 && Math.Abs(Session.document.components[0].keys[1].time-time)<.000001,
            "A stale key-time drag cannot change or cancel a newer edit");
        Session.cancel();
        await Settle();
        component = Session.document.components[0];
        Session.selected_keys.Clear();Session.selected_keys.Add(component.keys[1].id);
        _workspace._key_selected();
        await Settle();
        number = FirstNumber(_workspace.key_fields!);
        count = Session.undo_stack.Count;
        number.Value = component.keys[2].time;
        await Settle();
        Check(Session.document.validate().Length == 0 && Mathf.IsEqualApprox(Session.document.components[0].keys[1].time, time)
            && Session.undo_stack.Count == count, "Inspector rejects overlapping key times without changing history");
        _workspace.edit_mode();
        await Settle();
        number = FirstNumber(_workspace.properties!);
        count = Session.undo_stack.Count;
        number._begin_drag(new Vector2(400, 400));
        number.dragging = true;
        number.EmitSignal(DragNumber.SignalName.interaction_started);
        number.drag_pixels(8, false, false);
        number.drag_pixels(-8, false, false);
        number.finish_drag();
        await Settle();
        Check(Session.pending.Count == 0 && !_workspace._number_drag && Session.undo_stack.Count == count,
            "Returning numeric drag to its original value closes the transaction");
        _workspace.seek(.2);
        await Settle();
        count = Session.undo_stack.Count;
        _workspace.time_control!.Value = .4;
        await Settle();
        Check(Session.undo_stack.Count == count && Mathf.IsEqualApprox(Session.playhead, .4), "Typing playhead time changes the view without editing the asset");
    }

    private static DragNumber FirstNumber(Node parent) => parent.FindChildren("*", owned: false).OfType<DragNumber>().First();
}
