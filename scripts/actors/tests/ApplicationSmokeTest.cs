using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class ApplicationSmokeTest : Node
{
    [Export(PropertyHint.Enum, "Workspace Handoff,Actor Runtime,Environment Thumbnails")] public int Suite { get; set; }
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Frames(int count = 1)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async void Run()
    {
        try
        {
            switch (Suite)
            {
                case 0: await Application(); break;
                case 1: Actor(); break;
                case 2: await EnvironmentThumbnails(); break;
                default: throw new InvalidOperationException("Unknown application fixture.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        // Disposal can release native containers holding another generation of resources.
        // Drain those references while the renderer and managed bridge are still alive.
        for (int pass = 0; pass < 3; pass++)
        {
            await Frames(2);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"APPLICATION_SMOKE suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task Screenshot(string name)
    {
        if (DisplayServer.GetName() == "headless") return;
        await Frames();
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        const string directory = "user://handoff_screenshots";
        DirAccess.MakeDirRecursiveAbsolute(directory);
        using var image = GetTree().Root.GetTexture().GetImage();
        Check(image.SavePng(directory.PathJoin($"{name}.png")) == Error.Ok, $"Renders {name}");
    }

    private async Task Application()
    {
        var window = GetTree().Root;
        window.Size = new Vector2I(1440, 1000);
        window.GuiEmbedSubwindows = true;
        string path = ProjectSettings.GlobalizePath($"user://handoff_project_{ActorData.new_id()}/.proj/Project.tres");
        DirAccess.MakeDirRecursiveAbsolute(path.GetBaseDir().PathJoin(".trash"));
        using var project = Project.create("Handoff verification");
        Check(ResourceSaver.Save(project, path) == Error.Ok, "Test project saves in isolation");
        project.TakeOverPath(path);
        StaticData.set_loaded_project(project);
        var main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
        AddChild(main);
        var histories = new System.Collections.Generic.List<ulong>();
        try
        {
            await Frames(10);
            var tabs = GetTree().GetFirstNodeInGroup("actor_scene_tabs") as ActorSceneTabs;
            Check(tabs?.timeline is ActorTimelineEditor && tabs.documents.Count > 0, "The full application initializes scene tabs");
            if (tabs?.timeline is not ActorTimelineEditor timeline) return;
            histories.Add(timeline.model.history.GetInstanceId());
            await Screenshot("scene_workspace");

            var audio = (KiwiAudioWorkspace)tabs.audio_workspace!;
            ulong emptySessionHistory = audio.session.history.GetInstanceId();
            tabs.new_audio();
            await Frames();
            Check(audio.Visible && tabs.scene_workspace?.Visible == false, "Application opens an independent Audio tab");
            Check(!IsInstanceIdValid(emptySessionHistory), "Opening the first Audio tab frees the unused starter undo history");
            histories.Add(audio.session.history.GetInstanceId());
            histories.Add(audio.playback.model.history.GetInstanceId());
            using var source = KiwiAudioSourceCache.to_wav(Enumerable.Repeat(new Vector2(0.1f, 0.1f), 4800).ToArray(), 48000, true);
            audio.session.insert_source(source, 0, audio.session.selected_track, "Fixture");
            audio.modulation_matrix_dialog();
            await Frames();
            foreach (Window child in audio.GetChildren().OfType<Window>()) child.QueueFree();
            await Screenshot("audio_workspace");
            int firstAudioTab = tabs.CurrentTab;
            ulong firstAudioHistory = audio.session.history.GetInstanceId();
            tabs.new_audio();
            await Frames();
            Check(IsInstanceIdValid(firstAudioHistory) && audio.session.history.GetInstanceId() != firstAudioHistory,
                "Switching Audio tabs preserves the inactive tab's undo history");
            tabs.close_scene(firstAudioTab, true);
            await Frames();
            Check(!IsInstanceIdValid(firstAudioHistory), "Closing an inactive Audio tab frees its undo history");
            histories.Add(audio.session.history.GetInstanceId());

            tabs.new_shader();
            await Frames(8);
            Check(tabs.shader_workspace?.Visible == true && !audio.Visible, "Application switches to an independent Shader tab");
            await Screenshot("shader_workspace");
            var catalog = ShaderSampleCatalog.get_entries();
            Check(catalog.Count == 162 && ShaderSampleCatalog.get_code(catalog[0]).Contains("shader_type", StringComparison.Ordinal),
                "The complete native shader catalog is available");

            tabs.new_image();
            await Frames(4);
            Check(tabs.image_workspace?.Visible == true && tabs.shader_workspace?.Visible == false, "Application switches to an independent Image tab");
            await Screenshot("image_workspace");

            tabs._capture_current();
            tabs._open_index(0);
            await Frames(3);
            Check(tabs.scene_workspace?.Visible == true && tabs.image_workspace?.Visible == false, "Returning to the scene restores workspace isolation");
            var returned = (ActorTimelineEditor)tabs.timeline!;
            histories.Add(returned.model.history.GetInstanceId());
            await FootageHandoff(tabs, returned, path.GetBaseDir().GetBaseDir());
            project.actor_inspector_state.set_scroll("save-on-close-fixture", 42);
            returned._schedule_ui_state_save();
        }
        finally
        {
            main.QueueFree();
            await Frames(2);
            StaticData.set_loaded_project(null);
        }

        using var persisted = ResourceLoader.Load<Project>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
        Check(persisted?.actor_inspector_state.scroll_for("save-on-close-fixture") == 42, "Closing flushes pending actor inspector state to the original project");
        foreach (ulong id in histories)
            Check(!IsInstanceIdValid(id), $"Workspace releases owned undo history {id}");
    }

    private async Task FootageHandoff(ActorSceneTabs tabs, ActorTimelineEditor timeline, string project)
    {
        string encoder = ActorVideo.executable("ffmpeg");
        if (encoder.Length == 0) return;
        string footage = project.PathJoin("footage_fixture.mp4");
        try
        {
            using var diagnostics = new Godot.Collections.Array();
            int result = OS.Execute(encoder, new[]
            {
                "-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=c=blue:s=96x64:r=8:d=1",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", footage
            }, diagnostics);
            if (result != 0) throw new InvalidOperationException("Could not create footage workspace fixture.");
            var clip = timeline.model.create_actor(timeline.registry.get_definition("video_2d")!, .25,
                new Settings { [new StringName("video")] = footage })!;
            clip.source_offset = .125;
            clip.duration = .45;
            clip.playback_speed = 1.5;
            var original = timeline.model.actor_for_id(clip.actor_id)!;
            string originalScene = tabs.documents[0]["id"].AsString();
            bool opened = tabs.open_video_footage(original);
            await Frames(3);
            var workspace = (CompositingWorkspace)tabs.compositing_workspace!;
            var footageLayer = ((CompositingDocument)workspace.document).layers.OfType<CompositeLayer>()
                .SingleOrDefault(layer => layer.kind == (int)CompositeLayer.Kind.Video);
            Check(opened && workspace.Visible && Near(workspace.document.Get("duration").AsDouble(), .45)
                && footageLayer?.source_path == footage && Near(footageLayer.source_time_offset, .125)
                && Near(footageLayer.playback_speed, 1.5), "The video actor opens a dedicated editable footage tab with source timing");
            int count = tabs.documents.Count;
            tabs._capture_current();
            tabs._open_index(0);
            tabs.open_video_footage(original);
            Check(tabs.documents.Count == count, "Reopening the same actor finds its current footage tab");
            using var tracking = new MotionTrackingDocument { footage = footage, source_scene_id = originalScene, linked_actor_id = original.id };
            tracking.camera_samples.Add(new Settings { ["time"] = .25, ["pose"] = Transform3D.Identity });
            tracking.reconstructed_points.Add(new Settings { ["title"] = "Static mark", ["position"] = new Vector3(1, 2, -3) });
            tabs._tracking_to_scene(tracking, "::points::");
            var root = timeline.model.actors.FirstOrDefault(actor => actor.display_name == "Reconstructed Points");
            var mark = timeline.model.actors.FirstOrDefault(actor => actor.display_name == "Static mark");
            Check(root != null && mark != null && mark.parent_id == root.id && mark.get_value("position").AsVector3() == new Vector3(1, 2, -3),
                "The actual Scene workspace receives reconstructed 3D points as a grouped hierarchy");
            timeline.model.undo();
            Check(!timeline.model.actors.Any(actor => actor.display_name is "Reconstructed Points" or "Static mark"),
                "Adding a reconstructed point hierarchy is one undo action");
            Check(tabs.open_video_tracking(original), "The video opens its linked tracking workspace for shadow matching");
            await Frames(3);
            var tracker = tabs.tracking_workspace!;
            var shot = tracker.document;
            shot.cursor = .25;
            shot.camera_fov = 54;
            shot.camera_aspect = 1.5;
            var viewPosition = new Vector3(0, 4, 5);
            var shadowCamera = new Transform3D(Basis.LookingAt(-viewPosition, Vector3.Up), viewPosition);
            shot.camera_samples.Add(new Settings { ["time"] = .25, ["pose"] = shadowCamera });
            var intrinsics = new FootageCameraCalibration.Intrinsics(shot.camera_fov, shot.camera_aspect, shot.camera_principal);
            var foot = new Vector3(-.4f, 0, 0);
            var shadow = new Vector3(1.5f, 0, -1.1f);
            foreach (var (label, position) in new[] { ("Object base", foot), ("Shadow tip", shadow) })
                shot.tracks.Add(new Settings { ["id"] = label, ["title"] = label, ["times"] = new[] { .25 },
                    ["points"] = new[] { FootageCameraCalibration.Project(intrinsics, shadowCamera, position) }, ["flags"] = new[] { 0 } });
            var towardLight = (foot + Vector3.Up - shadow).Normalized();
            var warmLight = new Color("fff0d7");
            tracker.FindChildren("*", "Button", true, false).OfType<Button>()
                .Single(button => button.Text == "Match Light to Shadow…").EmitSignal(BaseButton.SignalName.Pressed);
            var matchDialog = tracker.GetNode<ConfirmationDialog>("ShadowLightMatch");
            Check(!matchDialog.GetOkButton().Disabled, "The shadow-match dialog reads both visible observations");
            ((ColorPickerButton)matchDialog.FindChild("LightTint", true, false)!).Color = warmLight;
            ((SpinBox)matchDialog.FindChild("LightEnergy", true, false)!).Value = 2.3;
            matchDialog.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
            var light = timeline.model.actors.FirstOrDefault(actor => actor.display_name == "Matched Shadow Light");
            var lightClip = light == null ? null : timeline.model.clip_for_actor_id(light.id);
            var canvas = timeline.canvas!;
            var earlier = canvas.Get("playhead");
            canvas.Set("playhead", .35);
            timeline._evaluate_runtimes();
            Check(lightClip != null && Near(lightClip.start_time, clip.start_time) && Near(lightClip.duration, clip.duration) &&
                timeline._runtime_for_clip(lightClip.id)?.Get("content").AsGodotObject() is DirectionalLight3D matched &&
                matched.GlobalBasis.Z.Normalized().DistanceTo(towardLight) < .001f &&
                matched.LightColor.IsEqualApprox(warmLight) && Math.Abs(matched.LightEnergy - 2.3) < .001 && matched.ShadowEnabled,
                "Shadow matching hands off an editable native light at the footage clip's timing");
            canvas.Set("playhead", earlier);
            timeline.model.undo();
            Check(!timeline.model.actors.Any(actor => actor.display_name == "Matched Shadow Light"),
                "The matched light handoff is a single undoable scene edit");
            tracking.camera_principal = new Vector2(.4f, .55f);
            var cameraPose = new Transform3D(Basis.FromEuler(new Vector3(.17f, -.42f, .08f)), new Vector3(1, 2, -3));
            // A trimmed clip needs a genuine solved pose at its start. Do not
            // require the handoff to invent a pose before the solved range.
            tracking.camera_samples.Insert(0, new Settings { ["time"] = .125, ["pose"] = Transform3D.Identity });
            tracking.camera_samples.Add(new Settings { ["time"] = .5, ["pose"] = cameraPose });
            tabs._tracking_to_scene(tracking, "::camera::");
            var camera = timeline.model.actors.FirstOrDefault(actor => actor.display_name == "Calibrated Camera");
            var cameraKeys = camera?.animation_track(new[] { "position" })?.keys;
            Check(camera != null && cameraKeys?.Count == 3 &&
                Near(cameraKeys[0].time, 0) && Near(cameraKeys[1].time, (.25 - .125) / 1.5) &&
                Near(cameraKeys[2].time, (.5 - .125) / 1.5) &&
                cameraKeys[0].value.AsVector3().IsZeroApprox() &&
                camera.get_value("lens_center").AsVector2().IsEqualApprox(tracking.camera_principal),
                "Calibrated camera handoff retains the trim-boundary pose, both editable source keys and the lens center");
            var cameraClip = camera == null ? null : timeline.model.clip_for_actor_id(camera.id);
            if (cameraClip != null && timeline.canvas != null)
            {
                var previousTime = timeline.canvas.Get("playhead");
                double poseTime = .25 + (.5 - .125) / 1.5;
                timeline.canvas.Set("playhead", poseTime);
                timeline._evaluate_runtimes();
                var runtime = timeline._runtime_for_clip(cameraClip.id);
                Check(runtime?.Get("content").AsGodotObject() is Camera3D view && view.GlobalTransform.IsEqualApprox(cameraPose),
                    "The scene camera follows the solved pose at the trimmed and retimed source timestamp");
                timeline.canvas.Set("playhead", previousTime);
                timeline._evaluate_runtimes();
            }
            else Check(false, "The solved camera has a live scene clip");
            timeline.model.undo();
            var poseAngles = new Vector3(22, -11, 7);
            tracking.tracks.Add(new Settings
            {
                ["id"] = "face-anchor", ["face_group"] = "example-face", ["face_title"] = "Example face",
                ["head_pose"] = new Godot.Collections.Array<Settings>
                {
                    new() { ["time"] = .25, ["angles"] = Vector3.Zero },
                    new() { ["time"] = .32, ["angles"] = default(Variant) },
                    new() { ["time"] = .5, ["angles"] = poseAngles }
                }
            });
            tabs._tracking_to_scene(tracking, "::head::example-face");
            var head = timeline.model.actors.FirstOrDefault(actor => actor.display_name == "Example face · Relative Head Pose");
            var headTrack = head?.animation_track(new[] { "rotation" });
            var headClip = head == null ? null : timeline.model.clip_for_actor_id(head.id);
            Check(headTrack?.keys.Count == 2 && headClip != null &&
                headTrack.keys[0].interpolation == ActorKeyframe.Interpolation.STEP &&
                Near(headClip.start_time, .25 + (.25 - .125) / 1.5) &&
                Near(headTrack.keys[1].time, (.5 - .25) / 1.5),
                "Relative head orientation creates editable keys timed to the linked clip and holds across a lost frame");
            if (headTrack != null)
            {
                var orientation = Basis.FromEuler(headTrack.keys[^1].value.AsVector3() * (Mathf.Pi / 180));
                var expected = new Basis(Vector3.Up, Mathf.DegToRad(22)) * new Basis(Vector3.Right, Mathf.DegToRad(-11)) *
                    new Basis(Vector3.Back, Mathf.DegToRad(-7));
                Check(orientation.IsEqualApprox(expected), "The head actor applies the model's rotation convention in camera-relative axes");
            }
            timeline.model.undo();
            Check(!timeline.model.actors.Any(actor => actor.display_name == "Example face · Relative Head Pose"),
                "Undo removes the whole relative head handoff");
            tracking.tracks.RemoveAt(tracking.tracks.Count - 1);
            tracking.tracks.Add(new Settings
            {
                ["id"] = "tracked-marker", ["title"] = "Marker",
                ["times"] = new[] { .25, .3125, .375 },
                ["points"] = new[] { new Vector2(.25f, .4f), new Vector2(.25f, .4f), new Vector2(.32f, .48f) },
                ["flags"] = new[] { 0, 2, 0 }
            });
            tabs._tracking_to_scene(tracking, "tracked-marker");
            var marker = timeline.model.actors.FirstOrDefault(actor => actor.display_name == "Marker • Tracking");
            Check(marker?.animation_track(new[] { "position" })?.keys.Count == 2, "Tracked screen points transfer to editable timeline keys");
            var coverage = marker?.animation_track(new[] { "color" });
            using var sampled = marker != null && coverage?.keys.Count == 3
                ? ActorAnimation.sampled_values(marker, (coverage.keys[1].time + coverage.keys[2].time) * .5) : new Settings();
            using var colorProperty = new StringName("color");
            Check(coverage?.keys.Count == 3 && coverage.keys[1].value.AsColor().A == 0 && coverage.keys[2].value.AsColor().A == 1 &&
                coverage.keys.All(key => key.interpolation == ActorKeyframe.Interpolation.STEP) &&
                sampled.TryGetValue(colorProperty, out var color) && color.AsColor().A == 0,
                "A transferred tracking marker hides precisely across lost source frames");
            timeline.model.undo();
            tracking.object_region = new Rect2(.3f, .3f, .4f, .3f);
            var center = tracking.object_region.GetCenter();
            tracking.object_samples.Add(new Settings { ["time"] = .25, ["valid"] = true,
                ["matrix"] = new[] { 1d, 0, 0, 0, 1, 0, 0, 0, 1 }, ["position"] = center });
            tracking.object_samples.Add(new Settings { ["time"] = .375, ["valid"] = false });
            tracking.object_samples.Add(new Settings { ["time"] = .5, ["valid"] = true,
                ["matrix"] = new[] { 1.25, 0, .1, .2, 1.25, .05, 0, 0, 1 },
                ["position"] = new Vector2(1.25f * center.X + .1f, .2f * center.X + 1.25f * center.Y + .05f) });
            tabs._tracking_to_scene(tracking, "::object::");
            var subject = timeline.model.actors.FirstOrDefault(actor => actor.display_name == "Tracked Object");
            var subjectPositions = subject?.animation_track(new[] { "position" });
            var subjectSizes = subject?.animation_track(new[] { "size" });
            var subjectRotations = subject?.animation_track(new[] { "rotation" });
            var subjectCoverage = subject?.animation_track(new[] { "color" });
            Check(subjectPositions?.keys.Count == 2 && subjectSizes?.keys.Count == 2 && subjectRotations?.keys.Count == 2 &&
                Near(subjectPositions.keys[1].time, (.5 - .25) / 1.5) &&
                subjectSizes.keys[1].value.AsVector2().Length() > subjectSizes.keys[0].value.AsVector2().Length() &&
                subjectRotations.keys[1].value.AsDouble() > 0 && subjectCoverage?.keys.Count == 3 &&
                subjectCoverage.keys[1].value.AsColor().A == 0,
                "Object tracking transfers editable position, size, rotation and visibility through source retiming");
            timeline.model.undo();
            Check(!timeline.model.actors.Any(actor => actor.display_name == "Tracked Object"), "Object handoff is one undo action");
        }
        finally { DirAccess.RemoveAbsolute(footage); }

        static bool Near(double a, double b) => Math.Abs(a - b) < .000001;
    }

    private void Actor()
    {
        using var registry = new ActorRegistry();
        Check(BasicActors.register_all(registry), "Register actor types");
        Check(!BasicActors.register_all(registry), "Reject duplicate registration");
        var definition = registry.get_definition("point_3d")!;
        using var actor = definition.create_actor();
        Check(!string.IsNullOrEmpty(actor.id), "Actor receives an ID");
        Check(!definition.set_property_value(actor, "position", 3), "Reject a value with the wrong type");
        Check(definition.set_property_value(actor, "position", new Vector3(2, 0, 0)), "Set the valid typed position");
        using var materialDefinition = new ActorObjectDefinition { type_id = "material",
            properties = new Godot.Collections.Array<ActorProperty> { ActorProperty.create("color", "Color", Colors.White) } };
        using var material = materialDefinition.create_object();
        using var color = new StringName("color");
        using var position = new StringName("position");
        using var materialKey = new StringName("material");
        using var sharedKey = new StringName("shared");
        actor.set_value(materialKey, ActorObjectReference.from_object(material));
        actor.set_value(sharedKey, ActorObjectReference.from_asset("asset-1", "material"));
        using var copy = actor.copy_actor();
        Check(copy.id != actor.id, "Independent copy receives a new ID");
        var copiedMaterial = copy.values[materialKey].As<ActorObjectReference>().resolve()!;
        copiedMaterial.set_value(color, Colors.Red);
        Check(material.values[color].AsColor() == Colors.White, "Embedded object copy is independent");
        var shared = copy.values[sharedKey].As<ActorObjectReference>();
        Check(shared.asset_id == "asset-1", "Copy retains asset identity");
        Check(shared.resolve() == null, "Missing resolver leaves the reference unresolved");
        var resolver = Callable.From<string, ActorObjectData>(_ => material);
        Check(shared.resolve(resolver) == material, "Resolve shared resource");
        using var unique = shared.make_unique(resolver);
        Check(unique?.embedded != null && unique.embedded != material, "Making a resource unique copies it");

        const string path = "user://actor_smoke.tres";
        try
        {
            Check(ResourceSaver.Save(actor, path) == Error.Ok, "Save actor");
            using var loaded = ResourceLoader.Load<ActorData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded?.id == actor.id, "Reload actor identity");
            Check(loaded?.values[materialKey].As<ActorObjectReference>().embedded?.values[color].AsColor() == Colors.White,
                "Reload embedded object data");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        using var clip = ActorClip.create(actor, 10, 5);
        clip.source_offset = 2;
        clip.playback_speed = 2;
        Check(clip.local_time(11) == 4, "Map timeline time to source time");
        Check(clip.contains_time(10) && !clip.contains_time(15), "Clip interval includes start and excludes end");
        var runtime = definition.create_runtime(actor)!;
        AddChild(runtime);
        try
        {
            runtime.evaluate_clip(clip, 11, new Settings { [position] = new Vector3(8, 0, 0) });
            var transform = runtime.GetNode<Node3D>("Transform");
            Check(transform.Position == new Vector3(8, 0, 0), "Apply the evaluated override");
            Check(actor.values[position].AsVector3() == new Vector3(2, 0, 0), "Evaluation preserves saved values");
            runtime.evaluate_clip(clip, 10);
            Check(transform.Position == new Vector3(2, 0, 0), "Backward seek restores the sampled position");
            runtime.evaluate_clip(clip, 15);
            Check(!transform.Visible, "Runtime hides outside the clip");
        }
        finally
        {
            runtime.Free();
            registry._definitions.Clear();
            registry._object_definitions.Clear();
        }
    }

    private async Task EnvironmentThumbnails()
    {
        if (DisplayServer.GetName() == "headless")
            throw new InvalidOperationException("Environment thumbnail pixels require a rendering driver.");
        var renderer = new ThumbnailRenderer();
        var viewport = new SubViewport { Name = "SubViewport", Size = new Vector2I(256, 256), OwnWorld3D = true };
        renderer.AddChild(viewport);
        viewport.AddChild(new Camera3D { Name = "Camera3D" });
        viewport.AddChild(new DirectionalLight3D { Name = "DirectionalLight3D" });
        foreach (string name in new[] { "ObjectHolder", "SphereRenderer" })
            viewport.AddChild(new MeshInstance3D { Name = name, Mesh = new SphereMesh(), Position = new Vector3(0, 0, -2) });
        AddChild(renderer);
        try
        {
            using var registry = new ActorRegistry();
            BasicActors.register_all(registry);
            using var environment = registry.get_object_definition("environment")!.create_object();
            using var mode = new StringName("background_mode");
            using var color = new StringName("background_color");
            environment.values[mode] = 0;
            environment.values[color] = Colors.Red;
            using var red = await ThumbnailRenderer.Capture(renderer, "actor_environment", environment);
            using var redImage = red?.GetImage();
            Color sample = redImage?.GetPixel(128, 128) ?? default;
            Check(redImage != null && sample.R > sample.G + 0.2f, "Red background changes actual thumbnail pixels");
            environment.values[color] = Colors.Blue;
            using var blue = await ThumbnailRenderer.Capture(renderer, "actor_environment", environment);
            using var blueImage = blue?.GetImage();
            sample = blueImage?.GetPixel(128, 128) ?? default;
            Check(blueImage != null && sample.B > sample.R + 0.2f, "Blue background changes actual thumbnail pixels");
            environment.values[mode] = 2;
            using var sky = await ThumbnailRenderer.Capture(renderer, "actor_environment", environment);
            using var skyImage = sky?.GetImage();
            Check(skyImage != null && blueImage != null && skyImage.GetPixel(128, 40) != blueImage.GetPixel(128, 40),
                "Procedural sky renders differently from a color background");
        }
        finally
        {
            renderer.QueueFree();
            await Frames();
        }
    }
}
