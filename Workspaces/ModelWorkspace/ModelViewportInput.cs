using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class ModelViewportInput : RefCounted
{
    internal static bool OwnsSculptGesture(KiwiModelViewport canvas,RefCounted session)
    {
        var gesture=session.Get("_gesture").AsGodotDictionary();
        return canvas.MeshGestureToken.Length>0&&session.Get("document").AsGodotObject()==canvas.MeshGestureDocument&&
            gesture.TryGetValue("sculpt_gesture_token",out var token)&&token.AsString()==canvas.MeshGestureToken;
    }
    private readonly ModelPrimitives _primitives = new();
    internal static string SculptPreflight(KiwiModelSession session, KiwiModelComponent item)
    {
        if (item.mesh == null || !session.document.editable_component(item)) return "Select a visible, unlocked mesh to sculpt.";
        if (item.binding == null)
            return item.skin_mesh == null ? "" : "Adopt or rebind this imported skin before sculpting it.";
        if (ModelSessionEdits.HasActiveModifiers(item)) return "Apply the mesh's modifiers before sculpting its skin.";
        var binding=item.binding;
        var rig=session.document.component(item.skeleton_id);
        if(rig is not { is_skeleton: true })return "The mesh's armature is missing.";
        var errors=binding.validate(rig);
        if(errors.Length>0)return "Repair the skin before sculpting: "+errors[0];
        if(item.geometry_source!=null)
        {
            if(item.geometry_source is not ArrayMesh source||binding.source_mesh!=source)
                return "The imported skin source cannot be matched safely.";
            long hash=GD.Hash(new Godot.Collections.Array {item.mesh.vertices,item.mesh.faces,item.mesh.uv,item.mesh.materials,item.mesh.corner_colors});
            if(item.geometry_source_hash!=hash)return "The imported mesh source is stale; restore or rebind it before sculpting.";
        }
        else if(binding.source_mesh is not ArrayMesh source||source.GetBlendShapeCount()>0)
            return "This skin needs a matching editable source before sculpting.";
        return "";
    }
    private static ModelViewportTransforms Transforms(Control c) => c.Get("_transforms_native").As<ModelViewportTransforms>();
    private static ModelViewportPicking Picking(Control c) => c.Get("_picking_native").As<ModelViewportPicking>();
    private static ModelViewportNavigation Navigation(Control c) => c.Get("_navigation_native").As<ModelViewportNavigation>();
    private static bool Flag(Control c, string name) => c.Get(name).AsBool();
    private static string Text(Control c, string name) => c.Get(name).AsString();
    internal static bool OwnsPointer(Control canvas) => Flag(canvas,"_drag") || Flag(canvas,"_extruding") ||
        (Flag(canvas,"_pressed") && Text(canvas,"sculpt").Length>0);
    internal static bool MeshToolOwnsInput(Control canvas,InputEvent input)
    {
        if(OwnsPointer(canvas) || Text(canvas,"sculpt").Length>0 || Text(canvas,"_create").Length>0)return true;
        // A remembered face-mode push/pull setting must not intercept the
        // armature editor after the user has explicitly selected a rig tool.
        if(canvas is KiwiModelViewport { rig_tool: KiwiRigViewport { editor: { enabled: true } } })return false;
        var session=canvas.Get("session").As<RefCounted>();
        return session!=null && session.Get("mode").AsString()=="Face" &&
            (Flag(canvas,"push_pull") || input is InputEventMouse { AltPressed: true });
    }
    private static float CreationGrid(Control canvas, bool controlHeld)
    {
        float step = canvas.Get("grid_step").AsSingle();
        return Flag(canvas, "snap") != controlHeld && Text(canvas, "snap_kind") == "Grid" &&
            float.IsFinite(step) && step > 0 ? step : 0;
    }
    private static Vector3 SnapCreationPoint(Control canvas, Vector2 screen, Vector3 point, bool controlHeld)
    {
        float grid = CreationGrid(canvas, controlHeld);
        if (grid > 0) { point.X = Mathf.Snapped(point.X, grid); point.Z = Mathf.Snapped(point.Z, grid); }
        else if (Flag(canvas, "snap") != controlHeld && Text(canvas, "snap_kind") != "Grid")
        {
            using var target = Transforms(canvas).snap_creation_target(canvas, screen);
            if (target.Count > 0) point = target["point"].AsVector3();
        }
        return point;
    }
    public void start_creation(Control canvas, string kind)
    {
        var model = (KiwiModelViewport)canvas;
        cancel_sculpt(canvas);
        // A drawing tool owns the pointer immediately. End any in-progress
        // transform first so its release cannot be intercepted by the new tool.
        if(model._extruding)Transforms(canvas).finish_extrusion(canvas,true);
        if(model._drag)Transforms(canvas).finish_transform(canvas,true);
        if(kind.Length>0)canvas.Get("rig_tool").As<RefCounted>()?.Call("finish",true);
        // Sketch outlines do not own a transaction until their depth phase.
        // Switching tools during the outline must leave unrelated edits alone.
        bool sketchOutline = model._create_phase == 1 &&
            model._create.EndsWith("Sketch on surface", StringComparison.Ordinal);
        if (model._create_phase > 0 && !sketchOutline && model.session is { } activeSession)
        {
            bool surface=model._create.EndsWith(" on surface",StringComparison.Ordinal);
            bool ownsSurface=surface && model.SurfaceCreationToken.Length>0 &&
                activeSession.document==model.SurfaceSketchDocument &&
                activeSession._gesture.TryGetValue("surface_creation_token",out var token) && token.AsString()==model.SurfaceCreationToken;
            bool ownsPrimitive=!surface && model.PrimitiveCreationToken.Length>0 &&
                activeSession.document==model.PrimitiveCreationDocument &&
                activeSession._gesture.TryGetValue("primitive_creation_token",out var primitiveToken) && primitiveToken.AsString()==model.PrimitiveCreationToken;
            if(ownsSurface||ownsPrimitive)activeSession.cancel();
        }
        model._create_component = null;
        model.TubePath.Clear();
        model.SurfaceSketch.Clear();
        model.SurfaceSketchDocument = null;
        model.SurfaceCreationToken = "";
        model.PrimitiveCreationDocument = null;model.PrimitiveCreationToken = "";
        model.RetopologyDraftResources.Clear();
        model.RetopologyPoints.Clear();
        model.RetopologySketching = false;
        model.RetopologyDragPoint = -1;
        model.RetopologyDragInserted = false;
        model.RetopologySnapEdges = Array.Empty<Vector2I>();
        model.RetopologySnapVertices = Array.Empty<int>();
        model.RetopologySnapMeshId = 0;
        model.RetopologyReference = "";
        model.RetopologyTarget = "";
        model.RetopologyNormal = Vector3.Zero;
        model._create = kind;
        if (kind == "Retopology face" && model.session?.primary() is KiwiModelComponent selected &&
            selected.mesh != null && selected.binding == null && selected.skin_mesh == null &&
            selected.parameters.TryGetValue("retopology_surface", out var retopology) && retopology.AsBool() &&
            model.session.document.editable_component(selected)) model.RetopologyTarget = selected.id;
        model._create_phase = 0;
        model.sculpt = "";
        if (kind == "Tube")
        {
            model.TubePlane = model.camera.GlobalBasis;
            model.TubeOrigin = model.target;
            model.TubeCursor = model.TubeOrigin;
            model.TubeRadius = .15f;
        }
        canvas.GrabFocus();
        model.overlay.QueueRedraw();
    }

    private static bool TubeInput(KiwiModelViewport canvas, InputEvent input)
    {
        if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } radiusWheel)
        {
            float scale = radiusWheel.ButtonIndex == MouseButton.WheelUp ? 1.12f : 1f / 1.12f;
            canvas.TubeRadius = Mathf.Clamp(canvas.TubeRadius * scale, .005f, 10f);
            canvas.overlay.QueueRedraw();
            return true;
        }
        if (input is InputEventMouse mouse)
        {
            Vector3 hit = Transforms(canvas).screen_plane(canvas, mouse.Position, canvas.TubeOrigin, canvas.TubePlane.Z);
            float grid = CreationGrid(canvas, mouse.CtrlPressed);
            if (grid > 0)
            {
                Vector3 local = canvas.TubePlane.Inverse() * (hit - canvas.TubeOrigin);
                hit = canvas.TubeOrigin + canvas.TubePlane * new Vector3(
                    Mathf.Snapped(local.X, grid), Mathf.Snapped(local.Y, grid), 0);
            }
            else if (canvas.snap != mouse.CtrlPressed && canvas.snap_kind != "Grid")
            {
                using var target = Transforms(canvas).snap_creation_target(canvas, mouse.Position);
                if (target.Count > 0) hit = target["point"].AsVector3();
            }
            canvas.TubeCursor = hit;
            if (mouse is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }
                && canvas.TubePath.Count < 128
                && (canvas.TubePath.Count == 0 || canvas.TubePath[^1].DistanceSquaredTo(hit) > .000001f))
                canvas.TubePath.Add(hit);
        }
        else if (input is InputEventKey { Pressed: true } key)
        {
            if (key.Keycode is Key.Enter or Key.KpEnter)
            {
                if (canvas.TubePath.Count < 2)
                {
                    canvas.EmitSignal("notice", "Place two or more path points to create a tube.");
                    return true;
                }
                Vector3 start = canvas.TubePath[0];
                var parameters = new Settings { ["path"] = canvas.TubePath.Select(point => point - start).ToArray(), ["radius"] = canvas.TubeRadius };
                canvas.session?.add("Tube", parameters, start);
            }
            else if (key.Keycode == Key.Backspace && canvas.TubePath.Count > 0)
            {
                canvas.TubePath.RemoveAt(canvas.TubePath.Count - 1);
            }

            if (key.Keycode is Key.Enter or Key.KpEnter or Key.Escape)
            {
                canvas.TubePath.Clear();
                canvas._create = "";
                canvas.EmitSignal("gesture_finished");
            }
        }
        canvas.overlay.QueueRedraw();
        return true;
    }

    public bool creation_input(Control canvas, InputEvent input)
    {
        string kind = Text(canvas, "_create"); if (kind.Length == 0) return false;
        if (kind == "Tube") return TubeInput((KiwiModelViewport)canvas, input);
        if (kind == "Align face") return AlignFaceInput((KiwiModelViewport)canvas, input);
        if (kind == "Project vertices") return ProjectVerticesInput((KiwiModelViewport)canvas, input);
        if (kind == "Refit retopology") return ProjectVerticesInput((KiwiModelViewport)canvas, input, refit: true);
        if (kind == "Retopology face") return RetopologyInput((KiwiModelViewport)canvas, input);
        var activeViewport=(KiwiModelViewport)canvas;
        bool outlineOnly=activeViewport._create_phase==1&&kind.EndsWith("Sketch on surface",StringComparison.Ordinal);
        if(activeViewport._create_phase>0&&!outlineOnly&&
            activeViewport.session is { } activeSession&&activeSession._gesture.Count==0)
        {
            // History already canceled this draft. A later mouse release or
            // click must not commit its detached component into another edit.
            activeViewport._create_phase=0;activeViewport._create="";activeViewport._create_component=null;
            activeViewport.CreationTarget="";activeViewport.SurfaceSketch.Clear();activeViewport.SurfaceSketchDocument=null;activeViewport.SurfaceCreationToken="";activeViewport.PrimitiveCreationDocument=null;activeViewport.PrimitiveCreationToken="";
            canvas.EmitSignal("gesture_finished");activeViewport.overlay.QueueRedraw();
            return true;
        }
        if (kind.EndsWith(" on surface", StringComparison.Ordinal))
        {
            bool cut = kind.StartsWith("Cut ", StringComparison.Ordinal);
            return SurfaceCreationInput((KiwiModelViewport)canvas, input, kind[(cut ? 4 : 0)..^" on surface".Length], cut);
        }
        var session = canvas.Get("session").As<RefCounted>(); int phase = canvas.Get("_create_phase").AsInt32();
        if(phase>0)
        {
            var currentDocument=session.Get("document").As<KiwiModelDocument>();
            var gesture=session.Get("_gesture").AsGodotDictionary();
            bool owns=currentDocument==activeViewport.PrimitiveCreationDocument&&activeViewport.PrimitiveCreationToken.Length>0&&
                gesture.TryGetValue("primitive_creation_token",out var token)&&token.AsString()==activeViewport.PrimitiveCreationToken&&
                activeViewport._create_component is { } draft&&currentDocument?.component(draft.id)==draft;
            if(!owns)
            {
                activeViewport._create_phase=0;activeViewport._create="";activeViewport._create_component=null;
                activeViewport.PrimitiveCreationDocument=null;activeViewport.PrimitiveCreationToken="";
                canvas.EmitSignal("gesture_finished");canvas.EmitSignal("notice","The model changed; draw the primitive again.");return true;
            }
        }
        if (input is InputEventKey { Pressed: true, Keycode: Key.Escape })
        { if (phase > 0) session.Call("cancel"); canvas.Set("_create_component", default(Variant)); canvas.Set("_create", ""); canvas.Set("_create_phase", 0);activeViewport.PrimitiveCreationDocument=null;activeViewport.PrimitiveCreationToken=""; canvas.EmitSignal("gesture_finished"); return true; }
        if (input is InputEventMouseButton mouse && mouse.ButtonIndex == MouseButton.Left)
        {
            if (mouse.Pressed && phase == 0)
            {
                if (session.Get("_gesture").AsGodotDictionary().Count > 0)
                {
                    canvas.EmitSignal("notice", "Finish the current edit before drawing a primitive.");
                    return true;
                }
                var document=session.Get("document").As<KiwiModelDocument>();session.Call("begin");
                if(session.Get("document").AsGodotObject()!=document||session.Get("_gesture").AsGodotDictionary().Count==0)
                {session.Call("cancel");canvas.EmitSignal("notice","The model changed; begin drawing again.");return true;}
                activeViewport.PrimitiveCreationDocument=document;activeViewport.PrimitiveCreationToken=Guid.NewGuid().ToString("N");
                session.Get("_gesture").AsGodotDictionary()["primitive_creation_token"]=activeViewport.PrimitiveCreationToken;
                canvas.Set("_start", mouse.Position); canvas.Set("_create_origin", SnapCreationPoint(canvas, mouse.Position, Transforms(canvas).screen_plane(canvas, mouse.Position, Vector3.Zero, Vector3.Up), mouse.CtrlPressed));
                var item = new KiwiModelComponent(); string id = Guid.NewGuid().ToString("N");
                var parameters = _primitives.defaults(kind);
                float initialHeight = parameters.GetValueOrDefault("height", 1.0).AsSingle();
                item.Set("id", id); item.Set("title", kind); item.Set("generator", kind);
                item.Set("parameters", parameters); item.Set("mesh", _primitives.create(kind, parameters));
                item.Set("transform", new Transform3D(Basis.Identity, canvas.Get("_create_origin").AsVector3() + Vector3.Up * (initialHeight * .5f)));
                canvas.Set("_create_component", item);
                session.Get("document").As<Resource>().Get("components").AsGodotArray().Add(item); var selected = session.Get("selected").AsGodotArray<string>(); selected.Clear(); selected.Add(id); session.Set("mode", "Object"); session.Set("elements", Array.Empty<int>()); canvas.Set("_create_phase", 1);
            }
            else if (!mouse.Pressed && phase == 1) { canvas.Set("_create_phase", 2); canvas.Set("_start", mouse.Position); }
            else if (mouse.Pressed && phase == 2) { session.Call("commit", "Draw " + kind); canvas.Set("_create_component", default(Variant)); canvas.Set("_create", ""); canvas.Set("_create_phase", 0);activeViewport.PrimitiveCreationDocument=null;activeViewport.PrimitiveCreationToken=""; canvas.EmitSignal("gesture_finished"); }
            return true;
        }
        if (input is InputEventMouseMotion motion && phase > 0)
        {
            var item = canvas.Get("_create_component").As<Resource>(); var parameters = item.Get("parameters").AsGodotDictionary().Duplicate();
            float height = .001f;
            if (phase == 2)
            {
                Vector2 start = canvas.Get("_start").AsVector2();
                Vector3 pivot = canvas.Get("_create_origin").AsVector3();
                // Measure on a camera-facing plane so the height gesture
                // scales naturally with perspective and orthographic zoom.
                Vector3 dragStart = Transforms(canvas).screen_plane(canvas, start, pivot, Vector3.Zero);
                Vector3 dragEnd = Transforms(canvas).screen_plane(canvas, new Vector2(start.X, motion.Position.Y), pivot, Vector3.Zero);
                height = dragStart.DistanceTo(dragEnd);
                float grid = CreationGrid(canvas, motion.CtrlPressed);
                if (grid > 0) height = Mathf.Snapped(height, grid);
                height = Mathf.Max(.001f, height);
            }
            Transform3D transform = item.Get("transform").AsTransform3D();
            if (phase == 1) { Vector3 origin = canvas.Get("_create_origin").AsVector3(), end = SnapCreationPoint(canvas, motion.Position, Transforms(canvas).screen_plane(canvas, motion.Position, origin, Vector3.Up), motion.CtrlPressed); end.Y = origin.Y; Vector3 size = (end - origin).Abs().Max(new Vector3(.001f, .001f, .001f)); float initialHeight = Mathf.Max(size.X, size.Z); size.Y = initialHeight; float radius = initialHeight * .5f; parameters["size"] = size; if (kind != "Rounded box") parameters["radius"] = radius; parameters["height"] = initialHeight; if (kind is "Pipe" or "Ring") parameters["hole"] = radius * .65f; transform.Origin = (origin + end) * .5f + Vector3.Up * (initialHeight * .5f); }
            else { parameters["height"] = height; Vector3 dimensions = parameters.TryGetValue("size", out var found) ? found.AsVector3() : Vector3.One; dimensions.Y = height; parameters["size"] = dimensions; transform.Origin.Y = canvas.Get("_create_origin").AsVector3().Y + height * .5f; }
            item.Set("transform", transform); item.Set("parameters", parameters); item.Set("mesh", _primitives.create(kind, parameters)); session.EmitSignal("changed");
        }
        return true;
    }

    public void cancel_sculpt(Control canvas)
    {
        if (!Flag(canvas, "_pressed") || Text(canvas, "sculpt").Length == 0) return;
        var session = canvas.Get("session").As<RefCounted>();
        var viewport=(KiwiModelViewport)canvas;
        bool owns=session!=null&&OwnsSculptGesture(viewport,session);
        var document=session?.Get("document").As<Resource>();
        if(owns&&document!=null)foreach(var raw in document.Get("components").AsGodotArray())
        {
            var item=raw.As<Resource>();
            foreach(string marker in new[]{"weighted_transform_preview","rigid_transform_preview","skin_transform_preview","imported_morph_transform_preview"})
                if(item.HasMeta(marker))item.RemoveMeta(marker);
        }
        if(owns)session?.Call("cancel");
        viewport.MeshGestureDocument=null;viewport.MeshGestureToken="";
        canvas.Set("_pressed", false); canvas.Set("_transform_component_id", "");
        Transforms(canvas).clear_sculpt_cache();
        canvas.EmitSignal("gesture_finished");
        canvas.Call("request_sync");
    }

    public void handle(Control canvas, InputEvent input)
    {
        var overlay = canvas.Get("overlay").As<Control>(); var session = canvas.Get("session").As<RefCounted>(); var camera = canvas.Get("camera").As<Camera3D>(); var transforms = Transforms(canvas); var picking = Picking(canvas); var navigation = Navigation(canvas);
        bool navigating = Flag(canvas, "_navigating"), panning = Flag(canvas, "_panning"), orbiting = Flag(canvas, "_orbiting");
        bool ownsPointer=MeshToolOwnsInput(canvas,input);
        if (!ownsPointer && !navigating && !panning && !orbiting && canvas.Get("groom_tool").As<RefCounted>().Call("handle", input).AsBool()) { overlay.QueueRedraw(); canvas.AcceptEvent(); return; }
        var rig = canvas.Get("rig_tool").As<RefCounted>(); if (rig != null && !ownsPointer && !navigating && !panning && !orbiting && rig.Call("handle_event", input).AsBool()) { overlay.QueueRedraw(); canvas.AcceptEvent(); return; }
        if (input is InputEventMouseMotion motion)
        {
            Vector2 previous = canvas.Get("_mouse").AsVector2(); canvas.Set("_mouse", motion.Position);
            if (navigating || orbiting) { canvas.Set("yaw", canvas.Get("yaw").AsSingle() - motion.Relative.X * .006f); canvas.Set("pitch", Mathf.Clamp(canvas.Get("pitch").AsSingle() - motion.Relative.Y * .006f, -Mathf.Pi * .495f, Mathf.Pi * .495f)); navigation.update_camera(canvas); }
            else if (panning) { canvas.Set("target", canvas.Get("target").AsVector3() + (-camera.Basis.X * motion.Relative.X + camera.Basis.Y * motion.Relative.Y) * canvas.Get("distance").AsSingle() * .0015f); navigation.update_camera(canvas); }
            else if (creation_input(canvas, input)) { }
            else if (Flag(canvas, "_extruding")) transforms.update_extrusion(canvas, motion.Position, motion.CtrlPressed);
            else if (Flag(canvas, "_drag")) transforms.update_transform(canvas, motion.Position, motion.CtrlPressed);
            else if (Flag(canvas, "_pressed") && Text(canvas, "sculpt").Length > 0) transforms.sculpt_at(canvas, motion.Position, previous, motion.CtrlPressed);
            else if (Flag(canvas, "_pressed") && motion.Position.DistanceTo(canvas.Get("_start").AsVector2()) > 5) canvas.Set("_box", true);
            overlay.QueueRedraw(); canvas.AcceptEvent(); return;
        }
        if (input is InputEventMouseButton mouse)
        {
            canvas.GrabFocus();
            if (mouse.ButtonIndex == MouseButton.Right)
            {
                if (Flag(canvas, "_extruding")) transforms.finish_extrusion(canvas, true);
                else if (Flag(canvas, "_drag")) transforms.finish_transform(canvas, true);
                else if (mouse.Pressed && Flag(canvas, "_pressed") && Text(canvas, "sculpt").Length > 0)
                {
                    cancel_sculpt(canvas); overlay.QueueRedraw();
                }
                else canvas.Set("_navigating", mouse.Pressed);
                canvas.AcceptEvent(); return;
            }
            if (mouse.ButtonIndex == MouseButton.Middle) { canvas.Set("_panning", mouse.Pressed && mouse.ShiftPressed); canvas.Set("_orbiting", mouse.Pressed && !mouse.ShiftPressed); canvas.AcceptEvent(); return; }
            if ((mouse.ButtonIndex == MouseButton.WheelUp || mouse.ButtonIndex == MouseButton.WheelDown) && mouse.Pressed)
            {
                float factor = mouse.ButtonIndex == MouseButton.WheelDown ? 1.12f : 1 / 1.12f;
                if (navigating) canvas.Set("fly_speed", Mathf.Clamp(canvas.Get("fly_speed").AsSingle() / factor, .1f, 100));
                else if (mouse.ShiftPressed && (Text(canvas, "sculpt").Length > 0 || Flag(canvas, "proportional"))) canvas.Set("radius", Mathf.Clamp(canvas.Get("radius").AsSingle() / factor, .02f, 100));
                else { canvas.Set("distance", Mathf.Clamp(canvas.Get("distance").AsSingle() * factor, camera.Near * 2, 1000)); camera.Size = Mathf.Clamp(camera.Size * factor, .001f, 1000); navigation.update_camera(canvas); }
                canvas.AcceptEvent(); return;
            }
            if (creation_input(canvas, input)) { canvas.AcceptEvent(); return; } if (mouse.ButtonIndex != MouseButton.Left) return;
            if (mouse.Pressed)
            {
                Vector2 compass = new(canvas.Size.X - 42, 38); var directions = new[] { Vector3.Right, Vector3.Up, Vector3.Back };
                for (int i = 0; i < 3; i++) { Vector3 direction = camera.Basis.Inverse() * directions[i]; if (mouse.Position.DistanceTo(compass + new Vector2(direction.X, -direction.Y) * 22) < 9) { navigation.set_view(canvas, (mouse.ShiftPressed ? new[] { "Left", "Bottom", "Back" } : new[] { "Right", "Top", "Front" })[i]); canvas.AcceptEvent(); return; } }
                if (Flag(canvas, "_modal")) { transforms.finish_transform(canvas, false); canvas.AcceptEvent(); return; }
                canvas.Set("_start", mouse.Position); canvas.Set("_mouse", mouse.Position);
                if (Text(canvas, "sculpt").Length == 0 && (Flag(canvas, "push_pull") || mouse.AltPressed) && session.Get("mode").AsString() == "Face") transforms.begin_extrusion(canvas, mouse.Position);
                else if (Text(canvas, "sculpt").Length > 0)
                {
                    if(session.Get("_gesture").AsGodotDictionary().Count>0)
                    {canvas.EmitSignal("notice","Finish the current edit before sculpting.");canvas.AcceptEvent();return;}
                    var active=session.Call("primary").As<KiwiModelComponent>();
                    var native=session as KiwiModelSession;
                    string reason=active==null||native==null?"Select a mesh to sculpt.":SculptPreflight(native,active);
                    if(reason.Length==0&&active!=null&&Flag(canvas,"sculpt_remesh") &&
                        (active.binding!=null || active.geometry_source!=null || ModelSessionEdits.HasActiveModifiers(active)))
                        reason="Disable automatic remeshing before sculpting a bound, imported, or modifier-driven mesh.";
                    bool soft=active?.binding is { rigid_bone_id.Length: 0 };
                    bool shaped=active?.geometry_source is ArrayMesh shapeSource && shapeSource.GetBlendShapeCount()>0 && !soft;
                    if(reason.Length==0 && shaped && active!=null && ModelSessionEdits.HasActiveModifiers(active))
                        reason="Apply the mesh's modifiers before sculpting imported shape targets.";
                    if(reason.Length==0 && shaped && active?.mesh is { } shapedMesh &&
                        active.geometry_source_hash!=GD.Hash(new Godot.Collections.Array
                            {shapedMesh.vertices,shapedMesh.faces,shapedMesh.uv,shapedMesh.materials,shapedMesh.corner_colors}))
                        reason="The imported shape source is stale; restore or rebind it before sculpting.";
                    if(reason.Length==0&&soft&&!picking.TrySkinProjection(canvas,active!,out _))
                        reason="The posed skin cannot be mapped safely to editable vertices.";
                    if(reason.Length==0&&shaped&&active?.geometry_source is ArrayMesh checkedSource &&
                        ModelViewportPicking.ShapeWeights(active,checkedSource).Any(weight=>weight!=0) &&
                        !picking.TryShapeOffsets(canvas,active,out _))
                        reason="The active shape targets cannot be matched safely to editable vertices.";
                    if(reason.Length>0){canvas.EmitSignal("notice",reason);canvas.AcceptEvent();return;}
                    var document=session.Get("document").As<Resource>();
                    session.Call("begin");
                    if(session.Get("document").As<Resource>()!=document||session.Call("primary").AsGodotObject()!=active)
                    {session.Call("cancel");canvas.EmitSignal("notice","The selection changed; start the sculpt stroke again.");canvas.AcceptEvent();return;}
                    var sculptViewport=(KiwiModelViewport)canvas;sculptViewport.MeshGestureDocument=document as KiwiModelDocument;
                    sculptViewport.MeshGestureToken=Guid.NewGuid().ToString("N");
                    session.Get("_gesture").AsGodotDictionary()["sculpt_gesture_token"]=sculptViewport.MeshGestureToken;
                    if(active!.binding!=null)
                    {
                        active.SetMeta("weighted_transform_preview",true);
                        if(active.binding.rigid_bone_id.Length>0)active.SetMeta("rigid_transform_preview",true);
                    }
                    if(soft)active.SetMeta("skin_transform_preview",true);
                    if(shaped)active.SetMeta("imported_morph_transform_preview",true);
                    canvas.Set("_transform_component_id",active.id);
                    canvas.Set("_pressed", true);transforms.sculpt_at(canvas, mouse.Position, mouse.Position, mouse.CtrlPressed);
                }
                else { int handle = !mouse.ShiftPressed && !mouse.CtrlPressed ? picking.handle_at(canvas, mouse.Position, canvas.Call("geometry").AsGodotDictionary()) : -2; if (handle != -2) transforms.begin_transform(canvas, handle, mouse.Position, false); else canvas.Set("_pressed", true); }
            }
            else
            {
                if (Flag(canvas, "_extruding")) transforms.finish_extrusion(canvas, false);
                else if (Flag(canvas, "_drag")) transforms.finish_transform(canvas, false);
                else if (Flag(canvas, "_pressed") && Text(canvas, "sculpt").Length > 0)
                {
                    if(!OwnsSculptGesture((KiwiModelViewport)canvas,session))
                    {cancel_sculpt(canvas);overlay.QueueRedraw();canvas.AcceptEvent();return;}
                    bool remesh = Flag(canvas, "sculpt_remesh");
                    var active = session.Call("primary").As<KiwiModelComponent>();
                    string targetId=canvas.Get("_transform_component_id").AsString();
                    bool weighted=active!=null&&active.HasMeta("weighted_transform_preview")&&active.GetMeta("weighted_transform_preview").AsBool();
                    bool rigid=active!=null&&active.HasMeta("rigid_transform_preview")&&active.GetMeta("rigid_transform_preview").AsBool();
                    bool skin=active!=null&&active.HasMeta("skin_transform_preview");
                    bool shaped=active!=null&&active.HasMeta("imported_morph_transform_preview");
                    var gesture = session.Get("_gesture").AsGodotDictionary();
                    var source = gesture.GetValueOrDefault("document", default).As<Resource>();
                    var original = active == null ? null : source?.Call("component", active.id).As<KiwiModelComponent>();
                    bool changed = active?.mesh != null && original?.mesh != null &&
                        !original.mesh.vertices.SequenceEqual(active.mesh.vertices);
                    string error = active==null || active.id!=targetId || original?.mesh==null
                        ? "The selection changed; the sculpt stroke was canceled."
                        : skin && !picking.TrySkinProjection(canvas,active,out _)
                        ? "The skin pose or binding changed; the sculpt stroke was canceled."
                        : shaped && !ModelViewportPicking.SameShapeValues(original,active)
                        ? "The shape values changed; the sculpt stroke was canceled."
                        : remesh && changed ? session.Call("remesh_active", canvas.Get("sculpt_remesh_resolution").AsInt32()).AsString() : "";
                    foreach(var raw in session.Get("document").As<Resource>().Get("components").AsGodotArray())
                    {
                        var item=raw.As<Resource>();
                        foreach(string marker in new[]{"weighted_transform_preview","rigid_transform_preview","skin_transform_preview","imported_morph_transform_preview"})
                            if(item.HasMeta(marker))item.RemoveMeta(marker);
                    }
                    canvas.Set("_transform_component_id", "");
                    if(error.Length==0&&!remesh&&changed&&weighted&&source!=null)
                        error=session.Call(rigid?"complete_rigid_vertex_transform":"complete_weighted_vertex_transform",source).AsString();
                    else if (error.Length==0 && !remesh && changed && active is { geometry_source: not null } imported)
                    {
                        // A sculpt stroke changes positions but retains topology.
                        // Rebuild the imported render surfaces and shape targets
                        // from the pre-stroke snapshot before committing, just
                        // as a direct vertex transform does.
                        error = imported.geometry_source is ArrayMesh
                            ? session.Call("complete_imported_morph_vertex_transform", source).AsString()
                            : "This imported mesh cannot preserve its source surfaces during sculpting; the stroke was canceled.";
                    }
                    if (error.Length > 0) { session.Call("cancel"); canvas.EmitSignal("notice", error); }
                    else session.Call("commit", remesh ? "Sculpt and voxel remesh" : Text(canvas, "sculpt") + " deformation");
                    ((KiwiModelViewport)canvas).MeshGestureDocument=null;((KiwiModelViewport)canvas).MeshGestureToken="";
                    transforms.clear_sculpt_cache();
                    canvas.EmitSignal("gesture_finished");
                }
                else if (Flag(canvas, "_box")) picking.box_select(canvas, new Rect2(canvas.Get("_start").AsVector2(), mouse.Position - canvas.Get("_start").AsVector2()).Abs(), mouse.ShiftPressed || mouse.CtrlPressed);
                else if (Flag(canvas, "_pressed")) picking.select_at(canvas, mouse.Position, mouse.ShiftPressed || mouse.CtrlPressed);
                canvas.Set("_pressed", false); canvas.Set("_box", false);
            }
            canvas.AcceptEvent(); return;
        }
        if (input is not InputEventKey key || !key.Pressed || key.Echo || navigating) return;
        if (creation_input(canvas, input)) { canvas.AcceptEvent(); return; }
        if (key.Keycode == Key.Escape && Flag(canvas, "_pressed") && Text(canvas, "sculpt").Length > 0)
        {
            cancel_sculpt(canvas);
            overlay.QueueRedraw();
            canvas.AcceptEvent();
            return;
        }
        if (key.CtrlPressed && key.Keycode is Key.Z or Key.Y &&
            Flag(canvas, "_pressed") && Text(canvas, "sculpt").Length > 0)
        {
            // History cancels an in-progress transaction first. Also release
            // the viewport gesture immediately so a later mouse release does
            // not try to commit a transaction that no longer exists.
            cancel_sculpt(canvas);
            overlay.QueueRedraw();
            canvas.AcceptEvent();
            return;
        }
        if (Flag(canvas, "_extruding") || Flag(canvas, "_drag"))
        {
            bool extrusion = Flag(canvas, "_extruding"); string field = extrusion ? "_extrude_numeric" : "_numeric";
            if (key.Keycode == Key.Escape) { if (extrusion) transforms.finish_extrusion(canvas, true); else transforms.finish_transform(canvas, true); }
            else if (key.Keycode == Key.Enter) { if (extrusion) transforms.finish_extrusion(canvas, false); else transforms.finish_transform(canvas, false); }
            else if (!extrusion && (key.Keycode == Key.X || key.Keycode == Key.Y || key.Keycode == Key.Z)) { canvas.Set("_axis", key.Keycode == Key.X ? 0 : key.Keycode == Key.Y ? 1 : 2); canvas.Set("_plane", key.ShiftPressed); }
            else if (key.Keycode == Key.Backspace) { string value = Text(canvas, field); canvas.Set(field, value.Length > 0 ? value[..^1] : ""); }
            else if (key.Unicode >= 32 && key.Unicode <= 127 && "0123456789.-".Contains((char)key.Unicode)) canvas.Set(field, Text(canvas, field) + (char)key.Unicode);
            if (extrusion) { if (Flag(canvas, "_extruding")) transforms.update_extrusion(canvas, canvas.Get("_mouse").AsVector2(), key.CtrlPressed); } else transforms.update_transform(canvas, canvas.Get("_mouse").AsVector2(), key.CtrlPressed);
            canvas.AcceptEvent(); return;
        }
        if (key.CtrlPressed)
        {
            if (key.Keycode == Key.Z) session.Call(key.ShiftPressed ? "redo" : "undo"); else if (key.Keycode == Key.Y) session.Call("redo");
            else if (key.Keycode == Key.D)
            {
                if(session.Get("_gesture").AsGodotDictionary().Count>0)
                {
                    canvas.EmitSignal("notice", "Finish the current edit before duplicating.");
                    return;
                }
                if (session.Get("mode").AsString() == "Face")
                {
                    bool duplicated = session.Call("duplicate_faces", true).AsBool();
                    if (!duplicated && session.Get("last_edit_error").AsString() is { Length: > 0 } error)
                        canvas.EmitSignal("notice", error);
                }
                else
                    session.Call("duplicate_selected", true);
                if (session.Get("_gesture").AsGodotDictionary().Count > 0)
                {
                    canvas.Set("tool", "Move");
                    if (!transforms.begin_transform(canvas, -1, canvas.Get("_mouse").AsVector2(), true))
                        session.Call("cancel");
                }
            }
            else if (key.Keycode == Key.A) canvas.EmitSignal("command_requested", "Select all"); else if (key.Keycode == Key.I) canvas.EmitSignal("command_requested", "Invert selection"); else return;
        }
        else if (key.Keycode >= Key.Key1 && key.Keycode <= Key.Key4) { session.Set("mode", new[] { "Object", "Vertex", "Edge", "Face" }[(int)(key.Keycode - Key.Key1)]); session.Set("elements", Array.Empty<int>()); session.EmitSignal("changed"); }
        else if (key.Keycode == Key.W || key.Keycode == Key.E || key.Keycode == Key.R) { cancel_sculpt(canvas); canvas.Set("tool", key.Keycode == Key.W ? "Move" : key.Keycode == Key.E ? "Rotate" : "Scale"); canvas.Set("sculpt", ""); overlay.QueueRedraw(); canvas.EmitSignal("gesture_finished"); }
        else if (key.Keycode == Key.G || key.Keycode == Key.S) { cancel_sculpt(canvas); canvas.Set("sculpt", ""); canvas.Set("tool", key.Keycode == Key.G ? "Move" : "Scale"); transforms.begin_transform(canvas, -1, canvas.Get("_mouse").AsVector2(), true); }
        else if (key.Keycode == Key.F) canvas.Call("frame", key.ShiftPressed);
        else if (key.Keycode == Key.Tab) { session.Set("mode", session.Get("mode").AsString() == "Object" ? "Face" : "Object"); session.Set("elements", Array.Empty<int>()); session.EmitSignal("changed"); }
        else if (key.Keycode == Key.Delete || key.Keycode == Key.Backspace)
        {
            int[] originalElements = session.Get("elements").AsInt32Array();
            if (canvas is KiwiModelViewport mirrorCanvas && mirrorCanvas.transform_symmetry is >= 0 and < 3)
                if (!ModelWorkspaceOperations.ExpandMirrorSelection(mirrorCanvas)) { canvas.AcceptEvent(); return; }
            int[] expanded = session.Get("elements").AsInt32Array();
            bool mirrored = !originalElements.SequenceEqual(expanded);
            if (mirrored)
            {
                session.Set("elements", originalElements);
                session.Call("begin");
                session.Set("elements", expanded);
            }
            var outcome = session.Call("delete_selected");
            if (mirrored && session.Get("_gesture").AsGodotDictionary().Count > 0) session.Call("cancel");
            canvas.EmitSignal("notice", outcome);
        }
        else if (key.Keycode == Key.Space) canvas.EmitSignal("command_requested", "Search");
        else if (key.Keycode == Key.Escape) { canvas.Set("sculpt", ""); session.Call("cancel"); overlay.QueueRedraw(); }
        else return;
        canvas.AcceptEvent();
    }
}
