using Godot;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Settings = Godot.Collections.Dictionary;

public partial class CompositorProjectWorkflowTest
{
    private void VerifyLongMatteBakeDependencies()
    {
        string directory = ProjectSettings.GlobalizePath("user://matte-bake-dependencies-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string root = ProjectAssetReference.Normalize(directory).TrimEnd('/') + "/";
        try
        {
            using var document = new CompositingDocument { duration = 10, canvas_size = new Vector2I(2, 2) };
            var layer = Add(document, CompositeLayer.Kind.Mask, "Long matte");
            layer.settings[CompositePaintedMatte.Enabled] = true;
            int count = CompositePaintedMatte.MaximumFrames;
            for (int i = 0; i < count; i++)
            {
                // Dependency tests use tiny files; no video-sized raster or
                // application export is involved.
                string path = Path.Combine(directory, $"matte-{i:D4}.png");
                File.WriteAllBytes(path, new byte[] { (byte)i });
                layer.settings[CompositePaintedMatte.At(i / 30d)] = ProjectAssetReference.Encode(path, root);
            }
            var captured = CompositeBakeDependencies.Capture(document, null, root);
            Check(captured.Length == count && captured.All(x => x.Modified > 0) &&
                captured.Any(x => x.Path == $"project://matte-{count - 1:D4}.png"),
                "Bake capture includes all 4,096 matte dependencies, not just the first 128");
            string json = JsonSerializer.Serialize(new
            {
                dependencies = captured.Select(x => new { path = x.Path, modified = x.Modified, bytes = x.Bytes })
            });
            using var parsed = JsonDocument.Parse(json);
            var restored = CompositeBakeDependencies.ReadManifest(parsed.RootElement);
            Check(json.Length > 65536 && json.Length < CompositeBakeDependencies.MaxManifestBytes &&
                restored.SequenceEqual(captured), "Long bake manifests round-trip within their explicit metadata budget");
            using var settings = new Settings();
            CompositeBakeDependencies.Attach(settings, restored);
            using var rows = settings[CompositeBakeDependencies.Property].AsGodotArray();
            var original = CompositeBakeDependencies.Inspect(CompositeBakeDependencies.ReadSettings(rows), root);
            Check(original.Notice.Length == 0, "Unchanged long-sequence dependencies have no false stale warning");
            string last = Path.Combine(directory, $"matte-{count - 1:D4}.png");
            var sample = new[] { captured[0], captured[^1] };
            var fingerprinted = CompositeBakeDependencies.HashContents(sample, root, CancellationToken.None);
            Check(fingerprinted.All(x => x.Sha256.Length == 64) &&
                CompositeBakeDependencies.VerifyContent(fingerprinted, root, CancellationToken.None).Matched == 2,
                "Portable dependencies receive full SHA-256 fingerprints and pass a content audit");
            string hashedJson = JsonSerializer.Serialize(new
            {
                dependencies = fingerprinted.Select(x => new { path = x.Path, modified = x.Modified, bytes = x.Bytes, sha256 = x.Sha256 })
            });
            using var hashedManifest = JsonDocument.Parse(hashedJson);
            using var hashSettings = new Settings();
            CompositeBakeDependencies.Attach(hashSettings, CompositeBakeDependencies.ReadManifest(hashedManifest.RootElement));
            using var hashedRows = hashSettings[CompositeBakeDependencies.Property].AsGodotArray();
            Check(CompositeBakeDependencies.ReadSettings(hashedRows).SequenceEqual(fingerprinted),
                "Content fingerprints survive metadata and imported settings round-trips");
            var bounded = CompositeBakeDependencies.HashContents(sample, root, CancellationToken.None, budget: 1);
            var boundedAudit = CompositeBakeDependencies.VerifyContent(bounded, root, CancellationToken.None, budget: 1);
            Check(boundedAudit.Matched == 1 && boundedAudit.Unchecked == 1 && !boundedAudit.Mismatch,
                "Content hashing reports unverified inputs when the streaming read budget is exhausted");
            var oldWrite = File.GetLastWriteTimeUtc(last);
            byte oldByte = File.ReadAllBytes(last)[0];
            File.WriteAllBytes(last, new byte[] { (byte)(oldByte ^ 0xff) });
            File.SetLastWriteTimeUtc(last, oldWrite);
            var hiddenChange = CompositeBakeDependencies.VerifyContent(fingerprinted, root, CancellationToken.None);
            Check(hiddenChange.Changed == 1 && hiddenChange.Matched == 1 && hiddenChange.Mismatch,
                "A same-size same-timestamp edit is detected by the content audit");
            File.WriteAllBytes(last, new byte[] { oldByte });
            File.SetLastWriteTimeUtc(last, oldWrite);
            using var stopped = new CancellationTokenSource();
            stopped.Cancel();
            bool canceled = false;
            try { CompositeBakeDependencies.VerifyContent(fingerprinted, root, stopped.Token); }
            catch (OperationCanceledException) { canceled = true; }
            Check(canceled, "The deep content audit honors cancellation");
            File.AppendAllText(last, "changed");
            var modified = CompositeBakeDependencies.Inspect(restored, root);
            Check(modified.Version != original.Version && modified.Notice.Contains("changed") &&
                modified.Notice.Contains($"matte-{count - 1:D4}.png"),
                "Editing a late correction invalidates the bake dependency version");
            File.Delete(last);
            var missing = CompositeBakeDependencies.Inspect(restored, root);
            Check(missing.Version != modified.Version && missing.Notice.Contains("missing") &&
                missing.Notice.Contains($"matte-{count - 1:D4}.png"),
                "Deleting a late correction reports the missing dependency");
            Check(CompositeBakeDependencies.Capture(document, null, root).Any(x =>
                x.Path == $"project://matte-{count - 1:D4}.png" && x.Modified == 0),
                "A missing authored correction is included in newly captured metadata");
            using var malformed = JsonDocument.Parse("{\"dependencies\":[{\"path\":\"project://../outside.png\",\"modified\":1,\"bytes\":1}]}");
            var rejected = CompositeBakeDependencies.ReadManifest(malformed.RootElement);
            Check(CompositeBakeDependencies.Inspect(rejected, root).Notice.Contains("incomplete"),
                "Invalid manifest paths are not opened and cannot silently claim complete verification");
            layer.settings["tracking_path"] = "user://not-part-of-this-project.tres";
            var external = CompositeBakeDependencies.Capture(document, null, root);
            Check(external.Any(x => x.Path.Length == 0) && external.All(x => x.Path.Length == 0 || x.Path.StartsWith("project://", StringComparison.Ordinal)) &&
                CompositeBakeDependencies.Inspect(external, root).Notice.Contains("incomplete"),
                "External inputs produce an explicit incomplete notice without exposing private absolute paths");
        }
        finally { Directory.Delete(directory, true); }
    }
}
