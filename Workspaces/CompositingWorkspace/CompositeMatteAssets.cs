using Godot;
using System;

public partial class CompositingWorkspace
{
    internal const string MatteAssetLayer = "matte_asset_layer";
    internal const string LinkedMatte = "linked_matte";

    internal void SaveEditableMatte(string layerId)
    {
        var active = document;
        if (Layer(layerId) is not { } layer || layer.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Mask) return;
        string filename = FileName(Text(layer, "name")) + " Matte.tres";
        var dialog = _files.save_dialog(this, filename);
        dialog.Title = "Save editable matte";
        dialog.FileSelected += destination =>
        {
            if (document == active && Layer(layerId) is { } current)
            {
                using var copy = Snapshot();
                copy.Set("document_id", Guid.NewGuid().ToString("N"));
                copy.Set("title", Text(current, "name") + " Matte");
                copy.Set("solo_layer_id", layerId);
                copy.Set("workspace_state", new Godot.Collections.Dictionary());
                copy.Set("cache_references", new Godot.Collections.Dictionary());
                using var settings = copy.Get("processing_settings").AsGodotDictionary();
                settings[MatteAssetLayer] = layerId;
                copy.Set("processing_settings", settings);
                using var result = _files.save_document(copy, destination);
                status.Text = result["message"].AsString();
            }
            dialog.QueueFree();
        };
        dialog.PopupCentered(new Vector2I(650, 440));
    }

    internal void LinkEditableMatte(string layerId)
    {
        var active = document;
        if (Layer(layerId) is not { } layer || layer.Get("locked").AsBool()) return;
        var property = ActorProperty.create("matte_asset", "Editable Matte", "");
        property.options["extensions"] = new[] { "tres", "res" };
        property.options["native_resource_types"] = new[] { nameof(CompositingDocument) };
        var picker = ActorProjectFilePicker.open(this, property, "Choose an editable matte", false);
        picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(selected =>
        {
            if (document != active || Layer(layerId) != layer || layer.Get("locked").AsBool() || selected.Length == 0) return;
            if (selected != ActorProjectFilePicker.EMPTY_RESOURCE)
            {
                using var loaded = ResourceLoader.Load(selected, cacheMode: ResourceLoader.CacheMode.Ignore);
                if (loaded is not CompositingDocument candidate || candidate == active || candidate.document_id == Text(active, "document_id") ||
                    !IsEditableMatte(candidate))
                {
                    status.Text = "Choose a composition saved with Save editable matte.";
                    return;
                }
                string error = CompositionLinkError(selected, candidate);
                if (error.Length > 0)
                {
                    status.Text = error;
                    return;
                }
            }
            var before = Snapshot();
            using var options = layer.Get("settings").AsGodotDictionary();
            if (selected == ActorProjectFilePicker.EMPTY_RESOURCE) options.Remove(LinkedMatte);
            else
            {
                options[LinkedMatte] = selected;
                options[CompositePaintedMatte.Enabled] = false;
            }
            layer.Set("settings", options);
            _commit(selected == ActorProjectFilePicker.EMPTY_RESOURCE ? "Unlink editable matte" : "Link editable matte", before);
        }), (uint)GodotObject.ConnectFlags.OneShot);
    }

    internal static bool IsEditableMatte(CompositingDocument candidate)
    {
        string id = candidate.processing_settings.GetValueOrDefault(MatteAssetLayer, "").AsString();
        return candidate.layer(id) is { } layer && layer.Get("kind").AsInt32() == (int)CompositeLayer.Kind.Mask;
    }
}

public partial class CompositingEvaluator
{
    private CompositeBuffer? RenderLinkedMatte(Resource document, Resource layer, string path, double time)
    {
        if (LoadLinked(path) is not CompositingDocument source || !CompositingWorkspace.IsEditableMatte(source))
            return Fail("The linked editable matte is missing or invalid: " + path);
        double at = source_time_for_layer(layer, time);
        if (!double.IsFinite(at)) return Fail("The linked matte time is invalid.");
        if (at < 0 || at > source.duration) return Transparent(document, time);
        if (_maskStack.Count >= 32) return Fail("Linked matte nesting exceeds 32 documents.");
        string id = source.processing_settings.GetValueOrDefault(CompositingWorkspace.MatteAssetLayer, "").AsString();
        var matte = Mask(source, id, at);
        if (matte == null) return null;
        Vector2I size = Canvas(document);
        if (matte.GetSize() != size)
        {
            using var original = matte;
            matte = _pixels.Transform(original, size, (Vector2)size / 2, 0,
                (Vector2)size / (Vector2)original.GetSize(), Vector2.One / 2, false);
        }
        var result = Buffer(matte, time, "linked-matte:" + path, document);
        result.channel_layout = "mask_coverage";
        return result;
    }
}
