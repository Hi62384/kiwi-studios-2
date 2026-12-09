using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

public partial class TransformationRenderTest : Node
{
    private int _checks;
    private int _failures;
    private KiwiTransformationRenderer _renderer = null!;
    private KiwiTransformationSession _session = null!;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task<Image> Frame(double time)
    {
        _renderer.sync(_session, time);
        for (int frame = 0; frame < 5; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        return _renderer.texture().GetImage();
    }

    private async Task Prepare(double time)
    {
        _renderer.sync(_session, time);
        var cache = _renderer.cache;
        for (int frame = 0; frame < 240; frame++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (cache.worker == null && cache.requests.Count == 0 && cache.analysis_count > 0)
                break;
        }
        _renderer.sync(_session, time);
    }

    private static bool Equal(Image a, Image b) => a.GetData().SequenceEqual(b.GetData());

    private static double MeanPixelDifference(Image a, Image b)
    {
        byte[] first = a.GetData(), second = b.GetData();
        if (first.Length != second.Length || first.Length == 0) return double.PositiveInfinity;
        long total = 0;
        for (int i = 0; i < first.Length; i++) total += Math.Abs(first[i] - second[i]);
        return (double)total / first.Length / 255;
    }

    private async Task CheckTransparentEdge()
    {
        var viewport=new SubViewport{Size=new Vector2I(64,64),TransparentBg=true,
            RenderTargetUpdateMode=SubViewport.UpdateMode.Always};
        AddChild(viewport);
        var arrays=new Godot.Collections.Array();arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex]=new[]{new Vector3(0,0,0),new Vector3(64,0,0),new Vector3(64,64,0),new Vector3(0,64,0)};
        arrays[(int)Mesh.ArrayType.TexUV]=new[]{Vector2.Zero,Vector2.Right,Vector2.One,Vector2.Down};
        arrays[(int)Mesh.ArrayType.Color]=new[]{Colors.Transparent,Colors.Transparent,Colors.Transparent,Colors.Transparent};
        arrays[(int)Mesh.ArrayType.Index]=new[]{0,1,2,0,2,3};
        var mesh=new ArrayMesh();mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
        using var image=Image.CreateEmpty(4,4,false,Image.Format.Rgba8);image.Fill(new Color(0,1,0,0));
        image.FillRect(new Rect2I(0,0,2,4),Colors.Red);
        var texture=ImageTexture.CreateFromImage(image);
        var shader=new Shader{Code=KiwiTransformationRenderer.CODE};var material=new ShaderMaterial{Shader=shader};
        material.SetShaderParameter("image_a",texture);material.SetShaderParameter("image_b",texture);
        material.SetShaderParameter("dimensions",new Vector2(64,64));material.SetShaderParameter("progress",.5);
        viewport.AddChild(new MeshInstance2D{Mesh=mesh,Material=material});
        for(int frame=0;frame<5;frame++)await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
        await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
        using var result=viewport.GetTexture().GetImage();var edge=result.GetPixel(31,32);
        Check(edge.A>.2f&&edge.A<.8f&&edge.G<.02f&&edge.R/edge.A>.95f,
            "Morph filtering keeps transparent RGB from contaminating a colored edge");
        viewport.QueueFree();
    }

