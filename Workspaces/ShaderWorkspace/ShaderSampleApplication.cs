using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class ShaderSampleApplication : RefCounted
{
    public static Settings target_for(SceneTree tree, string kind)
    {
        using var application = new ShaderSampleApplicationOperations();
        return application.target_for(tree, kind);
    }

    public static Settings target_for_model(ActorTimeline model, ActorRegistry registry, string kind)
    {
        using var application = new ShaderSampleApplicationOperations();
        return application.target_for_model(model, registry, kind);
    }

    public static string apply_to_target(Settings target, string source, string sample_name)
    {
        using var application = new ShaderSampleApplicationOperations();
        return application.apply_to_target(target, source, sample_name);
    }
}
