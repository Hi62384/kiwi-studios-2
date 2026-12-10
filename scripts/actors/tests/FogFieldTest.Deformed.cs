using Godot;

public partial class FogFieldTest
{
    private void DeformedOccupancy()
    {
        var actor = new ActorRuntime();
        var skeleton = new Skeleton3D();
        skeleton.AddBone("root");
        skeleton.AddBone("tip");
        skeleton.SetBoneParent(1, 0);
        skeleton.SetBoneRest(0, Transform3D.Identity);
        skeleton.SetBoneRest(1, Transform3D.Identity);
        using var box = new BoxMesh { Size = Vector3.One * 2 };
        using var arrays = box.SurfaceGetArrays(0);
        var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var bones = new int[vertices.Length * 4];
        var weights = new float[bones.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            bones[i * 4] = vertices[i].X > 0 ? 1 : 0;
            weights[i * 4] = 1;
        }
        arrays[(int)Mesh.ArrayType.Bones] = bones;
        arrays[(int)Mesh.ArrayType.Weights] = weights;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        var skin = new Skin();
        skin.AddBind(0, Transform3D.Identity);
        skin.AddBind(1, Transform3D.Identity);
        var instance = new MeshInstance3D { Mesh = mesh, Skin = skin };
        actor.AddChild(skeleton);
        actor.AddChild(instance);
        AddChild(actor);
        instance.Skeleton = instance.GetPathTo(skeleton);
        skeleton.ForceUpdateAllBoneTransforms();
        using var first = FogActorOperations.PrepareActorBoundary(actor);
        Check(first.GetValueOrDefault("error", "").AsString().Length == 0, "Closed skinned actor produces fog occupancy");
        if (!first.ContainsKey("texture")) { actor.QueueFree(); return; }
        var originalMap = first["world_to_unit"].AsTransform3D();
        skeleton.SetBonePosePosition(1, Vector3.Right);
        skeleton.ForceUpdateAllBoneTransforms();
        using var stretched = FogActorOperations.PrepareActorBoundary(actor);
        Check(stretched.ContainsKey("texture") && stretched["texture"].AsGodotObject() != first["texture"].AsGodotObject(),
            "Bone deformation invalidates the occupancy cache");
        if (stretched.ContainsKey("texture"))
        {
            var point = Vector3.Right * 1.5f;
            var unit = stretched["world_to_unit"].AsTransform3D() * point;
            using var slices = stretched["slices"].AsGodotArray();
            Check((originalMap * point).X > 1 && unit.X < 1 &&
                FogExclusionVoxels.Read(stretched["texture"].As<Texture3D>(), slices).Sample(unit) > .9f,
                "Fog occupancy follows the stretched skin rather than its bind pose");
            using var repeated = FogActorOperations.PrepareActorBoundary(actor);
            Check(repeated["texture"].AsGodotObject() == stretched["texture"].AsGodotObject(),
                "Unchanged skin pose reuses occupancy");
        }
        Check(instance.Mesh == mesh && mesh.GetAabb().Size.IsEqualApprox(Vector3.One * 2),
            "Deformed fog occupancy does not modify the source mesh");
        actor.QueueFree();
    }
}
