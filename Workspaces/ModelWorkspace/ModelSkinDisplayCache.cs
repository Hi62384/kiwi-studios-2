using Godot;
using System;
using System.Collections.Generic;

// Cached posed editable topology. The skin's per-vertex frames are frozen for
// a gesture; a changed rig or binding invalidates the gesture instead of
// applying an edit through a different pose.
internal sealed class ModelSkinDisplayCache : IDisposable
{
    private KiwiModelComponent? _component, _rig;
    private KiwiModelMesh? _mesh, _display;
    private KiwiRigBinding? _binding;
    private Skeleton3D? _skeleton;
    private MeshInstance3D? _visual;
    private Skin? _skin;
    private Mesh? _source, _visualMesh;
    private ModelSkinEditProjection? _projection;
    private readonly ModelRetopologyDraftResources _changes = new();
    private Transform3D _componentWorld, _skeletonWorld;
    private Transform3D[] _poses=Array.Empty<Transform3D>(), _bindPoses=Array.Empty<Transform3D>(), _rigRests=Array.Empty<Transform3D>();
    private int[] _bindBones=Array.Empty<int>(), _rigParents=Array.Empty<int>();
    private string[] _rigIds=Array.Empty<string>();
    private float[] _weights=Array.Empty<float>();
    private long _bindingRevision, _topologyHash, _structureHash, _pointHash=long.MinValue;

    private static long TopologyHash(KiwiModelMesh mesh)
    {
        using var values=new Godot.Collections.Array { mesh.vertices, mesh.faces, mesh.uv, mesh.materials, mesh.corner_colors, mesh.hard_edges, mesh.uv_seams, mesh.uv_pins };
        return GD.Hash(values);
    }
    private static long StructureHash(KiwiModelMesh mesh)
    {
        using var values=new Godot.Collections.Array { mesh.faces, mesh.uv, mesh.materials, mesh.corner_colors, mesh.hard_edges, mesh.uv_seams, mesh.uv_pins };
        return GD.Hash(values);
    }
    private static bool Same(Transform3D a,Transform3D b) => a.IsEqualApprox(b);
    private bool Valid(KiwiModelViewport canvas, KiwiModelComponent item, bool dragging, bool topologyReplacement=false)
    {
        if (_changes.Dirty || _component != item || (!topologyReplacement && _mesh != item.mesh) || _binding != item.binding ||
            !GodotObject.IsInstanceValid(_mesh) || !GodotObject.IsInstanceValid(_binding) || !GodotObject.IsInstanceValid(_source) ||
            _binding!.revision != _bindingRevision || _binding.source_mesh != _source ||
            !GodotObject.IsInstanceValid(_skeleton) || !_skeleton!.IsInsideTree() ||
            !GodotObject.IsInstanceValid(_skin) || !GodotObject.IsInstanceValid(_visual) || _projection == null || _display == null ||
            canvas.session?.document == null || canvas.session.document.component(item.skeleton_id)!=_rig ||
            !GodotObject.IsInstanceValid(_rig) || !_rig!.is_skeleton || _rig.bones.Count!=_rigIds.Length || _rigIds.Length!=_poses.Length ||
            !canvas.visuals.TryGetValue(item.id,out var currentVisual) || currentVisual.VariantType!=Variant.Type.Object ||
            currentVisual.AsGodotObject()!=_visual || !_visual!.IsInsideTree() ||
            (!dragging && (_visual.Skin!=_skin || _visual.Mesh!=_visualMesh ||
                _visual.GetNodeOrNull<Skeleton3D>(_visual.Skeleton)!=_skeleton)) ||
            ModelSessionEdits.HasActiveModifiers(item) || !Same(canvas.session.document.world_transform(item),_componentWorld) ||
            !Same(_skeleton.GlobalTransform,_skeletonWorld) || _skeleton.GetBoneCount()!=_poses.Length ||
            StructureHash(_mesh!)!=_structureHash) return false;
        for(int index=0;index<_poses.Length;index++)
        {
            if(!Same(_skeleton.GetBoneGlobalPose(index),_poses[index]))return false;
            var bone=_rig!.bones[index];
            if(!bone.TryGetValue("parent",out var parent) || parent.VariantType!=Variant.Type.Int ||
                !bone.TryGetValue("rest",out var rest) || rest.VariantType!=Variant.Type.Transform3D ||
                bone.GetValueOrDefault("id",bone.GetValueOrDefault("name","")).AsString()!=_rigIds[index] ||
                parent.AsInt32()!=_rigParents[index] || !Same(rest.AsTransform3D(),_rigRests[index]))return false;
        }
        if(_skin!.GetBindCount()!=_bindPoses.Length)return false;
        for(int index=0;index<_bindPoses.Length;index++)
            if(_skin.GetBindBone(index)!=_bindBones[index] || !Same(_skin.GetBindPose(index),_bindPoses[index]))return false;
        if(_source is not ArrayMesh source || !ModelViewportPicking.ShapeWeights(item,source).AsSpan().SequenceEqual(_weights))return false;
        return dragging || TopologyHash(_mesh!)==_topologyHash;
    }

