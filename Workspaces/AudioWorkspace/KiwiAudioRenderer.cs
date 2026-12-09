using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioRenderer : RefCounted
{

    public static Settings render(KiwiAudioDocument document, string destination, Settings? options = null, RefCounted? job = null)
    {
        using var operations = new AudioRendererOperations();
        return operations.render(document, destination, options ?? new Settings(), job);
    }

    public static Settings execute(string encoder, string[] args, double duration = 1, RefCounted? job = null)
    {
        using var operations = new AudioRendererOperations();
        return operations.execute(encoder, args, duration, job);
    }

    public static Settings encoded_peak(string encoder, string path, double duration, RefCounted? job = null)
    {
        using var operations = new AudioRendererOperations();
        return operations.encoded_peak(encoder, path, duration, job);
    }

    public static Settings build_graph(KiwiAudioDocument document, string directory, Settings options, long rate, RefCounted? job = null)
    {
        using var operations = new AudioRendererOperations();
        return operations.build_graph(document, directory, options, (int)rate, job);
    }

    public static Settings _ordered_effect_chain(GArray effects, long rate, string context, string directory, Godot.Collections.Array<string> inputs, string[] filters, string input_label, string[] chain, double duration, RefCounted? job = null)
    {
        using var operations = new AudioRendererOperations();
        using var inputsValue = Variant.From(inputs);
        return operations.ordered_effect_chain(effects, (int)rate, context, directory, inputsValue.AsGodotArray(), filters, input_label, chain, duration, job);
    }

    public static long _staging_bytes(string directory)
    {
        using var operations = new AudioRendererOperations();
        return operations.staging_bytes(directory);
    }

    public static Settings _render_float_stage(Godot.Collections.Array<string> inputs, string[] filters, string label, string path, long rate, long frames, long max_bytes, RefCounted? job)
    {
        using var operations = new AudioRendererOperations();
        using var inputsValue = Variant.From(inputs);
        return operations.render_float_stage(inputsValue.AsGodotArray(), filters, label, path, (int)rate, frames, max_bytes, job);
    }

    public static string _stage_graph(string[] filters, string selected_label)
    {
        using var operations = new AudioRendererOperations();
        return operations.stage_graph(filters, selected_label);
    }

    public static Settings effect_chain(GArray effects, long rate, string context, string directory, Godot.Collections.Array<string> inputs, RefCounted? job = null)
    {
        using var operations = new AudioRendererOperations();
        using var inputsValue = Variant.From(inputs);
        return operations.effect_chain(effects, (int)rate, context, directory, inputsValue.AsGodotArray(), job);
    }

    public static string _afir_normalization(RefCounted? job = null)
    {
        using var operations = new AudioRendererOperations();
        return operations.afir_normalization(job);
    }

    public static bool route_reaches(KiwiAudioDocument document, string source, string target, Settings? visited = null)
    {
        using var operations = new AudioRendererOperations();
        return operations.route_reaches(document, source, target, visited ?? new Settings());
    }

    public static string unsupported_automation(KiwiAudioDocument document, Settings? options = null)
    {
        using var operations = new AudioRendererOperations();
        return operations.unsupported_automation(document, options ?? new Settings());
    }

    public static string pan_automation_filter(GArray points, double fallback)
    {
        using var operations = new AudioRendererOperations();
        return operations.pan_automation_filter(points, fallback);
    }

    public static string gain_filter(GArray points, double fallback)
    {
        using var operations = new AudioRendererOperations();
        return operations.gain_filter(points, fallback);
    }

    public static string automation_expression(GArray points, double fallback)
    {
        using var operations = new AudioRendererOperations();
        return operations.automation_expression(points, fallback);
    }

    public static string _automation_tree(GArray points, long first, long last)
    {
        using var operations = new AudioRendererOperations();
        return operations.automation_tree(points, (int)first, (int)last);
    }

    public static Settings _publish_complete(string temporary, string destination, RefCounted? job = null)
    {
        using var operations = new AudioRendererOperations();
        return operations.publish_complete(temporary, destination, job);
    }

    public static Settings finish_process_files(Settings result, string directory)
    {
        using var operations = new AudioRendererOperations();
        return operations.finish_process_files(result, directory);
    }

    public static string[] _remove_owned(string directory)
    {
        using var operations = new AudioRendererOperations();
        return operations.remove_owned(directory);
    }

    public static Settings _fallback_wav(KiwiAudioDocument document, string destination, Settings options, RefCounted? job)
    {
        using var operations = new AudioRendererOperations();
        return operations.fallback_wav(document, destination, options, job);
    }

    public static string selection_error(KiwiAudioDocument document, Settings options)
    {
        using var operations = new AudioRendererOperations();
        return operations.selection_error(document, options);
    }
}
