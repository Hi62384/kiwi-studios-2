using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class ModelSelection : RefCounted
{
    internal static int[] TraceEdges(int[][] faces, List<ModelGeometryOperations.Edge> edges,
        int[] seeds, bool ring)
    {
        var selected = new HashSet<int>();
        var pending = new List<int>();
        void Add(int index)
        {
            if (index >= 0 && index < edges.Count && selected.Add(index))
                pending.Add(index);
        }

        foreach (int seed in seeds)
            Add(seed);

        var incident = new Dictionary<int, List<int>>();
        var lookup = new Dictionary<(int, int), int>();
        for (int index = 0; index < edges.Count; index++)
        {
            var edge = edges[index];
            lookup.Add((edge.A, edge.B), index);
            foreach (int vertex in new[] { edge.A, edge.B })
            {
                if (!incident.TryGetValue(vertex, out var atVertex))
                    incident.Add(vertex, atVertex = new List<int>());
                atVertex.Add(index);
            }
        }

        for (int next = 0; next < pending.Count; next++)
        {
            int current = pending[next];
            var edge = edges[current];
            if (edge.Faces.Count is < 1 or > 2)
                continue;

            if (ring)
            {
                foreach (int faceId in edge.Faces)
                {
                    var face = faces[faceId];
                    if (face.Length != 4)
                        continue;

                    for (int corner = 0; corner < 4; corner++)
                    {
                        int a = face[corner], b = face[(corner + 1) % 4];
                        if (Math.Min(a, b) != edge.A || Math.Max(a, b) != edge.B)
                            continue;

                        int c = face[(corner + 2) % 4], d = face[(corner + 3) % 4];
                        if (lookup.TryGetValue((Math.Min(c, d), Math.Max(c, d)), out int opposite)
                            && edges[opposite].Faces.Count <= 2)
                            Add(opposite);
                        break;
                    }
                }
                continue;
            }

            foreach (int vertex in new[] { edge.A, edge.B })
            {
                var atVertex = incident[vertex];
                if (atVertex.Any(index => edges[index].Faces.Count > 2))
                    continue;

                var boundary = atVertex.Where(index => edges[index].Faces.Count == 1).ToArray();
                if (edge.Faces.Count == 1)
                {
                    if (boundary.Length == 2)
                        Add(boundary[0] == current ? boundary[1] : boundary[0]);
                    continue;
                }

                if (atVertex.Count != 4 || boundary.Length > 0)
                    continue;
                var adjacentFaces = atVertex.SelectMany(index => edges[index].Faces).Distinct().ToArray();
                if (adjacentFaces.Length != 4 || adjacentFaces.Any(id => faces[id].Length != 4))
                    continue;

                // On a regular quad junction, the continuing edge shares no face with this edge.
                var oppositeEdges = atVertex.Where(index => index != current
                    && !edge.Faces.Any(edges[index].Faces.Contains)).ToArray();
                if (oppositeEdges.Length == 1)
                    Add(oppositeEdges[0]);
            }
        }
        return pending.ToArray();
    }

    public int[] expand(Resource mesh,string mode,int[] selected,string operation)
    {
        var faces=mesh.Get("faces").AsGodotArray().Select(value=>value.AsInt32Array()).ToArray();var edges=ModelGeometryOperations.Edges(faces);int count=mode=="Vertex"?mesh.Get("vertices").AsVector3Array().Length:mode=="Edge"?edges.Count:faces.Length;
        if(count<=0)return Array.Empty<int>();
        // Store adjacency as compact CSR arrays. A HashSet per vertex/face/edge
        // used several dozen bytes for each element and caused selection on
        // dense imported meshes to consume far more memory than the mesh itself.
        int[] offsets;int[] neighbors;bool[]? openBoundary=null;
        if(mode=="Vertex")
        {
            if(operation=="Shrink selection")
            {
                openBoundary=new bool[count];
                foreach(var edge in edges)if(edge.Faces.Count<2)
                {
                    if((uint)edge.A<(uint)count)openBoundary[edge.A]=true;
                    if((uint)edge.B<(uint)count)openBoundary[edge.B]=true;
                }
            }
            offsets=new int[count+1];foreach(var edge in edges)if((uint)edge.A<(uint)count&&(uint)edge.B<(uint)count){offsets[edge.A+1]++;offsets[edge.B+1]++;}
            Prefix(offsets);neighbors=new int[offsets[count]];var next=(int[])offsets.Clone();
            foreach(var edge in edges)if((uint)edge.A<(uint)count&&(uint)edge.B<(uint)count){neighbors[next[edge.A]++]=edge.B;neighbors[next[edge.B]++]=edge.A;}
        }
        else if(mode=="Face")
        {
            offsets=new int[count+1];foreach(var edge in edges)foreach(int face in edge.Faces)if((uint)face<(uint)count)offsets[face+1]++;
            Prefix(offsets);var incidence=new int[offsets[count]];var next=(int[])offsets.Clone();
            for(int edge=0;edge<edges.Count;edge++)foreach(int face in edges[edge].Faces)if((uint)face<(uint)count)incidence[next[face]++]=edge;
            return ExpandFaces(edges,incidence,offsets,selected,operation,count);
        }
        else
        {
            int vertexCount=mesh.Get("vertices").AsVector3Array().Length;var vertexOffsets=new int[vertexCount+1];
            foreach(var edge in edges)if((uint)edge.A<(uint)vertexCount&&(uint)edge.B<(uint)vertexCount){vertexOffsets[edge.A+1]++;vertexOffsets[edge.B+1]++;}
            Prefix(vertexOffsets);var incidence=new int[vertexOffsets[vertexCount]];var vertexNext=(int[])vertexOffsets.Clone();
            for(int edge=0;edge<edges.Count;edge++){var value=edges[edge];if((uint)value.A<(uint)vertexCount)incidence[vertexNext[value.A]++]=edge;if((uint)value.B<(uint)vertexCount)incidence[vertexNext[value.B]++]=edge;}
            return ExpandEdges(edges,incidence,vertexOffsets,selected,operation,count,vertexCount);
        }
        return ExpandWithGraph(neighbors,offsets,selected,operation,count,openBoundary);
    }

    private static void Prefix(int[] offsets){for(int i=1;i<offsets.Length;i++)offsets[i]+=offsets[i-1];}

    private static int[] ExpandFaces(List<ModelGeometryOperations.Edge> edges,int[] incidence,int[] offsets,int[] selected,string operation,int count)
    {
        var used=new bool[count];var queue=new int[count];int tail=0;foreach(int face in selected)if((uint)face<(uint)count&&!used[face]){used[face]=true;queue[tail++]=face;}
        if(operation=="Select connected")
        {
            var visitedEdges=new bool[edges.Count];for(int head=0;head<tail;head++)for(int at=offsets[queue[head]];at<offsets[queue[head]+1];at++){int edgeIndex=incidence[at];if(visitedEdges[edgeIndex])continue;visitedEdges[edgeIndex]=true;foreach(int face in edges[edgeIndex].Faces)if((uint)face<(uint)count&&!used[face]){used[face]=true;queue[tail++]=face;}}
        }
        else if(operation=="Shrink selection")
        {
            var original=(bool[])used.Clone();
            for(int at=0;at<tail;at++)
            {
                int face=queue[at];bool boundary=false;
                for(int index=offsets[face];index<offsets[face+1]&&!boundary;index++)
                {
                    var edge=edges[incidence[index]];
                    // An open mesh edge borders the outside of the mesh,
                    // which is unselected just like an adjacent unselected
                    // face. Otherwise a fully selected plane never shrinks.
                    if(edge.Faces.Count<2){boundary=true;break;}
                    foreach(int other in edge.Faces)
                        if((uint)other<(uint)count&&!original[other]){boundary=true;break;}
                }
                if(boundary)used[face]=false;
            }
        }
        else
        {
            for(int at=0;at<tail;at++){int face=queue[at];for(int index=offsets[face];index<offsets[face+1];index++)foreach(int other in edges[incidence[index]].Faces)if((uint)other<(uint)count)used[other]=true;}
        }
        var result=new List<int>(tail);for(int face=0;face<count;face++)if(used[face])result.Add(face);return result.ToArray();
    }

    private static int[] ExpandEdges(List<ModelGeometryOperations.Edge> edges,int[] incidence,int[] offsets,int[] selected,string operation,int count,int vertexCount)
    {
        var used=new bool[count];var queue=new int[count];int tail=0;foreach(int edge in selected)if((uint)edge<(uint)count&&!used[edge]){used[edge]=true;queue[tail++]=edge;}
        if(operation=="Select connected")
        {
            var visitedVertices=new bool[vertexCount];for(int head=0;head<tail;head++){var edge=edges[queue[head]];Visit(edge.A);Visit(edge.B);}void Visit(int vertex){if((uint)vertex>=(uint)vertexCount||visitedVertices[vertex])return;visitedVertices[vertex]=true;for(int at=offsets[vertex];at<offsets[vertex+1];at++){int edge=incidence[at];if(!used[edge]){used[edge]=true;queue[tail++]=edge;}}}
        }
        else if(operation=="Shrink selection")
        {
            var original=(bool[])used.Clone();for(int at=0;at<tail;at++){var edge=edges[queue[at]];if(edge.Faces.Count<2||HasUnselected(edge.A)||HasUnselected(edge.B))used[queue[at]]=false;}bool HasUnselected(int vertex){if((uint)vertex>=(uint)vertexCount)return false;for(int index=offsets[vertex];index<offsets[vertex+1];index++)if(!original[incidence[index]])return true;return false;}
        }
        else
        {
            for(int at=0;at<tail;at++){var edge=edges[queue[at]];Add(edge.A);Add(edge.B);}void Add(int vertex){if((uint)vertex>=(uint)vertexCount)return;for(int index=offsets[vertex];index<offsets[vertex+1];index++)used[incidence[index]]=true;}
        }
        var result=new List<int>(tail);for(int edge=0;edge<count;edge++)if(used[edge])result.Add(edge);return result.ToArray();
    }

    private static int[] ExpandWithGraph(int[] graph,int[] offsets,int[] selected,string operation,int count,bool[]? openBoundary)
    {
        var used=new bool[count];int[] queue=new int[count];int tail=0;foreach(int index in selected)if((uint)index<(uint)count&&!used[index]){used[index]=true;queue[tail++]=index;}
        if(operation=="Select connected")
        {
            for(int head=0;head<tail;head++)for(int at=offsets[queue[head]];at<offsets[queue[head]+1];at++){int neighbor=graph[at];if(!used[neighbor]){used[neighbor]=true;queue[tail++]=neighbor;}}
        }
        else if(operation=="Shrink selection")
        {
            var original=(bool[])used.Clone();for(int at=0;at<tail;at++){int index=queue[at];if(openBoundary!=null&&openBoundary[index]){used[index]=false;continue;}for(int edge=offsets[index];edge<offsets[index+1];edge++)if(!original[graph[edge]]){used[index]=false;break;}}
        }
        else
        {
            for(int at=0;at<tail;at++){int index=queue[at];for(int edge=offsets[index];edge<offsets[index+1];edge++)used[graph[edge]]=true;}
        }
        var result=new List<int>(tail);for(int index=0;index<count;index++)if(used[index])result.Add(index);return result.ToArray();
    }
}
