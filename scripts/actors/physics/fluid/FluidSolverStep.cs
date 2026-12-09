using Godot;
using System;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class FluidSolverOperations
{
    internal delegate Settings CollisionQuery(Vector3 from, Vector3 to, float radius, Vector3 velocity);
    internal delegate Vector3 BodyReaction(string actor, Vector3 point, Vector3 impulse);
    private static Settings Collide(Variant callback,Vector3 from,Vector3 to,double radius,Vector3 velocity)=>EngineVariantDispatch.InvokeCallable(callback,new GArray {from,to,radius,velocity}).AsGodotDictionary();
    private static void Commit(Settings state,Vector3[] points,Vector3[] velocities,float[] foam,float[] density){state["points"]=points;state["velocities"]=velocities;state["fluid_foam"]=foam;state["fluid_density"]=density;}
    private sealed class WaveKicks
    {
        private readonly int[] _indices;
        private readonly double[] _times;
        private readonly Vector3[] _values;
        private int _next;
        internal double Peak { get; private set; }
        internal WaveKicks(Settings state)
        {
            _indices = Get(state, "fluid_wave_kick_indices", Array.Empty<int>()).AsInt32Array();
            _times = Get(state, "fluid_wave_kick_times", Array.Empty<double>()).AsFloat64Array();
            _values = Get(state, "fluid_wave_kick_values", Array.Empty<Vector3>()).AsVector3Array();
            foreach (var value in _values)
            {
                float magnitude = value.Length();
                if (value.IsFinite() && float.IsFinite(magnitude)) Peak = Math.Max(Peak, magnitude);
            }
            state.Remove("fluid_wave_kick_indices"); state.Remove("fluid_wave_kick_times"); state.Remove("fluid_wave_kick_values");
        }
        internal bool Apply(double end, Vector3[] velocities)
        {
            int count = Math.Min(_indices.Length, Math.Min(_times.Length, _values.Length));
            bool changed = false;
            while (_next < count && _times[_next] <= end)
            {
                int index = _indices[_next]; var delta = _values[_next++];
                if ((uint)index >= (uint)velocities.Length || !delta.IsFinite()) continue;
                var value = velocities[index] + delta;
                if (value.IsFinite()) { velocities[index] = value; changed = true; }
            }
            return changed;
        }
    }
    private static float[] ActivePortions(Settings state, int count, double dt, int substep, int substeps)
    {
        var result = new float[count];
        var births = Get(state, "fluid_birth_times", Array.Empty<double>()).AsFloat64Array();
        double end = Get(state, "fluid_time", double.NaN).AsDouble(), tick = dt / substeps;
        if (!double.IsFinite(end) || !double.IsFinite(tick) || tick <= 0)
        { Array.Fill(result, 1); return result; }
        double stepEnd = end - dt + tick * (substep + 1);
        for (int i = 0; i < count; i++)
        {
            result[i] = i < births.Length && double.IsFinite(births[i]) ? (float)Math.Clamp((stepEnd - births[i]) / tick, 0, 1) : 1;
            if (tick * result[i] <= 1e-8) result[i] = 0;
        }
        return result;
    }
    private static Vector3 Contact(Settings values, GArray contacts, Settings result, Vector3 velocity, Vector3 original,
        float mass, int particle, ref float foam, double tick, BodyReaction? react, FluidContactAbsorption? absorption)
    {
        foam *= (float)Math.Exp(-tick / Math.Max(.05, values["fluid_foam_duration"].AsDouble()));
        float friction = (float)Math.Clamp(values["fluid_boundary_friction"].AsDouble() * tick * 40, 0, 1);
        float maximumSpeed = values["fluid_max_speed"].AsSingle();
        using var hits = Get(result, "hits", new GArray()).AsGodotArray();
        foreach (var value in hits)
        {
            using var hit = value.AsGodotDictionary();
            var normal = hit["normal"].AsVector3();
            if (!normal.IsFinite() || normal.LengthSquared() < 1e-12f) continue;
            normal = normal.Normalized();
            absorption?.Record(particle, Get(hit, "actor", "").AsString());
            var surface = Get(hit, "velocity", Vector3.Zero).AsVector3();
            if (!surface.IsFinite()) surface = Vector3.Zero;
            var relative = velocity - surface;
            float impact = Math.Max(0, -relative.Dot(normal));
            var initial = velocity;
            float inverseMass = react == null ? 0 : Get(hit, "fluid_body_inverse_mass", 0f).AsSingle();
            var arm = inverseMass > 0 ? hit["fluid_body_arm"].AsVector3() : Vector3.Zero;
            float inverseInertia = inverseMass > 0 ? hit["fluid_body_inverse_inertia"].AsSingle() : 0;
            float Effective(Vector3 direction) => 1 + mass * (inverseMass + arm.Cross(direction).LengthSquared() * inverseInertia);
            if (impact > 0)
                relative += normal * (impact * (1 + values["fluid_restitution"].AsSingle()) / Effective(normal));
            var tangent = relative - normal * relative.Dot(normal);
            relative -= tangent * (friction / Effective(tangent.Normalized()));
            velocity = relative + surface;
            if (inverseMass > 0)
            {
                // Limit the proposed fluid velocity before asking the body to
                // accept the opposite impulse. Otherwise the final fluid clamp
                // can discard momentum after the body has already received it.
                if(float.IsFinite(maximumSpeed)&&maximumSpeed>0 && initial.LengthSquared()<=maximumSpeed*maximumSpeed)
                    velocity=velocity.LimitLength(maximumSpeed);
                var momentum = (initial - velocity) * mass;
                if (momentum.IsFinite() && !momentum.IsZeroApprox())
                {
                    var accepted = react!(Get(hit, "fluid_body_target", hit["actor"]).AsString(), hit["point"].AsVector3(), momentum);
                    if (accepted.IsFinite() && float.IsFinite(mass) && mass > 0)
                        velocity = initial - accepted / mass;
                }
            }
            foam = Math.Max(foam, Math.Clamp(impact / 6, 0, 1));
            if (contacts.Count < 64 && impact > .1)
                contacts.Add(new Settings { ["position"] = result["position"], ["normal"] = normal,
                    ["relative_velocity"] = original - surface, ["intensity"] = impact * mass, ["actor"] = Get(hit, "actor", ""),
                    ["preset"] = values["fluid_preset"].AsInt32(), ["temperature"] = values["fluid_temperature"], ["particle"] = particle });
        }
        return velocity.LimitLength(maximumSpeed);
    }
    public void step(Settings state,Settings values,Vector3 gravity,Vector3 impulse,double dt,Variant collide,GodotObject? compute)
        => Step(state, values, gravity, impulse, dt,
            (from, to, radius, velocity) => Collide(collide, from, to, radius, velocity), compute as KiwiFluidCompute);

    private static float VortexStrength(Settings values)
    {
        float strength = Get(values, "fluid_vorticity", 0f).AsSingle();
        return float.IsFinite(strength) ? Math.Clamp(strength, 0, 8) : 0;
    }

    internal static Vector3[] VortexOffsets(Vector3[] points, Vector3[] velocities, int[][] neighbors,
        double spacing, float strength, float tick)
    {
        double radius = spacing * 2.05;
        float volume = (float)(spacing * spacing * spacing);
        var spin = new Vector3[points.Length];
        var magnitude = new float[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            foreach (int j in neighbors[i])
                spin[i] += KernelGradient(points[i] - points[j], radius).Cross(velocities[j] - velocities[i]) * volume;
            magnitude[i] = spin[i].Length();
        }

        var offsets = new Vector3[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            if (!float.IsFinite(magnitude[i]) || magnitude[i] <= 1e-6f) continue;
            var slope = Vector3.Zero;
            foreach (int j in neighbors[i])
                slope += KernelGradient(points[i] - points[j], radius) * ((magnitude[j] - magnitude[i]) * volume);
            if (!slope.IsFinite() || slope.LengthSquared() <= 1e-10f) continue;
            var correction = slope.Normalized().Cross(spin[i]) * ((float)radius * strength * tick);
            if (correction.IsFinite()) offsets[i] = correction.LimitLength((float)spacing * .125f / tick);
        }
        return offsets;
    }

    internal void Step(Settings state, Settings values, Vector3 gravity, Vector3 impulse, double dt,
        CollisionQuery collide, KiwiFluidCompute? compute, BodyReaction? react = null, FluidContactAbsorption? absorption = null)
    {
        var points=state["points"].AsVector3Array();if(points.Length==0){state["fluid_contacts"]=new GArray();state["fluid_checks"]=0;return;}if(compute?.available()==true){StepGpu(state,values,gravity,impulse,dt,collide,compute,react,absorption);return;}double spacing=values["spacing"].AsDouble(),h=spacing*2.05,volume=spacing*spacing*spacing;int n=points.Length;var velocities=state["velocities"].AsVector3Array();var masses=state["fluid_masses"].AsFloat32Array();var foam=state["fluid_foam"].AsFloat32Array();var densityValues=state["fluid_density"].AsFloat32Array();var ids=state["fluid_ids"].AsInt32Array();double speed=0;foreach(var velocity in velocities)speed=Math.Max(speed,velocity.Length());var waveKicks = new WaveKicks(state);speed += waveKicks.Peak;int substeps=Math.Clamp(Math.Max(values["substeps"].AsInt32(),(int)Math.Ceiling(speed*dt/(spacing*.45))),1,8);double tick=dt/substeps;float tickF=(float)tick;var contacts=new GArray();state["fluid_contacts"]=contacts;long checks=0;state["fluid_checks"]=0;
        double fluidEnd = Get(state, "fluid_time", double.NaN).AsDouble();
        for(int substep=0;substep<substeps;substep++)
        {
            if (double.IsFinite(fluidEnd)) waveKicks.Apply(fluidEnd - dt + tick * (substep + .5), velocities);
            var active=ActivePortions(state,n,dt,substep,substeps);var previous=(Vector3[])points.Clone();for(int i=0;i<n;i++){if(active[i]<=0)continue;float particleTick=tickF*active[i];if(substep==0&&active[i]>=.999999f)velocities[i]+=impulse/Math.Max(.001f,masses[i]);velocities[i]=(velocities[i]+gravity*particleTick).LimitLength(values["fluid_max_speed"].AsSingle());points[i]+=velocities[i]*particleTick;}var near=FindNeighbors(points,h,active);checks+=near.Checks;int iterations=values["iterations"].AsInt32();for(int iteration=0;iteration<iterations;iteration++){var lambda=new float[n];for(int i=0;i<n;i++){if(active[i]<=0)continue;double density=volume*kernel(0,h),denominator=values["fluid_compliance"].AsDouble()/(spacing*spacing);var sumGradient=Vector3.Zero;foreach(int j in near.Neighbors[i]){var delta=points[i]-points[j];density+=volume*kernel(delta.LengthSquared(),h);var g=gradient(delta,h)*(float)volume;sumGradient+=g;denominator+=g.LengthSquared();}densityValues[i]=(float)density;denominator+=sumGradient.LengthSquared();lambda[i]=(float)(-Math.Max(density-1,0)/Math.Max(.000001,denominator));}var corrections=new Vector3[n];for(int i=0;i<n;i++){if(active[i]<=0)continue;var correction=Vector3.Zero;foreach(int j in near.Neighbors[i]){var delta=points[i]-points[j];double artificial=-.00005*Math.Pow(kernel(delta.LengthSquared(),h)/kernel(h*h*.09,h),4)*spacing*spacing;correction+=gradient(delta,h)*(float)((lambda[i]+lambda[j]+artificial)*volume*Math.Min(active[i],active[j]));}corrections[i]=correction.LimitLength((float)(spacing*.25));}for(int i=0;i<n;i++)points[i]+=corrections[i];if(iteration+1<iterations){near=FindNeighbors(points,h,active);checks+=near.Checks;}}
            var projected = new Vector3[n];
            for (int i = 0; i < n; i++) projected[i] = active[i] > 0 ? (points[i] - previous[i]) / (tickF * active[i]) : velocities[i];
            float vortexStrength = VortexStrength(values);
            var vortices = vortexStrength > 0 ? VortexOffsets(points, velocities, near.Neighbors, spacing, vortexStrength, tickF) : null;
            double viscosity = values["fluid_viscosity"].AsDouble();
            if (values["fluid_preset"].AsInt32() == 4)
                viscosity *= Math.Exp(Math.Clamp((1100 - values["fluid_temperature"].AsDouble()) / 1000, -2, 2));
            double cohesion = values["fluid_cohesion"].AsDouble();
            double tension = values["fluid_tension"].AsDouble() * .2;
            for (int i = 0; i < n; i++)
            {
                if (active[i] <= 0) continue;
                float particleTick = tickF * active[i];
                var weighted = Vector3.Zero;
                var attraction = Vector3.Zero;
                double weight = 0;
                foreach (int j in near.Neighbors[i])
                {
                    var delta = points[j] - points[i];
                    double distance = delta.LengthSquared();
                    double w = volume * kernel(distance, h);
                    weighted += (projected[j] - projected[i]) * (float)w;
                    weight += w;
                    if (distance > spacing * spacing) attraction += delta * (float)(w * cohesion);
                    attraction += delta * (float)(w * tension);
                }
                var velocity = projected[i] + weighted * (float)((1 - Math.Exp(-viscosity * tick * active[i])) / Math.Max(1, weight)) +
                    attraction * particleTick + (vortices?[i] ?? Vector3.Zero) * active[i];
                using var result = collide(previous[i], points[i], (float)(spacing * .32), velocity);
                points[i] = result["position"].AsVector3();
                velocities[i] = Contact(values, contacts, result, velocity, projected[i], masses[i], ids[i], ref foam[i], tick * active[i], react, absorption);
                if (!points[i].IsFinite() || !velocities[i].IsFinite())
                {
                    points[i] = previous[i];
                    velocities[i] = Vector3.Zero;
                }
            }
        }
        if (double.IsFinite(fluidEnd) && waveKicks.Apply(fluidEnd, velocities))
        {
            float finalLimit = values["fluid_max_speed"].AsSingle();
            for (int i = 0; i < velocities.Length; i++) velocities[i] = velocities[i].LimitLength(finalLimit);
        }
        Commit(state,points,velocities,foam,densityValues);state["fluid_checks"]=checks;
    }
    public void gpu_step(Settings state,Settings values,Vector3 gravity,Vector3 impulse,double dt,Variant collide,GodotObject compute)
        => StepGpu(state, values, gravity, impulse, dt,
            (from, to, radius, velocity) => Collide(collide, from, to, radius, velocity), (KiwiFluidCompute)compute);

    private static void StepGpu(Settings state, Settings values, Vector3 gravity, Vector3 impulse, double dt,
        CollisionQuery collide, KiwiFluidCompute compute, BodyReaction? react = null, FluidContactAbsorption? absorption = null)
    {
        var points = state["points"].AsVector3Array();
        var velocities = state["velocities"].AsVector3Array();
        var masses = state["fluid_masses"].AsFloat32Array();
        var foam = state["fluid_foam"].AsFloat32Array();
        var ids = state["fluid_ids"].AsInt32Array();
        double spacing = values["spacing"].AsDouble(), speed = 0;
        var fullStep = ActivePortions(state, points.Length, dt, 0, 1);
        for (int i = 0; i < points.Length; i++)
        {
            if (fullStep[i] >= .999999f) velocities[i] += impulse / Math.Max(.001f, masses[i]);
            speed = Math.Max(speed, velocities[i].Length());
        }
        var waveKicks = new WaveKicks(state);
        speed += waveKicks.Peak;
        int substeps = Math.Clamp(Math.Max(values["substeps"].AsInt32(), (int)Math.Ceiling(speed * dt / (spacing * .45))), 1, 8);
        double tick = dt / substeps;
        float vortexStrength = VortexStrength(values);
        long checks = 0;
        var contacts = new GArray();
        state["fluid_contacts"] = contacts;
        state["velocities"] = velocities;
        double fluidEnd = Get(state, "fluid_time", double.NaN).AsDouble();
        for (int substep = 0; substep < substeps; substep++)
        {
            if (double.IsFinite(fluidEnd)) waveKicks.Apply(fluidEnd - dt + tick * (substep + .5), velocities);
            state["velocities"] = velocities;
            var active = ActivePortions(state, points.Length, dt, substep, substeps);
            var previous = (Vector3[])points.Clone();
            var incoming = velocities;
            compute.Project(state, values, gravity, tick, active);
            points = state["points"].AsVector3Array();
            velocities = state["velocities"].AsVector3Array();
            Vector3[]? vortices = null;
            if (vortexStrength > 0)
            {
                var near = FindNeighbors(points, spacing * 2.05, active);
                checks += near.Checks;
                vortices = VortexOffsets(points, incoming, near.Neighbors, spacing, vortexStrength, (float)tick);
            }
            for (int i = 0; i < points.Length; i++)
            {
                if (active[i] <= 0) continue;
                var original = velocities[i];
                var velocity = original + (vortices?[i] ?? Vector3.Zero) * active[i];
                using var result = collide(previous[i], points[i], (float)(spacing * .32), velocity);
                points[i] = result["position"].AsVector3();
                velocities[i] = Contact(values, contacts, result, velocity, original, masses[i], ids[i], ref foam[i], tick * active[i], react, absorption);
                if (!points[i].IsFinite() || !velocities[i].IsFinite())
                {
                    points[i] = previous[i];
                    velocities[i] = Vector3.Zero;
                }
            }
            state["points"] = points;
            state["velocities"] = velocities;
            state["fluid_foam"] = foam;
        }
        if (double.IsFinite(fluidEnd) && waveKicks.Apply(fluidEnd, velocities))
        {
            float finalLimit = values["fluid_max_speed"].AsSingle();
            for (int i = 0; i < velocities.Length; i++) velocities[i] = velocities[i].LimitLength(finalLimit);
        }
        state["velocities"] = velocities;
        state["fluid_checks"] = checks;
    }
}
