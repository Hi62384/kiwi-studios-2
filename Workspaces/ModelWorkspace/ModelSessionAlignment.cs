using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class ModelSessionEdits
{
    internal enum Alignment { Center, MinimumFace, MaximumFace, PlaceBefore, PlaceAfter, Orientation, Dimensions, WorldDimensions, Distribute, EqualGaps, Between }

    internal static Basis MatchOrientation(Basis subject, Basis reference)
    {
        static Basis RotationFrame(Basis value)
        {
            var frame = value.Orthonormalized();
            // Keep reflections in the component's scale rather than passing
            // an improper basis to quaternion conversion or changing its handedness.
            return frame.Determinant() < 0 ? new Basis(-frame.X, frame.Y, frame.Z) : frame;
        }
        var original = RotationFrame(subject);
        var target = RotationFrame(reference);
        return target * original.Transposed() * subject;
    }

    // Match axis-aligned world bounds by scaling the existing local basis
    // columns. Solve for the smallest change from unit scale; a singular
    // projection (for example a 45-degree square) is allowed when the target
    // is still reachable. Reject negative or inaccurate solutions.
    internal static bool TryMatchWorldDimensions(Basis basis, Vector3 localSize, Vector3 targetSize, out Basis result)
    {
        result=basis;
        if(!basis.IsFinite()||!localSize.IsFinite()||!targetSize.IsFinite()||
           localSize.X<0||localSize.Y<0||localSize.Z<0||targetSize.X<0||targetSize.Y<0||targetSize.Z<0)return false;
        var columns=new[]{basis.X,basis.Y,basis.Z};var matrix=new double[3,3];double scale=0;
        for(int row=0;row<3;row++)for(int col=0;col<3;col++)
        {matrix[row,col]=Math.Abs((double)columns[col][row])*localSize[col];scale=Math.Max(scale,matrix[row,col]);}
        for(int row=0;row<3;row++)scale=Math.Max(scale,targetSize[row]);
        if(!double.IsFinite(scale)||scale<=0)return false;
        for(int row=0;row<3;row++)for(int col=0;col<3;col++)matrix[row,col]/=scale;
        for(int row=0;row<3;row++)if(targetSize[row]==0&&
            Math.Max(matrix[row,0],Math.Max(matrix[row,1],matrix[row,2]))>1e-7)return false;
        double matrixScale=0;
        for(int row=0;row<3;row++)for(int col=0;col<3;col++)matrixScale=Math.Max(matrixScale,matrix[row,col]);
        if(matrixScale<=0)return false;
        double regularization=Math.Max(matrixScale*matrixScale*1e-12,1e-300);
        double[]? best=null;double bestCost=double.PositiveInfinity;
        // Enumerate the three possible lower-bound constraints. This finds a
        // positive solution even when the unconstrained least-change solution
        // would make one axis negative on a rank-deficient projection.
        for(int fixedMask=0;fixedMask<8;fixedMask++)
        {
            var ratio=new double[3];for(int col=0;col<3;col++)ratio[col]=(fixedMask&(1<<col))!=0?1e-12:1;
            var system=new double[3,4];
            for(int row=0;row<3;row++)
            {
                for(int col=0;col<3;col++)
                {
                    for(int k=0;k<3;k++)if((fixedMask&(1<<k))==0)system[row,col]+=matrix[row,k]*matrix[col,k];
                    if(row==col)system[row,col]+=regularization;
                }
                system[row,3]=targetSize[row]/scale;
                for(int k=0;k<3;k++)system[row,3]-=matrix[row,k]*ratio[k];
            }
            bool valid=true;
            for(int col=0;col<3;col++)
            {
                int pivot=col;for(int row=col+1;row<3;row++)if(Math.Abs(system[row,col])>Math.Abs(system[pivot,col]))pivot=row;
                if(!double.IsFinite(system[pivot,col])||Math.Abs(system[pivot,col])<1e-300){valid=false;break;}
                if(pivot!=col)for(int k=col;k<4;k++)(system[col,k],system[pivot,k])=(system[pivot,k],system[col,k]);
                double divisor=system[col,col];for(int k=col;k<4;k++)system[col,k]/=divisor;
                for(int row=0;row<3;row++)if(row!=col){double factor=system[row,col];for(int k=col;k<4;k++)system[row,k]-=factor*system[col,k];}
            }
            if(!valid)continue;
            double cost=0;
            for(int col=0;col<3;col++)
            {
                if((fixedMask&(1<<col))==0)for(int row=0;row<3;row++)ratio[col]+=matrix[row,col]*system[row,3];
                if(!double.IsFinite(ratio[col])||ratio[col]<=0||ratio[col]>float.MaxValue){valid=false;break;}
                cost+=(ratio[col]-1)*(ratio[col]-1);
            }
            if(!valid||cost>=bestCost)continue;
            for(int row=0;row<3;row++)
            {
                double actual=0;for(int col=0;col<3;col++)actual+=matrix[row,col]*ratio[col];
                if(Math.Abs(actual-targetSize[row]/scale)>1e-5){valid=false;break;}
            }
            if(valid){best=ratio;bestCost=cost;}
        }
        if(best==null)return false;
        result=new Basis(basis.X*(float)best[0],basis.Y*(float)best[1],basis.Z*(float)best[2]);
        return result.IsFinite()&&Math.Abs(result.Determinant())>0;
    }

    private static Aabb ProjectBounds(Vector3[] points, Transform3D transform)
    {
        if(points.Length==0)return new Aabb(transform.Origin,Vector3.Zero);
        var bounds=new Aabb(transform*points[0],Vector3.Zero);
        for(int index=1;index<points.Length;index++)bounds=bounds.Expand(transform*points[index]);
        return bounds;
    }

    private readonly record struct AlignmentSubject(Resource Component, Transform3D World, Transform3D Parent,
        Aabb Bounds, Vector3[] Points, Aabb WorldBounds)
    {
        internal Vector3 Center => WorldBounds.GetCenter();
        internal Vector3 Dimensions => Bounds.Size * new Vector3(World.Basis.X.Length(), World.Basis.Y.Length(), World.Basis.Z.Length());
        internal float Extent(int axis) => .5f * WorldBounds.Size[axis];
        internal Vector3 CenterOffset(Basis basis) => ProjectBounds(Points,new Transform3D(basis,Vector3.Zero)).GetCenter();
    }

    public string complete_rigid_object_transforms(RefCounted owner,Resource sourceDocument)
    {
        if(owner is not KiwiModelSession session)return "The modeling session is unavailable.";
        var current=ModelDocumentOperations.Lookup(session.document);var previous=ModelDocumentOperations.Lookup(sourceDocument);
        var updates=new Dictionary<Resource,KiwiRigBinding>();var restCache=new Dictionary<string,Transform3D[]>(StringComparer.Ordinal);
        string Fail(string message)
        {
            foreach(var update in updates.Values)update.Dispose();
            return message;
        }
        foreach(var pair in current)
        {
            var item=pair.Value;if(item.Get("binding").As<KiwiRigBinding>() is not { } binding||!previous.TryGetValue(pair.Key,out var oldItem))continue;
            void RestoreOriginalOffset()
            {
                if(binding.rigid_bone_id.Length==0||oldItem.Get("binding").As<KiwiRigBinding>() is not { } original)return;
                if(binding.mesh_to_rig.IsEqualApprox(original.mesh_to_rig)&&binding.attachment_offset.IsEqualApprox(original.attachment_offset))return;
                var restored=binding.copy_binding();restored.mesh_to_rig=original.mesh_to_rig;
                restored.attachment_offset=original.attachment_offset;restored.revision++;updates[item]=restored;
            }
            string rigId=item.Get("skeleton_id").AsString();
            var world=ModelDocumentOperations.WorldTransform(current,item);var oldWorld=ModelDocumentOperations.WorldTransform(previous,oldItem);
            // A rig moving by itself must carry its attachments; it must not rewrite
            // their offsets merely because their document transforms stayed put.
            if(world.Equals(oldWorld)){RestoreOriginalOffset();continue;}
            if(!current.TryGetValue(rigId,out var rig)||!previous.TryGetValue(rigId,out var oldRig))
                return Fail("A bound armature is unavailable.");
            var rigWorld=ModelDocumentOperations.WorldTransform(current,rig);var oldRigWorld=ModelDocumentOperations.WorldTransform(previous,oldRig);
            if(!RigBindingGeometry.ValidTransform(rigWorld)||!RigBindingGeometry.ValidTransform(oldRigWorld))return Fail("A bound armature has an invalid transform.");
            var relative=rigWorld.AffineInverse()*world;
            var oldRelative=oldRigWorld.AffineInverse()*oldWorld;
            // Preserve small deliberate attachment edits when the rig itself
            // did not move. Approximate comparison is still useful when both
            // transforms moved together and matrix inversion adds roundoff.
            if(rigWorld.Equals(oldRigWorld)?relative.Equals(oldRelative):relative.IsEqualApprox(oldRelative))
            {RestoreOriginalOffset();continue;}
            if(binding.rigid_bone_id.Length==0)return Fail("Move the armature with its soft-bound mesh, or detach the mesh before changing its rest transform.");
            var bones=rig.Get("bones").AsGodotArray();int boneIndex=-1;
            for(int index=0;index<bones.Count;index++)if(bones[index].AsGodotDictionary().GetValueOrDefault("id","").AsString()==binding.rigid_bone_id){boneIndex=index;break;}
            if(boneIndex<0)return Fail("A rigid attachment's bone is unavailable.");
            if(!restCache.TryGetValue(rigId,out var rest))
            {using var math=new RigMath();rest=math.globals(bones,false).ToArray();restCache[rigId]=rest;}
            if((uint)boneIndex>=(uint)rest.Length||!RigBindingGeometry.ValidTransform(rest[boneIndex])||!relative.IsFinite())return Fail("A rigid attachment has an invalid transform.");
            var updated=binding.copy_binding();updated.mesh_to_rig=relative;updated.attachment_offset=rest[boneIndex].AffineInverse()*relative;updated.revision++;
            updates[item]=updated;
        }
        foreach(var pair in updates)pair.Key.Set("binding",pair.Value);
        return "";
    }

    internal string AlignComponents(KiwiModelSession owner, Alignment operation, int axis)
    {
        // Ending a pending source preview can restore an earlier document.
        // Resolve the selection only after that restoration; otherwise the
        // action would mutate detached component references.
        if(owner._pending_source_valid())owner._invoke_pending_source_cancel();
        if(owner._pending_source_valid())return "Finish the pending source edit before aligning components.";
        if(owner._gesture.Count>0)return "Finish the current edit before aligning components.";
        if (owner.mode != "Object" || owner.primary() is not { } primary)
            return "Select components in Object mode.";
        var lookup = ModelDocumentOperations.Lookup(owner.document);
        string referenceId = primary.id;
        var selected = owner.selected.ToArray();
        if (operation == Alignment.Between && selected.Length != 3)
            return "Select the two endpoints, then the component to place between them.";
        bool distributing = operation is Alignment.Distribute or Alignment.EqualGaps;
        if (selected.Length < (distributing ? 3 : 2))
            return distributing ? "Select at least three components to distribute." : "Select at least two components to align.";
        if (selected.Any(id => !lookup.TryGetValue(id, out var item) || !ModelDocumentOperations.Accessible(lookup, item, true)))
            return "Choose visible, unlocked components.";
        if (!distributing && selected.Any(id => ModelDocumentOperations.Descendant(lookup, referenceId, id)))
            return "Choose an alignment reference outside the selected components' child hierarchies.";

        var children=new Dictionary<string,List<Resource>>(StringComparer.Ordinal);
        foreach(var component in lookup.Values)
        {
            string parentId=Text(component,"parent_id");
            if(parentId.Length==0)continue;
            if(!children.TryGetValue(parentId,out var list))children[parentId]=list=new List<Resource>();
            list.Add(component);
        }
        AlignmentSubject Inspect(Resource item)
        {
            var world = ModelDocumentOperations.WorldTransform(lookup, item);
            var parent = lookup.TryGetValue(Text(item, "parent_id"), out var ancestor)
                ? ModelDocumentOperations.WorldTransform(lookup, ancestor) : Transform3D.Identity;
            var points=new List<Vector3>();var visited=new HashSet<string>(StringComparer.Ordinal);
            var pending=new Stack<(Resource Item,Transform3D Relative)>();pending.Push((item,Transform3D.Identity));
            while(pending.Count>0)
            {
                var (part,relative)=pending.Pop();string id=Text(part,"id");
                if(!visited.Add(id)||!part.Get("visible").AsBool())continue;
                Aabb? partBounds=null;
                if(part.Get("mesh").As<Resource>() is { } mesh && mesh.Get("vertices").AsVector3Array().Length != 0)
                    partBounds=_meshes.bounds(mesh);
                else if(part.Get("geometry_source").As<Mesh>() is { } imported && GodotObject.IsInstanceValid(imported))
                    partBounds=imported.GetAabb();
                else if(part.Get("skin_mesh").As<Mesh>() is { } skinned && GodotObject.IsInstanceValid(skinned))
                    partBounds=skinned.GetAabb();
                if(partBounds is { } geometry)
                    for(int corner=0;corner<8;corner++)points.Add(relative*geometry.GetEndpoint(corner));
                if(children.TryGetValue(id,out var nested))foreach(var child in nested)
                    pending.Push((child,relative*child.Get("transform").AsTransform3D()));
            }
            if(points.Count==0)points.Add(item.Get("pivot").AsVector3());
            var corners=points.ToArray();var bounds=ProjectBounds(corners,Transform3D.Identity);
            return new AlignmentSubject(item,world,parent,bounds,corners,ProjectBounds(corners,world));
        }

        var reference = Inspect(primary);
        var roots = Roots(lookup, selected);
        var subjects = roots.Select(id => Inspect(lookup[id])).ToArray();
        if (subjects.Length < (distributing || operation == Alignment.Between ? 3 : 2))
            return "Select more components from separate hierarchies.";
        if ((operation is Alignment.Dimensions or Alignment.WorldDimensions) && subjects.Any(subject =>
            subject.Bounds.Size.X <= 0 && subject.Bounds.Size.Y <= 0 && subject.Bounds.Size.Z <= 0))
            return "Dimension matching requires components with mesh geometry.";
        foreach (var subject in subjects)
            if (!subject.World.IsFinite() || !RigBindingGeometry.ValidTransform(subject.Parent) ||
                !subject.Bounds.Position.IsFinite() || !subject.Bounds.Size.IsFinite() ||
                !subject.WorldBounds.Position.IsFinite() || !subject.WorldBounds.Size.IsFinite())
                return "One of the components has invalid bounds or a parent transform.";

        axis = Mathf.Clamp(axis, -1, 2);
        var changes = new List<(Resource Component, Transform3D Local)>();
        bool invalidResult = false;
        void Add(AlignmentSubject subject, Transform3D world)
        {
            if (!world.IsFinite()) { invalidResult = true; return; }
            if (!world.Equals(subject.World))
            {
                var local = subject.Parent.AffineInverse() * world;
                if (!local.IsFinite()) { invalidResult = true; return; }
                changes.Add((subject.Component, local));
            }
        }
        if (operation == Alignment.Between)
        {
            var endpoints = subjects.Where(subject => subject.Component != primary).ToArray();
            Vector3 center = endpoints[0].Center.Lerp(endpoints[1].Center, .5f);
            Add(reference, new Transform3D(reference.World.Basis, reference.World.Origin + center - reference.Center));
        }
        else if (distributing)
        {
            axis = Math.Max(0, axis);
            var sorted = subjects.OrderBy(subject => subject.Center[axis]).ToArray();
            float first = sorted[0].Center[axis], last = sorted[^1].Center[axis];
            float nextEdge=first+sorted[0].Extent(axis);
            float gap=0;
            if(operation==Alignment.EqualGaps)
            {
                float used=sorted.Sum(subject=>2*subject.Extent(axis));
                float span=last+sorted[^1].Extent(axis)-(first-sorted[0].Extent(axis));
                gap=(span-used)/(sorted.Length-1);
                if(!float.IsFinite(gap))return "Cannot distribute components with invalid dimensions.";
                if(gap<0)return "There is not enough space between the outer components for equal non-overlapping gaps.";
            }
            for (int index = 1; index < sorted.Length - 1; index++)
            {
                var subject = sorted[index];
                var origin = subject.World.Origin;
                float target=operation==Alignment.EqualGaps
                    ? nextEdge+gap+subject.Extent(axis)
                    : Mathf.Lerp(first,last,index/(float)(sorted.Length-1));
                origin[axis] += target - subject.Center[axis];
                Add(subject, new Transform3D(subject.World.Basis, origin));
                if(operation==Alignment.EqualGaps)nextEdge=target+subject.Extent(axis);
            }
        }
        else foreach (var subject in subjects)
        {
            if (subject.Component == primary) continue;
            var basis = subject.World.Basis;
            var center = subject.Center;
            switch (operation)
            {
                case Alignment.Center:
                    if (axis < 0) center = reference.Center;
                    else center[axis] = reference.Center[axis];
                    break;
                case Alignment.MinimumFace:
                case Alignment.MaximumFace:
                    int alignmentAxis=Math.Max(0,axis);
                    float direction=operation==Alignment.MinimumFace?-1f:1f;
                    center[alignmentAxis]=reference.Center[alignmentAxis]+direction*(reference.Extent(alignmentAxis)-subject.Extent(alignmentAxis));
                    break;
                case Alignment.PlaceBefore:
                case Alignment.PlaceAfter:
                    int placementAxis=Math.Max(0,axis);
                    float side=operation==Alignment.PlaceBefore?-1f:1f;
                    center[placementAxis]=reference.Center[placementAxis]+side*(reference.Extent(placementAxis)+subject.Extent(placementAxis));
                    break;
                case Alignment.Orientation:
                    if (!RigBindingGeometry.ValidTransform(subject.World) || !RigBindingGeometry.ValidTransform(reference.World))
                        return "Orientation matching requires nonzero component scale.";
                    basis = MatchOrientation(basis, reference.World.Basis);
                    break;
                case Alignment.Dimensions:
                    Vector3 from = subject.Dimensions, to = reference.Dimensions;
                    Vector3 ratio = Vector3.One;
                    for (int dimension = 0; dimension < 3; dimension++)
                    {
                        if (!float.IsFinite(from[dimension]) || !float.IsFinite(to[dimension]) ||
                            from[dimension] < 0 || to[dimension] < 0)
                            return "Dimension matching requires finite component dimensions.";
                        // Matching two flat axes needs no scale change. Scaling
                        // cannot turn a flat axis into a non-flat one (or vice versa)
                        // without creating a singular transform.
                        if (from[dimension] == 0 && to[dimension] == 0) continue;
                        if (from[dimension] == 0 || to[dimension] == 0)
                            return "Cannot match a flat dimension to a non-flat dimension by scaling.";
                        ratio[dimension] = to[dimension] / from[dimension];
                        if (!float.IsFinite(ratio[dimension]) || ratio[dimension] <= 0)
                            return "The requested dimension change is too large to represent.";
                    }
                    basis = new Basis(basis.X * ratio.X, basis.Y * ratio.Y, basis.Z * ratio.Z);
                    break;
                case Alignment.WorldDimensions:
                    var worldSize = new Vector3(reference.Extent(0)*2,reference.Extent(1)*2,reference.Extent(2)*2);
                    if(!TryMatchWorldDimensions(basis,subject.Bounds.Size,worldSize,out basis))
                        return "Cannot match these world bounds by scaling the component along its local axes.";
                    if(!ProjectBounds(subject.Points,new Transform3D(basis,Vector3.Zero)).Size.IsEqualApprox(worldSize))
                        return "These hierarchy bounds cannot be matched accurately by local-axis scaling.";
                    break;
            }
            Add(subject, new Transform3D(basis, center - subject.CenterOffset(basis)));
        }

        if (invalidResult) return "The aligned transform is too large to represent.";
        if (changes.Count == 0) return "The selected components already match.";
        string label = operation switch
        {
            Alignment.Distribute => "Distribute components",
            Alignment.EqualGaps => "Space components evenly",
            Alignment.Between => "Place component between",
            _ => "Align components"
        };
        // A selected root can move bound descendants as well as itself. Compare
        // every binding against the same snapshot used by undo, after applying
        // all roots, so meshes and armatures moved together remain valid.
        owner.begin();
        if (!owner._gesture.TryGetValue("document", out var saved) || saved.As<Resource>() is not { } before)
        {
            owner.cancel();
            return "Could not start the alignment transaction.";
        }
        try
        {
            foreach (var (component, transform) in changes)
                component.Set("transform", transform);
            string error = complete_rigid_object_transforms(owner, before);
            if (error.Length > 0) { owner.cancel(); return error; }
            owner.commit(label);
            return "";
        }
        catch { owner.cancel(); throw; }
    }
}
