using Godot;
using States = Godot.Collections.Array<KiwiTransformationState>;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiTransformationExamples : RefCounted
{
    public static string[] names() => new[] { "Blinking eye", "Talking mouth", "Bouncing ball", "Layered face", "Bleeding cut" };

    public static Image image(string kind) => image(kind, 1);
    public static Image image(string kind, double amount)
    {
        using var examples = new TransformationExamples();
        return examples.image(kind, amount);
    }

    public static KiwiTransformationComponent component(KiwiTransformationImage2D document, string title, Vector2 position, Vector2 dimensions)
    {
        using var examples = new TransformationExamples();
        return (KiwiTransformationComponent)examples.component(document, title, position, dimensions);
    }

    public static KiwiTransformationState state(KiwiTransformationComponent item, string title, Image bitmap)
    {
        using var examples = new TransformationExamples();
        return (KiwiTransformationState)examples.state(item, title, bitmap);
    }

    public static KiwiTransformationKey key(KiwiTransformationComponent item, double at, KiwiTransformationState state) =>
        key(item, at, state, "Smooth morph");

    public static KiwiTransformationKey key(KiwiTransformationComponent item, double at, KiwiTransformationState state, string mode)
    {
        using var examples = new TransformationExamples();
        return (KiwiTransformationKey)examples.key(item, at, state, mode);
    }

    public static void finish(KiwiTransformationComponent item, States states)
    {
        using var examples = new TransformationExamples();
        examples.finish(item, (GArray)states);
    }

    public static KiwiTransformationImage2D create(string title)
    {
        using var examples = new TransformationExamples();
        return (KiwiTransformationImage2D)examples.create(title);
    }
}
