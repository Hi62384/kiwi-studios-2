using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class TransformationDocumentTest : Node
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

    private static byte[] Pixels(KiwiTransformationState state)
    {
        using var image = state.artwork!.texture!.GetImage();
        return image.GetData();
    }

    private void Run()
    {
        string directory = $"user://transform_document_{ActorData.new_id()}";
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(directory);
            using var session = new KiwiTransformationSession();
            using var mouth = KiwiTransformationExamples.image("mouth", 1);
            CheckStates(session, mouth);
            CheckBlankStateResolution();
            CheckClipboardArtworkIsolation();
            CheckResetState();
            CheckGlobalKeyIdentity();
            Check(TransformationMatchOperations.ComponentDropIndex(0, 2, -1) == 2 &&
                  TransformationMatchOperations.ComponentDropIndex(0, 2, 1) == 1 &&
                  TransformationMatchOperations.ComponentDropIndex(2, 0, -1) == 1 &&
                  TransformationMatchOperations.ComponentDropIndex(2, 0, 1) == 0,
                "Component drops respect the reversed visual stacking order in both directions");
            CheckUnorderedSampling();
            CheckPreciseKeyMoves();
            CheckSelectionHistory();
            CheckArtworkSnapshotUndo();
            CheckMatchSessionGuard();
            CheckKeyedTransformInterpolation();
            CheckCurveEndpoints();
            CheckMorphDistortion();
            CheckMorph(mouth);
            CheckManyMorphTextures(session);
            CheckSplitProjection();
            CheckManyTransferMasks(directory);
            CheckPersistence(directory);
            using var invalidOpacity = session.document.snapshot();
            invalidOpacity.components[0].states[0].artwork!.opacity = double.NaN;
            Check(invalidOpacity.validate().Any(error => error.Contains("opacity", StringComparison.Ordinal)),
                "Non-finite state opacity is rejected");
            using var bad = session.document.snapshot();
            bad.components[0].keys[0].state_id = "missing";
            Check(bad.validate().Length > 0, "Corrupt state references are reported");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            KiwiAudioRenderer._remove_owned(directory);
            GD.Print($"TRANSFORMATION_DOCUMENT checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private void CheckPreciseKeyMoves()
    {
        using var component = new KiwiTransformationComponent();
        using var key = new KiwiTransformationKey { id = "precise-key", time = 1 };
        component.keys.Add(key);
        using var components = new Godot.Collections.Array { component };
        using var original = new Settings { ["precise-key"] = 1.0 };
        Check(!TransformationTimelineOperations.KeyTimesChanged(components, original),
            "An unchanged timeline key does not create an undo entry");
        key.time = 1.000001;
        Check(TransformationTimelineOperations.KeyTimesChanged(components, original),
            "A one-microsecond key move is retained and undoable");
    }

    private void CheckMatchSessionGuard()
    {
        using var first=new KiwiTransformationSession {document=KiwiTransformationImage2D.blank(new Vector2I(8,8))};
        using var second=new KiwiTransformationSession {document=KiwiTransformationImage2D.blank(new Vector2I(8,8))};
        var component=first.document.components[0];
        var key=new KiwiTransformationKey {id=ActorData.new_id(),state_id=component.default_state_id,time=0};
        var next=new KiwiTransformationKey {id=ActorData.new_id(),state_id=component.default_state_id,time=1};
        component.keys.Add(key);component.keys.Add(next);
        // A workspace eagerly creates renderers, viewports and controls.
        // Enter the tree so these native nodes acquire owners, then free the
        // whole subtree before disposing the sessions it references.
        var workspace=new KiwiTransformationWorkspace {session=first};
        AddChild(workspace);
        try
        {
            var match=new KiwiTransformationMatchEditor {workspace=workspace,source_session=first,component_id=component.id,
                key_id=key.id,source_state_id=key.state_id,next_key_id=next.id,next_state_id=next.state_id};
            workspace.AddChild(match);
            Check(match.key()==key,"Match editor resolves its original session's transition");
            next.state_id="other-state";
            Check(match.key()==null,"A match editor stops editing when the destination state changes");
            next.state_id=component.default_state_id;
            component.locked=true;
            Check(match.key()==null,"A match editor cannot change a locked component");
            component.locked=false;
            using var saved=new Settings {["session"]=second};
            workspace.open_source(second.document,saved);
            Check(match.key()==null,"A match editor cannot edit a replacement workspace session");
        }
        finally {workspace.Free();}
    }

    private void CheckSelectionHistory()
    {
        using var session=new KiwiTransformationSession {document=KiwiTransformationImage2D.blank(new Vector2I(8,8)),dirty=false};
        var component=session.document.components[0];
        string originalTitle=component.title;
        session.begin();component.title="Edited";session.commit("Rename");
        session.dirty=false; // Simulate saving the artwork before selecting pixels.
        var savedDocument=session.document;
        session.begin_selection();
        using(var bitmap=Image.CreateEmpty(8,8,false,Image.Format.Rgba8))
        {
            bitmap.FillRect(new Rect2I(1,1,3,3),Colors.White);
            session.pixel_mask=(Image)bitmap.Duplicate();
            session.pixel_reference["pixel_selection_reference"]=new KiwiImageLayer {texture=ImageTexture.CreateFromImage(bitmap)};
        }
        session.commit("Select pixels");
        session.pixel_reference.Clear(); // Only the history entry now retains this reference layer.
        Check(!session.dirty&&session.history_bytes()>=8*8*8,"Selection history accounts for mask and reference-layer textures without marking the asset dirty");
        session.undo();
        Check(session.document==savedDocument&&session.pixel_mask==null&&!session.dirty,
            "Selection undo retains the document and clean save state");
        session.undo();
        Check(session.document.components[0].title==originalTitle&&session.dirty,
            "A document edit below selection history still undoes normally");
        session.redo();
        var restoredDocument=session.document;
        session.redo();
        Check(session.document==restoredDocument&&session.document.components[0].title=="Edited"&&session.pixel_mask!=null,
            "Mixed document and selection redo restores both in order");

        using var budgetSession=new KiwiTransformationSession {document=KiwiTransformationImage2D.blank(new Vector2I(8,8))};
        using var retainedDocument=budgetSession.document.snapshot();
        budgetSession.undo_stack.Add(new Settings { ["before"]=new Settings { ["document"]=retainedDocument },["after"]=new Settings() });
        long baseline=budgetSession.history_bytes();
        using var largePixels=Image.CreateEmpty(64,64,false,Image.Format.Rgba8);
        using var largeTexture=ImageTexture.CreateFromImage(largePixels);
        using var atlas=new AtlasTexture { Atlas=largeTexture,Region=new Rect2(0,0,1,1) };
        using var channels=new CanvasTexture { DiffuseTexture=atlas,NormalTexture=largeTexture };
        var material=new KiwiTextureMaterial { image=channels,secondary=new KiwiTextureMaterial { mix_mask=largeTexture } };
        retainedDocument.components[0].states[0].artwork!.properties["texture_material"]=material;
        Check(budgetSession.history_bytes()-baseline==64*64*4,
            "Undo memory counts nested atlas and material images once at their full size");
#pragma warning disable CS0618 // Existing assets may still use AnimatedTexture.
        using var framePixels=Image.CreateEmpty(32,32,false,Image.Format.Rgba8);
        using var frameTexture=ImageTexture.CreateFromImage(framePixels);
        using var animation=new AnimatedTexture { Frames=1 };
        animation.SetFrameTexture(0,largeTexture);animation.SetFrameTexture(5,frameTexture);
        material.coverage=animation;
        Check(budgetSession.history_bytes()-baseline==(64*64+32*32)*4,
            "Undo memory includes inactive animation frames and deduplicates shared frame images");
#pragma warning restore CS0618
    }

    private void CheckArtworkSnapshotUndo()
    {
        using var session=new KiwiTransformationSession {document=KiwiTransformationImage2D.blank(new Vector2I(4,4))};
        var artwork=session.document.components[0].states[0].artwork!;
        using var pixels=Image.CreateEmpty(4,4,false,Image.Format.Rgba8);
        pixels.Fill(Colors.Red);artwork.texture=ImageTexture.CreateFromImage(pixels);
        session.begin();
        pixels.Fill(Colors.Blue);artwork.texture=ImageTexture.CreateFromImage(pixels);
        session.commit("Replace artwork");
        session.undo();
        using(var restored=session.document.components[0].states[0].artwork!.texture!.GetImage())
            Check(restored.GetPixel(0,0).R>.9f,"Undo restores the pre-edit state artwork pixels");
        session.redo();
        using(var restored=session.document.components[0].states[0].artwork!.texture!.GetImage())
            Check(restored.GetPixel(0,0).B>.9f,"Redo restores the replacement state artwork pixels");
    }

    private void CheckUnorderedSampling()
    {
        using var session = new KiwiTransformationSession { document = KiwiTransformationImage2D.blank(new Vector2I(4, 4)) };
        var component = session.document.components[0];
        var first = component.states[0];
        var second = (KiwiTransformationState)first.Duplicate();
        second.id = ActorData.new_id();
        component.states.Add(second);
        // Saved documents need not store keys in timeline order.
        component.keys.Add(new KiwiTransformationKey { id = ActorData.new_id(), time = 4, state_id = second.id });
        component.keys.Add(new KiwiTransformationKey { id = ActorData.new_id(), time = 2, state_id = first.id });
        using var before = session.sampled(component, 0);
        using var between = session.sampled(component, 3);
        using var after = session.sampled(component, 5);
        Check(before["a"].As<KiwiTransformationState>() == first && before["b"].As<KiwiTransformationState>() == first &&
              between["a"].As<KiwiTransformationState>() == first && between["b"].As<KiwiTransformationState>() == second &&
              Math.Abs(between["t"].AsDouble() - .5) < .000001 &&
              after["a"].As<KiwiTransformationState>() == second && after["b"].As<KiwiTransformationState>() == second,
            "Unordered state keys sample correctly before, between and after the track");
    }

    private void CheckKeyedTransformInterpolation()
    {
        using var firstArt = new KiwiImageLayer { position = new Vector2(10, 20), dimensions = new Vector2(80, 40), rotation = .3 };
        using var lastArt = new KiwiImageLayer { position = new Vector2(80, 60), dimensions = new Vector2(120, 60), rotation = -.4 };
        using var first = new KiwiTransformationState { artwork = firstArt, pivot = new Vector2(.2f, .7f) };
        using var last = new KiwiTransformationState { artwork = lastArt, pivot = new Vector2(.8f, .3f) };
        using var key = new KiwiTransformationKey();
        key.transform_overrides["position"] = new Vector2(30, 40);
        key.transform_overrides["dimensions"] = new Vector2(100, 50);
        using var evaluator = new TransformationRendererOperations();
        using var start = evaluator.TransformAtKeyed(first, last, 0, 0, key, null);
        using var middle = evaluator.TransformAtKeyed(first, last, .5, 0, key, null);
        using var end = evaluator.TransformAtKeyed(first, last, 1, 0, key, null);
        var expectedStart = new Vector2(30, 40) + new Vector2(50, 25) +
            new Transform2D(.3f, Vector2.Zero).BasisXform(new Vector2(100, 50) * first.pivot - new Vector2(50, 25));
        var startAnchor = start["transform"].AsTransform2D() * (start["dimensions"].AsVector2() * first.pivot);
        var endAnchor = end["transform"].AsTransform2D() * (end["dimensions"].AsVector2() * last.pivot);
        var midpointPivot = first.pivot.Lerp(last.pivot, .5f);
        var middleAnchor = middle["transform"].AsTransform2D() * (middle["dimensions"].AsVector2() * midpointPivot);
        Check(startAnchor.IsEqualApprox(expectedStart) && endAnchor.IsEqualApprox(last.anchor()) &&
              middleAnchor.IsEqualApprox(startAnchor.Lerp(endAnchor, .5f)),
            "Keyed transforms interpolate the component anchor consistently through a morph");
        firstArt.properties["yaw_left_right"]=25.0;
        lastArt.properties["yaw_left_right"]=-35.0;
        var expectedVisibleAnchor=lastArt.local_transform()*new ImageLayerProjection(lastArt).Project(lastArt.dimensions*last.pivot,new Vector2(-1,-1));
        Check(last.anchor().IsEqualApprox(expectedVisibleAnchor),"State anchor follows the visible perspective-rotated pivot");
        using var tiltedStart=evaluator.TransformAtKeyed(first,last,0,0,key,null);
        using var tiltedMiddle=evaluator.TransformAtKeyed(first,last,.5,0,key,null);
        using var tiltedEnd=evaluator.TransformAtKeyed(first,last,1,0,key,null);
        Vector2 TiltedAnchor(Godot.Collections.Dictionary result,Vector2 pivot,float degrees)=>
            result["transform"].AsTransform2D()*TransformationRendererOperations.ProjectPivot(pivot,
                result["dimensions"].AsVector2(),new Vector2(0,Mathf.DegToRad(degrees)));
        var tiltedA=TiltedAnchor(tiltedStart,first.pivot,25);
        var tiltedB=TiltedAnchor(tiltedEnd,last.pivot,-35);
        var tiltedHalf=TiltedAnchor(tiltedMiddle,midpointPivot,-5);
        Check(tiltedHalf.IsEqualApprox(tiltedA.Lerp(tiltedB,.5f)),
            "Perspective-rotated keyed states interpolate the visible pivot consistently");
    }

    private void CheckClipboardArtworkIsolation()
    {
        using var session = new KiwiTransformationSession { document = KiwiTransformationImage2D.blank(new Vector2I(4, 4)) };
        var component = session.document.components[0];
        session.selected.Add(component.id);
        var original = (ImageTexture)component.states[0].artwork!.texture!;
        using var maskImage = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
        maskImage.Fill(Colors.White);
        var originalMask = ImageTexture.CreateFromImage(maskImage);
        component.local_masks.Add(new Settings { ["time"] = 0.0, ["mask"] = originalMask });
        session.copy_components();
        using var pixels = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
        pixels.Fill(Colors.Red);
        original.Update(pixels);
        using (var frozen = session.clipboard[0].states[0].artwork!.texture!.GetImage())
            Check(frozen.GetPixel(0, 0).A == 0, "Component clipboard keeps the drawing as it was when copied");
        maskImage.Fill(Colors.Transparent);
        originalMask.Update(maskImage);
        using (var frozenMask = session.clipboard[0].local_masks[0]["mask"].As<Texture2D>().GetImage())
            Check(frozenMask.GetPixel(0, 0).A > .9f, "Component clipboard preserves its copied transfer masks");
        session.copy_state_to_clipboard();
        pixels.Fill(Colors.Blue);
        original.Update(pixels);
        using var statePixels = session.state_clipboard!.artwork!.texture!.GetImage();
        Check(statePixels.GetPixel(0, 0).R > .9f && statePixels.GetPixel(0, 0).B < .1f,
            "State clipboard keeps the drawing as it was when copied");
        using var procedural = new NoiseTexture2D { Width = 16, Height = 16, Noise = new FastNoiseLite { Seed = 42 } };
        procedural.Noise!.TakeOverPath("user://kiwi_state_copy_noise_fixture.tres");
        using var externalRamp=new Gradient();externalRamp.TakeOverPath("user://kiwi_state_copy_gradient_fixture.tres");
        procedural.ColorRamp=externalRamp;
        var copies = new System.Collections.Generic.Dictionary<ulong, Texture2D>();
        var copiedTexture = TransformationResourceOperations.detached_texture(procedural, copies);
        Check(copiedTexture is NoiseTexture2D copiedNoise && copiedNoise != procedural &&
            copiedNoise.Noise != procedural.Noise && copiedNoise.Noise is FastNoiseLite { Seed: 42 } && copiedNoise.ColorRamp!=externalRamp,
            "Copying a procedural texture isolates external noise and gradient settings");
        using var gradient1=new GradientTexture1D { Gradient=externalRamp };
        using var gradient2=new GradientTexture2D { Gradient=externalRamp };
        using var copiedGradient1=TransformationResourceOperations.detached_texture(gradient1,new System.Collections.Generic.Dictionary<ulong,Texture2D>()) as GradientTexture1D;
        using var copiedGradient2=TransformationResourceOperations.detached_texture(gradient2,new System.Collections.Generic.Dictionary<ulong,Texture2D>()) as GradientTexture2D;
        Check(copiedGradient1!=null&&copiedGradient2!=null&&copiedGradient1.Gradient!=externalRamp&&copiedGradient2.Gradient!=externalRamp,
            "Copied gradient textures own their externally referenced gradient settings");
        using var atlasPixels=Image.CreateEmpty(4,4,false,Image.Format.Rgba8);
        atlasPixels.Fill(Colors.Red);
        using var atlasSource=ImageTexture.CreateFromImage(atlasPixels);
        atlasSource.TakeOverPath("user://kiwi_state_copy_atlas_fixture.png");
        using var atlas=new AtlasTexture { Atlas=atlasSource,Region=new Rect2(1,1,2,2) };
        using var copiedAtlas=TransformationResourceOperations.detached_texture(atlas,new System.Collections.Generic.Dictionary<ulong,Texture2D>()) as AtlasTexture;
        Check(copiedAtlas!=null&&copiedAtlas.Atlas!=atlasSource&&copiedAtlas.Region==atlas.Region,
            "Copying an atlas state detaches its externally referenced mutable image and preserves its region");
        using var canvasTexture=new CanvasTexture { DiffuseTexture=atlasSource,NormalTexture=atlasSource,SpecularTexture=atlasSource };
        using var canvasCopy=TransformationResourceOperations.detached_texture(canvasTexture,new System.Collections.Generic.Dictionary<ulong,Texture2D>()) as CanvasTexture;
        Check(canvasCopy!=null&&canvasCopy.DiffuseTexture!=atlasSource&&canvasCopy.DiffuseTexture==canvasCopy.NormalTexture&&
              canvasCopy.DiffuseTexture==canvasCopy.SpecularTexture,
            "Copied canvas texture channels detach external images and retain shared channel identity");
        var material=new KiwiTextureMaterial { image=atlasSource,secondary=new KiwiTextureMaterial { mix_mask=atlasSource } };
        component.states[0].artwork!.properties["texture_material"]=material;
        using var materialState=component.states[0].copy_state(true);
        var copiedMaterial=materialState.artwork!.properties["texture_material"].As<KiwiTextureMaterial>();
        Check(copiedMaterial!=material&&copiedMaterial.image!=atlasSource&&copiedMaterial.secondary!=null&&
              copiedMaterial.secondary.mix_mask==copiedMaterial.image,
            "Copied state materials detach their nested images without breaking shared texture references");
#pragma warning disable CS0618 // Existing assets may still use AnimatedTexture.
        using var animated=new AnimatedTexture { Frames=1 };
        animated.SetFrameTexture(0,atlasSource);animated.SetFrameTexture(5,atlasSource);
        animated.SetFrameDuration(0,.25f);
        using var animationCopy=TransformationResourceOperations.detached_texture(animated,new System.Collections.Generic.Dictionary<ulong,Texture2D>()) as AnimatedTexture;
        Check(animationCopy!=null&&animationCopy.GetFrameTexture(0)!=atlasSource&&
            animationCopy.GetFrameTexture(0)==animationCopy.GetFrameTexture(5)&&Math.Abs(animationCopy.GetFrameDuration(0)-.25)<.001,
            "Copying an animated state isolates active and inactive frame images while preserving frame sharing and duration");
#pragma warning restore CS0618
    }

    private void CheckResetState()
    {
        using var session = new KiwiTransformationSession { document = KiwiTransformationImage2D.blank(new Vector2I(64, 32)) };
        var component = session.document.components[0];
        session.selected.Add(component.id);
        var state = session.active_state()!;
        state.artwork!.position = new Vector2(12, 4);
        state.artwork.rotation = .7;
        state.pivot = new Vector2(.2f, .8f);
        session.reset_state();
        var reset = session.active_state()!;
        Check(reset.artwork!.position == Vector2.Zero && reset.artwork.rotation == 0 && reset.pivot == new Vector2(.5f, .5f),
            "Reset state restores its transform and pivot");
        session.undo();
        var restored = session.active_state()!;
        Check(restored.artwork!.position == new Vector2(12, 4) && Math.Abs(restored.artwork.rotation - .7) < .00001 &&
            restored.pivot == new Vector2(.2f, .8f), "Undo restores the state before resetting it");
    }

    private void CheckManyTransferMasks(string directory)
    {
        Check(TransformationTransferMaskArray.Fits(5,16,16) &&
            !TransformationTransferMaskArray.Fits(TransformationTransferMaskArray.MaximumLayers+1,16,16) &&
            !TransformationTransferMaskArray.Fits(5,8192,8192) &&
            !TransformationTransferMaskArray.Fits(256,int.MaxValue,int.MaxValue),
            "Transfer mask packing enforces its layer and memory budgets");
        using(var image=Image.CreateEmpty(8,8,false,Image.Format.Rgba8))
        {
            image.Fill(new Color(1,1,1,.5f));image.GenerateMipmaps();
            using var texture=ImageTexture.CreateFromImage(image);
            var masks=new Godot.Collections.Array<Texture2D>();
            for(int i=0;i<5;i++)masks.Add(texture);
            using var packed=TransformationTransferMaskArray.Create(masks);
            Check(packed!=null&&packed.GetLayers()==5,
                "Transfer masks with mipmaps pack their base image into GPU layers");
        }
        using var session=new KiwiTransformationSession { document=KiwiTransformationImage2D.blank(new Vector2I(16,16)) };
        var component=session.document.components[0];
        for(int index=0;index<5;index++)
        {
            using var mask=Image.CreateEmpty(16,16,false,Image.Format.Rgba8);
            mask.Fill(Colors.Transparent);mask.FillRect(new Rect2I(index*3,0,2,16),Colors.White);
            component.local_masks.Add(new Settings { ["time"]=(index+1)*.2, ["mask"]=ImageTexture.CreateFromImage(mask) });
        }
        Check(session.document.validate().Length==0,"Five component transfer masks validate");
        using var snapshot=session.document.snapshot();
        Check(snapshot.components[0].local_masks.Count==5,"Snapshots preserve all transfer masks");
        session.selected.Add(component.id);session.copy_components();session.paste_components();
        Check(session.primary()?.local_masks.Count==5,"Component copy preserves all transfer masks");
        string path=directory+"/many_transfer_masks.tres";
        Check(ResourceSaver.Save(snapshot,path)==Error.Ok,"A document with five masks saves");
        var loaded=ResourceLoader.Load<KiwiTransformationImage2D>(path,"",ResourceLoader.CacheMode.Ignore);
        Check(loaded!=null&&loaded.components[0].local_masks.Count==5&&loaded.validate().Length==0,
            "A document with five masks reloads and validates");
        loaded?.Dispose();
    }

    private void CheckCurveEndpoints()
    {
        using var curve=new Curve();curve.AddPoint(new Vector2(0,.25f));curve.AddPoint(new Vector2(1,.75f));
        using var key=new KiwiTransformationKey { curve=curve };
        Check(key.progress(0)==0&&key.progress(1)==1&&Math.Abs(key.progress(.5)-.5)<.01&&
            key.progress(.001)<.01&&key.progress(.999)>.99,
            "Custom morph timing reaches authored keyframes smoothly and exactly");
    }

    private void CheckMorphDistortion()
    {
        using(var axisMapper=new TransformationMorphOperations())
        {
            double mapped=axisMapper.axis_map(.50000005,.5,.5000001,.2,.2000002);
            Check(Math.Abs(mapped-.2000001)<1e-10,
                "Topology alignment maps tiny drawing bounds without compressing their interiors");
        }
        Check(Math.Abs(MorphDeformationOperations.SegmentParameter(new Vector2(3e-8f,4e-8f),Vector2.Zero,new Vector2(1e-7f,0))-.3)<.00001,
            "Small contour features retain their position along a correspondence segment");
        using(var analysis=new MorphAnalysisOperations())
        {
            using var faint=Image.CreateEmpty(8,8,false,Image.Format.Rgba8);
            faint.Fill(Colors.Transparent);
            faint.SetPixel(4,4,new Color(1,0,0,4f/255));
            using var faintFeatures=analysis.analyze(faint);
            Check(faintFeatures["palette"].AsGodotArray().Count==1,
                "Morph analysis retains a faint visible feature as a correspondence landmark");
            using var mixedAlpha=Image.CreateEmpty(64,64,false,Image.Format.Rgba8);
            mixedAlpha.Fill(Colors.Transparent);
            mixedAlpha.FillRect(new Rect2I(0,0,40,40),Colors.Blue);
            mixedAlpha.SetPixel(60,60,new Color(1,0,0,4f/255));
            using var mixedFeatures=analysis.analyze(mixedAlpha);
            Check(mixedFeatures["palette"].AsGodotArray().Count==2,
                "A faint isolated detail remains a landmark beside opaque artwork");
            var outline=new[]{new Vector2(0,0),new Vector2(.7f,0),new Vector2(1,.2f),new Vector2(.8f,1),new Vector2(.1f,.7f)};
            var aSize=new Vector2(.0002f,.0008f);var bSize=new Vector2(.0008f,.0002f);
            var aPosition=new Vector2(.2f,.3f);var bPosition=new Vector2(.6f,.4f);
            using var first=new Settings { ["contour"]=outline.Select(point=>aPosition+point*aSize).ToArray(),["bounds"]=new Rect2(aPosition,aSize) };
            using var last=new Settings { ["contour"]=outline.Select(point=>bPosition+point*bSize).ToArray(),["bounds"]=new Rect2(bPosition,bSize) };
            using var matched=analysis.match(first,last,64,"Bounds");
            Check(matched["cost"].AsDouble()<.00001,
                "Small drawings with different aspect ratios retain normalized contour correspondence");
            using var reversedOutline=new Settings { ["contour"]=outline.Reverse().Select(point=>bPosition+point*bSize).ToArray(),
                ["bounds"]=new Rect2(bPosition,bSize) };
            using var reversedMatch=analysis.match(first,reversedOutline,64,"Bounds");
            Check(reversedMatch["reversed"].AsBool()&&reversedMatch["cost"].AsDouble()<.01,
                "Oppositely wound contours match without reflecting the morph");
            first["palette"]=new Godot.Collections.Array();first["center"]=aPosition+aSize*.5f;
            using var detailDeformation=new MorphDeformationOperations();
            using var smallMesh=detailDeformation.prepare(first,first,Array.Empty<Vector2>(),Array.Empty<Vector2>(),
                new Settings { ["quality"]="High",["alignment"]="Bounds" });
            Check(smallMesh.GetValueOrDefault("valid",false).AsBool()&&
                smallMesh["uv_a"].AsVector2Array().Count(point=>new Rect2(aPosition,aSize).Grow(.00001f).HasPoint(point))>=10,
                "Small contour details survive deformation mesh triangulation");
            var changedSize=aSize*new Vector2(1.05f,.95f);
            using var changed=new Settings { ["contour"]=outline.Select(point=>aPosition+point*changedSize).ToArray(),
                ["bounds"]=new Rect2(aPosition,changedSize),["palette"]=new Godot.Collections.Array(),["center"]=aPosition+changedSize*.5f };
            using var changedMesh=detailDeformation.prepare(first,changed,Array.Empty<Vector2>(),Array.Empty<Vector2>(),
                new Settings { ["quality"]="High",["alignment"]="Bounds" });
            var firstUvs=changedMesh.GetValueOrDefault("uv_a",Array.Empty<Vector2>()).AsVector2Array();
            var lastUvs=changedMesh.GetValueOrDefault("uv_b",Array.Empty<Vector2>()).AsVector2Array();
            Check(changedMesh.GetValueOrDefault("valid",false).AsBool()&&firstUvs.Length==lastUvs.Length&&
                firstUvs.Where((point,index)=>point.DistanceSquaredTo(lastUvs[index])>1e-12f).Any(),
                "Small changing drawings retain a nonidentity deformation mesh");
            using var ellipseA=Image.CreateEmpty(128,128,false,Image.Format.Rgba8);
            using var ellipseB=Image.CreateEmpty(128,128,false,Image.Format.Rgba8);
            ellipseA.Fill(Colors.Transparent);ellipseB.Fill(Colors.Transparent);
            for(int y=0;y<128;y++)for(int x=0;x<128;x++)
            {
                double ax=(x-64)/40.0,ay=(y-64)/24.0,bx=(x-64)/33.0,by=(y-64)/31.0;
                if(ax*ax+ay*ay<1)ellipseA.SetPixel(x,y,Colors.White);
                if(bx*bx+by*by<1)ellipseB.SetPixel(x,y,Colors.White);
            }
            using var ellipseInfoA=analysis.analyze(ellipseA);using var ellipseInfoB=analysis.analyze(ellipseB);
            using var ellipseMesh=detailDeformation.prepare(ellipseInfoA,ellipseInfoB,Array.Empty<Vector2>(),Array.Empty<Vector2>(),
                new Settings { ["quality"]="Fast",["alignment"]="Bounds" });
            Check(ellipseMesh.GetValueOrDefault("valid",false).AsBool(),
                "Rasterized ellipses with different aspect ratios produce a valid morph mesh");
        }
        using var deformation=new MorphDeformationOperations();
        Vector2[] source={Vector2.Zero,Vector2.Right,Vector2.Down};
        Vector2[] extreme={Vector2.Zero,Vector2.Right,Vector2.Down*.0001f};
        using var result=deformation.validate(source,extreme,new[]{0,1,2});
        Check(!result["valid"].AsBool()&&result.GetValueOrDefault("reason","").AsString()=="excessive local distortion",
            "Morph validation detects a severely compressed correspondence triangle");
        Vector2[] thin={Vector2.Zero,Vector2.Right,Vector2.Down*.001f};
        Vector2[] sheared={Vector2.Zero,Vector2.Right,new Vector2(1,.001f)};
        using var shearResult=deformation.validate(thin,sheared,new[]{0,1,2});
        Check(!shearResult["valid"].AsBool()&&shearResult.GetValueOrDefault("reason","").AsString()=="excessive local distortion",
            "Morph validation detects severe shear even when triangle area stays unchanged");
        using var renderer=new TransformationRendererOperations();
        using var mapping=new Settings{["uv_a"]=thin,["uv_b"]=sheared,["indices"]=new[]{0,1,2}};
        using var mesh=renderer.mesh_for(mapping,new Vector2(8,8));
        Check(mesh.GetSurfaceCount()==1&&mesh.SurfaceGetArrayLen(0)==4&&mesh.HasMeta("correspondence_fallback"),
            "The renderer replaces a distorted cached correspondence with safe identity geometry");
        var oversized=new Vector2[65537];
        using var oversizedMapping=new Settings{["uv_a"]=oversized,["uv_b"]=oversized,["indices"]=new[]{0,1,2}};
        using var safeMesh=renderer.mesh_for(oversizedMapping,new Vector2(8,8));
        Check(safeMesh.HasMeta("correspondence_fallback")&&safeMesh.SurfaceGetArrayLen(0)==4,
            "The renderer rejects oversized cached correspondence before creating a large mesh");
        using var precisionMapping=new Settings {
            ["uv_a"]=new[]{Vector2.Zero,Vector2.Right,Vector2.Down,new Vector2(.3f,.3f)},
            ["uv_b"]=new[]{Vector2.Zero,Vector2.Right,Vector2.Down,new Vector2(.30001f,.29999f)},
            ["indices"]=new[]{0,1,3,1,2,3,2,0,3} };
        using var precisionMesh=renderer.mesh_for(precisionMapping,new Vector2(64,64));
        var deltaScale=precisionMesh.GetMeta("morph_delta_scale").AsVector2();
        var packed=precisionMesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Color].AsColorArray()[3];
        float packedX=Mathf.Round(packed.R*255)*256+Mathf.Round(packed.B*255)-32768;
        float packedY=Mathf.Round(packed.G*255)*256+Mathf.Round(packed.A*255)-32768;
        var decoded=new Vector2(.3f,.3f)+new Vector2(packedX*deltaScale.X,packedY*deltaScale.Y)/32767f;
        Check(!precisionMesh.HasMeta("correspondence_fallback")&&decoded.DistanceTo(new Vector2(.30001f,.29999f))<1e-7f,
            "Morph mesh encoding preserves very small correspondence movements");
        using var badField=new Resource();using var morph=new TransformationMorphOperations();
        using var badBasis=new Settings{["analysis_a"]=new Settings(),["analysis_b"]=new Settings(),["field_a"]=badField,["field_b"]=badField};
        using var prepared=morph.prepare(null,null,Array.Empty<Vector2>(),Array.Empty<Vector2>(),new Settings(),badBasis);
        Check(!prepared["valid"].AsBool()&&prepared["reason"].AsString().Contains("fields",StringComparison.Ordinal),
            "Morph preparation rejects cached fields that are not images or textures");
        using var smallField=Image.CreateEmpty(8,8,false,Image.Format.L8);
        using var largeField=Image.CreateEmpty(2049,2049,false,Image.Format.L8);
        Check(TransformationMorphOperations.ValidField(Variant.From(smallField))&&
            !TransformationMorphOperations.ValidField(Variant.From(largeField)),
            "Morph fields respect the analysis pixel limit");
    }

    private void CheckGlobalKeyIdentity()
    {
        using var document = KiwiTransformationImage2D.blank(new Vector2I(16, 16));
        var first = document.components[0];
        var second = KiwiTransformationImage2D.make_component(new Vector2I(16, 16), "Second");
        document.components.Add(second);
        first.keys.Add(new KiwiTransformationKey { id = "shared-key", state_id = first.default_state_id });
        second.keys.Add(new KiwiTransformationKey { id = "shared-key", state_id = second.default_state_id });
        Check(document.validate().Any(error => error.Contains("duplicate keyframe ID", StringComparison.Ordinal)),
            "Keys on different components cannot share a selection identity");
        second.keys[0].id = "distinct-key";
        Check(document.validate().Length == 0, "Distinct component key IDs remain valid");
        first.keys[0].time = 1.00000049;
        var close = new KiwiTransformationKey { id = "close-key", state_id = first.default_state_id, time = 1.00000051 };
        first.keys.Add(close);
        using var session = new KiwiTransformationSession { document = document };
        var sample = session.sampled(first, (first.keys[0].time + close.time) * .5);
        Check(document.validate().Length == 0 && Math.Abs(sample["t"].AsDouble() - .5) < .01,
            "Closely spaced valid keys interpolate across their actual interval");
        Check(session.key_at(first, close.time) == close && session.key_at(first, first.keys[0].time) == first.keys[0],
            "Key lookup distinguishes nearby valid keys instead of overwriting a neighbor");
        var alternate = first.states[0].copy_state(true);
        first.states.Add(alternate);
        session.selected.Add(first.id);
        session.edit_states[first.id] = alternate.id;
        session.playhead = close.time;
        session.insert_key();
        Check(first.keys.Count == 2 && first.keys[0].state_id == first.default_state_id && close.state_id == alternate.id,
            "Editing a close key changes only the key at the playhead");
        using var tightSession=new KiwiTransformationSession { document=KiwiTransformationImage2D.blank(new Vector2I(8,8)) };
        var tight=tightSession.document.components[0];tightSession.document.duration=.05;
        var early=new KiwiTransformationKey { id="early",state_id=tight.default_state_id,time=.00001049 };
        var adjacent=new KiwiTransformationKey { id="adjacent",state_id=tight.default_state_id,time=.00001051 };
        var late=new KiwiTransformationKey { id="late",state_id=tight.default_state_id,time=.05-.0000012 };
        tight.keys.Add(early);tight.keys.Add(adjacent);tight.keys.Add(late);
        tightSession.selected_keys.Add(early.id);tightSession.selected_keys.Add(adjacent.id);tightSession.selected_keys.Add(late.id);
        tightSession.duplicate_keys();
        Check(tight.keys.Count==6&&tightSession.document.validate().Length==0,
            "Duplicating a tight key group avoids collisions between copies near both timeline ends");
        using var boundarySession=new KiwiTransformationSession { document=KiwiTransformationImage2D.blank(new Vector2I(8,8)) };
        boundarySession.document.duration=.05;
        var boundary=boundarySession.document.components[0];
        boundary.keys.Add(new KiwiTransformationKey { id="start-boundary",state_id=boundary.default_state_id,time=.00000051 });
        boundary.keys.Add(new KiwiTransformationKey { id="end-boundary",state_id=boundary.default_state_id,time=.04999951 });
        boundarySession.selected_keys.Add("start-boundary");boundarySession.selected_keys.Add("end-boundary");
        boundarySession.duplicate_keys();
        Check(boundary.keys.Count==4&&boundarySession.document.validate().Length==0,
            "Duplicating keys can use a valid sub-microsecond offset near both ends");
        using var endSession=new KiwiTransformationSession { document=KiwiTransformationImage2D.blank(new Vector2I(8,8)) };
        endSession.document.duration=1;
        var endTrack=endSession.document.components[0];
        endTrack.keys.Clear();
        endTrack.keys.Add(new KiwiTransformationKey { id="earlier",state_id=endTrack.default_state_id,time=.84 });
        endTrack.keys.Add(new KiwiTransformationKey { id="near-end",state_id=endTrack.default_state_id,time=.94 });
        endTrack.keys.Add(new KiwiTransformationKey { id="at-end",state_id=endTrack.default_state_id,time=1 });
        endSession.selected_keys.Add("earlier");endSession.selected_keys.Add("near-end");
        endSession.duplicate_keys();
        var copied=endTrack.keys.Where(key=>key.id!="earlier"&&key.id!="near-end"&&key.id!="at-end").OrderBy(key=>key.time).ToArray();
        Check(copied.Length==2&&copied[1].time>.98&&copied[1].time<1&&
              Math.Abs((copied[1].time-copied[0].time)-.1)<.00000001&&endSession.document.validate().Length==0,
            "Duplicating near an occupied end finds the nearest free forward space and preserves group spacing");
        using var startSession=new KiwiTransformationSession { document=KiwiTransformationImage2D.blank(new Vector2I(8,8)) };
        startSession.document.duration=1;
        var startTrack=startSession.document.components[0];
        startTrack.keys.Clear();
        startTrack.keys.Add(new KiwiTransformationKey { id="at-start",state_id=startTrack.default_state_id,time=0 });
        startTrack.keys.Add(new KiwiTransformationKey { id="near-start",state_id=startTrack.default_state_id,time=.06 });
        startTrack.keys.Add(new KiwiTransformationKey { id="last",state_id=startTrack.default_state_id,time=1 });
        startSession.selected_keys.Add("near-start");startSession.selected_keys.Add("last");
        startSession.duplicate_keys();
        var startCopies=startTrack.keys.Where(key=>key.id!="at-start"&&key.id!="near-start"&&key.id!="last").OrderBy(key=>key.time).ToArray();
        Check(startCopies.Length==2&&startCopies[0].time>0&&startCopies[0].time<.02&&
              Math.Abs((startCopies[1].time-startCopies[0].time)-.94)<.00000001&&startSession.document.validate().Length==0,
            "Duplicating near an occupied start finds free backward space and preserves group spacing");
        using var hitSession=new KiwiTransformationSession { document=KiwiTransformationImage2D.blank(new Vector2I(8,8)) };
        var hitTrack=hitSession.document.components[0];hitTrack.keys.Clear();
        hitTrack.keys.Add(new KiwiTransformationKey { id="first-close",state_id=hitTrack.default_state_id,time=.4 });
        hitTrack.keys.Add(new KiwiTransformationKey { id="second-close",state_id=hitTrack.default_state_id,time=.5 });
        var timeline=new KiwiTransformationTimeline { session=hitSession,Size=new Vector2(500,80),pixels_per_second=60 };
        using(var hit=timeline.hit(new Vector2((float)timeline.x(.5),41)))
            Check(hit.TryGetValue("key",out var chosen)&&chosen.AsGodotObject()==hitTrack.keys[1],
                "Clicking a closely spaced timeline key selects the nearest diamond");
        timeline.Free();
    }

    private void CheckBlankStateResolution()
    {
        using var session = new KiwiTransformationSession { document = KiwiTransformationImage2D.blank(new Vector2I(64, 64)) };
        var item = session.document.components[0];
        item.base_size = new Vector2(.5f, .25f);
        session.selected.Add(item.id);
        var original = session.active_state()!;
        using var pixels = Image.CreateEmpty(19, 11, false, Image.Format.Rgba8);
        pixels.Fill(Colors.Red);
        original.artwork!.texture = ImageTexture.CreateFromImage(pixels);
        original.artwork.dimensions = new Vector2(25, 17);
        original.artwork.position = new Vector2(8, 9);
        original.artwork.properties["flip_x"] = true;
        using var sourceMaterial = new Resource();
        original.artwork.properties["texture_material"] = sourceMaterial;
        var blank = session.add_state(true);
        using var blankPixels = blank?.artwork?.texture?.GetImage();
        Check(blankPixels != null && blankPixels.GetSize() == new Vector2I(19, 11) && !blankPixels.GetUsedRect().HasArea() &&
            blank!.artwork!.dimensions == new Vector2(25, 17) && blank.artwork.position == new Vector2(8, 9) &&
            blank.artwork.properties["flip_x"].AsBool() && !blank.artwork.properties.ContainsKey("texture_material"),
            "A blank state preserves the source pixel resolution and displayed pose independently of component size");
        using var originalPixels = original.artwork.texture!.GetImage();
        Check(originalPixels.GetPixel(0, 0).R > .9f,
            "Creating a blank state leaves the source artwork intact");
        session.undo();
        bool undone = session.primary()!.states.Count == 1;
        session.redo();
        var restored = session.active_state()?.artwork?.texture;
        Check(undone && restored != null && restored.GetWidth() == 19 && restored.GetHeight() == 11,
            "Blank-state resolution survives undo and redo");
        var active = session.active_state()!;
        active.artwork!.texture = null;
        int count = session.primary()!.states.Count;
        Check(session.add_state(true) == null && session.primary()!.states.Count == count && session.message.Length > 0,
            "Blank-state creation rejects missing artwork without adding a broken state");
    }

    private void CheckManyMorphTextures(KiwiTransformationSession session)
    {
        var cache = new KiwiTransformationMorphCache();
        AddChild(cache);
        try
        {
        using var pixel = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8);
        pixel.Fill(Colors.White);
        var states = new KiwiTransformationState[70];
        for (int index = 0; index < states.Length; index++)
        {
            states[index] = session.document.components[0].states[0].copy_state();
            states[index].artwork!.texture = ImageTexture.CreateFromImage(pixel);
        }
        var first = new string[states.Length];
        cache.BeginTextureFrame();
        for (int index = 0; index < states.Length; index++)
            first[index] = cache.signature(states[index], states[index], null);
        cache.EndTextureFrame();
        bool stable = true;
        cache.BeginTextureFrame();
        for (int index = 0; index < states.Length; index++)
            stable &= first[index] == cache.signature(states[index], states[index], null);
        cache.EndTextureFrame();
        Check(stable, "Morph signatures stay stable with more than 64 visible source textures");
        }
        finally {cache.Free();}
    }

    private void CheckStates(KiwiTransformationSession session, Image image)
    {
        var item = session.document.components[0];
        session.selected.Add(item.id);
        Check(session.document.validate().Length == 0 && item.states.Count == 1, "A new document has one valid empty component");
        var original = session.active_state()!;
        byte[] initial = Pixels(original);
        var edited = session.add_state()!;
        edited.title = "Open";
        session.action("Paint state", Callable.From(() =>
        {
            edited.artwork!.texture = ImageTexture.CreateFromImage(image);
            edited.revision++;
        }));
        Check(Pixels(original).SequenceEqual(initial) && edited.artwork!.texture != original.artwork!.texture,
            "Painting a duplicate leaves the original drawing intact");
        session.undo();
        Check(Pixels(session.active_state()!).SequenceEqual(initial), "Artwork undo restores exact pixels");
        session.redo();
        Check(!Pixels(session.active_state()!).SequenceEqual(initial), "Artwork redo restores its independent drawing");
        item = session.primary()!;
        original = item.states[0];
        edited = session.active_state()!;
        session.playhead = 0;
        session.insert_key();
        var key = item.keys[0];
        session.edit_states[item.id] = original.id;
        session.playhead = 2;
        session.insert_key();
        string stateId = key.state_id;
        session.action("Rename state", Callable.From(() => edited.title = "Wide open"));
        Check(key.state_id == stateId && session.document.validate().Length == 0, "Renaming preserves stable state references");
        var sample = session.sampled(item, 1);
        Check(sample["a"].As<KiwiTransformationState>().id == edited.id && sample["b"].As<KiwiTransformationState>().id == original.id
            && Mathf.IsEqualApprox(sample["t"].AsDouble(), .5), "State track evaluates a reusable outgoing transition");
        key.mode = "Linear morph";
        double linear = session.sampled(item, .5)["t"].AsDouble();
        key.mode = "Smooth morph";
        Check(!Mathf.IsEqualApprox(session.sampled(item, .5)["t"].AsDouble(), linear), "Smooth and linear modes interpolate differently");
        key.mode = "Step";
        key.curve = new Curve();
        key.curve.AddPoint(new Vector2(0, .5f));
        key.curve.AddPoint(Vector2.One);
        Check(Mathf.IsZeroApprox(session.sampled(item, 1)["t"].AsDouble()), "Step holds the outgoing state with a custom curve");
        key.mode = "Smooth morph";
        key.curve = null;
        var other = session.add_component()!;
        string defaultState = other.states[0].id;
        session.selected.Clear();
        session.selected.Add(item.id);
        session.playhead = 1;
        session.insert_key();
        Check(other.keys.Count == 0 && other.default_state_id == defaultState, "Component tracks and states are independent");
        session.copy_components();
        session.paste_components();
        var copy = session.primary()!;
        Check(copy.id != item.id && copy.states[0].id != item.states[0].id && copy.keys[0].state_id != item.keys[0].state_id
            && session.document.validate().Length == 0, "Pasting remaps component, state and key identities");
        session.undo();
        session.redo();
        Check(session.document.validate().Length == 0, "Component paste supports undo and redo");
        using var clipboardSession = new KiwiTransformationSession { document = KiwiTransformationImage2D.blank(new Vector2I(16, 16)) };
        var copiedComponent = clipboardSession.document.components[0]; copiedComponent.title = "Copied drawing";
        var duplicateSource = clipboardSession.add_component()!; duplicateSource.title = "Other drawing";
        clipboardSession.selected.Clear(); clipboardSession.selected.Add(copiedComponent.id);
        clipboardSession.copy_components();
        clipboardSession.selected.Clear();
        clipboardSession.copy_components();
        int countBeforeEmptyDuplicate = clipboardSession.document.components.Count;
        clipboardSession.duplicate_components();
        Check(clipboardSession.document.components.Count == countBeforeEmptyDuplicate,
            "Duplicating without a selected component does not paste clipboard contents");
        clipboardSession.selected.Add(duplicateSource.id);
        clipboardSession.duplicate_components();
        bool duplicatedOther = clipboardSession.primary()?.title == "Other drawing copy";
        clipboardSession.paste_components();
        Check(duplicatedOther && clipboardSession.primary()?.title == "Copied drawing copy" &&
            clipboardSession.document.validate().Length == 0,
            "Empty copy and component duplication preserve the previously copied clipboard contents");
    }

    private static Transform2D Transform(KiwiTransformationState a, KiwiTransformationState b, double time, int turns = 0) =>
        KiwiTransformationRenderer.transform_at(a, b, time, turns)["transform"].AsTransform2D();

    private void CheckSplitProjection()
    {
        using var mask = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
        mask.Fill(Colors.Transparent);
        mask.FillRect(new Rect2I(0, 0, 4, 8), Colors.White);
        Vector2[] source = { Vector2.Zero, Vector2.Right, Vector2.One, Vector2.Down };
        int[] triangles = { 0, 1, 2, 0, 2, 3 };
        using var projected = TransformationSplitProjection.Project(mask, source, source, triangles,
            new Transform2D(0, new Vector2(4, 2)), new Vector2(8, 8), .5f, .5f, new Vector2I(16, 16));
        Check(projected != null && projected.GetPixel(5, 5).A > .95f && projected.GetPixel(11, 5).A < .05f &&
            projected.GetPixel(1, 1).A < .05f, "Split selection projects through the component transform");
        Vector2[] shifted = { new(.25f, 0), Vector2.Right, Vector2.One, new(.25f, 1) };
        using var warped = TransformationSplitProjection.Project(mask, source, shifted, triangles,
            Transform2D.Identity, new Vector2(8, 8), 1, 0, new Vector2I(8, 8));
        Check(warped != null && warped.GetPixel(2, 4).A > .9f && warped.GetPixel(7, 4).A < .1f &&
            warped.GetPixel(0, 4).A < .1f, "Split selection follows deformed triangle geometry");
        {
            var renderer=new KiwiTransformationRenderer();
            AddChild(renderer);
            using var mesh=new ArrayMesh();
            using var arrays=new Godot.Collections.Array();
            using var material=new ShaderMaterial {Shader=renderer.shader};
            var node=new MeshInstance2D();
            renderer.viewport.AddChild(node);
            try
            {
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex]=new[]{Vector3.Zero,Vector3.Right,Vector3.One,Vector3.Up};
            arrays[(int)Mesh.ArrayType.TexUV]=source;
            arrays[(int)Mesh.ArrayType.Color]=new[]{new Color(1,128f/255,1,0),new Color(128f/255,128f/255,0,0),
                new Color(128f/255,128f/255,0,0),new Color(1,128f/255,1,0)};
            arrays[(int)Mesh.ArrayType.Index]=triangles;
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);mesh.SetMeta("morph_delta_scale",new Vector2(.25f,0));
            material.SetShaderParameter("dimensions",new Vector2(8,8));material.SetShaderParameter("morph",1f);material.SetShaderParameter("progress",0f);
            node.Mesh=mesh;node.Material=material;renderer.viewport.Size=new Vector2I(8,8);
            renderer.views["part"]=new Settings { ["node"]=node };
            using var packedProjection=TransformationSplitProjection.ProjectView(renderer,"part",mask);
            Check(packedProjection!=null&&packedProjection.GetPixel(2,4).A>.9f&&packedProjection.GetPixel(0,4).A<.1f&&
                packedProjection.GetPixel(7,4).A<.1f,"Split selection decodes the rendered morph displacement");
            }
            finally
            {
                renderer.views.Clear();
                renderer.Free();
            }
        }
        Vector2 yaw=new(.3f,.8f),size=new(64,64);
        using var perspective=TransformationSplitProjection.Project(mask,source,source,triangles,
            Transform2D.Identity,size,.5f,.5f,new Vector2I(64,64),yaw);
        Vector2I At(Vector2 uv)=>(Vector2I)TransformationRendererOperations.ProjectPivot(uv,size,yaw);
        Check(perspective!=null&&perspective.GetPixelv(At(new Vector2(.2f,.5f))).A>.95f&&
            perspective.GetPixelv(At(new Vector2(.8f,.5f))).A<.05f&&perspective.GetPixel(0,0).A<.05f,
            "Split projection follows the same perspective and source coverage as morph playback");
        using var invalid = TransformationSplitProjection.Project(mask, source, source, new[] { 0, 1, 10 },
            Transform2D.Identity, new Vector2(8, 8), 0, 0, new Vector2I(16, 16));
        Check(invalid == null, "Invalid split correspondence is rejected safely");
        var invalidUv = (Vector2[])source.Clone(); invalidUv[1] = new Vector2(1.2f, 0);
        using var outside = TransformationSplitProjection.Project(mask, invalidUv, source, triangles,
            Transform2D.Identity, new Vector2(8, 8), 0, 0, new Vector2I(16, 16));
        Check(outside == null, "Out-of-range split coordinates are rejected safely");
        int[] foldedTriangles = Enumerable.Range(0, 7).SelectMany(_ => new[] { 0, 1, 3 }).ToArray();
        using var excessive = TransformationSplitProjection.Project(mask, source, source, foldedTriangles,
            Transform2D.Identity, new Vector2(4096, 4096), 0, 0, new Vector2I(4096, 4096));
        Check(excessive == null, "An excessively folded split is refused before rasterization");
        using var session=new KiwiTransformationSession {document=KiwiTransformationImage2D.blank(new Vector2I(8,8))};
        var component=session.document.components[0];var second=component.states[0].copy_state(true);component.states.Add(second);
        component.keys.Add(new KiwiTransformationKey{id="split-start",state_id=component.default_state_id,time=0});
        component.keys.Add(new KiwiTransformationKey{id="split-end",state_id=second.id,time=1});
        session.selected.Add(component.id);session.playhead=.000001;
        using var events=new TransformationComponentEvents();
        component.visible=false;
        Check(events.check_time(session,new[]{component.id},0).Contains("not visible"),
            "Hidden components cannot be captured as split or merge sources");
        component.visible=true;
        session.begin();
        Check(events.check_time(session,new[]{component.id},0).Contains("current edit") && session.pending.Count>0,
            "A transfer cannot consume an unrelated in-progress undo transaction");
        session.cancel();
        component=session.document.components[0];
        string error=events.detach(session,mask);
        Check(error.Contains("exact state",StringComparison.Ordinal)&&session.document.components.Count==1,
            "Detaching pixels rejects even a small in-between morph instead of editing the wrong artwork");
    }

    private void CheckMorph(Image mouth)
    {
        using var a = new KiwiTransformationState { id = ActorData.new_id(), artwork = KiwiImageLayer.create("basic", new Vector2I(160, 120)) };
        var artwork = a.artwork!;
        artwork.rotation = Mathf.DegToRad(170.0);
        artwork.effects.Add(new Settings { ["kind"]="shader",["uniforms"]=new Settings { ["source"]=artwork.texture } });
        artwork.properties["nested_texture_test"]=new Godot.Collections.Array { new Settings { ["image"]=artwork.texture } };
        using var b = a.copy_state(true);
        var copiedEffectTexture=b.artwork!.effects[0]["uniforms"].AsGodotDictionary()["source"].As<Texture2D>();
        var copiedPropertyTexture=b.artwork.properties["nested_texture_test"].AsGodotArray()[0].AsGodotDictionary()["image"].As<Texture2D>();
        Check(copiedEffectTexture==b.artwork.texture&&copiedPropertyTexture==b.artwork.texture&&copiedEffectTexture!=artwork.texture,
            "Duplicating a state isolates nested effect and property textures while preserving aliases");
        using (var replacement = Image.CreateEmpty(160, 120, false, Image.Format.Rgba8))
        {
            replacement.Fill(Colors.Red);
            ((ImageTexture)b.artwork!.texture!).Update(replacement);
            using var originalPixels = artwork.texture!.GetImage();
            Check(originalPixels.GetPixel(0, 0).A == 0 && b.artwork.texture != artwork.texture &&
                b.artwork.paint_base == b.artwork.texture,
                "Duplicated states own their mutable artwork while preserving internal texture aliases");
        }
        b.artwork!.rotation = Mathf.DegToRad(-170.0);
        var middle = Transform(a, b, .5);
        Check(Math.Abs(Math.Abs(middle.Rotation) - Math.PI) < .001, "Rotation follows the shortest angular path");
        Check(Transform(a, b, .5, 1) != middle, "Outgoing keys can specify a full additional turn");
        a.pivot = new Vector2(.2f, .8f);
        Vector2 anchor = a.anchor();
        a.pivot = new Vector2(.8f, .2f);
        Check(artwork.position == Vector2.Zero && a.anchor() != anchor, "Pivot edits leave artwork position intact");
        artwork.properties["basis_x"] = new Vector2(1.2f, .1f);
        artwork.properties["basis_y"] = new Vector2(.2f, .8f);
        artwork.properties["flip_x"] = true;
        Check(Transform(a, a, 0).IsEqualApprox(artwork.local_transform()), "Animation preserves affine transforms and flips");
        Check(Transform(b, a, 1).IsEqualApprox(artwork.local_transform()), "Animation reaches the exact target transform");
        using var startEye = KiwiTransformationExamples.image("eye", .2);
        using var endEye = KiwiTransformationExamples.image("eye", 1);
        var prepared = KiwiTransformationMorph.prepare(startEye, endEye);
        Check(prepared["valid"].AsBool(), "Compatible silhouettes prepare a deformation mesh");
        Check(!prepared["uv_a"].AsVector2Array().SequenceEqual(prepared["uv_b"].AsVector2Array()) && prepared["indices"].AsInt32Array().Length > 6,
            "Morphing contains a cached nonidentity warp");
        using var empty = Image.CreateEmpty(160, 120, false, Image.Format.Rgba8);
        var reveal = KiwiTransformationMorph.prepare(empty, mouth);
        Check(reveal["empty_a"].AsBool() && !reveal["empty_b"].AsBool(), "Empty states are classified for growth and reveal");
        using var complex = (Image)empty.Duplicate();
        complex.FillRect(new Rect2I(10, 10, 20, 20), Colors.Red);
        complex.FillRect(new Rect2I(90, 70, 20, 20), Colors.Blue);
        Check(KiwiTransformationMorph.prepare(complex, mouth).TryGetValue("topology", out var topology) && topology.AsBool(),
            "Disconnected drawings choose signed-distance topology");
        Vector2[] from = { new(.3f, .3f), new(.7f, .7f) };
        Vector2[] to = { new(.2f, .4f), new(.8f, .6f) };
        Check(KiwiTransformationMorph.mapped(from[0], from, to).IsEqualApprox(to[0]), "Artist correspondence points are exact constraints");
        Vector2[] tinyGuides={Vector2.Zero,new Vector2(8e-6f,0)};
        Vector2[] tinyTargets={new Vector2(0,2e-6f),new Vector2(8e-6f,6e-6f)};
        Vector2 tinyMiddle=KiwiTransformationMorph.mapped(new Vector2(4e-6f,0),tinyGuides,tinyTargets);
        Check(tinyMiddle.DistanceTo(new Vector2(4e-6f,4e-6f))<1e-9f,
            "Nearby morph guides blend instead of snapping to the first point");
    }

    private void CheckPersistence(string directory)
    {
        foreach (string title in KiwiTransformationExamples.names())
        {
            using var source = KiwiTransformationExamples.create(title);
            Check(source.validate().Length == 0, "Worked example is valid " + title);
            string path = directory.PathJoin(title + ".tres");
            Check(ResourceSaver.Save(source, path) == Error.Ok, "Native editable example saves " + title);
            using var reopened = ResourceLoader.Load<KiwiTransformationImage2D>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(reopened != null && reopened.validate().Length == 0 && reopened.components.Count == source.components.Count,
                "Reopen preserves components, states and animation " + title);
            if (reopened == null) continue;
            for (int index = 0; index < source.components.Count; index++)
            {
                var expected = source.components[index].states;
                var actual = reopened.components[index].states;
                Check(actual.Count == expected.Count && actual.Zip(expected, (a, b) => Pixels(a).SequenceEqual(Pixels(b))).All(equal => equal),
                    "Reopen preserves exact multicolored artwork " + source.components[index].title);
            }
        }
        using var controls = KiwiTransformationExamples.create("Talking mouth");
        var key = controls.components[0].keys[0];
        key.curve = ActorValueCurve.preset("Smoothstep");
        key.points_a = new Vector2[] { new(.3f, .3f), new(.7f, .7f) };
        key.points_b = new Vector2[] { new(.2f, .4f), new(.8f, .6f) };
        key.points_paired = new byte[] { 1, 0 };
        key.reveal_path = new Vector2[] { new(.2f, .2f), new(.7f, .8f) };
        key.reveal_width = .15;
        key.turns = 2;
        controls.components[0].locked = true;
        controls.components[0].states[2].pivot = new Vector2(.2f, .8f);
        string selectedComponent=controls.components[0].id,selectedState=controls.components[0].states[2].id,selectedKey=key.id;
        controls.workspace_state=new Settings {
            ["selected"]=new[]{selectedComponent},["keys"]=new[]{selectedKey},
            ["states"]=new Settings{[selectedComponent]=selectedState},["time"]=.6,
            ["timeline_x"]=42.0,["timeline_zoom"]=180.0 };
        string file = directory.PathJoin("Controls.res");
        Check(ResourceSaver.Save(controls, file) == Error.Ok, "Binary save preserves custom transitions");
        using var loaded = ResourceLoader.Load<KiwiTransformationImage2D>(file, cacheMode: ResourceLoader.CacheMode.Ignore);
        var restored = loaded.components[0].keys[0];
        Check(restored.points_a.SequenceEqual(key.points_a) && restored.points_b.SequenceEqual(key.points_b) &&
            restored.points_paired.SequenceEqual(key.points_paired) && restored.paired_points_a().SequenceEqual(new[]{key.points_a[0]}) &&
            restored.paired_points_b().SequenceEqual(new[]{key.points_b[0]})
            && restored.reveal_path.SequenceEqual(key.reveal_path) && restored.turns == 2
            && Mathf.IsEqualApprox(restored.reveal_width, .15) && restored.curve != null, "Transition controls survive reopen");
        Check(loaded.components[0].locked && loaded.components[0].states[2].pivot == new Vector2(.2f, .8f),
            "Component locks and per-state pivots survive reopen");
        using(var restoredSession=new KiwiTransformationSession{document=loaded})
        {
            restoredSession.restore_view_state(loaded.workspace_state);
            Check(restoredSession.selected.Count==1&&restoredSession.selected[0]==selectedComponent&&
                restoredSession.selected_keys.Count==1&&restoredSession.selected_keys[0]==selectedKey&&
                restoredSession.active_state()?.id==selectedState&&Math.Abs(restoredSession.playhead-.6)<1e-9&&
                loaded.workspace_state["timeline_x"].AsDouble()==42.0&&loaded.workspace_state["timeline_zoom"].AsDouble()==180.0,
                "Reopening restores animation selection, edited state, playhead, and timeline view");
            string laterKey=loaded.components[0].keys[1].id;
            restoredSession.restore_view_state(new Settings { ["keys"]=new[]{laterKey,"missing",selectedKey,laterKey} });
            Check(restoredSession.selected_keys.Count==2&&restoredSession.selected_keys[0]==laterKey&&
                restoredSession.selected_keys[1]==selectedKey,
                "Restoring multiple selected keys preserves the active key order and ignores invalid duplicates");
            restoredSession.restore_view_state(new Settings{["selected"]=Array.Empty<string>()});
            Check(restoredSession.selected.Count==0,"Reopening preserves an explicitly empty component selection");
            restoredSession.restore_view_state(new Settings{["selected"]=new Godot.Collections.Array()});
            Check(restoredSession.selected.Count==0,"An explicitly empty generic selection is preserved");
            restoredSession.restore_view_state(new Settings{["selected"]=new Godot.Collections.Array {47,"missing"}});
            Check(restoredSession.primary()==loaded.components[0],"Malformed nonempty selection falls back to the first component");
            restoredSession.restore_view_state(new Settings{["selected"]=new[]{"missing","also missing"}});
            Check(restoredSession.primary()==loaded.components[0],"Stale packed selection IDs fall back to an existing component");
            restoredSession.restore_view_state(new Settings{["selected"]=new Godot.Collections.Array {47,"missing",selectedComponent,selectedComponent}});
            Check(restoredSession.selected.Count==1&&restoredSession.primary()?.id==selectedComponent,
                "Mixed valid and invalid selection IDs retain only the valid unique component");
            restoredSession.restore_view_state(new Settings{["selected"]="broken"});
            Check(restoredSession.primary()==loaded.components[0],"Wrong-type selection metadata falls back to an existing component");
            restoredSession.restore_view_state(new Settings());
            Check(restoredSession.selected.Count==1,"Older workspace states without a selection choose a default component");
        }

        using var liveDocument = KiwiTransformationImage2D.blank(new Vector2I(16, 16));
        var template = new KiwiLiveMaterialTemplate { id = "paint-template", label = "Grain", material = new KiwiTextureMaterial() };
        using var materialImage = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
        materialImage.Fill(Colors.White);
        var materialTexture = ImageTexture.CreateFromImage(materialImage);
        template.material.image = materialTexture;
        template.material.mix_mask = materialTexture;
        liveDocument.live_materials.Add(template);
        using var coordinateImage = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
        coordinateImage.Fill(Colors.White);
        var coordinateTexture = ImageTexture.CreateFromImage(coordinateImage);
        liveDocument.components[0].states[0].artwork!.live_paint.Add(new KiwiLivePaintRegion
            { id = "paint-region", template_id = template.id, coverage = coordinateTexture, coordinates = coordinateTexture });
        Check(liveDocument.validate().Length == 0, "A live-painted transformation document validates with its material");
        using (var invalidRegion = liveDocument.snapshot())
        {
            invalidRegion.components[0].states[0].artwork!.live_paint[0].opacity = double.NaN;
            Check(invalidRegion.validate().Any(error => error.Contains("live-paint opacity", StringComparison.Ordinal)),
                "A non-finite live-paint opacity is rejected");
        }
        using (var missingMaterial = liveDocument.snapshot())
        {
            missingMaterial.live_materials.Clear();
            Check(missingMaterial.validate().Any(error => error.Contains("missing material", StringComparison.Ordinal)),
                "A missing live-paint material is reported before saving");
        }
        using var liveSnapshot = liveDocument.snapshot();
        liveSnapshot.live_materials[0].label = "Changed";
        Check(template.label == "Grain" && liveSnapshot.live_materials[0] != template &&
            liveSnapshot.components[0].states[0].artwork!.live_paint[0].template_id == template.id,
            "Snapshots independently preserve live material templates and artwork references");
        var detachedArtwork = liveSnapshot.components[0].states[0].artwork!;
        TransformationResourceOperations.detach_artwork_textures(detachedArtwork);
        Check(detachedArtwork.live_paint[0].coordinates != coordinateTexture &&
            detachedArtwork.live_paint[0].coverage == detachedArtwork.live_paint[0].coordinates,
            "Editing detaches stroke coordinate textures while retaining their aliases");
        using var copySession = new KiwiTransformationSession { document = liveDocument.snapshot() };
        copySession.selected.Add(copySession.document.components[0].id);
        copySession.copy_components();
        materialImage.Fill(Colors.Black);
        materialTexture.Update(materialImage);
        using (var frozenMaterial = copySession.clipboard_live_materials[0].material!.image!.GetImage())
            Check(frozenMaterial.GetPixel(0, 0).R > .9f &&
                copySession.clipboard_live_materials[0].material!.image == copySession.clipboard_live_materials[0].material!.mix_mask,
                "Copied live materials retain their texture pixels and internal aliases");
        using var pasteSession = new KiwiTransformationSession { document = KiwiTransformationImage2D.blank(new Vector2I(16, 16)) };
        pasteSession.paste_components();
        var pasted = pasteSession.primary();
        string pastedMaterialId = pasted?.states[0].artwork?.live_paint[0].template_id ?? "";
        Check(pasteSession.document.live_materials.Count == 1 && pastedMaterialId.Length > 0 && pastedMaterialId != template.id &&
            pasteSession.document.live_materials[0].id == pastedMaterialId,
            "Cross-document component paste copies and remaps live-paint templates");
        pasteSession.undo();
        Check(pasteSession.document.live_materials.Count == 0 && pasteSession.document.components.Count == 1,
            "Undo removes pasted components and their copied templates together");
        copySession.copy_state_to_clipboard();
        pasteSession.selected.Add(pasteSession.document.components[0].id);
        string statePaste = pasteSession.paste_state_from_clipboard();
        var pastedState = pasteSession.active_state();
        string stateMaterialId = pastedState?.artwork?.live_paint[0].template_id ?? "";
        Check(statePaste.Length == 0 && pasteSession.document.components[0].states.Count == 2 &&
            pasteSession.document.live_materials.Count == 1 && stateMaterialId != template.id &&
            stateMaterialId == pasteSession.document.live_materials[0].id,
            "Cross-document state paste copies and remaps live-paint templates");
        pasteSession.undo();
        Check(pasteSession.document.components[0].states.Count == 1 && pasteSession.document.live_materials.Count == 0,
            "Undo removes the pasted state and its copied templates");
        using var splitSession = new KiwiTransformationSession { document = liveDocument.snapshot() };
        splitSession.selected.Add(splitSession.document.components[0].id);
        splitSession.selected_keys.Add("source-key");
        splitSession.pixel_mask=(Image)coordinateImage.Duplicate();
        splitSession.pixel_reference["pixel_selection_owner"]=splitSession.document.components[0].id;
        using var splitEvents = new TransformationComponentEvents();
        string splitError = splitEvents.detach(splitSession, coordinateImage);
        Check(splitError.Length == 0 && splitSession.document.components.Count == 2 &&
            splitSession.document.components[1].states[0].artwork!.live_paint.Count == 1 &&
            splitSession.selected_keys.Count == 0 && splitSession.pixel_mask == null && splitSession.pixel_reference.Count == 0,
            "A live-paint-only selection detaches as editable artwork and clears source selections");
        splitSession.undo();
        Check(splitSession.document.components.Count == 1 && splitSession.selected_keys.Count == 1 &&
            splitSession.pixel_mask != null && splitSession.pixel_reference.Count > 0,
            "Undoing a detach restores the source selections");
        string sourceId = splitSession.document.components[0].id;
        string sampledError = splitEvents.DetachSampled(splitSession, sourceId, 1, coordinateImage, coordinateImage, coordinateImage);
        Check(sampledError.Length == 0 && splitSession.document.components.Count == 2,
            "A captured in-between region becomes an independent component");
        if (sampledError.Length == 0)
        {
            string detachedId = splitSession.document.components[1].id;
            using var rendererOps = new TransformationRendererOperations();
            using var beforeSplit = rendererOps.evaluate_events(splitSession.document, detachedId, .5);
            using var afterSplit = rendererOps.evaluate_events(splitSession.document, detachedId, 1);
            using var maskedSource = rendererOps.evaluate_events(splitSession.document, sourceId, 1);
            Check(!beforeSplit["visible"].AsBool() && afterSplit["visible"].AsBool() &&
                maskedSource["masks"].AsGodotArray().Count == 1,
                "Captured splits scrub backward and forward with their source mask");
            splitSession.copy_components();
            using var targetCopySession = new KiwiTransformationSession { document = KiwiTransformationImage2D.blank(new Vector2I(16, 16)) };
            targetCopySession.paste_components();
            var targetCopy = targetCopySession.primary()!;
            using var copiedBefore = rendererOps.evaluate_events(targetCopySession.document, targetCopy.id, .5);
            using var copiedAfter = rendererOps.evaluate_events(targetCopySession.document, targetCopy.id, 1);
            Check(!copiedBefore["visible"].AsBool() && copiedAfter["visible"].AsBool(),
                "Copying a split child alone retains its appearance time");
            splitSession.selected.Clear(); splitSession.selected.Add(sourceId); splitSession.copy_components();
            using var sourceCopySession = new KiwiTransformationSession { document = KiwiTransformationImage2D.blank(new Vector2I(16, 16)) };
            sourceCopySession.paste_components();
            var sourceCopy = sourceCopySession.primary()!;
            using var sourceBefore = rendererOps.evaluate_events(sourceCopySession.document, sourceCopy.id, .5);
            using var sourceAfter = rendererOps.evaluate_events(sourceCopySession.document, sourceCopy.id, 1);
            Check(sourceBefore["masks"].AsGodotArray().Count == 0 && sourceAfter["masks"].AsGodotArray().Count == 1 &&
                sourceCopySession.document.validate().Length == 0,
                "Copying a split source alone retains its timed removed region");
            string localTransferFile = directory.PathJoin("StandaloneTransfer.res");
            Check(ResourceSaver.Save(sourceCopySession.document, localTransferFile) == Error.Ok,
                "A standalone copied transfer saves with its mask timing");
            using var reopenedTransfer = ResourceLoader.Load<KiwiTransformationImage2D>(localTransferFile, cacheMode: ResourceLoader.CacheMode.Ignore);
            using var reopenedState = reopenedTransfer != null ? rendererOps.evaluate_events(reopenedTransfer, sourceCopy.id, 1) : new Settings();
            Check(reopenedTransfer != null && reopenedTransfer.validate().Length == 0 && reopenedState.ContainsKey("masks") &&
                reopenedState["masks"].AsGodotArray().Count == 1, "A standalone copied transfer retains its mask after reopening");
            splitSession.undo();
            Check(splitSession.document.components.Count == 1, "Captured split can be undone");
        }
        string liveFile = directory.PathJoin("LiveMaterial.res");
        Check(ResourceSaver.Save(liveDocument, liveFile) == Error.Ok, "Live material templates save with the transformation document");
        using var restoredLive = ResourceLoader.Load<KiwiTransformationImage2D>(liveFile, cacheMode: ResourceLoader.CacheMode.Ignore);
        Check(restoredLive != null && restoredLive.live_materials.Count == 1 &&
            restoredLive.live_materials[0].id == template.id &&
            restoredLive.components[0].states[0].artwork!.live_paint[0].template_id == template.id,
            "Reopening retains live material template references");
    }
}
