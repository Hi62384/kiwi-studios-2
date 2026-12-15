using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class CompositorProjectWorkflowTest : Node
{
    [Export] public bool Core { get; set; }
    [Export] public bool RecordedShot { get; set; }
    [Export] public bool ProductionShot { get; set; }
    private int _checks;
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Frame() => await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    private async Task<bool> Finished(Signal signal)
    {
        var result = await ToSignal(signal.Owner, signal.Name);
        return result.Length > 0 && result[0].AsBool();
    }

    private async void Run()
    {
        CompositingWorkspace? workspace = null;
        try
        {
            if (RecordedShot || ProductionShot)
            {
                workspace = new CompositingWorkspace();
                AddChild(workspace);
                if (ProductionShot) await VerifyProductionShot(workspace);
                else await VerifyRecordedShot(workspace);
            }
            else if (Core)
            {
                VerifyCore();
                VerifyNativeSnapshotOwnership();
                await VerifyMediaCapabilities();
                await VerifyTrainedFootageModels();
            }
            else
            {
                workspace = new CompositingWorkspace();
                AddChild(workspace);
                VerifyDeflickerInspector(workspace);
                await Verify(workspace);
                if (DisplayServer.GetName() != "headless")
                {
                    await VerifyColorScopes(workspace);
                    await VerifyPreviewComparison(workspace);
                    await VerifyRotoFeatherControls(workspace);
                }
                await VerifySpriteSheet(workspace);
                await VerifySynchronizedAudio(workspace);
                await VerifyFrameRateIndependentExport(workspace);
                if (DisplayServer.GetName() != "headless") await VerifyLinkedSceneAudio(workspace);
                await VerifyHdrVideo(workspace, "PQ", "smpte2084");
                await VerifyHdrVideo(workspace, "HLG", "arib-std-b67");
                if (DisplayServer.GetName() != "headless") await VerifySceneRender(workspace);
                if (RenderingServer.GetCurrentRenderingMethod() == "forward_plus") await VerifySceneShadows(workspace);
                if (RenderingServer.GetCurrentRenderingMethod() == "forward_plus") await VerifySceneReflections(workspace);
                if (RenderingServer.GetCurrentRenderingMethod() == "forward_plus") await VerifySceneVolumetrics(workspace);
            }
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            _failures++;
        }
        workspace?.QueueFree();
        for (int i = 0; i < 3; i++)
        {
            await Frame();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"COMPOSITOR_WORKFLOW core={Core} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private void VerifyNativeSnapshotOwnership()
    {
        using var document = new CompositingDocument { title = "Snapshot ownership", canvas_size = new Vector2I(32, 24) };
        using var image = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
        image.Fill(Colors.Orange);
        var source = new CompositeLayer { source_image = ImageTexture.CreateFromImage(image), name = "Source" };
        var child = new CompositeLayer { name = "Child", settings = new Settings { ["custom"] = new Settings { ["value"] = 3 } } };
        source.children.Add(child);
        document.layers.Add(source);
        document.layers.Add(child);
        document.masks.Add(child);
        var graph = new CompositeGraph();
        var embedded = new CompositeGraph();
        embedded.nodes.Add(new CompositeGraphNode { kind = "Solid Color" });
        var node = new CompositeGraphNode { settings = new Settings { [CompositeLinkedGroup.Embedded] = embedded } };
        node.parameter_tracks["sample"] = new GArray { new Settings { ["value"] = 2 } };
        graph.nodes.Add(node);
        graph.connections.Add(new CompositeGraphConnection { from_node = "old", to_node = "new" });
        graph.comments.Add(new CompositeGraphComment { members = new[] { node.id } });
        document.graphs.Add(graph);
        document.SetMeta("snapshot_test", new Settings { ["value"] = 5 });
        bool independent = true;
        for (int i = 0; i < 12; i++)
        {
            using var snapshot = (CompositingDocument)CompositeWorkspaceHistory.Capture(document);
            var copiedSource = (CompositeLayer)snapshot.layers[0];
            var copiedChild = (CompositeLayer)snapshot.layers[1];
            var copiedGraph = (CompositeGraph)snapshot.graphs[0];
            var copiedNode = (CompositeGraphNode)copiedGraph.nodes[0];
            var copiedEmbedded = copiedNode.settings[CompositeLinkedGroup.Embedded].As<CompositeGraph>();
            independent &= copiedSource.GetInstanceId() != source.GetInstanceId() &&
                copiedSource.source_image == source.source_image &&
                copiedChild.GetInstanceId() != child.GetInstanceId() &&
                copiedSource.children[0] == copiedChild && snapshot.masks[0] == copiedChild &&
                copiedEmbedded.GetInstanceId() != embedded.GetInstanceId();
            using (var settings = copiedChild.settings["custom"].AsGodotDictionary()) settings["value"] = 9;
            ((CompositeGraphNode)copiedEmbedded.nodes[0]).kind = "Blur";
            ((CompositeGraphConnection)copiedGraph.connections[0]).from_node = "changed";
            copiedGraph.comments[0].members[0] = "changed";
            using (var keys = copiedNode.parameter_tracks["sample"].AsGodotArray())
            using (var key = keys[0].AsGodotDictionary()) key["value"] = 8;
            using (var metadata = snapshot.GetMeta("snapshot_test").AsGodotDictionary()) metadata["value"] = 7;
            if (i % 4 == 0) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        }
        using var originalSettings = child.settings["custom"].AsGodotDictionary();
        using var originalMetadata = document.GetMeta("snapshot_test").AsGodotDictionary();
        using var originalKeys = node.parameter_tracks["sample"].AsGodotArray();
        using var originalKey = originalKeys[0].AsGodotDictionary();
        Check(independent && originalKey["value"].AsInt32() == 2 && originalSettings["value"].AsInt32() == 3 &&
            originalMetadata["value"].AsInt32() == 5 &&
            ((CompositeGraphNode)embedded.nodes[0]).kind == "Solid Color" &&
            ((CompositeGraphConnection)graph.connections[0]).from_node == "old" &&
            graph.comments[0].members[0] == node.id,
            "Repeated native snapshots own editable graph and layer data, preserve shared identities and do not duplicate media");
    }

    private async Task VerifyMediaCapabilities()
    {
        using var cancel = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30));
        string ffmpeg = ActorVideo.executable("ffmpeg"), ffprobe = ActorVideo.executable("ffprobe");
        var report = await CompositeMediaCapabilities.Probe(ffmpeg, ffprobe, cancel.Token);
        if (ffmpeg.Length > 0 && ffprobe.Length > 0)
            Check(report.Ffmpeg && report.Ffprobe && report.SourceDecoder,
                "Media capability probe executes both installed tools instead of trusting configured paths");
        if (System.Environment.GetEnvironmentVariable("KIWI_ONNX_RUNTIME") is { Length: > 0 })
            Check(report.OnnxRuntime, "The capability probe validates the local ONNX C API without loading weights");
        string missing = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kiwi-no-tool-" + Guid.NewGuid().ToString("N"));
        var unavailable = await CompositeMediaCapabilities.Probe(missing, missing, cancel.Token, missing);
        Check(!unavailable.Ffmpeg && !unavailable.Ffprobe && !unavailable.SourceDecoder && !unavailable.OnnxRuntime &&
            unavailable.Filters.Length == 0 && unavailable.Describe().Contains("Manual masks", StringComparison.Ordinal),
            "Missing tools and runtime are reported explicitly while manual image and mask operations remain available");
        var filters = CompositeMediaCapabilities.FilterNames(" ... deshake V->V\n T.. vidstabdetect V->V\n ... not_vidstabtransform V->V\n ... vidstabtransform V->V");
        Check(filters.SequenceEqual(new[] { "deshake", "vidstabdetect", "vidstabtransform" }),
            "Capability probing matches exact optional stabilization filter names");
        using var stopped = new System.Threading.CancellationTokenSource();
        stopped.Cancel();
        bool canceled = false;
        try { await CompositeMediaCapabilities.Probe(ffmpeg, ffprobe, stopped.Token); }
        catch (OperationCanceledException) { canceled = true; }
        Check(canceled, "A canceled media capability probe does not start additional subprocesses");
    }

    private void VerifyDeflickerInspector(CompositingWorkspace workspace)
    {
        using var previous = workspace.capture_state();
        using var document = new CompositingDocument { canvas_size = new Vector2I(12, 8) };
        var video = Add(document, CompositeLayer.Kind.Video, "Footage");
        workspace.open_document(document, new Settings());
        workspace.selected_id = video.id;
        workspace._refresh_inspector();
        // The footage inspector now presents restoration operations in a menu.
        var menu = workspace.inspector.FindChildren("*", "MenuButton", true, false).OfType<MenuButton>()
            .FirstOrDefault(button => button.Text.StartsWith("Restore footage") && !button.IsQueuedForDeletion());
        int item = -1;
        if (menu != null)
        {
            var popup = menu.GetPopup();
            for (int i = 0; i < popup.ItemCount; i++)
                if (popup.GetItemText(i) == "Exposure flicker") { item = popup.GetItemId(i); break; }
            if (item >= 0) popup.EmitSignal(PopupMenu.SignalName.IdPressed, (long)item);
        }
        var graph = workspace._graph_by_id(video.processing_graph_id) as CompositeGraph;
        Check(menu != null && item >= 0 && graph?.compile_errors().Length == 0 && graph.nodes.OfType<CompositeGraphNode>().Any(node => node.kind == "Deflicker"),
            "The footage inspector inserts and connects Deflicker in one edit");
        workspace.undo();
        Check(workspace.document.Get("graphs").AsGodotArray().Count == 0, "Undo removes the Deflicker operation and its new graph");
        workspace.open_document(default, previous);
    }

    private async Task VerifyRotoFeatherControls(CompositingWorkspace workspace)
    {
        using var previous = workspace.capture_state();
        using var document = new CompositingDocument { canvas_size = new Vector2I(100, 100) };
        var mask = Add(document, CompositeLayer.Kind.Mask, "Roto mask");
        using var shape = CompositeRoto.NewShape("Outline");
        mask.settings[CompositeRoto.Property] = new GArray { shape };
        workspace.open_document(document, new Settings());
        CompositeRotoEditor.Open(workspace, document, mask);
        await Frame();
        var dialog = workspace.GetChildren().OfType<ConfirmationDialog>().Single(window => window.Title == "Rotoscope");
        var canvas = (CompositeRotoCanvas)dialog.FindChild("RotoCanvas", true, false);
        var width = (SpinBox)dialog.FindChild("RotoPointFeather", true, false);
        var reset = (Button)dialog.FindChild("RotoResetPointFeather", true, false);
        var offset = (SpinBox)dialog.FindChild("RotoEdgeOffset", true, false);
        bool disabledBeforeSelection = !width.Editable;
        canvas.Point = 0;
        width.Value = 10;
        bool appliedToPoint = Math.Abs(canvas.Pose.FeatherAt(0) - .10f) < .00001f && canvas.Pose.OverrideAt(1) < 0;
        reset.EmitSignal(Button.SignalName.Pressed);
        Check(disabledBeforeSelection && appliedToPoint && canvas.Pose.OverrideAt(0) < 0,
            "The Roto editor applies a feather override to the selected point and can restore inheritance");
        var preview = (CheckButton)dialog.FindChild("RotoMattePreview", true, false);
        preview.ButtonPressed = true;
        using var initialMatte = canvas.Preview!.GetImage();
        width.Value = 12;
        offset.Value = 5;
        var interpolation = (OptionButton)dialog.FindChild("RotoInterpolation", true, false);
        interpolation.Select(1);
        interpolation.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
        dialog.GetNode<Timer>("RotoPreviewRetry").EmitSignal(Timer.SignalName.Timeout);
        using var editedMatte = canvas.Preview!.GetImage();
        Check(initialMatte.GetPixel(28, 50).R < .01f && editedMatte.GetPixel(28, 50).R > .6f,
            "The Roto editor previews draft alpha changes before applying them");
        dialog.EmitSignal(AcceptDialog.SignalName.Confirmed);
        await Frame();
        CompositeRoto.PathPose ReadPose()
        {
            var current = (CompositeLayer)((CompositingDocument)workspace.document).layer(mask.id)!;
            using var shapes = current.settings[CompositeRoto.Property].AsGodotArray();
            using var edited = shapes[0].AsGodotDictionary();
            return CompositeRoto.At(edited, 0);
        }
        bool applied = Math.Abs(ReadPose().FeatherAt(0) - .12f) < .00001f && Math.Abs(ReadPose().Offset - .05f) < .00001f &&
            ReadPose().Outgoing == CompositeRoto.Interpolation.Smooth;
        workspace.undo();
        Check(applied && ReadPose().OverrideAt(0) < 0 && ReadPose().Offset == 0 &&
            ReadPose().Outgoing == CompositeRoto.Interpolation.Linear,
            "Feather, offset and interpolation apply together and undo as a single Roto edit");
        workspace.open_document(default, previous);
    }

    private async Task VerifyColorScopes(CompositingWorkspace workspace)
    {
        var mode = workspace.FindChild("CompositeScopeMode", true, false) as OptionButton;
        Check(mode is { ItemCount: >= 4 } && Enumerable.Range(0, mode.ItemCount).Any(i => mode.GetItemText(i) == "RGB Parade") &&
            Enumerable.Range(0, mode.ItemCount).Any(i => mode.GetItemText(i) == "Rec.709 Vectorscope"),
            "The Compositing scopes menu exposes a parade and a vectorscope");
        var view = new SubViewport { Disable3D = true, Size = new Vector2I(420, 190), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(view);
        var display = new CompositeScopes { Size = view.Size };
        view.AddChild(display);
        using var chart = Image.CreateEmpty(80, 60, false, Image.Format.Rgbaf);
        async Task<Image> Capture()
        {
            await Frame();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            return view.GetTexture().GetImage();
        }
        try
        {
            display.Configure(CompositeScopes.Mode.Parade, true);
            chart.Fill(new Color(2.8f, 1.3f, .4f));
            display.SetFrame(chart);
            using var parade = await Capture();
            bool Trace(int channel, float level)
            {
                int x = (int)(24 + 130 * (channel + .5f));
                int y = Mathf.RoundToInt(169 - 163 * level / 4);
                for (int py = y - 4; py <= y + 4; py++)
                {
                    var pixel = parade.GetPixel(x, py);
                    if (pixel[channel] > .45f && pixel[channel] > pixel[(channel + 1) % 3] + .08f) return true;
                }
                return false;
            }
            Check(Trace(0, 2.8f) && Trace(1, 1.3f) && Trace(2, .4f), "RGB Parade renders three independent channels at the expected HDR levels");

            display.Configure(CompositeScopes.Mode.Vectorscope, false);
            display.SetFrame(null);
            using var empty = await Capture();
            chart.Fill(new Color(.64f, .28f, .06f, 0));
            display.SetFrame(chart);
            using var invisible = await Capture();
            Check(empty.GetData().SequenceEqual(invisible.GetData()), "Vectorscope excludes fully transparent RGB data");
            var warm = new Vector3(.64f, .28f, .06f);
            chart.Fill(new Color(warm.X, warm.Y, warm.Z));
            display.SetFrame(chart);
            using var visible = await Capture();
            var chroma = CompositeScopes.Chroma(warm);
            var center = new Vector2(210, 95) + new Vector2(chroma.X, -chroma.Y) * (84f / .65f);
            bool signal = false;
            for (int y = (int)center.Y - 3; y <= center.Y + 3; y++)
            for (int x = (int)center.X - 3; x <= center.X + 3; x++)
                signal |= visible.GetPixel(x, y).G > empty.GetPixel(x, y).G + .35f;
            var red = CompositeScopes.Chroma(Vector3.Right);
            Check(signal && chroma.X < 0 && chroma.Y > 0 && red.DistanceTo(new Vector2(-.11457f, .5f)) < .0001f &&
                CompositeScopes.Chroma(Vector3.One * .3f).Length() < .00001f,
                "Vectorscope renders warm chroma in the expected quadrant and maps Rec.709 red and neutral correctly");
        }
        finally { view.QueueFree(); await Frame(); }
    }

    private async Task VerifyPreviewComparison(CompositingWorkspace workspace)
    {
        var capture = workspace.FindChild("CapturePreviewA", true, false) as Button;
        workspace._toggle_comparison();
        Check(capture?.Visible == true, "The workspace exposes a compact preview comparison panel");
        workspace._toggle_comparison();
        using (var original = workspace.capture_state())
        using (var document = new CompositingDocument { canvas_size = new Vector2I(1280, 40), duration = 1, frame_rate = 10 })
        {
            var solid = Add(document, CompositeLayer.Kind.Solid, "Preview reference");
            solid.color = new Color(1, 0, 0, .25f);
            using var emptyState = new Settings();
            workspace.open_document(document, emptyState);
            await Frame();
            var fit = (Button)workspace.FindChild("FitCompositePreview", true, false);
            var pixels = (Button)workspace.FindChild("ActualPixelsCompositePreview", true, false);
            var zoom = (Button)workspace.FindChild("ZoomInCompositePreview", true, false);
            float fitWidth = workspace.image_view.Size.X;
            zoom.EmitSignal(BaseButton.SignalName.Pressed);
            Check(workspace.image_view.Size.X > fitWidth, "Zoom enlarges the preview within the clipped viewer");
            pixels.EmitSignal(BaseButton.SignalName.Pressed);
            Check(workspace.image_view.Texture?.GetWidth() == 1280 && Math.Abs(workspace.image_view.Size.X - 1280) < .1,
                "Actual Pixels evaluates the composition at full resolution and displays it at one to one");
            workspace._render();
            Check(workspace.status.TooltipText.Contains("1280 × 40") && workspace.status.TooltipText.Contains("linear_srgb") &&
                workspace.status.TooltipText.Contains("Cache hits 1"),
                "The preview reports native raster resolution, color space, and a reused frame");
            fit.EmitSignal(BaseButton.SignalName.Pressed);
            Check(workspace.image_view.Texture?.GetWidth() == 1024 && Math.Abs(workspace.image_view.Size.X - fitWidth) < .1,
                "Fit restores the scaled preview and centered framing");
            document.pixel_aspect_ratio = 2;
            workspace._render();
            Check(Math.Abs(workspace.image_view.Size.Aspect() - 64) < .1,
                "Fit stretches the anamorphic preview according to the authored pixel aspect ratio");
            pixels.EmitSignal(BaseButton.SignalName.Pressed);
            Check(Math.Abs(workspace.image_view.Size.Aspect() - 32) < .1,
                "The native-pixel view maps raster pixels directly even when the composition is anamorphic");
            document.pixel_aspect_ratio = 1;
            fit.EmitSignal(BaseButton.SignalName.Pressed);
            workspace._time_changed(.05);
            var next = (Button)workspace.FindChild("NextCompositeFrame", true, false);
            var previous = (Button)workspace.FindChild("PreviousCompositeFrame", true, false);
            next.EmitSignal(BaseButton.SignalName.Pressed);
            bool forward = Math.Abs(workspace.preview_time - .1) < 1e-6;
            previous.EmitSignal(BaseButton.SignalName.Pressed);
            Check(forward && Math.Abs(workspace.preview_time) < 1e-6 && workspace.play_timer.IsStopped(),
                "The frame-step buttons snap to presentation frames and pause playback");
            var channels = (OptionButton)workspace.FindChild("CompositePreviewChannel", true, false);
            Color Channel(int index)
            {
                channels.Select(index);
                channels.EmitSignal(OptionButton.SignalName.ItemSelected, (long)index);
                using var image = workspace.image_view.Texture!.GetImage();
                return image.GetPixel(image.GetWidth() / 2, image.GetHeight() / 2);
            }
            var alpha = Channel(1);
            Check(Math.Abs(alpha.R - .25f) < .012f && alpha.IsEqualApprox(new Color(alpha.R, alpha.R, alpha.R)) &&
                Channel(2).IsEqualApprox(Colors.White) && Channel(3).IsEqualApprox(Colors.Black),
                "The viewer inspects alpha and individual RGB channels from the float composite");
            Channel(0);
            var adjustment = Add(document, CompositeLayer.Kind.Adjustment, "Exposure");
            adjustment.settings["exposure"] = -1.0;
            Add(document, CompositeLayer.Kind.Solid, "Above the adjustment").color = Colors.Blue;
            var sources = (OptionButton)workspace.FindChild("CompositePreviewSource", true, false);
            Color Output(int index)
            {
                sources.Select(index);
                sources.EmitSignal(OptionButton.SignalName.ItemSelected, (long)index);
                using var image = workspace.image_view.Texture!.GetImage();
                return image.GetPixel(image.GetWidth() / 2, image.GetHeight() / 2);
            }
            workspace.selected_id = solid.id;
            Check(Output(2).R > .95f && Output(1).B > .95f && document.solo_layer_id.Length == 0,
                "The viewer can isolate a layer and return to the final composite without editing layer visibility");
            workspace.selected_id = adjustment.id;
            var adjusted = Output(2);
            Check(adjusted.R is > .6f and < .85f && adjusted.B < .05f,
                "The selected adjustment preview includes its input layers and excludes layers above it");
            using var graph = new CompositeGraph();
            using var color = new CompositeGraphNode { kind = "Solid Color", settings = new Settings { ["color"] = Colors.Green } };
            using var output = new CompositeGraphNode { kind = "Output" };
            graph.nodes.Add(color);
            graph.nodes.Add(output);
            graph.connections.Add(new CompositeGraphConnection
            {
                from_node = color.id, from_port = "image", to_node = output.id, to_port = "image"
            });
            graph.output_node = output.id;
            document.graphs.Add(graph);
            document.active_graph_id = graph.id;
            Check(Output(3).G > .45f && Output(1).B > .95f, "The viewer can lock to graph output while the Layers view stays open");
            workspace.open_document(default, original);
        }

        var view = new SubViewport { Disable3D = true, Size = new Vector2I(100, 50),
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(view);
        var area = new Control { Size = view.Size };
        var screen = new TextureRect { Size = view.Size, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize };
        var toolbar = new HBoxContainer { Position = new Vector2(0, 64) };
        view.AddChild(area);
        area.AddChild(screen);
        view.AddChild(toolbar);
        var navigation = new CompositePreviewNavigation(area, screen, toolbar, () => { }, _ => { });
        var comparison = new CompositePreviewComparison(screen, toolbar, navigation.Layout);
        using var red = Image.CreateEmpty(100, 50, false, Image.Format.Rgba8);
        using var blue = Image.CreateEmpty(100, 50, false, Image.Format.Rgba8);
        red.Fill(Colors.Red);
        blue.Fill(Colors.Blue);
        using var frameA = ImageTexture.CreateFromImage(red);
        using var frameB = ImageTexture.CreateFromImage(blue);
        async Task<(Color left, Color right)> Pixels()
        {
            await Frame();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = view.GetTexture().GetImage();
            return (image.GetPixel(25, 25), image.GetPixel(65, 25));
        }
        try
        {
            comparison.Update(frameA, true);
            var button = toolbar.GetChildren().OfType<Button>().Single(child => child.Name == "CapturePreviewA");
            button.EmitSignal(BaseButton.SignalName.Pressed);
            comparison.Update(frameB, true);
            var wiped = await Pixels();
            Check(wiped.left.R > .9f && wiped.right.B > .9f, "Wipe renders captured A on the left and live B on the right");
            var wipe = toolbar.GetChildren().OfType<HSlider>().Single();
            wipe.Value = .8;
            var shifted = await Pixels();
            Check(shifted.left.R > .9f && shifted.right.R > .9f, "Moving the divider updates the view without rerendering the composition");
            using var state = new Settings();
            comparison.Capture(state);
            var modes = toolbar.GetChildren().OfType<OptionButton>().Single(child => child.Name == "ComparePreviewMode");
            modes.Select(1);
            modes.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
            Check(screen.Texture == frameA, "Reference A remains the original frozen preview");
            var clear = toolbar.GetChildren().OfType<Button>().Single(child => child.Name == "ClearPreviewA");
            clear.EmitSignal(BaseButton.SignalName.Pressed);
            Check(screen.Texture == frameB && modes.Selected == 0 && screen.Material == null &&
                Enumerable.Range(1, 3).All(modes.IsItemDisabled) && !modes.IsItemDisabled(4),
                "Clearing the reference returns to the live preview without disabling original-footage comparison");
            comparison.Restore(state);
            comparison.Update(frameB, true);
            var restored = await Pixels();
            Check(restored.right.R > .9f && modes.Selected == 2 && Math.Abs(wipe.Value - .8) < .001,
                "Tab state restores the captured frame and wipe position");
            clear.EmitSignal(BaseButton.SignalName.Pressed);
            blue.Fill(Colors.Transparent);
            using var transparent = ImageTexture.CreateFromImage(blue);
            comparison.Update(transparent, true);
            await Frame();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var board = view.GetTexture().GetImage();
            Check(Math.Abs(board.GetPixel(25, 25).G - board.GetPixel(35, 25).G) > .03,
                "Transparent pixels show the native checkerboard behind the image");
            var toggle = toolbar.GetChildren().OfType<MenuButton>().Single(child => child.Name == "ToggleCompositeChecker");
            toggle.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, (long)CompositePreviewNavigation.Backdrop.None);
            await Frame();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var clearBoard = view.GetTexture().GetImage();
            Check(clearBoard.GetPixel(25, 25).IsEqualApprox(clearBoard.GetPixel(35, 25)),
                "Turning the checkerboard off clears only the viewer background");
        }
        finally { view.QueueFree(); await Frame(); }
    }

    private async Task VerifyHdrVideo(CompositingWorkspace workspace, string profile, string transferTag)
    {
        string encoder = ActorVideo.executable("ffmpeg"), probe = ActorVideo.executable("ffprobe");
        if (encoder.Length == 0 || probe.Length == 0) return;
        string path = $"user://hdr_output_{ActorData.new_id()}.mp4";
        using var document = new CompositingDocument { canvas_size = new Vector2I(64, 64), duration = .25, frame_rate = 4 };
        document.output_color_settings["video_profile"] = profile;
        using var chart = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
        chart.Fill(Colors.White);
        var dark = new Color("#262626");
        var warm = new Color("#b85c35");
        chart.FillRect(new Rect2I(0, 0, 24, 64), dark);
        chart.FillRect(new Rect2I(40, 0, 24, 64), warm);
        using var chartTexture = ImageTexture.CreateFromImage(chart);
        Add(document, CompositeLayer.Kind.Image, "HDR reference chart").source_image = chartTexture;
        try
        {
            bool started = workspace.media_exporter.start_export(document, path, "mp4", encoder);
            bool saved = started && await Finished(new Signal(workspace.media_exporter, CompositeWorkspaceExporter.SignalName.completed));
            using var values = new GArray();
            int result = saved ? OS.Execute(probe, new[]
            {
                "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=codec_name,profile,pix_fmt,color_space,color_primaries,color_transfer",
                "-of", "default=noprint_wrappers=1", ProjectSettings.GlobalizePath(path)
            }, values) : -1;
            string tags = string.Join(" ", values.Select(item => item.AsString()));
            Check(result == 0 && tags.Contains("codec_name=hevc") && tags.Contains("profile=Main 10") &&
                tags.Contains("pix_fmt=yuv420p10le") && tags.Contains("color_space=bt2020nc") && tags.Contains("color_primaries=bt2020") &&
                tags.Contains("color_transfer=" + transferTag), $"The HDR video encodes HEVC Main 10 with BT.2020 and {profile} metadata · {workspace.status.Text}");
            if (saved && DisplayServer.GetName() != "headless")
            {
                document.layers.Clear();
                var footage = Add(document, CompositeLayer.Kind.Video, "HDR round trip");
                footage.source_path = path;
                workspace.evaluator.clear_cache();
                CompositeBuffer? decoded = null;
                for (int attempt = 0; attempt < 150; attempt++)
                {
                    decoded = workspace.evaluator.evaluate(document, 0, false);
                    if (decoded != null || !CompositeSceneRenderHost.Pending(workspace.evaluator.last_error)) break;
                    await Frame();
                }
                using (decoded)
                {
                    var white = decoded?.image?.GetPixel(32, 32) ?? default;
                    Check(decoded?.color_space == "linear_srgb" && white.R is > .95f and < 1.05f &&
                        Math.Abs(white.G - white.R) < .02 && Math.Abs(white.B - white.R) < .02,
                        $"A tagged {profile} clip decodes to the original scene-linear reference white ({white}) {workspace.evaluator.last_error}");
                    var decodedDark = decoded?.image?.GetPixel(12, 32) ?? default;
                    var decodedWarm = decoded?.image?.GetPixel(52, 32) ?? default;
                    bool Matches(Color actual, Color expected, float tolerance) =>
                        Math.Abs(actual.R - expected.R) < tolerance && Math.Abs(actual.G - expected.G) < tolerance &&
                        Math.Abs(actual.B - expected.B) < tolerance;
                    Check(Matches(decodedDark, dark.SrgbToLinear(), .008f) && Matches(decodedWarm, warm.SrgbToLinear(), .03f),
                        $"The {profile} round trip preserves shadow detail and saturated color ({decodedDark}, {decodedWarm})");
                }
            }
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private async Task VerifySpriteSheet(CompositingWorkspace workspace)
    {
        string path = $"res://.godot/verification/vfx_sheet_{ActorData.new_id()}.res";
        using var document = new CompositingDocument { canvas_size = new Vector2I(6, 4), duration = 1 };
        foreach (var (color, start) in new[] { (Colors.Red, .25), (Colors.Green, .5), (Colors.Blue, .75) })
        {
            var layer = (CompositeLayer)document.add_layer((int)CompositeLayer.Kind.Solid, "Sample");
            layer.color = color;
            layer.start_time = start;
            layer.end_time = start + .25;
        }
        var options = new CompositeSpriteBake.Options(.25, 1, 4, new Vector2I(2, 2), 2, 2, 1,
            new Rect2I(1, 1, 4, 2), new Vector2(.25f, .75f), KiwiSpriteSheet.Playback.PingPong, true, true);
        try
        {
            var outputMenu = workspace.FindChildren("*", "MenuButton", true, false).OfType<MenuButton>().Single(button => button.Text == "Output");
            var popup = outputMenu.GetPopup();
            int spriteAction = Enumerable.Range(0,popup.ItemCount).Single(index=>popup.GetItemText(index)=="Sprite Sheet…");
            popup.EmitSignal(PopupMenu.SignalName.IdPressed,(long)popup.GetItemId(spriteAction));
            var dialog = workspace.GetChildren().OfType<ConfirmationDialog>().Single(window => window.Title == "Bake Sprite Sheet");
            Check(dialog.Visible && dialog.GetChildren().OfType<TabContainer>().Any(tabs => tabs.GetTabCount() == 2),
                "The sprite sheet toolbar action opens the frame and playback controls");
            dialog.EmitSignal(ConfirmationDialog.SignalName.Canceled);
            bool started = workspace.media_exporter.StartSpriteSheet(document, path, options);
            bool saved = started && await Finished(new Signal(workspace.media_exporter, CompositeWorkspaceExporter.SignalName.completed));
            using var sheet = saved ? ResourceLoader.Load<KiwiSpriteSheet>(path, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
            using var pixels = sheet?.Atlas?.GetImage();
            bool Sample(int index, Color expected) => sheet != null && pixels != null &&
                pixels.GetPixelv(sheet.Region(index).Position).IsEqualApprox(expected);
            Check(sheet is { FrameCount: 3, FramesPerSecond: 4, ColumnMajor: true } && sheet.Pivot == options.Pivot &&
                sheet.SourceRegion == options.Crop && pixels?.GetSize() == new Vector2I(7, 7) &&
                Sample(0, Colors.Red) && Sample(1, Colors.Green) && Sample(2, Colors.Blue) &&
                pixels.GetPixel(0, 0).A == 0, $"Sprite sheet bake preserves frame range, tile order, padding, colors and playback metadata · {workspace.status.Text}");
            using var browser = new FileOperationsNative();
            using var thumbnail = browser.thumbnail_plan(path);
            Check(thumbnail["texture"].AsGodotObject() is AtlasTexture tile && sheet != null && tile.Region == (Rect2)sheet.Region(0),
                "The project filesystem displays the first cell of a saved sprite sheet as its thumbnail");
            using var registry = new ActorRegistry();
            using var catalog = new ActorDefinitionOperations();
            using var timeline = new ActorTimeline();
            catalog.register_basic_actors(registry);
            string file = ProjectSettings.GlobalizePath(path);
            StringName actorType = ActorFileImport.type_for_path(file);
            var imageDefinition = registry.get_definition(actorType);
            var clip = imageDefinition == null ? null : timeline.create_actor(imageDefinition, 1, ActorFileImport.values_for_path(file, registry));
            bool placed = clip?.duration == .75 && timeline.selected_actor()?.get_value("sprite_sheet").AsString() == file;
            timeline.undo();
            Check(placed && timeline.clips.Count == 0, "Timeline placement creates an undoable 2D Image clip with the sheet's duration");
            timeline.ReleaseHistory();
            var runtime = new ActorUIRuntime { actor = new ActorData { id = ActorData.new_id(), type_id = "image_2d" } };
            AddChild(runtime);
            try
            {
                using var values = new Settings { ["sprite_sheet"] = path, ["size"] = new Vector2(40, 40) };
                runtime.evaluate(.75, values);
                bool pingPong = sheet != null && runtime.visual.texture is AtlasTexture frame && frame.Region == (Rect2)sheet.Region(1);
                runtime.evaluate(0, values);
                Check(pingPong && sheet != null && runtime.visual.texture is AtlasTexture rewind && rewind.Region == (Rect2)sheet.Region(0) &&
                    runtime.bounds().Position.IsEqualApprox(new Vector2(-10, -30)),
                    "The 2D Image actor uses the saved pivot and rewinds to the correct atlas tile");
            }
            finally { runtime.QueueFree(); }
            var viewport = new SubViewport { Size = new Vector2I(32, 32), TransparentBg = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            AddChild(viewport);
            var particleRuntime = new ActorUIRuntime { actor = new ActorData { id = ActorData.new_id(), type_id = "particles_2d" } };
            viewport.AddChild(particleRuntime);
            try
            {
                particleRuntime.particles_2d!.Emitting = false;
                particleRuntime.particles_2d.Visible = false;
                particleRuntime.anchor.Position = Vector2.One * 16;
                var stack = new ParticleEmitterStack(particleRuntime);
                using var emitter = ParticleEmitterStack.NewEmitter(true, "Sprite particle");
                emitter["sprite_sheet"] = path;
                emitter["size"] = 12;
                emitter["amount"] = 1;
                emitter["burst"] = true;
                emitter["gravity"] = Vector3.Zero;
                emitter["velocity"] = 0;
                emitter["fade"] = false;
                using var rows = new Settings { ["sprite"] = emitter };
                using var arrangement = new Settings { ["rows"] = rows, ["order"] = new[] { "sprite" } };
                using var values = new Settings { [ParticleEmitterStack.Property] = arrangement };
                stack.Update(values, .4);
                async Task<Color> SampleParticle(double time)
                {
                    stack.Seek(time, false);
                    for (int index = 0; index < 8; index++) await Frame();
                    using var image = viewport.GetTexture().GetImage();
                    return image?.GetPixel(16, 16) ?? default;
                }
                var green = await SampleParticle(.4);
                var blue = await SampleParticle(.65);
                Check(green.G > .7f && green.R < .1f && green.B < .1f && blue.B > .9f && blue.G < .1f,
                    $"A GPU particle samples the correct baked tile while scrubbing ({green}/{blue})");
            }
            finally { viewport.QueueFree(); }
            bool rejected = false;
            try { using var oversize = new CompositeSpriteBake(options with { Size = new Vector2I(8192, 8192) }, document.canvas_size, document.duration); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected, "The sprite sheet rejects oversized grids before allocating the atlas");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private async Task VerifySceneReflections(CompositingWorkspace workspace)
    {
        string path = $"user://reflection_scene_{ActorData.new_id()}.tres";
        var view = new Transform3D(new Basis(Vector3.Right, -Mathf.Atan2(2, 5)), new Vector3(0, 2, 5));
        using var scene = new ActorSceneData { editor_camera_transform = view };
        ActorData Add(string kind, Vector3 position, double start = 0, double duration = 1)
        {
            var actor = new ActorData { id = ActorData.new_id(), type_id = kind, display_name = kind };
            actor.set_value("position", position);
            scene.actors.Add(actor);
            scene.clips.Add(ActorClip.create(actor, start, duration));
            return actor;
        }
        var receiver = Add("reflection_catcher", Vector3.Zero);
        receiver.set_value("plane_size", new Vector2(4, 6));
        var outside = Add("reflection_catcher", Vector3.Right * 30);
        Add("basic_shape", Vector3.Up);
        Add("basic_shape", view.Origin.Lerp(Vector3.Down, .25f), .5).set_value("box_size", Vector3.One * .25f);
        var proxy = Add("basic_shape", view.Origin.Lerp(Vector3.Down, .25f), 0, .125);
        proxy.set_value("box_size", Vector3.One * .25f);
        proxy.set_value("compositor_role", 2);
        Vector2I extent = new(112, 84);
        const float fov = 75;
        int ScreenRow(Vector3 point)
        {
            Vector3 local = view.AffineInverse() * point;
            float halfHeight = -local.Z * Mathf.Tan(Mathf.DegToRad(fov / 2));
            return (int)(extent.Y * (.5f - local.Y / (2 * halfHeight)));
        }
        try
        {
            if (ResourceSaver.Save(scene, path) != Error.Ok) throw new InvalidOperationException("Could not save the reflection test fixture.");
            using var composition = new CompositingDocument { canvas_size = extent };
            var layer = (CompositeLayer)composition.add_layer((int)CompositeLayer.Kind.Cgi, "Linked scene");
            layer.source_path = path;
            layer.settings["live_scene"] = true;
            using var graph = new CompositeGraph();
            var node = new CompositeGraphNode
            {
                kind = "Scene Reflections",
                settings = new Settings { ["layer_id"] = layer.id, ["receiver"] = receiver.id, ["opacity"] = .8, ["roughness"] = 0, ["fresnel"] = 0 }
            };
            graph.nodes.Add(node);
            async Task<CompositeBuffer?> Render(double time = .25)
            {
                for (int attempt = 0; attempt < 180; attempt++)
                {
                    var data = workspace.evaluator.evaluate_node_output(composition, graph, node.id, time);
                    if (data != null || !CompositeSceneRenderHost.Pending(workspace.evaluator.last_error)) return data;
                    await Frame();
                }
                return null;
            }
            using var reflection = await Render();
            int mirrorRow = ScreenRow(Vector3.Down), beautyRow = ScreenRow(Vector3.Up);
            float mirrored = reflection?.image?.GetPixel(extent.X / 2, mirrorRow).A ?? -1;
            float original = reflection?.image?.GetPixel(extent.X / 2, beautyRow).A ?? -1;
            Check(mirrored > .7f && original is >= 0 and < .01f,
                $"The planar reflection follows the actual camera perspective and leaves the original plate transparent ({mirrored:F2}/{original:F2}) {workspace.evaluator.last_error}");
            node.settings["receiver"] = outside.id;
            using var masked = await Render();
            Check(masked?.image?.GetPixel(extent.X / 2, mirrorRow).A is >= 0 and < .01f,
                "The selected receiver bounds clip a reflected subject outside the catcher's footprint");
            node.settings["receiver"] = receiver.id;
            using var occluded = await Render(.6);
            Check(occluded?.image?.GetPixel(extent.X / 2, mirrorRow).A is >= 0 and < .01f,
                "Foreground geometry occludes a planar reflection at the matching timeline frame");
            using var proxyOccluded = await Render(.05);
            Check(proxyOccluded?.image?.GetPixel(extent.X / 2, mirrorRow).A is >= 0 and < .01f,
                "Depth-only reconstructed foreground geometry occludes the reflection without appearing in mirror beauty");
            using var restored = await Render(.25);
            Check(restored?.image?.GetPixel(extent.X / 2, mirrorRow).A > .7f,
                "Seeking back after a proxy-only reflection capture restores the correct catcher coverage");
            using var frontDepth = Image.CreateEmpty(extent.X, extent.Y, false, Image.Format.Rf);
            frontDepth.Fill(new Color(.5f, 0, 0));
            using var frontTexture = ImageTexture.CreateFromImage(frontDepth);
            using var behindDepth = Image.CreateEmpty(extent.X, extent.Y, false, Image.Format.Rf);
            behindDepth.Fill(new Color(100, 0, 0));
            using var behindTexture = ImageTexture.CreateFromImage(behindDepth);
            var measured = new CompositeGraphNode { kind = "Depth Map", settings = new Settings { ["texture"] = frontTexture } };
            graph.nodes.Add(measured);
            graph.connections.Add(new CompositeGraphConnection { from_node = measured.id, from_port = "depth", to_node = node.id, to_port = "occluder_depth" });
            using var heldOut = await Render(.25);
            Check(heldOut?.image?.GetPixel(extent.X / 2, mirrorRow).A is >= 0 and < .01f,
                "Measured foreground depth masks the reflection at its receiver, without proxy geometry");
            measured.settings["texture"] = behindTexture;
            using var unblocked = await Render(.25);
            Check(unblocked?.image?.GetPixel(extent.X / 2, mirrorRow).A > .7f,
                "Measured geometry behind the reflection receiver preserves its contribution");
            node.settings["roughness"] = 1.0;
            using var rough = await Render(.25);
            bool softened = false, spread = false;
            if (rough?.image is { } blur && unblocked?.image is { } sharp)
                for (int y = 0; y < extent.Y; y++)
                    for (int x = 0; x < extent.X; x++)
                    {
                        float a = sharp.GetPixel(x, y).A, b = blur.GetPixel(x, y).A;
                        softened |= a > .6f && b < a - .02f;
                        spread |= a < .01f && b > .02f;
                    }
            Check(softened && spread, "Rough reflections soften and spread the reflected silhouette on the receiver");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private async Task VerifySceneShadows(CompositingWorkspace workspace)
    {
        string path = $"user://shadow_scene_{ActorData.new_id()}.tres";
        using var scene = new ActorSceneData
        {
            editor_camera_transform = new Transform3D(new Basis(Vector3.Right, -Mathf.Pi / 2), Vector3.Up * 5)
        };
        void Actor(string kind, Settings fields, double start = 0, double duration = 1)
        {
            var actor = new ActorData { id = ActorData.new_id(), type_id = kind, display_name = kind };
            foreach (var field in fields) actor.set_value(field.Key.AsStringName(), field.Value);
            scene.actors.Add(actor);
            scene.clips.Add(ActorClip.create(actor, start, duration));
        }
        Actor("shadow_catcher", new Settings { ["plane_size"] = new Vector2(16, 16) });
        Actor("basic_shape", new Settings { ["position"] = Vector3.Up, ["box_size"] = Vector3.One });
        Actor("basic_shape", new Settings
        {
            ["position"] = Vector3.Up * 3, ["box_size"] = Vector3.One * .45f,
            ["compositor_role"] = 2
        }, .5, .5);
        Actor("directional_light", new Settings
        {
            ["rotation"] = new Vector3(-90, 0, 0), ["shadows"] = true, ["energy"] = 1.0,
            ["shadow_normal_bias"] = 0.0, ["shadow_bias"] = .01, ["shadow_max_distance"] = 20.0
        });
        try
        {
            if (ResourceSaver.Save(scene, path) != Error.Ok) throw new InvalidOperationException("Could not save the shadow test fixture.");
            using var composition = new CompositingDocument { canvas_size = new Vector2I(112, 84) };
            var layer = (CompositeLayer)composition.add_layer((int)CompositeLayer.Kind.Cgi, "Linked scene");
            layer.source_path = path;
            layer.settings["live_scene"] = true;
            var graph = new CompositeGraph();
            var node = new CompositeGraphNode { kind = "Scene Shadows", settings = new Settings { ["layer_id"] = layer.id } };
            graph.nodes.Add(node);
            async Task<CompositeBuffer?> RenderShadow(double time)
            {
                CompositeBuffer? result = null;
                for (int i = 0; i < 180; i++)
                {
                    result = workspace.evaluator.evaluate_node_output(composition, graph, node.id, time);
                    if (result != null || !CompositeSceneRenderHost.Pending(workspace.evaluator.last_error)) break;
                    await Frame();
                }
                return result;
            }
            using (var frame = await RenderShadow(.25))
            {
                Color shadow = frame?.image?.GetPixel(56, 42) ?? default;
                Color clear = frame?.image?.GetPixel(15, 15) ?? default;
                float max = 0;
                if (frame?.image is { } image)
                    for (int y = 0; y < image.GetHeight(); y++)
                    for (int x = 0; x < image.GetWidth(); x++)
                        max = Math.Max(max, image.GetPixel(x, y).A);
                Check(frame?.image != null && shadow.A > .2f && shadow.R < .1f && clear.A < .05f,
                    $"The independent shadow pass contains the caster's shadow and a transparent lit area ({shadow.A:F2}/{clear.A:F2}, max {max:F2})");
            }
            using (var blocked = await RenderShadow(.75))
            {
                Check(blocked?.image != null && blocked.image.GetPixel(56, 42).A < .05f,
                    "A depth-only real surface in front of the receiver suppresses differential CGI shadow coverage");
            }
            using (var rewind = await RenderShadow(.25))
            {
                Check(rewind?.image != null && rewind.image.GetPixel(56, 42).A > .2f,
                    "Seeking before the foreground proxy restores the shadow without stale pass state");
            }
            using var frontDepth = Image.CreateEmpty(112, 84, false, Image.Format.Rf);
            frontDepth.Fill(new Color(.5f, 0, 0));
            using var frontTexture = ImageTexture.CreateFromImage(frontDepth);
            using var receiverDepth = Image.CreateEmpty(112, 84, false, Image.Format.Rf);
            receiverDepth.Fill(new Color(5, 0, 0));
            using var receiverTexture = ImageTexture.CreateFromImage(receiverDepth);
            var measured = new CompositeGraphNode { kind = "Depth Map", settings = new Settings { ["texture"] = frontTexture } };
            graph.nodes.Add(measured);
            graph.connections.Add(new CompositeGraphConnection { from_node = measured.id, from_port = "depth", to_node = node.id, to_port = "occluder_depth" });
            using (var hidden = await RenderShadow(.25))
                Check(hidden?.image?.GetPixel(56, 42).A is >= 0 and < .01f,
                    "Measured foreground depth masks a CGI shadow without a native proxy");
            measured.settings["texture"] = receiverTexture;
            using (var contact = await RenderShadow(.25))
                Check(contact?.image?.GetPixel(56, 42).A > .2f,
                    "Matching measured receiver depth preserves the CGI shadow at contact");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private async Task VerifySynchronizedAudio(CompositingWorkspace workspace)
    {
        string ffmpeg = ActorVideo.executable("ffmpeg");
        if (ffmpeg.Length == 0) return;
        string token = ActorData.new_id();
        string footage = $"user://tone_source_{token}.mp4", output = $"user://tone_result_{token}.mp4", wave = $"user://tone_test_{token}.wav";
        string Absolute(string path) => ProjectSettings.GlobalizePath(path);
        int RunEncoder(params string[] args)
        {
            using var messages = new GArray();
            int exit = OS.Execute(ffmpeg, args, messages);
            if (exit != 0) GD.Print(string.Join("", messages.Select(message => message.AsString())));
            return exit;
        }
        try
        {
            int generated = RunEncoder("-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=c=red:s=32x24:r=8:d=1.2",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=1.2",
                "-shortest", "-c:v", "libx264", "-c:a", "aac", Absolute(footage));
            Check(generated == 0, "Generated the isolated video and tone fixture");
            if (generated != 0) return;
            using var composition = new CompositingDocument { canvas_size = new Vector2I(32, 24), duration = .875, frame_rate = 8 };
            var clip = Add(composition, CompositeLayer.Kind.Video, "Trimmed source");
            clip.source_path = footage;
            clip.start_time = .25;
            clip.end_time = .75;
            clip.source_time_offset = .125;
            clip.playback_speed = 1.5;
            workspace.open_source(composition, new Settings());
            bool saved = await Finished(workspace.export_video(output));
            using var format = ActorVideo.info(output);
            Check(saved && format.TryGetValue("audio", out var audio) && audio.AsBool(), "The composition renders an audio stream from visible footage");
            if (saved)
            {
                using var probe = new GArray();
                int exit = OS.Execute(ActorVideo.executable("ffprobe"), new[]
                {
                    "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=color_space,color_transfer,color_primaries,color_range",
                    "-of", "default=noprint_wrappers=1", Absolute(output)
                }, probe);
                string tags = string.Join("\n", probe.Select(item => item.AsString()));
                Check(exit == 0 && tags.Contains("color_range=tv") && tags.Contains("color_space=bt709") &&
                    tags.Contains("color_transfer=bt709") && tags.Contains("color_primaries=bt709"),
                    "Encoded MP4 carries Rec.709 matrix, transfer, primaries and limited-range metadata");
            }
            if (!saved || RunEncoder("-nostdin", "-v", "error", "-i", Absolute(output), "-vn", "-ac", "1", "-ar", "48000", Absolute(wave)) != 0) return;
            using var signal = AudioStreamWav.LoadFromFile(Absolute(wave));
            byte[] bytes = signal.Data;
            double Mean(double from, double to)
            {
                long total = 0;
                int start = (int)(from * 48000), end = Math.Min(bytes.Length / 2, (int)(to * 48000));
                if (end <= start) return 0;
                for (int i = start; i < end; i++)
                    total += Math.Abs((int)System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2, 2)));
                return (double)total / (end - start);
            }
            double before = Mean(.03, .2), audible = Mean(.32, .55), after = Mean(.79, .83);
            Check(signal.GetLength() >= .8 && before < 40 && audible > 500 && after < 100,
                $"Rendered audio starts and ends at the trimmed clip boundaries ({before:F1}/{audible:F1}/{after:F1})");
        }
        finally
        {
            DirAccess.RemoveAbsolute(footage);
            DirAccess.RemoveAbsolute(output);
            DirAccess.RemoveAbsolute(wave);
        }
    }

    private async Task VerifySceneRender(CompositingWorkspace workspace)
    {
        string path = $"user://linked_scene_{ActorData.new_id()}.tres";
        string shaderPath = path.GetBaseName() + ".gdshader";
        string includePath = path.GetBaseName() + "_geometry.gdshaderinc";
        string nestedPath = path.GetBaseName() + "_time.gdshaderinc";
        var actor = new ActorData { id = ActorData.new_id(), type_id = "basic_shape_2d", display_name = "Red panel" };
        actor.set_value("color", Colors.Red);
        actor.set_value("size", new Vector2(24, 24));
        using var scene = new ActorSceneData();
        scene.actors.Add(actor);
        scene.clips.Add(ActorClip.create(actor, 0, .5));
        var solid = new ActorData { id = ActorData.new_id(), type_id = "basic_shape", display_name = "Depth subject" };
        solid.set_value("position", new Vector3(0, 0, -4));
        using var material = new ActorObjectData { type_id = "material" };
        material.set_value("emission_enabled", true);
        material.set_value("emission_color", new Color(1, .25f, 0));
        material.set_value("emission_energy", 2.0);
        using var materialOperations = new ActorDataOperations();
        solid.set_value("material", materialOperations.from_object(material));
        var movement = new ActorAnimationTrack { path = new[] { "position" } };
        movement.keys.Add(new ActorKeyframe { time = 0, value = new Vector3(-.5f, .3f, -4) });
        movement.keys.Add(new ActorKeyframe { time = .25, value = new Vector3(0, 0, -4) });
        solid.animation_tracks.Add(movement);
        scene.actors.Add(solid);
        scene.clips.Add(ActorClip.create(solid, 0, .5));
        var shared = new ActorData { id = ActorData.new_id(), type_id = "basic_shape", display_name = "Shared material subject" };
        shared.set_value("position", new Vector3(1.25f, 0, -4));
        shared.set_value("box_size", Vector3.One * .6f);
        shared.set_value("material", materialOperations.from_object(material));
        if (RenderingServer.GetCurrentRenderingMethod() == "forward_plus")
        {
            scene.actors.Add(shared);
            scene.clips.Add(ActorClip.create(shared, 0, .5));
        }
        var lamp = new ActorData { id = ActorData.new_id(), type_id = "directional_light", display_name = "Specular light" };
        lamp.set_value("energy", 5.0);
        scene.actors.Add(lamp);
        scene.clips.Add(ActorClip.create(lamp, 0, .5));
        using var customMaterial = new ActorObjectData { type_id = "shader_material" };
        string shaderActorId = "";
        try
        {
            if (RenderingServer.GetCurrentRenderingMethod() == "forward_plus")
            {
                using (var nested = Godot.FileAccess.Open(nestedPath, Godot.FileAccess.ModeFlags.Write))
                    nested.StoreString("float geometry_offset() { return TIME * 0.7; }");
                using (var include = Godot.FileAccess.Open(includePath, Godot.FileAccess.ModeFlags.Write))
                    include.StoreString($"#include \"{nestedPath.GetFile()}\"\nvoid vertex() {{ VERTEX.x += geometry_offset(); }}");
                using (var shader = Godot.FileAccess.Open(shaderPath, Godot.FileAccess.ModeFlags.Write))
                    shader.StoreString($$"""
                    /* The visible render_mode here belongs to a comment. */
                    shader_type spatial;
                    render_mode cull_disabled;
                    uniform float radiance = 0.3;
                    #include "{{includePath.GetFile()}}"
                    void fragment() {
                        if (UV.x < 0.2) { discard; }
                        ALBEDO = vec3(1.0, 0.0, 0.0);
                        EMISSION = vec3(0.0, radiance + TIME, 0.1);
                    }
                    """);
                using (var source = ResourceLoader.Load<Shader>(shaderPath))
                {
                    Check(source?.GetShaderUniformList().Count == 1, "The authored spatial shader compiles with nested relative includes");
                    using var timed = ActorShaderTime.prepare(ShaderIncludes.Expand(source!));
                    Check(timed["code"].AsString().Contains("geometry_offset() { return kiwi_timeline_time * 0.7; }") &&
                        source!.Code.Contains("#include"), "Runtime inlines nested timeline TIME without modifying the authored shader");
                }
                var custom = new ActorData { id = ActorData.new_id(), type_id = "basic_shape", display_name = "Shader emission" };
                shaderActorId = custom.id;
                custom.set_value("position", new Vector3(0, 0, -4));
                customMaterial.set_value("shader_path", shaderPath);
                customMaterial.set_value("uniforms", new Settings { ["radiance"] = 1.8 });
                custom.set_value("material", materialOperations.from_object(customMaterial));
                scene.actors.Add(custom);
                scene.clips.Add(ActorClip.create(custom, .5, .25));
            }
            Check(ResourceSaver.Save(scene, path) == Error.Ok, "A saved Kiwi scene can be assigned as a render source");
            using var composition = new CompositingDocument { canvas_size = new Vector2I(64, 48) };
            var layer = (CompositeLayer)composition.add_layer((int)CompositeLayer.Kind.Cgi, "Linked scene");
            layer.source_path = path;
            layer.settings["live_scene"] = true;
            async Task<Image?> Render(double time)
            {
                for (int i = 0; i < 150; i++)
                {
                    var result = workspace.evaluator.evaluate(composition, time, false);
                    if (result != null) return result.image;
                    if (!CompositeSceneRenderHost.Pending(workspace.evaluator.last_error)) break;
                    await Frame();
                }
                GD.Print("Linked scene result: ", workspace.evaluator.last_error);
                return null;
            }
            using var visible = await Render(.25);
            using var hidden = await Render(.75);
            Check(visible != null && visible.GetPixel(32, 24).R > .9f && visible.GetPixel(0, 0).A < .01f,
                "The compositor samples live scene color and transparency on an isolated viewport");
            Check(hidden?.GetPixel(32, 24).A < .01f,
                "The live scene layer evaluates clip timing at the composition playhead");
            composition.frame_rate = 1;
            using var blurGraph = new CompositeGraph();
            var blurSource = new CompositeGraphNode { kind = "Layer Source", settings = new Settings { ["layer_id"] = layer.id } };
            var blur = new CompositeGraphNode { kind = "Motion Blur", settings = new Settings { ["shutter"] = 360, ["samples"] = 2 } };
            blurGraph.nodes.Add(blurSource);
            blurGraph.nodes.Add(blur);
            blurGraph.connections.Add(new CompositeGraphConnection
            {
                from_node = blurSource.id, from_port = "image", to_node = blur.id, to_port = "image"
            });
            using var motionSample = workspace.evaluator.evaluate_node_output(composition, blurGraph, blur.id, .5);
            var exposed = motionSample?.image?.GetPixel(32, 24) ?? default;
            Check(exposed.R > .9f && Math.Abs(exposed.A - .5f) < .03f,
                "Motion blur samples scene state across the shutter while preserving straight-alpha edge color");
            using var primedScene = workspace.evaluator.evaluate_node_output(composition, blurGraph, blurSource.id, .25);
            var sceneGrade = new CompositeGraphNode { kind = "Color Grade", settings = new Settings { ["exposure"] = .5 } };
            blurGraph.nodes.Add(sceneGrade);
            blurGraph.connections.Add(new CompositeGraphConnection
            {
                from_node = blurSource.id, from_port = "image", to_node = sceneGrade.id, to_port = "image"
            });
            int previousSourceHits = workspace.evaluator.SourceCacheHits;
            using var firstGrade = workspace.evaluator.evaluate_node_output(composition, blurGraph, sceneGrade.id, .25);
            sceneGrade.settings["exposure"] = 1.0;
            using var newGrade = workspace.evaluator.evaluate_node_output(composition, blurGraph, sceneGrade.id, .25);
            Check(workspace.evaluator.SourceCacheHits == previousSourceHits + 2 &&
                firstGrade?.image?.GetPixel(32, 24).R is > 1.2f and < 1.6f &&
                newGrade?.image?.GetPixel(32, 24).R is > 1.7f,
                "Editing the grade reuses the cached live CGI source frame while recomputing the grade");
            if (RenderingServer.GetRenderingDevice() != null)
            {
                var graph = new CompositeGraph();
                var depth = new CompositeGraphNode { kind = "Scene Depth", settings = new Settings { ["layer_id"] = layer.id } };
                graph.nodes.Add(depth);
                CompositeBuffer? depthResult = null;
                for (int i = 0; i < 150; i++)
                {
                    depthResult = workspace.evaluator.evaluate_node_output(composition, graph, depth.id, .25);
                    if (depthResult != null || !CompositeSceneRenderHost.Pending(workspace.evaluator.last_error)) break;
                    await Frame();
                }
                using (depthResult)
                {
                    if (depthResult?.image == null) GD.Print("Depth result: ", workspace.evaluator.last_error);
                    Check(depthResult?.image?.GetPixel(32, 24).R is > 3 and < 4.1f &&
                        depthResult.image.GetPixel(0, 0).R == 0 && depthResult.depth_units == "meters",
                        "A live scene pass reads actual view-space depth and leaves the background invalid");
                }
                if (RenderingServer.GetCurrentRenderingMethod() == "forward_plus")
                {
                    var normals = new CompositeGraphNode { kind = "Scene Normals", settings = new Settings { ["layer_id"] = layer.id } };
                    var matte = new CompositeGraphNode { kind = "Normal Matte" };
                    graph.nodes.Add(normals);
                    graph.nodes.Add(matte);
                    graph.connections.Add(new CompositeGraphConnection
                    {
                        from_node = normals.id, from_port = "normals", to_node = matte.id, to_port = "normals"
                    });
                    for (int attempt = 0; attempt < 150; attempt++)
                    {
                        using var data = workspace.evaluator.evaluate_node_output(composition, graph, normals.id, .25);
                        if (data?.image is { } surface)
                        {
                            var normal = surface.GetPixel(32, 24);
                            GD.Print($"Surface sample {normal}");
                            Check(data.channel_layout == "normal_roughness" && normal.B > .95f && normal.A is >= 0 and <= 1 &&
                                surface.GetPixel(0, 0).A < 0, "The geometry pass preserves signed view-space normals, roughness and invalid pixels");
                            using var mask = workspace.evaluator.evaluate_node_output(composition, graph, matte.id, .25);
                            Check(mask?.image?.GetPixel(32, 24).R > .95f && mask.image.GetPixel(0, 0).R < .01f,
                                "A connected Normal Matte isolates surfaces facing the chosen direction");
                            break;
                        }
                        if (attempt == 149 || !CompositeSceneRenderHost.Pending(workspace.evaluator.last_error))
                        {
                            Check(false, "Scene normal capture completed: " + workspace.evaluator.last_error);
                            break;
                        }
                        await Frame();
                    }
                    composition.frame_rate = 4;
                    var specular = new CompositeGraphNode { kind = "Scene Specular", settings = new Settings { ["layer_id"] = layer.id } };
                    graph.nodes.Add(specular);
                    for (int attempt = 0; attempt < 150; attempt++)
                    {
                        using var data = workspace.evaluator.evaluate_node_output(composition, graph, specular.id, .25);
                        if (data?.image is { } attachment)
                        {
                            var highlight = attachment.GetPixel(32, 24);
                            Check(data.color_space == "linear_srgb" && highlight.A > .95f && highlight.R > .005f &&
                                attachment.GetPixel(0, 0).A < .01f,
                                $"Scene Specular captures separate lighting over geometry in scene-linear RGB ({highlight})");
                            break;
                        }
                        if (attempt == 149 || !CompositeSceneRenderHost.Pending(workspace.evaluator.last_error))
                        {
                            Check(false, "Scene specular capture completed: " + workspace.evaluator.last_error);
                            break;
                        }
                        await Frame();
                    }
                    var emission = new CompositeGraphNode { kind = "Scene Emission", settings = new Settings { ["layer_id"] = layer.id } };
                    graph.nodes.Add(emission);
                    for (int attempt = 0; attempt < 150; attempt++)
                    {
                        using var data = workspace.evaluator.evaluate_node_output(composition, graph, emission.id, .25);
                        if (data?.image is { } attachment)
                        {
                            var radiance = attachment.GetPixel(32, 24);
                            Check(data.color_space == "linear_srgb" && radiance.R > 1.5f && radiance.A > .95f &&
                                radiance.B < .01f && attachment.GetPixel(0, 0).A < .01f,
                                $"The material emission pass isolates scene-linear HDR radiance from light and background ({radiance})");
                            break;
                        }
                        if (attempt == 149 || !CompositeSceneRenderHost.Pending(workspace.evaluator.last_error))
                        {
                            Check(false, "Scene emission capture completed: " + workspace.evaluator.last_error);
                            break;
                        }
                        await Frame();
                    }
                    for (int attempt = 0; attempt < 150; attempt++)
                    {
                        using var data = workspace.evaluator.evaluate_node_output(composition, graph, emission.id, .5);
                        if (data?.image is { } attachment)
                        {
                            var radiance = attachment.GetPixel(32, 24);
                            Check(radiance.R < .02f && radiance.G is > 2.24f and < 2.36f &&
                                radiance.B is > .08f and < .13f && radiance.A > .95f &&
                                attachment.GetPixel(0, 0).A < .01f,
                                $"Custom spatial shader emission retains uniforms, timeline time and HDR radiance ({radiance})");
                            break;
                        }
                        if (attempt == 149 || !CompositeSceneRenderHost.Pending(workspace.evaluator.last_error))
                        {
                            Check(false, "Custom shader emission capture completed: " + workspace.evaluator.last_error);
                            break;
                        }
                        await Frame();
                    }
                    var identity = new CompositeGraphNode { kind = "Scene Object IDs", settings = new Settings { ["layer_id"] = layer.id } };
                    var objectMatte = new CompositeGraphNode { kind = "Object Matte", settings = new Settings { ["actor_id"] = solid.id } };
                    graph.nodes.Add(identity);
                    graph.nodes.Add(objectMatte);
                    graph.connections.Add(new CompositeGraphConnection
                    {
                        from_node = identity.id, from_port = "ids", to_node = objectMatte.id, to_port = "ids"
                    });
                    async Task<CompositeBuffer?> RenderObject(CompositeGraphNode node, double at)
                    {
                        for (int attempt = 0; attempt < 150; attempt++)
                        {
                            var value = workspace.evaluator.evaluate_node_output(composition, graph, node.id, at);
                            if (value != null || !CompositeSceneRenderHost.Pending(workspace.evaluator.last_error)) return value;
                            await Frame();
                        }
                        return null;
                    }
                    Vector2I sharedPixel = new(-1, -1);
                    using (var identities = await RenderObject(identity, .25))
                    {
                        Color center = identities?.image?.GetPixel(32, 24) ?? default;
                        int renderedId = CompositeObjectIds.Decode(center.R, center.G, center.B);
                        bool matched = identities?.Identities?.TryGetValue(solid.id, out int authoredId) == true && authoredId == renderedId;
                        Check(identities?.channel_layout == CompositeObjectIds.Layout && identities.color_space == "data" &&
                            matched && center.A > .95f && identities.image!.GetPixel(0, 0).A < .01f,
                            $"Scene Object IDs preserves the rendered actor identity and background validity ({renderedId}, {center})");
                        if (identities?.image is { } objectPixels && identities.Identities?.TryGetValue(shared.id, out int wanted) == true)
                            for (int x = 35; x < 64; x++)
                            {
                                Color sample = objectPixels.GetPixel(x, 24);
                                if (sample.A < .95f || CompositeObjectIds.Decode(sample.R, sample.G, sample.B) != wanted) continue;
                                sharedPixel = new Vector2I(x, 24);
                                break;
                            }
                    }
                    using (var matteVisible = await RenderObject(objectMatte, .25))
                    using (var mattePastClip = await RenderObject(objectMatte, .5))
                        Check(matteVisible?.image?.GetPixel(32, 24).R > .95f &&
                            matteVisible.image.GetPixel(0, 0).R < .01f && mattePastClip?.image?.GetPixel(32, 24).R < .01f,
                            "An Object Matte isolates the selected actor and follows the clip boundary");
                    using (var customIds = await RenderObject(identity, .5))
                    using (var customEmission = await RenderObject(emission, .5))
                    {
                        bool ready = customIds?.image is { } && customEmission?.image is { } &&
                            customIds.Identities?.ContainsKey(shaderActorId) == true;
                        int match = 0, mismatch = 0;
                        if (ready)
                        {
                            int id = customIds!.Identities![shaderActorId];
                            for (int y = 0; y < 48; y++)
                            for (int x = 0; x < 64; x++)
                            {
                                Color sample = customIds.image!.GetPixel(x, y);
                                bool isActor = sample.A > .95f && CompositeObjectIds.Decode(sample.R, sample.G, sample.B) == id;
                                bool hasCoverage = customEmission!.image!.GetPixel(x, y).A > .95f;
                                if (isActor && hasCoverage) match++;
                                if (isActor != hasCoverage) mismatch++;
                            }
                        }
                        Check(ready && match > 50 && mismatch < 4,
                            $"Object IDs follow nested shader displacement and fragment discard ({match} matched, {mismatch} differed)");
                    }
                    var inspector = new VBoxContainer();
                    workspace.AddChild(inspector);
                    using (var controls = new CompositeGraphInspector())
                        controls.build(inspector, composition, graph, objectMatte.id, workspace);
                    var actorPicker = inspector.GetNodeOrNull<OptionButton>("ObjectMatteActor");
                    Check(actorPicker?.GetItemMetadata(actorPicker.Selected).AsString() == solid.id,
                        "The Object Matte picker lists actors from the connected scene and restores the selection");
                    inspector.QueueFree();

                    var materialIds = new CompositeGraphNode { kind = "Scene Material IDs", settings = new Settings { ["layer_id"] = layer.id } };
                    graph.nodes.Add(materialIds);
                    using (var sameMaterial = await RenderObject(materialIds, .25))
                    using (var changedMaterial = await RenderObject(materialIds, .5))
                    {
                        int Read(CompositeBuffer? buffer, Vector2I pixel)
                        {
                            if (buffer?.image == null || pixel.X < 0) return 0;
                            Color sample = buffer.image.GetPixelv(pixel);
                            return sample.A > .95f ? CompositeObjectIds.Decode(sample.R, sample.G, sample.B) : 0;
                        }
                        int originalId = Read(sameMaterial, new Vector2I(32, 24));
                        int sharedId = Read(sameMaterial, sharedPixel);
                        int nextId = Read(changedMaterial, new Vector2I(32, 24));
                        Check(sameMaterial?.channel_layout == CompositeMaterialIds.Layout && sameMaterial.color_space == "data" &&
                            originalId > 0 && originalId == sharedId && nextId > 0 && nextId != originalId &&
                            sameMaterial.Identities?.Values.Contains(originalId) == true,
                            $"Material IDs match on shared resources and change with a different active material ({originalId}/{sharedId}/{nextId})");
                    }

                    var motion = new CompositeGraphNode { kind = "Scene Motion", settings = new Settings { ["layer_id"] = layer.id } };
                    graph.nodes.Add(motion);
                    for (int attempt = 0; attempt < 150; attempt++)
                    {
                        using var data = workspace.evaluator.evaluate_node_output(composition, graph, motion.id, .25);
                        if (data?.image is { } field)
                        {
                            var displacement = field.GetPixel(32, 24);
                            GD.Print($"Motion sample {displacement}");
                            Check(data.channel_layout == "motion_xy" && displacement.R < -2 && displacement.G < -1 &&
                                displacement.A > .95f && field.GetPixel(0, 0).A < .01f,
                                "The geometry pass captures moving 3D geometry as signed backward pixel displacement");
                            break;
                        }
                        if (attempt == 149 || !CompositeSceneRenderHost.Pending(workspace.evaluator.last_error))
                        {
                            Check(false, "Scene motion capture completed: " + workspace.evaluator.last_error);
                            break;
                        }
                        await Frame();
                    }
                }
                composition.graphs.Add(graph);
                composition.duration = .25;
                layer.source_time_offset = .25;
                string output = $"user://metric_pass_{ActorData.new_id()}";
                try
                {
                    bool started = workspace.media_exporter.StartPass(composition, output, graph.id, depth.id);
                    bool saved = started && await Finished(new Signal(workspace.media_exporter, CompositeWorkspaceExporter.SignalName.completed));
                    string? file = DirAccess.GetFilesAt(output).FirstOrDefault(name => name.EndsWith(".exr"));
                    using var data = file == null ? null : Image.LoadFromFile(ProjectSettings.GlobalizePath(output.PathJoin(file)));
                    Check(saved && data?.GetPixel(32, 24).R is > 3 and < 4.1f, "Saving a selected depth pass retains actual view-space meters in EXR");
                    string? sidecar = DirAccess.GetFilesAt(output).FirstOrDefault(name => name.EndsWith("frames.json"));
                    string metadata = sidecar == null ? "" : Godot.FileAccess.GetFileAsString(output.PathJoin(sidecar));
                    Check(metadata.Contains("\"depth_units\": \"meters\"") && metadata.Contains("\"width\": 64") &&
                        metadata.Contains(file ?? "missing.exr"), "EXR pass metadata records the channel units, size and first frame identity");
                    if (graph.nodes.OfType<CompositeGraphNode>().FirstOrDefault(node => node.kind == "Scene Object IDs") is { } identity)
                    {
                        bool identityStarted = workspace.media_exporter.StartPass(composition, output, graph.id, identity.id);
                        bool identitySaved = identityStarted && await Finished(new Signal(workspace.media_exporter, CompositeWorkspaceExporter.SignalName.completed));
                        string? manifest = DirAccess.GetFilesAt(output).FirstOrDefault(name => name.EndsWith("Scene_Object_IDs_frames.json", StringComparison.Ordinal));
                        string content = manifest == null ? "" : Godot.FileAccess.GetFileAsString(output.PathJoin(manifest));
                        string? idFrame = DirAccess.GetFilesAt(output).FirstOrDefault(name => name.EndsWith("Scene_Object_IDs_000000.exr", StringComparison.Ordinal));
                        using var storedIds = idFrame == null ? null : Image.LoadFromFile(ProjectSettings.GlobalizePath(output.PathJoin(idFrame)));
                        Color stored = storedIds?.GetPixel(32, 24) ?? default;
                        Check(identitySaved && content.Contains(CompositeObjectIds.Layout) && content.Contains(solid.id) &&
                            CompositeObjectIds.Decode(stored.R, stored.G, stored.B) == CompositeObjectIds.Palette(scene.actors)[solid.id],
                            "The Object ID EXR sequence preserves the packed pixel and records the actor-to-ID map");
                    }
                    if (graph.nodes.OfType<CompositeGraphNode>().FirstOrDefault(node => node.kind == "Scene Material IDs") is { } materialIds)
                    {
                        bool startedIds = workspace.media_exporter.StartPass(composition, output, graph.id, materialIds.id);
                        bool savedIds = startedIds && await Finished(new Signal(workspace.media_exporter, CompositeWorkspaceExporter.SignalName.completed));
                        string? manifest = DirAccess.GetFilesAt(output).FirstOrDefault(name => name.EndsWith("Scene_Material_IDs_frames.json", StringComparison.Ordinal));
                        string content = manifest == null ? "" : Godot.FileAccess.GetFileAsString(output.PathJoin(manifest));
                        Check(savedIds && content.Contains(CompositeMaterialIds.Layout) && content.Contains("\"material_ids\": {") &&
                            content.Contains("embedded:"), "The Material ID EXR sequence preserves its material identity table");
                    }
                    if (graph.nodes.OfType<CompositeGraphNode>().FirstOrDefault(node => node.kind == "Scene Motion") is { } motion)
                    {
                        layer.source_time_offset = 0;
                        composition.duration = .5;
                        bool motionStarted = workspace.media_exporter.StartPass(composition, output, graph.id, motion.id);
                        bool motionSaved = motionStarted && await Finished(new Signal(workspace.media_exporter, CompositeWorkspaceExporter.SignalName.completed));
                        string? motionFile = DirAccess.GetFilesAt(output).FirstOrDefault(name => name.EndsWith("Scene_Motion_000001.exr"));
                        using var field = motionFile == null ? null : Image.LoadFromFile(ProjectSettings.GlobalizePath(output.PathJoin(motionFile)));
                        var vector = field?.GetPixel(32, 24) ?? default;
                        Check(motionSaved && vector.R < -2 && vector.G < -1 && vector.A > .95f,
                            "The EXR motion pass preserves signed pixel displacement in the second frame");
                    }
                }
                finally
                {
                    foreach (string name in DirAccess.GetFilesAt(output)) DirAccess.RemoveAbsolute(output.PathJoin(name));
                    DirAccess.RemoveAbsolute(output);
                }
            }
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            if (Godot.FileAccess.FileExists(shaderPath)) DirAccess.RemoveAbsolute(shaderPath);
            if (Godot.FileAccess.FileExists(includePath)) DirAccess.RemoveAbsolute(includePath);
            if (Godot.FileAccess.FileExists(nestedPath)) DirAccess.RemoveAbsolute(nestedPath);
        }
    }

    private async Task Verify(CompositingWorkspace workspace)
    {
        var extent = new Vector2I(8, 4);
        using var document = new CompositingDocument { title = "Workspace test", canvas_size = extent };
        document.layers.Clear();
        var background = (CompositeLayer)document.add_layer((int)CompositeLayer.Kind.Solid, "Background");
        background.color = new Color(0.2f, 0.1f, 0.05f, 1);
        await Frame();
        workspace.open_source(document, new Settings());
        await Frame();
        CompositingDocument Current() => (CompositingDocument)workspace.document;
        CompositeLayer Selected() => (CompositeLayer)Current().layer(workspace.selected_id)!;
        Check(workspace.image_view.Texture != null && workspace.dirty, "New compositions open into a live preview");
        workspace._toggle_scopes();
        var scopePanel = workspace.time_slider.GetParent().GetChildren().OfType<VBoxContainer>()
            .FirstOrDefault(candidate => candidate.GetChildren().OfType<CompositeScopes>().Any());
        Check(scopePanel?.Visible == true, "The preview can display color scopes");
        workspace._toggle_scopes();
        workspace._add_layer((int)CompositeLayer.Kind.Solid);
        Selected().color = Colors.Blue;
        workspace._render();
        Check(Current().layers.Count == 2 && workspace.image_view.Texture != null, "Editable layers preview immediately");
        workspace.undo();
        Check(Current().layers.Count == 1, "Adding a layer is undoable");
        workspace.redo();
        Check(Current().layers.Count == 2, "Redo restores the layer");
        using var previous = workspace.capture_state();
        workspace.open_source(new CompositingDocument(), new Settings());
        workspace.open_source(document, previous);
        workspace.undo();
        bool restoredHistory = Current().layers.Count == 1;
        workspace.redo();
        Check(restoredHistory && Current().layers.Count == 2, "Switching composition tabs retains unsaved edits and undo history");
        workspace._set_layer_property("Lock layer", "locked", true);
        workspace.undo();
        bool unlocked = !Selected().locked;
        workspace.redo();
        Check(unlocked && Selected().locked, "Lock changes participate in history");
        workspace._new_graph();
        workspace._add_graph_node("Solid Color");
        var graph = (CompositeGraph)Current().graphs[0];
        Check(graph.nodes.Count == 2 && graph.compile_errors().Length > 0, "Graph edits persist and disconnected required inputs report an error");
        workspace._set_mode(1);
        workspace._filter_graph_nodes("luma");
        Check(workspace.graph_search.Visible && workspace._graph_node_controls.Any(button => button.Text == "Luma Key" && button.Visible) &&
            workspace._graph_node_controls.Any(button => button.Text == "Image Source" && !button.Visible), "Graph node search filters by name");
        var source = graph.nodes.OfType<CompositeGraphNode>().Single(node => node.kind == "Solid Color");
        var output = graph.nodes.OfType<CompositeGraphNode>().Single(node => node.kind == "Output");
        source.position = new Vector2(500, 480);
        output.position = new Vector2(-300, -200);
        graph.connections.Add(new CompositeGraphConnection { from_node = source.id, from_port = "image", to_node = output.id, to_port = "image" });
        string sourceId = source.id, graphId = graph.id;
        workspace._arrange_graph_nodes();
        Check(source.position.X < output.position.X && source.position.Y == output.position.Y && graph.connections.Count == 1,
            "Arrange places connected nodes left to right without changing their connections");
        workspace.undo();
        var restored = (CompositeGraph)workspace._graph_by_id(graphId)!;
        Check(((CompositeGraphNode)restored.node(sourceId)!).position == new Vector2(500, 480) && restored.connections.Count == 1,
            "One undo restores node positions and connections");
        workspace.redo();
        await Frame();
        workspace._frame_graph_selection();
        Check(workspace.graph_edit.Zoom > 0 && workspace.graph_edit.ScrollOffset.IsFinite(), "Frame fits the selected node or the whole graph");
        foreach (var node in workspace.graph_edit.GetChildren().OfType<GraphNode>())
            workspace._graph_node_selected(node);
        workspace.graph_edit.EmitSignal(GraphEdit.SignalName.CopyNodesRequest);
        workspace.graph_edit.EmitSignal(GraphEdit.SignalName.PasteNodesRequest);
        var copied = (CompositeGraph)workspace._graph_by_id(graphId)!;
        var copiedIds = copied.nodes.OfType<CompositeGraphNode>().Skip(2).Select(node => node.id).ToHashSet();
        Check(copied.nodes.Count == 4 && copiedIds.Count == 2 && copied.output_node == output.id &&
            copied.connections.OfType<CompositeGraphConnection>().Any(edge => copiedIds.Contains(edge.from_node) && copiedIds.Contains(edge.to_node)) &&
            workspace.graph_edit.GetChildren().OfType<GraphNode>().Count(node => node.Selected) == 2,
            "Copy and paste clones the selected subgraph and selects the new nodes");
        workspace.undo();
        Check(((CompositeGraph)workspace._graph_by_id(graphId)!).nodes.Count == 2, "One undo removes the pasted subgraph");
        workspace.redo();
        Check(((CompositeGraph)workspace._graph_by_id(graphId)!).nodes.Count == 4, "Redo restores the copied nodes and connections");
        foreach (var node in workspace.graph_edit.GetChildren().OfType<GraphNode>().Where(node => copiedIds.Contains(node.GetMeta("composite_id").AsString())))
            workspace._graph_node_selected(node);
        workspace._add_graph_comment();
        var commented = (CompositeGraph)workspace._graph_by_id(graphId)!;
        var frame = workspace.graph_edit.GetChildren().OfType<GraphFrame>().Single(item => !item.IsQueuedForDeletion());
        Check(commented.comments.Count == 1 && commented.comments[0].members.ToHashSet().SetEquals(copiedIds) &&
            workspace.graph_edit.GetChildren().OfType<GraphNode>().Count(node => workspace.graph_edit.GetElementFrame(node.Name) == frame) == 2,
            "Comment frames attach selected nodes in the native graph view");
        var commentTitle = workspace.inspector.GetNode<LineEdit>("CommentTitle");
        commentTitle.EmitSignal(LineEdit.SignalName.TextSubmitted, "Color separation");
        Check(commented.comments[0].title == "Color separation", "The comment title is editable in the graph inspector");
        workspace.undo();
        Check(((CompositeGraph)workspace._graph_by_id(graphId)!).comments[0].title == "Comment", "Undo restores the comment title");
        workspace.redo();
        string framedPath = $"user://compositor_graph_frame_{ActorData.new_id()}.tres";
        try
        {
            bool saved = ResourceSaver.Save(Current(), framedPath) == Error.Ok;
            using var reopened = saved ? ResourceLoader.Load<CompositingDocument>(framedPath, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
            var persisted = (reopened?.graphs[0] as CompositeGraph)?.comments[0];
            Check(persisted?.title == "Color separation" && persisted.members.ToHashSet().SetEquals(copiedIds),
                "Comment membership and title survive saving and reopening");
        }
        finally { DirAccess.RemoveAbsolute(framedPath); }
        workspace.graph_edit.EmitSignal(GraphEdit.SignalName.DuplicateNodesRequest);
        var duplicatedFrame = (CompositeGraph)workspace._graph_by_id(graphId)!;
        Check(duplicatedFrame.comments.Count == 2 && duplicatedFrame.nodes.Count == 6 && duplicatedFrame.connections.Count == 3,
            "Duplicating a frame clones its enclosed subgraph");
        workspace.undo();
        var currentFrame = workspace.graph_edit.GetChildren().OfType<GraphFrame>().Single(item => !item.IsQueuedForDeletion());
        workspace._graph_node_selected(currentFrame);
        workspace.graph_edit.EmitSignal(GraphEdit.SignalName.DeleteNodesRequest, Variant.From(new Godot.Collections.Array<StringName> { currentFrame.Name }));
        var withoutFrame = (CompositeGraph)workspace._graph_by_id(graphId)!;
        Check(withoutFrame.comments.Count == 0 && withoutFrame.nodes.Count == 4 && withoutFrame.connections.Count == 2,
            "Deleting a comment frame preserves its nodes and edges");
        workspace.undo();
        Check(((CompositeGraph)workspace._graph_by_id(graphId)!).comments.Count == 1, "Undo restores the deleted frame");

        string folder = $"user://composite_sequence_{ActorData.new_id()}";
        const string scenePath = "user://compositing_workspace.tres", video = "user://compositing_workspace_fixture.mp4",
            unrelatedPath = "user://unrelated_composition.tres";
        try
        {
            workspace._save_path(scenePath);
            using var loaded = ResourceLoader.Load<CompositingDocument>(scenePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded?.validate().Length == 0 && loaded.layers.Count == 2 && loaded.graphs.Count == 1, "Workspace save retains layers and editable graph state");
            if (ActorVideo.executable("ffmpeg").Length > 0)
            {
                Current().duration = 0.25;
                Current().frame_rate = 8;
                Check(await Finished(workspace.export_video(video)) && Godot.FileAccess.GetFileAsBytes(video).Length > 0,
                    "The workspace encodes a synthetic scene clip");
            }
            workspace._set_mode(0);
            workspace._add_layer((int)CompositeLayer.Kind.Adjustment);
            string adjustmentId = Selected().id;
            workspace._refresh_inspector();
            var editor = workspace.inspector.GetChildren().OfType<Control>().FirstOrDefault(child => child.HasSignal("points_changed"));
            Check(editor != null, "Adjustment layer exposes a channel curve control");
            if (editor != null)
            {
                editor.EmitSignal("edit_started");
                editor.EmitSignal("points_changed", new GArray { Vector2.Zero, new Vector2(0.5f, 0.8f), Vector2.One });
                editor.EmitSignal("edit_finished");
                Settings Curves() => ((CompositeLayer)Current().layer(adjustmentId)!).settings.TryGetValue("curves", out var value)
                    ? value.AsGodotDictionary() : new Settings();
                Check(Curves()["master"].AsGodotArray().Count == 3, "Curve gesture updates the layer's master channel");
                workspace.undo();
                Check(!Curves().ContainsKey("master"), "Curve gestures commit one undo action");
            }
            workspace.selected_id = adjustmentId;
            workspace._refresh_inspector();
            if (workspace.inspector.FindChild("NeutralWhiteReference", true, false) is ColorPickerButton neutral)
            {
                var reference = new Color(.72f, .48f, .3f, 1);
                neutral.Color = reference;
                neutral.EmitSignal(ColorPickerButton.SignalName.PopupClosed);
                Settings Adjustment() => ((CompositeLayer)Current().layer(adjustmentId)!).settings;
                Check(Adjustment()["white_reference"].AsColor().IsEqualApprox(reference), "Adjustment properties save the neutral reference swatch");
                workspace.undo();
                Check(!Adjustment().ContainsKey("white_reference"), "Selecting a neutral reference is one undoable edit");
            }
            else Check(false, "The adjustment inspector exposes a neutral reference swatch");
            var group = (CompositeLayer)Current().add_layer((int)CompositeLayer.Kind.Group, "Hierarchy test");
            var child = (CompositeLayer)Current().add_layer((int)CompositeLayer.Kind.Solid, "Animated child");
            child.parent_id = group.id;
            Current().set_layer_key(child.id, "opacity", 0, 0.3);
            workspace.selected_id = group.id;
            int count = Current().layers.Count;
            workspace._duplicate_layer();
            CompositeLayer? ChildOf(CompositingDocument owner, string parentId) => owner.layers.OfType<CompositeLayer>().FirstOrDefault(item => item.parent_id == parentId);
            var duplicated = ChildOf(Current(), workspace.selected_id);
            Check(Current().layers.Count == count + 2 && duplicated != null && Current().has_layer_track(duplicated.id, "opacity"),
                "Group duplication preserves animated child hierarchy");
            workspace.undo();
            Check(Current().layers.Count == count, "Undo removes the complete duplicated hierarchy");
            workspace.selected_id = group.id;
            workspace._copy_layer();
            var destination = new CompositingWorkspace();
            AddChild(destination);
            try
            {
                await Frame();
                using var empty = new CompositingDocument { canvas_size = extent };
                destination.open_source(empty, new Settings());
                var other = (CompositingDocument)destination.document;
                int otherCount = other.layers.Count;
                destination._paste_layer();
                other = (CompositingDocument)destination.document;
                var pasted = ChildOf(other, destination.selected_id);
                Check(other.layers.Count == otherCount + 2 && pasted != null && other.has_layer_track(pasted.id, "opacity"),
                    "Copy and paste preserve animation across composition documents");
            }
            finally { destination.QueueFree(); }

            async Task<Image?> Sequence(string format)
            {
                if (!await Finished(workspace.export_sequence(folder, format))) return null;
                string? first = DirAccess.GetFilesAt(folder).FirstOrDefault(file => file.EndsWith($"_000000.{format}", StringComparison.Ordinal));
                return first == null ? null : Image.LoadFromFile(ProjectSettings.GlobalizePath(folder.PathJoin(first)));
            }
            using var png = await Sequence("png");
            Check(png?.GetSize() == extent, "PNG sequences preserve composition dimensions");
            Current().solo_layer_id = ((CompositeLayer)Current().layers[0]).id;
            ((CompositeLayer)Current().layers[0]).color = new Color(2, 0.5f, 0.25f, 0.4f);
            workspace.evaluator.clear_cache();
            using var exr = await Sequence("exr");
            var sample = exr?.GetPixel(0, 0) ?? default;
            Check(exr != null && sample.R > 1 && Math.Abs(sample.A - 0.4) < 0.01, "EXR preserves HDR intensity and fractional alpha");
            workspace._add_layer((int)CompositeLayer.Kind.Mask);
            string maskId = workspace.selected_id;
            var editRoto = workspace.inspector.GetChildren().OfType<Button>().FirstOrDefault(button => button.Text == "Edit Roto…");
            editRoto?.EmitSignal(Button.SignalName.Pressed);
            await Frame();
            var roto = workspace.GetChildren().OfType<ConfirmationDialog>().FirstOrDefault(dialog => dialog.Title == "Rotoscope");
            Check(roto?.Visible == true, "The mask inspector opens a native roto editor");
            if (roto != null)
            {
                roto.Hide();
                roto.EmitSignal(ConfirmationDialog.SignalName.Confirmed);
                Settings MaskSettings() => ((CompositeLayer)Current().layer(maskId)!).settings;
                Check(MaskSettings()[CompositeRoto.Property].AsGodotArray().Count == 1, "Applying roto writes editable shape data to the mask");
                workspace.undo();
                bool removed = !MaskSettings().ContainsKey(CompositeRoto.Property);
                workspace.redo();
                Check(removed && MaskSettings().ContainsKey(CompositeRoto.Property), "A roto edit can be undone and redone as one action");
            }
            await VerifyRotoTrackingDialog();
            // Finish the deferred workspace teardown before constructing the
            // next editor, and exercise the resource-copy path after GC.
            await Frame();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Frame();
            await VerifyTemporalCleanPlate();
            if (System.Environment.GetEnvironmentVariable("KIWI_TEST_MATTE_MODEL") is { Length: > 0 } matteModel)
            {
                await VerifySubjectSuggestion(matteModel);
                await VerifyLearnedMatteSequence(matteModel);
            }
            if (Godot.FileAccess.FileExists(video))
            {
                workspace._video_selected(video);
                string videoLayer = workspace.selected_id;
                var repair = workspace.inspector.GetChildren().OfType<Button>()
                    .FirstOrDefault(button => button.Text == "Object removal…" && !button.IsQueuedForDeletion());
                repair?.EmitSignal(Button.SignalName.Pressed);
                await Frame();
                var removal = workspace.GetChildren().OfType<ConfirmationDialog>()
                    .FirstOrDefault(dialog => dialog.Title == "Object removal" && !dialog.IsQueuedForDeletion());
                Check(removal?.Visible == true, "The footage inspector opens the object removal dialog");
                if (removal != null)
                {
                    removal.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>().Single().Select(2);
                    removal.Hide();
                    removal.EmitSignal(ConfirmationDialog.SignalName.Confirmed);
                    await Frame();
                }
                var layerWithRepair = Current().layer(videoLayer) as CompositeLayer;
                var videoGraph = Current().graphs.OfType<CompositeGraph>().FirstOrDefault(graph =>
                    layerWithRepair != null && graph.id == layerWithRepair.processing_graph_id);
                Check(videoGraph?.compile_errors().Length == 0 &&
                    videoGraph.nodes.OfType<CompositeGraphNode>().Any(node => node.kind == "Roto Matte"),
                    "The video inspector assembles a connected repair graph and editable matte");
                if (videoGraph != null) workspace.undo();
                Check(videoGraph != null && Current().layer(videoLayer) is CompositeLayer restoredVideo &&
                    restoredVideo.processing_graph_id.Length == 0,
                    "Adding a clean plate restores the prior footage graph on undo");
            }
            using var unrelated = new Resource();
            ResourceSaver.Save(unrelated, unrelatedPath);
            byte[] bytes = Godot.FileAccess.GetFileAsBytes(unrelatedPath);
            workspace.open_source(unrelatedPath, new Settings());
            Check(workspace.path.Length == 0 && workspace.dirty && bytes.SequenceEqual(Godot.FileAccess.GetFileAsBytes(unrelatedPath)),
                "An unrelated resource opens an unsaved composition and retains its file bytes");
        }
        finally
        {
            foreach (string file in DirAccess.GetFilesAt(folder)) DirAccess.RemoveAbsolute(folder.PathJoin(file));
            DirAccess.RemoveAbsolute(folder);
            DirAccess.RemoveAbsolute(unrelatedPath);
            DirAccess.RemoveAbsolute(video);
            DirAccess.RemoveAbsolute(scenePath);
        }
    }
}
