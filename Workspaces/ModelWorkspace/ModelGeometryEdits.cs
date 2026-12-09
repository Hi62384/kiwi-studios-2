using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;

public partial class ModelGeometryOperations
{
    internal Settings DuplicateFaces(Resource mesh, int[] selected)
    {
        var source = new ModelMeshOperations.Snapshot(mesh);
        var result = new Topology(source);
        var clones = new Dictionary<int, int>();
        var chosen = new List<int>();
        var faceOrigins = Enumerable.Range(0, source.Faces.Length).ToList();
        var pinOffsets = new int[source.Faces.Length];
        for (int face = 1; face < pinOffsets.Length; face++)
            pinOffsets[face] = pinOffsets[face - 1] + source.Faces[face - 1].Length;
        foreach (int face in selected.Distinct())
        {
            if (face < 0 || face >= source.Faces.Length)
                continue;

            var copy = new int[source.Faces[face].Length];
            var copyPins = new byte[copy.Length];
            for (int corner = 0; corner < copy.Length; corner++)
            {
                int original = source.Faces[face][corner];
                if (!clones.TryGetValue(original, out int duplicate))
                {
                    duplicate = result.Points.Count;
                    clones.Add(original, duplicate);
                    result.Points.Add(source.Vertices[original]);
                }
                copy[corner] = duplicate;
                int pinIndex = pinOffsets[face] + corner;
                if ((uint)pinIndex < (uint)source.UvPins.Length) copyPins[corner] = source.UvPins[pinIndex];
            }
            chosen.Add(result.AddFace(copy, source.Uv[face], source.Materials[face],
                face<source.CornerNormals.Length?source.CornerNormals[face]:null, normalSourceFace: face, pins: copyPins,
                colors: face<source.CornerColors.Length?source.CornerColors[face]:null));
            faceOrigins.Add(face);
        }
        foreach (var edge in MarkedEdges(source))
            if (clones.TryGetValue(edge.Item1, out int a) && clones.TryGetValue(edge.Item2, out int b)) result.MarkHard(a, b);
        for (int index = 0; index + 1 < source.UvSeams.Length; index += 2)
            if (clones.TryGetValue(source.UvSeams[index], out int a) && clones.TryGetValue(source.UvSeams[index + 1], out int b))
                result.MarkUvSeam(a, b);
        return chosen.Count == 0 ? new Settings() :
            new Settings { ["mesh"] = result.Build(), ["selection"] = chosen.ToArray(), ["face_origins"] = faceOrigins.ToArray() };
    }

    public Settings extrude(Resource mesh,int[] selected,double distance,bool individual)
    {
        selected = selected.Distinct().ToArray();
        var source=new ModelMeshOperations.Snapshot(mesh);var result=new Topology(source);var mapping=new Dictionary<(int,int),int>();var normals=new Dictionary<(int,int),Vector3>();var chosen=new List<int>();var selectedSet=new HashSet<int>(selected);
        // The original faces keep their indices; each new wall records the
        // source face that supplied its boundary. This lets later attribute
        // transfer distinguish seams even though wall UVs are newly generated.
        var faceOrigins=Enumerable.Range(0,source.Faces.Length).ToList();
        bool preserveCustomNormals=source.CornerNormals.Any(values=>values.Any(value=>!value.IsZeroApprox()));
        var pinOffsets=new int[source.Faces.Length];for(int face=1;face<pinOffsets.Length;face++)pinOffsets[face]=pinOffsets[face-1]+source.Faces[face-1].Length;
        var uvSeams=new HashSet<(int,int)>();for(int i=0;i+1<source.UvSeams.Length;i+=2)uvSeams.Add(EdgeKey(source.UvSeams[i],source.UvSeams[i+1]));
        (int,int) Key(int face,int vertex)=>(individual?face:-1,vertex);
        foreach(int f in selected)
        {if(f<0||f>=source.Faces.Length)continue;foreach(int index in source.Faces[f]){var key=Key(f,index);normals[key]=normals.GetValueOrDefault(key)+source.Normal(f);}}
        foreach(int f in selected)
        {
            if(f<0||f>=source.Faces.Length)continue;var old=source.Faces[f];var cap=new int[old.Length];var capPins=new byte[old.Length];
            for(int i=0;i<old.Length;i++){int index=old[i];var key=Key(f,index);if(!mapping.TryGetValue(key,out int mapped)){mapped=result.Points.Count;mapping[key]=mapped;result.Points.Add(source.Vertices[index]+normals[key].Normalized()*(float)distance);}cap[i]=mapped;int pin=pinOffsets[f]+i;if((uint)pin<(uint)source.UvPins.Length)capPins[i]=source.UvPins[pin];}
            // Every cap corner is a copy of the corresponding source corner.
            // Do not resample by its displaced position: averaged extrusion
            // directions can move a cap sideways, and tiny coordinates can
            // collapse under approximate-position comparisons.
            var sourceColors=f<source.CornerColors.Length&&source.CornerColors[f].Length==old.Length
                ?source.CornerColors[f]:Array.Empty<Color>();
            var capUvs=f<source.Uv.Length&&source.Uv[f].Length==old.Length?source.Uv[f]:null;
            result.SetFace(f,cap,corners:capUvs,normals:f<source.CornerNormals.Length?source.CornerNormals[f]:null,normalSourceFace:f,pins:capPins,colors:sourceColors);chosen.Add(f);
            for(int i=0;i<old.Length;i++){int j=(i+1)%old.Length;if(uvSeams.Contains(EdgeKey(old[i],old[j])))result.MarkUvSeam(cap[i],cap[j]);}
        }
        var hardEdges = MarkedEdges(source);
        foreach(var edge in Edges(source.Faces))
        {
            if (hardEdges.Contains((edge.A, edge.B)))
                foreach (int f in edge.Faces.Where(selectedSet.Contains))
                    if (mapping.TryGetValue(Key(f,edge.A),out int a) && mapping.TryGetValue(Key(f,edge.B),out int b)) result.MarkHard(a,b);
            int[] adjacent=edge.Faces.Where(selectedSet.Contains).ToArray();if(adjacent.Length==0||(adjacent.Length>1&&!individual))continue;
            foreach(int f in adjacent)
            {
                int[] face=source.Faces[f];int a=edge.A,b=edge.B;if(face[(Array.IndexOf(face,a)+1)%face.Length]!=b)(a,b)=(b,a);
                int corner=Array.IndexOf(face,a),next=(corner+1)%face.Length;int pinA=pinOffsets[f]+corner,pinB=pinOffsets[f]+next;
                byte[] sidePins={(uint)pinA<(uint)source.UvPins.Length?source.UvPins[pinA]:(byte)0,(uint)pinB<(uint)source.UvPins.Length?source.UvPins[pinB]:(byte)0,(uint)pinB<(uint)source.UvPins.Length?source.UvPins[pinB]:(byte)0,(uint)pinA<(uint)source.UvPins.Length?source.UvPins[pinA]:(byte)0};
                int capA=mapping[Key(f,a)],capB=mapping[Key(f,b)];
                var sideFace=new[]{a,b,capB,capA};
                var sourceColors=f<source.CornerColors.Length&&source.CornerColors[f].Length==face.Length
                    ?source.CornerColors[f]:Array.Empty<Color>();
                var sideColors=sourceColors.Length==face.Length
                    ?new[]{sourceColors[corner],sourceColors[next],sourceColors[next],sourceColors[corner]}:Array.Empty<Color>();
                result.AddFace(sideFace,new[]{Vector2.Zero,Vector2.Right,new Vector2(1,(float)distance),new Vector2(0,(float)distance)},source.Materials[f],
                    normals:preserveCustomNormals?Enumerable.Repeat(Normal(result.Points,sideFace),sideFace.Length).ToArray():null,
                    pins:sidePins,colors:sideColors);
                faceOrigins.Add(f);
                if(uvSeams.Contains(EdgeKey(a,b))){result.MarkUvSeam(a,b);result.MarkUvSeam(capA,capB);}
            }
        }
        // Retain each generated cap vertex's origin so skin-weight transfer can
        // sample the source surface at the authored vertex, even when another
        // body part is spatially closer to the extruded result.
        var generated = new Vector3[mapping.Count]; var origins = new Vector3[mapping.Count]; int entry = 0;
        var vertexOrigins=new int[result.Points.Count];
        for(int index=0;index<source.Vertices.Length;index++)vertexOrigins[index]=index;
        foreach (var pair in mapping)
        { generated[entry] = result.Points[pair.Value]; origins[entry] = source.Vertices[pair.Key.Item2]; vertexOrigins[pair.Value]=pair.Key.Item2; entry++; }
        return new Settings{["mesh"]=result.Build(),["selection"]=chosen.ToArray(),["weight_positions"]=generated,["weight_origins"]=origins,["face_origins"]=faceOrigins.ToArray(),["vertex_origins"]=vertexOrigins};
    }
    public Settings inset(Resource mesh,int[] selected,double width)
    {
        selected = selected.Distinct().ToArray();
        if (selected.Length > 1) return InsetRegion(mesh, selected, width);
        var source=new ModelMeshOperations.Snapshot(mesh);bool preserveCustomNormals=source.CornerNormals.Any(values=>values.Any(value=>!value.IsZeroApprox()));var result=new Topology(source);var chosen=new List<int>();var hardEdges=MarkedEdges(source);
        var faceOrigins=Enumerable.Range(0,source.Faces.Length).ToList();
        var weightPositions = new List<Vector3>();
        var weightOrigins = new List<Vector3>();
        var pinOffsets=new int[source.Faces.Length];for(int face=1;face<pinOffsets.Length;face++)pinOffsets[face]=pinOffsets[face-1]+source.Faces[face-1].Length;
        var uvSeams=new HashSet<(int,int)>();for(int i=0;i+1<source.UvSeams.Length;i+=2)uvSeams.Add(EdgeKey(source.UvSeams[i],source.UvSeams[i+1]));
        foreach(int f in selected)
        {
            if(f<0||f>=source.Faces.Length)continue;int[] face=source.Faces[f];Vector3 normal=source.Normal(f);var cap=new int[face.Length];var capUv=new Vector2[face.Length];var capPins=new byte[face.Length];
            for(int i=0;i<face.Length;i++)
            {
                Vector3 current=source.Vertices[face[i]],previous=source.Vertices[face[(i+face.Length-1)%face.Length]],next=source.Vertices[face[(i+1)%face.Length]];
                Vector3 a=(current-previous).Normalized().Cross(normal),b=(next-current).Normalized().Cross(normal),bisector=(a+b).Normalized();double distance=Math.Min(Math.Max(0,width),Math.Min(current.DistanceTo(previous),current.DistanceTo(next))*.45);
                Vector3 offset=bisector*(float)(distance/Math.Max(.1,Mathf.Abs(bisector.Dot(b))));Vector3 insetPoint=current+offset;cap[i]=result.Points.Count;result.Points.Add(insetPoint);weightPositions.Add(insetPoint);weightOrigins.Add(current);capUv[i]=source.UvAt(f,insetPoint);int pin=pinOffsets[f]+i;if((uint)pin<(uint)source.UvPins.Length)capPins[i]=source.UvPins[pin];
            }
            result.SetFace(f,cap,capUv,f<source.CornerNormals.Length?source.CornerNormals[f]:null,normalSourceFace:f,pins:capPins,colors:result.SampleSourceColors(f,cap));chosen.Add(f);
            for(int i=0;i<face.Length;i++){int j=(i+1)%face.Length;if(hardEdges.Contains(EdgeKey(face[i],face[j])))result.MarkHard(cap[i],cap[j]);}
            for(int i=0;i<face.Length;i++){int j=(i+1)%face.Length;int pinA=pinOffsets[f]+i,pinB=pinOffsets[f]+j;byte[] sidePins={(uint)pinA<(uint)source.UvPins.Length?source.UvPins[pinA]:(byte)0,(uint)pinB<(uint)source.UvPins.Length?source.UvPins[pinB]:(byte)0,(uint)pinB<(uint)source.UvPins.Length?source.UvPins[pinB]:(byte)0,(uint)pinA<(uint)source.UvPins.Length?source.UvPins[pinA]:(byte)0};var sideFace=new[]{face[i],face[j],cap[j],cap[i]};result.AddFace(sideFace,new[]{source.Uv[f][i],source.Uv[f][j],capUv[j],capUv[i]},source.Materials[f],normalSourceFace:f,pins:sidePins,normals:preserveCustomNormals?Enumerable.Repeat(Normal(result.Points,sideFace),sideFace.Length).ToArray():null,colors:result.SampleSourceColors(f,sideFace));faceOrigins.Add(f);if(uvSeams.Contains(EdgeKey(face[i],face[j]))){result.MarkUvSeam(face[i],face[j]);result.MarkUvSeam(cap[i],cap[j]);}}
        }
        return new Settings { ["mesh"] = result.Build(), ["selection"] = chosen.ToArray(),
            ["weight_positions"] = weightPositions.ToArray(), ["weight_origins"] = weightOrigins.ToArray(),["face_origins"]=faceOrigins.ToArray() };
    }

