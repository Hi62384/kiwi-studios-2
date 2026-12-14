using Godot;
using Settings = Godot.Collections.Dictionary;

internal static class CompositeGraphPresets
{
    internal enum Kind
    {
        Over, GreenScreen, Roto, Cgi, Shadow, Reflection, Occlusion, Glow,
        LightWrap, ColorMatch, Grain, Defocus, MotionBlur, Grade, Vfx, FootageRepair, StabilizedKey, TrackedInsert, StabilizeFootage, FilmMatch,
        LensMatchedCgi, ProxyOcclusion, ProxyAndMatteOcclusion, LensMatchedProxyOcclusion, EmissionSpill, SceneIntegration,
        ReferencePlaneOcclusion, CalibratedShot, CalibratedShotMatte, CalibratedMeasuredShot, CalibratedMeasuredShotMatte
    }
    internal enum Source { Image, Scene, Matte, Footage, TrackedFootage, MetricPlaneFootage, CalibratedFootage }
    internal readonly record struct Input(string Name, Source Source = Source.Image);
    internal readonly record struct Preset(Kind Kind, string Name, Input[] Inputs);

    internal static bool IsCalibrated(Kind kind) =>
        kind is Kind.CalibratedShot or Kind.CalibratedShotMatte or Kind.CalibratedMeasuredShot or Kind.CalibratedMeasuredShotMatte;
    internal static bool UsesMeasuredDepth(Kind kind) =>
        kind is Kind.CalibratedMeasuredShot or Kind.CalibratedMeasuredShotMatte;
    internal static bool UsesForeground(Kind kind) =>
        kind is Kind.CalibratedShotMatte or Kind.CalibratedMeasuredShotMatte;

