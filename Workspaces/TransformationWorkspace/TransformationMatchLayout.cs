using Godot;
using System;

public partial class TransformationMatchOperations
{
    private static T Add<T>(Node parent, T child) where T : Node
    {
        parent.AddChild(child);
        return child;
    }

    private static void Text(Node parent, string text)
    {
        var label = Add(parent, new Label { Text = text });
        label.AddThemeColorOverride("font_color", new Color("80dcca"));
    }

    private static Button Button(Node parent, string text, Action action)
    {
        var button = Add(parent, new Button { Text = text, CustomMinimumSize = new Vector2(0, 28) });
        button.Pressed += action;
        return button;
    }

    private static byte[] PairFlags(Resource key, int count)
    {
        var existing = key.Get("points_paired").AsByteArray();
        if (existing.Length == count) return existing;
        var result = new byte[count];
        for (int index = 0; index < count; index++) result[index] = 1;
        // Preserve known pair/unpair choices if partially populated data is
        // encountered; missing flags use the legacy paired default.
        System.Array.Copy(existing,result,Math.Min(existing.Length,count));
        return result;
    }

    public Resource? key(PopupPanel owner)
    {
        var workspace = owner.Get("workspace").AsGodotObject();
        var sourceSession = owner.Get("source_session").AsGodotObject();
        if (!GodotObject.IsInstanceValid(workspace) || !GodotObject.IsInstanceValid(sourceSession) ||
            workspace.Get("session").AsGodotObject() != sourceSession) return null;
        var document = sourceSession.Get("document").AsGodotObject();
        var item = document.Call("component", owner.Get("component_id")).As<Resource>();
        if (item == null || item.Get("locked").AsBool()) return null;
        var key = item.Call("key_for_id", owner.Get("key_id")).As<Resource>();
        if (key == null) return null;
        // A correspondence belongs to one outgoing transition. If a key is
        // moved, removed, or retargeted while this editor is open, its points
        // must not silently start controlling a different pair of drawings.
        using var keys = item.Call("sorted_keys").AsGodotArray();
        int index = keys.IndexOf(key);
        if (index < 0 || index + 1 >= keys.Count ||
            keys[index + 1].AsGodotObject().Get("id").AsString() != owner.Get("next_key_id").AsString() ||
            key.Get("state_id").AsString() != owner.Get("source_state_id").AsString() ||
            keys[index + 1].AsGodotObject().Get("state_id").AsString() != owner.Get("next_state_id").AsString())
            return null;
        return key;
    }

