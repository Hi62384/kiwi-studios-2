using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiRigEditor : RefCounted
{
    public RigEditor _native { get; } = new();

    public static KiwiRigEditor for_session(KiwiModelSession owner) => new() { session = owner };

    public KiwiModelSession? session { get => _native.session as KiwiModelSession; set => _native.session = value; }
    public string rig_id { get => _native.rig_id; set => _native.rig_id = value; }
    public int selected_bone { get => _native.selected_bone; set => _native.selected_bone = value; }
    public bool enabled { get => _native.enabled; set => _native.enabled = value; }
    public string mode { get => _native.mode; set => _native.mode = value; }
    public bool symmetry { get => _native.symmetry; set => _native.symmetry = value; }
    public int symmetry_axis { get => _native.symmetry_axis; set => _native.symmetry_axis = value; }
    public double symmetry_offset { get => _native.symmetry_offset; set => _native.symmetry_offset = value; }
    public bool show_bones { get => _native.show_bones; set => _native.show_bones = value; }
    public bool only_chain { get => _native.only_chain; set => _native.only_chain = value; }
    public bool reach_pose { get => _native.reach_pose; set => _native.reach_pose = value; }
    public bool connected { get => _native.connected; set => _native.connected = value; }
    public bool busy { get => _native.busy; set => _native.busy = value; }
    public string message { get => _native.message; set => _native.message = value; }

    public KiwiModelComponent? rig() => _native.rig() as KiwiModelComponent;

    public Godot.Collections.Array<KiwiModelComponent> meshes() => new(_native.meshes().Cast<KiwiModelComponent>());

    public Aabb bounds() => _native.bounds();

    public KiwiModelComponent? create(string kind, int count) => _native.create(kind, count) as KiwiModelComponent;
    public KiwiModelComponent? create() => create("Flexible chain", 6);
    public KiwiModelComponent? create(string kind) => create(kind, 6);

    public KiwiModelComponent? empty_rig() => _native.empty_rig() as KiwiModelComponent;

    public string bind(string method, int influences) => _native.bind(method, influences);
    public string bind() => bind("Smooth", 4);
    public string bind(string method) => bind(method, 4);

    public string install_bindings(string id, Settings bindings) => _native.install_bindings(id, bindings);

    public bool can_edit_rest() => _native.can_edit_rest();

    public void add(Vector3 head, Vector3 tail, int parent_index) => _native.add(head, tail, parent_index);
    public void add(Vector3 head, Vector3 tail) => add(head, tail, -1);

    public void move_joint(int index, bool end, Vector3 point) => _native.move_joint(index, end, point);

    public void reset_pose(bool all) => _native.reset_pose(all);
    public void reset_pose() => reset_pose(false);
    public void mirror_pose() => _native.mirror_pose();

    public void pose(string channel, Vector3 value) => _native.pose(channel, value);

    public void rename(string title) => _native.rename(title);

    public void parent(int parent_index, bool connect) => _native.parent(parent_index, connect);
    public void parent(int parent_index) => parent(parent_index, false);

    public void delete_bone() => _native.delete_bone();

    public void insert_joint() => _native.insert_joint();

    public void duplicate_chain(bool mirror) => _native.duplicate_chain(mirror);
    public void duplicate_chain() => duplicate_chain(false);

    public void _mirror(KiwiModelComponent armature, int[] chosen, bool reflect) => _native.mirror_chain(armature, chosen, reflect);
    public void _mirror(KiwiModelComponent armature, int[] chosen) => _mirror(armature, chosen, true);

    public Resource preset() => _native.preset();

    public bool load_preset(Resource value, bool fit) => _native.load_preset(value, fit);
    public bool load_preset(Resource value) => load_preset(value, true);

    public string adopt_imported() => _native.adopt_imported();

    public string cleanup(string kind) => _native.cleanup(kind);
    public string cleanup() => cleanup("Fix Weights");

    public void detach() => _native.detach();

    public static Mesh? source(KiwiModelComponent item)
    {
        using var operations = new RigBindingImport();
        return operations.source(item);
    }

    public static void refresh_bindings(KiwiModelDocument document, KiwiModelComponent armature, bool remap, Settings fallback)
    {
        using var operations = new RigBindingWeights();
        operations.refresh_bindings(document, armature, remap, fallback);
    }
    public static void refresh_bindings(KiwiModelDocument document, KiwiModelComponent armature) => refresh_bindings(document, armature, false, new Settings());
    public static void refresh_bindings(KiwiModelDocument document, KiwiModelComponent armature, bool remap) => refresh_bindings(document, armature, remap, new Settings());

    public static void apply_weight_patch(Variant target, Settings patch)
    {
        using var operations = new RigBindingWeights();
        operations.apply_weight_patch(target, patch);
    }

}
