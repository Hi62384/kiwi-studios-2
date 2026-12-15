using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class CompositorProjectWorkflowTest
{
    private static FootageLumaFrame RotoTexture()
    {
        const int width = 128, height = 96;
        var rng = new Random(403);
        var pixels = new byte[width * height];
        for (int y = 12; y < height - 12; y++)
        for (int x = 12; x < width - 12; x++)
            pixels[y * width + x] = (byte)rng.Next(28, 228);
        return new FootageLumaFrame(width, height, pixels);
    }

    private void VerifyRotoMotion()
    {
        var source = RotoTexture();
        var changed = new byte[source.Pixels.Length];
        for (int y = 6; y < source.Height - 6; y++)
        for (int x = 0; x < source.Width; x++)
            changed[y * source.Width + x] = source.Read(x, y - (x < source.Width / 2 ? 5 : -4));
        using var shape = CompositeRoto.NewShape("Distorting subject");
        var initial = CompositeRoto.At(shape, 0);
        var tracked = CompositeRotoMotion.Follow(source, source with { Pixels = changed }, initial, 12);
        Check(tracked is { } pose &&
            MathF.Abs((pose.Points[0].Y - initial.Points[0].Y) * source.Height - 5) < 1.2f &&
            MathF.Abs((pose.Points[1].Y - initial.Points[1].Y) * source.Height + 4) < 1.2f,
            "Local roto tracking follows different parts of one deforming contour independently");
        Check(CompositeRotoMotion.Follow(source, source with { Pixels = new byte[changed.Length] }, initial, 12) == null,
            "Roto propagation stops when the selected subject is no longer visible");
        CompositeRoto.SetPose(shape, initial, 0, true);
        CompositeRoto.SetPose(shape, initial, .5, true);
        var forward = CompositeRotoTracking.Range(shape, .2, 1, 10, 1);
        var backward = CompositeRotoTracking.Range(shape, .3, 1, 10, -1);
        Check(forward.Length == 2 && Math.Abs(forward[^1] - .4) < 1e-6 &&
            backward.Length == 2 && Math.Abs(backward[^1] - .1) < 1e-6,
            "Generated roto key ranges stop before existing correction keys in either direction");
        CompositeRoto.SetPose(shape, initial, .3, insertKey: true, tracked: true);
        CompositeRoto.SetPose(shape, initial, .4, insertKey: true, tracked: true);
        var retrack = CompositeRotoTracking.Range(shape, .2, 1, 10, 1);
        CompositeRoto.SetPose(shape, initial with { Opacity = .7f }, .4);
        var afterCorrection = CompositeRotoTracking.Range(shape, .2, 1, 10, 1);
        Check(retrack.Length == 2 && afterCorrection.Length == 1 && Math.Abs(afterCorrection[0] - .3) < 1e-6 &&
            Mathf.IsEqualApprox(CompositeRoto.At(shape, .4).Opacity, .7f),
            "Retracking replaces automatic poses and stops at a manually corrected pose");
    }

    private async Task VerifyRotoTrackingDialog()
    {
        var workspace = new CompositingWorkspace();
        AddChild(workspace);
        try
        {
            await Frame();
            var source = RotoTexture();
            var size = new Vector2I(source.Width, source.Height);
            using var image = Image.CreateFromData(size.X, size.Y, false, Image.Format.L8, source.Pixels);
            using var doc = new CompositingDocument { canvas_size = size, duration = .5, frame_rate = 10 };
            var subject = Add(doc, CompositeLayer.Kind.Image, "Moving subject");
            subject.source_image = ImageTexture.CreateFromImage(image);
            var center = (Vector2)size * .5f;
            doc.set_layer_key(subject.id, "position", 0, center);
            doc.set_layer_key(subject.id, "position", .4, center + Vector2.Right * 16);
            workspace.open_source(doc, new Settings());
            workspace._add_layer((int)CompositeLayer.Kind.Mask);
            var savedMask = workspace.selected_id;
            workspace.inspector.GetChildren().OfType<Button>().Single(button => button.Text == "Edit Roto…")
                .EmitSignal(Button.SignalName.Pressed);
            await Frame();
            var dialog = workspace.GetChildren().OfType<ConfirmationDialog>().Single(item => item.Title == "Rotoscope");
            var forward = dialog.FindChildren("*", "Button", true, false).OfType<Button>()
                .Single(button => button.Text == "Track forward");
            forward.EmitSignal(Button.SignalName.Pressed);
            ulong deadline = Time.GetTicksMsec() + 15000;
            while (forward.Disabled && Time.GetTicksMsec() < deadline) await Frame();
            Check(!forward.Disabled, "Tracking the roto mask completes without blocking the editor");
            if (forward.Disabled) return;
            dialog.Hide();
            dialog.EmitSignal(ConfirmationDialog.SignalName.Confirmed);
            Settings Mask() => ((CompositeLayer)((CompositingDocument)workspace.document).layer(savedMask)!).settings;
            using var shapes = Mask()[CompositeRoto.Property].AsGodotArray();
            using var shape = shapes[0].AsGodotDictionary();
            var initial = CompositeRoto.At(shape, 0);
            var end = CompositeRoto.At(shape, .4);
            Check(shape["keys"].AsGodotArray().Count == 5 &&
                Math.Abs((end.Points[0].X - initial.Points[0].X) * size.X - 16) < 1.5f,
                "Track forward writes one editable pose per source sample where the subject moved");
            workspace.undo();
            bool removed = !Mask().ContainsKey(CompositeRoto.Property);
            workspace.redo();
            Check(removed && Mask().ContainsKey(CompositeRoto.Property),
                "Generated roto poses belong to one undoable Apply action");
        }
        finally { workspace.QueueFree(); }
    }

    private async Task VerifySubjectSuggestion(string model)
    {
        var workspace = new CompositingWorkspace();
        AddChild(workspace);
        try
        {
            await Frame();
            var size = new Vector2I(128, 128);
            using var image = Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8);
            image.Fill(Colors.Black);
            image.FillRect(new Rect2I(16, 32, 56, 64), Colors.White);
            using var doc = new CompositingDocument { canvas_size = size, duration = .5, frame_rate = 10 };
            Add(doc, CompositeLayer.Kind.Image, "Subject inference fixture").source_image = ImageTexture.CreateFromImage(image);
            workspace.open_source(doc, new Settings());
            workspace._add_layer((int)CompositeLayer.Kind.Mask);
            string mask = workspace.selected_id;
            workspace.inspector.GetChildren().OfType<Button>().Single(button => button.Text == "Edit Roto…")
                .EmitSignal(Button.SignalName.Pressed);
            await Frame();
            var dialog = workspace.GetChildren().OfType<ConfirmationDialog>().Single(item => item.Title == "Rotoscope");
            var suggest = (Button)dialog.FindChild("SuggestRotoSubject", true, false)!;
            suggest.EmitSignal(Button.SignalName.Pressed);
            var picker = dialog.GetChildren().OfType<FileDialog>().Single();
            picker.Hide();
            picker.EmitSignal(FileDialog.SignalName.FileSelected, model);
            ulong deadline = Time.GetTicksMsec() + 15000;
            while (suggest.Disabled && Time.GetTicksMsec() < deadline) await Frame();
            var adopt = dialog.FindChildren("*", "Button", true, false).OfType<Button>()
                .SingleOrDefault(button => button.Text == "Replace outline");
            var canvas = dialog.FindChildren("*", "Control", true, false).OfType<CompositeRotoCanvas>().Single();
            Check(!suggest.Disabled && adopt is { Visible: true, Disabled: false } &&
                canvas.Suggestions.Length > 0 && canvas.Suggestions[0].Length is >= 4 and <= 64 && Math.Abs(canvas.Suggestions[0].Min(point => point.X) - .125) < .04,
                "Local ONNX inference proposes an editable contour at the subject boundary");
            if (adopt is not { Visible: true, Disabled: false }) return;
            var bounds = new[] { new Vector2(.08f, .15f), new Vector2(.61f, .15f), new Vector2(.61f, .84f), new Vector2(.08f, .84f) };
            canvas.PoseChanged?.Invoke(canvas.Pose with { Points = bounds });
            var restrict = dialog.FindChildren("*", "CheckButton", true, false).OfType<CheckButton>()
                .Single(button => button.Text == "Shape bounds");
            restrict.ButtonPressed = true;
            suggest.EmitSignal(Button.SignalName.Pressed);
            deadline = Time.GetTicksMsec() + 15000;
            while (suggest.Disabled && Time.GetTicksMsec() < deadline) await Frame();
            Check(!suggest.Disabled && adopt is { Visible: true, Disabled: false } &&
                canvas.Suggestions.Length > 0 && Math.Abs(canvas.Suggestions[0].Min(point => point.X) - .125) < .04,
                "A region-scoped subject suggestion maps the cropped inference back to footage coordinates");
            if (adopt is not { Visible: true, Disabled: false }) return;
            adopt.EmitSignal(Button.SignalName.Pressed);
            dialog.Hide();
            dialog.EmitSignal(ConfirmationDialog.SignalName.Confirmed);
            Settings Mask() => ((CompositeLayer)((CompositingDocument)workspace.document).layer(mask)!).settings;
            using var shapes = Mask()[CompositeRoto.Property].AsGodotArray();
            using var shape = shapes[0].AsGodotDictionary();
            var pose = CompositeRoto.At(shape, 0);
            Check(shapes.Count == 1 && pose.Points.Length >= 4 && Math.Abs(pose.Points.Min(point => point.X) - .125) < .04,
                "Using the suggested outline replaces the unkeyed placeholder with editable geometry");
            workspace.undo();
            Check(!Mask().ContainsKey(CompositeRoto.Property), "One undo removes the committed suggestion");
            await Frame();
            workspace.inspector.GetChildren().OfType<Button>().Single(button => button.Text == "Edit Roto…")
                .EmitSignal(Button.SignalName.Pressed);
            await Frame();
            dialog = workspace.GetChildren().OfType<ConfirmationDialog>().Single(item => item.Title == "Rotoscope");
            suggest = (Button)dialog.FindChild("SuggestRotoSubject", true, false)!;
            canvas = dialog.FindChildren("*", "Control", true, false).OfType<CompositeRotoCanvas>().Single();
            canvas.PoseChanged?.Invoke(canvas.Pose with { Points = bounds });
            dialog.FindChildren("*", "CheckButton", true, false).OfType<CheckButton>()
                .Single(button => button.Text == "Shape bounds").ButtonPressed = true;
            suggest.EmitSignal(Button.SignalName.Pressed);
            picker = dialog.GetChildren().OfType<FileDialog>().Single();
            picker.Hide();
            picker.EmitSignal(FileDialog.SignalName.FileSelected, model);
            deadline = Time.GetTicksMsec() + 15000;
            while (suggest.Disabled && Time.GetTicksMsec() < deadline) await Frame();
            var alphaPreview = dialog.FindChildren("*", "CheckButton", true, false).OfType<CheckButton>()
                .Single(button => button.Text == "Preview soft alpha");
            alphaPreview.ButtonPressed = true;
            Check(canvas.SoftSuggestion is { } texture && texture.GetWidth() == size.X,
                "Subject alpha preview covers the full composition with the cropped scores in place");
            dialog.FindChildren("*", "Button", true, false).OfType<Button>()
                .Single(button => button.Text == "Add Soft Mask Layer").EmitSignal(Button.SignalName.Pressed);
            var composition = (CompositingDocument)workspace.document;
            string alphaId = workspace.selected_id;
            var created = (CompositeLayer)composition.layer(alphaId)!;
            using var savedAlpha = created.source_image?.GetImage();
            float inside = savedAlpha?.GetPixel(48, 64).A ?? -1;
            float outside = savedAlpha?.GetPixel(124, 62).A ?? -1;
            float different = savedAlpha?.GetPixel(48, 18).A ?? -1;
            Check(created.kind == (int)CompositeLayer.Kind.Mask && savedAlpha != null &&
                outside is >= 0 and < .01f && inside is > .1f and < .95f && inside > different + .1f,
                $"The subject mask embeds fractional scores and stays transparent outside the analyzed crop ({inside:F3}/{outside:F3}/{different:F3})");
            var subject = composition.layers.OfType<CompositeLayer>().Single(layer => layer.name == "Subject inference fixture");
            subject.mask_id = alphaId;
            var conditioned = workspace.evaluator.evaluate(composition, 0, false);
            float rendered = conditioned?.image?.GetPixel(48, 64).A ?? -1;
            float blank = conditioned?.image?.GetPixel(124, 62).A ?? -1;
            Check(inside >= 0 && Math.Abs(rendered - inside) < .015 && blank is >= 0 and < .01f,
                $"The standard layer matte preserves fractional subject coverage ({rendered:F3}/{blank:F3}) {workspace.evaluator.last_error}");
            workspace.undo();
            Check(((CompositingDocument)workspace.document).layer(alphaId) == null,
                "Adding the subject soft mask is one undoable composition edit");
        }
        finally { workspace.QueueFree(); }
    }
}
