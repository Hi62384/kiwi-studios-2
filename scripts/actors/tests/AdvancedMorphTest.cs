using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class AdvancedMorphTest : Node
{
    private readonly KiwiTransformationSession _session = new();
    private readonly KiwiTransformationRenderer _renderer = new();
    private int _checks;
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool condition, string label)
    {
        _checks++;
        if (!condition) _failures++;
        GD.Print(condition ? "PASS " : "FAIL ", label);
    }

    private static Image Drawing(string type)
    {
        var image = Image.CreateEmpty(128, 128, false, Image.Format.Rgba8);
        Vector2[] irregular =
        {
            new(0.08f, 0.45f), new(0.2f, 0.15f), new(0.53f, 0.26f), new(0.94f, 0.09f),
            new(0.8f, 0.5f), new(0.94f, 0.85f), new(0.4f, 0.72f), new(0.16f, 0.85f)
        };
        var first = type == "a";
        var detailed = type is "a" or "b";
        Vector2 center = detailed ? new(first ? 0.35f : 0.65f, 0.5f) : new Vector2(0.5f, 0.5f);
        var feature = first ? new Vector2(0.31f, 0.45f) : new Vector2(0.60f, 0.35f);
        var radius = detailed ? new Vector2(0.25f, first ? 0.31f : 0.4f) : Vector2.One * 0.36f;
        var baseColor = new Color("e26367");
        var edge = new Color("172334");
        var blue = new Color("3297ef");
        for (int y = 0; y < 128; y++)
        for (int x = 0; x < 128; x++)
        {
            var uv = new Vector2(x + 0.5f, y + 0.5f) / 128;
            float distance = type == "split"
                ? Math.Min(uv.DistanceTo(new Vector2(0.25f, 0.5f)), uv.DistanceTo(new Vector2(0.75f, 0.5f))) / 0.19f
                : ((uv - center) / radius).Length();
            var color = distance < 1 ? (distance > 0.9 ? edge : baseColor) : Colors.Transparent;
            if (detailed && distance < 1)
            {
                if (uv.DistanceTo(feature) < 0.06) color = blue;
                if (uv.DistanceTo(feature - new Vector2(0.015f, 0.02f)) < 0.017) color = Colors.White;
            }
            if (type == "hole" && uv.DistanceTo(center) < 0.17) color = Colors.Transparent;
            if (type == "irregular") color = Geometry2D.IsPointInPolygon(uv, irregular) ? baseColor : Colors.Transparent;
            image.SetPixel(x, y, color);
        }
        return image;
    }

    private KiwiTransformationComponent Pair(Image a, Image b)
    {
        _renderer.clear_views();
        var document = KiwiTransformationImage2D.blank(new Vector2I(128, 128));
        document.duration = 1;
        var item = document.components[0];
        var source = item.states[0];
        source.artwork!.texture = ImageTexture.CreateFromImage(a);
        var target = source.copy_state(true);
        target.title = "Target";
        target.artwork!.texture = ImageTexture.CreateFromImage(b);
        item.states.Add(target);
        KiwiTransformationExamples.key(item, 0, source, "Auto Morph");
        KiwiTransformationExamples.key(item, 1, target, "Auto Morph");
        _session.document = document;
        return item;
    }

    private Settings View(KiwiTransformationComponent item) => _renderer.views[item.id].AsGodotDictionary();
    private Settings Prepared(KiwiTransformationComponent item) => View(item)["prepared"].AsGodotDictionary();
    private async Task Frames(int count = 4)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task Prepare(double time = 0.5)
    {
        _renderer.sync(_session, time);
        bool Pending() => _renderer.cache.worker != null || _renderer.cache.requests.Count > 0;
        ulong deadline = Time.GetTicksMsec() + 20000;
        while (Pending() && Time.GetTicksMsec() < deadline) await Frames(1);
        if (Pending()) throw new TimeoutException("Morph analysis did not finish.");
        _renderer.sync(_session, time);
    }

    private async Task<Image> Capture(double time)
    {
        _renderer.sync(_session, time);
        await Frames();
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        return _renderer.texture().GetImage();
    }

    private static Vector2 Centroid(Image image)
    {
        var total = Vector2.Zero;
        int count = 0;
        for (int y = 0; y < image.GetHeight(); y++)
        for (int x = 0; x < image.GetWidth(); x++)
        {
            var color = image.GetPixel(x, y);
            if (color.A <= 0.8 || color.B <= 0.45 || color.B <= color.R * 1.5 || color.B <= color.G * 1.15) continue;
            total += new Vector2(x + 0.5f, y + 0.5f);
            count++;
        }
        return total / Math.Max(count, 1);
    }

    private static int WhitePixels(Image image)
    {
        int count = 0;
        for (int y = 0; y < image.GetHeight(); y++)
        for (int x = 0; x < image.GetWidth(); x++)
        {
            var color = image.GetPixel(x, y);
            if (color.A > 0.9 && Math.Min(color.R, Math.Min(color.G, color.B)) > 0.8) count++;
        }
        return count;
    }

    private static bool EqualPixels(Image a, Image b) => a.GetData().SequenceEqual(b.GetData());

    private void ContourResampling()
    {
        Vector2[] repeated = { Vector2.Zero, Vector2.Right, Vector2.Right, Vector2.One, Vector2.Up };
        var samples = KiwiMorphAnalysis.resample(repeated, 24);
        bool evenlyUsable = samples.Length == 24 && samples.All(point => point.IsFinite()) &&
            samples.Zip(samples.Skip(1), (a, b) => a.DistanceSquaredTo(b)).All(distance => distance > 1e-10f);
        Check(evenlyUsable, "Closed-contour resampling skips repeated vertices and returns finite distinct samples");
        var degenerate = KiwiMorphAnalysis.resample(new[] { Vector2.Zero, Vector2.Zero, Vector2.Zero }, 12);
        var nonFinite = KiwiMorphAnalysis.resample(new[] { Vector2.Zero, new Vector2(float.NaN, 0), Vector2.One }, 12);
        Check(degenerate.Length == 0 && nonFinite.Length == 0,
            "Collapsed or non-finite contours are rejected before morph correspondence");
    }

    private void OppositeContourWinding()
    {
        Vector2[] contour =
        {
            new(0, 0), new(2.3f, .1f), new(2.6f, 1.1f), new(1.4f, 2), new(.2f, 1.3f)
        };
        // Same polygon with reversed winding and a different start vertex.
        Vector2[] reversed = { contour[2], contour[1], contour[0], contour[4], contour[3] };
        var bounds = new Rect2(0, 0, 2.6f, 2);
        var first = new Settings { ["contour"] = contour, ["bounds"] = bounds };
        var last = new Settings { ["contour"] = reversed, ["bounds"] = bounds };
        var matched = KiwiMorphAnalysis.match(first, last, 32, "Bounds");
        var a = matched["a"].AsVector2Array();
        var b = matched["b"].AsVector2Array();
        float maximumError = a.Length == b.Length && a.Length == 32
            ? a.Zip(b, (left, right) => left.DistanceTo(right)).DefaultIfEmpty(float.PositiveInfinity).Max()
            : float.PositiveInfinity;
        Check(matched["reversed"].AsBool() && maximumError < .0001f,
            "Morph contour correspondence aligns opposite winding and shifted start vertices");

        Vector2[] transformed = contour.Select(point =>
            new Vector2(-point.Y * 1.7f + 3, point.X * 1.7f - 2)).ToArray();
        // A rigid rotation, translation, and scale should not change which
        // contour samples correspond to each other.
        var posed = new Settings { ["contour"] = transformed, ["bounds"] = new Rect2(-4, -4, 10, 10) };
        var similarity = KiwiMorphAnalysis.match(first, posed, 48, "Canvas");
        var sourceSamples = similarity["a"].AsVector2Array();
        var posedSamples = similarity["b"].AsVector2Array();
        float similarityError = sourceSamples.Length == posedSamples.Length && sourceSamples.Length == 48
            ? sourceSamples.Zip(posedSamples, (left, right) =>
                left.DistanceTo(new Vector2((right.Y + 2) / 1.7f, -(right.X - 3) / 1.7f)))
                .DefaultIfEmpty(float.PositiveInfinity).Max()
            : float.PositiveInfinity;
        Check(similarityError < .001f,
            "Morph contour matching preserves point correspondence across translated, rotated, and scaled states");

        var tiny = new[] { new Vector2(.8f, .8f), new Vector2(.80001f, .8f),
            new Vector2(.80001f, .80002f), new Vector2(.8f, .80002f) };
        var tinyReversed = tiny.Reverse().ToArray();
        using var analysis = new MorphAnalysisOperations();
        double area = analysis.signed_area(tiny), reverseArea = analysis.signed_area(tinyReversed);
        var tinyBounds = new Rect2(tiny[0], tiny[2] - tiny[0]);
        using var tinyFirst = new Settings { ["contour"] = tiny, ["bounds"] = tinyBounds };
        using var tinyLast = new Settings { ["contour"] = tinyReversed, ["bounds"] = tinyBounds };
        using var tinyMatch = analysis.match(tinyFirst, tinyLast, 16, "Bounds");
        Check(area > 0 && reverseArea < 0 && Math.Abs(area + reverseArea) < 1e-15 &&
            tinyMatch["reversed"].AsBool() && tinyMatch["cost"].AsDouble() < 1e-6,
            "Tiny contours near the canvas edge retain their winding and match without twisting");
    }

    private void GlobalLandmarkAssignment()
    {
        static Settings Feature(Vector2 point,float red) => new()
        {
            ["point"]=point,["color"]=new Vector3(red,0,0),["mass"]=.5
        };
        var sourcePalette=new Godot.Collections.Array<Settings>
        { Feature(new Vector2(.45f,.45f),.05f),Feature(new Vector2(.55f,.55f),0) };
        var targetPalette=new Godot.Collections.Array<Settings>
        { Feature(new Vector2(.45f,.45f),.025f),Feature(new Vector2(.55f,.55f),.11f) };
        var bounds=new Rect2(Vector2.Zero,Vector2.One);
        var first=new Settings { ["palette"]=sourcePalette,["bounds"]=bounds };
        var last=new Settings { ["palette"]=targetPalette,["bounds"]=bounds };
        var pairs=KiwiMorphAnalysis.landmarks(first,last);
        bool globallyMatched=pairs.Count==2&&
            pairs[0]["a"].AsVector2().IsEqualApprox(new Vector2(.45f,.45f))&&
            pairs[0]["b"].AsVector2().IsEqualApprox(new Vector2(.55f,.55f))&&
            pairs[1]["a"].AsVector2().IsEqualApprox(new Vector2(.55f,.55f))&&
            pairs[1]["b"].AsVector2().IsEqualApprox(new Vector2(.45f,.45f));
        Check(globallyMatched,"Morph landmarks choose the minimum-total-cost one-to-one feature pairing");

        var detailedSource=new Godot.Collections.Array<Settings>();
        var detailedTarget=new Godot.Collections.Array<Settings>();
        for(int index=0;index<96;index++)
        {
            Vector2 point=new(.04f+(index%12)*.083f,.08f+(index/12)*.12f);
            detailedSource.Add(Feature(point,.4f));
            detailedTarget.Add(Feature(point,.4f));
        }
        var detailed=KiwiMorphAnalysis.landmarks(
            new Settings { ["palette"]=detailedSource,["bounds"]=bounds },
            new Settings { ["palette"]=detailedTarget,["bounds"]=bounds });
        Check(detailed.Count==96&&detailed.All(pair=>pair["a"].AsVector2().IsEqualApprox(pair["b"].AsVector2())),
            "Morph landmark matching retains and pairs detailed palettes beyond the previous 64-feature cap");

        using var tinyDetails=Image.CreateEmpty(16,16,false,Image.Format.Rgba8);
        for(int y=2;y<10;y++)for(int x=2;x<10;x++)tinyDetails.SetPixel(x,y,Colors.White);
        tinyDetails.SetPixel(14,14,new Color(0,0,1,.15f));
        var tinyAnalysis=KiwiMorphAnalysis.analyze(tinyDetails);
        Check(tinyAnalysis["palette"].AsGodotArray().Count==2,
            "Morph analysis preserves a visible low-alpha isolated detail alongside the main region");
        using (var translucent=Image.CreateEmpty(16,16,false,Image.Format.Rgba8))
        {
            for(int y=2;y<12;y++)for(int x=2;x<12;x++)translucent.SetPixel(x,y,new Color(1,0,0,.05f));
            translucent.SetPixel(14,14,Colors.White);
            var palette=KiwiMorphAnalysis.analyze(translucent)["palette"].AsGodotArray();
            double totalMass=0;foreach(var item in palette)totalMass+=item.AsGodotDictionary()["mass"].AsDouble();
            Check(palette.Count==2&&totalMass<=1.001&&totalMass>.999,
                "Transparent features use total visible alpha when normalizing morph landmarks");
            var translucentAnalysis=KiwiMorphAnalysis.analyze(translucent);
            Check(translucentAnalysis["regions"].AsInt32()==2 &&
                  translucentAnalysis["mask"].AsByteArray()[2*16+2]!=0,
                "Morph topology keeps translucent regions alongside opaque artwork");
            using var translucentField=KiwiMorphDistanceField.build(translucent,translucentAnalysis,new Godot.Collections.Array());
            Check(translucentField.GetPixel(6,6).R>0,
                "The morph distance field keeps translucent regions visible");
        }
        using (var faint=Image.CreateEmpty(16,16,false,Image.Format.Rgba8))
        {
            for(int y=4;y<12;y++)for(int x=4;x<12;x++)faint.SetPixel(x,y,new Color(1,1,1,1f/255f));
            faint.SetPixel(8,8,new Color(1,1,1,2f/255f));
            var faintAnalysis=KiwiMorphAnalysis.analyze(faint);
            var contour=faintAnalysis["contour"].AsVector2Array();
            Check(faintAnalysis["valid"].AsBool()&&contour.Length>=3&&
                  contour.Max(point=>point.X)-contour.Min(point=>point.X)>.3f,
                "Faint threshold pixels agree between the morph mask and its contour");
        }
        using (var analysisCache=new TransformationMorphCacheOperations())
        using (var original=Image.CreateEmpty(16,16,false,Image.Format.Rgb8))
        {
            original.Fill(Colors.Red);
            using var sameSize=analysisCache.analysis_image(original,32,out _);
            using var reduced=analysisCache.analysis_image(original,8,out _);
            Check(original.GetFormat()==Image.Format.Rgb8&&original.GetPixel(0,0).R>.99f&&
                  sameSize?.GetFormat()==Image.Format.Rgba8&&reduced?.GetFormat()==Image.Format.Rgba8&&
                  reduced.GetSize()==new Vector2I(8,8),
                "Morph analysis normalizes full-size and reduced images without modifying the source");
        }
        using var detailedPalette=new Godot.Collections.Array();
        foreach(var feature in detailedSource)detailedPalette.Add(feature);
        using var detailedField=KiwiMorphDistanceField.build(tinyDetails,tinyAnalysis,detailedPalette);
        Check(detailedField.GetWidth()==16&&detailedField.GetHeight()==16,
            "Distance-field generation accepts the expanded feature palette limit");

        using var colorSample=Image.CreateEmpty(1,1,false,Image.Format.Rgba8);
        colorSample.SetPixel(0,0,new Color(.5f,.25f,.75f,1));
        Color sampledColor=colorSample.GetPixel(0,0);
        Vector3 sampledRgb=new(sampledColor.R,sampledColor.G,sampledColor.B);
        using var closePalette=new Godot.Collections.Array
        { new Settings() { ["color"]=sampledRgb+Vector3.Right*.15f } };
        using var noveltyField=KiwiMorphDistanceField.build(colorSample,new Settings { ["mask"]=new byte[] { 1 } },closePalette);
        float exactNovelty=Mathf.SmoothStep(.015f,.08f,sampledRgb.DistanceSquaredTo(sampledRgb+Vector3.Right*.15f));
        Check(Math.Abs(noveltyField.GetPixel(0,0).A-exactNovelty)<.005f,
            "Distance-field novelty preserves exact color-distance classification");
        using var wide=Image.CreateEmpty(7,3,false,Image.Format.Rgb8);
        wide.Fill(new Color(.1f,.1f,.1f));wide.SetPixel(5,1,Colors.Red);
        var wideMask=new byte[21];wideMask[12]=255;
        using var greenPalette=new Godot.Collections.Array { new Settings() { ["color"]=new Vector3(0,1,0) } };
        using var wideField=KiwiMorphDistanceField.build(wide,new Settings { ["mask"]=wideMask },greenPalette);
        var inside=wideField.GetPixel(5,1);var outside=wideField.GetPixel(0,0);
        Check(inside.A>.9f&&inside.R>0&&outside.R<0&&
            Math.Abs(outside.G-5.5f/7)<.002f&&Math.Abs(outside.B-.5f)<.002f,
            "Non-square RGB artwork produces correct novelty and nearest-ink coordinates");
    }

    private async Task MorphGeometry()
    {
        using var a = Drawing("a");
        using var b = Drawing("b");
        var original = a.GetData();
        var item = Pair(a, b);
        await Prepare();
        var prepared = Prepared(item);
        var uvA = prepared["uv_a"].AsVector2Array();
        var uvB = prepared["uv_b"].AsVector2Array();
        Check(prepared["valid"].AsBool() && !prepared["topology"].AsBool() && !uvA.SequenceEqual(uvB), "Multicolor drawings use a paired deformation mesh");
        Check(prepared["landmarks"].AsGodotArray().Count > 0, "Automatic matching finds distinctive internal color landmarks");
        Check(KiwiMorphDeformation.validate(uvA, uvB, prepared["indices"].AsInt32Array())["valid"].AsBool(), "All deformation triangles stay positive during the full transition");
        using var middle = await Capture(0.5);
        var expected = Centroid(a).Lerp(Centroid(b), 0.5f);
        Check(Centroid(middle).DistanceTo(expected) < 7 && middle.GetPixelv((Vector2I)expected).A > 0.9,
            "The interior marking travels along the transition and stays opaque");
        item.keys[0].mode = "Crossfade";
        using var dissolve = await Capture(0.5);
        Check(!EqualPixels(dissolve, middle), "Morph pixels differ from direct crossfade");
        Check(a.GetData().SequenceEqual(original), "Preparation leaves the source raster intact");
        item.keys[0].mode = "Auto Morph";
        using var repeat = await Capture(0.5);
        Check(EqualPixels(repeat, middle), "Repeated scrubbing returns identical pixels");
        using var first = await Capture(0);
        using var final = await Capture(1);
        Check(Centroid(first).DistanceTo(Centroid(a)) < 1 && Centroid(final).DistanceTo(Centroid(b)) < 1, "Both endpoints retain original landmarks");
        var count = _renderer.cache.field_analysis_count;
        item.keys[0].points_a = new[] { new Vector2(0.31f, 0.45f) };
        item.keys[0].points_b = new[] { new Vector2(0.61f, 0.35f) };
        await Prepare();
        Check(_renderer.cache.field_analysis_count == count, "Guidance edits reuse cached distance fields");

        item = Pair(a, b);
        _session.document.canvas_size = new Vector2I(256, 256);
        var firstPose = item.states[0];
        var secondPose = item.states[1];
        firstPose.artwork!.position = new Vector2(5, 8);
        firstPose.artwork.dimensions = new Vector2(100, 90);
        firstPose.artwork.rotation = -0.2;
        firstPose.pivot = new Vector2(0.2f, 0.8f);
        secondPose.artwork!.position = new Vector2(60, 50);
        secondPose.artwork.dimensions = new Vector2(140, 70);
        secondPose.artwork.rotation = 0.7;
        secondPose.pivot = new Vector2(0.65f, 0.25f);
        await Prepare();
        using var transformed = await Capture(0.5);
        var settings = KiwiTransformationRenderer.transform_at(firstPose, secondPose, 0.5);
        var dimensions = settings["dimensions"].AsVector2();
        var pivot = firstPose.pivot.Lerp(secondPose.pivot, 0.5f);
        var nodeTransform = View(item)["node"].As<Node2D>().Transform;
        Check((nodeTransform * (dimensions * pivot)).IsEqualApprox(firstPose.anchor().Lerp(secondPose.anchor(), 0.5f)), "Position, rotation, scale and drawing share the exact interpolated pivot");
        var target = settings["transform"].AsTransform2D() * (dimensions * new Vector2(0.455f, 0.4f));
        Check(Centroid(transformed).DistanceTo(target) < 8, "Morph landmarks follow the combined world transform");
        var invalid = KiwiTransformationMorph.prepare(a, b,
            new[] { new Vector2(0.3f, 0.3f), new Vector2(0.3f, 0.3f) },
            new[] { new Vector2(0.4f, 0.4f), new Vector2(0.6f, 0.6f) });
        Check(!invalid["valid"].AsBool() && invalid["reason"].AsString().Contains("Conflicting"), "Contradictory manual pairs are diagnosed");
    }

    private void RegionAnalysis()
    {
        using var source=Image.CreateEmpty(11,11,false,Image.Format.Rgba8);
        source.SetPixel(2,3,Colors.Red);source.SetPixel(8,3,Colors.Blue);
        using var operations=new TransformationMorphOperations();
        using var reduced=operations.bounded(source,4);
        using var data=KiwiMorphAnalysis.analyze(reduced);
        Check(data["regions"].AsInt32()==2,"Nonoverlapping analysis footprints do not join separate thin details");
        using var first=Image.CreateEmpty(128,128,false,Image.Format.Rgba8);
        using var last=Image.CreateEmpty(128,128,false,Image.Format.Rgba8);
        first.FillRect(new Rect2I(16,20,12,14),Colors.Red);
        first.FillRect(new Rect2I(70,55,14,18),Colors.Blue);
        first.FillRect(new Rect2I(100,96,8,8),Colors.Green);
        last.FillRect(new Rect2I(16,20,12,14),Colors.Red);
        last.FillRect(new Rect2I(70,68,14,18),Colors.Blue);
        last.FillRect(new Rect2I(100,96,8,8),Colors.Green);
        using var prepared=KiwiTransformationMorph.prepare(first,last);
        Check(prepared["topology"].AsBool()&&prepared["regions_a"].AsInt32()==3&&
            prepared["regions_b"].AsInt32()==3&&prepared.GetValueOrDefault("region_guides",0).AsInt32()>=3,
            "Independent islands receive bounded geometric correspondence anchors");
        using var validation=KiwiMorphDeformation.validate(prepared["uv_a"].AsVector2Array(),
            prepared["uv_b"].AsVector2Array(),prepared["indices"].AsInt32Array());
        Check(validation["valid"].AsBool(),"Island correspondence remains nonfolding throughout the transition");
        last.FillRect(new Rect2I(113,12,5,5),Colors.Yellow);
        using var changed=KiwiTransformationMorph.prepare(first,last);
        Check(changed["regions_b"].AsInt32()==4&&changed.GetValueOrDefault("region_guides",0).AsInt32()>=3,
            "New islands do not prevent persistent region correspondence");
        using var holeA=Image.CreateEmpty(128,128,false,Image.Format.Rgba8);
        using var holeB=Image.CreateEmpty(128,128,false,Image.Format.Rgba8);
        holeA.FillRect(new Rect2I(12,12,104,104),Colors.White);
        holeB.FillRect(new Rect2I(12,12,104,104),Colors.White);
        holeA.FillRect(new Rect2I(41,52,24,24),Colors.Transparent);
        holeB.FillRect(new Rect2I(55,52,24,24),Colors.Transparent);
        using var holeAnalysis=KiwiMorphAnalysis.analyze(holeA);
        using var holes=holeAnalysis["hole_data"].AsGodotArray();
        Check(holes.Count==1&&holes[0].AsGodotDictionary()["bounds"].AsRect2().Size.IsEqualApprox(new Vector2(24f/128,24f/128)),
            "Interior holes have bounded independent geometric descriptors");
        using var holeMorph=KiwiTransformationMorph.prepare(holeA,holeB);
        Check(holeMorph["topology"].AsBool()&&holeMorph.GetValueOrDefault("region_guides",0).AsInt32()>0,
            "Moving enclosed holes receive geometry guides rather than only silhouette blending");
    }

    private async Task Topology()
    {
        using var solid = Drawing("solid");
        using var concave = Drawing("irregular");
        var item = Pair(solid, concave);
        await Prepare();
        using var shaped = await Capture(0.5);
        item.keys[0].mode = "Crossfade";
        using var overlay = await Capture(0.5);
        Check(!EqualPixels(shaped, overlay), "Concave target changes the intermediate silhouette");
        using var hole = Drawing("hole");
        item = Pair(solid, hole);
        await Prepare();
        var prepared = Prepared(item);
        Check(prepared["topology"].AsBool() && prepared["holes_b"].AsInt32() == 1, "Appearing holes use topology-aware distance fields");
        var highQuality = KiwiTransformationMorph.prepare(solid, hole, Array.Empty<Vector2>(), Array.Empty<Vector2>(),
            new Settings { ["quality"] = "High" });
        Check(highQuality["topology"].AsBool() && highQuality["uv_a"].AsVector2Array().Length == 161 * 161 &&
            highQuality["indices"].AsInt32Array().Length == 160 * 160 * 6,
            "High-quality topology prepares a bounded 160-by-160 correspondence mesh");
        using var field = prepared["field_b"].As<Texture2D>().GetImage();
        Check(field.GetPixel(64, 64).R < 0 && field.GetPixel(64, 30).R > 0, "Signed distances distinguish open and occupied regions");
        using var ring = await Capture(0.9);
        Check(ring.GetPixel(64, 64).A < 0.1 && ring.GetPixel(64, 30).A > 0.8, "A hole opens while its surrounding shape stays solid");
        using var occupied = await Capture(0.5);
        item.keys[0].topology_bias = -0.1;
        using var biased = await Capture(0.5);
        Check(occupied.GetPixel(64, 64).A > 0.8 && biased.GetPixel(64, 64).A < 0.2, "Topology bias controls hole timing");
        using var islands = Drawing("split");
        item = Pair(solid, islands);
        item.keys[0].alignment = "Local";
        await Prepare();
        using var split = await Capture(0.9);
        Check(split.GetPixel(64, 64).A < 0.1 && split.GetPixel(32, 64).A > 0.9 && split.GetPixel(96, 64).A > 0.9, "One shape splits into two solid islands");
        using var back = await Capture(0.2);
        using var forward = await Capture(0.9);
        Check(EqualPixels(forward, split), "Topology changes scrub deterministically");
        item = Pair(islands, solid);
        item.keys[0].alignment = "Local";
        await Prepare();
        using var beforeMerge = await Capture(0.1);
        using var afterMerge = await Capture(0.9);
        Check(beforeMerge.GetPixel(32,64).A>.8f&&beforeMerge.GetPixel(96,64).A>.8f&&
            beforeMerge.GetPixel(64,64).A<.2f&&afterMerge.GetPixel(64,64).A>.8f,
            "Two islands merge into a single solid region without losing either input island");
        using var empty = Image.CreateEmpty(128, 128, false, Image.Format.Rgba8);
        item = Pair(empty, solid);
        var key = item.keys[0];
        key.mode = "Grow / Reveal";
        key.reveal_mode = "Directional";
        key.direction = 90;
        await Prepare();
        using var growing = await Capture(0.5);
        Check(growing.GetPixel(64, 40).A > 0.8 && growing.GetPixel(64, 90).A < 0.1, "Directional growth reveals in the selected direction");
        key.reveal_mode = "Shape expansion";
        using var expansion = await Capture(0.4);
        using var full = await Capture(1);
        Check(expansion.GetUsedRect().Size.X < full.GetUsedRect().Size.X && expansion.GetPixel(64, 64).A > 0.9, "Shape expansion grows opaque pixels from the origin");
        using var redState = Image.CreateEmpty(128, 128, false, Image.Format.Rgba8);
        using var blueState = Image.CreateEmpty(128, 128, false, Image.Format.Rgba8);
        redState.Fill(Colors.Red);
        blueState.Fill(Colors.Blue);
        for (int y = 58; y < 70; y++)
        for (int x = 84; x < 96; x++) blueState.SetPixel(x, y, Colors.Yellow);
        item = Pair(redState, blueState);
        item.keys[0].mode = "Grow / Reveal";
        item.keys[0].reveal_mode = "Shape expansion";
        await Prepare();
        using var replaced = await Capture(0.5);
        Check(replaced.GetPixel(64, 64).B > 0.9 && replaced.GetPixel(8, 8).R > 0.9,
            "Shape expansion grows the target over a nonempty source instead of jumping to it");
        var growingDetail = replaced.GetPixel(77, 64);
        Check(growingDetail.R > 0.8 && growingDetail.G > 0.8 && growingDetail.B < 0.2,
            "Shape expansion carries target details along with the growing artwork");
        using var replacedEnd = await Capture(1);
        Check(replacedEnd.GetPixel(8, 8).B > 0.9, "Shape expansion ends at the exact target state");
        Vector2[] path = { new(0.15f, 0.15f), new(0.45f, 0.2f), new(0.4f, 0.55f), new(0.85f, 0.85f) };
        using var stream = Image.CreateEmpty(128, 128, false, Image.Format.Rgba8);
        for (int y = 0; y < 128; y++)
        for (int x = 0; x < 128; x++)
        {
            var point = new Vector2(x + 0.5f, y + 0.5f) / 128;
            for (int segment = 1; segment < path.Length; segment++)
            {
                if (point.DistanceTo(Geometry2D.GetClosestPointToSegment(point, path[segment - 1], path[segment])) >= 0.035) continue;
                stream.SetPixel(x, y, new Color("d93853"));
                break;
            }
        }
        item = Pair(empty, stream);
        item.keys[0].mode = "Grow / Reveal";
        item.keys[0].reveal_mode = "Path";
        item.keys[0].reveal_path = path;
        await Prepare();
        using var early = await Capture(0.3);
        using var late = await Capture(0.95);
        Check(early.GetPixel(20, 20).A > 0.8 && early.GetPixel(108, 108).A < 0.1 && late.GetPixel(108, 108).A > 0.8, "Path growth follows the ordered curved path");
        using var dirty = Drawing("solid");
        for (int y = 0; y < 128; y++)
        for (int x = 0; x < 128; x++)
            if (dirty.GetPixel(x, y).A == 0) dirty.SetPixel(x, y, new Color(0, 1, 0, 0));
        Pair(dirty, dirty);
        await Prepare();
        using var filtered = await Capture(0.5);
        bool fringe = false;
        for (int y = 0; y < 128; y++)
        for (int x = 0; x < 128; x++)
        {
            var pixel = filtered.GetPixel(x, y);
            fringe |= pixel.A > 0.01 && pixel.G > pixel.R + 0.03 && pixel.G > pixel.B + 0.03;
        }
        Check(!fringe, "Premultiplied filtering avoids colored edge fringes");
    }

    private async Task Presets(string path)
    {
        var document = KiwiTransformationExamples.create("Talking mouth");
        _renderer.clear_views();
        _session.document = document;
        await Prepare(0.3);
        using var mouth = await Capture(0.3);
        Check(mouth.GetUsedRect().HasArea() && Prepared(document.components[0])["valid"].AsBool(), "Opening mouth prepares a valid transition");
        using var open = await Capture(0.6);
        Check(WhitePixels(mouth) > 20 && WhitePixels(mouth) < WhitePixels(open), "New teeth appear as opaque interior detail");
        var key = document.components[0].keys[0];
        key.mode = "Guided Morph";
        key.points_a = new[] { new Vector2(0.4f, 0.5f) };
        key.points_b = new[] { new Vector2(0.38f, 0.5f) };
        key.origin_enabled = true;
        key.morph_origin = new Vector2(0.3f, 0.6f);
        key.preservation = 0.6;
        key.quality = "High";
        key.reveal_mode = "Directional";
        key.direction = -90;
        key.topology_bias = 0.02;
        await Prepare(0.3);
        using var before = await Capture(0.3);
        Check(ResourceSaver.Save(document, path) == Error.Ok, "Advanced morph settings save as an existing native asset type");
        var reopened = ResourceLoader.Load<KiwiTransformationImage2D>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
        _renderer.clear_views();
        _session.document = reopened;
        await Prepare(0.3);
        using var after = await Capture(0.3);
        Check(EqualPixels(before, after) && reopened.validate().Length == 0, "Reloaded morph settings and guidance yield identical pixels");
        _renderer.clear_views();
        var blinking = KiwiTransformationExamples.create("Blinking eye");
        _session.document = blinking;
        blinking.canvas_size = new Vector2I(640, 400);
        for (int index = 0; index < 7; index++)
        {
            var item = blinking.components[0].copy_component(true);
            foreach (var state in item.states)
            {
                state.artwork!.position = new Vector2(index % 4 * 145, index / 4 * 180);
                state.artwork.dimensions = new Vector2(140, 110);
            }
            blinking.components.Add(item);
        }
        await Prepare(0.85);
        using var openEye = await Capture(0.75);
        using var blink = await Capture(0.875);
        Check(blink.GetUsedRect().Size.Y < openEye.GetUsedRect().Size.Y, "Blinking eyes narrow their silhouettes");
        long analyses = _renderer.cache.analysis_count;
        ulong start = Time.GetTicksUsec();
        for (int sample = 0; sample < 120; sample++) _renderer.sync(_session, 0.8 + sample % 20 * 0.002);
        double cpuMs = (Time.GetTicksUsec() - start) / 120000.0;
        var intervals = new double[30];
        for (int sample = 0; sample < intervals.Length; sample++)
        {
            ulong frame = Time.GetTicksUsec();
            _renderer.sync(_session, 0.85);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            intervals[sample] = (Time.GetTicksUsec() - frame) / 1000.0;
        }
        Array.Sort(intervals);
        GD.Print($"MORPH_BENCH components=8 cpu_ms={cpuMs:F3} frame_median_ms={intervals[15]:F3}");
        Check(_renderer.cache.analysis_count == analyses, "Eight warmed components play without correspondence reanalysis");
    }

    private async void Run()
    {
        string path = $"user://Advanced Morph {ActorData.new_id()}.tres";
        AddChild(_renderer);
        try
        {
            await Frames(1);
            ContourResampling();
            OppositeContourWinding();
            GlobalLandmarkAssignment();
            await MorphGeometry();
            RegionAnalysis();
            await Topology();
            await Presets(path);
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            _renderer.QueueFree();
            await Frames(8);
            DirAccess.RemoveAbsolute(path);
        }
        GD.Print($"ADVANCED_MORPH checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }
}
