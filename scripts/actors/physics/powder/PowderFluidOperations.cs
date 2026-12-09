using Godot;
using System;
using System.Collections.Generic;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class PowderFluidOperations:RefCounted
{
    private readonly PhysicsSettingsOperations _settings=new();private readonly FluidBridgeOperations _fluid=new();private readonly FluidSolverOperations _solver=new();
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;private static Vector3I Cell(Vector3 point,double h){var c=(point/(float)h).Floor();return new Vector3I((int)c.X,(int)c.Y,(int)c.Z);}
    internal sealed class Fluid{internal Settings Row,State,Values,Grid;internal Vector3[] Points,Velocities;internal float[] Masses;internal double[] Births;internal double Time,H,Speed;internal bool Moving;internal readonly List<int> Neighbors = new(); internal float[] Weights = Array.Empty<float>(); internal Fluid(Settings row){Row=row;State=row["state"].AsGodotDictionary();Values=row["values"].AsGodotDictionary();Grid=row["grid"].AsGodotDictionary();H=row["h"].AsDouble();Speed=row["speed"].AsDouble();Moving=row["moving"].AsBool();Points=State["points"].AsVector3Array();Velocities=State["velocities"].AsVector3Array();Masses=State["fluid_masses"].AsFloat32Array();Births=Get(State,"fluid_birth_times",Array.Empty<double>()).AsFloat64Array();Time=Get(State,"fluid_time",double.NaN).AsDouble();}internal void Commit(){State["points"]=Points;State["velocities"]=Velocities;}}
    public GArray fluids(KiwiTimelinePhysics controller,Settings batch,double time){var result=new GArray();var prototypes=controller.prototypes;var states=controller.states;var config=batch["config"].AsGodotDictionary();foreach(var id in prototypes.Keys){if(!states.TryGetValue(id,out var stateValue))continue;var state=stateValue.AsGodotDictionary();if(Get(state,"type",0).AsInt32()!=6||!Get(state,"active",false).AsBool()||!Get(state,"initialized",false).AsBool())continue;var points=Get(state,"points",Array.Empty<Vector3>()).AsVector3Array();if(points.Length==0)continue;var actor=prototypes[id].AsGodotDictionary()["actor"].As<ActorData>();var settings=_settings.sample(actor,controller._local(actor,time));if(!config["collision"].AsBool()||!settings["collision"].AsBool()||(config["mask"].AsInt32()&settings["layer"].AsInt32())==0||(settings["mask"].AsInt32()&config["layer"].AsInt32())==0)continue;var values=_fluid.values(controller,id.AsString(),time);double h=values["spacing"].AsDouble()*2.05;var speeds=Get(state,"velocities",Array.Empty<Vector3>()).AsVector3Array();var masses=Get(state,"fluid_masses",Array.Empty<float>()).AsFloat32Array();if(!double.IsFinite(h)||h<=0||speeds.Length!=points.Length||masses.Length!=points.Length)continue;var grid=new Settings();for(int i=0;i<points.Length;i++){if(!points[i].IsFinite()||!speeds[i].IsFinite()||!float.IsFinite(masses[i])||masses[i]<=0)continue;var cell=Cell(points[i],h);if(!grid.ContainsKey(cell))grid[cell]=new GArray();grid[cell].AsGodotArray().Add(i);}result.Add(new Settings{["id"]=id,["state"]=state,["values"]=values,["grid"]=grid,["h"]=h,["moving"]=settings["mode"].AsInt32() is 1 or 2,["speed"]=prototypes[id].AsGodotDictionary()["clip"].As<ActorClip>().playback_speed});}return result;}
    // Reuse the same candidate list for every grain. For contacts use the
    // actual capsule AABB, including its endcaps, instead of the center kernel.
    private static void CollectNear(Fluid fluid, Vector3 point, Vector3 spine, double reach)
    {
        var result = fluid.Neighbors;
        result.Clear();
        if (!point.IsFinite() || !spine.IsFinite() || !double.IsFinite(reach) || reach <= 0 ||
            !double.IsFinite(fluid.H) || fluid.H <= 0 || reach > float.MaxValue) return;
        Vector3 extent = spine.Abs() + Vector3.One * (float)reach;
        Vector3 minimum = (point - extent) / (float)fluid.H;
        Vector3 maximum = (point + extent) / (float)fluid.H;
        if (!minimum.IsFinite() || !maximum.IsFinite() ||
            minimum.X <= int.MinValue || minimum.Y <= int.MinValue || minimum.Z <= int.MinValue ||
            maximum.X >= int.MaxValue || maximum.Y >= int.MaxValue || maximum.Z >= int.MaxValue) return;
        var lower = new Vector3I((int)Math.Floor(minimum.X), (int)Math.Floor(minimum.Y), (int)Math.Floor(minimum.Z));
        var upper = new Vector3I((int)Math.Floor(maximum.X), (int)Math.Floor(maximum.Y), (int)Math.Floor(maximum.Z));
        double cellCount = ((double)upper.X - lower.X + 1) * ((double)upper.Y - lower.Y + 1) * ((double)upper.Z - lower.Z + 1);
        double reachSquared = reach * reach;
        void Consider(int i)
        {
            if ((uint)i >= (uint)fluid.Points.Length || !fluid.Points[i].IsFinite() ||
                !fluid.Velocities[i].IsFinite() || !float.IsFinite(fluid.Masses[i]) || fluid.Masses[i] <= 0) return;
            var closest = PowderGrainContactShape.ClosestPoint(point, spine, fluid.Points[i]);
            if (closest.DistanceSquaredTo(fluid.Points[i]) < reachSquared) result.Add(i);
        }
        // Very large grains must not generate millions of empty grid probes.
        if (cellCount > Math.Max(27, fluid.Grid.Count * 2.0))
        {
            for (int i = 0; i < fluid.Points.Length; i++) Consider(i);
            return;
        }
        for (int x = lower.X; x <= upper.X; x++)
        for (int y = lower.Y; y <= upper.Y; y++)
        for (int z = lower.Z; z <= upper.Z; z++)
            if (fluid.Grid.TryGetValue(new Vector3I(x, y, z), out var values))
            {
                using var items = values.AsGodotArray();
                foreach (var item in items) Consider(item.AsInt32());
            }
    }

    internal static int[] Near(Fluid fluid, Vector3 point)
    {
        CollectNear(fluid, point, Vector3.Zero, fluid.H);
        return fluid.Neighbors.ToArray();
    }

    private static Vector3 GrainAxis(Vector4[] rotations, int index) =>
        index < rotations.Length ? PowderAngularMotion.Orientation(rotations[index]) * Vector3.Up : Vector3.Up;

    internal bool SampleFlow(Fluid fluid, Vector3 point, double grainStep, double grainSpeed, out Vector3 flow, out double occupancy)
    {
        flow = Vector3.Zero;
        occupancy = 0;
        double density = fluid.Values["fluid_density"].AsDouble();
        if (!double.IsFinite(density) || density <= 0 || !double.IsFinite(grainStep) || grainStep <= 0 ||
            !double.IsFinite(grainSpeed) || grainSpeed <= 0 || !double.IsFinite(fluid.Speed) || fluid.Speed <= 0) return false;
        double fluidStep = grainStep * fluid.Speed / grainSpeed;
        if (!double.IsFinite(fluidStep) || fluidStep <= 0) return false;
        CollectNear(fluid, point, Vector3.Zero, fluid.H);
        foreach (int index in fluid.Neighbors)
        {
            double active = index < fluid.Births.Length && double.IsFinite(fluid.Births[index]) && double.IsFinite(fluid.Time)
                ? Math.Clamp((fluid.Time - fluid.Births[index]) / fluidStep, 0, 1) : 1;
            double weight = _solver.kernel(point.DistanceSquaredTo(fluid.Points[index]), fluid.H) * fluid.Masses[index] / density * active;
            if (!double.IsFinite(weight) || weight <= 0) continue;
            occupancy += weight;
            flow += fluid.Velocities[index] * (float)(weight * fluid.Speed / grainSpeed);
        }
        if (occupancy <= 1e-6) return false;
        flow /= (float)occupancy;
        occupancy = Math.Clamp(occupancy, 0, 1);
        return flow.IsFinite();
    }
    public int[] near(Settings fluid,Vector3 point){double h=fluid["h"].AsDouble();if(!point.IsFinite()||!double.IsFinite(h)||h<=0)return Array.Empty<int>();var cell=Cell(point,h);var grid=fluid["grid"].AsGodotDictionary();var points=fluid["state"].AsGodotDictionary()["points"].AsVector3Array();var result=new List<int>();for(int x=-1;x<=1;x++)for(int y=-1;y<=1;y++)for(int z=-1;z<=1;z++)if(grid.TryGetValue(cell+new Vector3I(x,y,z),out var items))foreach(var value in items.AsGodotArray()){int i=value.AsInt32();if(point.DistanceSquaredTo(points[i])<h*h)result.Add(i);}return result.ToArray();}
    public void forces(KiwiTimelinePhysics controller,GArray batches,double time)
    {
        foreach(var value in batches){var batch=value.AsGodotDictionary();var settings=batch["settings"].AsGodotDictionary();double strength=settings["fluid_strength"].AsDouble();if(!batch["moving"].AsBool()||strength<=0)continue;var state=batch["state"].AsGodotDictionary();double dt=batch["h"].AsDouble(),grainSpeed=controller.prototypes[batch["id"]].AsGodotDictionary()["clip"].As<ActorClip>().playback_speed;var points=state["points"].AsVector3Array();var velocities=state["velocities"].AsVector3Array();var phase=Get(state,"powder_phase",Array.Empty<byte>()).AsByteArray();var radii=state["powder_radii"].AsFloat32Array();var masses=state["powder_masses"].AsFloat32Array();var sleep=state["powder_sleep"].AsFloat32Array();var birthTimes=Get(state,"powder_birth_times",Array.Empty<double>()).AsFloat64Array();double endTime=Get(state,"powder_time",double.NaN).AsDouble();if(!double.IsFinite(dt)||dt<=0||!double.IsFinite(grainSpeed)||grainSpeed<=0)continue;if(velocities.Length!=points.Length||radii.Length!=points.Length||masses.Length!=points.Length||sleep.Length!=points.Length||(phase.Length!=0&&phase.Length!=points.Length))continue;float aspect=PowderGrainContactShape.Aspect(settings);var rotations=aspect>1?PowderAngularMotion.ReadOrientations(state,points.Length):Array.Empty<Vector4>();foreach(var row in fluids(controller,batch,time)){var fluid=new Fluid(row.AsGodotDictionary());if(!double.IsFinite(fluid.Speed)||fluid.Speed<=0||!double.IsFinite(fluid.Speed/grainSpeed)||!double.IsFinite(grainSpeed/fluid.Speed)||fluid.Speed/grainSpeed>float.MaxValue||grainSpeed/fluid.Speed>float.MaxValue)continue;for(int i=0;i<points.Length;i++){if((phase.Length>0&&phase[i]==1)||!velocities[i].IsFinite()||!float.IsFinite(radii[i])||radii[i]<=0)continue;double grainDt=i<birthTimes.Length&&double.IsFinite(birthTimes[i])&&double.IsFinite(endTime)?Math.Clamp(endTime-birthTimes[i],0,dt):dt;if(!(grainDt>0))continue;CollectNear(fluid,points[i],Vector3.Zero,fluid.H);var neighbors=fluid.Neighbors;if(fluid.Weights.Length<neighbors.Count)Array.Resize(ref fluid.Weights,neighbors.Count);var weights=fluid.Weights;Array.Clear(weights,0,neighbors.Count);double total=0;var velocity=Vector3.Zero;for(int k=0;k<neighbors.Count;k++){int j=neighbors[k];double density=fluid.Values["fluid_density"].AsDouble();if(!double.IsFinite(density)||density<=0)continue;double fluidDt=dt*fluid.Speed/grainSpeed;double active=j<fluid.Births.Length&&double.IsFinite(fluid.Births[j])&&double.IsFinite(fluid.Time)&&double.IsFinite(fluidDt)&&fluidDt>0?Math.Clamp((fluid.Time-fluid.Births[j])/fluidDt,0,1):1;double weight=_solver.kernel(points[i].DistanceSquaredTo(fluid.Points[j]),fluid.H)*fluid.Masses[j]/density*active;double weightedSpeed=weight*fluid.Speed/grainSpeed;if(!double.IsFinite(weight)||weight<=0||weight>float.MaxValue||!double.IsFinite(weightedSpeed)||weightedSpeed>float.MaxValue)continue;weights[k]=(float)weight;total+=weight;velocity+=fluid.Velocities[j]*(float)weightedSpeed;}if(!double.IsFinite(total)||total<=.000001||total>float.MaxValue||!velocity.IsFinite())continue;velocity/=(float)total;double radius=radii[i],mass=masses[i],volume=PowderGrainContactShape.Volume(radius,aspect),occupancy=Math.Clamp(total,0,1);if(!double.IsFinite(mass)||mass<=0||!double.IsFinite(volume)||volume<=0)continue;var relative=velocity-velocities[i];double drag=.5*fluid.Values["fluid_density"].AsDouble()*.47*PowderGrainContactShape.ProjectedArea(radius,aspect,GrainAxis(rotations,i),relative)/mass*relative.Length()*occupancy*strength;var change=relative*(float)(1-Math.Exp(-drag*grainDt));change-=batch["gravity"].AsVector3()*(float)(settings["gravity_scale"].AsDouble()*fluid.Values["fluid_density"].AsDouble()*volume/mass*occupancy*strength*grainDt);if(!change.IsFinite()||!(velocities[i]+change).IsFinite())continue;velocities[i]+=change;sleep[i]=0;if(fluid.Moving)for(int k=0;k<neighbors.Count;k++){int j=neighbors[k];var reaction=change*(float)(mass/Math.Max(.000001,fluid.Masses[j])*weights[k]/total*grainSpeed/fluid.Speed);var next=fluid.Velocities[j]-reaction;if(reaction.IsFinite()&&next.IsFinite())fluid.Velocities[j]=next;}}fluid.Commit();}state["velocities"]=velocities;state["powder_sleep"]=sleep;}
    }
    public void contacts(KiwiTimelinePhysics controller,GArray batches,double time)
    {
        foreach(var value in batches){var batch=value.AsGodotDictionary();var settings=batch["settings"].AsGodotDictionary();if(!batch["moving"].AsBool()||settings["fluid_strength"].AsDouble()<=0)continue;var state=batch["state"].AsGodotDictionary();double h=batch["h"].AsDouble(),grainSpeed=controller.prototypes[batch["id"]].AsGodotDictionary()["clip"].As<ActorClip>().playback_speed;var points=state["points"].AsVector3Array();var velocities=state["velocities"].AsVector3Array();var phase=Get(state,"powder_phase",Array.Empty<byte>()).AsByteArray();var radii=state["powder_radii"].AsFloat32Array();var masses=state["powder_masses"].AsFloat32Array();var grainBirths=Get(state,"powder_birth_times",Array.Empty<double>()).AsFloat64Array();double grainTime=Get(state,"powder_time",double.NaN).AsDouble();if(!double.IsFinite(h)||h<=0||!double.IsFinite(grainSpeed)||grainSpeed<=0||velocities.Length!=points.Length||radii.Length!=points.Length||masses.Length!=points.Length||(phase.Length!=0&&phase.Length!=points.Length))continue;float aspect=PowderGrainContactShape.Aspect(settings);var rotations=aspect>1?PowderAngularMotion.ReadOrientations(state,points.Length):Array.Empty<Vector4>();var spins=aspect>1?PowderAngularMotion.ReadSpins(state,points.Length):Array.Empty<Vector3>();foreach(var row in fluids(controller,batch,time)){var fluid=new Fluid(row.AsGodotDictionary());if(!double.IsFinite(fluid.Speed)||fluid.Speed<=0||!double.IsFinite(fluid.Speed/grainSpeed)||!double.IsFinite(grainSpeed/fluid.Speed)||fluid.Speed/grainSpeed>float.MaxValue||grainSpeed/fluid.Speed>float.MaxValue)continue;var oldGrains=(Vector3[])points.Clone();var oldFluid=(Vector3[])fluid.Points.Clone();var touched=new HashSet<int>();double fluidRadius=fluid.Values["spacing"].AsDouble()*.32;for(int i=0;i<points.Length;i++){if(!float.IsFinite(radii[i])||radii[i]<=0||!float.IsFinite(masses[i])||masses[i]<=0||!velocities[i].IsFinite())continue;var spine=GrainAxis(rotations,i)*((aspect-1)*radii[i]);CollectNear(fluid,points[i],spine,radii[i]+fluidRadius);foreach(int j in fluid.Neighbors){double grainAge=i<grainBirths.Length&&double.IsFinite(grainBirths[i])&&double.IsFinite(grainTime)?Math.Clamp(grainTime-grainBirths[i],0,h):h;double liquidAge=j<fluid.Births.Length&&double.IsFinite(fluid.Births[j])&&double.IsFinite(fluid.Time)?Math.Clamp((fluid.Time-fluid.Births[j])*grainSpeed/fluid.Speed,0,h):h;double overlap=Math.Min(grainAge,liquidAge);if(!(overlap>1e-8))continue;var contactPoint=PowderGrainContactShape.ClosestPoint(points[i],spine,fluid.Points[j]);var delta=contactPoint-fluid.Points[j];double distance=delta.Length(),rest=radii[i]+fluidRadius;if(distance>=rest)continue;var normal=delta/(float)Math.Max(.000001,distance);if(distance<.000001)normal=Vector3.Up;bool attached=phase.Length>0&&phase[i]==1;double a=attached?0:1/Math.Max(1e-9,masses[i]),b=fluid.Moving?1/Math.Max(1e-9,fluid.Masses[j]):0;if(a+b<=0)continue;var correction=normal*(float)(Math.Min((rest-distance)*Math.Clamp(settings["fluid_strength"].AsDouble(),0,1),radii[i]*.2)*(overlap/h)/(a+b));var grainDelta=correction*(float)a;var fluidDelta=-correction*(float)b;var nextGrainPoint=points[i]+grainDelta;var nextGrainVelocity=velocities[i]+grainDelta/(float)overlap;var nextFluidPoint=fluid.Points[j]+fluidDelta;var nextFluidVelocity=fluid.Velocities[j]+fluidDelta*(float)((grainSpeed/fluid.Speed)/overlap);if(!nextGrainPoint.IsFinite()||!nextGrainVelocity.IsFinite()||(fluid.Moving&&(!nextFluidPoint.IsFinite()||!nextFluidVelocity.IsFinite())))continue;if(aspect>1&&!attached){var arm=contactPoint-points[i]-normal*radii[i];var torque=arm.Cross(grainDelta/(float)overlap);var angular=PowderGrainContactShape.AngularResponse(radii[i],aspect,GrainAxis(rotations,i),torque);if(angular.IsFinite())spins[i]=(spins[i]+angular).LimitLength(360);}points[i]=nextGrainPoint;velocities[i]=nextGrainVelocity;if(fluid.Moving){fluid.Points[j]=nextFluidPoint;fluid.Velocities[j]=nextFluidVelocity;touched.Add(j);}}}
            var world=controller.world;if(world.space.IsValid){var config=batch["config"].AsGodotDictionary();for(int i=0;i<points.Length;i++){if(points[i]==oldGrains[i])continue;var position=points[i];var spine=GrainAxis(rotations,i)*((aspect-1)*radii[i]);int intervals=aspect>1?2*(int)Math.Ceiling(2*(aspect-1)):0;using var exclusions=new GArray();for(int sample=0;sample<=intervals;sample++){var offset=intervals==0?Vector3.Zero:spine*(2f*sample/intervals-1);using var safe=world.point_motion(batch["id"].AsString(),oldGrains[i]+offset,position+offset,radii[i],config["layer"].AsInt32(),config["mask"].AsInt32(),exclusions);position=safe["position"].AsVector3()-offset;}var correctedVelocity=velocities[i]+(position-points[i])/(float)h;if(position.IsFinite()&&correctedVelocity.IsFinite()){velocities[i]=correctedVelocity;points[i]=position;}}foreach(int j in touched){var actor=controller.prototypes[fluid.Row["id"]].AsGodotDictionary()["actor"].As<ActorData>();var fluidConfig=_settings.sample(actor,controller._local(actor,time));var safe=world.point_motion(fluid.Row["id"].AsString(),oldFluid[j],fluid.Points[j],fluidRadius,fluidConfig["layer"].AsInt32(),fluidConfig["mask"].AsInt32(),new GArray());var position=safe["position"].AsVector3();var correctedVelocity=fluid.Velocities[j]+(position-fluid.Points[j])*(float)((grainSpeed/fluid.Speed)/h);if(position.IsFinite()&&correctedVelocity.IsFinite()){fluid.Velocities[j]=correctedVelocity;fluid.Points[j]=position;}}}for(int i=0;i<velocities.Length;i++)velocities[i]=velocities[i].LimitLength(settings["max_speed"].AsSingle());foreach(int j in touched)fluid.Velocities[j]=fluid.Velocities[j].LimitLength(fluid.Values["fluid_max_speed"].AsSingle());fluid.Commit();}state["points"]=points;state["velocities"]=velocities;if(aspect>1)state[PowderAngularMotion.Spins]=spins;}
    }
}