    private Settings InsetRegion(Resource mesh, int[] selected, double width)
    {
        var source = new ModelMeshOperations.Snapshot(mesh);
        bool preserveCustomNormals=source.CornerNormals.Any(values=>values.Any(value=>!value.IsZeroApprox()));
        var pinOffsets=new int[source.Faces.Length];for(int face=1;face<pinOffsets.Length;face++)pinOffsets[face]=pinOffsets[face-1]+source.Faces[face-1].Length;
        var uvSeams=new HashSet<(int,int)>();for(int i=0;i+1<source.UvSeams.Length;i+=2)uvSeams.Add(EdgeKey(source.UvSeams[i],source.UvSeams[i+1]));
        var faces = selected.Where(face => face >= 0 && face < source.Faces.Length).Distinct().ToHashSet();
        if (faces.Count == 0 || !double.IsFinite(width) || width <= 0) return new Settings();
        var boundary = new List<(int A, int B, int Face, int Corner)>();
        var directions = new Dictionary<int, List<Vector3>>();
        var edgeLimits = new Dictionary<int, float>();
        void Add(int vertex, Vector3 inward, float length)
        {
            if (!directions.TryGetValue(vertex, out var list)) directions[vertex] = list = new List<Vector3>();
            list.Add(inward);
            edgeLimits[vertex] = edgeLimits.TryGetValue(vertex, out float previous) ? Math.Min(previous, length) : length;
        }
        foreach (var edge in Edges(source.Faces))
        {
            int[] selectedFaces = edge.Faces.Where(faces.Contains).ToArray();
            if (selectedFaces.Length > 0 && edge.Faces.Count > 2) return new Settings();
            if (selectedFaces.Length != 1) continue;
            int face = selectedFaces[0], corner = Array.IndexOf(source.Faces[face], edge.A);
            int a = edge.A, b = edge.B;
            if (source.Faces[face][(corner + 1) % source.Faces[face].Length] != b)
            { a = edge.B; b = edge.A; corner = Array.IndexOf(source.Faces[face], a); }
            Vector3 segment = source.Vertices[b] - source.Vertices[a];
            float length = segment.Length();
            Vector3 inward = segment.Normalized().Cross(source.Normal(face)).Normalized();
            if (length <= 0 || inward.IsZeroApprox()) return new Settings();
            boundary.Add((a, b, face, corner));
            Add(a, inward, length); Add(b, inward, length);
        }
        if (boundary.Count == 0 || directions.Any(pair => pair.Value.Count != 2)) return new Settings();
        var result = new Topology(source);
        var faceOrigins=Enumerable.Range(0,source.Faces.Length).ToList();
        var moved = new Dictionary<int, int>();
        var weightPositions = new List<Vector3>();
        var weightOrigins = new List<Vector3>();
        foreach (var (vertex, sides) in directions)
        {
            Vector3 bisector = (sides[0] + sides[1]).Normalized();
            float projection = bisector.Dot(sides[0]);
            if (bisector.IsZeroApprox() || projection <= .1f) return new Settings();
            float amount = Math.Min((float)width, edgeLimits[vertex] * .45f) / projection;
            moved[vertex] = result.Points.Count;
            Vector3 insetPoint = source.Vertices[vertex] + bisector * amount;
            result.Points.Add(insetPoint);
            weightPositions.Add(insetPoint);
            weightOrigins.Add(source.Vertices[vertex]);
        }
        foreach (int face in faces)
        {
            int[] polygon = (int[])source.Faces[face].Clone();
            Vector2[] uv = (Vector2[])source.Uv[face].Clone();
            var pins=new byte[polygon.Length];
            for (int i = 0; i < polygon.Length; i++)
            {
                int pin=pinOffsets[face]+i;if((uint)pin<(uint)source.UvPins.Length)pins[i]=source.UvPins[pin];
                if (moved.TryGetValue(polygon[i], out int replacement))
                { polygon[i] = replacement; uv[i] = source.UvAt(face, result.Points[replacement]); }
            }
            if (Normal(result.Points, polygon).Dot(source.Normal(face)) <= 0) return new Settings();
            result.SetFace(face,polygon,uv,face<source.CornerNormals.Length?source.CornerNormals[face]:null,
                normalSourceFace:face,pins:pins,colors:result.SampleSourceColors(face,polygon));
        }
        var hard = MarkedEdges(source);
        // Every selected face keeps its own internal crease edges after its
        // boundary vertices move, not just the newly inset perimeter.
        foreach (int face in faces)
        {
            int[] before = source.Faces[face], after = result.Faces[face];
            for (int i = 0; i < before.Length; i++)
            {
                int next = (i + 1) % before.Length;
                if (hard.Contains(EdgeKey(before[i], before[next]))) result.MarkHard(after[i], after[next]);
            }
        }
        foreach (var (a, b, face, corner) in boundary)
        {
            int ma = moved[a], mb = moved[b], next = (corner + 1) % source.Faces[face].Length;
            int pinA=pinOffsets[face]+corner,pinB=pinOffsets[face]+next;
            byte[] pins={(uint)pinA<(uint)source.UvPins.Length?source.UvPins[pinA]:(byte)0,(uint)pinB<(uint)source.UvPins.Length?source.UvPins[pinB]:(byte)0,(uint)pinB<(uint)source.UvPins.Length?source.UvPins[pinB]:(byte)0,(uint)pinA<(uint)source.UvPins.Length?source.UvPins[pinA]:(byte)0};
            int[] wallFace={a,b,mb,ma};
            result.AddFace(wallFace, new[] { source.Uv[face][corner], source.Uv[face][next],
                source.UvAt(face, result.Points[mb]), source.UvAt(face, result.Points[ma]) }, source.Materials[face],
                normalSourceFace:face,pins:pins,
                normals:preserveCustomNormals?Enumerable.Repeat(Normal(result.Points,wallFace),wallFace.Length).ToArray():null,
                colors:result.SampleSourceColors(face,wallFace));
            faceOrigins.Add(face);
            if (hard.Contains(EdgeKey(a, b))) result.MarkHard(ma, mb);
            if(uvSeams.Contains(EdgeKey(a,b))){result.MarkUvSeam(a,b);result.MarkUvSeam(ma,mb);}
        }
        return new Settings { ["mesh"] = result.Build(), ["selection"] = faces.OrderBy(face => face).ToArray(),
            ["weight_positions"] = weightPositions.ToArray(), ["weight_origins"] = weightOrigins.ToArray(),["face_origins"]=faceOrigins.ToArray() };
    }
    private static (int,int) EdgeKey(int a,int b)=>(Math.Min(a,b),Math.Max(a,b));
    private static HashSet<(int,int)> MarkedEdges(ModelMeshOperations.Snapshot source)
    {
        var result = new HashSet<(int,int)>();
        for(int i=0;i+1<source.HardEdges.Length;i+=2) result.Add(EdgeKey(source.HardEdges[i],source.HardEdges[i+1]));
        return result;
    }

