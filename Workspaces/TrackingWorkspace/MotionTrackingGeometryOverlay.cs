using Godot;
using System;
using System.Collections.Generic;

public partial class MotionTrackingWorkspace
{
    private enum OverlayMode { Footage, Overlay, Geometry, Split }
    private (Vector3 Start, Vector3 End)[] _geometryEdges = [];
    private string _geometryFootage = "";
    private string _geometryName = "";
    private string _geometryPath = "";
    private OverlayMode _geometryMode;

    private void OpenReconstructionOverlay()
    {
        var dialog = new AcceptDialog { Title = "Reconstruction Overlay", OkButtonText = "Close" };
        var layout = new VBoxContainer { CustomMinimumSize = new Vector2(380, 0) };
        dialog.AddChild(layout);
        var choose = new Button { Text = _geometryName.Length == 0 ? "Choose Reconstructed Mesh…" : _geometryName };
        layout.AddChild(choose);
        var mode = new OptionButton();
        foreach (string label in new[] { "Footage only", "Footage and geometry", "Geometry only", "Side by side" }) mode.AddItem(label);
        mode.Select((int)_geometryMode);
        layout.AddChild(mode);
        var clear = new Button { Text = "Clear Mesh", Disabled = _geometryEdges.Length == 0 };
        layout.AddChild(clear);
        var status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        layout.AddChild(status);
        var send = new Button { Text = "Add Proxy to Scene", Disabled = _geometryPath.Length == 0 };
        layout.AddChild(send);
        send.Pressed += () =>
        {
            if (_geometryFootage != document.footage) { status.Text = "Choose a mesh for the current footage."; return; }
            var mesh = ResourceLoader.Load<ArrayMesh>(_geometryPath);
            if (mesh == null) { status.Text = "The reconstructed mesh could not be loaded."; return; }
            var role = mesh.GetMeta("reconstruction_role", "").AsString();
            if (role is not ("Render Geometry" or "Collision Proxy" or "Occlusion Proxy"))
            {
                status.Text = "Choose a mesh saved as render geometry, an occlusion proxy, or a collision proxy.";
                return;
            }
            if (role == "Collision Proxy" && CollisionTriangleCount(mesh) is <= 0 or > 4096)
            {
                status.Text = "A collision proxy needs 1–4,096 triangles. Use a simplified proxy mesh.";
                return;
            }
            dialog.QueueFree();
            EmitSignal(SignalName.use_proxy_in_scene, document, mesh);
        };
        mode.ItemSelected += item => { _geometryMode = (OverlayMode)item; RefreshOverlay(); };
        clear.Pressed += () =>
        {
            _geometryEdges = [];
            _geometryName = _geometryFootage = "";
            _geometryPath = "";
            _geometryMode = OverlayMode.Footage;
            mode.Select(0);
            clear.Disabled = true;
            send.Disabled = true;
            choose.Text = "Choose Reconstructed Mesh…";
            status.Text = "";
            RefreshOverlay();
        };
        choose.Pressed += () =>
        {
            var picker = new FileDialog { Title = "Choose Reconstructed Mesh", Access = FileDialog.AccessEnum.Resources,
                FileMode = FileDialog.FileModeEnum.OpenFile };
            picker.AddFilter("*.res, *.tres", "Mesh resources");
            dialog.AddChild(picker);
            picker.Canceled += picker.QueueFree;
            picker.FileSelected += path =>
            {
                picker.QueueFree();
                using var resource = ResourceLoader.Load(path, cacheMode: ResourceLoader.CacheMode.Ignore);
                if (resource is not ArrayMesh mesh)
                {
                    status.Text = "Choose a saved triangle mesh from this reconstruction.";
                    return;
                }
                if (IsLocalReconstructionMesh(mesh))
                {
                    status.Text = "This mesh uses the stereo pair's local coordinates. Align it to the shot before using it as an overlay.";
                    return;
                }
                var edges = GetOverlayEdges(mesh);
                if (edges.Length == 0) { status.Text = "The mesh has no usable triangle edges."; return; }
                _geometryEdges = edges;
                _geometryFootage = document.footage;
                _geometryName = path.GetFile();
                _geometryPath = path;
                _geometryMode = OverlayMode.Overlay;
                choose.Text = _geometryName;
                clear.Disabled = false;
                send.Disabled = false;
                mode.Select(1);
                status.Text = $"{edges.Length:N0} edges · Using the solved camera at the playhead.";
                RefreshOverlay();
            };
            picker.PopupCentered(new Vector2I(650, 430));
        };
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        AddChild(dialog);
        dialog.PopupCentered();
    }

    internal static bool IsLocalReconstructionMesh(ArrayMesh mesh)
    {
        // Read metadata written by the existing depth-mesh path, including
        // meshes already saved from independent pairs.
        if (!mesh.HasMeta("reconstruction_sources")) return false;
        using var metadata = mesh.GetMeta("reconstruction_sources");
        if (metadata.VariantType != Variant.Type.Array) return false;
        using var sources = metadata.AsGodotArray();
        foreach (var value in sources)
        {
            if (value.VariantType != Variant.Type.Dictionary) continue;
            using var source = value.AsGodotDictionary();
            if (source.GetValueOrDefault("local_pair_frame", false).AsBool()) return true;
        }
        return false;
    }

