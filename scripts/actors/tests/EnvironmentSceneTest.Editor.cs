using System;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class EnvironmentSceneTest
{
    private async Task Workspace(string folder)
    {
        using var source = new KiwiEnvironmentDocument();
        string terrainId = source.add_terrain()!.id;
        var workspace = new KiwiEnvironmentWorkspace();
        AddChild(workspace);
        string path = folder.PathJoin("environment.tres");
        string modelPath = folder.PathJoin("Preview Rock.tres");
        try
        {
            Check(workspace.open_source(source), "Environment opens into the editor");
            await Frames();
            var canvas = workspace.canvas;
            canvas.frame(true);
            await Frames(1);
            var renderer = (KiwiEnvironmentRuntime)canvas.renderer;
            Check(renderer.nodes.Count == 1 && renderer.chunks_rebuilt == 4, "The editor renders live terrain as four chunks");
            Vector2 center = canvas.project(Vector3.Zero);
            var hit = canvas.pick_terrain(center);
            Check(hit.Count > 0 && hit["id"].AsString() == terrainId, "Perspective picking finds the authored terrain");
            canvas.environment_tool = "Raise";
            foreach (bool pressed in new[] { true, false })
            {
                using var input = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = pressed, Position = center };
                canvas._GuiInput(input);
            }
            double Height() => ((KiwiEnvironmentTerrain)workspace.session.environment()!.terrain(terrainId)!).sample(Vector2.Zero)["height"].AsDouble();
            Check(Height() > 0, "The Raise gesture edits real terrain geometry");
            workspace.session.undo();
            Check(Math.Abs(Height()) < 0.00001, "One undo restores the unmodified surface");
            using var state = workspace.capture_state();
            using var other = new KiwiEnvironmentDocument();
            other.add_terrain();
            workspace.open_source(other);
            workspace.open_source(source, state);
            Check(workspace.session == state["session"].As<KiwiEnvironmentSession>() && canvas.camera.Position.IsFinite(),
                "Restoring an environment preserves its independent session and camera");
            var saved = await Resolve(workspace.save_to(path));
            Check(saved.AsInt32() == (int)Error.Ok && !workspace.session.dirty, "Workspace Save writes the complete environment");
            using var reopened = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(reopened?.workspace_state.ContainsKey("view") == true, "Saved environments retain viewport editing state");
            var picker = new ActorProjectFilePicker
            {
                project_root = folder,
                allowed_extensions = new[] { "tres", "res" },
                allowed_native_types = new[] { "KiwiEnvironmentDocument" }
            };
            try { Check(picker._path_allowed(path), "The shared file picker accepts an environment document"); }
            finally { picker.Free(); }
            using var model = new KiwiModelSession();
            model.add("Box");
            Check(ResourceSaver.Save(model.document, modelPath) == Error.Ok, "Model fixture saves to the isolated project");
            workspace.library.scan();
            await Frames(10);
            workspace.library.search.Text = "Preview Rock";
            workspace.library.refresh();
            var library = workspace.library.list;
            Check(library.ItemCount == 1 && library.GetItemMetadata(0).AsString() == modelPath, "The project library filters compatible models by name");
            canvas.frame(true);
            await Frames();
            center = canvas.project(Vector3.Zero);
            using var data = new Settings { ["files"] = new GArray { modelPath } };
            int before = workspace.session.document.components.Count;
            Check(canvas._CanDropData(center, data) && canvas._drop_preview != null && workspace.session.document.components.Count == before,
                "A model drag previews placement without changing the document");
            var placement=canvas._drop_preview!.Transform;
            canvas._clear_preview();
            await Frames(1);
            Check(canvas._drop_preview == null && workspace.session.document.components.Count == before, "Cancel clears only the placement preview");
            canvas._DropData(center, data);
            Check(workspace.session.document.components.Count == before + 1, "Dropping the preview places a real source asset");
            var placed=workspace.session.document.components[before];
            string placedId=placed.id;
            float lowest=float.PositiveInfinity;
            foreach(var vertex in placed.mesh!.vertices)lowest=Math.Min(lowest,(placed.transform*vertex).Y);
            Check(placed.transform.IsEqualApprox(placement)&&Math.Abs(lowest)<.001f,
                "The centered source model rests on the terrain and exactly matches its drag preview");
            workspace.session.begin();
            placed.transform=new Transform3D(new Basis(Vector3.Up,.5f).Scaled(Vector3.One*1.4f),placement.Origin+new Vector3(2,1,3));
            var edited=placed.transform;
            workspace.session.commit("Move, rotate and scale placed source");
            Check(workspace.session.document.component(placedId)!.transform.IsEqualApprox(edited),"A placed model retains authored translation, rotation and scale");
            workspace.session.undo();
            Check(workspace.session.document.component(placedId)!.transform.IsEqualApprox(placement),"Undo restores the placed asset pose");
            workspace.session.redo();
            Check(workspace.session.document.component(placedId)!.transform.IsEqualApprox(edited),"Redo restores the transformed asset pose");
            workspace.session.select(placedId);
            workspace.session.duplicate_selected();
            Check(workspace.session.document.components.Count==before+2,"A placed source can be duplicated independently");
            workspace.session.delete_selected();
            Check(workspace.session.document.components.Count==before+1&&workspace.session.document.component(placedId)!=null,"Deleting the duplicate preserves the original");
            workspace.session.undo();
            workspace.session.undo();
            workspace.session.undo();
            workspace.session.undo();
            Check(workspace.session.document.components.Count == before, "Undo restores the complete original placement state");
        }
        finally
        {
            workspace.session._undo.Clear();
            workspace.session._redo.Clear();
            workspace.QueueFree();
            await Frames();
            DirAccess.RemoveAbsolute(modelPath);
            DirAccess.RemoveAbsolute(path);
        }
    }
}