    private static (int A, int B, int Face, int Corner) DirectedEdge(int[][] faces, Edge edge, int side = 0)
    {
        int faceId = edge.Faces[side];
        int[] face = faces[faceId];
        int corner = Array.IndexOf(face, edge.A);
        if (face[(corner + 1) % face.Length] != edge.B)
            corner = Array.IndexOf(face, edge.B);
        return (face[corner], face[(corner + 1) % face.Length], faceId, corner);
    }

    internal Settings ExtrudeBoundaryEdges(Resource mesh, int[] selected, double distance)
    {
        var source = new ModelMeshOperations.Snapshot(mesh);
        bool preserveCustomNormals=source.CornerNormals.Any(values=>values.Any(value=>!value.IsZeroApprox()));
        var edges = Edges(source.Faces);
        var directed = new List<(int A, int B, int Face, int Corner)>();
        var directions = new Dictionary<int, Vector3>();
        var incidentDirections = new Dictionary<int, List<Vector3>>();

        void AddDirection(int vertex, Vector3 outward)
        {
            directions[vertex] = directions.GetValueOrDefault(vertex) + outward;
            if (!incidentDirections.TryGetValue(vertex, out var values))
                incidentDirections[vertex] = values = new List<Vector3>();
            values.Add(outward);
        }

        foreach (int index in selected.Distinct())
        {
            if (index < 0 || index >= edges.Count || edges[index].Faces.Count != 1)
                return new Settings();

            var (a, b, faceId, corner) = DirectedEdge(source.Faces, edges[index]);
            Vector3 tangent = (source.Vertices[b] - source.Vertices[a]).Normalized();
            Vector3 outward = source.Normal(faceId).Cross(tangent).Normalized();
            AddDirection(a, outward);
            AddDirection(b, outward);
            directed.Add((a, b, faceId, corner));
        }

        if (directed.Count == 0 || directions.Any(pair => pair.Value.LengthSquared() < .000001f))
            return new Settings();

        var result = new Topology(source);
        var faceOrigins=Enumerable.Range(0,source.Faces.Length).ToList();
        var duplicates = new Dictionary<int, int>();
        foreach ((int vertex, Vector3 direction) in directions)
        {
            duplicates.Add(vertex, result.Points.Count);
            Vector3 bisector = direction.Normalized();
            // At a corner, a unit bisector moves both incident edges less than
            // the requested distance. Miter the corner to keep a uniform offset;
            // bound the miter at sharp turns to avoid unbounded geometry.
            float projection = incidentDirections[vertex].Min(value => bisector.Dot(value));
            float miter = 1f / Math.Max(.25f, projection);
            result.Points.Add(source.Vertices[vertex] + bisector * ((float)distance * miter));
        }

        var outerEdges = new HashSet<(int, int)>();
        var hardEdges = MarkedEdges(source);
        var uvSeams = new HashSet<(int, int)>();
        for (int index = 0; index + 1 < source.UvSeams.Length; index += 2)
            uvSeams.Add(EdgeKey(source.UvSeams[index], source.UvSeams[index + 1]));
        var pinOffsets = new int[source.Faces.Length];
        for (int face = 1; face < pinOffsets.Length; face++)
            pinOffsets[face] = pinOffsets[face - 1] + source.Faces[face - 1].Length;
        foreach ((int a, int b, int faceId, int corner) in directed)
        {
            int duplicateA = duplicates[a], duplicateB = duplicates[b];
            Vector2 uvA = source.Uv[faceId][corner];
            Vector2 uvB = source.Uv[faceId][(corner + 1) % source.Faces[faceId].Length];
            int nextCorner = (corner + 1) % source.Faces[faceId].Length;
            byte pinA = pinOffsets[faceId] + corner < source.UvPins.Length
                ? source.UvPins[pinOffsets[faceId] + corner] : (byte)0;
            byte pinB = pinOffsets[faceId] + nextCorner < source.UvPins.Length
                ? source.UvPins[pinOffsets[faceId] + nextCorner] : (byte)0;
            int[] wallFace={b,a,duplicateA,duplicateB};
            var sourceColors=faceId<source.CornerColors.Length&&source.CornerColors[faceId].Length==source.Faces[faceId].Length
                ?source.CornerColors[faceId]:Array.Empty<Color>();
            var wallColors=sourceColors.Length>0?new[]{sourceColors[nextCorner],sourceColors[corner],sourceColors[corner],sourceColors[nextCorner]}:Array.Empty<Color>();
            result.AddFace(wallFace,
                new[] { uvB, uvA, source.UvAt(faceId, result.Points[duplicateA]),
                    source.UvAt(faceId, result.Points[duplicateB]) }, source.Materials[faceId],
                pins: new[] { pinB, pinA, pinA, pinB },
                normals:preserveCustomNormals?Enumerable.Repeat(Normal(result.Points,wallFace),wallFace.Length).ToArray():null,
                colors:wallColors);
            faceOrigins.Add(faceId);
            outerEdges.Add(EdgeKey(duplicateA, duplicateB));
            if (hardEdges.Contains(EdgeKey(a, b))) result.MarkHard(duplicateA, duplicateB);
            if (uvSeams.Contains(EdgeKey(a, b)))
            {
                // The source edge remains the inner side of the extrusion;
                // carry its authored chart break to the corresponding outer edge.
                result.MarkUvSeam(duplicateA, duplicateB);
            }
        }

        var combinedEdges = Edges(result.Faces.ToArray());
        int[] selection = Enumerable.Range(0, combinedEdges.Count)
            .Where(index => outerEdges.Contains((combinedEdges[index].A, combinedEdges[index].B))).ToArray();
        return new Settings { ["mesh"] = result.Build(), ["selection"] = selection,
            ["weight_positions"] = duplicates.Values.Select(index => result.Points[index]).ToArray(),
            ["weight_origins"] = duplicates.Keys.Select(index => source.Vertices[index]).ToArray(),
            ["face_origins"] = faceOrigins.ToArray() };
    }

