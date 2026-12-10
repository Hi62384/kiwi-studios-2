using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;

public partial class TerrainHydrologyOperations
{
    private static List<Vector3> Clip(Vector3[] polygon,double level)
    {
        var result=new List<Vector3>();for(int index=0;index<polygon.Length;index++){var a=polygon[index];var b=polygon[(index+1)%polygon.Length];bool insideA=a.Y<level,insideB=b.Y<level;if(insideA)result.Add(a);if(insideA!=insideB)result.Add(a.Lerp(b,(float)Math.Clamp((level-a.Y)/((double)b.Y-a.Y),0,1)));}
        var cleaned=new List<Vector3>();foreach(var point in result)if(cleaned.Count==0||cleaned[^1].DistanceSquaredTo(point)>.000000001)cleaned.Add(point);if(cleaned.Count>1&&cleaned[0].DistanceSquaredTo(cleaned[^1])<.000000001)cleaned.RemoveAt(cleaned.Count-1);return cleaned;
    }
    public Vector3[] clip(Vector3[] polygon,double level)=>Clip(polygon,level).ToArray();
    private sealed partial class Context
    {
        private bool MeshBudget(int additional=0)
        {if((long)Vertices.Count+additional<=Math.Max(1,I("mesh_vertex_budget")))return false;MeshError="Water mesh vertex budget exceeded. Reduce path density or terrain water resolution.";return true;}
        internal void BuildWater(List<Settings> paths,float[] ground,float[] levels,byte[] kinds)
        {
            Vertices.Clear();Normals.Clear();Uv.Clear();Uv2.Clear();Colors.Clear();Indices.Clear();MeshError="";
            foreach(var path in paths)
            {
                var points=path["points"].AsVector3Array();var widths=path["widths"].AsFloat32Array();double distance=0;
                // Every bend uses one shared cross-section, rather than two different segment normals.
                Vector3 SectionSide(int i)
                {
                    var incoming=points[i]-points[Math.Max(0,i-1)];var outgoing=points[Math.Min(points.Length-1,i+1)]-points[i];
                    var a=new Vector3(incoming.Z,0,-incoming.X).Normalized();var b=new Vector3(outgoing.Z,0,-outgoing.X).Normalized();
                    if(a.LengthSquared()<.5)return b;if(b.LengthSquared()<.5)return a;
                    var side=(a+b).Normalized();if(side.LengthSquared()<.5)return a;
                    return side/Math.Max(.5f,side.Dot(a));
                }
                Vector2 SectionFlow(int i)
                {
                    var side=SectionSide(i).Normalized();return new Vector2(-side.Z,side.X);
                }
                double SectionFoam(int i)
                {
                    var before=points[Math.Max(0,i-1)];var after=points[Math.Min(points.Length-1,i+1)];
                    return Math.Clamp((before.Y-after.Y)/Math.Max(.1,new Vector2(after.X-before.X,after.Z-before.Z).Length())*.3,0,1);
                }
                for(int index=0;index<points.Length-1;index++)
                {
                    if(Cancelled()||MeshBudget())return;var a=points[index];var b=points[index+1];int ca=Cell(new Vector2(a.X,a.Z)),cb=Cell(new Vector2(b.X,b.Z));var tangent=b-a;var side=new Vector3(tangent.Z,0,-tangent.X).Normalized();if(side.LengthSquared()<.5)continue;
                    if(kinds[ca]!=0&&kinds[cb]!=0&&Math.Abs((double)a.Y-levels[ca])<.05&&Math.Abs((double)b.Y-levels[cb])<.05){distance+=tangent.Length();continue;}
                    var normal=tangent.Cross(side).Normalized();var direction=new Vector2(tangent.X,tangent.Z).Normalized();double foam=Math.Clamp(((double)a.Y-b.Y)/Math.Max(.1,new Vector2(tangent.X,tangent.Z).Length())*.3,0,1);if(MeshBudget(6))return;int start=Vertices.Count;
                    for(int corner=0;corner<6;corner++)
                    {
                        int section=index+(corner<3?0:1);var center=points[section];float width=widths[section];double across=(corner%3)*.5;var point=center+SectionSide(section)*width*(float)(across-.5);
                        point.X=Math.Clamp(point.X,-Dimensions.X*.5f,Dimensions.X*.5f);point.Z=Math.Clamp(point.Z,-Dimensions.Y*.5f,Dimensions.Y*.5f);
                        double depth=Math.Max(0,point.Y-Sample(ground,new Vector2(point.X,point.Z)));
                        Vertices.Add(point);Normals.Add(normal);Uv.Add(new Vector2((float)across,(float)(distance+(corner<3?0:tangent.Length()))));Uv2.Add(SectionFlow(section));Colors.Add(new Color((float)SectionFoam(section),(float)Math.Clamp(depth/20,0,1),1,1));
                    }
                    Indices.AddRange(new[]{start,start+1,start+3,start+1,start+4,start+3,start+1,start+2,start+4,start+2,start+5,start+4});distance+=tangent.Length();
                }
            }
            var wave=Parameters["wave_direction"].AsVector2().Normalized();
            // Grid vertices of one reservoir share an index. Different water
            // heads may meet at a grid node, so only reuse matching elevations.
            var vertexMap=new int[N*N];Array.Fill(vertexMap,-1);
            int Append(Vector3 original,double level)
            {
                if(MeshBudget(1))return -1;
                var point=original;point.Y=(float)level;int index=Vertices.Count;
                Vertices.Add(point);Normals.Add(Vector3.Up);Uv.Add(new Vector2(point.X,point.Z));Uv2.Add(wave);
                Colors.Add(new Color(0,(float)Math.Clamp((level-original.Y)/20,0,1),0,1));return index;
            }
            int GridVertex(int grid,double level)
            {
                int index=vertexMap[grid];
                if(index>=0&&Vertices[index].Y==(float)level)return index;
                var point=Point(grid);point.Y=ground[grid];index=Append(point,level);
                if(index>=0&&vertexMap[grid]<0)vertexMap[grid]=index;return index;
            }
            bool Triangle(int a,int b,int c)
            {
                if(a<0||b<0||c<0)return false;
                if(a!=b&&b!=c&&a!=c){Indices.Add(a);Indices.Add(b);Indices.Add(c);}return true;
            }
            bool CellTriangle(int a,int b,int c)
            {
                double level=Dry;
                if(kinds[a]!=0)level=Math.Max(level,levels[a]);
                if(kinds[b]!=0)level=Math.Max(level,levels[b]);
                if(kinds[c]!=0)level=Math.Max(level,levels[c]);
                if(level<=Dry*.5)return true;
                if(ground[a]<level&&ground[b]<level&&ground[c]<level)
                    return Triangle(GridVertex(a,level),GridVertex(b,level),GridVertex(c,level));
                var ids=new[]{a,b,c};var polygon=new Vector3[3];
                for(int i=0;i<3;i++){polygon[i]=Point(ids[i]);polygon[i].Y=ground[ids[i]];}
                var clipped=Clip(polygon,level);if(clipped.Count<3)return true;
                var local=new int[clipped.Count];
                for(int i=0;i<clipped.Count;i++)
                {
                    int existing=Array.IndexOf(polygon,clipped[i]);
                    local[i]=existing>=0?GridVertex(ids[existing],level):Append(clipped[i],level);
                    if(local[i]<0)return false;
                }
                for(int i=1;i<local.Length-1;i++)if(!Triangle(local[0],local[i],local[i+1]))return false;
                return true;
            }
            // Tile only uniform, fully submerged reservoir interiors. Every
            // perimeter sample stays at full resolution, so adjacent fine
            // shoreline triangles and displaced wave edges share vertices.
            bool CanTile(int x,int z,int w,int d,out double level)
            {
                int first=x+z*N;level=levels[first];byte kind=kinds[first];
                if(kind==0||level<=Dry*.5||w<2||d<2)return false;
                double minDepth=double.PositiveInfinity,maxDepth=0;
                for(int dz=0;dz<=d;dz++)for(int dx=0;dx<=w;dx++)
                {
                    int i=x+dx+(z+dz)*N;double depth=level-ground[i];
                    if(kinds[i]!=kind||levels[i]!=(float)level||depth<=0)return false;
                    minDepth=Math.Min(minDepth,depth);maxDepth=Math.Max(maxDepth,depth);
                }
                return minDepth>=.3||maxDepth-minDepth<=.025;
            }
            bool Tile(int x,int z,int w,int d,double level)
            {
                int center=GridVertex(x+w/2+(z+d/2)*N,level);if(center<0)return false;
                int first=-1,last=-1;
                bool Edge(int grid)
                {
                    int next=GridVertex(grid,level);if(next<0)return false;
                    if(first<0)first=next;else if(!Triangle(center,last,next))return false;
                    last=next;return true;
                }
                for(int dx=0;dx<w;dx++)if(!Edge(x+dx+z*N))return false;
                for(int dz=0;dz<d;dz++)if(!Edge(x+w+(z+dz)*N))return false;
                for(int dx=w;dx>0;dx--)if(!Edge(x+dx+(z+d)*N))return false;
                for(int dz=d;dz>0;dz--)if(!Edge(x+(z+dz)*N))return false;
                return Triangle(center,last,first);
            }
            int tile=N>=513?8:N>=257?4:1;
            for(int z=0;z<N-1;z+=tile)
            {
                if(Cancelled()||MeshBudget())return;
                for(int x=0;x<N-1;x+=tile)
                {
                    int w=Math.Min(tile,N-1-x),d=Math.Min(tile,N-1-z);
                    if(tile>1&&CanTile(x,z,w,d,out double level))
                    {if(!Tile(x,z,w,d,level))return;continue;}
                    for(int dz=0;dz<d;dz++)for(int dx=0;dx<w;dx++)
                    {
                        int a=x+dx+(z+dz)*N,b=a+1,c=a+N,end=c+1;
                        if(!CellTriangle(a,b,c)||!CellTriangle(b,end,c))return;
                    }
                }
            }
        }
    }
}
