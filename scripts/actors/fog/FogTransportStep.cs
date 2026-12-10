using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
public partial class FogTransportOperations
{
    public void step(Settings state,Settings config,double dt)
    {
        state["fog_transport_error"]="";
        state["fog_clamped"]=false;
        if(dt<=0||!double.IsFinite(dt))return;int n=state["fog_n"].AsInt32();var size=state["fog_size"].AsVector3();
        if(n is < 1 or > 32||!size.IsFinite()||size.X<=0||size.Y<=0||size.Z<=0){state["fog_transport_error"]="Invalid fog grid dimensions.";return;}
        if ((size/n).X<=0 || (size/n).Y<=0 || (size/n).Z<=0){state["fog_transport_error"]="Fog grid cells are too small to represent.";return;}
        var h=size/n;double maximum=0;foreach(var v in state["fog_velocity"].AsVector3Array())if(v.IsFinite())maximum=Math.Max(maximum,Math.Max(Math.Abs(v.X),Math.Max(Math.Abs(v.Y),Math.Abs(v.Z))));var wind=Vector(config,"wind",Vector3.Zero);if(wind.IsFinite())maximum=Math.Max(maximum,Math.Max(Math.Abs(wind.X),Math.Max(Math.Abs(wind.Y),Math.Abs(wind.Z))));
        // Moving boundaries can drive faster flow than either the previous
        // grid or the ambient wind. Include them in the stability estimate.
        var solid=state["fog_solid"].AsByteArray();var boundary=state["fog_boundary_velocity"].AsVector3Array();
        for(int i=0;i<Math.Min(solid.Length,boundary.Length);i++)if(solid[i]!=0&&boundary[i].IsFinite())
            maximum=Math.Max(maximum,Math.Max(Math.Abs(boundary[i].X),Math.Max(Math.Abs(boundary[i].Y),Math.Abs(boundary[i].Z))));
        int substeps=(int)Math.Clamp(Math.Ceiling(maximum*dt/Math.Max(.0001,Math.Min(h.X,Math.Min(h.Y,h.Z)))*6/.8),1,8);for(int i=0;i<substeps;i++){substep_state(state,config,dt/substeps);if(state.GetValueOrDefault("fog_transport_error","").AsString().Length>0)return;}state["fog_step"]=state["fog_step"].AsInt64()+1;
    }
    public void substep_state(Settings state,Settings config,double duration)
    {
        if(!double.IsFinite(duration)||duration<=0)return;
        int resolution=state["fog_n"].AsInt32();var dimensions=state["fog_size"].AsVector3();
        if(resolution is < 1 or > 32||!dimensions.IsFinite()||dimensions.X<=0||dimensions.Y<=0||dimensions.Z<=0){state["fog_transport_error"]="Invalid fog grid dimensions.";return;}
        var cellSize=dimensions/resolution;
        if(cellSize.X<=0||cellSize.Y<=0||cellSize.Z<=0){state["fog_transport_error"]="Fog grid cells are too small to represent.";return;}
        int expected=resolution*resolution*resolution;
        float dt=(float)duration;int n=state["fog_n"].AsInt32();var size=state["fog_size"].AsVector3();var h=size/n;var data=Topology(n);var positions=data.Positions;var neighbors=data.Neighbors;int count=positions.Length;var rho=state["fog_density"].AsFloat32Array();var old=state["fog_velocity"].AsVector3Array();var solid=state["fog_solid"].AsByteArray();var boundary=state["fog_boundary_velocity"].AsVector3Array();var v=(Vector3[])old.Clone();double time=Number(state,"fog_time")+duration;var wind=Vector(config,"wind",Vector3.Zero);float response=(float)(1-Math.Exp(-Math.Max(0,Number(config,"wind_response",2))*duration)),damping=(float)Math.Exp(-Math.Max(0,Number(config,"damping",.1))*duration),turbulence=(float)Number(config,"turbulence"),scale=(float)Math.Max(.001,Number(config,"turbulence_scale",1));double phase=time*Number(config,"turbulence_frequency",1)+Number(config,"seed",1)*1.732;using var authoredFields = config.GetValueOrDefault("fields", new GArray()).AsGodotArray();
        if (!float.IsFinite(dt) || dt <= 0) { state["fog_transport_error"]="Fog timestep is outside the supported range."; return; }
        if(count!=expected||rho.Length!=expected||old.Length!=expected||solid.Length!=expected||boundary.Length!=expected||
            state["fog_pressure"].AsFloat32Array().Length!=expected)
        {state["fog_transport_error"]="Fog grid arrays do not match the resolution.";return;}
        if (!wind.IsFinite()) wind = Vector3.Zero;
        for(int i=0;i<count;i++)
        {
            if(!float.IsFinite(rho[i])||rho[i]<0)rho[i]=0;
            if(!old[i].IsFinite())old[i]=v[i]=Vector3.Zero;
            if(!boundary[i].IsFinite())boundary[i]=Vector3.Zero;
        }
        var fields = ReadFields(authoredFields);
        var buoyancy = Vector(config, "buoyancy_direction", Vector3.Up) * (float)Number(config, "buoyancy");
        var heat = state.GetValueOrDefault("fog_heat", Array.Empty<float>()).AsFloat32Array();
        bool thermal = heat.Length == count;
        var heatBuoyancy = Vector(config, "buoyancy_direction", Vector3.Up) * (float)Math.Clamp(Number(config, "thermal_buoyancy"), 0, 32);
        if (thermal) for (int i = 0; i < count; i++) heat[i] = float.IsFinite(heat[i]) ? Math.Clamp(heat[i], 0, Math.Max(0, rho[i])) : 0;
        int detail = Math.Clamp((int)Number(config, "turbulence_detail", 1), 1, 4);
        var bias = Vector(config, "turbulence_bias", Vector3.Zero);
        for (int i = 0; i < count; i++)
        {
            if (solid[i] != 0)
            {
                v[i] = boundary[i];
                continue;
            }
            var position = positions[i] * size;
            var flow = velocity_sample(old, solid, position - old[i] * dt, size, n) * damping;
            flow = flow.Lerp(wind, response);
            var acceleration = Vector3.Zero;
            if (turbulence != 0)
            {
                var q = position / scale;
                var curl = Vector3.Zero;
                float amplitude = 1, amplitudeSum = 0;
                for (int octave = 0; octave < detail; octave++)
                {
                    double t = phase * (1 + octave * .37) + octave * 2.17;
                    curl += new Vector3((float)(Math.Sin(q.Z + t) + Math.Cos(q.Y - t)),
                        (float)(Math.Sin(q.X + t) + Math.Cos(q.Z - t)),
                        (float)(Math.Sin(q.Y + t) + Math.Cos(q.X - t))) * amplitude;
                    amplitudeSum += amplitude;
                    q *= 2; amplitude *= .5f;
                }
                acceleration = (curl / amplitudeSum + bias) * turbulence;
            }
            flow += (acceleration + FieldAcceleration(fields, position, time) + buoyancy * rho[i]) * dt;
            if (thermal && rho[i] > 1e-6f) flow += heatBuoyancy * (heat[i] / rho[i]) * dt;
            v[i] = flow.IsFinite() ? flow : Vector3.Zero;
        }
        ApplyVorticity(v, solid, neighbors, h, dt, Number(config, "vorticity"));
        bool closed=config.GetValueOrDefault("closed",false).AsBool();
        float expansion=(float)Number(config,"expansion");
        var expansionDirection = Vector(config, "expansion_direction", Vector3.Zero);
        if (!expansionDirection.IsFinite()) expansionDirection = Vector3.Zero;
        // Expansion is an acceleration, so its contribution must scale with
        // elapsed time rather than the number of stability substeps.
        for(int i=0;i<count;i++) if(solid[i]==0) v[i]+=(positions[i]+expansionDirection)*expansion*dt;
        ApplyBoundaryDrag(v, solid, boundary, neighbors, duration, Number(config, "boundary_drag"));
        // Project after adding expansion: otherwise expansion can reintroduce
        // flow directly into a wall immediately after enforcing the boundary.
        v=project(v,solid,boundary,neighbors,h,duration,Math.Clamp((int)Number(config,"pressure_iterations",6),0,32),closed,state);
        float limit=Math.Min(h.X,Math.Min(h.Y,h.Z))*.8f/(6*dt);for(int i=0;i<count;i++){if(solid[i]!=0)continue;if(!v[i].IsFinite()){v[i]=Vector3.Zero;state["fog_clamped"]=true;}var bounded=v[i].Clamp(-Vector3.One*limit,Vector3.One*limit);if(bounded!=v[i])state["fog_clamped"]=true;v[i]=bounded;}
        // Advect density and its temperature-weighted mass with the identical bounded face flux.
        double Advect(float[] field, float[] delta)
        {
            Array.Clear(delta);
            double escaped = 0;
            for (int i = 0; i < count; i++)
            {
                if (solid[i] != 0) continue;
                for (int axis = 0; axis < 3; axis++)
                {
                    int j = neighbors[i * 6 + axis * 2 + 1];
                    if (j >= 0 && solid[j] == 0)
                    {
                        float speed = (v[i][axis] + v[j][axis]) * .5f;
                        float amount = speed * dt / h[axis] * (speed >= 0 ? field[i] : field[j]);
                        delta[i] -= amount; delta[j] += amount;
                    }
                    else if (j < 0 && !closed)
                    {
                        float amount = Math.Max(0, v[i][axis]) * dt / h[axis] * field[i];
                        delta[i] -= amount; escaped += amount;
                    }
                    if (neighbors[i * 6 + axis * 2] < 0 && !closed)
                    {
                        float amount = Math.Max(0, -v[i][axis]) * dt / h[axis] * field[i];
                        delta[i] -= amount; escaped += amount;
                    }
                }
            }
            for (int i = 0; i < count; i++) field[i] = Math.Max(0, field[i] + delta[i]);
            return escaped;
        }
        var delta = new float[count];
        double lost = Advect(rho, delta);
        if (thermal) Advect(heat, delta);
        float diffusion = (float)Math.Max(0, Number(config, "diffusion"));
        void Diffuse(float[] field)
        {
            if (diffusion <= 0) return;
            Array.Clear(delta);
            for (int i = 0; i < count; i++)
            {
                if (solid[i] != 0) continue;
                for (int axis = 0; axis < 3; axis++)
                {
                    int j = neighbors[i * 6 + axis * 2 + 1];
                    if (j < 0 || solid[j] != 0) continue;
                    float amount = (field[i] - field[j]) * Math.Min(1f / 6, diffusion * dt / (h[axis] * h[axis]));
                    delta[i] -= amount; delta[j] += amount;
                }
            }
            for (int i = 0; i < count; i++) field[i] = Math.Max(0, field[i] + delta[i]);
        }
        Diffuse(rho);
        if (thermal) Diffuse(heat);
        double dissipation=Math.Max(0,Number(config,"dissipation")),maximum=Math.Max(.01,Number(config,"max_density",32));var sink=config.GetValueOrDefault("sink_mask",System.Array.Empty<float>()).AsFloat32Array();
        double decay = -dissipation * duration;
        double uniformDecay = Math.Exp(decay);
        bool hasSinkMask = sink.Length == count;
        float cooling = (float)Math.Exp(-Math.Clamp(Number(config, "thermal_cooling", 1), 0, 32) * duration);
        for (int i = 0; i < count; i++)
        {
            double sinkWeight = hasSinkMask && float.IsFinite(sink[i]) ? Math.Clamp(sink[i], 0, 2) : 0;
            double value = rho[i] * (hasSinkMask ? Math.Exp(decay * sinkWeight) : uniformDecay);
            lost += rho[i] - value;
            double bounded = Math.Min(value, maximum);
            lost += value - bounded;
            if (thermal) heat[i] = rho[i] > 0 ? Math.Clamp(heat[i] * (float)(bounded / rho[i]) * cooling, 0, (float)bounded) : 0;
            rho[i] = (float)bounded;
        }
        if (thermal)
        {
            state["fog_heat"] = heat;
            using var trappedHeat = state.GetValueOrDefault("fog_trapped_heat", new Settings()).AsGodotDictionary();
            foreach (var key in trappedHeat.Keys) trappedHeat[key] = trappedHeat[key].AsSingle() * cooling;
            state["fog_trapped_heat"] = trappedHeat;
        }
        state["fog_density"] = rho;
        state["fog_velocity"] = v;
        state["fog_time"] = time;
        state["fog_lost"] = Number(state, "fog_lost") + lost * size.X * size.Y * size.Z / count;
    }
    private static void ApplyVorticity(Vector3[] velocity, byte[] solid, int[] neighbors,
        Vector3 h, float dt, double influence)
    {
        if (!double.IsFinite(influence) || influence <= 0) return;
        int count = velocity.Length;
        var curl = new Vector3[count];
        var magnitude = new float[count];
        Vector3 At(int index, int slot)
        {
            int neighbor = neighbors[index * 6 + slot];
            return neighbor >= 0 && solid[neighbor] == 0 ? velocity[neighbor] : velocity[index];
        }
        for (int i = 0; i < count; i++)
        {
            if (solid[i] != 0) continue;
            var dx = (At(i, 1) - At(i, 0)) / (2 * h.X);
            var dy = (At(i, 3) - At(i, 2)) / (2 * h.Y);
            var dz = (At(i, 5) - At(i, 4)) / (2 * h.Z);
            curl[i] = new Vector3(dy.Z - dz.Y, dz.X - dx.Z, dx.Y - dy.X);
            magnitude[i] = curl[i].Length();
        }
        float Mag(int index, int slot)
        {
            int neighbor = neighbors[index * 6 + slot];
            return neighbor >= 0 && solid[neighbor] == 0 ? magnitude[neighbor] : magnitude[index];
        }
        float strength = (float)Math.Clamp(influence, 0, 16) * Math.Min(h.X, Math.Min(h.Y, h.Z));
        for (int i = 0; i < count; i++)
        {
            if (solid[i] != 0) continue;
            var gradient = new Vector3((Mag(i, 1) - Mag(i, 0)) / (2 * h.X),
                (Mag(i, 3) - Mag(i, 2)) / (2 * h.Y), (Mag(i, 5) - Mag(i, 4)) / (2 * h.Z));
            if (gradient.LengthSquared() > 1e-12f && gradient.IsFinite() && curl[i].IsFinite())
                velocity[i] += gradient.Normalized().Cross(curl[i]) * (strength * dt);
        }
    }
    private static void ApplyBoundaryDrag(Vector3[] velocity, byte[] solid, Vector3[] boundary,
        int[] neighbors, double duration, double drag)
    {
        if (!double.IsFinite(drag) || drag <= 0) return;
        float blend = (float)(1 - Math.Exp(-Math.Clamp(drag, 0, 1) * 30 * duration));
        for (int i = 0; i < velocity.Length; i++)
        {
            if (solid[i] != 0) continue;
            var sum = Vector3.Zero;
            var counts = Vector3.Zero;
            for (int axis = 0; axis < 3; axis++)
            for (int side = 0; side < 2; side++)
            {
                int neighbor = neighbors[i * 6 + axis * 2 + side];
                if (neighbor < 0 || solid[neighbor] == 0) continue;
                for (int tangent = 0; tangent < 3; tangent++)
                    if (tangent != axis) { sum[tangent] += boundary[neighbor][tangent]; counts[tangent]++; }
            }
            var flow = velocity[i];
            for (int axis = 0; axis < 3; axis++)
                if (counts[axis] > 0) flow[axis] = Mathf.Lerp(flow[axis], sum[axis] / counts[axis], blend);
            velocity[i] = flow;
        }
    }
    public Vector3[] project(Vector3[] v,byte[] solid,Vector3[] boundary,int[] neighbors,Vector3 h,double duration,int iterations,bool closed,Settings state)
    {
        float dt = (float)duration;
        int count = v.Length;
        var pressure = state["fog_pressure"].AsFloat32Array();
        if (pressure.Length != count) pressure = new float[count];
        else for (int i = 0; i < pressure.Length; i++) if (!float.IsFinite(pressure[i])) pressure[i] = 0;
        var divergence = new float[count];
        var diagonal = new float[count];
        var weights = Vector3.One / (h * h);
        float largest = 0;
        for (int i = 0; i < count; i++)
        {
            if (solid[i] != 0) continue;
            float sum = 0, denominator = 0;
            for (int axis = 0; axis < 3; axis++)
            for (int side = 0; side < 2; side++)
            {
                int neighbor = neighbors[i * 6 + axis * 2 + side];
                float face = v[i][axis];
                if (neighbor >= 0)
                {
                    if (solid[neighbor] == 0)
                    {
                        face = (face + v[neighbor][axis]) * .5f;
                        denominator += weights[axis];
                    }
                    else face = boundary[neighbor][axis];
                }
                else if (closed) face = 0;
                else denominator += weights[axis];
                sum += face * (side == 1 ? 1 : -1) / h[axis];
            }
            divergence[i] = sum / dt;
            diagonal[i] = denominator;
            largest = Math.Max(largest, Math.Abs(divergence[i]));
        }
        // Weak but nonzero divergence still needs projection; a fixed
        // world-unit cutoff changes behavior with scene scale.
        if (largest == 0)
        {
            Array.Clear(pressure);
            iterations = 0;
        }
        var next = iterations > 0 ? new float[count] : Array.Empty<float>();
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            for (int i = 0; i < count; i++)
            {
                if (solid[i] != 0)
                {
                    next[i] = 0;
                    continue;
                }

                float sum = 0;
                for (int axis = 0; axis < 3; axis++)
                {
                    for (int side = 0; side < 2; side++)
                    {
                        int neighbor = neighbors[i * 6 + axis * 2 + side];
                        if (neighbor >= 0 && solid[neighbor] == 0)
                            sum += pressure[neighbor] * weights[axis];
                    }
                }
                float value = diagonal[i] > 0 ? (sum - divergence[i]) / diagonal[i] : 0;
                next[i] = float.IsFinite(value) ? value : 0;
            }
            (pressure, next) = (next, pressure);
        }
        for(int i=0;i<count;i++){if(solid[i]!=0)continue;var value=v[i];for(int axis=0;axis<3;axis++){int minus=neighbors[i*6+axis*2],plus=neighbors[i*6+axis*2+1];float a=minus>=0&&solid[minus]==0?pressure[minus]:minus>=0||closed?pressure[i]:0,b=plus>=0&&solid[plus]==0?pressure[plus]:plus>=0||closed?pressure[i]:0;value[axis]-=dt*(b-a)/(2*h[axis]);if(plus>=0&&solid[plus]!=0)value[axis]=Math.Min(value[axis],boundary[plus][axis]);else if(plus<0&&closed)value[axis]=Math.Min(value[axis],0);if(minus>=0&&solid[minus]!=0)value[axis]=Math.Max(value[axis],boundary[minus][axis]);else if(minus<0&&closed)value[axis]=Math.Max(value[axis],0);}v[i]=value;}state["fog_pressure"]=pressure;return v;
    }
}
