using Godot;
using System;
using System.IO;

internal static class TrackingLocalModels
{
    private const string ConfigPath = "user://tracking_models.cfg";
    // No network access or implicit downloads. Users can install a model in
    // the local slot or pick one explicitly; paths stay in local preferences.
    private static string FileName(string role) => role switch
    {
        "body" => "movenet_singlepose.onnx",
        "people" => "movenet_multipose.onnx",
        "object" => "object_tracking_vittrack_2023sep.onnx",
        "face" => "facial_landmarks_35.onnx",
        "face_mesh" => "face_landmarks.onnx",
        "face_blendshapes" => "face_blendshapes.onnx",
        "head" => "head_pose.onnx",
        "depth" => "depth_anything.onnx",
        "subject" => "u2netp.onnx",
        _ => ""
    };

    private static bool Exists(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase)) return false;
        try { return File.Exists(ProjectSettings.GlobalizePath(path)); }
        catch (Exception) { return false; }
    }

    internal static string Resolve(string role, string configuration = ConfigPath, string directory = "user://tracking_models")
    {
        string filename = FileName(role);
        if (filename.Length == 0) return "";
        using var config = new ConfigFile();
        if (config.Load(configuration) == Error.Ok && config.HasSectionKey("models", role))
        {
            string stored = config.GetValue("models", role, "").AsString();
            // An explicitly cleared optional model must remain disabled.
            if (stored.Length == 0) return "";
            if (Exists(stored)) return stored;
        }
        string installed = directory.TrimEnd('/') + "/" + filename;
        return Exists(installed) ? ProjectSettings.GlobalizePath(installed) : "";
    }

    internal static Error Remember(string role, string path, string configuration = ConfigPath)
    {
        if (FileName(role).Length == 0 || (path.Length > 0 && !Exists(path))) return Error.InvalidParameter;
        using var config = new ConfigFile();
        config.Load(configuration);
        config.SetValue("models", role, path);
        return config.Save(configuration);
    }
}
