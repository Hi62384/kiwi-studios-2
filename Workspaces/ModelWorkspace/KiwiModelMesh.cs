using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiModelMesh : Resource
{
    [Export] public Vector3[] vertices { get; set; } = Array.Empty<Vector3>();
    [Export] public Godot.Collections.Array<int[]> faces { get; set; } = new();
    [Export] public Godot.Collections.Array<Vector2[]> uv { get; set; } = new();
    // Flattened face-corner flags. A pin is attached to a UV corner rather
    // than a geometric vertex, so seams can pin either side independently.
    [Export] public byte[] uv_pins { get; set; } = Array.Empty<byte>();
    // Packed vertex endpoint pairs. A seam disconnects UV chart adjacency
    // without altering the corner coordinates on either side.
    [Export] public int[] uv_seams { get; set; } = Array.Empty<int>();
    [Export] public int[] materials { get; set; } = Array.Empty<int>();
    [Export] public bool smooth { get; set; }
    // Packed endpoint pairs. Pairs use vertex IDs, independent of face order.
    [Export] public int[] hard_edges { get; set; } = Array.Empty<int>();
    // Optional exact imported normals, stored per polygon corner so vertices
    // shared by a hard edge can retain distinct shading directions.
    [Export] public Godot.Collections.Array<Vector3[]> corner_normals { get; set; } = new();
    // Optional imported vertex colors are stored per polygon corner as well:
    // coincident mesh vertices can carry different colors on either side of a seam.
    [Export] public Godot.Collections.Array<Color[]> corner_colors { get; set; } = new();
    public long _edge_signature { get; set; } = -1;
    public Godot.Collections.Array<Settings> _edge_cache { get; set; } = new();
    private readonly ModelMeshOperations _operations = new();
    public int _vertex_count() => vertices.Length;
    public KiwiModelMesh copy_mesh() => (KiwiModelMesh)_operations.copy_mesh(this);
    public Vector3[] _face_points(int face)
    {
        int[] indices = faces[face]; var points = new Vector3[indices.Length];
        for (int i = 0; i < indices.Length; i++) points[i] = vertices[indices[i]];
        return points;
    }
    public int add_face(int[] indices) => add_face(indices, Array.Empty<Vector2>(), 0);
    public int add_face(int[] indices, Vector2[] corners) => add_face(indices, corners, 0);
    public int add_face(int[] indices, Vector2[] corners, int material)
    {
        faces.Add(indices); var next = materials; Array.Resize(ref next, next.Length + 1);
        next[^1] = material; materials = next;
        if (corners.Length != indices.Length) corners = _operations.face_uv(_face_points(faces.Count - 1));
        uv.Add(corners);
        // A populated pin array is flattened over every face corner. Keep it
        // aligned when callers append topology; new corners start unpinned.
        if (uv_pins.Length > 0)
        {
            byte[] pins = uv_pins;
            Array.Resize(ref pins, pins.Length + indices.Length);
            uv_pins = pins;
        }
        // Optional face-corner attributes are parallel to the face array.
        // Keep their shape valid when callers append a face through the native
        // mesh API; use neutral defaults until the caller supplies authored data.
        if(corner_normals.Count>0)corner_normals.Add(new Vector3[indices.Length]);
        if(corner_colors.Count>0)
        {
            var colors=new Color[indices.Length];Array.Fill(colors,Colors.White);corner_colors.Add(colors);
        }
        return faces.Count - 1;
    }
    public Vector3 center(int face) => _operations.center(_face_points(face));
    public Vector3 normal(int face) => _operations.normal(_face_points(face));
    public Godot.Collections.Array<Settings> edges() => _operations.edges(this);
    public static string edge_key(int a, int b) => new ModelMeshOperations().edge_key(a, b);
    public int[] triangles(int face_index) => _operations.triangles(_face_points(face_index));
    public Vector2 uv_at(int face, Vector3 point) => _operations.uv_at(_face_points(face), uv[face], point);
    public string[] validate() => _operations.validate(this, true);
    public string[] validate(bool thorough) => _operations.validate(this, thorough);
    public ArrayMesh render_mesh() => _operations.render_mesh(this, new Godot.Collections.Array<Material>());
    public ArrayMesh render_mesh(Godot.Collections.Array<Material> surface_materials) => _operations.render_mesh(this, surface_materials);
    public static KiwiModelMesh from_mesh(Mesh? source) => (KiwiModelMesh)new ModelMeshOperations().from_mesh(source);
    public void append_mesh(KiwiModelMesh other) => _operations.append_mesh(this, other, Transform3D.Identity, 0);
    public void append_mesh(KiwiModelMesh other, Transform3D transform) => _operations.append_mesh(this, other, transform, 0);
    public void append_mesh(KiwiModelMesh other, Transform3D transform, int material_offset) => _operations.append_mesh(this, other, transform, material_offset);
    public Aabb bounds() => _operations.bounds(this);
}
