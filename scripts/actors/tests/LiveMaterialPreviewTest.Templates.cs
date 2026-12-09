using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;

public partial class LiveMaterialPreviewTest
{
    private async Task LiveTemplates()
    {
        var extent = new Vector2I(128, 96);
        var canvas = new Rect2I(Vector2I.Zero, extent);
        Texture2D Mask(Rect2I area, float alpha = 1)
        {
            using var image = Image.CreateEmpty(extent.X, extent.Y, false, Image.Format.Rgba8);
            image.FillRect(area, new Color(1, 1, 1, alpha));
            return ImageTexture.CreateFromImage(image);
        }
        double RegionDifference(Image a, Image b, Rect2I area)
        {
            using var first = a.GetRegion(area);
            using var second = b.GetRegion(area);
            return Difference(first, second);
        }
        using var original = new KiwiImageDocument { canvas_size = extent };
        var layer = KiwiImageLayer.create("paint", extent);
        original.layers.Add(layer);
        using var raster = layer.texture!.GetImage();
        raster.FillRect(new Rect2I(0, 0, 128, 8), Colors.Red);
        layer.texture = ImageTexture.CreateFromImage(raster);
        var oak = original.create_live_material(NaturalMaterialCatalog.create("wood/oak"), "Table");
        var denim = original.create_live_material(NaturalMaterialCatalog.create("fabric/denim"), "Table");
        string oakId = oak.id, denimId = denim.id;
        Check(oakId != denimId, "Equal labels still create independent stable IDs");
        var left = new Rect2I(8, 16, 40, 24);
        var right = new Rect2I(70, 16, 40, 24);
        var bottom = new Rect2I(20, 60, 80, 24);
        var fractional = Mask(left, 0.65f);
        var first = original.add_live_region(layer, oakId, fractional)!;
        Check(layer.live_paint.Count == 2 && !layer.texture!.GetImage().GetUsedRect().HasArea() && layer.paint_base == layer.texture,
            "Starting a material preserves the existing raster underneath and leaves a blank paint surface");
        var other = KiwiImageLayer.create("paint", extent);
        original.layers.Add(other);
        original.add_live_region(other, oakId, Mask(right));
        original.add_live_region(layer, denimId, Mask(bottom));
        using var prior = original.snapshot();
        using var material = oak.material!.copy_material();
        material.parameters["primary"] = new Color("0a600e");
        material.parameters["secondary"] = new Color("8de542");
        original.set_live_material(oakId, material);
        Check(prior.live_material_for_id(oakId)!.material!.parameters["primary"].AsColor() != material.parameters["primary"].AsColor() &&
            denim.material!.parameters["primary"].AsColor() != material.parameters["primary"].AsColor(), "Updating a template leaves other templates and history untouched");
        Check(first.coverage == fractional && prior.layers[0].live_paint[1] != first && prior.layers[0].live_paint[1].coverage == first.coverage,
            "Template changes retain exact mask pixels and history copies only editable metadata");
        using var document = original.snapshot();
        Check(original.delete_live_material(oakId) && layer.live_paint.Count == 2 && layer.live_paint[^1].template_id == denimId && other.live_paint.Count == 0,
            "Deleting a template removes only its regions across all layers");
        using var frozen = layer.live_paint[0].raster!.GetImage();
        Check(frozen.GetData().SequenceEqual(raster.GetData()), "Deleting template regions preserves unrelated raster");
        Check(document.live_material_has_artwork(oakId), "An undo snapshot restores template and regions");
        string path = $"user://live_materials_{ActorData.new_id()}.tres";
        var renderer = new KiwiImageRenderer();
        try
        {
            using var saved = document.snapshot();
            saved.pack_live_material_textures();
            Check(ResourceSaver.Save(saved, path) == Error.Ok, "Document saves packed material coverage");
            using var loaded = ResourceLoader.Load<KiwiImageDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded.live_materials.Count == 2 && loaded.layers[1].live_paint[0].template_id == oakId &&
                loaded.live_material_for_id(oakId)!.material!.parameters["primary"].AsColor() == material.parameters["primary"].AsColor(),
                "Reopen preserves templates, parameters and cross-layer ownership");
            using var sourceMask = fractional.GetImage();
            using var loadedMask = loaded.layers[0].live_paint[1].coverage!.GetImage();
            Check(sourceMask.GetData().SequenceEqual(loadedMask.GetData()), "Round-trip preserves exact fractional mask bytes");
            using var erased = document.snapshot();
            using var eraser = Mask(new Rect2I(8, 16, 10, 12)).GetImage();
            erased.layers[0].erase_live_paint(eraser);
            using var afterErase = erased.layers[0].live_paint[1].coverage!.GetImage();
            using var refMask = document.layers[0].live_paint[1].coverage!.GetImage();
            Check(afterErase.GetPixel(10, 20).A == 0 && refMask.GetPixel(10, 20).A > 0.6, "Erasing coverage preserves the undo snapshot");
            if (DisplayServer.GetName() == "headless") return;
            AddChild(renderer);
            async Task<Image> Render(KiwiImageDocument requested)
            {
                renderer.sync(requested);
                return (await renderer.ReadFlattened())!;
            }
            using var before = await Render(document);
            Check(before.GetPixel(2, 2).R > 0.95 && Math.Abs(before.GetPixel(20, 20).A - 0.65) < 0.02,
                "Render retains raster order and fractional paint opacity");
            using var reopened = await Render(loaded);
            Check(Difference(before, reopened) < 0.001, "Reopened file renders the same artwork");
            document.layers[0].live_paint[1].opacity = 0.5;
            using var lowered = await Render(document);
            Check(Math.Abs(lowered.GetPixel(20, 20).A - 0.325) < 0.02, "Region opacity multiplies stored coverage once");
            document.layers[0].live_paint[1].opacity = 1;
            using var changed = document.live_material_for_id(oakId)!.material!.copy_material();
            changed.parameters["primary"] = new Color("830918");
            changed.parameters["secondary"] = new Color("fa705e");
            document.set_live_material(oakId, changed);
            using var recolored = await Render(document);
            Check(RegionDifference(before, recolored, left) > 0.03 && RegionDifference(before, recolored, right) > 0.03,
                "A template color edit updates existing regions across layers");
            Check(RegionDifference(before, recolored, bottom) < 0.001, "Another template's pixels remain independent");
            using var scaled = changed.copy_material();
            scaled.texture_size *= 2.7;
            document.set_live_material(oakId, scaled);
            using var rescaled = await Render(document);
            Check(RegionDifference(recolored, rescaled, right) > 0.004 && rescaled.GetPixel(3, 50).A == 0, "Texture scale changes pattern but preserves coverage");
            using var undoBake = document.snapshot();
            var active = document.live_material_for_id(oakId)!;
            active.visible = false;
            async Task<bool> Bake() => (await GodotRequest.Resolve(renderer, renderer.bake_live_material(oakId))).AsBool();
            Check(!await Bake() && document.live_material_has_artwork(oakId), "Hidden templates cannot accidentally bake to blank pixels");
            active.visible = true;
            Check(await Bake(), "GPU bake succeeds");
            using var baked = await Render(document);
            Check(Difference(rescaled, baked) < 0.006, "Bake preserves exact appearance and opacity within pixel tolerance");
            Check(document.live_material_for_id(oakId) == null && document.live_material_for_id(denimId) != null,
                "Bake removes only the finished template");
            Check(document.layers[1].live_paint.Count == 0 && document.layers[1].texture!.GetImage().GetUsedRect().HasArea(),
                "A completely baked layer is an ordinary editable raster");
            Check(document.layers[0].live_paint.Count == 3 && document.layers[0].live_paint[1].raster != null, "Partial bake preserves operation order");
            using var unrelated = document.live_material_for_id(denimId)!.material!.copy_material();
            unrelated.parameters["primary"] = Colors.Yellow;
            document.set_live_material(denimId, unrelated);
            using var changedOther = await Render(document);
            Check(RegionDifference(baked, changedOther, right) < 0.001, "Baked pixels stay independent of future edits");
            using var undone = await Render(undoBake);
            Check(Difference(rescaled, undone) < 0.001, "Undo snapshot restores the complete pre-bake rendering");
            var topLayer = undoBake.layers[0];
            using var paint = topLayer.texture!.GetImage();
            paint.FillRect(left, Colors.Blue);
            topLayer.texture = ImageTexture.CreateFromImage(paint);
            using var painted = await Render(undoBake);
            Check(painted.GetPixel(20, 20).B > 0.98 && painted.GetPixel(20, 20).R < 0.02, "Color paint goes over older procedural regions");
            undoBake.add_live_region(topLayer, denimId, Mask(new Rect2I(8, 16, 15, 24)));
            using var ordered = await Render(undoBake);
            Check(ordered.GetPixel(15, 20).B < 0.95 && ordered.GetPixel(35, 20).B > 0.98, "Later material respects its coverage above intervening paint");
            using var source = await renderer.ReadSource(topLayer);
            Check(source?.GetPixel(35, 20).B > 0.98, "Bucket source includes raster and material segments");
            topLayer.opacity = 0.5;
            topLayer.position = Vector2.Down * 4;
            using var clip = Mask(canvas).GetImage();
            clip.FillRect(new Rect2I(0, 0, 64, 96), Colors.Black);
            topLayer.mask = ImageTexture.CreateFromImage(clip);
            using var masked = await Render(undoBake);
            Check(masked.GetPixel(35, 24).A < 0.01 && masked.GetPixel(85, 70).A is > 0.45f and < 0.55f,
                "Layer mask and opacity apply to the entire transformed live stack");
            using var sheet = Image.CreateEmpty(128 * 4, 96, false, Image.Format.Rgba8);
            Image[] steps = { before, recolored, rescaled, baked };
            for (int index = 0; index < steps.Length; index++) sheet.BlitRect(steps[index], canvas, new Vector2I(index * 128, 0));
            sheet.SavePng("res://.godot/verification/live_material_workflow.png");
            ulong start = Time.GetTicksUsec();
            for (int index = 0; index < 120; index++) renderer.sync(undoBake);
            GD.Print($"Live stack sync {(Time.GetTicksUsec() - start) / 120000.0:F3} ms/update");

            using var groups = new KiwiImageDocument { canvas_size = extent };
            var group = KiwiImageLayer.create("group", extent);
            group.opacity = 0.4;
            var background = KiwiImageLayer.create("paint", extent);
            background.parent_id = group.id;
            background.texture = Mask(new Rect2I(0, 0, 64, 96));
            var foreground = KiwiImageLayer.create("paint", extent);
            foreground.parent_id = group.id;
            foreground.clip_to_below = true;
            groups.layers = new() { group, background, foreground };
            var template = groups.create_live_material(NaturalMaterialCatalog.create("wood/oak"));
            groups.add_live_region(foreground, template.id, Mask(canvas));
            using var grouped = await Render(groups);
            Check(Math.Abs(grouped.GetPixel(20, 30).A - 0.4) < 0.02 && grouped.GetPixel(100, 30).A < 0.01 &&
                grouped.GetPixel(20, 30).R < 0.9, "Groups apply opacity once and retain clip-to-below material color");
            group.position = new Vector2(16, 8);
            using var moved = await Render(groups);
            Check(moved.GetPixel(8, 30).A < 0.01 && moved.GetPixel(30, 40).A > 0.35, "Group transform moves its whole composite");
            group.visible = false;
            using var hidden = await Render(groups);
            Check(!hidden.GetUsedRect().HasArea(), "Hiding a group hides all live regions");
            group.visible = true;
            using var groupMask = Mask(canvas).GetImage();
            groupMask.FillRect(new Rect2I(0, 0, 128, 48), Colors.Black);
            group.mask = ImageTexture.CreateFromImage(groupMask);
            using var groupMasked = await Render(groups);
            Check(groupMasked.GetPixel(30, 30).A < 0.01 && groupMasked.GetPixel(30, 70).A > 0.35, "Group mask clips all children together");
            group.mask = null;
            foreground.isolated = true;
            using var isolated = await Render(groups);
            Check(isolated.GetPixel(30, 40).A > 0.35 && !groups.isolation_allows(background), "An isolated child remains visible through its group and hides siblings");
            foreground.isolated = false;
            group.isolated = true;
            Check(groups.isolation_allows(background) && groups.isolation_allows(foreground), "Isolating a group includes all owned layers");
            group.isolated = false;
            group.opacity = 1;
            group.position = Vector2.Zero;
            groups.resize_layer(group, new Vector2(64, 48));
            renderer.sync_transforms(groups);
            await Draw(14);
            using var resized = renderer.export_viewport.GetTexture().GetImage();
            Check(resized.GetPixel(24, 30).A > 0.95 && resized.GetPixel(40, 30).A < 0.01, "Group resize scales children once");
        }
        finally
        {
            if (renderer.IsInsideTree()) renderer.QueueFree();
            else renderer.Free();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            DirAccess.RemoveAbsolute(path);
        }
    }
}
