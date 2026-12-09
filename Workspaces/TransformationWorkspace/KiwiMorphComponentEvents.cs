using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiMorphComponentEvents : RefCounted
{
    public static Settings evaluate(KiwiTransformationImage2D document, string id, double time)
    {
        using var renderer = new TransformationRendererOperations();
        return renderer.evaluate_events(document, id, time);
    }

    public static string detach(RefCounted session, Image? mask)
    {
        using var events = new TransformationComponentEvents();
        return events.detach(session, mask);
    }

    public static string merge(RefCounted session, string[] ids, Image? image, double at)
    {
        using var events = new TransformationComponentEvents();
        return events.merge(session, ids, image, at);
    }

    public static string check_time(RefCounted session, string[] ids, double at)
    {
        using var events = new TransformationComponentEvents();
        return events.check_time(session, ids, at);
    }
}