    private static readonly Input Foreground = new("Foreground");
    private static readonly Input Background = new("Background");
    internal static readonly Preset[] Library =
    {
        new(Kind.Over, "Basic Over", new[] { Foreground, Background }),
        new(Kind.GreenScreen, "Green-Screen Composite", new[] { new Input("Green-screen plate"), Background }),
        new(Kind.Roto, "Roto Foreground", new[] { Foreground, Background, new Input("Roto mask", Source.Matte) }),
        new(Kind.Cgi, "CGI Over Footage", new[] { new Input("CGI beauty"), Background }),
        new(Kind.LensMatchedCgi, "Lens-Matched CGI", new[] { new Input("Rectified CGI beauty"), new Input("Calibrated footage", Source.TrackedFootage) }),
        new(Kind.LensMatchedProxyOcclusion, "Lens-Matched Proxy Occlusion", new[]
        {
            new Input("Scene with calibrated CGI and proxies", Source.Scene),
            new Input("Calibrated footage", Source.TrackedFootage)
        }),
        new(Kind.Shadow, "Shadow Catcher Composite", new[] { new Input("Scene with Shadow Catcher", Source.Scene), Background }),
        new(Kind.EmissionSpill, "CGI Light Spill", new[] { new Input("Emissive CGI scene", Source.Scene), new Input("Source footage", Source.Footage) }),
        new(Kind.SceneIntegration, "CGI Shot Composite", new[]
        {
            new Input("Scene with CGI, proxies, and catchers", Source.Scene),
            new Input("Rectified footage or plate")
        }),
        new(Kind.CalibratedShot, "Calibrated CGI Shot", new[]
        {
            new Input("Camera-matched CGI scene", Source.Scene),
            new Input("Calibrated original footage", Source.CalibratedFootage)
        }),
        new(Kind.CalibratedShotMatte, "Calibrated CGI Shot + Foreground", new[]
        {
            new Input("Camera-matched CGI scene", Source.Scene),
            new Input("Calibrated original footage", Source.CalibratedFootage),
            new Input("Foreground matte in original footage coordinates", Source.Matte)
        }),
        new(Kind.CalibratedMeasuredShot, "Calibrated CGI Shot + Measured Depth", new[]
        {
            new Input("Camera-matched CGI scene", Source.Scene),
            new Input("Calibrated original footage", Source.CalibratedFootage)
        }),
        new(Kind.CalibratedMeasuredShotMatte, "Calibrated CGI Shot + Depth + Foreground", new[]
        {
            new Input("Camera-matched CGI scene", Source.Scene),
            new Input("Calibrated original footage", Source.CalibratedFootage),
            new Input("Foreground matte in original footage coordinates", Source.Matte)
        }),
        new(Kind.Reflection, "Reflection Composite", new[] { new Input("Scene with Reflection Catcher", Source.Scene), Background }),
        new(Kind.Occlusion, "Depth Occlusion", new[] { Foreground, Background, new Input("Occluder depth scene", Source.Scene) }),
        new(Kind.ProxyOcclusion, "Reconstruction Proxy Occlusion", new[] { new Input("Scene with CGI and proxies", Source.Scene), new Input("Source footage", Source.Footage) }),
        new(Kind.ReferencePlaneOcclusion, "Tracked Plane Occlusion", new[]
        {
            new Input("Calibrated CGI scene", Source.Scene),
            new Input("Footage with a metric reference plane", Source.MetricPlaneFootage)
        }),
        new(Kind.ProxyAndMatteOcclusion, "Proxy and Foreground Matte Occlusion", new[]
        {
            new Input("Scene with CGI and proxies", Source.Scene), new Input("Source footage", Source.Footage),
            new Input("Moving foreground matte", Source.Matte)
        }),
        new(Kind.Glow, "CGI Glow", new[] { new Input("CGI beauty") }),
        new(Kind.LightWrap, "Light Wrap", new[] { Foreground, Background }),
        new(Kind.ColorMatch, "Color Match", new[] { new Input("Image to match"), new Input("Color reference") }),
        new(Kind.Grain, "Film Grain Match", new[] { new Input("Clean plate") }),
        new(Kind.FilmMatch, "Film Match", new[] { new Input("Image or CGI layer") }),
        new(Kind.Defocus, "Depth of Field", new[] { new Input("Scene beauty"), new Input("Depth scene", Source.Scene) }),
        new(Kind.MotionBlur, "Motion Blur", new[] { new Input("Moving layer") }),
        new(Kind.Grade, "Stylized Color Grade", new[] { new Input("Image layer") }),
        new(Kind.Vfx, "2D VFX Composite", new[] { new Input("VFX layer"), Background }),
        new(Kind.FootageRepair, "Footage Cleanup", new[] { new Input("Video layer", Source.Footage) }),
        new(Kind.StabilizedKey, "Stabilized Green Screen", new[] { new Input("Green-screen footage", Source.Footage), Background }),
        new(Kind.TrackedInsert, "Tracked Insert", new[] { new Input("Insert"), new Input("Plate with planar tracking", Source.TrackedFootage) }),
        new(Kind.StabilizeFootage, "Stabilize Footage", new[] { new Input("Footage with planar tracking", Source.TrackedFootage) })
    };

