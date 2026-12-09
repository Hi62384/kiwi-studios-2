using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class LiveMaterialPreviewTest
{
    private static Image Pixels(Vector2I size, Color color)
    {
        var image = Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8);
        image.Fill(color);
        return image;
    }

    private async Task Cache()
    {
        var size = new Vector2I(96, 64);
        using var document = new KiwiImageDocument { canvas_size = size };
        var left = KiwiImageLayer.create("paint", size);
        var right = KiwiImageLayer.create("paint", size);
        document.layers.Add(left);
        document.layers.Add(right);
        using var oak = NaturalMaterialCatalog.create("wood/oak");
        using var fabric = NaturalMaterialCatalog.create("fabric/denim");
        var wood = document.create_live_material(oak);
        var denim = document.create_live_material(fabric);
        using var leftMask = Pixels(size, Colors.Transparent);
        using var rightMask = Pixels(size, Colors.Transparent);
        var rightRegion = new Rect2I(56, 0, 40, 64);
        leftMask.FillRect(new Rect2I(0, 0, 40, 64), Colors.White);
        rightMask.FillRect(rightRegion, Colors.White);
        var pattern = document.add_live_region(left, wood.id, ImageTexture.CreateFromImage(leftMask))!;
        document.add_live_region(right, denim.id, ImageTexture.CreateFromImage(rightMask));
        using var coordinates = Image.CreateEmpty(3, 2, false, Image.Format.Rgf);
        coordinates.Fill(new Color(-413.125f, 762.375f, 0, 1));
        pattern.coordinates = ImageTexture.CreateFromImage(coordinates);
        pattern.coordinate_rect = new Rect2(0.1f, 0.2f, 0.3f, 0.4f);
        const string path = "user://live_coordinate_roundtrip.tres";
        try
        {
            using var snapshot = document.snapshot();
            snapshot.pack_live_material_textures();
            Check(ResourceSaver.Save(snapshot, path) == Error.Ok, "Native documents store floating-point coordinates");
            using var loaded = ResourceLoader.Load<KiwiImageDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var saved = loaded?.layers[0].live_paint[0];
            using var serialized = saved?.coordinates?.GetImage();
            Check(serialized != null && serialized.GetData().SequenceEqual(coordinates.GetData()), "Reopening preserves exact signed floating-point coordinates");
            Check(saved?.coordinate_rect == pattern.coordinate_rect, "Reopening preserves the cropped coordinate rectangle");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        pattern.coordinates = null;
        if (DisplayServer.GetName() == "headless") return;
        var renderer = new KiwiImageRenderer();
        AddChild(renderer);
        try
        {
            renderer.sync(document);
            await Draw(28);
            Settings View(KiwiImageLayer layer) => renderer.views[layer.id].AsGodotDictionary();
            int Count(KiwiImageLayer layer) => View(layer)["frames_rendered"].AsInt32();
            bool Dormant(KiwiImageLayer layer)
            {
                var view = View(layer);
                return view["base"].As<SubViewport>().RenderTargetUpdateMode == SubViewport.UpdateMode.Disabled &&
                    view["stages"].AsGodotArray().All(stage => stage.AsGodotDictionary()["viewport"].As<SubViewport>().RenderTargetUpdateMode ==
                        SubViewport.UpdateMode.Disabled);
            }
            Image Render() => renderer.export_viewport.GetTexture().GetImage();
            Check(Dormant(left) && Dormant(right), "Static source and effect chains become dormant");
            using var before = Render();
            Check(before.GetPixel(20, 20).A > 0.99 && before.GetPixel(70, 20).A > 0.99, "Dormant caches retain visible material output");
            int leftCount = Count(left), rightCount = Count(right);
            await Draw(4);
            Check(Count(left) == leftCount && Count(right) == rightCount, "Unchanged layers run no additional source passes");
            using var edit = wood.material!.copy_material();
            edit.parameters["primary"] = new Color("18bd24");
            edit.parameters["secondary"] = new Color("8dfa63");
            document.set_live_material(wood.id, edit);
            renderer.sync(document);
            Check(!Dormant(left) && Dormant(right), "Template editing wakes only the owner");
            await Draw(28);
            using var after = Render();
            Check(Math.Abs(after.GetPixel(20, 20).G - before.GetPixel(20, 20).G) > 0.1, "Template changes appear in the live cache");
            using var unchangedBefore = before.GetRegion(rightRegion);
            using var unchangedAfter = after.GetRegion(rightRegion);
            Check(unchangedBefore.GetData().SequenceEqual(unchangedAfter.GetData()), "The unrelated material remains pixel-identical");
            Check(Count(left) > leftCount && Count(right) == rightCount, "Only the changed layer renders additional source passes");

            var group = KiwiImageLayer.create("group", size);
            var clipped = KiwiImageLayer.create("paint", size);
            left.parent_id = clipped.parent_id = group.id;
            clipped.clip_to_below = true;
            using var fill = Pixels(size, Colors.Blue);
            clipped.texture = ImageTexture.CreateFromImage(fill);
            document.layers = new Godot.Collections.Array<KiwiImageLayer> { group, left, clipped, right };
            renderer.sync(document);
            await Draw(28);
            Check(Dormant(group) && Dormant(clipped), "Group and clipping chains settle into cached output");
            using var grouped = Render();
            Check(grouped.GetPixel(20, 20).B > 0.99 && grouped.GetPixel(48, 20).A < 0.01, "Clipped children use live region coverage");
            rightCount = Count(right);
            int groupCount = Count(group), clipCount = Count(clipped);
            leftMask.FillRect(new Rect2I(0, 0, 24, 64), Colors.Transparent);
            ((ImageTexture)pattern.coverage!).Update(leftMask);
            renderer.invalidate_layer(left.id);
            Check(!Dormant(left) && !Dormant(group) && !Dormant(clipped), "In-place mask writes wake the source, group and clipping chain");
            Check(Dormant(right), "In-place updates preserve the unrelated layer's cached output");
            await Draw(28);
            using var erased = Render();
            Check(erased.GetPixel(20, 20).A < 0.01 && erased.GetPixel(30, 20).B > 0.99, "Group and clip output follow updated coverage");
            Check(Count(group) > groupCount && Count(clipped) > clipCount && Count(right) == rightCount, "Only dependency passes rerender");
            using var painted = right.texture!.GetImage();
            painted.FillRect(rightRegion, Colors.Red);
            ((ImageTexture)right.texture).Update(painted);
            renderer.invalidate_layer(right.id);
            await Draw(28);
            using var raster = Render();
            Check(raster.GetPixel(70, 20).R > 0.99, "Raster gestures refresh cached source pixels");
            using var shader = new Shader { Code = "shader_type canvas_item; render_mode unshaded; void fragment(){vec4 c=texture(TEXTURE,UV); COLOR=vec4(vec3(.5+.5*sin(TIME*6.0)),c.a);}" };
            right.effects.Add(new Settings { ["id"] = "clock", ["type"] = "shader", ["shader"] = shader, ["enabled"] = true });
            renderer.sync(document);
            await Draw(28);
            Check(!Dormant(right) && Dormant(left) && Dormant(group), "A TIME shader updates while static dependencies remain cached");
            leftCount = Count(left);
            rightCount = Count(right);
            var brightness = new float[4];
            for (int frame = 0; frame < brightness.Length; frame++)
            {
                using var output = Render();
                brightness[frame] = output.GetPixel(70, 20).R;
                if (frame == brightness.Length - 1) break;
                await ToSignal(GetTree().CreateTimer(0.11), SceneTreeTimer.SignalName.Timeout);
                await Draw(3);
            }
            Check(Count(right) > rightCount && Count(left) == leftCount, "The animated layer submits passes without awakening static sources");
            Check(brightness.Max() - brightness.Min() > 0.01f, "The time-dependent shader output animates");
            right.effects[0]["enabled"] = false;
            renderer.sync(document);
            await Draw(28);
            Check(Dormant(right), "Disabling the animated effect restores static caching");
        }
        finally
        {
            renderer.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }
}
