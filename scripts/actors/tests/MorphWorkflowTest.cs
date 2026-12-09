using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class MorphWorkflowTest : Node
{
    [Export] public bool EditorControls { get; set; }
    private KiwiTransformationWorkspace _workspace = null!;
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string title)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", title);
    }

    private async Task Frames(int count = 7)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task<Variant> Resolve(Variant operation)
    {
        if (operation.VariantType != Variant.Type.Signal) return operation;
        var signal = operation.AsSignal();
        var arguments = await ToSignal(signal.Owner, signal.Name);
        return arguments.Length == 1 ? arguments[0] : default;
    }

    private async void Run()
    {
        try
        {
            if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("A native viewport is required.");
            GetTree().Root.Size = new Vector2I(1440, 960);
            GetTree().Root.GuiEmbedSubwindows = true;
            _workspace = new KiwiTransformationWorkspace();
            AddChild(_workspace);
            await Frames();
            if (EditorControls) await Controls();
            else await Transfers();
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        _workspace?.QueueFree();
        for (int i = 0; i < 3; i++)
        {
            await Frames(1);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"MORPH_WORKFLOW editor={EditorControls} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task<Image> Capture(double time)
    {
        _workspace.seek(time);
        await Frames();
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        return _workspace.animation_renderer.texture().GetImage();
    }

    private async Task<bool> Matches(double time, Image expected)
    {
        using var image = await Capture(time);
        return image.GetData().SequenceEqual(expected.GetData());
    }

    private async Task Transfers()
    {
        var dimensions = new Vector2I(128, 128);
        using var document = KiwiTransformationImage2D.blank(dimensions);
        var item = document.components[0];
        using var image = Image.CreateEmpty(128, 128, false, Image.Format.Rgba8);
        image.Fill(Colors.Transparent);
        image.FillRect(new Rect2I(20, 25, 80, 70), new Color(0.8f, 0.2f, 0.4f, 0.7f));
        item.states[0].artwork!.texture = ImageTexture.CreateFromImage(image);
        item.states[0].artwork!.opacity = 0.7;
        _workspace.open_source(document);
        var session = _workspace.session;
        string sourceId = session.primary()!.id;
        using var source = session.active_state()!.artwork!.texture!.GetImage();
        byte[] original = source.GetData();
        using var before = await Capture(0.4);
        using var mask = Image.CreateEmpty(128, 128, false, Image.Format.Rgba8);
        mask.Fill(Colors.Transparent);
        mask.FillRect(new Rect2I(60, 0, 68, 128), new Color(1, 1, 1, 0.5f));
        session.playhead = 0.5;
        Check(KiwiMorphComponentEvents.detach(session, mask).Length == 0, "Detaching creates a timed region transfer");
        using var retained = session.document.component(sourceId)!.states[0].artwork!.texture!.GetImage();
        Check(retained.GetData().SequenceEqual(original), "Fractional region transfer preserves the original RGBA data");
        string childId = session.primary()!.id;
        using var after = await Capture(0.5);
        Color initialPixel = before.GetPixel(80, 60), transferred = after.GetPixel(80, 60);
        Check(Math.Abs(initialPixel.A - transferred.A) < 0.015 && Math.Abs(initialPixel.R - transferred.R) < 0.015,
            "Fractional split masks preserve the composite including opacity");
        Check(await Matches(0.4, before), "The detached component stays absent before the event");
        session.action("Move detached component", Callable.From(() =>
        {
            var artwork = session.primary()!.states[0].artwork!;
            artwork.position += Vector2.Right * 20;
        }));
        Check(!await Matches(0.6, after), "The detached region transforms independently");
        session.undo();
        await Frames();
        Check(await Matches(0.6, after), "Detached movement supports exact undo");
        Check(await Matches(0.2, before) && await Matches(0.6, after), "Backward and forward scrubbing reproduces the transfer");
        Check(session.document.validate().Length == 0, "Timed split references validate");
        session.selected.Clear();session.selected.Add(sourceId);session.playhead=.25;
        string overlap=KiwiMorphComponentEvents.detach(session,mask);
        Check(overlap.Contains("overlap",StringComparison.OrdinalIgnoreCase)&&session.document.component_events.Count==1,
            "An earlier split cannot duplicate pixels already reserved by a later transfer");
        using(var lowResolution=Image.CreateEmpty(2,1,false,Image.Format.Rgba8))
        using(var softEdge=Image.CreateEmpty(128,128,false,Image.Format.Rgba8))
        {
            lowResolution.Fill(Colors.Transparent);
            lowResolution.SetPixel(1,0,Colors.White);
            softEdge.Fill(Colors.Transparent);
            softEdge.FillRect(new Rect2I(40,30,4,4),Colors.White);
            var transfer=session.document.component_events[0];
            var savedMask=transfer["mask"];
            transfer["mask"]=ImageTexture.CreateFromImage(lowResolution);
            string softOverlap=KiwiMorphComponentEvents.detach(session,softEdge);
            transfer["mask"]=savedMask;
            Check(softOverlap.Contains("overlap",StringComparison.OrdinalIgnoreCase)&&session.document.component_events.Count==1,
                "Split overlap checks include linearly filtered edges from differently sized masks");
        }
        using(var separate=Image.CreateEmpty(128,128,false,Image.Format.Rgba8))
        {
            separate.Fill(Colors.Transparent);
            separate.FillRect(new Rect2I(20,25,20,70),Colors.White);
            Check(KiwiMorphComponentEvents.detach(session,separate).Length==0&&session.document.component_events.Count==2,
                "A separate region can be detached before an existing later transfer");
            session.undo();
        }
        session.selected.Clear();session.selected.Add(childId);
        const string path = "user://Morph Transfers.tres";
        try
        {
            Check((await Resolve(_workspace.save_to(path))).AsInt32() == (int)Error.Ok, "Native save persists split masks and event times");
            _workspace.open_source(path);
            session = _workspace.session;
            Check(session.document.component_events.Count == 1 && await Matches(0.6, after), "Reopening reproduces identical transferred pixels");
            session.selected = new Godot.Collections.Array<string> { sourceId, childId };
            session.playhead = 0.8;
            await Resolve(_workspace.merge_at_playhead());
            await Frames();
            var events = session.document.component_events;
            Check(events.Count == 2 && events[1]["kind"].AsString() == "Merge", "Adjacent components merge at the playhead");
            using var merged = await Capture(0.8);
            Check(Math.Abs(merged.GetPixel(80, 60).A - transferred.A) < 0.015, "Merging preserves opacity at the boundary");
            Check(await Matches(0.7, after), "Merging preserves the earlier split animation");
            session.undo();
            await Frames();
            Check(session.document.component_events.Count == 1 && session.document.components.Count == 2, "One undo removes only the merge");
            session.redo();
            await Frames();
            Check(session.document.validate().Length == 0, "Redo restores the valid merge event");
            string invalid = KiwiMorphComponentEvents.merge(session, new[] { sourceId, childId }, merged, 0.1);
            Check(invalid.Length > 0 && session.document.validate().Length == 0, "A transfer before its source exists is rejected");
            using var malformed = session.document.snapshot();
            var coverage = ImageTexture.CreateFromImage(mask);
            Settings Split(string id, string from, string to) => new()
            {
                ["id"] = id, ["kind"] = "Split", ["time"] = 0.0, ["sources"] = new[] { from }, ["target"] = to, ["mask"] = coverage
            };
            malformed.component_events = new Godot.Collections.Array<Settings> { Split("a", sourceId, childId), Split("b", childId, sourceId) };
            Check(malformed.validate().Contains("Cyclic component transfers are not valid."), "Cyclic transfers are rejected before rendering");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private async Task Controls()
    {
        _workspace.open_source(KiwiTransformationExamples.create("Talking mouth"));
        var session = _workspace.session;
        session.selected_keys.Add(session.document.components[0].keys[0].id);
        _workspace._key_selected();
        await Frames();
        static Button Find(Node root, string text) => root.FindChildren("*", "Button", owned: false)
            .OfType<Button>().First(item => item.Text == text && !item.IsQueuedForDeletion());
        static void Click(Node root, string text) => Find(root, text).EmitSignal(BaseButton.SignalName.Pressed);
        _workspace.morph_options();
        await Frames();
        var popup = _workspace.GetNode<PopupPanel>("MorphOptions");
        Check(popup.Visible && popup.Size.Y < 400, "Basic settings open compactly with advanced controls collapsed");
        Find(popup, "Advanced correspondence and appearance").ButtonPressed = true;
        await Frames();
        Check(popup.Position.Y >= 0 && popup.Position.Y + popup.Size.Y <= GetTree().Root.Size.Y, "Expanded settings stay inside the window");
        Click(popup, "Done");
        await Frames();
        session.document.components[0].keys[0].mode="Auto Morph";
        _workspace.curve_dialog();
        await Frames();
        popup = _workspace.GetChildren().OfType<PopupPanel>().Last(panel => panel.Visible);
        double Progress(double time) => session.document.components[0].keys[0].progress(time);
        var graph=popup.FindChildren("*","Control",owned:false).OfType<ActorValueCurve>().First();
        Check(Math.Abs(graph.curve!.Sample(.25f)-Progress(.25))<.001,
            "The default timing graph matches linear Auto Morph playback");
        var picker = popup.FindChildren("*", "OptionButton", owned: false).OfType<OptionButton>().First();
        void Template(int index)
        {
            picker.Select(index);
            picker.EmitSignal(OptionButton.SignalName.ItemSelected, index);
        }
        Template(0);
        Check(Mathf.IsEqualApprox(Progress(0.25), 0.25), "Linear overrides the default morph progress");
        Template(1);
        Check(Progress(0.5) > 0.7, "Positive ease adjustment rounds the curve toward its end");
        var parameter = popup.FindChildren("*", "SpinBox", owned: false).OfType<SpinBox>().First();
        parameter.Value = -1;
        Check(Progress(0.5) < 0.3, "Negative ease adjustment rounds the curve toward its start");
        Click(popup, "Done");
        await Frames();
        session.document.components[0].keys[0].mode="Step";
        _workspace.curve_dialog();await Frames();
        popup=_workspace.GetChildren().OfType<PopupPanel>().Last(panel=>panel.Visible);
        graph=popup.FindChildren("*","Control",owned:false).OfType<ActorValueCurve>().First();
        var stepPicker=popup.FindChildren("*","OptionButton",owned:false).OfType<OptionButton>().First();
        var stepParameter=popup.FindChildren("*","SpinBox",owned:false).OfType<SpinBox>().First();
        Check(graph.stepped&&!graph.editable&&stepPicker.Disabled&&!stepParameter.Editable,
            "A step transition displays its hold timing and explains why easing is unavailable");
        Click(popup,"Done");await Frames();
        session.document.components[0].keys[0].mode="Auto Morph";
        var morphCache=_workspace.animation_renderer.cache;
        int preparedListeners=morphCache.GetSignalConnectionList("prepared").Count;
        _workspace.match_dialog();
        await Frames();
        var matcher = _workspace.GetChildren().OfType<KiwiTransformationMatchEditor>().Last();
        var surface = (TransformationMatchSurface)matcher.surface!;
        Check(morphCache.GetSignalConnectionList("prepared").Count==preparedListeners+1,
            "Correspondence views refresh when live artwork preparation finishes");
        var center = Vector2.One * 0.5f;
        Vector2 Place(int index, Vector2 uv)
        {
            var area = surface.rect(index);
            return area.Position + uv * area.Size;
        }
        void Point(int side, Vector2 uv, bool pressed)
        {
            using var eventArgs = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = pressed, Position = Place(side, uv) };
            surface._GuiInput(eventArgs);
        }
        void Pair(Vector2 from, Vector2 to)
        {
            Point(0, from, true);
            Point(0, from, false);
            Point(1, to, true);
            Point(1, to, false);
        }
        void Drag(Vector2 from, Vector2 to)
        {
            Point(1, from, true);
            using var eventArgs = new InputEventMouseMotion { Position = Place(1, to) };
            surface._GuiInput(eventArgs);
            Point(1, to, false);
        }
        KiwiTransformationKey Key() => matcher.key()!;
        int count = session.undo_stack.Count;
        Pair(center, new Vector2(0.5f, 0.52f));
        await Frames();
        Check(Key().points_a.Length == 1 && Key().points_b.Length == 1 && session.undo_stack.Count == count + 1,
            "Pairing features persists one undoable correspondence");
        Vector2 previous = Key().points_b[0];
        Drag(previous, new Vector2(0.52f, 0.54f));
        await Frames();
        Check(Key().points_b[0] != previous && session.undo_stack.Count == count + 2, "Dragging a correspondence commits once");
        Vector2 savedSource=Key().points_a[0],savedDestination=Key().points_b[0];
        Click(matcher, "Unpair");
        Check(Key().points_a.Length==1&&Key().points_a[0]==savedSource&&
            Key().points_b[0]==savedDestination&&Key().points_paired.Length==1&&Key().points_paired[0]==0&&
            Key().paired_points_a().Length==0&&Key().paired_points_b().Length==0&&session.undo_stack.Count==count+3,
            "Unpair retains editable markers but removes their influence in one undo action");
        Drag(savedDestination,center);
        await Frames();
        Check(Key().points_b[0].DistanceTo(center)<.0001f&&Key().paired_points_b().Length==0,
            "Muted destination markers remain editable without steering the morph");
        Click(matcher,"Pair");
        Check(Key().paired_points_a().Length==1&&Key().paired_points_b().Length==1&&
            Key().paired_points_b()[0].DistanceTo(center)<.0001f,
            "Pair reactivates the edited correspondence");
        var beforeClick=session.document;
        count=session.undo_stack.Count;
        Point(1,center,true);Point(1,center,false);
        Check(session.document==beforeClick&&session.undo_stack.Count==count&&session.pending.Count==0,
            "Selecting an existing marker without moving it does not replace the document or add history");
        Find(matcher, "Overlays").ButtonPressed = false;
        await Frames();
        Check(!matcher.overlays, "Comparison overlays can hide while retaining authoring data");
        Click(matcher, "Reset automatic");
        Check(Key().points_a.Length == 0 && Key().mode == "Auto Morph", "Reset removes corrections and restores automatic evaluation");
        session.undo();
        await Frames();
        Check(Key().points_a.Length==1&&Key().paired_points_a().Length==1,"Undo restores the active manual correction");
        Find(matcher, "Overlays").ButtonPressed = true;
        Pair(new Vector2(0.3f, 0.5f), new Vector2(0.35f, 0.5f));
        Vector2 retained = Key().points_b[1];
        count = session.undo_stack.Count;
        Drag(retained, Key().points_b[0]);
        await Frames();
        Check(Key().points_b[1] == retained && session.document.validate().Length == 0 && session.undo_stack.Count == count,
            "Conflicting marker movement rejects the edit without creating history");
        Point(1,retained,true);Point(1,retained,false);
        Click(matcher,"Unpair");
        Drag(retained,Key().points_b[0]);
        await Frames();
        count=session.undo_stack.Count;
        Check(Key().points_paired[1]==0&&Key().points_b[1].DistanceTo(Key().points_b[0])<.0001f&&
            session.document.validate().Length==0,"Muted markers may overlap without invalidating a transition");
        Click(matcher,"Pair");
        Check(Key().points_paired[1]==0&&session.undo_stack.Count==count&&session.pending.Count==0&&
            session.document.validate().Length==0,"Re-pairing conflicting muted markers rejects the edit without history");
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var capture = GetTree().Root.GetTexture().GetImage();
        capture.SavePng("user://advanced_morph_editor.png");
        matcher.Hide();
        await Frames();
        Check(morphCache.GetSignalConnectionList("prepared").Count==preparedListeners,
            "Closing correspondence editing releases the live-artwork listener");
        Check(session.pending.Count == 0, "Closing correspondence editing leaves no pending action");
    }
}
