using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

public partial class MotionTrackingTest
{
    private void CheckAlignedDepthFusion()
    {
        FootageDepthConsistency.DepthView View(Vector2I size, Transform3D camera,
            FootageCameraCalibration.Intrinsics calibration, Color color, bool outlier)
        {
            int count = size.X * size.Y;
            var depth = new float[count];
            var rgba = new byte[count * 4];
            for (int y = 0; y < size.Y; y++)
            for (int x = 0; x < size.X; x++)
            {
                int index = y * size.X + x;
                var ray = FootageCameraCalibration.WorldRay(calibration, camera,
                    new Vector2((x + .5f) / size.X, (y + .5f) / size.Y));
                var point = camera.Origin + ray * ((-4 - camera.Origin.Z) / ray.Z);
                depth[index] = -(camera.AffineInverse() * point).Z;
                if (outlier && x > size.X / 2 && x <= size.X / 2 + 3 && y > size.Y / 2 && y <= size.Y / 2 + 3)
                    depth[index] += .8f;
                rgba[index * 4] = (byte)Mathf.RoundToInt(color.R * 255);
                rgba[index * 4 + 1] = (byte)Mathf.RoundToInt(color.G * 255);
                rgba[index * 4 + 2] = (byte)Mathf.RoundToInt(color.B * 255);
                rgba[index * 4 + 3] = 255;
            }
            return new FootageDepthConsistency.DepthView(new FootageDepthSweep.View(camera, Array.Empty<byte>(), rgba),
                new FootageDepthSweep.Result(depth, Enumerable.Repeat((byte)255, count).ToArray(), count), 0, size, calibration);
        }
        var firstLens = new FootageCameraCalibration.Intrinsics(47, 1.5, new Vector2(.47f, .5f), -.03, .01);
        var secondLens = new FootageCameraCalibration.Intrinsics(54, 1.25, new Vector2(.53f, .46f), -.06, .015, .004, -.002);
        var a = new Transform3D(Basis.Identity, new Vector3(-.3f, 0, 0));
        var b = new Transform3D(Basis.FromEuler(new Vector3(.035f, -.08f, 0)), new Vector3(.45f, .1f, -.12f));
        var first = View(new Vector2I(45, 30), a, firstLens, new Color(.7f, .45f, .5f), false);
        var second = View(new Vector2I(40, 32), b, secondLens, new Color(.3f, .45f, .8f), true);
        var fused = MotionTrackingWorkspace.FuseAlignedViews(new[] { first, second }, .09f, true, true, default);
        Check(fused.Cloud is { ViewsUsed: 2, Geometry.Indices.Length: > 120 } mesh &&
            mesh.Geometry.Vertices.All(point => Math.Abs(point.Z + 4) < .07f),
            "Two aligned shots with different lenses and image sizes fuse into the same surface and reject false depth");
        Check(fused.Atlas is { Geometry.UV.Length: > 120 } atlas &&
            atlas.Pixels.Where((_, i) => i % 4 == 3).Any(alpha => alpha == 255),
            "Aligned views project source colors into the embedded texture atlas");
        var displaced = View(new Vector2I(40, 32), b.Translated(Vector3.Right * 80), secondLens, Colors.Blue, false);
        Check(MotionTrackingWorkspace.FuseAlignedViews(new[] { first, displaced }, .09f, false, false, default).Cloud == null,
            "Depth maps without spatial overlap return a clear fusion failure");
    }

