using Godot;
using System.Threading.Tasks;

[GlobalClass]
public partial class ThumbnailRenderer : Node3D
{
    internal static ThumbnailRenderer? Instance { get; set; }
    internal static bool Busy { get; set; }

    public MeshInstance3D? object_holder { get; set; }
    public MeshInstance3D? sphere_renderer { get; set; }
    public Camera3D? camera_3d { get; set; }
    public DirectionalLight3D? directional_light_3d { get; set; }
    public SubViewport? sub_viewport { get; set; }

    private readonly ThumbnailRendererOperations _operations = new();

    public override void _Ready()
    {
        sub_viewport = GetNode<SubViewport>("SubViewport");
        object_holder = sub_viewport.GetNode<MeshInstance3D>("ObjectHolder");
        sphere_renderer = sub_viewport.GetNode<MeshInstance3D>("SphereRenderer");
        camera_3d = sub_viewport.GetNode<Camera3D>("Camera3D");
        directional_light_3d = sub_viewport.GetNode<DirectionalLight3D>("DirectionalLight3D");
        _operations.ready(this);
    }

    public override void _ExitTree() => _operations.exit_tree(this);

    internal static async Task<Texture2D?> Capture(Node requester, string kind, Resource resource)
    {
        using var operations = new ThumbnailRendererOperations();
        var tree = requester.GetTree();
        if (tree == null) return null;

        Node3D? owner;
        while ((owner = operations.render_owner()) != null && !operations.try_begin())
        {
            await requester.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (!ProjectFileThumbnailRequest.Current(requester)) return null;
        }
        if (owner == null) return null;

        bool temporary = kind == "text_settings";
        SubViewport? viewport = null;
        try
        {
            if (temporary) viewport = operations.prepare_text(resource);
            else
            {
                if (kind == "actor_environment")
                {
                    kind = "environment";
                    resource = operations.actor_environment(resource);
                }
                operations.prepare_render(kind, resource);
                viewport = operations.prepare_snap();
            }
            if (viewport == null) return null;
            if (DisplayServer.GetName() == "headless")
                await requester.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            else
                await requester.ToSignal(Engine.GetSingleton("RenderingServer"), RenderingServer.SignalName.FramePostDraw);
            return operations.finish_snap(viewport, temporary);
        }
        finally
        {
            if (temporary && IsInstanceValid(viewport) && !viewport!.IsQueuedForDeletion())
                viewport.QueueFree();
            operations.end_render(owner);
        }
    }

    private static Variant Render(string kind, Resource resource) =>
        Instance is { } instance && ProjectFileThumbnailRequest.Current(instance)
            ? GodotAsyncResult.StartVariant(Result(instance, kind, resource))
            : default;

    private static async Task<Variant> Result(Node owner, string kind, Resource resource) =>
        Variant.From(await Capture(owner, kind, resource));

    public static Variant render_material(StandardMaterial3D material) => Render("material", material);
    public static Variant render_mesh(Mesh mesh) => Render("mesh", mesh);
    public static Variant render_scene(PackedScene scene) => Render("scene", scene);
    public static Variant render_environment(Environment environment) => Render("environment", environment);
    public static Variant render_actor_environment(ActorObjectData data) => Render("actor_environment", data);
    public static Variant render_text_settings(ActorObjectData data) => Render("text_settings", data);
}
