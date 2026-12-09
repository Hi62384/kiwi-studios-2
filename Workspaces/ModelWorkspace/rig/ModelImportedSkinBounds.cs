using Godot;
using System;
using System.Collections.Generic;

// Computes the skinned positions in the mesh instance's local coordinates,
// including custom inverse binds and blend shapes, without GPU readback.
internal static class ModelImportedSkinBounds
{
    internal static bool TryCalculate(Mesh mesh,Skin skin,Skeleton3D skeleton,float[] shapeWeights,out Aabb bounds)
        => TryBuild(mesh,skin,skeleton,shapeWeights,false,out bounds,out _);

    internal static TriangleMesh? BuildTriangles(Mesh mesh,Skin skin,Skeleton3D skeleton,float[] shapeWeights)
    {
        if(!TryBuild(mesh,skin,skeleton,shapeWeights,true,out var bounds,out var faces)||faces==null||faces.Count==0)return null;
        var result=new TriangleMesh();result.CreateFromFaces(faces.ToArray());result.SetMeta("kiwi_deformed_bounds",bounds);return result;
    }

    private static bool TryBuild(Mesh mesh,Skin skin,Skeleton3D skeleton,float[] shapeWeights,bool triangles,
        out Aabb bounds,out List<Vector3>? faces)
    {
        bounds=default;faces=triangles?new List<Vector3>():null;
        if(!GodotObject.IsInstanceValid(mesh)||!GodotObject.IsInstanceValid(skin)||
           !GodotObject.IsInstanceValid(skeleton)||!skeleton.IsInsideTree())return false;
        int count=skin.GetBindCount();if(count<=0||count>4096)return false;
        var transforms=new Transform3D[count];
        var prepared=new bool[count];
        bool Prepare(int slot)
        {
            int bone=skin.GetBindBone(slot);
            if(bone<0){string name=skin.GetBindName(slot).ToString();if(name.Length>0)bone=skeleton.FindBone(name);}
            if(bone<0||bone>=skeleton.GetBoneCount())return false;
            transforms[slot]=skeleton.GetBoneGlobalPose(bone)*skin.GetBindPose(slot);
            if(!transforms[slot].IsFinite())return false;
            prepared[slot]=true;return true;
        }
        bool found=false;long totalVertices=0;
        for(int surface=0;surface<mesh.GetSurfaceCount();surface++)
        {
            using var arrays=mesh.SurfaceGetArrays(surface);
            if(arrays.Count<=(int)Mesh.ArrayType.Weights||
               arrays[(int)Mesh.ArrayType.Bones].VariantType!=Variant.Type.PackedInt32Array||
               arrays[(int)Mesh.ArrayType.Weights].VariantType!=Variant.Type.PackedFloat32Array)return false;
            int[] bones=arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
            float[] weights=arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();
            var points=RigBindingGeometry.BlendPoints(mesh,surface,shapeWeights);
            if(points.Length==0||bones.Length!=weights.Length||bones.Length%points.Length!=0)return false;
            totalVertices+=points.Length;if(totalVertices>1_000_000)return false;
            int influences=bones.Length/points.Length;if(influences is not (4 or 8))return false;
            for(int vertex=0;vertex<points.Length;vertex++)
            {
                Vector3 result=Vector3.Zero;
                for(int influence=0;influence<influences;influence++)
                {
                    int index=vertex*influences+influence;float weight=weights[index];
                    if(!float.IsFinite(weight)||weight<0)return false;
                    if(weight==0)continue;
                    int slot=bones[index];if((uint)slot>=(uint)transforms.Length)return false;
                    if(!prepared[slot]&&!Prepare(slot))return false;
                    result+=(transforms[slot]*points[vertex])*weight;
                }
                // The rendered skin matrix is zero when all influences are
                // zero. Godot's skeleton-bake helper instead leaves the source
                // vertex untouched. Preserve the actual weights rather than
                // normalizing them, matching the rendered skin matrix.
                if(!result.IsFinite())return false;
                points[vertex]=result;
                bounds=found?bounds.Expand(result):new Aabb(result,Vector3.Zero);found=true;
            }
            if(triangles)
            {
                if(arrays.Count<=(int)Mesh.ArrayType.Index)return false;
                if(RigBindingGeometry.SurfacePrimitive(mesh,surface)!=Mesh.PrimitiveType.Triangles)return false;
                int[] indices=arrays[(int)Mesh.ArrayType.Index].VariantType==Variant.Type.Nil
                    ? Array.Empty<int>():arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
                int length=indices.Length==0?points.Length:indices.Length;
                if(length%3!=0||(long)faces!.Count+length>1_500_000)return false;
                for(int index=0;index<length;index++)
                {
                    int vertex=indices.Length==0?index:indices[index];
                    if((uint)vertex>=(uint)points.Length)return false;
                    faces.Add(points[vertex]);
                }
            }
        }
        return found&&bounds.Position.IsFinite()&&bounds.Size.IsFinite();
    }
}