    private async Task CheckAlignedDepthWorkflow(MotionTrackingWorkspace workspace, string folder, List<string> written,
        Func<Task<ActorProjectResourceSaveDialog>> assetPicker)
    {
        var dimensions = new Vector2I(48, 36);
        string first = folder.PathJoin("Aligned reference.exr"), second = folder.PathJoin("Aligned peer depth.res");
        string peerFile = folder.PathJoin("Aligned peer shot.tres"), output = folder.PathJoin("Aligned points.res");
        written.AddRange(new[] { first, second, peerFile, output });
        using var peer = workspace.document.Snapshot();
        double peerTime = peer.camera_samples[1]["time"].AsDouble();
        peer.cursor = peerTime;
        peer.title = "Aligned peer shot";
        Check(ResourceSaver.Save(peer, peerFile) == Error.Ok, "The second calibrated shot can be picked as a saved resource");
        float[] DepthFor(int index)
        {
            var pose = peer.camera_samples[index]["pose"].AsTransform3D();
            var lens = MotionTrackingWorkspace.Lens(peer);
            var inverse = pose.AffineInverse();
            return Enumerable.Range(0, dimensions.X * dimensions.Y).Select(pixel =>
            {
                var ray = FootageCameraCalibration.WorldRay(lens, pose,
                    new Vector2((pixel % dimensions.X + .5f) / dimensions.X, (pixel / dimensions.X + .5f) / dimensions.Y));
                var hit = pose.Origin + ray * ((-4 - pose.Origin.Z) / ray.Z);
                return -(inverse * hit).Z;
            }).ToArray();
        }
        for (int index = 0; index < 2; index++)
        {
            using var depth = Image.CreateFromData(dimensions.X, dimensions.Y, false, Image.Format.Rf,
                FootageMonocularDepth.ToBytes(DepthFor(index)));
            if (index == 0)
            {
                if (depth.SaveExr(first, true) != Error.Ok) throw new InvalidOperationException("The aligned-depth fixture could not save its EXR.");
                continue;
            }
            using var asset = new KiwiFootageDepthMap { Samples = depth, FootagePath = peer.footage, SourceTime = peerTime,
                CameraPose = peer.camera_samples[index]["pose"].AsTransform3D(), HasAlignedCamera = true, VerticalFov = peer.camera_fov,
                LensAspect = peer.camera_aspect, Principal = peer.camera_principal, Radial = peer.camera_radial, Tangential = peer.camera_tangential };
            if (ResourceSaver.Save(asset, second) != Error.Ok) throw new InvalidOperationException("The aligned-depth fixture could not save its depth asset.");
            string invalid = folder.PathJoin("Invalid aligned depth.res");
            written.Add(invalid);
            asset.CameraPose = new Transform3D(Basis.FromScale(new Vector3(1, 0, 1)), Vector3.Zero);
            bool saved = ResourceSaver.Save(asset, invalid) == Error.Ok;
            var invalidAsset = KiwiFootageDepthMap.LoadAsset(invalid);
            Check(saved && invalidAsset == null, "An aligned depth asset with a singular camera is rejected before projection");
        }

        workspace.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(control => control.Text == "Fuse aligned depth maps…").EmitSignal(BaseButton.SignalName.Pressed);
        var dialog = workspace.GetNode<ConfirmationDialog>("AlignedDepthFusion");
        Check(dialog.GetOkButton().Disabled, "Aligned depth fusion waits for a second camera and both depth files");
        dialog.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(control => control.Text == "Choose tracking shot…").EmitSignal(BaseButton.SignalName.Pressed);
        dialog.GetChildren().OfType<ActorProjectFilePicker>().Single()._resolve(peerFile);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        var maps = dialog.FindChildren("*", "Button", true, false).OfType<Button>()
            .Where(control => control.Text == "Choose depth map…").ToArray();
        for (int index = 0; index < maps.Length; index++)
        {
            maps[index].EmitSignal(BaseButton.SignalName.Pressed);
            var chooser = dialog.GetChildren().OfType<FileDialog>().Single(item => !item.IsQueuedForDeletion());
            chooser.Hide();
            chooser.EmitSignal(FileDialog.SignalName.FileSelected, index == 0 ? first : second);
        }
        var options = dialog.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>()
            .Single(control => control.GetItemText(0) == "Textured surface");
        options.Select(2);
        Check(dialog.FindChildren("*", "Button", true, false).OfType<Button>()
            .Any(control => control.Text == "Saved camera" && control.Disabled),
            "An aligned depth resource supplies its recorded camera, frame and lens automatically");
        Check(!dialog.GetOkButton().Disabled, "Two calibrated frame and depth pairs enable a reconstruction");
        dialog.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
        // The current UI previews fused geometry before opening the save
        // picker. Drive the real confirmation rather than waiting for a
        // picker that cannot appear until the preview is accepted.
        ulong deadline = Time.GetTicksMsec() + 50_000;
        ConfirmationDialog? preview = null;
        while (Time.GetTicksMsec() < deadline)
        {
            preview = workspace.GetChildren().OfType<ConfirmationDialog>()
                .FirstOrDefault(window => window.Visible && window.Title == "Reconstruction Preview");
            if (preview != null) break;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        Check(preview != null, "Aligned depth fusion opens the interactive reconstruction preview");
        if (preview == null) throw new InvalidOperationException("Aligned depth preview did not open: " +
            (workspace.FindChild("TrackingStatus", true, false) as Label)?.Text);
        preview.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
        (await assetPicker())._resolve(output);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        using var resource = ResourceLoader.Load<ArrayMesh>(output, cacheMode: ResourceLoader.CacheMode.Ignore);
        using var geometry = resource.SurfaceGetArrays(0);
        var points = geometry[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var colors = geometry[(int)Mesh.ArrayType.Color].AsColorArray();
        Check(resource.SurfaceGetPrimitiveType(0) == Mesh.PrimitiveType.Points && points.Length > 300 &&
            points.All(point => Math.Abs(point.Z + 4) < .08) && colors.Length == points.Length,
            "The aligned depth dialog saves a colored point cloud projected into the shared world");
    }
}
