using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiClipboardSnapshot : RefCounted
{
    private readonly ClipboardSnapshotOperations _operations = new();

    public string root { get; set; } = "";
    public string destination_root { get; set; } = "";
    public string error { get; set; } = "";
    public Settings files { get; set; } = new();
    public Settings resources { get; set; } = new();
    public Godot.Collections.Array<string> dependencies { get; set; } = new();
    public bool copying { get; set; } = false;
    public string[] native_types { get; set; } = Array.Empty<string>();
    public string object_type { get; set; } = "";

    public bool capture(Variant value, string path) => _operations.capture(this, value, path);
    public Variant clone_value(Variant value, string field) => _operations.clone_value(this, value, field);
    public Variant clone_value(Variant value) => clone_value(value, "");
    public string _destination(string path) => _operations.destination(this, path);
    public string copy_file(string path) => _operations.copy_file(this, path);
    public bool _copy_bytes(string from, string to) => _operations.copy_bytes(this, from, to);
    public bool _self_contained_glb(string path) => _operations.self_contained_glb(path);
    public string _inline_shader(string code, string base_path, Settings visited) => _operations.inline_shader(this, code, base_path, visited);

    internal static readonly HashSet<string> RawExtensions = new(StringComparer.Ordinal)
    {
        "png", "jpg", "jpeg", "webp", "bmp", "tga", "svg", "exr", "hdr", "wav", "mp3", "ogg",
        "flac", "aac", "m4a", "aiff", "aif", "mp4", "mov", "mkv", "avi", "webm", "ogv", "glb",
        "mid", "midi", "ttf", "otf", "woff", "woff2",
    };

    private static readonly Settings Adapters = new();

    public static void register_adapter(string extension, Variant handler) =>
        Adapters[extension.ToLowerInvariant()] = handler;

    internal static bool has_adapter(string extension) => Adapters.ContainsKey(extension);

    public static bool safe_resource(string path) => safe_resource(path, new Settings());

    public static bool safe_resource(string path, Settings visited)
    {
        using var operations = new ClipboardSnapshotOperations();
        return operations.safe_resource(path, visited);
    }

    public bool _run_capture_adapter(string extension, Variant value, string path)
    {
        using var arguments = new GArray { this, value, path };
        return Adapters.TryGetValue(extension, out var callback)
            && EngineVariantDispatch.InvokeCallable(callback, arguments).AsBool();
    }
}
