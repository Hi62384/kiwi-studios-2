using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class ModelWorkspaceTest : Node
{
    private int _checks;
    private int _failures;
    private KiwiModelWorkspace _workspace = null!;
    private KiwiModelViewport Canvas => _workspace.canvas;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool result, string label)
    {
        _checks++;
        if (!result) _failures++;
        GD.Print(result ? "PASS " : "FAIL ", label);
    }

    private async Task Settle()
    {
        for (int frame = 0; frame < 4; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private void Click(Vector2 point, bool pressed = true)
    {
        var position = Canvas.GetGlobalTransformWithCanvas() * point;
        using var input = new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left, Pressed = pressed, Position = position, GlobalPosition = position
        };
        GetTree().Root.PushInput(input, true);
    }

    private void Drag(Vector2 point)
    {
        var position = Canvas.GetGlobalTransformWithCanvas() * point;
        using var input = new InputEventMouseMotion { Position = position, GlobalPosition = position, ButtonMask = MouseButtonMask.Left };
        GetTree().Root.PushInput(input, true);
    }

    private void Press(Key key, bool control = false)
    {
        using var down = new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = true, CtrlPressed = control };
        GetTree().Root.PushInput(down, true);
        using var up = (InputEventKey)down.Duplicate();
        up.Pressed = false;
        GetTree().Root.PushInput(up, true);
    }

    private async Task Capture(string name)
    {
        if (DisplayServer.GetName() == "headless")
            return;
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        const string directory = "res://.godot/verification/model_workspace";
        DirAccess.MakeDirRecursiveAbsolute(directory);
        using var image = GetTree().Root.GetTexture().GetImage();
        Check(image.SavePng(directory.PathJoin(name + ".png")) == Error.Ok, "Native screenshot " + name);
    }

    private async Task<Variant> Resolve(Variant result)
    {
        if (result.VariantType != Variant.Type.Signal) return result;
        var signal = result.AsSignal();
        return (await ToSignal(signal.Owner, signal.Name))[0];
    }

    private async void Run()
    {
        string path = $"user://model_table_{ActorData.new_id()}.tres";
        try
        {
            GetTree().Root.Size = new Vector2I(1440, 960);
            GetTree().Root.GuiEmbedSubwindows = true;
            _workspace = new KiwiModelWorkspace();
            AddChild(_workspace);
            _workspace.open_source(new KiwiModelDocument());
            await Settle();
            Check(Canvas.Size.X > GetTree().Root.Size.X * .5f, "Viewport occupies most of the modeling workspace");
            await EditViewport();
            await BuildFixtures(path);
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            _workspace?.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            DirAccess.RemoveAbsolute(path);
            GD.Print($"MODEL_WORKSPACE checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private async Task EditViewport()
    {
        var session = _workspace.session;
        var box = session.add("Box");
        Canvas.frame();
        await Settle();
        var center = Canvas.project(Vector3.Zero);
        session.select("");
        Click(center);
        Click(center, false);
        Check(session.primary()?.id == box.id, "Viewport click selects actual model geometry");
        await Settle();
        Check(_workspace.FindChildren("*", "OptionButton", owned: false).OfType<OptionButton>()
            .Any(option => option.ItemCount == 4 && option.GetItemText(0) == "Structure: off" && option.GetItemText(3) == "Animated support"),
            "Model inspector shows the complete structural-role options");
        var handles = Canvas.geometry();
        var original = session.primary()!.transform;
        var ends = handles["ends"].AsVector2Array();
        var axes = handles["axes"].AsGodotArray();
        Vector2 handle = ends[0];
        Vector3 target = handles["pivot"].AsVector3() + axes[0].AsVector3() * (handles["length"].AsSingle() * 1.5f);
        Click(handle);
        Drag(Canvas.project(target));
        Click(handle, false);
        Check(session.primary()!.transform.Origin.X > original.Origin.X, "Visible move handle transforms the component");
        Press(Key.Z, true);
        Check(session.primary()!.transform.IsEqualApprox(original), "One undo restores the complete drag");
        Press(Key.Key4);
        Canvas.set_view("Front");
        await Settle();
        center = Canvas.project(Vector3.Zero);
        Click(center);
        Click(center, false);
        Check(session.mode == "Face" && session.elements.Length == 1, "Face selection uses ray-triangle geometry");
        Canvas.begin_extrusion(center);
        Canvas.update_extrusion(center + new Vector2(0, -40));
        Canvas.finish_extrusion();
        Check(session.primary()!.mesh!.faces.Count == 10, "Direct push/pull adds editable side faces");
        Press(Key.Z, true);
        Check(session.primary()!.mesh!.faces.Count == 6, "One undo restores push/pull topology");
        Canvas.begin_extrusion(center);
        Canvas.update_extrusion(center + new Vector2(0, -20));
        Canvas.finish_extrusion(true);
        Check(session.primary()!.mesh!.faces.Count == 6, "Cancel restores extrusion without changing history");
        await Capture("face_editing");
    }

    private async Task BuildFixtures(string path)
    {
        var session = new KiwiModelSession();
        _workspace.open_source(new KiwiModelDocument(), new Settings { ["session"] = session });
        session.mode = "Object";
        var top = session.add("Box", new Settings { ["size"] = new Vector3(4, .25f, 2) }, new Vector3(0, 1.5f, 0));
        top.title = "Tabletop";
        top.mesh = KiwiModelGeometry.bevel(top.mesh!, Array.Empty<int>(), .025);
        top.generator = "";
        foreach (float x in new[] { -1.7f, 1.7f })
        foreach (float z in new[] { -.7f, .7f })
            session.add("Box", new Settings { ["size"] = new Vector3(.2f, 1.4f, .2f) }, new Vector3(x, .7f, z)).title = "Leg";
        Check(session.document.components.Count == 5 && top.mesh?.validate().Length == 0, "Table has a beveled top and four editable legs");
        Canvas.yaw = .65;
        Canvas.pitch = -.35;
        Canvas.camera.Projection = Camera3D.ProjectionType.Perspective;
        Canvas.frame(true);
        await Settle();
        Check((await Resolve(_workspace.save_to(path))).AsInt32() == (int)Error.Ok, "Editable table saves with workspace state");
        using var reopened = KiwiModelImport.load_document(path);
        Check(reopened.components.Count == 5 && reopened.components[0].mesh?.faces.Count > 6 && reopened.workspace_state.ContainsKey("view"),
            "Reopening preserves model geometry and view state");
        await Capture("table");

        using var housing = KiwiModelPrimitives.box(new Vector3(2, 2, 2));
        using var cutter = KiwiModelPrimitives.create("Cylinder", new Settings { ["radius"] = .3, ["height"] = 4.0, ["segments"] = 16 });
        var result = await Resolve(KiwiModelImport.boolean(Canvas.world, housing, cutter, Transform3D.Identity, (int)CsgShape3D.OperationEnum.Subtraction));
        using var cut = result.As<KiwiModelMesh>();
        Check(cut?.validate().Length == 0, "Boolean subtraction produces editable polygon data");
        if (cut != null)
        {
            using var rendered = cut.render_mesh();
            using var triangles = rendered.GenerateTriangleMesh();
            Check(triangles.IntersectRay(new Vector3(0, 4, 0), Vector3.Down).Count == 0, "Cylinder subtraction cuts an actual through-hole");
            Check(triangles.IntersectRay(new Vector3(.8f, 4, .8f), Vector3.Down).Count > 0, "Subtraction preserves the housing outside the hole");
        }
        var gear = session.add("Gear", new Settings { ["teeth"] = 12, ["hole"] = .12 }, new Vector3(3, 1, 0));
        gear.modifiers.Add(new Settings { ["type"] = "Linear array", ["axis"] = 2, ["count"] = 3, ["amount"] = 1.5 });
        using var evaluated = KiwiModelModifiers.evaluate(gear);
        Check(evaluated.faces.Count == gear.mesh!.faces.Count * 3, "Mechanical arrays retain an editable source");
        var body = session.add("Sphere", new Settings { ["segments"] = 12 });
        body.modifiers.Add(new Settings { ["type"] = "Mirror", ["axis"] = 0 });
        Vector3[] original = (Vector3[])body.mesh!.vertices.Clone();
        body.mesh = KiwiModelGeometry.smooth_mesh(body.mesh, .2);
        Check(body.mesh.validate().Length == 0 && !body.mesh.vertices.SequenceEqual(original), "Organic smoothing preserves valid editable topology");
        session.add("Box", new Settings { ["size"] = new Vector3(4, 3, .3f) });
        session.mode = "Face";
        session.elements = new[] { 1 };
        Check(session.edit_mesh("Inset", .1).Length == 0 && session.edit_mesh("Extrude", -.1).Length == 0,
            "Room workflow supports inset and recessed wall geometry");
        await Capture("assemblies");
    }
}