    private async Task CheckTopologyOpening()
    {
        var viewport=new SubViewport{Size=new Vector2I(64,64),TransparentBg=true,
            RenderTargetUpdateMode=SubViewport.UpdateMode.Always};AddChild(viewport);
        var arrays=new Godot.Collections.Array();arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex]=new[]{new Vector3(0,0,0),new Vector3(64,0,0),new Vector3(64,64,0),new Vector3(0,64,0)};
        arrays[(int)Mesh.ArrayType.TexUV]=new[]{Vector2.Zero,Vector2.Right,Vector2.One,Vector2.Down};
        arrays[(int)Mesh.ArrayType.Color]=new[]{Colors.Transparent,Colors.Transparent,Colors.Transparent,Colors.Transparent};
        arrays[(int)Mesh.ArrayType.Index]=new[]{0,1,2,0,2,3};
        var mesh=new ArrayMesh();mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
        using var first=Image.CreateEmpty(64,64,false,Image.Format.Rgba8);first.Fill(Colors.Red);
        using var second=Image.CreateEmpty(64,64,false,Image.Format.Rgba8);
        for(int y=0;y<64;y++)for(int x=0;x<64;x++)
        {
            var uv=new Vector2(x+.5f,y+.5f)/64;float distance=uv.DistanceTo(Vector2.One*.5f);
            second.SetPixel(x,y,distance<.2f?Colors.Transparent:Colors.Blue);
        }
        using var analyzer=new MorphAnalysisOperations();using var firstAnalysis=analyzer.analyze(first);
        using var secondAnalysis=analyzer.analyze(second);using var fieldBuilder=new MorphDistanceFieldOperations();
        using var palette=new Godot.Collections.Array();
        using var fieldA=fieldBuilder.build(first,firstAnalysis,palette);using var fieldB=fieldBuilder.build(second,secondAnalysis,palette);
        Check(secondAnalysis["holes"].AsInt32()==1,"Topology analysis detects the opening in the target artwork");
        var shader=new Shader{Code=KiwiTransformationRenderer.CODE};var material=new ShaderMaterial{Shader=shader};
        material.SetShaderParameter("image_a",ImageTexture.CreateFromImage(first));material.SetShaderParameter("image_b",ImageTexture.CreateFromImage(second));
        material.SetShaderParameter("field_a",ImageTexture.CreateFromImage(fieldA));material.SetShaderParameter("field_b",ImageTexture.CreateFromImage(fieldB));
        material.SetShaderParameter("dimensions",new Vector2(64,64));material.SetShaderParameter("has_fields",true);
        material.SetShaderParameter("implicit_shape",true);material.SetShaderParameter("feature_appearance",false);
        viewport.AddChild(new MeshInstance2D{Mesh=mesh,Material=material});
        async Task<Image> Draw(float time)
        {
            material.SetShaderParameter("progress",time);
            for(int frame=0;frame<5;frame++)await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
            return viewport.GetTexture().GetImage();
        }
        using var early=await Draw(.25f);using var late=await Draw(.75f);
        Check(early.GetPixel(32,32).A>.9f&&late.GetPixel(32,32).A<.05f&&late.GetPixel(52,32).A>.9f,
            "Topology morph opens a hole while retaining the surrounding artwork");
        viewport.QueueFree();
    }

    private async Task CheckPerspectiveProjection()
    {
        var viewport=new SubViewport{Size=new Vector2I(64,64),TransparentBg=true,
            RenderTargetUpdateMode=SubViewport.UpdateMode.Always};AddChild(viewport);
        var arrays=new Godot.Collections.Array();arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex]=new[]{new Vector3(0,0,0),new Vector3(64,0,0),new Vector3(64,64,0),new Vector3(0,64,0)};
        arrays[(int)Mesh.ArrayType.TexUV]=new[]{Vector2.Zero,Vector2.Right,Vector2.One,Vector2.Down};
        arrays[(int)Mesh.ArrayType.Color]=new[]{Colors.Transparent,Colors.Transparent,Colors.Transparent,Colors.Transparent};
        arrays[(int)Mesh.ArrayType.Index]=new[]{0,1,2,0,2,3};
        var mesh=new ArrayMesh();mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
        using var image=Image.CreateEmpty(32,32,false,Image.Format.Rgba8);image.Fill(Colors.Blue);
        image.FillRect(new Rect2I(0,0,16,32),Colors.Red);
        var texture=ImageTexture.CreateFromImage(image);var shader=new Shader{Code=KiwiTransformationRenderer.CODE};
        var material=new ShaderMaterial{Shader=shader};var yaw=new Vector2(.25f,.6f);
        material.SetShaderParameter("image_a",texture);material.SetShaderParameter("image_b",texture);
        material.SetShaderParameter("dimensions",new Vector2(64,64));material.SetShaderParameter("yaw",yaw);
        viewport.AddChild(new MeshInstance2D{Mesh=mesh,Material=material});
        for(int frame=0;frame<5;frame++)await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
        await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
        using var result=viewport.GetTexture().GetImage();
        Vector2I Pixel(Vector2 uv)=>(Vector2I)TransformationRendererOperations.ProjectPivot(uv,new Vector2(64,64),yaw);
        var left=result.GetPixelv(Pixel(new Vector2(.25f,.5f)));var right=result.GetPixelv(Pixel(new Vector2(.75f,.5f)));
        Check(left.R>.7f&&left.A>.9f&&right.B>.7f&&right.A>.9f,
            "Perspective morph playback samples the artwork at the projected locations");
        viewport.QueueFree();
    }

    private async Task CheckInBetweenSplit(float coverage,bool perspective=false)
    {
        _renderer.clear_views();
        _session.document = KiwiTransformationExamples.create("Blinking eye");
        var component = _session.document.components[0];
        _session.selected.Clear(); _session.selected.Add(component.id);
        if(perspective)
            foreach(var state in component.states)
            {
                state.artwork!.properties["yaw_up_down"]=15.0;
                state.artwork.properties["yaw_left_right"]=40.0;
            }
        const double time = .85;
        await Prepare(time);
        using var before = await Frame(time);
        var source = _session.sampled(component, time)["a"].As<KiwiTransformationState>();
        var texture = source.artwork!.texture!;
        using var selection = Image.CreateEmpty(texture.GetWidth(), texture.GetHeight(), false, Image.Format.Rgba8);
        selection.Fill(Colors.Transparent);
        selection.FillRect(new Rect2I(0, 0, texture.GetWidth() / 2, texture.GetHeight()), new Color(1, 1, 1, coverage));
        using var projected = TransformationSplitProjection.ProjectView(_renderer, component.id, selection);
        Check(projected != null, "An in-between selection maps through the rendered morph");
        if (projected == null) return;
        using var ops = new TransformationRendererOperations();
        var capture = ops.flatten(_renderer);
        if (!capture.finished) await ToSignal(capture, "completed");
        using var straight = capture.result;
        if (straight == null) { Check(false, "The in-between source frame can be captured"); return; }
        using var events = new TransformationComponentEvents();
        string error = events.DetachSampled(_session, component.id, time, selection, projected, straight);
        Check(error.Length == 0, "An in-between selection can be detached");
        if (error.Length != 0) return;
        using var after = await Frame(time);
        Check(MeanPixelDifference(before, after) < .01, $"Detaching at {coverage:P0} coverage preserves the rendered frame at the split");
        using var earlier = await Frame(time - .2);
        _session.undo();
        using var earlierWithoutSplit = await Frame(time - .2);
        Check(Equal(earlier, earlierWithoutSplit), "Scrubbing before the split retains the original animation");
    }

    private async Task CheckManyTransferMasks()
    {
        _renderer.clear_views();
        _session.document=KiwiTransformationImage2D.blank(new Vector2I(32,32));
        var component=_session.document.components[0];
        using var artwork=Image.CreateEmpty(32,32,false,Image.Format.Rgba8);
        artwork.Fill(Colors.White);
        component.states[0].artwork!.texture=ImageTexture.CreateFromImage(artwork);
        for(int index=0;index<5;index++)
        {
            using var region=Image.CreateEmpty(32,32,false,Image.Format.Rgba8);
            region.Fill(Colors.Transparent);
            region.FillRect(new Rect2I(index*6,0,4,32),Colors.White);
            component.local_masks.Add(new Godot.Collections.Dictionary
                { ["time"]=(index+1)*.2, ["mask"]=ImageTexture.CreateFromImage(region) });
        }
        using var before=await Frame(.9);
        int artworkRefreshes=0;
        var artworkRefresh=Callable.From(()=>artworkRefreshes++);
        _renderer.cache.Connect("prepared",artworkRefresh);
        ((ImageTexture)component.states[0].artwork!.texture!).Update(artwork);
        await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
        _renderer.cache.Disconnect("prepared",artworkRefresh);
        Check(artworkRefreshes>0,"Editing static artwork requests a preview refresh while paused");
        using var after=await Frame(1.1);
        using var backwards=await Frame(.9);
        using var forwards=await Frame(1.1);
        Check(before.GetPixel(25,16).A>.95f&&after.GetPixel(25,16).A<.05f,
            "The fifth transfer mask activates at its own time");
        Check(Equal(before,backwards)&&Equal(after,forwards),
            "Five transfer masks remain consistent when scrubbing in both directions");
        var editedMask=component.local_masks[4]["mask"].As<ImageTexture>();
        using var cleared=Image.CreateEmpty(32,32,false,Image.Format.Rgba8);
        int refreshes=0;
        var refresh=Callable.From(()=>refreshes++);
        _renderer.cache.Connect("prepared",refresh);
        cleared.Fill(Colors.Transparent);editedMask.Update(cleared);
        await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
        _renderer.cache.Disconnect("prepared",refresh);
        Check(refreshes>0,"Editing a watched mask requests a preview refresh while paused");
        using var updated=await Frame(1.1);
        Check(updated.GetPixel(25,16).A>.95f,
            "Editing a transfer mask in place refreshes the packed GPU mask array");
    }

    private async void Run()
    {
        try
        {
            if (DisplayServer.GetName() == "headless")
                throw new InvalidOperationException("A graphics display is required to validate rendered morphs.");
            await CheckTransparentEdge();
            await CheckTopologyOpening();
            await CheckPerspectiveProjection();
            _renderer = new KiwiTransformationRenderer();
            AddChild(_renderer);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            _session = new KiwiTransformationSession { document = KiwiTransformationExamples.create("Blinking eye") };
            var item = _session.document.components[0];
            await Prepare(.85);
            using var morph = await Frame(.85);
            Check(morph.GetUsedRect().HasArea(), "GPU morph renders visible artwork over transparency");
            var sampled=_session.sampled(item,.85);
            var editedKey=sampled["key"].As<KiwiTransformationKey>();
            var originalA=editedKey.points_a;var originalB=editedKey.points_b;var originalFlags=editedKey.points_paired;
            var view=_renderer.views[item.id].AsGodotDictionary();
            var node=view["node"].As<MeshInstance2D>();
            var firstArt=sampled["a"].As<KiwiTransformationState>().artwork!;
            var lastArt=sampled["b"].As<KiwiTransformationState>().artwork!;
            bool firstHadYaw=firstArt.properties.TryGetValue("yaw_left_right",out var firstYaw);
            bool lastHadYaw=lastArt.properties.TryGetValue("yaw_left_right",out var lastYaw);
            firstArt.properties["yaw_left_right"]=30.0;lastArt.properties["yaw_left_right"]=30.0;
            _renderer.sync(_session,.85);
            var yaw=((ShaderMaterial)node.Material).GetShaderParameter("yaw").AsVector2();
            Check(Math.Abs(yaw.Y-Mathf.DegToRad(30))<.0001,"Morph playback applies artwork perspective rotation");
            if(firstHadYaw)firstArt.properties["yaw_left_right"]=firstYaw;else firstArt.properties.Remove("yaw_left_right");
            if(lastHadYaw)lastArt.properties["yaw_left_right"]=lastYaw;else lastArt.properties.Remove("yaw_left_right");
            _renderer.sync(_session,.85);var previousMesh=node.Mesh;ulong previousMeshId=previousMesh.GetInstanceId();
            editedKey.points_a=new[]{new Vector2(.35f,.45f)};
            editedKey.points_b=new[]{new Vector2(.4f,.5f)};
            editedKey.points_paired=new byte[]{1};
            _renderer.sync(_session,.85);
            Check(node.Mesh==previousMesh&&_renderer.status.Contains("previous correspondence",StringComparison.Ordinal),
                "Editing correspondence keeps the compatible morph visible while its replacement is prepared");
            await Prepare(.85);
            Check(node.Mesh.GetInstanceId()!=previousMeshId&&
                !_renderer.status.Contains("previous correspondence",StringComparison.Ordinal),
                "The newly prepared correspondence replaces the temporary preview");
            using(var invalidField=new Resource())
            {
                var cached=view["prepared"].AsGodotDictionary();cached["field_a"]=invalidField;
                _renderer.sync(_session,.85);
                Check(_renderer.status.Contains("fields are unavailable",StringComparison.Ordinal),
                    "An invalid cached field requests a rebuild and reports the simplified preview");
                await Prepare(.85);
                var repaired=view["prepared"].AsGodotDictionary();
                Check(repaired.TryGetValue("field_a",out var field)&&field.AsGodotObject() is Texture2D&&
                    !_renderer.status.Contains("fields are unavailable",StringComparison.Ordinal),
                    "The renderer replaces an invalid cached morph field after rebuilding");
            }
            var sourceState=sampled["a"].As<KiwiTransformationState>();
            var originalTexture=sourceState.artwork!.texture!;
            using(var pixels=originalTexture.GetImage())
            {
                sourceState.artwork.texture=ImageTexture.CreateFromImage(pixels);
                _renderer.sync(_session,.85);
                Check(_renderer.status.Contains("temporary crossfade",StringComparison.Ordinal),
                    "A changed source texture cannot reuse a morph prepared for different artwork");
            }
            sourceState.artwork.texture=originalTexture;
            editedKey.points_a=originalA;editedKey.points_b=originalB;editedKey.points_paired=originalFlags;
            _renderer.sync(_session,.85);
            item.keys[1].mode = "Crossfade";
            using var dissolve = await Frame(.85);
            Check(!Equal(morph, dissolve), "Rendered mesh deformation and crossfade produce distinct pixels");
            using var open = await Frame(0);
            Check(open.GetPixel(320, 200).A > .9, "Multicolored artwork retains its opaque interior");
            item.keys[1].mode = "Step";
            using var step = await Frame(.85);
            Check(Equal(step, open), "Step holds the exact previous drawing");
            item.visible = false;
            using var hidden = await Frame(.85);
            Check(!hidden.GetUsedRect().HasArea(), "Hidden components are excluded from the composite");
            item.visible = true;

            _session.document = KiwiTransformationExamples.create("Bleeding cut");
            var blood = _session.document.components[1];
            foreach (var component in _session.document.components)
                component.visible = component == blood;
            await Prepare(.12);
            using var blank = await Frame(0);
            using var growing = await Frame(.12);
            using var complete = await Frame(.7);
            var growingRect = growing.GetUsedRect();
            var fullRect = complete.GetUsedRect();
            Check(!blank.GetUsedRect().HasArea() && growingRect.HasArea(), "Empty artwork grows from its configured origin");
            Check(growingRect.Size.X < fullRect.Size.X || growingRect.Size.Y < fullRect.Size.Y, "Growth changes the visible footprint");
            // The explicit reveal should be usable on the first frame, before
            // asynchronous correspondence analysis has produced a cache entry.
            _renderer.sync(_session, .701);
            Check(_renderer.status.Contains("Preparing reveal bounds", StringComparison.Ordinal),
                "A reveal starts immediately while its artwork bounds are prepared");
            await Prepare(.701);
            using var outgoing = await Frame(.7);
            Check(Equal(outgoing, complete), "A nonempty reveal starts with the outgoing drawing intact");
            using var path = await Frame(1.2);
            Check(path.GetUsedRect().HasArea() && !Equal(path, outgoing), "Artist reveal paths change the rendered result");
            using var end = await Frame(1.7);
            Check(end.GetUsedRect().HasArea(), "Path reveal reaches the target artwork");
            using var nearEnd = await Frame(1.6999);
            var endPixels = end.GetData();
            var nearPixels = nearEnd.GetData();
            var outgoingPixels = outgoing.GetData();
            long residual = 0, totalChange = 0;
            for (int index = 0; index < Math.Min(endPixels.Length, Math.Min(nearPixels.Length, outgoingPixels.Length)); index++)
            {
                residual += Math.Abs(endPixels[index] - nearPixels[index]);
                totalChange += Math.Abs(endPixels[index] - outgoingPixels[index]);
            }
            Check(totalChange > 0 && residual * 20 < totalChange,
                "Path reveal approaches its target continuously instead of revealing distant pixels only on the last frame");
            Check(_renderer.cache.entries.Count <= 24 && _renderer.cache.requests.Count <= 8, "Analysis cache and preparation queue stay bounded");

            _renderer.clear_views();
            _session.document = KiwiTransformationImage2D.blank(new Vector2I(32, 32));
            var liveState = _session.document.components[0].states[0];
            using var livePixels = Image.CreateEmpty(32, 32, false, Image.Format.Rgba8);
            livePixels.Fill(new Color(1, .1f, .2f, 1));
            liveState.artwork!.live_paint.Add(new KiwiLivePaintRegion
                { id = "frozen-live-region", raster = ImageTexture.CreateFromImage(livePixels) });
            _renderer.sync(_session, 0);
            for (int frame = 0; frame < 120 && _renderer.HasPendingLiveArtwork; frame++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            using var liveFrame = await Frame(0);
            Check(liveFrame.GetPixel(16, 16).R > .8f && liveFrame.GetPixel(16, 16).A > .8f,
                "Animation renders a prepared live-paint region");
            using var sourcePixels = liveState.artwork.texture!.GetImage();
            Check(!sourcePixels.GetUsedRect().HasArea() && liveState.artwork.live_paint.Count == 1,
                "Live-paint preparation leaves editable source artwork untouched");
            liveState.artwork.live_paint.Clear();
            _session.document.live_materials.Add(new KiwiLiveMaterialTemplate
                { id = "material", material = new KiwiTextureMaterial() });
            liveState.artwork.live_paint.Add(new KiwiLivePaintRegion
                { id = "material-region", template_id = "material", coverage = ImageTexture.CreateFromImage(livePixels) });
            liveState.revision++;
            _renderer.sync(_session, 0);
            for (int frame = 0; frame < 120 && _renderer.HasPendingLiveArtwork; frame++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            using var materialFrame = await Frame(0);
            Check(materialFrame.GetPixel(16, 16).A > .8f,
                "Animation renders a live procedural material through its retained coverage");
            // More simultaneously visible states than the old eight-entry
            // limit must settle, rather than evicting one another forever.
            var firstLiveComponent = _session.document.components[0];
            for (int index = 0; index < 9; index++)
                _session.document.components.Add(firstLiveComponent.copy_component(true));
            _renderer.sync(_session, 0);
            for (int frame = 0; frame < 600 && _renderer.HasPendingLiveArtwork; frame++)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                _renderer.sync(_session, 0);
            }
            bool settled = !_renderer.HasPendingLiveArtwork;
            for (int frame = 0; frame < 3; frame++)
            {
                _renderer.sync(_session, 0);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                settled &= !_renderer.HasPendingLiveArtwork;
            }
            Check(settled, "More than eight visible live-paint states remain prepared across preview updates");
            var unrelatedMaterial = new KiwiLiveMaterialTemplate
                { id = "unrelated", material = new KiwiTextureMaterial() };
            _session.document.live_materials.Add(unrelatedMaterial);
            unrelatedMaterial.material!.texture_size = 91;
            _renderer.sync(_session, 0);
            Check(!_renderer.HasPendingLiveArtwork, "An unrelated material does not invalidate visible live-paint states");
            var usedMaterial = _session.document.live_materials[0].material!;
            int originalSignature = _renderer.LiveArtworkSignature(liveState, _session.document);
            usedMaterial.metallic = .5;
            int metallicSignature = _renderer.LiveArtworkSignature(liveState, _session.document);
            usedMaterial.surface_mapping = "triplanar";
            int mappingSignature = _renderer.LiveArtworkSignature(liveState, _session.document);
            usedMaterial.triplanar_sharpness = 7;
            Check(originalSignature != metallicSignature && metallicSignature != mappingSignature &&
                mappingSignature != _renderer.LiveArtworkSignature(liveState, _session.document),
                "Live-paint previews invalidate when material surface settings change");
            _session.document.live_materials[0].material!.texture_size = 93;
            _renderer.sync(_session, 0);
            Check(_renderer.HasPendingLiveArtwork, "Changes to a used material invalidate its live-paint states");
            // Invalid capture dimensions should be reported as a preparation
            // failure instead of being mistaken for a successful empty image.
            liveState.artwork!.dimensions = new Vector2(9000, 32);
            _renderer.sync(_session, 0);
            for (int frame = 0; frame < 600 && _renderer.HasPendingLiveArtwork; frame++)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                _renderer.sync(_session, 0);
            }
            Check(_renderer.LiveArtworkError.Length > 0,
                "Failed live-paint preparation is exposed before a split or merge can capture it");
            await CheckInBetweenSplit(1);
            await CheckInBetweenSplit(.5f);
            await CheckInBetweenSplit(.5f,true);
            await CheckManyTransferMasks();
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            _renderer?.QueueFree();
            for (int frame = 0; frame < 5; frame++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            _session?.Dispose();
            GD.Print($"TRANSFORMATION_RENDER checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }
}