    internal static bool Accepts(Source expected, Resource layer, CompositingEvaluator? evaluator = null)
    {
        var kind = (CompositeLayer.Kind)layer.Get("kind").AsInt32();
        if (expected == Source.Matte) return kind == CompositeLayer.Kind.Mask;
        if (expected == Source.Footage) return kind == CompositeLayer.Kind.Video;
        if (expected == Source.CalibratedFootage)
            return evaluator != null && evaluator.CgiShotCalibration(layer) != null;
        if (expected is Source.TrackedFootage or Source.MetricPlaneFootage)
        {
            if (kind != CompositeLayer.Kind.Video) return false;
            using var options = layer.Get("settings").AsGodotDictionary();
            if (expected == Source.MetricPlaneFootage)
                return evaluator?.ResolveTracking(options) is { metric_scale_known: true } tracking &&
                    tracking.camera_samples.Count > 0 && CompositingEvaluator.ValidReferencePlane(tracking);
            return options.GetValueOrDefault("tracking_path", "").AsString().Length > 0 ||
                options.GetValueOrDefault("tracking_document", default(Variant)).VariantType == Variant.Type.Object;
        }
        if (expected == Source.Scene)
        {
            if (kind != CompositeLayer.Kind.Cgi || layer.Get("source_path").AsString().Length == 0) return false;
            using var settings = layer.Get("settings").AsGodotDictionary();
            return settings.TryGetValue("live_scene", out var live) && live.AsBool();
        }
        return kind is CompositeLayer.Kind.Image or CompositeLayer.Kind.Solid or CompositeLayer.Kind.Video or
            CompositeLayer.Kind.Cgi or CompositeLayer.Kind.Vfx or CompositeLayer.Kind.Shape or CompositeLayer.Kind.Text or
            CompositeLayer.Kind.LinkedComposition;
    }

