using Godot;
using System;
using System.Linq;
using System.Collections.Generic;

public partial class ModelGeometryOperations : RefCounted
{
    internal sealed class RelaxationTopology
    {
        internal readonly int[][] Neighbors;
        internal readonly int[][] BoundaryNeighbors;
        internal readonly bool[] Boundary;
        internal RelaxationTopology(int[][] neighbors, int[][] boundaryNeighbors, bool[] boundary)
        { Neighbors = neighbors; BoundaryNeighbors = boundaryNeighbors; Boundary = boundary; }
    }

    internal static RelaxationTopology BuildRelaxationTopology(int[][] faces, int vertexCount)
    {
        vertexCount = Math.Max(0, vertexCount);
        var neighbors = new List<int>[vertexCount];
        var boundaryNeighbors = new List<int>[vertexCount];
        var boundary = new bool[vertexCount];
        foreach (var edge in Edges(faces))
        {
            if ((uint)edge.A >= (uint)vertexCount || (uint)edge.B >= (uint)vertexCount || edge.A == edge.B) continue;
            (neighbors[edge.A] ??= new List<int>()).Add(edge.B);
            (neighbors[edge.B] ??= new List<int>()).Add(edge.A);
            if (edge.Faces.Count != 1) continue;
            boundary[edge.A] = boundary[edge.B] = true;
            (boundaryNeighbors[edge.A] ??= new List<int>()).Add(edge.B);
            (boundaryNeighbors[edge.B] ??= new List<int>()).Add(edge.A);
        }
        return new RelaxationTopology(
            neighbors.Select(list => list?.ToArray() ?? Array.Empty<int>()).ToArray(),
            boundaryNeighbors.Select(list => list?.ToArray() ?? Array.Empty<int>()).ToArray(), boundary);
    }

