using Godot;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

public partial class ModelBooleanOperation : Node
{
    [Signal] public delegate void completedEventHandler();
    public Resource? result {get;private set;}
    private readonly ModelMeshOperations _mesh=new();
    private CsgCombiner3D? _root;
    private bool _running;
    internal static bool CanBakeImmediately => ClassDB.ClassHasMethod("CSGShape3D", "_update_shape");

    internal static string InputError(Resource first,Resource second,Transform3D transform,ModelMeshOperations meshes)
    {
        if(!RigBindingGeometry.ValidTransform(transform))return "The cutter transform is invalid relative to the target.";
        if(first is not KiwiModelMesh a||second is not KiwiModelMesh b)return "Boolean requires editable polygon operands.";
        if(a.faces.Count==0||b.faces.Count==0)return "Boolean requires two nonempty closed meshes.";
        if((long)a.faces.Count+b.faces.Count>2500)return "Boolean is limited to 2,500 evaluated input faces.";
        // A few enormous n-gons can bypass a face-count budget and make
        // triangulation/CSG allocate far more than intended.
        long corners=0;
        foreach(var operand in new[]{a,b})
        {
            foreach(int[] face in operand.faces)
            {
                corners+=face.Length;
                if(face.Length>256||corners>20000)
                    return "Boolean exceeds the interactive polygon-corner budget. Triangulate or simplify the operands first.";
            }
            if(operand.vertices.Length>100000)return "Boolean exceeds the interactive vertex budget. Compact or simplify the operands first.";
            string[] errors=meshes.validate(operand,true);
            if(errors.Length>0)return "Boolean needs valid operand geometry: "+errors[0];
            // CSG requires an oriented closed shell, not just valid faces.
            // Counting signed edge uses catches boundaries, overused edges
            // and neighboring faces with inconsistent winding.
            var edges=new Dictionary<(int,int),(int Count,int Direction)>();
            foreach(int[] face in operand.faces)
            for(int corner=0;corner<face.Length;corner++)
            {
                int x=face[corner],y=face[(corner+1)%face.Length];
                var key=x<y?(x,y):(y,x);
                edges.TryGetValue(key,out var use);
                if(use.Count>=2)return "Boolean requires manifold operands; an edge has more than two faces.";
                edges[key]=(use.Count+1,use.Direction+(x<y?1:-1));
            }
            foreach(var use in edges.Values)
                if(use.Count!=2||use.Direction!=0)
                    return "Boolean requires closed, consistently wound meshes. Fill boundary holes or repair normals first.";
        }
        return "";
    }
    private bool Live()=>GodotObject.IsInstanceValid(this)&&IsInsideTree()&&!IsQueuedForDeletion();
    private void Finish(Resource? value)
    {if(!_running)return;_running=false;result=value;if(GodotObject.IsInstanceValid(this))EmitSignal(SignalName.completed);}
    public override void _ExitTree(){Finish(null);_mesh.Dispose();}
    public bool start(Resource a,Resource b,Transform3D transform,int operation,Godot.Collections.Array<Material> aMaterials,Godot.Collections.Array<Material> bMaterials)
    {
        if(_running||!Live()||InputError(a,b,transform,_mesh).Length>0)return false;Resource? first=null;Resource? second=null;
        try{first=_mesh.copy_mesh(a);second=_mesh.copy_mesh(b);_running=true;_ = Run(first,second,transform,operation,new Godot.Collections.Array<Material>(aMaterials),new Godot.Collections.Array<Material>(bMaterials),GetTree());return true;}
        catch(Exception error){first?.Dispose();second?.Dispose();GD.PushError(error.ToString());return false;}
    }
    private async Task Run(Resource a,Resource b,Transform3D transform,int operation,Godot.Collections.Array<Material> aMaterials,Godot.Collections.Array<Material> bMaterials,SceneTree tree)
    {
        try
        {
            // Yield before emitting completion so the caller can subscribe, even on error.
            await ToSignal(tree,SceneTree.SignalName.ProcessFrame);if(!Live()){Finish(null);return;}
            _root=new CsgCombiner3D{CalculateTangents=false,Visible=false};AddChild(_root);
            _root.AddChild(new CsgMesh3D{Mesh=_mesh.render_mesh(a,aMaterials)});
            _root.AddChild(new CsgMesh3D{Mesh=_mesh.render_mesh(b,bMaterials),Transform=transform,Operation=(CsgShape3D.OperationEnum)operation});
            for(int frame=0;frame<3;frame++){await ToSignal(tree,SceneTree.SignalName.ProcessFrame);if(!Live()){Finish(null);return;}}
            Finish(ReadResult(_root, _mesh));
        }
        catch(Exception error){if(GodotObject.IsInstanceValid(this)){GD.PushError(error.ToString());Finish(null);}}
        finally{a.Dispose();b.Dispose();if(_root!=null&&GodotObject.IsInstanceValid(_root))_root.QueueFree();_root=null;}
    }

    internal static Resource? BakeImmediately(Resource first, Resource second, Transform3D transform,
        CsgShape3D.OperationEnum operation, Godot.Collections.Array<Material> firstMaterials,
        Godot.Collections.Array<Material> secondMaterials, ModelMeshOperations meshes)
    {
        // Test invertibility relative to the basis scale. An absolute
        // determinant cutoff rejects perfectly valid small cutters (for
        // example a uniformly scaled 1 cm shape has determinant 1e-6).
        if (!CanBakeImmediately || InputError(first,second,transform,meshes).Length>0)
            return null;

        // Bake synchronously off-tree so the evaluated mesh never requires a permanent CSG node.
        var root = new CsgCombiner3D { CalculateTangents = false };
        try
        {
            root.AddChild(new CsgMesh3D { Mesh = meshes.render_mesh(first, firstMaterials) });
            root.AddChild(new CsgMesh3D
            {
                Mesh = meshes.render_mesh(second, secondMaterials), Transform = transform, Operation = operation
            });
            root.Call("_update_shape");
            return ReadResult(root, meshes);
        }
        finally
        {
            root.Free();
        }
    }

    private static Resource? ReadResult(CsgCombiner3D root, ModelMeshOperations meshes)
    {
        using var baked = root.BakeStaticMesh();
        if (baked == null || baked.GetSurfaceCount() == 0)
            return null;
        var mesh = meshes.from_mesh(baked);
        var materials = new Godot.Collections.Array<Material>();
        for (int surface = 0; surface < baked.GetSurfaceCount(); surface++)
            materials.Add(baked.SurfaceGetMaterial(surface));
        mesh.SetMeta("boolean_materials", materials);
        return mesh;
    }
}
