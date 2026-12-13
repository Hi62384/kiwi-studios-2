using Godot;
using System;
using System.Threading;
using System.Threading.Tasks;

public partial class MotionTrackingWorkspace
{
    private Task<bool> PreviewReconstructedMesh(ArrayMesh mesh, bool points, CancellationToken cancellation)
    {
        return ShowGeometryPreview(new MeshInstance3D { Mesh = mesh }, mesh.GetAabb(), points, cancellation,
            points ? null : tabs => tabs.open_model(mesh), saving: true);
    }

    private void ChooseReconstructionPreview()
    {
        var picker = new FileDialog { Title = "Open Reconstructed Geometry", Access = FileDialog.AccessEnum.Resources,
            FileMode = FileDialog.FileModeEnum.OpenFile };
        picker.AddFilter("*.res, *.tres", "Mesh and Kiwi model resources");
        AddChild(picker);
        picker.Canceled += picker.QueueFree;
        picker.FileSelected += async path =>
        {
            picker.QueueFree();
            using var resource = ResourceLoader.Load(path, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
            if (resource is Mesh mesh)
            {
                bool points = mesh is ArrayMesh array && array.GetSurfaceCount() > 0 &&
                    array.SurfaceGetPrimitiveType(0) == Mesh.PrimitiveType.Points;
                await ShowGeometryPreview(new MeshInstance3D { Mesh = mesh }, mesh.GetAabb(), points, CancellationToken.None,
                    points ? null : tabs => tabs.open_model(path), saving: false);
            }
            else if (resource is KiwiModelDocument model)
            {
                var instance = model.instantiate_model();
                Aabb? bounds = null;
                Measure(instance, Transform3D.Identity);
                if (bounds is not { } extent)
                {
                    instance.Free();
                    _status.Text = "The model has no visible mesh geometry.";
                    return;
                }
                await ShowGeometryPreview(instance, extent, false, CancellationToken.None, tabs => tabs.open_model(path), saving: false);

                void Measure(Node node, Transform3D parent)
                {
                    var transform = node is Node3D visual ? parent * visual.Transform : parent;
                    if (node is Node3D { Visible: false }) return;
                    if (node is MeshInstance3D { Mesh: { } geometry })
                    {
                        var world = transform * geometry.GetAabb();
                        bounds = bounds?.Merge(world) ?? world;
                    }
                    foreach (var child in node.GetChildren()) Measure(child, transform);
                }
            }
            else _status.Text = "Choose a reconstructed mesh or Kiwi model.";
        };
        picker.PopupCentered(new Vector2I(650, 435));
    }

    private async Task<bool> ShowGeometryPreview(Node3D instance, Aabb bounds, bool points, CancellationToken cancellation,
        Func<ActorSceneTabs, bool>? editModel, bool saving)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        AcceptDialog dialog = saving ? new ConfirmationDialog() : new AcceptDialog();
        dialog.Title = "Reconstruction Preview";
        dialog.OkButtonText = saving ? "Continue to Save…" : "Close";
        var layout = new VBoxContainer { CustomMinimumSize = new Vector2(680, 440) };
        dialog.AddChild(layout);
        var view = new SubViewportContainer
        {
            Stretch = true, SizeFlagsVertical = SizeFlags.ExpandFill,
            TooltipText = "Right-drag to orbit, middle-drag to pan, scroll to zoom."
        };
        layout.AddChild(view);
        var viewport = new SubViewport { OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Once };
        view.AddChild(viewport);
        viewport.AddChild(instance);
        if (!points)
        {
            viewport.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-43, 33, 0), LightEnergy = 1.25f });
            viewport.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-30, -136, 0), LightEnergy = .45f });
        }
        var camera = new Camera3D();
        viewport.AddChild(camera);
        Vector3 center = bounds.GetCenter(), target = center;
        float extent = Math.Max(.01f, bounds.Size.Length());
        float yaw = .65f, pitch = .35f, distance = extent * 1.35f;
        var reset = new Button { Text = "Fit View" };
        var actions = new HBoxContainer();
        layout.AddChild(actions);
        actions.AddChild(reset);
        if (editModel != null && GetTree().GetFirstNodeInGroup("actor_scene_tabs") is ActorSceneTabs tabs)
        {
            var edit = new Button { Text = "Edit in Modeling Workspace" };
            actions.AddChild(edit);
            edit.Pressed += () =>
            {
                if (!GodotObject.IsInstanceValid(tabs) || !editModel(tabs)) return;
                Close(false);
            };
        }
        reset.Pressed += () => { target = center; distance = extent * 1.35f; UpdateCamera(); };
        view.Resized += () => viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        view.GuiInput += input =>
        {
            if (input is InputEventMouseMotion motion)
            {
                if ((motion.ButtonMask & MouseButtonMask.Right) != 0)
                {
                    yaw -= motion.Relative.X * .009f;
                    pitch = Math.Clamp(pitch + motion.Relative.Y * .009f, -1.5f, 1.5f);
                }
                else if ((motion.ButtonMask & MouseButtonMask.Middle) != 0)
                    target += (camera.Basis.Y * motion.Relative.Y - camera.Basis.X * motion.Relative.X) * (distance * .002f);
                else return;
            }
            else if (input is InputEventMouseButton { Pressed: true } button &&
                button.ButtonIndex is MouseButton.WheelDown or MouseButton.WheelUp)
                distance = Math.Clamp(distance * (button.ButtonIndex == MouseButton.WheelUp ? .85f : 1.18f),
                    extent * .02f, extent * 20);
            else return;
            view.AcceptEvent();
            UpdateCamera();
        };
        // Complete exactly once. Stop rendering before closing a preview
        // and defer its deletion until after the current signal dispatch.
        void Close(bool accepted)
        {
            viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            dialog.Hide();
            result.TrySetResult(accepted);
            if (!dialog.IsQueuedForDeletion()) dialog.QueueFree();
        }
        dialog.Confirmed += () => Close(true);
        dialog.Canceled += () => Close(false);
        dialog.CloseRequested += () => Close(false);
        dialog.TreeExiting += () => result.TrySetResult(false);
        AddChild(dialog);
        dialog.PopupCentered();
        camera.MakeCurrent();
        UpdateCamera();
        using var cancel = cancellation.Register(() => result.TrySetResult(false));
        bool accepted = await result.Task;
        if (GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion()) Close(false);
        return accepted && !cancellation.IsCancellationRequested;

        void UpdateCamera()
        {
            camera.Position = target + distance * new Vector3(Mathf.Sin(yaw) * Mathf.Cos(pitch),
                Mathf.Sin(pitch), Mathf.Cos(yaw) * Mathf.Cos(pitch));
            camera.Near = Math.Max(.001f, extent * .0001f);
            camera.Far = Math.Max(10, extent * 100);
            camera.LookAt(target);
            viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        }
    }
}
