using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
public partial class PowderSourceOperations
{
    internal sealed class GrainBuffer
    {
        internal List<Vector4>? Orientations; internal readonly List<Vector4> BirthOrientations;
        internal List<Vector3>? Spins;
        internal readonly Settings State;internal readonly Dictionary<string,List<Vector3>> Vectors=new();internal readonly Dictionary<string,List<float>> Floats=new();internal readonly Dictionary<string,List<int>> Ints=new();internal readonly Dictionary<string,List<byte>> Bytes=new();internal readonly List<double> Births;internal long Next,Emitted;
        internal GrainBuffer(Settings state)
        {
            State = state;
            Vectors["points"] = new List<Vector3>(state["points"].AsVector3Array());
            Vectors["velocities"] = new List<Vector3>(state["velocities"].AsVector3Array());
            int count = Vectors["points"].Count;
            // Older snapshots may not contain all birth data. Keep existing grains
            // aligned before appending new ones, without inventing birth times.
            List<Vector3> RestoreVectors(string key)
            {
                // Unknown historical values must remain unknown. Substituting
                // the current position or velocity makes playback mistake them
                // for recorded birth data and invent a Hermite trajectory.
                var restored = new List<Vector3>(count);
                var missing = new Vector3(float.NaN, float.NaN, float.NaN);
                for (int i = 0; i < count; i++) restored.Add(missing);
                if (state.TryGetValue(key, out var value) && value.VariantType == Variant.Type.PackedVector3Array)
                {
                    var saved = value.AsVector3Array();
                    for (int i = 0; i < Math.Min(saved.Length, count); i++) restored[i] = saved[i];
                }
                return restored;
            }
            Vectors["powder_birth_positions"] = RestoreVectors("powder_birth_positions");
            Vectors["powder_birth_velocities"] = RestoreVectors("powder_birth_velocities");
            foreach(string key in new[]{"powder_radii","powder_masses","powder_compaction","powder_sleep"})Floats[key]=new List<float>(state[key].AsFloat32Array());
            var settle = state.TryGetValue("powder_settle", out var settleValue) && settleValue.VariantType == Variant.Type.PackedFloat32Array
                ? settleValue.AsFloat32Array() : Array.Empty<float>();
            Array.Resize(ref settle, count);
            Floats["powder_settle"] = new List<float>(settle);
            foreach(string key in new[]{"powder_ids","powder_contacts"})Ints[key]=new List<int>(state[key].AsInt32Array());
            Bytes["powder_sources"] = new List<byte>(state["powder_sources"].AsByteArray());
            var phase = state.TryGetValue("powder_phase", out var phaseValue) && phaseValue.VariantType == Variant.Type.PackedByteArray
                ? phaseValue.AsByteArray() : Array.Empty<byte>();
            Array.Resize(ref phase, count);
            Bytes["powder_phase"] = new List<byte>(phase);
            Births = new List<double>(count);
            for (int i = 0; i < count; i++) Births.Add(double.NaN);
            if (state.TryGetValue("powder_birth_times", out var birthTimes) && birthTimes.VariantType == Variant.Type.PackedFloat64Array)
            {
                var saved = birthTimes.AsFloat64Array();
                for (int i = 0; i < Math.Min(saved.Length, count); i++) Births[i] = saved[i];
            }
            BirthOrientations=new List<Vector4>(PowderAngularMotion.ReadBirthOrientations(state,count));
            Next=state["powder_next_id"].AsInt64();Emitted=state["powder_emitted"].AsInt64();
        }
        internal void Commit(){foreach(var entry in Vectors)State[entry.Key]=entry.Value.ToArray();foreach(var entry in Floats)State[entry.Key]=entry.Value.ToArray();foreach(var entry in Ints)State[entry.Key]=entry.Value.ToArray();foreach(var entry in Bytes)State[entry.Key]=entry.Value.ToArray();State["powder_birth_times"]=Births.ToArray();State[PowderAngularMotion.BirthOrientations]=BirthOrientations.ToArray();State["powder_next_id"]=Next;State["powder_emitted"]=Emitted;if(Orientations!=null&&Spins!=null){State[PowderAngularMotion.Orientations]=Orientations.ToArray();State[PowderAngularMotion.Spins]=Spins.ToArray();}}
    }
    internal bool Append(GrainBuffer buffer,Vector3 point,Vector3 velocity,Settings values,Transform3D pose,double birth,int source)
    {
        // Enforce the authored budget at birth, even when it changes within a timeline slice.
        int budget = Math.Clamp(values["powder_budget"].AsInt32(), 1, 65536);
        if (buffer.Vectors["points"].Count >= budget)
        {
            buffer.State["powder_warning"] = "Maximum grain count reached; emission is capped.";
            return false;
        }
        if (source == 1 && !values["powder_continuous"].AsBool() &&
            buffer.Emitted >= Math.Max(0, values["powder_supply"].AsInt64())) return false;
        if (buffer.Next < 0 || buffer.Next > int.MaxValue)
        {
            buffer.State["powder_error"] = "The grain identifier limit was reached. Recalculate the simulation from the start.";
            return false;
        }
        float aspect = PowderGrainContactShape.Aspect(values);
        if (!point.IsFinite() || !velocity.IsFinite() || !pose.IsFinite() || !double.IsFinite(birth) || !float.IsFinite(aspect)) return false;
        var scale = pose.Basis.Scale.Abs();
        double baseRadius = values["powder_radius"].AsDouble(), density = values["powder_density"].AsDouble();
        double variation = Get(values, "powder_size_variation", 0).AsDouble();
        if (!scale.IsFinite() || Math.Min(scale.X, Math.Min(scale.Y, scale.Z)) <= 0 || !double.IsFinite(baseRadius) || baseRadius <= 0 || !double.IsFinite(density) || density <= 0 ||
            !double.IsFinite(variation)) return false;
        double radius = Math.Max(.0001, baseRadius * Math.Min(scale.X, Math.Min(scale.Y, scale.Z)));
        using var rng = rng_for(values["powder_seed"].AsInt64(), buffer.Next + 1000000);
        radius *= 1 + rng.RandfRange(-1, 1) * Math.Clamp(variation, 0, .5);
        double mass = density * PowderGrainContactShape.Volume(radius, aspect);
        if (!double.IsFinite(radius) || radius <= 0 || radius > float.MaxValue || !double.IsFinite(mass) || mass <= 0 || mass > float.MaxValue || (float)mass <= 0) return false;
        var axis = pose.Basis.Y.Normalized(); var rotation = aspect > 1 && axis.IsFinite() && !axis.IsZeroApprox() ? new Quaternion(Vector3.Up, axis) : Quaternion.Identity; buffer.BirthOrientations.Add(PowderAngularMotion.Pack(rotation)); int count = buffer.Vectors["points"].Count;
        if (buffer.Orientations != null || aspect > 1 || buffer.State.ContainsKey(PowderAngularMotion.Orientations))
        {
            buffer.Orientations ??= new List<Vector4>(PowderAngularMotion.ReadOrientations(buffer.State, count));
            buffer.Spins ??= new List<Vector3>(PowderAngularMotion.ReadSpins(buffer.State, count));
            buffer.Orientations.Add(PowderAngularMotion.Pack(rotation));
            buffer.Spins.Add(Vector3.Zero);
        }
        buffer.Vectors["points"].Add(point);buffer.Vectors["velocities"].Add(velocity);buffer.Ints["powder_ids"].Add((int)buffer.Next++);buffer.Floats["powder_radii"].Add((float)radius);buffer.Floats["powder_masses"].Add((float)mass);buffer.Births.Add(birth);buffer.Vectors["powder_birth_positions"].Add(point);buffer.Vectors["powder_birth_velocities"].Add(velocity);buffer.Bytes["powder_sources"].Add((byte)source);foreach(string key in new[]{"powder_compaction","powder_sleep","powder_settle"})buffer.Floats[key].Add(0);buffer.Ints["powder_contacts"].Add(0);buffer.Bytes["powder_phase"].Add(0);
        return true;
    }
    internal void Spawn(GrainBuffer buffer,Settings values,Transform3D pose,Vector3 velocity,double birth,
        Transform3D? priorPose = null, double elapsed = 0, Func<Vector3,long,bool>? acceptBirth = null)
    {
        if (values["powder_source_mode"].AsInt32() == 0 || validate(values).Length > 0 ||
            !pose.IsFinite() || !velocity.IsFinite() || !double.IsFinite(birth)) return;
        using var rng=rng_for(values["powder_seed"].AsInt64(),buffer.Next);var axis=values["powder_emit_direction"].AsVector3().Normalized();if(axis.IsZeroApprox())axis=Vector3.Down;var tangent=axis.Cross(Math.Abs(axis.X)<.9?Vector3.Right:Vector3.Up).Normalized();var bitangent=axis.Cross(tangent);double angle=rng.Randf()*Math.Tau;var radial=tangent*(float)Math.Cos(angle)+bitangent*(float)Math.Sin(angle);var offset=Vector3.Zero;switch(values["powder_emit_shape"].AsInt32()){case 1:offset=radial*(float)(Math.Sqrt(rng.Randf())*values["powder_emit_radius"].AsDouble());break;case 2:offset=new Vector3(rng.Randf()-.5f,rng.Randf()-.5f,rng.Randf()-.5f)*values["powder_emit_dimensions"].AsVector3();break;case 3:double y=rng.RandfRange(-1,1),r=Math.Sqrt(Math.Max(0,1-y*y));offset=new Vector3((float)(r*Math.Cos(angle)),(float)y,(float)(r*Math.Sin(angle)))*(float)(Math.Pow(rng.Randf(),1.0/3)*values["powder_emit_radius"].AsDouble());break;}var direction=(axis+radial*(float)(values["powder_spread"].AsDouble()*Math.Sqrt(rng.Randf()))).Normalized();
        if (priorPose is { } before && before.IsFinite() && elapsed > 0 && double.IsFinite(elapsed))
        {
            var inherited = (pose * offset - before * offset) / (float)elapsed;
            if (inherited.IsFinite()) velocity += inherited;
        }
        Vector3 position=pose*offset;
        if (acceptBirth!=null)
        {
            if(buffer.Next<0||buffer.Next>int.MaxValue)
            {
                buffer.State["powder_error"]="The grain identifier limit was reached. Recalculate the simulation from the start.";
                return;
            }
            // A rejected candidate must advance its seed, otherwise every
            // later attempt would choose the same covered point.
            if(!acceptBirth(position,buffer.Next)){buffer.Next++;return;}
        }
        if (Append(buffer,position,velocity+pose.Basis.Orthonormalized()*(values["powder_emit_velocity"].AsVector3()+direction*values["powder_emit_speed"].AsSingle()),values,pose,birth,1)) buffer.Emitted++;
    }
    public void append(Settings state,Vector3 point,Vector3 velocity,Settings values,Transform3D pose,double birth,int source){var buffer=new GrainBuffer(state);Append(buffer,point,velocity,values,pose,birth,source);buffer.Commit();}
    public void spawn(Settings state,Settings values,Transform3D pose,Vector3 velocity,double birth){var buffer=new GrainBuffer(state);Spawn(buffer,values,pose,velocity,birth);buffer.Commit();}
}
