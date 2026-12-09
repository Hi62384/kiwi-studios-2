using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Settings = Godot.Collections.Dictionary;

public partial class ShaderLibraryValidation : Node
{
    private const string Output = "res://.godot/verification/shader_library";
    private static readonly Regex LineComments = new(@"//[^\r\n]*");
    private static readonly Regex Whitespace = new(@"\s+");

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private async void Run()
    {
        ShaderSamplePreview? preview = null;
        int exitCode = 2;
        try
        {
            if (DisplayServer.GetName() == "headless" || RenderingServer.GetCurrentRenderingMethod() != "forward_plus")
                throw new InvalidOperationException("Shader validation requires a display and Forward+.");

            string type = OS.GetCmdlineUserArgs().LastOrDefault(arg => arg.StartsWith("--type=", StringComparison.Ordinal))?[7..] ?? "";
            var entries = ShaderSampleCatalog.get_entries()
                .Where(entry => type.Length == 0 || entry["shader_type"].AsString() == type).ToArray();
            if (entries.Length == 0)
                throw new InvalidOperationException("Unknown shader type filter: " + type);

            DirAccess.MakeDirRecursiveAbsolute(Output);
            preview = new ShaderSamplePreview();
            AddChild(preview);
            var rows = new Godot.Collections.Array<Settings>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            int samples = 0;
            int templates = 0;
            int failures = 0;
            ulong started = Time.GetTicksUsec();

            foreach (var entry in entries)
            {
                ulong entryStarted = Time.GetTicksUsec();
                var errors = new List<string>();
                string id = entry["id"].AsString();
                string source = entry["source"].AsString();
                string hash = source.Sha256Text();
                bool template = entry["template"].AsBool();
                if (!ids.Add(id))
                    errors.Add("Duplicate stable id.");
                if (hash != entry["source_sha256"].AsString())
                    errors.Add("Source SHA-256 differs from catalog.");
                if (entry["description"].AsString().Length == 0 || entry["targets"].ToString().Length == 0)
                    errors.Add("Missing explanation or supported target.");
                if (template)
                {
                    templates++;
                }
                else
                {
                    samples++;
                    string canonical = Whitespace.Replace(LineComments.Replace(source, ""), "");
                    if (sources.TryGetValue(canonical, out string? duplicate))
                        errors.Add("Duplicate complete sample code: " + duplicate);
                    sources[canonical] = id;
                }

                string error = preview.show_entry(entry);
                if (error.Length > 0)
                    errors.Add(error);
                for (int frame = 0; frame < 8; frame++)
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                error = preview.check_errors();
                if (error.Length > 0 && !errors.Contains(error))
                    errors.Add(error);
                using var screenshot = preview.GetTexture().GetImage();
                string imageName = id + ".png";
                if (screenshot == null || screenshot.IsEmpty())
                    errors.Add("Viewport returned no actual rendered pixels.");
                else if (screenshot.SavePng(Output.PathJoin(imageName)) is var save && save != Error.Ok)
                    errors.Add("Unable to save rendered evidence: " + save);
                preview.set_active(false);

                string status = errors.Count == 0 ? "passed" : "failed";
                rows.Add(new Settings
                {
                    ["id"] = id, ["name"] = entry["name"], ["type"] = entry["shader_type"],
                    ["template"] = template, ["source_sha256"] = hash,
                    ["errors"] = new Godot.Collections.Array<string>(errors),
                    ["elapsed_ms"] = (Time.GetTicksUsec() - entryStarted) / 1000.0,
                    ["image"] = imageName, ["status"] = status
                });
                if (errors.Count > 0)
                    failures++;
                GD.Print($"SHADER_VALIDATION {rows.Count}/{entries.Length} {status} {id}");
                foreach (string message in errors)
                    GD.Print(message);
                WriteReport(rows, type, samples, templates, failures, started, false);
            }
            if (type.Length == 0 && (samples < 100 || templates < 20))
                failures++;
            WriteReport(rows, type, samples, templates, failures, started, true);
            GD.Print($"SHADER_LIBRARY_RESULT samples={samples} templates={templates} failures={failures}");
            exitCode = failures == 0 ? 0 : 1;
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
        }
        finally
        {
            preview?.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GetTree().Quit(exitCode);
        }
    }

    private static void WriteReport(Godot.Collections.Array<Settings> rows, string type,
        int samples, int templates, int failures, ulong started, bool complete)
    {
        var report = new Settings
        {
            ["complete"] = complete, ["type_filter"] = type, ["engine"] = Engine.GetVersionInfo(),
            ["renderer"] = RenderingServer.GetCurrentRenderingMethod(),
            ["video_adapter"] = RenderingServer.GetVideoAdapterName(),
            ["driver"] = RenderingServer.GetCurrentRenderingDriverName(),
            ["samples"] = samples, ["templates"] = templates, ["failures"] = failures,
            ["elapsed_ms"] = (Time.GetTicksUsec() - started) / 1000.0, ["results"] = rows
        };
        string fileName = type.Length == 0 ? "report.json" : $"report_{type}.json";
        using var file = FileAccess.Open(Output.PathJoin(fileName), FileAccess.ModeFlags.Write);
        if (file == null)
            throw new InvalidOperationException("Could not write the shader validation report.");
        file.StoreString(Json.Stringify(report, "\t"));
    }
}
