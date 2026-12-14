using Godot;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public partial class SceneReconstructionTest
{
    // Render the real measured surface through Godot's native 3D renderer
    // and retain the source frame beside it. No generated illustration or
    // fabricated geometry is substituted for the reconstructed mesh.
    private async Task CaptureReconstruction(string name, FootageDepthSweep.View reference,
        FootageDepthFusion.Cloud surface, FootageDepthConsistency.DepthView[] verified, Vector2I size,
        FootageCameraCalibration.Intrinsics lens, float spacing, CancellationToken token)
    {
        if (DisplayServer.GetName() == "headless") return;
        string path = ProjectSettings.GlobalizePath("res://.godot/verification/reconstruction_visual");
        Directory.CreateDirectory(path);
        var atlas = await Task.Run(() => FootageTextureAtlas.Bake(surface, verified, size, lens, spacing,
            token, fillGaps: false), token);
        using var textureImage = Image.CreateFromData(atlas.Size, atlas.Size, false, Image.Format.Rgba8, atlas.Pixels);
        using var texture = ImageTexture.CreateFromImage(textureImage);
        using var mesh = atlas.Geometry.Mesh();
        using var material = new StandardMaterial3D
        {
            AlbedoTexture = texture, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled, TextureRepeat = false,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.Linear,
            Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor, AlphaScissorThreshold = .5f
        };
        mesh.SurfaceSetMaterial(0, material);
        var viewport = new SubViewport
        {
            OwnWorld3D = true, Size = size, TransparentBg = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always
        };
        AddChild(viewport);
        var instance = new MeshInstance3D { Mesh = mesh };
        viewport.AddChild(instance);
        var camera = new Camera3D
        {
            Transform = reference.Camera, Fov = (float)lens.VerticalFov,
            Near = Math.Max(.0001f, spacing * .05f),
            Far = Math.Max(100, (mesh.GetAabb().GetCenter() - reference.Camera.Origin).Length() + mesh.GetAabb().Size.Length() * 4)
        };
        viewport.AddChild(camera);
        camera.MakeCurrent();
        try
        {
            // Centered rectilinear captures are exact source-camera renders.
            // For off-center/anisotropic lenses, label the screenshot a
            // perspective inspection, not a calibrated pixel-overlay test.
            for (int i = 0; i < 3; i++)
            {
                token.ThrowIfCancellationRequested();
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            }
            using var rendered = viewport.GetTexture().GetImage();
            using var original = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgba8, reference.Rgba!);
            rendered.Convert(Image.Format.Rgba8);
            var rgba = rendered.GetData();
            int covered = 0;
            for (int i = 3; i < rgba.Length; i += 4) if (rgba[i] > 128) covered++;
            bool saved = original.SavePng(Path.Combine(path, name + "_source.png")) == Error.Ok &&
                rendered.SavePng(Path.Combine(path, name + "_source_view.png")) == Error.Ok;
            Check(saved && covered > size.X * size.Y * .005f,
                $"{name}: native textured surface renders {covered} visible pixels and saves a real source-view comparison");
            // Save/reopen the native mesh including its editable embedded
            // material, then exercise that exact resource from an orbit view.
            string asset = "res://.godot/verification/reconstruction_visual/" + name + "_mesh.res";
            var save = ResourceSaver.Save(mesh, asset, ResourceSaver.SaverFlags.Compress);
            using var loaded = save == Error.Ok ? ResourceLoader.Load<ArrayMesh>(asset, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) : null;
            Check(loaded is { } && loaded.GetSurfaceCount() == 1 &&
                loaded.SurfaceGetMaterial(0) is StandardMaterial3D { AlbedoTexture: not null },
                $"{name}: native captured mesh and projected texture survive a resource round trip");
            if (loaded != null) instance.Mesh = loaded;
            var bounds = mesh.GetAabb();
            float extent = Math.Max(.001f, bounds.Size.Length());
            var target = bounds.GetCenter();
            camera.Position = target + reference.Camera.Basis * new Vector3(.45f, .30f, 1.2f) * extent;
            camera.Near = extent * .0001f;
            camera.Far = extent * 20;
            camera.LookAt(target);
            for (int i = 0; i < 3; i++)
            {
                token.ThrowIfCancellationRequested();
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            }
            using var orbit = viewport.GetTexture().GetImage();
            orbit.Convert(Image.Format.Rgba8);
            var orbitPixels = orbit.GetData();
            int orbitCovered = 0;
            for (int i = 3; i < orbitPixels.Length; i += 4) if (orbitPixels[i] > 128) orbitCovered++;
            Check(orbit.SavePng(Path.Combine(path, name + "_orbit.png")) == Error.Ok && orbitCovered > 0,
                $"{name}: saved orbit view of the actual reconstructed scene ({orbitCovered} visible pixels)");
            instance.Mesh = null;
        }
        finally
        {
            viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            viewport.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }
}