    internal Resource? BridgeBoundaryEdges(Resource mesh, int[] selected)
    {
        if (selected.Length != 2)
            return BridgeBoundaryLoops(mesh, selected);
        if (selected[0] == selected[1])
            return null;

        var source = new ModelMeshOperations.Snapshot(mesh);
        var edges = Edges(source.Faces);
        if (selected.Any(index => index < 0 || index >= edges.Count || edges[index].Faces.Count != 1))
            return null;

        var (a, b, face, corner) = DirectedEdge(source.Faces, edges[selected[0]]);
        var (c, d, otherFace, otherCorner) = DirectedEdge(source.Faces, edges[selected[1]]);
        int[] bridge = { b, a, d, c };
        if (bridge.Distinct().Count() != 4)
            return null;

        // Existing side edges may close a hole if they are boundaries with matching winding.
        foreach ((int start, int end) in new[] { (a, d), (c, b) })
        {
            var key = EdgeKey(start, end);
            var side = edges.Find(edge => (edge.A, edge.B) == key);
            if (side != null && (side.Faces.Count != 1 || DirectedEdge(source.Faces, side).A != end))
                return null;
        }

        // The two triangles of a valid strip must agree on the orientation of the new surface.
        Vector3 p = source.Vertices[b], q = source.Vertices[a], r = source.Vertices[d], s = source.Vertices[c];
        if ((q - p).Cross(r - p).Dot((r - p).Cross(s - p)) <= 0)
            return null;

        var result = new Topology(source);
        // Retain each boundary's existing UV coordinates so the bridge can
        // continue the neighboring texture islands instead of resetting to a square.
        Vector2 uvA = source.Uv[face][corner], uvB = source.Uv[face][(corner + 1) % source.Faces[face].Length];
        Vector2 uvC = source.Uv[otherFace][otherCorner], uvD = source.Uv[otherFace][(otherCorner + 1) % source.Faces[otherFace].Length];
        var bridgeUv = new[] { uvB, uvA, uvD, uvC };
        float uvArea = 0;
        for (int index = 0; index < bridgeUv.Length; index++)
            uvArea += bridgeUv[index].Cross(bridgeUv[(index + 1) % bridgeUv.Length]);
        if (!float.IsFinite(uvArea) || Mathf.Abs(uvArea) < 1e-8f)
            bridgeUv = new[] { Vector2.Zero, Vector2.Right, Vector2.One, Vector2.Down };
        int[] facePins = new int[4];
        int[] otherPins = new int[4];
        int faceOffset = 0, otherOffset = 0;
        for (int index = 0; index < face; index++) faceOffset += source.Faces[index].Length;
        for (int index = 0; index < otherFace; index++) otherOffset += source.Faces[index].Length;
        int faceNext = (corner + 1) % source.Faces[face].Length;
        int otherNext = (otherCorner + 1) % source.Faces[otherFace].Length;
        facePins[0] = faceOffset + corner; facePins[1] = faceOffset + faceNext;
        otherPins[0] = otherOffset + otherCorner; otherPins[1] = otherOffset + otherNext;
        byte Pin(int index) => (uint)index < (uint)source.UvPins.Length ? source.UvPins[index] : (byte)0;
        Vector3 CornerNormal(int sourceFace,int sourceCorner)
        {
            if((uint)sourceFace<(uint)source.CornerNormals.Length&&
                source.CornerNormals[sourceFace].Length==source.Faces[sourceFace].Length&&
                (uint)sourceCorner<(uint)source.CornerNormals[sourceFace].Length)
            {
                Vector3 authored=source.CornerNormals[sourceFace][sourceCorner];
                if(authored.IsFinite()&&!authored.IsZeroApprox())return authored.Normalized();
            }
            return source.Normal(sourceFace);
        }
        bool preserveCustomNormals=source.CornerNormals.Any(normals=>normals.Any(normal=>normal.IsFinite()&&!normal.IsZeroApprox()));
        Vector3[]? bridgeNormals=preserveCustomNormals?new[]
        {
            CornerNormal(face,faceNext),CornerNormal(face,corner),
            CornerNormal(otherFace,otherNext),CornerNormal(otherFace,otherCorner)
        }:null;
        Color SourceColor(int sourceFace,int sourceCorner)
        {
            if((uint)sourceFace<(uint)source.CornerColors.Length&&
                source.CornerColors[sourceFace].Length==source.Faces[sourceFace].Length&&
                (uint)sourceCorner<(uint)source.CornerColors[sourceFace].Length)
                return source.CornerColors[sourceFace][sourceCorner];
            return Colors.White;
        }
        result.AddFace(bridge, bridgeUv, source.Materials[face], normals:bridgeNormals,
            colors:new[]{SourceColor(face,faceNext),SourceColor(face,corner),SourceColor(otherFace,otherNext),SourceColor(otherFace,otherCorner)}, pins: new[]
        {
            Pin(facePins[1]), Pin(facePins[0]), Pin(otherPins[1]), Pin(otherPins[0])
        });
        return result.Build();
    }

