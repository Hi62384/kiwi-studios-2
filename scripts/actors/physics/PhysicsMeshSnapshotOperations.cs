using Godot;
using System;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class PhysicsMeshSnapshotOperations:RefCounted
{
    private readonly ModelMeshOperations _meshes=new();private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    public Settings capture(Control editor, Resource actor, bool depositsOnly)
    {
        string id = actor.Get("id").AsString();
        var physics = editor.Get("physics").As<KiwiTimelinePhysics>();
        using var state = Get(physics.display_states, id, new Settings()).AsGodotDictionary();
        if (state.Count == 0) return new Settings { ["error"] = "No evaluated physics state at this playhead." };
        var timeline = editor.Get("model").As<ActorTimeline>();
        var clip = timeline.clip_for_actor_id(id);
        var runtime = clip == null ? null : editor.Call("_runtime_for_clip", clip.id).As<Node3D>();
        var combined = new KiwiModelMesh();
        var materials = new Godot.Collections.Array<Material>();
        if (runtime is KiwiPowderRuntime powder)
        {
            var points = state["points"].AsVector3Array();
            var ids = Get(state, "powder_ids", System.Array.Empty<int>()).AsInt32Array();
            var phase = Get(state, "powder_phase", System.Array.Empty<byte>()).AsByteArray();
            var radii = state["powder_radii"].AsFloat32Array();
            var spin = Get(state, PowderAngularMotion.Orientations, System.Array.Empty<Vector4>()).AsVector4Array();
            var converted = new (Resource? Mesh, int Vertices)[powder.geometry.Count];
            int vertices = 0;
            for (int i = 0; i < points.Length && i < radii.Length; i++)
            {
                if (depositsOnly && (i >= phase.Length || phase[i] != 1)) continue;
                int grain = ids.Length == points.Length ? ids[i] : i;
                if (!powder.GrainAppearances.TryGetValue(grain, out var look)) continue;
                var (mesh, size) = converted[look.Variant];
                if (mesh == null)
                {
                    mesh = _meshes.from_mesh(powder.geometry[look.Variant]);
                    size = mesh.Get("vertices").AsVector3Array().Length;
                    converted[look.Variant] = (mesh, size);
                }
                vertices += size;
                if (vertices > KiwiPhysicsMeshSnapshot.MaxVertices)
                    return new Settings { ["error"] = "Mesh conversion exceeds 150,000 vertices. Use fewer grains or lower geometry detail." };
                var basis = spin.Length == points.Length
                    ? new Basis(PowderAngularMotion.Orientation(spin[i])) * look.RestBasis : look.RestBasis;
                _meshes.append_mesh(combined, mesh, new Transform3D(basis.Scaled(Vector3.One * radii[i]), points[i]), 0);
            }
            if (powder.batches.Count > 0) materials.Add(powder.batches[0].MaterialOverride!);
        }
        else
        {
            int totalVertices = 0;
            using var nodes = physics.Get("destruction").AsGodotObject().Get("nodes").AsGodotDictionary();
            using var pieces = Get(nodes, id, new GArray()).AsGodotArray();
            foreach (var value in pieces)
            {
                var node = value.As<MeshInstance3D>();
                if (!node.Visible || node.Mesh == null) continue;
                var mesh = _meshes.from_mesh(node.Mesh);
                totalVertices += mesh.Get("vertices").AsVector3Array().Length;
                if (totalVertices > KiwiPhysicsMeshSnapshot.MaxVertices)
                    return new Settings { ["error"] = "Mesh conversion exceeds 150,000 vertices. Use simpler damage geometry." };
                _meshes.append_mesh(combined, mesh, node.GlobalTransform, materials.Count);
                for (int surface = 0; surface < node.Mesh.GetSurfaceCount(); surface++)
                    materials.Add(node.GetActiveMaterial(surface)!);
            }
        }
        if (combined.faces.Count == 0)
            return new Settings { ["error"] = "There is no compatible visible geometry to save at this time." };
        return new Settings { ["error"] = "", ["mesh"] = _meshes.render_mesh(combined, materials), ["editable"] = combined };
    }
    public Settings prompt_prepare(Node owner,RefCounted model,Resource actor,bool depositsOnly){foreach(var node in owner.GetTree().GetNodesInGroup("actor_timeline_editors"))if(node.Get("model").AsGodotObject()==model)return capture((Control)node,actor,depositsOnly);return new Settings{["missing"]=true};}
    public Settings prompt_finish(Settings result,Settings destination){if(Get(destination,"cancelled",true).AsBool())return new Settings{["done"]=true};string path=Get(destination,"path","").AsString();if(path.Length==0)return new Settings{["done"]=true};if(ResourceSaver.Save(result["mesh"].As<Resource>(),path)==Error.Ok){LocalProjectFilesystem.update_root_folder();return new Settings{["done"]=true};}return new Settings{["done"]=false,["error"]="The mesh could not be saved to the chosen location."};}
    public void show_error(Node owner,string error){if(!GodotObject.IsInstanceValid(owner))return;var dialog=new AcceptDialog{Title="Mesh snapshot",DialogText=error};owner.AddChild(dialog);dialog.Confirmed+=dialog.QueueFree;dialog.Canceled+=dialog.QueueFree;dialog.PopupCentered(new Vector2I(380,130));}
}
