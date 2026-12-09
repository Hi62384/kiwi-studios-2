using Godot;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

public partial class CompositeWorkspaceExporter
{
    internal bool StartStill(Resource document, string destination, double time, string graph, string node, string layer)
    {
        if (busy || !IsInsideTree()) return false;
        using var preview = new CompositeWorkspacePreview();
        var snapshot = preview.Prepare(document, int.MaxValue, draft: false);
        busy = true;
        _cancellation = new CancellationTokenSource();
        _ = SaveStill(snapshot, destination, time, graph, node, layer, _cancellation.Token);
        return true;
    }

    private async Task SaveStill(Resource document, string destination, double time, string graphId, string node, string layer,
        CancellationToken cancellation)
    {
        string? temporary = null;
        bool success = false;
        try
        {
            using var snapshot = document;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            cancellation.ThrowIfCancellationRequested();
            string format = destination.GetExtension().ToLowerInvariant();
            if (format is not ("png" or "exr"))
                throw new InvalidOperationException("Choose a PNG or EXR file.");
            if (!double.IsFinite(time) || time < 0 || time > document.Get("duration").AsDouble())
                throw new InvalidOperationException("The selected time is outside the composition.");
            string path = ProjectSettings.GlobalizePath(destination);
            temporary = path + "." + Guid.NewGuid().ToString("N") + "." + format;
            using var graphRules = new CompositeWorkspaceGraphEdits();
            Resource? graph = graphId.Length > 0 ? graphRules.find_graph(document, graphId) : null;
            if (graphId.Length > 0 && graph == null) throw new InvalidOperationException("The selected graph is unavailable.");
            using var evaluator = new CompositingEvaluator { SceneRenderer = SceneRenderer };
            CompositeBuffer? Evaluate() => graph != null
                ? node.Length > 0 ? evaluator.evaluate_node_output(document, graph, node, time)
                    : evaluator.evaluate_graph(document, graph, time)
                : layer.Length > 0 ? evaluator.evaluate_layer_preview(document, layer, time)
                    : evaluator.evaluate(document, time, false);
            Report("Rendering frame…");
            using var buffer = await ReadFrame(evaluator, Evaluate, 0, cancellation);
            var color = new CompositeOutputColor(document, video: false);
            if (format == "png")
            {
                bool mask = buffer.channel_layout == "mask" || buffer.channel_layout == "mask_coverage";
                if (!mask && (buffer.channel_layout != "RGBA" || buffer.color_space == "data"))
                    throw new InvalidOperationException("Choose EXR to save this data pass.");
                color.SavePng(buffer, temporary, mask);
            }
            else
            {
                using var image = graph == null && layer.Length == 0
                    ? color.PrepareExr(buffer) : (Image)buffer.image!.Duplicate();
                Error error = image.SaveExr(temporary, buffer.channel_layout == "depth");
                if (error != Error.Ok) throw new IOException("Could not write the frame: " + error);
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            temporary = null;
            success = true;
            Report("Saved frame · " + destination);
        }
        catch (OperationCanceledException) { Report("Render cancelled."); }
        catch (Exception error) { Report("Could not save the frame: " + error.Message); }
        finally
        {
            try
            {
                if (temporary != null) File.Delete(temporary);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                GD.PushWarning("Could not remove the temporary frame: " + error.Message);
            }
            FinishRender(success);
        }
    }
}

public partial class CompositingWorkspace
{
    private bool StillSource(out string graph,out string node,out string layer)
    {
        var source = _navigation.PreviewSource;
        graph="";node="";layer="";
        if (source == CompositePreviewNavigation.Source.Graph || source == CompositePreviewNavigation.Source.Auto && mode == 1)
        {
            graph = Text(document, "active_graph_id");
            if (source == CompositePreviewNavigation.Source.Graph && _graph_by_id(graph) == null)
            {
                status.Text = "Select a graph to save its frame.";
                return false;
            }
            if (source == CompositePreviewNavigation.Source.Auto) node = selected_graph_node_id;
        }
        else if (source == CompositePreviewNavigation.Source.Layer)
        {
            if (Layer(selected_id) == null) { status.Text = "Select a layer to save its frame."; return false; }
            layer = selected_id;
        }
        return true;
    }
    public void _choose_still()
    {
        var original = document;
        if(!StillSource(out string graph,out string node,out string layer))return;
        double time = preview_time;
        var picker = new FileDialog
        {
            Title = "Save Frame", FileMode = FileDialog.FileModeEnum.SaveFile, Access = FileDialog.AccessEnum.Filesystem,
            CurrentFile = "Frame.png"
        };
        picker.AddFilter("*.png", "PNG image");
        picker.AddFilter("*.exr", "OpenEXR image");
        AddChild(picker);
        picker.Canceled += picker.QueueFree;
        picker.FileSelected += file =>
        {
            picker.QueueFree();
            if (document == original && !media_exporter.StartStill(document, file, time, graph, node, layer))
                status.Text = "A media render is already running.";
        };
        picker.PopupCentered(new Vector2I(740, 480));
    }

    public void _still_clipboard()
    {
        if(KiwiSuperClipboardService.active()==null){status.Text="Super Clipboard is unavailable.";return;}
        if(!StillSource(out string graph,out string node,out string layer))return;
        string directory=ProjectSettings.GlobalizePath("user://compositing_workspace/clipboard_renders");
        if(DirAccess.MakeDirRecursiveAbsolute(directory)!=Error.Ok){status.Text="Could not create the temporary render folder.";return;}
        string destination=directory.PathJoin(Guid.NewGuid().ToString("N")+".png");
        string title=Text(document,"title");
        if(!media_exporter.StartStill(document,destination,preview_time,graph,node,layer)){status.Text="A media render is already running.";return;}
        void Finished(bool success)
        {
            media_exporter.completed-=Finished;if(!success)return;
            var clipboard=KiwiSuperClipboardService.active();
            if(clipboard==null||!clipboard.SaveTemporaryFile(destination,(title.Length>0?title:"Composition")+" frame"))
                status.Text="The frame was rendered but could not be queued. It remains at: "+destination;
            else status.Text="Copying rendered frame to Super Clipboard.";
        }
        media_exporter.completed+=Finished;
    }
}