    internal sealed class Topology
    {
        public readonly List<Vector3> Points=new();
        public readonly List<int[]> Faces=new();
        public readonly List<Vector2[]> Uv=new();
        public readonly List<Vector3[]> CornerNormals=new();
        public readonly List<Color[]> CornerColors=new();
        public readonly List<int> Materials=new();
        private readonly int[][] _originalFaces=Array.Empty<int[]>();
        private readonly Vector3[][] _originalCornerNormals=Array.Empty<Vector3[]>();
        private readonly Color[][] _originalCornerColors=Array.Empty<Color[]>();
        private readonly List<int> _normalSourceFaces=new();
        private readonly int[] _hardEdges=Array.Empty<int>();
        private readonly byte[] _originalUvPins=Array.Empty<byte>();
        private readonly int[] _originalUvSeams=Array.Empty<int>();
        private readonly Vector3[] _originalPoints=Array.Empty<Vector3>();
        private readonly HashSet<(int, int)> _extraHardEdges=new();
        private readonly HashSet<(int, int)> _extraUvSeams=new();
        private readonly Dictionary<(int Face,int Corner),byte> _explicitUvPins=new();
        private readonly Dictionary<int,(Vector2[] Polygon,int[] Triangles,int Drop,Vector3 Normal,double PlaneTolerance)> _normalInterpolationCache=new();
        public void MarkHard(int a, int b) { if (a != b) _extraHardEdges.Add((Math.Min(a, b), Math.Max(a, b))); }
        public void MarkUvSeam(int a, int b) { if (a != b) _extraUvSeams.Add((Math.Min(a, b), Math.Max(a, b))); }
        // Some operations reconstruct every vertex and cannot use output
        // indices as identities for the source mesh.
        public bool ReconstructedVertexIndices;
        public bool Smooth;
        public Topology(){}
        public Topology(ModelMeshOperations.Snapshot data) : this(data, false, true) { }
        // Start an output topology with the source attribute context retained.
        // This is used by remeshing/subdivision operations that replace all
        // faces but still need Build() to carry source-corner pins and normals.
        public Topology(ModelMeshOperations.Snapshot data, bool emptyFaces) : this(data, emptyFaces, true) { }
        public Topology(ModelMeshOperations.Snapshot data, bool emptyFaces, bool copyVertices)
        {
            if (copyVertices) Points.AddRange(data.Vertices);
            if (!emptyFaces)
            {
                Faces.AddRange(data.Faces.Select(face=>(int[])face.Clone()));
                Uv.AddRange(data.Uv.Select(corners=>(Vector2[])corners.Clone()));
                Materials.AddRange(data.Materials);
            }
            _originalFaces=data.Faces.Select(face=>(int[])face.Clone()).ToArray();
            _originalCornerNormals=data.CornerNormals.Select(normals=>(Vector3[])normals.Clone()).ToArray();
            _originalCornerColors=data.CornerColors.Select(colors=>(Color[])colors.Clone()).ToArray();
            for(int face=0;!emptyFaces&&face<data.Faces.Length;face++)
            {
                CornerNormals.Add(face<data.CornerNormals.Length&&data.CornerNormals[face].Length==data.Faces[face].Length
                    ?(Vector3[])data.CornerNormals[face].Clone():new Vector3[data.Faces[face].Length]);
                CornerColors.Add(face<data.CornerColors.Length&&data.CornerColors[face].Length==data.Faces[face].Length
                    ?(Color[])data.CornerColors[face].Clone():Array.Empty<Color>());
                _normalSourceFaces.Add(face);
            }
            Smooth=data.Smooth;_hardEdges=data.HardEdges;_originalPoints=data.Vertices;
            _originalUvPins=data.UvPins;_originalUvSeams=data.UvSeams;
        }
        public void Append(Topology other,Transform3D transform,int materialOffset=0)
        {
            int offset=Points.Count;foreach(Vector3 point in other.Points)Points.Add(transform*point);
            double determinant=transform.Basis.Determinant();
            bool reverse=determinant<0;
            double axisVolume=(double)transform.Basis.X.Length()*transform.Basis.Y.Length()*transform.Basis.Z.Length();
            bool invertible=transform.IsFinite()&&double.IsFinite(determinant)&&double.IsFinite(axisVolume)&&axisVolume>0&&Math.Abs(determinant)>axisVolume*1e-7;
            var normalBasis=invertible?transform.Basis.Inverse().Transposed():Basis.Identity;
            var sourcePinOffsets=new int[other._originalFaces.Length];
            for(int face=1;face<sourcePinOffsets.Length;face++)
                sourcePinOffsets[face]=sourcePinOffsets[face-1]+other._originalFaces[face-1].Length;
            for(int f=0;f<other.Faces.Count;f++)
            {
                int[] face=other.Faces[f].Select(index=>index+offset).ToArray();
                Vector2[] corners=(Vector2[])other.Uv[f].Clone();
                Vector3[] normals=f<other.CornerNormals.Count?(Vector3[])other.CornerNormals[f].Clone():new Vector3[face.Length];
                var pins=new byte[face.Length];
                int sourceFace=f<other._normalSourceFaces.Count?other._normalSourceFaces[f]:-1;
                for(int corner=0;corner<pins.Length;corner++)
                {
                    if(other._explicitUvPins.TryGetValue((f,corner),out byte explicitPin))pins[corner]=explicitPin;
                    else if((uint)sourceFace<(uint)other._originalFaces.Length)
                    {
                        int sourceCorner=Array.IndexOf(other._originalFaces[sourceFace],other.Faces[f][corner]);
                        int pinOffset=sourceCorner>=0?sourcePinOffsets[sourceFace]+sourceCorner:-1;
                        if((uint)pinOffset<(uint)other._originalUvPins.Length)pins[corner]=other._originalUvPins[pinOffset];
                    }
                }
                for(int i=0;i<normals.Length;i++)
                {
                    Vector3 normal=invertible?normalBasis*normals[i]:Vector3.Zero;
                    float scale=Math.Max(Math.Abs(normal.X),Math.Max(Math.Abs(normal.Y),Math.Abs(normal.Z)));
                    // Normalize after scaling to avoid treating a valid tiny
                    // inverse-transformed normal as zero or overflowing its
                    // squared length on large transforms.
                    normals[i]=normal.IsFinite()&&float.IsFinite(scale)&&scale>0?(normal/scale).Normalized():Vector3.Zero;
                }
                Color[] colors=f<other.CornerColors.Count&&other.CornerColors[f].Length==face.Length
                    ?(Color[])other.CornerColors[f].Clone():Array.Empty<Color>();
                if(reverse){Array.Reverse(face);Array.Reverse(corners);Array.Reverse(normals);Array.Reverse(colors);Array.Reverse(pins);}
                AddFace(face,corners,other.Materials[f],normals,pins:pins,colors:colors);
            }
            for(int i=0;i+1<other._hardEdges.Length;i+=2)
                if ((uint)other._hardEdges[i] < (uint)other.Points.Count && (uint)other._hardEdges[i+1] < (uint)other.Points.Count)
                    MarkHard(other._hardEdges[i]+offset,other._hardEdges[i+1]+offset);
            foreach(var edge in other._extraHardEdges) MarkHard(edge.Item1+offset,edge.Item2+offset);
            for(int i=0;i+1<other._originalUvSeams.Length;i+=2)
                if((uint)other._originalUvSeams[i]<(uint)other.Points.Count&&(uint)other._originalUvSeams[i+1]<(uint)other.Points.Count)
                    _extraUvSeams.Add((Math.Min(other._originalUvSeams[i]+offset,other._originalUvSeams[i+1]+offset),Math.Max(other._originalUvSeams[i]+offset,other._originalUvSeams[i+1]+offset)));
            foreach(var edge in other._extraUvSeams)_extraUvSeams.Add((edge.Item1+offset,edge.Item2+offset));
        }
        public int AddFace(int[] face,Vector2[]? corners=null,int material=0,Vector3[]? normals=null,int normalSourceFace=-1,byte[]? pins=null,Color[]? colors=null)
        {
            if(corners==null||corners.Length!=face.Length)
            {
                int dominant=(int)Normal(Points,face).Abs().MaxAxisIndex();corners=new Vector2[face.Length];
                for(int i=0;i<face.Length;i++){Vector3 p=Points[face[i]];corners[i]=dominant==0?new Vector2(p.Z,p.Y):dominant==1?new Vector2(p.X,p.Z):new Vector2(p.X,p.Y);}
            }
            Faces.Add(face);Uv.Add(corners);Materials.Add(material);
            CornerNormals.Add(normals!=null&&normals.Length==face.Length?(Vector3[])normals.Clone():new Vector3[face.Length]);
            CornerColors.Add(colors!=null&&colors.Length==face.Length?(Color[])colors.Clone():Array.Empty<Color>());
            _normalSourceFaces.Add(normalSourceFace);
            if(pins!=null&&pins.Length==face.Length)
                for(int corner=0;corner<pins.Length;corner++)_explicitUvPins[(Faces.Count-1,corner)]=pins[corner];
            return Faces.Count-1;
        }
        public void SetFace(int index,int[] face,Vector2[]? corners=null,Vector3[]? normals=null,int? normalSourceFace=null,byte[]? pins=null,Color[]? colors=null)
        {
            if((uint)index>=(uint)Faces.Count)return;
            if(corners==null||corners.Length!=face.Length)
            {
                int dominant=(int)Normal(Points,face).Abs().MaxAxisIndex();corners=new Vector2[face.Length];
                for(int corner=0;corner<face.Length;corner++){Vector3 point=Points[face[corner]];corners[corner]=dominant==0?new Vector2(point.Z,point.Y):dominant==1?new Vector2(point.X,point.Z):new Vector2(point.X,point.Y);}
            }
            Faces[index]=face;Uv[index]=corners;
            CornerNormals[index]=normals!=null&&normals.Length==face.Length?(Vector3[])normals.Clone():new Vector3[face.Length];
            CornerColors[index]=colors!=null&&colors.Length==face.Length?(Color[])colors.Clone():Array.Empty<Color>();
            if(normalSourceFace.HasValue)_normalSourceFaces[index]=normalSourceFace.Value;
            foreach(var key in _explicitUvPins.Keys.Where(key=>key.Face==index).ToArray())_explicitUvPins.Remove(key);
            if(pins!=null&&pins.Length==face.Length)
                for(int corner=0;corner<pins.Length;corner++)_explicitUvPins[(index,corner)]=pins[corner];
        }
        private Vector3 InterpolateSourceEdgeNormal(int sourceFace,Vector3 point)
        {
            if((uint)sourceFace>=(uint)_originalFaces.Length||sourceFace>=_originalCornerNormals.Length)return Vector3.Zero;
            int[] face=_originalFaces[sourceFace];Vector3[] normals=_originalCornerNormals[sourceFace];
            if(face.Length<2||normals.Length!=face.Length||!point.IsFinite()||
                face.Any(vertex=>(uint)vertex>=(uint)_originalPoints.Length))return Vector3.Zero;
            double scale=0,magnitude=Math.Max(Math.Abs((double)point.X),Math.Max(Math.Abs((double)point.Y),Math.Abs((double)point.Z)));
            foreach(int vertex in face)
            {
                Vector3 source=_originalPoints[vertex];magnitude=Math.Max(magnitude,Math.Max(Math.Abs((double)source.X),Math.Max(Math.Abs((double)source.Y),Math.Abs((double)source.Z))));
            }
            for(int corner=0;corner<face.Length;corner++)
            {
                Vector3 a=_originalPoints[face[corner]],b=_originalPoints[face[(corner+1)%face.Length]];
                scale=Math.Max(scale,Math.Max(Math.Abs((double)b.X-a.X),Math.Max(Math.Abs((double)b.Y-a.Y),Math.Abs((double)b.Z-a.Z))));
            }
            if(!double.IsFinite(scale)||!double.IsFinite(magnitude)||scale==0)return Vector3.Zero;
            double tolerance=Math.Max(scale*1e-5,magnitude*2e-7);
            double toleranceSquared=tolerance*tolerance,best=double.PositiveInfinity;Vector3 candidate=Vector3.Zero;
            for(int corner=0;corner<face.Length;corner++)
            {
                Vector3 a=_originalPoints[face[corner]],b=_originalPoints[face[(corner+1)%face.Length]];
                double dx=(double)b.X-a.X,dy=(double)b.Y-a.Y,dz=(double)b.Z-a.Z;
                double px=(double)point.X-a.X,py=(double)point.Y-a.Y,pz=(double)point.Z-a.Z;
                double lengthSquared=dx*dx+dy*dy+dz*dz;if(!double.IsFinite(lengthSquared)||lengthSquared==0)continue;
                double t=(px*dx+py*dy+pz*dz)/lengthSquared;if(t< -1e-5||t>1.00001)continue;t=Math.Clamp(t,0,1);
                double ex=px-dx*t,ey=py-dy*t,ez=pz-dz*t,distance=ex*ex+ey*ey+ez*ez;
                if(!double.IsFinite(distance)||distance>toleranceSquared||distance>=best)continue;
                Vector3 first=normals[corner],last=normals[(corner+1)%face.Length];
                if(!first.IsFinite()||!last.IsFinite()||first.IsZeroApprox()||last.IsZeroApprox())continue;
                Vector3 interpolated=first.Lerp(last,(float)t);
                if(!interpolated.IsFinite()||interpolated.IsZeroApprox())continue;
                best=distance;candidate=interpolated.Normalized();
            }
            return candidate;
        }
        private Vector3 InterpolateSourceNormal(int sourceFace,Vector3 point)
        {
            Vector3 edge=InterpolateSourceEdgeNormal(sourceFace,point);
            if(!edge.IsZeroApprox())return edge;
            if((uint)sourceFace>=(uint)_originalFaces.Length||sourceFace>=_originalCornerNormals.Length||!point.IsFinite())return Vector3.Zero;
            int[] face=_originalFaces[sourceFace];Vector3[] normals=_originalCornerNormals[sourceFace];
            if(face.Length<3||normals.Length!=face.Length||face.Any(vertex=>(uint)vertex>=(uint)_originalPoints.Length))return Vector3.Zero;
            if(!_normalInterpolationCache.TryGetValue(sourceFace,out var cached))
            {
                Vector3 normal=Normal(_originalPoints,face);
                if(!normal.IsFinite()||normal.IsZeroApprox())return Vector3.Zero;
                double scale=0,magnitude=0;Vector3 first=_originalPoints[face[0]];
                foreach(int vertex in face){Vector3 p=_originalPoints[vertex];scale=Math.Max(scale,Math.Max(Math.Abs((double)p.X-first.X),Math.Max(Math.Abs((double)p.Y-first.Y),Math.Abs((double)p.Z-first.Z))));magnitude=Math.Max(magnitude,Math.Max(Math.Abs((double)p.X),Math.Max(Math.Abs((double)p.Y),Math.Abs((double)p.Z))));}
                double planeTolerance=Math.Max(scale*2e-5,magnitude*2e-7);int drop=(int)normal.Abs().MaxAxisIndex();
                Vector2 Project(Vector3 value)=>drop switch{0=>new Vector2(value.Y,value.Z),1=>new Vector2(value.X,value.Z),_=>new Vector2(value.X,value.Y)};
                var polygon=face.Select(vertex=>Project(_originalPoints[vertex])).ToArray();
                using var triangulator=new ModelMeshOperations();
                int[] triangles=triangulator.triangles(face.Select(vertex=>_originalPoints[vertex]).ToArray());
                if(triangles.Length<3)return Vector3.Zero;
                cached=(polygon,triangles,drop,normal,planeTolerance);_normalInterpolationCache[sourceFace]=cached;
            }
            Vector3 origin=_originalPoints[face[0]];
            double planeDistance=(double)cached.Normal.X*((double)point.X-origin.X)+(double)cached.Normal.Y*((double)point.Y-origin.Y)+(double)cached.Normal.Z*((double)point.Z-origin.Z);
            if(!double.IsFinite(planeDistance)||Math.Abs(planeDistance)>cached.PlaneTolerance)return Vector3.Zero;
            Vector2 query=cached.Drop switch{0=>new Vector2(point.Y,point.Z),1=>new Vector2(point.X,point.Z),_=>new Vector2(point.X,point.Y)};
            const float tolerance=2e-5f;
            for(int index=0;index+2<cached.Triangles.Length;index+=3)
            {
                int ia=cached.Triangles[index],ib=cached.Triangles[index+1],ic=cached.Triangles[index+2];
                if((uint)ia>=(uint)face.Length||(uint)ib>=(uint)face.Length||(uint)ic>=(uint)face.Length)continue;
                Vector2 a=cached.Polygon[ia],b=cached.Polygon[ib],c=cached.Polygon[ic];
                double bx=(double)b.X-a.X,by=(double)b.Y-a.Y,cx=(double)c.X-a.X,cy=(double)c.Y-a.Y;
                double qx=(double)query.X-a.X,qy=(double)query.Y-a.Y,denominator=bx*cy-by*cx;
                if(!double.IsFinite(denominator)||denominator==0)continue;
                double wb=(qx*cy-qy*cx)/denominator,wc=(bx*qy-by*qx)/denominator,wa=1-wb-wc;
                if(wa< -tolerance||wb< -tolerance||wc< -tolerance||wa>1+tolerance||wb>1+tolerance||wc>1+tolerance)continue;
                Vector3 na=normals[ia],nb=normals[ib],nc=normals[ic];
                if(!na.IsFinite()||!nb.IsFinite()||!nc.IsFinite()||na.IsZeroApprox()||nb.IsZeroApprox()||nc.IsZeroApprox())return Vector3.Zero;
                Vector3 interpolated=na*(float)wa+nb*(float)wb+nc*(float)wc;
                return interpolated.IsFinite()&&!interpolated.IsZeroApprox()?interpolated.Normalized():Vector3.Zero;
            }
            return Vector3.Zero;
        }
        private Color InterpolateSourceColor(int sourceFace,Vector3 point)
        {
            if((uint)sourceFace>=(uint)_originalFaces.Length||sourceFace>=_originalCornerColors.Length||!point.IsFinite())return Colors.White;
            int[] face=_originalFaces[sourceFace];Color[] colors=_originalCornerColors[sourceFace];
            if(face.Length==0||face.Any(vertex=>(uint)vertex>=(uint)_originalPoints.Length))return Colors.White;
            if(colors.Length!=face.Length)return Colors.White;
            for(int corner=0;corner<face.Length;corner++)
                if(point==_originalPoints[face[corner]])return colors[corner];
            if(!_normalInterpolationCache.TryGetValue(sourceFace,out var cached))
            {
                Vector3 normal=Normal(_originalPoints,face);
                if(!normal.IsFinite()||normal.IsZeroApprox())return Colors.White;
                double scale=0,magnitude=0;Vector3 first=_originalPoints[face[0]];
                foreach(int vertex in face){Vector3 p=_originalPoints[vertex];scale=Math.Max(scale,Math.Max(Math.Abs((double)p.X-first.X),Math.Max(Math.Abs((double)p.Y-first.Y),Math.Abs((double)p.Z-first.Z))));magnitude=Math.Max(magnitude,Math.Max(Math.Abs((double)p.X),Math.Max(Math.Abs((double)p.Y),Math.Abs((double)p.Z))));}
                double planeTolerance=Math.Max(scale*2e-5,magnitude*2e-7);int drop=(int)normal.Abs().MaxAxisIndex();
                Vector2 Project(Vector3 value)=>drop switch{0=>new Vector2(value.Y,value.Z),1=>new Vector2(value.X,value.Z),_=>new Vector2(value.X,value.Y)};
                var polygon=face.Select(vertex=>Project(_originalPoints[vertex])).ToArray();
                using var triangulator=new ModelMeshOperations();
                int[] triangles=triangulator.triangles(face.Select(vertex=>_originalPoints[vertex]).ToArray());
                if(triangles.Length<3)return Colors.White;
                cached=(polygon,triangles,drop,normal,planeTolerance);_normalInterpolationCache[sourceFace]=cached;
            }
            // Project displaced cap/offset vertices onto the source face plane
            // before sampling so extrusions and bevels retain their authored
            // color instead of turning white when they move off the plane.
            Vector3 projectedPoint=point-cached.Normal*cached.Normal.Dot(point-_originalPoints[face[0]]);
            Vector2 query=cached.Drop switch{0=>new Vector2(projectedPoint.Y,projectedPoint.Z),1=>new Vector2(projectedPoint.X,projectedPoint.Z),_=>new Vector2(projectedPoint.X,projectedPoint.Y)};
            const float tolerance=2e-5f;
            for(int index=0;index+2<cached.Triangles.Length;index+=3)
            {
                int ia=cached.Triangles[index],ib=cached.Triangles[index+1],ic=cached.Triangles[index+2];
                if((uint)ia>=(uint)face.Length||(uint)ib>=(uint)face.Length||(uint)ic>=(uint)face.Length)continue;
                Vector2 a=cached.Polygon[ia],b=cached.Polygon[ib],c=cached.Polygon[ic];
                double bx=(double)b.X-a.X,by=(double)b.Y-a.Y,cx=(double)c.X-a.X,cy=(double)c.Y-a.Y;
                double qx=(double)query.X-a.X,qy=(double)query.Y-a.Y,denominator=bx*cy-by*cx;
                if(!double.IsFinite(denominator)||denominator==0)continue;
                double wb=(qx*cy-qy*cx)/denominator,wc=(bx*qy-by*qx)/denominator,wa=1-wb-wc;
                if(wa< -tolerance||wb< -tolerance||wc< -tolerance||wa>1+tolerance||wb>1+tolerance||wc>1+tolerance)continue;
                return colors[ia]*(float)wa+colors[ib]*(float)wb+colors[ic]*(float)wc;
            }
            return Colors.White;
        }
        public Color SampleSourceColor(int sourceFace,Vector3 point)=>InterpolateSourceColor(sourceFace,point);
        public Color[] SampleSourceColors(int sourceFace,int[] face) =>
            face.Select(index=>(uint)index<(uint)Points.Count?InterpolateSourceColor(sourceFace,Points[index]):Colors.White).ToArray();
        public Resource Build()
        {
            var result=new KiwiModelMesh();result.Set("vertices",Points.ToArray());result.Set("faces",new Godot.Collections.Array<int[]>(Faces));result.Set("uv",new Godot.Collections.Array<Vector2[]>(Uv));result.Set("materials",Materials.ToArray());result.Set("smooth",Smooth);
            var savedPins=new byte[Faces.Sum(face=>face.Length)]; var savedSeams=new HashSet<(int,int)>(_extraUvSeams); int pinOffset=0;
            var originalPinOffsets=new int[_originalFaces.Length];
            for(int face=1;face<originalPinOffsets.Length;face++)originalPinOffsets[face]=originalPinOffsets[face-1]+_originalFaces[face-1].Length;
            var originalSeams=new HashSet<(int,int)>();
            for(int edge=0;edge+1<_originalUvSeams.Length;edge+=2)
                originalSeams.Add((Math.Min(_originalUvSeams[edge],_originalUvSeams[edge+1]),Math.Max(_originalUvSeams[edge],_originalUvSeams[edge+1])));
            for(int faceIndex=0;faceIndex<Faces.Count;faceIndex++)
            {
                int[] face=Faces[faceIndex]; int sourceFace=faceIndex<_normalSourceFaces.Count?_normalSourceFaces[faceIndex]:-1;
                if((uint)sourceFace<(uint)_originalFaces.Length)
                {
                    int[] original=_originalFaces[sourceFace];
                    for(int corner=0;corner<face.Length;corner++)
                    {
                        int sourceCorner=ReconstructedVertexIndices?-1:Array.IndexOf(original,face[corner]); int sourcePinOffset=originalPinOffsets[sourceFace];
                        if(_explicitUvPins.TryGetValue((faceIndex,corner),out byte explicitPin))
                            savedPins[pinOffset+corner]=explicitPin;
                        else if(sourceCorner>=0&&sourcePinOffset+sourceCorner<_originalUvPins.Length)
                            savedPins[pinOffset+corner]=_originalUvPins[sourcePinOffset+sourceCorner];
                        int next=(corner+1)%face.Length; int sourceNext=ReconstructedVertexIndices?-1:Array.IndexOf(original,face[next]);
                        if(sourceCorner>=0&&sourceNext>=0&&original.Length>1&&
                            (sourceNext==(sourceCorner+1)%original.Length||sourceCorner==(sourceNext+1)%original.Length)&&
                            originalSeams.Contains((Math.Min(face[corner],face[next]),Math.Max(face[corner],face[next]))))
                            savedSeams.Add((Math.Min(face[corner],face[next]),Math.Max(face[corner],face[next])));
                    }
                }
                else
                {
                    for(int corner=0;corner<face.Length;corner++)
                        if(_explicitUvPins.TryGetValue((faceIndex,corner),out byte explicitPin))
                            savedPins[pinOffset+corner]=explicitPin;
                }
                pinOffset+=face.Length;
            }
            if(savedPins.Any(value=>value!=0))result.uv_pins=savedPins;
            var availableUvEdges=EdgeKeys(Faces); savedSeams.RemoveWhere(edge=>!availableUvEdges.Contains(edge));
            result.uv_seams=savedSeams.OrderBy(edge=>edge.Item1).ThenBy(edge=>edge.Item2).SelectMany(edge=>new[]{edge.Item1,edge.Item2}).ToArray();
            bool hasCustomNormals=(CornerNormals.Count==Faces.Count&&CornerNormals.Any(normals=>normals.Any(normal=>!normal.IsZeroApprox())))||
                _originalCornerNormals.Any(normals=>normals.Any(normal=>!normal.IsZeroApprox()));
            if(hasCustomNormals)
            {
                var savedNormals=new Godot.Collections.Array<Vector3[]>();
                for(int face=0;face<Faces.Count;face++)
                {
                    var current=Faces[face];var normals=face<CornerNormals.Count&&CornerNormals[face].Length==current.Length
                        ?(Vector3[])CornerNormals[face].Clone():new Vector3[current.Length];
                    int sourceFace=face<_normalSourceFaces.Count?_normalSourceFaces[face]:-1;
                    if((uint)sourceFace<(uint)_originalFaces.Length&&sourceFace<_originalCornerNormals.Length&&
                        _originalCornerNormals[sourceFace].Length==_originalFaces[sourceFace].Length)
                    {
                        var original=_originalFaces[sourceFace];Vector3 originalNormal=Normal(_originalPoints,original);
                        Vector3 currentNormal=Normal(Points,current);bool flip=originalNormal.Dot(currentNormal)<0;
                        for(int corner=0;corner<current.Length;corner++)
                        {
                            int sourceCorner=ReconstructedVertexIndices?-1:Array.IndexOf(original,current[corner]);
                            if(sourceCorner>=0)
                            {
                                Vector3 normal=_originalCornerNormals[sourceFace][sourceCorner];
                                normals[corner]=flip?-normal:normal;
                            }
                            else
                            {
                                Vector3 normal=InterpolateSourceNormal(sourceFace,Points[current[corner]]);
                                if(normal.IsFinite()&&!normal.IsZeroApprox())
                                    normals[corner]=flip?-normal:normal;
                                else if(normals[corner].IsFinite()&&!normals[corner].IsZeroApprox())
                                    normals[corner]=flip?-normals[corner]:normals[corner];
                            }
                        }
                    }
                    // New faces can have no source face (for example planar
                    // caps and topology patches). Never serialize zero custom
                    // normals for those corners when the mesh otherwise has
                    // authored normals; use the output face's geometric
                    // normal as the deterministic fallback.
                    Vector3 generatedFallback = Normal(Points, current);
                    if (!generatedFallback.IsFinite() || generatedFallback.IsZeroApprox())
                        generatedFallback = Vector3.Up;
                    for (int corner = 0; corner < normals.Length; corner++)
                        if (!normals[corner].IsFinite() || normals[corner].IsZeroApprox())
                            normals[corner] = generatedFallback;
                    savedNormals.Add(normals);
                }
                result.corner_normals=savedNormals;
            }
            bool hasCustomColors=_originalCornerColors.Any(colors=>colors.Length>0)||CornerColors.Any(colors=>colors.Length>0);
            if(hasCustomColors)
            {
                var savedColors=new Godot.Collections.Array<Color[]>();
                for(int face=0;face<Faces.Count;face++)
                {
                    int[] current=Faces[face];
                    if(face<CornerColors.Count&&CornerColors[face].Length==current.Length)
                    {savedColors.Add((Color[])CornerColors[face].Clone());continue;}
                    int sourceFace=face<_normalSourceFaces.Count?_normalSourceFaces[face]:-1;
                    var colors=Enumerable.Repeat(Colors.White,current.Length).ToArray();
                    if((uint)sourceFace<(uint)_originalFaces.Length&&sourceFace<_originalCornerColors.Length&&
                        _originalCornerColors[sourceFace].Length==_originalFaces[sourceFace].Length)
                    {
                        int[] original=_originalFaces[sourceFace];
                        for(int corner=0;corner<current.Length;corner++)
                        {
                            int sourceCorner=Array.IndexOf(original,current[corner]);
                            colors[corner]=sourceCorner>=0?_originalCornerColors[sourceFace][sourceCorner]:
                                InterpolateSourceColor(sourceFace,Points[current[corner]]);
                        }
                    }
                    savedColors.Add(colors);
                }
                result.corner_colors=savedColors;
            }
            if (_hardEdges.Length == 0 && _extraHardEdges.Count == 0) return result;
            var remaining = EdgeKeys(Faces);
            var hard = new HashSet<(int, int)>();
            for (int i = 0; i + 1 < _hardEdges.Length; i += 2)
            {
                int a = _hardEdges[i], b = _hardEdges[i + 1];
                if ((uint)a >= (uint)Points.Count || (uint)b >= (uint)Points.Count || (uint)a >= (uint)_originalPoints.Length || (uint)b >= (uint)_originalPoints.Length ||
                    !remaining.Contains((Math.Min(a,b),Math.Max(a,b)))) continue;
                hard.Add((Math.Min(a,b),Math.Max(a,b)));
            }
            foreach (var edge in _extraHardEdges) if (remaining.Contains(edge)) hard.Add(edge);
            result.hard_edges = hard.OrderBy(edge => edge.Item1).ThenBy(edge => edge.Item2)
                .SelectMany(edge => new[] { edge.Item1, edge.Item2 }).ToArray();
            return result;
        }
    }
    internal sealed record Edge(int A,int B,List<int> Faces);
    internal static void TransferHardEdges(ModelMeshOperations.Snapshot source, KiwiModelMesh target,
        IReadOnlyDictionary<(int, int), int>? midpoints = null)
    {
        if (source.HardEdges.Length == 0) return;
        var available = EdgeKeys(target.faces);
        var marked = new HashSet<(int, int)>();
        void Add(int a, int b)
        {
            var edge = (Math.Min(a, b), Math.Max(a, b));
            if (available.Contains(edge)) marked.Add(edge);
        }
        for (int i = 0; i + 1 < source.HardEdges.Length; i += 2)
        {
            int a = source.HardEdges[i], b = source.HardEdges[i + 1];
            if ((uint)a >= (uint)source.Vertices.Length || (uint)b >= (uint)source.Vertices.Length ||
                (uint)a >= (uint)target.vertices.Length || (uint)b >= (uint)target.vertices.Length ||
                !target.vertices[a].IsEqualApprox(source.Vertices[a]) || !target.vertices[b].IsEqualApprox(source.Vertices[b])) continue;
            var edge = (Math.Min(a, b), Math.Max(a, b));
            if (midpoints != null && midpoints.TryGetValue(edge, out int midpoint)) { Add(a, midpoint); Add(midpoint, b); }
            else Add(a, b);
        }
        target.hard_edges = marked.OrderBy(edge => edge.Item1).ThenBy(edge => edge.Item2)
            .SelectMany(edge => new[] { edge.Item1, edge.Item2 }).ToArray();
    }
    internal static void TransferUvSeams(ModelMeshOperations.Snapshot source, KiwiModelMesh target,
        IReadOnlyDictionary<(int, int), int>? midpoints = null)
    {
        if (source.UvSeams.Length == 0) return;
        var available = EdgeKeys(target.faces);
        var seams = new HashSet<(int, int)>();
        void Add(int a, int b)
        {
            var edge = (Math.Min(a, b), Math.Max(a, b));
            if (available.Contains(edge)) seams.Add(edge);
        }
        for (int index = 0; index + 1 < source.UvSeams.Length; index += 2)
        {
            int a = source.UvSeams[index], b = source.UvSeams[index + 1];
            if ((uint)a >= (uint)source.Vertices.Length || (uint)b >= (uint)source.Vertices.Length || a == b) continue;
            var edge = (Math.Min(a, b), Math.Max(a, b));
            if (midpoints != null && midpoints.TryGetValue(edge, out int midpoint))
            {
                Add(a, midpoint);
                Add(midpoint, b);
            }
            else Add(a, b);
        }
        target.uv_seams = seams.OrderBy(edge => edge.Item1).ThenBy(edge => edge.Item2)
            .SelectMany(edge => new[] { edge.Item1, edge.Item2 }).ToArray();
    }
    internal static void TransferMappedUvSeams(ModelMeshOperations.Snapshot source, KiwiModelMesh target,
        IReadOnlyDictionary<int, int> mapping)
    {
        if (source.UvSeams.Length == 0) return;
        var available = EdgeKeys(target.faces);
        var seams = new HashSet<(int, int)>();
        int[][]? adjacency = null;
        int pathSearchBudget = 250_000;
        for (int index = 0; index + 1 < source.UvSeams.Length; index += 2)
        {
            int sourceA = source.UvSeams[index], sourceB = source.UvSeams[index + 1];
            if (sourceA == sourceB || !mapping.TryGetValue(sourceA, out int a) || !mapping.TryGetValue(sourceB, out int b) || a == b) continue;
            var mappedEdge = (Math.Min(a, b), Math.Max(a, b));
            if (available.Contains(mappedEdge)) { seams.Add(mappedEdge); continue; }
            adjacency ??= VertexAdjacency(target.faces.ToArray(), target.vertices.Length);
            foreach (var edge in MappedEdgeChain(target.vertices, adjacency, available, a, b, ref pathSearchBudget)) seams.Add(edge);
        }
        target.uv_seams = seams.OrderBy(edge => edge.Item1).ThenBy(edge => edge.Item2)
            .SelectMany(edge => new[] { edge.Item1, edge.Item2 }).ToArray();
    }
    internal static void TransferMappedHardEdges(ModelMeshOperations.Snapshot source, KiwiModelMesh target,
        IReadOnlyDictionary<int, int> mapping)
    {
        if (source.HardEdges.Length == 0) return;
        var available = EdgeKeys(target.faces);
        var marked = new HashSet<(int, int)>();
        int[][]? adjacency = null;
        int pathSearchBudget = 250_000;
        for (int i = 0; i + 1 < source.HardEdges.Length; i += 2)
        {
            if (!mapping.TryGetValue(source.HardEdges[i], out int a) || !mapping.TryGetValue(source.HardEdges[i + 1], out int b) || a == b) continue;
            var mappedEdge = (Math.Min(a, b), Math.Max(a, b));
            if (available.Contains(mappedEdge)) { marked.Add(mappedEdge); continue; }
            adjacency ??= VertexAdjacency(target.faces.ToArray(), target.vertices.Length);
            foreach (var edge in MappedEdgeChain(target.vertices, adjacency, available, a, b, ref pathSearchBudget)) marked.Add(edge);
        }
        target.hard_edges = marked.OrderBy(edge => edge.Item1).ThenBy(edge => edge.Item2)
            .SelectMany(edge => new[] { edge.Item1, edge.Item2 }).ToArray();
    }
    private static int[][] VertexAdjacency(int[][] faces, int vertexCount)
    {
        var edges = new HashSet<(int, int)>();
        foreach (int[] face in faces)
            for (int corner = 0; corner < face.Length; corner++)
            {
                int a = face[corner], b = face[(corner + 1) % face.Length];
                if ((uint)a >= (uint)vertexCount || (uint)b >= (uint)vertexCount || a == b) continue;
                edges.Add((Math.Min(a, b), Math.Max(a, b)));
            }
        var degrees = new int[vertexCount];
        foreach (var (a, b) in edges) { degrees[a]++; degrees[b]++; }
        var adjacency = new int[vertexCount][];
        for (int vertex = 0; vertex < vertexCount; vertex++) adjacency[vertex] = new int[degrees[vertex]];
        Array.Clear(degrees, 0, degrees.Length);
        foreach (var (a, b) in edges) { adjacency[a][degrees[a]++] = b; adjacency[b][degrees[b]++] = a; }
        foreach (var neighbors in adjacency) Array.Sort(neighbors);
        return adjacency;
    }
    private static List<(int, int)> MappedEdgeChain(Vector3[] points, int[][] adjacency,
        HashSet<(int, int)> available, int start, int end, ref int workBudget)
    {
        var direct = (Math.Min(start, end), Math.Max(start, end));
        if (available.Contains(direct)) return new List<(int, int)> { direct };
        var result = new List<(int, int)>();
        if (workBudget <= 0 || (uint)start >= (uint)points.Length || (uint)end >= (uint)points.Length || start == end) return result;
        Vector3 a = points[start], b = points[end], segment = b - a;
        float lengthSquared = segment.LengthSquared();
        if (!float.IsFinite(lengthSquared) || lengthSquared <= 1e-16f) return result;
        float toleranceSquared = Math.Max(1e-14f, lengthSquared * 1e-8f);
        bool OnSegment(int vertex, out float parameter)
        {
            parameter = 0;
            if ((uint)vertex >= (uint)points.Length || !points[vertex].IsFinite()) return false;
            parameter = (points[vertex] - a).Dot(segment) / lengthSquared;
            if (parameter < -1e-5f || parameter > 1.00001f) return false;
            Vector3 closest = a + segment * Mathf.Clamp(parameter, 0, 1);
            return points[vertex].DistanceSquaredTo(closest) <= toleranceSquared;
        }
        var parent = new int[points.Length]; Array.Fill(parent, -2); parent[start] = -1;
        var parameters = new float[points.Length];
        for (int vertex = 0; vertex < points.Length; vertex++)
        {
            if (--workBudget < 0) return result;
            if (OnSegment(vertex, out float parameter)) parameters[vertex] = parameter;
        }
        if (parameters[end] < .999f || !OnSegment(end, out _)) return result;
        var queue = new Queue<int>(); queue.Enqueue(start);
        while (queue.Count > 0 && parent[end] == -2)
        {
            int current = queue.Dequeue();
            foreach (int next in adjacency[current])
            {
                if (--workBudget < 0) return result;
                if (parent[next] != -2 || next != end && !OnSegment(next, out _)) continue;
                if (parameters[next] + 1e-5f < parameters[current]) continue;
                if (next != end && parameters[next] <= parameters[current] + 1e-5f) continue;
                parent[next] = current; queue.Enqueue(next);
            }
        }
        if (parent[end] == -2) return result;
        var path = new List<int>();
        for (int vertex = end; vertex >= 0; vertex = parent[vertex]) path.Add(vertex);
        path.Reverse();
        for (int i = 0; i + 1 < path.Count; i++)
        {
            var edge = (Math.Min(path[i], path[i + 1]), Math.Max(path[i], path[i + 1]));
            if (available.Contains(edge)) result.Add(edge);
        }
        return result;
    }
    internal static List<Edge> Edges(int[][] faces)
    {
        // Keep the public edge-index order explicit. Selection, picking,
        // weighted edits, and preflight budget checks all address edges by
        // this first-seen order; relying on Dictionary.Values enumeration
        // makes that contract implicit and runtime-dependent.
        var lookup=new Dictionary<(int,int),int>();
        var result=new List<Edge>();
        for(int f=0;f<faces.Length;f++)for(int i=0;i<faces[f].Length;i++)
        {
            int a=faces[f][i],b=faces[f][(i+1)%faces[f].Length];
            var key=(Math.Min(a,b),Math.Max(a,b));
            if(!lookup.TryGetValue(key,out int edgeIndex))
            {
                edgeIndex=result.Count;
                lookup.Add(key,edgeIndex);
                result.Add(new Edge(key.Item1,key.Item2,new List<int>()));
            }
            result[edgeIndex].Faces.Add(f);
        }
        return result;
    }
    // Attribute transfer only needs edge membership, not the face adjacency
    // lists used by editing tools. Avoid allocating one list per mesh edge.
    internal static HashSet<(int, int)> EdgeKeys(IEnumerable<int[]> faces)
    {
        var result = new HashSet<(int, int)>();
        foreach (var face in faces)
            for (int i = 0; i < face.Length; i++)
            {
                int a = face[i], b = face[(i + 1) % face.Length];
                result.Add((Math.Min(a, b), Math.Max(a, b)));
            }
        return result;
    }
    internal static Vector3 Normal(IReadOnlyList<Vector3> points,int[] ids)
    {
        return ModelMeshOperations.PolygonNormal(points, ids);
    }
    private static Resource Compact(ModelMeshOperations.Snapshot source,HashSet<int>? omitted)
    {
        var result=new Topology(source,true,false){Smooth=source.Smooth};var used=new Dictionary<int,int>();
        var pins = new List<byte>();
        int sourcePinOffset = 0;
        for(int f=0;f<source.Faces.Length;f++)
        {
            if(omitted?.Contains(f)==true)
            {
                sourcePinOffset += source.Faces[f].Length;
                continue;
            }
            var face=new int[source.Faces[f].Length];
            for(int i=0;i<face.Length;i++){int index=source.Faces[f][i];if(!used.TryGetValue(index,out int mapped)){mapped=result.Points.Count;used[index]=mapped;result.Points.Add(source.Vertices[index]);}face[i]=mapped;}
            result.AddFace(face,f<source.Uv.Length?source.Uv[f]:null,source.Materials[f],
                f<source.CornerNormals.Length?source.CornerNormals[f]:null,normalSourceFace:f,
                colors:f<source.CornerColors.Length?source.CornerColors[f]:null);
            for (int corner = 0; corner < face.Length; corner++)
            {
                int sourcePin = sourcePinOffset + corner;
                pins.Add(sourcePin < source.UvPins.Length ? source.UvPins[sourcePin] : (byte)0);
            }
            sourcePinOffset += face.Length;
        }
        var compacted = (KiwiModelMesh)result.Build();
        TransferMappedHardEdges(source, compacted, used);
        if (pins.Any(value => value != 0)) compacted.uv_pins = pins.ToArray();
        TransferMappedUvSeams(source, compacted, used);
        return compacted;
    }
    public Resource compact(Resource mesh)=>Compact(new ModelMeshOperations.Snapshot(mesh),null);
    public Resource remove_faces(Resource mesh,int[] selected)=>Compact(new ModelMeshOperations.Snapshot(mesh),new HashSet<int>(selected));
    public Resource weld(Resource mesh,double distance) => Weld(mesh, distance, null);
    internal Resource WeldSelected(Resource mesh, double distance, int[] selected) => Weld(mesh, distance, new HashSet<int>(selected));
    internal Resource WeldWithOrigins(Resource mesh,double distance,int[]? selected) =>
        Weld(mesh,distance,selected==null?null:new HashSet<int>(selected),true);
    private Resource Weld(Resource mesh,double distance,HashSet<int>? selected,bool includeOrigins=false)
    {
        var data = new ModelMeshOperations.Snapshot(mesh);
        var result = new Topology(data, true, false) { Smooth = data.Smooth };
        var buckets = new Dictionary<(long, long, long), List<int>>();
        var mapping = new int[data.Vertices.Length];
        double step = double.IsFinite(distance) && distance > 0 ? distance : .000001;
        double maximumSquared = step * step;
        // Use a local origin for cell coordinates so small weld distances also
        // work when an otherwise compact mesh is far from world origin.
        Vector3 origin = data.Vertices.FirstOrDefault(point => point.IsFinite());
        for (int i = 0; i < data.Vertices.Length; i++)
        {
            var p = data.Vertices[i];
            double x = Math.Floor(((double)p.X - origin.X) / step), y = Math.Floor(((double)p.Y - origin.Y) / step), z = Math.Floor(((double)p.Z - origin.Z) / step);
            // Leave extreme or invalid coordinates alone rather than overflowing a cell index.
            bool eligible = (selected == null || selected.Contains(i)) && p.IsFinite() &&
                Math.Abs(x) < 9e15 && Math.Abs(y) < 9e15 && Math.Abs(z) < 9e15;
            int mapped = -1;
            long cx = eligible ? (long)x : 0, cy = eligible ? (long)y : 0, cz = eligible ? (long)z : 0;
            double best = maximumSquared;
            if (eligible)
                for (int dz = -1; dz <= 1; dz++) for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    if (!buckets.TryGetValue((cx + dx, cy + dy, cz + dz), out var candidates)) continue;
                    foreach (int candidate in candidates)
                    {
                        var q = result.Points[candidate];
                        double px = (double)p.X - q.X, py = (double)p.Y - q.Y, pz = (double)p.Z - q.Z;
                        double squared = px * px + py * py + pz * pz;
                        if (squared <= best && (mapped < 0 || squared < best || candidate < mapped))
                        { best = squared; mapped = candidate; }
                    }
                }
            if (mapped < 0)
            {
                mapped = result.Points.Count;
                result.Points.Add(p);
                if (eligible)
                {
                    var cell = (cx, cy, cz);
                    if (!buckets.TryGetValue(cell, out var candidates)) buckets[cell] = candidates = new List<int>();
                    candidates.Add(mapped);
                }
            }
            mapping[i] = mapped;
        }
        var outputPins = new List<byte>();
        var faceOrigins=includeOrigins?new List<int>():null;
        var emittedFaces = new HashSet<WeldFaceKey>();
        int sourcePinOffset = 0;
        for(int f=0;f<data.Faces.Length;f++)
        {
            int facePinOffset = sourcePinOffset;
            sourcePinOffset += data.Faces[f].Length;
            var face=new List<int>();var uv=new List<Vector2>();var uvCounts=new List<int>();var normals=new List<Vector3>();var colors=new List<Color>();var colorCounts=new List<int>();var facePins=new List<byte>();var seen=new HashSet<int>();
            Vector2[] sourceUv=f<data.Uv.Length&&data.Uv[f].Length==data.Faces[f].Length?data.Uv[f]:Array.Empty<Vector2>();
            Vector3[] sourceNormals = f < data.CornerNormals.Length &&
                data.CornerNormals[f].Length == data.Faces[f].Length
                ? data.CornerNormals[f] : Array.Empty<Vector3>();
            Color[] sourceColors = f < data.CornerColors.Length &&
                data.CornerColors[f].Length == data.Faces[f].Length
                ? data.CornerColors[f] : Array.Empty<Color>();
            for(int i=0;i<data.Faces[f].Length;i++)
            {
                int mapped=mapping[data.Faces[f][i]];
                int sourcePin = facePinOffset + i;
                byte pin = sourcePin < data.UvPins.Length ? data.UvPins[sourcePin] : (byte)0;
                if(!seen.Add(mapped))
                {
                    int existing = face.IndexOf(mapped);
                    if (existing >= 0)
                    {
                        // When welded corners collapse into one polygon corner,
                        // combine their authored shading and keep a pin if
                        // either source corner was pinned.
                        if (sourceNormals.Length == data.Faces[f].Length &&
                            sourceNormals[i].IsFinite() && !sourceNormals[i].IsZeroApprox())
                        {
                            Vector3 combined = normals[existing] + sourceNormals[i];
                            if (combined.IsFinite()) normals[existing] = combined;
                        }
                        if(sourceUv.Length==data.Faces[f].Length)
                        {
                            // A pinned UV takes precedence over unpinned
                            // corners. Otherwise average collapsed UVs rather
                            // than arbitrarily keeping the first one.
                            if(pin!=0&&facePins[existing]==0){uv[existing]=sourceUv[i];uvCounts[existing]=1;}
                            else if(pin!=0&&facePins[existing]!=0)
                            {int count=uvCounts[existing];uv[existing]=(uv[existing]*count+sourceUv[i])/(count+1);uvCounts[existing]=count+1;}
                            else if(pin==0&&facePins[existing]==0)
                            {int count=uvCounts[existing];uv[existing]=(uv[existing]*count+sourceUv[i])/(count+1);uvCounts[existing]=count+1;}
                        }
                        if(sourceColors.Length==data.Faces[f].Length)
                        {
                            int count=colorCounts[existing];
                            colors[existing]=count==0?sourceColors[i]:(colors[existing]*count+sourceColors[i])/(count+1);
                            colorCounts[existing]=count+1;
                        }
                        if (pin != 0) facePins[existing] = 1;
                    }
                    continue;
                }
                face.Add(mapped);if(sourceUv.Length>0){uv.Add(sourceUv[i]);uvCounts.Add(1);}
                normals.Add(sourceNormals.Length == data.Faces[f].Length&&sourceNormals[i].IsFinite() ? sourceNormals[i] : Vector3.Zero);
                colors.Add(sourceColors.Length==data.Faces[f].Length?sourceColors[i]:Colors.White);
                colorCounts.Add(sourceColors.Length==data.Faces[f].Length?1:0);
                facePins.Add(pin);
            }
            if(face.Count<3)continue;int[] ids=face.ToArray();if(Normal(result.Points,ids).LengthSquared()<.5f)continue;
            int material = f < data.Materials.Length ? data.Materials[f] : 0;
            Vector2[] faceUv=uv.ToArray();
            Vector3[] faceNormals=sourceNormals.Length == data.Faces[f].Length ? normals.Select(normal=>normal.IsZeroApprox()?Vector3.Zero:normal.Normalized()).ToArray() : Array.Empty<Vector3>();
            Color[] faceColors=sourceColors.Length==data.Faces[f].Length?colors.ToArray():Array.Empty<Color>();
            if (!emittedFaces.Add(new WeldFaceKey(ids,material,faceUv,faceNormals,faceColors,facePins.ToArray()))) continue;
            result.AddFace(ids,faceUv,material,faceNormals.Length>0?faceNormals:null,normalSourceFace:f,
                colors:faceColors.Length>0?faceColors:null);
            outputPins.AddRange(facePins);
            faceOrigins?.Add(f);
        }
        var welded = (KiwiModelMesh)result.Build();
        var vertexMapping = Enumerable.Range(0, mapping.Length).ToDictionary(index => index, index => mapping[index]);
        TransferMappedHardEdges(data, welded, vertexMapping);
        if (outputPins.Any(value => value != 0)) welded.uv_pins = outputPins.ToArray();
        TransferMappedUvSeams(data, welded, vertexMapping);
        if(includeOrigins)
        {
            var groups=new List<int>[welded.vertices.Length];
            for(int i=0;i<groups.Length;i++)groups[i]=new List<int>();
            for(int i=0;i<mapping.Length;i++)groups[mapping[i]].Add(i);
            var origins=new Godot.Collections.Array<int[]>();foreach(var group in groups)origins.Add(group.ToArray());
            welded.SetMeta("weld_source_vertices",origins);
            welded.SetMeta("weld_source_faces",faceOrigins!.ToArray());
        }
        return welded;
    }

    private readonly struct WeldFaceKey : IEquatable<WeldFaceKey>
    {
        private readonly int[] _face;
        private readonly Vector2[] _uv;
        private readonly Vector3[] _normals;
        private readonly Color[] _colors;
        private readonly byte[] _pins;
        private readonly int _material, _start, _hash;

        internal WeldFaceKey(int[] face,int material,Vector2[] uv,Vector3[] normals,Color[] colors,byte[] pins)
        {
            _face=face;_material=material;_uv=uv;_normals=normals;_colors=colors;_pins=pins;
            _start=0;_hash=0;
            for(int index=1;index<face.Length;index++)if(face[index]<face[_start])_start=index;
            // Coincident faces may be deliberate back faces or carry different
            // UVs and shading. Deduplicate only same-winding, identical corners.
            var hash=new HashCode();hash.Add(material);hash.Add(face.Length);
            hash.Add(uv.Length);hash.Add(normals.Length);hash.Add(colors.Length);hash.Add(pins.Length);
            for(int offset=0;offset<face.Length;offset++)
            {
                int i=Index(offset);hash.Add(face[i]);
                if(uv.Length==face.Length)hash.Add(uv[i]);
                if(normals.Length==face.Length)hash.Add(normals[i]);
                if(colors.Length==face.Length)hash.Add(colors[i]);
                if(pins.Length==face.Length)hash.Add(pins[i]);
            }
            _hash=hash.ToHashCode();
        }
        private int Index(int offset)=>(_start+offset)%_face.Length;
        public bool Equals(WeldFaceKey other)
        {
            if(_material!=other._material||_face.Length!=other._face.Length||_hash!=other._hash||
                _uv.Length!=other._uv.Length||_normals.Length!=other._normals.Length||
                _colors.Length!=other._colors.Length||_pins.Length!=other._pins.Length)return false;
            for(int offset=0;offset<_face.Length;offset++)
            {
                int i=Index(offset),j=other.Index(offset);
                if(_face[i]!=other._face[j]||(_uv.Length==_face.Length&&_uv[i]!=other._uv[j])||
                    (_normals.Length==_face.Length&&_normals[i]!=other._normals[j])||
                    (_colors.Length==_face.Length&&_colors[i]!=other._colors[j])||
                    (_pins.Length==_face.Length&&_pins[i]!=other._pins[j]))return false;
            }
            return true;
        }
        public override bool Equals(object? obj)=>obj is WeldFaceKey other&&Equals(other);
        public override int GetHashCode()=>_hash;
    }

    public Resource smooth_mesh(Resource mesh,double strength,int iterations)
    {
        var data = new ModelMeshOperations.Snapshot(mesh);
        var result = new Topology(data);
        var positions = SmoothPositions(data, (float)Math.Clamp(strength, 0, 1), Math.Clamp(iterations, 1, 8), false);
        for (int i = 0; i < positions.Length; i++)
            result.Points[i] = positions[i];
        var smoothed = (KiwiModelMesh)result.Build();
        if (HasAuthoredNormals(data.CornerNormals)) RebuildSmoothCornerNormals(smoothed);
        return smoothed;
    }

    internal Resource SmoothSelectedMesh(Resource mesh, double strength, int[] selected)
    {
        var data = new ModelMeshOperations.Snapshot(mesh);
        var result = new Topology(data);
        var positions = SmoothPositions(data, (float)Math.Clamp(strength, 0, 1), 1, false,
            new HashSet<int>(selected), true);
        for (int i = 0; i < positions.Length; i++) result.Points[i] = positions[i];
        var smoothed = (KiwiModelMesh)result.Build();
        if (HasAuthoredNormals(data.CornerNormals)) RebuildSmoothCornerNormals(smoothed);
        return smoothed;
    }

    private static bool HasAuthoredNormals(Vector3[][] normals) =>
        normals.Any(face => face.Any(normal => normal.IsFinite() && !normal.IsZeroApprox()));

    private static int FindFanRoot(int[] parents, int index)
    {
        while (parents[index] != index)
        {
            parents[index] = parents[parents[index]];
            index = parents[index];
        }
        return index;
    }

    private static void JoinFan(int[] parents, int first, int second)
    {
        int rootFirst = FindFanRoot(parents, first), rootSecond = FindFanRoot(parents, second);
        if (rootFirst != rootSecond) parents[rootSecond] = rootFirst;
    }

    /// <summary>
    /// Rebuilds authored corner normals after a vertex smoothing operation.
    /// Each corner receives the area-weighted normal of its connected smooth
    /// face fan; marked hard edges split that fan so intentional creases stay
    /// crisp while the normals follow the new vertex positions.
    /// </summary>
    private static void RebuildSmoothCornerNormals(KiwiModelMesh mesh)
    {
        Vector3[] points = mesh.vertices;
        int[][] faces = mesh.faces.ToArray();
        if (points.Length == 0 || faces.Length == 0) return;

        var incidentCounts = new int[points.Length];
        int incidentTotal = 0;
        for (int faceIndex = 0; faceIndex < faces.Length; faceIndex++)
        {
            foreach (int vertex in faces[faceIndex])
            {
                if ((uint)vertex >= (uint)points.Length) continue;
                incidentCounts[vertex]++;
                incidentTotal++;
            }
        }
        var incidentOffsets = new int[points.Length + 1];
        for (int vertex = 0; vertex < points.Length; vertex++)
            incidentOffsets[vertex + 1] = incidentOffsets[vertex] + incidentCounts[vertex];
        var incidentFaces = new int[incidentTotal];
        var incidentWrite = (int[])incidentOffsets.Clone();
        for (int faceIndex = 0; faceIndex < faces.Length; faceIndex++)
            foreach (int vertex in faces[faceIndex])
                if ((uint)vertex < (uint)points.Length)
                    incidentFaces[incidentWrite[vertex]++] = faceIndex;

        var hardEdges = new HashSet<(int A, int B)>();
        for (int index = 0; index + 1 < mesh.hard_edges.Length; index += 2)
        {
            int a = mesh.hard_edges[index], b = mesh.hard_edges[index + 1];
            if (a != b) hardEdges.Add((Math.Min(a, b), Math.Max(a, b)));
        }

        var edgeFaces = Edges(faces).ToDictionary(
            edge => (edge.A, edge.B), edge => edge.Faces.ToArray());
        var faceNormals = new Vector3[faces.Length];
        var faceAreas = new double[faces.Length];
        for (int face = 0; face < faces.Length; face++)
        {
            faceNormals[face] = Normal(points, faces[face]);
            int[] polygon = faces[face];
            if (polygon.Length < 3 || (uint)polygon[0] >= (uint)points.Length) continue;
            for (int corner = 1; corner + 1 < polygon.Length; corner++)
                if ((uint)polygon[corner] < (uint)points.Length && (uint)polygon[corner + 1] < (uint)points.Length)
                    faceAreas[face] += (points[polygon[corner]] - points[polygon[0]])
                        .Cross(points[polygon[corner + 1]] - points[polygon[0]]).Length() * .5;
        }

        var cornerNormals = new Godot.Collections.Array<Vector3[]>();
        for (int face = 0; face < faces.Length; face++)
            cornerNormals.Add(new Vector3[faces[face].Length]);

        int maximumValence = incidentCounts.Length == 0 ? 0 : incidentCounts.Max();
        var parents = new int[maximumValence];
        var normalSums = new Vector3[maximumValence];
        for (int vertex = 0; vertex < points.Length; vertex++)
        {
            int start = incidentOffsets[vertex], count = incidentCounts[vertex];
            if (count == 0) continue;
            Array.Clear(normalSums, 0, count);
            for (int index = 0; index < count; index++) parents[index] = index;

            // Two faces belong to the same fan at this vertex only when they
            // share an unmarked edge that also touches this vertex.
            for (int faceSlot = 0; faceSlot < count; faceSlot++)
            {
                int face = incidentFaces[start + faceSlot];
                int[] polygon = faces[face];
                for (int corner = 0; corner < polygon.Length; corner++)
                {
                    if (polygon[corner] != vertex) continue;
                    int previous = polygon[(corner + polygon.Length - 1) % polygon.Length];
                    int next = polygon[(corner + 1) % polygon.Length];
                    for (int side = 0; side < 2; side++)
                    {
                        int neighbor = side == 0 ? previous : next;
                        if (hardEdges.Contains((Math.Min(vertex, neighbor), Math.Max(vertex, neighbor))) ||
                            !edgeFaces.TryGetValue((Math.Min(vertex, neighbor), Math.Max(vertex, neighbor)), out var adjacent))
                            continue;
                        foreach (int otherFace in adjacent)
                        {
                            if (otherFace == face) continue;
                            int otherIndex = -1;
                            for (int index = 0; index < count; index++)
                                if (incidentFaces[start + index] == otherFace) { otherIndex = index; break; }
                            if (otherIndex >= 0) JoinFan(parents, faceSlot, otherIndex);
                        }
                    }
                }
            }

            for (int faceSlot = 0; faceSlot < count; faceSlot++)
            {
                int face = incidentFaces[start + faceSlot];
                Vector3 normal = faceNormals[face];
                if (normal.IsFinite() && !normal.IsZeroApprox())
                {
                    // PolygonNormal is unit length; weight by polygon area so
                    // tiny triangles do not dominate the final vertex normal.
                    int root = FindFanRoot(parents, faceSlot);
                    normalSums[root] += normal * (float)Math.Max(faceAreas[face], 1e-12);
                }
            }

            for (int faceSlot = 0; faceSlot < count; faceSlot++)
            {
                int face = incidentFaces[start + faceSlot];
                Vector3 normal = normalSums[FindFanRoot(parents, faceSlot)];
                if (!normal.IsFinite() || normal.IsZeroApprox()) normal = faceNormals[face];
                int[] polygon = faces[face];
                for (int corner = 0; corner < polygon.Length; corner++)
                    if (polygon[corner] == vertex) cornerNormals[face][corner] = normal.Normalized();
            }
        }
        mesh.corner_normals = cornerNormals;
    }

    internal static Vector3[] SmoothPositions(ModelMeshOperations.Snapshot data, float strength, int iterations, bool tangentOnly,
        ISet<int>? selection = null, bool relaxBoundary = false, RelaxationTopology? topology = null)
    {
        topology ??= BuildRelaxationTopology(data.Faces, data.Vertices.Length);
        if (topology.Neighbors.Length != data.Vertices.Length) topology = BuildRelaxationTopology(data.Faces, data.Vertices.Length);

        Vector3[] read = (Vector3[])data.Vertices.Clone(), write = new Vector3[read.Length];
        Vector3[]? normals = tangentOnly ? new Vector3[read.Length] : null;
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            if (normals != null)
            {
                Array.Clear(normals);
                foreach (int[] face in data.Faces)
                {
                    Vector3 normal = Normal(read, face);
                    foreach (int vertex in face)
                        normals[vertex] += normal;
                }
            }
            Array.Copy(read, write, read.Length);
            for (int vertex = 0; vertex < topology.Neighbors.Length; vertex++)
            {
                int[] adjacent = topology.Neighbors[vertex];
                if (adjacent.Length == 0) continue;
                if (selection != null && !selection.Contains(vertex)) continue;
                var smoothingNeighbors = adjacent;
                if (topology.Boundary[vertex])
                {
                    var boundaryAdjacent = topology.BoundaryNeighbors[vertex];
                    if (!relaxBoundary || boundaryAdjacent.Length != 2)
                        continue;
                    smoothingNeighbors = boundaryAdjacent;
                }
                Vector3 average = Vector3.Zero;
                foreach (int other in smoothingNeighbors)
                    average += read[other] / smoothingNeighbors.Length;
                Vector3 delta = average - read[vertex];
                if (normals != null)
                {
                    Vector3 normal = normals[vertex].Normalized();
                    delta -= normal * delta.Dot(normal);
                }
                write[vertex] = read[vertex] + delta * strength;
            }
            (read, write) = (write, read);
        }
        return read;
    }
}
