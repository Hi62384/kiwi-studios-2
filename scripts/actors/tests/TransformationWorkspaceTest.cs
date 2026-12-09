using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class TransformationWorkspaceTest : Node
{
    private int _checks;
    private int _failures;
    private KiwiTransformationWorkspace _workspace = null!;
    private KiwiTransformationCanvas Canvas => _workspace.canvas;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool result, string label)
    {
        _checks++;
        if (!result) _failures++;
        GD.Print(result ? "PASS " : "FAIL ", label);
    }

    private async Task Settle()
    {
        for (int frame = 0; frame < 7; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private void Click(Vector2 point, bool pressed)
    {
        var position = Canvas.GetGlobalTransformWithCanvas() * point;
        using var input = new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left, Pressed = pressed, Position = position, GlobalPosition = position
        };
        GetTree().Root.PushInput(input, true);
    }

    private void Drag(Vector2 point, Vector2 delta)
    {
        Click(point, true);
        var position = Canvas.GetGlobalTransformWithCanvas() * (point + delta);
        using var input = new InputEventMouseMotion { ButtonMask = MouseButtonMask.Left, Position = position, GlobalPosition = position };
        GetTree().Root.PushInput(input, true);
        Click(point + delta, false);
    }

    private static byte[] Pixels(KiwiTransformationState state)
    {
        using var image = state.artwork!.texture!.GetImage();
        return image.GetData();
    }

    private async Task<Variant> Resolve(Variant result)
    {
        if (result.VariantType != Variant.Type.Signal) return result;
        var signal = result.AsSignal();
        return (await ToSignal(signal.Owner, signal.Name))[0];
    }

    private async void Run()
    {
        string path = $"user://transform_workspace_{ActorData.new_id()}.tres";
        try
        {
            if (DisplayServer.GetName() == "headless")
                throw new InvalidOperationException("The Transformation workspace fixture requires a graphics display.");
            GetTree().Root.Size = new Vector2I(1440, 960);
            GetTree().Root.GuiEmbedSubwindows = true;
            _workspace = new KiwiTransformationWorkspace();
            AddChild(_workspace);
            await Settle();
            await Draw();
            await AnimateAndSave(path);
            await MultiComponentStateChange();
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
            DirAccess.RemoveAbsolute(path);
            GD.Print($"TRANSFORMATION_WORKSPACE checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private async Task MultiComponentStateChange()
    {
        var document=KiwiTransformationImage2D.blank(new Vector2I(80,60));
        var first=document.components[0];first.title="First";
        var target=first.states[0].copy_state(true);target.title="Open";first.states.Add(target);
        first.keys.Add(new KiwiTransformationKey { id=ActorData.new_id(),time=0,state_id=first.states[0].id });
        var second=first.copy_component(true);second.title="Second";second.states.RemoveAt(1);
        document.components.Add(second);
        _workspace.open_source(document);await Settle();
        var session=_workspace.session;
        first=session.document.components[0];second=session.document.components[1];
        string firstKey=first.keys[0].id,secondKey=second.keys[0].id;
        session.selected_keys.Clear();session.selected_keys.Add(firstKey);session.selected_keys.Add(secondKey);
        _workspace._key_selected();await Settle();
        OptionButton Picker()=>_workspace.key_fields!.FindChildren("*","OptionButton",owned:false).OfType<OptionButton>().First();
        void ChooseOpen()
        {
            var picker=Picker();
            int index=Enumerable.Range(0,picker.ItemCount).First(i=>picker.GetItemText(i)=="Open");
            picker.Select(index);picker.EmitSignal(OptionButton.SignalName.ItemSelected,index);
        }
        string oldFirst=first.keys[0].state_id,oldSecond=second.keys[0].state_id;
        int history=session.undo_stack.Count;
        ChooseOpen();await Settle();
        Check(first.keys[0].state_id==oldFirst&&second.keys[0].state_id==oldSecond&&session.undo_stack.Count==history&&
            _workspace.status.Text.Contains("Second",StringComparison.Ordinal),
            "A multi-component state change reports incompatible components without partial edits");
        session.begin();var matching=second.states[0].copy_state(true);matching.title="Open";second.states.Add(matching);session.commit("Add matching state");
        await Settle();_workspace._key_selected();await Settle();
        ChooseOpen();await Settle();
        Check(first.keys[0].state_id==target.id&&second.keys[0].state_id==matching.id,
            "A multi-component state change updates every selected key when each state matches");
        session.undo();await Settle();
        Check(session.document.components[0].keys[0].state_id==oldFirst&&session.document.components[1].keys[0].state_id==oldSecond,
            "Undo restores all keys from a multi-component state change");
    }

    private async Task Draw()
    {
        _workspace.open_source(KiwiTransformationImage2D.blank(new Vector2I(320, 240)));
        Canvas.fit();
        await Settle();
        var session = _workspace.session;
        byte[] blank = Pixels(session.active_state()!);
        await Resolve(_workspace.set_tool("brush"));
        Canvas.color = new Color("ef4269");
        Canvas.brush_size = 12;
        int before = session.undo_stack.Count;
        Drag(Canvas.origin() + new Vector2(120, 100) * (float)Canvas.zoom, new Vector2(80, 15));
        await Settle();
        Check(!Pixels(session.active_state()!).SequenceEqual(blank), "Native mouse drawing updates the current state");
        Check(session.undo_stack.Count == before + 1, "A continuous brush stroke commits exactly one action");
        session.undo();
        await Settle();
        Check(Pixels(session.active_state()!).SequenceEqual(blank), "Brush undo restores the exact blank artwork");
        session.redo();
        await Settle();
        var painted = session.active_state()!;
        var texture = painted.artwork!.texture;
        var state = session.add_state()!;
        _workspace.edit_mode();
        await Settle();
        Canvas.color = new Color("57cbd1");
        Drag(Canvas.origin() + new Vector2(100, 140) * (float)Canvas.zoom, new Vector2(100, 0));
        await Settle();
        Check(painted.artwork.texture == texture && state.artwork!.texture != texture, "Drawing a separate state leaves the previous texture intact");
        await Resolve(_workspace.set_tool("move"));
        await Settle();
        var position = session.active_state()!.artwork!.position;
        var point = Canvas.origin() + Canvas.selection_bounds().GetCenter() * (float)Canvas.zoom;
        Drag(point, new Vector2(35, 20));
        await Settle();
        Check(session.active_state()!.artwork!.position != position, "Moving changes the current state transform");
        session.undo();
        await Settle();
        Check(session.active_state()!.artwork!.position.IsEqualApprox(position), "Undo restores the state position");
    }

    private async Task AnimateAndSave(string path)
    {
        _workspace.open_source(KiwiTransformationExamples.create("Talking mouth"));
        await Settle();
        _workspace.seek(.3);
        await Settle();
        var renderer = _workspace.animation_renderer;
        var cache = renderer.cache;
        for (int frame = 0; frame < 120 && (cache.analysis_count == 0 || cache.worker != null || cache.requests.Count > 0); frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await Settle();
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var image = renderer.texture().GetImage();
        Check(image.GetUsedRect().HasArea(), "GPU renderer displays animated artwork");
        long analyses = cache.analysis_count;
        string id = _workspace.session.document.components[0].id;
        var view = renderer.views[id].AsGodotDictionary()["node"].As<MeshInstance2D>();
        ulong mesh = view.Mesh.GetInstanceId();
        _workspace.seek(.36);
        await Settle();
        Check(cache.analysis_count == analyses, "Scrubbing reuses morph correspondence");
        Check(view.Mesh.GetInstanceId() == mesh, "Playback updates uniforms and retains the deformation mesh");
        Check(Canvas.previewing && !_workspace.playing, "Scrubbing uses a non-destructive preview");
        _workspace.toggle_play();
        await Settle();
        Check(_workspace.playing && _workspace.session.playhead > .36, "Play advances the playhead");
        _workspace.toggle_play();
        double time = _workspace.session.playhead;
        await Settle();
        Check(Mathf.IsEqualApprox(_workspace.session.playhead, time), "Pause freezes the playhead");
        Check((await Resolve(_workspace.save_to(path))).AsInt32() == (int)Error.Ok, "Native editable asset saves");
        var session = _workspace.session;
        var state = _workspace.capture_state();
        _workspace.open_source(KiwiTransformationImage2D.blank());
        _workspace.open_source(path, state);
        await Settle();
        Check(_workspace.session == session && _workspace.session.document.components[0].states.Count == 4, "Tab capture preserves state and session");
        _workspace.open_source(path);
        await Settle();
        Check(_workspace.session.document.components[0].states.Count == 4 && _workspace.session.document.validate().Length == 0,
            "Reopening retains drawings and animation");
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var screenshot = GetTree().Root.GetTexture().GetImage();
        if (TransformationTestScreenshots.Save(screenshot,"transformation_workspace.png") != Error.Ok)
            throw new InvalidOperationException("Could not save the workspace screenshot.");
        var malformed = KiwiTransformationImage2D.blank(new Vector2I(80, 60));
        malformed.workspace_state = new Settings
        {
            ["selected"] = new GArray { 47, "missing" }, ["states"] = "broken", ["zoom"] = double.NaN, ["pan"] = "broken",
            ["time"] = double.PositiveInfinity, ["timeline_zoom"] = 0, ["timeline_y"] = -100,
            ["loop"]="broken",["tool"]="broken",["timeline_x"]=double.NegativeInfinity
        };
        Check(_workspace.open_source(malformed), "Invalid view metadata leaves valid artwork intact");
        await Settle();
        Check(_workspace.session.primary()!=null&&_workspace.session.active_state()!=null&&_workspace.session.selected.Count==1,
            "Malformed saved component IDs fall back to an editable drawing");
        Check(Math.Abs(Canvas.zoom-.7)<.0001&&Canvas.pan==Vector2.Zero&&Canvas.tool=="move"&&_workspace.loop,
            "Malformed view settings restore usable canvas and playback defaults");
        Check(_workspace.session.playhead==0&&_workspace.timeline.vertical==0&&_workspace.timeline.offset==0&&
            Math.Abs(_workspace.timeline.pixels_per_second-150)<.0001,
            "Malformed timeline settings restore a usable playhead, scroll and zoom");
        malformed.workspace_state=new Settings {["selected"]=System.Array.Empty<string>()};
        Check(_workspace.open_source(malformed),"An explicitly empty selection is valid workspace metadata");
        await Settle();
        Check(_workspace.session.primary()==null&&_workspace.session.selected.Count==0,
            "An intentional empty component selection survives opening the workspace");
    }
}
