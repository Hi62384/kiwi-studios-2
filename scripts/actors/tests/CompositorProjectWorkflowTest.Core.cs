using System;
using System.Linq;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class CompositorProjectWorkflowTest
{
    private static CompositeLayer Add(CompositingDocument document, CompositeLayer.Kind type, string label, Color? color = null)
    {
        var layer = (CompositeLayer)document.add_layer((int)type, label);
        if (color.HasValue) layer.color = color.Value;
        return layer;
    }

    private void VerifyCore()
    {
        Check(CompositeWorkspaceExporter.CountFrames(.1, .4, 10) == 3 &&
            CompositeWorkspaceExporter.CountFrames(.1, .40001, 10) == 4 &&
            CompositeWorkspaceExporter.CountFrames(.1, .4, 30) == 9 &&
            CompositeWorkspaceExporter.CountFrames(0, 1d / 60, 60) == 1,
            "Half-open export ranges count only samples before the end, even at floating-point frame boundaries");
        var waiting = new CompositeWorkspaceExporter.RenderFrameWait();
        Check(!waiting.Expired("Waiting for plate A", 0) && !waiting.Expired("Waiting for plate B", 35) &&
            !waiting.Expired("Waiting for plate A", 66) && waiting.Expired("Waiting for plate B", 75) &&
            waiting.Expired("Waiting for a new pass", 180),
            "A sequential media dependency can extend a frame render while repeated stalls and the overall deadline still terminate");
        VerifyRoto();
        VerifyMatteControls();
        VerifyTemporalReferenceAgreement();
        VerifyRotoMotion();
        VerifyLearnedMattePlanning();
        VerifySelectedSubject();
        VerifyLongMatteBakeDependencies();
        VerifyMatteGraphRouting();
        VerifyLut();
        VerifyPatchRepair();
        VerifyLensCorrection();
        VerifyLightEffects();
        VerifyMaskedBlur();
        VerifyDenoise();
        VerifyDenseTemporalFlow();
        VerifyLearnedFlowValidation();
        VerifyDeflicker();
        VerifyDeblock();
        VerifyDefocus();
        VerifyRollingShutter();
        VerifyCgiVectorShutter();
        VerifySharedCgiShutter();
        VerifyCgiSubframeDepth();
        VerifyMetricDepthCameraAnchor();
        VerifyCgiDepthEditCache();
        VerifyEditableSnapshotOwnership();
        VerifyCgiMissingTracking();
        VerifyOutputColor();
        VerifyGraphPresets();
        VerifyCalibratedCgiShot();
        using var document = new CompositingDocument { title = "Composite Test", canvas_size = new Vector2I(2, 1) };
        using var evaluator = new CompositingEvaluator();
        var background = Add(document, CompositeLayer.Kind.Solid, "Background", Colors.Red);
        var foreground = Add(document, CompositeLayer.Kind.Solid, "Foreground", new Color(0, 0, 1, 0.5f));
        Check(document.validate().Length == 0, "Composition stores an editable validated stack");
        CompositeBuffer Evaluate(CompositingDocument source)
        {
            evaluator.clear_cache();
            return evaluator.evaluate(source, 0, false) ?? throw new InvalidOperationException(evaluator.last_error);
        }
        var output = Evaluate(document);
        Check(output.is_valid() && output.image!.GetFormat() == Image.Format.Rgbaf &&
            output.image.GetPixel(0, 0).IsEqualApprox(new Color(0.5f, 0, 0.5f, 1)), "Float compositing uses straight-alpha Over in linear light");
        foreground.opacity = 0.5;
        Color pixel = Evaluate(document).image!.GetPixel(0, 0);
        Check(Mathf.IsEqualApprox(pixel.B, 0.25f) && Mathf.IsEqualApprox(pixel.R, 0.75f), "Layer opacity scales visible coverage");
        foreground.opacity = 1;
        var grade = Add(document, CompositeLayer.Kind.Adjustment, "Exposure");
        grade.settings = new Settings { ["exposure"] = 1.0, ["contrast"] = 1.0, ["saturation"] = 1.0 };
        Check(Evaluate(document).image!.GetPixel(0, 0).R > 0.99f, "Adjustment layers process the accumulated composite");
        var graph = new CompositeGraph();
        CompositeGraphNode Node(string kind, Settings? settings = null)
        {
            var node = new CompositeGraphNode { kind = kind, settings = settings ?? new Settings() };
            graph.nodes.Add(node);
            return node;
        }
        void Connect(CompositeGraphNode from, CompositeGraphNode to, string port = "image") =>
            graph.connections.Add(new CompositeGraphConnection { from_node = from.id, from_port = port, to_node = to.id, to_port = "image" });
        var source = Node("Solid Color", new Settings { ["color"] = Colors.Green });
        var sink = Node("Output");
        graph.output_node = sink.id;
        Connect(source, sink);
        Check(graph.validate().Length == 0, "The graph accepts a typed image connection");
        evaluator.clear_cache();
        var direct = evaluator.evaluate_graph(document, graph, 0, false);
        Check(direct?.image?.GetPixel(1, 0).IsEqualApprox(Colors.Green) == true && evaluator.nodes_evaluated == 2, "Nodes share the same float image buffer");
        source.position = new Vector2(300, 90);
        graph.comments.Add(new CompositeGraphComment { title = "Test annotation" });
        int cached = evaluator.graph_cache_hits;
        var moved = evaluator.evaluate_graph(document, graph, 0, false);
        Check(moved?.image?.GetPixel(1, 0).IsEqualApprox(Colors.Green) == true && evaluator.graph_cache_hits == cached + 1,
            "Moving nodes and adding graph comments preserve the cached pixel result");
        source.settings["color"] = Colors.Blue;
        cached = evaluator.graph_cache_hits;
        var changedColor = evaluator.evaluate_graph(document, graph, 0, false);
        Check(changedColor?.image?.GetPixel(1, 0).IsEqualApprox(Colors.Blue) == true && evaluator.graph_cache_hits == cached,
            "Editing a processing value recomputes the output");
        for (int i = 1; i < 48; i++) evaluator.evaluate_graph(document, graph, i * .02, false);
        evaluator.evaluate_graph(document, graph, 0, false);
        evaluator.evaluate_graph(document, graph, .96, false);
        cached = evaluator.graph_cache_hits;
        evaluator.evaluate_graph(document, graph, 0, false);
        Check(evaluator.graph_cache_hits == cached + 1, "Recently revisited frames survive cache eviction");
        cached = evaluator.graph_cache_hits;
        evaluator.evaluate_graph(document, graph, .02, false);
        Check(evaluator.graph_cache_hits == cached, "The least recently viewed frame is evicted first");
        string path = $"user://compositor_cache_{ActorData.new_id()}.png";
        try
        {
            using var media = Image.CreateEmpty(2, 1, false, Image.Format.Rgba8);
            media.Fill(Colors.Red);
            if (media.SavePng(path) != Error.Ok) throw new InvalidOperationException("Could not write cache fixture.");
            source.kind = "Image Source";
            source.settings = new Settings { ["path"] = path };
            var redFrame = evaluator.evaluate_graph(document, graph, 0, false);
            media.Fill(Colors.Blue);
            if (media.SavePng(path) != Error.Ok) throw new InvalidOperationException("Could not overwrite cache fixture.");
            System.IO.File.SetLastWriteTimeUtc(ProjectSettings.GlobalizePath(path), DateTime.UtcNow.AddSeconds(2));
            var blueFrame = evaluator.evaluate_graph(document, graph, 0, false);
            Check(redFrame?.image?.GetPixel(0, 0).IsEqualApprox(Colors.Red) == true &&
                blueFrame?.image?.GetPixel(0, 0).IsEqualApprox(Colors.Blue) == true,
                "Replacing source media refreshes the cached frame at the same time and path");
            var exposure = Node("Color Grade", new Settings { ["exposure"] = .5 });
            graph.connections.Clear();
            Connect(source, exposure);
            Connect(exposure, sink, "output");
            int upstreamHits = evaluator.SourceCacheHits;
            using var graded = evaluator.evaluate_graph(document, graph, 0, false);
            exposure.settings["exposure"] = 1.0;
            using var brighter = evaluator.evaluate_graph(document, graph, 0, false);
            Check(evaluator.SourceCacheHits == upstreamHits + 2 &&
                graded?.image?.GetPixel(0, 0).B is > 1.3f and < 1.6f &&
                brighter?.image?.GetPixel(0, 0).B is > 1.9f,
                "Editing the downstream grade changes the render and reuses the cached upstream image source");
            using var fresh = evaluator.evaluate_graph(document, graph, 0, true);
            Check(evaluator.SourceCacheHits == upstreamHits + 2 && fresh?.image?.GetPixel(0, 0).B is > 1.9f,
                "A forced graph evaluation bypasses the upstream source cache");
            var underlay = Node("Solid Color", new Settings { ["color"] = Colors.Red });
            var underlayGrade = Node("Color Grade", new Settings { ["exposure"] = 0.0 });
            var over = Node("Over", new Settings { ["opacity"] = .5 });
            graph.connections.Clear();
            Connect(source, exposure);
            Connect(underlay, underlayGrade);
            graph.connections.Add(new CompositeGraphConnection
                { from_node = exposure.id, from_port = "output", to_node = over.id, to_port = "foreground" });
            graph.connections.Add(new CompositeGraphConnection
                { from_node = underlayGrade.id, from_port = "output", to_node = over.id, to_port = "background" });
            Connect(over, sink);
            using var layered = evaluator.evaluate_graph(document, graph, 0, false);
            exposure.settings["exposure"] = .25;
            int branchHits = evaluator.BranchCacheHits;
            using var regraded = evaluator.evaluate_graph(document, graph, 0, false);
            Color before = layered?.image?.GetPixel(0, 0) ?? default;
            Color after = regraded?.image?.GetPixel(0, 0) ?? default;
            Check(evaluator.BranchCacheHits == branchHits + 1 && before.R > .49f &&
                Mathf.IsEqualApprox(before.R, after.R) && before.B - after.B > .2f,
                $"Changing one grade recomputes its branch and reuses the independent grade ({before} to {after}, {evaluator.BranchCacheHits - branchHits} cache hits)");
            underlay.settings["color"] = Colors.Green;
            using var replaced = evaluator.evaluate_graph(document, graph, 0, false);
            Check(replaced?.image?.GetPixel(0, 0) is { R: < .01f, G: > .49f },
                "A change upstream invalidates a branch without leaving stale pixels");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        Connect(sink, source);
        Check(graph.validate().Length > 0, "Changing the graph to a cycle is rejected");
        graph.connections.Clear();
        graph.nodes.Clear();
        source = Node("Layer Source", new Settings { ["layer_id"] = background.id });
        var correction = Node("Color Grade", grade.settings);
        sink = Node("Output");
        graph.output_node = sink.id;
        Connect(source, correction);
        Connect(correction, sink, "output");
        document.graphs.Add(graph);
        background.processing_graph_id = graph.id;
        foreground.visible = grade.visible = false;
        Check(Evaluate(document).image!.GetPixel(0, 0).R > 1.9f, "Layer-owned graph processing keeps HDR output");
        Check(evaluator.evaluate_graph(document, graph, 0, false) != null && evaluator.graph_cache_hits > 0,
            "Layer and node views reuse the graph output cache");
        Check(source.port_type("Alpha Extract", "mask") == source.port_type("Mask", "mask") && source.has_input("Blur", "image"),
            "Mask extraction and blur declare matching graph ports");
        CompositeBuffer Buffer(params Color[] pixels)
        {
            var image = Image.CreateEmpty(pixels.Length, 1, false, Image.Format.Rgbaf);
            for (int index = 0; index < pixels.Length; index++) image.SetPixel(index, 0, pixels[index]);
            return new CompositeBuffer { image = image };
        }
        using var keySource = Buffer(Colors.Green, Colors.Red);
        using var keyed = evaluator._chroma_key(keySource, new Settings { ["key_color"] = Colors.Green, ["tolerance"] = 0.1, ["softness"] = 0.1, ["spill"] = 0.0 });
        Check(keyed.image!.GetPixel(0, 0).A < 0.01f && keyed.image.GetPixel(1, 0).A > 0.99f, "Chroma key isolates the selected color and retains foreground");
        using var blueScreen = Buffer(new Color(0, 0, .35f), Colors.Blue, Colors.Red, new Color(.1f, .1f, .7f));
        using var exclusion = Buffer(Colors.Transparent, Colors.Transparent, Colors.White, Colors.Transparent);
        using var protection = Buffer(Colors.Transparent, Colors.White, Colors.Transparent, Colors.Transparent);
        using var keyer = new CompositePixelFilters();
        var warmChart = new Color(.6f, .27f, .12f, .65f);
        using var capturedWhite = Buffer(warmChart, Colors.Black);
        using var whiteSettings = new Settings { ["white_reference"] = warmChart.LinearToSrgb() };
        using var balanced = keyer.grade(capturedWhite.image!, whiteSettings);
        float expected = warmChart.R * .2126f + warmChart.G * .7152f + warmChart.B * .0722f;
        Check(balanced.GetPixel(0, 0).IsEqualApprox(new Color(expected, expected, expected, .65f)) &&
            balanced.GetPixel(1, 0).IsEqualApprox(Colors.Black), "White balance neutralizes the sampled color while preserving brightness, black and alpha");
        whiteSettings["white_amount"] = 0.0;
        using var bypass = keyer.grade(capturedWhite.image!, whiteSettings);
        Check(bypass.GetPixel(0, 0).IsEqualApprox(warmChart), "White balance mix can preserve the original cast");
        using var blueMatte = keyer.ChromaKey(blueScreen.image!, new Settings
        {
            ["key_color"] = Colors.Blue, ["tolerance"] = .15, ["softness"] = .08, ["spill"] = 1.0
        }, exclusion.image, protection.image);
        Check(blueMatte.GetPixel(0, 0).A < .01f && blueMatte.GetPixel(1, 0).IsEqualApprox(Colors.Blue)
            && blueMatte.GetPixel(2, 0).A == 0 && blueMatte.GetPixel(3, 0).B < .5f,
            "Blue-screen keying handles uneven brightness, custom despill, protected foreground and excluded regions");
        using var greenEdge = Buffer(new Color(.2f, .8f, .15f, .8f), Colors.Red);
        using var keySettings = new Settings { ["key_color"] = Colors.Lime, ["tolerance"] = .1, ["softness"] = .1, ["spill"] = 0 };
        using var untreated = keyer.ChromaKey(greenEdge.image!, keySettings, null, null);
        keySettings["spill"] = 1;
        using var despilled = keyer.ChromaKey(greenEdge.image!, keySettings, null, null);
        Check(despilled.GetPixel(0, 0).G < untreated.GetPixel(0, 0).G - .1f &&
            Mathf.IsEqualApprox(despilled.GetPixel(0, 0).A, untreated.GetPixel(0, 0).A) && despilled.GetPixel(1, 0).IsEqualApprox(Colors.Red),
            "Despill reduces a green fringe while preserving its alpha and the red subject");
        using var lumaSource = Buffer(Colors.Black, new Color(0.5f, 0.5f, 0.5f, 1), Colors.White);
        using var luma = evaluator._luma_key(lumaSource, new Settings { ["low"] = 0.2, ["high"] = 0.8, ["softness"] = 0.05 });
        Check(luma.image!.GetPixel(0, 0).A < 0.01f && luma.image.GetPixel(1, 0).A > 0.99f && luma.image.GetPixel(2, 0).A < 0.01f,
            "Luma key isolates an authored brightness band");
        using var blurSource = Buffer(Colors.Red, new Color(0, 0, 1, 0));
        using var blur = evaluator._blur(blurSource, 1);
        Check(blur.image!.GetPixel(0, 0).IsEqualApprox(new Color(1, 0, 0, 0.5f)), "Premultiplied blur excludes hidden transparent color");
        Check(Mathf.IsEqualApprox(evaluator._curve_sample(new GArray { Vector2.Zero, new Vector2(0.5f, 0.25f), Vector2.One }, 0.5f), 0.25f),
            "Curves evaluate their authored control points");
        using var motion = new CompositingDocument();
        var animated = Add(motion, CompositeLayer.Kind.Solid, "Animated Transform");
        motion.set_layer_key(animated.id, "position", 0, Vector2.Zero);
        motion.set_layer_key(animated.id, "position", 2, new Vector2(10, 4));
        motion.set_layer_key(animated.id, "opacity", 0, 0.0);
        motion.set_layer_key(animated.id, "opacity", 2, 1.0);
        var middle = new Vector2(5, 2);
        var evaluated = (CompositeLayer)evaluator._animated_layer(motion, animated, 1);
        Check(motion.sample_layer_value(animated.id, "position", 1, animated.position).AsVector2().IsEqualApprox(middle) &&
            motion.sample_layer_value(animated.id, "opacity", 1, animated.opacity).AsDouble() == 0.5 &&
            evaluated.position.IsEqualApprox(middle) && evaluated.opacity == 0.5, "Layer position and opacity interpolate at the playhead");
        using var grouped = new CompositingDocument { canvas_size = new Vector2I(2, 1) };
        var red = Add(grouped, CompositeLayer.Kind.Solid, "Red", Colors.Red);
        var blue = Add(grouped, CompositeLayer.Kind.Solid, "Half Blue", new Color(0, 0, 1, 0.5f));
        var group = Add(grouped, CompositeLayer.Kind.Group, "Isolated Group");
        red.parent_id = blue.parent_id = group.id;
        Check(Evaluate(grouped).image!.GetPixel(0, 0).IsEqualApprox(new Color(0.5f, 0, 0.5f, 1)), "Isolated groups compose children with the same alpha rule");
        grouped.solo_layer_id = blue.id;
        Check(Evaluate(grouped).image!.GetPixel(0, 0).IsEqualApprox(new Color(0, 0, 1, 0.5f)), "Nested solo preserves the layer alpha and traverses its parents");
        grouped.solo_layer_id = "";
        red.parent_id = "";
        red.color = new Color(1, 0, 0, .25f);
        group.settings["pass_through"] = true;
        group.opacity = .5;
        using (var pass = Evaluate(grouped))
            Check(pass.image!.GetPixel(0, 0).IsEqualApprox(new Color(3f / 7, 0, 4f / 7, .4375f)),
                "Pass-through group opacity blends the child result into the backdrop with premultiplied coverage");
        blue.visible = false;
        red.color = new Color(.5f, .5f, .5f, 1);
        group.opacity = 1;
        var groupExposure = Add(grouped, CompositeLayer.Kind.Adjustment, "Exposure");
        groupExposure.parent_id = group.id;
        groupExposure.settings["exposure"] = 1.0;
        using var outsideGrade = Evaluate(grouped);
        group.settings["pass_through"] = false;
        using var insideGrade = Evaluate(grouped);
        Check(outsideGrade.image!.GetPixel(0, 0).R > insideGrade.image!.GetPixel(0, 0).R + .15f &&
            insideGrade.image!.GetPixel(0, 0).A == 1, "A pass-through group adjustment affects layers below it while an isolated adjustment stays inside the group");
        Check(Mathf.IsEqualApprox(evaluator._mask_coverage(new Color(0.5f, 0.5f, 0.5f, 1)), 0.5f), "Grayscale masks retain continuous coverage");
        using var masked = new CompositingDocument { canvas_size = new Vector2I(4, 1) };
        var subject = Add(masked, CompositeLayer.Kind.Solid, "Masked Red", Colors.Red);
        var mask = Add(masked, CompositeLayer.Kind.Mask, "Small Mask");
        using var coverage = Image.CreateEmpty(2, 1, false, Image.Format.Rgba8);
        coverage.SetPixel(0, 0, Colors.White);
        mask.source_image = ImageTexture.CreateFromImage(coverage);
        mask.visible = false;
        subject.mask_id = mask.id;
        var maskedOutput = Evaluate(masked).image!;
        Check(maskedOutput.GetPixel(1, 0).A > 0.9f && maskedOutput.GetPixel(0, 0).A == 0, "Layer masks map source coverage into canvas space");
        using var design = new CompositingDocument { canvas_size = new Vector2I(32, 24) };
        var shape = Add(design, CompositeLayer.Kind.Shape, "Ellipse");
        shape.settings = new Settings { ["shape"] = "ellipse", ["size"] = new Vector2I(16, 16) };
        shape.position = new Vector2(16, 12);
        var raster = Evaluate(design).image!;
        Check(raster.GetPixel(16, 12).A > 0.9f && raster.GetPixel(8, 4).A == 0, "Shape layers rasterize an editable ellipse");
        shape.visible = false;
        var text = Add(design, CompositeLayer.Kind.Text, "Caption");
        text.settings = new Settings { ["text"] = "Kiwi", ["font_size"] = 10, ["size"] = new Vector2I(32, 16) };
        text.position = new Vector2(16, 12);
        Check(Evaluate(design).image!.GetUsedRect().HasArea(), "Text layers render fallback font glyphs");
        const string childPath = "user://linked_comp_fixture.tres", cyclePath = "user://linked_comp_cycle.tres",
            middlePath = "user://linked_comp_parent.tres", savedPath = "user://compositing_core_fixture.tres";
        try
        {
            using var child = new CompositingDocument { canvas_size = new Vector2I(2, 1) };
            var childColor = Add(child, CompositeLayer.Kind.Solid, "Child Green", Colors.Green);
            ResourceSaver.Save(child, childPath);
            using var parent = new CompositingDocument { canvas_size = child.canvas_size };
            var link = Add(parent, CompositeLayer.Kind.LinkedComposition, "Linked Child");
            link.source_path = childPath;
            link.end_time = parent.duration;
            Check(Evaluate(parent).image!.GetPixel(0, 0).IsEqualApprox(Colors.Green), "Linked compositions sample editable source documents");
            Check(ResourceSaver.Save(parent, middlePath) == Error.Ok, "A linked composition can be reused through a second parent");
            using var nested = new CompositingDocument { canvas_size = child.canvas_size };
            Add(nested, CompositeLayer.Kind.Solid, "Red backdrop", Colors.Red);
            var nestedLink = Add(nested, CompositeLayer.Kind.LinkedComposition, "Nested source");
            nestedLink.source_path = middlePath;
            nestedLink.opacity = .5;
            using var originalNested = evaluator.evaluate(nested, 0);
            childColor.color = Colors.Blue;
            Check(ResourceSaver.Save(child, childPath) == Error.Ok, "The shared nested source can be edited independently");
            using var updated = evaluator.evaluate(parent, 0);
            using var updatedNested = evaluator.evaluate(nested, 0);
            Check(updated?.image?.GetPixel(0, 0).IsEqualApprox(Colors.Blue) == true &&
                originalNested?.image?.GetPixel(0, 0).IsEqualApprox(new Color(.5f, .5f, 0, 1)) == true &&
                updatedNested?.image?.GetPixel(0, 0).IsEqualApprox(new Color(.5f, 0, .5f, 1)) == true,
                "Saving a shared child refreshes both cached parents while preserving their own layer settings");
            using var recursive = new CompositingDocument();
            Add(recursive, CompositeLayer.Kind.LinkedComposition, "Cycle").source_path = cyclePath;
            ResourceSaver.Save(recursive, cyclePath);
            using var reopened = ResourceLoader.Load<CompositingDocument>(cyclePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            evaluator.clear_cache();
            Check(evaluator.evaluate(reopened, 0, false) == null && evaluator.last_error.Contains("cycle", StringComparison.OrdinalIgnoreCase),
                "Recursive sources return a cycle diagnostic");
            var result = ResourceSaver.Save(document, savedPath);
            using var saved = ResourceLoader.Load<CompositingDocument>(savedPath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(result == Error.Ok && saved?.validate().Length == 0, "Native save and reopen preserve editable layers and graphs");
        }
        finally
        {
            DirAccess.RemoveAbsolute(childPath);
            DirAccess.RemoveAbsolute(cyclePath);
            DirAccess.RemoveAbsolute(middlePath);
            DirAccess.RemoveAbsolute(savedPath);
        }
    }

    private void VerifyMaskedBlur()
    {
        var size = new Vector2I(32, 24);
        using var image = Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgbaf);
        using var matte = Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgbaf);
        image.Fill(new Color(0, 0, 0, 0));
        image.FillRect(new Rect2I(2, 2, 11, 9), new Color(.8f, .15f, .04f, .7f));
        matte.Fill(Colors.Black);
        matte.FillRect(new Rect2I(0, 1, 6, 6), new Color(.5f, .5f, .5f, .7f));
        using var filters = new CompositePixelFilters();
        using var full = filters.blur(image, 3);
        using var reference = filters.mix_adjustment(image, full, 1, matte);
        using var regional = filters.BlurMasked(image, matte, 3, out var sampled);
        bool matches = true;
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
            matches &= regional.GetPixel(x, y).IsEqualApprox(reference.GetPixel(x, y));
        Check(matches && sampled == new Rect2I(0, 0, 9, 10),
            "Masked blur matches full-frame output using only the covered area and a clipped filter margin");
        using var document = new CompositingDocument { canvas_size = size };
        var clip = Add(document, CompositeLayer.Kind.Image, "Blur subject");
        clip.source_image = ImageTexture.CreateFromImage(image);
        var mask = Add(document, CompositeLayer.Kind.Mask, "Blur matte");
        mask.source_image = ImageTexture.CreateFromImage(matte);
        mask.settings[CompositeSubjectMatte.CanvasMatte] = true;
        using var graph = new CompositeGraph();
        var source = new CompositeGraphNode { kind = "Layer Source", settings = new Settings { ["layer_id"] = clip.id } };
        var region = new CompositeGraphNode { kind = "Roto Matte", settings = new Settings { ["layer_id"] = mask.id } };
        var blur = new CompositeGraphNode { kind = "Blur", settings = new Settings { ["radius"] = 3 } };
        var output = new CompositeGraphNode { kind = "Output" };
        foreach (var node in new[] { source, region, blur, output }) graph.nodes.Add(node);
        graph.output_node = output.id;
        void Connect(CompositeGraphNode from, string outputPort, CompositeGraphNode to, string inputPort) =>
            graph.connections.Add(new CompositeGraphConnection { from_node = from.id, from_port = outputPort,
                to_node = to.id, to_port = inputPort });
        Connect(source, "image", blur, "image");
        Connect(region, "mask", blur, "mask");
        Connect(blur, "image", output, "image");
        using var evaluator = new CompositingEvaluator();
        var frame = evaluator.evaluate_graph(document, graph, 0, false);
        Check(graph.validate().Length == 0 && frame?.image is { } pixels &&
            pixels.GetPixel(1, 2).A > .01f && Mathf.IsZeroApprox(pixels.GetPixel(13, 4).A),
            "The typed matte connection blurs across an edge only inside the masked area");
    }

    private void VerifyCalibratedCgiShot()
    {
        using var document = new CompositingDocument { canvas_size = new Vector2I(8, 6), duration = 5, frame_rate = 24 };
        using var evaluator = new CompositingEvaluator();
        var scene = Add(document, CompositeLayer.Kind.Cgi, "CGI");
        scene.source_path = "user://shot_scene.tres";
        scene.settings["live_scene"] = true;
        scene.start_time = 2;
        scene.end_time = 3;
        var plate = Add(document, CompositeLayer.Kind.Video, "Plate");
        plate.source_path = "user://shot_plate.mp4";
        plate.start_time = 1;
        plate.end_time = 4;
        var matte = Add(document, CompositeLayer.Kind.Mask, "Foreground");
        var preset = CompositeGraphPresets.Library.Single(p => p.Kind == CompositeGraphPresets.Kind.CalibratedShotMatte);
        using var graph = CompositeGraphPresets.Build(preset, new[] { scene.id, plate.id, matte.id });
        var nodes = graph.nodes.OfType<CompositeGraphNode>().ToArray();
        Check(graph.compile_errors().Length == 0 && nodes.Count(n => n.kind == "Lens Correction") == 4 &&
            nodes.Count(n => n.kind == "Motion Blur") == 4 && nodes.Count(n => n.kind == "Depth Compare") == 2 &&
            nodes.Any(n => n.kind == "Roto Matte"),
            "Calibrated shot routes beauty, shadows, reflections and light spill through the same plate lens and keeps the real foreground");
        var controls = nodes.Where(n => n.settings.ContainsKey(CompositeCgiShot.ShutterControl)).ToArray();
        Check(controls.Length == 3 && controls.All(control =>
            graph.connections.OfType<CompositeGraphConnection>().Count(c => c.from_node == control.id && c.from_port == "value") == 4),
            "All calibrated beauty, shadow, reflection and emission shutter branches share three typed controls");
        var lens = new FootageCameraCalibration.Intrinsics(50, 4.0 / 3, new Vector2(.5f, .5f));
        Check(CompositeCgiShot.SameLens(lens, lens with { Aspect = (float)(4.0 / 3) }) &&
            !CompositeCgiShot.SameLens(lens, lens with { VerticalFov = 51 }) &&
            !CompositeCgiShot.SameLens(lens, lens with { Principal = new Vector2(.52f, .5f) }) &&
            !CompositeCgiShot.SameLens(lens, lens with { K1 = .02 }),
            "Aligned depth permits serialization rounding but rejects changed focal length, principal point and distortion");
        var measuredPreset = CompositeGraphPresets.Library.Single(p => p.Kind == CompositeGraphPresets.Kind.CalibratedMeasuredShotMatte);
        using var measuredGraph = CompositeGraphPresets.Build(measuredPreset, new[] { scene.id, plate.id, matte.id });
        var measuredNodes = measuredGraph.nodes.OfType<CompositeGraphNode>().ToArray();
        Check(measuredGraph.compile_errors().Length == 0 &&
            measuredNodes.Count(n => n.kind == "Depth Map") == 1 &&
            measuredNodes.Count(n => n.kind == CompositeDepthNodes.Merge) == 1 &&
            measuredNodes.Count(n => n.kind == "Depth Compare") == 2 &&
            measuredNodes.Count(n => n.kind == "Lens Correction") == 5 &&
            measuredNodes.Any(n => n.kind == "Occlusion Proxy Depth"),
            "Measured CGI preset rectifies real depth and combines it with native proxy depth in a typed graph");
        var copyPlate = Add(document, CompositeLayer.Kind.Video, "Copied plate");
        var copyScene = Add(document, CompositeLayer.Kind.Cgi, "Copied CGI");
        var copyMatte = Add(document, CompositeLayer.Kind.Mask, "Copied matte");
        using (var edits = new CompositeWorkspaceEdits())
        using (var map = new Settings { [plate.id] = copyPlate.id, [scene.id] = copyScene.id, [matte.id] = copyMatte.id })
        {
            string cloneId = edits.clone_graph(document, measuredGraph, map);
            var cloned = document.graphs.OfType<CompositeGraph>().Single(g => g.id == cloneId);
            var clonedNodes = cloned.nodes.OfType<CompositeGraphNode>().ToArray();
            Check(cloned.compile_errors().Length == 0 &&
                clonedNodes.Where(n => n.settings.ContainsKey(CompositeCgiShot.Plate)).All(n =>
                    n.settings[CompositeCgiShot.Plate].AsString() == copyPlate.id) &&
                clonedNodes.Where(n => n.settings.ContainsKey(CompositeCgiShot.Scene)).All(n =>
                    n.settings[CompositeCgiShot.Scene].AsString() == copyScene.id &&
                    n.settings["layer_id"].AsString() == copyScene.id) &&
                clonedNodes.Single(n => n.kind == "Depth Map").settings["layer_id"].AsString() == copyPlate.id &&
                clonedNodes.Single(n => n.kind == "Roto Matte").settings["layer_id"].AsString() == copyMatte.id,
                "Duplicating a calibrated CGI graph remaps all hidden shot, depth and foreground layer references");
        }
        using var gap = evaluator.evaluate_graph(document, graph, .5, false);
        Check(gap?.image?.GetPixel(4, 3).A == 0, "A shot outside the original plate interval never decodes an unrelated frame");
        var sceneDepth = nodes.Single(n => n.kind == "Scene Depth");
        using var noDepth = evaluator.evaluate_node_output(document, graph, sceneDepth.id, 1.5);
        Check(noDepth?.channel_layout == "depth" && noDepth.image?.GetPixel(4, 3).R == 0,
            "Inactive CGI clips provide unknown metric depth rather than a stale capture");
        using var missing = evaluator.evaluate_graph(document, graph, 2.5, false);
        Check(missing == null && evaluator.last_error.Contains("metric camera solve"),
            "A calibrated shot rejects absent or mismatched camera calibration");
    }

    private void VerifyGraphPresets()
    {
        var presets = CompositeGraphPresets.Library;
        foreach (var entry in presets)
        {
            using var graph = CompositeGraphPresets.Build(entry,
                Enumerable.Range(0, entry.Inputs.Length).Select(index => $"layer{index}").ToArray());
            var validation = graph.validate().Concat(graph.compile_errors()).ToArray();
            Check(validation.Length == 0 && graph.connections.Count >= 2,
                $"{entry.Name} builds a connected, typed graph ({string.Join(", ", validation)})");
        }
        using var document = new CompositingDocument { canvas_size = new Vector2I(6, 4) };
        var screen = Add(document, CompositeLayer.Kind.Solid, "Green screen", new Color(0, 1, 0, .6f));
        var plate = Add(document, CompositeLayer.Kind.Solid, "Plate", Colors.Blue);
        using var evaluator = new CompositingEvaluator();
        using var key = CompositeGraphPresets.Build(presets.Single(entry => entry.Kind == CompositeGraphPresets.Kind.GreenScreen),
            new[] { screen.id, plate.id });
        using var keyResult = evaluator.evaluate_graph(document, key, 0, false);
        Check(keyResult?.image?.GetPixel(2, 2).IsEqualApprox(Colors.Blue) == true,
            "The green-screen preset keys the selected source and composites the real background");
        using var match = CompositeGraphPresets.Build(presets.Single(entry => entry.Kind == CompositeGraphPresets.Kind.ColorMatch),
            new[] { screen.id, plate.id });
        using var matched = evaluator.evaluate_graph(document, match, 0, false);
        Check(matched?.image?.GetPixel(2, 2).IsEqualApprox(new Color(0, 0, 1, .6f)) == true,
            "The Color Match preset transfers the reference mean in linear color and preserves source alpha");
    }

    private void VerifyRollingShutter()
    {
        // Synthetic raster, but the guide and tracking document must share
        // a nonempty source identity just like real footage.
        using var tracking = new MotionTrackingDocument { footage = "user://rolling-shutter-fixture.mkv",
            planar_reference = new Rect2(Vector2.Zero, Vector2.One) };
        foreach (double time in new[] { .46, .5, .54 })
            tracking.planar_samples.Add(new Settings
            {
                ["time"] = time, ["matrix"] = new[] { 1, 0, (time - .5) * 2.5, 0, 1, 0, 0, 0, 1 }
            });
        Vector2I size = new(80, 40);
        using var document = new CompositingDocument { canvas_size = size, frame_rate = 24 };
        var video = Add(document, CompositeLayer.Kind.Video, "Tracked video");
        // This numerical fixture uses an authored raster, but the tracking
        // resource must still identify the same timing source.
        video.source_path = ProjectSettings.GlobalizePath("user://readout-fixture.mp4");
        tracking.footage = video.source_path;
        video.start_time = .2;
        video.source_time_offset = .4;
        video.playback_speed = 2;
        video.settings["tracking_document"] = tracking;
        using var skewed = Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8);
        skewed.Fill(Colors.Black);
        for (int y = 0; y < size.Y; y++)
        {
            float center = size.X * (.5f + .2f * ((y + .5f) / size.Y - .5f));
            for (int x = 0; x < size.X; x++)
                if (Math.Abs(x + .5f - center) < 2) skewed.SetPixel(x, y, Colors.White);
        }
        var plate = Add(document, CompositeLayer.Kind.Image, "Skewed plate");
        plate.source_image = ImageTexture.CreateFromImage(skewed);
        using var graph = new CompositeGraph();
        var source = new CompositeGraphNode { kind = "Layer Source", settings = new Settings { ["layer_id"] = plate.id } };
        var shutter = new CompositeGraphNode
        {
            kind = "Rolling Shutter", settings = new Settings { ["layer_id"] = video.id, ["readout_ms"] = 80, ["readout_quality"] = 8 }
        };
        graph.nodes.Add(source);
        graph.nodes.Add(shutter);
        graph.connections.Add(new CompositeGraphConnection { from_node = source.id, from_port = "image", to_node = shutter.id, to_port = "image" });
        using var evaluator = new CompositingEvaluator();
        using var corrected = evaluator.evaluate_node_output(document, graph, shutter.id, .25);
        Check(corrected?.image?.GetPixel(40, 3).R > .9f && corrected.image.GetPixel(40, 36).R > .9f &&
            skewed.GetPixel(40, 3).R < .01f, "Rolling shutter straightens a skewed stripe at the trimmed and retimed video timestamp · " + evaluator.last_error);
        var reverse = CompositingEvaluator.ReadoutMap(tracking, .5, .041, .08, 1, 8);
        var horizontal = CompositingEvaluator.ReadoutMap(tracking, .5, .041, .08, 2, 8);
        Check(reverse != null && reverse(new Vector2(.5f, 0)).X > .58f && horizontal != null &&
            horizontal(new Vector2(.25f, .5f)).X < .2f &&
            CompositingEvaluator.ReadoutMap(tracking, 2, .041, .08, 0, 8) == null,
            "Rolling shutter supports reversed and horizontal readout and rejects missing tracking");
    }

    private void VerifyDefocus()
    {
        using var evaluator = new CompositingEvaluator();
        using var source = Image.CreateEmpty(24, 11, false, Image.Format.Rgbaf);
        source.Fill(Colors.Blue);
        source.FillRect(new Rect2I(0, 0, 10, 11), Colors.Red);
        source.SetPixel(17, 5, Colors.Green);
        using var depth = Image.CreateEmpty(24, 11, false, Image.Format.Rf);
        depth.Fill(new Color(7, 0, 0));
        depth.FillRect(new Rect2I(0, 0, 10, 11), new Color(1, 0, 0));
        using var input = new CompositeBuffer { image = source };
        using var zmap = new CompositeBuffer { image = depth, depth_convention = "view_z", depth_units = "meters" };
        using var blurred = evaluator.Defocus(input, zmap, new Settings { ["focus"] = 1f, ["radius"] = 5, ["aperture"] = 1f });
        Check(blurred?.image?.GetPixel(9, 5).IsEqualApprox(Colors.Red) == true &&
            blurred.image.GetPixel(17, 5).G is > 0 and < .2f && blurred.image.GetPixel(10, 5).R == 0,
            "Depth of Field keeps the focus plane sharp and avoids blurring its color across a depth discontinuity");
    }

    private void VerifyDenoise()
    {
        using var document = new CompositingDocument { canvas_size = new Vector2I(12, 12), frame_rate = 4, duration = 1 };
        using var evaluator = new CompositingEvaluator();
        var graph = new CompositeGraph();
        var source = new CompositeGraphNode { kind = "Solid Color" };
        var noise = new Color(.5f, .5f, .5f, .6f);
        source.SetKey("color", .25, new Color(.45f, .45f, .45f, .6f));
        source.SetKey("color", .5, noise);
        source.SetKey("color", .75, new Color(.1f, .15f, .95f, .6f));
        var denoise = new CompositeGraphNode { kind = "Temporal Denoise", settings = new Settings { ["radius"] = 1, ["strength"] = 1f } };
        graph.nodes.Add(source); graph.nodes.Add(denoise);
        graph.connections.Add(new CompositeGraphConnection { from_node = source.id, from_port = "image", to_node = denoise.id, to_port = "image" });
        using var cleaned = evaluator.evaluate_node_output(document, graph, denoise.id, .5);
        Color result = cleaned?.image?.GetPixel(4, 4) ?? default;
        Check(result.R is > .17f and < .2f && Mathf.IsEqualApprox(result.R, result.B) && Mathf.IsEqualApprox(result.A, .6f),
            "Temporal denoise samples the neighboring frame but excludes a cut and preserves alpha");

        const int width = 128, height = 96, measuredX = 61, measuredY = 50;
        var random = new Random(401);
        var texture = new float[width * height];
        for (int i = 0; i < texture.Length; i++) texture[i] = .15f + (float)random.NextDouble() * .62f;
        CompositeBuffer MakeFrame(Vector2I shift, bool noiseAtProbe)
        {
            var image = Image.CreateEmpty(width, height, false, Image.Format.Rgbaf);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int fromX = x - shift.X, fromY = y - shift.Y;
                    if (fromX < 0 || fromY < 0 || fromX >= width || fromY >= height) continue;
                    float gray = texture[fromY * width + fromX];
                    if (noiseAtProbe && x == measuredX && y == measuredY) gray += .07f;
                    image.SetPixel(x, y, new Color(gray, gray, gray, 1));
                }
            return new CompositeBuffer { image = image, color_space = "linear_srgb" };
        }
        using var current = MakeFrame(Vector2I.Zero, true);
        using var past = MakeFrame(new Vector2I(-8, 5), false);
        using var cutFrame = new CompositeBuffer { image = Image.CreateEmpty(width, height, false, Image.Format.Rgbaf), color_space = "linear_srgb" };
        cutFrame.image!.Fill(Colors.Red);
        var referenceProxy = CompositeTemporalAlignment.Proxy(current.image!);
        var projection = CompositeTemporalAlignment.Match(referenceProxy, FootagePointTracker.Detect(referenceProxy, 22),
            CompositeTemporalAlignment.Proxy(past.image!), 20);
        var desired = new Vector2(.5f - 8f / width, .5f + 5f / height);
        Check(projection != null && FootagePlanarSolver.Map(projection, Vector2.One * .5f).DistanceTo(desired) < .006,
            "Automatic temporal alignment recovers the frame motion from local feature matches");
        document.canvas_size = new Vector2I(width, height);
        using var options = new Settings { ["radius"] = 1, ["strength"] = 1.0, ["align_mode"] = 2, ["motion"] = .24 };
        using var corrected = evaluator.Denoise(document, graph, .5, options, at => at < .5 ? past : at > .5 ? cutFrame : current);
        float referenceNoise = current.image!.GetPixel(measuredX, measuredY).R;
        var alignedPixel = corrected?.image?.GetPixel(measuredX, measuredY) ?? default;
        Check(alignedPixel.R < referenceNoise - .008f && alignedPixel.R > referenceNoise - .06f &&
            Mathf.IsEqualApprox(alignedPixel.A, 1) && Mathf.IsEqualApprox(alignedPixel.R, alignedPixel.G),
            $"Motion-compensated denoise uses the matching pixel and rejects the cut ({referenceNoise:F3} to {alignedPixel.R:F3})");
    }

    private void VerifyDeflicker()
    {
        using var document = new CompositingDocument { canvas_size = new Vector2I(12, 8), frame_rate = 4, duration = 1 };
        using var evaluator = new CompositingEvaluator();
        using var graph = new CompositeGraph();
        using var source = new CompositeGraphNode { kind = "Solid Color" };
        using var node = new CompositeGraphNode { kind = "Deflicker" };
        for (int i = 0; i <= 4; i++)
        {
            float value = i % 2 == 0 ? .4f : .5f;
            source.SetKey("color", i / 4.0, new Color(value, value, value, .6f));
        }
        graph.nodes.Add(source);
        graph.nodes.Add(node);
        graph.connections.Add(new CompositeGraphConnection { from_node = source.id, from_port = "image", to_node = node.id, to_port = "image" });
        using var corrected = evaluator.evaluate_node_output(document, graph, node.id, .5);
        float low = new Color(.4f, .4f, .4f).SrgbToLinear().R;
        float high = new Color(.5f, .5f, .5f).SrgbToLinear().R;
        var pixel = corrected?.image?.GetPixel(4, 4) ?? default;
        Check(Math.Abs(pixel.R - MathF.Sqrt(low * high)) < .0001f && Math.Abs(pixel.A - .6f) < .0001f,
            "Deflicker uses both temporal directions to remove alternating exposure while preserving alpha");

        CompositeBuffer Frame(Color left, Color right)
        {
            var image = Image.CreateEmpty(12, 8, false, Image.Format.Rgbaf);
            image.Fill(left);
            image.FillRect(new Rect2I(6, 0, 6, 8), right);
            return new CompositeBuffer { image = image };
        }
        using var current = Frame(new Color(.18f, .18f, .18f, .6f), new Color(.3f, .2f, .1f));
        using var neighbor = Frame(new Color(.27f, .27f, .27f, .6f), Colors.Blue);
        using var applyMask = Image.CreateEmpty(12, 8, false, Image.Format.Rgbaf);
        using var guideMask = Image.CreateEmpty(12, 8, false, Image.Format.Rgbaf);
        applyMask.Fill(Colors.Black);
        applyMask.FillRect(new Rect2I(0, 0, 6, 8), new Color(.5f, .5f, .5f, 1));
        guideMask.Fill(Colors.Black);
        guideMask.FillRect(new Rect2I(0, 0, 6, 8), Colors.White);
        using var options = new Settings { ["radius"] = 1 };
        using var masked = evaluator.Deflicker(document, graph, .5, options, at => at == .5 ? current : neighbor, applyMask, guideMask);
        var left = masked?.image?.GetPixel(3, 4) ?? default;
        var right = masked?.image?.GetPixel(9, 4) ?? default;
        Check(Math.Abs(left.R - (.18f + MathF.Sqrt(.18f * .27f)) / 2) < .0001f &&
            Math.Abs(left.A - .6f) < .0001f && right.IsEqualApprox(current.image!.GetPixel(9, 4)),
            "Deflicker measures a stable reference region and applies fractional coverage without changing the protected region");
        var cut = evaluator.Deflicker(document, graph, .5, options, at => at == .5 ? current : neighbor, null, null);
        Check(ReferenceEquals(cut, current), "Deflicker rejects structural cuts even when the brightness change is within range");
        using var flash = Frame(new Color(2, 2, 2), new Color(3, 2, 1));
        var protectedFlash = evaluator.Deflicker(document, graph, .5, options, at => at == .5 ? flash : current, null, null);
        Check(ReferenceEquals(protectedFlash, flash), "Deflicker leaves flashes outside the configured exposure range intact");
        using var cast = Frame(new Color(.24f, .17f, .15f, .6f), new Color(.3f, .2f, .1f));
        options["strength"] = 0f;
        options["color_strength"] = 1f;
        using var balanced = evaluator.Deflicker(document, graph, .5, options, at => at == .5 ? current : cast, null, guideMask);
        var correctedCast = balanced?.image?.GetPixel(3, 4) ?? default;
        Check(correctedCast.R > .18f && correctedCast.G < .18f && correctedCast.B < correctedCast.G,
            "Deflicker can smooth a color temperature shift with exposure smoothing disabled");
    }

    private void VerifyDeblock()
    {
        using var evaluator = new CompositingEvaluator();
        using var image = Image.CreateEmpty(20, 12, false, Image.Format.Rgbaf);
        image.Fill(new Color(.2f, .2f, .2f));
        image.FillRect(new Rect2I(10, 0, 10, 12), new Color(.235f, .235f, .235f));
        image.FillRect(new Rect2I(10, 4, 10, 3), new Color(.8f, .8f, .8f));
        image.FillRect(new Rect2I(10, 9, 10, 3), new Color(.235f, .235f, .235f, .5f));
        using var source = new CompositeBuffer { image = image };
        using var settings = new Settings { ["offset_x"] = 2 };
        using var result = evaluator.Deblock(source, settings);
        var repaired = result?.image;
        float low = repaired?.GetPixel(9, 2).R ?? 0, high = repaired?.GetPixel(10, 2).R ?? 0;
        Check(high > low && high - low < .017f && Math.Abs(low + high - .435f) < .0001f,
            "Deblock reduces compression seams on a shifted block grid and preserves local brightness");
        Check(repaired != null && repaired.GetPixel(10, 5).IsEqualApprox(image.GetPixel(10, 5)) &&
            repaired.GetPixel(10, 10).IsEqualApprox(image.GetPixel(10, 10)) &&
            repaired.GetPixel(8, 2).IsEqualApprox(image.GetPixel(8, 2)) && Mathf.IsEqualApprox(image.GetPixel(10, 2).R, .235f),
            "Deblock preserves strong edges, alpha edges, pixels away from the seam and the source");

        settings["strength"] = 0f;
        settings["dering"] = 1f;
        image.Fill(new Color(.5f, .5f, .5f));
        image.FillRect(new Rect2I(0, 0, 8, 12), new Color(.3f, .3f, .3f));
        image.FillRect(new Rect2I(8, 0, 1, 12), new Color(.52f, .52f, .52f));
        using var reducedRing = evaluator.Deblock(source, settings);
        Check(reducedRing?.image?.GetPixel(8, 5).IsEqualApprox(new Color(.5f, .5f, .5f)) == true &&
            reducedRing.image.GetPixel(7, 5).IsEqualApprox(new Color(.3f, .3f, .3f)),
            "Ringing reduction removes slight overshoot without smoothing the strong underlying edge");

        settings["dering"] = 0f;
        settings["chroma"] = 1f;
        image.Fill(new Color(.4f, .4f, .4f, .6f));
        var fringing = new Color(.5f, .4f - .1f * .2126f / .7152f, .4f, .6f);
        image.SetPixel(6, 5, fringing);
        using var reducedChroma = evaluator.Deblock(source, settings);
        var reducedColor = reducedChroma?.image?.GetPixel(6, 5) ?? default;
        Check(reducedColor.R is > .4f and < .45f && Mathf.IsEqualApprox(reducedColor.Luminance, fringing.Luminance) &&
            Mathf.IsEqualApprox(reducedColor.A, .6f), "Chroma smoothing reduces color fringing while preserving luminance and alpha");
    }

    private void VerifyLightEffects()
    {
        using var evaluator = new CompositingEvaluator();
        const int size = 15;
        using var subject = new CompositeBuffer { image = Image.CreateEmpty(size, size, false, Image.Format.Rgbaf) };
        subject.image!.SetPixel(7, 7, new Color(4, 4, 4));
        using var radiance = evaluator.Glow(subject, new Settings { ["radius"] = 2, ["strength"] = 1.0 });
        var halo = radiance.image!.GetPixel(8, 7);
        Check(halo.R > 1 && halo.A is > .001f and < .4f && radiance.image.GetPixel(0, 0).A == 0,
            "Glow spreads HDR highlights beyond their original alpha without affecting distant pixels");
        subject.image.FillRect(new Rect2I(4, 4, 7, 7), Colors.Red);
        using var plate = new CompositeBuffer { image = Image.CreateEmpty(size, size, false, Image.Format.Rgbaf) };
        plate.image!.Fill(Colors.Cyan);
        using var wrapped = evaluator.LightWrap(subject, plate, new Settings { ["radius"] = 2, ["strength"] = 1.0 });
        Color edge = wrapped.image!.GetPixel(4, 7);
        Check(edge.G > .5f && edge.A == 1 && wrapped.image.GetPixel(7, 7).IsEqualApprox(Colors.Red)
            && wrapped.image.GetPixel(0, 0).A == 0, "Light Wrap borrows the plate color only at the foreground edge");

        using var document = new CompositingDocument { canvas_size = new Vector2I(16, 16), frame_rate = 4, duration = 1 };
        using var graph = new CompositeGraph();
        using var solid = new CompositeGraphNode { kind = "Solid Color", settings = new Settings { ["color"] = new Color(1.5f, 1.5f, 1.5f, .35f) } };
        using var grain = new CompositeGraphNode { kind = "Grain", settings = new Settings { ["size"] = 3, ["strength"] = .2f, ["seed"] = 49 } };
        graph.nodes.Add(solid);
        graph.nodes.Add(grain);
        graph.connections.Add(new CompositeGraphConnection { from_node = solid.id, from_port = "image", to_node = grain.id, to_port = "image" });
        using var first = evaluator.evaluate_node_output(document, graph, grain.id, .25);
        using var second = evaluator.evaluate_node_output(document, graph, grain.id, .5);
        using var rewind = evaluator.evaluate_node_output(document, graph, grain.id, .25);
        Color mono = first?.image?.GetPixel(7, 6) ?? default;
        Check(first?.image is not null && mono.R > 1 && Mathf.IsEqualApprox(mono.R, mono.B) && Mathf.IsEqualApprox(mono.A, .35f) &&
            mono != first.image.GetPixel(12, 12), "Film grain adds a spatial pattern in HDR with unchanged alpha");
        Check(second?.image?.GetPixel(7, 6) != mono && rewind?.image?.GetPixel(7, 6) == mono,
            "Film grain changes per frame and recreates exactly after rewinding");
        grain.settings["animate"] = false;
        grain.settings["chroma"] = 1f;
        using var colored = evaluator.evaluate_node_output(document, graph, grain.id, .25);
        using var still = evaluator.evaluate_node_output(document, graph, grain.id, .5);
        Color sample = colored?.image?.GetPixel(7, 6) ?? default;
        Check(sample.R != sample.G && still?.image?.GetPixel(7, 6) == sample, "Colored grain supports a locked pattern");

        using var vignette = new CompositeGraphNode { kind = "Vignette" };
        graph.nodes.Add(vignette);
        graph.connections.Add(new CompositeGraphConnection { from_node = solid.id, from_port = "image", to_node = vignette.id, to_port = "image" });
        using var vignetted = evaluator.evaluate_node_output(document, graph, vignette.id, .25);
        var corner = vignetted?.image?.GetPixel(0, 0) ?? default;
        var middle = vignetted?.image?.GetPixel(7, 7) ?? default;
        Check(vignetted?.image is not null && corner.R < middle.R * .65 && middle.R > 1 &&
            Mathf.IsEqualApprox(corner.A, .35f), "Vignette darkens the edges of a linear HDR plate and preserves alpha");

        using var stripes = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
        stripes.Fill(new Color(0, 0, 0, .6f));
        stripes.FillRect(new Rect2I(11, 0, 4, 16), new Color(1, 1, 1, .6f));
        stripes.FillRect(new Rect2I(15, 0, 1, 16), Colors.Transparent);
        using var texture = ImageTexture.CreateFromImage(stripes);
        var layer = Add(document, CompositeLayer.Kind.Image, "Optical edge");
        layer.source_image = texture;
        using var layerSource = new CompositeGraphNode { kind = "Layer Source", settings = new Settings { ["layer_id"] = layer.id } };
        using var fringe = new CompositeGraphNode { kind = "Chromatic Aberration", settings = new Settings { ["shift"] = 5 } };
        graph.nodes.Add(layerSource);
        graph.nodes.Add(fringe);
        graph.connections.Add(new CompositeGraphConnection
            { from_node = layerSource.id, from_port = "image", to_node = fringe.id, to_port = "image" });
        using var fringing = evaluator.evaluate_node_output(document, graph, fringe.id, .25);
        var border = fringing?.image?.GetPixel(10, 8) ?? default;
        Check(fringing?.image is not null && border.R > .9f && border.G == 0 && border.B == 0 &&
            Mathf.IsEqualApprox(border.A, .6f) && fringing.image.GetPixel(15, 8).A == 0,
            "Chromatic Aberration separates color at the edge without changing the layer silhouette");
    }

    private void VerifyLensCorrection()
    {
        var intrinsics = new FootageCameraCalibration.Intrinsics(52, 1.5, new Vector2(.45f, .55f), .12, -.03);
        var p = new Vector2(.84f, .28f);
        var distorted = FootageCameraCalibration.Distort(intrinsics, p);
        Check(distorted.DistanceTo(p) > .005f && FootageCameraCalibration.Undistort(intrinsics, distorted).DistanceTo(p) < .00001f,
            "Radial lens correction maps footage and CGI in opposite directions around the calibrated optical center");
        var offsetLens = intrinsics with { K1 = 0, K2 = 0, P1 = .028, P2 = -.037 };
        var opposite = 2 * offsetLens.Principal - p;
        var offCenterA = FootageCameraCalibration.Distort(offsetLens, p);
        var offCenterB = FootageCameraCalibration.Distort(offsetLens, opposite);
        Check((offCenterA + offCenterB).DistanceTo(2 * offsetLens.Principal) > .01f &&
            FootageCameraCalibration.Undistort(offsetLens, offCenterA).DistanceTo(p) < .00001f &&
            FootageCameraCalibration.Undistort(offsetLens, offCenterB).DistanceTo(opposite) < .00001f,
            "Tangential distortion has the expected asymmetric shift and can be inverted on both sides of the lens");
    }

    private void VerifyPatchRepair()
    {
        using var document = new CompositingDocument { canvas_size = new Vector2I(16, 16) };
        using var evaluator = new CompositingEvaluator();
        var original = Add(document, CompositeLayer.Kind.Image, "Damaged");
        using var photo = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
        photo.Fill(Colors.Green);
        photo.SetPixel(8, 8, Colors.Red);
        photo.SetPixel(1, 1, Colors.Blue);
        original.source_image = ImageTexture.CreateFromImage(photo);
        var layer = Add(document, CompositeLayer.Kind.Mask, "Scratch");
        var path = CompositeRoto.NewShape("Repair");
        var pose = CompositeRoto.At(path, 0);
        CompositeRoto.SetPose(path, pose with
        {
            Points = new[] { new Vector2(.4f, .4f), new Vector2(.65f, .4f), new Vector2(.65f, .65f), new Vector2(.4f, .65f) }
        }, 0);
        layer.settings[CompositeRoto.Property] = new GArray { path };
        var graph = new CompositeGraph();
        var image = new CompositeGraphNode { kind = "Layer Source", settings = new Settings { ["layer_id"] = original.id } };
        var matte = new CompositeGraphNode { kind = "Roto Matte", settings = new Settings { ["layer_id"] = layer.id } };
        var patch = new CompositeGraphNode { kind = "Patch Repair" };
        foreach (var node in new[] { image, matte, patch }) graph.nodes.Add(node);
        graph.connections.Add(new CompositeGraphConnection { from_node = image.id, from_port = "image", to_node = patch.id, to_port = "image" });
        graph.connections.Add(new CompositeGraphConnection { from_node = matte.id, from_port = "mask", to_node = patch.id, to_port = "mask" });
        using var repaired = evaluator.evaluate_node_output(document, graph, patch.id, 0);
        Check(repaired?.image?.GetPixel(8, 8).IsEqualApprox(Colors.Green) == true &&
            repaired.image.GetPixel(1, 1).IsEqualApprox(Colors.Blue) && photo.GetPixel(8, 8).IsEqualApprox(Colors.Red),
            "Patch Repair fills a masked defect from its neighbors while preserving the original source and pixels outside the matte");
    }

    private void VerifyLut()
    {
        using var input = new System.IO.StringReader(
            "LUT_3D_SIZE 2\nDOMAIN_MAX 2 2 2\n0 0 0\n0 0 2\n0 2 0\n0 2 2\n2 0 0\n2 0 2\n2 2 0\n2 2 2\n");
        using var table = CompositeLut.Import(input, "Swap red and blue");
        var lut = CompositeLut.Load(table)!;
        Check(lut.Map(new Vector3(.4f, 1.5f, 2)).IsEqualApprox(new Vector3(2, 1.5f, .4f)),
            "A .cube LUT honors red-fastest RGB indexing, trilinear sampling, and the HDR input domain");
        using var sample = Image.CreateEmpty(1, 1, false, Image.Format.Rgbaf);
        sample.SetPixel(0, 0, new Color(.4f, .8f, 1.6f, .3f));
        using var evaluator = new CompositingEvaluator();
        using var buffer = new CompositeBuffer { image = sample, color_space = "linear_srgb" };
        using var settings = new Settings { ["lut"] = table, ["srgb"] = false, ["strength"] = .25f };
        using var mixed = evaluator.ApplyLuts(buffer, settings);
        Check(mixed?.image != null && mixed.image.GetPixel(0, 0).IsEqualApprox(new Color(.7f, .8f, 1.3f, .3f)),
            "A color LUT mixes in float linear RGB and preserves fractional alpha");
    }

    private void VerifyRoto()
    {
        using var document = new CompositingDocument { canvas_size = new Vector2I(100, 100) };
        using var evaluator = new CompositingEvaluator();
        var subject = Add(document, CompositeLayer.Kind.Solid, "Subject", Colors.Red);
        var mask = Add(document, CompositeLayer.Kind.Mask, "Roto");
        subject.mask_id = mask.id;
        using var shape = CompositeRoto.NewShape("Subject");
        var start = CompositeRoto.At(shape, 0) with { Feather = .04f };
        CompositeRoto.SetPose(shape, start, 0, true);
        var end = start.Points.Select(p => p + new Vector2(.26f, 0)).ToArray();
        CompositeRoto.SetPose(shape, start with { Points = end }, 2, true);
        CompositeRoto.InsertPoint(shape, 0, .5f);
        mask.settings[CompositeRoto.Property] = new GArray { shape };
        Color Pixel(double time, int x, int y) => evaluator.evaluate(document, time, false)!.image!.GetPixel(x, y);
        Check(Pixel(0, 50, 50).IsEqualApprox(Colors.Red) && Pixel(0, 10, 50).A == 0 &&
            Pixel(0, 32, 50).A is > .4f and < .7f, "Roto feathers the matte without drawing a white overlay onto the subject");
        Check(Pixel(2, 50, 50).A == 0 && Pixel(2, 75, 50).A > .99f && Pixel(1, 50, 50).A > .99f &&
            CompositeRoto.At(shape, 1).Points.Length == 5, "Roto tracks interpolate and segment splits keep all poses in sync");
        float linear = CompositeRoto.At(shape, .5).Points[0].X;
        var originalPose = CompositeRoto.At(shape, 0);
        CompositeRoto.SetPose(shape, originalPose with { Outgoing = CompositeRoto.Interpolation.Smooth }, 0);
        float smooth = CompositeRoto.At(shape, .5).Points[0].X;
        CompositeRoto.SetPose(shape, originalPose with { Outgoing = CompositeRoto.Interpolation.Hold }, 0);
        Check(smooth > originalPose.Points[0].X && smooth < linear &&
            CompositeRoto.At(shape, 1.999).Points.SequenceEqual(originalPose.Points) &&
            Math.Abs(CompositeRoto.At(shape, 2).Points[0].X - end[0].X) < .00001f,
            "Roto keys support linear, smooth and stepped outgoing interpolation at the exact boundary");
        CompositeRoto.SetPose(shape, originalPose, 0);
        var hole = CompositeRoto.NewShape("Hole");
        hole["mode"] = 1;
        var holePose = CompositeRoto.At(hole, 0);
        CompositeRoto.SetPose(hole, holePose with { Points = holePose.Points.Select(p => Vector2.One / 2 + (p - Vector2.One / 2) * .5f).ToArray() }, 0);
        mask.settings[CompositeRoto.Property] = new GArray { shape, hole };
        Check(Pixel(0, 50, 50).A == 0 && Pixel(0, 37, 50).A > .99f, "Subtract roto shapes carve transparent holes");
        using var previewer = new CompositeWorkspacePreview();
        using var preview = previewer.prepare(document, 50);
        var reduced = evaluator.evaluate(preview, 0, false)!.image!;
        Check(reduced.GetPixel(19, 25).A > .99f && reduced.GetPixel(25, 25).A == 0, "Roto matches full-size rendering at a reduced preview resolution");
        using var varying = CompositeRoto.NewShape("Local feather");
        var variablePose = (CompositeRoto.At(varying, 0) with { Feather = 0 }).WithPointFeather(1, .12f).WithPointFeather(2, .12f);
        CompositeRoto.SetPose(varying, variablePose, 0, true);
        CompositeRoto.SetPose(varying, variablePose.WithPointFeather(1, .24f).WithPointFeather(2, .24f), 2, true);
        using var variableShapes = new GArray { varying };
        using var differentEdges = CompositeRoto.Render(new Vector2I(100, 100), variableShapes, 0);
        using var widthBetweenKeys = CompositeRoto.Render(new Vector2I(100, 100), variableShapes, 1);
        Check(differentEdges.GetPixel(28, 50).A == 0 && differentEdges.GetPixel(72, 50).A is > .25f and < .4f &&
            widthBetweenKeys.GetPixel(72, 50).A > differentEdges.GetPixel(72, 50).A,
            "Point feathering changes local alpha and interpolates between authored times");
        CompositeRoto.InsertPoint(varying, 1, .5f);
        Check(CompositeRoto.At(varying, 1).PointFeathers is { Length: 5 } &&
            Math.Abs(CompositeRoto.At(varying, 1).FeatherAt(2) - .18f) < .00001f,
            "Splitting an edge preserves its interpolated feather at the new point");
        CompositeRoto.SetPose(varying, (CompositeRoto.At(varying, 0) with { Falloff = 2 }).WithPointFeather(0, -1), 0);
        using var adjustedFalloff = CompositeRoto.Render(new Vector2I(100, 100), variableShapes, 0);
        Check(adjustedFalloff.GetPixel(72, 50).A > differentEdges.GetPixel(72, 50).A &&
            adjustedFalloff.GetPixel(28, 50).A == 0, "Feather falloff adjusts rolloff without softening an unrelated hard edge");
        var offsetPose = CompositeRoto.At(varying, 0);
        CompositeRoto.SetPose(varying, offsetPose with { Offset = .05f }, 0);
        using var expanded = CompositeRoto.Render(new Vector2I(100, 100), variableShapes, 0);
        CompositeRoto.SetPose(varying, offsetPose with { Offset = -.05f }, 0);
        using var contracted = CompositeRoto.Render(new Vector2I(100, 100), variableShapes, 0);
        Check(expanded.GetPixel(28, 50).A > .99f && contracted.GetPixel(34, 50).A == 0 &&
            CompositeRoto.At(varying, 0).Points.SequenceEqual(offsetPose.Points),
            "Signed edge offset expands and contracts actual alpha without moving the editable spline");
        var graph = new CompositeGraph();
        CompositeGraphNode Node(string kind, Settings? fields = null)
        {
            var node = new CompositeGraphNode { kind = kind, settings = fields ?? new Settings() };
            graph.nodes.Add(node);
            return node;
        }
        void Connect(CompositeGraphNode from, CompositeGraphNode to, string input, string output = "image") =>
            graph.connections.Add(new CompositeGraphConnection { from_node = from.id, from_port = output, to_node = to.id, to_port = input });
        var plate = Node("Solid Color", new Settings { ["color"] = Colors.Blue });
        var source = Node("Solid Color", new Settings { ["color"] = Colors.Red });
        var matte = Node("Roto Matte", new Settings { ["layer_id"] = mask.id });
        var clean = Node("Clean Plate");
        var sink = Node("Output");
        graph.output_node = sink.id;
        Connect(plate, clean, "reference");
        Connect(source, clean, "image");
        Connect(matte, clean, "mask", "mask");
        Connect(clean, sink, "image");
        var repaired = evaluator.evaluate_graph(document, graph, 0, false)?.image;
        Check(repaired?.GetPixel(37, 50).IsEqualApprox(Colors.Blue) == true &&
            repaired.GetPixel(50, 50).IsEqualApprox(Colors.Red) && repaired.GetPixel(0, 0).IsEqualApprox(Colors.Red),
            "A clean plate graph repairs only pixels covered by its animated matte");
        const string path = "user://roto_acceptance.tres";
        try
        {
            bool saved = ResourceSaver.Save(document, path) == Error.Ok;
            using var reopened = ResourceLoader.Load<CompositingDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved && reopened != null && evaluator.evaluate(reopened, 2, false)!.image!.GetPixel(75, 50).A > .99f,
                "Roto poses and ordering survive saving and reopening");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private void VerifyCgiVectorShutter()
    {
        const int width = 17, height = 5;
        using var document = new CompositingDocument { canvas_size = new Vector2I(width, height), frame_rate = 24 };
        using var evaluator = new CompositingEvaluator();
        using var frame = Image.CreateEmpty(width, height, false, Image.Format.Rgbaf);
        frame.Fill(new Color(0, 0, 1, 0)); // hidden blue must not contaminate the trail
        frame.SetPixel(7, 2, new Color(2, .4f, 0, .8f));
        frame.SetPixel(15, 2, Colors.Green);
        using var velocity = Image.CreateEmpty(width, height, false, Image.Format.Rgbaf);
        velocity.SetPixel(7, 2, new Color(8, 0, 0, 1));
        velocity.SetPixel(15, 2, new Color(float.NaN, 0, 0, 1));
        using var subject = new CompositeBuffer { image = frame };
        using var motion = new CompositeBuffer { image = velocity, channel_layout = "motion_xy",
            motion_units = "pixels", motion_interval = 1.0 / 24 };
        using var settings = new Settings { ["exposure_mode"] = 1, ["exposure_seconds"] = 1.0 / 24, ["samples"] = 8 };
        using var result = evaluator.VectorMotionBlur(document, subject, motion, settings);
        if (result?.image is not { } image) { Check(false, "Vector shutter renders: " + evaluator.last_error); return; }
        float alpha = 0;
        for (int x = 0; x < 13; x++) alpha += image.GetPixel(x, 2).A;
        var trail = image.GetPixel(4, 2);
        Check(Math.Abs(alpha - .8f) < .001f && trail.A > .05f &&
            Math.Abs(trail.R - 2) < .001f && trail.B < .0001f && image.GetPixel(10, 2).A > .05f,
            "CGI vector shutter extends the silhouette on both sides, conserves coverage and preserves HDR edge color");
        Check(image.GetPixel(15, 2).IsEqualApprox(Colors.Green) && image.GetPixel(7, 0).A == 0,
            "Stationary or invalid motion remains local; transparent hidden color never becomes visible");
        document.frame_rate = 60;
        using var fixedExposure = evaluator.VectorMotionBlur(document, subject, motion, settings);
        Check(fixedExposure?.image?.GetPixel(4, 2).IsEqualApprox(trail) == true,
            "A fixed exposure in seconds is independent of output frame rate");
        settings["exposure_seconds"] = 0.0;
        Check(evaluator.VectorMotionBlur(document, subject, motion, settings) == subject,
            "Zero physical shutter returns the original CGI raster");
        frame.SetPixel(7, 2, Colors.Transparent);
        frame.SetPixel(0, 2, Colors.Red);
        velocity.SetPixel(0, 2, new Color(8, 0, 0, 1));
        settings["exposure_seconds"] = 1.0 / 24;
        using var clipped = evaluator.VectorMotionBlur(document, subject, motion, settings);
        float clippedAlpha = 0;
        if (clipped?.image is { } clippedImage)
            for (int x = 0; x < 6; x++) clippedAlpha += clippedImage.GetPixel(x, 2).A;
        Check(clippedAlpha is > .4f and < .7f, "Offscreen shutter samples leave the frame instead of accumulating on its border");
    }

    private void VerifySharedCgiShutter()
    {
        using var document = new CompositingDocument { canvas_size = new Vector2I(2, 2), duration = 2, frame_rate = 24 };
        using var evaluator = new CompositingEvaluator();
        var timing = Add(document, CompositeLayer.Kind.Video, "Timing only");
        timing.source_path = "user://shutter_clock_fixture.mp4";
        timing.playback_speed = 2;
        using var graph = new CompositeGraph();
        CompositeGraphNode Node(string kind, Settings settings)
        {
            var node = new CompositeGraphNode { kind = kind, settings = settings };
            graph.nodes.Add(node);
            return node;
        }
        void Link(CompositeGraphNode from, string output, CompositeGraphNode to, string port) =>
            graph.connections.Add(new CompositeGraphConnection { from_node = from.id, from_port = output, to_node = to.id, to_port = port });
        var source = Node("Solid Color", new Settings { ["color"] = Colors.White });
        source.SetKey("color", 0, new Color(1, 1, 1, 0));
        source.SetKey("color", 1, Colors.White);
        var exposure = Node(CompositeValueNodes.Scalar, new Settings { ["value"] = .4 });
        var center = Node(CompositeValueNodes.Scalar, new Settings { ["value"] = .5 });
        var samples = Node(CompositeValueNodes.Integer, new Settings { ["value"] = 3 });
        CompositeGraphNode Pass()
        {
            var pass = Node("Motion Blur", new Settings { ["blur_mode"] = 2, ["layer_id"] = timing.id,
                [CompositeCgiShot.SourceShutter] = true });
            Link(source, "image", pass, "image");
            Link(exposure, "value", pass, "exposure_seconds");
            Link(center, "value", pass, "shutter_center");
            Link(samples, "value", pass, "samples");
            return pass;
        }
        var first = Pass();
        var second = Pass();
        var output = Node("Output", new Settings());
        Link(first, "image", output, "image");
        graph.output_node = output.id;
        float Alpha(CompositeGraphNode node)
        {
            using var result = evaluator.evaluate_node_output(document, graph, node.id, .5);
            if (result?.image is not { } image) return -1;
            using (image) return image.GetPixel(0, 0).A;
        }
        Check(graph.compile_errors().Length == 0 &&
            Math.Abs(Alpha(first) - .6f) < .001f && Math.Abs(Alpha(second) - .6f) < .001f,
            "Both shutter passes integrate the same source exposure after a 2x clip retime");
        document.frame_rate = 60;
        Check(Math.Abs(Alpha(first) - .6f) < .001f,
            "Shared physical shutter is independent of output FPS");
        exposure.settings["value"] = .2;
        Check(Math.Abs(Alpha(first) - .55f) < .001f && Math.Abs(Alpha(second) - .55f) < .001f,
            "Editing a single exposure value updates both linked passes without a stale render");
        exposure.settings["value"] = 0.0;
        Check(Math.Abs(Alpha(first) - .5f) < .001f, "Zero shared exposure bypasses subframe blur");
    }

    private void VerifyCgiSubframeDepth()
    {
        var size = new Vector2I(9, 9);
        var lens = new FootageCameraCalibration.Intrinsics(90, 1, Vector2.One * .5f);
        var source = new float[81];
        var projected = new float[81];
        source[4 * 9 + 4] = 4;
        source[4 * 9 + 5] = 2;
        source[0] = float.NaN;
        var moved = new Transform3D(Basis.Identity, Vector3.Right * (8f / 9));
        Check(CompositeCgiShot.ReprojectDepth(source, projected, size, lens, Transform3D.Identity, moved) &&
            Math.Abs(projected[4 * 9 + 3] - 2) < .00001f &&
            projected[4 * 9 + 4] == 0 && projected[4 * 9 + 5] == 0 &&
            projected.Count(z => z > 0) == 1,
            "Shutter camera translation reprojects metric depth, resolves collisions to the nearest surface and preserves holes");
        Array.Clear(source);
        source[4 * 9 + 4] = 4;
        moved = new Transform3D(Basis.Identity, Vector3.Forward);
        Check(CompositeCgiShot.ReprojectDepth(source, projected, size, lens, Transform3D.Identity, moved) &&
            Math.Abs(projected[4 * 9 + 4] - 3) < .00001f && projected.Count(z => z > 0) == 1,
            "Camera translation along view Z changes the measured depth in the shutter camera");
        var invalid = new Transform3D(Basis.FromScale(new Vector3(2, 1, 1)), Vector3.Zero);
        Check(!CompositeCgiShot.ReprojectDepth(source, projected, size, lens, invalid, Transform3D.Identity),
            "Shutter depth rejects non-rigid camera transforms");
        var distorted = lens with { K1 = .08, K2 = -.01 };
        Array.Clear(source);
        source[2 * 9 + 6] = 3;
        Check(CompositeCgiShot.ReprojectDepth(source, projected, size, distorted, Transform3D.Identity, Transform3D.Identity) &&
            Math.Abs(projected[2 * 9 + 6] - 3) < .00001f && projected.Count(z => z > 0) == 1,
            "Reprojection respects the measured distorted lens rather than interpreting its pixels as rectified rays");
    }

    private void VerifyMetricDepthCameraAnchor()
    {
        using var depth = Image.CreateEmpty(32, 24, false, Image.Format.Rf);
        depth.Fill(new Color(3, 0, 0));
        using var asset = new KiwiFootageDepthMap
        {
            Samples = depth, SourceMethod = KiwiFootageDepthMap.Method.Stereo,
            FootagePath = "user://metric_anchor_fixture.mp4", SourceTime = .4,
            DepthUnits = 1, HasAlignedCamera = true, LensAspect = 4.0 / 3,
            CameraPose = new Transform3D(Basis.Identity, new Vector3(1, 2, 3))
        };
        Check(MotionTrackingWorkspace.MetricDepthAnchor(asset, Vector2.One * .5f, out var center) &&
            center.DistanceTo(new Vector3(1, 2, 0)) < .0001f,
            "Metric depth anchor unprojects camera-Z in the asset's calibrated world frame");
        depth.SetPixel(16, 12, new Color(1, 0, 0));
        Check(!MotionTrackingWorkspace.MetricDepthAnchor(asset, Vector2.One * .5f, out _),
            "A depth discontinuity cannot seed a camera anchor");
        depth.SetPixel(16, 12, new Color(3, 0, 0));
        using var project = new MotionTrackingDocument { footage = asset.FootagePath, source_frame_rate = 5 };
        int index = 0;
        foreach (float y in new[] { .2f, .5f, .8f })
        foreach (float x in new[] { .2f, .5f, .8f })
            project.tracks.Add(new Settings
            {
                ["id"] = $"anchor-{index++}", ["times"] = new[] { .4 },
                ["points"] = new[] { new Vector2(x, y) }, ["flags"] = new[] { 1 }
            });
        project.tracks[0]["exclude_camera"] = true;
        project.tracks[1]["flags"] = new[] { 2 };
        bool seeded = MotionTrackingWorkspace.SeedMetricDepthCamera(project, asset, .0001, out string error);
        Check(seeded && project.metric_scale_known && project.camera_samples.Count == 1 &&
            project.reconstructed_points.Count == 7 && project.tracks.Count == 9 &&
            project.camera_samples[0]["pose"].AsTransform3D() == asset.CameraPose,
            "Measured-depth camera seeding preserves authored tracks and excludes lost or non-static observations: " + error);
        string original = asset.FootagePath;
        asset.FootagePath = "user://different_recording.mp4";
        Check(!MotionTrackingWorkspace.SeedMetricDepthCamera(project, asset, .0001, out _) &&
            project.reconstructed_points.Count == 7 && project.camera_samples.Count == 1,
            "A mismatched depth observation cannot replace the current camera solve");
        asset.FootagePath = original;
    }

    private void VerifyEditableSnapshotOwnership()
    {
        using var document = new CompositingDocument { canvas_size = new Vector2I(32, 24), duration = 2 };
        using var image = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
        using var media = ImageTexture.CreateFromImage(image);
        var parent = Add(document, CompositeLayer.Kind.Group, "Parent");
        var plate = Add(document, CompositeLayer.Kind.Image, "Plate");
        plate.source_image = media;
        plate.parent_id = parent.id;
        plate.settings["nested"] = new Settings { ["value"] = 5 };
        parent.children.Add(plate);
        using var graph = new CompositeGraph();
        var source = new CompositeGraphNode { kind = "Layer Source", settings = new Settings
            { ["layer_id"] = plate.id, ["texture"] = media } };
        var output = new CompositeGraphNode { kind = "Output" };
        graph.nodes.Add(source);
        graph.nodes.Add(output);
        graph.connections.Add(new CompositeGraphConnection { from_node = source.id, from_port = "image",
            to_node = output.id, to_port = "image" });
        graph.comments.Add(new CompositeGraphComment { title = "Notes", members = new[] { source.id } });
        graph.output_node = output.id;
        document.graphs.Add(graph);
        document.active_graph_id = graph.id;
        document.set_layer_key(plate.id, "position", 0, new Vector2(16, 12));
        document.SetMeta("snapshot_fixture", new Settings { ["value"] = 7 });

        using var copy = (CompositingDocument)CompositeWorkspaceHistory.CopyEditableState(document);
        var copiedParent = (CompositeLayer)copy.layers[0];
        var copiedPlate = (CompositeLayer)copy.layers[1];
        var copiedGraph = (CompositeGraph)copy.graphs[0];
        var copiedSource = (CompositeGraphNode)copiedGraph.nodes[0];
        Check(copy.document_id == document.document_id && copy.active_graph_id == graph.id &&
            copiedParent.children[0].GetInstanceId() == copiedPlate.GetInstanceId() &&
            copiedPlate.GetInstanceId() != plate.GetInstanceId() &&
            copiedPlate.source_image!.GetInstanceId() == media.GetInstanceId() &&
            copiedSource.settings["texture"].AsGodotObject()!.GetInstanceId() == media.GetInstanceId(),
            "Editable compositor snapshots preserve graph references and shared media without sharing layers");
        using (var edited = copiedPlate.settings["nested"].AsGodotDictionary()) edited["value"] = 9;
        copiedGraph.comments[0].members[0] = output.id;
        ((CompositeGraphConnection)copiedGraph.connections[0]).from_port = "mask";
        copiedSource.settings["layer_id"] = parent.id;
        copy.set_layer_key(plate.id, "position", 0, new Vector2(3, 4));
        using (var edited = copy.GetMeta("snapshot_fixture").AsGodotDictionary()) edited["value"] = 8;
        using var originalNested = plate.settings["nested"].AsGodotDictionary();
        using var originalMeta = document.GetMeta("snapshot_fixture").AsGodotDictionary();
        Check(originalNested["value"].AsInt32() == 5 && originalMeta["value"].AsInt32() == 7 &&
            graph.comments[0].members[0] == source.id &&
            ((CompositeGraphConnection)graph.connections[0]).from_port == "image" &&
            source.settings["layer_id"].AsString() == plate.id &&
            document.sample_layer_value(plate.id, "position", 0, Vector2.Zero).AsVector2() == new Vector2(16, 12),
            "Editing a compositor snapshot cannot mutate original nested settings, metadata, graph topology or animation");
        // Exercise native workspace creation's empty-document path repeatedly
        // under GC pressure, not just an authored document with live children.
        bool emptyCopies = true;
        for (int i = 0; i < 24; i++)
        {
            if (i % 8 == 0) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            using var empty = new CompositingDocument();
            using var snapshot = (CompositingDocument)CompositeWorkspaceHistory.CopyEditableState(empty);
            emptyCopies &= snapshot.document_id == empty.document_id && snapshot.layers.Count == 0 && snapshot.graphs.Count == 0;
        }
        Check(emptyCopies, "Empty editable preview snapshots survive repeated construction and garbage collection");
    }

    private void VerifyCgiDepthEditCache()
    {
        using var document = new CompositingDocument { canvas_size = new Vector2I(2, 2) };
        using var evaluator = new CompositingEvaluator();
        using var pixels = Image.CreateEmpty(2, 2, false, Image.Format.Rf);
        pixels.Fill(new Color(4, 0, 0));
        using var texture = ImageTexture.CreateFromImage(pixels);
        using var graph = new CompositeGraph();
        var depth = new CompositeGraphNode { kind = "Depth Map", settings = new Settings { ["texture"] = texture } };
        var solid = new CompositeGraphNode { kind = "Solid Color", settings = new Settings { ["color"] = Colors.Red } };
        var compare = new CompositeGraphNode { kind = "Depth Compare", settings = new Settings
            { ["subject_depth"] = 3.0, ["softness"] = 0.0 } };
        var output = new CompositeGraphNode { kind = "Output" };
        graph.nodes.Add(depth); graph.nodes.Add(solid); graph.nodes.Add(compare); graph.nodes.Add(output);
        graph.connections.Add(new CompositeGraphConnection { from_node = depth.id, from_port = "depth",
            to_node = compare.id, to_port = "depth" });
        graph.connections.Add(new CompositeGraphConnection { from_node = solid.id, from_port = "image",
            to_node = compare.id, to_port = "image" });
        graph.connections.Add(new CompositeGraphConnection { from_node = compare.id, from_port = "image",
            to_node = output.id, to_port = "image" });
        graph.output_node = output.id;
        using var before = evaluator.evaluate_graph(document, graph, 0, false);
        pixels.Fill(new Color(1, 0, 0));
        texture.Update(pixels);
        using var after = evaluator.evaluate_graph(document, graph, 0, false);
        using var direct = evaluator.evaluate_node_output(document, graph, depth.id, 0);
        Check(before?.image?.GetPixel(0, 0).A > .99f && after?.image?.GetPixel(0, 0).A < .01f &&
            Math.Abs((direct?.image?.GetPixel(0, 0).R ?? -1) - 1) < .00001f,
            "Editing an embedded depth texture invalidates both its branch cache and the full CGI occlusion result");
    }

    private void VerifyCgiMissingTracking()
    {
        using var document = new CompositingDocument { canvas_size = new Vector2I(12, 8), duration = 4 };
        using var evaluator = new CompositingEvaluator();
        var overlay = Add(document, CompositeLayer.Kind.Solid, "Tracked CGI", Colors.Red);
        overlay.settings["tracking_mode"] = CompositingEvaluator.FollowObject;
        Check(evaluator.TrackingProjection(document, overlay, 0, out bool missing) == null && missing,
            "A missing object-tracking resource hides the CGI attachment rather than showing its authored origin");
        overlay.settings["tracking_mode"] = 1;
        Check(evaluator.TrackingProjection(document, overlay, 0, out bool planarMissing) == null && planarMissing,
            "A missing planar-tracking resource also hides the CGI attachment");
        using var tracking = new MotionTrackingDocument { footage = "user://cgi_plate_fixture.mp4" };
        overlay.settings["tracking_document"] = tracking;
        var plate = Add(document, CompositeLayer.Kind.Video, "Matching footage");
        plate.source_path = tracking.footage;
        plate.start_time = 2;
        plate.end_time = 3;
        Check(evaluator.TrackingProjection(document, overlay, 1, out bool gap) == null && gap,
            "A linked attachment does not leak into a gap before its matching footage plate");
        tracking.object_samples.Add(new Settings { ["time"] = .5, ["valid"] = true,
            ["matrix"] = new[] { 1d, 0, .1, 0, 1, 0, 0, 0, 1 } });
        tracking.object_samples.Add(new Settings { ["time"] = 1.5, ["valid"] = true,
            ["matrix"] = new[] { 1d, 0, .3, 0, 1, 0, 0, 0, 1 } });
        var overlapping = Add(document, CompositeLayer.Kind.Video, "Another edit of the same footage");
        overlapping.source_path = plate.source_path;
        overlapping.start_time = 2.25;
        overlapping.end_time = 4;
        overlapping.source_time_offset = 1.25;
        overlay.settings["tracking_mode"] = CompositingEvaluator.FollowObject;
        var point = new Vector2(.5f, .5f);
        var automatic = evaluator.TrackingProjection(document, overlay, 2.5, out bool autoHidden);
        overlay.settings[CompositingEvaluator.TrackingTimingLayer] = plate.id;
        var bound = evaluator.TrackingProjection(document, overlay, 2.5, out bool boundHidden);
        Check(!autoHidden && !boundHidden && automatic != null && bound != null &&
            Math.Abs(FootagePlanarSolver.Map(automatic, point).X - .2f) < .001 &&
            Math.Abs(FootagePlanarSolver.Map(bound, point).X - .4f) < .001,
            "An explicitly bound attachment follows its chosen clip's trim rather than an overlapping edit of the same footage");
        Check(evaluator.TrackingProjection(document, overlay, 3.1, out bool expired) == null && expired,
            "A bound attachment is hidden after its own clip ends even while another instance is active");
        string source = plate.source_path;
        plate.source_path = "user://unrelated_plate.mp4";
        Check(evaluator.TrackingProjection(document, overlay, 2.5, out bool relinked) == null && relinked,
            "Relinking a bound clip to different footage never falls back to another tracked clip");
        plate.source_path = source;
        document.layers.Remove(plate);
        Check(evaluator.TrackingProjection(document, overlay, 2.5, out bool deleted) == null && deleted,
            "Removing the bound clip preserves an explicit missing attachment rather than silently rebinding");
        overlay.settings["tracking_mode"] = 0;
        Check(evaluator.TrackingProjection(document, overlay, 1, out bool disabled) == null && !disabled,
            "Unbinding tracking restores manual placement");
    }
}
