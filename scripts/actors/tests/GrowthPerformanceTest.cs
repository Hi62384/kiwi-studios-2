using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class GrowthPerformanceTest : Node
{
    public override async void _Ready()
    {
        int exitCode = Measure();
        for (int frame = 0; frame < 3; frame++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GetTree().Quit(exitCode);
    }

    private static int Measure()
    {
        using var session = new KiwiModelSession();
        session.add("Plane", new Settings { ["size"] = new Vector3(2, 1, 2) });
        KiwiSurfaceGrowth.add(session, 1);
        var data = session.primary()!.growth!;
        data.settings["density"] = 1000;
        data.settings["quality"] = 0;
        session.document.prepare_growth();
        KiwiSurfaceGrowth.render(data);
        using var tool = new KiwiGroomTool { radius = .15, through = true, tool = "Comb" };
        var elapsed = new double[4];
        var touched = new int[4];
        var rebuilt = new long[4];
        for (int index = 0; index < 4; index++)
        {
            var center = new Vector3(-.5f + index * .25f, 0, 0);
            ulong started = Time.GetTicksUsec();
            long previous = data.chunk_builds;
            touched[index] = tool.apply_at(data, center, new Vector3(.1f, 0, 0), Vector3.Up);
            KiwiSurfaceGrowth.render(data);
            elapsed[index] = (Time.GetTicksUsec() - started) / 1000.0;
            rebuilt[index] = data.chunk_builds - previous;
        }
        GD.Print($"DENSE_GROOM roots={data.roots.Count} touched={string.Join(", ", touched)} total_ms={string.Join(", ", elapsed)} rebuilt_chunks={string.Join(", ", rebuilt)} cached_chunks={data.chunks.Count}");
        bool passed = rebuilt.All(count => count < data.chunks.Count / 2.0);
        var posed = KiwiSurfaceGrowth.render(data, data.source_points);
        bool released = posed.GetSurfaceCount() > 0 && data.chunks.Count == 0 && data.render_cache == null;
        GD.Print($"DENSE_GROOM_POSED released_intermediate_chunks={released} surfaces={posed.GetSurfaceCount()}");
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        process.Refresh();
        GD.Print($"DENSE_GROOM_MEMORY working_set_mib={process.WorkingSet64 / 1048576.0:F1} peak_mib={process.PeakWorkingSet64 / 1048576.0:F1}");
        passed &= released;
        if (!passed) GD.PushError("Local grooming rebuilt at least half of the groom");
        return passed ? 0 : 1;
    }
}
