using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;

public partial class TransformationMatchOperations : RefCounted
{
    private static GodotObject Host(Control surface)=>surface.Get("host").AsGodotObject();
    private static GodotObject Workspace(Control surface)=>Host(surface).Get("workspace").AsGodotObject();
    private static RefCounted Session(Control surface)=>Workspace(surface).Get("session").As<RefCounted>();
    private static Resource? Key(Control surface)=>Host(surface).Call("key").As<Resource>();
    private static bool OwnsDrag(Control surface,GodotObject? session)
    {
        string token=surface.Get("drag_token").AsString();
        return GodotObject.IsInstanceValid(session)&&token.Length>0&&
            session!.Get("pending").AsGodotDictionary().GetValueOrDefault("match_transaction_id","").AsString()==token;
    }
    private static bool CanStartEdit(GodotObject session, GodotObject workspace)
    {
        using var pending = session.Get("pending").AsGodotDictionary();
        if (pending.Count == 0) return true;
        if (workspace.Get("status").AsGodotObject() is Label status)
            status.Text = "Finish the current edit before changing morph points.";
        return false;
    }
    private static Rect2 Panel(Control surface, int side) => new(new Vector2(side * surface.Size.X * .5f + 12, 30),
        new Vector2(Math.Max(1, surface.Size.X * .5f - 24), Math.Max(1, surface.Size.Y - 45)));

    private static Rect2 Fit(Rect2 panel, Texture2D? texture)
    {
        if (texture == null || !GodotObject.IsInstanceValid(texture) || texture.GetWidth() < 1 || texture.GetHeight() < 1) return panel;
        var dimensions = texture.GetSize();
        var size = dimensions * Math.Min(panel.Size.X / dimensions.X, panel.Size.Y / dimensions.Y);
        return new Rect2(panel.Position + (panel.Size - size) * .5f, size);
    }

    private static Resource? Component(Control surface) => Session(surface).Get("document").AsGodotObject()
        .Call("component", Host(surface).Get("component_id")).As<Resource>();

    private static Resource? State(Resource item, Resource key, GodotObject host, int side) =>
        item.Call("state_for_id", side == 0 ? key.Get("state_id") : host.Get("next_state_id")).As<Resource>();

    private static Texture2D? Texture(Control surface, Resource? state)
    {
        if(state==null||!GodotObject.IsInstanceValid(state))return null;
        // Live paint is stored as separate editable regions. Use the same
        // asynchronously prepared composite as the animation preview so the
        // artist can actually see the features they are matching.
        if(state is KiwiTransformationState nativeState &&
            Workspace(surface).Get("animation_renderer").AsGodotObject() is KiwiTransformationRenderer renderer &&
            Session(surface).Get("document").AsGodotObject() is KiwiTransformationImage2D document)
        {
            KiwiTransformationState? companion=null;
            if(Key(surface) is { } key && Component(surface) is { } item)
            {
                var first=State(item,key,Host(surface),0) as KiwiTransformationState;
                var second=State(item,key,Host(surface),1) as KiwiTransformationState;
                companion=first==nativeState?second:first;
            }
            state=renderer.ResolveAuxiliaryLiveArtwork(nativeState,document,companion);
        }
        var artwork=state.Get("artwork").AsGodotObject();
        return artwork!=null&&GodotObject.IsInstanceValid(artwork)?artwork.Get("texture").As<Texture2D>():null;
    }

    public Rect2 rect(Control surface, int index)
    {
        var panel = Panel(surface, index);
        return Key(surface) is { } key && Component(surface) is { } item ? Fit(panel, Texture(surface, State(item, key, Host(surface), index))) : panel;
    }

