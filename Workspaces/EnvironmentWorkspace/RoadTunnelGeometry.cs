using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
using Topology=ModelGeometryOperations.Topology;

// Swept arch follows the same centerline, bore profile and buried portal
// intervals as excavation. The lining is a closed solid with an open passage.
internal static class RoadTunnelGeometry
{
    internal static Vector3[] Sample(Settings road,RoadGeometryOperations geometry)
    {
        var controls=road["points"].AsVector3Array();
        if(controls.Length<2)return Array.Empty<Vector3>();
        if(!road.GetValueOrDefault("linear_profile",false).AsBool())
        {
            var points=geometry.Sample(controls,.5,128);
            return points.Length<=8192?points:Array.Empty<Vector3>();
        }
        var result=new List<Vector3>{controls[0]};
        for(int i=1;i<controls.Length;i++)
        {
            float length=controls[i-1].DistanceTo(controls[i]);
            if(!float.IsFinite(length)||length>4096)return Array.Empty<Vector3>();
            int count=Math.Max(1,Mathf.CeilToInt(length/.5f));
            if(result.Count+count>8192)return Array.Empty<Vector3>();
            for(int j=1;j<=count;j++)result.Add(controls[i-1].Lerp(controls[i],j/(float)count));
        }
        return result.ToArray();
    }

    internal static Resource? Build(Vector3[] points,double width,GArray frames)
    {
        if(points.Length<2||frames.Count<2||frames.Count%2!=0||frames.Count>128)return null;
        var path=new RoadInterchangePath(points);
        float At(Vector3 position)
        {
            float distance=float.PositiveInfinity,arc=0;
            for(int i=1;i<points.Length;i++)
            {
                var delta=points[i]-points[i-1];
                float t=Math.Clamp((position-points[i-1]).Dot(delta)/Math.Max(.000001f,delta.LengthSquared()),0,1);
                float error=position.DistanceSquaredTo(points[i-1].Lerp(points[i],t));
                if(error<distance){distance=error;arc=Mathf.Lerp(path.Arc[i-1],path.Arc[i],t);}
            }
            return arc;
        }
        var mesh=new Topology();
        const int sides=24;
        const int ring=(sides+1)*2;
        float center=(float)(width*.65+2)*.5f;
        float radius=Mathf.Sqrt(Mathf.Pow((float)width*.5f+.35f,2)+center*center);
        float outer=radius-.015f,inner=radius-.14f;
        // Inner and outer radii terminate exactly at road elevation.
        if(inner<=center)return null;
        var profile=new Vector2[ring];
        for(int side=0;side<=sides;side++)
        {
            float t=side/(float)sides;
            foreach(int layer in new[]{0,1})
            {
                float r=layer==0?inner:outer;
                float angle=Mathf.Lerp(Mathf.Pi+Mathf.Asin(center/r),-Mathf.Asin(center/r),t);
                profile[layer*(sides+1)+side]=new Vector2(Mathf.Cos(angle)*r,Math.Max(0,center+Mathf.Sin(angle)*r));
            }
        }
        void Face(int a,int b,int c,Vector3 normal,Vector2 uvA,Vector2 uvB,Vector2 uvC)
        {
            if((mesh.Points[b]-mesh.Points[a]).Cross(mesh.Points[c]-mesh.Points[a]).LengthSquared()<1e-12f)return;
            int[] ids={a,b,c};Vector2[] uv={uvA,uvB,uvC};
            if(ModelGeometryOperations.Normal(mesh.Points,ids).Dot(normal)<0){Array.Reverse(ids);Array.Reverse(uv);}
            mesh.AddFace(ids,uv);
        }
        void Quad(int a,int b,int c,int d,Vector3 normal,float u0,float u1,float v0,float v1)
        {
            Face(a,b,c,normal,new Vector2(u0,v0),new Vector2(u1,v0),new Vector2(u1,v1));
            Face(a,c,d,normal,new Vector2(u0,v0),new Vector2(u1,v1),new Vector2(u0,v1));
        }
        for(int frame=0;frame<frames.Count;frame+=2)
        {
            var startFrame=frames[frame].AsGodotDictionary();var endFrame=frames[frame+1].AsGodotDictionary();
            float start=At(startFrame["position"].AsVector3()),end=At(endFrame["position"].AsVector3());
            if(end-start<.05f)continue;
            var span=path.Slice(start,end);
            if(span.Length<2||mesh.Points.Count+(long)span.Length*ring>240000)return null;
            int offset=mesh.Points.Count;var sideAxes=new Vector3[span.Length];var forward=new Vector3[span.Length];
            var distances=new float[span.Length];
            for(int i=0;i<span.Length;i++)
            {
                var direction=span[Math.Min(i+1,span.Length-1)]-span[Math.Max(i-1,0)];
                if(i==0)direction=startFrame["direction"].AsVector3();
                if(i==span.Length-1)direction=endFrame["direction"].AsVector3();
                direction.Y=0;direction=direction.Normalized();
                if(direction.LengthSquared()<.5f)return null;
                forward[i]=direction;sideAxes[i]=new Vector3(-direction.Z,0,direction.X);
                if(i>0)distances[i]=distances[i-1]+span[i-1].DistanceTo(span[i]);
                foreach(var coordinate in profile)mesh.Points.Add(span[i]+sideAxes[i]*coordinate.X+Vector3.Up*coordinate.Y);
            }
            for(int i=1;i<span.Length;i++)
            {
                int a=offset+(i-1)*ring,b=offset+i*ring;
                var axis=(sideAxes[i]+sideAxes[i-1]).Normalized();
                for(int layer=0;layer<2;layer++)
                for(int side=0;side<sides;side++)
                {
                    int index=layer*(sides+1)+side;
                    var middle=(profile[index]+profile[index+1])*.5f;
                    var normal=(axis*middle.X+Vector3.Up*(middle.Y-center)).Normalized()*(layer==0?-1:1);
                    Quad(a+index,a+index+1,b+index+1,b+index,normal,side/(float)sides,(side+1)/(float)sides,distances[i-1],distances[i]);
                }
                Quad(a,a+sides+1,b+sides+1,b,Vector3.Down,0,1,distances[i-1],distances[i]);
                Quad(a+sides,a+ring-1,b+ring-1,b+sides,Vector3.Down,0,1,distances[i-1],distances[i]);
            }
            foreach(int endpoint in new[]{0,span.Length-1})
            {
                int a=offset+endpoint*ring;var normal=forward[endpoint]*(endpoint==0?-1:1);
                for(int side=0;side<sides;side++)
                    Quad(a+side,a+side+1,a+sides+2+side,a+sides+1+side,normal,side/(float)sides,(side+1)/(float)sides,0,1);
            }
        }
        return mesh.Faces.Count>0?mesh.Build():null;
    }
}
