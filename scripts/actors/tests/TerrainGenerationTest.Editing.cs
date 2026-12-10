using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class TerrainGenerationTest
{
    private async Task Frames(int count)
    {
        for (int frame = 0; frame < count; frame++)
            await ProcessFrame();
    }

    private KiwiEnvironmentWorkspace EditTerrain(KiwiEnvironmentDocument document, string id)
    {
        var workspace = new KiwiEnvironmentWorkspace();
        AddChild(workspace);
        workspace.open_source(document);
        workspace.session.select(id);
        return workspace;
    }

    private static KiwiEnvironmentTerrain CurrentTerrain(KiwiEnvironmentWorkspace workspace, string id) =>
        (KiwiEnvironmentTerrain)workspace.session.environment()!.terrain(id)!;

    private async Task Close(KiwiEnvironmentWorkspace workspace)
    {
        workspace.session._undo.Clear();
        workspace.session._redo.Clear();
        workspace.QueueFree();
        await ProcessFrame();
    }

    private async Task<Variant> Resolve(Variant task)
    {
        if (task.VariantType != Variant.Type.Signal) return task;
        var signal = task.AsSignal();
        var args = await ToSignal(signal.Owner, signal.Name);
        return args.Length == 1 ? args[0] : throw new InvalidOperationException("Expected one result.");
    }

    private async Task BiomeInspector()
    {
        using var terrain = new KiwiEnvironmentTerrain { resolution = 33 };
        using var document = new KiwiEnvironmentDocument();
        string id = document.add_terrain(terrain).id;
        var workspace = EditTerrain(document, id);
        const string path = "user://biome-workspace.tres";
        try
        {
            await ProcessFrame();
            int history = workspace.session._undo.Count;
            workspace._edit_biomes(id, Callable.From<KiwiTerrainBiomes>(next => next.definitions =
                new GArray { KiwiTerrainBiomes.starter(0), KiwiTerrainBiomes.starter(1) }));
            await Drain(workspace);
            var current = CurrentTerrain(workspace, id);
            Check(current.biomes_valid() && ((KiwiTerrainBiomes)current.biomes!).definitions.Count == 2 &&
                workspace.session._undo.Count == history + 1, "Biome rules and derived fields are one undoable edit");
            workspace._expanded_landforms["forest"] = true;
            workspace._refresh_properties();
            Check(workspace.properties.GetChildCount() > 25, "Selected terrain displays expanded climate and biome controls");
            var weights = current.biome_data["weights"].AsGodotDictionary().Duplicate(true);
            workspace.session.undo();
            Check(CurrentTerrain(workspace, id).biomes == null, "Undo removes the edited biome and its derived field");
            workspace.session.redo();
            current = CurrentTerrain(workspace, id);
            Check(current.biomes_valid() && current.biome_data["weights"].AsGodotDictionary().RecursiveEqual(weights),
                "Redo restores exact suitability fields");
            var status = await Resolve(workspace.save_to(path));
            Check(status.VariantType == Variant.Type.Int && status.AsInt32() == (int)Error.Ok,
                "Workspace saves the completed biome data");
            using var reopened = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check((reopened?.terrain(id) as KiwiEnvironmentTerrain)?.biomes_valid() == true,
                "Saved environment reopens with valid biome sources and fields");
        }
        finally
        {
            await Close(workspace);
            DirAccess.RemoveAbsolute(path);
        }
    }

    private static float[] ForestWeights(KiwiEnvironmentTerrain terrain) =>
        terrain.biome_data["weights"].AsGodotDictionary()["forest"].AsFloat32Array();

    private static MeshInstance3D Chunk(KiwiEnvironmentViewport canvas, string id) =>
        ((KiwiEnvironmentRuntime)canvas.renderer).nodes[id].As<Node3D>().GetNode<MeshInstance3D>("Chunk_0_0");

    private async Task BiomePainting()
    {
        using var biomes = new KiwiTerrainBiomes
        {
            definitions = new GArray { KiwiTerrainBiomes.starter(0), KiwiTerrainBiomes.starter(1) }
        };
        var forest = biomes.definitions[1].AsGodotDictionary();
        forest["temperature"] = new Vector2(1000, 2000);
        forest["landforms"] = new GArray { new Settings { ["type"] = "Dunes", ["height"] = 4.0, ["width"] = 4.0, ["length"] = 10.0 } };
        using var source = new KiwiEnvironmentTerrain { resolution = 33, dimensions = new Vector2(16, 16), biomes = biomes };
        source.prepare();
        source.prepare_biomes();
        using var document = new KiwiEnvironmentDocument();
        string id = document.add_terrain(source).id;
        var workspace = EditTerrain(document, id);
        try
        {
            await Frames(8);
            var canvas = workspace.canvas;
            canvas.camera.Position = new Vector3(0, 12, 8);
            canvas.camera.LookAt(Vector3.Zero);
            canvas.environment_tool = "Paint biome";
            var brush = (KiwiEnvironmentBiomeTool)canvas.biome_tool;
            brush.biome_id = "forest";
            canvas.brush_strength = .5;
            canvas.brush_radius = 2;
            var terrain = CurrentTerrain(workspace, id);
            long before = ((KiwiTerrainBiomes)terrain.biomes!).signature();
            int history = workspace.session._undo.Count;
            const int index = 16 + 16 * 33;
            var original = ForestWeights(terrain);
            using var down = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = canvas.project(Vector3.Zero) };
            canvas._GuiInput(down);
            Check(brush._stroke.Count > 0 && ((KiwiTerrainBiomes)terrain.biomes!).signature() == before &&
                ForestWeights(terrain)[index] > .1 && Math.Abs(terrain.height(16, 16)) < .00001,
                "Preview changes local suitability with source masks and landforms intact");
            await Frames(3);
            var overlay = Chunk(canvas, id).MaterialOverlay as ShaderMaterial;
            using var heatmap = overlay?.GetShaderParameter("weights").As<Texture2D>().GetImage();
            Check(heatmap != null && heatmap.GetPixel(16, 16).R > .1, "Viewport shows a live heatmap without a biome material");
            using var up = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = down.Position };
            canvas._GuiInput(up);
            await Drain(workspace);
            terrain = CurrentTerrain(workspace, id);
            var mask = ((KiwiTerrainBiomes)terrain.biomes!).paint_masks["forest"].AsFloat32Array();
            Check(workspace.session._undo.Count == history + 1 && mask[index] > .4 && terrain.height(16, 16) > .2,
                "Releasing a stroke commits the painted mask and new landforms together");
            workspace.session.undo();
            terrain = CurrentTerrain(workspace, id);
            Check(((KiwiTerrainBiomes)terrain.biomes!).signature() == before &&
                ForestWeights(terrain).SequenceEqual(original) && Math.Abs(terrain.height(16, 16)) < .00001,
                "Undo restores masks, geometry and exact suitability data");
            workspace.session.redo();
            await Frames(5);
            terrain = CurrentTerrain(workspace, id);
            long signature = terrain.signature();
            canvas.environment_tool = "Erase biome";
            down.Position = canvas.project(new Vector3(0, (float)terrain.height(16, 16), 0));
            canvas._GuiInput(down);
            using var escape = new InputEventKey { Keycode = Key.Escape, Pressed = true };
            canvas._GuiInput(escape);
            Check(brush._stroke.Count == 0 && !canvas._painting && terrain.signature() == signature && workspace._generation_jobs.Count == 0,
                "Escape cancels preview without changing the source or scheduling generation");
            canvas.environment_tool = "Select";
            await Frames(3);
            Check(Chunk(canvas, id).MaterialOverlay == null, "Leaving the tool removes the editor overlay");
        }
        finally
        {
            await Close(workspace);
        }
    }

    private async Task CaveBiomePainting()
    {
        using var cave=new KiwiTerrainCave {radius=2,radius_variation=0,roughness=0,chambers=new[]{new Vector4(0,-4,0,3)}};
        var dry=KiwiTerrainBiomes.cave_starter(0);var damp=KiwiTerrainBiomes.cave_starter(1);damp["weight"]=0.0;
        using var biomes=new KiwiTerrainBiomes {definitions=new GArray {KiwiTerrainBiomes.starter(0),dry,damp}};
        using var source=new KiwiEnvironmentTerrain {resolution=33,dimensions=new Vector2(16,16),caves=new GArray {cave},biomes=biomes};
        source.prepare();source.prepare_water();source.prepare_biomes();source.prepare_volumes();source.prepare_cave_biomes();
        using var document=new KiwiEnvironmentDocument();string id=document.add_terrain(source).id;
        var workspace=EditTerrain(document,id);
        try
        {
            await Frames(8);
            var canvas=workspace.canvas;canvas.camera.Position=new Vector3(0,-4,0);canvas.camera.LookAt(new Vector3(0,-7,0),Vector3.Forward);
            canvas.environment_tool="Paint cave biome";canvas.brush_strength=1;canvas.brush_radius=1.5;
            var brush=(KiwiEnvironmentBiomeTool)canvas.biome_tool;brush.biome_id="cave_damp";
            var terrain=CurrentTerrain(workspace,id);long signature=terrain.signature();int history=workspace.session._undo.Count;
            var position=canvas.project(new Vector3(0,-7,0));
            using var down=new InputEventMouseButton {ButtonIndex=MouseButton.Left,Pressed=true,Position=position};
            canvas._GuiInput(down);
            Check(brush._stroke.Count>0&&terrain.signature()==signature,"Cave brush picks real geometry and retains the authored resource until release");
            using var escape=new InputEventKey {Keycode=Key.Escape,Pressed=true};canvas._GuiInput(escape);
            Check(brush._stroke.Count==0&&terrain.signature()==signature&&workspace._generation_jobs.Count==0,"Escape cancels the cave paint stroke exactly");
            canvas._GuiInput(down);
            using var up=new InputEventMouseButton {ButtonIndex=MouseButton.Left,Pressed=false,Position=position};canvas._GuiInput(up);
            await Drain(workspace);
            terrain=CurrentTerrain(workspace,id);
            Check(workspace.session._undo.Count==history+1&&terrain.signature()!=signature&&terrain.cave_biome_at(new Vector3(0,-7,0)).TryGetValue("cave_damp",out var value)&&value.AsDouble()>.5,"Cave brush commits one undoable source with visible volumetric coverage");
            workspace.session.undo();Check(CurrentTerrain(workspace,id).signature()==signature,"Undo restores exact cave source");
            workspace.session.redo();Check(CurrentTerrain(workspace,id).signature()!=signature,"Redo restores the cave paint stroke");
        }
        finally{await Close(workspace);}
    }

    private static KiwiTerrainHydrology River(string id, Vector3[] points, bool follow = true)
    {
        var settings = new KiwiTerrainHydrology { automatic_rivers = false, automatic_lakes = false };
        settings.manual_rivers.Add(new Settings
        {
            ["id"] = id, ["points"] = points, ["width"] = 2.0, ["depth"] = 1.0, ["follow_terrain"] = follow
        });
        return settings;
    }

    private async Task RiverHandles()
    {
        using var water = River("handles", new Vector3[] { new(-4, 0, -4), Vector3.Zero, new(4, 0, 4) }, false);
        using var terrain = new KiwiEnvironmentTerrain { resolution = 33, dimensions = new Vector2(16, 16), hydrology = water };
        terrain.prepare_water();
        using var document = new KiwiEnvironmentDocument();
        string id = document.add_terrain(terrain).id;
        var workspace = EditTerrain(document, id);
        try
        {
            await Frames(8);
            var canvas = workspace.canvas;
            canvas.camera.Position = new Vector3(8, 10, 12);
            canvas.camera.LookAt(Vector3.Zero);
            canvas.environment_tool = "Water paths";
            var tool = (KiwiEnvironmentWaterTool)canvas.water_tool;
            var point = canvas.project(Vector3.Zero);
            int history = workspace.session._undo.Count;
            KiwiTerrainHydrology Water() => (KiwiTerrainHydrology)CurrentTerrain(workspace, id).hydrology!;
            var authored = Water();
            long before = authored.signature();
            using var down = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = point };
            canvas._GuiInput(down);
            using var move = new InputEventMouseMotion { Position = point + new Vector2(40, 15) };
            canvas._GuiInput(move);
            Check(tool._drag.Count > 0 && authored.signature() == before, "Dragging previews without touching the authored path");
            using var up = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = move.Position };
            canvas._GuiInput(up);
            await Drain(workspace);
            Check(Water().signature() != before && workspace.session._undo.Count == history + 1 && CurrentTerrain(workspace, id).water_valid(),
                "Releasing commits a regenerated water system and one undo step");
            workspace.session.undo();
            Check(Water().signature() == before, "Undo restores the exact river path and water");
            workspace.session.redo();
            long previous = Water().signature();
            var points = tool.path_points(tool.target(), 0);
            down.Position = canvas.project(points[1]);
            canvas._GuiInput(down);
            using var escape = new InputEventKey { Keycode = Key.Escape, Pressed = true };
            canvas._GuiInput(escape);
            Check(tool._drag.Count == 0 && Water().signature() == previous && workspace._generation_jobs.Count == 0,
                "Escape cancels the drag without changing the source");
            tool.river_index = 0;
            tool.point_index = 1;
            using var delete = new InputEventKey { Keycode = Key.Delete, Pressed = true };
            canvas._GuiInput(delete);
            await Drain(workspace);
            Check(Water().manual_rivers[0].AsGodotDictionary()["points"].AsVector3Array().Length == 2,
                "Deleting a path point retains a valid river");
            var state = canvas.capture_state();
            tool.point_index = 0;
            canvas.restore_state(state);
            Check(tool.point_index == 1 || tool.point_index == state["water_handle"].AsGodotDictionary()["point"].AsInt32(),
                "Viewport tab state restores river handle selection");
        }
        finally
        {
            await Close(workspace);
        }
    }

    private async Task WaterEditing()
    {
        using var source = new KiwiEnvironmentTerrain { resolution = 33, amplitude = 2 };
        using var document = new KiwiEnvironmentDocument();
        string id = document.add_terrain(source).id;
        var workspace = EditTerrain(document, id);
        try
        {
            await ProcessFrame();
            int history = workspace.session._undo.Count;
            var water = River("test-river", new Vector3[] { new(-6, 0, -6), Vector3.Zero, new(6, 0, 6) });
            workspace._regenerate_terrain(id, new Settings { ["hydrology"] = water });
            await Drain(workspace);
            var terrain = CurrentTerrain(workspace, id);
            Check(terrain.hydrology != null && terrain.water_valid() && workspace.session._undo.Count == history + 1,
                "Adding a river system commits exactly one source edit");
            var delta = terrain.water_delta.ToArray();
            var heights = new double[terrain.resolution * terrain.resolution];
            for (int z = 0; z < terrain.resolution; z++)
            for (int x = 0; x < terrain.resolution; x++)
                heights[x + z * terrain.resolution] = terrain.height(x, z);
            workspace.session.undo();
            Check(CurrentTerrain(workspace, id).hydrology == null, "Undo removes the river source");
            workspace.session.redo();
            terrain = CurrentTerrain(workspace, id);
            Check(terrain.water_valid() && terrain.water_delta.SequenceEqual(delta), "Redo restores exact derived water");
            int index = 16 + 16 * terrain.resolution;
            double before = terrain.height(16, 16);
            history = workspace.session._undo.Count;
            workspace.session.begin_terrain(id);
            workspace.session.sculpt(Vector2.Zero, 1, .2, 1, 0);
            workspace.session.finish_terrain();
            var edited = CurrentTerrain(workspace, id);
            Check(edited.edits[index] != 0 && edited.height(16, 16) > before + .1,
                "Sculpting changes authored height and applies the existing water offset once");
            workspace._regenerate_terrain(id, new Settings(), false, true);
            await Drain(workspace);
            Check(workspace.session._undo.Count == history + 1 && CurrentTerrain(workspace, id).water_valid(),
                "Automatic regeneration adds no extra undo action");
            workspace.session.undo();
            workspace._regenerate_terrain(id, new Settings(), false, true);
            await Drain(workspace);
            terrain = CurrentTerrain(workspace, id);
            bool restored = true;
            for (int z = 0; z < terrain.resolution; z++)
            for (int x = 0; x < terrain.resolution; x++)
                restored &= Math.Abs(terrain.height(x, z) - heights[x + z * terrain.resolution]) < .00001;
            Check(restored, "Undo restores the exact carved height field");
            var mesh = workspace.session.document.component(id)!.mesh;
            history = workspace.session._undo.Count;
            workspace._edit_water(id, Callable.From<KiwiTerrainHydrology>(value => value.water_color = Colors.Coral));
            Check(workspace._generation_jobs.Count == 0 && workspace.session.document.component(id)!.mesh == mesh &&
                workspace.session._undo.Count == history + 1, "Water appearance edits are immediate and undoable");
            workspace._regenerate_terrain(id, new Settings { ["hydrology"] = default(Variant) });
            await Drain(workspace);
            terrain = CurrentTerrain(workspace, id);
            Check(terrain.hydrology == null && terrain.water_delta.Length == 0, "Removing water clears the saved channel delta");
        }
        finally
        {
            await Close(workspace);
        }
    }
}
