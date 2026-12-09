using Godot;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
public partial class ActorInspectorOperations
{
    private readonly TimelinePhysicsOperations _timelinePhysics=new();private readonly DebrisDefinitionOperations _debris=new();private readonly FluidSettingsOperations _fluidSettings=new();
    public bool add_special_property(Control owner,Resource property,Resource definition,VBoxContainer parent)
    {
        string propertyId = property.Get("id").AsString();
        if (propertyId == ActorFootagePlayback.Property && Ui<Resource>(owner, "_actor") is ActorData footageActor &&
            Ui<RefCounted>(owner, "model") is ActorTimeline footageTimeline && definition is ActorDefinition footageDefinition &&
            property is ActorProperty footageProperty)
        {
            AddFootageLink(owner, parent, footageTimeline, footageActor, footageDefinition, footageProperty);
            return true;
        }
        if (propertyId is (FogMotionDefinition.AddSource or FogMotionDefinition.AddVelocity) &&
            Ui<Resource>(owner, "_actor") is ActorData fogActor && Ui<RefCounted>(owner, "model") is ActorTimeline fogStackTimeline &&
            definition is ActorDefinition fogDefinition)
        {
            AddFogStackControl(owner, parent, fogStackTimeline, fogActor, fogDefinition, propertyId == FogMotionDefinition.AddSource);
            return true;
        }
        if (propertyId == "shape" && Ui<Resource>(owner, "_actor") is ActorData guideFog &&
            guideFog.type_id.ToString() == "fog_volume" && Ui<RefCounted>(owner, "model") is ActorTimeline guideTimeline)
        {
            var guides = new CheckButton
            {
                Text = "Show fog shape and simulation guides",
                TooltipText = "Show editor-only volume outlines and, when simulated, source and wind guides.",
                ButtonPressed = guideFog.GetMeta("editor_fog_guides", false).AsBool()
            };
            parent.AddChild(guides);
            guides.Toggled += enabled =>
            {
                guideFog.SetMeta("editor_fog_guides", enabled);
                guideTimeline.EmitSignal("changed");
            };
        }
        if (propertyId == "fog_motion_status" && Ui<Resource>(owner, "_actor") is ActorData debugFog &&
            Ui<RefCounted>(owner, "model") is ActorTimeline debugTimeline && debugFog.get_value("fog_motion_mode").AsInt32() >= 2)
        {
            var budget = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
            parent.AddChild(budget);
            void UpdateFogBudget()
            {
                int size = FogMotionDefinition.resolution(debugFog.values);
                int cells = size * size * size;
                // Density, velocity, occupancy, boundary velocity, and pressure in one retained grid.
                double kib = cells * 33.0 / 1024;
                budget.Text = $"{size}³ grid · {cells:N0} cells · {kib:N0} KiB per stored grid. Playback buffers and bake history use additional memory.";
            }
            UpdateFogBudget();
            owner.Get("_updaters").AsGodotArray().Add(Callable.From(UpdateFogBudget));
            var debug = new Button { Text = "Inspect fog grid…" };
            parent.AddChild(debug);
            debug.Pressed += () => FogSimulationInspector.Open(owner, debugTimeline, debugFog);
        }
        var options=property.Get("options").AsGodotDictionary();var actor=Ui<Resource>(owner,"_actor");var model=Ui<RefCounted>(owner,"model");bool Option(string name)=>options.GetValueOrDefault(name,false).AsBool();string id=actor.Get("id").AsString();var updaters=owner.Get("_updaters").AsGodotArray();if(Option("environment_open")){var button=new Button{Text="Open Environment Creator ↗",Disabled=actor.Get("values").AsGodotDictionary().GetValueOrDefault("environment_path","").AsString().Length==0};parent.AddChild(button);button.Pressed+=()=>owner.GetTree().GetFirstNodeInGroup("actor_scene_tabs")?.Call("open_environment",actor.Get("values").AsGodotDictionary().GetValueOrDefault("environment_path",""));if(actor is ActorData environment&&model is ActorTimeline environmentTimeline)EnvironmentSceneScatterInspector.Add(owner,parent,environment,environmentTimeline);return true;}if(Option("fog_motion_status")){var label=new Label{AutowrapMode=TextServer.AutowrapMode.WordSmart};label.AddThemeFontSizeOverride("font_size",12);parent.AddChild(label);void Update(){label.Text="CPU reference transport · use a local domain for physical motion.";foreach(var editor in owner.GetTree().GetNodesInGroup("actor_timeline_editors")){if(editor.Get("model").AsGodotObject()!=model)continue;var runtime=_timelinePhysics.runtime(editor.Get("physics").As<KiwiTimelinePhysics>(),id);if(runtime==null)continue;var stats=runtime.GetMeta("fog_motion_stats",new Settings()).AsGodotDictionary();if(stats.Count>0)label.Text=$"{stats["cells"].AsInt32()} cells · step {stats["cpu_ms"].AsDouble():F2} ms · upload {stats["upload_ms"].AsDouble():F2} ms\nConcentration volume {stats["mass"].AsDouble():F3} · outflow / decay {stats["lost"].AsDouble():F3}\n{stats["error"]}";}}Update();updaters.Add(Callable.From(Update));return true;}
        if (property.Get("id").AsString() == "fog_exclusion_bone" && actor is ActorData fog && model is ActorTimeline fogTimeline)
        {
            AddFogBoneAttachment(owner, parent, fog, fogTimeline);
            return true;
        }
        if (property.Get("id").AsString() == "process_shader" && actor is ActorData particles &&
            particles.type_id.ToString() is "particles_2d" or "particles_3d")
        {
            var status = new Label
            {
                Name = "ParticleProcessShaderStatus",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                Text = "A valid process shader controls direction, spread, velocity, gravity and particle color. " +
                    (particles.type_id.ToString() == "particles_2d" ? "It also controls particle size. " : "Mesh size still applies. ") +
                    "Emission, amount, lifetime, one-shot and explosiveness still apply. Extra emitter layers keep their own settings."
            };
            status.AddThemeFontSizeOverride("font_size", 12);
            parent.AddChild(status);
            void UpdateStatus() => status.Visible = particles.get_value("process_shader").VariantType != Variant.Type.Nil;
            UpdateStatus();
            updaters.Add(Callable.From(UpdateStatus));
        }
        if (property.Get("id").AsString() == "video" && actor is ActorData videoActor
            && videoActor.type_id.ToString() is "video" or "video_2d")
        {
            if (model is ActorTimeline videoTimeline) AddVideoRelink(owner, parent, videoTimeline, videoActor);
            var tracking = new Button { Text = "Open in Motion Tracking ↗", Name = "OpenMotionTracking" };
            parent.AddChild(tracking);
            void UpdateTracking() => tracking.Disabled = videoActor.get_value("video").AsString().Length == 0;
            UpdateTracking();
            updaters.Add(Callable.From(UpdateTracking));
            tracking.Pressed += () => owner.GetTree().GetFirstNodeInGroup("actor_scene_tabs")?.Call("open_video_tracking", videoActor);
            var footage = new Button { Text = "Open in Footage Editing ↗", Name = "OpenFootageEditing" };
            parent.AddChild(footage);
            void UpdateFootage() => footage.Disabled = videoActor.get_value("video").AsString().Length == 0;
            UpdateFootage();
            updaters.Add(Callable.From(UpdateFootage));
            footage.Pressed += () => owner.GetTree().GetFirstNodeInGroup("actor_scene_tabs")?.Call("open_video_footage", videoActor);
        }
        if (Option("particle_emitter_stack") && actor is ActorData particleActor && model is ActorTimeline timeline
            && definition is ActorDefinition actorDefinition)
        {
            var button = new Button { Name = "EditParticleEmitters", Text = "Edit emitters…" };
            parent.AddChild(button);
            button.Pressed += () => ParticleEmitterStackEditor.Open(owner, timeline, particleActor, actorDefinition);
            return true;
        }
        string script=Option("fog_presets")?"fog/fog_control":Option("fragment_director")||Option("destruction_workflow")?"physics/destruction/destruction_workflow_control":Option("damage_presets")?"physics/destruction/destruction_material_control":Option("destruction_editor")?"physics/destruction/destruction_control":Option("structure_editor")?"physics/structure/structure_control":"";if(script.Length>0){Control control=script switch { "physics/destruction/destruction_workflow_control" => new DestructionWorkflowControl(), "fog/fog_control" => new FogControl(), "physics/destruction/destruction_material_control" => new DestructionMaterialControl(), "physics/destruction/destruction_control" => new DestructionControl(), "physics/structure/structure_control" => new StructureControl(), _ => throw new System.InvalidOperationException("Unknown inspector control: " + script) };parent.AddChild(control);if(script.EndsWith("destruction_workflow_control"))control.Call("setup",owner,actor,Option("destruction_workflow"));else control.Call("setup",owner,actor);return true;}if(Option("debris_copy")){var button=new Button{Text="Copy debris to editable actors",TooltipText="Copy current fragments as ordinary mesh actors in one undo action. Originals remain intact; copied actors start with physics disabled to avoid double simulation."};parent.AddChild(button);button.Pressed+=()=>{foreach(var editor in owner.GetTree().GetNodesInGroup("actor_timeline_editors"))if(editor.Get("model").AsGodotObject()==model)_debris.copy_fragments(editor,actor);};return true;}if(Option("powder_presets")){owner.Call("_add_powder_preset_browser",parent,actor);return true;}
        if(actor.Get("type_id").AsString()=="powder"&&property.Get("id").AsString()=="powder_enabled"){var status=new Label{Name="PowderStatus",AutowrapMode=TextServer.AutowrapMode.WordSmart};status.AddThemeFontSizeOverride("font_size",12);parent.AddChild(status);void Update(){foreach(var editor in owner.GetTree().GetNodesInGroup("actor_timeline_editors")){if(editor.Get("model").AsGodotObject()!=model)continue;var state=editor.Get("physics").AsGodotObject().Get("display_states").AsGodotDictionary().GetValueOrDefault(id,new Settings()).AsGodotDictionary();status.Text=state.GetValueOrDefault("powder_error","").AsString();if(status.Text.Length==0)status.Text=state.GetValueOrDefault("powder_warning","").AsString();if(status.Text.Length==0)status.Text=$"{state.GetValueOrDefault("points",System.Array.Empty<Vector3>()).AsVector3Array().Length} grains · {(_data.get_value(actor,"powder_simulate",true).AsBool()?"Granular simulation":"Source preview only")}";}}Update();updaters.Add(Callable.From(Update));}
        if(actor.Get("type_id").AsString()=="fluid"&&property.Get("id").AsString()=="fluid_preset"){add_label(parent,"Liquid preset");var choice=new OptionButton{Name="FluidPreset"};parent.AddChild(choice);foreach(var title in options["choices"].AsGodotArray())choice.AddItem(title.AsString());choice.Select(actor.Get("values").AsGodotDictionary().GetValueOrDefault("fluid_preset",0).AsInt32());choice.ItemSelected+=index=>{_fluidSettings.preset(model,actor,(int)index);owner.Call("_queue_rebuild_selected");};return true;}if(Option("transformation_image")){owner.Call("_add_transformation_editor",property,definition,parent);return true;}if(Option("actor_reference")){owner.Call("_add_actor_reference",property,definition,parent);return true;}return false;
    }
}