    internal static CompositeGraph Build(Preset preset, string[] layers, Settings? measuredDepth = null)
    {
        var graph = new CompositeGraph { name = preset.Name };
        CompositeGraphNode Node(string kind, Settings? settings = null)
        {
            var node = new CompositeGraphNode { kind = kind };
            if (settings != null) node.settings = settings;
            graph.nodes.Add(node);
            return node;
        }
        CompositeGraphNode Layer(int index, string kind = "Layer Source") =>
            Node(kind, new Settings { ["layer_id"] = layers[index] });
        void Wire(CompositeGraphNode from, CompositeGraphNode to, string port = "image", string source = "image") =>
            graph.connections.Add(new CompositeGraphConnection { from_node = from.id, from_port = source, to_node = to.id, to_port = port });
        CompositeGraphNode Apply(CompositeGraphNode image, string kind, Settings? settings = null)
        {
            var filter = Node(kind, settings);
            Wire(image, filter);
            return filter;
        }
        CompositeGraphNode Over(CompositeGraphNode foreground, CompositeGraphNode background, string port = "image")
        {
            var merge = Node("Over");
            Wire(foreground, merge, "foreground", port);
            Wire(background, merge, "background");
            return merge;
        }
        CompositeGraphNode result;
        string outputPort = "image";
        switch (preset.Kind)
        {
            case Kind.GreenScreen:
                result = Over(Apply(Layer(0), "Chroma Key"), Layer(1), "output");
                break;
            case Kind.StabilizedKey:
                var footage = Layer(0);
                var keyed = Apply(footage, "Chroma Key");
                var smooth = Node("Temporal Matte", new Settings { ["layer_id"] = layers[0] });
                Wire(keyed, smooth, "mask", "mask");
                Wire(footage, smooth, "guide");
                var maskedKey = Node("Mask", new Settings { ["replace_alpha"] = true });
                Wire(keyed, maskedKey, source: "output");
                Wire(smooth, maskedKey, "mask", "mask");
                result = Over(maskedKey, Layer(1));
                break;
            case Kind.Roto:
                var mask = Apply(Layer(0), "Mask");
                Wire(Layer(2, "Roto Matte"), mask, "mask", "mask");
                result = Over(mask, Layer(1));
                break;
            case Kind.Shadow:
            case Kind.Reflection:
                bool shadow = preset.Kind == Kind.Shadow;
                result = Node(shadow ? CompositeSurfaceNodes.Shadow : CompositeSurfaceNodes.Reflection,
                    new Settings { ["fit_pass"] = true, ["blend_over"] = !shadow });
                Wire(Layer(1), result);
                Wire(Layer(0, shadow ? "Scene Shadows" : "Scene Reflections"), result, shadow ? "shadow" : "reflection");
                break;
            case Kind.Occlusion:
                var occlude = Apply(Layer(0), "Depth Compare");
                Wire(Layer(2, "Scene Depth"), occlude, "depth", "depth");
                result = Over(occlude, Layer(1));
                break;
            case Kind.ReferencePlaneOcclusion:
                var planePlate = Layer(1);
                var planeDepth = Node("Reference Plane Depth", new Settings { ["layer_id"] = layers[1], ["rectified"] = true });
                var planeOcclude = Apply(Layer(0), "Depth Compare");
                Wire(planeDepth, planeOcclude, "depth", "depth");
                Wire(Layer(0, "Scene Depth"), planeOcclude, "foreground_depth", "depth");
                var planeMatched = Apply(planeOcclude, "Lens Correction",
                    new Settings { ["layer_id"] = layers[1], ["add_distortion"] = true });
                Wire(planePlate, planeMatched, "plate");
                result = Over(planeMatched, planePlate);
                break;
            case Kind.EmissionSpill:
                var litPlate = Apply(Layer(1), CompositeSurfaceNodes.Spill,
                    new Settings { ["strength"] = .35, ["radius"] = 8, ["fit_pass"] = true });
                Wire(Layer(0, "Scene Emission"), litPlate, "emission");
                result = Over(Layer(0), litPlate);
                break;
            case Kind.CalibratedShot:
            case Kind.CalibratedShotMatte:
            case Kind.CalibratedMeasuredShot:
            case Kind.CalibratedMeasuredShotMatte:
            {
                // The tagged plate source preserves original lens distortion
                // and source timing, fitting only to the common canvas raster.
                // Compare depth before distorting the CGI, then restore the
                // moving real foreground over every virtual contribution.
                var shotSource = Layer(1);
                shotSource.settings[CompositeCgiShot.Plate] = layers[1];
                CompositeGraphNode Scene(string kind = "Layer Source")
                {
                    var pass = Layer(0, kind);
                    pass.settings[CompositeCgiShot.Plate] = layers[1];
                    pass.settings[CompositeCgiShot.Scene] = layers[0];
                    return pass;
                }
                // One set of typed, keyframable controls drives all virtual
                // contributions. Source exposure is measured in filmed seconds;
                // retiming converts it to composition seconds at evaluation.
                var exposure = Node(CompositeValueNodes.Scalar, new Settings
                    { [CompositeCgiShot.ShutterControl] = "exposure", ["value"] = 0.0 });
                var shutterCenter = Node(CompositeValueNodes.Scalar, new Settings
                    { [CompositeCgiShot.ShutterControl] = "center", ["value"] = 0.0 });
                var shutterSamples = Node(CompositeValueNodes.Integer, new Settings
                    { [CompositeCgiShot.ShutterControl] = "samples", ["value"] = 3 });
                CompositeGraphNode Shutter(CompositeGraphNode image)
                {
                    var blur = Apply(image, "Motion Blur", new Settings
                    {
                        ["layer_id"] = layers[1], ["blur_mode"] = 2,
                        [CompositeCgiShot.SourceShutter] = true,
                        ["exposure_mode"] = 1, ["exposure_seconds"] = 0.0, ["samples"] = 3
                    });
                    Wire(exposure, blur, "exposure_seconds", "value");
                    Wire(shutterCenter, blur, "shutter_center", "value");
                    Wire(shutterSamples, blur, "samples", "value");
                    return blur;
                }
                CompositeGraphNode Distort(CompositeGraphNode image)
                {
                    var lens = Apply(image, "Lens Correction", new Settings
                    {
                        ["layer_id"] = layers[1], ["add_distortion"] = true
                    });
                    Wire(shotSource, lens, "plate");
                    return lens;
                }
                var sceneDepth = Scene("Scene Depth");
                var proxyDepth = Scene("Occlusion Proxy Depth");
                CompositeGraphNode occluder = proxyDepth;
                if (UsesMeasuredDepth(preset.Kind))
                {
                    // A measured raster is in the original camera's pixel
                    // coordinates. Rectify only its depth output; the actual
                    // photographed plate remains untouched.
                    var depthSettings = new Settings { ["layer_id"] = layers[1] };
                    if (measuredDepth != null) depthSettings[CompositeDepthSequence.Property] = measuredDepth;
                    var measured = Node("Depth Map", depthSettings);
                    var rectify = Apply(shotSource, "Lens Correction", new Settings
                        { ["layer_id"] = layers[1], ["add_distortion"] = false });
                    Wire(measured, rectify, "depth", "depth");
                    var combined = Node(CompositeDepthNodes.Merge);
                    Wire(proxyDepth, combined, "depth", "depth");
                    Wire(rectify, combined, "foreground_depth", "depth");
                    occluder = combined;
                }
                CompositeGraphNode VisibleCgi(CompositeGraphNode image)
                {
                    var visible = Apply(image, "Depth Compare");
                    Wire(sceneDepth, visible, "foreground_depth", "depth");
                    Wire(occluder, visible, "depth", "depth");
                    return visible;
                }
                var focus = Apply(VisibleCgi(Scene()), "Depth of Field", new Settings { ["radius"] = 0 });
                Wire(sceneDepth, focus, "depth", "depth");
                var beauty = Distort(Shutter(focus));
                var shaded = Apply(shotSource, CompositeSurfaceNodes.Shadow, new Settings { ["fit_pass"] = true });
                var shadowPass = Scene("Scene Shadows");
                var reflectionPass = Scene("Scene Reflections");
                if (UsesMeasuredDepth(preset.Kind))
                {
                    Wire(occluder, shadowPass, "occluder_depth", "depth");
                    Wire(occluder, reflectionPass, "occluder_depth", "depth");
                }
                Wire(Distort(Shutter(shadowPass)), shaded, "shadow");
                var reflected = Apply(shaded, CompositeSurfaceNodes.Reflection, new Settings { ["fit_pass"] = true });
                Wire(Distort(Shutter(reflectionPass)), reflected, "reflection");
                var lit = Apply(reflected, CompositeSurfaceNodes.Spill, new Settings
                    { ["fit_pass"] = true, ["strength"] = 0.0, ["radius"] = 12 });
                // Screen-space spill is a glow from the visible emissive
                // contribution, not a reconstruction of indirect real lighting.
                Wire(Distort(Shutter(VisibleCgi(Scene("Scene Emission")))), lit, "emission");
                result = Over(beauty, lit);
                if (UsesForeground(preset.Kind))
                {
                    var foreground = Apply(shotSource, "Mask", new Settings { ["fit_mask"] = true });
                    var matte = Layer(2, "Roto Matte");
                    matte.settings[CompositeCgiShot.Plate] = layers[1];
                    Wire(matte, foreground, "mask", "mask");
                    result = Over(foreground, result);
                }
                break;
            }
            case Kind.SceneIntegration:
                var shotPlate = Layer(1);
                var shadedPlate = Apply(shotPlate, CompositeSurfaceNodes.Shadow, new Settings { ["fit_pass"] = true });
                Wire(Layer(0, "Scene Shadows"), shadedPlate, "shadow");
                var reflectedPlate = Apply(shadedPlate, CompositeSurfaceNodes.Reflection, new Settings { ["fit_pass"] = true });
                Wire(Layer(0, "Scene Reflections"), reflectedPlate, "reflection");
                var shotCgi = Apply(Layer(0), "Depth Compare");
                Wire(Layer(0, "Scene Depth"), shotCgi, "foreground_depth", "depth");
                Wire(Layer(0, "Occlusion Proxy Depth"), shotCgi, "depth", "depth");
                result = Over(shotCgi, reflectedPlate);
                break;
            case Kind.ProxyOcclusion:
            case Kind.ProxyAndMatteOcclusion:
            case Kind.LensMatchedProxyOcclusion:
                var proxyOcclude = Apply(Layer(0), "Depth Compare");
                Wire(Layer(0, "Occlusion Proxy Depth"), proxyOcclude, "depth", "depth");
                Wire(Layer(0, "Scene Depth"), proxyOcclude, "foreground_depth", "depth");
                if (preset.Kind == Kind.ProxyAndMatteOcclusion)
                    Wire(Layer(2, "Roto Matte"), proxyOcclude, "occlusion_mask", "mask");
                var proxyPlate = Layer(1);
                if (preset.Kind == Kind.LensMatchedProxyOcclusion)
                {
                    var matched = Apply(proxyOcclude, "Lens Correction",
                        new Settings { ["layer_id"] = layers[1], ["add_distortion"] = true });
                    Wire(proxyPlate, matched, "plate");
                    result = Over(matched, proxyPlate);
                }
                else result = Over(proxyOcclude, proxyPlate);
                break;
            case Kind.Glow:
                result = Apply(Layer(0), "Glow");
                break;
            case Kind.LightWrap:
                var plate = Layer(1);
                var wrap = Node("Light Wrap");
                Wire(Layer(0), wrap, "foreground");
                Wire(plate, wrap, "background");
                result = Over(wrap, plate);
                break;
            case Kind.ColorMatch:
                result = Apply(Layer(0), "Color Match");
                Wire(Layer(1), result, "reference");
                break;
            case Kind.Grain:
                result = Apply(Layer(0), "Grain");
                break;
            case Kind.FilmMatch:
                var filmGrade = Apply(Layer(0), "Color Grade");
                var diffusion = Node("Blur", new Settings { ["radius"] = 1 });
                Wire(filmGrade, diffusion, source: "output");
                result = Apply(diffusion, "Grain", new Settings { ["strength"] = .045, ["chroma"] = .15 });
                break;
            case Kind.Defocus:
                result = Apply(Layer(0), "Depth of Field");
                Wire(Layer(1, "Scene Depth"), result, "depth", "depth");
                break;
            case Kind.MotionBlur:
                result = Apply(Layer(0), "Motion Blur", new Settings { ["preserve_source_motion"] = true });
                break;
            case Kind.Grade:
                result = Apply(Layer(0), "Color Grade", new Settings { ["contrast"] = 1.2, ["saturation"] = .74, ["exposure"] = .15 });
                outputPort = "output";
                break;
            case Kind.TrackedInsert:
                var trackedInsert = Apply(Layer(0), CompositeWarpNodes.Tracked, new Settings { ["layer_id"] = layers[1] });
                result = Over(trackedInsert, Layer(1));
                break;
            case Kind.LensMatchedCgi:
                var calibratedPlate = Layer(1);
                var distortedCgi = Apply(Layer(0), "Lens Correction", new Settings { ["layer_id"] = layers[1], ["add_distortion"] = true });
                Wire(calibratedPlate, distortedCgi, "plate");
                result = Over(distortedCgi, calibratedPlate);
                break;
            case Kind.StabilizeFootage:
                result = Apply(Layer(0), CompositeWarpNodes.Tracked,
                    new Settings { ["layer_id"] = layers[0], ["stabilize"] = true, ["auto_crop"] = true });
                break;
            case Kind.FootageRepair:
                var deblocked = Apply(Layer(0), "Deblock", new Settings { ["strength"] = .45, ["dering"] = .2 });
                var corrected = Apply(deblocked, "Deflicker", new Settings { ["strength"] = .5 });
                result = Apply(corrected, "Sharpen", new Settings { ["strength"] = .2, ["halo"] = .9 });
                break;
            default:
                result = Over(Layer(0), Layer(1));
                break;
        }
        var output = Node("Output");
        if (IsCalibrated(preset.Kind))
            output.settings[CompositeCgiShot.Plate] = layers[1];
        Wire(result, output, source: outputPort);
        graph.output_node = output.id;
        using var edits = new CompositeWorkspaceGraphEdits();
        using var arrangement = edits.Arrange(graph);
        return graph;
    }
}