    public void draw(Control surface)
    {
        var host = Host(surface);
        var key = Key(surface);
        var item = Component(surface);
        if (key == null || item == null) return;

        var boxes = new Rect2[2];
        for (int side = 0; side < 2; side++)
        {
            var panel = Panel(surface, side);
            var state = State(item, key, host, side);
            var texture = Texture(surface,state);
            boxes[side] = Fit(panel, texture);
            surface.DrawRect(panel, new Color("18232d"));
            bool show=host.Get(side==0?"show_source":"show_destination").AsBool();
            if (show && texture != null && GodotObject.IsInstanceValid(texture)) surface.DrawTextureRect(texture, boxes[side], false);
            if (state != null)
                surface.DrawString(ThemeDB.FallbackFont, panel.Position - new Vector2(0, 8),
                    state.Get("title").AsString(), HorizontalAlignment.Left, panel.Size.X, 13, new Color("79e0c5"));
        }
        if (!host.Get("overlays").AsBool()) return;

        var a = key.Get("points_a").AsVector2Array();
        var b = key.Get("points_b").AsVector2Array();
        var paired = key.Get("points_paired").AsByteArray();
        int selected = surface.Get("selected_pair").AsInt32();
        int count = Math.Min(a.Length, b.Length);
        var link = new Color(.5f, 1, .85f, .30f);
        var active = new Color("7fe6ce");
        for (int index = 0; index < count; index++)
        {
            bool isPaired = index >= paired.Length || paired[index] != 0;
            if (!isPaired || !a[index].IsFinite() || !b[index].IsFinite() ||
                a[index].X<0 || a[index].X>1 || a[index].Y<0 || a[index].Y>1 ||
                b[index].X<0 || b[index].X>1 || b[index].Y<0 || b[index].Y>1) continue;
            var left = boxes[0].Position + a[index] * boxes[0].Size;
            var right = boxes[1].Position + b[index] * boxes[1].Size;
            surface.DrawLine(left, right, selected == index ? active : link, selected == index ? 2 : 1, true);
        }
        for (int side = 0; side < 2; side++)
        {
            var points = side == 0 ? a : b;
            for (int index = 0; index < points.Length; index++)
            {
                if (!points[index].IsFinite()) continue;
                // Keep malformed saved points accessible at the nearest edge
                // so the artist can select and delete them.
                var point = boxes[side].Position + points[index].Clamp(Vector2.Zero,Vector2.One) * boxes[side].Size;
                bool inBounds=points[index].X>=0&&points[index].X<=1&&points[index].Y>=0&&points[index].Y<=1;
                bool isPaired = inBounds && index<count && (index >= paired.Length || paired[index] != 0);
                var pointColor = isPaired ? new Color("ffd182") : new Color("9aa8b5");
                surface.DrawCircle(point, 7, new Color("10202b"));
                surface.DrawCircle(point, 5, index == selected ? active : pointColor);
            }
        }
        var pending = surface.Get("pending");
        if (pending.VariantType == Variant.Type.Vector2 && pending.AsVector2().IsFinite() &&
            pending.AsVector2().X>=0 && pending.AsVector2().X<=1 && pending.AsVector2().Y>=0 && pending.AsVector2().Y<=1)
            surface.DrawCircle(boxes[0].Position + pending.AsVector2() * boxes[0].Size, 6, active);
    }

