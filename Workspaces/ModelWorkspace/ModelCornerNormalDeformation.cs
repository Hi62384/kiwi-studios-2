using Godot;

internal static class ModelCornerNormalDeformation
{
    internal static Vector3[] CaptureFaceNormals(KiwiModelMesh mesh, Vector3[] vertices)
    {
        var result = new Vector3[mesh.faces.Count];
        for (int faceIndex = 0; faceIndex < mesh.faces.Count; faceIndex++)
            result[faceIndex] = ModelMeshOperations.PolygonNormal(vertices, mesh.faces[faceIndex]).Normalized();
        return result;
    }

    internal static void FollowFaces(KiwiModelMesh mesh, Vector3[] previousFaceNormals, Vector3[] nextVertices, Vector3[]? previousVertices = null)
    {
        if (mesh.corner_normals.Count == 0) return;
        for (int faceIndex = 0; faceIndex < mesh.faces.Count && faceIndex < mesh.corner_normals.Count && faceIndex < previousFaceNormals.Length; faceIndex++)
        {
            int[] face = mesh.faces[faceIndex];
            Vector3[] authored = mesh.corner_normals[faceIndex];
            if (face.Length < 3 || authored.Length != face.Length) continue;
            Vector3 before = previousFaceNormals[faceIndex];
            Vector3 after = ModelMeshOperations.PolygonNormal(nextVertices, face).Normalized();
            if (!before.IsFinite() || !after.IsFinite() || before.IsZeroApprox() || after.IsZeroApprox()) continue;
            var rotation = new Quaternion(before, after);
            // A face normal alone cannot describe rotation within its plane
            // or stretching. Recover a local affine map from a well-spaced
            // pair of original edges when the original positions are known,
            // then apply the inverse transpose to authored corner normals.
            // The normal-axis scale is estimated from area because a surface
            // does not contain independent thickness information.
            Basis? normalMap = null;
            if (previousVertices != null && face[0] >= 0 && face[0] < previousVertices.Length && face[0] < nextVertices.Length)
            {
                int origin=face[0], first=-1, second=-1;
                float longest=0,area=0;
                foreach(int index in face)
                {
                    if((uint)index >= (uint)previousVertices.Length || (uint)index >= (uint)nextVertices.Length) continue;
                    float length=previousVertices[index].DistanceSquaredTo(previousVertices[origin]);
                    if(float.IsFinite(length)&&length>longest){longest=length;first=index;}
                }
                if(first>=0)
                {
                    Vector3 edge=previousVertices[first]-previousVertices[origin];
                    foreach(int index in face)
                    {
                        if((uint)index >= (uint)previousVertices.Length || (uint)index >= (uint)nextVertices.Length) continue;
                        float candidate=edge.Cross(previousVertices[index]-previousVertices[origin]).Length();
                        if(float.IsFinite(candidate)&&candidate>area){area=candidate;second=index;}
                    }
                    if(second>=0&&area>0)
                    {
                        Vector3 oldA=previousVertices[first]-previousVertices[origin],oldB=previousVertices[second]-previousVertices[origin];
                        Vector3 newA=nextVertices[first]-nextVertices[origin],newB=nextVertices[second]-nextVertices[origin];
                        float newArea=newA.Cross(newB).Length();
                        if(oldA.IsFinite()&&oldB.IsFinite()&&newA.IsFinite()&&newB.IsFinite()&&float.IsFinite(newArea)&&newArea>0)
                        {
                            var oldFrame=new Basis(oldA,oldB,before*Mathf.Sqrt(area));
                            var newFrame=new Basis(newA,newB,after*Mathf.Sqrt(newArea));
                            float oldDet=oldFrame.Determinant(),newDet=newFrame.Determinant();
                            if(float.IsFinite(oldDet)&&float.IsFinite(newDet)&&
                                Mathf.Abs(oldDet)>area*Mathf.Sqrt(area)*1e-7f&&Mathf.Abs(newDet)>newArea*Mathf.Sqrt(newArea)*1e-7f)
                            {
                                var map=(newFrame*oldFrame.Inverse()).Inverse().Transposed();
                                if(map.IsFinite())normalMap=map;
                            }
                        }
                    }
                }
            }
            var adjusted = new Vector3[authored.Length];
            for (int corner = 0; corner < authored.Length; corner++)
            {
                Vector3 normal = authored[corner];
                if (!normal.IsFinite() || normal.IsZeroApprox()) { adjusted[corner] = normal; continue; }
                Vector3 transformed = (normalMap.HasValue ? normalMap.Value * normal : rotation * normal).Normalized();
                adjusted[corner] = transformed.IsFinite() ? transformed : normal;
            }
            mesh.corner_normals[faceIndex] = adjusted;
        }
    }
}
