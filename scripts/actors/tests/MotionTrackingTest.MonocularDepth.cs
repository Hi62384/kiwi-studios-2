using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

public partial class MotionTrackingTest
{
    private async Task CheckMonocularDepth(MotionTrackingWorkspace workspace, string output)
    {
        var mapped = FootageMonocularDepth.ToApproximateDepth(new[] { 0f, .5f, 1f }, 2, 10);
        Check(Mathf.IsEqualApprox(mapped[0], 10) && Mathf.IsEqualApprox(mapped[1], 10f / 3) &&
            Mathf.IsEqualApprox(mapped[2], 2), "Monocular depth maps its normalized relative output through the selected distance range");
        string model = System.Environment.GetEnvironmentVariable("KIWI_TEST_DEPTH_MODEL") ?? "";
        if (model.Length == 0) return;

        async Task<T> WaitForWindow<T>(Node parent, string? name = null) where T : Window
        {
            ulong deadline = Time.GetTicksMsec() + 25_000;
            while (Time.GetTicksMsec() < deadline)
            {
                var match = parent.GetChildren().OfType<T>().FirstOrDefault(window => window.Visible &&
                    (name == null || window.Name == name));
                if (match != null) return match;
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            throw new InvalidOperationException($"Opening the {name ?? typeof(T).Name} window timed out.");
        }

        workspace.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(button => button.Text == "Estimate Relative Depth…").EmitSignal(BaseButton.SignalName.Pressed);
        var setup = await WaitForWindow<ConfirmationDialog>(workspace, "MonocularDepth");
        setup.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(button => button.Text.StartsWith("Choose Depth Anything")).EmitSignal(BaseButton.SignalName.Pressed);
        var picker = await WaitForWindow<FileDialog>(setup);
        picker.Hide();
        picker.EmitSignal(FileDialog.SignalName.FileSelected, model);
        setup.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
        var preview = await WaitForWindow<ConfirmationDialog>(workspace, "PreviewMonocularDepth");
        var view = (TextureRect)preview.FindChild("RelativeDepthImage", true, false);
        using var pixels = view.Texture.GetImage();
        var values = pixels.GetData();
        Check(pixels.GetSize() == new Vector2I(Width, Height) && values.Min() < 10 && values.Max() > 245,
            "The local model reads the chosen footage frame and displays an aligned relative depth preview");
        var distances = preview.FindChildren("*", "SpinBox", true, false).OfType<SpinBox>().ToArray();
        distances[0].Value = 22;
        Check(preview.GetOkButton().Disabled, "The relative depth preview rejects an inverted distance range");
        distances[0].Value = 2;
        distances[1].Value = 10;
        preview.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
        var destination = await WaitForWindow<ActorProjectResourceSaveDialog>(workspace);
        Check(destination.format_picker is { ItemCount: >= 3 }, "Depth estimates offer both EXR and reusable depth resources");
        destination._resolve(output);
        ulong saveDeadline = Time.GetTicksMsec() + 5000;
        while (!Godot.FileAccess.FileExists(output) && Time.GetTicksMsec() < saveDeadline)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        var asset = KiwiFootageDepthMap.LoadAsset(output);
        using var saved = asset?.CopySamples();
        Check(saved != null && saved.GetSize() == pixels.GetSize() &&
            saved.GetPixel(20, 25).R >= 2 && saved.GetPixel(20, 25).R <= 10,
            "The depth preview saves floating-point samples inside a reusable project resource");
        Check(asset is { SourceMethod: KiwiFootageDepthMap.Method.Monocular } &&
            asset.ApproximateRange == new Vector2(2, 10) && asset.FootagePath == workspace.document.footage &&
            Math.Abs(asset.SourceTime - .5) < .001 && asset.HasAlignedCamera,
            "A reusable depth estimate records its source frame, relative scale and optional camera");
        bool thumbnails = true;
        for (int reload = 0; reload < 12; reload++)
        {
            if (reload % 4 == 0)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            using var texture = await ProjectFileThumbnailRequest.Load(workspace, output);
            using var previewImage = texture?.GetImage();
            thumbnails &= previewImage != null && previewImage.GetWidth() == Width && previewImage.GetHeight() == Height;
        }
        Check(thumbnails && asset?.Samples?.GetFormat() == Image.Format.Rf,
            "Repeated depth thumbnails preserve the original floating-point map");

        string replacementPath = output.GetBaseDir().PathJoin($"Preview update {ActorData.new_id()}.res");
        try
        {
            using var raster = Image.CreateEmpty(12, 12, false, Image.Format.Rf);
            raster.Fill(new Color(4, 0, 0, 1));
            using var replacement = new KiwiFootageDepthMap { Samples = raster };
            Check(ResourceSaver.Save(replacement, replacementPath) == Error.Ok, "The preview replacement fixture saves");
            using var initial = await ProjectFileThumbnailRequest.Load(workspace, replacementPath);
            using var initialImage = initial?.GetImage();
            raster.FillRect(new Rect2I(0, 0, 6, 12), new Color(8, 0, 0, 1));
            Check(ResourceSaver.Save(replacement, replacementPath) == Error.Ok, "A replacement depth asset saves to the same path");
            using var refreshed = await ProjectFileThumbnailRequest.Load(workspace, replacementPath);
            using var refreshedImage = refreshed?.GetImage();
            var shared = KiwiFootageDepthMap.LoadAsset(replacementPath);
            using var samples = shared?.CopySamples();
            Check(initialImage != null && refreshedImage != null &&
                !initialImage.GetPixel(1, 1).IsEqualApprox(refreshedImage.GetPixel(1, 1)) && samples?.GetPixel(1, 1).R == 8,
                "Replacing a saved depth asset updates both its thumbnail and its reusable samples");
            GC.KeepAlive(asset);
        }
        finally { DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(replacementPath)); }
    }
}