    private Resource? BridgeBoundaryLoops(Resource mesh, int[] selected)
    {
        if (selected.Length < 6 || selected.Distinct().Count() != selected.Length) return null;
        var source = new ModelMeshOperations.Snapshot(mesh);
        var edges = Edges(source.Faces);
        if (selected.Any(index => index < 0 || index >= edges.Count || edges[index].Faces.Count != 1)) return null;

        var adjacency = new Dictionary<int, List<int>>();
        foreach (int edgeIndex in selected)
        {
            var edge = edges[edgeIndex];
            if (!adjacency.TryGetValue(edge.A, out var from)) adjacency[edge.A] = from = new List<int>(2);
            if (!adjacency.TryGetValue(edge.B, out var to)) adjacency[edge.B] = to = new List<int>(2);
            from.Add(edgeIndex); to.Add(edgeIndex);
        }
        if (adjacency.Values.Any(connected => connected.Count != 2)) return null;

        var remaining = selected.ToHashSet();
        var loops = new List<List<(int A,int B,int Face,int Corner)>>(2);
        while (remaining.Count > 0)
        {
            int seed = remaining.First();
            var component = new HashSet<int>();
            var pending = new Queue<int>(); pending.Enqueue(seed); component.Add(seed);
            void EnqueueAt(int vertex)
            {
                foreach (int neighbor in adjacency[vertex])
                    if (component.Add(neighbor)) pending.Enqueue(neighbor);
            }
            while (pending.Count > 0)
            {
                var edge = edges[pending.Dequeue()];
                EnqueueAt(edge.A);
                EnqueueAt(edge.B);
            }
            if (component.Count < 3 || loops.Count >= 2) return null;
            int firstEdge = component.First();
            var directedFirst = DirectedEdge(source.Faces, edges[firstEdge]);
            int start = directedFirst.A, current = start, previousEdge = -1;
            var ordered = new List<(int A,int B,int Face,int Corner)>(component.Count);
            for (int step = 0; step < component.Count; step++)
            {
                int nextEdge = -1;
                foreach (int candidate in adjacency[current])
                    if (candidate != previousEdge && DirectedEdge(source.Faces,edges[candidate]).A == current)
                    { nextEdge = candidate; break; }
                if (nextEdge < 0 || !component.Contains(nextEdge) || !remaining.Contains(nextEdge)) return null;
                var directed = DirectedEdge(source.Faces, edges[nextEdge]);
                if (directed.A != current) return null; // Inconsistent boundary winding.
                ordered.Add(directed);
                remaining.Remove(nextEdge);
                previousEdge = nextEdge;
                current = directed.B;
            }
            if (current != start || ordered.Count != component.Count) return null;
            loops.Add(ordered);
        }
        if (loops.Count != 2) return null;

        int countA = loops[0].Count, countB = loops[1].Count, bestShift = -1;
        double bestScore = double.PositiveInfinity;
        static double Dot(Vector3 first,Vector3 second) =>
            (double)first.X*second.X+(double)first.Y*second.Y+(double)first.Z*second.Z;
        var edgeByKey = edges.ToDictionary(edge => (edge.A, edge.B));
        bool CanUseCrossEdge(int start,int end)
        {
            var key = EdgeKey(start,end);
            if (!edgeByKey.TryGetValue(key,out var existing)) return true;
            if (existing.Faces.Count != 1) return false;
            return DirectedEdge(source.Faces,existing).A == end;
        }
        bool ValidTriangle(Vector3 first,Vector3 second,Vector3 third)
        {
            Vector3 normal=(second-first).Cross(third-first);
            double area=Dot(normal,normal);
            double scale=Dot(second-first,second-first)*Dot(third-first,third-first);
            return normal.IsFinite()&&double.IsFinite(area)&&double.IsFinite(scale)&&scale>1e-300&&area>scale*1e-12;
        }
        bool ValidQuad(Vector3 p,Vector3 q,Vector3 r,Vector3 s)
        {
            Vector3 normalA=(q-p).Cross(r-p),normalB=(r-p).Cross(s-p);
            Vector3 edgeA=q-p,edgeB=r-p,edgeC=s-p;
            double scale=Math.Max(Dot(edgeA,edgeA)*Dot(edgeB,edgeB),Dot(edgeB,edgeB)*Dot(edgeC,edgeC));
            double alignment=Dot(normalA,normalB);
            return normalA.IsFinite()&&normalB.IsFinite()&&double.IsFinite(scale)&&double.IsFinite(alignment)&&
                scale>1e-300&&alignment>Math.Max(1e-300,scale*1e-10);
        }
        bool ValidAlignment(int shift,out double score)
        {
            score=0;int advancedA=0,advancedB=0;
            while(advancedA<countA||advancedB<countB)
            {
                double nextA=advancedA<countA?(double)(advancedA+1)/countA:double.PositiveInfinity;
                double nextB=advancedB<countB?(double)(advancedB+1)/countB:double.PositiveInfinity;
                var first=advancedA<countA?loops[0][advancedA]:default;
                var second=advancedB<countB?loops[1][(shift+advancedB)%countB]:default;
                bool stepA=nextA<=nextB+1e-12,stepB=nextB<=nextA+1e-12;
                if(stepA&&stepB)
                {
                    if(!CanUseCrossEdge(first.A,second.B)||!CanUseCrossEdge(second.A,first.B)||
                        !ValidQuad(source.Vertices[first.B],source.Vertices[first.A],source.Vertices[second.B],source.Vertices[second.A]))return false;
                    score+=source.Vertices[first.B].DistanceSquaredTo(source.Vertices[second.B])+source.Vertices[first.A].DistanceSquaredTo(source.Vertices[second.A]);
                }
                else if(stepA)
                {
                    if(!CanUseCrossEdge(first.A,second.A)||!CanUseCrossEdge(second.A,first.B)||
                        !ValidTriangle(source.Vertices[first.B],source.Vertices[first.A],source.Vertices[second.A]))return false;
                    score+=source.Vertices[first.A].DistanceSquaredTo(source.Vertices[second.A]);
                }
                else
                {
                    if(!CanUseCrossEdge(first.A,second.B)||!CanUseCrossEdge(second.A,first.A)||
                        !ValidTriangle(source.Vertices[first.A],source.Vertices[second.B],source.Vertices[second.A]))return false;
                    score+=source.Vertices[first.A].DistanceSquaredTo(source.Vertices[second.A]);
                }
                if(stepA)advancedA++;
                if(stepB)advancedB++;
            }
            return double.IsFinite(score);
        }
        for (int shift = 0; shift < countB; shift++)
            if(ValidAlignment(shift,out double score)&&score<bestScore){bestScore=score;bestShift=shift;}
        if (bestShift < 0) return null;

        var result = new Topology(source);
        var faceOffsets = new int[source.Faces.Length];
        for (int face = 1; face < faceOffsets.Length; face++)
            faceOffsets[face] = faceOffsets[face - 1] + source.Faces[face - 1].Length;
        byte Pin(int corner) => (uint)corner < (uint)source.UvPins.Length ? source.UvPins[corner] : (byte)0;
        Vector3 CornerNormal(int face,int corner)
        {
            if ((uint)face < (uint)source.CornerNormals.Length && source.CornerNormals[face].Length == source.Faces[face].Length &&
                (uint)corner < (uint)source.CornerNormals[face].Length)
            {
                Vector3 authored = source.CornerNormals[face][corner];
                if (authored.IsFinite() && !authored.IsZeroApprox()) return authored.Normalized();
            }
            return source.Normal(face);
        }
        Color CornerColor(int face,int corner) => (uint)face < (uint)source.CornerColors.Length &&
            source.CornerColors[face].Length == source.Faces[face].Length && (uint)corner < (uint)source.CornerColors[face].Length
                ? source.CornerColors[face][corner] : Colors.White;
        bool preserveNormals = source.CornerNormals.Any(values => values.Any(value => value.IsFinite() && !value.IsZeroApprox()));
        (int Vertex,Vector2 Uv,byte Pin,Vector3 Normal,Color Color) Data((int A,int B,int Face,int Corner) edge,bool end)
        {
            int corner=end?(edge.Corner+1)%source.Faces[edge.Face].Length:edge.Corner;
            int vertex=end?edge.B:edge.A;
            return (vertex,source.Uv[edge.Face][corner],Pin(faceOffsets[edge.Face]+corner),
                CornerNormal(edge.Face,corner),CornerColor(edge.Face,corner));
        }
        void AddBridge((int Vertex,Vector2 Uv,byte Pin,Vector3 Normal,Color Color)[] corners,int material)
            =>result.AddFace(corners.Select(corner=>corner.Vertex).ToArray(),corners.Select(corner=>corner.Uv).ToArray(),material,
                normals:preserveNormals?corners.Select(corner=>corner.Normal).ToArray():null,
                pins:corners.Select(corner=>corner.Pin).ToArray(),colors:corners.Select(corner=>corner.Color).ToArray());
        int indexA=0,indexB=0;
        while(indexA<countA||indexB<countB)
        {
            double nextA=indexA<countA?(double)(indexA+1)/countA:double.PositiveInfinity;
            double nextB=indexB<countB?(double)(indexB+1)/countB:double.PositiveInfinity;
            var first=indexA<countA?loops[0][indexA]:default;
            var second=indexB<countB?loops[1][(bestShift+indexB)%countB]:default;
            bool stepA=nextA<=nextB+1e-12,stepB=nextB<=nextA+1e-12;
            if(stepA&&stepB)AddBridge(new[]{Data(first,true),Data(first,false),Data(second,true),Data(second,false)},source.Materials[first.Face]);
            else if(stepA)AddBridge(new[]{Data(first,true),Data(first,false),Data(second,false)},source.Materials[first.Face]);
            else AddBridge(new[]{Data(first,false),Data(second,true),Data(second,false)},source.Materials[first.Face]);
            if(stepA)indexA++;
            if(stepB)indexB++;
        }
        return result.Build();
    }

