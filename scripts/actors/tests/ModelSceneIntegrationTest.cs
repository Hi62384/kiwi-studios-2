using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class ModelSceneIntegrationTest : Node
{
    private int _checks;
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool result, string label)
    {
        _checks++;
        if (!result) _failures++;
        GD.Print(result ? "PASS " : "FAIL ", label);
    }

    private async Task Settle(int frames = 5)
    {
        for (int frame = 0; frame < frames; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task<Variant> Resolve(Variant result)
    {
        if (result.VariantType != Variant.Type.Signal) return result;
        var signal = result.AsSignal();
        return (await ToSignal(signal.Owner, signal.Name))[0];
    }

    private static float Width(ActorTimelineEditor timeline, string clipId)
    {
        var actor = timeline._runtime_for_clip(clipId);
        return actor?.FindChildren("*", "MeshInstance3D", owned: false).OfType<MeshInstance3D>()
            .FirstOrDefault()?.Mesh?.GetAabb().Size.X ?? -1;
    }

    private async void Run()
    {
        string folder = ProjectSettings.GlobalizePath($"user://model_project_{ActorData.new_id()}");
        Node? main = null;
        try
        {
            var root = GetTree().Root;
            root.Size = new Vector2I(1440, 1000);
            root.GuiEmbedSubwindows = true;
            DirAccess.MakeDirRecursiveAbsolute(folder.PathJoin(".proj/.trash"));
            var project = Project.create("Model integration");
            string projectPath = folder.PathJoin(".proj/Project.tres");
            if (ResourceSaver.Save(project, projectPath) != Error.Ok)
                throw new InvalidOperationException("Could not save the test project.");
            project.TakeOverPath(projectPath);
            StaticData.set_loaded_project(project);
            main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
            AddChild(main);
            await Settle(10);
            var tabs = GetTree().GetFirstNodeInGroup("actor_scene_tabs") as ActorSceneTabs
                ?? throw new InvalidOperationException("Scene tabs did not initialize.");
            tabs.new_model();
            await Settle();
            var model = tabs.model_workspace as KiwiModelWorkspace ?? throw new InvalidOperationException("No modeling workspace.");
            var timeline = tabs.timeline as ActorTimelineEditor ?? throw new InvalidOperationException("No scene timeline.");
            Check(model.Visible && tabs.scene_workspace?.Visible == false && tabs.documents[^1]["type"].AsString() == "model",
                "New model tab shows the modeling workspace");
            await CheckPreview(model);
            await CheckSharedFiles(folder, tabs, model, timeline);
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            main?.QueueFree();
            await Settle(2);
            StaticData.set_loaded_project(null);
            GD.Print($"MODEL_SCENE_INTEGRATION checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private async Task CheckPreview(KiwiModelWorkspace model)
    {
        model.session.add("Box");
        model.session.mode = "Face";
        model.session.elements = new[] { 0 };
        await Settle();
        int historyCount = model.session._undo.Count;
        long revision = model.session.revision;
        model._operation_dialog("Inset");
        await Settle();
        var popup = model.GetNode<PopupPanel>("GeometryOperation");
        Check(model.session.primary()!.mesh!.faces.Count == 10, "Inset dialog previews real geometry");
        ((DragNumber)popup.FindChild("Distance", owned: false)).Value = .15;
        await Settle();
        Check(model.session._undo.Count == historyCount && model.session.revision == revision,
            "Numeric previews leave history and dirty revision untouched");
        popup.Hide();
        await Settle();
        Check(model.session.primary()!.mesh!.faces.Count == 6, "Cancel restores the source mesh");
        model._operation_dialog("Inset");
        await Settle();
        popup = model.GetNode<PopupPanel>("GeometryOperation");
        popup.FindChildren("*", "Button", owned: false).OfType<Button>().First(button => button.Text == "Apply")
            .EmitSignal(BaseButton.SignalName.Pressed);
        await Settle();
        Check(model.session.primary()!.mesh!.faces.Count == 10 && model.session._undo.Count == historyCount + 1,
            "Apply commits pending geometry as a single edit");
        model.session.undo();
        Check(model.session.primary()!.mesh!.faces.Count == 6, "One undo restores the accepted operation");
    }

    private async Task CheckSharedFiles(string folder, ActorSceneTabs tabs, KiwiModelWorkspace model, ActorTimelineEditor timeline)
    {
        string path = folder.PathJoin("Shared Model.tres");
        Check((await Resolve(model.save_to(path))).AsInt32() == (int)Error.Ok, "Model saves into the project filesystem");
        var document = tabs.documents[tabs._active_index];
        Check(document["path"].AsString() == path && !document["dirty"].AsBool(), "Save updates tab identity and dirty state");
        var thumbnail = (await Resolve(FileOperations.get_file_thumbnail(path))).As<Texture2D>();
        Check(thumbnail != null && thumbnail.GetWidth() > 0 && thumbnail.GetHeight() > 0, "Project filesystem decodes the saved thumbnail");
        Check(ActorFileImport.type_for_path(path) == "basic_mesh", "Dragging a model routes through mesh import");
        var definition = timeline.registry.get_definition("basic_mesh") ?? throw new InvalidOperationException("Missing Basic Mesh actor.");
        var property = definition.find_property("mesh_path") ?? throw new InvalidOperationException("Missing mesh property.");
        Check(property.options["native_resource_types"].AsStringArray().Contains("KiwiModelDocument"), "Basic Mesh accepts modeling assets");
        tabs._model_to_scene(path);
        await Settle();
        string firstId = timeline.model.selected_clip()?.id ?? throw new InvalidOperationException("Model did not insert.");
        timeline.model.selected_layer = timeline.model.clips.Count + 1;
        var second = timeline.model.create_actor(definition, 0, new Settings { ["mesh_path"] = path })
            ?? throw new InvalidOperationException("Second model did not insert.");
        string secondId = second.id;
        await Settle();
        Check(Mathf.IsEqualApprox(Width(timeline, firstId), 1) && Mathf.IsEqualApprox(Width(timeline, secondId), 1),
            "Native model components render in both scene instances");
        tabs.open_model(path);
        await Settle();
        Check(tabs.documents.Count == 2, "An already-open model reuses its tab");
        MoveFirstVertex(model, .4f);
        await Resolve(model.save());
        tabs._capture_current();
        tabs._open_index(0);
        await Settle();
        Check(Width(timeline, firstId) > 1.3 && Width(timeline, secondId) > 1.3, "Shared geometry save updates both scene instances");

        string uniquePath = folder.PathJoin("Unique Model.tres");
        using var unique = KiwiModelImport.load_document(path);
        ResourceSaver.Save(unique, uniquePath);
        var child = timeline.model.actors.First(candidate => candidate.parent_id == second.actor_id && candidate.type_id == "basic_mesh");
        timeline.model.edit_property(child, definition, "mesh_path", uniquePath);
        await Settle();
        float uniqueWidth = Width(timeline, secondId);
        tabs.open_model(path);
        await Settle();
        MoveFirstVertex(model, .3f);
        await Resolve(model.save());
        tabs._capture_current();
        tabs._open_index(0);
        await Settle();
        Check(Width(timeline, firstId) > uniqueWidth + .2 && Mathf.IsEqualApprox(Width(timeline, secondId), uniqueWidth),
            "Unique model remains independent of later shared edits");
        string scenePath = folder.PathJoin("Model Scene.tres");
        var scene = timeline.capture_scene_data();
        ResourceSaver.Save(scene, scenePath);
        var saved = ResourceLoader.Load<ActorSceneData>(scenePath, cacheMode: ResourceLoader.CacheMode.Ignore);
        Check(saved?.actors.Count == 4 && saved.actors[1].values["mesh_path"].AsString() == path,
            "Scene saves its independent model actors and source references");
        tabs.open_model(path);
        await Settle();
        model.canvas.frame(true);
        if (DisplayServer.GetName() != "headless")
        {
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            const string output = "res://.godot/verification/model_workspace/full_application.png";
            DirAccess.MakeDirRecursiveAbsolute(output.GetBaseDir());
            using var image = GetTree().Root.GetTexture().GetImage();
            Check(image.SavePng(output) == Error.Ok, "Full modeling application screenshot");
        }
        tabs.new_model();
        await Settle();
        model.session.add("Cylinder");
        tabs._capture_current();
        tabs._open_index(1);
        await Settle();
        Check(model.session.primary()!.mesh!.vertices[0].X < -.9, "Switching models restores each document and its history");
        tabs.new_image();
        await Settle();
        Check(tabs.image_workspace?.Visible == true && !model.Visible, "Image workspace is isolated from the modeling world");
        tabs._capture_current();
        tabs._open_index(0);
        await Settle();
        Check(tabs.scene_workspace?.Visible == true && !model.Visible, "Scene workspace restores after the other tabs");
    }

    private static void MoveFirstVertex(KiwiModelWorkspace model, float amount)
    {
        model.session.action("Edit shared geometry", Callable.From(() =>
        {
            var mesh = model.session.primary()!.mesh!;
            mesh.vertices[0].X -= amount;
        }));
    }
}
