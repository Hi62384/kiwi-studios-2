using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class PowderSolverOperations:RefCounted
{
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    private sealed class Batch
    {
        internal readonly Settings Row, State, Settings, Config, Bonds;
        internal readonly int[] Ids, Contacts;
        internal readonly float[] Compaction, Sleep, Masses, Radii, Settle;
        internal readonly double[] Births;
        internal readonly byte[] Phase;
        internal readonly Vector3[] Points, Velocities;
        internal readonly Vector4[] Orientations;
        internal readonly Vector3[] Spins;
        internal readonly string Id;
        internal readonly bool Collision, Moving, Rotating;
        internal readonly int Layer, Mask;
        internal readonly float Aspect;
        internal readonly double Step, Packing, Cohesion, Separation, StaticFriction, SlidingFriction,
            Rolling, Restitution, ContactDamping;

        internal Batch(Settings row)
        {
            Row = row;
            State = row["state"].AsGodotDictionary();
            Settings = row["settings"].AsGodotDictionary();
            Config = row["config"].AsGodotDictionary();
            Bonds = State["powder_bonds"].AsGodotDictionary();
            Ids = State["powder_ids"].AsInt32Array();
            Contacts = State["powder_contacts"].AsInt32Array();
            Compaction = State["powder_compaction"].AsFloat32Array();
            Sleep = State["powder_sleep"].AsFloat32Array();
            Phase = Get(State, "powder_phase", Array.Empty<byte>()).AsByteArray();
            Settle = Get(State, "powder_settle", Array.Empty<float>()).AsFloat32Array();
            Points = State["points"].AsVector3Array();
            Velocities = State["velocities"].AsVector3Array();
            Aspect = PowderGrainContactShape.Aspect(Settings);
            Rotating = Aspect > 1 || Get(Settings, PowderAngularMotion.Enabled, false).AsBool();
            bool retainRotation = Rotating || State.ContainsKey(PowderAngularMotion.Orientations);
            Orientations = retainRotation ? PowderAngularMotion.ReadOrientations(State, Points.Length) : Array.Empty<Vector4>();
            Spins = retainRotation ? PowderAngularMotion.ReadSpins(State, Points.Length) : Array.Empty<Vector3>();
            Masses = State["powder_masses"].AsFloat32Array();
            Radii = State["powder_radii"].AsFloat32Array();
            Births = Get(State, "powder_birth_times", Array.Empty<double>()).AsFloat64Array();
            Id = Row["id"].AsString();
            Moving = Row["moving"].AsBool();
            Step = Row["h"].AsDouble();
            Collision = Config["collision"].AsBool();
            Layer = Config["layer"].AsInt32();
            Mask = Config["mask"].AsInt32();
            Packing = Settings["packing"].AsDouble();
            Cohesion = Settings["cohesion"].AsDouble();
            Separation = Settings["separation"].AsDouble();
            StaticFriction = Settings["static_friction"].AsDouble();
            SlidingFriction = Settings["dynamic_friction"].AsDouble();
            Rolling = Settings["rolling"].AsDouble();
            Restitution = Settings["restitution"].AsDouble();
            ContactDamping = Settings["contact_damping"].AsDouble();
        }
        internal void Commit()
        {
            State["powder_masses"] = Masses;
            State["powder_contacts"] = Contacts;
            State["powder_compaction"] = Compaction;
            State["powder_sleep"] = Sleep;
            if (Phase.Length == Points.Length) State["powder_phase"] = Phase;
            if (Settle.Length == Points.Length) State["powder_settle"] = Settle;
            if (Orientations.Length == 0) return;
            State[PowderAngularMotion.Orientations] = Orientations;
            State[PowderAngularMotion.Spins] = Spins;
        }
    }
    private sealed class Frame
    {
        internal readonly RefCounted Owner;internal readonly GArray Rows;internal readonly Batch[] Batches;internal Vector3[] Positions,Previous,Velocities;internal float[] Radii,Masses,Inverse,Lambdas;internal int[] Owners,Slots,Contacts,Pairs;internal float[] AuthoredInverse = Array.Empty<float>();internal readonly Dictionary<Vector3I,int> Grid = new();internal readonly List<int> PairBuffer = new();internal Vector3I[] Cells = Array.Empty<Vector3I>();internal int[] Next = Array.Empty<int>();internal bool[] Active = Array.Empty<bool>();internal float[] ActiveFraction = Array.Empty<float>();internal long Checks;internal string Error;
        internal Frame(RefCounted owner){Owner=owner;Rows=owner.Get("batches").AsGodotArray();Batches=Rows.Select(row=>new Batch(row.AsGodotDictionary())).ToArray();Positions=owner.Get("positions").AsVector3Array();Previous=owner.Get("previous").AsVector3Array();Velocities=owner.Get("velocities").AsVector3Array();Radii=owner.Get("radii").AsFloat32Array();Masses=owner.Get("masses").AsFloat32Array();Inverse=owner.Get("inverse_masses").AsFloat32Array();Owners=owner.Get("owners").AsInt32Array();Slots=owner.Get("slots").AsInt32Array();Contacts=owner.Get("contacts").AsInt32Array();Pairs=owner.Get("pairs").AsInt32Array();Lambdas=owner.Get("lambdas").AsFloat32Array();Checks=owner.Get("checks").AsInt64();Error=owner.Get("error").AsString();}
        internal void Commit(){Owner.Set("positions",Positions);Owner.Set("previous",Previous);Owner.Set("velocities",Velocities);Owner.Set("radii",Radii);Owner.Set("masses",Masses);Owner.Set("inverse_masses",Inverse);Owner.Set("owners",Owners);Owner.Set("slots",Slots);Owner.Set("contacts",Contacts);Owner.Set("pairs",Pairs);Owner.Set("lambdas",Lambdas);Owner.Set("checks",Checks);Owner.Set("error",Error);foreach(var batch in Batches)batch.Commit();}
    }
    private static float ActivePortion(Frame frame, int index) =>
        frame.ActiveFraction.Length == frame.Positions.Length ? frame.ActiveFraction[index] : 1;
    private static bool Neighbors(Frame f, double maximumRadius)
    {
        double separation = 0;
        foreach (var batch in f.Batches)
        {
            if (batch.Cohesion > 0)
                separation = Math.Max(separation, batch.Separation);
        }

        // maximumRadius already includes the longest grain aspect ratio.
        float cellSize = (float)(maximumRadius * 2 * (1 + separation));
        if (!float.IsFinite(cellSize) || cellSize <= 0)
        {
            f.Error = "Granular contact search has an invalid grain size.";
            f.Pairs = Array.Empty<int>();
            return false;
        }
        var grid = f.Grid; grid.Clear();
        if (f.Cells.Length != f.Positions.Length) f.Cells = new Vector3I[f.Positions.Length];
        if (f.Next.Length != f.Positions.Length) f.Next = new int[f.Positions.Length];
        var cells = f.Cells;
        var next = f.Next;
        for (int i = f.Positions.Length - 1; i >= 0; i--)
        {
            if (f.Active.Length == f.Positions.Length && !f.Active[i]) continue;
            var point = f.Positions[i];
            double x = Math.Floor((double)point.X / cellSize), y = Math.Floor((double)point.Y / cellSize), z = Math.Floor((double)point.Z / cellSize);
            if (!point.IsFinite() || !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z) ||
                x <= int.MinValue || x >= int.MaxValue || y <= int.MinValue || y >= int.MaxValue || z <= int.MinValue || z >= int.MaxValue)
            {
                f.Error = "Granular contact search encountered an invalid or out-of-range position.";
                f.Pairs = Array.Empty<int>();
                return false;
            }
            var cell = new Vector3I((int)x, (int)y, (int)z);
            cells[i] = cell;
            next[i] = grid.GetValueOrDefault(cell, -1);
            grid[cell] = i;
        }
        var pairs = f.PairBuffer; pairs.Clear();
        for (int i = 0; i < f.Positions.Length; i++)
        {
            if (f.Active.Length == f.Positions.Length && !f.Active[i]) continue;
            var a = f.Batches[f.Owners[i]];
            for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
            for (int z = -1; z <= 1; z++)
            {
                if (!grid.TryGetValue(cells[i] + new Vector3I(x, y, z), out int head))
                    continue;
                for (int j = head; j >= 0; j = next[j])
                {
                    if (j <= i)
                        continue;
                    f.Checks++;
                    if (f.Checks > 20_000_000)
                    {
                        f.Error = "Granular neighbor search exceeded its work budget. Reduce grain density or increase source spacing.";
                        f.Pairs = pairs.ToArray();
                        return false;
                    }
                    var b = f.Batches[f.Owners[j]];
                    if (!a.Collision || !b.Collision || (a.Layer & b.Mask) == 0 || (b.Layer & a.Mask) == 0)
                        continue;
                    double range = (f.Radii[i] * a.Aspect + f.Radii[j] * b.Aspect) * (1 + separation);
                    if (f.Positions[i].DistanceSquaredTo(f.Positions[j]) > range * range)
                        continue;
                    if (pairs.Count >= 2_000_000)
                    {
                        f.Error = "Excessive grain overlap exceeds the contact budget. Increase source spacing; no grains were discarded.";
                        f.Pairs = pairs.ToArray();
                        return false;
                    }
                    pairs.Add(i);
                    pairs.Add(j);
                }
            }
        }
        if (f.Pairs.Length != pairs.Count) f.Pairs = new int[pairs.Count];
        pairs.CopyTo(f.Pairs);
        return true;
    }
    private static void Contact(Frame f,int pair,int iterations,int substeps,bool countContact)
    {
        int i=f.Pairs[pair*2],j=f.Pairs[pair*2+1];double w=f.Inverse[i]+f.Inverse[j];if(w<=0)return;var a=f.Batches[f.Owners[i]];var b=f.Batches[f.Owners[j]];double stepA=a.Step*ActivePortion(f,i),stepB=b.Step*ActivePortion(f,j);double h=Math.Max(.000001,Math.Min(a.Moving?stepA:stepB,b.Moving?stepB:stepA)/substeps);var delta=SpineDelta(f,i,j,f.Positions,out var offsetI,out var offsetJ);double distance=delta.Length();var normal=ContactNormal(f,i,j,delta,distance);double rest=f.Radii[i]+f.Radii[j],penetration=rest-distance;
        if (penetration > 0 && countContact == false)
        {
            TryDislodge(f, i, j, normal, penetration, h);
            TryDislodge(f, j, i, -normal, penetration, h);
            w = f.Inverse[i] + f.Inverse[j];
        }
        double initialOverlap=rest-SpineDelta(f,i,j,f.Previous,out _,out _).Length();if(f.Lambdas[pair]==0&&initialOverlap>rest*.05){var repair=normal*(float)(initialOverlap/w);f.Previous[i]+=repair*f.Inverse[i];f.Previous[j]-=repair*f.Inverse[j];}if(distance<rest*.9){var hardLimit=normal*(float)((rest*.9-distance)/w);f.Positions[i]+=hardLimit*f.Inverse[i];f.Positions[j]-=hardLimit*f.Inverse[j];penetration=rest*.1;}if(penetration>0||f.Lambdas[pair]>0){double packing=Math.Sqrt(a.Packing*b.Packing),compliance=Math.Pow(1-packing,2)*.05/(h*h),change=(penetration-compliance*f.Lambdas[pair])/(w+compliance);change=Math.Max(-f.Lambdas[pair],change);f.Lambdas[pair]+=(float)change;f.Positions[i]+=normal*(float)(change*f.Inverse[i]);f.Positions[j]-=normal*(float)(change*f.Inverse[j]);if(countContact)
        {
            var armI=offsetI-normal*f.Radii[i];
            var armJ=offsetJ+normal*f.Radii[j];
            ApplyGrainFriction(f,i,j,normal,armI,armJ,f.Lambdas[pair],w,h,a,b);
            ApplyContactRotation(f,i,armI,normal,f.Lambdas[pair],h);
            ApplyContactRotation(f,j,armJ,-normal,f.Lambdas[pair],h);
        }if(countContact&&distance<rest*1.03){f.Contacts[i]++;f.Contacts[j]++;RecordDepositedSupport(f,i,j,normal,offsetJ);RecordDepositedSupport(f,j,i,-normal,offsetI);}}
        if(a.Cohesion<=0||b.Cohesion<=0)return;double strength=Math.Sqrt(a.Cohesion*b.Cohesion);string key=a.Ids[f.Slots[i]]+"|"+b.Id+"|"+b.Ids[f.Slots[j]];var bonds=a.Bonds;if(strength<=0||distance>rest*(1+Math.Min(a.Separation,b.Separation))){bonds.Remove(key);return;}if(!bonds.ContainsKey(key)&&distance<=rest*1.1){if(bonds.Count>=65536){f.Error="Cohesive contact storage limit reached. Reduce grain count or cohesion range; grain identities are preserved.";return;}bonds[key]=new Settings{["a"]=a.Ids[f.Slots[i]],["actor"]=b.Row["id"],["b"]=b.Ids[f.Slots[j]],["rest"]=rest};}if(bonds.ContainsKey(key)&&distance>rest){double compact=1+.25*Math.Min(a.Compaction[f.Slots[i]],b.Compaction[f.Slots[j]]);var correction=normal*(float)Math.Min((distance-rest)/w,strength*compact*h*h/iterations);f.Positions[i]-=correction*f.Inverse[i];f.Positions[j]+=correction*f.Inverse[j];}
    }

    private static void RecordDepositedSupport(Frame frame, int grain, int supportingGrain, Vector3 normal, Vector3 supportOffset)
    {
        var owner = frame.Batches[frame.Owners[grain]];
        var supporting = frame.Batches[frame.Owners[supportingGrain]];
        int grainSlot = frame.Slots[grain], supportingSlot = frame.Slots[supportingGrain];
        if (frame.Inverse[grain] <= 0 || supporting.Phase.Length <= supportingSlot || supporting.Phase[supportingSlot] != 1) return;
        var deposits = Get(supporting.State, "powder_deposits", new Settings()).AsGodotDictionary();
        if (!deposits.TryGetValue(supporting.Ids[supportingSlot], out var entry)) return;
        var deposit = entry.AsGodotDictionary();
        if (!deposit.ContainsKey("actor")) return;
        var supports = owner.State["powder_supports"].AsGodotDictionary();
        int id = owner.Ids[grainSlot];
        var gravity = -owner.Row["gravity"].AsVector3();
        if (supports.TryGetValue(id, out var current) && current.AsGodotDictionary()["normal"].AsVector3().Dot(gravity) > normal.Dot(gravity)) return;
        double ownerSpeed = Get(owner.Row, "clip_speed", 1).AsDouble();
        double supportingSpeed = Get(supporting.Row, "clip_speed", 1).AsDouble();
        if (!double.IsFinite(ownerSpeed) || ownerSpeed <= 0 || !double.IsFinite(supportingSpeed) || supportingSpeed < 0) return;
        var supportVelocity = frame.Velocities[supportingGrain] * (float)(supportingSpeed / ownerSpeed);
        if (!supportVelocity.IsFinite()) return;
        var hit = new Settings
        {
            ["actor"] = deposit["actor"], ["proxy"] = Get(deposit, "proxy", ""),
            ["normal"] = normal, ["point"] = frame.Positions[supportingGrain] + supportOffset + normal * frame.Radii[supportingGrain],
            ["velocity"] = supportVelocity,
            ["powder_support_actor"] = supporting.Id, ["powder_support_id"] = supporting.Ids[supportingSlot]
        };
        if (deposit.TryGetValue("surface_local", out var surface)) hit["surface_local"] = surface;
        if (deposit.TryGetValue("surface_normal_local", out var surfaceNormal)) hit["surface_normal_local"] = surfaceNormal;
        supports[id] = hit;
    }
    private static void VelocityContact(Frame f, int pair, Vector3[] incoming, Vector3[]? incomingSpins = null)
    {
        int i = f.Pairs[pair * 2], j = f.Pairs[pair * 2 + 1];
        double inverse = f.Inverse[i] + f.Inverse[j];
        if (inverse <= 0) return;
        var delta = SpineDelta(f, i, j, f.Positions, out var offsetI, out var offsetJ);
        if (delta.LengthSquared() > Math.Pow((f.Radii[i] + f.Radii[j]) * 1.04, 2)) return;
        var normal = ContactNormal(f, i, j, delta, delta.Length());
        var armI = offsetI - normal * f.Radii[i];
        var armJ = offsetJ + normal * f.Radii[j];
        var relative = f.Velocities[i] + AngularSurfaceVelocity(f, i, armI) -
            f.Velocities[j] - AngularSurfaceVelocity(f, j, armJ);
        double speed = relative.Dot(normal);
        var a = f.Batches[f.Owners[i]];
        var b = f.Batches[f.Owners[j]];
        var before = incoming[i] - incoming[j];
        if (incomingSpins != null)
            before += incomingSpins[i].Cross(armI) - incomingSpins[j].Cross(armJ);
        double impact = before.Dot(normal);
        double restitution = impact < -.3 ? Math.Sqrt(a.Restitution * b.Restitution) : 0;
        double damping = Math.Max(a.ContactDamping, b.ContactDamping);
        double target = Math.Max(0, -impact * restitution);
        double change = restitution > 0 ? Math.Max(0, target - speed) : Math.Max(0, -speed * damping);
        // Position projection can manufacture separating speed in a compressed
        // stack. Remove only the excess caused by this actual contact, not
        // authored separation or the physically requested rebound.
        if (f.Lambdas[pair] > 0 && speed > Math.Max(target, Math.Max(0, impact)))
            change = (Math.Max(target, Math.Max(0, impact)) - speed) * damping;
        double effective = inverse + RotationalInverseMass(f, i, armI, normal) +
            RotationalInverseMass(f, j, armJ, normal);
        if (!double.IsFinite(effective) || effective <= 0 || !double.IsFinite(change) || Math.Abs(change) <= 1e-10) return;
        var impulse = normal * (float)(change / effective);
        var dvI = impulse * f.Inverse[i];
        var dvJ = -impulse * f.Inverse[j];
        f.Velocities[i] += dvI;
        f.Velocities[j] += dvJ;
        ApplyTangentialTorque(f, i, armI, dvI);
        ApplyTangentialTorque(f, j, armJ, dvJ);
    }
    private static void Prune(Frame f)
    {
        if (!f.Batches.Any(batch => batch.Bonds.Count > 0))
            return;
        var lookup = new Dictionary<(string Batch, int Grain), int>();
        for (int i = 0; i < f.Positions.Length; i++)
        {
            var batch = f.Batches[f.Owners[i]];
            lookup[(batch.Id, batch.Ids[f.Slots[i]])] = i;
        }
        foreach (var batch in f.Batches)
        {
            var bonds = batch.Bonds;
            if (batch.Cohesion <= 0)
            {
                bonds.Clear();
                continue;
            }
            foreach (var key in bonds.Keys.ToArray())
            {
                var bond = bonds[key].AsGodotDictionary();
                if (!lookup.TryGetValue((batch.Id, bond["a"].AsInt32()), out int a)
                    || !lookup.TryGetValue((bond["actor"].AsString(), bond["b"].AsInt32()), out int b))
                {
                    bonds.Remove(key);
                    continue;
                }
                var other = f.Batches[f.Owners[b]];
                double limit = Math.Min(batch.Separation, other.Separation);
                if (other.Cohesion <= 0 || SpineDelta(f, a, b, f.Positions, out _, out _).Length() > bond["rest"].AsDouble() * (1 + limit))
                    bonds.Remove(key);
            }
        }
    }
}
