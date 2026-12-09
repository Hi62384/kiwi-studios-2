using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class RigBindingImport : RefCounted
{
    private readonly RigMath _math = new();
    private static Settings Failed(string message) => new() { ["message"] = message, ["bindings"] = new Settings() };
    private static Variant Value(Settings values,string key,Variant fallback)=>values.TryGetValue(key,out var found)?found:fallback;
    private static bool ValidBindingMethod(string method) => method is "Automatic" or "Smooth" or "Geodesic" or "Heat diffusion" or "Distance" or "Envelope" or "Rigid";

    // Imported visual and editable sources are separate Resource duplicates.
    // Compare their actual packed contents before making the skinned mesh
    // the shared shape source; Variant.Equals compares packed arrays by
    // identity, and a hash alone cannot prove that attributes are identical.
    internal static bool MatchingShapeSources(ArrayMesh first, ArrayMesh second)
    {
        if(first.BlendShapeMode!=second.BlendShapeMode||first.GetBlendShapeCount()!=second.GetBlendShapeCount()||
           first.GetSurfaceCount()!=second.GetSurfaceCount())return false;
        for(int shape=0;shape<first.GetBlendShapeCount();shape++)
            if(first.GetBlendShapeName(shape)!=second.GetBlendShapeName(shape))return false;
        static bool Same(Variant a,Variant b)
        {
            if(a.VariantType!=b.VariantType)return false;
            return a.VariantType switch
            {
                Variant.Type.Nil=>true,
                Variant.Type.PackedByteArray=>a.AsByteArray().SequenceEqual(b.AsByteArray()),
                Variant.Type.PackedInt32Array=>a.AsInt32Array().SequenceEqual(b.AsInt32Array()),
                Variant.Type.PackedInt64Array=>a.AsInt64Array().SequenceEqual(b.AsInt64Array()),
                Variant.Type.PackedFloat32Array=>a.AsFloat32Array().SequenceEqual(b.AsFloat32Array()),
                Variant.Type.PackedFloat64Array=>a.AsFloat64Array().SequenceEqual(b.AsFloat64Array()),
                Variant.Type.PackedVector2Array=>a.AsVector2Array().SequenceEqual(b.AsVector2Array()),
                Variant.Type.PackedVector3Array=>a.AsVector3Array().SequenceEqual(b.AsVector3Array()),
                Variant.Type.PackedVector4Array=>a.AsVector4Array().SequenceEqual(b.AsVector4Array()),
                Variant.Type.PackedColorArray=>a.AsColorArray().SequenceEqual(b.AsColorArray()),
                _=>false
            };
        }
        static bool SameArrays(GArray a,GArray b,bool omitWeights)
        {
            if(a.Count!=(int)Mesh.ArrayType.Max||b.Count!=a.Count)return false;
            for(int channel=0;channel<a.Count;channel++)
            {
                if(omitWeights&&(channel==(int)Mesh.ArrayType.Bones||channel==(int)Mesh.ArrayType.Weights))continue;
                if(!Same(a[channel],b[channel]))return false;
            }
            return true;
        }
        var firstSerialized=first.Get("_surfaces");var secondSerialized=second.Get("_surfaces");
        var firstSurfaces=firstSerialized.VariantType==Variant.Type.Array?firstSerialized.AsGodotArray():null;
        var secondSurfaces=secondSerialized.VariantType==Variant.Type.Array?secondSerialized.AsGodotArray():null;
        const Mesh.ArrayFormat weightFlags=Mesh.ArrayFormat.FlagUse8BoneWeights|Mesh.ArrayFormat.FormatBones|Mesh.ArrayFormat.FormatWeights;
        for(int surface=0;surface<first.GetSurfaceCount();surface++)
        {
            if(first.SurfaceGetPrimitiveType(surface)!=second.SurfaceGetPrimitiveType(surface)||
               (first.SurfaceGetFormat(surface)&~weightFlags)!=(second.SurfaceGetFormat(surface)&~weightFlags))return false;
            using var a=first.SurfaceGetArrays(surface);using var b=second.SurfaceGetArrays(surface);
            if(!SameArrays(a,b,true))return false;
            var firstShapes=first.SurfaceGetBlendShapeArrays(surface);var secondShapes=second.SurfaceGetBlendShapeArrays(surface);
            if(firstShapes.Count!=first.GetBlendShapeCount()||firstShapes.Count!=secondShapes.Count||
               a[(int)Mesh.ArrayType.Vertex].VariantType!=Variant.Type.PackedVector3Array||
               a[(int)Mesh.ArrayType.Vertex].AsVector3Array().Any(point=>!point.IsFinite()))return false;
            for(int shape=0;shape<firstShapes.Count;shape++)if(!SameArrays(firstShapes[shape],secondShapes[shape],false))return false;
            int count=a[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
            using var firstLods=RigBindingGeometry.SurfaceLods(first,firstSurfaces,surface,count);
            using var secondLods=RigBindingGeometry.SurfaceLods(second,secondSurfaces,surface,count);
            if(firstLods.Count!=secondLods.Count)return false;
            foreach(Variant distance in firstLods.Keys)
                if(!secondLods.TryGetValue(distance,out var other)||!Same(firstLods[distance],other))return false;
        }
        return true;
    }
    // Only explicitly mechanical rigs opt into automatic rigid assignment.
    // An ordinary character or mixed armature must never be inferred rigid
    // merely because its meshes happen to be separate components.
    internal static bool MechanicalTemplate(GArray bones) => bones.Count>0 &&
        bones.All(value=>value.AsGodotDictionary().TryGetValue("metadata",out var metadata) &&
            metadata.VariantType==Variant.Type.Dictionary &&
            metadata.AsGodotDictionary().GetValueOrDefault("automatic_rigid",false).AsBool());

    internal int AutomaticRigidBone(Mesh mesh,GArray bones,Transform3D meshToRig,
        Godot.Collections.Array<Transform3D> rest)
    {
        var bounds=mesh.GetAabb();
        Vector3 center=meshToRig*bounds.GetCenter();
        if(!center.IsFinite()||rest.Count!=bones.Count)return -1;
        double best=double.PositiveInfinity,second=double.PositiveInfinity;
        int chosen=-1;
        for(int index=0;index<bones.Count;index++)
        {
            if(!RigBindingGeometry.ValidTransform(rest[index]))continue;
            var bone=bones[index].AsGodotDictionary();
            if(bone.TryGetValue("metadata",out var metadata)&&
               metadata.VariantType==Variant.Type.Dictionary&&
               !metadata.AsGodotDictionary().GetValueOrDefault("deform",true).AsBool())continue;
            Vector3 a=rest[index].Origin,b=_math.tail(bone,rest[index]);
            if(!a.IsFinite()||!b.IsFinite())continue;
            double dx=(double)b.X-a.X,dy=(double)b.Y-a.Y,dz=(double)b.Z-a.Z;
            double x=(double)center.X-a.X,y=(double)center.Y-a.Y,z=(double)center.Z-a.Z;
            double length2=dx*dx+dy*dy+dz*dz;
            if(!double.IsFinite(length2)||length2<=0)continue;
            double t=Math.Clamp((x*dx+y*dy+z*dz)/length2,0,1);
            x-=dx*t;y-=dy*t;z-=dz*t;
            double distance=Math.Sqrt(x*x+y*y+z*z);
            if(!double.IsFinite(distance))continue;
            if(distance<best){second=best;best=distance;chosen=index;}
            else if(distance<second)second=distance;
        }
        if(chosen<0)return -1;
        // A part centered at a joint shared by two links is ambiguous.
        // Refuse that batch rather than attach to an arbitrary bone index.
        double extent=RigMath.PointDistance(meshToRig*bounds.Position,meshToRig*bounds.End);
        if(!double.IsFinite(extent))return -1;
        double margin=Math.Max(extent*1e-5,best*.10);
        return second-best<=margin?-1:chosen;
    }

    internal string AutomaticSoftMethod(Mesh mesh,GArray bones,Transform3D meshToRig)
    {
        // Select the long-axis weighting strategy in rig space. A local mesh
        // AABB alone misclassifies rotated or non-uniformly scaled components,
        // and comparing local-axis bone directions to rig-space bones mixes
        // coordinate systems.
        var localBounds=mesh.GetAabb();
        Vector3 first=meshToRig*localBounds.Position;
        if(!first.IsFinite())return "Smooth";
        Vector3 minimum=first,maximum=first;
        for(int corner=1;corner<8;corner++)
        {
            var unit=new Vector3((corner&1)!=0?1:0,(corner&2)!=0?1:0,(corner&4)!=0?1:0);
            Vector3 point=meshToRig*(localBounds.Position+localBounds.Size*unit);
            if(!point.IsFinite())return "Smooth";
            minimum=new Vector3(Math.Min(minimum.X,point.X),Math.Min(minimum.Y,point.Y),Math.Min(minimum.Z,point.Z));
            maximum=new Vector3(Math.Max(maximum.X,point.X),Math.Max(maximum.Y,point.Y),Math.Max(maximum.Z,point.Z));
        }
        // Do not read huge vertex buffers merely to choose an automatic
        // strategy; the binding budget below will reject them anyway.
        if(mesh is ArrayMesh arrayMesh)
        {
            long vertices=0;
            for(int surface=0;surface<arrayMesh.GetSurfaceCount();surface++)
            {
                vertices+=Math.Max(0,arrayMesh.SurfaceGetArrayLen(surface));
                if(vertices>RigWeighting.MaxVertices)return "Smooth";
            }
        }
        var points=new List<Vector3>(2048);
        for(int surface=0;surface<mesh.GetSurfaceCount()&&points.Count<2048;surface++)
        {
            using var arrays=mesh.SurfaceGetArrays(surface);
            if(arrays.Count<=(int)Mesh.ArrayType.Vertex||arrays[(int)Mesh.ArrayType.Vertex].VariantType!=Variant.Type.PackedVector3Array)continue;
            var vertices=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            int quota=Math.Max(1,(2048-points.Count)/(mesh.GetSurfaceCount()-surface));
            int count=Math.Min(vertices.Length,quota);
            // A coprime jump avoids sampling only one side of alternating
            // vertex layouts while keeping the analysis bounded.
            int jump=1;
            if(vertices.Length>count&&count>0)
            {
                jump=Math.Clamp((int)(vertices.Length*.6180339887498949),1,vertices.Length-1);
                static int Gcd(int a,int b){while(b!=0)(a,b)=(b,a%b);return a;}
                while(Gcd(jump,vertices.Length)!=1)jump=jump==vertices.Length-1?1:jump+1;
            }
            for(int i=0;i<count;i++)
            {
                var point=meshToRig*vertices[(int)((long)i*jump%vertices.Length)];
                if(point.IsFinite())points.Add(point);
            }
        }
        var principal=RigEditor.PrincipalAxes(points.ToArray(),new Aabb(minimum,(maximum-minimum).Abs()));
        double longest=principal.MajorExtent,middle=principal.MiddleExtent,shortest=principal.MinorExtent;
        if(!double.IsFinite(longest)||!double.IsFinite(middle)||!double.IsFinite(shortest)||longest<=0||middle<=0||shortest<=0||longest/middle<3||longest/shortest<5)return "Smooth";
        var rest=_math.globals(bones,false);var aligned=new bool[bones.Count];var children=new List<int>[bones.Count];var roots=new List<int>();
        Vector3 axisDirection=principal.Major;
        for(int index=0;index<bones.Count;index++)
        {
            var bone=bones[index].AsGodotDictionary();var metadata=bone.GetValueOrDefault("metadata",new Settings()).AsGodotDictionary();
            // Alignment depends on direction, not the model's absolute
            // size. Multiplying by bone length and using an absolute epsilon
            // misclassified otherwise identical miniature rigs.
            Vector3 direction=rest[index].Basis.Y;
            aligned[index]=Value(metadata,"deform",true).AsBool()&&direction.IsFinite()&&direction.LengthSquared()>0&&Math.Abs(direction.Normalized().Dot(axisDirection))>=.75;
            children[index]=new List<int>();
        }
        for(int index=0;index<bones.Count;index++)
        {
            if(!aligned[index])continue;int parent=bones[index].AsGodotDictionary().GetValueOrDefault("parent",-1).AsInt32();
            if(parent>=0&&parent<bones.Count&&aligned[parent])children[parent].Add(index);else roots.Add(index);
        }
        var stack=new Stack<(int Bone,int Depth)>();foreach(int root in roots)stack.Push((root,1));
        while(stack.Count>0)
        {
            var current=stack.Pop();if(current.Depth>=3)return "Heat diffusion";
            foreach(int child in children[current.Bone])stack.Push((child,current.Depth+1));
        }
        return "Smooth";
    }
    public Mesh? source(Resource item)
    {
        var binding = item.Get("binding").As<Resource>(); if (binding != null) return binding.Get("source_mesh").As<Mesh>();
        var skinMesh = item.Get("skin_mesh").As<Mesh>(); if (skinMesh != null) return skinMesh;
        var cached = item.Get("geometry_source").As<Mesh>(); var mesh = item.Get("mesh").As<Resource>();
        if (cached != null && GodotObject.IsInstanceValid(mesh) &&
            !item.Get("modifiers").AsGodotArray<Settings>().Any(modifier=>modifier.GetValueOrDefault("enabled",true).AsBool())
            && !ModelRetopologyFit.Active(item)
            && item.Get("geometry_source_hash").AsInt64() == GD.Hash(new GArray { mesh.Get("vertices"), mesh.Get("faces"), mesh.Get("uv"), mesh.Get("materials"), mesh.Get("corner_colors") })) return cached;
        // Rigging consumes the evaluated mesh as its new source. Preserve
        // imported surface channels as well as blend shapes when a modifier
        // can be evaluated directly against the original mesh.
        if (cached is ArrayMesh imported)
        {
            var preserved = item is KiwiModelComponent component ? ModelBlendShapeDeformation.Evaluate(component) : null;
            if (preserved != null)
            {
                var materials = item.Get("surface_materials").AsGodotArray<Material>();
                int[] slots=preserved.HasMeta("kiwi_modifier_source_surfaces")
                    ?preserved.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array():Array.Empty<int>();
                for (int surface = 0; surface < preserved.GetSurfaceCount(); surface++)
                {
                    int slot=slots.Length==preserved.GetSurfaceCount()?slots[surface]:surface;
                    if((uint)slot<(uint)materials.Count)preserved.SurfaceSetMaterial(surface,materials[slot]);
                }
                return preserved;
            }
            if (imported.GetBlendShapeCount() > 0) return null;
        }
        using var modifiers = new ModelModifiers();
        using var evaluated = modifiers.evaluate(item);
        if(!GodotObject.IsInstanceValid(evaluated))return null;
        var rendered=evaluated.Call("render_mesh", item.Get("surface_materials")).As<Mesh>();
        if(evaluated is KiwiModelMesh native&&rendered is ArrayMesh nativeSource&&!evaluated.HasMeta("boolean_materials"))
            ModelImportedMaterialRemap.StampNativeMaterialSlots(native,nativeSource);
        return rendered;
    }

    internal Mesh? SourceInDocument(Resource document, Resource item)
    {
        if (item.Get("binding").As<Resource>() != null || item.Get("skin_mesh").As<Mesh>() != null ||
            (!ModelRetopologyFit.Active(item) && !ModelModifiers.HasBoolean(item))) return source(item);
        // Live fitting and booleans need the other components and their world
        // transforms. Evaluating without the document would bind the original
        // topology instead of what the artist is looking at.
        if (item.Get("geometry_source").AsGodotObject() is ArrayMesh imported && imported.GetBlendShapeCount() > 0)
            return null;
        using var modifiers = new ModelModifiers();
        using var evaluated = modifiers.EvaluateInDocument(item, ModelDocumentOperations.Lookup(document));
        if (evaluated.HasMeta("boolean_error")) return null;
        using var meshes = new ModelMeshOperations();
        var rendered=meshes.render_mesh(evaluated, ModelModifiers.Materials(item, evaluated));
        if(evaluated is KiwiModelMesh native&&!evaluated.HasMeta("boolean_materials"))
            ModelImportedMaterialRemap.StampNativeMaterialSlots(native,rendered);
        return rendered;
    }
    public Settings prepare_bind(Resource document, Resource? armature, GArray targets, int selectedBone, string method, int influences)
    {
        if (!ValidBindingMethod(method)) return Failed(method == "Transfer" ? "Use the transfer workflow and choose a bound source mesh." : "Unknown binding method. Choose a supported method.");
        if (armature == null || armature.Get("bones").AsGodotArray().Count == 0) return Failed("Create bones first.");
        if (targets.Count == 0) return Failed("Select one or more meshes to bind.");
        var bones = armature.Get("bones").AsGodotArray();var rigTransform=document.Call("world_transform",armature).AsTransform3D();
        var rigErrors=_math.validate(bones);if(rigErrors.Length>0)return Failed("The rig needs repair before binding: "+rigErrors[0]);
        var validBoneIds=bones.Select(value=>value.AsGodotDictionary().GetValueOrDefault("id","").AsString()).ToArray();
        if(validBoneIds.Any(string.IsNullOrEmpty)||validBoneIds.Distinct(StringComparer.Ordinal).Count()!=validBoneIds.Length)return Failed("The rig has missing or duplicate bone IDs.");
        if(method=="Rigid"&&(selectedBone<0||selectedBone>=bones.Count))return Failed("Select a bone before rigid binding.");
        bool selectedBoneValid=selectedBone>=0&&selectedBone<bones.Count;
        selectedBone=Math.Clamp(selectedBone,0,bones.Count-1);
        if(!RigBindingGeometry.ValidTransform(rigTransform))return Failed("The rig transform cannot be inverted. Reset its scale before binding.");
        var inverse=rigTransform.AffineInverse(); var bindings = new Settings(); long totalVertices = 0;
        using var weighting = new RigWeighting(); Godot.Collections.Array<Transform3D>? rest = null;var targetIds=new HashSet<string>();
        bool mechanicalAutomatic=method=="Automatic"&&MechanicalTemplate(bones);
        foreach (Variant target in targets)
        {
            if(target.VariantType!=Variant.Type.Object||target.AsGodotObject() is not Resource item||!GodotObject.IsInstanceValid(item))return Failed("A selected mesh is unavailable.");
            string targetId=item.Get("id").AsString();if(targetId.Length==0||!targetIds.Add(targetId))return Failed("Selected meshes have missing or duplicate component IDs.");
            var original = SourceInDocument(document,item);if(!GodotObject.IsInstanceValid(original))return Failed(item.Get("geometry_source").AsGodotObject() is ArrayMesh shapes&&shapes.GetBlendShapeCount()>0?"Cannot bind this modifier stack without losing imported blend shapes. Apply supported modifiers or remove the unsupported modifiers first.":"A selected mesh or its modifier dependencies could not be evaluated."); var transform = inverse * document.Call("world_transform", item).AsTransform3D(); Resource data;
            if(original.GetSurfaceCount()==0)return Failed("A selected mesh has no surfaces to bind.");
            if(!RigBindingGeometry.ValidTransform(transform))return Failed("A selected mesh has a singular or invalid transform. Reset its scale before binding.");
            bool hasTriangles=false,hasOtherSurface=false;
            for(int surface=0;surface<original.GetSurfaceCount();surface++)
            {
                if(RigBindingGeometry.SurfacePrimitive(original,surface)==Mesh.PrimitiveType.Triangles)hasTriangles=true;
                else hasOtherSurface=true;
            }
            string itemMethod=method=="Automatic"?(mechanicalAutomatic||hasOtherSurface||!hasTriangles?"Rigid":AutomaticSoftMethod(original,bones,transform)):method;
            if (itemMethod == "Rigid")
            {
                rest ??= _math.globals(bones, false);
                int attachmentBone=mechanicalAutomatic?AutomaticRigidBone(original,bones,transform,rest):selectedBoneValid?selectedBone:-1;
                if(attachmentBone<0)return Failed(mechanicalAutomatic
                    ? "Cannot identify a unique mechanical link for "+item.Get("title").AsString()+". Select its bone and use Rigid explicitly."
                    : "Select a bone to attach line or point components.");
                data = new KiwiRigBinding(); data.Set("source_mesh", original); data.Set("mesh_to_rig", transform);
                data.Set("bone_ids", validBoneIds);
                data.Set("rigid_bone_id", validBoneIds[attachmentBone]);
                if(!RigBindingGeometry.ValidTransform(rest[attachmentBone]))return Failed("The selected bone has an invalid rest transform.");
                data.Set("attachment_offset", rest[attachmentBone].AffineInverse() * transform);
            }
            else
            {
                if (!RigBindingGeometry.PreservesRelativeDirections(original, transform))
                    return Failed("Soft binding would change relative blend-shape shading under this mesh transform. Use a rigid attachment or remove non-uniform scale or shear first.");
                long vertices = 0;
                for (int surface = 0; surface < original.GetSurfaceCount(); surface++)
                {
                    if (RigBindingGeometry.SurfacePrimitive(original,surface) != Mesh.PrimitiveType.Triangles) return Failed("Soft binding needs triangular mesh surfaces. Use Rigid for line or point components.");
                    vertices += original is ArrayMesh arrays ? arrays.SurfaceGetArrayLen(surface) : original.SurfaceGetArrays(surface)[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
                }
                totalVertices += vertices;
                if (totalVertices > RigWeighting.MaxVertices || totalVertices * bones.Count > RigWeighting.MaxPairs) return Failed("Weighting limit: 100,000 source vertices / 3 million vertex-bone pairs. Bind smaller selections or use fewer bones.");
                var computed = weighting.compute(original, bones, transform, itemMethod, influences, 8, null);
                if (computed == null) return Failed(weighting.LastError.Length>0?weighting.LastError:"Could not calculate weights. Check the deforming bones and mesh geometry.");
                data = computed;
            }
            bindings[item.Get("id").AsString()] = data;
        }
        return new Settings { ["message"] = "", ["bindings"] = bindings };
    }
    public Settings prepare_tasks(Resource document, Resource armature, GArray targets) =>
        PrepareTasks(document, armature, targets, false);

    internal Settings PrepareTasks(Resource document, Resource armature, GArray targets, bool transfer,
        string method="Smooth",int selectedBone=0)
    {
        if (transfer ? method != "Transfer" : !ValidBindingMethod(method))
            return Failed(transfer ? "Choose the transfer binding method." : "Unknown binding method. Choose a supported method.");
        var tasks = new Godot.Collections.Array<Settings>();var bindings=new Settings();var bones = armature.Get("bones").AsGodotArray();
        var rigTransform=document.Call("world_transform",armature).AsTransform3D();
        if(!RigBindingGeometry.ValidTransform(rigTransform))return Failed("The rig transform cannot be inverted. Reset its scale before binding.");
        var inverse=rigTransform.AffineInverse();long budget = 0;
        if(bones.Count==0)return Failed("Create bones first.");
        var rigErrors=_math.validate(bones);
        if(rigErrors.Length>0)return Failed("The rig needs repair before binding: "+rigErrors[0]);
        var boneIds=bones.Select(value=>value.AsGodotDictionary()["id"].AsString()).ToArray();
        if(boneIds.Any(string.IsNullOrEmpty)||boneIds.Distinct(StringComparer.Ordinal).Count()!=boneIds.Length)
            return Failed("The rig has missing or duplicate bone IDs. Repair the rig before binding.");
        bool selectedBoneValid=selectedBone>=0&&selectedBone<bones.Count;
        selectedBone=Math.Clamp(selectedBone,0,bones.Count-1);
        Godot.Collections.Array<Transform3D>? rest=null;
        var targetIds=new HashSet<string>();
        bool mechanicalAutomatic=method=="Automatic"&&MechanicalTemplate(bones);
        foreach (Variant target in targets)
        {
            if(target.VariantType!=Variant.Type.Object)return Failed("A selected mesh is unavailable.");
            var item = target.AsGodotObject() as Resource;if(!GodotObject.IsInstanceValid(item))return Failed("A selected mesh is unavailable.");
            if(item.Get("id").AsString().Length==0)return Failed("A selected mesh is missing its component ID.");
            if(!targetIds.Add(item.Get("id").AsString()))return Failed("Selected meshes have duplicate component IDs.");
            var mesh = SourceInDocument(document,item);if(!GodotObject.IsInstanceValid(mesh))return Failed(item.Get("geometry_source").AsGodotObject() is ArrayMesh shapes&&shapes.GetBlendShapeCount()>0?"Cannot bind this modifier stack without losing imported blend shapes. Apply supported modifiers or remove the unsupported modifiers first.":"A selected mesh or its modifier dependencies could not be evaluated.");
            long count = 0;bool hasTriangles=false,hasOtherSurface=false;
            for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
            {
                if (RigBindingGeometry.SurfacePrimitive(mesh,surface) == Mesh.PrimitiveType.Triangles)hasTriangles=true;
                else hasOtherSurface=true;
                int surfaceCount=mesh is ArrayMesh arrays ? arrays.SurfaceGetArrayLen(surface) : mesh.SurfaceGetArrays(surface)[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
                if(surfaceCount<0)return Failed("A selected mesh has invalid surface data.");
                count += surfaceCount;
                if(method!="Automatic"&&method!="Rigid"&&count>RigWeighting.MaxVertices)
                    return Failed("Weighting limit: 100,000 vertices per job. Bind smaller selections.");
            }
            if(count<=0)return Failed("A selected mesh has no vertices to bind.");
            var transform=inverse * document.Call("world_transform", item).AsTransform3D();
            if(!RigBindingGeometry.ValidTransform(transform))return Failed("A selected mesh has a singular or invalid transform. Reset its scale before binding.");
            string itemMethod=method=="Automatic"?(mechanicalAutomatic||hasOtherSurface||!hasTriangles?"Rigid":AutomaticSoftMethod(mesh,bones,transform)):method;
            if(itemMethod=="Rigid")
            {
                rest??=_math.globals(bones,false);
                int attachmentBone=mechanicalAutomatic?AutomaticRigidBone(mesh,bones,transform,rest):selectedBoneValid?selectedBone:-1;
                if(attachmentBone<0)return Failed(mechanicalAutomatic
                    ? "Cannot identify a unique mechanical link for "+item.Get("title").AsString()+". Select its bone and use Rigid explicitly."
                    : "Select a bone to attach line or point components.");
                if(!RigBindingGeometry.ValidTransform(rest[attachmentBone]))
                    return Failed("The selected bone has an invalid rest transform. Fix its scale before binding.");
                bindings[item.Get("id").AsString()]=new KiwiRigBinding
                {
                    source_mesh=mesh,mesh_to_rig=transform,bone_ids=(string[])boneIds.Clone(),
                    rigid_bone_id=boneIds[attachmentBone],attachment_offset=rest[attachmentBone].AffineInverse()*transform
                };
                continue;
            }
            if(hasOtherSurface)return Failed("Soft binding needs triangle-only surfaces. Use Automatic or Rigid for line and point components.");
            if (!RigBindingGeometry.PreservesRelativeDirections(mesh, transform))
                return Failed("Soft binding would change relative blend-shape shading under this mesh transform. Use a rigid attachment or remove non-uniform scale or shear first.");
            budget += count;
            if (budget > RigWeighting.MaxVertices || !transfer && budget * bones.Count > RigWeighting.MaxPairs)
                return Failed(transfer ? "Transfer supports up to 100,000 target vertices per job." :
                    "Weighting limit: 100,000 source vertices / 3 million vertex-bone pairs. Bind smaller selections or use fewer bones.");
            tasks.Add(new Settings { ["id"] = item.Get("id"), ["source"] = mesh, ["bones"] = bones.Duplicate(true), ["transform"] = transform,["method"]=itemMethod });
        }
        return new Settings { ["message"] = "", ["tasks"] = tasks,["bindings"]=bindings };
    }
    public Settings prepare_import(Resource document, Resource armature, GArray targets)
    {
        var bindings = new Settings(); var bones = armature.Get("bones").AsGodotArray();
        var errors = _math.validate(bones);
        if (bones.Count == 0 || errors.Length > 0) return Failed(errors.Length > 0 ? "The rig needs repair before importing weights: " + errors[0] : "Create bones first.");
        var boneIds = bones.Select(value => value.AsGodotDictionary().GetValueOrDefault("id", "").AsString()).ToArray();
        if (boneIds.Any(string.IsNullOrEmpty) || boneIds.Distinct(StringComparer.Ordinal).Count() != boneIds.Length)
            return Failed("The rig has missing or duplicate bone IDs. Repair the rig before importing weights.");
        var rigTransform = document.Call("world_transform", armature).AsTransform3D();
        if (!RigBindingGeometry.ValidTransform(rigTransform)) return Failed("The rig transform cannot be inverted. Reset its scale before importing weights.");
        var rest = _math.globals(bones, false);
        string rigId = armature.Get("id").AsString(); var rigInverse = rigTransform.AffineInverse();
        var targetIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (Variant target in targets)
        {
            if (target.VariantType != Variant.Type.Object || target.AsGodotObject() is not Resource item || !GodotObject.IsInstanceValid(item))
                return Failed("A selected mesh is unavailable.");
            string itemId = item.Get("id").AsString();
            if (itemId.Length == 0 || !targetIds.Add(itemId)) return Failed("Selected meshes have missing or duplicate component IDs.");
            if (item.Get("skeleton_id").AsString() != rigId || item.Get("skin_mesh").As<Mesh>() == null || item.Get("binding").As<Resource>() != null) continue;
            var mesh = item.Get("skin_mesh").As<Mesh>(); var transform = rigInverse * document.Call("world_transform", item).AsTransform3D(); var skin = item.Get("skin").As<Skin>();
            if(item.Get("modifiers").AsGodotArray<Settings>().Any(modifier=>modifier.GetValueOrDefault("enabled",true).AsBool()))
                return Failed("Apply or disable active modifiers before adopting an imported skin.");
            var editableMesh=item.Get("mesh").As<Resource>();
            var sourceGeometry=item.Get("geometry_source").As<Mesh>();
            if(editableMesh==null||sourceGeometry==null||item.Get("geometry_source_hash").AsInt64()!=GD.Hash(new GArray
                {editableMesh.Get("vertices"),editableMesh.Get("faces"),editableMesh.Get("uv"),editableMesh.Get("materials"),editableMesh.Get("corner_colors")}))
                return Failed("The imported geometry has changed since conversion. Reimport it before adopting its skin weights.");
            if((mesh is ArrayMesh { } skinned&&skinned.GetBlendShapeCount()>0||sourceGeometry is ArrayMesh { } sourceShapes&&sourceShapes.GetBlendShapeCount()>0)&&
               (mesh is not ArrayMesh importedShapes||sourceGeometry is not ArrayMesh editableShapes||!MatchingShapeSources(importedShapes,editableShapes)))
                return Failed("The imported skin and editable geometry have different shape targets or surface data. The original skin was retained.");
            if (skin == null || !transform.IsEqualApprox(Transform3D.Identity)) return Failed("Imported custom mesh-space binding retained. Rebind explicitly to make its weights editable.");
            var data = new KiwiRigBinding { adopted_imported_skin = true }; data.Set("source_mesh", mesh); data.Set("mesh_to_rig", transform);
            data.Set("bone_ids", boneIds);
            var remap = new Dictionary<int, int>();
            for (int slot = 0; slot < skin.GetBindCount(); slot++)
            {
                int bone = skin.GetBindBone(slot);
                if (bone < 0) for (int i = 0; i < bones.Count; i++) if (bones[i].AsGodotDictionary()["name"].AsString() == skin.GetBindName(slot).ToString()) { bone = i; break; }
                if (bone < 0 || bone >= rest.Count) return Failed("Invalid imported skin binding. Original retained.");
                if (!RigBindingGeometry.ValidTransform(rest[bone]) || !skin.GetBindPose(slot).IsEqualApprox(rest[bone].AffineInverse())) return Failed("Custom or invalid imported bind matrices retained. Rebind explicitly to generate editable weights.");
                remap[slot] = bone;
            }
            var indices = new Godot.Collections.Array<int[]>(); var weights = new Godot.Collections.Array<float[]>();
            int influenceCount = 0;
            if (mesh.GetSurfaceCount() == 0) return Failed("The imported skin has no mesh surfaces. Original retained.");
            for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
            {
                var arrays = mesh.SurfaceGetArrays(surface);
                if (arrays[(int)Mesh.ArrayType.Bones].VariantType == Variant.Type.Nil || arrays[(int)Mesh.ArrayType.Weights].VariantType == Variant.Type.Nil) return Failed("This surface has no editable skin weights.");
                int[] ids = arrays[(int)Mesh.ArrayType.Bones].AsInt32Array(); float[] amounts = arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array(); int vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
                if (vertices == 0 || ids.Length != amounts.Length || ids.Length % vertices != 0)
                    return Failed("This surface has invalid imported skin weights.");
                int surfaceInfluences = ids.Length / vertices;
                if (surfaceInfluences is not (4 or 8) || influenceCount != 0 && surfaceInfluences != influenceCount)
                    return Failed("Imported surfaces must use a consistent four or eight influences per vertex.");
                influenceCount = surfaceInfluences;
                for (int i = 0; i < ids.Length; i++)
                {
                    if (!float.IsFinite(amounts[i]) || amounts[i] < 0) return Failed("Imported skin weights contain invalid values.");
                    if (!remap.TryGetValue(ids[i], out int mapped))
                    {
                        if (amounts[i] > 0) return Failed("An imported skin weight references a missing bind slot. Original retained.");
                        mapped = 0;
                    }
                    ids[i] = mapped;
                }
                for (int vertex = 0; vertex < vertices; vertex++)
                    if (RigBindingGeometry.VertexWeightError(ids, amounts, influenceCount, bones.Count, vertex) is { } weightError)
                        return Failed($"Invalid imported skin weights at surface {surface}, vertex {vertex}: {weightError}.");
                indices.Add(ids); weights.Add(amounts);
            }
            data.Set("influence_count", influenceCount);
            data.Set("indices", indices); data.Set("weights", weights); bindings[item.Get("id").AsString()] = data;
        }
        return bindings.Count == 0 ? Failed("No imported skins selected.") : new Settings { ["message"] = "", ["bindings"] = bindings };
    }
}