    private static void Remove(Resource key,int index)
    {
        int count=Math.Max(key.Get("points_a").AsVector2Array().Length,key.Get("points_b").AsVector2Array().Length);
        foreach(string name in new[]{"points_a","points_b"})
        {
            var points=new List<Vector2>(key.Get(name).AsVector2Array());
            if(index>=0&&index<points.Count){points.RemoveAt(index);key.Set(name,points.ToArray());}
        }
        var existing=key.Get("points_paired").AsByteArray();
        var flags=new byte[count];System.Array.Fill(flags,(byte)1);
        System.Array.Copy(existing,flags,Math.Min(existing.Length,count));
        if(index>=0&&index<flags.Length){var next=new List<byte>(flags);next.RemoveAt(index);key.Set("points_paired",next.ToArray());}
    }
    public void input(Control surface, InputEvent input)
    {
        if(surface.Get("drag").AsInt32()>=0&&!OwnsDrag(surface,Host(surface).Get("source_session").AsGodotObject()))
        {
            surface.Set("drag",-1);surface.Set("drag_token","");surface.Set("selected_pair",-1);
            surface.Set("pending",default(Variant));Workspace(surface).Set("_render_pending",true);surface.QueueRedraw();
            return;
        }
        var key = Key(surface);
        if (key == null)
        {
            // A transition can disappear or be retargeted while its point is
            // being dragged. Roll back that gesture on its original session,
            // never on a newly opened document.
            if (surface.Get("drag").AsInt32() >= 0)
            {
                var original = Host(surface).Get("source_session").AsGodotObject();
                if (OwnsDrag(surface,original)) original.Call("cancel");
                surface.Set("drag", -1);
                surface.Set("drag_token", "");
                surface.Set("selected_pair", -1);
                surface.Set("pending", default(Variant));
                Workspace(surface).Set("_render_pending", true);
                surface.QueueRedraw();
            }
            return;
        }
        if (!Host(surface).Get("overlays").AsBool()) return;
        var session = Session(surface);
        int drag = surface.Get("drag").AsInt32();
        if (input is InputEventKey pressed && pressed.Pressed && !pressed.Echo && pressed.Keycode == Godot.Key.Escape)
        {
            if (drag >= 0)
            {
                session.Call("cancel");
                surface.Set("drag", -1);
                surface.Set("drag_token", "");
                surface.Set("selected_pair", -1);
                Workspace(surface).Set("_render_pending", true);
            }
            surface.Set("pending", default(Variant));
            surface.QueueRedraw();
            surface.AcceptEvent();
            return;
        }
        if (input is InputEventKey deletion && deletion.Pressed && !deletion.Echo &&
            (deletion.Keycode is Godot.Key.Delete or Godot.Key.Backspace) && drag < 0)
        {
            int selected = surface.Get("selected_pair").AsInt32();
            int count = Math.Max(key.Get("points_a").AsVector2Array().Length, key.Get("points_b").AsVector2Array().Length);
            if (selected >= 0 && selected < count)
            {
                if (!CanStartEdit(session, Workspace(surface))) { surface.AcceptEvent(); return; }
                session.Call("begin");
                Remove(key, selected);
                session.Call("commit", "Delete morph correspondence");
                surface.Set("selected_pair", -1);
                surface.Set("pending", default(Variant));
                Workspace(surface).Set("_render_pending", true);
                surface.QueueRedraw();
                surface.AcceptEvent();
            }
            return;
        }
        if (input is InputEventMouseButton mouse)
        {
            if (drag >= 0 && mouse.ButtonIndex == MouseButton.Right && mouse.Pressed)
            {
                session.Call("cancel");
                surface.Set("drag", -1);
                surface.Set("drag_token", "");
                surface.Set("selected_pair", -1);
                Workspace(surface).Set("_render_pending", true);
                surface.QueueRedraw();
                surface.AcceptEvent();
                return;
            }
            if (mouse.ButtonIndex == MouseButton.Left && !mouse.Pressed && drag >= 0)
            {
                surface.Set("drag", -1);
                surface.Set("drag_token", "");
                string pointField=surface.Get("side").AsInt32()==0?"points_a":"points_b";
                var released=key.Get(pointField).AsVector2Array();
                if((uint)drag<(uint)released.Length&&released[drag]==surface.Get("drag_origin").AsVector2())
                {
                    // A click only selects the marker. No artwork or guide
                    // was changed, so discard our own snapshot without cloning
                    // and replacing the entire editable document.
                    session.Set("pending",new Settings());
                    Workspace(surface).Set("_render_pending",true);
                    surface.QueueRedraw();surface.AcceptEvent();return;
                }
                var errors = session.Get("document").AsGodotObject().Call("validate").AsStringArray();
                if (errors.Length == 0) session.Call("commit", "Move morph correspondence");
                else
                {
                    session.Call("cancel");
                    surface.Set("selected_pair",-1);
                    Workspace(surface).Get("status").As<Label>().Text = errors[0];
                }
                // Commit or rollback can replace the document snapshot. Rebuild
                // the preview either way, including when validation rejects a drag.
                Workspace(surface).Set("_render_pending", true);
                surface.QueueRedraw();
                surface.AcceptEvent();
                return;
            }
            if (mouse.ButtonIndex is not (MouseButton.Left or MouseButton.Right) || !mouse.Pressed) return;
            surface.GrabFocus();
            int side = mouse.Position.X < surface.Size.X * .5f ? 0 : 1;
            var box = rect(surface, side);
            if(!mouse.Position.IsFinite()||!box.Position.IsFinite()||!box.Size.IsFinite()||box.Size.X<=0||box.Size.Y<=0)return;
            if (!box.Grow(10).HasPoint(mouse.Position)) return;
            var uv = ((mouse.Position - box.Position) / box.Size).Clamp(Vector2.Zero, Vector2.One);
            var points = key.Get(side == 0 ? "points_a" : "points_b").AsVector2Array();
            int nearest = -1;
            float nearestDistance = 100;
            for (int index = 0; index < points.Length; index++)
            {
                if (!points[index].IsFinite()) continue;
                float distance = (points[index].Clamp(Vector2.Zero,Vector2.One) * box.Size + box.Position).DistanceSquaredTo(mouse.Position);
                if (distance >= nearestDistance) continue;
                nearestDistance = distance;
                nearest = index;
            }
            // Permit selecting a marker on the outer edge, but do not start a
            // new correspondence outside the artwork rectangle.
            if(nearest<0&&!box.HasPoint(mouse.Position))return;

            if (mouse.ButtonIndex == MouseButton.Right)
            {
                surface.Set("pending", default(Variant));
                if (nearest >= 0)
                {
                    if (!CanStartEdit(session, Workspace(surface))) { surface.AcceptEvent(); return; }
                    session.Call("begin");
                    Remove(key, nearest);
                    session.Call("commit", "Delete morph correspondence");
                    surface.Set("selected_pair", -1);
                    Workspace(surface).Set("_render_pending", true);
                }
            }
            else if (nearest >= 0)
            {
                if (!CanStartEdit(session, Workspace(surface))) { surface.AcceptEvent(); return; }
                surface.GrabFocus();
                surface.Set("drag", nearest);
                surface.Set("selected_pair", nearest);
                surface.Set("side", side);
                surface.Set("drag_origin",points[nearest]);
                session.Call("begin");
                string token=Guid.NewGuid().ToString("N");
                session.Get("pending").AsGodotDictionary()["match_transaction_id"]=token;
                surface.Set("drag_token",token);
            }
            else if (side == 0)
                surface.Set("pending", uv);
            else if (surface.Get("pending").VariantType == Variant.Type.Vector2)
            {
                var first = key.Get("points_a").AsVector2Array();
                var last = key.Get("points_b").AsVector2Array();
                if (first.Length != last.Length)
                    Workspace(surface).Get("status").As<Label>().Text = "The saved correction pairs are incomplete. Remove unmatched points with right-click or Delete, or reset to automatic correspondence.";
                else if (first.Length >= MorphDeformationOperations.MaximumCorrectionPairs)
                    Workspace(surface).Get("status").As<Label>().Text = $"A morph can have at most {MorphDeformationOperations.MaximumCorrectionPairs} correction pairs.";
                else
                {
                    var pending = surface.Get("pending").AsVector2();
                    if(!pending.IsFinite()||pending.X<0||pending.X>1||pending.Y<0||pending.Y>1)
                    {
                        surface.Set("pending",default(Variant));
                        Workspace(surface).Get("status").As<Label>().Text="Place the first correction point again.";
                        surface.QueueRedraw();
                        return;
                    }
                    bool tooClose = false;
                    var flags=key.Get("points_paired").AsByteArray();
                    for (int index = 0; index < first.Length; index++)
                    {
                        if(flags.Length>0&&index<flags.Length&&flags[index]==0)continue;
                        tooClose |= first[index].DistanceSquaredTo(pending) < MorphDeformationOperations.CorrectionPairSeparationSquared ||
                            last[index].DistanceSquaredTo(uv) < MorphDeformationOperations.CorrectionPairSeparationSquared;
                    }
                    if (tooClose)
                        Workspace(surface).Get("status").As<Label>().Text = "Correction points must be at least 0.0005 apart on both drawings.";
                    else
                    {
                        if (!CanStartEdit(session, Workspace(surface))) { surface.AcceptEvent(); return; }
                        session.Call("begin");
                        var nextFirst = new List<Vector2>(first) { pending };
                        var nextLast = new List<Vector2>(last) { uv };
                        key.Set("points_a", nextFirst.ToArray());
                        key.Set("points_b", nextLast.ToArray());
                        var nextFlags=new byte[first.Length+1];
                        System.Array.Fill(nextFlags,(byte)1);
                        System.Array.Copy(flags,nextFlags,Math.Min(flags.Length,first.Length));
                        key.Set("points_paired",nextFlags);
                        var errors=session.Get("document").AsGodotObject().Call("validate").AsStringArray();
                        if(errors.Length>0)
                        {
                            session.Call("cancel");
                            Workspace(surface).Get("status").As<Label>().Text=errors[0];
                            surface.Set("pending",default(Variant));
                            surface.Set("selected_pair",-1);
                            Workspace(surface).Set("_render_pending",true);
                            surface.QueueRedraw();
                            return;
                        }
                        session.Call("commit", "Add morph correspondence");
                        surface.Set("pending", default(Variant));
                        surface.Set("selected_pair", nextFirst.Count - 1);
                        Workspace(surface).Set("_render_pending", true);
                    }
                }
            }
            surface.QueueRedraw();
            surface.AcceptEvent();
        }
        else if (input is InputEventMouseMotion motion && drag >= 0)
        {
            int side = surface.Get("side").AsInt32();
            var box = rect(surface, side);
            if(!box.Position.IsFinite()||!box.Size.IsFinite()||box.Size.X<=0||box.Size.Y<=0||!motion.Position.IsFinite())return;
            var uv = ((motion.Position - box.Position) / box.Size).Clamp(Vector2.Zero, Vector2.One);
            string name = side == 0 ? "points_a" : "points_b";
            var points = key.Get(name).AsVector2Array();
            if ((uint)drag >= (uint)points.Length) return;
            if(points[drag]==uv){surface.AcceptEvent();return;}
            points[drag] = uv;
            key.Set(name, points);
            Workspace(surface).Set("_render_pending", true);
            surface.QueueRedraw();
            surface.AcceptEvent();
        }
    }
    public Variant drag_data(Tree owner,Vector2 at){var item=owner.GetItemAtPosition(at);if(item==null)return default;owner.SetDragPreview(new Label {Text=item.GetText(0)});return new Settings {["transformation_component"]=item.GetMetadata(0)};}
    public bool can_drop(Tree owner,Variant data){owner.DropModeFlags=(int)Tree.DropModeFlagsEnum.Inbetween;return data.VariantType==Variant.Type.Dictionary&&data.AsGodotDictionary().TryGetValue("transformation_component",out var id)&&id.VariantType==Variant.Type.String;}
    public void drop(Tree owner,Vector2 at,Settings data)
    {
        var targetItem=owner.GetItemAtPosition(at);
        if(targetItem==null||!data.TryGetValue("transformation_component",out var draggedId)||draggedId.VariantType!=Variant.Type.String)return;
        var session=owner.Get("session").As<KiwiTransformationSession>();
        var document=session?.document;
        if(document==null)return;
        string targetId=targetItem.GetMetadata(0).AsString(),sourceId=draggedId.AsString();
        var target=document.component(targetId);var source=document.component(sourceId);
        if(target==null||source==null||target==source)return;
        var components=document.components;
        int index=components.IndexOf(target),old=components.IndexOf(source);
        if(index<0||old<0)return;
        index=ComponentDropIndex(old,index,owner.GetDropSectionAtPosition(at));
        owner.EmitSignal("reorder_requested",sourceId,index);
    }
    internal static int ComponentDropIndex(int oldIndex,int targetIndex,int section)
    {
        // The tree displays the compositing array in reverse: the top row is
        // the last (frontmost) component. Dropping above therefore inserts
        // after the target in the array; dropping below inserts before it.
        int insertion=targetIndex+(section>0?0:1);
        return oldIndex<insertion?insertion-1:insertion;
    }
}