    private static long CollisionTriangleCount(ArrayMesh mesh)
    {
        long count = 0;
        for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
        {
            if (mesh.SurfaceGetPrimitiveType(surface) != Mesh.PrimitiveType.Triangles) return 0;
            int indices = mesh.SurfaceGetArrayIndexLen(surface);
            count += (indices > 0 ? indices : mesh.SurfaceGetArrayLen(surface)) / 3;
        }
        return count;
    }

    private static (Vector3 Start, Vector3 End)[] GetOverlayEdges(ArrayMesh mesh)
    {
        const int budget = 6000;
        int surfaces = mesh.GetSurfaceCount();
        var result = new List<(Vector3 Start, Vector3 End)>();
        for (int surface = 0; surface < surfaces && result.Count < budget; surface++)
        {
            if (mesh.SurfaceGetPrimitiveType(surface) != Mesh.PrimitiveType.Triangles) continue;
            using var arrays = mesh.SurfaceGetArrays(surface);
            var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var indexValue = arrays[(int)Mesh.ArrayType.Index];
            var indices = indexValue.VariantType == Variant.Type.PackedInt32Array ? indexValue.AsInt32Array() : [];
            int count = (indices.Length == 0 ? vertices.Length : indices.Length) / 3;
            int limit = Math.Max(1, budget / Math.Max(1, surfaces * 3));
            int step = Math.Max(1, (int)Math.Ceiling(count / (double)limit));
            var collected = new HashSet<(int, int)>();
            for (int triangle = 0; triangle < count && result.Count + 2 < budget; triangle += step)
            {
                int a = Vertex(3 * triangle), b = Vertex(3 * triangle + 1), c = Vertex(3 * triangle + 2);
                Edge(a, b); Edge(b, c); Edge(c, a);
            }
            int Vertex(int index) => indices.Length == 0 ? index : indices[index];
            void Edge(int a, int b)
            {
                if ((uint)a >= (uint)vertices.Length || (uint)b >= (uint)vertices.Length || a == b ||
                    !vertices[a].IsFinite() || !vertices[b].IsFinite() ||
                    !collected.Add((Math.Min(a, b), Math.Max(a, b)))) return;
                result.Add((vertices[a], vertices[b]));
            }
        }
        return result.ToArray();
    }

    private void RefreshGeometryOverlay()
    {
        bool active = _geometryEdges.Length > 0 && _geometryFootage == document.footage &&
            _geometryMode != OverlayMode.Footage;
        _canvas.SourceSize = document.source_frame_size;
        _canvas.SplitGeometry = active && _geometryMode == OverlayMode.Split;
        _canvas.ShowFootage = !active || _geometryMode != OverlayMode.Geometry;
        _canvas.ShowTrackMarks = _canvas.ShowFootage;
        if (!active || CameraAt(document, document.cursor, .75 / FrameRate()) is not { } camera)
        {
            _canvas.GeometryLines = [];
            return;
        }
        var inverse = camera.AffineInverse();
        var lens = Lens(document);
        int segments = lens.HasDistortion ? 3 : 1;
        var lines = new List<Vector2>(_geometryEdges.Length * segments * 2);
        foreach (var edge in _geometryEdges)
        {
            var start = inverse * edge.Start;
            var end = inverse * edge.End;
            if (!ClipOverlayNearPlane(ref start, ref end)) continue;
            var last = FootageCameraCalibration.ProjectCameraSpace(lens, start);
            for (int i = 1; i <= segments; i++)
            {
                var next = FootageCameraCalibration.ProjectCameraSpace(lens, start.Lerp(end, (float)i / segments));
                if (last.IsFinite() && next.IsFinite() && ClipFrame(last, next, out var a, out var b))
                {
                    lines.Add(a);
                    lines.Add(b);
                }
                last = next;
            }
        }
        _canvas.GeometryLines = lines.ToArray();
    }

    internal static bool ClipOverlayNearPlane(ref Vector3 start, ref Vector3 end)
    {
        const float nearZ = -.0001f;
        if (!start.IsFinite() || !end.IsFinite() || start.Z > nearZ && end.Z > nearZ) return false;
        if (start.Z > nearZ)
        {
            start = start.Lerp(end, (nearZ - start.Z) / (end.Z - start.Z));
            start.Z = nearZ;
        }
        else if (end.Z > nearZ)
        {
            end = end.Lerp(start, (nearZ - end.Z) / (start.Z - end.Z));
            end.Z = nearZ;
        }
        return true;
    }

    private static bool ClipFrame(Vector2 start, Vector2 end, out Vector2 a, out Vector2 b)
    {
        var delta = end - start;
        a = b = default;
        if (!delta.IsFinite()) return false;
        float enter = 0, leave = 1;
        for (int axis = 0; axis < 2; axis++)
        {
            if (Math.Abs(delta[axis]) < 1e-8f)
            {
                if (start[axis] is < 0 or > 1) return false;
                continue;
            }
            float first = -start[axis] / delta[axis], last = (1 - start[axis]) / delta[axis];
            enter = Math.Max(enter, Math.Min(first, last));
            leave = Math.Min(leave, Math.Max(first, last));
            if (enter > leave) return false;
        }
        a = start + delta * enter;
        b = start + delta * leave;
        return true;
    }
}
