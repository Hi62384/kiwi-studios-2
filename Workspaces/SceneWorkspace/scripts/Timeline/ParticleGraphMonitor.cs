using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal sealed partial class ParticleCueGraphEditor
{
    private void BuildMonitor(HBoxContainer header, VBoxContainer layout)
    {
        var toggle = new Button
        {
            Name = "ParticleMonitorToggle", Text = "Monitor", ToggleMode = true,
            TooltipText = "Inspect cues and payloads at the scene playhead."
        };
        header.AddChild(toggle);
        var panel = new VBoxContainer { Visible = false };
        layout.AddChild(panel);
        var controls = new HBoxContainer();
        panel.AddChild(controls);
        var play = new Button { Name = "ParticleMonitorPlay", Text = "Play preview" };
        controls.AddChild(play);
        var nextCue = new Button
        {
            Name = "ParticleMonitorNextCue", Text = "Next cue",
            TooltipText = "Play forward through the scene and pause at the next observed cue for this actor."
        };
        controls.AddChild(nextCue);
        var breakOn = new Button
        {
            Name = "ParticleMonitorBreakpoint", Text = "Set breakpoint",
            TooltipText = "Select graph nodes first. Preview pauses when a new cue reaches any of them."
        };
        controls.AddChild(breakOn);
        var history = new MenuButton { Name = "ParticleMonitorHistory", Text = "History" };
        controls.AddChild(history);
        var historyMenu = history.GetPopup();
        var caption = new Label { Text = "Current scene time" };
        controls.AddChild(caption);
        var sourceClock = new SpinBox
        {
            Visible = false, MinValue = 0, MaxValue = 86400, Step = .01, Suffix = " s",
            TooltipText = "Scrub scheduled source cues. Cues that require a scene stay inactive in this preview."
        };
        controls.AddChild(sourceClock);
        var table = new Tree
        {
            Name = "ParticleMonitorRows", Columns = 5, ColumnTitlesVisible = true,
            HideRoot = true, CustomMinimumSize = new Vector2(0, 124)
        };
        panel.AddChild(table);
        table.SetColumnTitle(0, "Emitter");
        table.SetColumnTitle(1, "Cue time");
        table.SetColumnTitle(2, "Amount");
        table.SetColumnTitle(3, "Event position");
        table.SetColumnTitle(4, "Source");
        table.SetColumnExpandRatio(0, 2);
        table.SetColumnExpandRatio(3, 2);
        table.SetColumnExpandRatio(4, 2);
        var values = new Label
        {
            Name = "ParticleMonitorValues", Visible = false,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseFilter = Control.MouseFilterEnum.Pass
        };
        panel.AddChild(values);
        var timer = new Timer { WaitTime = .2 };
        panel.AddChild(timer);
        var previous = new HashSet<ParticleCueGraph.Edge>();
        var highlightedNodes = new HashSet<GraphNode>();
        var breakpointNodes = new HashSet<string>(StringComparer.Ordinal);
        var previousCues = new HashSet<(string Emitter, double Start)>();
        var sampledCues = new HashSet<(string Emitter, double Start)>();
        ActorTimelineEditor? debugger = null;
        string breakpointStatus = "";
        bool stepping = false;
        bool captureHistory = false;
        const int historyLimit = 32;
        var observed = new List<(string Emitter, double Start, double SceneTime, string Title, string Source)>();
        var recorded = new HashSet<(string Emitter, double Start)>();
        double[] historyMenuTimes = [];
        bool sourcePlaying = false;
        ulong lastSourceTick = 0;
        (long Graph, long Linked) planKey = (-1, -1);
        ParticleCueGraph? basicPlan = null, inspectedPlan = null;

        ActorTimelineEditor? FindTimeline() => _dialog.GetTree().GetNodesInGroup("actor_timeline_editors")
            .OfType<ActorTimelineEditor>().FirstOrDefault(editor => editor.model == _model);

        bool CanControl(ActorTimelineEditor editor) => !editor.exporting && !editor._record_busy &&
            editor.audio_recorder?.recording != true && editor.screen_recorder?.recording != true;

        void ClearHighlights()
        {
            foreach (var edge in previous)
                if (VisibleEdge(edge) is { } drawn && _graph.IsNodeConnected(drawn.From, drawn.Output, drawn.To, drawn.Input))
                    _graph.SetConnectionActivity(drawn.From, drawn.Output, drawn.To, drawn.Input, 0);
            previous.Clear();
            foreach (var node in highlightedNodes)
                if (GodotObject.IsInstanceValid(node))
                    node.GetTitlebarHBox().Modulate = Colors.White;
            highlightedNodes.Clear();
        }

        string HighlightNode(string id)
        {
            if (_graph.GetNodeOrNull<GraphNode>(id) is not { } node) return id;
            if (highlightedNodes.Add(node)) node.GetTitlebarHBox().Modulate = EventColor;
            return node.Title;
        }

        void Refresh(ActorTimelineEditor? timeline, bool draw, HashSet<(string Emitter, double Start)>? matching = null,
            bool record = false)
        {
            TreeItem? root = null;
            if (draw)
            {
                ClearHighlights();
                table.Clear();
                root = table.CreateItem();
                values.Hide();
            }
            if (_model.actor_for_id(_actor.id) != _actor) return;
            var clip = _model.clip_for_actor_id(_actor.id);
            bool sourcePreview = _embedded && timeline == null;
            double sceneTime = timeline?.canvas?.playhead ?? (sourcePreview ? sourceClock.Value : _model.playhead_time);
            double local = clip == null ? sceneTime : Math.Max(0, clip.local_time(sceneTime));
            if (draw)
            {
                play.Disabled = !sourcePreview && (timeline == null || !CanControl(timeline));
                play.Text = timeline?.playing == true || sourcePreview && sourcePlaying ? "Pause preview" : "Play preview";
                sourceClock.Visible = sourcePreview;
                nextCue.Disabled = timeline == null || play.Disabled || timeline.playing || clip == null || sceneTime >= clip.start_time + clip.duration;
                breakOn.Disabled = timeline == null;
                caption.Text = sourcePreview ? "Source time" : timeline == null
                    ? $"Source {local:F3} s" : $"Scene {sceneTime:F3} s  ·  Source {local:F3} s";
                if (breakpointStatus.Length > 0) caption.Text += $"  ·  {breakpointStatus}";
            }
            if (clip != null && !clip.contains_time(sceneTime))
            {
                if (draw) table.CreateItem(root).SetText(0, "Outside actor clip");
                return;
            }
            using var sampled = ActorAnimation.sampled_values(_actor, local);
            if (!sampled.GetValueOrDefault("emitting", true).AsBool())
            {
                if (draw) table.CreateItem(root).SetText(0, "Emission disabled");
                return;
            }
            using var stack = sampled.GetValueOrDefault(ParticleEmitterStack.Property, new Settings()).AsGodotDictionary();
            using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
            using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
            var selected = draw ? _graph.GetChildren().OfType<GraphNode>()
                .FirstOrDefault(node => node.Selected && node.Visible && !node.HasMeta(CommentMeta)) : null;
            var key = ((long)GD.Hash(graph), ParticleLinkedSubgraph.Revision);
            if (planKey != key)
            {
                planKey = key;
                basicPlan = inspectedPlan = null;
            }
            var plan = selected == null ? (basicPlan ??= ParticleCueGraph.CompileForMonitor(graph))
                : (inspectedPlan ??= ParticleCueGraph.CompileForMonitor(graph, true));
            if (selected != null)
            {
                var entries = plan.InspectedPorts.Where(port => port.Node == selected.Name.ToString())
                    .OrderByDescending(port => port.Input).ThenBy(port => port.Port)
                    .Select(port =>
                    {
                        int slot = port.Input ? selected.GetInputPortSlot(port.Port) : selected.GetOutputPortSlot(port.Port);
                        var label = selected.GetChildOrNull<Control>(slot)?.GetChildOrNull<Label>(0);
                        string name = label?.Text ?? (port.Port + 1).ToString();
                        return $"{(port.Input ? "In" : "Out")} {name} = {FormatPortValue(port.Value)}";
                    }).ToArray();
                values.Text = entries.Length == 0 ? $"{selected.Title} · No sampled data ports"
                    : selected.Title + "  ·  " + string.Join("  ·  ", entries);
                values.TooltipText = string.Join("\n", entries);
                values.Show();
            }
            var runtime = clip == null ? null : timeline?._runtime_for_clip(clip.id) as ActorRuntime;
            Func<ParticleCueGraph.SceneQuery, IReadOnlyList<ParticleCueGraph.SceneCue>>? resolve = null;
            if (timeline != null && clip != null && runtime != null)
                resolve = query => TimelineEditorOperations.ResolveParticleCue(timeline, runtime, clip, sceneTime,
                    timeline.physics.display_states, query);
            foreach (string id in stack.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray())
            {
                if (!rows.TryGetValue(id, out var value) || value.VariantType != Variant.Type.Dictionary) continue;
                using var emitter = value.AsGodotDictionary();
                var item = draw ? table.CreateItem(root) : null;
                item?.SetText(0, emitter.GetValueOrDefault("title", "Emitter").AsString());
                string replay = runtime?.ParticleEmitters?.ReplayStatus(id) ?? "";
                if (item != null && replay.Length > 0)
                {
                    item.SetText(0, item.GetText(0) + " · bounded replay");
                    item.SetTooltipText(0, replay);
                }
                double end = emitter.GetValueOrDefault("end", -1.0).AsDouble();
                if (!emitter.GetValueOrDefault("enabled", true).AsBool() || end >= 0 && local >= end)
                {
                    item?.SetText(1, "Disabled");
                    continue;
                }
                double offset = emitter.GetValueOrDefault("start", 0.0).AsDouble();
                if (!plan.InspectWindow(id, local, offset, resolve, out var cue))
                {
                    item?.SetText(1, "Manual");
                    continue;
                }
                if (!double.IsFinite(cue.Start) || cue.Amount <= 0)
                {
                    item?.SetText(1, plan.HasSceneSource(id) && resolve == null ? "Needs scene" : "Waiting");
                    continue;
                }
                string SourceName() => cue.Trigger is { } trigger ? trigger.Kind.Replace('_', ' ').Capitalize() : "Clip start";
                if (record && clip is { playback_speed: > 0 } && recorded.Add((id, cue.Start)))
                {
                    double at = clip.start_time + (cue.Start - clip.source_offset) / clip.playback_speed;
                    at = Math.Clamp(at, clip.start_time, sceneTime);
                    observed.Add((id, cue.Start, at, emitter.GetValueOrDefault("title", "Emitter").AsString(), SourceName()));
                    if (observed.Count > historyLimit)
                    {
                        recorded.Remove((observed[0].Emitter, observed[0].Start));
                        observed.RemoveAt(0);
                    }
                }
                if (matching != null && stepping) matching.Add((id, cue.Start));
                else if (matching != null)
                    for (var link = cue.Path; link != null; link = link.Previous)
                        if (breakpointNodes.Contains(link.Edge.From) || breakpointNodes.Contains(link.Edge.To))
                        {
                            matching.Add((id, cue.Start));
                            break;
                        }
                if (item == null) continue;
                item.SetText(1, $"{cue.Start:F3} s");
                item.SetText(2, cue.Amount.ToString("P0"));
                if (cue.Position is { } location) item.SetText(3, FormatVector(location));
                item.SetText(4, SourceName());
                var details = new List<string> { $"Cue time  {cue.Start:F3} s" };
                if (cue.Duration >= 0) details.Add($"Window  {cue.Duration:F3} s");
                if (cue.Event is { } source)
                {
                    details.Add($"Source time  {source.Time:F3} s");
                    details.Add($"Energy  {source.Energy:G4}");
                    if (source.ImpactSpeed is { } speed) details.Add($"Speed  {speed:G4}");
                    if (source.Normal is { } normal) details.Add($"Normal  {FormatVector(normal)}");
                    if (source.ImpactVelocity is { } velocity) details.Add($"Velocity  {FormatVector(velocity)}");
                    else if (source.Velocity is { } velocityDirection) details.Add($"Velocity direction  {FormatVector(velocityDirection)}");
                    if (source.Info is { } info)
                    {
                        if (info.Kind.Length > 0) details.Add($"Event type  {info.Kind}");
                        if (info.Id.Length > 0) details.Add($"Event ID  {info.Id}");
                        if (info.Actor.Length > 0)
                            details.Add($"Source actor  {_model.actor_for_id(info.Actor)?.display_name ?? info.Actor}");
                        if (info.Fragment.Length > 0) details.Add($"Fragment  {info.Fragment}");
                        if (info.Seed.HasValue) details.Add($"Seed  {info.Seed.Value}");
                        if (info.Material is { } material)
                        {
                            if (material.Name.Length > 0) details.Add($"Material  {material.Name}");
                            if (material.Id.Length > 0) details.Add($"Material ID  {material.Id}");
                            if (material.Family is > 0 and < 5) details.Add($"VFX family  {ParticleCueGraph.MaterialFamilies[material.Family]}");
                            if (material.Surface >= 0) details.Add($"Source surface  {material.Surface}");
                        }
                    }
                }
                if (cue.Direction is { } direction) details.Add($"Emission direction  {FormatVector(direction)}");
                if (cue.Offset is { } displacement) details.Add($"Local offset  {FormatVector(displacement)}");
                if (cue.Tint is { } tint) details.Add($"Tint  #{tint.ToHtml()}");
                var route = new Stack<string>();
                for (var link = cue.Path; link != null; link = link.Previous)
                {
                    var edge = link.Edge;
                    if (route.Count == 0) route.Push(HighlightNode(edge.To));
                    route.Push(HighlightNode(edge.From));
                    if (VisibleEdge(edge) is { } drawn && _graph.IsNodeConnected(drawn.From, drawn.Output, drawn.To, drawn.Input) &&
                        previous.Add(edge))
                        _graph.SetConnectionActivity(drawn.From, drawn.Output, drawn.To, drawn.Input, 1);
                }
                if (route.Count > 0) details.Add(string.Join(" → ", route));
                string tooltip = string.Join("\n", details);
                for (int column = 0; column < table.Columns; column++) item.SetTooltipText(column, tooltip);
            }
        }
        void TestBreakpoints()
        {
            if (debugger == null) return;
            if (debugger.model != _model || _dialog.IsQueuedForDeletion())
            {
                ResetMonitorWatch();
                return;
            }
            bool pauseOnCue = stepping || breakpointNodes.Count > 0;
            sampledCues.Clear();
            Refresh(debugger, false, pauseOnCue ? sampledCues : null, captureHistory);
            if (!pauseOnCue) return;
            bool reached = sampledCues.Any(cue => !previousCues.Contains(cue));
            (sampledCues, previousCues) = (previousCues, sampledCues);
            bool ended = stepping && _model.clip_for_actor_id(_actor.id) is { } clip &&
                debugger.canvas?.playhead >= clip.start_time + clip.duration;
            if ((!reached && !ended) || !CanControl(debugger)) return;
            var timeline = debugger;
            timeline.toggle_playback();
            bool stepped = stepping;
            StopStepping();
            breakpointStatus = ended ? "No later cue in this clip" : stepped ? "Paused at next cue" : "Paused at breakpoint";
            Refresh(timeline, true);
        }
        void Watch(ActorTimelineEditor timeline)
        {
            if (debugger == timeline) return;
            if (GodotObject.IsInstanceValid(debugger)) debugger!.PreviewFrameAdvanced -= TestBreakpoints;
            debugger = timeline;
            debugger.PreviewFrameAdvanced += TestBreakpoints;
        }
        void StopWatchingIfIdle()
        {
            if (breakpointNodes.Count != 0 || stepping || captureHistory) return;
            if (GodotObject.IsInstanceValid(debugger)) debugger!.PreviewFrameAdvanced -= TestBreakpoints;
            debugger = null;
        }
        void StopStepping()
        {
            stepping = false;
            StopWatchingIfIdle();
        }
        void ResetMonitorWatch()
        {
            if (GodotObject.IsInstanceValid(debugger)) debugger!.PreviewFrameAdvanced -= TestBreakpoints;
            debugger = null;
            stepping = false;
            captureHistory = false;
            previousCues.Clear();
            breakpointNodes.Clear();
            breakpointStatus = "";
            breakOn.Text = "Set breakpoint";
        }
        play.Pressed += () =>
        {
            var timeline = FindTimeline();
            if (timeline == null)
            {
                if (!_embedded) return;
                sourcePlaying = !sourcePlaying;
                lastSourceTick = Time.GetTicksMsec();
                Refresh(null, true);
                return;
            }
            if (!CanControl(timeline)) return;
            if (timeline.playing && stepping) { StopStepping(); breakpointStatus = ""; }
            if (!timeline.playing && breakpointNodes.Count > 0)
            {
                previousCues.Clear();
                Refresh(timeline, false, previousCues);
                breakpointStatus = "Breakpoint active";
            }
            timeline.toggle_playback();
            Refresh(timeline, true);
        };
        nextCue.Pressed += () =>
        {
            if (FindTimeline() is not { } timeline || !CanControl(timeline) || timeline.playing || nextCue.Disabled) return;
            Watch(timeline);
            stepping = true;
            previousCues.Clear();
            Refresh(timeline, false, previousCues);
            breakpointStatus = "Finding next cue";
            timeline.toggle_playback();
            Refresh(timeline, true);
        };
        breakOn.Pressed += () =>
        {
            if (breakpointNodes.Count > 0)
            {
                breakpointNodes.Clear();
                previousCues.Clear();
                breakpointStatus = "";
                breakOn.Text = "Set breakpoint";
                StopWatchingIfIdle();
            }
            else if (FindTimeline() is { } timeline)
            {
                foreach (var node in _graph.GetChildren().OfType<GraphNode>().Where(node => node.Selected))
                    breakpointNodes.Add(node.Name.ToString());
                if (breakpointNodes.Count > 0)
                {
                    Watch(timeline);
                    Refresh(timeline, false, previousCues);
                    breakOn.Text = "Clear breakpoint";
                    breakpointStatus = "Breakpoint active";
                }
                else breakpointStatus = "Select a graph node";
            }
            Refresh(FindTimeline(), true);
        };
        const int captureHistoryAction = 0, clearHistoryAction = 1, firstEventAction = 2;
        history.AboutToPopup += () =>
        {
            historyMenu.Clear();
            historyMenu.AddCheckItem("Capture preview events", captureHistoryAction);
            historyMenu.SetItemChecked(0, captureHistory);
            historyMenu.SetItemDisabled(0, FindTimeline() == null);
            historyMenu.AddItem("Clear history", clearHistoryAction);
            historyMenu.SetItemDisabled(1, observed.Count == 0);
            if (observed.Count > 0) historyMenu.AddSeparator();
            historyMenuTimes = observed.Select(entry => entry.SceneTime).ToArray();
            for (int i = observed.Count - 1; i >= 0; i--)
            {
                var entry = observed[i];
                historyMenu.AddItem($"{entry.SceneTime:F3} s  ·  {entry.Title}  ·  {entry.Source}", firstEventAction + i);
            }
        };
        historyMenu.IdPressed += command =>
        {
            if (command == clearHistoryAction) { observed.Clear(); recorded.Clear(); return; }
            if (FindTimeline() is not { } timeline) return;
            if (command == captureHistoryAction)
            {
                captureHistory = !captureHistory;
                if (captureHistory) Watch(timeline);
                else StopWatchingIfIdle();
                return;
            }
            int index = (int)command - firstEventAction;
            if (index < 0 || index >= historyMenuTimes.Length || timeline.canvas == null || !CanControl(timeline)) return;
            StopStepping();
            if (timeline.playing) timeline.toggle_playback();
            timeline.canvas.playhead = historyMenuTimes[index];
            timeline._evaluate_runtimes();
            timeline._refresh();
            Refresh(timeline, true);
        };
        sourceClock.ValueChanged += _ => Refresh(FindTimeline(), true);
        timer.Timeout += () =>
        {
            var timeline = FindTimeline();
            if (timeline == null && sourcePlaying)
            {
                ulong now = Time.GetTicksMsec();
                double at = Math.Min(sourceClock.MaxValue, sourceClock.Value + Math.Min(.25, (now - lastSourceTick) / 1000.0));
                lastSourceTick = now;
                sourceClock.SetValueNoSignal(at);
                if (at >= sourceClock.MaxValue) sourcePlaying = false;
            }
            Refresh(timeline, true);
        };
        void InspectSelection(Node _)
        {
            if (toggle.ButtonPressed && !_dialog.IsQueuedForDeletion()) Refresh(FindTimeline(), true);
        }
        _graph.NodeSelected += InspectSelection;
        _graph.NodeDeselected += InspectSelection;
        _dialog.TreeExiting += ResetMonitorWatch;
        toggle.Toggled += shown =>
        {
            panel.Visible = shown;
            if (shown) { Refresh(FindTimeline(), true); timer.Start(); }
            else
            {
                sourcePlaying = false;
                if (stepping && debugger is { playing: true } timeline && CanControl(timeline))
                    timeline.toggle_playback();
                timer.Stop();
                ResetMonitorWatch();
                ClearHighlights();
            }
        };
    }

    private static string FormatVector(Vector3 value) => $"{value.X:F2}, {value.Y:F2}, {value.Z:F2}";

    private static string FormatPortValue(object? value) => value switch
    {
        double number => number.ToString("G4"),
        bool condition => condition ? "True" : "False",
        Vector3 vector => $"({FormatVector(vector)})",
        Color color => $"RGBA ({color.R:G3}, {color.G:G3}, {color.B:G3}, {color.A:G3})",
        ParticleCueGraph.RandomAmount amount => $"Per-event {amount.Minimum:G3}–{amount.Maximum:G3}" +
            (amount.Levels >= 2 ? $" · {amount.Levels} levels" : " · continuous"),
        ParticleCueGraph.RandomTint tint => $"Per-event {(tint.Independent ? "independent RGBA" : "color blend")} #{tint.First.ToHtml()} → #{tint.Last.ToHtml()}",
        ParticleCueGraph.RandomOffset offset => $"Per-event local {(offset.Shape == 1 ? "ellipsoid" : offset.Shape == 2 ? "ellipse" : offset.Shape == 3 ? "ellipsoid shell" : offset.Shape == 4 ? "ellipse outline" : offset.Shape == 5 ? "box surface" : "box")} ({FormatVector(offset.First)}) → ({FormatVector(offset.Last)})",
        ParticleCueGraph.EventNumberProgram program => $"Per-event scalar program · {program.Count} instructions",
        ParticleCueGraph.EventTupleProgram tuple => $"Per-event {(tuple.Count == 3 ? "Vector3" : "RGBA")} program",
        ParticleCueGraph.EnergyMapping energy => $"{(energy.UseSpeed ? "Impact speed" : "Event energy")} {energy.Minimum:G3}–{energy.Maximum:G3}" +
            (energy.Response == null ? $" · exponent {energy.Exponent:G3}" : " · custom curve"),
        ValueTuple<ParticleCueGraph.DirectionSource, ParticleCueGraph.RandomCone?> direction =>
            direction.Item1 == ParticleCueGraph.DirectionSource.Random && direction.Item2 is { } cone
                ? $"Random cone · axis ({FormatVector(cone.Axis)})" : direction.Item1.ToString(),
        Transform3D transform => $"Origin ({FormatVector(transform.Origin)}), X ({FormatVector(transform.Basis.X)}), " +
            $"Y ({FormatVector(transform.Basis.Y)}), Z ({FormatVector(transform.Basis.Z)})",
        _ => "Unavailable"
    };
}
