using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Collections.Concurrent;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
public partial class FogTransportOperations:RefCounted
{
    private static double Number(Settings d,string key,double fallback=0)
    { var value=d.GetValueOrDefault(key,fallback).AsDouble();return double.IsFinite(value)?value:fallback; }
    private static Vector3 Vector(Settings d,string key,Vector3 fallback)
    { var value=d.GetValueOrDefault(key,fallback).AsVector3();return value.IsFinite()?value:fallback; }
    internal sealed record GridTopology(Vector3[] Positions, int[] Neighbors);
    private static readonly ConcurrentDictionary<int, GridTopology> Topologies = new();

    internal static GridTopology Topology(int resolution) => Topologies.GetOrAdd(resolution, static n =>
    {
        var neighbors = new int[n * n * n * 6];
        var positions = new Vector3[n * n * n];
        for (int z = 0; z < n; z++)
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            int index = x + n * (y + n * z), slot = index * 6;
            positions[index] = (new Vector3(x, y, z) + Vector3.One * .5f) / n - Vector3.One * .5f;
            neighbors[slot] = x > 0 ? index - 1 : -1;
            neighbors[slot + 1] = x + 1 < n ? index + 1 : -1;
            neighbors[slot + 2] = y > 0 ? index - n : -1;
            neighbors[slot + 3] = y + 1 < n ? index + n : -1;
            neighbors[slot + 4] = z > 0 ? index - n * n : -1;
            neighbors[slot + 5] = z + 1 < n ? index + n * n : -1;
        }
        return new GridTopology(positions, neighbors);
    });

    public Settings grid(int n)
    {
        var cache = FogTransportSolver.grids;
        if (cache.TryGetValue(n, out var cached)) return cached.AsGodotDictionary();
        var topology = Topology(n);
        var result = new Settings { ["neighbors"] = topology.Neighbors, ["positions"] = topology.Positions };
        cache[n] = result;
        return result;
    }
    public Settings initialize(int n,Vector3 size,float[] density)
    {
        n=Math.Clamp(n,4,32);size=size.Abs().Max(Vector3.One*.01f);int count=n*n*n;var rho=density.Length==count?(float[])density.Clone():new float[count];for(int i=0;i<count;i++)rho[i]=float.IsFinite(rho[i])?Math.Max(0,rho[i]):0;return new Settings{["fog_n"]=n,["fog_size"]=size,["fog_density"]=rho,["fog_velocity"]=new Vector3[count],["fog_solid"]=new byte[count],["fog_boundary_velocity"]=new Vector3[count],["fog_pressure"]=new float[count],["fog_time"]=0.0,["fog_step"]=0,["fog_emitted"]=0.0,["fog_lost"]=0.0,["fog_trapped"]=new Settings(),["fog_bursts"]=new Settings(),["fog_clamped"]=false};
    }
    public double total_mass(Settings state)
    {
        int n=state.GetValueOrDefault("fog_n",0).AsInt32();
        var size=state.GetValueOrDefault("fog_size",Vector3.Zero).AsVector3();
        if(n is < 1 or > 32 || !size.IsFinite() || size.X<=0 || size.Y<=0 || size.Z<=0) return 0;
        var density=state.GetValueOrDefault("fog_density",Array.Empty<float>()).AsFloat32Array();
        if(density.Length!=n*n*n)return 0;
        double amount=0;foreach(float value in density)if(float.IsFinite(value)&&value>0)amount+=value;
        using var trapped=state.GetValueOrDefault("fog_trapped",new Settings()).AsGodotDictionary();
        foreach(var value in trapped.Values){double stored=value.AsDouble();if(double.IsFinite(stored)&&stored>0)amount+=stored;}
        return amount*size.X*size.Y*size.Z/((double)n*n*n);
    }
    public void set_obstacles(Settings state,byte[] solid,Vector3[] boundary)
    {
        var rho = state["fog_density"].AsFloat32Array();
        int n=state["fog_n"].AsInt32();
        if (n is < 1 or > 32 || rho.Length!=n*n*n || solid.Length != rho.Length || boundary.Length != rho.Length)
        {
            state["fog_transport_error"]="Fog obstacle arrays do not match the grid resolution.";
            return;
        }
        var neighbors = Topology(n).Neighbors;
        using var trapped = state["fog_trapped"].AsGodotDictionary();
        var heat = state.GetValueOrDefault("fog_heat", Array.Empty<float>()).AsFloat32Array();
        bool thermal = heat.Length == rho.Length;
        using var trappedHeat = state.GetValueOrDefault("fog_trapped_heat", new Settings()).AsGodotDictionary();
        foreach (var key in trapped.Keys.ToArray())
        {
            int i = key.AsInt32();
            if ((uint)i >= rho.Length) { trapped.Remove(key); trappedHeat.Remove(key); continue; }
            rho[i] += trapped[key].AsSingle();
            if (thermal && trappedHeat.TryGetValue(key, out var storedHeat)) heat[i] += storedHeat.AsSingle();
            trapped.Remove(key); trappedHeat.Remove(key);
        }

        // A thick moving obstacle can cover cells that have no immediately
        // adjacent air. Route their displaced density to the nearest free
        // cell instead of hiding it until that exact grid cell is uncovered.
        bool needsRoute = false;
        for (int i = 0; i < rho.Length && !needsRoute; i++)
            needsRoute = solid[i] != 0 && rho[i] > 0;
        int[]? nearest = null;
        if (needsRoute)
        {
            nearest = new int[rho.Length];
            Array.Fill(nearest, -1);
            var queue = new int[rho.Length];
            int head = 0, tail = 0;
            for (int i = 0; i < rho.Length; i++)
                if (solid[i] == 0) { nearest[i] = i; queue[tail++] = i; }
            while (head < tail)
            {
                int i = queue[head++];
                for (int slot = 0; slot < 6; slot++)
                {
                    int j = neighbors[i * 6 + slot];
                    if (j < 0 || nearest[j] >= 0) continue;
                    nearest[j] = nearest[i];
                    queue[tail++] = j;
                }
            }
        }
        for (int i = 0; i < rho.Length; i++)
        {
            if (solid[i] == 0 || rho[i] <= 0) continue;
            int free = 0;
            for (int slot = 0; slot < 6; slot++)
            {
                int j = neighbors[i * 6 + slot];
                if (j >= 0 && solid[j] == 0) free++;
            }
            if (free > 0)
            {
                float share = rho[i] / free;
                float heatShare = thermal ? heat[i] / free : 0;
                for (int slot = 0; slot < 6; slot++)
                {
                    int j = neighbors[i * 6 + slot];
                    if (j >= 0 && solid[j] == 0) { rho[j] += share; if (thermal) heat[j] += heatShare; }
                }
            }
            else if (nearest != null && nearest[i] >= 0) { rho[nearest[i]] += rho[i]; if (thermal) heat[nearest[i]] += heat[i]; }
            else { trapped[i] = rho[i]; if (thermal) trappedHeat[i] = heat[i]; }
            rho[i] = 0;
            if (thermal) heat[i] = 0;
        }
        state["fog_density"] = rho;
        state["fog_solid"] = (byte[])solid.Clone();
        state["fog_boundary_velocity"] = (Vector3[])boundary.Clone();
        state["fog_trapped"] = trapped;
        if (thermal) { state["fog_heat"] = heat; state["fog_trapped_heat"] = trappedHeat; }
    }
    public void inject(Settings state,int[] cells,float[] weights,double mass,Vector3 velocity)
    {
        if (cells.Length == 0 || cells.Length != weights.Length || mass <= 0 || !double.IsFinite(mass)) return;
        var buffer = new InjectionBuffer(state);
        buffer.Add(cells, weights, mass, velocity);
        buffer.Commit();
    }
    public Vector3 velocity_sample(Vector3[] velocities,byte[] solid,Vector3 point,Vector3 size,int n)
    {
        if (n is < 1 or > 32 || !point.IsFinite() || !size.IsFinite() ||
            size.X <= 0 || size.Y <= 0 || size.Z <= 0 ||
            velocities.Length != n * n * n || solid.Length != velocities.Length) return Vector3.Zero;
        var p = ((point / size + Vector3.One * .5f) * n - Vector3.One * .5f).Clamp(Vector3.Zero, Vector3.One * (n - 1));
        if (!p.IsFinite()) return Vector3.Zero;
        var floor = p.Floor();
        var f = p - floor;
        var value = Vector3.Zero;
        float sum = 0;
        for (int z = 0; z < 2; z++) for (int y = 0; y < 2; y++) for (int x = 0; x < 2; x++)
        {
            int cx = Math.Min((int)floor.X + x, n - 1), cy = Math.Min((int)floor.Y + y, n - 1), cz = Math.Min((int)floor.Z + z, n - 1);
            int i = cx + n * (cy + n * cz);
            if (solid[i] != 0 || !velocities[i].IsFinite()) continue;
            float weight = (x == 1 ? f.X : 1 - f.X) * (y == 1 ? f.Y : 1 - f.Y) * (z == 1 ? f.Z : 1 - f.Z);
            value += velocities[i] * weight;
            sum += weight;
        }
        return sum > 0 ? value / sum : Vector3.Zero;
    }
    private readonly record struct FlowField(int Kind, Vector3 Center, Vector3 Direction, double Radius, double Strength, double Falloff, double Height, double AxialRatio, double RadialRatio);

    private static FlowField[] ReadFields(GArray fields)
    {
        if (fields.Count == 0) return Array.Empty<FlowField>();
        var result = new List<FlowField>(fields.Count);
        foreach (var item in fields)
        {
            using var field = item.AsGodotDictionary();
            if (!field.GetValueOrDefault("enabled", true).AsBool()) continue;
            int kind = (int)Number(field, "type");
            double strength = Number(field, "strength", 1);
            if (strength == 0 || !float.IsFinite((float)strength)) continue;
            var direction = Vector(field, "direction", Vector3.Up);
            result.Add(new FlowField(kind, Vector(field, "center", Vector3.Zero),
                kind == 3 ? direction.Normalized() : direction,
                Math.Max(.001, Number(field, "radius", 1)), strength,
                Math.Max(0, Number(field, "falloff", 1)), Math.Max(0, Number(field, "vortex_height")),
                Math.Clamp(Number(field, "vortex_axial_ratio"), -4, 4),
                Math.Clamp(Number(field, "vortex_radial_ratio"), -4, 4)));
        }
        return result.ToArray();
    }

    public Vector3 field_acceleration(GArray fields, Vector3 point, double time) =>
        FieldAcceleration(ReadFields(fields), point, time);

    private static Vector3 FieldAcceleration(FlowField[] fields, Vector3 point, double time)
    {
        var value = Vector3.Zero;
        foreach (var field in fields)
        {
            var offset = point - field.Center;
            double distance = offset.Length() / field.Radius;
            if (field.Kind == 3 && field.Height > .001 && !field.Direction.IsZeroApprox())
            {
                double axial = offset.Dot(field.Direction);
                var radial = offset - field.Direction * (float)axial;
                double radialDistance = radial.Length() / field.Radius;
                double axialDistance = axial / (field.Height * .5);
                distance = Math.Sqrt(radialDistance * radialDistance + axialDistance * axialDistance);
            }
            if (distance > 1) continue;
            float strength = (float)(field.Strength * Math.Pow(1 - distance, field.Falloff));
            var direction = field.Kind switch
            {
                1 => offset.Normalized(),
                2 => -offset.Normalized(),
                3 => field.Direction.Cross(offset) / (float)field.Radius + field.Direction * (float)field.AxialRatio +
                    (offset - field.Direction * offset.Dot(field.Direction)) * (float)(field.RadialRatio / field.Radius),
                4 => new Vector3((float)Math.Sin(point.Z + time), (float)Math.Cos(point.X - time),
                    (float)Math.Sin(point.Y + time)),
                _ => field.Direction
            };
            value += direction * strength;
        }
        return value;
    }
}