    internal Resource? CollapseEdges(Resource mesh, int[] selected)
    {
        var source = new ModelMeshOperations.Snapshot(mesh);
        var edges = Edges(source.Faces);
        if (selected.Length == 0 || selected.Any(index => index < 0 || index >= edges.Count))
            return null;

        int[] roots = Enumerable.Range(0, source.Vertices.Length).ToArray();
        int Root(int vertex)
        {
            while (roots[vertex] != vertex)
            {
                roots[vertex] = roots[roots[vertex]];
                vertex = roots[vertex];
            }
            return vertex;
        }

        foreach (int index in selected)
        {
            var edge = edges[index];
            roots[Root(edge.A)] = Root(edge.B);
        }

        var centers = new Vector3[roots.Length];
        var counts = new int[roots.Length];
        for (int vertex = 0; vertex < roots.Length; vertex++)
        {
            int root = Root(vertex);
            centers[root] += source.Vertices[vertex];
            counts[root]++;
        }

        // Keep source attribute context while rebuilding compacted vertices so
        // Build can transfer corner normals from each originating polygon.
        var result = new Topology(source, true, false) { Smooth = source.Smooth };
        var indices = new Dictionary<int, int>();
        var faceKeys = new HashSet<string>();
        var outputPins = new List<byte>();
        int sourcePinOffset = 0;
        for (int f = 0; f < source.Faces.Length; f++)
        {
            var face = source.Faces[f];
            var merged = new List<int>();
            var uv = new List<Vector2>();
            var pins = new List<byte>();
            for (int i = 0; i < face.Length; i++)
            {
                int anchor = Root(face[i]);
                if (merged.Count > 0 && merged[^1] == anchor)
                    continue;
                merged.Add(anchor);
                uv.Add(source.Uv[f][i]);
                int pinIndex = sourcePinOffset + i;
                pins.Add(pinIndex < source.UvPins.Length ? source.UvPins[pinIndex] : (byte)0);
            }
            sourcePinOffset += face.Length;
            if (merged.Count > 1 && merged[0] == merged[^1])
            {
                merged.RemoveAt(merged.Count - 1);
                uv.RemoveAt(uv.Count - 1);
                pins.RemoveAt(pins.Count - 1);
            }
            if (merged.Count < 3)
                continue;
            if (merged.Distinct().Count() != merged.Count || !faceKeys.Add(string.Join(",", merged.Order())))
                return null;

            var remapped = new int[merged.Count];
            for (int i = 0; i < remapped.Length; i++)
            {
                int root = merged[i];
                if (!indices.TryGetValue(root, out int index))
                {
                    index = result.Points.Count;
                    indices.Add(root, index);
                    result.Points.Add(centers[root] / counts[root]);
                }
                remapped[i] = index;
            }
            if (Normal(result.Points, remapped).Dot(source.Normal(f)) <= 0)
                return null;
            Vector3[] fallbackNormals = new Vector3[remapped.Length];
            if (f < source.CornerNormals.Length && source.CornerNormals[f].Length == face.Length)
            {
                for (int corner = 0; corner < merged.Count; corner++)
                {
                    Vector3 sum = Vector3.Zero;
                    for (int sourceCorner = 0; sourceCorner < face.Length; sourceCorner++)
                    {
                        if (Root(face[sourceCorner]) != merged[corner]) continue;
                        Vector3 normal = source.CornerNormals[f][sourceCorner];
                        if (normal.IsFinite() && !normal.IsZeroApprox()) sum += normal.Normalized();
                    }
                    if (sum.IsFinite() && !sum.IsZeroApprox()) fallbackNormals[corner] = sum.Normalized();
                }
            }
            result.AddFace(remapped, uv.ToArray(), source.Materials[f], fallbackNormals,
                normalSourceFace: f,colors:result.SampleSourceColors(f,remapped));
            outputPins.AddRange(pins);
        }

        var collapsedEdges = Edges(result.Faces.ToArray());
        bool closed = edges.All(edge => edge.Faces.Count == 2);
        if (result.Faces.Count == 0 || collapsedEdges.Any(edge => edge.Faces.Count > 2 || (closed && edge.Faces.Count != 2)))
            return null;
        var collapsed = (KiwiModelMesh)result.Build();
        var mapping = new Dictionary<int, int>();
        for (int vertex = 0; vertex < roots.Length; vertex++)
            if (indices.TryGetValue(Root(vertex), out int mapped)) mapping[vertex] = mapped;
        TransferMappedHardEdges(source, collapsed, mapping);
        if (outputPins.Any(value => value != 0)) collapsed.uv_pins = outputPins.ToArray();
        TransferMappedUvSeams(source, collapsed, mapping);
        return collapsed;
    }

    internal Resource? SlideEdge(Resource mesh, int index, double amount)
    {
        var source = new ModelMeshOperations.Snapshot(mesh);
        var edges = Edges(source.Faces);
        if (index < 0 || index >= edges.Count || edges[index].Faces.Count is < 1 or > 2)
            return null;

        var edge = edges[index];
        int side = amount < 0 ? 1 : 0;
        if (side >= edge.Faces.Count || source.Faces[edge.Faces[side]].Length != 4)
            return null;
        Vector3[] previousFaceNormals=source.CornerNormals.Length>0
            ?source.Faces.Select(face=>Normal(source.Vertices,face).Normalized()).ToArray()
            :Array.Empty<Vector3>();

        var (a, b, face, corner) = DirectedEdge(source.Faces, edge, side);
        int aNeighbor = source.Faces[face][(corner + 3) % 4];
        int bNeighbor = source.Faces[face][(corner + 2) % 4];
        var result = new Topology(source);
        float weight = (float)Math.Clamp(Math.Abs(amount), 0, .95);
        result.Points[a] = source.Vertices[a].Lerp(source.Vertices[aNeighbor], weight);
        result.Points[b] = source.Vertices[b].Lerp(source.Vertices[bNeighbor], weight);

        for (int f = 0; f < source.Faces.Length; f++)
        {
            var vertices = source.Faces[f];
            if (!vertices.Contains(a) && !vertices.Contains(b))
                continue;
            if (Normal(result.Points, vertices).Dot(source.Normal(f)) <= 0)
                return null;

            var uv = (Vector2[])source.Uv[f].Clone();
            for (int i = 0; i < vertices.Length; i++)
            {
                if (vertices[i] == a || vertices[i] == b)
                    uv[i] = source.UvAt(f, result.Points[vertices[i]]);
            }
            result.Uv[f] = uv;
        }
        var slid=(KiwiModelMesh)result.Build();
        ModelCornerNormalDeformation.FollowFaces(slid,previousFaceNormals,slid.vertices,source.Vertices);
        return slid;
    }

