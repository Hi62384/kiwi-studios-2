using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class KiwiModelUvCanvas : Control
{
    public KiwiModelWorkspace? workspace { get; set; }
    internal KiwiModelSession? owner_session { get; set; }
    private KiwiModelSession? _editSession;
    private KiwiModelDocument? _editDocument;
    private Godot.Collections.Dictionary? _editGesture;
    private ulong _editMeshId;
    private Vector2 _cornerDragOffset;
    public string component_id { get; set; } = "";
    public int selected_face { get; set; } = -1;
    public int selected_corner { get; set; } = -1;
    public int selected_island { get; set; } = -1;
    public int selected_seam_a { get; set; } = -1;
    public int selected_seam_b { get; set; } = -1;
    public string interaction_mode { get; set; } = "Corner";
    private bool _dragging;
    private bool _panning;
    private Vector2 _drag_origin;
    private Vector2 _view_offset = Vector2.Zero;
    private float _view_zoom = 1f;
    private Dictionary<int, Vector2[]> _island_before = new();
    private PinLookup? _island_pins;

    [Signal] public delegate void edit_startedEventHandler();
    [Signal] public delegate void edit_changedEventHandler();
    [Signal] public delegate void edit_finishedEventHandler();
    [Signal] public delegate void edit_cancelledEventHandler();
    [Signal] public delegate void edit_blockedEventHandler(string reason);

    private Resource? current_mesh()
    {
        if (workspace == null || !GodotObject.IsInstanceValid(workspace.session) ||
            (owner_session != null && owner_session != workspace.session)) return null;
        var document = workspace.session.Get("document").As<Resource>();
        if (document == null) return null;
        var component = document.Call("component", component_id).As<Resource>();
        if (component == null) return null;
        return component.Get("mesh").As<Resource>();
    }

    private bool BeginEdit(Resource expected)
    {
        if (workspace?.session is not KiwiModelSession session || (owner_session != null && owner_session != session))
        { EmitSignal(SignalName.edit_blocked, "This UV editor belongs to a different model."); return false; }
        if (session._gesture.Count > 0)
        {
            EmitSignal(SignalName.edit_blocked, "Finish the current edit before changing UVs.");
            return false;
        }
        ulong identity = expected.GetInstanceId();
        EmitSignal(SignalName.edit_started);
        var active = current_mesh();
        if (active != null && active.GetInstanceId() == identity && workspace.session == session)
        {
            _editSession=session; _editDocument=session.document; _editMeshId=identity;
            _editGesture=session._gesture.Count>0?session._gesture:null;
            return owner_session==null||_editGesture!=null;
        }
        // Starting an edit can cancel a pending source operation, restoring a
        // different document. Never mutate the stale mesh captured before it.
        EmitSignal(SignalName.edit_cancelled);
        EmitSignal(SignalName.edit_blocked, "The model changed; select the UVs again.");
        return false;
    }

    private bool OwnsEdit()
    {
        return _editSession != null && GodotObject.IsInstanceValid(_editSession) && workspace?.session == _editSession &&
            _editDocument == _editSession.document && _editGesture != null && _editGesture.Count > 0 &&
            ReferenceEquals(_editGesture,_editSession._gesture) && current_mesh()?.GetInstanceId() == _editMeshId;
    }

    private void ResetEdit()
    {
        _dragging=false;_editSession=null;_editDocument=null;_editGesture=null;_editMeshId=0;
        _island_before.Clear();_island_pins=null;
    }

    private void FinishOwnedEdit()
    {
        // Standalone fixture canvases may have no history signal handlers.
        bool finish=OwnsEdit()||(owner_session==null&&_editGesture==null&&_editSession!=null);
        ResetEdit();
        if(finish)EmitSignal(SignalName.edit_finished);
    }

    internal void CancelOwnedEdit()
    {
        bool cancel=OwnsEdit();ResetEdit();
        if(cancel)EmitSignal(SignalName.edit_cancelled);
    }

    private Rect2 uv_rect() => new Rect2(new Vector2(32, 24), (Size - new Vector2(64, 48)).Max(Vector2.One));
    private float view_pixels_per_uv() => Math.Max(1f, Math.Min(uv_rect().Size.X, uv_rect().Size.Y) * _view_zoom);
    private Vector2 view_center() => uv_rect().GetCenter();
    private Vector2 screen_uv(Vector2 uv) => view_center() + (uv - new Vector2(.5f, .5f) + _view_offset) * view_pixels_per_uv();
    private Vector2 point_uv(Vector2 point) => (point - view_center()) / view_pixels_per_uv() + new Vector2(.5f, .5f) - _view_offset;

    public void reset_view()
    {
        _view_zoom = 1f;
        _view_offset = Vector2.Zero;
        QueueRedraw();
    }

    private int[] face_islands(Resource mesh)
    {
        var faces = mesh.Get("faces").AsGodotArray();
        var uvFaces = mesh.Get("uv").AsGodotArray();
        int count = Math.Min(faces.Count, uvFaces.Count);
        var parent = new int[count]; for (int i = 0; i < count; i++) parent[i] = i;
        int Root(int value) { while (parent[value] != value) { parent[value] = parent[parent[value]]; value = parent[value]; } return value; }
        void Join(int a, int b) { a = Root(a); b = Root(b); if (a != b) parent[b] = a; }
        var edges = new Dictionary<(int, int), List<(int Face, Vector2 A, Vector2 B)>>();
        for (int face = 0; face < count; face++)
        {
            var vertices = faces[face].AsInt32Array(); var uv = uvFaces[face].AsVector2Array();
            if (vertices.Length < 3 || vertices.Length != uv.Length) continue;
            for (int corner = 0; corner < vertices.Length; corner++)
            {
                int next = (corner + 1) % vertices.Length; int first = vertices[corner], second = vertices[next];
                var key = (Math.Min(first, second), Math.Max(first, second));
                var value = first <= second ? (face, uv[corner], uv[next]) : (face, uv[next], uv[corner]);
                if (!edges.TryGetValue(key, out var neighbors)) edges[key] = neighbors = new();
                neighbors.Add(value);
            }
        }
        var seamValues = mesh.Get("uv_seams");
        var seams = new HashSet<(int, int)>();
        if (seamValues.VariantType == Variant.Type.PackedInt32Array)
        {
            var packed = seamValues.AsInt32Array();
            for (int index = 0; index + 1 < packed.Length; index += 2)
                seams.Add((Math.Min(packed[index], packed[index + 1]), Math.Max(packed[index], packed[index + 1])));
        }
        foreach (var edge in edges)
        {
            var neighbors = edge.Value;
            if (seams.Contains(edge.Key) || neighbors.Count != 2) continue;
            for (int i = 0; i < neighbors.Count; i++)
                for (int j = i + 1; j < neighbors.Count; j++)
                    if (neighbors[i].A.DistanceSquaredTo(neighbors[j].A) < 1e-10f && neighbors[i].B.DistanceSquaredTo(neighbors[j].B) < 1e-10f)
                        Join(neighbors[i].Face, neighbors[j].Face);
        }
        var islands = new Dictionary<int, int>(); var result = new int[count];
        for (int face = 0; face < count; face++)
        {
            int root = Root(face); if (!islands.TryGetValue(root, out int island)) islands[root] = island = islands.Count;
            result[face] = island;
        }
        return result;
    }

    private int face_at(Vector2 position, Resource mesh)
    {
        var faces = mesh.Get("faces").AsGodotArray(); var uvFaces = mesh.Get("uv").AsGodotArray();
        for (int face = Math.Min(faces.Count, uvFaces.Count) - 1; face >= 0; face--)
        {
            var uv = uvFaces[face].AsVector2Array(); if (uv.Length < 3) continue;
            var polygon = new Vector2[uv.Length]; for (int corner = 0; corner < uv.Length; corner++) polygon[corner] = screen_uv(uv[corner]);
            if (Geometry2D.IsPointInPolygon(position, polygon)) return face;
        }
        return -1;
    }

    private bool find_uv_edge(Vector2 position, Resource mesh, out int a, out int b)
    {
        a = b = -1; var faces = mesh.Get("faces").AsGodotArray(); var uvFaces = mesh.Get("uv").AsGodotArray();
        float best = 10f;
        for (int face = 0; face < Math.Min(faces.Count, uvFaces.Count); face++)
        {
            var vertices = faces[face].AsInt32Array(); var uv = uvFaces[face].AsVector2Array();
            if (vertices.Length < 2 || vertices.Length != uv.Length) continue;
            for (int corner = 0; corner < vertices.Length; corner++)
            {
                int next = (corner + 1) % vertices.Length;
                Vector2 closest = Geometry2D.GetClosestPointToSegment(position, screen_uv(uv[corner]), screen_uv(uv[next]));
                float distance = position.DistanceTo(closest);
                if (distance >= best) continue;
                best = distance; a = vertices[corner]; b = vertices[next]; selected_face = face;
            }
        }
        if (a < 0 || b < 0) { a = b = -1; return false; }
        if (a > b) (a, b) = (b, a);
        return true;
    }

    public bool toggle_selected_seam()
    {
        var mesh = current_mesh(); if (mesh == null || selected_seam_a < 0 || selected_seam_b < 0) return false;
        var existing = mesh.Get("uv_seams"); var edges = existing.VariantType == Variant.Type.PackedInt32Array
            ? existing.AsInt32Array().ToList() : new List<int>();
        bool removed = false;
        for (int index = 0; index + 1 < edges.Count; index += 2)
            if (Math.Min(edges[index], edges[index + 1]) == selected_seam_a && Math.Max(edges[index], edges[index + 1]) == selected_seam_b)
            { edges.RemoveRange(index, 2); removed = true; break; }
        if (!removed) { edges.Add(selected_seam_a); edges.Add(selected_seam_b); }
        if (!BeginEdit(mesh)) return false;
        mesh.Set("uv_seams", edges.ToArray());
        EmitSignal(SignalName.edit_changed); FinishOwnedEdit(); QueueRedraw(); return true;
    }

    private static int corner_offset(Godot.Collections.Array faces, int face, int corner)
    {
        int offset = 0;
        for (int index = 0; index < face && index < faces.Count; index++) offset += faces[index].AsInt32Array().Length;
        return offset + corner;
    }

    private sealed class PinLookup
    {
        private readonly int[] _offsets;
        private readonly byte[] _pins;
        private readonly HashSet<(int Face, int Corner)> _weldedPins = new();
        public PinLookup(Resource mesh, int[]? islands = null)
        {
            var faces = mesh.Get("faces").AsGodotArray();
            _offsets = new int[faces.Count + 1];
            for (int face = 0; face < faces.Count; face++)
                _offsets[face + 1] = _offsets[face] + faces[face].AsInt32Array().Length;
            var value = mesh.Get("uv_pins");
            _pins = value.VariantType == Variant.Type.PackedByteArray ? value.AsByteArray() : Array.Empty<byte>();
            if (islands == null || _pins.Length == 0) return;
            var uvFaces = mesh.Get("uv").AsGodotArray();
            var pinnedVertices = new Dictionary<(int Island, int Vertex), List<Vector2>>();
            int count = Math.Min(islands.Length, Math.Min(faces.Count, uvFaces.Count));
            for (int face = 0; face < count; face++)
            {
                var vertices = faces[face].AsInt32Array(); var uv = uvFaces[face].AsVector2Array();
                for (int corner = 0; corner < Math.Min(vertices.Length, uv.Length); corner++)
                {
                    int pin = _offsets[face] + corner;
                    if ((uint)pin >= (uint)_pins.Length || _pins[pin] == 0) continue;
                    var key = (islands[face], vertices[corner]);
                    if (!pinnedVertices.TryGetValue(key, out var points)) pinnedVertices[key] = points = new();
                    points.Add(uv[corner]);
                }
            }
            if (pinnedVertices.Count == 0) return;
            for (int face = 0; face < count; face++)
            {
                var vertices = faces[face].AsInt32Array(); var uv = uvFaces[face].AsVector2Array();
                for (int corner = 0; corner < Math.Min(vertices.Length, uv.Length); corner++)
                    if (pinnedVertices.TryGetValue((islands[face], vertices[corner]), out var points) &&
                        points.Any(point => point.DistanceSquaredTo(uv[corner]) < 1e-10f))
                        _weldedPins.Add((face, corner));
            }
        }
        public bool IsPinned(int face, int corner)
        {
            if ((uint)face >= (uint)(_offsets.Length - 1) || corner < 0 || corner >= _offsets[face + 1] - _offsets[face]) return false;
            int index = _offsets[face] + corner;
            return ((uint)index < (uint)_pins.Length && _pins[index] != 0) || _weldedPins.Contains((face, corner));
        }
    }

    private bool corner_pinned(int face, int corner)
    {
        var mesh = current_mesh();
        return mesh != null && new PinLookup(mesh, face_islands(mesh)).IsPinned(face, corner);
    }

    private bool island_has_unpinned_corner()
    {
        var mesh = current_mesh(); if (mesh == null) return false;
        var pins = _island_pins ?? new PinLookup(mesh, face_islands(mesh));
        foreach (var face in _island_before)
            for (int corner = 0; corner < face.Value.Length; corner++)
                if (!pins.IsPinned(face.Key, corner)) return true;
        return false;
    }

    public bool toggle_selected_pin()
    {
        var mesh = current_mesh(); if (mesh == null || selected_face < 0 || selected_corner < 0) return false;
        var faces = mesh.Get("faces").AsGodotArray(); var uvFaces = mesh.Get("uv").AsGodotArray();
        if ((uint)selected_face >= (uint)faces.Count || (uint)selected_face >= (uint)uvFaces.Count) return false;
        int count = 0; foreach (var face in faces) count += face.AsInt32Array().Length;
        var existing = mesh.Get("uv_pins"); byte[] pins = existing.VariantType == Variant.Type.PackedByteArray ? existing.AsByteArray() : Array.Empty<byte>();
        if (pins.Length != count) Array.Resize(ref pins, count);
        int[] selectedVertices = faces[selected_face].AsInt32Array();
        Vector2[] selectedUvs = uvFaces[selected_face].AsVector2Array();
        if ((uint)selected_corner >= (uint)selectedVertices.Length || (uint)selected_corner >= (uint)selectedUvs.Length) return false;
        int vertex = selectedVertices[selected_corner]; Vector2 uv = selectedUvs[selected_corner];
        int[] islands = face_islands(mesh);
        if ((uint)selected_face >= (uint)islands.Length) return false;
        int island = islands[selected_face], offset = 0;
        var matches = new List<int>(); bool anyPinned = false;
        for (int face = 0; face < faces.Count; face++)
        {
            int[] vertices = faces[face].AsInt32Array();
            if (face < islands.Length && face < uvFaces.Count && islands[face] == island)
            {
                Vector2[] coordinates = uvFaces[face].AsVector2Array();
                for (int corner = 0; corner < Math.Min(vertices.Length, coordinates.Length); corner++)
                    if (vertices[corner] == vertex && coordinates[corner].DistanceSquaredTo(uv) < 1e-10f)
                    {
                        int pin = offset + corner; matches.Add(pin); anyPinned |= pins[pin] != 0;
                    }
            }
            offset += vertices.Length;
        }
        if (matches.Count == 0) return false;
        if (!BeginEdit(mesh)) return false;
        foreach (int pin in matches) pins[pin] = anyPinned ? (byte)0 : (byte)1;
        mesh.Set("uv_pins", pins);
        EmitSignal(SignalName.edit_changed); FinishOwnedEdit(); QueueRedraw();
        return true;
    }

    public override void _Draw()
    {
        var area = uv_rect();
        DrawRect(new Rect2(Vector2.Zero, Size), new Color("111923"));
        DrawRect(area, new Color("192633"));
        var tileOrigin = screen_uv(Vector2.Zero);
        var tileEnd = screen_uv(Vector2.One);
        var tileRect = new Rect2(tileOrigin, tileEnd - tileOrigin).Abs();
        DrawRect(tileRect, new Color("192633"));
        for (int index = 0; index <= 10; index++)
        {
            float amount = index / 10f;
            var color = index is 0 or 10 ? new Color("7590a0") : new Color("304250");
            DrawLine(screen_uv(new Vector2(amount, 0)), screen_uv(new Vector2(amount, 1)), color, index % 5 == 0 ? 1.25f : 1f);
            DrawLine(screen_uv(new Vector2(0, amount)), screen_uv(new Vector2(1, amount)), color, index % 5 == 0 ? 1.25f : 1f);
        }
        DrawRect(tileRect, new Color("8ea5b0"), false, 1.5f);
        var mesh = current_mesh();
        if (mesh == null) return;
        var faces = mesh.Get("faces").AsGodotArray();
        var uvFaces = mesh.Get("uv").AsGodotArray();
        var pinVariant = mesh.Get("uv_pins"); var pinBytes = pinVariant.VariantType == Variant.Type.PackedByteArray ? pinVariant.AsByteArray() : Array.Empty<byte>();
        var seamVariant = mesh.Get("uv_seams"); var seamEdges = new HashSet<(int, int)>();
        if (seamVariant.VariantType == Variant.Type.PackedInt32Array)
        {
            var packed = seamVariant.AsInt32Array();
            for (int index = 0; index + 1 < packed.Length; index += 2)
                seamEdges.Add((Math.Min(packed[index], packed[index + 1]), Math.Max(packed[index], packed[index + 1])));
        }
        var islandIds = face_islands(mesh);
        int count = Math.Min(faces.Count, uvFaces.Count);
        int pinOffset = 0;
        for (int face = 0; face < count; face++)
        {
            var uv = uvFaces[face].AsVector2Array();
            var faceVertices = faces[face].AsInt32Array();
            if (uv.Length < 2 || faceVertices.Length != uv.Length || uv.Any(point=>!point.IsFinite()))
            { pinOffset += faceVertices.Length; continue; }
            var points = new Vector2[uv.Length + 1];
            for (int corner = 0; corner < uv.Length; corner++) points[corner] = screen_uv(uv[corner]);
            points[^1] = points[0];
            bool activeIsland = interaction_mode == "Island" && face < islandIds.Length && islandIds[face] == selected_island;
            bool activeFace = interaction_mode == "Corner" && face == selected_face;
            if (activeIsland && uv.Length >= 3)
            {
                var fill = new Vector2[uv.Length]; Array.Copy(points, fill, uv.Length);
                DrawColoredPolygon(fill, new Color("61d7ba", .12f));
            }
            DrawPolyline(points, activeIsland || activeFace ? new Color("ffe08a") : new Color("75d9c3"), activeIsland || activeFace ? 2.2f : 1.25f, true);
            for (int corner = 0; corner < uv.Length; corner++)
            {
                var position = screen_uv(uv[corner]);
                int next = (corner + 1) % uv.Length;
                var edge = (Math.Min(faceVertices[corner], faceVertices[next]), Math.Max(faceVertices[corner], faceVertices[next]));
                bool selectedSeam = edge.Item1 == selected_seam_a && edge.Item2 == selected_seam_b;
                if (seamEdges.Contains(edge) || selectedSeam)
                {
                    DrawLine(position, screen_uv(uv[next]), selectedSeam ? new Color("fff0a3") : new Color("ff786e"), selectedSeam ? 4.5f : 3f, true);
                }
                bool active = interaction_mode == "Corner" && face == selected_face && corner == selected_corner;
                int pinIndex = pinOffset + corner;
                bool pinned = (uint)pinIndex < (uint)pinBytes.Length && pinBytes[pinIndex] != 0;
                DrawCircle(position, active ? 6.5f : pinned ? 5f : 3.5f, pinned ? new Color("f0c66e") : active ? new Color("ffb85c") : new Color("e4f6f1"));
                if (pinned) DrawRect(new Rect2(position - new Vector2(3, 3), new Vector2(6, 6)), new Color("704f1a"), false, 1.5f, true);
                if (active) DrawArc(position, 8, 0, Mathf.Tau, 24, new Color("17232b"), 1.5f, true);
            }
            pinOffset += uv.Length;
        }
    }

    private bool find_corner(Vector2 position, out int faceIndex, out int cornerIndex)
    {
        faceIndex = -1; cornerIndex = -1;
        var mesh = current_mesh(); if (mesh == null) return false;
        var uvFaces = mesh.Get("uv").AsGodotArray(); float best = 11f;
        for (int face = 0; face < uvFaces.Count; face++)
        {
            var uv = uvFaces[face].AsVector2Array();
            for (int corner = 0; corner < uv.Length; corner++)
            {
                if (!uv[corner].IsFinite()) continue;
                float distance = position.DistanceTo(screen_uv(uv[corner]));
                if (distance < best) { best = distance; faceIndex = face; cornerIndex = corner; }
            }
        }
        return faceIndex >= 0;
    }

    private void set_corner(Vector2 uv)
    {
        var mesh = current_mesh();
        if (mesh == null || selected_face < 0 || selected_corner < 0) return;
        var uvFaces = mesh.Get("uv").AsGodotArray();
        var meshFaces = mesh.Get("faces").AsGodotArray();
        if ((uint)selected_face >= (uint)uvFaces.Count || (uint)selected_face >= (uint)meshFaces.Count) return;
        var selectedUvs = uvFaces[selected_face].AsVector2Array();
        var selectedVertices = meshFaces[selected_face].AsInt32Array();
        if ((uint)selected_corner >= (uint)selectedUvs.Length || selectedUvs.Length != selectedVertices.Length) return;
        var islands = face_islands(mesh);
        var pins = new PinLookup(mesh, islands);
        if (pins.IsPinned(selected_face, selected_corner)) return;

        // A welded UV point is stored once per face corner in this mesh format.
        // Move every matching copy in the selected island so a continuous chart
        // stays welded, while UV seams and overlapping charts remain independent.
        Vector2 original = selectedUvs[selected_corner];
        int vertex = selectedVertices[selected_corner];
        int island = (uint)selected_face < (uint)islands.Length ? islands[selected_face] : -1;
        for (int face = 0; face < Math.Min(uvFaces.Count, Math.Min(meshFaces.Count, islands.Length)); face++)
        {
            if (islands[face] != island) continue;
            var values = uvFaces[face].AsVector2Array();
            var vertices = meshFaces[face].AsInt32Array();
            if (values.Length != vertices.Length) continue;
            bool changed = false;
            for (int corner = 0; corner < values.Length; corner++)
            {
                if (vertices[corner] != vertex || values[corner].DistanceSquaredTo(original) > 1e-10f || pins.IsPinned(face, corner)) continue;
                values[corner] = uv;
                changed = true;
            }
            if (changed) uvFaces[face] = values;
        }
        EmitSignal(SignalName.edit_changed);
        QueueRedraw();
    }

    private void begin_island_drag(int island)
    {
        var mesh = current_mesh(); if (mesh == null) return;
        selected_island = island; _island_before.Clear();
        var uvFaces = mesh.Get("uv").AsGodotArray(); var islandIds = face_islands(mesh);
        _island_pins = new PinLookup(mesh, islandIds);
        for (int face = 0; face < Math.Min(uvFaces.Count, islandIds.Length); face++)
            if (islandIds[face] == island) _island_before[face] = uvFaces[face].AsVector2Array();
    }

    private void move_island(Vector2 delta)
    {
        var mesh = current_mesh(); if (mesh == null || _island_before.Count == 0) return;
        var uvFaces = mesh.Get("uv").AsGodotArray();
        var pins = _island_pins ?? new PinLookup(mesh, face_islands(mesh));
        foreach (var pair in _island_before)
        {
            if ((uint)pair.Key >= (uint)uvFaces.Count) continue;
            var moved = (Vector2[])pair.Value.Clone();
            for (int corner = 0; corner < moved.Length; corner++)
                if (!pins.IsPinned(pair.Key, corner)) moved[corner] = pair.Value[corner] + delta;
            uvFaces[pair.Key] = moved;
        }
        EmitSignal(SignalName.edit_changed); QueueRedraw();
    }

    public void transform_selected_island(float scale, float radians)
    {
        if(_dragging||!float.IsFinite(scale)||scale<=0||!float.IsFinite(radians))return;
        var mesh = current_mesh(); if (mesh == null || selected_island < 0) return;
        begin_island_drag(selected_island); if (_island_before.Count == 0) return;
        Vector2 center = Vector2.Zero; int total = 0;
        foreach (var values in _island_before.Values) foreach (var point in values) { center += point; total++; }
        if (total == 0) return; center /= total;
        if (!BeginEdit(mesh)) return;
        var uvFaces = mesh.Get("uv").AsGodotArray(); float cosine = Mathf.Cos(radians), sine = Mathf.Sin(radians);
        var pins = _island_pins ?? new PinLookup(mesh, face_islands(mesh));
        foreach (var pair in _island_before)
        {
            var transformed = new Vector2[pair.Value.Length];
            for (int corner = 0; corner < transformed.Length; corner++)
            {
                if (pins.IsPinned(pair.Key, corner)) { transformed[corner] = pair.Value[corner]; continue; }
                Vector2 point = (pair.Value[corner] - center) * scale;
                transformed[corner] = center + new Vector2(point.X * cosine - point.Y * sine, point.X * sine + point.Y * cosine);
            }
            uvFaces[pair.Key] = transformed;
        }
        EmitSignal(SignalName.edit_changed); FinishOwnedEdit(); QueueRedraw();
    }

    public void pack_islands()
    {
        if(_dragging)return;
        var mesh = current_mesh(); if (mesh == null) return;
        byte[] pins = mesh.Get("uv_pins").VariantType == Variant.Type.PackedByteArray
            ? mesh.Get("uv_pins").AsByteArray() : Array.Empty<byte>();
        var uvFaces = mesh.Get("uv").AsGodotArray(); var islandIds = face_islands(mesh);
        int islandCount = islandIds.Length == 0 ? 0 : islandIds.Max() + 1; if (islandCount == 0) return;
        var bounds = new Rect2[islandCount]; var hasBounds = new bool[islandCount]; var pinned = new bool[islandCount]; int pinOffset = 0;
        for (int face = 0; face < Math.Min(uvFaces.Count, islandIds.Length); face++)
        {
            int island = islandIds[face]; var uv = uvFaces[face].AsVector2Array();
            for (int corner = 0; corner < uv.Length; corner++)
            {
                Vector2 point = uv[corner];
                if (!point.IsFinite()) return;
                if (!hasBounds[island]) { bounds[island] = new Rect2(point, Vector2.Zero); hasBounds[island] = true; }
                else bounds[island] = bounds[island].Expand(point);
                if (pinOffset + corner < pins.Length && pins[pinOffset + corner] != 0) pinned[island] = true;
            }
            pinOffset += uv.Length;
        }
        var order = Enumerable.Range(0, islandCount).Where(index => hasBounds[index] && !pinned[index])
            .OrderByDescending(index => bounds[index].Size.Y).ThenByDescending(index => bounds[index].Size.X).ToArray();
        if (order.Length == 0) return;
        if(islandCount>4096){EmitSignal(SignalName.edit_blocked,"Too many UV islands for interactive packing. Pack smaller groups.");return;}
        long packingBudget=10_000_000;bool packingLimited=false;
        const float gap = .008f;

        bool Intersects(Rect2 first, Rect2 second) => first.Position.X < second.End.X && first.End.X > second.Position.X &&
            first.Position.Y < second.End.Y && first.End.Y > second.Position.Y;
        Rect2 Intersection(Rect2 first, Rect2 second)
        {
            Vector2 position = new(Math.Max(first.Position.X, second.Position.X), Math.Max(first.Position.Y, second.Position.Y));
            Vector2 end = new(Math.Min(first.End.X, second.End.X), Math.Min(first.End.Y, second.End.Y));
            return new Rect2(position, new Vector2(Math.Max(0, end.X - position.X), Math.Max(0, end.Y - position.Y)));
        }
        bool Contains(Rect2 outer, Rect2 inner) => outer.Position.X <= inner.Position.X && outer.Position.Y <= inner.Position.Y &&
            outer.End.X >= inner.End.X && outer.End.Y >= inner.End.Y;
        List<Rect2> Subtract(List<Rect2> free, Rect2 occupied)
        {
            var split = new List<Rect2>();
            foreach (var rect in free)
            {
                if (!Intersects(rect, occupied)) { split.Add(rect); continue; }
                if (occupied.Position.X > rect.Position.X) split.Add(new Rect2(rect.Position,
                    new Vector2(occupied.Position.X - rect.Position.X, rect.Size.Y)));
                if (occupied.End.X < rect.End.X) split.Add(new Rect2(new Vector2(occupied.End.X, rect.Position.Y),
                    new Vector2(rect.End.X - occupied.End.X, rect.Size.Y)));
                if (occupied.Position.Y > rect.Position.Y) split.Add(new Rect2(rect.Position,
                    new Vector2(rect.Size.X, occupied.Position.Y - rect.Position.Y)));
                if (occupied.End.Y < rect.End.Y) split.Add(new Rect2(new Vector2(rect.Position.X, occupied.End.Y),
                    new Vector2(rect.Size.X, rect.End.Y - occupied.End.Y)));
            }
            packingBudget-=(long)split.Count*split.Count;
            if(split.Count>4096||packingBudget<0){packingLimited=true;return new List<Rect2>();}
            var keep = new bool[split.Count]; Array.Fill(keep, true);
            for (int first = 0; first < split.Count; first++)
            for (int second = 0; second < split.Count; second++)
                if (first != second && Contains(split[second], split[first]) &&
                    (split[second].Size != split[first].Size || second < first)) { keep[first] = false; break; }
            return split.Where((_, index) => keep[index] && split[index].Size.X > 1e-6f && split[index].Size.Y > 1e-6f).ToList();
        }

        var atlas = new Rect2(Vector2.One * gap, Vector2.One - Vector2.One * (gap * 2));
        var fixedObstacles = new List<Rect2>();
        for (int island = 0; island < islandCount; island++)
        {
            if (!hasBounds[island] || !pinned[island]) continue;
            Rect2 boundsWithGap = new Rect2(bounds[island].Position - Vector2.One * gap,
                bounds[island].Size + Vector2.One * (gap * 2));
            var clipped = Intersection(boundsWithGap, new Rect2(Vector2.Zero, Vector2.One));
            if (clipped.Size.X > 1e-6f && clipped.Size.Y > 1e-6f) fixedObstacles.Add(clipped);
        }
        var freeBase = new List<Rect2> { atlas };
        foreach (var obstacle in fixedObstacles)
        { freeBase = Subtract(freeBase, obstacle);if(packingLimited)break; }
        bool TryPack(float scale, out Vector2[] origins)
        {
            origins = new Vector2[islandCount]; var free = new List<Rect2>(freeBase);
            foreach (int island in order)
            {
                Vector2 packedSize = bounds[island].Size * scale + Vector2.One * gap;
                if (packedSize.X > atlas.Size.X || packedSize.Y > atlas.Size.Y) return false;
                int best = -1; float bestWaste = float.PositiveInfinity;
                for (int index = 0; index < free.Count; index++)
                {
                    var rect = free[index];
                    if (packedSize.X > rect.Size.X || packedSize.Y > rect.Size.Y) continue;
                    float shortSide = Math.Min(rect.Size.X - packedSize.X, rect.Size.Y - packedSize.Y);
                    float waste = rect.Size.X * rect.Size.Y - packedSize.X * packedSize.Y;
                    float score = shortSide * 1000 + waste;
                    if (score < bestWaste) { bestWaste = score; best = index; }
                }
                if (best < 0) return false;
                var placement = new Rect2(free[best].Position, packedSize);
                origins[island] = placement.Position;
                free = Subtract(free, placement);
            }
            return true;
        }
        float low = 0, high = 1; Vector2[] placements = Array.Empty<Vector2>();
        if (packingLimited || !TryPack(0, out placements))
        {EmitSignal(SignalName.edit_blocked,packingLimited?"UV packing exceeded its interactive work budget.":"No room for unpinned UV islands.");return;}
        for (int iteration = 0; iteration < 28; iteration++)
        {
            float middle = (low + high) * .5f;
            if (TryPack(middle, out var trial)) { low = middle; placements = trial; }
            else high = middle;
            if(packingLimited){EmitSignal(SignalName.edit_blocked,"UV packing exceeded its interactive work budget; UVs unchanged.");return;}
        }
        if (low <= 1e-6f) {EmitSignal(SignalName.edit_blocked,"UV islands cannot fit around pinned charts.");return;}
        if (!BeginEdit(mesh)) return;
        for (int face = 0; face < Math.Min(uvFaces.Count, islandIds.Length); face++)
        {
            int island = islandIds[face]; if (pinned[island]) continue; var uv = uvFaces[face].AsVector2Array();
            for (int corner = 0; corner < uv.Length; corner++)
                uv[corner] = placements[island] + (uv[corner] - bounds[island].Position) * low;
            uvFaces[face] = uv;
        }
        EmitSignal(SignalName.edit_changed); FinishOwnedEdit(); QueueRedraw();
    }

    public override void _GuiInput(InputEvent input)
    {
        if(_dragging&&!OwnsEdit()){ResetEdit();QueueRedraw();}
        if (input is InputEventMouseButton button)
        {
            if (button.ButtonIndex == MouseButton.Middle)
            {
                _panning = button.Pressed;
                if (_panning) { GrabFocus(); AcceptEvent(); }
                return;
            }
            if ((button.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown) && button.Pressed && uv_rect().HasPoint(button.Position))
            {
                Vector2 anchoredUv = point_uv(button.Position);
                _view_zoom = Mathf.Clamp(_view_zoom * (button.ButtonIndex == MouseButton.WheelUp ? 1.15f : 1f / 1.15f), .15f, 12f);
                _view_offset = new Vector2(.5f, .5f) + (button.Position - view_center()) / view_pixels_per_uv() - anchoredUv;
                QueueRedraw(); AcceptEvent(); return;
            }
            if (button.ButtonIndex == MouseButton.Left)
            {
                if (button.Pressed)
                {
                    if (!uv_rect().HasPoint(button.Position)) return;
                    var startingMesh = current_mesh(); if (startingMesh == null) return;
                    if (interaction_mode == "Island")
                    {
                        var mesh = current_mesh(); if (mesh == null) return;
                        int face = face_at(button.Position, mesh);
                        if (face < 0)
                        {
                            selected_face = -1; selected_island = -1; QueueRedraw(); AcceptEvent(); return;
                        }
                        var islands = face_islands(mesh); if ((uint)face >= (uint)islands.Length) return;
                        selected_face = face; selected_island = islands[face]; begin_island_drag(selected_island);
                        _drag_origin = point_uv(button.Position); _dragging = _island_before.Count > 0 && island_has_unpinned_corner();
                    }
                    else if (interaction_mode == "Seam")
                    {
                        var mesh = current_mesh(); if (mesh == null) return;
                        if (!find_uv_edge(button.Position, mesh, out int a, out int b))
                        { selected_seam_a = selected_seam_b = -1; QueueRedraw(); AcceptEvent(); return; }
                        selected_seam_a = a; selected_seam_b = b; QueueRedraw(); AcceptEvent(); return;
                    }
                    else
                    {
                        if (!find_corner(button.Position, out int face, out int corner))
                        {
                            selected_face = -1; selected_corner = -1; QueueRedraw(); AcceptEvent(); return;
                        }
                        selected_face = face; selected_corner = corner; _dragging = !corner_pinned(face, corner);
                        var coordinates=startingMesh.Get("uv").AsGodotArray()[face].AsVector2Array();
                        _cornerDragOffset=coordinates[corner]-point_uv(button.Position);
                    }
                    if (_dragging && !BeginEdit(startingMesh)) ResetEdit();
                    GrabFocus(); QueueRedraw(); AcceptEvent(); return;
                }
                if (_dragging)
                {
                    FinishOwnedEdit(); AcceptEvent(); return;
                }
            }
        }
        if (input is InputEventMouseMotion panMotion && _panning)
        {
            _view_offset += panMotion.Relative / view_pixels_per_uv();
            QueueRedraw(); AcceptEvent(); return;
        }
        if (input is InputEventMouseMotion motion && _dragging)
        {
            if (interaction_mode == "Island") move_island(point_uv(motion.Position) - _drag_origin);
            else set_corner(point_uv(motion.Position)+_cornerDragOffset);
            AcceptEvent(); return;
        }
        if (input is InputEventKey key && key.Pressed && key.Keycode == Key.Escape && _dragging)
        {
            CancelOwnedEdit(); QueueRedraw(); AcceptEvent();
        }
    }
}
