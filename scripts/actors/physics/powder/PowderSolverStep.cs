using Godot;
using System;
using System.Collections.Generic;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class PowderSolverOperations
{
    private sealed class WaveKicks
    {
        private readonly int[] _indices;
        private readonly double[] _times;
        private readonly Vector3[] _values;
        private readonly int _offset;
        private int _next;
        internal double Peak { get; private set; }
        internal WaveKicks(Batch batch, int offset)
        {
            _offset = offset;
            _indices = Get(batch.State, "powder_wave_kick_indices", Array.Empty<int>()).AsInt32Array();
            _times = Get(batch.State, "powder_wave_kick_times", Array.Empty<double>()).AsFloat64Array();
            _values = Get(batch.State, "powder_wave_kick_values", Array.Empty<Vector3>()).AsVector3Array();
            foreach (var value in _values)
            {
                float length = value.Length();
                if (value.IsFinite() && float.IsFinite(length)) Peak = Math.Max(Peak, length);
            }
            batch.State.Remove("powder_wave_kick_indices"); batch.State.Remove("powder_wave_kick_times"); batch.State.Remove("powder_wave_kick_values");
        }
        internal void Apply(Frame frame, Batch batch, double time, float[] inverse)
        {
            int count = Math.Min(_indices.Length, Math.Min(_times.Length, _values.Length));
            // Release through the same path as grain impacts so cached phase,
            // settling time and inverse mass cannot disagree.
            while (_next < count && _times[_next] <= time)
            {
                int slot = _indices[_next]; Vector3 delta = _values[_next++];
                if ((uint)slot >= (uint)batch.Points.Length || !delta.IsFinite() || delta.IsZeroApprox()) continue;
                int index = _offset + slot;
                if ((uint)index >= (uint)frame.Velocities.Length) continue;
                var velocity = frame.Velocities[index] + delta;
                if (!velocity.IsFinite()) continue;
                frame.Velocities[index] = velocity.LimitLength(batch.Settings["max_speed"].AsSingle());
                if ((uint)slot < (uint)batch.Sleep.Length) batch.Sleep[slot] = 0;
                if ((uint)slot < (uint)batch.Phase.Length && batch.Phase[slot] == 1)
                    ReleaseDeposit(frame, index, inverse);
            }
        }
    }

    private static void Reaction(Frame f,Action<Settings,Vector3,Vector3>? callback,int i,Settings hit,Vector3 correction,double h){if(callback==null||!double.IsFinite(h)||h<=0||!correction.IsFinite()||!float.IsFinite(f.Masses[i])||f.Masses[i]<=0)return;var impulse=-correction*(float)(f.Masses[i]/h);var positionCorrection=-correction*f.Masses[i];if(!impulse.IsFinite()||!positionCorrection.IsFinite())return;var contact=hit.Duplicate();var batch=f.Batches[f.Owners[i]];contact["grain_mass"]=f.Masses[i];contact["grain_key"]=batch.Id+":"+f.Slots[i];var velocity=f.Velocities[i]*Get(hit,"source_speed",1).AsSingle();contact["grain_velocity"]=velocity.IsFinite()?velocity:Vector3.Zero;callback(contact,impulse,positionCorrection);}
    private static void Boundary(Frame f, int i, Settings hit, double h, Action<Settings,Vector3,Vector3>? reaction, bool countContact)
    {
        var batch = f.Batches[f.Owners[i]];
        var settings = batch.Settings;
        var normal = hit["normal"].AsVector3();
        var offset = Get(hit, ProbeOffset, Vector3.Zero).AsVector3();
        if (!normal.IsFinite() || normal.IsZeroApprox() || !offset.IsFinite() ||
            !hit["point"].AsVector3().IsFinite() || !double.IsFinite(h) || h <= 0) return;
        var arm = offset - normal * f.Radii[i];
        double depth = f.Radii[i] - normal.Dot(f.Positions[i] + offset - hit["point"].AsVector3());
        var correction = normal * (float)Math.Max(0, depth);
        f.Positions[i] += correction;
        if (countContact)
        {
            var relative = f.Positions[i] - f.Previous[i] - Get(hit, "velocity", Vector3.Zero).AsVector3() * (float)h;
            bool angular = batch.Rotating && h > 0 && f.Inverse[i] > 0;
            if (angular) relative += AngularSurfaceVelocity(f, i, arm) * (float)h;
            var tangent = relative - normal * relative.Dot(normal);
            double length = tangent.Length();
            double support = Math.Max(depth, (-batch.Row["gravity"].AsVector3()).Dot(normal) * h * h);
            if (length > 1e-9)
            {
                double effective = angular ? 1 + RotationalInverseMass(f, i, arm, tangent / (float)length) / f.Inverse[i] : 1;
                double staticFriction = Math.Sqrt(batch.StaticFriction * Get(hit, "friction", settings["static_friction"]).AsDouble());
                double dynamicFriction = Math.Sqrt(batch.SlidingFriction * Get(hit, "friction", settings["dynamic_friction"]).AsDouble());
                double slip = length / effective;
                double fraction = slip < staticFriction * support ? 1 : Math.Min(1, (dynamicFriction + batch.Rolling) * support / slip);
                Vector3 shift = -tangent * (float)(fraction / effective);
                f.Positions[i] += shift;
                correction += shift;
                if (angular) ApplyTangentialTorque(f, i, arm, shift / (float)h);
            }
            if (angular) ApplyContactRotation(f, i, arm, normal, support / f.Inverse[i], h);
            f.Contacts[i]++;
            int id = batch.Ids[f.Slots[i]];
            using var supports = batch.State["powder_supports"].AsGodotDictionary();
            using var old = supports.TryGetValue(id, out var value) ? value.AsGodotDictionary() : new Settings();
            var gravity = -batch.Row["gravity"].AsVector3();
            if (Get(hit, "powder_erodible", false).AsBool())
            {
                Vector3 velocity = f.Velocities[i] - Get(hit, "velocity", Vector3.Zero).AsVector3();
                if (angular) velocity += AngularSurfaceVelocity(f, i, arm);
                double closing = Math.Max(0, -velocity.Dot(normal));
                double slip = (velocity - normal * velocity.Dot(normal)).Length();
                double load = f.Masses[i] * (Math.Max(0, gravity.Dot(normal)) * h * settings["gravity_scale"].AsDouble() + closing);
                double work = (slip > .02 ? load * slip * batch.SlidingFriction : 0) +
                    (closing > .25 ? .5 * f.Masses[i] * closing * closing : 0);
                if (old.Count > 0 && old["actor"].AsString() == hit["actor"].AsString())
                    work += Get(old, "powder_wear_energy", 0).AsDouble();
                if (double.IsFinite(work) && work > 0) hit["powder_wear_energy"] = work;
            }
            if (old.Count == 0 || normal.Dot(gravity) >= old["normal"].AsVector3().Dot(gravity)) supports[id] = hit;
        }
        if (!correction.IsZeroApprox()) Reaction(f, reaction, i, hit, correction, h);
    }
    internal delegate Settings CollisionQuery(string actor, Vector3 from, Vector3 to, float radius, double step);

    private static Action<Settings,Vector3,Vector3>? ReactionHandler(Variant callback)
    {
        if (!EngineVariantDispatch.CallableValid(callback)) return null;
        return (hit, impulse, correction) =>
        {
            using var arguments = new GArray { hit, impulse, correction };
            EngineVariantDispatch.InvokeCallable(callback, arguments);
        };
    }

    public void solve(RefCounted owner,GArray input,Variant collide,Variant reaction,Variant prepare)
    {
        Settings Query(string id, Vector3 from, Vector3 to, float radius, double step)
        {
            using var arguments = new GArray { id, from, to, radius, step };
            return EngineVariantDispatch.InvokeCallable(collide, arguments).AsGodotDictionary();
        }

        void Prepare(double fraction)
        {
            using var arguments = new GArray { fraction };
            EngineVariantDispatch.InvokeCallable(prepare, arguments);
        }

        Solve(owner, input, Query, ReactionHandler(reaction), EngineVariantDispatch.CallableValid(prepare) ? Prepare : null);
    }

    internal void Solve(RefCounted owner, GArray input, CollisionQuery collide,
        Action<Settings,Vector3,Vector3>? reaction, Action<double>? prepare)
    {
        ulong started=Godot.Time.GetTicksUsec();owner.Set("batches",input);owner.Set("checks",0);owner.Set("error","");foreach(string key in new[]{"positions","velocities"})owner.Set(key,Array.Empty<Vector3>());foreach(string key in new[]{"radii","masses","inverse_masses"})owner.Set(key,Array.Empty<float>());foreach(string key in new[]{"owners","slots"})owner.Set(key,Array.Empty<int>());var f=new Frame(owner);bool rotates=Array.Exists(f.Batches,batch=>batch.Rotating);try
        {
            foreach (var batch in f.Batches)
            {
                int count = batch.Points.Length;
                var grainRadii = batch.Radii;
                double density = batch.Settings["density"].AsDouble();
                if (batch.Velocities.Length != count || batch.Masses.Length != count || batch.Ids.Length != count ||
                    batch.Contacts.Length != count || batch.Compaction.Length != count || batch.Sleep.Length != count ||
                    batch.Phase.Length != 0 && batch.Phase.Length != count ||
                    grainRadii.Length != count || !double.IsFinite(batch.Step) || batch.Step < 0 || batch.Step > float.MaxValue ||
                    !double.IsFinite(density) || density <= 0)
                {
                    f.Error = "Granular particle state is incomplete or has an invalid step; reload or rebuild the simulation.";
                    return;
                }
                for (int i = 0; i < count; i++)
                {
                    if (!batch.Points[i].IsFinite() || !batch.Velocities[i].IsFinite() ||
                        !float.IsFinite(batch.Velocities[i].Length()) || !float.IsFinite(grainRadii[i]))
                    {
                        f.Error = "Granular particle state contains invalid positions, velocities, or sizes; reload or rebuild the simulation.";
                        return;
                    }
                    double radius = Math.Max(.0001, grainRadii[i]);
                    double mass = density * PowderGrainContactShape.Volume(radius, batch.Aspect);
                    if (!double.IsFinite(mass) || mass <= 0 || mass > float.MaxValue || (float)mass == 0 || radius * batch.Aspect > float.MaxValue)
                    {
                        f.Error = "Granular particle mass or size exceeds the supported numeric range.";
                        return;
                    }
                }
            }
            var waveKicks = new WaveKicks[f.Batches.Length]; int waveOffset = 0; double peakWave = 0; for (int b = 0; b < f.Batches.Length; b++) { waveKicks[b] = new WaveKicks(f.Batches[b], waveOffset); waveOffset += f.Batches[b].Points.Length; peakWave = Math.Max(peakWave, waveKicks[b].Peak); }
            int substeps=1,iterations=2;double maximumRadius=.001,minimumRadius=double.PositiveInfinity,maximumH=0,maximumSpeed=0;
            // Allocate packed working arrays exactly once per solve; avoid the
            // temporary growing lists and their duplicate backing arrays.
            int total=0;foreach(var batch in f.Batches)total=checked(total+batch.Points.Length);
            f.Positions=new Vector3[total];f.Velocities=new Vector3[total];f.Radii=new float[total];f.Masses=new float[total];f.Inverse=new float[total];f.Owners=new int[total];f.Slots=new int[total];
            int at=0;
            for(int b=0;b<f.Batches.Length;b++){var batch=f.Batches[b];var settings=batch.Settings;batch.State["powder_supports"]=new Settings();substeps=Math.Max(substeps,settings["substeps"].AsInt32());iterations=Math.Max(iterations,settings["iterations"].AsInt32());maximumH=Math.Max(maximumH,batch.Step);var grainRadii=batch.Radii;for(int i=0;i<batch.Points.Length;i++,at++){double radius=Math.Max(.0001,grainRadii[i]),mass=settings["density"].AsDouble()*PowderGrainContactShape.Volume(radius,batch.Aspect);batch.Masses[i]=(float)mass;f.Positions[at]=batch.Points[i];f.Velocities[at]=batch.Velocities[i];f.Radii[at]=(float)radius;f.Masses[at]=(float)mass;bool deposited=batch.Phase.Length>0&&batch.Phase[i]==1;f.Inverse[at]=batch.Moving&&!deposited?(float)(1/Math.Max(1e-9,mass)):0;f.Owners[at]=b;f.Slots[at]=i;maximumRadius=Math.Max(maximumRadius,radius*batch.Aspect);minimumRadius=Math.Min(minimumRadius,radius);maximumSpeed=Math.Max(maximumSpeed,batch.Velocities[i].Length());}}
            if(f.Positions.Length==0)return;maximumSpeed+=peakWave;double neededSteps=(maximumSpeed+20*maximumH)*maximumH/Math.Max(.001,minimumRadius*.6);int adaptiveSteps=!double.IsFinite(neededSteps)||neededSteps>=16?16:Math.Max(1,(int)Math.Ceiling(neededSteps));substeps=Math.Clamp(Math.Max(substeps,adaptiveSteps),1,16);var boundaries=new GArray?[f.Positions.Length];f.Contacts=new int[f.Positions.Length];
            var authoredInverse = f.AuthoredInverse = (float[])f.Inverse.Clone();
            f.Active = new bool[f.Positions.Length];
            f.ActiveFraction = new float[f.Positions.Length];
            f.Previous = new Vector3[f.Positions.Length];
            var incomingVelocities = new Vector3[f.Positions.Length];
            Vector3[]? incomingSpins = rotates ? new Vector3[f.Positions.Length] : null;
            for(int substep=0;substep<substeps;substep++)
            {
                // New grains must not collide or integrate before they are
                // emitted. Activation is bounded to solver substep precision.
                for (int i = 0; i < f.Positions.Length; i++)
                {
                    var batch = f.Batches[f.Owners[i]];
                    int slot = f.Slots[i];
                    double end = Get(batch.State, "powder_time", double.NaN).AsDouble();
                    double birth = slot < batch.Births.Length ? batch.Births[slot] : double.NaN;
                    double substepEnd = end - batch.Step + batch.Step * (substep + 1) / substeps;
                    double stepLength = batch.Step / substeps;
                    float portion = !double.IsFinite(birth) || !double.IsFinite(substepEnd) ? 1 :
                        stepLength > 0 ? (float)Math.Clamp((substepEnd - birth) / stepLength, 0, 1) : birth <= substepEnd ? 1 : 0;
                    bool active = portion > 0;
                    f.Active[i] = active;
                    f.ActiveFraction[i] = portion;
                    f.Inverse[i] = active ? authoredInverse[i] : 0;
                }
                for (int b = 0; b < f.Batches.Length; b++) { var batch = f.Batches[b]; double end = Get(batch.State, "powder_time", double.NaN).AsDouble(); if (batch.Moving && double.IsFinite(end)) waveKicks[b].Apply(f, batch, end - batch.Step + batch.Step * (substep + .5) / substeps, authoredInverse); }
                prepare?.Invoke((double)(substep+1)/substeps);Array.Copy(f.Positions,f.Previous,f.Positions.Length);Array.Clear(f.Contacts);for(int i=0;i<f.Positions.Length;i++){var batch=f.Batches[f.Owners[i]];var settings=batch.Settings;double h=batch.Step/substeps*ActivePortion(f,i);boundaries[i]?.Dispose();boundaries[i]=null;if(f.Inverse[i]==0||h<=0)continue;int index=f.Slots[i];var acceleration=batch.Row["gravity"].AsVector3()*settings["gravity_scale"].AsSingle()+batch.Row["force"].AsVector3()/f.Masses[i];if(substep==0&&ActivePortion(f,i)>=.999999f)f.Velocities[i]+=batch.Row["impulse"].AsVector3()/f.Masses[i];var wind=batch.Row["wind"].AsVector3();long seed=batch.Ids[index];double time=batch.State["powder_time"].AsDouble();wind+=new Vector3((float)Math.Sin(time*1.7+seed*.73),(float)Math.Sin(time*1.31+seed*.37),(float)Math.Cos(time*1.83+seed*.51))*settings["turbulence"].AsSingle();var relative=wind-f.Velocities[i];double shelter=1/(1+Math.Max(0,batch.Contacts[index]-3)*.4),drag=.5*1.225*settings["air_drag"].AsDouble()*PowderGrainContactShape.ProjectedArea(f.Radii[i],batch.Aspect,HalfSpine(f,i),relative)/f.Masses[i]*relative.Length()*settings["wind_influence"].AsDouble()*shelter;f.Velocities[i]+=relative*(float)(1-Math.Exp(-drag*h));f.Velocities[i]=(f.Velocities[i]+acceleration*(float)h).LimitLength((float)Math.Min(settings["max_speed"].AsDouble(),f.Radii[i]*.65*substeps/Math.Max(.000001,batch.Step)));if(batch.Sleep[index]>=settings["sleep_delay"].AsDouble()&&acceleration.Length()<20&&relative.Length()*drag<.1&&batch.Row["impulse"].AsVector3().IsZeroApprox())f.Velocities[i]=acceleration*(float)h;f.Positions[i]+=f.Velocities[i]*(float)h;if(batch.Collision){using var result=SweepGrain(f,i,collide,h);var hits=Get(result,"hits",new GArray()).AsGodotArray();if(hits.Count>0)boundaries[i]=hits;else hits.Dispose();var correction=result["position"].AsVector3()-f.Positions[i];f.Positions[i]=result["position"].AsVector3();if(!correction.IsZeroApprox()&&boundaries[i] is { Count: > 0 } grainHits)Reaction(f,reaction,i,grainHits[0].AsGodotDictionary(),correction,h);}}
                Array.Copy(f.Velocities,incomingVelocities,f.Velocities.Length);if(incomingSpins!=null)for(int i=0;i<incomingSpins.Length;i++)incomingSpins[i]=GrainSpin(f,i);if(!Neighbors(f,maximumRadius)){foreach(var hits in boundaries)hits?.Dispose();return;}if(f.Lambdas.Length!=f.Pairs.Length/2)f.Lambdas=new float[f.Pairs.Length/2];else Array.Clear(f.Lambdas);for(int iteration=0;iteration<iterations;iteration++){for(int pair=0;pair<f.Pairs.Length/2;pair++)Contact(f,pair,iterations,substeps,iteration==iterations-1);for(int i=0;i<f.Positions.Length;i++){if(f.Inverse[i]==0)continue;var batch=f.Batches[f.Owners[i]];double h=batch.Step/substeps*ActivePortion(f,i);if(boundaries[i] is { } grainHits)foreach(var hit in grainHits)Boundary(f,i,hit.AsGodotDictionary(),h,reaction,iteration==iterations-1);}}
                for(int i=0;i<f.Positions.Length;i++){var batch=f.Batches[f.Owners[i]];var settings=batch.Settings;double h=batch.Step/substeps*ActivePortion(f,i);if(f.Inverse[i]==0||h<=0)continue;if(batch.Collision){using var result=SweepGrain(f,i,collide,h);var correction=result["position"].AsVector3()-f.Positions[i];f.Positions[i]=result["position"].AsVector3();foreach(var value in Get(result,"hits",new GArray()).AsGodotArray()){var hit=value.AsGodotDictionary();if(boundaries[i]==null&&!correction.IsZeroApprox())Reaction(f,reaction,i,hit,correction,h);Boundary(f,i,hit,h,reaction,false);}}var incoming=f.Velocities[i];f.Velocities[i]=(f.Positions[i]-f.Previous[i])/(float)h;if(boundaries[i] is { } bounceHits)foreach(var value in bounceHits){var hit=value.AsGodotDictionary();var normal=hit["normal"].AsVector3();var surface=Get(hit,"velocity",Vector3.Zero).AsVector3();double impact=(incoming-surface).Dot(normal);if(impact<-.3){double bounce=Math.Sqrt(batch.Restitution*Get(hit,"restitution",settings["restitution"]).AsDouble()),extra=Math.Max(0,-impact*bounce-(f.Velocities[i]-surface).Dot(normal));f.Velocities[i]+=normal*(float)extra;if(extra>0)reaction?.Invoke(hit,-normal*(float)(extra*f.Masses[i]),Vector3.Zero);}}f.Velocities[i]*=(float)Math.Exp(-settings["damping"].AsDouble()*h);if(!f.Positions[i].IsFinite()||!f.Velocities[i].IsFinite()){f.Positions[i]=f.Previous[i];f.Velocities[i]=Vector3.Zero;f.Error="Non-finite granular state was recovered; reduce forces or source overlap.";}f.Velocities[i]=f.Velocities[i].LimitLength(settings["max_speed"].AsSingle());int index=f.Slots[i];if(f.Contacts[i]>0&&f.Velocities[i].Length()<settings["sleep_speed"].AsDouble()){batch.Sleep[index]+=(float)h;if(batch.Sleep[index]>=settings["sleep_delay"].AsDouble())f.Velocities[i]=Vector3.Zero;}else batch.Sleep[index]=0;batch.Contacts[index]=f.Contacts[i];batch.Compaction[index]=(float)Math.Max(batch.Compaction[index]*.999,Math.Clamp((double)f.Contacts[i]/12,0,1));}for(int pair=0;pair<f.Pairs.Length/2;pair++)VelocityContact(f,pair,incomingVelocities,incomingSpins);if(rotates)AdvanceGrainRotations(f,substeps);
            }
            foreach(var hits in boundaries)hits?.Dispose();
            for (int b = 0; b < f.Batches.Length; b++) { var batch = f.Batches[b]; double end = Get(batch.State, "powder_time", double.NaN).AsDouble(); if (batch.Moving && double.IsFinite(end)) waveKicks[b].Apply(f, batch, end, authoredInverse); }
            for(int i=0;i<f.Positions.Length;i++){var batch=f.Batches[f.Owners[i]];batch.Points[f.Slots[i]]=f.Positions[i];batch.Velocities[f.Slots[i]]=f.Velocities[i];}foreach(var batch in f.Batches){batch.State["points"]=batch.Points;batch.State["velocities"]=batch.Velocities;}Prune(f);owner.Set("elapsed_usec",Godot.Time.GetTicksUsec()-started);
        }
        finally{f.Commit();}
    }
    public bool neighbors(RefCounted owner,double radius){var frame=new Frame(owner);bool result=Neighbors(frame,radius);frame.Commit();return result;}
    public void contact(RefCounted owner,int pair,int iterations,int substeps,bool count){var frame=new Frame(owner);Contact(frame,pair,iterations,substeps,count);frame.Commit();}
    public void boundary(RefCounted owner,int i,Settings hit,double h,Variant reaction,bool count){var frame=new Frame(owner);Boundary(frame,i,hit,h,ReactionHandler(reaction),count);frame.Commit();}
    public void reaction(RefCounted owner,Variant callback,int i,Settings hit,Vector3 correction,double h){var frame=new Frame(owner);Reaction(frame,ReactionHandler(callback),i,hit,correction,h);frame.Commit();}
    public void velocity_contact(RefCounted owner,int pair,Vector3[] incoming){var frame=new Frame(owner);VelocityContact(frame,pair,incoming);frame.Commit();}
    public void prune_bonds(RefCounted owner){var frame=new Frame(owner);Prune(frame);frame.Commit();}
}
