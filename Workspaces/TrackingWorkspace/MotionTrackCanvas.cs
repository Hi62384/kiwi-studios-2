using Godot;
using System;
using System.Collections.Generic;

public partial class MotionTrackCanvas : Control
{
    internal Texture2D? Frame { get; set; }
    internal bool ShowFootage { get; set; } = true;
    internal bool ShowTrackMarks { get; set; } = true;
    internal bool SplitGeometry { get; set; }
    internal Vector2I SourceSize { get; set; }
    internal Vector2[] GeometryLines { get; set; } = Array.Empty<Vector2>();
    internal IReadOnlyList<(Vector2 Point, bool Selected, bool Lost)> Markers { get; set; } =
        Array.Empty<(Vector2, bool, bool)>();
    internal Rect2 FeatureRegion { get; set; }
    internal Rect2[] CameraExclusions { get; set; } = Array.Empty<Rect2>();
    internal Vector2[] Plane { get; set; } = Array.Empty<Vector2>();
    internal Vector2[] PlaneGrid { get; set; } = Array.Empty<Vector2>();
    internal Vector2[] ProxyBoundary { get; set; } = Array.Empty<Vector2>();
    internal Rect2? ProxyOpening { get; set; }
    internal Vector2[] ObjectOutline { get; set; } = Array.Empty<Vector2>();
    internal bool DrawObjectRegion { get; set; }
    internal Action<Rect2>? ObjectRegionSelected { get; set; }
    private Vector2? _objectStart;
    private Vector2 _objectEnd;
    internal IReadOnlyList<Vector2[]> Trail { get; set; } = Array.Empty<Vector2[]>();
    internal (Vector2 Start, Vector2 End)[] Skeleton { get; set; } = Array.Empty<(Vector2, Vector2)>();
    internal readonly record struct Reprojection(Vector2 Predicted, Vector2? Observed);
    internal Reprojection[] Reconstructed { get; set; } = Array.Empty<Reprojection>();
    internal Action<Vector2>? PlacePoint { get; set; }

