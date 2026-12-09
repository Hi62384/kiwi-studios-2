using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class ModelViewportInput
{
    private static float RetopologyToleranceSquared(Vector3 first,Vector3 second)
    {
        double maxAbs=Math.Max(Math.Max(Math.Abs(first.X),Math.Max(Math.Abs(first.Y),Math.Abs(first.Z))),
            Math.Max(Math.Abs(second.X),Math.Max(Math.Abs(second.Y),Math.Abs(second.Z))));
        if(!double.IsFinite(maxAbs))return 1e-24f;
        double tolerance=Math.Max(1e-12,maxAbs*1.2e-7);
        return (float)Math.Min(float.MaxValue,tolerance*tolerance);
    }

    private static float RetopologyToleranceSquared(Vector3 first,Vector3 second,Vector3 third) =>
        Math.Max(RetopologyToleranceSquared(first,second),RetopologyToleranceSquared(first,third));

    private static float RetopologyBoundarySnapDistance(KiwiModelViewport canvas, Vector3 point)
    {
        // Keep boundary snapping tied to the visible 12-pixel pick radius.
        // A grid-step-based world threshold made the same target edge feel
        // unsnappable when zoomed in and overly sticky when zoomed out.
        float fallback = Mathf.Max(.01f, (float)canvas.grid_step * .2f);
        if (!point.IsFinite() || !canvas.camera.GlobalTransform.IsFinite()) return fallback;
        Vector2 center = canvas.project(point);
        Vector2 up = canvas.project(point + canvas.camera.GlobalTransform.Basis.Y) - center;
        float pixelsPerWorldUnit = up.Length();
        if (!center.IsFinite() || !float.IsFinite(pixelsPerWorldUnit) || pixelsPerWorldUnit < 1e-5f)
            return fallback;
        return Mathf.Clamp(12f / pixelsPerWorldUnit, 1e-5f, 1000f);
    }

    private static long RetopologySurfaceSignature(KiwiModelViewport canvas,string componentId,bool trackResources=false)
    {
        if(canvas.session is not { } session||componentId.Length==0)return 0;
        var lookup=ModelDocumentOperations.Lookup(session.document);
        if(!lookup.ContainsKey(componentId))return 0;
        // The rendered reference can be evaluated at a different pose than
        // its authored component transform (for example while scrubbing an
        // animated model). Include the live visual transform and evaluated
        // mesh identity so a draft is not committed against a moved surface.
        using var visuals=canvas.Get("visuals").AsGodotDictionary();
        var pending=new Queue<string>();var included=new HashSet<string>(StringComparer.Ordinal);pending.Enqueue(componentId);
        while(pending.Count>0)
        {
            string id=pending.Dequeue();if(!lookup.TryGetValue(id,out var found)||found is not KiwiModelComponent item||!included.Add(id))continue;
            string parent=item.parent_id;if(parent.Length>0)pending.Enqueue(parent);
            // A bound reference can change shape when its armature changes,
            // even when neither the mesh resource nor its transform changes.
            if(item.skeleton_id.Length>0)pending.Enqueue(item.skeleton_id);
            foreach(var modifier in item.modifiers)
                if(modifier.TryGetValue("cutter_id",out var cutter)&&cutter.AsString().Length>0)pending.Enqueue(cutter.AsString());
            void AddStructureTargets(Godot.Collections.Dictionary structure)
            {
                if(!structure.TryGetValue("structure_connections",out var raw)||raw.VariantType!=Variant.Type.Dictionary)return;
                foreach(var connection in raw.AsGodotDictionary())
                    if(connection.Value.VariantType==Variant.Type.Dictionary&&connection.Value.AsGodotDictionary().TryGetValue("target",out var target)&&target.AsString().Length>0)
                        pending.Enqueue(target.AsString());
            }
            if(ModelRetopologyFit.Active(item)&&item.parameters.TryGetValue(ModelRetopologyFit.Reference,out var fitReference)&&
                fitReference.AsString().Length>0)pending.Enqueue(fitReference.AsString());
            AddStructureTargets(item.structural);
            if(item.parameters.TryGetValue("_architecture_structure",out var architecture)&&architecture.VariantType==Variant.Type.Dictionary)
                AddStructureTargets(architecture.AsGodotDictionary());
        }
        using var values=new Godot.Collections.Array();
        foreach(string id in included.OrderBy(value=>value,StringComparer.Ordinal))
        {
            if(lookup[id] is not KiwiModelComponent item)continue;
            Transform3D visualTransform=Transform3D.Identity;ulong visualMeshId=0;
            if(trackResources)
            {
                canvas.RetopologyDraftResources.Watch(item.mesh);
                canvas.RetopologyDraftResources.Watch(item.geometry_source);
                canvas.RetopologyDraftResources.Watch(item.skin_mesh);
                canvas.RetopologyDraftResources.Watch(item.skin);
                canvas.RetopologyDraftResources.Watch(item.binding);
                canvas.RetopologyDraftResources.Watch(item.binding?.source_mesh);
            }
            if(visuals.TryGetValue(id,out var visualValue)&&visualValue.AsGodotObject() is MeshInstance3D visual)
            {
                visualTransform=visual.GlobalTransform;
                visualMeshId=visual.Mesh?.GetInstanceId()??0;
                if(trackResources)
                {
                    canvas.RetopologyDraftResources.Watch(visual.Mesh);
                    canvas.RetopologyDraftResources.Watch(visual.Skin);
                }
            }
            values.Add(new Godot.Collections.Array
            {
                id,item.parent_id,item.transform,item.visible,item.generator,item.parameters,item.modifiers,item.structural,
                item.mesh?.GetInstanceId()??0,item.mesh?.vertices??Array.Empty<Vector3>(),
                item.mesh?.faces??new Godot.Collections.Array<int[]>(),item.mesh?.uv??new Godot.Collections.Array<Vector2[]>(),
                item.mesh?.materials??Array.Empty<int>(),item.mesh?.hard_edges??Array.Empty<int>(),
                item.mesh?.uv_pins??Array.Empty<byte>(),item.mesh?.uv_seams??Array.Empty<int>(),
                item.mesh?.corner_normals??new Godot.Collections.Array<Vector3[]>(),
                item.mesh?.corner_colors??new Godot.Collections.Array<Color[]>(),item.mesh?.smooth??false,
                item.geometry_source?.GetInstanceId()??0,item.geometry_source_hash,
                item.is_skeleton,item.bones,item.skeleton_id,item.binding?.signature()??0,
                item.skin?.GetInstanceId()??0,item.skin_mesh?.GetInstanceId()??0,
                visualTransform,visualMeshId
            });
        }
        return GD.Hash(values);
    }

    internal static long RetopologyVisualSignature(KiwiModelViewport canvas,string componentId)
    {
        if(componentId.Length==0)return 0;
        using var visuals=canvas.Get("visuals").AsGodotDictionary();
        if(!visuals.TryGetValue(componentId,out var value)||value.AsGodotObject() is not MeshInstance3D visual)return 0;
        using var state=new Godot.Collections.Array { visual.GlobalTransform,visual.Mesh?.GetInstanceId()??0,visual.Skin?.GetInstanceId()??0 };
        if(visual.Mesh is ArrayMesh mesh)
        {
            var weights=new float[mesh.GetBlendShapeCount()];
            for(int i=0;i<weights.Length;i++)weights[i]=visual.GetBlendShapeValue(i);
            state.Add(weights);
        }
        if(visual.Skin!=null && visual.GetNodeOrNull<Skeleton3D>(visual.Skeleton) is { } skeleton &&
           GodotObject.IsInstanceValid(skeleton) && skeleton.IsInsideTree())
        {
            using var poses=new Godot.Collections.Array<Transform3D>();
            var names=new string[skeleton.GetBoneCount()];
            for(int i=0;i<names.Length;i++){poses.Add(skeleton.GetBoneGlobalPose(i));names[i]=skeleton.GetBoneName(i).ToString();}
            state.Add(skeleton.GetInstanceId());state.Add(skeleton.GlobalTransform);state.Add(poses);state.Add(names);
        }
        return GD.Hash(state);
    }

    private static Vector3 SnapRetopologyBoundary(KiwiModelViewport canvas,Vector2 screenPosition,Vector3 surfacePoint)
    {
        Vector3 point=surfacePoint;
        if (canvas.RetopologyTarget.Length > 0 && canvas.session is { } currentSession && currentSession.document.component(canvas.RetopologyTarget) is { mesh: { } targetMesh } target && currentSession.document.editable_component(target))
        {
            Transform3D world = currentSession.document.world_transform(target);
            if(!world.IsFinite())
            { return Vector3.Inf; }
            float best = 12f;
            float worldSnapDistance = RetopologyBoundarySnapDistance(canvas, surfacePoint);
            // Only boundary vertices can accept another face. Snapping to
            // an interior vertex creates an unusable or non-manifold join.
            Vector2I[] edges;int[] boundary;
            if(canvas.RetopologyDragPoint>=0&&canvas.RetopologySnapMeshId==targetMesh.GetInstanceId())
            {edges=canvas.RetopologySnapEdges;boundary=canvas.RetopologySnapVertices;}
            else
            {
                var edgeList=new List<Vector2I>();var vertexSet=new HashSet<int>();
                foreach(var edge in targetMesh.edges())
                {
                    if(edge["faces"].AsInt32Array().Length!=1)continue;
                    int first=edge["a"].AsInt32(),second=edge["b"].AsInt32();
                    edgeList.Add(new Vector2I(first,second));vertexSet.Add(first);vertexSet.Add(second);
                }
                edges=edgeList.ToArray();boundary=vertexSet.ToArray();
                if(canvas.RetopologyDragPoint>=0)
                {canvas.RetopologySnapEdges=edges;canvas.RetopologySnapVertices=boundary;canvas.RetopologySnapMeshId=targetMesh.GetInstanceId();}
            }
            foreach (int index in boundary)
            {
                if (index < 0 || index >= targetMesh.vertices.Length) continue;
                Vector3 vertex = targetMesh.vertices[index];
                Vector3 candidate = world * vertex;
                if (canvas.camera.IsPositionBehind(candidate) || candidate.DistanceTo(surfacePoint) > worldSnapDistance) continue;
                float distance = canvas.project(candidate).DistanceTo(screenPosition);
                if (distance < best) { best = distance; point = candidate; }
            }
            // Compare vertices and projected edge interiors together.
            // Previously, finding any nearby boundary vertex skipped the
            // edge search entirely. On long edges that made a click near
            // the middle snap to a distant endpoint, leaving a T-junction
            // even though the edge was directly under the cursor.
            bool perspective=canvas.camera.Projection==Camera3D.ProjectionType.Perspective;
            Transform3D cameraInverse=canvas.camera.GlobalTransform.AffineInverse();
            float near=Math.Max(canvas.camera.Near,.0001f);
            foreach (var edge in edges)
            {
                int edgeStart=edge.X,edgeEnd=edge.Y;
                if((uint)edgeStart>=(uint)targetMesh.vertices.Length||(uint)edgeEnd>=(uint)targetMesh.vertices.Length)continue;
                var start = world * targetMesh.vertices[edgeStart];
                var end = world * targetMesh.vertices[edgeEnd];
                if(!start.IsFinite()||!end.IsFinite())continue;
                float startDepth=-(cameraInverse*start).Z,endDepth=-(cameraInverse*end).Z;
                if(!float.IsFinite(startDepth)||!float.IsFinite(endDepth)||startDepth<near&&endDepth<near)continue;
                // Keep the visible portion of an edge crossing the near plane.
                if(startDepth<near)
                {start=start.Lerp(end,(near-startDepth)/(endDepth-startDepth));startDepth=near;}
                else if(endDepth<near)
                {end=end.Lerp(start,(near-endDepth)/(startDepth-endDepth));endDepth=near;}
                // Pick the edge where it appears under the cursor, not the
                // point nearest the picked surface in world space. The
                // latter drifts on long or oblique perspective edges.
                var projectedStart = canvas.project(start);
                var projectedEnd = canvas.project(end);
                var screenEdge = projectedEnd - projectedStart;
                float screenLength = screenEdge.LengthSquared();
                if (!float.IsFinite(screenLength) || screenLength < 1e-8f) continue;
                float screenT = Mathf.Clamp((screenPosition - projectedStart).Dot(screenEdge) / screenLength, 0f, 1f);
                float edgeT = screenT;
                if (perspective)
                {
                    float denominator = endDepth * (1f - screenT) + startDepth * screenT;
                    if (denominator <= 1e-8f) continue;
                    // Convert screen interpolation to world interpolation.
                    // The opposite endpoint depth in the numerator sends
                    // snaps to the wrong location on oblique edges.
                    edgeT = screenT * startDepth / denominator;
                }
                var candidate = start.Lerp(end, edgeT);
                if (canvas.camera.IsPositionBehind(candidate) || candidate.DistanceTo(surfacePoint) > worldSnapDistance) continue;
                float distance = canvas.project(candidate).DistanceTo(screenPosition);
                if (distance < best) { best = distance; point = candidate; }
            }
        }
        return point;
    }

    private static void RefreshRetopologyDraftNormal(KiwiModelViewport canvas)
    {
        if(canvas.RetopologyPoints.Count==0){canvas.RetopologyNormal=Vector3.Zero;return;}
        Vector3 first=canvas.RetopologyPoints[0];
        if(canvas.camera.IsPositionBehind(first))return;
        var excluded=new Godot.Collections.Array<string>();
        if(canvas.RetopologyTarget.Length>0)excluded.Add(canvas.RetopologyTarget);
        using var hit=canvas.pick_reference(canvas.project(first),excluded);
        if(hit.Count==0||hit["id"].AsString()!=canvas.RetopologyReference)return;
        Vector3 normal=hit["normal"].AsVector3();
        if(normal.IsFinite()&&!normal.IsZeroApprox())canvas.RetopologyNormal=normal.Normalized();
    }

    private static bool RetopologyInput(KiwiModelViewport canvas, InputEvent input)
    {
        if(canvas.RetopologyDragPoint>=0&&input is InputEventKey {Pressed:true,Echo:false,Keycode:Key.Escape})
        {
            if(canvas.RetopologyDragPoint<canvas.RetopologyPoints.Count)
            {
                if(canvas.RetopologyDragInserted)canvas.RetopologyPoints.RemoveAt(canvas.RetopologyDragPoint);
                else canvas.RetopologyPoints[canvas.RetopologyDragPoint]=canvas.RetopologyDragOriginal;
            }
            canvas.RetopologyNormal=canvas.RetopologyDragOriginalNormal;
            canvas.RetopologyDragPoint=-1;canvas.RetopologyDragInserted=false;canvas.RetopologySnapEdges=Array.Empty<Vector2I>();canvas.RetopologySnapVertices=Array.Empty<int>();canvas.RetopologySnapMeshId=0;
            canvas.overlay.QueueRedraw();canvas.EmitSignal("notice","Point move canceled; the draft is still active.");return true;
        }
        if(canvas.RetopologyDragPoint>=0&&input is InputEventMouseMotion pointMotion&&
            (pointMotion.ButtonMask&MouseButtonMask.Left)!=0)
        {
            var excluded=new Godot.Collections.Array<string>();
            if(canvas.RetopologyTarget.Length>0)excluded.Add(canvas.RetopologyTarget);
            using var hit=canvas.pick_reference(pointMotion.Position,excluded);
            int index=canvas.RetopologyDragPoint;
            if(index<canvas.RetopologyPoints.Count&&hit.Count>0&&hit["id"].AsString()==canvas.RetopologyReference)
            {
                Vector3 normal=hit["normal"].AsVector3();
                if(normal.IsFinite()&&!normal.IsZeroApprox())
                {
                    normal=normal.Normalized();
                    Vector3 point=hit["point"].AsVector3()+normal*canvas.RetopologyOffset;
                    if(point.IsFinite())point=SnapRetopologyBoundary(canvas,pointMotion.Position,point);
                    bool duplicate=false;
                    for(int i=0;i<canvas.RetopologyPoints.Count;i++)
                        if(i!=index&&canvas.RetopologyPoints[i].DistanceSquaredTo(point)<=RetopologyToleranceSquared(canvas.RetopologyPoints[i],point)){duplicate=true;break;}
                    if(point.IsFinite()&&!duplicate)
                    {canvas.RetopologyPoints[index]=point;if(index==0)canvas.RetopologyNormal=normal;}
                }
            }
            canvas.overlay.QueueRedraw();return true;
        }
        if(canvas.RetopologyDragPoint>=0&&input is InputEventMouseButton {ButtonIndex:MouseButton.Left,Pressed:false})
        {canvas.RetopologyDragPoint=-1;canvas.RetopologyDragInserted=false;canvas.RetopologySnapEdges=Array.Empty<Vector2I>();canvas.RetopologySnapVertices=Array.Empty<int>();canvas.RetopologySnapMeshId=0;canvas.overlay.QueueRedraw();return true;}
        if(input is InputEventMouseButton {ButtonIndex:MouseButton.Left,Pressed:true,ShiftPressed:true} sketchStart)
        {
            canvas.RetopologySketching=true;canvas.RetopologySketchLast=sketchStart.Position;
            using var sample=new InputEventMouseButton {ButtonIndex=MouseButton.Left,Pressed=true,Position=sketchStart.Position};
            return RetopologyInput(canvas,sample);
        }
        if(input is InputEventMouseMotion sketchMotion&&canvas.RetopologySketching&&
            (sketchMotion.ButtonMask&MouseButtonMask.Left)!=0)
        {
            if(canvas.RetopologyPoints.Count<64&&sketchMotion.Position.DistanceTo(canvas.RetopologySketchLast)>=10)
            {
                canvas.RetopologySketchLast=sketchMotion.Position;
                using var sample=new InputEventMouseButton {ButtonIndex=MouseButton.Left,Pressed=true,Position=sketchMotion.Position};
                RetopologyInput(canvas,sample);
            }
            canvas.overlay.QueueRedraw();return true;
        }
        if(input is InputEventMouseButton {ButtonIndex:MouseButton.Left,Pressed:false}&&canvas.RetopologySketching)
        {
            canvas.RetopologySketching=false;
            if(canvas.RetopologyPoints.Count>=3)
            {
                using var confirm=new InputEventKey {Pressed=true,Keycode=Key.Enter};
                return RetopologyInput(canvas,confirm);
            }
            canvas.EmitSignal("notice","A surface sketch needs at least three distinct points. Continue placing points or press Esc.");
            canvas.overlay.QueueRedraw();return true;
        }
        bool commitOrPlace = input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } ||
            input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Enter or Key.KpEnter };
        long currentReferenceVisual=commitOrPlace?RetopologyVisualSignature(canvas,canvas.RetopologyReference):canvas.RetopologyReferenceVisualSignature;
        long currentTargetVisual=commitOrPlace?RetopologyVisualSignature(canvas,canvas.RetopologyTarget):canvas.RetopologyTargetVisualSignature;
        bool visualChanged=currentReferenceVisual!=canvas.RetopologyReferenceVisualSignature||
            currentTargetVisual!=canvas.RetopologyTargetVisualSignature;
        bool confirming=input is InputEventKey {Pressed:true,Echo:false,Keycode:Key.Enter or Key.KpEnter};
        bool resourceChanged=canvas.RetopologyDraftResources.Dirty;
        // Native editable arrays may be replaced without emitting Resource.Changed
        // or committing a session revision. Check their signatures on confirmation,
        // while using cheap notifications and visual signatures during point placement.
        if (canvas.RetopologyPoints.Count > 0 && commitOrPlace &&
            (confirming || resourceChanged || canvas.session?.revision != canvas.RetopologyDraftRevision || visualChanged))
        {
            long reference=RetopologySurfaceSignature(canvas,canvas.RetopologyReference);
            long target=RetopologySurfaceSignature(canvas,canvas.RetopologyTarget);
            if(!resourceChanged&&!visualChanged&&reference!=0&&reference==canvas.RetopologyReferenceSignature&&target==canvas.RetopologyTargetSignature)
            {
                canvas.RetopologyDraftRevision=canvas.session?.revision??0;
                canvas.RetopologyReferenceVisualSignature=currentReferenceVisual;
                canvas.RetopologyTargetVisualSignature=currentTargetVisual;
            }
            else
            {
                canvas.RetopologyDraftResources.Clear();canvas.RetopologyPoints.Clear();canvas.RetopologySketching=false;canvas.RetopologyReference="";
                canvas.RetopologyDragPoint=-1;canvas.RetopologyDragInserted=false;canvas.RetopologySnapEdges=Array.Empty<Vector2I>();canvas.RetopologySnapVertices=Array.Empty<int>();canvas.RetopologySnapMeshId=0;
                canvas.RetopologyNormal=Vector3.Zero;canvas.RetopologyReferenceSignature=0;canvas.RetopologyTargetSignature=0;
                canvas.RetopologyReferenceVisualSignature=0;canvas.RetopologyTargetVisualSignature=0;
                canvas.overlay.QueueRedraw();
                canvas.EmitSignal("notice", "The reference or retopology mesh changed while placing points. Start this face again on the updated surface.");
                return true;
            }
        }

        void Stop()
        {
            canvas.RetopologyDraftResources.Clear();
            canvas.RetopologyPoints.Clear();
            canvas.RetopologySketching=false;
            canvas.RetopologyDragPoint=-1;
            canvas.RetopologyDragInserted=false;
            canvas.RetopologySnapEdges=Array.Empty<Vector2I>();canvas.RetopologySnapVertices=Array.Empty<int>();canvas.RetopologySnapMeshId=0;
            canvas.RetopologyReference = "";
            canvas.RetopologyTarget = "";
            canvas.RetopologyNormal = Vector3.Zero;
            canvas.RetopologyReferenceSignature=0;canvas.RetopologyTargetSignature=0;
            canvas.RetopologyReferenceVisualSignature=0;canvas.RetopologyTargetVisualSignature=0;
            canvas._create = "";
            canvas.EmitSignal("gesture_finished");
            canvas.overlay.QueueRedraw();
        }

        if (input is InputEventKey { Pressed: true, Echo: false } key)
        {
            if (key.Keycode == Key.Escape) { Stop(); return true; }
            if (key.Keycode == Key.Backspace && canvas.RetopologyPoints.Count > 0)
            {
                canvas.RetopologyPoints.RemoveAt(canvas.RetopologyPoints.Count - 1);
                if (canvas.RetopologyPoints.Count == 0) { canvas.RetopologyDraftResources.Clear(); canvas.RetopologyReference = ""; canvas.RetopologyNormal = Vector3.Zero; }
                canvas.overlay.QueueRedraw();
                return true;
            }
            if (key.Keycode is not (Key.Enter or Key.KpEnter)) return true;
            if (canvas.session is not { } session || canvas.RetopologyPoints.Count is < 3 or > 64)
            {
                canvas.EmitSignal("notice", "Place 3–64 points on one reference surface.");
                return true;
            }
            if(session._gesture.Count>0||session._pending_source_valid())
            {
                canvas.EmitSignal("notice","Finish or cancel the current edit before creating a retopology face.");
                return true;
            }
            if (session.document.component(canvas.RetopologyReference) == null)
            {
                canvas.EmitSignal("notice", "The reference mesh is no longer available. Start the face again.");
                Stop();
                return true;
            }
            KiwiModelComponent? target = canvas.RetopologyTarget.Length > 0 ? session.document.component(canvas.RetopologyTarget) : null;
            if (canvas.RetopologyTarget.Length > 0 && (target?.mesh == null || target.binding != null || target.skin_mesh != null || !session.document.editable_component(target)))
            {
                canvas.EmitSignal("notice", "The retopology mesh changed. Start the face again.");
                Stop();
                return true;
            }
            Transform3D targetWorld = target == null ? Transform3D.Identity : session.document.world_transform(target);
            float targetDeterminant=targetWorld.Basis.Determinant();
            double axisVolume=(double)targetWorld.Basis.X.Length()*targetWorld.Basis.Y.Length()*targetWorld.Basis.Z.Length();
            if (!targetWorld.IsFinite() || !float.IsFinite(targetDeterminant) || !double.IsFinite(axisVolume) ||
                axisVolume<=0 || Math.Abs(targetDeterminant)<=axisVolume*1e-7)
            { canvas.EmitSignal("notice", "The retopology mesh has an invalid transform."); Stop(); return true; }
            var mesh = target?.mesh?.copy_mesh() ?? new KiwiModelMesh();
            // Retopology surfaces are built patch-by-patch on an existing
            // curved reference. Start new patches in smooth shading so shared
            // vertices shade continuously as adjacent faces are added; hard
            // edges can still be marked explicitly after the surface is built.
            if (target == null) mesh.smooth = true;
            var vertices = mesh.vertices.ToList(); var indices = new int[canvas.RetopologyPoints.Count];
            var inverse = targetWorld.AffineInverse();
            var localPoints=canvas.RetopologyPoints.Select(point=>inverse*point).ToArray();
            for (int i = 0; i < indices.Length; i++)
            {
                Vector3 local = localPoints[i];
                int found = vertices.FindIndex(existing => existing.DistanceSquaredTo(local) <= RetopologyToleranceSquared(existing,local));
                if (found < 0) { found = vertices.Count; vertices.Add(local); }
                indices[i] = found;
            }
            if (indices.Distinct().Count() != indices.Length)
            { mesh.Dispose(); canvas.EmitSignal("notice", "A face needs distinct vertices."); return true; }
            if (CrossedRetopologyPolygon(canvas.RetopologyPoints, canvas.RetopologyNormal))
            { mesh.Dispose(); canvas.EmitSignal("notice", "The outline crosses itself. Place points around the boundary in order."); return true; }
            if (mesh.faces.Any(face => face.Length == indices.Length && face.OrderBy(index => index).SequenceEqual(indices.OrderBy(index => index))))
            { mesh.Dispose(); canvas.EmitSignal("notice", "That face already exists."); return true; }
            // Use the entire polygon for its orientation. Consecutive corners
            // can be nearly collinear on an otherwise valid patch.
            Vector3 facing = ModelMeshOperations.PolygonNormal(canvas.RetopologyPoints);
            if (!facing.IsFinite() || facing.IsZeroApprox())
            { mesh.Dispose(); canvas.EmitSignal("notice", "The points do not enclose a usable face."); return true; }
            if (targetDeterminant < 0) facing = -facing;
            if (facing.Dot(canvas.RetopologyNormal) < 0) Array.Reverse(indices);
            if(!SplitRetopologyBoundary(mesh, vertices, indices))
            {
                mesh.Dispose();
                canvas.EmitSignal("notice", "A point lies on overlapping boundary edges. Move it or separate the overlapping geometry before joining the face.");
                return true;
            }
            indices = IncludeRetopologyBoundaryVertices(mesh, vertices, indices);
            // Build one directed edge index for the whole retopology island.
            // Scanning every face for every drafted edge made extending a
            // dense surface quadratic in its existing face count.
            var edgeUse = new Dictionary<(int A, int B), (int Count, int Forward, int Reverse)>();
            foreach (int[] face in mesh.faces)
            for (int corner = 0; corner < face.Length; corner++)
            {
                int first = face[corner], second = face[(corner + 1) % face.Length];
                if ((uint)first >= (uint)vertices.Count || (uint)second >= (uint)vertices.Count || first == second) continue;
                var edgeKey = first < second ? (first, second) : (second, first);
                edgeUse.TryGetValue(edgeKey, out var use);
                edgeUse[edgeKey] = (use.Count + 1, use.Forward + (first < second ? 1 : 0), use.Reverse + (first > second ? 1 : 0));
            }
            // A reference normal can point the other way from an existing
            // retopology island (for example on a two-sided mesh). Prefer a
            // consistent shared-edge winding over rejecting an otherwise
            // valid face, while still rejecting non-manifold or mixed edges.
            int same = 0, opposite = 0;
            for (int i = 0; i < indices.Length; i++)
            {
                int a = indices[i], b = indices[(i + 1) % indices.Length];
                var edgeKey = a < b ? (a, b) : (b, a);
                if (!edgeUse.TryGetValue(edgeKey, out var use)) continue;
                if (a < b) { same += use.Forward; opposite += use.Reverse; }
                else { same += use.Reverse; opposite += use.Forward; }
            }
            if (same > 0 && opposite == 0) Array.Reverse(indices);
            for (int i = 0; i < indices.Length; i++)
            {
                int a = indices[i], b = indices[(i + 1) % indices.Length];
                var edgeKey = a < b ? (a, b) : (b, a);
                edgeUse.TryGetValue(edgeKey, out var use);
                int sameDirection = a < b ? use.Forward : use.Reverse;
                int uses = use.Count;
                if (uses >= 2 || sameDirection > 0)
                {
                    mesh.Dispose();
                    canvas.EmitSignal("notice", uses >= 2 ? "That edge already has two faces." : "The face winding conflicts with an existing neighbor.");
                    return true;
                }
            }
            mesh.vertices = vertices.ToArray();
            // Build the boundary edge list once for this face. The old path
            // rebuilt every edge (including its face-use arrays) for every
            // new corner, making retopology placement scale with face corners
            // times the complete mesh edge count.
            bool transferBoundaryAttributes = mesh.corner_colors.Count > 0 || mesh.corner_normals.Count > 0;
            var boundaryEdges = transferBoundaryAttributes
                ? RetopologyBoundaryEdges(mesh) : new List<RetopologyBoundaryEdge>();
            var boundarySamples = transferBoundaryAttributes
                ? indices.Select(index => SampleRetopologyBoundary(mesh, vertices[index], boundaryEdges)).ToArray()
                : Array.Empty<RetopologyBoundarySample>();
            Color[] stitchedColors = mesh.corner_colors.Count == 0
                ? Array.Empty<Color>()
                : boundarySamples.Select(sample => sample.HasColor ? sample.Color : Colors.White).ToArray();
            int newFace = mesh.add_face(indices);
            if (stitchedColors.Length == indices.Length && newFace < mesh.corner_colors.Count)
                mesh.corner_colors[newFace] = stitchedColors;
            if (boundarySamples.Length == indices.Length && newFace < mesh.corner_normals.Count)
            {
                Vector3 faceNormal = mesh.normal(newFace);
                // The picked reference normal is in world space, while the
                // corner normals stored on the target mesh are local.
                Vector3 localReferenceNormal=targetWorld.Basis.Transposed()*canvas.RetopologyNormal;
                faceNormal = faceNormal.IsFinite() && faceNormal.LengthSquared() > 1e-12f
                    ? faceNormal.Normalized() : localReferenceNormal.Normalized();
                mesh.corner_normals[newFace] = boundarySamples.Select(sample =>
                {
                    Vector3 normal = sample.Normal;
                    return sample.HasNormal && normal.IsFinite() && normal.LengthSquared() > 1e-12f
                        ? normal.Normalized() : faceNormal;
                }).ToArray();
            }
            AlignRetopologySurface(mesh, newFace);
            string[] errors = mesh.validate();
            if (errors.Length > 0)
            {
                mesh.Dispose();
                canvas.EmitSignal("notice", "Cannot create this face: " + errors[0]);
                return true;
            }
            var component = target ?? new KiwiModelComponent { id = ActorData.new_id(), title = "Retopology", mesh = mesh };
            string referenceId = canvas.RetopologyReference;
            if (target == null) component.parameters["retopology_surface"] = true;
            session.action("Create retopology face", Callable.From(() =>
            {
                if (target == null) session.document.components.Add(component); else component.mesh = mesh;
                if (target == null) component.parameters["retopology_reference"] = referenceId;
                else if (component.parameters.GetValueOrDefault("retopology_reference", "").AsString() != referenceId)
                    component.parameters.Remove("retopology_reference");
                session.selected.Clear();
                session.selected.Add(component.id);
                session.mode = "Object";
                session.elements = Array.Empty<int>();
            }));
            canvas.RetopologyDraftResources.Clear();
            canvas.RetopologyPoints.Clear();
            canvas.RetopologySketching=false;
            canvas.RetopologyDragPoint=-1;canvas.RetopologyDragInserted=false;canvas.RetopologySnapEdges=Array.Empty<Vector2I>();canvas.RetopologySnapVertices=Array.Empty<int>();canvas.RetopologySnapMeshId=0;
            canvas.RetopologyReference = "";
            canvas.RetopologyNormal = Vector3.Zero;
            canvas.RetopologyReferenceSignature=0;canvas.RetopologyTargetSignature=0;
            canvas.RetopologyReferenceVisualSignature=0;canvas.RetopologyTargetVisualSignature=0;
            canvas.RetopologyTarget = component.id;
            canvas.overlay.QueueRedraw();
            canvas.EmitSignal("notice", "Face created. Click more points to extend the mesh, or press Esc to finish.");
            return true;
        }
        if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click)
        {
            if(click.AltPressed)
            {
                int closest=-1;float best=12f;
                for(int index=0;index<canvas.RetopologyPoints.Count;index++)
                {
                    Vector3 world=canvas.RetopologyPoints[index];
                    if(canvas.camera.IsPositionBehind(world))continue;
                    float distance=canvas.project(world).DistanceTo(click.Position);
                    if(float.IsFinite(distance)&&distance<best){best=distance;closest=index;}
                }
                if(closest>=0)
                {
                    canvas.RetopologyDragPoint=closest;
                    canvas.RetopologyDragInserted=false;
                    canvas.RetopologyDragOriginal=canvas.RetopologyPoints[closest];
                    canvas.RetopologyDragOriginalNormal=canvas.RetopologyNormal;
                    canvas.EmitSignal("notice","Drag the point on its reference surface; Esc cancels the move.");
                }
                else if(canvas.RetopologyPoints.Count>=2&&canvas.RetopologyPoints.Count<64)
                {
                    int edge=-1;float nearest=12f;
                    int edgeCount=canvas.RetopologyPoints.Count>=3?canvas.RetopologyPoints.Count:canvas.RetopologyPoints.Count-1;
                    for(int i=0;i<edgeCount;i++)
                    {
                        Vector3 from=canvas.RetopologyPoints[i],to=canvas.RetopologyPoints[(i+1)%canvas.RetopologyPoints.Count];
                        if(canvas.camera.IsPositionBehind(from)||canvas.camera.IsPositionBehind(to))continue;
                        Vector2 a=canvas.project(from),b=canvas.project(to),span=b-a;
                        float length=span.LengthSquared();if(!float.IsFinite(length)||length<=0)continue;
                        float t=Mathf.Clamp((click.Position-a).Dot(span)/length,0,1);
                        float distance=(a+span*t).DistanceTo(click.Position);
                        if(float.IsFinite(distance)&&distance<nearest){nearest=distance;edge=i;}
                    }
                    if(edge>=0)
                    {
                        var edgeExcluded=new Godot.Collections.Array<string>();
                        if(canvas.RetopologyTarget.Length>0)edgeExcluded.Add(canvas.RetopologyTarget);
                        using var edgeHit=canvas.pick_reference(click.Position,edgeExcluded);
                        if(edgeHit.Count>0&&edgeHit["id"].AsString()==canvas.RetopologyReference)
                        {
                            Vector3 edgeNormal=edgeHit["normal"].AsVector3();
                            if(edgeNormal.IsFinite()&&!edgeNormal.IsZeroApprox())
                            {
                                Vector3 candidatePoint=edgeHit["point"].AsVector3()+edgeNormal.Normalized()*canvas.RetopologyOffset;
                                if(candidatePoint.IsFinite())candidatePoint=SnapRetopologyBoundary(canvas,click.Position,candidatePoint);
                                if(candidatePoint.IsFinite()&&!canvas.RetopologyPoints.Any(existing=>existing.DistanceSquaredTo(candidatePoint)<=RetopologyToleranceSquared(existing,candidatePoint)))
                                {
                                    int insertion=edge+1;canvas.RetopologyPoints.Insert(insertion,candidatePoint);
                                    canvas.RetopologyDragPoint=insertion;canvas.RetopologyDragInserted=true;
                                    canvas.RetopologyDragOriginal=candidatePoint;canvas.RetopologyDragOriginalNormal=canvas.RetopologyNormal;
                                    canvas.overlay.QueueRedraw();canvas.EmitSignal("notice","Drag the new point; Esc removes it.");
                                }
                            }
                        }
                    }
                }
                return true;
            }
            if(click.CtrlPressed)
            {
                int closest=-1;float best=12f;
                for(int index=0;index<canvas.RetopologyPoints.Count;index++)
                {
                    Vector3 world=canvas.RetopologyPoints[index];
                    if(canvas.camera.IsPositionBehind(world))continue;
                    float distance=canvas.project(world).DistanceTo(click.Position);
                    if(float.IsFinite(distance)&&distance<best){best=distance;closest=index;}
                }
                if(closest>=0)
                {
                    canvas.RetopologyPoints.RemoveAt(closest);
                    if(canvas.RetopologyPoints.Count==0){canvas.RetopologyDraftResources.Clear();canvas.RetopologyReference="";canvas.RetopologyNormal=Vector3.Zero;}
                    else if(closest==0)RefreshRetopologyDraftNormal(canvas);
                    canvas.overlay.QueueRedraw();
                    canvas.EmitSignal("notice","Draft point removed. Continue tracing or press Enter to create the face.");
                }
                return true;
            }
            // Closing the outline is faster than switching to the keyboard
            // when laying down a run of adjacent surface patches.
            if (canvas.RetopologyPoints.Count >= 3 &&
                !canvas.RetopologySketching &&
                !canvas.camera.IsPositionBehind(canvas.RetopologyPoints[0]) &&
                canvas.project(canvas.RetopologyPoints[0]).DistanceTo(click.Position) <= 10f)
            {
                using var confirm = new InputEventKey { Pressed = true, Keycode = Key.Enter };
                return RetopologyInput(canvas, confirm);
            }
            if (canvas.RetopologyPoints.Count >= 64)
            {
                canvas.EmitSignal("notice", "This patch has 64 points. Click the first point or press Enter to create it; Backspace removes a point.");
                return true;
            }
            var excluded = new Godot.Collections.Array<string>();
            if (canvas.RetopologyTarget.Length > 0) excluded.Add(canvas.RetopologyTarget);
            using var hit = canvas.pick_reference(click.Position, excluded);
            if (hit.Count == 0) { canvas.EmitSignal("notice", "Click a visible reference mesh."); return true; }
            string reference = hit["id"].AsString();
            var hitNormal = hit["normal"].AsVector3();
            if(!hitNormal.IsFinite()||hitNormal.IsZeroApprox())
            { canvas.EmitSignal("notice", "The reference surface has no usable normal at this point."); return true; }
            var normal = hitNormal.Normalized();
            Vector3 surfacePoint = hit["point"].AsVector3() + normal * canvas.RetopologyOffset;
            if(!surfacePoint.IsFinite())
            { canvas.EmitSignal("notice", "The reference surface returned an invalid position."); return true; }
            Vector3 point = surfacePoint;
            if (canvas.RetopologyReference.Length > 0 && canvas.RetopologyReference != reference)
            { canvas.EmitSignal("notice", "Keep all points on the same reference component."); return true; }
            point=SnapRetopologyBoundary(canvas,click.Position,surfacePoint);
            if (!point.IsFinite() || canvas.RetopologyPoints.Any(existing =>
                    existing.DistanceSquaredTo(point) <= RetopologyToleranceSquared(existing,point)))
            { canvas.EmitSignal("notice", "Choose a different point on the surface."); return true; }
            if (canvas.RetopologyPoints.Count == 0)
            {
                canvas.RetopologyNormal = normal;
                canvas.RetopologyDraftRevision = canvas.session?.revision ?? 0;
                canvas.RetopologyDraftResources.Clear();
                canvas.RetopologyReferenceSignature=RetopologySurfaceSignature(canvas,reference,true);
                canvas.RetopologyTargetSignature=RetopologySurfaceSignature(canvas,canvas.RetopologyTarget,true);
                canvas.RetopologyReferenceVisualSignature=RetopologyVisualSignature(canvas,reference);
                canvas.RetopologyTargetVisualSignature=RetopologyVisualSignature(canvas,canvas.RetopologyTarget);
            }
            canvas.RetopologyReference = reference;
            canvas.RetopologyPoints.Add(point);
            canvas.overlay.QueueRedraw();
        }
        return true;
    }

    internal static int[] IncludeRetopologyBoundaryVertices(KiwiModelMesh mesh, List<Vector3> vertices, int[] face)
    {
        var boundaryVertices = new HashSet<int>();
        var adjacency = new Dictionary<int,List<int>>();
        foreach (var edge in mesh.edges())
        {
            if (edge["faces"].AsInt32Array().Length != 1) continue;
            int first = edge["a"].AsInt32(), second = edge["b"].AsInt32();
            boundaryVertices.Add(first);
            boundaryVertices.Add(second);
            if(!adjacency.TryGetValue(first,out var firstNeighbors))adjacency[first]=firstNeighbors=new List<int>();
            if(!adjacency.TryGetValue(second,out var secondNeighbors))adjacency[second]=secondNeighbors=new List<int>();
            firstNeighbors.Add(second);secondNeighbors.Add(first);
        }
        // For each candidate polygon edge, only vertices whose coordinate is
        // between its endpoints along the edge's dominant axis can lie on the
        // segment. Keep three sorted index views so finding that range is
        // logarithmic instead of scanning the entire boundary for every edge.
        int[][] sortedBoundary = new int[3][];
        for (int axis = 0; axis < 3; axis++)
        {
            int capturedAxis = axis;
            sortedBoundary[axis] = boundaryVertices.ToArray();
            Array.Sort(sortedBoundary[axis], (first, second) =>
            {
                float a = Axis(vertices[first], capturedAxis), b = Axis(vertices[second], capturedAxis);
                int compare = a.CompareTo(b);
                return compare != 0 ? compare : first.CompareTo(second);
            });
        }
        var result = new List<int>();
        for (int corner = 0; corner < face.Length; corner++)
        {
            int a = face[corner], b = face[(corner + 1) % face.Length];
            result.Add(a);
            var start = vertices[a];
            var delta = vertices[b] - start;
            float lengthSquared = delta.LengthSquared();
            float lineToleranceSquared=RetopologyToleranceSquared(start,vertices[b]);
            if (!float.IsFinite(lengthSquared) || lengthSquared <= lineToleranceSquared) continue;
            float parameterTolerance=Mathf.Clamp(Mathf.Sqrt(lineToleranceSquared/lengthSquared),1e-7f,.25f);
            var between = new List<(float T, int Index)>();
            Vector3 absoluteDelta = new(Mathf.Abs(delta.X), Mathf.Abs(delta.Y), Mathf.Abs(delta.Z));
            int axis = absoluteDelta.X >= absoluteDelta.Y && absoluteDelta.X >= absoluteDelta.Z ? 0
                : absoluteDelta.Y >= absoluteDelta.Z ? 1 : 2;
            float axisTolerance = Mathf.Sqrt(lineToleranceSquared);
            float low = Math.Min(Axis(start, axis), Axis(vertices[b], axis)) - axisTolerance;
            float high = Math.Max(Axis(start, axis), Axis(vertices[b], axis)) + axisTolerance;
            int[] ordered = sortedBoundary[axis];
            int firstCandidate = LowerBound(ordered, low, axis, vertices);
            int endCandidate = UpperBound(ordered, high, axis, vertices);
            for (int candidateIndex = firstCandidate; candidateIndex < endCandidate; candidateIndex++)
            {
                int index = ordered[candidateIndex];
                if (index == a || index == b || face.Contains(index)) continue;
                float t = (vertices[index] - start).Dot(delta) / lengthSquared;
                if (t > parameterTolerance && t < 1-parameterTolerance &&
                    vertices[index].DistanceSquaredTo(start + delta * t) <=
                        RetopologyToleranceSquared(start,vertices[b],vertices[index]))
                    between.Add((t, index));
            }
            if(between.Count==0)continue;
            // Several disconnected islands can contain collinear vertices.
            // Follow actual boundary edges rather than requiring every nearby
            // vertex to belong to the same chain. Only advance along the new
            // edge, so branches cannot loop back and attach an unrelated face.
            var parameters=between.ToDictionary(candidate=>candidate.Index,candidate=>candidate.T);
            parameters[a]=0;parameters[b]=1;
            var previous=new Dictionary<int,int>();var pending=new Queue<int>();
            previous[a]=a;pending.Enqueue(a);
            while(pending.Count>0&&!previous.ContainsKey(b))
            {
                int current=pending.Dequeue();
                if(!adjacency.TryGetValue(current,out var neighbors))continue;
                foreach(int next in neighbors.OrderBy(index=>index))
                {
                    if(!parameters.TryGetValue(next,out float nextT)||previous.ContainsKey(next)||
                       nextT<=parameters[current]+parameterTolerance)continue;
                    previous[next]=current;pending.Enqueue(next);
                }
            }
            if(!previous.ContainsKey(b))continue;
            var chain=new List<int>();
            for(int current=previous[b];current!=a;current=previous[current])chain.Add(current);
            chain.Reverse();result.AddRange(chain);
        }
        return result.ToArray();
    }

    private static float Axis(Vector3 point, int axis) => axis switch { 0 => point.X, 1 => point.Y, _ => point.Z };

    private static int LowerBound(int[] sorted, float value, int axis, List<Vector3> vertices)
    {
        int low = 0, high = sorted.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (Axis(vertices[sorted[middle]], axis) < value) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    private static int UpperBound(int[] sorted, float value, int axis, List<Vector3> vertices)
    {
        int low = 0, high = sorted.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (Axis(vertices[sorted[middle]], axis) <= value) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    private readonly record struct RetopologyBoundarySample(Color Color, Vector3 Normal, bool HasColor, bool HasNormal);
    private readonly record struct RetopologyBoundaryEdge(int A, int B, int Face);

    private static List<RetopologyBoundaryEdge> RetopologyBoundaryEdges(KiwiModelMesh mesh)
    {
        var result = new List<RetopologyBoundaryEdge>();
        foreach (var edge in mesh.edges())
        {
            int[] faces = edge["faces"].AsInt32Array();
            if (faces.Length == 1)
                result.Add(new RetopologyBoundaryEdge(edge["a"].AsInt32(), edge["b"].AsInt32(), faces[0]));
        }
        return result;
    }

    private static RetopologyBoundarySample SampleRetopologyBoundary(KiwiModelMesh mesh, Vector3 point,
        IReadOnlyList<RetopologyBoundaryEdge> boundaryEdges)
    {
        float bestColorDistance = float.PositiveInfinity;
        float bestNormalDistance = float.PositiveInfinity;
        Color colorResult = Colors.White;
        Vector3 normalResult = Vector3.Zero;
        bool hasColor = false, hasNormal = false;
        foreach (var edge in boundaryEdges)
        {
            int faceIndex = edge.Face;
            if ((uint)faceIndex >= (uint)mesh.faces.Count) continue;
            int[] face = mesh.faces[faceIndex];
            if (face.Length < 2) continue;
            Color[]? colors = (uint)faceIndex < (uint)mesh.corner_colors.Count
                ? mesh.corner_colors[faceIndex] : null;
            Vector3[]? normals = (uint)faceIndex < (uint)mesh.corner_normals.Count
                ? mesh.corner_normals[faceIndex] : null;
            bool validColors = colors != null && colors.Length == face.Length;
            bool validNormals = normals != null && normals.Length == face.Length;
            if (!validColors && !validNormals) continue;
            int a = edge.A, b = edge.B;
            int corner = Array.IndexOf(face, a);
            if (corner < 0) continue;
            if (face[(corner + 1) % face.Length] != b)
            {
                (a, b) = (b, a);
                corner = Array.IndexOf(face, a);
                if (corner < 0 || face[(corner + 1) % face.Length] != b) continue;
            }
            if ((uint)a >= (uint)mesh.vertices.Length || (uint)b >= (uint)mesh.vertices.Length) continue;
            Vector3 start = mesh.vertices[a], delta = mesh.vertices[b] - start;
            float lengthSquared = delta.LengthSquared();
            if (!float.IsFinite(lengthSquared) || lengthSquared <= 1e-20f) continue;
            float t = Mathf.Clamp((point - start).Dot(delta) / lengthSquared, 0, 1);
            float distance = point.DistanceSquaredTo(start + delta * t);
            if (!float.IsFinite(distance)) continue;
            int nextCorner = (corner + 1) % face.Length;
            if (validColors && distance < bestColorDistance)
            {
                Color candidate = colors![corner].Lerp(colors[nextCorner], t);
                if (float.IsFinite(candidate.R)&&float.IsFinite(candidate.G)&&float.IsFinite(candidate.B)&&float.IsFinite(candidate.A))
                {
                    bestColorDistance = distance;
                    colorResult = candidate;
                    hasColor = true;
                }
            }
            if (validNormals && distance < bestNormalDistance)
            {
                Vector3 candidate = normals![corner].Lerp(normals[nextCorner], t);
                if (candidate.IsFinite() && candidate.LengthSquared() > 1e-12f)
                {
                    bestNormalDistance = distance;
                    normalResult = candidate.Normalized();
                    hasNormal = true;
                }
            }
        }
        return new RetopologyBoundarySample(colorResult, normalResult, hasColor, hasNormal);
    }

    private static void AlignRetopologySurface(KiwiModelMesh mesh, int newFace)
    {
        var face = mesh.faces[newFace];
        var generated = mesh.uv[newFace];
        var sourceSamples = new List<Vector2>();
        var targetSamples = new List<Vector2>();
        int materialFace = -1;
        var wanted=new Dictionary<(int From,int To),int>();
        for (int corner = 0; corner < face.Length; corner++)
        {
            int next = (corner + 1) % face.Length;
            wanted[(face[next],face[corner])]=corner;
        }
        var shared=new List<(int Corner,int Neighbor,Vector2 First,Vector2 Next)>();
        // Scan the existing mesh once instead of once per new-face corner.
        // This keeps UV stitching responsive when extending dense surfaces.
        for (int neighbor = 0; neighbor < newFace; neighbor++)
        {
            var other = mesh.faces[neighbor];
            var otherUv = mesh.uv[neighbor];
            if (otherUv.Length != other.Length) continue;
            for (int j = 0; j < other.Length; j++)
            {
                int k=(j+1)%other.Length;
                if(wanted.TryGetValue((other[j],other[k]),out int corner))
                    shared.Add((corner,neighbor,otherUv[k],otherUv[j]));
            }
        }
        shared.Sort((firstEdge,secondEdge)=>firstEdge.Corner!=secondEdge.Corner?firstEdge.Corner.CompareTo(secondEdge.Corner):firstEdge.Neighbor.CompareTo(secondEdge.Neighbor));
        var seams=new HashSet<(int,int)>();
        for(int i=0;i+1<mesh.uv_seams.Length;i+=2)
            seams.Add((Math.Min(mesh.uv_seams[i],mesh.uv_seams[i+1]),Math.Max(mesh.uv_seams[i],mesh.uv_seams[i+1])));
        foreach(var edge in shared)
        {
            int next=(edge.Corner+1)%face.Length;
            if(materialFace<0)materialFace=edge.Neighbor;
            // A marked seam deliberately separates UV islands, and a
            // different material may use an unrelated atlas. Neither should
            // pull the new face's UV fit away from its chosen neighbor.
            int firstVertex=face[edge.Corner],nextVertex=face[next];
            if(seams.Contains((Math.Min(firstVertex,nextVertex),Math.Max(firstVertex,nextVertex)))||
                (materialFace<mesh.materials.Length&&edge.Neighbor<mesh.materials.Length&&mesh.materials[edge.Neighbor]!=mesh.materials[materialFace]))continue;
            sourceSamples.Add(generated[edge.Corner]);targetSamples.Add(edge.First);
            sourceSamples.Add(generated[next]);targetSamples.Add(edge.Next);
        }
        if(materialFace>=0&&materialFace<mesh.materials.Length)mesh.materials[newFace]=mesh.materials[materialFace];
        if (sourceSamples.Count < 2) return;

        // Fit one least-squares affine UV map to every compatible shared edge.
        // A single-edge rotation/scale aligns the first seam exactly but can
        // leave the remaining edges of a quad visibly discontinuous. Averaging
        // all edge endpoints gives a coherent mapping when the neighboring
        // islands are approximately aligned and the best possible compromise
        // when existing UVs contain deliberate distortion.
        Vector2 sourceCenter = Vector2.Zero, targetCenter = Vector2.Zero;
        for (int i = 0; i < sourceSamples.Count; i++) { sourceCenter += sourceSamples[i]; targetCenter += targetSamples[i]; }
        sourceCenter /= sourceSamples.Count; targetCenter /= targetSamples.Count;
        double xx = 0, xy = 0, yy = 0, xU = 0, yU = 0, xV = 0, yV = 0;
        for (int i = 0; i < sourceSamples.Count; i++)
        {
            Vector2 s = sourceSamples[i] - sourceCenter, t = targetSamples[i] - targetCenter;
            xx += (double)s.X * s.X; xy += (double)s.X * s.Y; yy += (double)s.Y * s.Y;
            xU += (double)s.X * t.X; yU += (double)s.Y * t.X; xV += (double)s.X * t.Y; yV += (double)s.Y * t.Y;
        }
        double determinant = xx * yy - xy * xy;
        if (!double.IsFinite(determinant)) return;
        if (determinant <= Math.Max(1e-300,xx*yy*1e-10))
        {
            Vector2 source = sourceSamples[1] - sourceSamples[0], destination = targetSamples[1] - targetSamples[0];
            double divisor=(double)source.X*source.X+(double)source.Y*source.Y;
            if (!double.IsFinite(divisor) || divisor <= 0 || !destination.IsFinite()) return;
            double real=((double)source.X*destination.X+(double)source.Y*destination.Y)/divisor;
            double imaginary=((double)source.X*destination.Y-(double)source.Y*destination.X)/divisor;
            var fallback = new Vector2[generated.Length];
            for (int i = 0; i < fallback.Length; i++)
            {
                Vector2 delta = generated[i] - sourceSamples[0];
                fallback[i] = targetSamples[0] + new Vector2((float)(real * delta.X - imaginary * delta.Y), (float)(imaginary * delta.X + real * delta.Y));
                if(!fallback[i].IsFinite())return;
            }
            mesh.uv[newFace] = fallback;
            if (materialFace >= 0 && materialFace < mesh.materials.Length) mesh.materials[newFace] = mesh.materials[materialFace];
            return;
        }
        float a = (float)((xU * yy - yU * xy) / determinant);
        float b = (float)((yU * xx - xU * xy) / determinant);
        float c = (float)((xV * yy - yV * xy) / determinant);
        float d = (float)((yV * xx - xV * xy) / determinant);
        if (!float.IsFinite(a) || !float.IsFinite(b) || !float.IsFinite(c) || !float.IsFinite(d)) return;
        var aligned = new Vector2[generated.Length];
        for (int i = 0; i < aligned.Length; i++)
        {
            Vector2 point = generated[i] - sourceCenter;
            aligned[i] = targetCenter + new Vector2(a * point.X + b * point.Y, c * point.X + d * point.Y);
            if(!aligned[i].IsFinite())return;
        }
        mesh.uv[newFace] = aligned;
        if (materialFace >= 0 && materialFace < mesh.materials.Length) mesh.materials[newFace] = mesh.materials[materialFace];
    }

    private static bool CrossedRetopologyPolygon(List<Vector3> points, Vector3 normal)
    {
        if(points.Count<3||!normal.IsFinite()||points.Any(point=>!point.IsFinite()))return true;
        var axis = normal.Abs();
        Vector3 origin=points[0];
        Vector2 Project(Vector3 point) { var p=point-origin; return axis.X >= axis.Y && axis.X >= axis.Z ? new Vector2(p.Y, p.Z) :
            axis.Y >= axis.Z ? new Vector2(p.X, p.Z) : new Vector2(p.X, p.Y);
        }
        var projected = points.Select(Project).ToArray();
        float extent=0;
        foreach(var point in projected)extent=Math.Max(extent,Math.Max(Math.Abs(point.X),Math.Abs(point.Y)));
        if(!float.IsFinite(extent)||extent<=0)return true;
        for(int i=0;i<projected.Length;i++)projected[i]/=extent;
        bool Crosses(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            // Work in a normalized local frame and use double orientation
            // tests. Engine intersection tolerances in world units can miss
            // crossings on tiny patches or change behavior far from origin.
            static double Side(Vector2 p,Vector2 q,Vector2 r) =>
                ((double)q.X-p.X)*((double)r.Y-p.Y)-((double)q.Y-p.Y)*((double)r.X-p.X);
            const double epsilon=1e-12;
            static bool Within(Vector2 p,Vector2 q,Vector2 r)
            {
                const double tolerance=1e-12;
                return r.X>=Math.Min(p.X,q.X)-tolerance&&r.X<=Math.Max(p.X,q.X)+tolerance&&
                    r.Y>=Math.Min(p.Y,q.Y)-tolerance&&r.Y<=Math.Max(p.Y,q.Y)+tolerance;
            }
            double abC=Side(a,b,c),abD=Side(a,b,d),cdA=Side(c,d,a),cdB=Side(c,d,b);
            if((abC>epsilon&&abD< -epsilon||abC< -epsilon&&abD>epsilon)&&
               (cdA>epsilon&&cdB< -epsilon||cdA< -epsilon&&cdB>epsilon))return true;
            return Math.Abs(abC)<=epsilon&&Within(a,b,c)||Math.Abs(abD)<=epsilon&&Within(a,b,d)||
                Math.Abs(cdA)<=epsilon&&Within(c,d,a)||Math.Abs(cdB)<=epsilon&&Within(c,d,b);
        }
        for (int a = 0; a < projected.Length; a++)
        {
            int aNext = (a + 1) % projected.Length;
            for (int b = a + 1; b < projected.Length; b++)
            {
                int bNext = (b + 1) % projected.Length;
                if (a == b || aNext == b || bNext == a) continue;
                if (Crosses(projected[a], projected[aNext], projected[b], projected[bNext])) return true;
            }
        }
        return false;
    }

    internal static bool SplitRetopologyBoundary(KiwiModelMesh mesh, List<Vector3> vertices, int[] draftVertices)
    {
        if (draftVertices.Length == 0) return true;
        int[] candidates=draftVertices.Distinct().ToArray();
        var edges=mesh.edges();
        var matches=new Dictionary<int,List<(int A,int B)>>();
        foreach(var edge in edges)
        {
            int[] attached=edge["faces"].AsInt32Array();
            if(attached.Length!=1)continue;
            int a=edge["a"].AsInt32(),b=edge["b"].AsInt32(),faceIndex=attached[0];
            if((uint)a>=(uint)vertices.Count||(uint)b>=(uint)vertices.Count||
               (uint)faceIndex>=(uint)mesh.faces.Count)continue;
            int[] face=mesh.faces[faceIndex];Vector3 start=vertices[a],delta=vertices[b]-start;
            float lengthSquared=delta.LengthSquared(),tolerance=RetopologyToleranceSquared(start,vertices[b]);
            if(!float.IsFinite(lengthSquared)||lengthSquared<=tolerance)continue;
            float parameterTolerance=Mathf.Clamp(Mathf.Sqrt(tolerance/lengthSquared),1e-7f,.25f);
            foreach(int index in candidates)
            {
                if((uint)index>=(uint)vertices.Count||!vertices[index].IsFinite()||face.Contains(index))continue;
                float t=(vertices[index]-start).Dot(delta)/lengthSquared;
                if(t<=parameterTolerance||t>=1-parameterTolerance||
                   vertices[index].DistanceSquaredTo(start+delta*t)>RetopologyToleranceSquared(start,vertices[b],vertices[index]))continue;
                if(!matches.TryGetValue(index,out var options))matches[index]=options=new List<(int,int)>();
                options.Add((Math.Min(a,b),Math.Max(a,b)));
            }
        }
        var chosen=new Dictionary<int,(int A,int B)>();
        foreach(var pair in matches)
        {
            if(pair.Value.Count==1){chosen[pair.Key]=pair.Value[0];continue;}
            // A drafted edge leading to an existing endpoint identifies the
            // intended boundary even when separate edges occupy the same place.
            int position=Array.IndexOf(draftVertices,pair.Key);
            int before=draftVertices[(position+draftVertices.Length-1)%draftVertices.Length];
            int after=draftVertices[(position+1)%draftVertices.Length];
            var connected=pair.Value.Where(edge=>edge.A==before||edge.B==before||edge.A==after||edge.B==after).ToArray();
            if(connected.Length!=1)return false;
            chosen[pair.Key]=connected[0];
        }
        var hard = new HashSet<(int, int)>();
        var seams = new HashSet<(int, int)>();
        for (int i = 0; i + 1 < mesh.hard_edges.Length; i += 2)
            hard.Add((Math.Min(mesh.hard_edges[i], mesh.hard_edges[i + 1]), Math.Max(mesh.hard_edges[i], mesh.hard_edges[i + 1])));
        for (int i = 0; i + 1 < mesh.uv_seams.Length; i += 2)
            seams.Add((Math.Min(mesh.uv_seams[i], mesh.uv_seams[i + 1]), Math.Max(mesh.uv_seams[i], mesh.uv_seams[i + 1])));
        int originalCornerCount = mesh.faces.Sum(face => face.Length);
        byte[] flatPins = mesh.uv_pins;
        bool preservePins = flatPins.Length > 0;
        if (preservePins && flatPins.Length != originalCornerCount)
            Array.Resize(ref flatPins, originalCornerCount);
        var facePins = new byte[mesh.faces.Count][];
        int pinOffset = 0;
        for (int faceIndex = 0; faceIndex < mesh.faces.Count; faceIndex++)
        {
            int count = mesh.faces[faceIndex].Length;
            facePins[faceIndex] = preservePins ? flatPins.AsSpan(pinOffset, count).ToArray() : Array.Empty<byte>();
            pinOffset += count;
        }
        foreach (var edge in edges)
        {
            var attached = edge["faces"].AsInt32Array();
            if (attached.Length != 1) continue;
            int faceIndex = attached[0], a = edge["a"].AsInt32(), b = edge["b"].AsInt32();
            var face = mesh.faces[faceIndex];
            var uv = mesh.uv[faceIndex];
            if (uv.Length != face.Length) continue;
            int corner = Array.FindIndex(face, index => index == a);
            if (corner < 0) continue;
            if (face[(corner + 1) % face.Length] != b)
            {
                (a, b) = (b, a);
                corner = Array.IndexOf(face, a);
                if (corner < 0 || face[(corner + 1) % face.Length] != b) continue;
            }
            var start = vertices[a];
            var delta = vertices[b] - start;
            float lengthSquared = delta.LengthSquared();
            float lineToleranceSquared=RetopologyToleranceSquared(start,vertices[b]);
            if (!float.IsFinite(lengthSquared) || lengthSquared <= lineToleranceSquared) continue;
            float parameterTolerance=Mathf.Clamp(Mathf.Sqrt(lineToleranceSquared/lengthSquared),1e-7f,.25f);
            var additions = new List<(float T, int Vertex)>();
            // A draft point may reuse an existing vertex on another island.
            // It still needs to split this boundary edge to avoid a T-junction.
            // Only consider points actually used by the new face, and never
            // insert a vertex already present elsewhere in this polygon.
            foreach (int index in candidates)
            {
                if((uint)index >= (uint)vertices.Count || !vertices[index].IsFinite() || face.Contains(index))continue;
                if(!chosen.TryGetValue(index,out var target)||target!=(Math.Min(a,b),Math.Max(a,b)))continue;
                float t = (vertices[index] - start).Dot(delta) / lengthSquared;
                if (t > parameterTolerance && t < 1-parameterTolerance &&
                    vertices[index].DistanceSquaredTo(start + delta * t) <=
                        RetopologyToleranceSquared(start,vertices[b],vertices[index]))
                    additions.Add((t, index));
            }
            if (additions.Count == 0) continue;
            additions.Sort((first, second) => first.T.CompareTo(second.T));
            int nextCorner = (corner + 1) % uv.Length;
            if (hard.Remove((Math.Min(a, b), Math.Max(a, b))))
            {
                int previous = a;
                foreach (var addition in additions)
                {
                    hard.Add((Math.Min(previous, addition.Vertex), Math.Max(previous, addition.Vertex)));
                    previous = addition.Vertex;
                }
                hard.Add((Math.Min(previous, b), Math.Max(previous, b)));
            }
            var indices = face.ToList();
            var coordinates = uv.ToList();
            indices.InsertRange(corner + 1, additions.Select(add => add.Vertex));
            coordinates.InsertRange(corner + 1, additions.Select(add => uv[corner].Lerp(uv[nextCorner], add.T)));
            mesh.faces[faceIndex] = indices.ToArray();
            mesh.uv[faceIndex] = coordinates.ToArray();
            if (preservePins)
            {
                byte[] originalPins = facePins[faceIndex];
                byte insertedPin = originalPins[corner] != 0 && originalPins[nextCorner] != 0 ? (byte)1 : (byte)0;
                var pins = originalPins.ToList();
                pins.InsertRange(corner + 1, Enumerable.Repeat(insertedPin, additions.Count));
                facePins[faceIndex] = pins.ToArray();
            }
            var originalEdge = (Math.Min(a, b), Math.Max(a, b));
            if (seams.Remove(originalEdge))
            {
                int previous = a;
                foreach (var addition in additions)
                {
                    seams.Add((Math.Min(previous, addition.Vertex), Math.Max(previous, addition.Vertex)));
                    previous = addition.Vertex;
                }
                seams.Add((Math.Min(previous, b), Math.Max(previous, b)));
            }

            // Face-corner data is parallel to the polygon loop, not to the
            // shared vertex list. Keep imported shading normals and authored
            // colors continuous when a T-junction is split into matching
            // boundary edges.
            if (faceIndex < mesh.corner_normals.Count && mesh.corner_normals[faceIndex].Length == face.Length)
            {
                var cornerNormals = mesh.corner_normals[faceIndex];
                var normals = cornerNormals.ToList();
                normals.InsertRange(corner + 1, additions.Select(add =>
                {
                    Vector3 value = cornerNormals[corner].Lerp(cornerNormals[nextCorner], add.T);
                    return value.LengthSquared() > 1e-12f ? value.Normalized() : Vector3.Zero;
                }));
                mesh.corner_normals[faceIndex] = normals.ToArray();
            }
            if (faceIndex < mesh.corner_colors.Count && mesh.corner_colors[faceIndex].Length == face.Length)
            {
                var cornerColors = mesh.corner_colors[faceIndex];
                var colors = cornerColors.ToList();
                colors.InsertRange(corner + 1, additions.Select(add =>
                    cornerColors[corner].Lerp(cornerColors[nextCorner], add.T)));
                mesh.corner_colors[faceIndex] = colors.ToArray();
            }
        }
        mesh.hard_edges = hard.OrderBy(edge => edge.Item1).ThenBy(edge => edge.Item2)
            .SelectMany(edge => new[] { edge.Item1, edge.Item2 }).ToArray();
        mesh.uv_seams = seams.OrderBy(edge => edge.Item1).ThenBy(edge => edge.Item2)
            .SelectMany(edge => new[] { edge.Item1, edge.Item2 }).ToArray();
        if (preservePins)
        {
            byte[] updatedPins = facePins.SelectMany(pins => pins).ToArray();
            mesh.uv_pins = updatedPins.Any(value => value != 0) ? updatedPins : Array.Empty<byte>();
        }
        return true;
    }
}
