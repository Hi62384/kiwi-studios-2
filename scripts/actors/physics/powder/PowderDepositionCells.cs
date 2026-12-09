using System;
using Godot;
using GArray = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

public partial class PowderTransportOperations
{
    private static (Settings Cells, double Size) SharedDepositCells(GArray batches)
    {
        double size = .001;
        foreach (var item in batches)
        {
            var settings = item.AsGodotDictionary()["settings"].AsGodotDictionary();
            double radius = Get(settings, "powder_radius", .05).AsDouble();
            if (double.IsFinite(radius) && radius > 0) size = Math.Max(size, radius * 4);
        }
        if (!double.IsFinite(size)) size = .2;
        var cells = new Settings();
        foreach (var item in batches)
        {
            var batch = item.AsGodotDictionary();
            var data = batch["state"].AsGodotDictionary();
            var deposits = Get(data, "powder_deposits", new Settings()).AsGodotDictionary();
            if (deposits.Count == 0) continue;
            var ids = Get(data, "powder_ids", Array.Empty<int>()).AsInt32Array();
            var phase = Get(data, "powder_phase", Array.Empty<byte>()).AsByteArray();
            var radii = Get(data, "powder_radii", Array.Empty<float>()).AsFloat32Array();
            var masses = Get(data, "powder_masses", Array.Empty<float>()).AsFloat32Array();
            int count = Math.Min(Math.Min(ids.Length, phase.Length), Math.Min(radii.Length, masses.Length));
            float aspect = PowderGrainContactShape.Aspect(batch["settings"].AsGodotDictionary());
            for (int i = 0; i < count; i++)
            {
                if (phase[i] != 1 || !deposits.TryGetValue(ids[i], out var value)) continue;
                var deposit = value.AsGodotDictionary();
                if (!deposit.ContainsKey("actor") || !deposit.ContainsKey("local") || !deposit.ContainsKey("normal") ||
                    !deposit["local"].AsVector3().IsFinite() || !deposit["normal"].AsVector3().IsFinite() ||
                    !Get(deposit, "surface_normal_local", deposit["normal"]).AsVector3().IsFinite() ||
                    !Get(deposit, "surface_local", deposit["local"]).AsVector3().IsFinite() ||
                    !float.IsFinite(radii[i]) || radii[i] <= 0 || !float.IsFinite(masses[i]) || masses[i] <= 0) continue;
                AccumulateDeposit(cells, deposit, masses[i], PowderGrainContactShape.Volume(radii[i], aspect), size);
            }
        }
        return (cells, size);
    }

    // Project contact points into the dominant local surface plane so that
    // successive grains contribute to the same thickness column.
    private static string DepositCellKey(Settings deposit, double cellSize)
    {
        var point = Get(deposit, "surface_local", deposit["local"]).AsVector3();
        var normal = Get(deposit, "surface_normal_local", deposit["normal"]).AsVector3();
        var abs = normal.Abs();
        int axis = abs.X >= abs.Y && abs.X >= abs.Z ? 0 : abs.Y >= abs.Z ? 1 : 2;
        int u = axis == 0 ? 1 : 0;
        int v = axis == 2 ? 1 : 2;
        long x = (long)Math.Floor(point[u] / cellSize);
        long y = (long)Math.Floor(point[v] / cellSize);
        long plane = (long)Math.Floor(point[axis] / cellSize);
        int side = normal[axis] < 0 ? -1 : 1;
        return deposit["actor"].AsString() + ":" + axis + ":" + side + ":" + plane + ":" + x + ":" + y;
    }

    private static void AccumulateDeposit(Settings cells, Settings deposit, double mass, double volume, double cellSize)
    {
        string key = DepositCellKey(deposit, cellSize);
        if (!cells.ContainsKey(key))
            cells[key] = new Settings { ["actor"] = deposit["actor"], ["mass"] = 0.0, ["volume"] = 0.0,
                ["area"] = cellSize * cellSize, ["count"] = 0 };
        var cell = cells[key].AsGodotDictionary();
        cell["mass"] = cell["mass"].AsDouble() + mass;
        cell["volume"] = cell["volume"].AsDouble() + volume;
        cell["count"] = cell["count"].AsInt64() + 1;
        cell["thickness"] = cell["volume"].AsDouble() / cell["area"].AsDouble();
    }
}
