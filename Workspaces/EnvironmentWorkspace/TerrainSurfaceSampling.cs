using Godot;
using System;

// The native heightfield mesh uses the diagonal from (1,0) to (0,1).
// All physics, scatter and hydrology height queries must use the same triangles.
internal static class TerrainSurfaceSampling
{
    internal static bool Cell(Vector2 point,Vector2 dimensions,int n,out Vector2I cell,out Vector2 fraction)
    {
        cell=default;fraction=default;
        if(n<2||!point.IsFinite()||!dimensions.IsFinite()||dimensions.X<=0||dimensions.Y<=0)return false;
        var uv=point/dimensions+Vector2.One*.5f;
        if(uv.X<0||uv.Y<0||uv.X>1||uv.Y>1)return false;
        var grid=uv*(n-1);cell=((Vector2I)grid.Floor()).Min(Vector2I.One*(n-2));fraction=grid-(Vector2)cell;return true;
    }
    internal static double Height(double a,double b,double c,double d,Vector2 f)
        =>f.X+f.Y<=1?a+(b-a)*f.X+(c-a)*f.Y:d+(c-d)*(1-f.X)+(b-d)*(1-f.Y);
    internal static Vector3 BlendNormal(Vector3 a,Vector3 b,Vector3 c,Vector3 d,Vector2 f)
        =>(f.X+f.Y<=1?a+(b-a)*f.X+(c-a)*f.Y:d+(c-d)*(1-f.X)+(b-d)*(1-f.Y)).Normalized();
    internal static Vector3 Normal(double left,double right,double top,double bottom,int x,int z,int n,Vector2 dimensions)
    {
        double sx=dimensions.X/(double)(n-1)*(x==0||x==n-1?1:2),sz=dimensions.Y/(double)(n-1)*(z==0||z==n-1?1:2);
        return new Vector3((float)((left-right)/sx),1,(float)((top-bottom)/sz)).Normalized();
    }
    internal static bool Water(Vector2I cell,Vector2 f,int n,float[] depth,float[] levels,byte[] kinds,Vector2[]? flows,out double surface,out Vector2 flow)
    {
        surface=0;flow=Vector2.Zero;
        if(depth.Length!=n*n||levels.Length!=n*n)return false;
        int a=cell.X+cell.Y*n,b=a+1,c=a+n,d=c+1;
        int i0,i1,i2;double w0,w1,w2;
        if(f.X+f.Y<=1){i0=a;i1=b;i2=c;w0=1-f.X-f.Y;w1=f.X;w2=f.Y;}
        else{i0=d;i1=c;i2=b;w0=f.X+f.Y-1;w1=1-f.X;w2=1-f.Y;}
        double sum=0,reservoir=double.NegativeInfinity,level=0;Vector2 current=Vector2.Zero;
        bool hasKinds=kinds.Length==n*n,hasFlow=flows!=null&&flows.Length==n*n;
        void Accumulate(int i,double weight)
        {
            if(!float.IsFinite(depth[i])||depth[i]<=0||!float.IsFinite(levels[i]))return;
            if(hasKinds&&kinds[i]!=0)reservoir=Math.Max(reservoir,levels[i]);
            sum+=weight;level+=levels[i]*weight;
            if(hasFlow&&flows![i].IsFinite())current+=flows[i]*(float)weight;
        }
        Accumulate(i0,w0);Accumulate(i1,w1);Accumulate(i2,w2);
        if(sum<=.000001&&!double.IsFinite(reservoir))return false;
        surface=double.IsFinite(reservoir)?reservoir:level/sum;
        if(sum>.000001)flow=current/(float)sum;return true;
    }
}
