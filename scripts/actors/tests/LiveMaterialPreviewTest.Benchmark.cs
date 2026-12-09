using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class LiveMaterialPreviewTest
{
    private static Settings CoverageHashes(KiwiImageDocument document)
    {
        var hashes = new Settings();
        foreach (var layer in document.layers)
        foreach (var region in layer.live_paint)
        {
            if (region.coverage == null) continue;
            using var pixels = region.coverage.GetImage();
            hashes[$"{layer.id}/{region.id}"] = (long)GD.Hash(pixels.GetData());
        }
        return hashes;
    }

    private static bool ValidBenchmarkImage(Image image, Vector2I extent)
    {
        if (image.GetSize() != extent || !image.GetUsedRect().HasArea()) return false;
        for (int row = 0; row < 2; row++)
        for (int col = 0; col < 3; col++)
        {
            Color pixel = image.GetPixel((col * 2 + 1) * extent.X / 6, (row * 2 + 1) * extent.Y / 4);
            if (Math.Abs(pixel.A - 0.8f) > 0.025f) return false;
        }
        return true;
    }

    private async Task Benchmark()
    {
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("The benchmark requires a rendered viewport.");
        var modes = new (Vector2I Extent, bool Adaptive)[]
        {
            (new Vector2I(1280, 720), false), (new Vector2I(2048, 2048), false),
            (new Vector2I(4096, 4096), false), (new Vector2I(4096, 4096), true)
        };
        bool adaptiveOnly = OS.GetCmdlineUserArgs().Contains("--adaptive-only");
        var oldVsync = DisplayServer.WindowGetVsyncMode();
        int oldLimit = Engine.MaxFps;
        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        Engine.MaxFps = 0;
        using var results = new GArray();
        try
        {
            foreach (var (extent, adaptive) in modes.Where(mode => !adaptiveOnly || mode.Adaptive))
            {
                results.Add(await MeasureLiveMaterial(extent, adaptive));
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            string name = adaptiveOnly ? "live_material_benchmark_adaptive.json" : "live_material_benchmark.json";
            using var output = FileAccess.Open($"user://{name}", FileAccess.ModeFlags.Write);
            output.StoreString(Json.Stringify(results, "\t"));
        }
        finally
        {
            DisplayServer.WindowSetVsyncMode(oldVsync);
            Engine.MaxFps = oldLimit;
        }
    }

    private async Task<Settings> MeasureLiveMaterial(Vector2I extent, bool adaptive)
    {
        using var document = new KiwiImageDocument { canvas_size = extent };
        string[] ids = { "wood/oak", "fabric/denim", "stone/marble" };
        var templates = ids.Select(id =>
        {
            using var material = NaturalMaterialCatalog.create(id);
            material.texture_size = 128;
            material.relief = 0.2;
            return document.create_live_material(material);
        }).ToArray();
        for (int row = 0; row < 2; row++)
        {
            var layer = KiwiImageLayer.create("paint", extent);
            document.layers.Add(layer);
            for (int col = 0; col < templates.Length; col++)
            {
                using var mask = Pixels(extent, Colors.Transparent);
                mask.FillRect(new Rect2I(col * extent.X / 3, row * extent.Y / 2, extent.X / 3, extent.Y / 2),
                    new Color(1, 1, 1, 0.8f));
                document.add_live_region(layer, templates[col].id, ImageTexture.CreateFromImage(mask));
            }
        }
        var renderer = new KiwiImageRenderer();
        AddChild(renderer);
        try
        {
            if (adaptive)
            {
                renderer.set_interactive_preview(true);
                renderer.set_preview_camera(new Vector2(2048, 2048), Vector2.Zero, 0.5);
            }
            renderer.sync(document);
            Vector2I outputExtent = adaptive ? new Vector2I(2048, 2048) : extent;
            SubViewport[] Surfaces() => renderer.FindChildren("*", "SubViewport", owned: false).OfType<SubViewport>().ToArray();
            var measured = Surfaces();
            foreach (var surface in measured) RenderingServer.ViewportSetMeasureRenderTime(surface.GetViewportRid(), true);
            await Draw(15);
            int initialViewportCount = Surfaces().Length;
            using var original = CoverageHashes(document);
            using var before = renderer.export_viewport.GetTexture().GetImage();
            Check(ValidBenchmarkImage(before, outputExtent), $"{extent} renders all material coverage at its preview size");
            const int frames = 24;
            var wallClock = new double[frames];
            double synchronization = 0, gpu = 0, renderCpu = 0;
            for (int frame = 0; frame < frames; frame++)
            {
                using var edited = templates[0].material!.copy_material();
                edited.parameters["contrast"] = 0.8 + (frame % 8) * 0.1;
                ulong start = Time.GetTicksUsec();
                document.set_live_material(templates[0].id, edited);
                renderer.sync(document);
                synchronization += Time.GetTicksUsec() - start;
                var active = measured.Where(surface => surface.RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled)
                    .Select(surface => surface.GetViewportRid()).ToArray();
                await Draw(1);
                wallClock[frame] = (Time.GetTicksUsec() - start) / 1000.0;
                foreach (var surface in active)
                {
                    gpu += RenderingServer.ViewportGetMeasuredRenderTimeGpu(surface);
                    renderCpu += RenderingServer.ViewportGetMeasuredRenderTimeCpu(surface);
                }
            }
            Array.Sort(wallClock);
            await Draw(15);
            using var after = renderer.export_viewport.GetTexture().GetImage();
            using var coverage = CoverageHashes(document);
            bool stable = original.RecursiveEqual(coverage);
            bool valid = ValidBenchmarkImage(after, outputExtent);
            bool changed = valid && GD.Hash(before.GetData()) != GD.Hash(after.GetData());
            int viewportCount = Surfaces().Length;
            Check(stable && valid && changed && viewportCount == initialViewportCount,
                $"{extent} material edits change output while retaining coverage and viewport count");
            var result = new Settings
            {
                ["size"] = extent.ToString(), ["layers"] = 2, ["regions"] = 6, ["templates"] = 3,
                ["preview_mode"] = adaptive ? "adaptive_interactive" : "native", ["render_scale"] = renderer.render_scale,
                ["rendered_extent"] = outputExtent.ToString(), ["renderer"] = RenderingServer.GetCurrentRenderingMethod(), ["frames"] = frames,
                ["mean_sync_cpu_ms"] = synchronization / (frames * 1000), ["mean_rendered_frame_wall_ms"] = wallClock.Average(),
                ["median_rendered_frame_wall_ms"] = wallClock[12], ["p95_rendered_frame_wall_ms"] = wallClock[22],
                ["mean_viewport_gpu_ms"] = gpu / frames, ["mean_viewport_render_cpu_ms"] = renderCpu / frames,
                ["gpu_timestamps_available"] = gpu > 0, ["viewports_before"] = initialViewportCount, ["viewports_after"] = viewportCount,
                ["coverage_regions_checked"] = original.Count, ["coverage_unchanged"] = stable,
                ["valid_rendered_output"] = valid, ["parameter_changed_rendered_pixels"] = changed
            };
            GD.Print("LIVE_MATERIAL_BENCHMARK ", Json.Stringify(result));
            return result;
        }
        finally
        {
            renderer.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }
}
