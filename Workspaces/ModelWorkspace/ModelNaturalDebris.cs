using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using Geometry = ModelNaturalGeometry;

public partial class ModelNaturalGenerator
{
    private static void Debris(Build build,string name,Settings p,RandomNumberGenerator rng)
    {
        float height=F(p,"height"), radius=F(p,"radius");
        if(name=="Fallen tree")
        {
            using var q=p.Duplicate();q["foliage"]=0.0;
            Tree(build,"Dead",q,rng);
            if(build.Stop()||build.Mesh.Points.Count==0)return;
            if(build.Graph.Count>0)
            {
                var trunk=build.Graph[0]["topology"].AsGodotDictionary();
                build.Mesh.Materials[trunk["cap"].AsInt32()]=2;
                build.Mesh.Materials[trunk["face_end"].AsInt32()-1]=2;
            }
            var fall=new Basis(Vector3.Forward,Mathf.Pi*.5f);
            for(int i=0;i<build.Mesh.Points.Count;i++)build.Mesh.Points[i]=fall*build.Mesh.Points[i];
            float lift=-build.Mesh.Points.Min(v=>v.Y);
            for(int i=0;i<build.Mesh.Points.Count;i++)build.Mesh.Points[i]+=Vector3.Up*lift;
            foreach(var branch in build.Graph)
                branch["points"]=branch["points"].AsVector3Array().Select(v=>fall*v+Vector3.Up*lift).ToArray();
            return;
        }
        if(name=="Leaf litter")
        {
            for(int i=0;i<I(p,"branches");i++)
            {
                if(build.Stop())return;
                float a=rng.RandfRange(0,Mathf.Tau),d=rng.RandfRange(0,1);
                var direction=new Vector3(Mathf.Cos(a),0,Mathf.Sin(a));
                var origin=direction*(radius*Mathf.Sqrt(d))+Vector3.Up*height*.02f;
                float size=F(p,"leaf_size")*rng.RandfRange(.6f,1.3f);
                var facing=new Vector3(Mathf.Cos(a+2.4f),rng.RandfRange(.03f,.2f),Mathf.Sin(a+2.4f));
                Geometry.Leaf(build.Mesh,origin,facing,size,.35f,1,1+i%3,rng.RandfRange(.25f,1.2f));
            }
            return;
        }
        using var settings=p.Duplicate();settings["levels"]=0;settings["foliage"]=0.0;
        int pieces=name=="Broken branch"?1:I(p,"branches");
        for(int i=0;i<pieces;i++)
        {
            if(build.Stop())return;
            bool upright=name=="Dead plant";
            float angle=i*2.39996f+rng.RandfRange(-.3f,.3f),scale=rng.RandfRange(.55f,1.0f);
            var d=new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle));
            var side=d.Cross(Vector3.Up);
            float length=height*scale,r=radius*(upright?.05f:.65f)*scale;
            var origin=upright?d*radius*.45f:d*height*.12f+Vector3.Up*r;
            var path=upright?new[]{origin,origin+Vector3.Up*length*.5f+d*length*.18f,origin+Vector3.Up*length+d*length*.36f}
                :new[]{origin,origin+d*length*.48f+side*length*F(p,"curve")*.15f,origin+d*length+side*length*F(p,"curve")*.28f-Vector3.Up*r*.5f};
            var radii=new[]{r,r*.75f,Math.Max(.0001f,r*.18f)};
            var topology=Geometry.Tube(build.Mesh,path,radii,I(p,"segments"));
            string id="piece"+i;build.Graph.Add(new Settings{["id"]=id,["parent"]="",["points"]=path,["radii"]=radii,["level"]=0,["topology"]=topology});
            if(!upright)
            {
                build.Mesh.Materials[topology["cap"].AsInt32()]=2;
                build.Mesh.Materials[topology["face_end"].AsInt32()-1]=2;
            }
            int forks=name=="Broken branch"?Math.Clamp(I(p,"branches"),1,4):1;
            for(int j=0;j<forks;j++)
            {
                if(build.Stop())return;
                var axis=(d*.45f+side*(j%2==0?1:-1)*.8f+Vector3.Up*(upright?.65f:.16f)).Normalized();
                Branch(build,settings,id+"/"+j,id,path[1],axis,length*.24f,r*.34f,0,"Dead");
            }
        }
        if(build.Mesh.Points.Count==0)return;
        float offset=-build.Mesh.Points.Min(v=>v.Y);
        for(int i=0;i<build.Mesh.Points.Count;i++)build.Mesh.Points[i]+=Vector3.Up*offset;
        foreach(var branch in build.Graph)
            branch["points"]=branch["points"].AsVector3Array().Select(v=>v+Vector3.Up*offset).ToArray();
    }
}
