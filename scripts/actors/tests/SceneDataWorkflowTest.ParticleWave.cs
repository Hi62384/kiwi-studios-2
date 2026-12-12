using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class SceneDataWorkflowTest
{
    private async Task VerifyPhysicalWave()
    {
        var origin = new Vector3(100, 100, 100);
        ActorData Create(string type, Vector3 position)
        {
            Model.selected_layer = Model.clips.Count;
            using var settings = new Settings { [new StringName("position")] = position };
            var clip = Model.create_actor(ActorType(type), 0, settings)!;
            clip.start_time = 0;
            clip.duration = 2;
            return Model.actor_for_id(clip.actor_id)!;
        }
        var source = Create("particles_3d", origin);
        source.display_name = "Wave Test Source";
        var target = Create("basic_shape", origin + Vector3.Right);
        var masked = Create("basic_shape", origin + Vector3.Left);
        foreach (var body in new[] { target, masked })
            body.values["physics"] = new Settings
            {
                ["enabled"] = true, ["body_mode"] = 0, ["mass"] = 2.0, ["gravity"] = 0.0,
                ["damping"] = 0.0, ["layer"] = body == target ? 1 : 2
            };
        using var wave = ParticleEmitterStack.NewEmitter(false, "Wave");
        wave["render_mode"] = 2;
        wave["lifetime"] = 1.0;
        wave["radius"] = .2;
        wave["velocity"] = 2.0;
        wave["wave_impulse"] = 3.0;
        wave["wave_falloff"] = 0.0;
        wave["wave_mask"] = 1;
        // These cue timings measure arrival at the rigid body center. New emitters
        // deliberately default to the earlier collider-surface contact mode, which
        // is exercised independently below with the same unit-sized body.
        Check(wave["wave_shape_contact"].AsBool(), "New waves default to collider-surface contact");
        wave["wave_shape_contact"] = false;
        using var rows = new Settings { ["wave"] = wave };
        using var stack = new Settings { ["order"] = new[] { "wave" }, ["rows"] = rows, ["base_enabled"] = false };
        var physics = _editor.physics;
        async Task Seek(double time)
        {
            _editor.canvas!.playhead = time;
            _editor._evaluate_runtimes();
            ulong deadline = Time.GetTicksMsec() + 15000;
            while (physics.pending && Time.GetTicksMsec() < deadline)
            {
                await Frames(1);
                _editor._evaluate_runtimes();
            }
            if (physics.pending) throw new TimeoutException("The wave test's physics replay did not finish.");
        }
        Vector3 Velocity(ActorData body)
        {
            using var state = physics.display_states[body.id].AsGodotDictionary();
            return state["v"].AsVector3();
        }
        var definition = ActorType("particles_3d");
        Model.edit_property(source, definition, ParticleEmitterStack.Property, stack);
        await Seek(.75);
        Check(Mathf.IsZeroApprox(Velocity(target).X), "Visual waves leave physical bodies unchanged by default");
        string visualSignature = KiwiPhysicsSettings.fingerprint(Model);
        ParticleEmitterStackEditor.Open(_workspace, Model, source, definition);
        var dialog = _workspace.GetNode<AcceptDialog>("ParticleEmitterEditor");
        var mode = dialog.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>()
            .Single(button => button.ItemCount >= 3 && button.GetItemText(2) == "Spherical wavefront");
        var toggle = dialog.FindChildren("*", "CheckButton", true, false).OfType<CheckButton>()
            .Single(button => button.GetParent().GetChild(0) is Label { Text: "Push dynamic bodies" });
        Check(mode.Selected == 2 && !toggle.ButtonPressed, "The wave layer editor offers a separate physical impact control");
        toggle.ButtonPressed = true;
        using var physicsStack = source.get_value(ParticleEmitterStack.Property).AsGodotDictionary().Duplicate(true);
        dialog.QueueFree();
        await Frames();
        Check(visualSignature != KiwiPhysicsSettings.fingerprint(Model), "Enabling wave impulses invalidates the physics cache");
        await Seek(.3);
        Check(Mathf.IsZeroApprox(Velocity(target).X), "A rigid body stays still before the wavefront reaches it");
        await Seek(.75);
        var impact = Velocity(target);
        Check(Mathf.IsEqualApprox(impact.X, 1.5f) && Mathf.IsZeroApprox(Velocity(masked).X),
            $"The wavefront applies one mass-scaled outward impulse and respects collision masks ({impact.X:F3})");
        await Seek(.9);
        Check(Velocity(target).IsEqualApprox(impact), "Passing through the expanding radius applies the impulse once");
        await Seek(.1);
        await Seek(.75);
        Check(Velocity(target).IsEqualApprox(impact), "The physical wave replays identically after rewinding");
        Model.undo();
        await Seek(.75);
        Check(Mathf.IsZeroApprox(Velocity(target).X), "One Undo removes the simulated impulse");
        Model.redo();
        await Seek(.75);
        Check(Velocity(target).IsEqualApprox(impact), "Redo restores the same impulse");

        // A unit box centered one meter from the emitter has its near face at
        // 0.5 m. With initial radius 0.2 and speed 2, it is hit at 0.15 s,
        // whereas the center is reached at 0.4 s. Test both authored modes.
        using (var surfaceStack = physicsStack.Duplicate(true))
        using (var surfaceRows = surfaceStack["rows"].AsGodotDictionary())
        using (var surfaceWave = surfaceRows["wave"].AsGodotDictionary())
        {
            surfaceWave["wave_shape_contact"] = true;
            string centerSignature = KiwiPhysicsSettings.fingerprint(Model);
            Model.edit_property(source, definition, ParticleEmitterStack.Property, surfaceStack);
            Check(centerSignature != KiwiPhysicsSettings.fingerprint(Model), "Changing wave contact mode invalidates physics replay");
            await Seek(.05);
            Check(Mathf.IsZeroApprox(Velocity(target).X), "Surface-contact wave waits at an early sample");
            await Seek(.1);
            Check(Mathf.IsZeroApprox(Velocity(target).X), "Surface mode waits until the wavefront reaches the near face");
            await Seek(.3);
            Check(Velocity(target).IsEqualApprox(impact) && Mathf.IsZeroApprox(Velocity(masked).X),
                "Surface mode hits the near face before the center and preserves the collision mask");
            await Seek(.75);
            Check(Velocity(target).IsEqualApprox(impact), "Surface contact applies only one impulse as the wave passes the center");
            Model.undo();
            await Seek(.3);
            Check(Mathf.IsZeroApprox(Velocity(target).X), "Undoing surface contact restores center-based arrival timing");
        }
        var wall = Create("basic_shape", origin + Vector3.Right * .4f);
        wall.set_value("box_size", new Vector3(.1f, 2, 2));
        wall.values["physics"] = new Settings { ["enabled"] = true, ["body_mode"] = 1, ["layer"] = 1 };
        using var occludedStack = physicsStack.Duplicate(true);
        using var occludedRows = occludedStack["rows"].AsGodotDictionary();
        using var occludedWave = occludedRows["wave"].AsGodotDictionary();
        occludedWave["wave_occlusion"] = 1.0;
        Model.edit_property(source, definition, ParticleEmitterStack.Property, occludedStack);
        await Seek(.75);
        Check(Mathf.IsZeroApprox(Velocity(target).X), "A collider blocks the impulse at full obstacle attenuation");

        var impactCenter = origin + Vector3.Right * 10;
        var fracture = Create("basic_shape", impactCenter);
        fracture.set_value("destruction_enabled", true);
        fracture.set_value("debris_impulse", 0.0);
        KiwiDestructionDefinition.edit(Model, fracture,
            new Settings { ["split"] = KiwiDestructionDefinition.operation(0, .25) });
        var moved = Create("basic_shape", impactCenter + Vector3.Right);
        moved.set_value("box_size", Vector3.One * .2f);
        moved.values["physics"] = new Settings
        {
            ["enabled"] = true, ["body_mode"] = 0, ["mass"] = 2.0, ["gravity"] = 0.0, ["damping"] = 0.0, ["layer"] = 1
        };
        using var nodes = new Settings
        {
            ["fracture"] = new Settings { ["kind"] = 6, ["source_actor"] = fracture.id, ["event_kind"] = "fracture", ["use_position"] = true },
            ["wave"] = new Settings { ["kind"] = 3, ["emitter"] = "wave", ["seconds"] = 1.0 }
        };
        using var edges = new Godot.Collections.Array { new ParticleCueGraph.Edge("fracture", 0, "wave", 0).ToData() };
        using var graph = new Settings { ["nodes"] = nodes, ["edges"] = edges };
        using var drivenStack = physicsStack.Duplicate(true);
        drivenStack["graph"] = graph;
        Model.edit_property(source, definition, ParticleEmitterStack.Property, drivenStack);
        await Seek(.45);
        Check(Mathf.IsZeroApprox(Velocity(moved).X), "A fracture-driven wave waits for its radius to reach the target");
        await Seek(.85);
        var fractureImpact = Velocity(moved);
        Check(Mathf.IsEqualApprox(fractureImpact.X, 1.5f) && Mathf.IsZeroApprox(Velocity(target).X),
            $"The fracture-driven impulse expands from the recorded event position ({fractureImpact.X:F3})");
        await Seek(.1);
        await Seek(.85);
        Check(Velocity(moved).IsEqualApprox(fractureImpact), "The fracture-driven wave replays once after rewinding");

        string stormPath = $"user://wave_storm_{ActorData.new_id()}.tres";
        using var climate = new EnvironmentClimate
        {
            weather = 3, weather_intensity = 1, lightning_interval = 1, lightning_spread = 0, wind_speed = 0, gust_strength = 0
        };
        using var world = new KiwiEnvironmentDocument { climate = climate };
        if (ResourceSaver.Save(world, stormPath) != Error.Ok) throw new InvalidOperationException("Could not save the storm fixture.");
        try
        {
            double strike = EnvironmentClimateOperations.RecentStrike(climate, .8)!.Value.Time;
            var strikePoint = origin + new Vector3(20, 7, 0);
            var weather = Create("environment_asset", strikePoint);
            weather.set_value("environment_path", stormPath);
            weather.set_value("include_atmosphere", true);
            var movement = new ActorAnimationTrack { path = new[] { "position" } };
            movement.keys.Add(new ActorKeyframe { time = 0, value = strikePoint - Vector3.Right * (float)strike });
            movement.keys.Add(new ActorKeyframe { time = 1, value = strikePoint + Vector3.Right * (1 - (float)strike) });
            weather.animation_tracks.Add(movement);
            var stormTarget = Create("basic_shape", strikePoint + Vector3.Right);
            stormTarget.values["physics"] = new Settings
            {
                ["enabled"] = true, ["body_mode"] = 0, ["mass"] = 2.0, ["gravity"] = 0.0, ["damping"] = 0.0
            };
            using var stormStack = drivenStack.Duplicate(true);
            using var stormGraph = stormStack["graph"].AsGodotDictionary();
            using var stormNodes = stormGraph["nodes"].AsGodotDictionary();
            using var trigger = stormNodes["fracture"].AsGodotDictionary();
            trigger["source_actor"] = weather.id;
            trigger["event_kind"] = "lightning";
            Model.edit_property(source, definition, ParticleEmitterStack.Property, stormStack);
            await Seek(strike + .15);
            var earlyVelocity = Velocity(stormTarget);
            Check(Mathf.IsZeroApprox(earlyVelocity.X), $"A lightning shockwave respects its expanding radius ({earlyVelocity})");
            await Seek(strike + .58);
            var sourceClip = Model.clip_for_actor_id(source.id)!;
            var sourceRuntime = _editor._runtime_for_clip(sourceClip.id)!;
            var waveShape = sourceRuntime.GetChildren().OfType<MeshInstance3D>()
                .Single(mesh => mesh.GetMeta("kiwi_particle_emitter_id", "").AsString() == "wave");
            Check(Mathf.IsEqualApprox(Velocity(stormTarget).X, 1.5f) &&
                waveShape.GlobalPosition.DistanceTo(strikePoint) < .02f,
                $"The rendered and physical lightning waves share the strike-time position of a moving environment ({waveShape.GlobalPosition}, {Velocity(stormTarget)})");
            var lastSignature = KiwiPhysicsSettings.fingerprint(Model);
            Model.edit_property(weather, ActorType("environment_asset"), "include_atmosphere", false);
            await Seek(strike + .58);
            Check(lastSignature != KiwiPhysicsSettings.fingerprint(Model) && Mathf.IsZeroApprox(Velocity(stormTarget).X),
                $"Disabling the source atmosphere invalidates the wave simulation and removes the impulse ({Velocity(stormTarget)})");
            Model.undo();
            await Seek(strike + .58);
            Check(Mathf.IsEqualApprox(Velocity(stormTarget).X, 1.5f), "Undo restores the storm-driven impulse after seeking");
        }
        finally { DirAccess.RemoveAbsolute(stormPath); }

        var mark = origin + Vector3.Right * 35;
        var point = Create("point_3d", mark);
        var pointClip = Model.clip_for_actor_id(point.id)!;
        pointClip.duration = .6;
        var boundaryTarget = Create("basic_shape", mark + Vector3.Right);
        boundaryTarget.values["physics"] = new Settings
        {
            ["enabled"] = true, ["body_mode"] = 0, ["mass"] = 2.0, ["gravity"] = 0.0, ["damping"] = 0.0
        };
        using var boundaryStack = drivenStack.Duplicate(true);
        using var boundaryGraph = boundaryStack["graph"].AsGodotDictionary();
        using var boundaryNodes = boundaryGraph["nodes"].AsGodotDictionary();
        using var boundaryTrigger = boundaryNodes["fracture"].AsGodotDictionary();
        boundaryTrigger["source_actor"] = point.id;
        boundaryTrigger["event_kind"] = "clip_end";
        Model.edit_property(source, definition, ParticleEmitterStack.Property, boundaryStack);
        await Seek(.45);
        Check(Mathf.IsZeroApprox(Velocity(boundaryTarget).X), "The source clip end emits no wave before the trim boundary");
        await Seek(1.14);
        var emitterClip = Model.clip_for_actor_id(source.id)!;
        var emitterRuntime = _editor._runtime_for_clip(emitterClip.id)!;
        var ring = emitterRuntime.GetChildren().OfType<MeshInstance3D>()
            .Single(mesh => mesh.GetMeta("kiwi_particle_emitter_id", "").AsString() == "wave");
        Check(Mathf.IsEqualApprox(Velocity(boundaryTarget).X, 1.5f) && ring.GlobalPosition.DistanceTo(mark) < .02f,
            "The native visual and physical wave both use the linked source clip's end time and authored position");
        Model.trim_clip(pointClip.id, 0, .9);
        await Seek(1.14);
        Check(Mathf.IsZeroApprox(Velocity(boundaryTarget).X), "Trimming the source clip moves its cue and invalidates the physical response");
        Model.undo();
        await Seek(1.14);
        Check(Mathf.IsEqualApprox(Velocity(boundaryTarget).X, 1.5f), "Undo restores the previous source boundary and synchronized impulse");

        var marker = Create("timeline_trigger", mark);
        var markerClip = Model.clip_for_actor_id(marker.id)!;
        markerClip.start_time = .25;
        markerClip.duration = 1.5;
        markerClip.playback_speed = 2;
        markerClip.source_offset = .4;
        string[] pulsePath = { "trigger_pulse" };
        Model.playhead_time = .27;
        Model.add_keyframe(marker, pulsePath, "Pulse", false);
        Model.playhead_time = .7;
        Model.add_keyframe(marker, pulsePath, "Pulse", true);
        using var pulseStack = boundaryStack.Duplicate(true);
        using var pulseGraph = pulseStack["graph"].AsGodotDictionary();
        using var pulseNodes = pulseGraph["nodes"].AsGodotDictionary();
        using var pulse = pulseNodes["fracture"].AsGodotDictionary();
        pulse["source_actor"] = marker.id;
        pulse["event_kind"] = "keyframe_pulse";
        pulseNodes["amount"] = new Settings { ["kind"] = ParticleCueGraph.ScalarKind, ["a"] = 1.0 };
        var pulseConnections = ParticleCueGraph.Edges(pulseGraph);
        pulseConnections.Add(new("amount", 0, "wave", 2));
        ParticleEventGraphAsset.WriteEdges(pulseGraph, pulseConnections);
        Model.edit_property(source, definition, ParticleEmitterStack.Property, pulseStack);
        await Seek(.86);
        Check(Mathf.IsZeroApprox(Velocity(boundaryTarget).X), "A disabled key never pulses and the enabled key waits for its timed radius");
        await Seek(1.24);
        Check(ActorType("timeline_trigger").find_property("trigger_pulse")?.can_keyframe() == true &&
            Mathf.IsEqualApprox(Velocity(boundaryTarget).X, 1.5f),
            "A Pulse key drives the effect through the source clip's trim offset and playback speed");
        var key = marker.animation_track(pulsePath)!.keys[1];
        using var timingEdit = new Settings { ["time"] = key.time + .5 };
        Model.edit_keyframe(marker, key.id, timingEdit);
        await Seek(1.24);
        Check(Mathf.IsZeroApprox(Velocity(boundaryTarget).X), "Moving the Pulse key moves the physical event");
        Model.undo();
        await Seek(1.24);
        Check(Mathf.IsEqualApprox(Velocity(boundaryTarget).X, 1.5f), "Undo restores the keyframed event and native impulse");

        var revision = Model.history.GetVersion();
        var owner = GetTree().Root;
        ParticleCueGraphEditor.Open(owner, Model, source, definition);
        var monitorDialog = owner.GetNode<AcceptDialog>("ParticleCueGraph");
        var showMonitor = (Button)monitorDialog.FindChild("ParticleMonitorToggle", true, false);
        showMonitor.ButtonPressed = true;
        await Frames();
        var monitor = (Tree)monitorDialog.FindChild("ParticleMonitorRows", true, false);
        var row = monitor.GetRoot()?.GetFirstChild();
        Check(row?.GetText(1) == $"{.7:F3} s" && row.GetText(3).StartsWith($"{mark.X:F2}") &&
            Model.history.GetVersion() == revision, "The event monitor reports the actual retimed cue and world position without adding history");
        string eventDetails = row?.GetTooltipText(4) ?? "";
        var eventNode = (monitorDialog.FindChild("ParticleGraph", true, false) as GraphEdit)?.GetNodeOrNull<GraphNode>("fracture");
        Check(row?.GetText(4) == "Keyframe Pulse" && eventDetails.Contains("Source time") &&
            eventDetails.Contains("Energy") && eventDetails.Contains(" → ") &&
            eventNode != null && eventNode.GetTitlebarHBox().Modulate != Colors.White,
            "The monitor displays the actual event context and linked cue route");
        var graphView = (GraphEdit)monitorDialog.FindChild("ParticleGraph", true, false);
        var amountNode = graphView.GetNode<GraphNode>("amount");
        amountNode.Selected = true;
        graphView.EmitSignal(GraphEdit.SignalName.NodeSelected, amountNode);
        var inspected = (Label)monitorDialog.FindChild("ParticleMonitorValues", true, false);
        Check(inspected.Visible && inspected.Text.Contains("Out") && inspected.Text.Contains("= 1"),
            "Selecting a graph node displays its resolved value in the open monitor");
        amountNode.Selected = false;
        if (eventNode != null)
        {
            await Seek(.65);
            eventNode.Selected = true;
            var breakpoint = (Button)monitorDialog.FindChild("ParticleMonitorBreakpoint", true, false);
            var playPreview = (Button)monitorDialog.FindChild("ParticleMonitorPlay", true, false);
            breakpoint.EmitSignal(Button.SignalName.Pressed);
            playPreview.EmitSignal(Button.SignalName.Pressed);
            for (int tick = 0; tick < 6 && _editor.playing; tick++) _editor._Process(.025);
            Check(!_editor.playing && _editor.canvas!.playhead is >= .7 and < .751 &&
                Model.history.GetVersion() == revision, "A graph breakpoint pauses actual preview on the routed cue without changing history");
            playPreview.EmitSignal(Button.SignalName.Pressed);
            _editor._Process(.025);
            Check(_editor.playing, "Resuming past the same active event does not hit the breakpoint twice");
            if (_editor.playing) playPreview.EmitSignal(Button.SignalName.Pressed);
            breakpoint.EmitSignal(Button.SignalName.Pressed);
            await Seek(.65);
            var nextCue = (Button)monitorDialog.FindChild("ParticleMonitorNextCue", true, false);
            var eventHistory = (MenuButton)monitorDialog.FindChild("ParticleMonitorHistory", true, false);
            eventHistory.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 0);
            nextCue.EmitSignal(Button.SignalName.Pressed);
            for (int tick = 0; tick < 6 && _editor.playing; tick++) _editor._Process(.025);
            Check(!_editor.playing && _editor.canvas!.playhead is >= .7 and < .751,
                "Next cue advances real scene playback and pauses even without a selected breakpoint");
            if (_editor.playing) playPreview.EmitSignal(Button.SignalName.Pressed);
            eventHistory.EmitSignal(MenuButton.SignalName.AboutToPopup);
            var events = eventHistory.GetPopup();
            Check(events.ItemCount == 4 && events.GetItemText(3).Contains("Keyframe Pulse"),
                "Preview history records the observed pulse once with its scene time");
            await Seek(.9);
            events.EmitSignal(PopupMenu.SignalName.IdPressed, 2);
            Check(Math.Abs(_editor.canvas!.playhead - .7) < 1e-6 && Model.history.GetVersion() == revision,
                "Choosing an observed event seeks the scene to the recorded time without adding history");
        }
        showMonitor.ButtonPressed = false;
        Check(eventNode?.GetTitlebarHBox().Modulate == Colors.White, "Closing the monitor clears its execution highlights");
        monitorDialog.QueueFree();
        await Frames();

        var canvas = _editor.canvas!;
        double markerTime = .7;
        canvas.scroll_time = 0;
        using var rightClick = new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Right, Pressed = true,
            Position = new Vector2((float)(140 + markerTime * canvas.pixels_per_second), 23)
        };
        canvas._GuiInput(rightClick);
        var markerDialog = canvas.GetNode<ConfirmationDialog>("TimelineMarkerEditor");
        markerDialog.GetChild<VBoxContainer>(0).GetChildren().OfType<LineEdit>().Single().Text = "Wave cue";
        markerDialog.EmitSignal(AcceptDialog.SignalName.Confirmed);
        markerDialog.Hide();
        await Frames();
        var sceneMarker = Model.Markers.Single();
        using var markerScene = _editor.capture_scene_data();
        Check(sceneMarker.caption == "Wave cue" && Math.Abs(sceneMarker.time - markerTime) < 1e-6 &&
            markerScene.markers.Single().id == sceneMarker.id, "A scene marker created on the ruler is captured with its stable ID");
        using var markerStack = pulseStack.Duplicate(true);
        using var markerGraph = markerStack["graph"].AsGodotDictionary();
        using var markerNodes = markerGraph["nodes"].AsGodotDictionary();
        using var sourceMarker = markerNodes["fracture"].AsGodotDictionary();
        sourceMarker["event_kind"] = "timeline_marker";
        sourceMarker["marker_id"] = sceneMarker.id;
        using var markerBake = ParticleCueGraph.Bake(markerGraph);
        markerGraph[ParticleCueGraph.BakeProperty] = markerBake;
        Check(ParticleCueGraph.HasCurrentBake(markerGraph), "A baked graph retains its selected timeline marker");
        sourceMarker["marker_id"] = "missing";
        Check(!ParticleCueGraph.HasCurrentBake(markerGraph), "Choosing another timeline marker invalidates the graph bake");
        sourceMarker["marker_id"] = sceneMarker.id;
        Model.edit_property(source, definition, ParticleEmitterStack.Property, markerStack);
        await Seek(1.24);
        Check(Mathf.IsEqualApprox(Velocity(target).X, 1.5f), "A scene timeline marker fires the physical wave at the emitter's authored origin");
        Model.SaveMarker(sceneMarker.id, "Later wave", 1.1);
        await Seek(1.24);
        Check(Mathf.IsZeroApprox(Velocity(target).X), "Moving a timeline marker invalidates the previous simulated impulse");
        Model.undo();
        await Seek(1.24);
        Check(Mathf.IsEqualApprox(Velocity(target).X, 1.5f), "Undo restores the timeline marker time and impulse");
        Model.DeleteMarker(sceneMarker.id);
        await Seek(1.24);
        Check(Mathf.IsZeroApprox(Velocity(target).X), "Deleting a timeline marker removes its impulse");
        Model.undo();

        using var sceneWithCue = new ActorSceneData
        {
            actors = new() { source },
            clips = new() { Model.clip_for_actor_id(source.id)! },
            markers = new() { sceneMarker }
        };
        using var instanceModel = new ActorTimeline();
        var sceneInstance = instanceModel.instantiate_scene(sceneWithCue, ActorType("point_3d"), 10, 0, "VFX cue instance")!;
        var instanceCue = instanceModel.Markers.Single(item => item.caption == sceneMarker.caption);
        var instanceSource = instanceModel.actors.Single(item => item.type_id == "particles_3d" &&
            item.display_name == source.display_name);
        var effectClip = instanceModel.clip_for_actor_id(instanceSource.id)!;
        using var instanceStack = instanceSource.get_value(ParticleEmitterStack.Property).AsGodotDictionary();
        using var instanceGraph = instanceStack["graph"].AsGodotDictionary();
        var plan = ParticleCueGraph.Compile(instanceGraph);
        bool InstanceEmits(double start) => plan.TryWindow("wave", 1.24, 0,
            query => TimelineEditorOperations.TimelineMarkerCue(instanceModel, effectClip, query, _ => origin),
            out var cue, out _, out _, out _) && Math.Abs(cue - .7) < 1e-6 &&
            Math.Abs(instanceModel.MarkerTime(instanceCue)!.Value - start - .7) < 1e-6;
        Check(instanceCue.id != sceneMarker.id && instanceCue.anchor_actor_id == sceneInstance.actor_id && InstanceEmits(sceneInstance.start_time),
            "Scene instancing remaps the graph and anchors its marker to the inserted clip");
        instanceModel.move_clip(sceneInstance.id, sceneInstance.start_time + 2);
        Check(Math.Abs(sceneInstance.start_time - 12) < 1e-6 && InstanceEmits(12),
            $"Moving an inserted scene keeps its marker aligned with its effects ({sceneInstance.start_time:F3}, {effectClip.start_time:F3}, {instanceModel.MarkerTime(instanceCue):F3})");
        instanceModel.undo();
        instanceModel.undo();
        Check(instanceModel.Markers.Count == 0 && instanceModel.actors.Count == 0,
            "Undoing scene instancing removes the marker and actors together");
        instanceModel.redo();
        Check(InstanceEmits(10), "Redo restores the same marker binding and cue time");

        using var portable = ParticleEventGraphAsset.Capture(markerGraph, markerStack, Model);
        using var rebound = portable.Rebind(instanceModel, instanceStack, out int missing);
        bool ImportedCue(ParticleCueGraph graph) => graph.TryWindow("wave", 1.24, 0,
            query => TimelineEditorOperations.TimelineMarkerCue(instanceModel, effectClip, query, _ => origin),
            out var start, out _, out _, out _) && Math.Abs(start - .7) < 1e-6;
        Check(missing == 0 && portable.scene_markers[sceneMarker.id].AsString() == sceneMarker.caption &&
            ImportedCue(ParticleCueGraph.Compile(rebound)), "A graph asset binds a matching marker by its unique name in another scene");
        string graphPath = $"user://timeline_effect_{ActorData.new_id()}.tres";
        try
        {
            Check(ResourceSaver.Save(portable, graphPath) == Error.Ok, "A portable graph saves its marker binding metadata");
            using var linked = new Settings
            {
                ["kind"] = ParticleCueGraph.LinkedGraphKind, ["graph_path"] = graphPath,
                [ParticleLinkedSubgraph.Field(false)] = new Settings { ["wave"] = "wave" },
                [ParticleLinkedSubgraph.MarkerField] = new Settings { [sceneMarker.id] = instanceCue.id }
            };
            using var linkedNodes = new Settings { ["linked"] = linked };
            using var host = new Settings { ["nodes"] = linkedNodes };
            Check(ImportedCue(ParticleCueGraph.Compile(host)), "A linked subgraph routes its marker trigger to the caller's marker");
            using var bindings = ParticleLinkedSubgraph.Bindings(linked, ParticleLinkedSubgraph.MarkerField);
            bindings[sceneMarker.id] = "";
            Check(!ImportedCue(ParticleCueGraph.Compile(host)), "Unassigning a linked marker disables its cue");
        }
        finally { DirAccess.RemoveAbsolute(graphPath); }
        instanceModel.ReleaseHistory();
    }

    private async Task VerifyParticleWaves()
    {
        VerifyProbabilityGate();
        VerifyGradientTint();
        VerifyMergedEvents();
        VerifyImpactSpeedGate();
        VerifySpatialMath();
        using var vectorGraph = VectorCueFixture();
        var expectedOffset = new Vector3(.75f, .5f, 1.25f);
        bool IsVectorCue() => ParticleCueGraph.Compile(vectorGraph).TryWindow("wave", .1, 0, null,
            out double start, out _, out _, out float amount, out var offset) && start == 0 &&
            offset == expectedOffset && Math.Abs(amount - .5f) < .0001;
        Check(IsVectorCue(), "Typed graph vectors combine, add, scale and split into numeric ports");
        using var cache = ParticleCueGraph.Bake(vectorGraph);
        vectorGraph[ParticleCueGraph.BakeProperty] = cache;
        Check(ParticleCueGraph.HasCurrentBake(vectorGraph) && IsVectorCue(), "Baked events retain their local Vector3 offset");
        using var nodes = ParticleCueGraph.Nodes(vectorGraph);
        var edges = ParticleCueGraph.Edges(vectorGraph);
        Check(!ParticleCueGraph.CanConnect(nodes, edges, new("scaled", 0, "first", 0)) &&
            !ParticleCueGraph.CanConnect(nodes, edges, new("split", 1, "first", 0)),
            "Vector ports reject incompatible values and numeric feedback loops");
        var spatialRecipe = ParticleEffectRecipes.Create(2, false);
        var canvasRecipe = ParticleEffectRecipes.Create(2, true);
        Check(spatialRecipe.Count(row => row.GetValueOrDefault("render_mode", 0).AsInt32() == 1) == 1 &&
            canvasRecipe.Count(row => row.GetValueOrDefault("render_mode", 0).AsInt32() == 1) == 1,
            "Both Explosion recipes include an editable expanding ring layer");
        foreach (var row in spatialRecipe.Concat(canvasRecipe)) row.Dispose();

        foreach (bool canvas in new[] { false, true })
        {
            var view = new SubViewport
            {
                Size = new Vector2I(128, 128),
                OwnWorld3D = true,
                World2D = new World2D(),
                TransparentBg = canvas,
                RenderTargetUpdateMode = SubViewport.UpdateMode.Always
            };
            AddChild(view);
            try
            {
                using var data = new ActorData { id = "test_wave", type_id = canvas ? "particles_2d" : "particles_3d" };
                ActorRuntime owner;
                if (canvas)
                {
                    var ui = new ActorUIRuntime { actor = data };
                    view.AddChild(ui);
                    ui.anchor.Position = Vector2.One * 64;
                    ui.particles_2d!.Hide();
                    owner = ui;
                }
                else
                {
                    owner = new ActorRuntime { actor = data };
                    view.AddChild(owner);
                    view.FindWorld3D().Environment = new Godot.Environment
                    {
                        BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Black
                    };
                    var camera = new Camera3D
                    {
                        Current = true, Projection = Camera3D.ProjectionType.Orthogonal, Size = 4
                    };
                    view.AddChild(camera);
                    camera.LookAtFromPosition(Vector3.Up * 4, Vector3.Zero, Vector3.Forward);
                }
                var stack = new ParticleEmitterStack(owner);
                using var row = ParticleEmitterStack.NewEmitter(canvas, "Wave");
                row["render_mode"] = 1;
                row["lifetime"] = 1.0;
                row["radius"] = canvas ? 8.0 : .25;
                row["velocity"] = canvas ? 48.0 : 1.5;
                row["size"] = canvas ? 6.0 : .1875;
                row["color"] = Colors.OrangeRed;
                using var rows = new Settings { ["wave"] = row };
                using var arrangement = new Settings { ["rows"] = rows, ["order"] = new[] { "wave" } };
                using var values = new Settings { [ParticleEmitterStack.Property] = arrangement };
                void Sample(double time, int kind = 1)
                {
                    row["render_mode"] = kind;
                    stack.Update(values, time);
                }
                async Task<(Color center, Color rim)> Pixels(int rim)
                {
                    await Frames(3);
                    using var frame = view.GetTexture().GetImage();
                    return (frame.GetPixel(64, 64), frame.GetPixel(64 + rim, 64));
                }
                Sample(.25);
                var first = await Pixels(17);
                Check(first.rim.R > first.center.R + .2f && first.rim.R > first.rim.B + .15f,
                    $"The {(canvas ? "canvas" : "spatial")} viewport renders a colored wavefront with an empty center");
                Sample(.5);
                var grown = await Pixels(29);
                Check(grown.rim.R > grown.center.R + .2f, "The wave renders at a larger radius later in the timeline");
                Sample(1.1);
                var ended = await Pixels(29);
                Check(ended.rim.R < grown.rim.R - .2f, "The wave disappears after its duration");
                Sample(.25);
                Check((await Pixels(17)).rim.IsEqualApprox(first.rim), "Seeking backwards reproduces the same wave pixels");
                if (!canvas)
                {
                    Sample(.25, 2);
                    var sphere = await Pixels(18);
                    Check(sphere.rim.R > sphere.center.R + .1f &&
                        owner.GetChildren().OfType<MeshInstance3D>().Any(node => node.Visible && node.Mesh is SphereMesh),
                        "The spherical wavefront renders a colored silhouette");
                }
                if (canvas)
                {
                    view.AddChild(new ColorRect { Color = Colors.Red, Size = new Vector2(80, 128) });
                    view.AddChild(new ColorRect { Color = Colors.Blue, Position = new Vector2(80, 0), Size = new Vector2(48, 128) });
                }
                else
                {
                    void Backdrop(float center, float width, Color color) => view.AddChild(new MeshInstance3D
                    {
                        Mesh = new PlaneMesh { Size = new Vector2(width, 4) },
                        Position = new Vector3(center, -.1f, 0),
                        MaterialOverride = new StandardMaterial3D
                        {
                            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = color
                        }
                    });
                    Backdrop(-.75f, 2.5f, Colors.Red);
                    Backdrop(1.25f, 1.5f, Colors.Blue);
                }
                row["color"] = Colors.Transparent;
                Sample(.25);
                var beforeDistortion = await Pixels(18);
                row["wave_refraction"] = 48.0;
                Sample(.25);
                var distorted = await Pixels(18);
                Check(beforeDistortion.rim.B > .7f && distorted.rim.R > beforeDistortion.rim.R + .25f &&
                    distorted.center.IsEqualApprox(beforeDistortion.center),
                    $"The {(canvas ? "canvas" : "spatial")} shockwave displaces the backdrop at the rim ({distorted.rim})");
                row["offset"] = Vector3.Left * (canvas ? 18 : .62f);
                row["bolt_end"] = Vector3.Right * (canvas ? 18 : .62f);
                row["size"] = canvas ? 6.0 : .19;
                row["color"] = Colors.White;
                row["lifetime"] = .5;
                row["bolt_light_energy"] = 2.5;
                row["bolt_branches"] = 3;
                row["bolt_roughness"] = 0.0;
                Sample(.08, ParticleBolt.LayerKind);
                var strike = await Pixels(18);
                Check(strike.center.G > beforeDistortion.center.G + .25f,
                    $"The native {(canvas ? "canvas" : "spatial")} bolt renders along the edited endpoint anchors");
                var visual = (canvas ? (Node)((ActorUIRuntime)owner).anchor : owner).GetChildren()
                    .Single(node => node.GetMeta("kiwi_particle_emitter_id", "").AsString() == "wave");
                if (visual is MultiMeshInstance3D bolt)
                    Check(bolt.Multimesh.VisibleInstanceCount == 34 &&
                        bolt.GetChildren().OfType<OmniLight3D>().Single().LightEnergy > 1,
                        "The spatial bolt renders three forks and emits a synchronized light pulse");
                else
                    Check(visual.GetChildren().OfType<Line2D>().Count(line => line.Visible) == 4,
                        "The canvas bolt renders three forks on the same layer");
                row["bolt_roughness"] = .8;
                row["bolt_flicker"] = 10.0;
                Vector3 Geometry()
                {
                    if (visual is MultiMeshInstance3D path) return path.Multimesh.GetInstanceTransform(0).Origin;
                    var point = ((Line2D)visual.GetChild(0)).Points[1];
                    return new Vector3(point.X, point.Y, 0);
                }
                Sample(.075, ParticleBolt.LayerKind);
                var initialBolt = Geometry();
                Sample(.175, ParticleBolt.LayerKind);
                Check(!Geometry().IsEqualApprox(initialBolt), "The bolt changes shape at the authored flicker rate");
                Sample(.075, ParticleBolt.LayerKind);
                Check(Geometry().IsEqualApprox(initialBolt), "Rewinding restores exactly the same bolt geometry");
                arrangement["graph"] = vectorGraph;
                row["offset"] = Vector3.Zero;
                Sample(.1, 1);
                var shifted = (canvas ? (Node)((ActorUIRuntime)owner).anchor : owner).GetChildren()
                    .Single(node => node.GetMeta("kiwi_particle_emitter_id", "").AsString() == "wave");
                Check(shifted is Node3D three ? three.Position.IsEqualApprox(expectedOffset) :
                    shifted is ColorRect ring && (ring.Position + ring.Size / 2).IsEqualApprox(new Vector2(.75f, .5f)),
                    $"A live {(canvas ? "canvas" : "spatial")} wave applies the baked graph offset in actor space");

                var splash = ParticleEffectRecipes.Create(13, canvas);
                try
                {
                    rows.Clear();
                    rows["droplets"] = splash[0];
                    rows["ripple"] = splash[1];
                    rows["mist"] = splash[2];
                    arrangement.Remove("graph");
                    arrangement["order"] = new[] { "droplets", "ripple", "mist" };
                    stack.Update(values, .18);
                    stack.Seek(.18, true);
                    var output = (canvas ? (Node)((ActorUIRuntime)owner).anchor : owner).GetChildren()
                        .Where(child => child.HasMeta("kiwi_particle_emitter_id"))
                        .ToDictionary(child => child.GetMeta("kiwi_particle_emitter_id").AsString());
                    var spray = output["droplets"];
                    var process = (spray as GpuParticles3D)?.ProcessMaterial as ParticleProcessMaterial ??
                        (spray as GpuParticles2D)?.ProcessMaterial as ParticleProcessMaterial;
                    var mist = output["mist"];
                    var ripple = output["ripple"];
                    Check(process != null && (canvas ? process.Gravity.Y > 0 : process.Gravity.Y < 0) &&
                        (canvas ? mist is GpuParticles2D : mist is GpuParticles3D) &&
                        (ripple is ColorRect screen && screen.Visible || ripple is MeshInstance3D spatial && spatial.Visible),
                        $"The {(canvas ? "canvas" : "spatial")} Water Splash activates ballistic droplets, delayed mist and a live ripple");
                }
                finally { foreach (var layer in splash) layer.Dispose(); }
                if (DisplayServer.GetName() != "headless")
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            }
            finally
            {
                view.QueueFree();
                await Frames(2);
            }
        }
        await VerifyLinkedBolt();
    }

    private static Settings VectorCueFixture()
    {
        using var nodes = new Settings
        {
            ["start"] = new Settings { ["kind"] = 0 },
            ["first"] = new Settings { ["kind"] = ParticleCueGraph.CombineVectorKind, ["a"] = 2, ["b"] = 3, ["c"] = 4 },
            ["second"] = new Settings { ["kind"] = ParticleCueGraph.CombineVectorKind, ["a"] = 1, ["b"] = -1, ["c"] = 1 },
            ["sum"] = new Settings { ["kind"] = ParticleCueGraph.VectorMathKind },
            ["scaled"] = new Settings { ["kind"] = ParticleCueGraph.ScaleVectorKind, ["b"] = .25 },
            ["split"] = new Settings { ["kind"] = ParticleCueGraph.SplitVectorKind },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "wave", ["seconds"] = 1 }
        };
        using var edges = new Godot.Collections.Array
        {
            new ParticleCueGraph.Edge("start", 0, "emit", 0).ToData(),
            new ParticleCueGraph.Edge("first", 0, "sum", 0).ToData(),
            new ParticleCueGraph.Edge("second", 0, "sum", 1).ToData(),
            new ParticleCueGraph.Edge("sum", 0, "scaled", 0).ToData(),
            new ParticleCueGraph.Edge("scaled", 0, "split", 0).ToData(),
            new ParticleCueGraph.Edge("split", 1, "emit", 2).ToData(),
            new ParticleCueGraph.Edge("scaled", 0, "emit", 3).ToData()
        };
        return new Settings { ["nodes"] = nodes, ["edges"] = edges };
    }

    private void VerifySpatialMath()
    {
        using var nodes = new Settings
        {
            ["start"] = new Settings { ["kind"] = 0 },
            ["a"] = new Settings { ["kind"] = ParticleCueGraph.CombineVectorKind, ["a"] = 3 },
            ["b"] = new Settings { ["kind"] = ParticleCueGraph.CombineVectorKind, ["a"] = 5 },
            ["direction"] = new Settings { ["kind"] = ParticleCueGraph.VectorMathKind, ["operation"] = 4 },
            ["rotate"] = new Settings { ["kind"] = ParticleCueGraph.RotateVectorKind, ["degrees"] = 90.0 },
            ["measure"] = new Settings { ["kind"] = ParticleCueGraph.VectorMeasureKind, ["operation"] = 1 },
            ["remap"] = new Settings { ["kind"] = ParticleCueGraph.MathKind, ["operation"] = 2, ["b"] = .125 },
            ["blend"] = new Settings { ["kind"] = ParticleCueGraph.InterpolateKind, ["operation"] = 1 },
            ["emit"] = new Settings { ["kind"] = 3, ["emitter"] = "wave", ["seconds"] = 1 }
        };
        using var edges = new Godot.Collections.Array();
        foreach (var (source, target, input) in new (string, string, int)[]
        {
            ("start", "emit", 0), ("a", "direction", 0), ("b", "direction", 1),
            ("direction", "rotate", 0), ("a", "measure", 0), ("b", "measure", 1),
            ("measure", "remap", 0), ("remap", "blend", 2), ("blend", "emit", 2), ("rotate", "emit", 3)
        })
            edges.Add(new ParticleCueGraph.Edge(source, 0, target, input).ToData());
        using var graph = new Settings { ["nodes"] = nodes, ["edges"] = edges };
        bool OutputMatches() => ParticleCueGraph.Compile(graph).TryWindow("wave", .1, 0, null,
            out _, out _, out _, out float amount, out var offset) &&
            Mathf.IsEqualApprox(amount, .15625f) && offset is { } direction && direction.IsEqualApprox(Vector3.Forward);
        Check(OutputMatches(), "Direction, rotation, distance and smoothstep drive typed emitter offset and amount");
        using var bake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = bake;
        Check(OutputMatches() && ParticleCueGraph.HasCurrentBake(graph), "Baking preserves the spatial math outputs");
        using var rotate = nodes["rotate"].AsGodotDictionary();
        rotate["degrees"] = -90.0;
        Check(!ParticleCueGraph.HasCurrentBake(graph) && !OutputMatches(), "Changing rotation invalidates the bake and changes the emitter offset");
        rotate["degrees"] = 90.0;
        nodes["frame"] = new Settings { ["kind"] = ParticleCueGraph.ComposeTransformKind,
            ["translate_x"] = 5.0, ["translate_y"] = 2.0, ["scale_x"] = 2.0, ["scale_z"] = 3.0 };
        using var apply = new Settings { ["kind"] = ParticleCueGraph.TransformVectorKind };
        nodes["transform"] = apply;
        edges.RemoveAt(edges.Count - 1);
        edges.Add(new ParticleCueGraph.Edge("rotate", 0, "transform", 0).ToData());
        edges.Add(new ParticleCueGraph.Edge("frame", 0, "transform", 1).ToData());
        edges.Add(new ParticleCueGraph.Edge("transform", 0, "emit", 3).ToData());
        bool TransformMatches(Vector3 expected) => ParticleCueGraph.Compile(graph).TryWindow("wave", .1, 0, null,
            out _, out _, out _, out _, out var offset) && offset?.IsEqualApprox(expected) == true;
        Check(TransformMatches(new Vector3(5, 2, -3)), "A typed transform scales and translates a local position");
        apply["is_direction"] = true;
        Check(TransformMatches(Vector3.Forward * 3), "The same transform scales a direction without adding translation");
        apply["inverse"] = true;
        using var transformedBake = ParticleCueGraph.Bake(graph);
        graph[ParticleCueGraph.BakeProperty] = transformedBake;
        Check(ParticleCueGraph.HasCurrentBake(graph) && TransformMatches(Vector3.Forward / 3),
            "Inverse direction transforms survive baking with non-uniform scale");
    }

    private async Task VerifyLinkedBolt()
    {
        var clips = new List<ActorClip>();
        double startTime = Model.clips.Select(clip => clip.start_time + clip.duration).DefaultIfEmpty(0).Max() + 2;
        ActorData Create(string type, Variant position)
        {
            Model.selected_layer = 0;
            using var initial = new Settings { [new StringName("position")] = position };
            var clip = Model.create_actor(ActorType(type), startTime, initial)!;
            clip.start_time = startTime;
            clip.duration = 2;
            clips.Add(clip);
            return Model.actor_for_id(clip.actor_id)!;
        }
        void Seek(double local)
        {
            _editor.canvas!.playhead = startTime + local;
            _editor._evaluate_runtimes();
        }
        foreach (bool canvas in new[] { false, true })
        {
            string type = canvas ? "particles_2d" : "particles_3d";
            string shape = canvas ? "basic_shape_2d" : "basic_shape";
            var owner = Create(type, canvas ? Variant.From(Vector2.Zero) : Variant.From(Vector3.Zero));
            var first = Create(shape, canvas ? Variant.From(new Vector2(42, 30)) : Variant.From(new Vector3(1, 2, 3)));
            var last = Create(shape, canvas ? Variant.From(new Vector2(-28, 70)) : Variant.From(new Vector3(3, 1, 2)));
            using var bolt = ParticleEmitterStack.NewEmitter(canvas, "Linked bolt");
            bolt["render_mode"] = ParticleBolt.LayerKind;
            bolt["lifetime"] = 2.0;
            bolt["bolt_roughness"] = 0.0;
            using var rows = new Settings { ["linked"] = bolt };
            using var stack = new Settings { ["order"] = new[] { "linked" }, ["rows"] = rows, ["base_enabled"] = false };
            Model.edit_property(owner, ActorType(type), ParticleEmitterStack.Property, stack);
            Seek(.3);
            var runtime = (ActorRuntime)_editor._runtime_for_clip(clips[^3].id)!;
            var firstRuntime = (ActorRuntime)_editor._runtime_for_clip(clips[^2].id)!;
            var lastRuntime = (ActorRuntime)_editor._runtime_for_clip(clips[^1].id)!;
            var root = runtime is ActorUIRuntime ui ? (Node)ui.anchor : runtime;
            var visual = root.GetChildren().Single(node => node.GetMeta("kiwi_particle_emitter_id", "").AsString() == "linked");
            ParticleEmitterStackEditor.Open(_workspace, Model, owner, ActorType(type));
            var dialog = _workspace.GetNode<AcceptDialog>("ParticleEmitterEditor");
            void Pick(string title, string id)
            {
                var field = dialog.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>()
                    .Single(input => input.GetParent().GetChild(0) is Label label && label.Text == title);
                int index = Enumerable.Range(0, field.ItemCount).Single(i => field.GetItemMetadata(i).AsString() == id);
                field.Select(index);
                field.EmitSignal(OptionButton.SignalName.ItemSelected, index);
            }
            Pick("Attach start", first.id);
            Pick("Attach end", last.id);
            dialog.QueueFree();
            await Frames();
            bool Matches()
            {
                if (visual is Node2D two)
                {
                    var line = two.GetChild<Line2D>(0);
                    return two.GlobalPosition.IsEqualApprox(((ActorUIRuntime)firstRuntime).anchor.GlobalPosition) &&
                        two.ToGlobal(line.Points[^1]).IsEqualApprox(((ActorUIRuntime)lastRuntime).anchor.GlobalPosition);
                }
                var three = (MultiMeshInstance3D)visual;
                var endSegment = three.Multimesh.GetInstanceTransform(15);
                var endpoint = endSegment.Origin + endSegment.Basis.Y.Normalized() *
                    ((endSegment.Basis.Y.Length() - endSegment.Basis.X.Length()) * .5f);
                return three.GlobalPosition.IsEqualApprox(firstRuntime.remote_transform().Origin) &&
                    three.ToGlobal(endpoint).IsEqualApprox(lastRuntime.remote_transform().Origin);
            }
            Seek(.3);
            Check(Matches(), $"The {(canvas ? "2D" : "3D")} lightning editor links both actor endpoints");
            using var linkData = owner.get_value(ParticleEmitterStack.Property).AsGodotDictionary().Duplicate(true);
            using var copy = new ActorData();
            copy.set_value(ParticleEmitterStack.Property, linkData);
            using var map = new Settings { [first.id] = "replacement" };
            ParticleCueGraph.RemapSources(copy, map, true);
            using var copyStack = copy.get_value(ParticleEmitterStack.Property).AsGodotDictionary();
            using var copyRows = copyStack["rows"].AsGodotDictionary();
            using var copyBolt = copyRows["linked"].AsGodotDictionary();
            Check(copyBolt["bolt_start_actor"].AsString() == "replacement" && copyBolt["bolt_end_actor"].AsString() == "",
                "Instancing remaps internal bolt attachments and clears links outside the instance");
            Model.undo();
            Seek(.3);
            Check(!Matches(), "Undo returns the endpoint to its local point");
            Model.redo();
            Seek(.3);
            Check(Matches(), "Redo reattaches the lightning endpoint");
            Model.edit_property(last, ActorType(shape), "position",
                canvas ? Variant.From(new Vector2(75, 18)) : Variant.From(new Vector3(-2, 4, 3)));
            Seek(.4);
            Check(Matches(), "The native bolt geometry updates as its target moves");
        }
    }
}
