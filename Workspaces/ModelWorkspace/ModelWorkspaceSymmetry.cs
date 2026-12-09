using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class ModelWorkspaceOperations
{
    internal static bool ExpandMirrorSelection(KiwiModelViewport canvas)
    {
        var session = canvas.session;
        if (session?.primary() is not { mesh: { } mesh } || session.mode == "Object" || session.elements.Length == 0) return true;
        int[] vertices = session.SelectedVerticesForEdit();
        var counterparts = ModelViewportTransforms.MirrorPairs(mesh.vertices, vertices, canvas.transform_symmetry,
            (float)canvas.transform_symmetry_offset);
        var mapped = new Dictionary<int, int>();
        for (int i = 0; i < vertices.Length; i++) if (counterparts[i] >= 0) mapped[vertices[i]] = counterparts[i];
        var expanded = new HashSet<int>(session.elements);
        bool missing = false;
        if (session.mode == "Vertex")
        {
            foreach (int index in session.elements) if (mapped.TryGetValue(index, out int opposite)) expanded.Add(opposite); else missing = true;
        }
        else if (session.mode == "Edge")
        {
            var edges = mesh.edges();
            var index = new Dictionary<(int, int), int>();
            (int, int) Key(int a, int b) => a < b ? (a, b) : (b, a);
            for (int i = 0; i < edges.Count; i++) index[Key(edges[i]["a"].AsInt32(), edges[i]["b"].AsInt32())] = i;
            foreach (int edge in session.elements)
                if ((uint)edge < edges.Count && mapped.TryGetValue(edges[edge]["a"].AsInt32(), out int a) &&
                    mapped.TryGetValue(edges[edge]["b"].AsInt32(), out int b) && index.TryGetValue(Key(a, b), out int opposite))
                    expanded.Add(opposite);
                else missing = true;
        }
        else if (session.mode == "Face")
        {
            string Key(IEnumerable<int> face) => string.Join(",", face.OrderBy(value => value));
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < mesh.faces.Count; i++)
            {
                string key = Key(mesh.faces[i]);
                if (!index.TryAdd(key, i)) index[key] = -1; // Do not guess when faces are ambiguous.
            }
            foreach (int face in session.elements)
            {
                if ((uint)face >= mesh.faces.Count) { missing = true; continue; }
                var corners = mesh.faces[face];
                if (corners.Any(vertex => !mapped.ContainsKey(vertex))) { missing = true; continue; }
                if (index.TryGetValue(Key(corners.Select(vertex => mapped[vertex])), out int opposite) && opposite >= 0)
                    expanded.Add(opposite);
                else missing = true;
            }
        }
        if (missing)
        {
            canvas.EmitSignal("notice", "Mirror edit cancelled: part of the selection has no unambiguous matching geometry across the plane.");
            return false;
        }
        if (expanded.Count != session.elements.Length)
        {
            session.elements = expanded.OrderBy(value => value).ToArray();
            session.EmitSignal("changed");
        }
        return true;
    }
}
