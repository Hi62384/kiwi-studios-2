using Godot;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private CompositeBuffer? SceneIdentities(Resource document, Settings settings, double time, bool materials)
    {
        var layer = _documents.layer_resource(document, Value(settings, "layer_id", "").AsString());
        if (layer == null || SceneRenderer == null || !Value(Options(layer), "live_scene", false).AsBool())
            return Fail("Scene IDs need a linked Kiwi scene layer.");
        string path = Text(layer, "source_path");
        var pass = materials ? CompositeSceneRenderHost.Pass.MaterialIds : CompositeSceneRenderHost.Pass.ObjectIds;
        var frame = SceneRenderer.Frame(path, source_time_for_layer(layer, time), Canvas(document), pass, quality: SceneQuality(document));
        if (frame.Frame == null) return Fail(frame.Error);
        var result = Buffer((Image)frame.Frame.Duplicate(), time, (materials ? "scene_material_ids:" : "scene_object_ids:") + path, document);
        result.channel_layout = materials ? CompositeMaterialIds.Layout : CompositeObjectIds.Layout;
        result.color_space = "data";
        result.Identities = frame.Identities;
        return result;
    }

    private CompositeBuffer? ObjectMatte(CompositeBuffer source, Settings settings)
    {
        string actor = Value(settings, "actor_id", "").AsString();
        if (source.channel_layout != CompositeObjectIds.Layout || source.image == null ||
            source.Identities is not { } ids || !ids.TryGetValue(actor, out int id))
            return Fail("Choose an actor from the connected Scene Object IDs node.");
        var image = source.image;
        byte[] data = image.GetData();
        var pixels = MemoryMarshal.Cast<byte, float>(data);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            float coverage = pixels[i + 3] > .5f && CompositeObjectIds.Decode(pixels[i], pixels[i + 1], pixels[i + 2]) == id ? 1 : 0;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = coverage;
            pixels[i + 3] = 1;
        }
        var result = source.WithImage(Image.CreateFromData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgbaf, data));
        result.channel_layout = "mask";
        result.source_identity = "object_matte:" + actor;
        result.Identities = null;
        return result;
    }
}
