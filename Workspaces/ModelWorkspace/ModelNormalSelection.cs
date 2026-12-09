using Godot;
using System;
using System.Collections.Generic;

// A dot product above .98 means unit normals are less than .2 apart.
// Binning those normals limits each exact comparison to neighboring cells,
// even when a dense mesh has many thousands of selected directions.
internal sealed class ModelNormalSelection
{
    // Leave a margin for floating-point normalization and dot-product error.
    private const float CellSize = .201f;
    private readonly Dictionary<(int X,int Y,int Z),List<Vector3>> _cells = new();

    private static (int X,int Y,int Z) Cell(Vector3 normal) =>
        ((int)Math.Floor(normal.X / CellSize),(int)Math.Floor(normal.Y / CellSize),(int)Math.Floor(normal.Z / CellSize));

    public void Add(Vector3 normal)
    {
        var cell=Cell(normal);
        if(!_cells.TryGetValue(cell,out var values))_cells[cell]=values=new List<Vector3>();
        values.Add(normal);
    }

    public bool Matches(Vector3 normal)
    {
        var cell=Cell(normal);
        for(int x=-1;x<=1;x++)for(int y=-1;y<=1;y++)for(int z=-1;z<=1;z++)
            if(_cells.TryGetValue((cell.X+x,cell.Y+y,cell.Z+z),out var values))
                foreach(var reference in values)if(normal.Dot(reference)>.98f)return true;
        return false;
    }
}
