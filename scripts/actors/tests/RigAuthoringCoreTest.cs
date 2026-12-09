using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using GArray = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

public partial class RigAuthoringCoreTest : Node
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

    private static GArray Bones(KiwiModelComponent rig) => (GArray)rig.bones;
    private static GArray Surface(Mesh mesh, int surface = 0) => mesh.SurfaceGetArrays(surface);
    private static int Index(Mesh.ArrayType value) => (int)value;
    private static Vector3[] Points(Mesh mesh, int surface = 0) => Surface(mesh, surface)[Index(Mesh.ArrayType.Vertex)].AsVector3Array();

    private void ImportedSkinPlacementBounds()
    {
        var skeleton=new Skeleton3D();AddChild(skeleton);skeleton.AddBone("A");skeleton.AddBone("B");
        skeleton.SetBonePosePosition(1,Vector3.Up*2);
        using var skin=new Skin();skin.AddBind(0,Transform3D.Identity);
        skin.AddBind(1,new Transform3D(Basis.Identity,Vector3.Left));
        using var mesh=new ArrayMesh { BlendShapeMode=Mesh.BlendShapeMode.Relative };mesh.AddBlendShape("Lower");
        using var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[Index(Mesh.ArrayType.Vertex)]=new[] { Vector3.Zero,Vector3.Right,Vector3.Up };
        arrays[Index(Mesh.ArrayType.Bones)]=new[] { 0,0,0,0, 1,0,0,0, 0,1,0,0 };
        arrays[Index(Mesh.ArrayType.Weights)]=new[] { 1f,0,0,0, 1f,0,0,0, .5f,.5f,0,0 };
        using var shape=new GArray();shape.Resize((int)Mesh.ArrayType.Max);
        shape[Index(Mesh.ArrayType.Vertex)]=new[] { Vector3.Down*2,Vector3.Down*2,Vector3.Down*2 };
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<GArray> { shape });
        bool calculated=ModelImportedSkinBounds.TryCalculate(mesh,skin,skeleton,new[] { .5f },out var bounds);
        Check(calculated&&Math.Abs(bounds.Position.X+.5f)<.001f&&Math.Abs(bounds.Position.Y+1)<.001f&&
            Math.Abs(bounds.End.Y-1)<.001f,"Imported skin placement bounds include custom binds, bone poses and blend shapes");
        using var triangles=ModelImportedSkinBounds.BuildTriangles(mesh,skin,skeleton,new[] { .5f });
        using var hit=triangles?.IntersectRay(new Vector3(-.1f,0,2),Vector3.Forward);
        Check(triangles!=null&&hit!=null&&hit.Count>0&&hit["position"].AsVector3().IsEqualApprox(new Vector3(-.1f,0,0)),
            "Imported skin projection intersects the current posed and shaped triangle");
        skin.SetBindBone(1,-1);skin.SetBindName(1,"B");
        bool named=ModelImportedSkinBounds.TryCalculate(mesh,skin,skeleton,new[] { .5f },out var namedBounds);
        Check(named&&namedBounds.Position.IsEqualApprox(bounds.Position)&&namedBounds.Size.IsEqualApprox(bounds.Size),
            "Imported skin placement resolves named bone binds");
        skin.AddBind(999,Transform3D.Identity);
        Check(ModelImportedSkinBounds.TryCalculate(mesh,skin,skeleton,new[] { .5f },out var unusedBounds)&&
            unusedBounds.Position.IsEqualApprox(bounds.Position)&&unusedBounds.Size.IsEqualApprox(bounds.Size),
            "Unused invalid bind slots do not prevent imported skin placement bounds");
        skin.SetBindCount(2);
        using var eightArrays=arrays.Duplicate(true);
        eightArrays[Index(Mesh.ArrayType.Bones)]=new[] { 0,0,0,0,0,0,0,0, 1,0,0,0,0,0,0,0, 0,1,0,0,0,0,0,0 };
        eightArrays[Index(Mesh.ArrayType.Weights)]=new[] { 1f,0,0,0,0,0,0,0, 1f,0,0,0,0,0,0,0, .5f,.5f,0,0,0,0,0,0 };
        using var eightMesh=new ArrayMesh { BlendShapeMode=Mesh.BlendShapeMode.Relative };eightMesh.AddBlendShape("Lower");
        using var lods=new Settings();
        eightMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,eightArrays,new Godot.Collections.Array<GArray> { shape },lods,Mesh.ArrayFormat.FlagUse8BoneWeights);
        bool eight=ModelImportedSkinBounds.TryCalculate(eightMesh,skin,skeleton,new[] { .5f },out var eightBounds);
        Check(eight&&eightBounds.Position.IsEqualApprox(bounds.Position)&&eightBounds.Size.IsEqualApprox(bounds.Size),
            "Imported skin placement supports eight influence slots per vertex");
        var visual=new MeshInstance3D { Mesh=mesh,Skin=skin,Transform=new Transform3D(Basis.Identity,new Vector3(3,0,0)) };
        AddChild(visual);visual.Skeleton=visual.GetPathTo(skeleton);visual.SetBlendShapeValue(0,.5f);
        // This fixture only needs the visual lookup. Do not create a second
        // rendered editor world, but parent the eagerly allocated nodes so
        // explicitly freeing the canvas releases all native renderer RIDs.
        var canvas=new KiwiModelViewport();
        canvas.AddChild(canvas.viewport);canvas.viewport.AddChild(canvas.world);
        canvas.world.AddChild(canvas.camera);canvas.world.AddChild(canvas.grid);
        canvas.AddChild(canvas.display);canvas.AddChild(canvas.overlay);
        canvas.visuals["imported-part"]=visual;
        using var rig=new KiwiModelComponent { id="imported-rig",is_skeleton=true,transform=new Transform3D(Basis.Identity,new Vector3(2,1,0)) };
        using var part=new KiwiModelComponent { id="imported-part",skeleton_id=rig.id,skin=skin,skin_mesh=mesh,transform=visual.Transform };
        ModelBlendShapeValues.Write(part,"Lower",.5);
        var lookup=new Dictionary<string,Resource> { [rig.id]=rig,[part.id]=part };
        bool handedOff=ModelViewportTransforms.TryImportedSkinSurfaceBounds(canvas,part.id,lookup,lookup,out var instanceWorld,out var instanceBounds);
        Check(handedOff&&instanceWorld.IsEqualApprox(part.transform)&&instanceBounds.Position.IsEqualApprox(bounds.Position)&&
            instanceBounds.Size.IsEqualApprox(bounds.Size),"Imported skin placement uses the mesh instance transform rather than the armature transform");
        using(var projectionCache=new ModelImportedSkinProjectionCache())
        {
            var first=projectionCache.Get(visual);ulong firstId=first?.GetInstanceId()??0;
            bool reused=firstId!=0&&projectionCache.Get(visual)?.GetInstanceId()==firstId;
            visual.SetBlendShapeValue(0,.25f);var shapedProjection=projectionCache.Get(visual);ulong shapeId=shapedProjection?.GetInstanceId()??0;
            skeleton.SetBonePosePosition(1,Vector3.Up*3);var posedProjection=projectionCache.Get(visual);ulong poseId=posedProjection?.GetInstanceId()??0;
            skin.SetBindPose(0,new Transform3D(Basis.Identity,Vector3.Right*.1f));var reboundProjection=projectionCache.Get(visual);ulong bindId=reboundProjection?.GetInstanceId()??0;
            mesh.SurfaceUpdateVertexRegion(0,0,new byte[12]);var editedProjection=projectionCache.Get(visual);ulong meshId=editedProjection?.GetInstanceId()??0;
            Check(reused&&shapeId!=0&&shapeId!=firstId&&poseId!=0&&poseId!=shapeId&&bindId!=0&&bindId!=poseId&&meshId!=0&&meshId!=bindId,
                "Imported skin projection cache follows shape, pose, bind and mesh changes");
        }
        canvas.visuals.Clear();canvas.Free();
        visual.Skeleton=new NodePath();visual.Skin=null;visual.Mesh=null;visual.Free();
        skeleton.Free();
    }

    private void AlignBoundHierarchy()
    {
        using var primitives = new ModelPrimitives();
        using var mesh = (KiwiModelMesh)primitives.box(Vector3.One);
        using var session = new KiwiModelSession();
        var group = new KiwiModelComponent { id = "align-group" };
        var rig = new KiwiModelComponent { id = "align-rig", is_skeleton = true };
        KiwiRigMath.add_bone(rig, Vector3.Zero, Vector3.Up);
        string bone = rig.bones[0]["id"].AsString();
        var binding = new KiwiRigBinding { bone_ids = new[] { bone } };
        var child = new KiwiModelComponent { id = "align-child", parent_id = group.id, mesh = mesh,
            skeleton_id = rig.id, binding = binding };
        var reference = new KiwiModelComponent { id = "align-reference", mesh = mesh,
            transform = new Transform3D(Basis.Identity, new Vector3(5, 0, 0)) };
        foreach (var item in new[] { group, rig, child, reference }) session.document.components.Add(item);
        var guardLookup=ModelDocumentOperations.Lookup(session.document);
        Check(!ModelViewportTransforms.SoftBindingMovesWithRig(guardLookup,child,new[] { child.id }) &&
            ModelViewportTransforms.SoftBindingMovesWithRig(guardLookup,child,new[] { child.id,rig.id }),
            "Soft-bound object transform requires its armature to move with it");
        bool groupBlocked=!ModelViewportTransforms.SoftBindingTransformAllowed(guardLookup,new[] { group.id });
        bool groupAndRigAllowed=ModelViewportTransforms.SoftBindingTransformAllowed(guardLookup,new[] { group.id,rig.id });
        rig.parent_id=group.id;
        bool sharedParentAllowed=ModelViewportTransforms.SoftBindingTransformAllowed(guardLookup,new[] { group.id });
        rig.parent_id="";
        Check(groupBlocked&&groupAndRigAllowed&&sharedParentAllowed,
            "Parent transforms check soft-bound descendants and allow armatures moving with the parent");
        session.selected.Add(group.id); session.selected.Add(reference.id);
        string error = session.AlignComponents(ModelSessionEdits.Alignment.Center, 0);
        Check(error.Contains("soft-bound") && session.document.component(group.id)!.transform.IsEqualApprox(Transform3D.Identity),
            "Alignment rejects moving a soft-bound descendant away from its armature");

        // A canceled transaction restores document objects; resolve them again.
        group = session.document.component("align-group")!; rig = session.document.component("align-rig")!;
        child = session.document.component("align-child")!;
        rig.parent_id = group.id;
        error = session.AlignComponents(ModelSessionEdits.Alignment.Center, 0);
        bool movedTogether = error.Length == 0 && Math.Abs(session.document.component(group.id)!.transform.Origin.X - 5) < .0001f;
        session.undo();
        bool undone = session.document.component(group.id)!.transform.IsEqualApprox(Transform3D.Identity);
        session.redo();
        Check(movedTogether && undone && Math.Abs(session.document.component(group.id)!.transform.Origin.X - 5) < .0001f,
            "Alignment moves an armature and soft-bound descendant together and undoes as one action");

        session.undo();
        rig = session.document.component("align-rig")!; rig.parent_id = "";
        child = session.document.component("align-child")!;
        var rigid = child.binding!.copy_binding(); rigid.rigid_bone_id = bone;
        using (var math = new RigMath()) rigid.attachment_offset = math.globals(Bones(rig), false)[0].AffineInverse();
        child.binding = rigid;
        error = session.AlignComponents(ModelSessionEdits.Alignment.Center, 0);
        var movedBinding = session.document.component("align-child")!.binding!;
        bool offsetMoved = error.Length == 0 && Math.Abs(movedBinding.mesh_to_rig.Origin.X - 5) < .0001f;
        session.undo();
        Check(offsetMoved && session.document.component("align-child")!.binding!.mesh_to_rig.IsEqualApprox(Transform3D.Identity),
            "Alignment updates and undoes rigid descendant attachment offsets");

        var other = new KiwiModelComponent { id = "align-soft-child", parent_id = "align-group", mesh = mesh,
            skeleton_id = "align-rig", binding = new KiwiRigBinding { bone_ids = new[] { bone } } };
        session.document.components.Add(other);
        error = session.AlignComponents(ModelSessionEdits.Alignment.Center, 0);
        Check(error.Contains("soft-bound") &&
            session.document.component("align-group")!.transform.IsEqualApprox(Transform3D.Identity) &&
            session.document.component("align-child")!.binding!.mesh_to_rig.IsEqualApprox(Transform3D.Identity),
            "A blocked soft-bound descendant rolls back the whole alignment including staged rigid offsets");
        var restoredSoft=session.document.component("align-soft-child")!;
        session.document.components.Remove(restoredSoft);
        using var smallSource=session.document.snapshot();
        session.document.component("align-group")!.transform=new Transform3D(Basis.Identity,Vector3.Right*.000001f);
        string smallError=session.complete_rigid_object_transforms(smallSource);
        Check(smallError.Length==0 && session.document.component("align-child")!.binding!.mesh_to_rig.Origin.X>0,
            "A small rigid attachment movement updates its rest-space binding");
    }

    private void SeamWeightDifferences()
    {
        var firstIds=new[] {0,0,1,0};var firstWeights=new[] {.2f,.3f,.5f,0f};
        var sameIds=new[] {0,1,1,0};var sameWeights=new[] {.5f,.2f,.3f,0f};
        var otherIds=new[] {1,0,0,0};var otherWeights=new[] {1f,0,0,0};
        Check(Math.Abs(RigUiInspector.WeightDifference(firstIds,firstWeights,0,sameIds,sameWeights,0,4))<.00001f&&
            Math.Abs(RigUiInspector.WeightDifference(firstIds,firstWeights,0,otherIds,otherWeights,0,4)-1f)<.00001f,
            "Weight seam diagnostics compare combined bone influences regardless of slot order");
    }

    private void MatchSeamWeights()
    {
        using var mesh = new ArrayMesh();
        using var arrays = new GArray();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[Index(Mesh.ArrayType.Vertex)] = new[] { Vector3.Zero, Vector3.Right, Vector3.Up };
        for (int surface = 0; surface < 3; surface++) mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        using var binding = new KiwiRigBinding { source_mesh = mesh, bone_ids = new[] { "a", "b" },
            indices = new() { new int[12], new[] { 1,0,0,0,0,0,0,0,0,0,0,0 }, new int[12] },
            weights = new() { new[] { 1f,0,0,0,1f,0,0,0,1f,0,0,0 }, new[] { 1f,0,0,0,1f,0,0,0,1f,0,0,0 }, new[] { 1f,0,0,0,1f,0,0,0,1f,0,0,0 } } };
        using var rig = new KiwiModelComponent { id = "rig" };
        using var item = new KiwiModelComponent { id = "mesh", skeleton_id = "rig", binding = binding };
        using var region = new Settings();
        for (int surface = 0; surface < 3; surface++)
            region[$"mesh:{surface}:0"] = new Settings { ["id"] = "mesh", ["surface"] = surface, ["vertex"] = 0 };
        using var targets = new GArray { item };
        using var weighting = new RigWeighting();
        using var prepared = weighting.PrepareSeamMatch(rig, targets, region);
        using var after = prepared["after"].AsGodotDictionary();
        Check(after.Count == 3 && prepared["groups"].AsInt32() == 1 && after.Values.All(raw =>
        {
            using var entry = raw.AsGodotDictionary(); using var values = entry["values"].AsGodotDictionary();
            return Math.Abs(values[0].AsDouble() - 2.0 / 3.0) < .00001 && Math.Abs(values[1].AsDouble() - 1.0 / 3.0) < .00001;
        }), "Matching a seam averages all selected coincident weights");
        using (var session = new KiwiModelSession())
        using (var editor = KiwiRigEditor.for_session(session))
        {
            rig.is_skeleton = true;
            item.mesh = KiwiModelMesh.from_mesh(mesh);
            session.document.components.Add(rig);
            session.document.components.Add(item);
            session.select("mesh"); editor.rig_id = "rig";
            string result = editor._native.MatchSelectedSeamWeights(region);
            bool changed = result.Contains("Matched") && Math.Abs(binding.vertex(0, 0)[0].AsDouble() - 2.0 / 3.0) < .0001;
            session.undo();
            bool restored = Math.Abs(binding.vertex(0, 0)[0].AsDouble() - 1) < .0001 && binding.vertex(1, 0).ContainsKey(1);
            session.redo();
            bool redone = Math.Abs(binding.vertex(0, 0)[0].AsDouble() - 2.0 / 3.0) < .0001;
            Check(changed && restored && redone, "Matching selected seam weights undoes and redoes as one session action");
            session.undo();
        }
        binding.vertex_influence_locks[new Vector2I(0, 0)] = new[] { "a" };
        using var compatible = weighting.PrepareSeamMatch(rig, targets, region);
        Check(compatible["after"].AsGodotDictionary().Count == 1 && compatible["skipped"].AsInt32() == 0,
            "A lock on one seam copy guides unlocked copies to a common value");
        binding.vertex_influence_locks[new Vector2I(1, 0)] = new[] { "b" };
        using var locked = weighting.PrepareSeamMatch(rig, targets, region);
        Check(locked["after"].AsGodotDictionary().Count == 0 && locked["skipped"].AsInt32() == 1,
            "Conflicting seam locks leave the whole seam unchanged");
        binding.vertex_influence_locks.Clear();
        var brokenWeights = binding.weights[2]; brokenWeights[0] = float.NaN; binding.weights[2] = brokenWeights;
        using var invalid = weighting.PrepareSeamMatch(rig, targets, region);
        Check(invalid["after"].AsGodotDictionary().Count == 0 && invalid["skipped"].AsInt32() == 1,
            "An invalid selected seam vertex prevents partial changes to its group");
    }

    private void ManualUvWithoutSourceChannel()
    {
        using var source = new ArrayMesh();
        using var arrays = new GArray(); arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[Index(Mesh.ArrayType.Vertex)] = new[] { Vector3.Zero, Vector3.Right, Vector3.Back };
        source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        using var rig = new KiwiModelComponent { id = "uv-rig", is_skeleton = true };
        KiwiRigMath.add_bone(rig, Vector3.Zero, Vector3.Up);
        string bone = rig.bones[0]["id"].AsString();
        using var binding = new KiwiRigBinding { source_mesh = source, bone_ids = new[] { bone },
            indices = new() { new int[12] }, weights = new() { new[] { 1f, 0, 0, 0, 1f, 0, 0, 0, 1f, 0, 0, 0 } } };
        using var mesh = KiwiModelMesh.from_mesh(source);
        using var item = new KiwiModelComponent { id = "uv-mesh", mesh = mesh, binding = binding,
            skeleton_id = rig.id, geometry_source = source };
        item.geometry_source_hash = GD.Hash(new GArray { mesh.vertices, mesh.faces, mesh.uv, mesh.materials, mesh.corner_colors });
        using var session = new KiwiModelSession();
        session.document.components.Add(rig); session.document.components.Add(item); session.select(item.id);
        session.begin(); item.mesh!.uv[0] = new[] { Vector2.Zero, Vector2.Right, Vector2.Down };
        string error = ModelUvImportedEdit.Complete(session, item.id);
        if (error.Length == 0) session.commit("Edit UV coordinates"); else session.cancel();
        var updated = session.document.component(item.id)!;
        bool created = error.Length == 0 && updated.binding?.source_mesh is Mesh updatedSource &&
            updatedSource.SurfaceGetArrays(0)[Index(Mesh.ArrayType.TexUV)].AsVector2Array().Length == 3;
        session.undo();
        bool undone = session.document.component(item.id)!.binding!.source_mesh!.SurfaceGetArrays(0)[Index(Mesh.ArrayType.TexUV)].VariantType == Variant.Type.Nil;
        session.redo();
        bool redone = session.document.component(item.id)!.binding!.source_mesh!.SurfaceGetArrays(0)[Index(Mesh.ArrayType.TexUV)].AsVector2Array().Length == 3;
        Check(created && undone && redone, "Manual UV editing adds a UV channel to a skin and preserves undo/redo: " + error);
    }

    private void ManualUvDistinctWeightSeam()
    {
        using var source = new ArrayMesh(); using var arrays = new GArray(); arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[Index(Mesh.ArrayType.Vertex)] = new[] { Vector3.Zero, Vector3.Right, Vector3.Back, Vector3.Zero, Vector3.Left, Vector3.Forward };
        source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        using var rig = new KiwiModelComponent { id = "uv-seam-rig", is_skeleton = true };
        KiwiRigMath.add_bone(rig, Vector3.Zero, Vector3.Up); KiwiRigMath.add_bone(rig, Vector3.Right, Vector3.Right + Vector3.Up);
        string[] bones = { rig.bones[0]["id"].AsString(), rig.bones[1]["id"].AsString() };
        using var binding = new KiwiRigBinding { source_mesh = source, bone_ids = bones,
            indices = new() { new[] { 0,0,0,0,0,0,0,0,0,0,0,0,1,0,0,0,1,0,0,0,1,0,0,0 } },
            weights = new() { new[] { 1f,0,0,0,1f,0,0,0,1f,0,0,0,1f,0,0,0,1f,0,0,0,1f,0,0,0 } } };
        binding.vertex_influence_locks[new Vector2I(0, 3)] = new[] { bones[1] };
        using var mesh = KiwiModelMesh.from_mesh(source);
        using var item = new KiwiModelComponent { id = "uv-seam-mesh", mesh = mesh, binding = binding, skeleton_id = rig.id, geometry_source = source };
        item.geometry_source_hash = GD.Hash(new GArray { mesh.vertices, mesh.faces, mesh.uv, mesh.materials, mesh.corner_colors });
        using var session = new KiwiModelSession(); session.document.components.Add(rig); session.document.components.Add(item); session.select(item.id);
        string unwrapError = session.edit_mesh("Unwrap UV (face atlas)", 0);
        var unwrapped = session.document.component(item.id)!;
        bool unwrapPreserved = unwrapError.Length == 0 && unwrapped.binding is { } unwrapBinding &&
            Enumerable.Range(0, 6).All(vertex => unwrapBinding.indices[0][vertex * 4] == (vertex < 3 ? 0 : 1)) &&
            unwrapBinding.vertex_influence_locks.Values.Any(value => value.AsStringArray().Contains(bones[1]));
        if (unwrapError.Length == 0) session.undo();
        Check(unwrapPreserved, "UV unwrap preserves distinct weights and locks on UV-free imported seam corners: " + unwrapError);
        foreach (string command in new[] { "Shade smooth", "Flip normals" })
        {
            string editError = session.edit_mesh(command, 0);
            var resultItem = session.document.component(item.id)!;
            bool retained = editError.Length == 0 && resultItem.binding is { } editedBinding &&
                Enumerable.Range(0, 6).All(vertex => editedBinding.indices[0][vertex * 4] == (vertex < 3 ? 0 : 1)) &&
                editedBinding.vertex_influence_locks.Values.Any(value => value.AsStringArray().Contains(bones[1]));
            if (editError.Length == 0) session.undo();
            Check(retained, command + " preserves distinct UV-free seam weights and locks: " + editError);
        }
        var current = session.document.component(item.id)!;
        session.begin(); current.mesh!.uv[0] = new[] { Vector2.Zero, Vector2.Right, Vector2.Down };
        string error = ModelUvImportedEdit.Complete(session, item.id);
        if (error.Length == 0) session.commit("Edit UV coordinates"); else session.cancel();
        var updated = session.document.component(item.id)!;
        bool preserved = error.Length == 0 && updated.binding is { } result &&
            Enumerable.Range(0, 6).All(vertex => result.indices[0][vertex * 4] == (vertex < 3 ? 0 : 1)) &&
            result.vertex_influence_locks.Values.Any(value => value.AsStringArray().Contains(bones[1]));
        session.undo(); bool undone = session.document.component(item.id)!.binding!.source_mesh == source;
        session.redo(); bool redone = session.document.component(item.id)!.binding!.indices[0][12] == 1;
        Check(preserved && undone && redone, "Manual UV editing preserves distinct UV-free seam weights and locks through undo/redo: " + error);
    }

    private void WeightedRepeatedMaterialSlots()
    {
        using var source = new ArrayMesh(); using var first = new GArray(); using var second = new GArray();
        first.Resize((int)Mesh.ArrayType.Max); second.Resize((int)Mesh.ArrayType.Max);
        first[Index(Mesh.ArrayType.Vertex)] = new[] { Vector3.Zero, Vector3.Right, Vector3.Back };
        second[Index(Mesh.ArrayType.Vertex)] = new[] { Vector3.Right * 2, Vector3.Right * 3, Vector3.Right * 2 + Vector3.Back };
        source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, first); source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, second);
        source.SetMeta("kiwi_modifier_source_surfaces", new[] { 2, 2 }); source.SetMeta("kiwi_material_repartitioned", true);
        using var rig = new KiwiModelComponent { id = "slot-rig", is_skeleton = true };
        KiwiRigMath.add_bone(rig, Vector3.Zero, Vector3.Up); KiwiRigMath.add_bone(rig, Vector3.Right, Vector3.Right + Vector3.Up);
        string[] bones = { rig.bones[0]["id"].AsString(), rig.bones[1]["id"].AsString() };
        using var binding = new KiwiRigBinding { source_mesh = source, bone_ids = bones,
            indices = new() { new int[12], new[] { 1,0,0,0,1,0,0,0,1,0,0,0 } },
            weights = new() { new[] { 1f,0,0,0,1f,0,0,0,1f,0,0,0 }, new[] { 1f,0,0,0,1f,0,0,0,1f,0,0,0 } } };
        using var mesh = KiwiModelMesh.from_mesh(source); mesh.materials = new[] { 2, 2 };
        using var item = new KiwiModelComponent { id = "slot-mesh", mesh = mesh, binding = binding, skeleton_id = rig.id, geometry_source = source };
        using var a = new StandardMaterial3D(); using var b = new StandardMaterial3D(); using var c = new StandardMaterial3D();
        item.surface_materials.Add(a); item.surface_materials.Add(b); item.surface_materials.Add(c);
        item.geometry_source_hash = GD.Hash(new GArray { mesh.vertices, mesh.faces, mesh.uv, mesh.materials, mesh.corner_colors });
        using var session = new KiwiModelSession(); session.document.components.Add(rig); session.document.components.Add(item); session.select(item.id);
        string error = session.edit_mesh("Shade smooth", 0);
        var updated = session.document.component(item.id)!;
        bool preserved = error.Length == 0 && updated.mesh!.materials.SequenceEqual(new[] { 2, 2 }) &&
            updated.surface_materials.Count == 3 && updated.surface_materials[2] == c && updated.binding is { } result &&
            result.indices.Count == 2 && result.indices[0][0] == 0 && result.indices[1][0] == 1 &&
            updated.geometry_source is ArrayMesh output && output.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array().SequenceEqual(new[] { 2, 2 });
        if (error.Length == 0) session.undo();
        bool undone = session.document.component(item.id)!.geometry_source == source;
        if (error.Length == 0) session.redo();
        bool redone = session.document.component(item.id)!.mesh!.materials.SequenceEqual(new[] { 2, 2 });
        Check(preserved && undone && redone, "Rigged shading preserves repeated sparse material slots and weights through undo/redo: " + error);
    }

    private void ExactCoincidentCornerWeights()
    {
        using var mesh=new ArrayMesh();
        using var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[Index(Mesh.ArrayType.Vertex)]=new[]{Vector3.Zero,Vector3.Right,Vector3.Up,Vector3.Zero,Vector3.Right,Vector3.Up};
        arrays[Index(Mesh.ArrayType.TexUV)]=new[]{Vector2.Zero,Vector2.Right,Vector2.Down,Vector2.Zero,Vector2.Right,Vector2.Down};
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
        var ids=new int[24];ids[3*4]=1;
        var weights=new float[24];for(int vertex=0;vertex<6;vertex++)weights[vertex*4]=1;
        using var donor=new KiwiRigBinding {source_mesh=mesh,bone_ids=new[]{"first","second"},
            indices=new(){ids},weights=new(){weights}};
        donor.vertex_influence_locks[new Vector2I(0,3)]=new[]{"second"};
        var transfer=RigWeightTransfer.Create(donor,static()=>false);
        using var result=transfer?.Transfer(mesh,Transform3D.Identity,static()=>false,preserveCorners:true,
            requireExactCorners:true,sourceSurfaces:new[]{0},sourceCornerIndices:new[]{Enumerable.Range(0,6).ToArray()});
        Check(result!=null&&result.indices[0][0]==0&&result.indices[0][3*4]==1&&
            result.vertex_influence_locks.ContainsKey(new Vector2I(0,3)),
            "Exact render-corner mapping preserves distinct coincident weights and locks");
        using var invalid=transfer?.Transfer(mesh,Transform3D.Identity,static()=>false,preserveCorners:true,
            requireExactCorners:true,sourceSurfaces:new[]{0},sourceCornerIndices:new[]{new[]{1,0,2,3,4,5}});
        Check(invalid==null,"A stale render-corner mapping is rejected");
    }

    private void PendingSourceRigAction()
    {
        using var session = new KiwiModelSession();
        using var editor = KiwiRigEditor.for_session(session);
        string id = editor.create("Flexible chain", 3)!.id;
        var before = session.snapshot();
        var original = session.document.component(id)!.bones[0]["name"].AsString();
        session.pending_source_cancel = Variant.From(Callable.From(() =>
        {
            session.pending_source_cancel = default;
            session.restore(before);
        }));
        editor._native.rename("Changed");
        Check(session.document.component(id)!.bones[0]["name"].AsString() == original &&
            editor.message.Contains("pending edit"),
            "Rig edits do not mutate discarded components after a pending source edit restores the document");
        session.begin();
        session.pending_source_cancel = Variant.From(Callable.From(() =>
        {
            session.pending_source_cancel = default;
            session.cancel();
        }));
        editor._native.rename("Changed during source edit");
        Check(session.document.component(id)!.bones[0]["name"].AsString() == original &&
            session._gesture.Count == 0 && editor.message.Contains("pending edit"),
            "A pending source edit is canceled before a rig command joins its gesture");
        session.begin();
        editor._native.rename("Changed during gesture");
        Check(session.document.component(id)!.bones[0]["name"].AsString() == "Changed during gesture" &&
            session._gesture.Count > 0,
            "Rig changes join an active inspector gesture without committing it");
        session.cancel();
        Check(session.document.component(id)!.bones[0]["name"].AsString() == original,
            "Canceling the inspector gesture restores the rig change");
    }

    private async void Run()
    {
        string path = $"user://Authored Rig {ActorData.new_id()}.tres";
        string presetPath = $"user://Custom Rig {ActorData.new_id()}.tres";
        try
        {
            ImportedSkinPlacementBounds();
            AlignBoundHierarchy();
            TransferWeights();
            ExactCoincidentCornerWeights();
            SeamWeightDifferences();
            MatchSeamWeights();
            ManualUvWithoutSourceChannel();
            ManualUvDistinctWeightSeam();
            WeightedRepeatedMaterialSlots();
            TransferPose();
            ContextualPoseTransfer();
            GeometryAutoRig();
            AutomaticMechanicalBinding();
            FreeBoneTipFitting();
            PresetSurfaceFit();
            MirrorChainPreflight();
            SmallRigBoundsFit();
            SmallWeightBrush();
            PaintBlockEquivalence();
            SmoothAcrossMaterialSeams();
            WeightOriginMapping();
            ExtrudedShapeOriginMapping();
            ExtrusionSeamWeights();
            PoseGlobalUsesLimits();
            DriverSourcesAfterDeletion();
            HierarchyEditPreservesPose();
            GroupPoseUsesLimitedParents();
            SymmetricJointPreflight();
            BoneRollPreservesChildren();
            PendingSourceRigAction();
            DisplayedSkeletonSkinning();
            DisplayedBlendShapeSkinning();
            FineDragNumber();
            SubdivideWeights();
            foreach (var category in KiwiRigTemplates.categories().Values)
            foreach (string kind in category.AsStringArray())
            {
                using var template = KiwiRigTemplates.create(kind, new Aabb(new Vector3(-1, -2, -1), new Vector3(2, 4, 2)), 8);
                Check(template?.bones.Count > 0 && KiwiRigMath.validate(Bones(template)).Length == 0, $"Template has editable valid bones ({kind})");
                using var smallTemplate = KiwiRigTemplates.create(kind, new Aabb(Vector3.Zero, Vector3.One * .001f), 8);
                Check(smallTemplate?.bones.Count > 0 && KiwiRigMath.validate(Bones(smallTemplate)).Length == 0,
                    $"Template remains valid at small model scale ({kind})");
                if(smallTemplate!=null)
                {
                    var byId=smallTemplate.bones.ToDictionary(bone=>bone["id"].AsString());
                    bool paired=smallTemplate.bones.All(bone=>
                    {
                        string mirror=bone["mirror_id"].AsString();
                        return mirror.Length==0 || byId.TryGetValue(mirror,out var other) &&
                            other["mirror_id"].AsString()==bone["id"].AsString();
                    });
                    Check(paired,$"Template mirror links are reciprocal ({kind})");
                }
            }
            using(var branchMath=new RigMath())
            for(int axis=0;axis<3;axis++)foreach(int segments in new[] {3,8,11})
            {
                var dimensions=Vector3.One;dimensions[axis]=4;
                using var branch=KiwiRigTemplates.create("Branch",new Aabb(-dimensions*.5f,dimensions),segments)!;
                var poses=branchMath.globals(Bones(branch),false);bool mirrored=true;
                for(int index=0;index<branch.bones.Count;index++)
                {
                    var bone=branch.bones[index];string partner=bone["mirror_id"].AsString();if(partner.Length==0)continue;
                    int other=Enumerable.Range(0,branch.bones.Count).FirstOrDefault(i=>branch.bones[i]["id"].AsString()==partner,-1);
                    if(other<0){mirrored=false;break;}
                    Vector3 head=poses[index].Origin;head.X=-head.X;
                    Vector3 tail=branchMath.tail(bone,poses[index]);tail.X=-tail.X;
                    mirrored &= head.DistanceTo(poses[other].Origin)<1e-4f&&
                        tail.DistanceTo(branchMath.tail(branch.bones[other],poses[other]))<1e-4f;
                }
                Check(mirrored,$"Branch template matches X symmetry for axis {axis}, segments {segments}");
                if(axis==0)
                {
                    var branchEnds=Enumerable.Range(0,branch.bones.Count)
                        .Where(index=>branch.bones[index]["name"].AsString().Contains("_tip_"))
                        .Select(index=>branchMath.tail(branch.bones[index],poses[index])).ToArray();
                    Check(branchEnds.Any(point=>point.Z>0)&&branchEnds.Any(point=>point.Z<0),
                        $"X-aligned branch template covers both transverse directions ({segments} segments)");
                }
            }
            using var session = new KiwiModelSession();
            var component = session.add("Cylinder", new Settings { ["height"] = 4.0, ["radius"] = 0.3, ["segments"] = 16 });
            component.title = "Tentacle";
            using var editor = KiwiRigEditor.for_session(session);
            string armatureId = editor.create("Flexible chain", 6)!.id;
            string meshId = component.id;
            KiwiModelComponent Rig() => session.document.component(armatureId)!;
            KiwiModelComponent Body() => session.document.component(meshId)!;
            KiwiRigBinding Binding() => Body().binding!;
            Vector3[] Pose() => Binding().deformed_points(Rig(), 0);
            Check(Rig().bones.Count == 6 && KiwiRigMath.validate(Bones(Rig())).Length == 0, "Flexible chain uses arbitrary bone names");
            editor._native.select_only(2);
            editor._native.select_hierarchy("descendants");
            Check(editor.selected_bone == 2 && editor._native.selected_bones.OrderBy(index => index).SequenceEqual(new[] { 2, 3, 4, 5 }),
                "Selecting a chain includes descendants and retains the active bone");
            editor._native.select_hierarchy("ancestors");
            Check(editor.selected_bone == 2 && editor._native.selected_bones.OrderBy(index => index).SequenceEqual(new[] { 0, 1, 2 }),
                "Selecting ancestors preserves the active bone");
            editor._native.select_hierarchy("children");
            Check(editor.selected_bone == 2 && editor._native.selected_bones.OrderBy(index => index).SequenceEqual(new[] { 2, 3 }),
                "Selecting children includes only direct children");
            editor._native.select_only(2);
            Rig().bones[2]["connected"] = true;
            editor._native.disconnect_joint();
            Check(!Rig().bones[2]["connected"].AsBool(), "Disconnect joint keeps the bone while releasing its joint");
            session.undo();
            Check(Rig().bones[2]["connected"].AsBool(), "Undo restores the connected joint");
            session.redo();
            Check(!Rig().bones[2]["connected"].AsBool(), "Redo restores the disconnected joint");
            session.undo();
            editor._native.select_only(0);
            foreach (string method in new[] { "Distance", "Envelope", "Smooth" })
            {
                Check(editor.bind(method).Length == 0 && Binding().validate(Rig()).Length == 0 &&
                    Body().skin_mesh!.GetSurfaceCount() == Binding().source_mesh!.GetSurfaceCount(), $"{method} binding preserves surfaces and normalized influences");
            }
            var source = Binding().source_mesh!;
            var sourceUv = Surface(source)[Index(Mesh.ArrayType.TexUV)].AsVector2Array();
            using var render = Binding().render_mesh();
            var rendered = Surface(render);
            Check(rendered[Index(Mesh.ArrayType.TexUV)].AsVector2Array().SequenceEqual(sourceUv), "Binding preserves UVs");
            Check(rendered[Index(Mesh.ArrayType.Bones)].AsInt32Array().Length == Points(render).Length * 4, "Weighted mesh has four real skin influences per vertex");
            var unrolled = Pose();
            var restBeforeRoll = KiwiRigMath.globals(Bones(Rig()), false);
            session.begin();
            editor._native.set_roll(2, Mathf.Pi / 3);
            session.commit("Change bone roll");
            var restAfterRoll = KiwiRigMath.globals(Bones(Rig()), false);
            Check(restBeforeRoll[2].Basis.X.DistanceTo(restAfterRoll[2].Basis.X) > .5f &&
                unrolled.Zip(Pose()).All(pair => pair.First.DistanceTo(pair.Second) < .0001f) &&
                Binding().validate(Rig()).Length == 0,
                "Changing bone roll refreshes a bound skin without moving its rest geometry");
            session.undo();
            Check(KiwiRigMath.globals(Bones(Rig()), false)[2].Basis.X.DistanceTo(restBeforeRoll[2].Basis.X) < .0001f &&
                unrolled.Zip(Pose()).All(pair => pair.First.DistanceTo(pair.Second) < .0001f),
                "Undo restores the bone axes and bound geometry after a roll edit");
            var before = Pose();
            editor.selected_bone = 2;
            var rotation = Rig().bones[2]["rotation"].AsVector3() + Vector3.Back * 55;
            editor.pose("rotation", rotation);
            Check(!before.SequenceEqual(Pose()), "Bone posing genuinely deforms the vertices");
            var mesh = Body().skin_mesh;
            editor.pose("rotation", rotation + Vector3.Right * 10);
            Check(Body().skin_mesh == mesh, "Posing reuses the weighted mesh");
            session.undo();
            session.undo();
            Check(before.SequenceEqual(Pose()), "Undo restores the original deformation");
            string stableId = Rig().bones[1]["id"].AsString();
            editor.selected_bone = 1;
            editor.insert_joint();
            Check(Rig().bones.Count == 7 && Binding().validate(Rig()).Length == 0 && Rig().bones[1]["id"].AsString() == stableId,
                "Joint insertion remaps weights while preserving existing bone identity");
            session.undo();
            editor.selected_bone = 2;
            editor.delete_bone();
            Check(Rig().bones.Count == 5 && Binding().validate(Rig()).Length == 0, "Deleting a weighted bone remaps its influences");
            session.undo();
            Check(Rig().bones.Count == 6 && Binding().validate(Rig()).Length == 0, "Undo restores removed bone and weights");
            var beforeRest = Pose();
            session.begin();
            var world = KiwiRigMath.globals(Bones(Rig()))[2];
            editor.move_joint(2, true, KiwiRigMath.tail(Rig().bones[2], world) + Vector3.Right * 0.1f);
            session.commit("Edit rest joint");
            Check(Binding().validate(Rig()).Length == 0 && beforeRest.Zip(Pose()).All(pair => pair.First.DistanceTo(pair.Second) <= 0.0001),
                "Rest joint edits update inverse binds and preserve rest geometry");
            session.undo();
            var old = Binding().vertex(0, 0);
            int locked = old.Keys.First().AsInt32();
            Binding().locked_bones = new[] { Binding().bone_ids[locked] };
            var corrected = KiwiRigWeighting.corrected(Binding(), 0, 0, (locked + 1) % Rig().bones.Count, "Add", 0.4);
            Check(Mathf.IsEqualApprox(corrected.GetValueOrDefault(locked, 0.0).AsDouble(), old[locked].AsDouble()) &&
                Mathf.IsEqualApprox(corrected.Values.Sum(value => value.AsDouble()), 1), "Paint preserves locked weights and normalizes the remaining budget");
            Binding().locked_bones = Array.Empty<string>();
            using(var rangeBinding=new KiwiRigBinding {bone_ids=new[]{"a","b"}})
            using(var normalizer=new RigWeighting())
            {
                foreach(double magnitude in new[]{1e-200,1e300})
                {
                    using var normalized=normalizer.normalized(rangeBinding,new Settings{[0]=magnitude,[1]=2*magnitude},0,0);
                    Check(normalized.Count==2&&Math.Abs(normalized[0].AsDouble()-1.0/3)<.000001&&
                        Math.Abs(normalized[1].AsDouble()-2.0/3)<.000001,
                        "Weight normalization retains proportions across extreme finite magnitudes");
                }
                rangeBinding.locked_bones=new[]{"a"};
                using var lockedRemainder=normalizer.normalized(rangeBinding,new Settings{[0]=.25,[1]=1e-200},0,0);
                Check(Math.Abs(lockedRemainder[0].AsDouble()-.25)<.000001&&
                    Math.Abs(lockedRemainder[1].AsDouble()-.75)<.000001,
                    "Tiny unlocked weights receive the budget left by locked influences");
            }
            using(var sparseBinding=new KiwiRigBinding
            {
                bone_ids=new[]{"paint","unused","other"},
                indices=new(){new[]{0,2,0,0}},weights=new(){new[]{.9999995f,.0000005f,0f,0f}}
            })
            {
                using var replaced=KiwiRigWeighting.corrected(sparseBinding,0,0,0,"Replace",.5);
                Check(Math.Abs(replaced[0].AsDouble()-.5)<.000001&&Math.Abs(replaced[2].AsDouble()-.5)<.000001&&
                    !replaced.ContainsKey(1),"Replacing a weight preserves a tiny existing influence without adding a fallback bone");
            }
            using (var clearFixture = new KiwiRigBinding
            {
                bone_ids = new[] { "paint", "other" },
                indices = new Godot.Collections.Array<int[]> { new[] { 0, 1, 0, 0 } },
                weights = new Godot.Collections.Array<float[]> { new[] { .8f, .2f, 0f, 0f } }
            })
            {
                using var noClear = KiwiRigWeighting.corrected(clearFixture, 0, 0, 0, "Clear", 0);
                using var halfClear = KiwiRigWeighting.corrected(clearFixture, 0, 0, 0, "Clear", .5);
                using var fullClear = KiwiRigWeighting.corrected(clearFixture, 0, 0, 0, "Clear", 1);
                Check(Math.Abs(noClear[0].AsDouble() - .8) < .0001 && Math.Abs(halfClear[0].AsDouble() - .4) < .0001 &&
                    Math.Abs(fullClear.GetValueOrDefault(0, 0).AsDouble()) < .0001 &&
                    Math.Abs(halfClear.Values.Sum(value => value.AsDouble()) - 1) < .0001,
                    "Clear weight brush respects strength while full cleanup still removes the influence");
                clearFixture.locked_bones = new[] { "paint" };
                using var lockedClear = KiwiRigWeighting.corrected(clearFixture, 0, 0, 0, "Clear", 1);
                Check(Math.Abs(lockedClear[0].AsDouble() - .8) < .0001,
                    "The clear brush leaves a locked influence unchanged");
            }
            Settings Patch(Settings weights) => new() { ["v"] = new Settings { ["id"] = meshId, ["surface"] = 0, ["vertex"] = 0, ["values"] = weights } };
            var undo = Patch(Binding().vertex(0, 0));
            var redo = Patch(new Settings { [0] = 1.0 });
            using var weak = GodotObject.WeakRef(session)!;
            KiwiRigEditor.apply_weight_patch(session, redo);
            session.custom_action("Sparse weight edit",
                Callable.From(() => KiwiRigEditor.apply_weight_patch(weak, undo)),
                Callable.From(() => KiwiRigEditor.apply_weight_patch(weak, redo)), 1);
            Check(session._undo[^1].ContainsKey("custom") && !session._undo[^1].ContainsKey("document"), "Weight history stores sparse vertex deltas");
            session.undo();
            Check(Binding().vertex(0, 0).RecursiveEqual(undo["v"].AsGodotDictionary()["values"].AsGodotDictionary()), "Sparse undo restores exact vertex weights");
            session.redo();
            Check(Binding().vertex(0, 0).Count == 1 && Binding().vertex(0, 0)[0].AsDouble() == 1, "Sparse redo restores the edited weights");
            var owner = new RefCounted();
            using var expired = GodotObject.WeakRef(owner)!;
            owner.Dispose();
            KiwiRigEditor.apply_weight_patch(expired, new Settings());
            Check(expired.GetRef().VariantType == Variant.Type.Nil, "Weight history ignores a closed owner");
            Check(ResourceSaver.Save(session.document, path) == Error.Ok, "Authored model saves with its weights");
            using var reopened = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(reopened.validate().Length == 0 && reopened.component(meshId)?.binding != null, "Round-trip preserves editable binding data");
            using var preset = editor.preset();
            Check(ResourceSaver.Save(preset, presetPath) == Error.Ok &&
                RigPreset.accepts(ResourceLoader.Load(presetPath, cacheMode: ResourceLoader.CacheMode.Ignore)), "Armature can be saved separately as a reusable preset");
            using var reuse = KiwiRigEditor.for_session(session);
            session.select(meshId);
            Check(reuse.load_preset(preset), "A preset fits another target while preserving the original rig");
            int boneCount = Rig().bones.Count;
            editor.rig_id = armatureId;
            editor.selected_bone = 2;
            editor.duplicate_chain(true);
            Check(Rig().bones.Count > boneCount && KiwiRigMath.validate(Bones(Rig())).Length == 0, "Mirrored chains preserve hierarchy");
            session.undo();
            var gear = session.add("Gear", new Settings(), Vector3.Right * 2);
            editor.rig_id = armatureId;
            editor.selected_bone = 3;
            Check(editor.bind("Rigid").Length == 0 && session.document.component(gear.id) is { skin: null, binding.rigid_bone_id.Length: > 0 },
                "Mechanical components can follow a bone without deforming");
            if(gear.binding is { } gearBinding)
            {
                string gearId=gear.id,rigidBone=gearBinding.rigid_bone_id;
                session.mode="Face";session.elements=new[]{0};
                string splitRigid=session.separate_faces();var rigidPiece=session.primary();
                Check(splitRigid.Length==0&&rigidPiece!=null&&rigidPiece.id!=gearId&&
                    rigidPiece.binding is { } separatedBinding&&separatedBinding.rigid_bone_id==rigidBone&&
                    session.document.component(gearId)?.binding?.rigid_bone_id==rigidBone&&
                    separatedBinding.validate(Rig()).Length==0&&session.document.component(gearId)!.binding!.validate(Rig()).Length==0,
                    "Separating a rigid attachment preserves the same bone on both pieces: "+splitRigid);
                if(splitRigid.Length==0&&rigidPiece!=null)
                {
                    string pieceId=rigidPiece.id;session.undo();
                    bool separationUndo=session.document.component(pieceId)==null&&session.document.component(gearId)?.binding?.rigid_bone_id==rigidBone;
                    session.redo();
                    Check(separationUndo&&session.document.component(pieceId)?.binding?.rigid_bone_id==rigidBone,
                        "Rigid face separation undoes and redoes both attachment pieces");
                    session.undo();
                }
            }
            session.mode="Object";
            var immutable = Points(source);
            using var normal = KiwiModelMesh.from_mesh(source);
            Check(normal.validate().Length == 0 && Points(source).SequenceEqual(immutable), "Binding leaves source geometry intact");
            using var job = new RigWeightJob();
            job.tasks.Add(new Settings { ["id"] = meshId, ["source"] = source, ["bones"] = Bones(Rig()).Duplicate(true), ["transform"] = Transform3D.Identity });
            using var worker = new GodotThread();
            if (worker.Start(Callable.From(job.run)) != Error.Ok) throw new InvalidOperationException("Could not start rig weighting worker.");
            while (worker.IsAlive()) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(worker.WaitToFinish().AsGodotDictionary()[meshId].AsGodotObject() is KiwiRigBinding, "Native weighting finishes on the worker and returns valid bindings");
            job.cancel();
            Check(job.run().Count == 0, "Cancelled auto weighting leaves no partial bindings");
            using(var failedBatch=new RigWeightJob())
            {
                failedBatch.tasks.Add(new Settings { ["id"]="first",["source"]=source,["bones"]=Bones(Rig()).Duplicate(true),["transform"]=Transform3D.Identity });
                failedBatch.tasks.Add(new Settings { ["id"]="invalid",["source"]=source,["bones"]=new GArray(),["transform"]=Transform3D.Identity });
                using var failedResult=failedBatch.run();
                Check(failedResult.Count==0&&failedBatch.Failure.Length>0,
                    "A later failed weighting task discards the complete batch");
            }
            using(var staleFirst=new KiwiRigBinding())using(var staleSecond=new KiwiRigBinding())using(var staleResults=new Settings())
            {
                staleResults["first"]=staleFirst;staleResults["second"]=staleSecond;
                RigBindingWorker.DiscardComputed(Variant.From(staleResults));
                Check(!GodotObject.IsInstanceValid(staleFirst)&&!GodotObject.IsInstanceValid(staleSecond)&&staleResults.Count==0,
                    "Discarded worker results release their calculated bindings");
            }
            IsolatedIslands();
            ImportedWeights();
            ImportedShapedWeights();
        ImportedBridgeWeights();
        ImportedWeldAveragesWeights();
            MirroredPose();
            GeodesicSurfaceWeights();
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            DirAccess.RemoveAbsolute(presetPath);
        }
        GD.Print($"RIG_AUTHORING_CORE checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private void WeightOriginMapping()
    {
        var points=new[]{Vector3.Zero,Vector3.Right,Vector3.Zero};
        var matching=new[]{Vector3.Up,Vector3.Down,Vector3.Up};
        var result=ModelSessionEdits.PositionOrigins(points,matching);
        Check(result!=null&&result.Count==2&&result[Vector3.Zero]==Vector3.Up,
            "Coincident edited vertices with the same origin retain their weight correspondence");
        Check(ModelSessionEdits.PositionOrigins(points,new[]{Vector3.Up,Vector3.Down,Vector3.Left})==null,
            "Coincident edited vertices with different origins reject ambiguous weight transfer");
        Check(ModelSessionEdits.PositionOrigins(points,new[]{Vector3.Up})==null,
            "Incomplete weight correspondence is rejected");
        using var source=new KiwiModelMesh { vertices=new[]{Vector3.Zero,Vector3.Right,Vector3.Up} };
        source.faces.Add(new[]{0,1,2});
        using var edited=source.copy_mesh();
        var collision=new Dictionary<Vector3,Vector3> { [Vector3.Zero]=Vector3.Up };
        Check(!ModelSessionEdits.OriginsDistinctFromRetainedVertices(source,edited,collision),
            "A generated point cannot steal the weights of a retained coincident vertex");
        edited.faces.Clear();edited.faces.Add(new[]{1,2,1});
        Check(ModelSessionEdits.OriginsDistinctFromRetainedVertices(source,edited,collision),
            "Unused source vertices do not create false correspondence conflicts");
    }

    private void ExtrudedShapeOriginMapping()
    {
        foreach(float scale in new[]{1e-25f,1f,1e25f})
        {
            var points=new[]{Vector3.Zero,Vector3.Right*scale,Vector3.Up*scale};
            using var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Normal]=new[]{Vector3.Right,Vector3.Right,Vector3.Right};
            var normals=ModelExtrudedShapeOrigins.ShapeNormals(points,arrays);
            Check(normals?.Length==3&&normals[0].Dot(Vector3.Forward)>.99f,
                "Extruded shape normals remain stable at scale "+scale);
            var reversed=ModelExtrudedShapeOrigins.ShapeNormals(new[]{points[0],points[2],points[1]},arrays);
            Check(reversed?.Length==3&&reversed[0].Dot(Vector3.Back)>.99f,"Reversing triangle winding reverses the shape normals at scale "+scale);
        }
        foreach(var mode in new[]{Mesh.BlendShapeMode.Relative,Mesh.BlendShapeMode.Normalized})
        {
            using var mesh=new ArrayMesh { BlendShapeMode=mode };mesh.AddBlendShape("Expression");
            using var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);
            var vertices=new[]{Vector3.Zero,Vector3.Right,Vector3.Up,Vector3.Zero};
            arrays[(int)Mesh.ArrayType.Vertex]=vertices;
            arrays[(int)Mesh.ArrayType.Index]=new[]{0,1,2,3,1,2};
            using var shape=new GArray();shape.Resize((int)Mesh.ArrayType.Max);
            var delta=new[]{Vector3.Up,Vector3.Up,Vector3.Up,Vector3.Down};
            shape[(int)Mesh.ArrayType.Vertex]=mode==Mesh.BlendShapeMode.Relative?delta:
                delta.Select((value,index)=>value+vertices[index]).ToArray();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<GArray>{shape});
            var origins=new Dictionary<Vector3,Vector3> { [Vector3.Forward]=Vector3.Zero };
            Check(!ModelExtrudedShapeOrigins.TryMap(mesh,0,new[]{Vector3.Forward},origins,out _),
                "Extrusion rejects coincident source corners with conflicting blend-shape motion ("+mode+")");
            arrays[(int)Mesh.ArrayType.Index]=new[]{0,1,2};
            using var unambiguous=new ArrayMesh { BlendShapeMode=mode };unambiguous.AddBlendShape("Expression");
            unambiguous.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<GArray>{shape});
            Check(ModelExtrudedShapeOrigins.TryMap(unambiguous,0,new[]{Vector3.Forward},origins,out var map)&&map[0]==0,
                "Unused conflicting source corners do not block shape correspondence ("+mode+")");
            if(mode==Mesh.BlendShapeMode.Normalized)
            {
                using var generated=new ArrayMesh();using var generatedArrays=new GArray();generatedArrays.Resize((int)Mesh.ArrayType.Max);
                generatedArrays[(int)Mesh.ArrayType.Vertex]=new[]{Vector3.Forward,Vector3.Right,Vector3.Up};
                generatedArrays[(int)Mesh.ArrayType.Normal]=new[]{Vector3.Back,Vector3.Back,Vector3.Back};
                generated.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,generatedArrays);
                using var rebuilt=ModelExtrudedShapeOrigins.RebuildPositionShapes(unambiguous,generated,origins,new[]{0});
                Check(rebuilt!=null&&rebuilt.GetBlendShapeCount()==1,
                    "Extruded normalized shape positions and shading rebuild together");
                if(rebuilt!=null)
                {
                    using var donor=new KiwiRigBinding {source_mesh=unambiguous,bone_ids=new[]{"root"},
                        indices=new(){new int[16]},weights=new(){new[]{1f,0,0,0,1,0,0,0,1,0,0,0,1,0,0,0}}};
                    var transfer=RigWeightTransfer.Create(donor,static()=>false);
                    using var binding=transfer?.Transfer(rebuilt,Transform3D.Identity,static()=>false,preserveCorners:true,
                        sourcePositions:origins,sourceSurfaces:new[]{0});
                    using var finalSkin=binding?.render_mesh();
                    Check(binding!=null&&binding.weights[0][0]==1f&&finalSkin?.GetBlendShapeCount()==1,
                        "Extruded shape reconstruction retains skin weights and shape targets");
                }
            }
        }
        using var shaded=new ArrayMesh();shaded.AddBlendShape("Shading");
        using var baseArrays=new GArray();baseArrays.Resize((int)Mesh.ArrayType.Max);
        baseArrays[(int)Mesh.ArrayType.Vertex]=new[]{Vector3.Zero,Vector3.Right,Vector3.Up,Vector3.Zero};
        baseArrays[(int)Mesh.ArrayType.Normal]=new[]{Vector3.Back,Vector3.Back,Vector3.Back,Vector3.Back};
        baseArrays[(int)Mesh.ArrayType.Index]=new[]{0,1,2,3,1,2};
        using var shaped=new GArray();shaped.Resize((int)Mesh.ArrayType.Max);
        shaped[(int)Mesh.ArrayType.Vertex]=new[]{Vector3.Zero,Vector3.Right,Vector3.Up,Vector3.Zero};
        shaped[(int)Mesh.ArrayType.Normal]=new[]{Vector3.Back,Vector3.Back,Vector3.Back,Vector3.Up};
        shaded.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,baseArrays,new Godot.Collections.Array<GArray>{shaped});
        Check(!ModelExtrudedShapeOrigins.TryMap(shaded,0,new[]{Vector3.Zero},new Dictionary<Vector3,Vector3>(),out _),
            "Coincident corners with different shape normals are not assigned an arbitrary source");
        using(var authored=new ArrayMesh {BlendShapeMode=Mesh.BlendShapeMode.Normalized})
        using(var target=new ArrayMesh())
        {
            authored.AddBlendShape("Shading");
            using var originalArrays=new GArray();originalArrays.Resize((int)Mesh.ArrayType.Max);
            originalArrays[(int)Mesh.ArrayType.Vertex]=new[]{Vector3.Zero,Vector3.Right,Vector3.Up};
            originalArrays[(int)Mesh.ArrayType.Normal]=new[]{Vector3.Back,Vector3.Back,Vector3.Back};
            using var shapeArrays=new GArray();shapeArrays.Resize((int)Mesh.ArrayType.Max);
            shapeArrays[(int)Mesh.ArrayType.Vertex]=new[]{Vector3.Zero,Vector3.Right,Vector3.Up};
            shapeArrays[(int)Mesh.ArrayType.Normal]=new[]{new Vector3(0,.6f,.8f),new Vector3(0,.6f,.8f),new Vector3(0,.6f,.8f)};
            authored.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,originalArrays,new Godot.Collections.Array<GArray>{shapeArrays});
            originalArrays[(int)Mesh.ArrayType.Normal]=new[]{Vector3.Up,Vector3.Up,Vector3.Up};
            target.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,originalArrays);
            using var rebuilt=ModelExtrudedShapeOrigins.RebuildPositionShapes(authored,target,new Dictionary<Vector3,Vector3>(),new[]{0});
            var mapped=rebuilt?.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Normal].AsVector3Array();
            Check(mapped?.Length==3&&Math.Abs(mapped[0].Dot(Vector3.Up)-.8f)<.01f,
                "Authored shape-normal angle follows the new surface frame");
        }
        using(var relative=new ArrayMesh {BlendShapeMode=Mesh.BlendShapeMode.Relative})
        using(var relativeTarget=new ArrayMesh())
        {
            relative.AddBlendShape("Relative shading");
            using var originalArrays=new GArray();originalArrays.Resize((int)Mesh.ArrayType.Max);
            originalArrays[(int)Mesh.ArrayType.Vertex]=new[]{Vector3.Zero,Vector3.Right,Vector3.Up};
            originalArrays[(int)Mesh.ArrayType.Normal]=new[]{Vector3.Back,Vector3.Back,Vector3.Back};
            using var shapeArrays=new GArray();shapeArrays.Resize((int)Mesh.ArrayType.Max);
            shapeArrays[(int)Mesh.ArrayType.Vertex]=new[]{Vector3.Zero,Vector3.Zero,Vector3.Zero};
            shapeArrays[(int)Mesh.ArrayType.Normal]=new[]{Vector3.Right,Vector3.Right,Vector3.Right};
            relative.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,originalArrays,new Godot.Collections.Array<GArray>{shapeArrays});
            originalArrays[(int)Mesh.ArrayType.Normal]=new[]{Vector3.Up,Vector3.Up,Vector3.Up};
            relativeTarget.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,originalArrays);
            using var rebuilt=ModelExtrudedShapeOrigins.RebuildPositionShapes(relative,relativeTarget,new Dictionary<Vector3,Vector3>(),new[]{0});
            var mapped=rebuilt?.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Normal].AsVector3Array();
            Check(mapped?.Length==3&&Math.Abs(mapped[0].Dot(Vector3.Up))<.01f,
                "Relative shape-normal directions follow the new surface frame");
            if(rebuilt!=null&&mapped!=null)
            {
                using var donor=new KiwiRigBinding {source_mesh=relative,bone_ids=new[]{"root"},
                    indices=new(){new int[12]},weights=new(){new[]{1f,0,0,0,1f,0,0,0,1f,0,0,0}}};
                var transfer=RigWeightTransfer.Create(donor,static()=>false);
                using var binding=transfer?.Transfer(rebuilt,Transform3D.Identity,static()=>false,preserveCorners:true,
                    sourcePositions:new Dictionary<Vector3,Vector3>(),sourceSurfaces:new[]{0});
                using var skin=binding?.render_mesh();
                var skinNormal=skin!=null&&skin.GetBlendShapeCount()>0&&skin.GetSurfaceCount()>0
                    ?skin.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Normal].AsVector3Array():null;
                Check(skinNormal?.Length==3&&skinNormal[0].DistanceTo(mapped[0])<.01f,
                    "Skin reconstruction preserves the remapped relative shape direction");
            }
        }
        using var uvSeam=new ArrayMesh();using var uvArrays=new GArray();uvArrays.Resize((int)Mesh.ArrayType.Max);
        uvArrays[(int)Mesh.ArrayType.Vertex]=new[]{Vector3.Zero,Vector3.Right,Vector3.Up,Vector3.Zero};
        uvArrays[(int)Mesh.ArrayType.TexUV2]=new[]{Vector2.Zero,Vector2.Right,Vector2.Down,Vector2.One};
        uvArrays[(int)Mesh.ArrayType.Index]=new[]{0,1,2,3,1,2};
        uvSeam.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,uvArrays);
        Check(!ModelExtrudedShapeOrigins.TryMap(uvSeam,0,new[]{Vector3.Zero},new Dictionary<Vector3,Vector3>(),out _),
            "Coincident corners with different secondary UVs are not assigned an arbitrary source");
        foreach(var format in new[]{Mesh.ArrayCustomFormat.Rgba8Unorm,Mesh.ArrayCustomFormat.RgFloat})
        {
            using var original=new ArrayMesh();using var target=new ArrayMesh();using var data=new GArray();data.Resize((int)Mesh.ArrayType.Max);
            data[(int)Mesh.ArrayType.Vertex]=new[]{Vector3.Zero,Vector3.Right,Vector3.Up};
            data[(int)Mesh.ArrayType.Custom0]=format==Mesh.ArrayCustomFormat.Rgba8Unorm
                ?Variant.From(new byte[]{1,2,3,4,5,6,7,8,9,10,11,12})
                :Variant.From(new float[]{.1f,.2f,.3f,.4f,.5f,.6f});
            var flags=(Mesh.ArrayFormat)((ulong)format<<(int)Mesh.ArrayFormat.FormatCustom0Shift);
            original.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,data,flags:flags);
            data[(int)Mesh.ArrayType.Custom0]=default(Variant);target.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,data);
            using var rebuilt=ModelExtrudedShapeOrigins.RebuildPositionShapes(original,target,new Dictionary<Vector3,Vector3>(),new[]{0});
            bool same=false;
            if(rebuilt!=null)
            {
                var before=original.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Custom0];var after=rebuilt.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Custom0];
                same=format==Mesh.ArrayCustomFormat.Rgba8Unorm?before.AsByteArray().SequenceEqual(after.AsByteArray()):before.AsFloat32Array().SequenceEqual(after.AsFloat32Array());
                using var binding=new KiwiRigBinding {source_mesh=rebuilt,bone_ids=new[]{"root"},indices=new(){new int[12]},
                    weights=new(){new[]{1f,0,0,0,1f,0,0,0,1f,0,0,0}}};
                using var skin=binding.render_mesh();
                if(skin.GetSurfaceCount()==0)same=false;
                else
                {
                    var finalData=skin.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Custom0];
                    same&=format==Mesh.ArrayCustomFormat.Rgba8Unorm?before.AsByteArray().SequenceEqual(finalData.AsByteArray()):before.AsFloat32Array().SequenceEqual(finalData.AsFloat32Array());
                }
            }
            Check(same,"Extrusion and skin reconstruction preserve custom vertex data ("+format+")");
        }
    }

    private void ExtrusionSeamWeights()
    {
        using var mesh=new KiwiModelMesh {vertices=new[]{Vector3.Zero,Vector3.Right,Vector3.Up,Vector3.Left},materials=new[]{0,0}};
        mesh.faces.Add(new[]{0,1,2});mesh.faces.Add(new[]{0,2,3});
        mesh.uv.Add(new[]{Vector2.Zero,Vector2.Right,Vector2.Down});mesh.uv.Add(new[]{Vector2.One,Vector2.Down,Vector2.Left});
        var materials=new Godot.Collections.Array<Material>{new StandardMaterial3D()};
        using var target=mesh.render_mesh(materials);
        var origins=ModelExtrudedShapeOrigins.SourceCornerUvs(mesh,mesh,target,new[]{0,1},new[]{0},new Dictionary<Vector3,Vector3>());
        Check(origins!=null&&origins[0].Length==6&&origins[0][0]==Vector2.Zero&&origins[0][3]==Vector2.One,
            "Rendered face corners retain their source UVs across a seam");
        Check(ModelExtrudedShapeOrigins.SourceCornerUvs(mesh,mesh,target,new[]{1,0},new[]{0},new Dictionary<Vector3,Vector3>())==null,
            "Mismatched source faces cannot be used to guess seam provenance");
        if(origins==null)return;
        using var donor=new ArrayMesh();using var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex]=new[]{Vector3.Zero,Vector3.Right,Vector3.Up,Vector3.Zero,Vector3.Up,Vector3.Left};
        arrays[(int)Mesh.ArrayType.TexUV]=new[]{Vector2.Zero,Vector2.Right,Vector2.Down,Vector2.One,Vector2.Down,Vector2.Left};
        donor.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
        var indices=new int[24];indices[12]=1;var weights=new float[24];for(int i=0;i<6;i++)weights[i*4]=1;
        using var source=new KiwiRigBinding {source_mesh=donor,bone_ids=new[]{"a","b"},indices=new(){indices},weights=new(){weights}};
        var transfer=RigWeightTransfer.Create(source,static()=>false);
        using var result=transfer?.Transfer(target,Transform3D.Identity,static()=>false,preserveCorners:true,
            sourcePositions:new Dictionary<Vector3,Vector3>(),sourceSurfaces:new[]{0},sourceCornerUvs:origins);
        Check(result!=null&&result.indices[0][0]==0&&result.indices[0][12]==1,
            "Source face UVs preserve different skin weights at coincident seam corners");
        foreach(var material in materials)material.Dispose();
    }

    private void PaintBlockEquivalence()
    {
        const int count = 768;
        var points = new Vector3[count];
        var blocks = new Godot.Collections.Array<Aabb>();
        for (int block = 0; block < 3; block++)
        {
            var bounds = new Aabb(new Vector3(block * 10, 0, 0), Vector3.Zero);
            for (int i = 0; i < 256; i++)
            {
                var point = new Vector3(block * 10 + i / 255f, i % 13 / 20f, 0);
                points[block * 256 + i] = point;
                bounds = bounds.Expand(point);
            }
            blocks.Add(bounds);
        }
        KiwiModelComponent Make(string id)
        {
            var weights = new float[count * 4];
            for (int i = 0; i < count; i++) weights[i * 4] = 1;
            return new KiwiModelComponent { id = id, binding = new KiwiRigBinding
                { bone_ids = new[] { "a", "b" }, indices = new() { new int[count * 4] }, weights = new() { weights } } };
        }
        using var baseline = Make("baseline");
        using var optimized = Make("optimized");
        using var weighting = new RigWeighting();
        var transform = new Transform3D(new Basis(Vector3.Up, .4f).Scaled(new Vector3(1.2f, .8f, 1.5f)), new Vector3(2, 3, 1));
        var hit = transform * new Vector3(10.5f, .25f, 0);
        var origin = hit + Vector3.Back * 5;
        using var data = new Settings { ["points"] = new GArray { points } };
        using var culled = data.Duplicate();
        culled["surface_blocks"] = new GArray { blocks };
        bool full = weighting.paint_region(baseline, data, 1, transform, hit, origin, 5, 1, 1, .75,
            "Replace", false, true, false, new Settings(), new Settings(), new Settings(), new Settings());
        bool sparse = weighting.paint_region(optimized, culled, 1, transform, hit, origin, 5, 1, 1, .75,
            "Replace", false, true, false, new Settings(), new Settings(), new Settings(), new Settings());
        Check(full && sparse && baseline.binding!.weights[0].SequenceEqual(optimized.binding!.weights[0]) &&
              baseline.binding.indices[0].SequenceEqual(optimized.binding.indices[0]),
            "Vertex-block culling matches a full weight-paint scan on a transformed mesh");
    }

    private void SmoothAcrossMaterialSeams()
    {
        Vector3[] left={Vector3.Zero,Vector3.Up,Vector3.Left};
        Vector3[] right={Vector3.Zero,Vector3.Right,Vector3.Up};
        KiwiModelComponent Make(bool reverse)
        {
            var mesh=new ArrayMesh();
            foreach(var points in reverse?new[]{right,left}:new[]{left,right})
            {
                using var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);
                arrays[(int)Mesh.ArrayType.Vertex]=points;
                mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
            }
            var binding=new KiwiRigBinding {source_mesh=mesh,bone_ids=new[]{"a","b"}};
            foreach(bool high in reverse?new[]{true,false}:new[]{false,true})
            {
                binding.indices.Add(new[]{0,1,0,0,0,1,0,0,0,1,0,0});
                float a=high?.8f:.2f,b=1-a;
                binding.weights.Add(new[]{a,b,0f,0f,a,b,0f,0f,a,b,0f,0f});
            }
            return new KiwiModelComponent {id=reverse?"reverse":"forward",binding=binding};
        }
        using var forward=Make(false);using var reverse=Make(true);using var painter=new RigWeighting();
        bool Paint(KiwiModelComponent item,bool reversed)
        {
            using var data=new Settings { ["points"]=reversed?new GArray{right,left}:new GArray{left,right} };
            using var selected=new Settings();using var before=new Settings();using var after=new Settings();using var touched=new Settings();
            return painter.paint_region(item,data,0,Transform3D.Identity,Vector3.Zero,Vector3.Back*3,3,3,1,0,
                "Smooth",false,true,false,selected,before,after,touched);
        }
        bool changed=Paint(forward,false)&&Paint(reverse,true);
        Check(changed&&forward.binding!.weights[0].SequenceEqual(reverse.binding!.weights[1])&&
            forward.binding.weights[1].SequenceEqual(reverse.binding.weights[0]),
            "Weight smoothing uses the same pre-dab weights regardless of material surface order");
        Check(Paint(forward,false)&&forward.binding!._topology.GetValueOrDefault("valid",false).AsBool(),
            "A later smoothing dab can reuse the cached topology after temporary paint data is released");
    }

    private void SmallWeightBrush()
    {
        using var binding=new KiwiRigBinding
        {
            bone_ids=new[]{"a","b"},
            indices=new(){new int[12]},
            weights=new(){new[]{1f,0,0,0,1f,0,0,0,1f,0,0,0}}
        };
        using var item=new KiwiModelComponent{id="small-brush",binding=binding};
        var points=new[]{Vector3.Zero,Vector3.Right*2e-25f,Vector3.Up*2e-25f};
        using var data=new Settings{["points"]=new GArray{points}};
        using var before=new Settings();using var after=new Settings();using var touched=new Settings();using var region=new Settings();
        using var weighting=new RigWeighting();
        bool noChange=weighting.paint_region(item,data,1,Transform3D.Identity,Vector3.Zero,Vector3.Back*1e-25f,1e-25,1e-25,0,1,"Add",false,true,false,region,before,after,touched);
        Check(!noChange&&before.Count==0&&binding.revision==0, "Zero-strength painting reports no weight change");
        bool changed=weighting.paint_region(item,data,1,Transform3D.Identity,Vector3.Zero,Vector3.Back*1e-25f,1e-25,1e-25,1,1,"Add",false,true,false,region,before,after,touched);
        Check(changed&&before.Count==1&&after.Count==1&&binding.vertex(0,0).GetValueOrDefault(1,0.0).AsDouble()>0&&
            binding.vertex(0,1).GetValueOrDefault(1,0.0).AsDouble()==0,
            "A very small weight brush affects only vertices within its radius");
        before.Clear();after.Clear();touched.Clear();
        region["small-brush:0:1"]=true;
        double existing=binding.vertex(0,0).GetValueOrDefault(1,0.0).AsDouble();
        bool selectedChanged=weighting.paint_region(item,data,1,Transform3D.Identity,Vector3.Zero,Vector3.Back*1e-25f,1e-25,3e-25,1,1,"Add",false,true,true,region,before,after,touched);
        Check(selectedChanged&&after.Count==1&&after.ContainsKey("small-brush:0:1")&&
            binding.vertex(0,0).GetValueOrDefault(1,0.0).AsDouble()==existing&&
            binding.vertex(0,1).GetValueOrDefault(1,0.0).AsDouble()>0&&
            binding.vertex(0,2).GetValueOrDefault(1,0.0).AsDouble()==0,
            "Selected-only weight painting changes only selected vertices under the brush");
    }

    private void HierarchyEditPreservesPose()
    {
        using var rig=new KiwiModelComponent { is_skeleton=true };
        using var document=new KiwiModelDocument();
        using var math=new RigMath();
        using var edit=new RigArmatureEdits();
        math.add_bone(rig,Vector3.Zero,Vector3.Up,-1,"root");
        math.add_bone(rig,Vector3.Up,Vector3.Up*2,0,"middle");
        math.add_bone(rig,Vector3.Up*2,Vector3.Up*3,1,"tip");
        rig.bones[0]["rotation"]=new Vector3(0,0,20);
        rig.bones[1]["rotation"]=new Vector3(0,0,35);
        rig.bones[2]["rotation"]=new Vector3(0,0,15);
        var beforeRest=math.globals(Bones(rig),false)[2];
        var beforePose=math.globals(Bones(rig),true)[2];
        edit.delete_bone(document,rig,1);
        Check(beforeRest.IsEqualApprox(math.globals(Bones(rig),false)[1])&&
            beforePose.IsEqualApprox(math.globals(Bones(rig),true)[1]),
            "Deleting a bone preserves its child's rest and posed transforms");

        using var splitRig=new KiwiModelComponent { is_skeleton=true };
        math.add_bone(splitRig,Vector3.Zero,Vector3.Up*2,-1,"root");
        math.add_bone(splitRig,Vector3.Up*2,Vector3.Up*3,0,"child");
        splitRig.bones[0]["rotation"]=new Vector3(0,0,25);
        splitRig.bones[1]["rotation"]=new Vector3(0,0,35);
        var splitRest=math.globals(Bones(splitRig),false)[1];
        var splitPose=math.globals(Bones(splitRig),true)[1];
        int inserted=edit.insert_joint(splitRig,0);
        Check(inserted==2&&splitRig.bones[1]["parent"].AsInt32()==inserted&&
            splitRest.IsEqualApprox(math.globals(Bones(splitRig),false)[1])&&
            splitPose.IsEqualApprox(math.globals(Bones(splitRig),true)[1]),
            "Inserting a joint preserves the child's rest and posed transforms");

        using var translationRig=new KiwiModelComponent { is_skeleton=true };
        math.add_bone(translationRig,Vector3.Zero,Vector3.Up*2,-1,"root");
        math.add_bone(translationRig,Vector3.Up*2,Vector3.Up*3,0,"child");
        translationRig.bones[0]["rotation"]=new Vector3(0,0,30);
        var translating=translationRig.bones[1];translating["driver_enabled"]=true;translating["driver_source"]=0;
        translating["driver_input_axis"]=2;translating["driver_output_axis"]=1;translating["driver_output_mode"]="Translation";
        translating["driver_input_min"]=0;translating["driver_input_max"]=90;
        translating["driver_output_min"]=0;translating["driver_output_max"]=3;
        var drivenBefore=math.globals(Bones(translationRig),true)[1];
        translationRig.bones[0]["rotation"]=new Vector3(0,0,60);
        var otherBefore=math.globals(Bones(translationRig),true)[1];
        translationRig.bones[0]["rotation"]=new Vector3(0,0,30);
        int drivenInserted=edit.insert_joint(translationRig,0);
        var drivenAfter=math.globals(Bones(translationRig),true)[1];
        translationRig.bones[0]["rotation"]=new Vector3(0,0,60);
        var otherAfter=math.globals(Bones(translationRig),true)[1];
        Check(drivenInserted==2&&drivenBefore.IsEqualApprox(drivenAfter)&&otherBefore.IsEqualApprox(otherAfter)&&
            Mathf.IsEqualApprox(translationRig.bones[1]["driver_output_min"].AsSingle(),-1),
            "Inserting a joint preserves a translation driver's output across poses");

        using var scaledRig=new KiwiModelComponent { is_skeleton=true };
        math.add_bone(scaledRig,Vector3.Zero,Vector3.Up,-1,"root");
        math.add_bone(scaledRig,Vector3.Up,Vector3.Up*2,0,"middle");
        math.add_bone(scaledRig,Vector3.Up*2,Vector3.Up*3,1,"tip");
        scaledRig.bones[1]["scale"]=new Vector3(2,1,1);
        scaledRig.bones[2]["rotation"]=new Vector3(0,0,45);
        var originalPose=math.globals(Bones(scaledRig),true)[2];
        Check(!edit.CanDeleteBone(scaledRig,1),"A sheared reparented pose is identified before deleting a bone");
        edit.delete_bone(document,scaledRig,1);
        Check(scaledRig.bones.Count==3&&originalPose.IsEqualApprox(math.globals(Bones(scaledRig),true)[2]),
            "Unsafe bone deletion preserves the original hierarchy and pose");

        using var drivenRig=new KiwiModelComponent { is_skeleton=true };
        for(int i=0;i<3;i++)math.add_bone(drivenRig,new Vector3(i,0,0),new Vector3(i,1,0),-1,"bone"+i);
        drivenRig.bones[1]["rotation"]=new Vector3(0,0,50);
        var driven=drivenRig.bones[2];driven["driver_enabled"]=true;driven["driver_source"]=1;
        driven["driver_input_axis"]=2;driven["driver_output_axis"]=2;
        driven["driver_input_min"]=0;driven["driver_input_max"]=90;
        driven["driver_output_min"]=0;driven["driver_output_max"]=90;
        var drivenPose=math.globals(Bones(drivenRig),true)[2];
        Check(edit.CanDeleteBone(drivenRig,1),"A removable driver source can preserve the driven pose");
        edit.delete_bone(document,drivenRig,1);
        Check(drivenRig.bones.Count==2&&!drivenRig.bones[1]["driver_enabled"].AsBool()&&
            drivenPose.IsEqualApprox(math.globals(Bones(drivenRig),true)[1]),
            "Deleting a driver source bakes its current output into the driven bone pose");
        using var dependentRig=new KiwiModelComponent { is_skeleton=true };
        math.add_bone(dependentRig,Vector3.Zero,Vector3.Up,-1,"root");
        math.add_bone(dependentRig,Vector3.Up,Vector3.Up*2,0,"middle");
        math.add_bone(dependentRig,Vector3.Up*2,Vector3.Up*3,1,"tip");
        dependentRig.bones[0]["rotation"]=new Vector3(0,0,30);
        dependentRig.bones[1]["rotation"]=new Vector3(0,0,40);
        var dependent=dependentRig.bones[2];dependent["driver_enabled"]=true;dependent["driver_source"]=0;
        dependent["driver_input_axis"]=2;dependent["driver_output_axis"]=2;
        dependent["driver_input_min"]=0;dependent["driver_input_max"]=90;
        dependent["driver_output_min"]=0;dependent["driver_output_max"]=90;
        var dependentPose=math.globals(Bones(dependentRig),true)[2];
        Check(!edit.CanDeleteBone(dependentRig,1),"Deletion detects when a surviving driver would alter the child pose");
        edit.delete_bone(document,dependentRig,1);
        Check(dependentRig.bones.Count==3&&dependentPose.IsEqualApprox(math.globals(Bones(dependentRig),true)[2]),
            "A driven child remains unchanged when its parent cannot be deleted safely");

        using var translatedRig=new KiwiModelComponent { is_skeleton=true };
        math.add_bone(translatedRig,Vector3.Zero,Vector3.Up,-1,"root");
        math.add_bone(translatedRig,Vector3.Up,Vector3.Up*2,0,"middle");
        math.add_bone(translatedRig,Vector3.Up*2,Vector3.Up*3,1,"tip");
        var translated=translatedRig.bones[2];translated["driver_enabled"]=true;translated["driver_source"]=0;
        translated["driver_input_axis"]=2;translated["driver_output_axis"]=1;translated["driver_output_mode"]="Translation";
        translated["driver_input_min"]=0;translated["driver_input_max"]=90;
        translated["driver_output_min"]=0;translated["driver_output_max"]=3;
        translatedRig.bones[0]["rotation"]=new Vector3(0,0,30);
        var atThirty=math.globals(Bones(translatedRig),true)[2];
        translatedRig.bones[0]["rotation"]=new Vector3(0,0,60);
        var atSixty=math.globals(Bones(translatedRig),true)[2];
        translatedRig.bones[0]["rotation"]=new Vector3(0,0,30);
        bool canRemove=edit.CanDeleteBone(translatedRig,1);
        if(canRemove)edit.delete_bone(document,translatedRig,1);
        bool firstPreserved=canRemove&&translatedRig.bones.Count==2&&atThirty.IsEqualApprox(math.globals(Bones(translatedRig),true)[1]);
        translatedRig.bones[0]["rotation"]=new Vector3(0,0,60);
        Check(firstPreserved&&atSixty.IsEqualApprox(math.globals(Bones(translatedRig),true)[1])&&
            Mathf.IsEqualApprox(translatedRig.bones[1]["driver_output_min"].AsSingle(),1),
            "Deleting a translated parent rebases the child's translation driver across poses");
    }

    private void DriverSourcesAfterDeletion()
    {
        var moved=new Settings { ["driver_enabled"]=true,["driver_source"]=2 };
        RigArmatureEdits.RemapDriverAfterRemoval(moved,3,1,4);
        Check(moved["driver_enabled"].AsBool()&&moved["driver_source"].AsInt32()==1,
            "Deleting a preceding bone preserves an explicit driver source");
        var removed=new Settings { ["driver_enabled"]=true,["driver_source"]=1 };
        RigArmatureEdits.RemapDriverAfterRemoval(removed,3,1,4);
        Check(!removed["driver_enabled"].AsBool()&&removed["driver_source"].AsInt32()==-1,
            "Deleting a driver source disables the driver instead of choosing another bone");
        var automatic=new Settings { ["driver_enabled"]=true,["driver_source"]=-1 };
        RigArmatureEdits.RemapDriverAfterRemoval(automatic,3,1,4);
        Check(automatic["driver_enabled"].AsBool()&&automatic["driver_source"].AsInt32()==0,
            "Deleting a bone preserves the previously resolved automatic driver source");
        var deletedAutomatic=new Settings { ["driver_enabled"]=true,["driver_source"]=-1 };
        RigArmatureEdits.RemapDriverAfterRemoval(deletedAutomatic,2,0,3);
        Check(!deletedAutomatic["driver_enabled"].AsBool(),
            "Deleting the automatic driver source disables the dependent driver");
        using var session=new KiwiModelSession();
        using var editor=KiwiRigEditor.for_session(session);
        string rigId=editor.create("Flexible chain",4)!.id;
        var rig=session.document.component(rigId)!;
        rig.bones[3]["driver_enabled"]=true;rig.bones[3]["driver_source"]=2;
        editor.selected_bone=1;editor.delete_bone();
        var edited=session.document.component(rigId)!;
        Check(edited.bones.Count==3&&edited.bones[2]["driver_source"].AsInt32()==1&&edited.bones[2]["driver_enabled"].AsBool(),
            "Deleting a bone through the editor remaps surviving mechanical drivers");
        session.undo();var restored=session.document.component(rigId)!;
        Check(restored.bones.Count==4&&restored.bones[3]["driver_source"].AsInt32()==2,
            "Undo restores the original driver source");
        session.redo();var redone=session.document.component(rigId)!;
        Check(redone.bones.Count==3&&redone.bones[2]["driver_source"].AsInt32()==1,
            "Redo restores the remapped driver source");
    }

    private void PoseGlobalUsesLimits()
    {
        using var rig=new KiwiModelComponent{is_skeleton=true};
        KiwiRigMath.add_bone(rig,Vector3.Zero,Vector3.Up,-1,"Limited");
        var bone=rig.bones[0];bone["rotation_limits_enabled"]=true;
        bone["rotation_limits_min"]=new Vector3(-10,-10,-10);bone["rotation_limits_max"]=new Vector3(10,10,10);
        bone["rotation"]=new Vector3(0,0,80);
        var posed=KiwiRigMath.globals(Bones(rig),true)[0];
        Check(Math.Abs(posed.Basis.GetRotationQuaternion().GetEuler().Z-Mathf.DegToRad(10))<.001,
            "Rig pose globals use the same rotation limits as the displayed skeleton");
        KiwiRigMath.add_bone(rig,Vector3.Zero,Vector3.Up,-1,"Driven");
        var driven=rig.bones[1];driven["driver_enabled"]=true;driven["driver_source"]=0;
        driven["driver_input_axis"]=2;driven["driver_input_min"]=0;driven["driver_input_max"]=10;
        driven["driver_output_mode"]="Translation";driven["driver_output_axis"]=1;
        driven["driver_output_min"]=0;driven["driver_output_max"]=2;
        using var runtime=new RigSkeletonRuntime();var skeleton=runtime.create_skeleton(Bones(rig));
        var drivenGlobal=KiwiRigMath.globals(Bones(rig),true)[1];
        Check(Math.Abs(skeleton.GetBonePosePosition(1).Y-2)<.001&&Math.Abs(drivenGlobal.Origin.Y-2)<.001,
            "Translation drivers agree between rig pose calculations and the runtime skeleton");
        skeleton.Free();
    }

    private void GroupPoseUsesLimitedParents()
    {
        using var bones = new GArray
        {
            new Settings { ["parent"] = -1, ["position"] = Vector3.Zero, ["rotation"] = Vector3.Zero,
                ["scale"] = Vector3.One, ["rotation_limits_enabled"] = true,
                ["rotation_limits_min"] = Vector3.Zero, ["rotation_limits_max"] = Vector3.Zero },
            new Settings { ["parent"] = 0, ["position"] = Vector3.Right, ["rotation"] = Vector3.Zero,
                ["scale"] = Vector3.One }
        };
        using var before = bones.Duplicate(true);
        using var math = new RigMath();
        var oldWorld = math.globals(before, true);
        var turn = new Transform3D(new Basis(Vector3.Back, Mathf.Pi / 2), Vector3.Zero);
        RigViewportGestures.ApplyGroupPose(Transform3D.Identity, before, bones, oldWorld,
            new Godot.Collections.Array<int> { 0, 1 }, turn);
        var actual = math.globals(bones, true);
        Check(actual[1].Origin.DistanceTo(Vector3.Up) < .001f,
            "A selected child follows the group transform when its parent rotation is limited");
    }

    private void SymmetricJointPreflight()
    {
        using var rig = new KiwiModelComponent { is_skeleton = true };
        KiwiRigMath.add_bone(rig, Vector3.Left, Vector3.Left + Vector3.Up, -1, "Left");
        KiwiRigMath.add_bone(rig, Vector3.Right, Vector3.Right + Vector3.Up, -1, "Right");
        rig.bones[0]["mirror_id"] = rig.bones[1]["id"];
        rig.bones[1]["mirror_id"] = rig.bones[0]["id"];
        var original = KiwiRigMath.globals(Bones(rig));
        using var edits = new RigArmatureEdits();
        edits.move_joint(rig, 0, true, Vector3.Left + Vector3.Up * 2, true, true, 0, double.MaxValue);
        var after = KiwiRigMath.globals(Bones(rig));
        Check(original[0] == after[0] && original[1] == after[1] &&
            Math.Abs(rig.bones[0]["length"].AsDouble() - 1) < .001,
            "A non-finite reflected joint is rejected before either side of the rig changes");
    }

    private void BoneRollPreservesChildren()
    {
        using var rig = new KiwiModelComponent { is_skeleton = true };
        KiwiRigMath.add_bone(rig, Vector3.Zero, Vector3.Up, -1, "Parent");
        KiwiRigMath.add_bone(rig, Vector3.Up, Vector3.Up + Vector3.Right, 0, "Child");
        using var math = new RigMath();
        var before = math.globals(Bones(rig), false);
        var end = math.tail(rig.bones[0], before[0]);
        bool changed = math.SetRoll(rig, 0, Mathf.Pi / 2);
        var after = math.globals(Bones(rig), false);
        Check(changed && before[0].Basis.X.DistanceTo(after[0].Basis.X) > 1 &&
            before[0].Origin.DistanceTo(after[0].Origin) < .0001f &&
            end.DistanceTo(math.tail(rig.bones[0], after[0])) < .0001f &&
            before[1].Origin.DistanceTo(after[1].Origin) < .0001f &&
            before[1].Basis.X.DistanceTo(after[1].Basis.X) < .0001f,
            "Bone roll changes its rest axes without moving its endpoints or child rest transforms");
        rig.bones[0]["rest"] = new Transform3D(Basis.FromScale(new Vector3(2, 3, 4)), Vector3.Zero);
        before = math.globals(Bones(rig), false);
        end = math.tail(rig.bones[0], before[0]);
        changed = math.SetRoll(rig, 0, Mathf.Pi / 2);
        after = math.globals(Bones(rig), false);
        Check(changed && after[0].Basis.Scale.DistanceTo(before[0].Basis.Scale) < .0001f &&
            end.DistanceTo(math.tail(rig.bones[0], after[0])) < .0001f &&
            before[1].Origin.DistanceTo(after[1].Origin) < .0001f,
            "Bone roll preserves imported rest scale, endpoint, and child placement");
        rig.bones[0]["rest"] = new Transform3D(new Basis(new Vector3(2, 0, 0), new Vector3(1, 3, 0), new Vector3(0, 0, 4)), Vector3.Zero);
        before = math.globals(Bones(rig), false);
        end = math.tail(rig.bones[0], before[0]);
        changed = math.SetRoll(rig, 0, Mathf.Pi / 2);
        after = math.globals(Bones(rig), false);
        Check(changed && end.DistanceTo(math.tail(rig.bones[0], after[0])) < .0001f &&
            Math.Abs(before[0].Basis.X.Dot(before[0].Basis.Y) - after[0].Basis.X.Dot(after[0].Basis.Y)) < .0001f &&
            before[1].Origin.DistanceTo(after[1].Origin) < .0001f,
            "Bone roll retains imported shear without shifting the joint or child");
    }

    private void DisplayedSkeletonSkinning()
    {
        using var rig=new KiwiModelComponent{is_skeleton=true};
        KiwiRigMath.add_bone(rig,Vector3.Zero,Vector3.Up,-1,"Root");
        KiwiRigMath.add_bone(rig,Vector3.Zero,Vector3.Up,-1,"Second");
        using var source=new ArrayMesh();using var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex]=new[]{Vector3.Zero,Vector3.Right,Vector3.Up};
        source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
        using var binding=new KiwiRigBinding{source_mesh=source,bone_ids=new[]{rig.bones[0]["id"].AsString(),rig.bones[1]["id"].AsString()},
            indices=new(){new[]{0,1,0,0,0,1,0,0,0,1,0,0}},weights=new(){new[]{.25f,.75f,0,0,.25f,.75f,0,0,.25f,.75f,0,0}}};
        var skeleton=new Skeleton3D();AddChild(skeleton);skeleton.AddBone("Root");skeleton.SetBoneRest(0,rig.bones[0]["rest"].AsTransform3D());
        skeleton.AddBone("Second");skeleton.SetBoneRest(1,rig.bones[1]["rest"].AsTransform3D());
        skeleton.SetBonePosePosition(1,Vector3.Right*4);
        using var geometry=new RigBindingGeometry();var points=geometry.deformed_points(binding,rig,0,skeleton);
        Check(points.Length==3&&points[0].DistanceTo(Vector3.Right*3)<.0001f,
            "CPU skinning blends displayed skeleton poses rather than using the authored pose");
        using var skin=new Skin();skin.AddBind(0,Transform3D.Identity);skin.AddBind(1,Transform3D.Identity);
        bool framesReady=ModelViewportInput.ProjectionSkinFrames(binding,skeleton,skin,
            new[]{Vector3.Zero,Vector3.Right,Vector3.Up},new[]{0},out var frames);
        Check(framesReady&&Math.Abs(frames[0].Origin.X-3)<.0001&&
            (frames[0].AffineInverse()*(frames[0]*Vector3.Right)).DistanceTo(Vector3.Right)<.0001f,
            "Projection maps a weighted vertex through its displayed pose and back");
        using var ambiguous=new ArrayMesh();ambiguous.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
        ambiguous.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
        using var conflicting=new KiwiRigBinding{source_mesh=ambiguous,bone_ids=binding.bone_ids,
            indices=new(){new[]{0,1,0,0,0,1,0,0,0,1,0,0},new[]{0,1,0,0,0,1,0,0,0,1,0,0}},
            weights=new(){new[]{.25f,.75f,0,0,.25f,.75f,0,0,.25f,.75f,0,0},new[]{.75f,.25f,0,0,.75f,.25f,0,0,.75f,.25f,0,0}}};
        Check(!ModelViewportInput.ProjectionSkinFrames(conflicting,skeleton,skin,
            new[]{Vector3.Zero,Vector3.Right,Vector3.Up},new[]{0},out _),
            "Projection rejects coincident vertices with incompatible skin weights");
        using var indexed=new ArrayMesh();using var indexedArrays=new GArray();indexedArrays.Resize((int)Mesh.ArrayType.Max);
        indexedArrays[(int)Mesh.ArrayType.Vertex]=new[]{Vector3.Zero,Vector3.Right,Vector3.Up,Vector3.Zero};
        indexedArrays[(int)Mesh.ArrayType.Index]=new[]{0,1,2};indexed.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,indexedArrays);
        using var withUnused=new KiwiRigBinding{source_mesh=indexed,bone_ids=binding.bone_ids,
            indices=new(){new[]{0,1,0,0,0,1,0,0,0,1,0,0,0,1,0,0}},
            weights=new(){new[]{.25f,.75f,0,0,.25f,.75f,0,0,.25f,.75f,0,0,.75f,.25f,0,0}}};
        Check(ModelViewportInput.ProjectionSkinFrames(withUnused,skeleton,skin,
            new[]{Vector3.Zero,Vector3.Right,Vector3.Up},new[]{0},out _),
            "Unused coincident source vertices do not make a skin projection ambiguous");
        skeleton.SetBonePoseScale(1,new Vector3(-1,1,1));
        binding.weights[0]=new[]{.5f,.5f,0,0,.5f,.5f,0,0,.5f,.5f,0,0};
        Check(!ModelViewportInput.ProjectionSkinFrames(binding,skeleton,skin,
            new[]{Vector3.Zero,Vector3.Right,Vector3.Up},new[]{0},out _),
            "Projection rejects a singular blended skin transform");
        RemoveChild(skeleton);
        Check(geometry.deformed_points(binding,rig,0,skeleton).Length==0,
            "Detached skeleton poses are rejected rather than used for projection");
        using var item=new KiwiModelComponent{binding=binding};
        using var painter=new RigPaintGeometry();
        using var cache=new Settings();using var strokeCache=new Settings();
        using var detached=painter.geometry(item,rig,false,false,cache,strokeCache,skeleton);
        Check(detached.Count==0&&cache.Count==0,
            "Detached skeleton poses are not added to the painting geometry cache");
        skeleton.Free();
    }

    private void DisplayedBlendShapeSkinning()
    {
        foreach(var mode in new[]{Mesh.BlendShapeMode.Relative,Mesh.BlendShapeMode.Normalized})
        {
            using var rig=new KiwiModelComponent{is_skeleton=true};
            KiwiRigMath.add_bone(rig,Vector3.Zero,Vector3.Up,-1,"Root");
            using var source=new ArrayMesh{BlendShapeMode=mode};source.AddBlendShape("Expression");
            Vector3[] original={Vector3.Zero,Vector3.Right,Vector3.Up};
            using var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);arrays[(int)Mesh.ArrayType.Vertex]=original;
            using var shape=new GArray();shape.Resize((int)Mesh.ArrayType.Max);
            shape[(int)Mesh.ArrayType.Vertex]=original.Select(point=>mode==Mesh.BlendShapeMode.Relative?Vector3.Up*.4f:point+Vector3.Up*.4f).ToArray();
            source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<GArray>{shape});
            using var binding=new KiwiRigBinding{source_mesh=source,bone_ids=new[]{rig.bones[0]["id"].AsString()},
                indices=new(){new int[12]},weights=new(){new[]{1f,0,0,0,1f,0,0,0,1f,0,0,0}}};
            using var geometry=new RigBindingGeometry();var points=geometry.deformed_points(binding,rig,0,null,new[]{.5f});
            Check(points.Length==3&&Math.Abs(points[0].Y-.2f)<.001f,
                $"CPU skinning incorporates {mode} blend-shape weights before applying the rig pose");
            using var item=new KiwiModelComponent{id="shape-paint",binding=binding};
            ModelBlendShapeValues.Write(item,"Expression",.5);
            using var painter=new RigPaintGeometry();using var cache=new Settings();using var frozen=new Settings();
            using var painted=painter.geometry(item,rig,false,true,cache,frozen);
            bool correct=painted.TryGetValue("points",out var firstPoints)&&
                Math.Abs(firstPoints.AsGodotArray()[0].AsVector3Array()[0].Y-.2f)<.001f;
            ModelBlendShapeValues.Write(item,"Expression",.75);
            using var changed=painter.geometry(item,rig,false,true,cache,frozen);
            correct &= changed.TryGetValue("points",out var nextPoints)&&
                Math.Abs(nextPoints.AsGodotArray()[0].AsVector3Array()[0].Y-.3f)<.001f;
            using var rest=painter.geometry(item,rig,true,false,cache,frozen);
            correct &= rest.TryGetValue("points",out var restPoints)&&
                Math.Abs(restPoints.AsGodotArray()[0].AsVector3Array()[0].Y-.3f)<.001f;
            Check(correct,$"Weight painting follows {mode} shape values and invalidates stale stroke geometry");
            using var runtime=new RigSkeletonRuntime();
            var skeleton=runtime.create_skeleton(Variant.From(rig.bones).AsGodotArray()); AddChild(skeleton);
            skeleton.SetBonePosePosition(0,new Vector3(2,0,0));
            skeleton.SetBonePoseRotation(0,new Quaternion(Vector3.Forward,.6f));
            skeleton.SetBonePoseScale(0,new Vector3(1.5f,.8f,1));
            using var skin=binding.make_skin(rig);
            var rigWorld=new Transform3D(Basis.Identity,new Vector3(3,1,0));
            var componentWorld=new Transform3D(Basis.Identity,new Vector3(-1,0,0));
            bool built=ModelSkinEditProjection.TryCreate(binding,skeleton,skin,rigWorld,componentWorld,
                original,new[]{.5f},out var projection);
            bool roundtrip=built&&projection!=null&&projection.Display(original,out var displayed)&&
                projection.RestPosition(0,displayed[0],out var restored)&&restored.DistanceTo(original[0])<.0001f;
            Check(roundtrip,$"A posed {mode} skin maps its visible vertices back to editable rest geometry");
            var extended=original.Concat(new[]{original[0]+Vector3.Up}).ToArray();
            bool inherited=projection!=null && projection.Display(original,out var baseDisplay) &&
                projection.DisplayOrigins(extended,new[]{0,1,2,0},out var extendedDisplay) &&
                projection.DisplayDelta(0,Vector3.Up,out var delta) &&
                extendedDisplay[3].DistanceTo(baseDisplay[0]+delta)<.0001f &&
                !projection.DisplayOrigins(extended,new[]{0,1,2,9},out _);
            Check(inherited,$"A {mode} skin extrusion inherits the correct source frame and rejects invalid origins");
            using var normalTopology=new KiwiModelMesh { vertices=original,
                faces=new Godot.Collections.Array<int[]> { new[]{0,1,2} },
                corner_normals=new Godot.Collections.Array<Vector3[]> { new[]{Vector3.Up,Vector3.Up,Vector3.Up} } };
            bool normalMapped=projection!=null && projection.TransformNormals(normalTopology,null,out var normalResult) &&
                normalResult.Count==1 && normalResult[0][0].DistanceTo(
                    (skeleton.GetBoneGlobalPose(0).Basis.Inverse().Transposed()*Vector3.Up).Normalized())<.0001f;
            Check(normalMapped,$"A posed {mode} skin preview transforms custom corner normals");
            Check(!ModelSkinEditProjection.TryCreate(binding,skeleton,skin,rigWorld,componentWorld,
                new Vector3[ModelSkinEditProjection.MaximumVertices+1],new[]{.5f},out _),
                "Posed-skin edit preparation enforces its interactive memory budget");
            skeleton.Free();
        }
    }

    private void FineDragNumber()
    {
        var number=new DragNumber {MinValue=0,MaxValue=1,Step=1e-9,Value=1e-6};
        AddChild(number);int committed=0,cancelled=0;
        number.drag_committed+=_=>committed++;number.drag_cancelled+=()=>cancelled++;
        number._begin_drag(Vector2.Zero);number.dragging=true;number.drag_pixels(4,false,false);number.finish_drag();
        Check(committed==1&&number.Value>1e-6&&number.Value<2e-6,
            "Dragging a fine-scale rig value uses a proportional increment and commits it");
        number._begin_drag(Vector2.Zero);number.dragging=true;number.finish_drag();
        Check(cancelled==1,"A no-change number drag cancels its transaction");
        number.QueueFree();
    }

    private void MirrorChainPreflight()
    {
        Check(RigMath.DuplicatedBoneName("arm_L",false)=="arm_L copy"&&
            RigMath.DuplicatedBoneName("hand.r",true)=="hand.l"&&
            RigMath.DuplicatedBoneName("leg_L",true)=="leg_R",
            "Bone duplication retains sides, while mirroring swaps common side suffixes");
        var duplicates=new Dictionary<int,int> { [0]=4,[1]=5 };
        var mirrors=new Dictionary<int,int> { [2]=3 };
        Check(RigMath.DuplicatedDriverSource(-1,1,4,true,false,duplicates,mirrors)==4&&
            RigMath.DuplicatedDriverSource(2,1,4,true,true,duplicates,mirrors)==3&&
            RigMath.DuplicatedDriverSource(2,1,4,true,false,duplicates,mirrors)==2,
            "Duplicated and mirrored drivers retain the corresponding source bone");
        using var rig = new KiwiModelComponent { id = Guid.NewGuid().ToString("N"), is_skeleton = true };
        KiwiRigMath.add_bone(rig, Vector3.Zero, Vector3.Up, -1, "root");
        KiwiRigMath.add_bone(rig, Vector3.Right, Vector3.Right + Vector3.Up, -1, "arm_L");
        KiwiRigMath.add_bone(rig, Vector3.Left, Vector3.Left + Vector3.Up, -1, "arm_R");
        KiwiRigMath.add_bone(rig, Vector3.Right + Vector3.Up, Vector3.Right + Vector3.Up * 2, 1, "hand_L");
        rig.bones[1]["mirror_id"] = rig.bones[2]["id"];
        rig.bones[2]["mirror_id"] = rig.bones[1]["id"];
        rig.bones[3]["driver_enabled"] = true;rig.bones[3]["driver_source"] = 1;
        rig.bones[2]["rest"] = new Transform3D(Basis.FromScale(new Vector3(0, 1, 1)), Vector3.Zero);
        KiwiRigMath.duplicate_chain(rig, new[] { 0, 3 }, true, 0, 0);
        Check(rig.bones.Count == 4, "A singular mirrored parent rejects the entire chain duplication");
        using (var session = new KiwiModelSession())
        using (var editor = KiwiRigEditor.for_session(session))
        {
            session.document.components.Add(rig);
            editor.rig_id = rig.id;
            editor.selected_bone = 3;
            int history = session._undo.Count;
            editor.duplicate_chain(true);
            Check(rig.bones.Count == 4 && session._undo.Count == history && editor.message.Contains("Could not duplicate", StringComparison.Ordinal),
                "A rejected chain duplication reports the problem without adding undo history");
        }
        rig.bones[2]["rest"] = new Transform3D(Basis.Identity, Vector3.Left);
        KiwiRigMath.duplicate_chain(rig, new[] { 3 }, true, 0, 0);
        Check(rig.bones.Count == 5 && rig.bones[4]["parent"].AsInt32() == 2 && rig.bones[4]["name"].AsString()=="hand_R" &&
            rig.bones[4]["driver_source"].AsInt32()==2,
            "A separately mirrored child attaches to and is driven by its existing mirrored parent");
        KiwiRigMath.duplicate_chain(rig,new[] { 1 },false,0,0);
        Check(rig.bones.Count==6&&rig.bones[5]["name"].AsString()=="arm_L copy",
            "Duplicating a sided bone keeps its side rather than naming it as a mirror");
        KiwiRigMath.duplicate_chain(rig,new[] { 1 },true,0,0);
        Check(rig.bones.Count==7&&rig.bones[2]["mirror_id"].AsString().Length==0&&
            rig.bones[1]["mirror_id"].AsString()==rig.bones[6]["id"].AsString()&&
            rig.bones[6]["mirror_id"].AsString()==rig.bones[1]["id"].AsString(),
            "Replacing a mirror pair clears the former partner's stale link");
        using var autoRig=new KiwiModelComponent { is_skeleton=true };
        KiwiRigMath.add_bone(autoRig,Vector3.Zero,Vector3.Up,-1,"root");
        KiwiRigMath.add_bone(autoRig,Vector3.Up,Vector3.Up*2,0,"joint");
        autoRig.bones[1]["driver_enabled"]=true;autoRig.bones[1]["driver_source"]=-1;
        KiwiRigMath.duplicate_chain(autoRig,new[] { 0,1 },false,0,0);
        Check(autoRig.bones.Count==4&&autoRig.bones[3]["driver_source"].AsInt32()==2,
            "A duplicated chain's automatic driver follows its duplicated source");
    }

    private void SmallRigBoundsFit()
    {
        using var rig = new KiwiModelComponent();
        KiwiRigMath.add_bone(rig, Vector3.Zero, Vector3.Up, -1, "Bone");
        KiwiRigMath.fit_to_bounds(rig, new Aabb(Vector3.Zero, new Vector3(0, .00001f, 0)));
        var world = KiwiRigMath.globals(Bones(rig))[0];
        Vector3 tail = KiwiRigMath.tail(rig.bones[0], world);
        Check(Math.Abs(world.Origin.Y) < 1e-10 && Math.Abs(tail.Y - .00001) < 1e-10 &&
            Math.Abs(rig.bones[0]["length"].AsDouble() - .00001) < 1e-10,
            "Fitting a rig to a small planar target preserves its real scale");
        var before = rig.bones[0]["rest"].AsTransform3D();
        double length = rig.bones[0]["length"].AsDouble();
        KiwiRigMath.fit_to_bounds(rig, new Aabb(Vector3.Zero, new Vector3(1, float.NaN, 1)));
        Check(rig.bones[0]["rest"].AsTransform3D() == before && rig.bones[0]["length"].AsDouble() == length,
            "Invalid fit bounds leave the rig unchanged");
        rig.bones[0]["parent"] = 0;
        KiwiRigMath.fit_to_bounds(rig, new Aabb(Vector3.Zero, Vector3.One));
        Check(rig.bones[0]["rest"].AsTransform3D() == before && rig.bones[0]["length"].AsDouble() == length,
            "Fitting an invalid armature cannot partially change it");
        using var templates = new RigTemplates();
        using var tiny = (KiwiModelComponent)templates.create("Simple humanoid", new Aabb(Vector3.Zero, Vector3.One * 1e-12f), 4);
        var tinyWorld = KiwiRigMath.globals(Bones(tiny));
        Check(tiny.bones.Count > 0 && tinyWorld.All(pose => pose.Origin.X >= -1e-13f && pose.Origin.Y >= -1e-13f &&
            pose.Origin.Z >= -1e-13f && pose.Origin.X <= 1.1e-12f && pose.Origin.Y <= 1.1e-12f && pose.Origin.Z <= 1.1e-12f),
            "Generated rig templates stay within very small target bounds");
        using var bird=(KiwiModelComponent)templates.create("Bird",new Aabb(Vector3.Zero,Vector3.One),4);
        Check(bird.bones.Count(bone=>bone["name"].AsString().StartsWith("leg_upper",StringComparison.Ordinal))==2&&
            bird.bones.Count(bone=>bone["name"].AsString().StartsWith("upper_wing",StringComparison.Ordinal))==2,
            "Bird templates create one pair of legs and one pair of wings");
        using var tinyBranch=(KiwiModelComponent)templates.create("Branch",new Aabb(Vector3.Zero,Vector3.One*1e-8f),6);
        var branchPoses=KiwiRigMath.globals(Bones(tinyBranch));
        Check(branchPoses.All(pose=>pose.Origin.Length()<2e-8f)&&
            Enumerable.Range(0,tinyBranch.bones.Count).All(index=>KiwiRigMath.tail(tinyBranch.bones[index],branchPoses[index]).Length()<2e-8f),
            "Small branch templates scale their side branches with the model");
        using(var fitSession=new KiwiModelSession())
        using(var fitEditor=KiwiRigEditor.for_session(fitSession))
        using(var fitRig=new KiwiModelComponent())
        {
            const float size=1e-25f;
            KiwiRigMath.add_bone(fitRig,Vector3.Zero,Vector3.Up*size,-1,"Bone");
            var samples=Enumerable.Repeat(new Vector3(size*.05f,0,0),120).ToArray();
            fitEditor._native.fit_rig_to_surface(fitRig,samples,new Aabb(Vector3.Zero,Vector3.One*size));
            Check(KiwiRigMath.globals(Bones(fitRig))[0].Origin.X/size>.04f,
                "Surface fitting moves joints proportionally on very small rigs");
        }
    }

    private void TransferWeights()
    {
        static ArrayMesh Triangle(params Vector3[] points)
        {
            var mesh = new ArrayMesh();
            using var arrays = new GArray();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = points;
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            return mesh;
        }
        using var original = Triangle(Vector3.Zero, Vector3.Right, Vector3.Up);
        using var destination = Triangle(new Vector3(.25f, .25f, .4f), new Vector3(.75f, .1f, .4f), new Vector3(1.4f, 0, .4f));
        var transform = new Transform3D(Basis.Identity, new Vector3(3, -2, .5f));
        using var donor = new KiwiRigBinding
        {
            source_mesh = original, mesh_to_rig = transform, bone_ids = new[] { "Root", "Arm", "Tip" },
            indices = new Godot.Collections.Array<int[]> { new[] { 0, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0 } },
            weights = new Godot.Collections.Array<float[]> { new[] { 1f, 0, 0, 0, 1f, 0, 0, 0, 1f, 0, 0, 0 } }
        };
        var transfer = RigWeightTransfer.Create(donor, () => false);
        using var applied = transfer?.Transfer(destination, transform, () => false);
        using var middle = applied?.vertex(0, 0);
        using var outside = applied?.vertex(0, 2);
        Check(middle != null && outside != null && Math.Abs(middle[0].AsDouble() - .5) < .00001 &&
            Math.Abs(middle[1].AsDouble() - .25) < .00001 && Math.Abs(middle[2].AsDouble() - .25) < .00001 &&
            outside.Count == 1 && Math.Abs(outside[1].AsDouble() - 1) < .00001,
            "Weight transfer interpolates the closest face in rig space and clamps at its edge");

        using var overlapping = Triangle(Vector3.Zero, Vector3.Right, Vector3.Up,
            Vector3.Zero, Vector3.Right, Vector3.Up);
        using var ambiguousDonor = new KiwiRigBinding
        {
            source_mesh = overlapping, mesh_to_rig = Transform3D.Identity, bone_ids = new[] { "Root", "Arm" },
            indices = new Godot.Collections.Array<int[]> { new[] {
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 } },
            weights = new Godot.Collections.Array<float[]> { new[] {
                1f, 0, 0, 0, 1f, 0, 0, 0, 1f, 0, 0, 0,
                1f, 0, 0, 0, 1f, 0, 0, 0, 1f, 0, 0, 0 } }
        };
        var ambiguousTransfer = RigWeightTransfer.Create(ambiguousDonor, () => false);
        using var ambiguousResult = ambiguousTransfer?.Transfer(overlapping, Transform3D.Identity, () => false, preserveCorners: true);
        Check(ambiguousTransfer != null && ambiguousResult == null &&
            ambiguousTransfer.LastError.Contains("vertex 0") && ambiguousTransfer.LastError.Contains("surface 0"),
            "Corner-preserving weight transfer refuses coincident corners with conflicting weights");

        void NearestAtScale(float width, float separation, string description)
        {
            using var layers = Triangle(Vector3.Zero, new Vector3(width, 0, 0), new Vector3(0, width, 0),
                new Vector3(0, 0, separation), new Vector3(width, 0, separation), new Vector3(0, width, separation));
            using var sample = Triangle(new Vector3(0, 0, separation * .95f),
                new Vector3(width * .2f, 0, separation * .95f), new Vector3(0, width * .2f, separation * .95f));
            using var scaledDonor = new KiwiRigBinding
            {
                source_mesh = layers, mesh_to_rig = Transform3D.Identity, bone_ids = new[] { "Root", "Arm" },
                indices = new Godot.Collections.Array<int[]> { new[] {
                    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                    1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 } },
                weights = new Godot.Collections.Array<float[]> { new[] {
                    1f, 0, 0, 0, 1f, 0, 0, 0, 1f, 0, 0, 0,
                    1f, 0, 0, 0, 1f, 0, 0, 0, 1f, 0, 0, 0 } }
            };
            var scaledTransfer = RigWeightTransfer.Create(scaledDonor, () => false);
            using var result = scaledTransfer?.Transfer(sample, Transform3D.Identity, () => false);
            using var value = result?.vertex(0, 0);
            Check(value != null && value.ContainsKey(1) && value[1].AsDouble() > .99,
                $"Weight transfer chooses the nearest surface at {description} scale");
        }
        NearestAtScale(1e-12f, 2e-24f, "very small");
        NearestAtScale(1e20f, 2e20f, "very large");
    }

    private void TransferPose()
    {
        using(var tinySource=KiwiRigTemplates.create("Tentacle",new Aabb(Vector3.Zero,Vector3.One),1)!)
        using(var tinyTarget=KiwiRigTemplates.create("Tentacle",new Aabb(Vector3.Zero,Vector3.One),1)!)
        {
            var sourceBone=tinySource.bones[0];var targetBone=tinyTarget.bones[0];
            sourceBone["rest"]=new Transform3D(Basis.FromScale(Vector3.One*1e-7f),Vector3.Zero);
            targetBone["rest"]=new Transform3D(Basis.FromScale(Vector3.One*1e-7f),Vector3.Zero);
            sourceBone["scale"]=Vector3.One*2e-7f;targetBone["scale"]=Vector3.One*1e-7f;
            var tinyPose=RigPoseTransfer.Build(tinySource,tinyTarget,false,true);
            Check(tinyPose.Any(pose=>pose.Bone==0&&Math.Abs(pose.Scale.X/2e-7f-1)<.0001),
                "Pose transfer preserves relative scale on very small rigs");
        }
        using var session = new KiwiModelSession();
        using var editor = KiwiRigEditor.for_session(session);
        var donor = KiwiRigTemplates.create("Tentacle", new Aabb(Vector3.Zero, Vector3.One), 3)!;
        var target = KiwiRigTemplates.create("Tentacle", new Aabb(Vector3.Zero, Vector3.One * 2), 3)!;
        session.document.components.Add(donor);
        session.document.components.Add(target);
        string targetId = target.id;
        Settings Root() => session.document.component(targetId)!.bones[0];
        var sourceRest = donor.bones[0]["rest"].AsTransform3D();
        var targetRest = Root()["rest"].AsTransform3D();
        targetRest.Basis = new Basis(Vector3.Up, .5f) * targetRest.Basis;
        using var math = new RigMath();
        math.set_rest(Root(), targetRest, false);
        var delta = new Quaternion(Vector3.Back, .63f);
        donor.bones[0]["rotation"] = (sourceRest.Basis.GetRotationQuaternion() * delta).GetEuler() * (180 / Mathf.Pi);
        donor.bones[0]["position"] = sourceRest.Origin + Vector3.Right * .15f;
        donor.bones[0]["scale"] = Vector3.One * 1.1f;
        var rotation = Root()["rotation"].AsVector3();
        var originalLength = Root()["length"].AsDouble();
        int copied = editor._native.CopyPose(donor.id, targetId, true, true);
        var goal = targetRest.Basis.GetRotationQuaternion() * delta;
        var actual = Quaternion.FromEuler(Root()["rotation"].AsVector3() * (Mathf.Pi / 180));
        var travel = targetRest.Basis.Orthonormalized() * sourceRest.Basis.Orthonormalized().Inverse() * (Vector3.Right * .3f);
        Check(copied == donor.bones.Count && copied == target.bones.Count && Math.Abs(goal.Dot(actual)) > .99999f &&
            Root()["position"].AsVector3().DistanceTo(targetRest.Origin + travel) < .001f &&
            Root()["scale"].AsVector3().IsEqualApprox(Vector3.One * 1.1f) &&
            Mathf.IsEqualApprox(Root()["length"].AsDouble(), originalLength) &&
            Root()["rest"].AsTransform3D().IsEqualApprox(targetRest),
            "Copy pose preserves the target rest rig and retargets rotation, proportional root motion and optional scale");
        session.undo();
        Check(Root()["rotation"].AsVector3().IsEqualApprox(rotation) && Root()["position"].AsVector3().IsEqualApprox(targetRest.Origin),
            "Pose transfer undoes every matched bone in one edit");
    }

    private void MirroredPose()
    {
        using var session = new KiwiModelSession();
        using var editor = KiwiRigEditor.for_session(session);
        var rig = editor.empty_rig()!;
        string id = rig.id;
        int root = KiwiRigMath.add_bone(rig, Vector3.Zero, Vector3.Up, -1, "Root");
        int left = KiwiRigMath.add_bone(rig, Vector3.Left, Vector3.Left + Vector3.Up, root, "Arm_L");
        int right = KiwiRigMath.add_bone(rig, Vector3.Right, Vector3.Right + Vector3.Up, root, "Arm_R");
        int leftHand = KiwiRigMath.add_bone(rig, Vector3.Left + Vector3.Up, Vector3.Left + Vector3.Up * 2, left, "Hand_L");
        int rightHand = KiwiRigMath.add_bone(rig, Vector3.Right + Vector3.Up, Vector3.Right + Vector3.Up * 2, right, "Hand_R");
        foreach ((int first, int second) in new[] { (left, right), (leftHand, rightHand) })
        {
            rig.bones[first]["mirror_id"] = rig.bones[second]["id"];
            rig.bones[second]["mirror_id"] = rig.bones[first]["id"];
        }
        editor.selected_bone = left;
        editor.pose("rotation", Vector3.Back * 48);
        var before = KiwiRigMath.globals(Bones(rig), true);
        long restSignature = KiwiRigMath.bind_signature(Bones(rig));
        editor.mirror_pose();
        var after = KiwiRigMath.globals(Bones(rig), true);
        Check(after[rightHand].Origin.IsEqualApprox(ModelViewportTransforms.Reflect(before[leftHand].Origin, 0)),
            "Mirrored pose transfers a bent chain under its paired parent");
        Check(after[leftHand].Origin.IsEqualApprox(ModelViewportTransforms.Reflect(before[rightHand].Origin, 0))
            && KiwiRigMath.bind_signature(Bones(rig)) == restSignature,
            "Mirror swaps poses without changing bind transforms");
        session.undo();
        var undone = KiwiRigMath.globals(Bones(session.document.component(id)!), true);
        Check(undone[leftHand].IsEqualApprox(before[leftHand]) && undone[rightHand].IsEqualApprox(before[rightHand]),
            "One undo restores both sides of the pose");
    }

    private void ContextualPoseTransfer()
    {
        var exactSource = new KiwiModelComponent { is_skeleton = true };
        int exactRoot = KiwiRigMath.add_bone(exactSource, Vector3.Zero, Vector3.Up, -1, "Root");
        int exactHand = KiwiRigMath.add_bone(exactSource, Vector3.Up, Vector3.Up * 2, exactRoot, "Hand");
        var exactTarget = new KiwiModelComponent { is_skeleton = true };
        int firstRoot = KiwiRigMath.add_bone(exactTarget, Vector3.Zero, Vector3.Up, -1, "Root");
        int guessed = KiwiRigMath.add_bone(exactTarget, Vector3.Up, Vector3.Up * 2, firstRoot, "Other");
        int secondRoot = KiwiRigMath.add_bone(exactTarget, Vector3.Right, Vector3.Right + Vector3.Up, -1, "Other root");
        int exactDestination = KiwiRigMath.add_bone(exactTarget, Vector3.Right + Vector3.Up, Vector3.Right + Vector3.Up * 2, secondRoot, "Hand");
        var exactMapping = RigPoseTransfer.Build(exactSource, exactTarget, false, false);
        Check(exactMapping.Any(pose => pose.Bone == exactDestination && pose.SourceBone == exactHand) &&
            !exactMapping.Any(pose => pose.Bone == guessed && pose.SourceBone == exactHand),
            "A structural guess cannot steal a source bone from its exact-name destination");
        int overrideSource = KiwiRigMath.add_bone(exactSource, Vector3.Right, Vector3.Right + Vector3.Up, -1, "Override");
        var overridden = RigPoseTransfer.Build(exactSource, exactTarget, false, false,
            explicitMap: new System.Collections.Generic.Dictionary<int, int> { [exactDestination] = overrideSource });
        Check(overridden.Any(pose => pose.Bone == exactDestination && pose.SourceBone == overrideSource) &&
            overridden.Any(pose => pose.Bone == guessed && pose.SourceBone == exactHand),
            "An explicit mapping releases the destination's unused automatic source");
        var manuallyMapped = RigPoseTransfer.Build(exactSource, exactTarget, false, false,
            manualTarget: exactDestination, manualSource: overrideSource);
        Check(manuallyMapped.Any(pose => pose.Bone == exactDestination && pose.SourceBone == overrideSource) &&
            manuallyMapped.Any(pose => pose.Bone == guessed && pose.SourceBone == exactHand),
            "A manual bone pair also releases the unused automatic source");
        var aliasSource = new KiwiModelComponent { is_skeleton = true };
        KiwiRigMath.add_bone(aliasSource, Vector3.Zero, Vector3.Up, -1, "arm.L");
        KiwiRigMath.add_bone(aliasSource, Vector3.Right, Vector3.Right + Vector3.Up, -1, "LeftArm");
        var aliasTarget = new KiwiModelComponent { is_skeleton = true };
        KiwiRigMath.add_bone(aliasTarget, Vector3.Zero, Vector3.Up, -1, "L Arm");
        KiwiRigMath.add_bone(aliasTarget, Vector3.Right, Vector3.Right + Vector3.Up, -1, "left-arm");
        var remainingAlias = RigPoseTransfer.Build(aliasSource, aliasTarget, false, false, normalizeNames: true,
            explicitMap: new System.Collections.Generic.Dictionary<int, int> { [0] = 0 });
        Check(remainingAlias.Any(pose => pose.Bone == 1 && pose.SourceBone == 1),
            "Explicit matches can resolve an ambiguity and leave a unique automatic alias");
        var roleSource = new KiwiModelComponent { is_skeleton = true };
        var roleTarget = new KiwiModelComponent { is_skeleton = true };
        for(int index=0;index<2;index++)
        {
            int from=KiwiRigMath.add_bone(roleSource, Vector3.Right*index, Vector3.Right*index+Vector3.Up, -1, "Source "+index);
            int to=KiwiRigMath.add_bone(roleTarget, Vector3.Right*index, Vector3.Right*index+Vector3.Up, -1, "Target "+index);
            roleSource.bones[from]["semantic_role"]="shared";
            roleTarget.bones[to]["semantic_role"]="shared";
        }
        var remainingRole=RigPoseTransfer.Build(roleSource,roleTarget,false,false,
            explicitMap:new System.Collections.Generic.Dictionary<int,int>{{0,0}});
        Check(remainingRole.Any(pose=>pose.Bone==1&&pose.SourceBone==1),
            "An explicit pair resolves repeated imported semantic roles for the remaining bones");
        var branchSource=new KiwiModelComponent { is_skeleton=true };
        var branchTarget=new KiwiModelComponent { is_skeleton=true };
        for(int index=0;index<2;index++)
        {
            Vector3 start=Vector3.Right*index;
            int from=KiwiRigMath.add_bone(branchSource,start,start+Vector3.Up,-1,"Source "+index);
            KiwiRigMath.add_bone(branchSource,start+Vector3.Up,start+Vector3.Up*2,from,"Twist");
            int to=KiwiRigMath.add_bone(branchTarget,start,start+Vector3.Up,-1,"Target "+index);
            KiwiRigMath.add_bone(branchTarget,start+Vector3.Up,start+Vector3.Up*2,to,"Twist");
        }
        var manualBranchChildren=RigPoseTransfer.Build(branchSource,branchTarget,false,false,manualTarget:0,manualSource:0);
        Check(manualBranchChildren.Any(pose=>pose.Bone==1&&pose.SourceBone==1),
            "A manual parent pair guides matching of repeated child bone names");
        var source = new KiwiModelComponent { is_skeleton = true, title = "Source" };
        var target = new KiwiModelComponent { is_skeleton = true, title = "Target" };
        int sourceRoot = KiwiRigMath.add_bone(source, Vector3.Zero, Vector3.Up, -1, "Root");
        int sourceLeft = KiwiRigMath.add_bone(source, Vector3.Zero, Vector3.Left, sourceRoot, "Arm_L");
        int sourceRight = KiwiRigMath.add_bone(source, Vector3.Zero, Vector3.Right, sourceRoot, "Arm_R");
        int sourceLeftTwist = KiwiRigMath.add_bone(source, Vector3.Left, Vector3.Left + Vector3.Up, sourceLeft, "Twist");
        int sourceRightTwist = KiwiRigMath.add_bone(source, Vector3.Right, Vector3.Right + Vector3.Up, sourceRight, "Twist");
        int targetRoot = KiwiRigMath.add_bone(target, Vector3.Zero, Vector3.Up * 2, -1, "Root");
        // Reverse the branch order so the duplicate labels cannot pass by
        // accidentally matching equal bone indices.
        int targetRight = KiwiRigMath.add_bone(target, Vector3.Zero, Vector3.Right * 2, targetRoot, "Arm_R");
        int targetRightTwist = KiwiRigMath.add_bone(target, Vector3.Right * 2, Vector3.Right * 2 + Vector3.Up * 2, targetRight, "Twist");
        int targetLeft = KiwiRigMath.add_bone(target, Vector3.Zero, Vector3.Left * 2, targetRoot, "Arm_L");
        int targetLeftTwist = KiwiRigMath.add_bone(target, Vector3.Left * 2, Vector3.Left * 2 + Vector3.Up * 2, targetLeft, "Twist");
        source.bones[sourceLeftTwist]["rotation"] = Vector3.Back * 25;
        source.bones[sourceRightTwist]["rotation"] = Vector3.Back * -40;
        var mapped = RigPoseTransfer.Build(source, target, false, false);
        var left = mapped.FirstOrDefault(pose => pose.Bone == targetLeftTwist);
        var right = mapped.FirstOrDefault(pose => pose.Bone == targetRightTwist);
        Vector3 Expected(Settings donor, Settings destination)
        {
            var donorRest = donor["rest"].AsTransform3D().Basis.Orthonormalized().GetRotationQuaternion();
            var targetRest = destination["rest"].AsTransform3D().Basis.Orthonormalized().GetRotationQuaternion();
            return (targetRest * donorRest.Inverse() * Quaternion.FromEuler(donor["rotation"].AsVector3() * (Mathf.Pi / 180)))
                .Normalized().GetEuler() * (180 / Mathf.Pi);
        }
        GD.Print($"RETARGET DEBUG n={mapped.Length} left={left.Bone}:{left.Rotation} expected={Expected(source.bones[sourceLeftTwist], target.bones[targetLeftTwist])} right={right.Bone}:{right.Rotation} expected={Expected(source.bones[sourceRightTwist], target.bones[targetRightTwist])}");
        Check(mapped.Length == 5 && left.Bone == targetLeftTwist && right.Bone == targetRightTwist &&
            left.SourceBone == sourceLeftTwist && right.SourceBone == sourceRightTwist &&
            left.Rotation.DistanceTo(Expected(source.bones[sourceLeftTwist], target.bones[targetLeftTwist])) < .001f &&
            right.Rotation.DistanceTo(Expected(source.bones[sourceRightTwist], target.bones[targetRightTwist])) < .001f,
            "Automatic pose retarget maps duplicate bone names only within uniquely matched parent branches");

        var wrappedSource = new KiwiModelComponent { is_skeleton = true, title = "Source wrapper" };
        var wrappedTarget = new KiwiModelComponent { is_skeleton = true, title = "Target wrapper" };
        int sourceAnchor = KiwiRigMath.add_bone(wrappedSource, Vector3.Zero, Vector3.Up, -1, "SourceArmature");
        int sourceHelper = KiwiRigMath.add_bone(wrappedSource, Vector3.Zero, Vector3.Up, sourceAnchor, "SourceHelper");
        KiwiRigMath.add_bone(wrappedSource, Vector3.Zero, Vector3.Up, sourceHelper, "SourceJoint");
        int targetAnchor = KiwiRigMath.add_bone(wrappedTarget, Vector3.Zero, Vector3.Up * 2, -1, "TargetRoot");
        KiwiRigMath.add_bone(wrappedTarget, Vector3.Left, Vector3.Left + Vector3.Up, targetAnchor, "TargetLeft");
        KiwiRigMath.add_bone(wrappedTarget, Vector3.Right, Vector3.Right + Vector3.Up, targetAnchor, "TargetRight");
        wrappedSource.bones[sourceAnchor]["rotation"] = Vector3.Back * 31;
        var rootFallback = RigPoseTransfer.Build(wrappedSource, wrappedTarget, false, false);
        var copiedAnchor = rootFallback.FirstOrDefault(pose => pose.Bone == targetAnchor);
        Check(rootFallback.Length == 1 && copiedAnchor.Bone == targetAnchor && copiedAnchor.SourceBone == sourceAnchor &&
            copiedAnchor.Rotation.DistanceTo(Vector3.Back * 31) < .001f,
            "Unambiguous single-root retargeting survives different wrapper names and descendant structures");

        var helperSource = new KiwiModelComponent { is_skeleton = true, title = "Helper source" };
        var helperTarget = new KiwiModelComponent { is_skeleton = true, title = "Helper target" };
        int helperSourceRoot = KiwiRigMath.add_bone(helperSource, Vector3.Zero, Vector3.Up, -1, "Root");
        int sourceLeftArm = KiwiRigMath.add_bone(helperSource, Vector3.Left, Vector3.Left + Vector3.Up, helperSourceRoot, "Arm_L");
        int sourceRightArm = KiwiRigMath.add_bone(helperSource, Vector3.Right, Vector3.Right + Vector3.Up, helperSourceRoot, "Arm_R");
        int leftHelper = KiwiRigMath.add_bone(helperSource, Vector3.Left + Vector3.Up, Vector3.Left + Vector3.Up * 2, sourceLeftArm, "ExportHelper");
        int rightHelper = KiwiRigMath.add_bone(helperSource, Vector3.Right + Vector3.Up, Vector3.Right + Vector3.Up * 2, sourceRightArm, "ExportHelper");
        int sourceLeftElbow = KiwiRigMath.add_bone(helperSource, Vector3.Left + Vector3.Up * 2,
            Vector3.Left + Vector3.Up * 2 + Vector3.Right, leftHelper, "Elbow");
        int sourceRightElbow = KiwiRigMath.add_bone(helperSource, Vector3.Right + Vector3.Up * 2,
            Vector3.Right + Vector3.Up * 2 + Vector3.Right, rightHelper, "Elbow");
        int helperTargetRoot = KiwiRigMath.add_bone(helperTarget, Vector3.Zero, Vector3.Up * 2, -1, "Root");
        int targetLeftArm = KiwiRigMath.add_bone(helperTarget, Vector3.Left * 2, Vector3.Left * 2 + Vector3.Up * 2,
            helperTargetRoot, "Arm_L");
        int targetRightArm = KiwiRigMath.add_bone(helperTarget, Vector3.Right * 2, Vector3.Right * 2 + Vector3.Up * 2,
            helperTargetRoot, "Arm_R");
        int targetLeftElbow = KiwiRigMath.add_bone(helperTarget, Vector3.Left * 2 + Vector3.Up * 2,
            Vector3.Left * 2 + Vector3.Up * 2 + Vector3.Right * 2, targetLeftArm, "Elbow");
        int targetRightElbow = KiwiRigMath.add_bone(helperTarget, Vector3.Right * 2 + Vector3.Up * 2,
            Vector3.Right * 2 + Vector3.Up * 2 + Vector3.Right * 2, targetRightArm, "Elbow");
        helperSource.bones[sourceLeftElbow]["rotation"] = Vector3.Back * 24;
        helperSource.bones[sourceRightElbow]["rotation"] = Vector3.Back * -37;
        var helperMapped = RigPoseTransfer.Build(helperSource, helperTarget, false, false);
        var copiedLeftElbow = helperMapped.FirstOrDefault(pose => pose.Bone == targetLeftElbow);
        var copiedRightElbow = helperMapped.FirstOrDefault(pose => pose.Bone == targetRightElbow);
        Check(copiedLeftElbow.Bone == targetLeftElbow && copiedLeftElbow.SourceBone == sourceLeftElbow &&
            copiedLeftElbow.Rotation.DistanceTo(Expected(helperSource.bones[sourceLeftElbow], helperTarget.bones[targetLeftElbow])) < .001f &&
            copiedRightElbow.Bone == targetRightElbow && copiedRightElbow.SourceBone == sourceRightElbow &&
            copiedRightElbow.Rotation.DistanceTo(Expected(helperSource.bones[sourceRightElbow], helperTarget.bones[targetRightElbow])) < .001f,
            "Duplicate semantic bones retarget through uniquely matched branches with unmatched export helpers");
    }

    private void GeometryAutoRig()
    {
        using(var diagonalMesh=new ArrayMesh())
        using(var arrays=new GArray())
        using(var importer=new RigBindingImport())
        {
            var axis=(Vector3.Right+Vector3.Up).Normalized();
            var crossAxis=(Vector3.Right-Vector3.Up).Normalized();
            var diagonalVertices=new List<Vector3>();
            for(int station=0;station<100;station++)for(int side=0;side<12;side++)
            {
                float angle=Mathf.Tau*side/12;
                diagonalVertices.Add(axis*(station/99f*4-2)+crossAxis*(.08f*Mathf.Cos(angle))+Vector3.Back*(.08f*Mathf.Sin(angle)));
            }
            arrays.Resize((int)Mesh.ArrayType.Max);arrays[(int)Mesh.ArrayType.Vertex]=diagonalVertices.ToArray();
            diagonalMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
            var diagonalRig=new KiwiModelComponent {is_skeleton=true};
            int parent=-1;
            for(int i=0;i<4;i++)parent=KiwiRigMath.add_bone(diagonalRig,axis*(i-2),axis*(i-1),parent,"Chain "+i);
            Check(importer.AutomaticSoftMethod(diagonalMesh,Bones(diagonalRig),Transform3D.Identity)=="Heat diffusion",
                "Automatic weighting recognizes a diagonal flexible chain");
            var turn=new Basis(Vector3.Back,Mathf.Pi*.5f);var turnedAxis=turn*axis;
            var turnedRig=new KiwiModelComponent {is_skeleton=true};parent=-1;
            for(int i=0;i<4;i++)parent=KiwiRigMath.add_bone(turnedRig,turnedAxis*(i-2),turnedAxis*(i-1),parent,"Turned "+i);
            Check(importer.AutomaticSoftMethod(diagonalMesh,Bones(turnedRig),new Transform3D(turn,Vector3.Zero))=="Heat diffusion",
                "Automatic weighting measures mesh and bone alignment in the same transformed space");
            using var plate=new ArrayMesh();using var plateArrays=new GArray();
            var platePoints=new List<Vector3>();
            for(int y=0;y<12;y++)for(int x=0;x<12;x++)platePoints.Add(new Vector3(x/11f*4-2,y/11f*4-2,0));
            plateArrays.Resize((int)Mesh.ArrayType.Max);plateArrays[(int)Mesh.ArrayType.Vertex]=platePoints.ToArray();
            plate.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,plateArrays);
            Check(importer.AutomaticSoftMethod(plate,Bones(diagonalRig),Transform3D.Identity)=="Smooth",
                "Automatic weighting does not classify a broad flat mesh as a chain");
        }
        using(var hierarchySession=new KiwiModelSession())
        {
            var group=new KiwiModelComponent{id="fit-group"};
            var child=new KiwiModelComponent{id="fit-child",parent_id=group.id,mesh=KiwiModelPrimitives.box(Vector3.One)};
            var lockedParent=new KiwiModelComponent{id="fit-locked",parent_id=group.id,locked=true};
            var lockedChild=new KiwiModelComponent{id="fit-locked-child",parent_id=lockedParent.id,mesh=KiwiModelPrimitives.box(Vector3.One)};
            var unrelated=new KiwiModelComponent{id="fit-other",mesh=KiwiModelPrimitives.box(Vector3.One)};
            foreach(var item in new[]{group,child,lockedParent,lockedChild,unrelated})hierarchySession.document.components.Add(item);
            hierarchySession.selected.Add(group.id);
            using var hierarchyEditor=KiwiRigEditor.for_session(hierarchySession);
            var selectedMeshes=hierarchyEditor._native.selected_meshes();
            Check(selectedMeshes.Count==1&&selectedMeshes[0]==child,
                "Selecting a group includes its editable mesh descendants but excludes locked and unrelated meshes");
        }
        using(var samplingSession=new KiwiModelSession())
        {
            var dense=new KiwiModelComponent {id=Guid.NewGuid().ToString("N"),title="Dense part",
                mesh=new KiwiModelMesh {vertices=Enumerable.Range(0,1200).Select(i=>new Vector3(i/1200f,0,0)).ToArray()}};
            var sparse=new KiwiModelComponent {id=Guid.NewGuid().ToString("N"),title="Sparse part",
                transform=new Transform3D(Basis.Identity,new Vector3(100,0,0)),mesh=KiwiModelPrimitives.box(Vector3.One)};
            samplingSession.document.components.Add(dense);samplingSession.document.components.Add(sparse);
            samplingSession.selected.Add(dense.id);samplingSession.selected.Add(sparse.id);
            using var editor=KiwiRigEditor.for_session(samplingSession);
            var sampled=editor._native.sample_selected_geometry(2000);
            Check(sampled.Length<=2000&&sampled.Count(point=>point.X>99)>100,
                "Automatic rig fitting samples sparse parts even after a dense component");
            dense.mesh!.vertices=Enumerable.Range(0,2000).Select(i=>new Vector3(i/2000f,i%2==0?-1:1,0)).ToArray();
            samplingSession.selected.Clear();samplingSession.selected.Add(dense.id);
            var symmetric=editor._native.sample_selected_geometry(1000);
            Check(symmetric.Length==1000&&symmetric.Count(point=>point.Y<0)>300&&symmetric.Count(point=>point.Y>0)>300,
                "Bounded rig fitting samples both sides of an alternating vertex buffer");
            var reservoirMesh=new KiwiModelMesh{vertices=new[]{new Vector3(-10,0,0),new Vector3(-9,0,0),new Vector3(-10,1,0),
                new Vector3(10,0,0),new Vector3(11,0,0),new Vector3(10,1,0)}};
            for(int faceIndex=0;faceIndex<5000;faceIndex++)reservoirMesh.faces.Add(faceIndex<2500?new[]{0,1,2}:new[]{3,4,5});
            reservoirMesh.faces.Add(new[]{0,1,999});
            dense.mesh=reservoirMesh;
            var reservoir=editor._native.sample_selected_geometry(2048);
            Check(reservoir.Length==2048&&reservoir.Count(point=>point.X<0)>500&&reservoir.Count(point=>point.X>0)>500,
                "Bounded surface sampling includes both ends of a long face buffer and skips invalid faces");
            samplingSession.selected.Clear();samplingSession.selected.Add(sparse.id);
            sparse.modifiers.Add(new Settings { ["type"]="Linear array", ["enabled"]=true, ["axis"]=0, ["amount"]=5.0, ["count"]=2 });
            var fittedBounds=editor._native.fit_bounds();
            var fittedPoints=editor._native.sample_selected_geometry(1024);
            Check(fittedBounds.End.X>105 && fittedPoints.Any(point=>point.X>104),
                "Quick Rig fits the evaluated modifier geometry, including both array instances");
        }
        var curvedSamples=new List<Vector3>();
        for(int station=0;station<=100;station++)for(int side=0;side<16;side++)
        {
            float x=-2+4*station/100f,angle=Mathf.Tau*side/16;
            curvedSamples.Add(new Vector3(x,.7f*Mathf.Sin((x+2)*Mathf.Pi/4)+.06f*Mathf.Cos(angle),.06f*Mathf.Sin(angle)));
        }
        var joints=new[]{new Vector3(-1.9f,0,0),new Vector3(-.95f,0,0),Vector3.Zero,
            new Vector3(.95f,0,0),new Vector3(1.9f,0,0)};
        var centers=RigFlexibleChainFitting.Centers(curvedSamples.ToArray(),Vector3.Right,joints);
        Check(centers!=null&&centers[2].Y>.55f&&centers[2].Y<.75f,
            "Flexible chains fit the center of a gently curved tube");
        var foldedSamples=new List<Vector3>();
        for(int station=0;station<=240;station++)
        {
            float t=station/240f;Vector2 center,tangent;
            if(t<.3f){center=new Vector2(-1,2-t/.3f*2);tangent=Vector2.Down;}
            else if(t<.7f){float angle=Mathf.Pi+(t-.3f)/.4f*Mathf.Pi;center=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle));tangent=new Vector2(-Mathf.Sin(angle),Mathf.Cos(angle));}
            else{center=new Vector2(1,(t-.7f)/.3f*2);tangent=Vector2.Up;}
            var normal=new Vector2(-tangent.Y,tangent.X);
            for(int side=0;side<16;side++)
            {
                float angle=Mathf.Tau*side/16;
                foldedSamples.Add(new Vector3(center.X+normal.X*.06f*Mathf.Cos(angle),center.Y+normal.Y*.06f*Mathf.Cos(angle),.06f*Mathf.Sin(angle)));
            }
        }
        var foldedInitial=Enumerable.Range(0,7).Select(i=>new Vector3(0,-1+3*i/6f,0)).ToArray();
        var folded=RigFlexibleChainFitting.Centers(foldedSamples.ToArray(),Vector3.Up,foldedInitial);
        Check(folded!=null&&Math.Abs(folded[0].X-folded[^1].X)>1.5f&&folded.Min(point=>point.Y)<-.6f&&folded.Max(point=>point.Y)>1.4f,
            "Flexible quick rig follows both arms of a folded U-shaped tube rather than its empty middle");
        var acrossInitial=Enumerable.Range(0,7).Select(i=>new Vector3(-1+2*i/6f,.5f,0)).ToArray();
        var across=RigFlexibleChainFitting.Centers(foldedSamples.ToArray(),Vector3.Right,acrossInitial);
        var foldedRotation=new Basis(new Vector3(.3f,.5f,.8f).Normalized(),.9f);
        var rotatedFolded=RigFlexibleChainFitting.Centers(foldedSamples.Select(point=>foldedRotation*point).ToArray(),
            foldedRotation*Vector3.Up,foldedInitial.Select(point=>foldedRotation*point).ToArray());
        Check(across!=null&&across.Max(point=>point.Y)-across.Min(point=>point.Y)>2&&
              rotatedFolded!=null&&rotatedFolded[0].DistanceTo(rotatedFolded[^1])>1.5f,
            "Folded fitting works across different initial axes and rotated geometry");
        var foldedTiny=RigFlexibleChainFitting.CurvedCenters(foldedSamples.Select(point=>point*1e-25f).ToArray(),7);
        Check(foldedTiny!=null&&Math.Abs((foldedTiny[0].X-foldedTiny[^1].X)/1e-25f)>1.5,
            "Folded centerline fitting remains stable at tiny model scales");
        var sphereSamples=new List<Vector3>();
        for(int latitude=0;latitude<=32;latitude++)for(int longitude=0;longitude<64;longitude++)
        {
            float phi=Mathf.Pi*latitude/32,theta=Mathf.Tau*longitude/64;
            sphereSamples.Add(new Vector3(Mathf.Sin(phi)*Mathf.Cos(theta),Mathf.Cos(phi),Mathf.Sin(phi)*Mathf.Sin(theta)));
        }
        Check(RigFlexibleChainFitting.CurvedCenters(sphereSamples.ToArray(),7)==null,
            "A broad spherical shell is not mistaken for a folded flexible chain");
        var branches=new List<Vector3>();
        for(int branch=0;branch<3;branch++)
        {
            float direction=Mathf.Tau*branch/3;var along=new Vector3(Mathf.Cos(direction),Mathf.Sin(direction),0);
            var normal=new Vector3(-along.Y,along.X,0);
            for(int station=0;station<=100;station++)for(int side=0;side<12;side++)
            {
                float angle=Mathf.Tau*side/12;
                branches.Add(along*(station/100f)+normal*(.04f*Mathf.Cos(angle))+Vector3.Back*(.04f*Mathf.Sin(angle)));
            }
        }
        Check(RigFlexibleChainFitting.CurvedCenters(branches.ToArray(),7)==null,
            "A branched shape is not incorrectly fitted as one flexible chain");
        using(var foldedSession=new KiwiModelSession())
        {
            var foldedMesh=new KiwiModelComponent {id=Guid.NewGuid().ToString("N"),title="Folded hose",
                mesh=new KiwiModelMesh {vertices=foldedSamples.ToArray()}};
            foldedSession.document.components.Add(foldedMesh);foldedSession.selected.Add(foldedMesh.id);
            using var foldedEditor=KiwiRigEditor.for_session(foldedSession);
            var foldedRig=foldedEditor.create("Flexible chain",6)!;
            using var foldedMath=new RigMath();var foldedBones=Bones(foldedRig);var foldedPoses=foldedMath.globals(foldedBones,false);
            var actual=foldedPoses.Select(pose=>pose.Origin).Append(foldedMath.tail(foldedBones[^1].AsGodotDictionary(),foldedPoses[^1])).ToArray();
            Check(actual.Max(point=>point.X)-actual.Min(point=>point.X)>1.5f&&
                  actual.Max(point=>point.Y)-actual.Min(point=>point.Y)>2,
                "Quick Rig applies the folded centerline to connected bones");
        }
        using(var templates=new RigTemplates())
        using(var chainMath=new RigMath())
        {
            var fittedRig=(KiwiModelComponent)templates.create("Flexible chain",new Aabb(new Vector3(-2,0,-.1f),new Vector3(4,.7f,.2f)),4);
            var bones=Bones(fittedRig);var poses=chainMath.globals(bones,false);
            var initial=new Vector3[bones.Count+1];
            for(int i=0;i<bones.Count;i++)initial[i]=poses[i].Origin;
            initial[^1]=chainMath.tail(bones[bones.Count-1].AsGodotDictionary(),poses[poses.Count-1]);
            var fitted=RigFlexibleChainFitting.Centers(curvedSamples.ToArray(),initial[^1]-initial[0],initial);
            if(fitted!=null)
            {
                for(int i=0;i<bones.Count;i++)chainMath.move_joint(fittedRig,i,false,fitted[i],true);
                chainMath.move_joint(fittedRig,bones.Count-1,true,fitted[^1],true);
                poses=chainMath.globals(bones,false);
            }
            Check(fitted!=null&&Enumerable.Range(0,bones.Count).All(i=>
                poses[i].Origin.DistanceTo(fitted[i])<.001f&&
                chainMath.tail(bones[i].AsGodotDictionary(),poses[i]).DistanceTo(fitted[i+1])<.001f),
                "Centerline fitting keeps the generated bone chain connected");
        }
        Check(RigFlexibleChainFitting.Centers(curvedSamples.Take(20).ToArray(),Vector3.Right,joints)==null,
            "Sparse geometry falls back to the editable initial chain");
        var offset=new Vector3(10000,20000,-30000);
        var shifted=RigFlexibleChainFitting.Centers(curvedSamples.Select(point=>point+offset).ToArray(),Vector3.Right,
            joints.Select(point=>point+offset).ToArray());
        var tiny=RigFlexibleChainFitting.Centers(curvedSamples.Select(point=>point*1e-25f).ToArray(),Vector3.Right*1e-25f,
            joints.Select(point=>point*1e-25f).ToArray());
        Check(shifted!=null&&centers!=null&&Math.Abs(shifted[2].Y-offset.Y-centers[2].Y)<.02&&
            tiny!=null&&tiny[2].Y/1e-25f>.55f,
            "Flexible centerline fitting remains stable far from the origin and at tiny scales");
        using(var curvedSession=new KiwiModelSession())
        {
            var rotated=curvedSamples.Select(point=>new Vector3((point.X-point.Y)*.70710678f,
                (point.X+point.Y)*.70710678f,point.Z)).ToArray();
            var mesh=new KiwiModelComponent {id=Guid.NewGuid().ToString("N"),title="Curved diagonal hose",
                mesh=new KiwiModelMesh {vertices=rotated}};
            curvedSession.document.components.Add(mesh);curvedSession.selected.Add(mesh.id);
            using var editor=KiwiRigEditor.for_session(curvedSession);
            var curvedRig=editor.create("Flexible chain",4)!;
            using var curvedMath=new RigMath();var curvedPoses=curvedMath.globals(Bones(curvedRig),false);
            Check(curvedPoses.Count==4&&curvedPoses[2].Origin.DistanceTo(rotated[800])<.5f,
                "Flexible quick rig follows the selected curved diagonal mesh");
        }
        using(var diagonalSession=new KiwiModelSession())
        {
            var diagonal=(Vector3.Right+Vector3.Up).Normalized();
            var crossAxis=(Vector3.Right-Vector3.Up).Normalized();
            var points=new List<Vector3>();
            for(int station=0;station<=30;station++)for(int side=0;side<8;side++)
            {
                float angle=Mathf.Tau*side/8;
                points.Add(diagonal*(station/30f*4-2)+crossAxis*(.08f*Mathf.Cos(angle))+Vector3.Back*(.08f*Mathf.Sin(angle)));
            }
            var diagonalMesh=new KiwiModelComponent {id=Guid.NewGuid().ToString("N"),title="Diagonal hose",
                mesh=new KiwiModelMesh {vertices=points.ToArray()}};
            diagonalSession.document.components.Add(diagonalMesh);diagonalSession.selected.Add(diagonalMesh.id);
            using var diagonalEditor=KiwiRigEditor.for_session(diagonalSession);
            var chain=diagonalEditor.create("Flexible chain",5)!;
            using var chainMath=new RigMath();
            var poses=chainMath.globals(Bones(chain),false);
            Vector3 first=poses[0].Origin,last=chainMath.tail(chain.bones[^1],poses[^1]);
            Check(poses.Count==5&&(last-first).Normalized().Dot(diagonal)>.98f&&
                KiwiRigMath.validate(Bones(chain)).Length==0,
                "Flexible quick rigs align their chain to diagonal selected geometry");
        }
        using(var primitiveSession=new KiwiModelSession())
        {
            using var primitiveEditor=KiwiRigEditor.for_session(primitiveSession);
            var cube=primitiveSession.add("Box");
            Check(primitiveEditor._native.suggest_template()=="","Quick Rig does not invent anatomy for an ordinary cube");
            cube.transform=new Transform3D(new Basis(new Vector3(.3f,.7f,.2f).Normalized(),.8f),new Vector3(3,2,-4));
            Check(primitiveEditor._native.suggest_template()=="","Quick Rig does not invent anatomy for a rotated and translated cube");
        }
        using var session = new KiwiModelSession();
        var vertices = new List<Vector3> { new(-.5f, 0, -.1f), new(.5f, 1, .1f) };
        var random = new Random(19);
        void Region(int count, float minX, float maxX, float minY, float maxY)
        {
            for (int i = 0; i < count; i++)
                vertices.Add(new Vector3(Mathf.Lerp(minX, maxX, (float)random.NextDouble()),
                    Mathf.Lerp(minY, maxY, (float)random.NextDouble()),
                    Mathf.Lerp(-.1f, .1f, (float)random.NextDouble())));
        }
        Region(200, 0, .20f, .50f, .76f); // offset torso
        Region(100, 0, .18f, .86f, .98f); // offset head
        Region(100, -.48f, -.28f, .56f, .80f); // left arm
        Region(100, .28f, .48f, .56f, .80f); // right arm
        Region(100, -.28f, -.05f, .08f, .40f); // left leg
        Region(100, .05f, .28f, .08f, .40f); // right leg
        var body = new KiwiModelComponent
        {
            id = Guid.NewGuid().ToString("N"), title = "Synthetic humanoid",
            mesh = new KiwiModelMesh { vertices = vertices.ToArray() }
        };
        session.document.components.Add(body);
        session.selected.Add(body.id);
        using var wrapper = KiwiRigEditor.for_session(session);
        Check(wrapper._native.suggest_template() == "Humanoid",
            "Quick Rig recognizes balanced humanoid geometry from its sampled silhouette");
        using(var tinySession=new KiwiModelSession())
        {
            var tinyBody=new KiwiModelComponent{id=Guid.NewGuid().ToString("N"),title="Small humanoid",
                mesh=new KiwiModelMesh{vertices=vertices.Select(point=>point*1e-10f).ToArray()}};
            tinySession.document.components.Add(tinyBody);tinySession.selected.Add(tinyBody.id);
            using var tinyEditor=KiwiRigEditor.for_session(tinySession);
            Check(tinyEditor._native.suggest_template()=="Humanoid",
                "Quick Rig classifies the same humanoid at a very small scale");
        }
        var baseline = KiwiRigTemplates.create("Humanoid", wrapper._native.bounds(), 6)!;
        var rig = wrapper._native.create_suggested_humanoid(6) as KiwiModelComponent;
        var math = new RigMath();
        var baselineWorld = math.globals(Bones((KiwiModelComponent)baseline), false);
        Godot.Collections.Array<Transform3D> fittedWorld = rig == null ? new() : math.globals(Bones(rig), false);
        Check(rig != null && rig.bones.Count >= 16 &&
            KiwiRigMath.validate(Bones(rig!)).Length == 0 &&
            rig.bones.Any(bone => bone["name"].AsString().Contains("Head", StringComparison.OrdinalIgnoreCase)) &&
            fittedWorld.Count == baselineWorld.Count && fittedWorld.Where((pose, index) =>
                pose.Origin.DistanceTo(baselineWorld[index].Origin) > .001f).Any(),
            "Geometry-fitted humanoid suggestion creates a valid armature and moves joints toward the sampled surface");

        using var lowPolySession = new KiwiModelSession();
        using var lowPolyMesh = KiwiModelPrimitives.box(new Vector3(.5f, 2, .5f));
        var lowPolyBody = new KiwiModelComponent
        {
            id = Guid.NewGuid().ToString("N"), title = "Low-poly fitting target", mesh = lowPolyMesh
        };
        lowPolySession.document.components.Add(lowPolyBody);
        lowPolySession.selected.Add(lowPolyBody.id);
        using var lowPolyEditor = KiwiRigEditor.for_session(lowPolySession);
        var lowPolyBaseline = KiwiRigTemplates.create("Humanoid", lowPolyEditor._native.bounds(), 6)!;
        var lowPolyRig = lowPolyEditor._native.create_suggested_humanoid(6) as KiwiModelComponent;
        var lowPolyBefore = math.globals(Bones((KiwiModelComponent)lowPolyBaseline), false);
        var lowPolyAfter = lowPolyRig == null ? new Godot.Collections.Array<Transform3D>() : math.globals(Bones(lowPolyRig), false);
        Check(lowPolyRig != null && lowPolyAfter.Count == lowPolyBefore.Count &&
            lowPolyAfter.Where((pose, index) => pose.Origin.DistanceTo(lowPolyBefore[index].Origin) > .001f).Any(),
            "Quick Rig samples triangle interiors so low-poly surfaces can fit templates");

        foreach (var (bodyAxis, orientation) in new[]
        {
            (new Vector2(0, -1), "Z"),
            (new Vector2(1, 0), "X"),
            (new Vector2(.7071068f, -.7071068f), "diagonal")
        })
        {
            var animalPoints = new List<Vector3>();
            Vector2 lateralAxis = new(-bodyAxis.Y, bodyAxis.X);
            void AnimalRegion(int amount, float minX, float maxX, float minY, float maxY,
                float minLong, float maxLong)
            {
                for (int i = 0; i < amount; i++)
                {
                    float across = Mathf.Lerp(minX, maxX, (float)random.NextDouble());
                    float y = Mathf.Lerp(minY, maxY, (float)random.NextDouble());
                    float longitudinal = Mathf.Lerp(minLong, maxLong, (float)random.NextDouble());
                    var horizontal = bodyAxis * longitudinal + lateralAxis * across;
                    animalPoints.Add(new Vector3(horizontal.X, y, horizontal.Y));
                }
            }
            AnimalRegion(360, -.17f, .17f, .45f, .74f, -.34f, .34f); // torso
            AnimalRegion(100, -.10f, .10f, .58f, .78f, -.98f, -.70f); // head
            foreach (float longSide in new[] { -.67f, .67f })
            foreach (float lateralSide in new[] { -.28f, .28f })
                AnimalRegion(80, lateralSide - .06f, lateralSide + .06f, .05f, .42f,
                    longSide - .09f, longSide + .09f);
            var animal = new KiwiModelComponent
            {
                id = Guid.NewGuid().ToString("N"), title = orientation + "-axis quadruped",
                mesh = new KiwiModelMesh { vertices = animalPoints.ToArray() }
            };
            session.document.components.Add(animal);
            session.selected.Clear();
            session.selected.Add(animal.id);
            Check(wrapper._native.suggest_template() == "Quadruped",
                $"Quick Rig recognizes a balanced four-legged silhouette along {orientation}");
            var fitted = wrapper._native.create_suggested_humanoid(4, "Quadruped") as KiwiModelComponent;
            var animalMath = new RigMath();
            var animalWorld = fitted == null ? new Godot.Collections.Array<Transform3D>() :
                animalMath.globals(Bones(fitted), false);
            var bodyTail = fitted == null || fitted.bones.Count == 0 ? Vector3.Zero :
                animalMath.tail(fitted.bones[0], animalWorld[0]);
            Vector2 fittedAxis = fitted == null ? Vector2.Zero :
                new Vector2(bodyTail.X - animalWorld[0].Origin.X, bodyTail.Z - animalWorld[0].Origin.Z).Normalized();
            // The sampled head is on the negative longitudinal end. PCA
            // has no inherent forward sign: check anatomy rather than the
            // arbitrary canonical sign of its eigenvector.
            bool aligned = fitted != null && fittedAxis.Dot(-bodyAxis) > .9f;
            Check(fitted != null && fitted.bones.Count >= 11 &&
                KiwiRigMath.validate(Bones(fitted)).Length == 0 &&
                fitted.bones.Any(bone => bone["name"].AsString() == "tail") &&
                fitted.bones.Count(bone => bone["name"].AsString().StartsWith("tip_", StringComparison.Ordinal)) == 4 &&
                animalWorld.Count == fitted.bones.Count && aligned,
                $"Quick Rig aligns an editable quadruped template to the {orientation} geometry axis");
            if (fitted != null) session.document.components.Remove(fitted);
            session.document.components.Remove(animal);
        }
    }

    private void AutomaticMechanicalBinding()
    {
        using var session=new KiwiModelSession();
        using var templates=new RigTemplates();
        using var importer=new RigBindingImport();
        using var math=new RigMath();
        var rig=(KiwiModelComponent)templates.create("Rigid assembly",
            new Aabb(new Vector3(-1.5f,-.5f,-.5f),new Vector3(3,1,1)),3);
        session.document.components.Add(rig);
        using var targets=new GArray();
        var parts=new List<KiwiModelComponent>();
        for(int i=0;i<3;i++)
        {
            var part=new KiwiModelComponent { id=Guid.NewGuid().ToString("N"),title="Mechanical link "+i,
                mesh=KiwiModelPrimitives.box(Vector3.One*.2f),
                transform=new Transform3D(Basis.Identity,new Vector3(i-1,0,0)) };
            session.document.components.Add(part);session.selected.Add(part.id);targets.Add(part);parts.Add(part);
        }
        using var direct=importer.prepare_bind(session.document,rig,targets,0,"Automatic",4);
        using var plan=importer.PrepareTasks(session.document,rig,targets,false,"Automatic",0);
        bool prepared=direct["message"].AsString().Length==0&&plan["message"].AsString().Length==0;
        bool matched=prepared;
        if(prepared)
        {
            var bindings=direct["bindings"].AsGodotDictionary();
            var planned=plan["bindings"].AsGodotDictionary();
            var rest=math.globals(Bones(rig),false);
            matched=plan["tasks"].AsGodotArray().Count==0&&bindings.Count==3&&planned.Count==3;
            for(int i=0;i<parts.Count&&matched;i++)
            {
                var binding=bindings.GetValueOrDefault(parts[i].id,default(Variant)).As<KiwiRigBinding>();
                var asynchronous=planned.GetValueOrDefault(parts[i].id,default(Variant)).As<KiwiRigBinding>();
                string expected=rig.bones[i]["id"].AsString();
                matched=binding!=null&&asynchronous!=null&&binding.rigid_bone_id==expected&&
                    asynchronous.rigid_bone_id==expected&&
                    (rest[i]*binding.attachment_offset).IsEqualApprox(parts[i].transform)&&
                    binding.attachment_offset.IsEqualApprox(asynchronous.attachment_offset);
            }
            using var editor=KiwiRigEditor.for_session(session);
            editor._native.rig_id=rig.id;
            bool installed=editor._native.install_bindings(rig.id,bindings).Length==0;
            Check(installed&&parts.All(part=>session.document.component(part.id)?.binding?.rigid_bone_id.Length>0),
                "Automatic mechanical binding installs separate rigid links in one action");
            session.undo();
            Check(parts.All(part=>session.document.component(part.id)?.binding==null),
                "Undo restores every automatically attached mechanical part");
        }
        Check(matched,"Automatic mechanical weighting resolves nearest links in both direct and background plans, not the active bone");
        // Test a component centered exactly on a shared hinge. It must not
        // silently attach to whichever bone has the lower array index.
        var currentRig=session.document.component(rig.id)!;
        var currentPart=session.document.component(parts[0].id)!;
        var currentRest=math.globals(Bones(currentRig),false);
        currentPart.transform=new Transform3D(Basis.Identity,math.tail(currentRig.bones[0],currentRest[0]));
        using var ambiguousTargets=new GArray {currentPart};
        using var ambiguous=importer.prepare_bind(session.document,currentRig,ambiguousTargets,0,"Automatic",4);
        using var explicitRigid=importer.prepare_bind(session.document,currentRig,ambiguousTargets,1,"Rigid",4);
        Check(ambiguous["message"].AsString().Contains("unique mechanical link")&&
            explicitRigid["message"].AsString().Length==0,
            "Ambiguous mechanical hinges require a manual link and explicit Rigid remains available");
    }

    private void FreeBoneTipFitting()
    {
        using var session=new KiwiModelSession();
        using var editor=KiwiRigEditor.for_session(session);
        using var rig=new KiwiModelComponent {is_skeleton=true};
        using var math=new RigMath();
        int bone=KiwiRigMath.add_bone(rig,Vector3.Zero,Vector3.Up,-1,"Tip");
        var samples=Enumerable.Range(0,160).Select(i=>new Vector3(.08f+.01f*Mathf.Cos(i*Mathf.Tau/160),
            1,.01f*Mathf.Sin(i*Mathf.Tau/160))).ToArray();
        editor._native.fit_rig_to_surface(rig,samples,new Aabb(Vector3.Zero,Vector3.One));
        var world=math.globals(Bones(rig),false);
        var tip=math.tail(rig.bones[bone],world[bone]);
        Check(tip.X>.02f&&tip.X<.081f&&world[bone].Origin.IsZeroApprox()&&KiwiRigMath.validate(Bones(rig)).Length==0,
            "Free bone endpoints follow nearby surface samples without moving an unrelated root");
    }

    private void SubdivideWeights()
    {
        using var session = new KiwiModelSession();
        string bodyId = session.add("Box", new Settings { ["size"] = new Vector3(1, 2, 1) }).id;
        using var editor = KiwiRigEditor.for_session(session);
        string rigId = editor.create("Tentacle", 4)!.id;
        KiwiModelComponent Body() => session.document.component(bodyId)!;
        KiwiModelComponent Rig() => session.document.component(rigId)!;
        Check(editor.bind("Distance").Length == 0, "The subdivision fixture binds a native box");
        var original = Body().binding!;
        int upper = original.bone_ids.Length - 1;
        for (int surface = 0; surface < original.source_mesh!.GetSurfaceCount(); surface++)
        {
            using var values = new Settings();
            var vertices = Points(original.source_mesh, surface);
            for (int vertex = 0; vertex < vertices.Length; vertex++)
            {
                float factor = (vertices[vertex].Y + 1) * .5f;
                using var weights = new Settings { [0] = 1 - factor, [upper] = factor };
                values[vertex] = weights;
            }
            original.assign_vertices(surface, values);
        }
        int oldFaces = Body().mesh!.faces.Count;
        long weightSignature = original.signature();
        Body().modifiers.Add(new Settings { ["type"]="Twist", ["enabled"]=false, ["amount"]=.25 });
        session.select(bodyId);
        string error = session.edit_mesh("Subdivide");
        var binding = Body().binding;
        bool hasMidpoint = false, interpolated = true;
        if (binding?.source_mesh != null)
        {
            for (int surface = 0; surface < binding.source_mesh.GetSurfaceCount(); surface++)
            {
                var points = Points(binding.source_mesh, surface);
                for (int vertex = 0; vertex < points.Length; vertex++)
                {
                    using var weights = binding.vertex(surface, vertex);
                    float expected = (points[vertex].Y + 1) * .5f;
                    hasMidpoint |= expected is > .01f and < .99f;
                    interpolated &= Math.Abs(weights.GetValueOrDefault(upper, 0.0).AsDouble() - expected) < .001;
                }
            }
        }
        Check(error.Length == 0 && hasMidpoint && interpolated && Body().mesh!.faces.Count > oldFaces &&
            binding?.validate(Rig()).Length == 0 && Body().skin_mesh is ArrayMesh && Body().skeleton_id == rigId &&
            Body().modifiers.Count == 1 && !Body().modifiers[0]["enabled"].AsBool(),
            "Object-mode subdivision keeps the skin and disabled modifier while interpolating weights at new vertices");
        if (error.Length != 0) return;
        long dividedSignature = binding!.signature();
        session.undo();
        bool restored = Body().mesh!.faces.Count == oldFaces && Body().binding!.signature() == weightSignature &&
            Body().modifiers.Count == 1 && !Body().modifiers[0]["enabled"].AsBool();
        session.redo();
        Check(restored && Body().mesh!.faces.Count > oldFaces && Body().binding!.signature() == dividedSignature &&
            Body().modifiers.Count == 1 && !Body().modifiers[0]["enabled"].AsBool(),
            "Subdivision undoes and redoes topology, skin and disabled modifiers together");
        Body().binding!.vertex_influence_locks[new Vector2I(0,0)]=new[]{Body().binding!.bone_ids[0]};
        session.mode="Face";session.elements=new[]{0};
        string separateError=session.separate_faces();
        var piece=session.primary();
        bool separated=separateError.Length==0&&piece!=null&&piece.id!=bodyId&&piece.skeleton_id==rigId&&
            piece.binding!=null&&Body().binding!=null&&piece.binding.validate(Rig()).Length==0&&
            Body().binding!.validate(Rig()).Length==0&&
            piece.binding.vertex_influence_locks.Count+Body().binding!.vertex_influence_locks.Count>0;
        Check(separated,"Separating weighted faces preserves both bindings and their vertex locks: "+separateError);
        if(separated)
        {
            string pieceId=piece!.id;
            session.undo();bool restoredSplit=session.document.component(pieceId)==null&&Body().binding!.validate(Rig()).Length==0;
            session.redo();bool redone=session.document.component(pieceId)?.binding?.validate(Rig()).Length==0;
            Check(restoredSplit&&redone,"Separating weighted faces undoes and redoes both skins together");
            session.undo();
        }
        Body().binding!.vertex_influence_locks.Clear();session.mode="Object";session.select(bodyId);
        foreach(string kind in new[]{"Voxel Remesh", "Quad Remesh"})
        {
            long before=Body().binding!.signature();
            string remeshError=session.edit_mesh(kind,16);
            var remeshed=Body().binding;
            bool valid=remeshError.Length==0&&remeshed!=null&&remeshed.validate(Rig()).Length==0&&
                Body().skin_mesh is ArrayMesh&&Body().skeleton_id==rigId;
            Check(valid,$"{kind} preserves a valid soft skin: {remeshError}");
            if(!valid)continue;
            long after=remeshed!.signature();
            session.undo();
            bool undo=Body().binding!.signature()==before;
            session.redo();
            Check(undo&&Body().binding!.signature()==after,$"{kind} undoes and redoes the matching rig binding");
            session.undo();
        }
        var lockedBinding=Body().binding!;
        lockedBinding.vertex_influence_locks[new Vector2I(0,0)]=new[]{lockedBinding.bone_ids[0]};
        long lockedSignature=lockedBinding.signature();
        string lockedError=session.edit_mesh("Voxel Remesh",16);
        Check(lockedError.Length>0
                ? Body().binding!.signature()==lockedSignature
                : Body().binding!.vertex_influence_locks.Count>0 && Body().binding!.validate(Rig()).Length==0,
            "Remeshing preserves vertex locks or cancels without modifying the original skin");
    }

    private void PresetSurfaceFit()
    {
        using var session = new KiwiModelSession();
        var vertices = new List<Vector3>();
        var random = new Random(71);
        foreach (float y in new[] { .38f, .58f, .8f, .87f })
        for (int index = 0; index < 36; index++)
            vertices.Add(new Vector3(.015f + (float)random.NextDouble() * .018f,
                y + ((float)random.NextDouble() - .5f) * .018f,
                ((float)random.NextDouble() - .5f) * .018f));
        vertices.AddRange(new[] { new Vector3(-.22f, 0, -.1f), new Vector3(.12f, 1, .1f) });
        var target = new KiwiModelComponent
        {
            id = Guid.NewGuid().ToString("N"), title = "Asymmetric preset target",
            mesh = new KiwiModelMesh { vertices = vertices.ToArray() }
        };
        session.document.components.Add(target);
        session.selected.Add(target.id);
        using var editor = KiwiRigEditor.for_session(session);
        var sourceRig = (KiwiModelComponent)KiwiRigTemplates.create("Humanoid", new Aabb(Vector3.Zero, Vector3.One), 6)!;
        var sourceMath = new RigMath();
        using var preset = new RigPreset();
        sourceMath.capture_preset(preset, sourceRig);
        var baseline = (KiwiModelComponent)sourceMath.create_preset_armature(preset, true, editor._native.bounds());
        var baselineWorld = sourceMath.globals(Bones(baseline), false);
        bool loaded = editor._native.load_preset(preset, true);
        var fitted = editor._native.rig() as KiwiModelComponent;
        var fittedWorld = fitted == null ? new Godot.Collections.Array<Transform3D>() :
            sourceMath.globals(Bones(fitted), false);
        Check(loaded && fitted != null && fitted.bones.Count == sourceRig.bones.Count &&
            KiwiRigMath.validate(Bones(fitted!)).Length == 0 && fittedWorld.Count == baselineWorld.Count &&
            fittedWorld.Where((pose, index) => pose.Origin.DistanceTo(baselineWorld[index].Origin) > .005f).Any() &&
            sourceRig.bones.Zip(preset.bones, (bone, saved) => bone["rest"].AsTransform3D()
                .IsEqualApprox(saved["rest"].AsTransform3D())).All(equal => equal),
            "Loading a reusable rig preset fits joints to target surface samples without changing the saved rig");

        using var emptySession = new KiwiModelSession();
        using var emptyEditor = KiwiRigEditor.for_session(emptySession);
        bool loadedWithoutTarget = emptyEditor._native.load_preset(preset, true);
        var unchanged = emptyEditor._native.rig() as KiwiModelComponent;
        Check(loadedWithoutTarget && unchanged != null && unchanged.bones.Zip(preset.bones,
            (bone, saved) => bone["rest"].AsTransform3D().IsEqualApprox(saved["rest"].AsTransform3D())).All(equal => equal),
            "Loading a preset without a selected mesh preserves its authored pose instead of fitting a unit placeholder");
    }

    private void GeodesicSurfaceWeights()
    {
        var topology = new ModelGeometryOperations.Topology();
        var spine = Enumerable.Range(0, 7).Select(index => new Vector3(0, index * .5f, 0))
            .Concat(Enumerable.Range(0, 7).Reverse().Select(index => new Vector3(.12f, index * .5f, 0))).ToArray();
        foreach (Vector3 point in spine)
        {
            topology.Points.Add(point + Vector3.Forward * .07f);
            topology.Points.Add(point + Vector3.Back * .07f);
        }
        for (int index = 0; index < spine.Length - 1; index++)
            topology.AddFace(new[] { index * 2, index * 2 + 1, index * 2 + 3, index * 2 + 2 });
        using var mesh = (KiwiModelMesh)topology.Build();
        using var source = mesh.render_mesh();
        using var rig = new KiwiModelComponent { id = "folded-rig" };
        KiwiRigMath.add_bone(rig, Vector3.Zero, Vector3.Up * .35f, -1, "Left");
        KiwiRigMath.add_bone(rig, Vector3.Right * .12f, Vector3.Right * .12f + Vector3.Up * .35f, -1, "Right");
        using var spatial = KiwiRigWeighting.compute(source, Bones(rig), Transform3D.Identity, "Distance")!;
        using var surface = KiwiRigWeighting.compute(source, Bones(rig), Transform3D.Identity, "Geodesic")!;
        Vector3[] vertices = Points(source);
        int left = Array.FindIndex(vertices, point => point.X < .001f && Math.Abs(point.Y - 1) < .001);
        int right = Array.FindIndex(vertices, point => point.X > .1f && Math.Abs(point.Y - 1) < .001);
        double Amount(KiwiRigBinding binding, int vertex, int bone)
        {
            var influences = binding.vertex(0, vertex);
            return influences.TryGetValue(bone, out var amount) ? amount.AsDouble() : 0;
        }
        Check(left >= 0 && right >= 0 && surface.validate(rig).Length == 0,
            "Geodesic solver normalizes weights across a single folded surface");
        Check(Amount(spatial, left, 1) > .2 && Amount(spatial, right, 0) > .2
            && Amount(surface, left, 1) < .08 && Amount(surface, right, 0) < .08,
            "Surface paths prevent cross-fold influences between spatially nearby sides");
        using var anchors = KiwiRigWeighting.compute(source, Bones(rig), Transform3D.Identity, "Heat diffusion", 4, 0)!;
        using var heat = KiwiRigWeighting.compute(source, Bones(rig), Transform3D.Identity, "Heat diffusion", 4, 8)!;
        Check(heat.validate(rig).Length == 0 &&
            Enumerable.Range(0, vertices.Length).Any(index => Math.Abs(Amount(anchors, index, 0) - Amount(heat, index, 0)) > .005) &&
            Amount(heat, left, 1) < Amount(spatial, left, 1) && Amount(heat, right, 0) < Amount(spatial, right, 0),
            "Screened heat changes anchor weights along the surface without bleeding to the adjacent fold");
    }

    private void IsolatedIslands()
    {
        foreach(float modelScale in new[]{1e-20f,1f,1e20f,2e38f})
        {
            using var mirrorRig=new KiwiModelComponent{id="mirror-rig",is_skeleton=true};
            mirrorRig.bones.Add(new Settings{["id"]="left",["mirror_id"]="right",["name"]="Left",["parent"]=-1,
                ["rest"]=new Transform3D(Basis.Identity,new Vector3(-modelScale,0,0)),["length"]=modelScale});
            mirrorRig.bones.Add(new Settings{["id"]="right",["mirror_id"]="left",["name"]="Right",["parent"]=-1,
                ["rest"]=new Transform3D(Basis.Identity,new Vector3(modelScale,0,0)),["length"]=modelScale});
            using var mirrorMesh=new ArrayMesh();using var mirrorArrays=new GArray();mirrorArrays.Resize((int)Mesh.ArrayType.Max);
            mirrorArrays[(int)Mesh.ArrayType.Vertex]=new[]{new Vector3(-modelScale,0,0),new Vector3(-modelScale,modelScale,0),new Vector3(-modelScale,0,modelScale),
                new Vector3(modelScale,0,0),new Vector3(modelScale,modelScale,0),new Vector3(modelScale,0,modelScale)};
            mirrorMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,mirrorArrays);
            using var mirrorBinding=new KiwiRigBinding{source_mesh=mirrorMesh,bone_ids=new[]{"left","right"},
                indices=new(){new int[24]},weights=new(){new[]{1f,0,0,0,1f,0,0,0,1f,0,0,0,1f,0,0,0,1f,0,0,0,1f,0,0,0}}};
            using var mirrorItem=new KiwiModelComponent{id="mirror-mesh",skeleton_id=mirrorRig.id,binding=mirrorBinding};
            using var mirrorWeighting=new RigWeighting();
            using var mirrorPatch=mirrorWeighting.prepare_cleanup(mirrorRig,new GArray{mirrorItem},0,0,0,"Mirror weights");
            var changed=mirrorPatch["after"].AsGodotDictionary();
            Check(changed.Count==3&&changed.Values.All(entry=>
                entry.AsGodotDictionary()["values"].AsGodotDictionary().GetValueOrDefault(1,0).AsDouble()>.999),
                "Weight mirroring distinguishes vertices on tiny and ordinary models");
            ArrayMesh SideMesh(float x)
            {
                var sideMesh=new ArrayMesh();using var sideArrays=new GArray();sideArrays.Resize((int)Mesh.ArrayType.Max);
                sideArrays[(int)Mesh.ArrayType.Vertex]=new[]{new Vector3(x,0,0),new Vector3(x,modelScale,0),new Vector3(x,0,modelScale)};
                sideMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,sideArrays);return sideMesh;
            }
            KiwiRigBinding SideBinding(ArrayMesh sourceMesh)=>new(){source_mesh=sourceMesh,bone_ids=new[]{"left","right"},
                indices=new(){new int[12]},weights=new(){new[]{1f,0,0,0,1f,0,0,0,1f,0,0,0}}};
            using var sourceMesh=SideMesh(-modelScale);using var targetMesh=SideMesh(modelScale);
            using var sourceBinding=SideBinding(sourceMesh);using var targetBinding=SideBinding(targetMesh);
            using var sourceItem=new KiwiModelComponent{id="source",skeleton_id=mirrorRig.id,binding=sourceBinding};
            using var targetItem=new KiwiModelComponent{id="target",skeleton_id=mirrorRig.id,binding=targetBinding};
            using var across=mirrorWeighting.PrepareCleanup(mirrorRig,new GArray{targetItem},0,0,0,"Mirror weights",null,
                mirrorSources:new GArray{sourceItem});
            Check(across["after"].AsGodotDictionary().Count==3,
                "Mirroring finds a separate source component across model scales");
        }
        using(var touchingMesh=new ArrayMesh())
        using(var touchingArrays=new GArray())
        using(var touchingGeometry=new RigGeometry())
        {
            touchingArrays.Resize((int)Mesh.ArrayType.Max);
            touchingArrays[(int)Mesh.ArrayType.Vertex]=new[]{Vector3.Zero,Vector3.Right,Vector3.Up,
                Vector3.Zero,Vector3.Left,Vector3.Down};
            touchingMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,touchingArrays);
            using var topology=touchingGeometry.geometry(touchingMesh,Transform3D.Identity);
            Check(topology["valid"].AsBool()&&topology["groups"].AsGodotArray().Count==2,
                "Separate mesh islands touching at one point remain separate during automatic weighting");
        }
        using(var islandMesh=new ArrayMesh())using(var islandArrays=new GArray())using(var islandRig=new KiwiModelComponent {is_skeleton=true})
        {
            islandArrays.Resize((int)Mesh.ArrayType.Max);
            islandArrays[(int)Mesh.ArrayType.Vertex]=new[] {Vector3.Zero,Vector3.Right,Vector3.Up,
                new Vector3(10,0,0),new Vector3(11,0,0),new Vector3(10,1,0),
                new Vector3(4,0,0),new Vector3(4.1f,0,0),new Vector3(4,.1f,0)};
            islandMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,islandArrays);
            KiwiRigMath.add_bone(islandRig,Vector3.Zero,Vector3.Up,-1,"Left");
            KiwiRigMath.add_bone(islandRig,Vector3.Right*10,Vector3.Right*10+Vector3.Up,-1,"Right");
            foreach(string method in new[] {"Distance","Envelope","Smooth","Geodesic","Heat diffusion"})
            {
                using var weights=KiwiRigWeighting.compute(islandMesh,Bones(islandRig),Transform3D.Identity,method,4,8);
                bool valid=weights!=null;
                if(weights!=null)
                {
                    var ids=weights.indices[0];var values=weights.weights[0];
                    for(int vertex=0;vertex<9;vertex++)
                    {
                        double sum=0;
                        for(int slot=0;slot<4;slot++)
                        {int index=vertex*4+slot;valid &= ids[index]>=0&&ids[index]<2&&float.IsFinite(values[index])&&values[index]>=0;sum+=values[index];}
                        valid &= Math.Abs(sum-1)<1e-5;
                    }
                    valid &= ids[0]==0&&ids[12]==1&&ids[24]==0;
                }
                Check(valid,$"{method} gives disconnected detail islands normalized local influences");
            }
        }
        using var pair = new KiwiModelMesh();
        using var cube = KiwiModelPrimitives.create("Box", new Settings { ["size"] = new Vector3(0.2f, 1, 0.2f) });
        pair.append_mesh(cube, new Transform3D(Basis.Identity, Vector3.Left * 0.3f));
        pair.append_mesh(cube, new Transform3D(Basis.Identity, Vector3.Right * 0.3f));
        using var rig = new KiwiModelComponent { id = ActorData.new_id(), is_skeleton = true };
        foreach (float x in new[] { -0.3f, 0.3f })
            KiwiRigMath.add_bone(rig, new Vector3(x, -0.5f, 0), new Vector3(x, 0.5f, 0), -1, x < 0 ? "part_L" : "part_R");
        using var geometry = pair.render_mesh();
        bool Isolated(KiwiRigBinding value) => Enumerable.Range(0, value.indices.Count).All(surface =>
            Points(value.source_mesh!, surface).Select((point, index) => value.vertex(surface, index).GetValueOrDefault(point.X < 0 ? 0 : 1, 0.0).AsDouble()).All(weight => weight >= 0.999));
        using var smooth = KiwiRigWeighting.compute(geometry, Bones(rig), Transform3D.Identity, "Smooth")!;
        Check(Isolated(smooth) && smooth.validate(rig).Length == 0,
            "Buffered smooth weights remain normalized and isolated across disconnected components");
        using var heat = KiwiRigWeighting.compute(geometry, Bones(rig), Transform3D.Identity, "Heat diffusion")!;
        Check(Isolated(heat) && heat.validate(rig).Length == 0,
            "Buffered heat weights remain normalized and isolated across disconnected components");
        foreach (var bone in rig.bones) bone["radius"] = 0.0001;
        using var envelope = KiwiRigWeighting.compute(geometry, Bones(rig), Transform3D.Identity, "Envelope")!;
        Check(Isolated(envelope), "Vertices outside tiny envelopes use the nearest bone");
        using var eight = KiwiRigWeighting.compute(geometry, Bones(rig), Transform3D.Identity, "Distance", 8)!;
        using var eightMesh = eight.render_mesh();
        Check(eight.validate(rig).Length == 0 && Surface(eightMesh)[Index(Mesh.ArrayType.Bones)].AsInt32Array().Length == Points(eightMesh).Length * 8,
            "Binding supports eight renderer-compatible influences");
        GArray Arrays()
        {
            var result = new GArray();
            result.Resize(Index(Mesh.ArrayType.Max));
            return result;
        }
        using var wire = new ArrayMesh();
        var line = Arrays();
        line[Index(Mesh.ArrayType.Vertex)] = new[] { Vector3.Zero, Vector3.One };
        wire.AddSurfaceFromArrays(Mesh.PrimitiveType.Lines, line);
        Check(KiwiRigWeighting.compute(wire, Bones(rig), Transform3D.Identity) == null, "Soft binding refuses unsupported line geometry");
        int extra = KiwiRigMath.add_bone(rig, Vector3.Right * 3, new Vector3(3, 1, 0), -1, "Unrelated");
        var unrelated = rig.bones[extra];
        var rest = new Transform3D(new Basis(Vector3.Up, 0.7f) * Basis.FromScale(new Vector3(1.4f, 1, 0.8f)), Vector3.Right * 3);
        KiwiRigMath.set_rest(unrelated, rest, false);
        KiwiRigMath.move_joint(rig, 0, true, new Vector3(-0.3f, 0.7f, 0));
        Check(unrelated["rest"].AsTransform3D().IsEqualApprox(rest), "Rest editing preserves unrelated branch scale and roll");
        rig.bones[0]["mirror_id"] = rig.bones[1]["id"];
        rig.bones[1]["mirror_id"] = rig.bones[0]["id"];
        using var session = new KiwiModelSession();
        var part = new KiwiModelComponent { id = ActorData.new_id(), mesh = pair, binding = smooth, skeleton_id = rig.id };
        session.document.components = new() { rig, part };
        session.selected = new() { part.id };
        for (int surface = 0; surface < smooth.indices.Count; surface++)
        {
            var changes = new Settings();
            var vertices = Points(smooth.source_mesh!, surface);
            for (int vertex = 0; vertex < vertices.Length; vertex++)
                if (vertices[vertex].X > 0) changes[vertex] = new Settings { [0] = 1.0 };
            smooth.assign_vertices(surface, changes);
        }
        using var editor = KiwiRigEditor.for_session(session);
        editor.rig_id = rig.id;
        editor.selected_bone = 0;
        editor.cleanup("Mirror weights");
        Check(Isolated(smooth), "Mirroring weights keeps the authored source side and restores opposite influences");
        long guardedWeights = session.document.component(part.id)!.binding!.signature();
        session.begin();
        string blockedCleanup = editor.cleanup("Mirror weights");
        editor._native.fill_region(new Settings { [0] = new[] { 0 } }, .5);
        Check(blockedCleanup.Contains("Finish the current edit") && editor._native.message.Contains("Finish the current edit") &&
            session._gesture.Count > 0 && session.document.component(part.id)!.binding!.signature() == guardedWeights,
            "Weight cleanup and region assignment do not modify or commit an unrelated gesture");
        session.cancel();
        using var mesh = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Relative };
        mesh.AddBlendShape("Expression");
        var attributes = Arrays();
        attributes[Index(Mesh.ArrayType.Vertex)] = new[] { Vector3.Zero, Vector3.Right, Vector3.Up };
        attributes[Index(Mesh.ArrayType.Normal)] = Enumerable.Repeat(Vector3.Forward, 3).ToArray();
        attributes[Index(Mesh.ArrayType.TexUV)] = new[] { Vector2.Zero, Vector2.Right, Vector2.Down };
        attributes[Index(Mesh.ArrayType.TexUV2)] = attributes[Index(Mesh.ArrayType.TexUV)];
        attributes[Index(Mesh.ArrayType.Color)] = new[] { Colors.Red, Colors.Green, Colors.Blue };
        attributes[Index(Mesh.ArrayType.Index)] = new[] { 0, 1, 2 };
        var expression = Arrays();
        expression[Index(Mesh.ArrayType.Vertex)] = new[] { Vector3.Right * 0.1f, Vector3.Up * 0.2f, Vector3.Left * 0.3f };
        expression[Index(Mesh.ArrayType.Normal)] = new Vector3[3];
        for (int surface = 0; surface < 2; surface++)
        {
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, attributes, new Godot.Collections.Array<GArray> { expression });
            mesh.SurfaceSetName(surface, $"Original surface {surface}");
            mesh.SurfaceSetMaterial(surface, new StandardMaterial3D());
        }
        using var preservation = KiwiRigWeighting.compute(mesh, Bones(rig),
            new Transform3D(Basis.FromScale(Vector3.One * 2), new Vector3(3, 1, 2)), "Distance")!;
        using var output = preservation.render_mesh();
        Check(output.GetSurfaceCount() == 2 && output.SurfaceGetName(1) == mesh.SurfaceGetName(1) &&
            output.SurfaceGetMaterial(1) == mesh.SurfaceGetMaterial(1), "Binding preserves surface names and original materials");
        Check(Surface(output)[Index(Mesh.ArrayType.Color)].AsColorArray().SequenceEqual(Surface(mesh)[Index(Mesh.ArrayType.Color)].AsColorArray()) &&
            Surface(output)[Index(Mesh.ArrayType.TexUV2)].AsVector2Array().SequenceEqual(Surface(mesh)[Index(Mesh.ArrayType.TexUV2)].AsVector2Array()),
            "Binding preserves vertex colors and secondary UVs");
        var delta = output.SurfaceGetBlendShapeArrays(0)[0][Index(Mesh.ArrayType.Vertex)].AsVector3Array()[0];
        Check(output.GetBlendShapeCount() == 1 && delta.DistanceTo(Vector3.Right * 0.2f) < 0.0001, "Relative morphs transform as deltas without translation");
        using var flippedTopology = new KiwiModelMesh
        {
            vertices = new[] { Vector3.Zero, Vector3.Right, Vector3.Up },
            faces = new() { new[] { 2, 1, 0 }, new[] { 2, 1, 0 } },
            uv = new() { new[] { Vector2.Down, Vector2.Right, Vector2.Zero }, new[] { Vector2.Down, Vector2.Right, Vector2.Zero } },
            materials = new[] { 0, 1 }
        };
        using var importedShading = new ModelImportedShading();
        using var flippedMorphMesh = importedShading.rebuild(mesh, flippedTopology, false);
        Check(flippedMorphMesh != null && flippedMorphMesh.GetBlendShapeCount() == 1 &&
            Surface(flippedMorphMesh)[Index(Mesh.ArrayType.Normal)].AsVector3Array()[0].Dot(Vector3.Back) > .99f,
            "Flipping an imported morph mesh carries the edited winding into its base normals");
        if (flippedMorphMesh != null)
        {
            var reorderedDelta = flippedMorphMesh.SurfaceGetBlendShapeArrays(0)[0][Index(Mesh.ArrayType.Vertex)].AsVector3Array();
            Check(reorderedDelta.Length == 3 && reorderedDelta[0].DistanceTo(Vector3.Left * .3f) < .0001f &&
                reorderedDelta[2].DistanceTo(Vector3.Right * .1f) < .0001f,
                "Flipping an imported morph mesh reorders target vertex deltas with the edited corners");
        }
        using var changedTopology = new KiwiModelMesh
        {
            vertices = new[] { Vector3.Zero, Vector3.Right, Vector3.Up },
            faces = new() { new[] { 0, 1, 1 }, new[] { 0, 1, 1 } },
            uv = new() { new[] { Vector2.Zero, Vector2.Right, Vector2.Right }, new[] { Vector2.Zero, Vector2.Right, Vector2.Right } },
            materials = new[] { 0, 1 }
        };
        Check(importedShading.rebuild(mesh, changedTopology, false) == null,
            "Imported morph rebuild refuses a topology that cannot be matched exactly");
        using var unwrappedTopology = new KiwiModelMesh
        {
            vertices = new[] { Vector3.Zero, Vector3.Right, Vector3.Up },
            faces = new() { new[] { 0, 1, 2 }, new[] { 0, 1, 2 } },
            uv = new()
            {
                new[] { new Vector2(.2f,.3f), new Vector2(.8f,.25f), new Vector2(.35f,.9f) },
                new[] { new Vector2(.1f,.1f), new Vector2(.9f,.1f), new Vector2(.5f,.95f) }
            },
            materials = new[] { 0, 1 }
        };
        using var unwrappedMorphMesh = importedShading.rebuild(mesh, unwrappedTopology, false, true);
        var unwrappedUv = unwrappedMorphMesh?.SurfaceGetArrays(0)[Index(Mesh.ArrayType.TexUV)].AsVector2Array() ?? Array.Empty<Vector2>();
        var unwrappedTangents = unwrappedMorphMesh?.SurfaceGetArrays(0)[Index(Mesh.ArrayType.Tangent)].AsFloat32Array() ?? Array.Empty<float>();
        var unwrappedDelta = unwrappedMorphMesh?.SurfaceGetBlendShapeArrays(0)[0][Index(Mesh.ArrayType.Vertex)].AsVector3Array() ?? Array.Empty<Vector3>();
        var unwrappedShapeTangents = unwrappedMorphMesh?.SurfaceGetBlendShapeArrays(0)[0][Index(Mesh.ArrayType.Tangent)].AsFloat32Array() ?? Array.Empty<float>();
        Check(unwrappedMorphMesh != null && unwrappedUv.SequenceEqual(unwrappedTopology.uv[0]) &&
            unwrappedTangents.Length == 12 && unwrappedDelta.Length == 3 && unwrappedShapeTangents.Length == 12 &&
            unwrappedDelta[0].DistanceTo(Vector3.Right * .1f) < .0001f,
            "UV unwrap updates imported UVs and tangent bases while preserving blend-shape deltas");
    }

    private void ImportedShapedWeights()
    {
        using var session = new KiwiModelSession();
        string bodyId = session.add("Cylinder", new Settings { ["height"] = 3.0 }).id;
        KiwiModelComponent Body() => session.document.component(bodyId)!;
        using var editor = KiwiRigEditor.for_session(session);
        editor.create("Flexible chain", 3);
        Check(editor.bind("Distance").Length == 0, "A source skin is available for imported shape adoption");
        var rendered = Body().skin_mesh as ArrayMesh;
        if (rendered == null) { Check(false, "The source skin has editable mesh surfaces"); return; }
        ArrayMesh Shaped(float offset)
        {
            var result = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Relative };
            result.AddBlendShape("Expression");
            for (int surface = 0; surface < rendered.GetSurfaceCount(); surface++)
            {
                using var arrays = rendered.SurfaceGetArrays(surface);
                var shape = new GArray(); shape.Resize((int)Mesh.ArrayType.Max);
                int count = arrays[Index(Mesh.ArrayType.Vertex)].AsVector3Array().Length;
                shape[Index(Mesh.ArrayType.Vertex)] = Enumerable.Repeat(Vector3.Right * offset, count).ToArray();
                if (arrays[Index(Mesh.ArrayType.Normal)].VariantType != Variant.Type.Nil)
                    shape[Index(Mesh.ArrayType.Normal)] = arrays[Index(Mesh.ArrayType.Normal)];
                if (arrays[Index(Mesh.ArrayType.Tangent)].VariantType != Variant.Type.Nil)
                    shape[Index(Mesh.ArrayType.Tangent)] = arrays[Index(Mesh.ArrayType.Tangent)];
                result.AddSurfaceFromArrays(rendered.SurfaceGetPrimitiveType(surface), arrays,
                    new Godot.Collections.Array<GArray> { shape }, flags: rendered.SurfaceGetFormat(surface));
            }
            return result;
        }
        using var shaped = Shaped(.1f);
        using var mismatch = Shaped(.2f);
        var originalWeights = shaped.SurfaceGetArrays(0)[Index(Mesh.ArrayType.Weights)].AsFloat32Array();
        Body().binding = null;
        Body().skin_mesh = shaped;
        Body().geometry_source = mismatch;
        Body().geometry_source_hash = GD.Hash(new GArray { Body().mesh!.vertices, Body().mesh.faces,
            Body().mesh.uv, Body().mesh.materials, Body().mesh.corner_colors });
        Check(editor.adopt_imported().Contains("different shape targets") && Body().binding == null && Body().skin_mesh == shaped,
            "Adoption rejects different imported shape targets without modifying the skin");
        Body().geometry_source = (ArrayMesh)shaped.Duplicate(true);
        string error = editor.adopt_imported();
        var adopted = Body();
        Check(error.Length == 0 && adopted.binding != null && adopted.geometry_source == adopted.binding.source_mesh &&
            adopted.binding.weights[0].SequenceEqual(originalWeights) && adopted.skin_mesh is ArrayMesh rebuilt &&
            rebuilt.GetBlendShapeCount() == 1 && rebuilt.GetBlendShapeName(0).ToString() == "Expression",
            "Canonical imported shape skins retain their targets and original editable weights: " + error);
        if(error.Length==0&&adopted.mesh is { } editable&&editable.faces.Count>0)
        {
            session.select(bodyId);session.mode="Edge";
            var face=editable.faces[0];var edges=ModelGeometryOperations.Edges(editable.faces.ToArray());
            int Find(int a,int b)=>edges.FindIndex(edge=>edge.A==Math.Min(a,b)&&edge.B==Math.Max(a,b));
            session.elements=new[]{Find(face[0],face[1]),Find(face[1],face[2])};
            string connectError=session.edit_mesh("Connect edges");
            Check(connectError.Length==0&&Body().binding!=null&&Body().geometry_source is ArrayMesh connected&&
                connected.GetBlendShapeCount()==1&&Body().binding!.validate(editor.rig()!).Length==0,
                "Connecting edges retains the imported skin weights and blend shape: "+connectError);
            if(connectError.Length==0){session.undo();Check(Body().binding!=null&&Body().geometry_source is ArrayMesh restored&&restored.GetBlendShapeCount()==1,
                "Undo restores the imported shaped skin after connecting edges");}
        }
    }

    private void ImportedWeldAveragesWeights()
    {
        using var session=new KiwiModelSession();
        var item=session.add("Plane");string id=item.id;
        var topology=new ModelGeometryOperations.Topology();
        topology.Points.AddRange(new[] { Vector3.Zero,Vector3.Right,Vector3.Up,new Vector3(.01f,0,0),Vector3.Left,Vector3.Down });
        topology.AddFace(new[] { 0,1,2 });topology.AddFace(new[] { 3,4,5 });
        item.mesh=(KiwiModelMesh)topology.Build();
        using var render=item.mesh.render_mesh(new Godot.Collections.Array<Material>());
        using var arrays=render.SurfaceGetArrays(0);
        var points=arrays[Index(Mesh.ArrayType.Vertex)].AsVector3Array();
        using var source=new ArrayMesh { BlendShapeMode=Mesh.BlendShapeMode.Normalized };
        source.AddBlendShape("Expression");
        var shape=new GArray();shape.Resize((int)Mesh.ArrayType.Max);
        shape[Index(Mesh.ArrayType.Vertex)]=points.Select(point=>point+Vector3.Back*(point.X>.005f?.4f:.2f)).ToArray();
        foreach(var channel in new[] { Mesh.ArrayType.Normal,Mesh.ArrayType.Tangent })
            if(arrays[Index(channel)].VariantType!=Variant.Type.Nil)shape[Index(channel)]=arrays[Index(channel)];
        source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<GArray> { shape });
        item.geometry_source=source;
        item.geometry_source_hash=GD.Hash(new GArray { item.mesh.vertices,item.mesh.faces,item.mesh.uv,item.mesh.materials,item.mesh.corner_colors });
        using var editor=KiwiRigEditor.for_session(session);editor.create("Flexible chain",2);
        string bindError=editor.bind("Distance");
        if(bindError.Length>0){Check(false,"Bind shaped weld source: "+bindError);return;}
        var binding=session.document.component(id)!.binding!;int stride=binding.influence_count;
        using(var donorArrays=binding.source_mesh!.SurfaceGetArrays(0))
        {
            var donorPoints=donorArrays[Index(Mesh.ArrayType.Vertex)].AsVector3Array();
            var ids=binding.indices[0];var weights=binding.weights[0];
            for(int vertex=0;vertex<donorPoints.Length;vertex++)
            {
                for(int slot=0;slot<stride;slot++){ids[vertex*stride+slot]=0;weights[vertex*stride+slot]=0;}
                ids[vertex*stride]=donorPoints[vertex].X>.005f?1:0;weights[vertex*stride]=1;
            }
            binding.indices[0]=ids;binding.weights[0]=weights;
        }
        session.select(id);session.mode="Object";
        string error=session.edit_mesh("Weld",.02);var welded=session.document.component(id);
        Check(error.Length==0&&welded?.binding!=null&&welded.geometry_source is ArrayMesh result&&result.GetBlendShapeCount()==1,
            "Weld averages different weights on imported shaped skin: "+error);
        if(error.Length!=0||welded?.binding==null)return;
        using(var output=welded.binding.source_mesh!.SurfaceGetArrays(0))
        {
            var outputPoints=output[Index(Mesh.ArrayType.Vertex)].AsVector3Array();int found=0;bool correct=true;
            for(int vertex=0;vertex<outputPoints.Length;vertex++)if(outputPoints[vertex].IsEqualApprox(Vector3.Zero))
            {
                float first=0,second=0;found++;
                for(int slot=0;slot<stride;slot++)
                {int index=vertex*stride+slot;int bone=welded.binding.indices[0][index];float value=welded.binding.weights[0][index];if(bone==0)first+=value;if(bone==1)second+=value;}
                correct &= Mathf.IsEqualApprox(first,.5f)&&Mathf.IsEqualApprox(second,.5f);
            }
            Check(found>=2&&correct,"Every welded skin corner receives the same averaged weights");
        }
        session.undo();Check(session.document.component(id)?.mesh?.vertices.Length==topology.Points.Count,
            "Undo restores the imported skin before welding");
        session.redo();var redone=session.document.component(id);
        Check(redone?.binding!=null&&redone.mesh!=null&&redone.mesh.vertices.Length<topology.Points.Count,
            "Redo restores the welded imported skin");
    }

    private void ImportedBridgeWeights()
    {
        using var session = new KiwiModelSession();
        var item = session.add("Plane"); string id = item.id;
        var topology = new ModelGeometryOperations.Topology();
        foreach(float x in new[] { -2f, 1f })
        {
            int start=topology.Points.Count;
            topology.Points.AddRange(new[] { new Vector3(x,0,0),new Vector3(x+1,0,0),
                new Vector3(x+1,0,1),new Vector3(x,0,1) });
            topology.AddFace(new[] { start,start+1,start+2,start+3 });
        }
        item.mesh=(KiwiModelMesh)topology.Build();
        using var source=new ArrayMesh { BlendShapeMode=Mesh.BlendShapeMode.Normalized };
        source.AddBlendShape("Expression");
        var arrays=new GArray(); arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[Index(Mesh.ArrayType.Vertex)]=topology.Points.ToArray();
        arrays[Index(Mesh.ArrayType.Index)]=new[] { 0,1,2,0,2,3,4,5,6,4,6,7 };
        var shape=new GArray();shape.Resize((int)Mesh.ArrayType.Max);
        shape[Index(Mesh.ArrayType.Vertex)]=topology.Points.Select(point=>point+Vector3.Up*.2f).ToArray();
        source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<GArray> { shape });
        item.geometry_source=source;
        item.geometry_source_hash=GD.Hash(new GArray { item.mesh.vertices,item.mesh.faces,item.mesh.uv,item.mesh.materials,item.mesh.corner_colors });
        using var editor=KiwiRigEditor.for_session(session);editor.create("Flexible chain",2);
        string bindError=editor.bind("Distance");
        if(bindError.Length>0){Check(false,"Bind imported shaped bridge source: "+bindError);return;}
        session.select(id);session.mode="Edge";
        var edges=ModelGeometryOperations.Edges(topology.Faces.ToArray());
        int Edge(int a,int b)=>edges.FindIndex(edge=>edge.A==a&&edge.B==b);
        session.elements=new[] { Edge(1,2),Edge(4,7) };
        string error=session.edit_mesh("Bridge edges");var bridged=session.document.component(id);
        Check(error.Length==0&&bridged?.mesh?.faces.Count==3&&bridged.binding!=null&&bridged.skin_mesh!=null&&
            bridged.geometry_source is ArrayMesh shaped&&shaped.GetBlendShapeCount()==1,
            "Bridge keeps imported shape targets and a working soft skin: "+error);
        if(error.Length==0)
        {
            session.undo();var restored=session.document.component(id);
            Check(restored?.mesh?.faces.Count==2&&restored.binding!=null&&restored.geometry_source is ArrayMesh before&&before.GetBlendShapeCount()==1,
                "Undo restores the imported shaped skin before bridging");
            session.redo();var redone=session.document.component(id);
            Check(redone?.mesh?.faces.Count==3&&redone.binding!=null&&redone.skin_mesh!=null,
                "Redo restores the bridged shaped skin");
        }
    }

    private void ImportedWeights()
    {
        using var session = new KiwiModelSession();
        string bodyId = session.add("Cylinder", new Settings { ["height"] = 3.0 }).id;
        KiwiModelComponent Body() => session.document.component(bodyId)!;
        using var editor = KiwiRigEditor.for_session(session);
        string rigId = editor.create("Flexible chain", 3)!.id;
        editor.bind("Distance");
        var original = Surface(Body().skin_mesh!)[Index(Mesh.ArrayType.Weights)].AsFloat32Array();
        // Recreate the editable source metadata supplied by the importer.
        var importedTopology=Body().mesh!;
        Body().geometry_source=Body().skin_mesh;
        using(var hashInputs=new GArray{importedTopology.vertices,importedTopology.faces,importedTopology.uv,importedTopology.materials,importedTopology.corner_colors})
            Body().geometry_source_hash=GD.Hash(hashInputs);
        Body().binding = null;
        Check(!editor.can_edit_rest(), "Rest editing is blocked for a skin with unadopted binding");
        var protectedRig = session.document.component(rigId)!;
        editor.selected_bone = 1;
        bool wasConnected = protectedRig.bones[1].GetValueOrDefault("connected", false).AsBool();
        protectedRig.bones[1]["connected"] = true;
        editor._native.disconnect_joint();
        Check(protectedRig.bones[1]["connected"].AsBool(),
            "Disconnecting a joint respects the unadopted skin edit restriction");
        protectedRig.bones[1]["connected"] = wasConnected;
        var originalSkinMesh = Body().skin_mesh!;
        using (var importer = new RigBindingImport())
        {
            var rig = session.document.component(rigId)!;
            var bone = rig.bones[0];
            var boneId = bone["id"];
            bone.Remove("id");
            using var missingId = importer.prepare_import(session.document, rig, new GArray { Body() });
            Check(missingId["message"].AsString().Contains("bone IDs") && Body().binding == null && Body().skin_mesh == originalSkinMesh,
                "Adopting imported weights rejects missing bone identity and retains the original skin");
            using var weighting = new RigWeighting();
            using var rawBones = rig.Get("bones").AsGodotArray();
            var missingWeight = weighting.compute(originalSkinMesh, rawBones, Transform3D.Identity, "Distance", 4, 8, null);
            Check(missingWeight == null && weighting.LastError.Contains("bone identities", StringComparison.Ordinal),
                "Weight generation reports a missing bone identity instead of indexing an absent field");
            bone["id"] = boneId;
        }
        using (var malformed = new ArrayMesh())
        {
            bool replaced = false;
            for (int surface = 0; surface < originalSkinMesh.GetSurfaceCount(); surface++)
            {
                var data = originalSkinMesh.SurfaceGetArrays(surface).Duplicate(true);
                int[] slots = data[Index(Mesh.ArrayType.Bones)].AsInt32Array();
                float[] weights = data[Index(Mesh.ArrayType.Weights)].AsFloat32Array();
                for (int i = 0; i < slots.Length; i++) if (!replaced && weights[i] > 0) { slots[i] = 99; replaced = true; }
                data[Index(Mesh.ArrayType.Bones)] = slots;
                var flags = originalSkinMesh is ArrayMesh array ? array.SurfaceGetFormat(surface) : 0;
                malformed.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, data, flags: flags);
            }
            Body().skin_mesh = malformed;
            Check(replaced && editor.adopt_imported().Length > 0 && Body().binding == null && Body().skin_mesh == malformed,
                "Imported weights with a missing bind slot are refused without changing the skin");
            Body().skin_mesh = originalSkinMesh;
        }
        string adopted=editor.adopt_imported();
        Check(adopted.Length == 0 && Body().binding!=null && Body().binding!.weights[0].SequenceEqual(original), "Canonical imported weights are editable without changing authored values: "+adopted);
        if(adopted.Length!=0||Body().binding==null)return;
        session.undo();
        Body().skin = (Skin)Body().skin!.Duplicate();
        Body().skin!.SetBindPose(0, new Transform3D(Basis.Identity, Vector3.Right * 7));
        Check(editor.adopt_imported().Length > 0 && Body().binding == null, "Noncanonical inverse binds are preserved and refused for editing");
        Body().skin!.SetBindPose(0, KiwiRigMath.globals(Bones(editor.rig()!))[0].AffineInverse());
        string readopted=editor.adopt_imported();
        Check(readopted.Length==0&&Body().binding!=null,"Corrected inverse binds can be adopted: "+readopted);
        if(readopted.Length!=0||Body().binding==null)return;
        var binding = Body().binding!;
        binding.locked_bones = binding.locked_bones.Append(binding.bone_ids[0]).ToArray();
        double locked = binding.vertex(0, 0).GetValueOrDefault(0, 0.0).AsDouble();
        Check(editor.bind("Envelope").Length == 0 && Mathf.IsEqualApprox(Body().binding!.vertex(0, 0).GetValueOrDefault(0, 0.0).AsDouble(), locked),
            "Rebinding preserves locked weights");
        var lockedBinding = Body().binding!;
        var unrelatedTransfer = lockedBinding.copy_binding();
        Check(unrelatedTransfer.signature() == lockedBinding.signature(),
            "Copying a binding preserves its transfer provenance");
        unrelatedTransfer.source_mesh = new ArrayMesh();
        unrelatedTransfer.transfer_preserves_locked_channels = true;
        unrelatedTransfer.transfer_source_signature = lockedBinding.signature() + 1;
        using (var installer = new RigBindingWeights())
        {
            var proposed = new Godot.Collections.Dictionary { [bodyId] = unrelatedTransfer };
            Check(installer.prepare_install(session.document, editor.rig()!, proposed).Contains("source-weight transfer") &&
                Body().binding == lockedBinding,
                "Weights from another donor cannot claim to preserve a target mesh's locked channels");
            var rigid = lockedBinding.copy_binding();
            rigid.rigid_bone_id = lockedBinding.bone_ids[0];
            proposed[bodyId] = rigid;
            Check(installer.prepare_install(session.document, editor.rig()!, proposed).Contains("Unlock") &&
                Body().binding == lockedBinding,
                "Rigid attachment cannot silently discard a skin's locked weights");
            proposed.Clear();proposed["missing-mesh"]=rigid;
            Check(installer.prepare_install(session.document,editor.rig()!,proposed).Contains("no longer available") && Body().binding==lockedBinding,
                "A missing target rejects an entire generated weight installation");
            proposed.Clear();proposed[bodyId]=default(Variant);
            Check(installer.prepare_install(session.document,editor.rig()!,proposed).Contains("no longer available") && Body().binding==lockedBinding,
                "A missing generated binding is rejected without altering the mesh");
            var invalidBinding=new Node();proposed[bodyId]=invalidBinding;
            Check(installer.prepare_install(session.document,editor.rig()!,proposed).Contains("no longer available") && Body().binding==lockedBinding,
                "An object that is not a binding is rejected without altering the mesh");
            proposed.Clear();invalidBinding.Free();
            var untouched=lockedBinding.copy_binding();untouched.locked_bones=Array.Empty<string>();
            proposed.Clear();proposed[bodyId]=untouched;proposed["missing-mesh"]=rigid;
            Check(installer.prepare_install(session.document,editor.rig()!,proposed).Contains("no longer available") && untouched.locked_bones.Length==0,
                "A stale target rejects the batch before other generated candidates are modified");
        }
        session.select(rigId);
        int history = session._undo.Count;
        Check(session.delete_selected().Length > 0 && session._undo.Count == history && session.document.validate().Length == 0,
            "Deleting an armature with dependent meshes is refused without an undo entry");
        session.select(bodyId);
        long signature = Body().binding!.signature();
        // Weighted subdivision is now supported. Deleting every face would
        // destroy the entire skin (including its locked weights) and is not.
        int originalFaces=Body().mesh!.faces.Count;
        session.mode="Face";session.elements=Enumerable.Range(0,originalFaces).ToArray();
        int protectedHistory=session._undo.Count;
        string deletion=session.edit_mesh("Delete");
        Check(deletion.Length>0&&Body().mesh!.faces.Count==originalFaces&&Body().binding!.signature()==signature&&session._undo.Count==protectedHistory,
            "Unsafe topology edits preserve weighted geometry: "+deletion);
        session.mode="Object";session.elements=Array.Empty<int>();
        string name = editor.rig()!.bones[editor.selected_bone]["name"].AsString();
        editor.rename("Invalid/bone");
        Check(editor.rig()!.bones[editor.selected_bone]["name"].AsString() == name, "Invalid bone names are refused");
    }
}
