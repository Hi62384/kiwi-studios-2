using Godot;
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class ModelImport : RefCounted
{
    private readonly ModelMeshOperations _meshes=new();
    private static bool Document(Resource resource)
    {var script=resource.GetScript().As<Script>();while(script!=null){if((script.ResourcePath=="res://Workspaces/ModelWorkspace/model_document.gd"||script.ResourcePath=="res://Workspaces/ModelWorkspace/KiwiModelDocument.cs"))return true;script=script.GetBaseScript();}return false;}
    private static Resource EmptyDocument()=>new KiwiModelDocument();
    public Resource load_document(Variant source)
    {
        Resource? resource=source.VariantType==Variant.Type.Object?source.AsGodotObject() as Resource:null;string path=source.VariantType==Variant.Type.String?source.AsString():"";
        if(resource!=null&&Document(resource))return resource.Call("validate").AsStringArray().Length==0?resource.Call("snapshot").As<Resource>():EmptyDocument();
        if(resource==null&&ResourceLoader.Exists(path))resource=path.GetExtension().ToLowerInvariant() is "tres" or "res"
            ? KiwiModelSourceLink.load_resource(path)
            : ResourceLoader.Load(path,"",ResourceLoader.CacheMode.Ignore);
        if(resource!=null&&Document(resource))return resource.Call("validate").AsStringArray().Length==0?resource.Call("snapshot").As<Resource>():EmptyDocument();
        var document=EmptyDocument();string identity=SourceIdentity(path,resource);if(resource is Mesh mesh){_add_mesh(document,mesh,Transform3D.Identity,"Imported mesh",StableId(identity,"mesh"));return document;}
        Node? scene=null;
        if(resource is PackedScene packed)scene=packed.Instantiate();
        else if(path.GetExtension().ToLowerInvariant() is "glb" or "gltf")
        {using var gltf=new GltfDocument();using var state=new GltfState();if(gltf.AppendFromFile(path,state)==Error.Ok)scene=gltf.GenerateScene(state);}
        if(scene==null)return document;
        try
        {
            var bindings=new Dictionary<Node,Resource>();Walk(document,scene,Transform3D.Identity,"",bindings,identity,Segment(scene.Name.ToString(),0,1));
            foreach(var pair in bindings)
            {
                if(pair.Key is not MeshInstance3D visual||visual.Mesh==null||!HasSkinChannels(visual.Mesh))continue;
                var skeleton=visual.GetNodeOrNull<Skeleton3D>(visual.Skeleton);
                if(skeleton==null||!bindings.TryGetValue(skeleton,out var armature))continue;
                pair.Value.Set("skin",visual.Skin!=null?visual.Skin.Duplicate(true):skeleton.CreateSkinFromRestTransforms());pair.Value.Set("skin_mesh",visual.Mesh.Duplicate(true));pair.Value.Set("skeleton_id",armature.Get("id"));
            }
        }
        finally{scene.Free();}
        return document;
    }
    private static bool HasSkinChannels(Mesh mesh)
    {
        // MeshInstance3D defaults to a parent skeleton path, even for ordinary
        // unweighted children. Only import a skin link if a surface actually
        // carries both channels needed for skeletal deformation.
        for(int surface=0;surface<mesh.GetSurfaceCount();surface++)
        {
            if(mesh is ArrayMesh arrayMesh)
            {
                // Imported meshes are usually ArrayMesh resources. Their
                // format flags avoid copying potentially large vertex arrays.
                var format=arrayMesh.SurfaceGetFormat(surface);
                var needed=Mesh.ArrayFormat.FormatBones|Mesh.ArrayFormat.FormatWeights;
                if((format&needed)==needed)return true;
                continue;
            }
            using var arrays=mesh.SurfaceGetArrays(surface);
            if(arrays.Count>(int)Mesh.ArrayType.Weights &&
                arrays[(int)Mesh.ArrayType.Bones].VariantType!=Variant.Type.Nil &&
                arrays[(int)Mesh.ArrayType.Weights].VariantType!=Variant.Type.Nil) return true;
        }
        return false;
    }
    private static string SourceIdentity(string path,Resource? resource)
    {
        if(path.Length>0)return CanonicalSource(path);
        if(resource!=null&&resource.ResourcePath.Length>0)return CanonicalSource(resource.ResourcePath);
        return resource==null?"anonymous-model":"anonymous-model:"+resource.GetInstanceId().ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
    private static string CanonicalSource(string path)
    {
        string absolute=KiwiModelSourceLink._path(path);
        string projectPath=ProjectSettings.LocalizePath(absolute).Replace('\\','/');
        return projectPath.StartsWith("res://",StringComparison.Ordinal)?projectPath:absolute;
    }
    private static string StableId(string source,string nodePath)
        =>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source+"\n"+nodePath))).ToLowerInvariant()[..32];
    private static string Segment(string name,int ordinal,int count)
        =>name.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)+":"+name+
            (count>1?"#"+ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture):"");
    private void Walk(Resource document,Node node,Transform3D accumulated,string parentId,Dictionary<Node,Resource> bindings,string sourceIdentity,string nodePath)
    {
        Transform3D transform=accumulated*(node is Node3D spatial?spatial.Transform:Transform3D.Identity);string nextParent=parentId;
        if(node is Node3D spatialNode)
        {
            Resource item;
            if(node is MeshInstance3D visual&&visual.Mesh!=null)
            {
                item=_add_mesh(document,visual.Mesh,transform,node.Name.ToString(),StableId(sourceIdentity,nodePath));ModelBlendShapeValues.Capture(visual,item);var materials=item.Get("surface_materials").AsGodotArray();
                for(int surface=0;surface<visual.Mesh.GetSurfaceCount();surface++){var material=visual.GetActiveMaterial(surface);if(material!=null)materials[surface]=material;}
            }
            else
            {item=new KiwiModelComponent();item.Set("id",StableId(sourceIdentity,nodePath));item.Set("title",node.Name.ToString());item.Set("transform",transform);document.Get("components").AsGodotArray().Add(item);}
            item.Set("parent_id",parentId);item.Set("visible",spatialNode.Visible);bindings[node]=item;
            if(node is Skeleton3D skeleton)
            {
                item.Set("is_skeleton",true);var bones=new GArray();
                for(int i=0;i<skeleton.GetBoneCount();i++)bones.Add(new Settings{["name"]=skeleton.GetBoneName(i),["parent"]=skeleton.GetBoneParent(i),["rest"]=skeleton.GetBoneRest(i),["position"]=skeleton.GetBonePosePosition(i),["rotation"]=skeleton.GetBonePoseRotation(i).GetEuler()*(180/Mathf.Pi),["scale"]=skeleton.GetBonePoseScale(i)});
                // The instantiated import is deliberately not attached to the scene
                // tree, so GetPath() is unavailable here. The stable component
                // identity scopes otherwise identical rigs independently and is
                // reproducible when the same asset is reopened.
                item.Set("bones",ActorRigBoneAddress.EnsureIds(bones,item.Get("id").AsString()));
            }
            nextParent=item.Get("id").AsString();transform=Transform3D.Identity;
        }
        // Count names once for this parent. Re-scanning siblings for every
        // child makes importing a wide hierarchy quadratic in child count.
        var children=node.GetChildren();var totals=new Dictionary<string,int>(StringComparer.Ordinal);
        foreach(Node child in children){string name=child.Name.ToString();totals[name]=totals.GetValueOrDefault(name)+1;}
        var ordinals=new Dictionary<string,int>(StringComparer.Ordinal);
        foreach(Node child in children)
        {
            string name=child.Name.ToString();int ordinal=ordinals.GetValueOrDefault(name);ordinals[name]=ordinal+1;
            Walk(document,child,transform,nextParent,bindings,sourceIdentity,nodePath+"/"+Segment(name,ordinal,totals[name]));
        }
    }
    public Resource _add_mesh(Resource document,Mesh mesh,Transform3D transform,string title,string id="")
    {
        var item=new KiwiModelComponent();item.Set("id",id.Length>0?id:Guid.NewGuid().ToString("N"));item.Set("title",title);var topology=_meshes.from_mesh(mesh);item.Set("mesh",topology);item.Set("transform",transform);item.Set("geometry_source",mesh.Duplicate(true));item.Set("geometry_source_hash",GD.Hash(new GArray{topology.Get("vertices"),topology.Get("faces"),topology.Get("uv"),topology.Get("materials"),topology.Get("corner_colors")}));
        var materials=item.Get("surface_materials").AsGodotArray();for(int surface=0;surface<mesh.GetSurfaceCount();surface++)materials.Add(mesh.SurfaceGetMaterial(surface));document.Get("components").AsGodotArray().Add(item);return item;
    }
}