    private Rect2 Picture(bool geometry = false)
    {
        Vector2 dimensions = Frame?.GetSize() ?? (Vector2)SourceSize;
        if (dimensions.X <= 0 || dimensions.Y <= 0) return new Rect2();
        var area = SplitGeometry ? new Vector2(Size.X * .5f, Size.Y) : Size;
        var origin = SplitGeometry && geometry ? new Vector2(area.X, 0) : Vector2.Zero;
        float k = Math.Min(area.X / dimensions.X, area.Y / dimensions.Y);
        return new Rect2(origin + (area - dimensions * k) / 2, dimensions * k);
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color("0a121c"));
        var picture = Picture();
        if (!picture.HasArea()) return;
        if (ShowFootage && Frame != null) DrawTextureRect(Frame, picture, false);
        Vector2 Project(Vector2 normalized) => picture.Position + normalized * picture.Size;
        if (SplitGeometry)
            DrawLine(new Vector2(Size.X * .5f, 0), new Vector2(Size.X * .5f, Size.Y), new Color("364756"));
        if (GeometryLines.Length > 0)
        {
            var geometryPicture = Picture(true);
            DrawMultiline(Array.ConvertAll(GeometryLines, point => geometryPicture.Position + point * geometryPicture.Size),
                new Color(.42f, .91f, .81f, .85f), 1.5f, true);
        }
        if (!ShowTrackMarks) return;
        if (FeatureRegion.HasArea())
            DrawRect(new Rect2(Project(FeatureRegion.Position), FeatureRegion.Size * picture.Size), new Color("6ebdc8"), false, 1);
        foreach (var excluded in CameraExclusions)
        {
            if (!excluded.HasArea()) continue;
            var rect = new Rect2(Project(excluded.Position), excluded.Size * picture.Size);
            DrawRect(rect, new Color(.9f,.3f,.25f,.12f));
            DrawRect(rect, new Color("df7d75"), false, 1);
        }
        if (Plane.Length == 4)
        {
            var outline = Array.ConvertAll(Plane, Project);
            DrawColoredPolygon(outline, new Color(.33f, .83f, .71f, .15f));
            if (PlaneGrid.Length > 0)
                DrawMultiline(Array.ConvertAll(PlaneGrid, Project), new Color(.4f, .85f, .84f, .6f), 1, true);
            DrawPolyline(new[] { outline[0], outline[1], outline[2], outline[3], outline[0] }, new Color("7adae4"), 2, true);
        }
        if (ProxyBoundary.Length > 0)
        {
            var outline = Array.ConvertAll(ProxyBoundary, Project);
            if (outline.Length > 1) DrawPolyline(outline, new Color("ffd28a"), 2, true);
            if (outline.Length > 2) DrawLine(outline[^1], outline[0], new Color("ffd28a"), 2, true);
            foreach (var corner in outline) DrawCircle(corner, 4, new Color("ffd28a"));
        }
        if (ProxyOpening is { } opening)
        {
            var bounds = new Rect2(Project(opening.Position), opening.Size * picture.Size);
            DrawRect(bounds, new Color(.94f, .4f, .42f, .2f));
            DrawRect(bounds, new Color("ff777e"), false, 2);
        }
        if (ObjectOutline.Length == 4)
        {
            var outline = Array.ConvertAll(ObjectOutline, Project);
            DrawPolyline(new[] { outline[0], outline[1], outline[2], outline[3], outline[0] }, new Color("ffd47d"), 2, true);
        }
        if (DrawObjectRegion && _objectStart is { } start)
        {
            var region = new Rect2(Project(start), Project(_objectEnd) - Project(start)).Abs();
            DrawRect(region, new Color(1, .83f, .5f, .16f));
            DrawRect(region, new Color("ffd47d"), false, 2);
        }
        foreach (var segment in Trail)
            if (segment.Length > 1) DrawPolyline(Array.ConvertAll(segment, Project), new Color("ffe29a"), 1.5f, true);
        foreach (var (jointA, jointB) in Skeleton)
            DrawLine(Project(jointA), Project(jointB), new Color("#84a8ff"), 2, true);
        foreach (var (point, selected, lost) in Markers)
        {
            var center = Project(point);
            var color = lost ? new Color("ef8471") : selected ? new Color("ffd47d") : new Color("79dfc7");
            DrawCircle(center, selected ? 7 : 5, new Color("101820"));
            DrawArc(center, selected ? 7 : 5, 0, Mathf.Tau, 24, color, 2, true);
            DrawLine(center - Vector2.Right * 11, center + Vector2.Right * 11, color, 1, true);
            DrawLine(center - Vector2.Down * 11, center + Vector2.Down * 11, color, 1, true);
        }
        foreach (var point in Reconstructed)
        {
            var p = Project(point.Predicted);
            if (point.Observed is { } observed)
            {
                var endpoint = Project(observed);
                if (p.DistanceSquaredTo(endpoint) > 1)
                    DrawLine(endpoint, p, new Color("#f49b71"), 1.5f, true);
            }
            DrawArc(p, 4, 0, Mathf.Tau, 16, new Color("#b783ff"), 2, true);
            DrawCircle(p, 2, Colors.White);
        }
    }

    public override void _GuiInput(InputEvent input)
    {
        var picture = Picture();
        if (!picture.HasArea() || Frame == null || !ShowFootage) return;
        if (DrawObjectRegion)
        {
            Vector2 Normalize(Vector2 point) => ((point - picture.Position) / picture.Size).Clamp(Vector2.Zero, Vector2.One);
            if (input is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true })
            {
                CancelRegion();
                AcceptEvent();
            }
            if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } drag)
            {
                if (drag.Pressed && picture.HasPoint(drag.Position)) _objectStart = _objectEnd = Normalize(drag.Position);
                if (!drag.Pressed && _objectStart is { } start)
                {
                    var region = new Rect2(start, Normalize(drag.Position) - start).Abs();
                    CancelRegion();
                    if (region.Size.X * picture.Size.X >= 6 && region.Size.Y * picture.Size.Y >= 6)
                        ObjectRegionSelected?.Invoke(region);
                }
                QueueRedraw();
                AcceptEvent();
            }
            else if (_objectStart.HasValue && input is InputEventMouseMotion motion)
            {
                _objectEnd = Normalize(motion.Position);
                QueueRedraw();
                AcceptEvent();
            }
            return;
        }
        if (input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click)
            return;
        if (!picture.HasPoint(click.Position) || PlacePoint == null) return;
        PlacePoint((click.Position - picture.Position) / picture.Size);
        AcceptEvent();
    }

    internal void CancelRegion()
    {
        DrawObjectRegion = false;
        _objectStart = null;
        QueueRedraw();
    }
}
