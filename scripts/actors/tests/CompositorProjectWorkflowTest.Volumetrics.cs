using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class CompositorProjectWorkflowTest
{
    private async Task VerifySceneVolumetrics(CompositingWorkspace workspace)
    {
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        using var scene = new ActorSceneData { editor_camera_transform = Transform3D.Identity };
        using var surface = registry.get_definition("basic_shape")!.create_actor();
        using var surfaceMaterial = registry.get_object_definition("material")!.create_object();
        surfaceMaterial.set_value("emission_enabled", true);
        surfaceMaterial.set_value("emission_color", Colors.White);
        surfaceMaterial.set_value("emission_energy", 1.0);
        surface.set_value("position", new Vector3(0, 0, -7));
        surface.set_value("scale", new Vector3(4, 3, .2f));
        surface.set_value("material", ActorObjectReference.from_object(surfaceMaterial));
        scene.actors.Add(surface);
        scene.clips.Add(ActorClip.create(surface, 0, 1));

        using var fog = registry.get_definition("fog_volume")!.create_actor();
        using var appearance = FogAppearance.definition().create_object();
        fog.set_value("position", new Vector3(0, 0, -4));
        fog.set_value("volume_size", new Vector3(2, 2, 3));
        fog.set_value("density", 1.4);
        appearance.set_value("color", Colors.Red);
        appearance.set_value("emission", Colors.Red);
        fog.set_value("appearance", ActorObjectReference.from_object(appearance));
        scene.actors.Add(fog);
        scene.clips.Add(ActorClip.create(fog, 0, .5));

        string path = $"user://compositor_volumes_{ActorData.new_id()}.tres";
        try
        {
            Check(ResourceSaver.Save(scene, path) == Error.Ok, "The scene with a timed fog volume saves");
            using var composition = new CompositingDocument { canvas_size = new Vector2I(96, 64) };
            var layer = (CompositeLayer)composition.add_layer((int)CompositeLayer.Kind.Cgi, "Linked fog scene");
            layer.source_path = path;
            layer.settings["live_scene"] = true;
            using var graph = new CompositeGraph();
            var pass = new CompositeGraphNode { kind = "Scene Volumetrics", settings = new Settings { ["layer_id"] = layer.id } };
            graph.nodes.Add(pass);
            async Task<CompositeBuffer?> Read(double time)
            {
                for (int i = 0; i < 160; i++)
                {
                    var frame = workspace.evaluator.evaluate_node_output(composition, graph, pass.id, time);
                    if (frame != null || !CompositeSceneRenderHost.Pending(workspace.evaluator.last_error)) return frame;
                    await Frame();
                }
                return null;
            }
            using var active = await Read(.25);
            using var clear = await Read(.75);
            var center = active?.image?.GetPixel(48, 32) ?? default;
            var outside = active?.image?.GetPixel(1, 1) ?? default;
            Check(active?.color_space == "linear_srgb" && active.image!.GetFormat() == Image.Format.Rgbaf &&
                center.A > .95f && center.G < -.05f && center.R > center.G + .05f && outside.A == 0,
                $"Scene Volumetrics captures colored light and attenuation from the native fog ({center}) · {workspace.evaluator.last_error}");
            Check(clear?.image?.GetPixel(48, 32).A == 0, "The volumetric contribution clears when the fog clip ends");
            string output = $"user://volumetric_pass_{ActorData.new_id()}";
            try
            {
                composition.graphs.Add(graph);
                composition.duration = .25;
                composition.frame_rate = 4;
                layer.source_time_offset = .25;
                bool started = workspace.media_exporter.StartPass(composition, output, graph.id, pass.id);
                bool saved = started && await Finished(new Signal(workspace.media_exporter, CompositeWorkspaceExporter.SignalName.completed));
                const string prefix = "_Scene_Volumetrics_";
                string file = output.PathJoin(composition.title + prefix + "000000.exr");
                using var exr = Godot.FileAccess.FileExists(file) ? Image.LoadFromFile(ProjectSettings.GlobalizePath(file)) : null;
                string metadata = Godot.FileAccess.GetFileAsString(output.PathJoin(composition.title + prefix + "frames.json"));
                Check(saved && exr != null && Mathf.IsEqualApprox(exr.GetPixel(48, 32).G, center.G) &&
                    metadata.Contains("volumetric_delta_rgb", StringComparison.Ordinal), "The EXR retains signed fog attenuation and channel metadata");
            }
            finally
            {
                foreach (string file in DirAccess.GetFilesAt(output)) DirAccess.RemoveAbsolute(output.PathJoin(file));
                DirAccess.RemoveAbsolute(output);
            }
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }
}