    public void open(PopupPanel owner)
    {
        var workspace = owner.Get("workspace").As<Control>();
        owner.Set("source_session", workspace.Get("session"));
        workspace.Call("style_popup", owner);
        var column = Add(owner, new VBoxContainer { CustomMinimumSize = new Vector2(760, 520) });
        Text(column, "MATCH POINTS · click a feature on the left, then its partner on the right");
        Text(column, "Select a landmark, then Pair or Unpair it. Muted landmarks stay editable but do not steer the morph.");

        var surface = owner.Call("_create_surface").As<Control>();
        surface.Set("host", owner);
        surface.CustomMinimumSize = new Vector2(740, 300);
        column.AddChild(surface);
        owner.Set("surface", surface);
        var renderer=workspace.Get("animation_renderer").As<KiwiTransformationRenderer>();
        Callable redraw=Callable.From(()=>{if(GodotObject.IsInstanceValid(surface))surface.QueueRedraw();});
        renderer.cache.Connect("prepared",redraw);
        void DisconnectRedraw()
        {
            if(GodotObject.IsInstanceValid(renderer)&&GodotObject.IsInstanceValid(renderer.cache)&&
                renderer.cache.IsConnected("prepared",redraw))
                renderer.cache.Disconnect("prepared",redraw);
        }
        owner.TreeExiting+=DisconnectRedraw;

        var compare = Add(column, new HBoxContainer());
        var showSource = Add(compare, new CheckButton { Text = "Source", ButtonPressed = true });
        showSource.Toggled += value => { owner.Set("show_source", value); surface.QueueRedraw(); };
        var showDestination = Add(compare, new CheckButton { Text = "Destination", ButtonPressed = true });
        showDestination.Toggled += value => { owner.Set("show_destination", value); surface.QueueRedraw(); };
        var showResult = Add(compare, new CheckButton { Text = "Intermediate", ButtonPressed = true });
        var preview = Add(column, new TextureRect
        {
            CustomMinimumSize = new Vector2(400, 150),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            Texture = workspace.Get("animation_renderer").AsGodotObject().Call("texture").As<Texture2D>()
        });
        showResult.Toggled += value => preview.Visible = value;

        var session = workspace.Get("session").AsGodotObject();
        var item = session.Get("document").AsGodotObject()
            .Call("component", owner.Get("component_id")).As<Resource>();
        var keys = item.Call("sorted_keys").AsGodotArray();
        int index = keys.IndexOf(Variant.From(key(owner)));
        if (index < 0 || index + 1 >= keys.Count) { owner.QueueFree(); return; }

        double start = keys[index].AsGodotObject().Get("time").AsDouble();
        double end = keys[index + 1].AsGodotObject().Get("time").AsDouble();
        double playhead = session.Get("playhead").AsDouble();
        double initial = double.IsFinite(playhead) && double.IsFinite(start) && double.IsFinite(end) && end > start
            ? Math.Clamp((playhead-start)/(end-start),0,1) : .5;
        var row = Add(column, new HBoxContainer());
        Text(row, "Preview");
        var slider = Add(row, new HSlider
        {
            MinValue = 0, MaxValue = 1, Step = .001, Value = initial,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        });
        slider.ValueChanged += value =>
        {
            if (workspace.Get("session").AsGodotObject() != session || key(owner) is not Resource current)
            { owner.Hide(); return; }
            // The transition may have been retimed while this dialog was
            // open. Resolve its current endpoints rather than seeking to the
            // times captured when the dialog was created.
            var currentItem=session.Get("document").AsGodotObject().Call("component",owner.Get("component_id")).As<Resource>();
            var next=currentItem?.Call("key_for_id",owner.Get("next_key_id")).As<Resource>();
            if(!GodotObject.IsInstanceValid(next)) { owner.Hide(); return; }
            double from=current.Get("time").AsDouble(),to=next!.Get("time").AsDouble();
            if(!double.IsFinite(from)||!double.IsFinite(to)||to<=from)return;
            workspace.Set("playing",false);
            workspace.Call("seek", Mathf.Lerp(from,to,value));
        };
        // The slider and the displayed animation must describe the same
        // instant as soon as the editor opens, even when opened from state
        // editing rather than from an existing timeline preview.
        workspace.Set("playing",false);
        workspace.Call("seek",Mathf.Lerp(start,end,slider.Value));

        Button(row, "Reset automatic", () =>
        {
            var current = key(owner);
            if (current == null) return;
            if (!CanStartEdit(session, workspace)) return;
            session.Call("begin");
            current.Set("points_a", System.Array.Empty<Vector2>());
            current.Set("points_b", System.Array.Empty<Vector2>());
            current.Set("points_paired", System.Array.Empty<byte>());
            current.Set("mode", "Auto Morph");
            session.Call("commit", "Reset automatic morph");
            surface.Set("pending", default(Variant));
            surface.Set("selected_pair", -1);
            surface.Set("drag", -1);
            workspace.Set("_render_pending", true);
            surface.QueueRedraw();
        });

        Button(row, "Unpair", () => SetSelectedPairing(owner, session, surface, false));
        Button(row, "Pair", () => SetSelectedPairing(owner, session, surface, true));
        var overlays = Add(row, new CheckButton { Text = "Overlays", ButtonPressed = true });
        overlays.Toggled += value =>
        {
            if (!value && surface.Get("drag").AsInt32() >= 0)
            {
                if(OwnsDrag(surface,session))session.Call("cancel");
                surface.Set("drag", -1);
                surface.Set("drag_token", "");
                workspace.Set("_render_pending", true);
            }
            if(!value)
            {
                surface.Set("pending",default(Variant));
                surface.Set("selected_pair",-1);
            }
            owner.Set("overlays", value);
            surface.QueueRedraw();
        };
        Button(row, "Done", () => owner.Hide());
        owner.PopupHide += () =>
        {
            DisconnectRedraw();
            if (surface.Get("drag").AsInt32() >= 0)
            {
                if(OwnsDrag(surface,session))session.Call("cancel");
                workspace.Set("_render_pending", true);
            }
            owner.QueueFree();
        };

        owner.PopupCentered(new Vector2I(790, 560));
    }

    private static void SetSelectedPairing(PopupPanel owner, GodotObject session, Control surface, bool paired)
    {
        if (owner.Get("workspace").AsGodotObject().Get("session").AsGodotObject() != session) return;
        var document = session.Get("document").AsGodotObject();
        var current = owner.Call("key").As<Resource>();
        int selected = surface.Get("selected_pair").AsInt32();
        if (current == null) return;
        int count = Math.Min(current.Get("points_a").AsVector2Array().Length,current.Get("points_b").AsVector2Array().Length);
        if ((uint)selected >= (uint)count) return;
        var flags = PairFlags(current, count);
        if ((flags[selected] != 0) == paired) return;
        if (!CanStartEdit(session, owner.Get("workspace").AsGodotObject())) return;
        session.Call("begin");
        flags[selected] = paired ? (byte)1 : (byte)0;
        current.Set("points_paired", flags);
        var errors=paired?document.Call("validate").AsStringArray():System.Array.Empty<string>();
        if(errors.Length>0)
        {
            session.Call("cancel");
            owner.Get("workspace").AsGodotObject().Get("status").As<Label>().Text=errors[0];
            surface.Set("selected_pair",-1);
            owner.Get("workspace").AsGodotObject().Set("_render_pending",true);
            surface.QueueRedraw();
            return;
        }
        session.Call("commit", paired ? "Pair morph correction" : "Unpair morph correction");
        owner.Get("workspace").AsGodotObject().Set("_render_pending", true);
        surface.QueueRedraw();
    }
}
