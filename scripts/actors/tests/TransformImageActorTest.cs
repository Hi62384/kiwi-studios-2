using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class TransformImageActorTest : Node
{
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool condition, string label)
    {
        _checks++;
        if (!condition) _failures++;
        GD.Print(condition ? "PASS " : "FAIL ", label);
    }

    private async Task Settle(int count = 6)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private static KiwiTransformationImage2D Fixture()
    {
        var document = KiwiTransformationImage2D.blank(new Vector2I(160, 120));
        var face = document.components[0];
        face.title = "Face";
        var rest = face.states[0];
        rest.title = "Rest";
        using var image = Image.CreateEmpty(48, 48, false, Image.Format.Rgba8);
        image.FillRect(new Rect2I(8, 8, 32, 32), new Color("ed624e"));
        rest.artwork!.texture = ImageTexture.CreateFromImage(image);
        rest.artwork.position = new Vector2(8, 16);
        rest.artwork.dimensions = new Vector2(48, 48);
        var smile = rest.copy_state(true);
        smile.title = "Smile";
        smile.artwork!.position = new Vector2(96, 24);
        image.Fill(Colors.Transparent);
        for (int y = 0; y < 48; y++)
        for (int x = 0; x < 48; x++)
            if (new Vector2(x - 24, y - 24).Length() < 20) image.SetPixel(x, y, new Color("399ce9"));
        smile.artwork.texture = ImageTexture.CreateFromImage(image);
        face.states.Add(smile);
        KiwiTransformationExamples.key(face, 0, rest, "Auto Morph");
        KiwiTransformationExamples.key(face, 2, smile, "Auto Morph");
        var detail = KiwiTransformationImage2D.make_component(document.canvas_size, "Detail");
        using var dot = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
        dot.Fill(new Color("5ce19b"));
        var first = detail.states[0];
        first.artwork!.texture = ImageTexture.CreateFromImage(dot);
        first.artwork.position = new Vector2(12, 96);
        first.artwork.dimensions = new Vector2(8, 8);
        var raised = first.copy_state(true);
        raised.title = "Raised";
        raised.artwork!.position = new Vector2(12, 76);
        detail.states.Add(raised);
        document.components.Add(detail);
        return document;
    }

    private static float CentroidX(Image image)
    {
        float sum = 0, coverage = 0;
        for (int y = 0; y < image.GetHeight(); y++)
        for (int x = 0; x < image.GetWidth(); x++)
        {
            var pixel = image.GetPixel(x, y);
            if (pixel.A <= 0.1 || pixel.G >= 0.7) continue;
            sum += x * pixel.A;
            coverage += pixel.A;
        }
        return sum / Math.Max(0.001f, coverage);
    }

    private async void Run()
    {
        var root = GetTree().Root;
        root.Size = new Vector2I(1440, 1000);
        root.GuiEmbedSubwindows = true;
        string folder = ProjectSettings.GlobalizePath($"user://transform_actor_{ActorData.new_id()}");
        string projectPath = folder.PathJoin(".proj/Project.tres");
        string asset = folder.PathJoin("Face.tres");
        string rapidAsset = folder.PathJoin("Rapid update.tres");
        string scenePath = folder.PathJoin("Morph Scene.tres");
        DirAccess.MakeDirRecursiveAbsolute(folder.PathJoin(".proj/.trash"));
        using var project = Project.create("Transformation actor verification");
        var main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
        try
        {
            Check(ResourceSaver.Save(project, projectPath) == Error.Ok, "Isolated project saves");
            project.TakeOverPath(projectPath);
            StaticData.set_loaded_project(project);
            using var document = Fixture();
            var face = document.components[0];
            var detail = document.components[1];
            string rest = face.states[0].id, smile = face.states[1].id, raised = detail.states[1].id;
            Check(document.validate().Length == 0 && ResourceSaver.Save(document, asset) == Error.Ok, "Valid multi-component transformation asset saves");
            AddChild(main);
            await Settle(10);
            var tabs = (ActorSceneTabs)GetTree().GetFirstNodeInGroup("actor_scene_tabs");
            var editor = (ActorTimelineEditor)tabs.timeline!;
            var model = editor.model;
            var inspector = editor.inspector!;
            var definition = editor.registry.get_definition("transform_image_2d")!;
            Check(definition?.category == "Media" && ActorFileImport.type_for_path(asset) == new StringName("transform_image_2d"),
                "Transformation assets are in the media catalog and can be dragged to the timeline");
            var clip = model.create_actor(definition!, 0, ActorFileImport.values_for_path(asset, editor.registry))!;
            string actorId = clip.actor_id;
            ActorData Actor() => editor.model.actor_for_id(actorId)!;
            using (var rapidDocument = document.snapshot())
            using (var rapidActor = Actor().copy_actor())
            using (var assetCache = new Settings())
            using (var operations = new ActorTransformationStateOperations())
            {
                rapidActor.values[new StringName("transformation")] = rapidAsset;
                Check(ResourceSaver.Save(rapidDocument, rapidAsset) == Error.Ok, "Rapid-update fixture saves");
                var timestampBase = new DateTime(DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc);
                System.IO.File.SetLastWriteTimeUtc(rapidAsset, timestampBase.AddMilliseconds(100));
                using var initial = operations.load_asset(assetCache, rapidActor);
                var initialDocument = initial["document"].As<KiwiTransformationImage2D>();
                rapidDocument.duration = 7;
                Check(ResourceSaver.Save(rapidDocument, rapidAsset) == Error.Ok, "Rapid-update fixture resaves");
                System.IO.File.SetLastWriteTimeUtc(rapidAsset, timestampBase.AddMilliseconds(200));
                foreach (var raw in assetCache.Values) raw.AsGodotDictionary()["checked"] = 0L;
                using var reloaded = operations.load_asset(assetCache, rapidActor);
                Check(initialDocument != null && reloaded["document"].As<KiwiTransformationImage2D>() is { duration: 7 },
                    "Scene reloads a transformation asset changed twice within one second");
            }
            ActorTransformImage2DRuntime Runtime(ActorClip item) => (ActorTransformImage2DRuntime)editor._runtime_for_clip(item.id)!;
            KiwiTransformationRenderer Renderer(ActorClip item) => (KiwiTransformationRenderer)Runtime(item).renderer;
            KiwiTransformationImage2D Document(ActorClip item) => ((KiwiTransformationSession)Runtime(item).session).document;
            Settings Choices(ActorData item) => item.values[new StringName("component_states")].AsGodotDictionary();
            void Seek(double time)
            {
                editor.canvas!.playhead = time;
                editor._evaluate_runtimes();
                editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            }
            async Task<float> Sample(double time)
            {
                Seek(time);
                await Settle();
                var renderer = Renderer(clip);
                ulong deadline = Time.GetTicksMsec() + 20000;
                while ((renderer.cache.worker != null || renderer.cache.requests.Count > 0) && Time.GetTicksMsec() < deadline) await Settle(1);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var image = renderer.texture().GetImage();
                return CentroidX(image);
            }
            await Settle();
            Check(Runtime(clip).active && Mathf.IsEqualApprox(clip.duration, document.duration), "Actor starts with normal 2D handles and the asset duration");
            Check(Runtime(clip).bounds().Size == new Vector2(640, 360), "Actor bounds are editable");
            Check(Renderer(clip).viewport.World2D != Runtime(clip).GetViewport().World2D, "Morphs use an isolated 2D world");
            Check(Renderer(clip).views.Count == 2 && Renderer(clip).viewport.Size == new Vector2I(160, 120), "Both components render at the native canvas size");
            var sceneDocument=Document(clip);
            var sceneFace=sceneDocument.components.First(component=>component.id==face.id);
            var sceneArt=sceneFace.states.First(state=>state.id==rest).artwork!;
            bool hadYaw=sceneArt.properties.TryGetValue("yaw_left_right",out var oldYaw);
            sceneArt.properties["yaw_left_right"]=30.0;
            Seek(0);await Settle();
            var sceneNode=Renderer(clip).views[face.id].AsGodotDictionary()["node"].As<MeshInstance2D>();
            var sceneYaw=((ShaderMaterial)sceneNode.Material).GetShaderParameter("yaw").AsVector2();
            Check(Math.Abs(sceneYaw.Y-Mathf.DegToRad(30))<.0001,"Scene transformation actors apply the state's perspective rotation");
            if(hadYaw)sceneArt.properties["yaw_left_right"]=oldYaw;else sceneArt.properties.Remove("yaw_left_right");
            var property = definition!.find_property("transformation")!;
            Check(inspector._file_path_allowed(asset, property) && !inspector._file_path_allowed(projectPath, property),
                "The actor inspector accepts transformation files and rejects unrelated resources");
            OptionButton Selector(KiwiTransformationComponent item) =>
                (OptionButton)inspector.fields.FindChild("TransformationState_" + item.id, true, false);
            var selector = Selector(face);
            Check(selector.ItemCount == 2 && selector.GetItemText(1) == "Smile" && Selector(detail) != null,
                "Each component has a named state selector");
            using (var updatedAsset = document.snapshot())
            {
                var changedFace = updatedAsset.components[0];
                var extraState = changedFace.states[0].copy_state(true);
                extraState.title = "External state";
                changedFace.states.Add(extraState);
                var laterStamp = System.IO.File.GetLastWriteTimeUtc(asset).AddSeconds(2);
                Check(ResourceSaver.Save(updatedAsset, asset) == Error.Ok, "External state update saves");
                System.IO.File.SetLastWriteTimeUtc(asset, laterStamp);
                foreach (var raw in ActorTransformationStates.Assets.Values) raw.AsGodotDictionary()["checked"] = 0L;
                model.EmitSignal(ActorTimeline.SignalName.changed);
                await Settle();
                selector = Selector(face);
                Check(selector.ItemCount == 3 && selector.GetItemText(2) == "External state",
                    "Inspector refreshes state choices after an external asset update");
            }
            Check(ResourceSaver.Save(document, asset) == Error.Ok, "Original fixture asset is restored");
            ActorTransformationStates.invalidate(asset);
            model.EmitSignal(ActorTimeline.SignalName.changed);
            await Settle();
            selector = Selector(face);
            Check(selector.GetGlobalRect().End.X <= inspector.GetGlobalRect().End.X + 1, "State controls fit within the inspector");
            selector.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
            await Settle();
            Check(Choices(Actor())[face.id].AsString() == smile && face.default_state_id == rest, "Selecting a state edits only the scene actor");
            model.undo();
            await Settle();
            Check(ActorTransformationStates.current(Actor(), face, 0) == rest, "State edits undo");
            model.redo();
            await Settle();
            Check(ActorTransformationStates.current(Actor(), face, 0) == smile, "State edits redo");
            model.undo();
            await Settle();
            string[] path = ActorTransformationStates.path_for(face.id);
            ActorAnimationTrack Track() => Actor().animation_track(path)!;
            var diamond = (Button)inspector.fields.FindChild("state_" + face.id + "_keyframe", true, false);
            diamond.ButtonPressed = true;
            diamond.EmitSignal(Button.SignalName.Pressed);
            await Settle();
            Check(Track().keys.Count == 1 && Track().keys[0].value.AsString() == rest, "Inspector diamond inserts a state keyframe");
            Check(Track().label == "States / Face" && model.overlay_path.SequenceEqual(path), "State tracks have readable names and display on the actor");
            Seek(2);
            Selector(face).EmitSignal(OptionButton.SignalName.ItemSelected, 1);
            await Settle();
            Check(Track().keys.Count == 2 && Track().keys[1].time == 2 && Track().keys[0].interpolation == ActorKeyframe.Interpolation.LINEAR,
                "Editing a keyed state adds a continuous morph key at the playhead");
            Seek(1);
            await Settle();
            var samples = ActorTransformationStates.samples(Actor(), Document(clip), 1, ActorAnimation.sampled_values(Actor(), 1));
            var sample = samples[face.id].AsGodotDictionary();
            Check(sample["a"].As<KiwiTransformationState>().id == rest && sample["b"].As<KiwiTransformationState>().id == smile &&
                Mathf.IsEqualApprox(sample["t"].AsDouble(), 0.5), "Sampling preserves both state endpoints and progress");
            Check(Track().sample(1).AsString() == rest, "State references never interpolate into partial text IDs");
            float center = await Sample(1);
            Check(center is > 55 and < 100, $"Intermediate morph moves the artwork through both poses ({center:F1})");
            Check(await Sample(0) < 45 && await Sample(2) > 105, "Seeking restores both endpoint drawings");

            var panel = editor.keyframe_editor!;
            void SelectKey(params string[] keys)
            {
                panel._actor = Actor();
                panel.lanes!.selected_keys = new(keys);
                panel._details_signature = "";
                panel._build_details();
            }
            SelectKey(Track().keys[0].id);
            var state = panel.details!.FindChild("KeyframeTransformationState", true, false) as OptionButton;
            Check(state?.GetItemText(0) == "Rest", "Keyframe details expose named state choices");
            using var curve = new Curve();
            curve.AddPoint(Vector2.Zero);
            curve.AddPoint(new Vector2(0.5f, 0.1f));
            curve.AddPoint(Vector2.One);
            panel._change_keys(Track().keys[0].id, new Settings { ["value_curve"] = curve });
            double Weight(ActorAnimationTrack track) => track.transition_at(1)["weight"].AsDouble();
            bool Eased(ActorAnimationTrack track) => Math.Abs(Weight(track) - 0.1) < 0.0001;
            Check(Eased(Track()), $"A value curve eases the outgoing morph ({Weight(Track()):F5})");
            model.undo();
            Check(Mathf.IsEqualApprox(Weight(Track()), 0.5), "Morph timing curve undo restores linear timing");
            model.redo();
            Check(Eased(Track()), $"Morph timing curve redo restores eased timing ({Weight(Track()):F5})");
            using var stepped = Track().copy_track();
            stepped.keys[0].interpolation = ActorKeyframe.Interpolation.STEP;
            Check(Mathf.IsZeroApprox(Weight(stepped)) && stepped.sample(2).AsString() == smile, "Step holds until the exact target key");
            Check(Track().transition_at(-1)["from"].AsString() == rest && Track().transition_at(20)["from"].AsString() == smile,
                "Sampling clamps on both ends of the keyed interval");
            using (var closeStates = new ActorAnimationTrack { path = new[] { "component_states", face.id } })
            using (var closeValues = new ActorAnimationTrack { path = new[] { "opacity" } })
            {
                closeStates.keys.Add(new ActorKeyframe { time = 1, value = rest });
                closeStates.keys.Add(new ActorKeyframe { time = 1.0000004, value = smile });
                closeValues.keys.Add(new ActorKeyframe { time = 1, value = 0.0 });
                closeValues.keys.Add(new ActorKeyframe { time = 1.0000004, value = 1.0 });
                Check(Math.Abs(closeStates.transition_at(1.0000002)["weight"].AsDouble() - .5) < .0001 &&
                    Math.Abs(closeValues.sample(1.0000002).AsDouble() - .5) < .0001,
                    "Closely spaced scene keys interpolate across their actual interval");
                Check(closeStates.key_at(1.0000004) == closeStates.keys[1] && closeValues.key_at(1) == closeValues.keys[0],
                    "Editing closely spaced scene keys targets the nearest key");
                Check(closeValues.sample(double.NaN).AsDouble() == 0 && closeStates.key_at(double.NaN) == null,
                    "Invalid scene time does not produce a non-finite animated value or select a key");
            }
            using (var textTrack = new ActorAnimationTrack { path = new[] { "text" } })
            {
                textTrack.keys.Add(new ActorKeyframe { time = 0, value = "AB", interpolation = ActorKeyframe.Interpolation.STEP });
                textTrack.keys.Add(new ActorKeyframe { time = 1, value = "ABCDEF" });
                Check(textTrack.sample(.5).AsString() == "AB" && textTrack.sample(1).AsString() == "ABCDEF",
                    "Step interpolation holds text until the next key");
            }
            ActorTransformationStates.choose(model, Actor(), detail, raised);
            Check(Choices(Actor())[detail.id].AsString() == raised && Track().keys.Count == 2, "Per-component state changes preserve other tracks");
            using var copied = Actor().copy_actor();
            Check(copied.animation_track(path)?.keys.Count == 2 && Choices(copied)[detail.id].AsString() == raised, "Duplicate keeps independent state choices and morph tracks");
            using var capture = editor.capture_scene_data();
            Check(ResourceSaver.Save(capture, scenePath) == Error.Ok, "Scene saves transformation actor and keyframes");
            using var loaded = ResourceLoader.Load<ActorSceneData>(scenePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            var loadedActor = loaded.actors.Single(item => item.id == actorId);
            Check(loadedActor.animation_track(path)?.keys.Count == 2 && Choices(loadedActor)[detail.id].AsString() == raised &&
                Eased(loadedActor.animation_track(path)!), "Scene reopen preserves state IDs, tracks and custom easing");
            int originalTab = tabs._active_index;
            tabs.new_scene();
            await Settle();
            tabs._capture_current();
            tabs._open_index(originalTab);
            await Settle();
            model = editor.model;
            Check(Track().keys.Count == 2 && Runtime(clip) != null, "Scene tab restores the actor and its morph keys");
            var previous = Document(clip);
            face.states[1].title = "Changed externally";
            ResourceSaver.Save(document, asset);
            ActorTransformationStates.invalidate(asset);
            model.EmitSignal(ActorTimeline.SignalName.changed);
            await Settle();
            Check(Document(clip) != previous && Document(clip).components[0].states[1].title == "Changed externally",
                "Saving an asset refreshes the actor document");
            Check(Selector(face).GetItemText(1) == "Changed externally", "Reload refreshes labels in the inspector");
            model.edit_property(Actor(), definition, "transformation", "");
            await Settle();
            Check(Runtime(clip).visual.texture == null, "Clearing the source removes the image safely");
            model.undo();
            await Settle();
            Check(Runtime(clip).visual.texture != null, "Undo restores the image source");

            ActorClip Add(bool embedded) => model.create_actor(definition, 4, new Settings
            {
                [new StringName("transformation")] = asset, [new StringName("play_asset_animation")] = embedded
            })!;
            var embeddedClip = Add(true);
            var animated = model.selected_actor()!;
            using (var unordered = face.copy_component())
            {
                var firstKey=unordered.keys[0];
                unordered.keys.RemoveAt(0);
                unordered.keys.Add(firstKey);
                Check(ActorTransformationStates.current(animated, unordered, -1) == rest &&
                    ActorTransformationStates.current(animated, unordered, 2.1) == smile,
                    "The scene inspector finds the current asset state even when keys are stored out of order");
                var duplicate=unordered.keys.First(key=>key.time==firstKey.time);
                unordered.keys.Add(new KiwiTransformationKey {time=duplicate.time,state_id="temporary-duplicate"});
                Check(ActorTransformationStateOperations.AssetStateAt(unordered,duplicate.time)==duplicate.state_id,
                    "The scene inspector and renderer choose the same first key at a temporary duplicate time");
            }
            double Progress()
            {
                var view = Renderer(embeddedClip).views[face.id].AsGodotDictionary();
                return view["node"].As<CanvasItem>().Material!.Get("shader_parameter/progress").AsDouble();
            }
            Seek(5);
            await Settle();
            Check(Mathf.IsEqualApprox(Progress(), 0.5) && ActorTransformationStates.current(animated, face, 2.1) == smile,
                "Asset animation drives embedded morph progress and the state inspector");
            Seek(20);
            var retained = Document(embeddedClip);
            inspector.refresh();
            await Settle();
            Check(Document(embeddedClip) == retained && ActorTransformationStates.load_asset(animated)["document"].AsGodotObject() == retained,
                "Inactive actors reuse their asset document");
            Seek(5);
            ActorTransformationStates.choose(model, animated, face, rest);
            Seek(6.1);
            await Settle();
            Check(Choices(animated)[face.id].AsString() == rest && Mathf.IsZeroApprox(Progress()), "Choosing a state explicitly holds it against embedded animation");
            var reset = Choices(animated).Duplicate();
            reset.Remove(face.id);
            model.edit_property(animated, definition, "component_states", reset);
            await Settle();
            var insert = (Button)inspector.fields.FindChild("state_" + face.id + "_insert_keyframe", true, false);
            insert.EmitSignal(Button.SignalName.Pressed);
            await Settle();
            Check(animated.animation_track(path)?.keys[0].value.AsString() == smile, "Adding a key captures the displayed embedded state");
            var second = Add(false);
            var secondActor = model.selected_actor()!;
            model.select(embeddedClip.id);
            model.select(second.id, true);
            ActorTransformationStates.choose(model, secondActor, detail, raised);
            Check(Choices(animated)[detail.id].AsString() == raised && Choices(secondActor)[detail.id].AsString() == raised,
                "Multi-actor state editing updates actors that share the source");
            model.undo();
            Check(!Choices(animated).ContainsKey(detail.id) && !Choices(secondActor).ContainsKey(detail.id), "One undo restores all batched actor states");
            model.redo();
            Check(Choices(animated)[detail.id].AsString() == raised && Choices(secondActor)[detail.id].AsString() == raised, "Multi-actor state edits redo together");

            var source = ActorTransformationStates.load_asset(Actor())["document"].As<KiwiTransformationImage2D>();
            var combined = ActorTransformationStates.samples(Actor(), source, 1, ActorAnimation.sampled_values(Actor(), 1));
            Check(combined[detail.id].AsGodotDictionary()["a"].As<KiwiTransformationState>().id == raised &&
                combined[face.id].AsGodotDictionary()["b"].As<KiwiTransformationState>().id == smile,
                "Components retain independent held states and morphs");
            using var alternate = source.snapshot();
            var guided = alternate.components[0];
            guided.keys[0].mode = "Guided Morph";
            guided.keys[0].points_a = new[] { new Vector2(0.2f, 0.3f) };
            guided.keys[0].points_b = new[] { new Vector2(0.6f, 0.7f) };
            KiwiTransformationKey Guidance(ActorData value)
                => ActorTransformationStates.samples(value, alternate, 1, ActorAnimation.sampled_values(value, 1))[face.id].AsGodotDictionary()["key"].As<KiwiTransformationKey>();
            Check(Guidance(Actor()).points_a.Length == 1, "Matching endpoints retain authored guidance");
            var repeated = KiwiTransformationExamples.key(guided, 3, guided.states[0], "Guided Morph");
            repeated.points_a = new[] { new Vector2(.8f, .2f) };
            repeated.points_b = new[] { new Vector2(.7f, .6f) };
            KiwiTransformationExamples.key(guided, 5, guided.states[1], "Auto Morph");
            alternate.duration = 6;
            using (var repeatActor = Actor().copy_actor())
            {
                var repeatedTrack = repeatActor.animation_track(path)!;
                repeatedTrack.keys[0].time = 3;
                repeatedTrack.keys[1].time = 5;
                var late = ActorTransformationStates.samples(repeatActor, alternate, 4.9,
                    ActorAnimation.sampled_values(repeatActor, 4.9))[face.id].AsGodotDictionary()["key"].As<KiwiTransformationKey>();
                Check(late.points_a.Length == 1 && late.points_a[0].IsEqualApprox(new Vector2(.8f, .2f)),
                    "Repeated state pairs use guidance from the matching authored transition");
            }
            var third = guided.states[1].copy_state(true);
            third.title = "Alternate";
            guided.states.Add(third);
            using var alternateActor = Actor().copy_actor();
            alternateActor.animation_track(path)!.keys[1].value = third.id;
            Check(Guidance(alternateActor).points_a.Length == 0 && Guidance(alternateActor).mode == "Auto Morph", "Different state pairs discard incompatible guidance");
            model.select(clip.id);
            Seek(1);
            string[] detailPath = ActorTransformationStates.path_for(detail.id);
            model.add_keyframe(Actor(), detailPath, "States / Detail", raised);
            var detailKey = Actor().animation_track(detailPath)!.keys[0];
            SelectKey(Track().keys[0].id, detailKey.id);
            panel._change_keys(Track().keys[0].id, new Settings { ["value"] = smile });
            Check(detailKey.value.AsString() == raised, "Multi-key editing skips states that belong to another component");
            model.undo();
            await Settle();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var snapshot = root.GetTexture().GetImage();
            Check(TransformationTestScreenshots.Save(snapshot,"transform_image_actor_full_application.png") == Error.Ok, "Full application morph preview renders");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            if (main.IsInsideTree()) main.QueueFree();
            else main.Free();
            await Settle(8);
            StaticData.set_loaded_project(null);
            DirAccess.RemoveAbsolute(asset);
            DirAccess.RemoveAbsolute(rapidAsset);
            DirAccess.RemoveAbsolute(scenePath);
        }
        GD.Print($"TRANSFORM_IMAGE_ACTOR checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }
}
