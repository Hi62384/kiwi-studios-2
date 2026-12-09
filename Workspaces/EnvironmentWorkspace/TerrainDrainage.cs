using Godot;
using System;
using System.Collections.Generic;

internal static class TerrainDrainage
{
    internal static readonly Vector2I[] Neighbors =
        { new(-1, 0), new(1, 0), new(0, -1), new(0, 1), new(1, -1), new(-1, 1) };

    internal static bool Fill(float[] height, int side, Func<bool> cancelled, float[] spill, int[] downstream, List<int> order)
    {
        var queued = new bool[height.Length];
        var edge = new PriorityQueue<int, (float, int)>();
        for (int z = 0; z < side; z++)
        for (int x = 0; x < side; x++)
        {
            if (x != 0 && z != 0 && x != side - 1 && z != side - 1) continue;
            int index = x + z * side;
            queued[index] = true;
            spill[index] = height[index];
            edge.Enqueue(index, (height[index], index));
        }
        Array.Fill(downstream, -1);
        while (edge.Count > 0)
        {
            if (order.Count % 128 == 0 && cancelled()) return false;
            int index = edge.Dequeue();
            order.Add(index);
            var point = new Vector2I(index % side, index / side);
            foreach (var offset in Neighbors)
            {
                var next = point + offset;
                if (next.X < 0 || next.Y < 0 || next.X >= side || next.Y >= side) continue;
                int neighbor = next.X + next.Y * side;
                if (queued[neighbor]) continue;
                queued[neighbor] = true;
                downstream[neighbor] = index;
                spill[neighbor] = Math.Max(height[neighbor], spill[index]);
                edge.Enqueue(neighbor, (spill[neighbor], neighbor));
            }
        }
        return true;
    }
}