    private static void ExpandedFace(Topology result,ModelMeshOperations.Snapshot source,int f,Dictionary<(int,int),int> midpoints,int pinOffset)
    {
        var face=new List<int>();var coordinates=new List<Vector2>();var pins=new List<byte>();int[] old=source.Faces[f];
        byte Pin(int corner){int index=pinOffset+corner;return (uint)index<(uint)source.UvPins.Length?source.UvPins[index]:(byte)0;}
        for(int i=0;i<old.Length;i++){int j=(i+1)%old.Length;byte startPin=Pin(i),endPin=Pin(j);face.Add(old[i]);coordinates.Add(source.Uv[f][i]);pins.Add(startPin);if(midpoints.TryGetValue(EdgeKey(old[i],old[j]),out int midpoint)){face.Add(midpoint);coordinates.Add((source.Uv[f][i]+source.Uv[f][j])*.5f);pins.Add(startPin!=0&&endPin!=0?(byte)1:(byte)0);}}
        int[] expanded=face.ToArray();
        result.AddFace(expanded,coordinates.ToArray(),source.Materials[f],normalSourceFace:f,pins:pins.ToArray(),
            colors:result.SampleSourceColors(f,expanded));
    }
    public Resource catmull_clark(Resource mesh)
    {
        using var meshOperations = new ModelMeshOperations();
        Resource Fallback(string reason)
        {
            var unchanged = meshOperations.copy_mesh(mesh);
            unchanged.SetMeta("boolean_error", reason);
            return unchanged;
        }
        var source = new ModelMeshOperations.Snapshot(mesh);
        var pinOffsets=new int[source.Faces.Length];for(int face=1;face<pinOffsets.Length;face++)pinOffsets[face]=pinOffsets[face-1]+source.Faces[face-1].Length;
        if (source.Faces.Length == 0 || source.Faces.Length > 20000)
            return Fallback("Catmull-Clark requires a non-empty mesh with at most 20,000 faces. Source geometry was retained.");
        long cornerCount = source.Faces.Sum(face => (long)face.Length);
        if (cornerCount > 20000 || source.Vertices.Length + cornerCount * 2 > 150000)
            return Fallback("Catmull-Clark exceeds the interactive topology budget. Reduce the input mesh density; source geometry was retained.");

        var edges = Edges(source.Faces);
        var hard = MarkedEdges(source);
        var facePoints = new Vector3[source.Faces.Length];
        var faceUvs = new Vector2[source.Faces.Length];
        var facePointSums = new Vector3[source.Vertices.Length];
        var incidentFaceCounts = new int[source.Vertices.Length];
        for (int face = 0; face < source.Faces.Length; face++)
        {
            int[] vertices = source.Faces[face];
            if (vertices.Length < 3 || face >= source.Uv.Length || source.Uv[face].Length != vertices.Length)
                return Fallback("Catmull-Clark encountered malformed face or UV data. Source geometry was retained.");
            for (int corner = 0; corner < vertices.Length; corner++)
            {
                int vertex = vertices[corner];
                if ((uint)vertex >= (uint)source.Vertices.Length || !source.Vertices[vertex].IsFinite() ||
                    !source.Uv[face][corner].IsFinite())
                    return Fallback("Catmull-Clark encountered invalid vertex or UV data. Source geometry was retained.");
                facePoints[face] += source.Vertices[vertex] / vertices.Length;
                faceUvs[face] += source.Uv[face][corner] / vertices.Length;
            }
        }

        for (int face = 0; face < source.Faces.Length; face++)
        foreach (int vertex in source.Faces[face])
        {
            facePointSums[vertex] += facePoints[face];
            incidentFaceCounts[vertex]++;
        }

        var result = new Topology(source, true) { Smooth = true };
        var edgePoints = new Dictionary<(int, int), int>(edges.Count);
        var edgeMidpointSums = new Vector3[source.Vertices.Length];
        var incidentEdgeCounts = new int[source.Vertices.Length];
        var creaseNeighborA = new int[source.Vertices.Length];
        var creaseNeighborB = new int[source.Vertices.Length];
        var creaseCounts = new byte[source.Vertices.Length];
        foreach (var edge in edges)
        {
            if ((uint)edge.A >= (uint)source.Vertices.Length || (uint)edge.B >= (uint)source.Vertices.Length ||
                edge.Faces.Any(face => (uint)face >= (uint)source.Faces.Length))
                return Fallback("Catmull-Clark encountered malformed edge adjacency. Source geometry was retained.");
            Vector3 a = source.Vertices[edge.A], b = source.Vertices[edge.B];
            Vector3 point = (a + b) * .5f;
            if (edge.Faces.Count == 2 && !hard.Contains(EdgeKey(edge.A, edge.B)))
                point = (a + b + facePoints[edge.Faces[0]] + facePoints[edge.Faces[1]]) * .25f;
            if (!point.IsFinite()) return Fallback("Catmull-Clark produced a non-finite edge point. Source geometry was retained.");
            int index = result.Points.Count;
            edgePoints[EdgeKey(edge.A, edge.B)] = index;
            result.Points.Add(point);
            Vector3 midpoint = (a + b) * .5f;
            edgeMidpointSums[edge.A] += midpoint; edgeMidpointSums[edge.B] += midpoint;
            incidentEdgeCounts[edge.A]++; incidentEdgeCounts[edge.B]++;
            if (edge.Faces.Count != 2 || hard.Contains(EdgeKey(edge.A, edge.B)))
            {
                if (creaseCounts[edge.A] == 0) creaseNeighborA[edge.A] = edge.B;
                else if (creaseCounts[edge.A] == 1) creaseNeighborB[edge.A] = edge.B;
                if (creaseCounts[edge.B] == 0) creaseNeighborA[edge.B] = edge.A;
                else if (creaseCounts[edge.B] == 1) creaseNeighborB[edge.B] = edge.A;
                creaseCounts[edge.A] = (byte)Math.Min(3, creaseCounts[edge.A] + 1);
                creaseCounts[edge.B] = (byte)Math.Min(3, creaseCounts[edge.B] + 1);
            }
        }

        var vertexPoints = new Vector3[source.Vertices.Length];
        for (int vertex = 0; vertex < source.Vertices.Length; vertex++)
        {
            Vector3 original = source.Vertices[vertex];
            int creaseCount = creaseCounts[vertex], faceCount = incidentFaceCounts[vertex], edgeCount = incidentEdgeCounts[vertex];
            if (creaseCount == 2)
            {
                vertexPoints[vertex] = original * .75f +
                    (source.Vertices[creaseNeighborA[vertex]] + source.Vertices[creaseNeighborB[vertex]]) * .125f;
            }
            else if (creaseCount != 0 || faceCount == 0 || edgeCount != faceCount)
            {
                vertexPoints[vertex] = original;
            }
            else
            {
                Vector3 averageFace = facePointSums[vertex] / faceCount;
                Vector3 averageEdge = edgeMidpointSums[vertex] / edgeCount;
                vertexPoints[vertex] = (averageFace + averageEdge * 2 + original * (faceCount - 3)) / faceCount;
            }
            if (!vertexPoints[vertex].IsFinite()) return Fallback("Catmull-Clark produced a non-finite vertex point. Source geometry was retained.");
        }
        for (int vertex = 0; vertex < vertexPoints.Length; vertex++) result.Points[vertex] = vertexPoints[vertex];
        for (int face = 0; face < facePoints.Length; face++) result.Points.Add(facePoints[face]);

        int facePointStart = source.Vertices.Length + edges.Count;
        for (int face = 0; face < source.Faces.Length; face++)
        {
            int[] vertices = source.Faces[face];
            Vector3[]? authoredNormals = face < source.CornerNormals.Length &&
                source.CornerNormals[face].Length == vertices.Length
                ? source.CornerNormals[face].Select(normal => normal.IsFinite() && !normal.IsZeroApprox()
                    ? normal.Normalized() : Vector3.Zero).ToArray() : null;
            if (authoredNormals != null && !authoredNormals.Any(normal => !normal.IsZeroApprox())) authoredNormals = null;
            Vector3[]? FaceVaryingNormals(int corner, int next, int previous)
            {
                if (authoredNormals == null) return null;
                Vector3 Blend(Vector3 first, Vector3 second)
                {
                    if (first.IsZeroApprox()) return second;
                    if (second.IsZeroApprox()) return first;
                    Vector3 sum = first + second;
                    return sum.IsFinite() && !sum.IsZeroApprox() ? sum.Normalized() : first;
                }
                Vector3 average = Vector3.Zero;
                foreach (Vector3 normal in authoredNormals) if (!normal.IsZeroApprox()) average += normal;
                if (!average.IsFinite() || average.IsZeroApprox()) average = authoredNormals.First(normal => !normal.IsZeroApprox());
                else average = average.Normalized();
                return new Vector3[] { authoredNormals[corner], Blend(authoredNormals[corner], authoredNormals[next]),
                    average, Blend(authoredNormals[previous], authoredNormals[corner]) };
            }
            var sourcePins=new byte[vertices.Length];
            for(int index=0;index<vertices.Length;index++){int pin=pinOffsets[face]+index;if((uint)pin<(uint)source.UvPins.Length)sourcePins[index]=source.UvPins[pin];}
            byte facePin=(byte)(Array.TrueForAll(sourcePins,pin=>pin!=0)?1:0);
            for (int corner = 0; corner < vertices.Length; corner++)
            {
                int next = (corner + 1) % vertices.Length, previous = (corner + vertices.Length - 1) % vertices.Length;
                int vertex = vertices[corner];
                int outgoing = edgePoints[EdgeKey(vertex, vertices[next])];
                int incoming = edgePoints[EdgeKey(vertices[previous], vertex)];
                byte currentPin=sourcePins[corner],nextPin=sourcePins[next],previousPin=sourcePins[previous];
                byte edgeOut=(byte)(currentPin!=0&&nextPin!=0?1:0),edgeIn=(byte)(previousPin!=0&&currentPin!=0?1:0);
                result.AddFace(new[] { vertex, outgoing, facePointStart + face, incoming },
                    new[] { source.Uv[face][corner], (source.Uv[face][corner] + source.Uv[face][next]) * .5f,
                        faceUvs[face], (source.Uv[face][previous] + source.Uv[face][corner]) * .5f }, source.Materials[face],
                    normals: FaceVaryingNormals(corner, next, previous),
                    normalSourceFace: authoredNormals == null ? face : -1,
                    pins:new[]{currentPin,edgeOut,facePin,edgeIn},
                    colors:result.SampleSourceColors(face,new[]{vertex,outgoing,facePointStart+face,incoming}));
                if (hard.Contains(EdgeKey(vertex, vertices[next]))) result.MarkHard(vertex, outgoing);
                if (hard.Contains(EdgeKey(vertices[previous], vertex))) result.MarkHard(incoming, vertex);
            }
        }
        var smoothed = (KiwiModelMesh)result.Build();
        TransferUvSeams(source, smoothed, edgePoints);
        return smoothed;
    }
    public Resource subdivide(Resource mesh,int[] selected)
    {
        var source=new ModelMeshOperations.Snapshot(mesh);var pinOffsets=new int[source.Faces.Length];for(int face=1;face<pinOffsets.Length;face++)pinOffsets[face]=pinOffsets[face-1]+source.Faces[face-1].Length;var result=new Topology(source,true){Smooth=source.Smooth};var midpoints=new Dictionary<(int,int),int>();var selectedSet=new HashSet<int>(selected);
        int Mid(int a,int b){var key=EdgeKey(a,b);if(!midpoints.TryGetValue(key,out int index)){index=result.Points.Count;midpoints[key]=index;result.Points.Add((source.Vertices[a]+source.Vertices[b])*.5f);}return index;}
        foreach(var edge in Edges(source.Faces))if(selected.Length==0||edge.Faces.Any(selectedSet.Contains))Mid(edge.A,edge.B);
        for(int f=0;f<source.Faces.Length;f++)
        {
            if(selected.Length>0&&!selectedSet.Contains(f)){ExpandedFace(result,source,f,midpoints,pinOffsets[f]);continue;}
            int[] face=source.Faces[f];int midpoint=result.Points.Count;result.Points.Add(source.Center(f));Vector2 centerUv=Vector2.Zero;foreach(Vector2 corner in source.Uv[f])centerUv+=corner/face.Length;
            var sourcePins=new byte[face.Length];for(int corner=0;corner<face.Length;corner++){int sourcePin=pinOffsets[f]+corner;if((uint)sourcePin<(uint)source.UvPins.Length)sourcePins[corner]=source.UvPins[sourcePin];}byte facePin=(byte)(Array.TrueForAll(sourcePins,pin=>pin!=0)?1:0);
            for(int i=0;i<face.Length;i++)
            {int previous=(i+face.Length-1)%face.Length,next=(i+1)%face.Length;byte currentPin=sourcePins[i],nextPin=sourcePins[next],previousPin=sourcePins[previous];byte edgeOut=(byte)(currentPin!=0&&nextPin!=0?1:0),edgeIn=(byte)(previousPin!=0&&currentPin!=0?1:0);int[] childFace={face[i],Mid(face[i],face[next]),midpoint,Mid(face[i],face[previous])};result.AddFace(childFace,new[]{source.Uv[f][i],(source.Uv[f][i]+source.Uv[f][next])*.5f,centerUv,(source.Uv[f][i]+source.Uv[f][previous])*.5f},source.Materials[f],normalSourceFace:f,pins:new[]{currentPin,edgeOut,facePin,edgeIn},colors:result.SampleSourceColors(f,childFace));}
        }
        var subdivided = (KiwiModelMesh)result.Build();
        TransferHardEdges(source, subdivided, midpoints);
        TransferUvSeams(source, subdivided, midpoints);
        return subdivided;
    }
    public Resource subdivide_edges(Resource mesh,int[] selected)
    {
        var source=new ModelMeshOperations.Snapshot(mesh);var pinOffsets=new int[source.Faces.Length];for(int face=1;face<pinOffsets.Length;face++)pinOffsets[face]=pinOffsets[face-1]+source.Faces[face-1].Length;var result=new Topology(source,true){Smooth=source.Smooth};var midpoints=new Dictionary<(int,int),int>();var edges=Edges(source.Faces);
        foreach(int index in selected){if(index<0||index>=edges.Count)continue;var edge=edges[index];var key=EdgeKey(edge.A,edge.B);if(midpoints.ContainsKey(key))continue;midpoints[key]=result.Points.Count;result.Points.Add((source.Vertices[edge.A]+source.Vertices[edge.B])*.5f);}
        for(int f=0;f<source.Faces.Length;f++)ExpandedFace(result,source,f,midpoints,pinOffsets[f]);
        var subdivided = (KiwiModelMesh)result.Build();
        TransferHardEdges(source, subdivided, midpoints);
        TransferUvSeams(source, subdivided, midpoints);
        return subdivided;
    }