    internal KiwiModelMesh? Display(KiwiModelViewport canvas, KiwiModelComponent item, out ModelSkinEditProjection? projection)
    {
        projection=null;
        bool dragging=(canvas._drag || (canvas._pressed && canvas.sculpt.Length>0)) && item.HasMeta("skin_transform_preview");
        if(!Valid(canvas,item,dragging))
        {
            if(dragging)return null;
            Clear();
            var mesh=item.mesh;var binding=item.binding;var document=canvas.session?.document;
            if(mesh==null || binding is not { rigid_bone_id.Length: 0, source_mesh: ArrayMesh source } ||
                document==null || mesh.vertices.Length==0 || mesh.vertices.Length>ModelSkinEditProjection.MaximumVertices ||
                ModelRetopologyFit.Active(item) || ModelSessionEdits.HasActiveModifiers(item) ||
                !canvas.visuals.TryGetValue(item.id,out var raw) || raw.VariantType!=Variant.Type.Object ||
                raw.AsGodotObject() is not MeshInstance3D visual || !GodotObject.IsInstanceValid(visual) ||
                visual.Skin is not Skin skin || visual.GetNodeOrNull<Skeleton3D>(visual.Skeleton) is not { } skeleton ||
                !skeleton.IsInsideTree() || document.component(item.skeleton_id) is not { is_skeleton: true } rig ||
                rig.bones.Count!=skeleton.GetBoneCount() || binding.validate(rig).Length>0 || !ModelViewportPicking.CanonicalSkin(binding,rig,skin)) return null;
            var shapeWeights=ModelViewportPicking.ShapeWeights(item,source);
            var world=document.world_transform(item);var rigWorld=visual.GlobalTransform;
            if(!ModelSkinEditProjection.TryCreate(binding,skeleton,skin,rigWorld,world,mesh.vertices,shapeWeights,out var prepared) || prepared==null) return null;
            using var operations=new ModelMeshOperations();
            _display=(KiwiModelMesh)operations.copy_mesh(mesh);_display.SetMeta("kiwi_skin_display",true);
            _component=item;_mesh=mesh;_binding=binding;_source=source;_skin=skin;_skeleton=skeleton;_visual=visual;_visualMesh=visual.Mesh;_rig=rig;
            _bindBones=new int[skin.GetBindCount()];_bindPoses=new Transform3D[_bindBones.Length];
            for(int index=0;index<_bindBones.Length;index++)
            { _bindBones[index]=skin.GetBindBone(index);_bindPoses[index]=skin.GetBindPose(index); }
            _rigIds=new string[rig.bones.Count];_rigParents=new int[_rigIds.Length];_rigRests=new Transform3D[_rigIds.Length];
            for(int index=0;index<_rigIds.Length;index++)
            { var bone=rig.bones[index];_rigIds[index]=bone.GetValueOrDefault("id",bone.GetValueOrDefault("name","")).AsString();
              _rigParents[index]=bone["parent"].AsInt32();_rigRests[index]=bone["rest"].AsTransform3D(); }
            _changes.Watch(source);_changes.Watch(skin);_changes.Watch(binding);
            _projection=prepared;_weights=shapeWeights;_bindingRevision=binding.revision;
            _componentWorld=world;_skeletonWorld=skeleton.GlobalTransform;_topologyHash=TopologyHash(mesh);_structureHash=StructureHash(mesh);_pointHash=long.MinValue;
            _poses=new Transform3D[skeleton.GetBoneCount()];
            for(int index=0;index<_poses.Length;index++)_poses[index]=skeleton.GetBoneGlobalPose(index);
        }
        using var displayState=new Godot.Collections.Array {item.mesh!.vertices,item.mesh.corner_normals};
        long hash=GD.Hash(displayState);
        if(hash!=_pointHash)
        {
            if(!_projection!.Display(item.mesh.vertices,out var points) ||
                !_projection.TransformNormals(item.mesh,null,out var normals))return null;
            _display!.vertices=points;_display.corner_normals=normals;_pointHash=hash;
        }
        projection=_projection;return _display;
    }

    internal bool FrozenExtrusion(KiwiModelViewport canvas, KiwiModelComponent item, out ModelSkinEditProjection? projection)
    {
        projection=null;
        if(!canvas._extruding || !item.HasMeta("skin_extrusion_preview") || !Valid(canvas,item,true,true))return false;
        projection=_projection;return projection!=null;
    }

    public void Dispose()=>Clear();
    internal void Clear()
    {
        _changes.Clear();
        _display?.Dispose();_display=null;_component=null;_mesh=null;_binding=null;_skeleton=null;_skin=null;_visual=null;_visualMesh=null;_rig=null;_source=null;_projection=null;
        _poses=Array.Empty<Transform3D>();_bindPoses=Array.Empty<Transform3D>();_rigRests=Array.Empty<Transform3D>();_bindBones=Array.Empty<int>();_rigParents=Array.Empty<int>();_rigIds=Array.Empty<string>();_weights=Array.Empty<float>();_pointHash=long.MinValue;
    }
}
