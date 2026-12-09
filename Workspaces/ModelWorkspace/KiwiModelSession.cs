using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiModelSession : RefCounted
{
    [Signal] public delegate void changedEventHandler();

    private readonly ModelSessionHistory _history = new();
    private readonly ModelSessionEdits _edits = new();

    public KiwiModelDocument document { get; set; } = new();
    public Godot.Collections.Array<string> selected { get; set; } = new();
    public string mode { get; set; } = "Object";
    public int[] elements { get; set; } = System.Array.Empty<int>();
    public bool dirty { get; set; }
    public long revision { get; set; }
    public long history_revision { get; set; }
    public Godot.Collections.Array<Settings> _undo { get; set; } = new();
    public Godot.Collections.Array<Settings> _redo { get; set; } = new();
    public Settings _gesture { get; set; } = new();
    public string last_command { get; set; } = "";
    public string last_edit_error { get; set; } = "";
    public Variant pending_source_cancel { get; set; }
    public Settings rig_selection { get; set; } = new();
    public Settings rig_multi_selection { get; set; } = new();

    public bool _pending_source_valid() => EngineVariantDispatch.CallableValid(pending_source_cancel);
    public void _invoke_pending_source_cancel()
    {
        using var args = new GArray();
        EngineVariantDispatch.InvokeCallable(pending_source_cancel, args);
    }

    public void _invoke_custom_history(Settings entry, string direction)
    {
        using var args = new GArray();
        if (entry.TryGetValue(direction, out var callback))
            EngineVariantDispatch.InvokeCallable(callback, args);
    }

    public long _history_entry_cost(Settings entry)
    {
        long cost = 0;
        // Imported render meshes are shared between snapshots until an edit replaces
        // them. Charge only resources unique to either side, without GPU readback.
        var beforeMeshes=new System.Collections.Generic.Dictionary<ulong,ArrayMesh>();
        var afterMeshes=new System.Collections.Generic.Dictionary<ulong,ArrayMesh>();
        void CountDocument(string side)
        {
            var document=entry[side].AsGodotDictionary()["document"].As<KiwiModelDocument>();
            foreach(var component in document.components)
            {
                var retained=side=="before"?beforeMeshes:afterMeshes;
                void Track(Mesh? candidate)
                { if(candidate is ArrayMesh array)retained.TryAdd(array.GetInstanceId(),array); }
                Track(component.geometry_source);Track(component.skin_mesh);Track(component.binding?.source_mesh);
                var mesh=component.mesh;
                // Units approximate one Vector3 (12 bytes). Both snapshots own
                // their mesh arrays; face corners and UVs can outnumber vertices.
                if(mesh!=null)
                {
                    cost+=mesh.vertices.Length+(mesh.materials.Length+2L)/3L+(mesh.hard_edges.Length+2L)/3L+
                        (mesh.uv_pins.Length+11L)/12L+(mesh.uv_seams.Length+2L)/3L;
                    foreach(var face in mesh.faces)cost+=(face.Length+2L)/3L;
                    foreach(var uv in mesh.uv)cost+=(uv.Length*2L+2L)/3L;
                    foreach(var normals in mesh.corner_normals)cost+=normals.Length;
                    foreach(var colors in mesh.corner_colors)cost+=(colors.Length*4L+2L)/3L;
                }
                if(component.binding is { } binding)
                {
                    foreach(var indices in binding.indices)cost+=(indices.Length+2L)/3L;
                    foreach(var weights in binding.weights)cost+=(weights.Length+2L)/3L;
                    cost+=binding.vertex_influence_locks.Count*8L;
                }
            }
        }
        CountDocument("before");CountDocument("after");
        void Charge(System.Collections.Generic.Dictionary<ulong,ArrayMesh> own,System.Collections.Generic.Dictionary<ulong,ArrayMesh> other)
        {
            foreach(var pair in own)
            {
                if(other.ContainsKey(pair.Key))continue;
                var array=pair.Value;
                for(int surface=0;surface<array.GetSurfaceCount();surface++)
                {
                    // Conservative estimate for vertex channels, skin data, morph
                    // targets and index data; measured in 12-byte history units.
                    long bytes=(long)array.SurfaceGetArrayLen(surface)*(96L+36L*array.GetBlendShapeCount())+
                        4L*array.SurfaceGetArrayIndexLen(surface);
                    cost+=(bytes+11L)/12L;
                }
            }
        }
        Charge(beforeMeshes,afterMeshes);Charge(afterMeshes,beforeMeshes);
        return cost;
    }

    public KiwiModelComponent? primary() => _history.primary(this) as KiwiModelComponent;
    public virtual Settings snapshot() => _history.snapshot(this);
    public virtual void restore(Settings state) => _history.restore(this, state);
    public void begin() => _history.begin(this);
    public void cancel() => _history.cancel(this);
    public virtual void commit(string label) => _history.commit(this, label);
    public virtual long _signature(KiwiModelDocument data) => _history._signature(data);

    public void action(string label, Variant operation)
    {
        begin();
        using var args = new GArray();
        EngineVariantDispatch.InvokeCallable(operation, args);
        commit(label);
    }

    public void undo() => _history.undo(this);
    public void redo() => _history.redo(this);

    public void custom_action(string label, Variant backward, Variant forward) =>
        custom_action(label, backward, forward, 0);

    public void custom_action(string label, Variant backward, Variant forward, long cost)
    {
        _undo.Add(new Settings { ["label"] = label, ["custom"] = true, ["undo"] = backward, ["redo"] = forward, ["cost"] = cost });
        _redo.Clear();
        _history.finish_custom_action(this, label);
    }

    public void select(string id) => select(id, false);
    public void select(string id, bool additive) => _edits.select(this, id, additive);

    public KiwiModelComponent add(string kind) => add(kind, new Settings(), Vector3.Zero);
    public KiwiModelComponent add(string kind, Settings parameters) => add(kind, parameters, Vector3.Zero);
    public KiwiModelComponent add(string kind, Settings parameters, Vector3 position) =>
        (KiwiModelComponent)_edits.add(this, kind, parameters, position);

    public int[] selected_vertices() => _edits.selected_vertices(this);
    internal int[] SelectedVerticesForEdit() => _edits.SelectedVerticesForEdit(this);
    public string edit_mesh(string kind) => edit_mesh(kind, .2, false);
    public string edit_mesh(string kind, double amount) => edit_mesh(kind, amount, false);
    public string edit_mesh(string kind, double amount, bool preview) => _edits.edit_mesh(this, kind, amount, preview, 1);
    public string edit_mesh(string kind, double amount, bool preview, int bevel_segments) => _edits.edit_mesh(this, kind, amount, preview, bevel_segments);
    public string edit_mesh(string kind, double amount, bool preview, int bevel_segments, double bevel_profile) => _edits.edit_mesh(this, kind, amount, preview, bevel_segments, bevel_profile);
    public string remesh_active(int resolution) => _edits.remesh_active(this, resolution);
    public string complete_weighted_vertex_transform(Resource source_document) => _edits.complete_weighted_vertex_transform(this, source_document);
    public string complete_imported_morph_vertex_transform(Resource source_document) => _edits.complete_imported_morph_vertex_transform(this, source_document);
    public string complete_rigid_vertex_transform(Resource source_document) => _edits.complete_rigid_vertex_transform(this, source_document);
    public string complete_rigid_topology_edit() => _edits.complete_rigid_topology_edit(this);
    public string complete_rigid_face_extrusion(Resource source_document,int[] faces,double amount,bool individual) =>
        _edits.complete_rigid_face_extrusion(this,source_document,faces,amount,individual);
    public string complete_imported_face_extrusion(Resource source_document,int[] faces,double amount,bool individual) =>
        _edits.complete_imported_face_extrusion(this,source_document,faces,amount,individual);
    public string complete_rigid_object_transforms(Resource source_document) => _edits.complete_rigid_object_transforms(this, source_document);
    public string complete_weighted_face_extrusion(Resource source_document, int[] faces, double amount, bool individual) =>
        _edits.complete_weighted_face_extrusion(this, source_document, faces, amount, individual);

    public void duplicate_selected() => duplicate_selected(false);
    public virtual void duplicate_selected(bool preview)
    {
        if(_gesture.Count>0){last_edit_error="Finish the current edit before duplicating.";return;}
        _edits.duplicate_selected(this, preview);
        if(preview&&_gesture.Count>0)_gesture["duplicate_preview"]=true;
    }
    public string mirror_duplicate(int axis, double offset) => _edits.mirror_duplicate(this, axis, offset);
    public bool duplicate_faces(bool preview)
    {
        bool result=mode == "Face" && _edits.DuplicateSelectedFaces(this, preview);
        if(result&&preview&&_gesture.Count>0)_gesture["duplicate_preview"]=true;
        return result;
    }
    public string separate_faces() => _edits.separate_faces(this);

    public void group_selected() => _edits.group_selected(this);
    public void ungroup_selected() => _edits.ungroup_selected(this);
    public void parent_selected() => parent_selected(false);
    public void parent_selected(bool unparent) => _edits.parent_selected(this, unparent);

    public bool can_reparent(Godot.Collections.Array<string> ids, string parent_id) =>
        _edits.can_reparent(this, ids, parent_id);
    public Godot.Collections.Array<string> _reparent_roots(Godot.Collections.Array<string> ids) =>
        _edits._reparent_roots(this, ids);
    public void reparent_components(Godot.Collections.Array<string> ids, string parent_id) =>
        _edits.reparent_components(this, ids, parent_id);
    public bool can_reorder_components(Godot.Collections.Array<string> ids, string target_id) =>
        _edits.can_reorder_components(this, ids, target_id);
    public void reorder_components(Godot.Collections.Array<string> ids, string target_id, bool before) =>
        _edits.reorder_components(this, ids, target_id, before);

    public virtual string delete_selected() => _edits.delete_selected(this);
    public void join_selected() => _edits.join_selected(this);
    internal string AlignComponents(ModelSessionEdits.Alignment operation, int axis) =>
        _edits.AlignComponents(this, operation, axis);
}
