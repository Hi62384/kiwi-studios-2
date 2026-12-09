using Godot;
using System;
using System.Threading.Tasks;

public partial class ModelBooleanOperation : Node
{
    [Signal] public delegate void completedEventHandler();
    public Resource? result {get;private set;}
    private readonly ModelMeshOperations _mesh=new();
    private CsgCombiner3D? _root;
    private bool _running;
    internal static bool CanBakeImmediately => ClassDB.ClassHasMethod("CSGShape3D", "_update_shape");
    private bool Live()=>GodotObject.IsInstanceValid(this)&&IsInsideTree()&&!IsQueuedForDeletion();
    private void Finish(Resource? value)
    {if(!_running)return;_running=false;result=value;if(GodotObject.IsInstanceValid(this))EmitSignal(SignalName.completed);}
    public override void _ExitTree(){Finish(null);_mesh.Dispose();}
    public bool start(Resource a,Resource b,Transform3D transform,int operation,Godot.Collections.Array<Material> aMaterials,Godot.Collections.Array<Material> bMaterials)
    {
        if(_running||!Live())return false;Resource? first=null;Resource? second=null;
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
        if (!CanBakeImmediately || !RigBindingGeometry.ValidTransform(transform))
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
