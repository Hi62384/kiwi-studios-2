using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class FluidSolverOperations:RefCounted
{
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var result)?result:fallback;
    public void initialize(Settings state,Settings values,Vector3[] points){foreach(string key in new[]{"fluid_wave_hits","fluid_pending_waves","fluid_wave_kick_indices","fluid_wave_kick_times","fluid_wave_kick_values"})state.Remove(key);double densityValue=values["fluid_density"].AsDouble(),spacingValue=values["spacing"].AsDouble(),particleMass=densityValue*spacingValue*spacingValue*spacingValue;if(!double.IsFinite(densityValue)||densityValue<=0||!double.IsFinite(spacingValue)||spacingValue<=0||!double.IsFinite(particleMass)||particleMass<=0||particleMass>float.MaxValue||(float)particleMass<=0){state["fluid_error"]="Fluid density and spacing must produce a positive finite particle mass.";points=Array.Empty<Vector3>();}if(points.Any(point=>!point.IsFinite())||!state["v"].AsVector3().IsFinite()){state["fluid_error"]="Initial fluid positions and velocity must be finite.";points=Array.Empty<Vector3>();}state["points"]=points;state["fluid_texture_origins"]=(Vector3[])points.Clone();var birthTimes=new double[points.Length];Array.Fill(birthTimes,Get(state,"fluid_time",0.0).AsDouble());state["fluid_birth_times"]=birthTimes;var velocities=new Vector3[points.Length];Array.Fill(velocities,state["v"].AsVector3());state["velocities"]=velocities;state["fluid_birth_velocities"]=(Vector3[])velocities.Clone();state["fluid_ids"]=Enumerable.Range(0,points.Length).ToArray();var masses=new float[points.Length];Array.Fill(masses,(float)particleMass);state["fluid_masses"]=masses;state["fluid_foam"]=new float[points.Length];var density=new float[points.Length];Array.Fill(density,1);state["fluid_density"]=density;state["fluid_absorbed_mass"]=0.0;state["fluid_absorb_credit"]=0.0;state.Remove("fluid_removed_time");state.Remove("fluid_removed_ids");state["fluid_next_id"]=points.Length;state["fluid_emitted"]=0;state["fluid_emit_fraction"]=0.0;state["fluid_contacts"]=new GArray();state["fluid_checks"]=0;}
    public double random(long seed)
    {
        // Hash each counter before conversion. A single linear-congruential
        // step makes adjacent particle IDs strongly correlated in 3D.
        ulong value = unchecked((ulong)seed + 0x9E3779B97F4A7C15UL);
        value = unchecked((value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL);
        value = unchecked((value ^ (value >> 27)) * 0x94D049BB133111EBUL);
        value ^= value >> 31;
        return (value >> 11) * (1.0 / 9007199254740992.0);
    }
    public void emit(Settings state, Settings values, Transform3D pose, Vector3 velocity, double local, double dt) =>
        Emit(state, values, pose, velocity, local, dt, null, pose);

    internal void Emit(Settings state, Settings values, Transform3D pose, Vector3 velocity, double local, double dt,
        ParticleMeshEmission.Samples? mesh, Transform3D previous, bool inheritMotion = true, bool sweep = false,
        Func<Vector3,long,bool>? acceptBirth = null)
    {
        int shape = Get(values, "fluid_emit_shape", 0).AsInt32();
        if (values["fluid_source_mode"].AsInt32() == 0 || dt <= 0 ||
            shape is 3 or 4 && mesh is not { Points.Length: > 0 }) return;
        if (!double.IsFinite(dt) || !double.IsFinite(local) || !pose.IsFinite() ||
            Math.Abs(pose.Basis.Determinant()) < 1e-8f || !velocity.IsFinite()) return;
        if (!previous.IsFinite() || Math.Abs(previous.Basis.Determinant()) < 1e-8f) previous = pose;
        var authoredDirection = values["fluid_emit_direction"].AsVector3();
        double radius = values["fluid_emit_radius"].AsDouble();
        float spread = values["fluid_spread"].AsSingle(), speed = values["fluid_emit_speed"].AsSingle();
        float spacing = values["spacing"].AsSingle();
        double densityValue = values["fluid_density"].AsDouble();
        double massValue = densityValue * Math.Pow(spacing, 3);
        if (!authoredDirection.IsFinite() || !double.IsFinite(radius) || radius < 0 || radius > float.MaxValue ||
            !float.IsFinite(spread) || !float.IsFinite(speed) || !float.IsFinite(spacing) || spacing <= 0 ||
            !double.IsFinite(densityValue) || densityValue <= 0 || !double.IsFinite(massValue) || massValue <= 0 || massValue > float.MaxValue || (float)massValue <= 0) return;
        double start = values["fluid_emit_start"].AsDouble(), end = values["fluid_emit_end"].AsDouble();
        if (!double.IsFinite(start) || !double.IsFinite(end)) return;
        double duration = Math.Max(0, Math.Min(local, end >= 0 ? end : local) - Math.Max(start, local - dt));
        if (duration <= 0) return;
        double rate = values["fluid_emit_rate"].AsDouble();
        double initialFraction = state["fluid_emit_fraction"].AsDouble();
        if (!double.IsFinite(rate) || rate <= 0 || !double.IsFinite(initialFraction)) return;
        initialFraction = Math.Clamp(initialFraction, 0, Math.BitDecrement(1.0));
        double fraction = initialFraction + rate * duration;
        if (!double.IsFinite(fraction)) return;
        var original = state["points"].AsVector3Array();
        int requested = (int)Math.Min(int.MaxValue, Math.Floor(fraction));
        int count = Math.Min(requested, Math.Max(0, values["budget"].AsInt32() - original.Length));
        state["fluid_emit_fraction"] = fraction - Math.Floor(fraction);
        int supply = values["fluid_supply"].AsInt32();
        if (supply > 0) count = (int)Math.Min(count, Math.Max(0L, (long)supply - Math.Max(0L, state["fluid_emitted"].AsInt64())));
        if (count <= 0) return;
        long next = state["fluid_next_id"].AsInt64();
        if (next < 0 || next > int.MaxValue || count - 1L > int.MaxValue - next)
        {
            state["fluid_error"] = "The fluid particle identifier limit was reached. Recalculate the simulation from the start.";
            return;
        }

        int total = original.Length + count;
        var points = Resize(original, total);
        var origins = Get(state, "fluid_texture_origins", original).AsVector3Array();
        if (origins.Length != original.Length)
        {
            var completed = (Vector3[])original.Clone();
            Array.Copy(origins, completed, Math.Min(origins.Length, completed.Length));
            origins = completed;
        }
        origins = Resize(origins, total);
        var births = Get(state, "fluid_birth_times", Array.Empty<double>()).AsFloat64Array();
        if (births.Length != original.Length)
        {
            var completed = new double[original.Length];
            Array.Fill(completed, local - dt);
            Array.Copy(births, completed, Math.Min(births.Length, completed.Length));
            births = completed;
        }
        births = Resize(births, total);
        var velocities = Resize(state["velocities"].AsVector3Array(), total);
        var initialVelocities = Get(state, "fluid_birth_velocities", state["velocities"]).AsVector3Array();
        if (initialVelocities.Length != original.Length) initialVelocities = state["velocities"].AsVector3Array();
        initialVelocities = Resize(initialVelocities, total);
        var ids = Resize(state["fluid_ids"].AsInt32Array(), total);
        var masses = Resize(state["fluid_masses"].AsFloat32Array(), total);
        var foam = Resize(state["fluid_foam"].AsFloat32Array(), total);
        var density = Resize(state["fluid_density"].AsFloat32Array(), total);
        var axis = authoredDirection.Normalized();
        if (axis.IsZeroApprox()) axis = Vector3.Down;
        var tangent = axis.Cross(Math.Abs(axis.X) < .9f ? Vector3.Right : Vector3.Up).Normalized();
        var bitangent = axis.Cross(tangent);
        float mass = (float)massValue;
        bool normals = mesh is { } meshData && meshData.Normals.Length == meshData.Points.Length && meshData.Points.Length > 0 &&
            Get(values, "fluid_mesh_normals", true).AsBool();
        double intervalStart = Math.Max(start, local - dt);
        int added = 0;
        for (int i = 0; i < count; i++)
        {
            // Spread new particles across the actual active portion of this
            // step instead of placing an entire moving nozzle's burst at its
            // final transform. The samples remain deterministic by ID.
            double emittedAt = Math.Clamp((i + 1 - initialFraction) / rate, 0, duration);
            float fractionOfStep = sweep
                ? (float)Math.Clamp((intervalStart - (local - dt) + emittedAt) / dt, 0, 1) : 1;
            var samplePose = sweep ? previous.InterpolateWith(pose, fractionOfStep) : pose;
            if (!samplePose.IsFinite() || Math.Abs(samplePose.Basis.Determinant()) < 1e-8f) samplePose = pose;
            // Scale changes the nozzle shape, not the speed measured in m/s.
            var directionBasis = samplePose.Basis.Orthonormalized();
            var normalBasis = normals ? samplePose.Basis.Inverse().Transposed() : Basis.Identity;
            long id = next + i;
            double a = random(id * 3 + 1), b = random(id * 3 + 2), c = random(id * 3 + 3);
            float x = (float)(Math.Cos(a * Math.Tau) * Math.Sqrt(b));
            float y = (float)(Math.Sin(a * Math.Tau) * Math.Sqrt(b));
            var radial = tangent * x + bitangent * y;
            var offset = radial * (float)radius;
            var nozzle = directionBasis * (axis + radial * spread).Normalized();
            Vector3 inherited = velocity;
            Vector3 surfaceClearance = Vector3.Zero;
            if (mesh is { } emission)
            {
                int selected = (int)(random(id * 1741 + 701) * emission.Points.Length);
                offset = emission.Points[selected];
                if (!offset.IsFinite()) continue;
                if (normals)
                {
                    var surface = emission.Normals[selected];
                    var normal = (normalBasis * surface).Normalized();
                    // Spacing is measured in world units. Applying the offset
                    // in mesh space makes the clearance scale with the nozzle
                    // and skews it when the actor has nonuniform scale.
                    if (normal.IsFinite() && !normal.IsZeroApprox())
                    {
                        surfaceClearance = normal * (spacing * .12f);
                        var side = normal.Cross(Math.Abs(normal.X) < .9f ? Vector3.Right : Vector3.Up).Normalized();
                        nozzle = (normal + (side * x + normal.Cross(side) * y) * spread).Normalized();
                    }
                }
            }
            else if (shape == 1)
                offset = new Vector3((float)(a - .5), (float)(b - .5), (float)(c - .5)) * (float)(2 * radius);
            else if (shape == 2)
            {
                // Uniform direction on a sphere and cube-root radial
                // distribution produce uniform density throughout its volume.
                double z = 2 * a - 1;
                double azimuth = b * Math.Tau;
                double ring = Math.Sqrt(Math.Max(0, 1 - z * z));
                var direction = new Vector3((float)(ring * Math.Cos(azimuth)), (float)z,
                    (float)(ring * Math.Sin(azimuth)));
                offset = direction * (float)(Math.Pow(c, 1.0 / 3) * radius);
            }
            if (sweep && inheritMotion && (float)dt > 0) inherited += (pose * offset - previous * offset) / (float)dt;
            var position = samplePose * offset + surfaceClearance;
            var particleVelocity = inherited + nozzle * speed;
            if (!position.IsFinite() || !particleVelocity.IsFinite() ||
                acceptBirth != null && !acceptBirth(position,id)) continue;
            int index = original.Length + added++;
            points[index] = position;
            origins[index] = position;
            births[index] = intervalStart + emittedAt;
            velocities[index] = particleVelocity;
            initialVelocities[index] = particleVelocity;
            ids[index] = (int)id;
            masses[index] = mass;
            density[index] = 1;
        }
        if (added != count)
        {
            int actual = original.Length + added;
            Array.Resize(ref points, actual); Array.Resize(ref origins, actual); Array.Resize(ref births, actual); Array.Resize(ref velocities, actual); Array.Resize(ref ids, actual);
            Array.Resize(ref initialVelocities, actual); Array.Resize(ref masses, actual); Array.Resize(ref foam, actual); Array.Resize(ref density, actual);
        }
        state["points"] = points;
        state["fluid_texture_origins"] = origins;
        state["fluid_birth_times"] = births;
        state["fluid_birth_velocities"] = initialVelocities;
        state["velocities"] = velocities;
        state["fluid_ids"] = ids;
        state["fluid_masses"] = masses;
        state["fluid_foam"] = foam;
        state["fluid_density"] = density;
        state["fluid_next_id"] = next + count;
        state["fluid_emitted"] = state["fluid_emitted"].AsInt64() + added;
    }
    private static T[] Resize<T>(T[] values,int count){Array.Resize(ref values,count);return values;}
    private static (int[][] Neighbors,long Checks) FindNeighbors(Vector3[] points,double h,float[]? active=null){var grid=new Dictionary<Vector3I,List<int>>();var cells=new Vector3I[points.Length];for(int i=0;i<points.Length;i++){if(active!=null&&active[i]<=0)continue;var point=points[i];var cell=new Vector3I((int)Math.Floor(point.X/h),(int)Math.Floor(point.Y/h),(int)Math.Floor(point.Z/h));cells[i]=cell;if(!grid.TryGetValue(cell,out var list))grid[cell]=list=new List<int>();list.Add(i);}var output=new int[points.Length][];long checks=0;for(int i=0;i<points.Length;i++){if(active!=null&&active[i]<=0){output[i]=Array.Empty<int>();continue;}var near=new List<int>();var cell=cells[i];for(int x=-1;x<=1;x++)for(int y=-1;y<=1;y++)for(int z=-1;z<=1;z++)if(grid.TryGetValue(cell+new Vector3I(x,y,z),out var list))foreach(int j in list){checks++;if(j!=i&&points[i].DistanceSquaredTo(points[j])<h*h&&near.Count<128)near.Add(j);}output[i]=near.ToArray();}return(output,checks);}
    public Settings neighbors(Vector3[] points,double h){var result=FindNeighbors(points,h);var output=new GArray();foreach(var list in result.Neighbors)output.Add(list);return new Settings{["neighbors"]=output,["checks"]=result.Checks};}
    public double kernel(double distanceSquared,double h){double q=Math.Max(0,1-distanceSquared/(h*h));return 315/(64*Math.PI*h*h*h)*q*q*q;}
    public Vector3 gradient(Vector3 delta, double h) => KernelGradient(delta, h);

    private static Vector3 KernelGradient(Vector3 delta, double radius)
    {
        double distance = delta.Length();
        if (distance < .000001 || distance >= radius) return Vector3.Zero;
        double weight = 1 - distance / radius;
        double squaredRadius = radius * radius;
        return delta * (float)(-45 * weight * weight / (Math.PI * squaredRadius * squaredRadius * distance));
    }
}