    // Recover the exact input vertices and source face for each subdivision
    // result. The source lists have equal weights: a copied corner has one
    // entry, an edge midpoint two, and a face center one per face corner.
    // Face provenance is essential because coincident corners on different
    // UV or blend-shape seams are not interchangeable.
    internal Settings SubdivisionProvenance(Resource mesh,KiwiModelMesh edited,int[] selected,bool edgesOnly)
    {
        var source=new ModelMeshOperations.Snapshot(mesh);
        var origins=new Godot.Collections.Array<int[]>();
        for(int vertex=0;vertex<source.Vertices.Length;vertex++)origins.Add(new[]{vertex});
        var midpoints=new Dictionary<(int,int),int>();
        var edges=Edges(source.Faces);
        void Mid(int a,int b)
        {
            var edge=EdgeKey(a,b);
            if(midpoints.ContainsKey(edge))return;
            midpoints[edge]=origins.Count;
            origins.Add(new[]{a,b});
        }
        if(edgesOnly)
        {
            foreach(int index in selected)
                if((uint)index<(uint)edges.Count)Mid(edges[index].A,edges[index].B);
        }
        else
        {
            var chosen=new HashSet<int>(selected);
            foreach(var edge in edges)
                if(selected.Length==0||edge.Faces.Any(chosen.Contains))Mid(edge.A,edge.B);
        }
        var selectedFaces=new HashSet<int>(selected);
        var faceOrigins=new List<int>();
        var expectedFaces=new List<int[]>();
        for(int face=0;face<source.Faces.Length;face++)
        {
            var corners=source.Faces[face];
            if(edgesOnly||selected.Length>0&&!selectedFaces.Contains(face))
            {
                var expanded=new List<int>();
                for(int i=0;i<corners.Length;i++)
                {
                    expanded.Add(corners[i]);
                    if(midpoints.TryGetValue(EdgeKey(corners[i],corners[(i+1)%corners.Length]),out int midpoint))expanded.Add(midpoint);
                }
                expectedFaces.Add(expanded.ToArray());faceOrigins.Add(face);
                continue;
            }
            int center=origins.Count;origins.Add((int[])corners.Clone());
            for(int i=0;i<corners.Length;i++)
            {
                int previous=(i+corners.Length-1)%corners.Length,next=(i+1)%corners.Length;
                if(!midpoints.TryGetValue(EdgeKey(corners[i],corners[next]),out int outgoing)||
                   !midpoints.TryGetValue(EdgeKey(corners[i],corners[previous]),out int incoming))return new Settings();
                expectedFaces.Add(new[]{corners[i],outgoing,center,incoming});faceOrigins.Add(face);
            }
        }
        if(origins.Count!=edited.vertices.Length||expectedFaces.Count!=edited.faces.Count)return new Settings();
        for(int face=0;face<expectedFaces.Count;face++)
            if(!expectedFaces[face].SequenceEqual(edited.faces[face]))return new Settings();
        for(int vertex=0;vertex<origins.Count;vertex++)
        {
            var indices=origins[vertex];Vector3 expected=Vector3.Zero;
            foreach(int index in indices)expected+=source.Vertices[index];
            expected/=indices.Length;
            if(expected!=edited.vertices[vertex])return new Settings();
        }
        return new Settings { ["vertex_origins"]=origins,["face_origins"]=faceOrigins.ToArray() };
    }
}
