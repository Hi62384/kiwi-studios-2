using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using Pass = CompositeSceneRenderHost.Pass;

internal sealed class CompositeShotInspection
{
    internal enum Mode
    {
        Off, SceneSetup, Tracking, RealDepth, Occlusion, ColorMatch,
        Beauty, CgiDepth, Shadows, Reflections, Motion, Normals, ObjectIds, MaterialIds, Specular, Emission, Volumetrics,
        Stabilization, ProcessedTracking, RepairChanges, RepairFlicker, RepairBeforeAfter, RepairMotion,
        RepairMask, RepairUncertainty, OutputAlpha, ProxyDepth, Footage
    }

    internal readonly record struct Guide(Vector2 From, Vector2 To, Color Color);
    internal sealed record Overlay(string Summary, Guide[] Guides);

    private static readonly (Mode Mode, string Label)[] Options =
    [
        (Mode.Off, "Composition preview"),
        (Mode.SceneSetup, "Camera, lights and catchers"), (Mode.Tracking, "Tracking alignment"),
        (Mode.RealDepth, "Real depth input"), (Mode.Occlusion, "Depth occlusion mask"),
        (Mode.ColorMatch, "Color match comparison"), (Mode.Beauty, "CGI beauty"),
        (Mode.CgiDepth, "CGI depth"), (Mode.Shadows, "Shadow catcher"),
        (Mode.Reflections, "Reflection catcher"), (Mode.Motion, "Motion vectors"),
        (Mode.Normals, "Surface normals"), (Mode.ObjectIds, "Object IDs"), (Mode.MaterialIds, "Material IDs"),
        (Mode.Specular, "Specular"), (Mode.Emission, "Emission"), (Mode.Volumetrics, "Volumetric contribution"),
        (Mode.Stabilization, "Stabilization framing"), (Mode.ProcessedTracking, "Tracks on stabilized footage"),
        (Mode.RepairChanges, "Repair change map"), (Mode.RepairFlicker, "Repair flicker"),
        (Mode.RepairBeforeAfter, "Repair before and after"), (Mode.RepairMotion, "Repair motion vectors"),
        (Mode.RepairMask, "Removal mask"), (Mode.RepairUncertainty, "Frame repair uncertainty"),
        (Mode.OutputAlpha, "Node output alpha"), (Mode.ProxyDepth, "Occlusion proxy depth"),
        (Mode.Footage, "Footage only")
    ];

    private readonly MenuButton _menu;
    private const int FirstItemId = 100;
    private readonly Control _draw;
    private readonly TextureRect _image;
    private Overlay? _overlay;
    internal Mode Current { get; private set; }
    internal bool Active => Current != Mode.Off;
    internal string Label => Options[(int)Current].Label;

    internal static Pass? RenderPass(Mode mode) => mode switch
    {
        Mode.SceneSetup => Pass.Setup, Mode.Beauty => Pass.Beauty, Mode.CgiDepth => Pass.Depth,
        Mode.ProxyDepth => Pass.OccluderDepth,
        Mode.Shadows => Pass.Shadow, Mode.Reflections => Pass.Reflection, Mode.Motion => Pass.Motion,
        Mode.Normals => Pass.Normals, Mode.ObjectIds => Pass.ObjectIds, Mode.MaterialIds => Pass.MaterialIds,
        Mode.Specular => Pass.Specular, Mode.Emission => Pass.Emission, Mode.Volumetrics => Pass.Volumetric,
        _ => null
    };

    internal CompositeShotInspection(Control bounds, TextureRect image, HBoxContainer toolbar, Action refresh)
    {
        _image = image;
        _draw = new Control { Name = "ShotInspectionGuides", MouseFilter = Control.MouseFilterEnum.Ignore };
        bounds.AddChild(_draw);
        _draw.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _draw.Draw += Draw;
        _menu = new MenuButton { Name = "ShotInspectionMenu", Text = "Inspect",
            TooltipText = "Inspect the selected footage, linked scene, or graph node" };
        toolbar.AddChild(_menu);
        var popup = _menu.GetPopup();
        foreach (var (mode, label) in Options)
        {
            if (mode is Mode.SceneSetup or Mode.Beauty or Mode.Stabilization or Mode.RepairChanges) popup.AddSeparator();
            popup.AddRadioCheckItem(label, FirstItemId + (int)mode);
            if (RenderPass(mode) is { } pass && CompositeSceneRenderHost.PassUnavailable(pass) is { Length: > 0 } reason)
            {
                popup.SetItemDisabled(popup.ItemCount - 1, true);
                popup.SetItemTooltip(popup.ItemCount - 1, reason);
            }
        }
        popup.IdPressed += id =>
        {
            int choice = (int)id - FirstItemId;
            if (choice < 0 || choice >= Options.Length) return;
            Set((Mode)choice);
            refresh();
        };
        Set(Mode.Off);
    }

    private void Set(Mode mode)
    {
        Current = mode;
        var popup = _menu.GetPopup();
        foreach (var (item, _) in Options)
            popup.SetItemChecked(popup.GetItemIndex(FirstItemId + (int)item), item == mode);
        _menu.Modulate = Active ? new Color("98eed5") : Colors.White;
        _menu.TooltipText = Active ? Label + " · select Composition preview to exit inspection" :
            "Inspect the selected footage, linked scene, or graph node";
        Show(null);
    }

    internal void Capture(Settings state) => state["shot_inspection"] = (int)Current;

    internal void Restore(Settings state)
    {
        var saved = (Mode)Math.Clamp(state.GetValueOrDefault("shot_inspection", 0).AsInt32(), 0, Options.Length - 1);
        Set(RenderPass(saved) is { } pass && CompositeSceneRenderHost.PassUnavailable(pass).Length > 0 ? Mode.Off : saved);
    }

    internal void Show(Overlay? overlay)
    {
        _overlay = overlay;
        _draw.QueueRedraw();
    }

    internal void Refresh() => _draw.QueueRedraw();

    private void Draw()
    {
        if (_overlay == null || _image.Texture == null) return;
        var imageRect = new Rect2(_image.Position, _image.Size);
        foreach (var guide in _overlay.Guides)
        {
            var from = guide.From;
            var to = guide.To;
            if (!ClipToImage(ref from, ref to)) continue;
            from = imageRect.Position + from * imageRect.Size;
            to = imageRect.Position + to * imageRect.Size;
            var edge = new Color(.025f, .05f, .075f, .88f);
            if (from.IsEqualApprox(to))
            {
                _draw.DrawCircle(from, 4.5f, edge);
                _draw.DrawCircle(from, 2.8f, guide.Color);
            }
            else
            {
                _draw.DrawLine(from, to, edge, 4, true);
                _draw.DrawLine(from, to, guide.Color, 1.75f, true);
            }
        }
    }

    private static bool ClipToImage(ref Vector2 from, ref Vector2 to)
    {
        if (!from.IsFinite() || !to.IsFinite()) return false;
        Vector2 start = from, direction = to - from;
        float first = 0, last = 1;
        if (!Clip(-direction.X, start.X) || !Clip(direction.X, 1 - start.X) ||
            !Clip(-direction.Y, start.Y) || !Clip(direction.Y, 1 - start.Y)) return false;
        from = start + first * direction;
        to = start + last * direction;
        return from.IsFinite() && to.IsFinite();

        bool Clip(float slope, float distance)
        {
            if (Math.Abs(slope) < 1e-8f) return distance >= 0;
            float crossing = distance / slope;
            if (slope < 0) first = Math.Max(first, crossing);
            else last = Math.Min(last, crossing);
            return first <= last;
        }
    }
}
