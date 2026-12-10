using System;
using System.Linq;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class TerrainGenerationTest
{
    private static float[] FloatField(Settings data, string field) => data[field].AsFloat32Array();
    private static double Sum(Settings data, string field) => FloatField(data, field).Sum(value => (double)value);

    private void ErosionFields()
    {
        const int size = 25;
        var dimensions = new Vector2(24, 24);
        var source = new float[size * size];
        for (int z = 0; z < size; z++)
            for (int x = 0; x < size; x++)
                source[x + z * size] = x * 0.3f + Mathf.Sin(z * 0.5f) * 0.1f;
        var original = (float[])source.Clone();
        using var hydraulic = new KiwiTerrainErosion { iterations = 30 };
        using var result = hydraulic.apply(source, size, dimensions);
        using var repeat = hydraulic.apply(source, size, dimensions);
        Check(source.SequenceEqual(original) && !FloatField(result, "heights").SequenceEqual(source),
            "Hydraulic erosion changes heights and preserves its input");
        Check(FloatField(result, "heights").SequenceEqual(FloatField(repeat, "heights")) &&
            FloatField(result, "sediment").SequenceEqual(FloatField(repeat, "sediment")), "Hydraulic rainfall and transport are deterministic");
        double massError = Sum(result, "heights") + Sum(result, "sediment") - source.Sum(value => (double)value);
        Check(Math.Abs(massError) < 0.02, "Hydraulic erosion conserves ground and suspended sediment");
        Vector2 direction = result["flow"].AsVector2Array().Aggregate(Vector2.Zero, (total, value) => total + value);
        Check(direction.X < -0.1 && Sum(result, "accumulation") > 0, "Downhill flow records drainage");
        Check(Sum(result, "erosion") > 0 && Sum(result, "deposition") > 0, "Transport records sediment pickup and deposition");
        string[] fields = { "heights", "water", "sediment", "erosion", "deposition" };
        Check(fields.All(field => FloatField(result, field).All(value => float.IsFinite(value) && (field == "heights" || value >= -0.00001))),
            "Hydraulic fields are finite with nonnegative water and sediment");

        using var thermal = new KiwiTerrainErosion { mode = 1, iterations = 50, strength = 1, mobility = 1 };
        const int peakIndex = 8 + 8 * 17;
        var peak = new float[17 * 17];
        peak[peakIndex] = 12;
        using var settled = thermal.apply(peak, 17, new Vector2(16, 16));
        Check(FloatField(settled, "heights")[peakIndex] < 8 && Sum(settled, "deposition") > 1, "Thermal erosion moves peak material downhill");
        Check(Math.Abs(Sum(settled, "heights") - 12) < 0.001, "Thermal movement conserves physical material");

        hydraulic.mask = new Settings { ["center"] = Vector2.Zero, ["radius"] = 5, ["falloff"] = 0.3 };
        using var masked = hydraulic.apply(source, size, dimensions);
        float[] maskedHeights = FloatField(masked, "heights");
        bool protectedOutside = true;
        for (int z = 0; z < size; z++)
            for (int x = 0; x < size; x++)
                if (new Vector2(x - 12, z - 12).Length() > 5)
                    protectedOutside &= maskedHeights[x + z * size] == source[x + z * size];
        Check(protectedOutside && !maskedHeights.SequenceEqual(source), "Regional erosion protects terrain outside its mask");
        using var cancelled = hydraulic.apply(source, size, dimensions, Callable.From(() => true));
        Check(cancelled["cancelled"].AsBool() && FloatField(cancelled, "heights").SequenceEqual(source), "Cancellation preserves the source");

        using var terrain = new KiwiEnvironmentTerrain { resolution = 33, amplitude = 15, generation = KiwiTerrainGenerator.preset(2) };
        terrain.prepare();
        var before = (float[])terrain._base.Clone();
        thermal.iterations = 10;
        terrain.erosion = new GArray { thermal };
        terrain.prepare();
        Check(!terrain._base.SequenceEqual(before) && terrain.derived_fields.ContainsKey(thermal.operation_id),
            "Terrain evaluates ordered erosion into geometry and derived fields");
        terrain.erosion.Clear();
        terrain.prepare();
        Check(terrain._base.SequenceEqual(before), "Removing erosion restores the procedural source");

        thermal.include_sculpt = true;
        terrain.erosion.Add(thermal);
        terrain.apply_samples(new Settings { [16+16*33]=2.0 });
        terrain.resolution=65;
        terrain.prepare();
        using var operations=new TerrainDataOperations();
        Check(terrain.edits.Length==65*65 && terrain._base_key==operations.base_signature(terrain),
            "Resizing sculpt-aware erosion commits the signature of the actual resampled grid");
        var committedBase=terrain._base;
        terrain.prepare();
        Check(ReferenceEquals(committedBase,terrain._base),"An unchanged resized terrain does not regenerate again");
        terrain.resolution=129;
        Check(!terrain.prepare_water(Callable.From(()=>true)) && terrain._base_key==long.MinValue,
            "Cancelling base preparation prevents downstream water publication");
    }

    private void DrainageFields()
    {
        const int size = 33;
        var dimensions = new Vector2(32, 32);
        var source = new float[size * size];
        for (int z = 0; z < size; z++)
            for (int x = 0; x < size; x++)
                source[x + z * size] = 8 - z * 0.4f + (x - 16) * (x - 16) * 0.025f;
        var original = (float[])source.Clone();
        using var water = new KiwiTerrainHydrology { catchment_threshold = 8, rainfall_variation = 0, automatic_lakes = false };
        using var first = water.generate(source, size, dimensions, 41);
        using var repeat = water.generate(source, size, dimensions, 41);
        using var paths = first["paths"].AsGodotArray();
        Check(!first["cancelled"].AsBool() && source.SequenceEqual(original) && paths.Count > 0,
            "Drainage finds real downhill river paths and preserves its source");
        Check(FloatField(first, "delta").SequenceEqual(FloatField(repeat, "delta")) &&
            paths.RecursiveEqual(repeat["paths"].AsGodotArray()), "Routing, widths and channel carving are deterministic");

        int[] downstream = first["downstream"].AsInt32Array();
        double outletArea = 0;
        bool acyclic = true;
        float[] accumulation = FloatField(first, "accumulation");
        for (int index = 0; index < downstream.Length; index++)
        {
            if (downstream[index] < 0) outletArea += accumulation[index];
            int cursor = index;
            int hops = 0;
            while (cursor >= 0 && hops < downstream.Length)
            {
                cursor = downstream[cursor];
                hops++;
            }
            acyclic &= cursor < 0;
        }
        Check(acyclic && Math.Abs(outletArea - 1024) < 0.01, "Priority flood stays acyclic and conserves catchment area");
        bool downhill = true;
        bool variableWidth = false;
        foreach (Variant entry in paths)
        {
            var path = entry.AsGodotDictionary();
            Vector3[] points = path["points"].AsVector3Array();
            for (int index = 1; index < points.Length; index++)
                downhill &= points[index - 1].Y >= points[index].Y - 0.00001;
            float[] widths = FloatField(path, "widths");
            variableWidth |= widths.Any(width => Math.Abs(width - widths[0]) > 0.01);
        }
        Check(downhill && variableWidth, "Rivers flow downhill and widen with catchment");
        var riverMesh = first["mesh"].AsGodotDictionary();
        Check(FloatField(first, "delta").Any(value => value < -0.1) && riverMesh["vertices"].AsVector3Array().Length > 0 &&
            riverMesh["indices"].AsInt32Array().Length > 0, "Rivers carve channels and create native water geometry");
        Check(FloatField(first, "depth").Any(value => value > 0.1) && FloatField(first, "moisture").Any(value => value > 0.5) &&
            FloatField(first, "shore_distance").Length == size * size, "Hydrology derives depth, shoreline and moisture fields");

        var basin = new float[size * size];
        var coast = new float[size * size];
        for (int z = 0; z < size; z++)
            for (int x = 0; x < size; x++)
            {
                basin[x + z * size] = new Vector2(x - 16, z - 16).LengthSquared() * 0.02f;
                coast[x + z * size] = (x - 16) * 0.125f;
            }
        water.automatic_rivers = false;
        water.automatic_lakes = true;
        using var lake = water.generate(basin, size, dimensions, 1);
        Check(FloatField(lake, "depth")[16 + 16 * size] > 4 && FloatField(lake, "levels")[16 + 16 * size] > 5 &&
            lake["mesh"].AsGodotDictionary()["vertices"].AsVector3Array().Length > 0, "Basins fill to their actual spill level");
        water.automatic_lakes = false;
        water.ocean_enabled = true;
        water.sea_level = 0;
        using var ocean = water.generate(coast, size, dimensions, 1);
        Vector3[] vertices = ocean["mesh"].AsGodotDictionary()["vertices"].AsVector3Array();
        Check(vertices.Length > 0 && vertices.All(point => point.X <= 0.00001 && Math.Abs(point.Y) < 0.00001) &&
            FloatField(ocean, "depth")[4 + 16 * size] > 1, "Ocean geometry clips to the actual coastline");
        using var cancelled = water.generate(coast, size, dimensions, 1, Callable.From(() => true));
        Check(cancelled["cancelled"].AsBool(), "Cancelling hydrology leaves partial output unpublished");
        var committedVertices=(Vector3[])water._vertices.Clone();
        var committedGround=(float[])water._ground.Clone();
        long oldSignature=water.geometry_signature();
        water.wave_direction=Vector2.Up;
        Check(water.geometry_signature()!=oldSignature,"Changing baked ocean flow direction invalidates the water mesh");
        water.mesh_vertex_budget=3;
        using var overBudget=water.generate(coast,size,dimensions,1);
        Check(overBudget.ContainsKey("error") && water._vertices.SequenceEqual(committedVertices) && water._ground.SequenceEqual(committedGround),
            "A water mesh that exceeds its budget leaves the last complete output intact");
        using var invalidGrid=water.generate(new float[5],size,dimensions,1);
        Check(invalidGrid.ContainsKey("error"),"Invalid water source grids are rejected before allocation or publication");
        water.mesh_vertex_budget=500000;
        water.manual_lakes.Add(new Settings { ["center"]=new Vector2(float.NaN,0),["level"]=0.0 });
        using var invalidLake=water.generate(coast,size,dimensions,1);
        Check(invalidLake.ContainsKey("error"),"Nonfinite lake controls are rejected");
        water.manual_lakes.Clear();
        // Large ocean interiors must not exceed the default vertex budget.
        const int large=513;var oceanFloor=Enumerable.Repeat(-2f,large*large).ToArray();
        water.wave_direction=Vector2.Right;water.mesh_vertex_budget=200000;
        using(var broad=water.generate(oceanFloor,large,new Vector2(512,512),1))
        {
            bool valid=broad.TryGetValue("mesh",out var meshValue);
            Check(valid,"Large ocean stays within a bounded mesh budget");
            if(valid)
            {
                var mesh=meshValue.AsGodotDictionary();var verts=mesh["vertices"].AsVector3Array();var tris=mesh["indices"].AsInt32Array();
                double area=0;for(int i=0;i<tris.Length;i+=3)area+=(verts[tris[i+1]]-verts[tris[i]]).Cross(verts[tris[i+2]]-verts[tris[i]]).Length()*.5;
                Check(verts.Length<large*large*.4&&Math.Abs(area-512.0*512)<.01,"Indexed deep-water tiles cover the complete ocean without holes");
                GD.Print($"TERRAIN_WATER large_grid={large} vertices={verts.Length} triangles={tris.Length/3} ms={broad["milliseconds"].AsDouble():F2}");
            }
        }
        water.automatic_lakes=false;water.ocean_enabled=false;
        water.manual_rivers.Add(new Settings {["id"]="bend",["points"]=new[]{new Vector3(-8,-.5f,-8),new Vector3(0,-.6f,-8),new Vector3(0,-.7f,0)},["follow_terrain"]=false,["width"]=2.0,["depth"]=1.0});
        using(var bent=water.generate(new float[size*size],size,dimensions,1))
        {
            var mesh=bent["mesh"].AsGodotDictionary();var points=mesh["vertices"].AsVector3Array();var flows=mesh["uv2"].AsVector2Array();
            Check(points.Length>=12&&points.Skip(3).Take(3).SequenceEqual(points.Skip(6).Take(3))&&flows.Skip(3).Take(3).SequenceEqual(flows.Skip(6).Take(3)),"River bends share identical cross-sections and animated flow vectors");
        }
        water.manual_rivers.Clear();water.enabled=false;
        using var disabled=water.generate(coast,size,dimensions,1);
        Check(water._vertices.Length==0 && water._indices.Length==0 && FloatField(disabled,"depth").All(depth=>depth==0),
            "Disabling water clears previously published geometry and depth");
    }
}
