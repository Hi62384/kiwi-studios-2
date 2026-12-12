using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Actual triangle narrow phase with a bounded BVH; contact is not inferred from
// overlapping AABBs. Closed components also receive a containment test.
// This deliberately operates on installed editable geometry, not scene nodes.
internal static class WorldMeshContacts
{
    internal enum Result { Clear, Contact, Limited }
    internal sealed class Budget
    {
        internal int Comparisons=300000;
        internal int Triangles=80000;
        internal readonly Func<bool> Cancelled;
        internal Budget(Func<bool> cancelled){Cancelled=cancelled;}
        internal bool Spend()=>--Comparisons>=0&&!Cancelled();
    }
    internal readonly record struct Bounds(Vector3 Low,Vector3 High)
    {
        internal Bounds Add(Vector3 p)=>new(Low.Min(p),High.Max(p));
        internal Bounds Merge(Bounds b)=>new(Low.Min(b.Low),High.Max(b.High));
        internal bool Overlaps(Bounds b,float tolerance=.0001f)=>
            Low.X<=b.High.X+tolerance&&High.X>=b.Low.X-tolerance&&
            Low.Y<=b.High.Y+tolerance&&High.Y>=b.Low.Y-tolerance&&
            Low.Z<=b.High.Z+tolerance&&High.Z>=b.Low.Z-tolerance;
        internal Vector3 Center=>(Low+High)*.5f;
        internal Rect2 Horizontal=>new(new Vector2(Low.X,Low.Z),new Vector2(High.X-Low.X,High.Z-Low.Z));
        internal bool Contains(Vector3 p)=>p.X>=Low.X&&p.X<=High.X&&p.Y>=Low.Y&&p.Y<=High.Y&&p.Z>=Low.Z&&p.Z<=High.Z;
    }
    internal readonly record struct Triangle(Vector3 A,Vector3 B,Vector3 C)
    {
        internal Bounds Box=>new Bounds(A,A).Add(B).Add(C);
        internal Vector3 Center=>(A+B+C)/3;
        internal Vector3 Normal=>(B-A).Cross(C-A);
        internal Vector3 Edge(int i)=>i==0?B-A:i==1?C-B:A-C;
    }
    private sealed class Node
    {
        internal Bounds Box;
        internal int Start,Count;
        internal Node? Left,Right;
    }
    internal sealed class MeshData
    {
        private readonly Triangle[] _triangles;
        private readonly Vector3[] _representatives;
        private readonly Node _root;
        internal bool Closed{get;}
        internal Bounds Box=>_root.Box;
        private MeshData(Triangle[] triangles,Vector3[] representatives,bool closed)
        {
            _triangles=triangles;_representatives=representatives;Closed=closed;
            _root=Build(0,triangles.Length);
        }
        internal static MeshData? Create(KiwiModelMesh mesh,Transform3D pose,Budget budget)
        {
            if(mesh.vertices.Length==0||mesh.faces.Count==0||mesh.vertices.Length>50000||mesh.faces.Count>20000||budget.Cancelled())return null;
            long expected=0;
            foreach(var face in mesh.faces)
            {
                if(face.Length<3||face.Any(index=>index<0||index>=mesh.vertices.Length))return null;
                expected+=face.Length-2L;
                if(expected>20000||expected>budget.Triangles)return null;
            }
            budget.Triangles-=(int)expected;
            var data=new ModelMeshOperations.Snapshot(mesh);
            var vertices=data.Vertices.Select(p=>pose*p).ToArray();
            if(vertices.Any(p=>!p.IsFinite()))return null;
            var triangles=new List<Triangle>((int)expected);
            var parent=Enumerable.Range(0,vertices.Length).ToArray();var used=new bool[vertices.Length];
            int Root(int i){while(parent[i]!=i){parent[i]=parent[parent[i]];i=parent[i];}return i;}
            void Join(int a,int b){int x=Root(a),y=Root(b);if(x!=y)parent[y]=x;}
            var edges=new Dictionary<(int,int),(int Count,int Direction)>();
            void Edge(int a,int b)
            {
                var key=(Math.Min(a,b),Math.Max(a,b));int sign=a<b?1:-1;
                var old=edges.GetValueOrDefault(key);edges[key]=(old.Count+1,old.Direction+sign);Join(a,b);used[a]=used[b]=true;
            }
            for(int face=0;face<data.Faces.Length;face++)
            {
                if(budget.Cancelled())return null;
                var corners=data.Faces[face];var indices=data.Triangles(face);
                for(int i=0;i+2<indices.Length;i+=3)
                {
                    int a=corners[indices[i]],b=corners[indices[i+1]],c=corners[indices[i+2]];
                    var triangle=new Triangle(vertices[a],vertices[b],vertices[c]);
                    if(triangle.Normal.LengthSquared()<1e-14f)continue;
                    triangles.Add(triangle);Edge(a,b);Edge(b,c);Edge(c,a);
                }
            }
            if(triangles.Count==0)return null;
            bool closed=edges.Values.All(edge=>edge.Count==2&&edge.Direction==0);
            var representatives=new List<Vector3>();var seen=new HashSet<int>();
            for(int i=0;i<vertices.Length;i++)if(used[i]&&seen.Add(Root(i)))representatives.Add(vertices[i]);
            return new MeshData(triangles.ToArray(),representatives.ToArray(),closed);
        }
        private Node Build(int start,int count)
        {
            var bounds=_triangles[start].Box;var centers=new Bounds(_triangles[start].Center,_triangles[start].Center);
            for(int i=start+1;i<start+count;i++){bounds=bounds.Merge(_triangles[i].Box);centers=centers.Add(_triangles[i].Center);}
            var node=new Node{Box=bounds,Start=start,Count=count};
            if(count<=8)return node;
            var size=centers.High-centers.Low;int axis=size.X>=size.Y&&size.X>=size.Z?0:size.Y>=size.Z?1:2;
            Array.Sort(_triangles,start,count,Comparer<Triangle>.Create((a,b)=>a.Center[axis].CompareTo(b.Center[axis])));
            int middle=count/2;node.Left=Build(start,middle);node.Right=Build(start+middle,count-middle);return node;
        }
        internal Result Intersects(MeshData other,Budget budget,out Vector3 position)
        {
            position=Box.Center;if(!Box.Overlaps(other.Box))return Result.Clear;
            var stack=new Stack<(Node A,Node B)>();stack.Push((_root,other._root));
            while(stack.TryPop(out var pair))
            {
                if(!budget.Spend())return Result.Limited;
                var a=pair.A;var b=pair.B;if(!a.Box.Overlaps(b.Box))continue;
                if(a.Left!=null&&(b.Left==null||a.Count>=b.Count))
                {stack.Push((a.Left,b));stack.Push((a.Right!,b));continue;}
                if(b.Left!=null){stack.Push((a,b.Left));stack.Push((a,b.Right!));continue;}
                for(int i=a.Start;i<a.Start+a.Count;i++)for(int j=b.Start;j<b.Start+b.Count;j++)
                {
                    if(!budget.Spend())return Result.Limited;
                    var one=_triangles[i];var two=other._triangles[j];
                    if(one.Box.Overlaps(two.Box)&&Overlap(one,two)){position=(one.Center+two.Center)*.5f;return Result.Contact;}
                }
            }
            if(other.Closed)
                foreach(var representative in _representatives)
                {
                    if(!other.Box.Contains(representative))continue;
                    var result=other.Contains(representative,budget);
                    if(result!=Result.Clear){position=representative;return result;}
                }
            if(Closed)
                foreach(var representative in other._representatives)
                {
                    if(!Box.Contains(representative))continue;
                    var result=Contains(representative,budget);
                    if(result!=Result.Clear){position=representative;return result;}
                }
            return Result.Clear;
        }
        private Result Contains(Vector3 point,Budget budget)
        {
            // Two non-axis-aligned rays avoid most edge/vertex degeneracies.
            // Deduplicate shared-face hits to count an actual boundary once.
            int inside=0;
            foreach(var direction in new[]{new Vector3(.913f,.317f,.259f).Normalized(),new Vector3(-.411f,.851f,.327f).Normalized()})
            {
                var hits=new List<float>();
                var stack=new Stack<Node>();stack.Push(_root);
                while(stack.TryPop(out var node))
                {
                    if(!budget.Spend())return Result.Limited;
                    if(!RayBox(point,direction,node.Box))continue;
                    if(node.Left!=null){stack.Push(node.Left);stack.Push(node.Right!);continue;}
                    for(int i=node.Start;i<node.Start+node.Count;i++)
                    {
                        if(!budget.Spend())return Result.Limited;
                        if(RayTriangle(point,direction,_triangles[i],out float distance))hits.Add(distance);
                    }
                }
                hits.Sort();int count=0;float last=float.NegativeInfinity;
                foreach(float hit in hits)if(hit-last>.0001f){count++;last=hit;}
                if(count%2==1)inside++;
            }
            return inside==2?Result.Contact:inside==0?Result.Clear:Result.Limited;
        }
    }
    private static bool RayBox(Vector3 origin,Vector3 direction,Bounds b)
    {
        float low=0,high=float.PositiveInfinity;
        for(int axis=0;axis<3;axis++)
        {
            if(Math.Abs(direction[axis])<1e-8f)
            {if(origin[axis]<b.Low[axis]||origin[axis]>b.High[axis])return false;continue;}
            float a=(b.Low[axis]-origin[axis])/direction[axis],c=(b.High[axis]-origin[axis])/direction[axis];
            low=Math.Max(low,Math.Min(a,c));high=Math.Min(high,Math.Max(a,c));if(high<low)return false;
        }
        return high>=0;
    }
    private static bool RayTriangle(Vector3 origin,Vector3 direction,Triangle tri,out float distance)
    {
        distance=0;var e1=tri.B-tri.A;var e2=tri.C-tri.A;var p=direction.Cross(e2);
        float det=e1.Dot(p);if(Math.Abs(det)<1e-8f)return false;
        float inverse=1/det;var s=origin-tri.A;float u=s.Dot(p)*inverse;if(u<-.00001f||u>1.00001f)return false;
        var q=s.Cross(e1);float v=direction.Dot(q)*inverse;if(v<-.00001f||u+v>1.00001f)return false;
        distance=e2.Dot(q)*inverse;return distance>.0001f;
    }
    internal static bool Overlap(Triangle a,Triangle b)
    {
        // Separating axis theorem for two 3D triangles. The in-plane edge
        // normals are necessary for the coplanar case, where edge-cross-edge
        // axes alone cannot distinguish separated triangles.
        bool Separates(Vector3 axis)
        {
            float length=axis.LengthSquared();if(length<1e-14f)return false;axis/=Mathf.Sqrt(length);
            var origin=a.A;
            float a0=0,a1=(a.B-origin).Dot(axis),a2=(a.C-origin).Dot(axis);
            float b0=(b.A-origin).Dot(axis),b1=(b.B-origin).Dot(axis),b2=(b.C-origin).Dot(axis);
            return Math.Max(a0,Math.Max(a1,a2))<Math.Min(b0,Math.Min(b1,b2))-.0001f||
                Math.Max(b0,Math.Max(b1,b2))<Math.Min(a0,Math.Min(a1,a2))-.0001f;
        }
        var na=a.Normal;var nb=b.Normal;
        if(Separates(na)||Separates(nb))return false;
        for(int i=0;i<3;i++)
        {
            if(Separates(na.Cross(a.Edge(i)))||Separates(nb.Cross(b.Edge(i))))return false;
            for(int j=0;j<3;j++)if(Separates(a.Edge(i).Cross(b.Edge(j))))return false;
        }
        return true;
    }
}
