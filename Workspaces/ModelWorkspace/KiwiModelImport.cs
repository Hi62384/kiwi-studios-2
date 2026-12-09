using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiModelImport : RefCounted
{
    public static KiwiModelDocument load_document(Variant source)
    {
        using var operations = new ModelImport();
        return (KiwiModelDocument)operations.load_document(source);
    }

    public static KiwiModelComponent _add_mesh(KiwiModelDocument document, Mesh mesh, Transform3D transform, string title)
    {
        using var operations = new ModelImport();
        return (KiwiModelComponent)operations._add_mesh(document, mesh, transform, title);
    }

    public static Variant boolean(Node owner, KiwiModelMesh a, KiwiModelMesh b, Transform3D transform, int operation, Godot.Collections.Array<Material> a_materials, Godot.Collections.Array<Material> b_materials) =>
        GodotAsyncResult.StartVariant(Boolean(owner, a, b, transform, operation, a_materials, b_materials));

    public static Variant boolean(Node owner, KiwiModelMesh a, KiwiModelMesh b, Transform3D transform, int operation) => boolean(owner, a, b, transform, operation, new(), new());

    public static Variant boolean(Node owner, KiwiModelMesh a, KiwiModelMesh b, Transform3D transform, int operation, Godot.Collections.Array<Material> a_materials) => boolean(owner, a, b, transform, operation, a_materials, new());


    private static async Task<Variant> Boolean(Node owner, KiwiModelMesh a, KiwiModelMesh b, Transform3D transform,
        int operation, Godot.Collections.Array<Material> a_materials, Godot.Collections.Array<Material> b_materials)
    {
        if (!ProjectFileThumbnailRequest.Current(owner))
            return default;
        var job = new ModelBooleanOperation();
        owner.AddChild(job);
        if (!job.start(a, b, transform, operation, a_materials, b_materials))
        {
            job.QueueFree();
            return default;
        }
        await owner.ToSignal(job, ModelBooleanOperation.SignalName.completed);
        if (!GodotObject.IsInstanceValid(job))
            return default;
        var result = Variant.From(job.result);
        job.QueueFree();
        return result;
    }
}
