using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class ModelViewportInput
{
    private static bool AlignFaceInput(KiwiModelViewport canvas, InputEvent input)
    {
        void Finish()
        {
            canvas._create = "";
            canvas.EmitSignal("gesture_finished");
            canvas.overlay.QueueRedraw();
        }
        if (input is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            Finish();
            return true;
        }
        if (input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click ||
            canvas.session is not { } session || session.primary() is not { mesh: { } mesh } component ||
            session.elements.Length != 1 || session.elements[0] < 0 || session.elements[0] >= mesh.faces.Count) return true;
        var lookup = ModelDocumentOperations.Lookup(session.document);
        if (!ModelDocumentOperations.Accessible(lookup, component, true)) return true;
        var excluded = new Godot.Collections.Array<string>(lookup.Keys.Where(id =>
            id == component.id || ModelDocumentOperations.Descendant(lookup, id, component.id)));
        using var hit = canvas.pick_reference(click.Position, excluded);
        if (hit.Count == 0)
        {
            canvas.EmitSignal("notice", "Click a surface on another component.");
            return true;
        }
        Transform3D world = ModelDocumentOperations.WorldTransform(lookup, component);
        var parent = lookup.TryGetValue(component.parent_id, out var ancestor)
            ? ModelDocumentOperations.WorldTransform(lookup, ancestor) : Transform3D.Identity;
        if (!RigBindingGeometry.ValidTransform(world) || !RigBindingGeometry.ValidTransform(parent)) return true;
        int face = session.elements[0];
        Vector3 normal = (world.Basis.Inverse().Transposed() * mesh.normal(face)).Normalized();
        Vector3 target = -hit["normal"].AsVector3();
        if (normal.IsZeroApprox() || target.IsZeroApprox()) return true;
        var basis = new Basis(new Quaternion(normal, target)) * world.Basis;
        Vector3 origin = hit["point"].AsVector3() - basis * mesh.center(face);
        Transform3D local = parent.AffineInverse() * new Transform3D(basis, origin);
        session.action("Align face to surface", Callable.From(() => { component.transform = local; }));
        Finish();
        return true;
    }

    private bool SurfaceCreationInput(KiwiModelViewport canvas, InputEvent input, string primitive, bool cut)
    {
        if (canvas.session is not { } session) return false;
        int phase = canvas._create_phase;
        bool sketch = primitive == "Sketch";
        void Stop()
        {
            canvas._create_phase = 0;
            canvas._create = "";
            canvas._create_component = null;
            canvas.CreationTarget = "";
            canvas.SurfaceSketch.Clear();
            canvas.SurfaceSketchDocument = null;
            canvas.SurfaceCreationToken = "";
            canvas.EmitSignal("gesture_finished");
            canvas.overlay.QueueRedraw();
        }
        bool BeginCurrentDocument()
        {
            var document = session.document;
            session.begin();
            if (session.document == document && session._gesture.Count>0)
            {
                canvas.SurfaceSketchDocument=document;
                canvas.SurfaceCreationToken=Guid.NewGuid().ToString("N");
                session._gesture["surface_creation_token"]=canvas.SurfaceCreationToken;
                return true;
            }
            // Beginning a gesture can cancel a pending edit and restore a
            // different document. Its previously picked surface is stale.
            session.cancel();
            Stop();
            canvas.EmitSignal("notice", "The model changed; pick the surface again.");
            return false;
        }
        if(phase>0&&(!sketch||phase>=2))
        {
            bool owns=session.document==canvas.SurfaceSketchDocument&&canvas.SurfaceCreationToken.Length>0&&
                session._gesture.TryGetValue("surface_creation_token",out var token)&&token.AsString()==canvas.SurfaceCreationToken&&
                canvas._create_component is { } draft&&session.document.component(draft.id)==draft;
            if(!owns)
            {
                Stop();
                canvas.EmitSignal("notice","The model changed; draw the surface again.");
                return true;
            }
        }
        if (input is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            // Freehand outlines do not begin their document transaction until
            // the outline is finished. During that first phase, canceling the
            // sketch must not roll back some other edit started meanwhile.
            if (phase > 0 && (!sketch || phase >= 2)) session.cancel();
            Stop();
            return true;
        }
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } click)
        {
            if (click.Pressed && phase == 0)
            {
                if (session._gesture.Count > 0)
                {
                    canvas.EmitSignal("notice", "Finish the current edit before drawing on a surface.");
                    return true;
                }
                using var hit = cut ? canvas.pick(click.Position, new Godot.Collections.Array<string>()) :
                    canvas.pick_reference(click.Position, new Godot.Collections.Array<string>());
                if (hit.Count == 0)
                {
                    canvas.EmitSignal("notice", "Click a model surface to start drawing.");
                    return true;
                }
                string targetId = hit["id"].AsString();
                if (cut && session.document.component(targetId) is not { mesh: not null, binding: null, skin_mesh: null })
                {
                    canvas.EmitSignal("notice", "Choose an unbound solid mesh to cut.");
                    return true;
                }
                if (cut && session.document.component(targetId)?.geometry_source is ArrayMesh source && source.GetBlendShapeCount() > 0)
                {
                    canvas.EmitSignal("notice", "This surface cut cannot preserve the imported blend shapes.");
                    return true;
                }
                canvas.CreationTarget = targetId;
                var normal = hit["normal"].AsVector3();
                if (!normal.IsFinite() || normal.IsZeroApprox()) return true;
                Vector3 tangent = canvas.camera.GlobalBasis.X.Slide(normal).Normalized();
                if (tangent.IsZeroApprox()) tangent = canvas.camera.GlobalBasis.Y.Slide(normal).Normalized();
                if (tangent.IsZeroApprox()) return true;
                canvas.CreationSurface = new Basis(tangent, normal, tangent.Cross(normal));
                canvas._create_origin = canvas.CreationCenter = hit["point"].AsVector3();
                var item = new KiwiModelComponent { id = ActorData.new_id(), title = primitive, generator = primitive };
                canvas._create_component = item;
                canvas._create_phase = 1;
                canvas._start = click.Position;
                if (sketch)
                {
                    canvas.SurfaceSketchDocument = session.document;
                    canvas.SurfaceSketchRevision = session.revision;
                    canvas.SurfaceSketch.Add(Vector2.Zero);
                }
                else
                {
                    if (!BeginCurrentDocument()) return true;
                    AddDraft(item);
                    float minimum = SurfaceMinimum(canvas);
                    SetSurfacePrimitive(canvas, item, primitive, Vector2.One * minimum, minimum, cut);
                }
            }
            else if (!click.Pressed && phase == 1)
            {
                if (sketch && canvas._create_component is { } draft)
                {
                    if (session.document != canvas.SurfaceSketchDocument || session.revision != canvas.SurfaceSketchRevision ||
                        session._gesture.Count != 0)
                    {
                        Stop();
                        canvas.EmitSignal("notice", "The model changed; draw the surface sketch again.");
                        return true;
                    }
                    SampleSketch(canvas, click);
                    if (ModelSketchSolid.Outline(canvas.SurfaceSketch) is not { } outline)
                    {
                        Stop();
                        canvas.EmitSignal("notice", "Draw a closed outline with at least three corners and no crossing edges.");
                        return true;
                    }
                    float minimum = SurfaceMinimum(canvas);
                    draft.parameters = new Settings { ["sketch"] = outline, ["height"] = minimum };
                    draft.mesh = ModelSketchSolid.Prism(outline, 1);
                    draft.generator = "";
                    if (!BeginCurrentDocument()) return true;
                    AddDraft(draft);
                    UpdateSketchDepth(canvas, draft, minimum, cut);
                }
                canvas._create_phase = 2;
                canvas._start = click.Position;
            }
            else if (click.Pressed && phase == 2)
            {
                if (!cut)
                {
                    if (sketch && canvas._create_component is { } solid)
                    {
                        solid.mesh = ModelSketchSolid.Prism(solid.parameters["sketch"].AsVector2Array(),
                            solid.parameters["height"].AsSingle());
                        if (solid.mesh.validate() is { Length: > 0 } errors)
                        {
                            session.cancel();
                            Stop();
                            canvas.EmitSignal("notice", errors[0]);
                            return true;
                        }
                        solid.transform = new Transform3D(canvas.CreationSurface, solid.transform.Origin);
                        solid.generator = "";
                    }
                    session.commit("Draw " + primitive + " on surface");
                }
                else
                {
                    string error = "The cutter was unavailable.";
                    if (canvas._create_component is { } cutter && ApplySurfaceCut(session, canvas.CreationTarget, cutter, out error))
                        session.commit("Cut " + primitive.ToLowerInvariant() + " on surface");
                    else
                    {
                        session.cancel();
                        canvas.EmitSignal("notice", error);
                    }
                }
                Stop();
            }
            return true;
        }
        if (input is InputEventMouseMotion motion && phase > 0 && canvas._create_component is { } component)
        {
            Basis basis = canvas.CreationSurface;
            bool snap = canvas.snap != motion.CtrlPressed;
            float grid = Mathf.Max(.000000001f, (float)canvas.grid_step);
            if (phase == 1)
            {
                if (sketch)
                {
                    SampleSketch(canvas, motion);
                    return true;
                }
                Vector3 world = Transforms(canvas).screen_plane(canvas, motion.Position, canvas._create_origin, basis.Y);
                Vector3 delta = basis.Transposed() * (world - canvas._create_origin);
                if (snap) delta = delta.Snapped(Vector3.One * grid);
                var footprint = primitive == "Cylinder" ? Vector2.One * new Vector2(delta.X, delta.Z).Length() * 2 :
                    new Vector2(Mathf.Abs(delta.X), Mathf.Abs(delta.Z));
                canvas.CreationCenter = primitive == "Cylinder" ? canvas._create_origin :
                    canvas._create_origin + basis * new Vector3(delta.X, 0, delta.Z) * .5f;
                SetSurfacePrimitive(canvas, component, primitive, footprint, SurfaceMinimum(canvas), cut);
            }
            else
            {
                Vector2 direction = canvas.project(canvas.CreationCenter + basis.Y) - canvas.project(canvas.CreationCenter);
                float signed = direction.Length() > 2
                    ? (motion.Position - canvas._start).Dot(direction) / direction.LengthSquared()
                    : (canvas._start.Y - motion.Position.Y) * SurfaceMinimum(canvas);
                float height = snap ? Mathf.Snapped(Mathf.Abs(signed), grid) : Mathf.Abs(signed);
                if (sketch) UpdateSketchDepth(canvas, component, height, cut);
                else
                {
                    var previous = component.parameters["size"].AsVector3();
                    SetSurfacePrimitive(canvas, component, primitive, new Vector2(previous.X, previous.Z), height, cut);
                }
            }
        }
        return true;

        void AddDraft(KiwiModelComponent draft)
        {
            session.document.components.Add(draft);
            session.mode = "Object";
            session.select(draft.id);
        }
    }

    private static void SampleSketch(KiwiModelViewport canvas, InputEventMouse mouse)
    {
        if (mouse.Position.DistanceSquaredTo(canvas._start) < 16) return;
        var point = Transforms(canvas).screen_plane(canvas, mouse.Position, canvas._create_origin, canvas.CreationSurface.Y);
        var local = canvas.CreationSurface.Transposed() * (point - canvas._create_origin);
        var next = new Vector2(local.X, local.Z);
        if (canvas.snap != mouse.CtrlPressed)
            next = next.Snapped(Vector2.One * Mathf.Max(.000000001f, (float)canvas.grid_step));
        if (!next.IsFinite() || next == canvas.SurfaceSketch[^1]) return;
        if (canvas.SurfaceSketch.Count == ModelSketchSolid.MaximumPoints)
            for (int i = canvas.SurfaceSketch.Count - 2; i > 0; i -= 2) canvas.SurfaceSketch.RemoveAt(i);
        canvas.SurfaceSketch.Add(next);
        canvas._start = mouse.Position;
        canvas.overlay.QueueRedraw();
    }

    private static float SurfaceMinimum(KiwiModelViewport canvas)
    {
        Vector2 center = canvas.project(canvas.CreationCenter);
        float pixelsPerUnit = center.DistanceTo(canvas.project(canvas.CreationCenter + canvas.camera.GlobalBasis.X));
        return float.IsFinite(pixelsPerUnit) && pixelsPerUnit > .000001f
            ? Mathf.Clamp(1f / pixelsPerUnit, .000000001f, 1000f) : .000001f;
    }

    private static void UpdateSketchDepth(KiwiModelViewport canvas, KiwiModelComponent draft, float depth, bool cut)
    {
        if (!float.IsFinite(depth)) return;
        depth = Mathf.Max(SurfaceMinimum(canvas), depth);
        draft.parameters["height"] = depth;
        draft.transform = new Transform3D(canvas.CreationSurface * Basis.FromScale(new Vector3(1, depth, 1)),
            canvas.CreationCenter + canvas.CreationSurface.Y * depth * (cut ? -.5f : .5f));
        canvas.session?.EmitSignal("changed");
    }

    private void SetSurfacePrimitive(KiwiModelViewport canvas, KiwiModelComponent item, string kind, Vector2 footprint, float height, bool cut)
    {
        // Primitive generators enforce a minimum dimension of 0.001 units.
        // Keep the stored dimensions and placement consistent with the mesh.
        // Cylinders are generated from a radius, whose own minimum is .001.
        float minimum = Mathf.Max(kind == "Cylinder" ? .002f : .001f, SurfaceMinimum(canvas));
        footprint = footprint.Max(Vector2.One * minimum);
        height = Mathf.Max(minimum, height);
        Vector3 size = new(footprint.X, height, footprint.Y);
        item.parameters = new Settings { ["size"] = size, ["height"] = height, ["radius"] = footprint.X * .5f };
        item.mesh = (KiwiModelMesh)_primitives.create(kind, item.parameters);
        item.transform = new Transform3D(canvas.CreationSurface,
            canvas.CreationCenter + canvas.CreationSurface.Y * height * (cut ? -.5f : .5f));
        canvas.session?.EmitSignal("changed");
    }

    private bool ApplySurfaceCut(KiwiModelSession session, string targetId, KiwiModelComponent cutter, out string error)
    {
        var target = session.document.component(targetId);
        error = "The selected surface could not be cut.";
        if (target?.mesh == null || cutter.mesh == null) return false;
        var lookup = ModelDocumentOperations.Lookup(session.document);
        if (!ModelDocumentOperations.Accessible(lookup, target, true) || target.binding != null || target.skin_mesh != null)
        {
            error = "Choose a visible, unlocked, unbound mesh to cut.";
            return false;
        }
        if (target.geometry_source is ArrayMesh imported && imported.GetBlendShapeCount() > 0)
        {
            error = "This surface cut cannot preserve the imported blend shapes.";
            return false;
        }
        using var modifiers = new ModelModifiers();
        using var meshes = new ModelMeshOperations();
        using var source = modifiers.EvaluateInDocument(target, lookup);
        if (source.HasMeta("boolean_error") || source.Get("faces").AsGodotArray().Count + cutter.mesh.faces.Count > 2500)
        {
            error = "Surface cuts support up to 2,500 valid input faces.";
            return false;
        }
        var sourceTopology = new ModelMeshOperations.Snapshot(source);
        if (ModelGeometryOperations.Edges(sourceTopology.Faces).Any(edge => edge.Faces.Count != 2))
        {
            error = "The surface cut needs a closed mesh.";
            return false;
        }
        var world = session.document.world_transform(target);
        if (!RigBindingGeometry.ValidTransform(world)) return false;

        float depth = cutter.parameters["height"].AsSingle();
        float margin = Mathf.Clamp(depth * .03f, .001f, .02f);
        using var cutParameters = cutter.parameters.Duplicate();
        bool sketch = cutParameters.TryGetValue("sketch", out var outline);
        if (!sketch)
        {
            var size = cutParameters["size"].AsVector3();
            size.Y = depth + margin;
            cutParameters["size"] = size;
        }
        cutParameters["height"] = depth + margin;
        using var volume = sketch ? ModelSketchSolid.Prism(outline.AsVector2Array(), depth + margin)
            : _primitives.create(cutter.generator, cutParameters);
        var cutTransform = cutter.transform;
        if (sketch)
        {
            cutTransform.Basis = cutTransform.Basis.Orthonormalized();
            cutTransform.Origin += cutTransform.Basis.Y * (margin * .5f);
        }
        else cutTransform.Origin += cutTransform.Basis.Y * (margin * .5f);
        var baked = ModelBooleanOperation.BakeImmediately(source, volume, world.AffineInverse() * cutTransform,
            CsgShape3D.OperationEnum.Subtraction, ModelModifiers.Materials(target, source), cutter.surface_materials, meshes);
        if (baked is not KiwiModelMesh result || meshes.validate(result, true).Length != 0)
        {
            baked?.Dispose();
            return false;
        }
        target.mesh = result;
        target.generator = "";
        target.modifiers.Clear();
        target.surface_materials.Clear();
        foreach (Variant material in result.GetMeta("boolean_materials", new Godot.Collections.Array()).AsGodotArray())
            target.surface_materials.Add(material.As<Material>());
        result.RemoveMeta("boolean_materials");
        session.document.components.Remove(cutter);
        session.select(targetId);
        return true;
    }
}
