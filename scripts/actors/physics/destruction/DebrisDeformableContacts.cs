using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;

// Shared timeline particle states, not extra rigid bodies or an independent
// simulation. Debris uses a conservative moving sphere proxy against the
// existing cloth triangles / particle points. The native hull remains in use
// for rigid contacts. The reaction is distributed by barycentric weights.
internal sealed class DebrisDeformableContacts
{
    internal sealed class Body
    {
        internal string Id="";
        internal Vector3[] Points=Array.Empty<Vector3>(),Velocities=Array.Empty<Vector3>();
        internal int[] Faces=Array.Empty<int>();
        internal HashSet<int> Pins=new();
        internal Aabb Bounds;
        internal float InverseMass,Radius,Speed=1;
        internal int Layer,Mask;
        internal bool Character,Changed;
    }
    internal readonly record struct Contact(Body Body,int A,int B,int C,Vector3 Weights,
        Vector3 Point,Vector3 Normal,float Fraction,float Ratio)
    {
        private float Inv(int index)=>Body.Pins.Contains(index)?0:Body.InverseMass;
        internal float InverseMass=>Inv(A)*Weights.X*Weights.X+Inv(B)*Weights.Y*Weights.Y+Inv(C)*Weights.Z*Weights.Z;
        internal Vector3 Velocity=>(Body.Velocities[A]*Weights.X+Body.Velocities[B]*Weights.Y+Body.Velocities[C]*Weights.Z)*Ratio;
        internal void Apply(Vector3 impulse)
        {
            if(Body.InverseMass<=0||!impulse.IsFinite()||!float.IsFinite(Ratio)||Ratio<=0)return;
            var body=Body;float ratio=Ratio;
            ApplyPoint(A,Weights.X);ApplyPoint(B,Weights.Y);ApplyPoint(C,Weights.Z);
            void ApplyPoint(int point,float weight)
            {
                if(weight<=0||body.Pins.Contains(point))return;
                var velocity=(body.Velocities[point]+impulse*(body.InverseMass*weight/ratio)).LimitLength(100);
                if(!velocity.IsFinite())return;
                body.Velocities[point]=velocity;body.Changed=true;
            }
        }
    }

    private readonly List<Body> _bodies=new();
    private readonly KiwiTimelinePhysics _physics;

    internal DebrisDeformableContacts(KiwiTimelinePhysics physics,double time,double dt,bool deformables,bool characters)
    {
        _physics=physics;
        if(!deformables&&!characters)return;
        int pointBudget=4096,characterBudget=256;
        if(deformables)foreach(var entry in physics.states)
        {
            if(pointBudget<=0)break;
            string id=entry.Key.AsString();
            var state=entry.Value.AsGodotDictionary();
            int type=state.GetValueOrDefault("type",-1).AsInt32();
            if(type is not (1 or 4 or 5)||!state.GetValueOrDefault("active",false).AsBool()||
                !state.GetValueOrDefault("initialized",false).AsBool()||!physics.prototypes.ContainsKey(id))continue;
            var prototype=physics.prototypes[id].AsGodotDictionary();
            var actor=prototype["actor"].As<ActorData>();double local=physics._local(actor,time);
            using var config=KiwiPhysicsSettings.sample(actor,local);
            if(!config["collision"].AsBool()||!prototype.ContainsKey("graph"))continue;
            var points=state["points"].AsVector3Array();var velocities=state["velocities"].AsVector3Array();
            if(points.Length==0||points.Length!=velocities.Length||points.Length>pointBudget)continue;
            double speed=prototype["clip"].As<ActorClip>().playback_speed;
            if(!double.IsFinite(speed)||speed<=0||speed>1000)continue;
            var graph=prototype["graph"].AsGodotDictionary();
            int[] faces=graph.GetValueOrDefault("contact_faces",Array.Empty<int>()).AsInt32Array();
            if(faces.Length>ClothSurfaceCollision.FaceLimit*3)faces=Array.Empty<int>();
            float radius=Math.Clamp(type==4?config.GetValueOrDefault("cloth_thickness",.04).AsSingle():
                type==5?config.GetValueOrDefault("rope_radius",.06).AsSingle():config["radius"].AsSingle(),.002f,1);
            double end=config["end"].AsDouble();
            bool live=(config["mode"].AsInt32() is 1 or 2||physics.is_baking(id))&&(end<0||local<end);
            float mass=config["mass"].AsSingle();
            if(!float.IsFinite(mass)||mass<=0||!float.IsFinite(radius))continue;
            var body=new Body{Id=id,Points=points,Velocities=velocities,Faces=faces,Radius=radius,Speed=(float)speed,
                Layer=config["layer"].AsInt32(),Mask=config["mask"].AsInt32(),InverseMass=live?points.Length/Math.Max(.001f,mass):0};
            if(live)
            {
                using var pins=physics._pin_positions(id,state,config,time);
                foreach(var pin in pins.Keys)body.Pins.Add(pin.AsInt32());
            }
            if(!Bounds(body))continue;
            _bodies.Add(body);pointBudget-=points.Length;
        }
        if(characters&&physics._model is ActorTimeline model)
        {
            foreach(var actor in model.actors)
            {
                if(characterBudget<=0)break;
                var bones=actor.values.GetValueOrDefault("rig_bones",new Godot.Collections.Array()).AsGodotArray();
                if(bones.Count==0)continue;
                var clip=model.clip_for_actor_id(actor.id);
                if(clip==null||time<clip.start_time||time>=clip.start_time+clip.duration)continue;
                using var config=KiwiPhysicsSettings.sample(actor,physics._local(actor,time));
                if(!config["collision"].AsBool())continue;
                for(int i=0;i<Math.Min(Math.Min(bones.Count,128),characterBudget);i++)
                {
                    string bone=bones[i].AsGodotDictionary()["name"].AsString();
                    var pose=physics.bone_world(actor.id,bone,time);
                    var prior=physics.bone_world(actor.id,bone,Math.Max(clip.start_time,time-dt));
                    var velocity=dt>1e-8?(pose.Origin-prior.Origin)/(float)dt:Vector3.Zero;
                    if(!pose.IsFinite()||!velocity.IsFinite())continue;
                    var body=new Body{Id=actor.id,Character=true,Points=new[]{pose.Origin},Velocities=new[]{velocity},
                        Radius=.08f,Layer=config["layer"].AsInt32(),Mask=config["mask"].AsInt32()};
                    if(Bounds(body))_bodies.Add(body);
                }
                characterBudget-=Math.Min(bones.Count,128);
            }
        }
    }

    private static bool Bounds(Body body)
    {
        if(body.Points.Length==0||!body.Points[0].IsFinite())return false;
        var box=new Aabb(body.Points[0],Vector3.Zero);
        foreach(var point in body.Points){if(!point.IsFinite())return false;box=box.Expand(point);}
        body.Bounds=box.Grow(body.Radius);return true;
    }

    internal bool MayWake(Vector3 point)
    {
        foreach(var body in _bodies)
            if(body.Bounds.Grow(1).HasPoint(point))
                foreach(var velocity in body.Velocities)if(velocity.LengthSquared()>.001f)return true;
        return false;
    }

    internal bool Sweep(string source,Vector3 start,Vector3 motion,float radius,int layer,int mask,double sourceSpeed,
        bool deformables,bool characters,out Contact contact)
    {
        contact=default;
        if(!start.IsFinite()||!motion.IsFinite()||!float.IsFinite(radius)||radius<=0||!double.IsFinite(sourceSpeed)||sourceSpeed<=0)return false;
        var end=start+motion;var swept=new Aabb(start.Min(end),start.Max(end)-start.Min(end)).Grow(radius+.001f);
        Contact? closest=null;float fraction=1;
        foreach(var body in _bodies)
        {
            if(body.Id==source||body.Character&&!characters||!body.Character&&!deformables||
                (layer&body.Mask)==0||(mask&body.Layer)==0||!swept.Intersects(body.Bounds))continue;
            float ratio=(float)(body.Speed/sourceSpeed);
            if(!float.IsFinite(ratio)||ratio<=0)continue;
            float distance=radius+body.Radius;
            if(body.Faces.Length>0)
            {
                for(int f=0;f+2<body.Faces.Length;f+=3)
                {
                    int a=body.Faces[f],b=body.Faces[f+1],c=body.Faces[f+2];
                    if((uint)a>=(uint)body.Points.Length||(uint)b>=(uint)body.Points.Length||(uint)c>=(uint)body.Points.Length)continue;
                    TryTriangle(body,a,b,c,distance,ratio);
                }
            }
            else for(int i=0;i<body.Points.Length;i++)TryTriangle(body,i,i,i,distance,ratio);
        }
        if(!closest.HasValue)return false;
        contact=closest.Value;return true;
        void TryTriangle(Body body,int ia,int ib,int ic,float distance,float ratio)
        {
            var a=body.Points[ia];var b=body.Points[ib];var c=body.Points[ic];
            var low=a.Min(b).Min(c)-Vector3.One*distance;var high=a.Max(b).Max(c)+Vector3.One*distance;
            if(!new Aabb(low,high-low).Intersects(swept))return;
            if(!ClothSurfaceCollision.SweptContactFraction(start,end,a,b,c,a,b,c,distance,out var weights,out var normal,out var t))return;
            if(t>=fraction||motion.Dot(normal)>=0)return;
            // A degenerate point proxy uses exactly one weight; do not count
            // its inverse mass three times.
            if(ia==ib&&ib==ic)weights=Vector3.Right;
            var point=a*weights.X+b*weights.Y+c*weights.Z;
            var candidate=new Contact(body,ia,ib,ic,weights,point,normal,t,ratio);
            closest=candidate;fraction=t;
        }
    }

    internal void Commit()
    {
        foreach(var body in _bodies)
            if(body.Changed&&!body.Character&&_physics.states.TryGetValue(body.Id,out var value))
                value.AsGodotDictionary()["velocities"]=body.Velocities;
    }
}
