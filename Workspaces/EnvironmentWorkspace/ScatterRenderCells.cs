using Godot;
using System;
using System.Globalization;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

internal static class ScatterRenderCells
{
    internal static bool TryCell(Vector3 position,double size,out (long X,long Z) cell)
    {
        cell=default;
        if(!position.IsFinite()||!double.IsFinite(size)||size<=0)return false;
        double x=Math.Floor(position.X/size),z=Math.Floor(position.Z/size);
        if(!double.IsFinite(x)||!double.IsFinite(z)||x<=long.MinValue+4096.0||x>=long.MaxValue-4096.0||
            z<=long.MinValue+4096.0||z>=long.MaxValue-4096.0)return false;
        cell=((long)x,(long)z);return true;
    }
    internal static string Key((long X,long Z) cell)=>FormattableString.Invariant($"{cell.X}:{cell.Z}");
    internal static Vector3 Center((long X,long Z) cell,double size)=>size<=0?Vector3.Zero:
        new Vector3((float)((cell.X+.5)*size),0,(float)((cell.Z+.5)*size));
    internal static Dictionary<(long X,long Z),List<(Transform3D Pose,string Id)>> Group(Settings result,int palette,GArray poses,double size)
    {
        using var ids=result.GetValueOrDefault("ids",new Settings()).AsGodotDictionary();
        using var identities=ids.GetValueOrDefault(palette,new GArray()).AsGodotArray();
        var groups=new Dictionary<(long X,long Z),List<(Transform3D,string)>>();
        for(int i=0;i<poses.Count;i++)
        {
            var pose=poses[i].AsTransform3D();TryCell(pose.Origin,size,out var cell);
            if(!groups.TryGetValue(cell,out var list))groups[cell]=list=new();
            list.Add((pose,i<identities.Count?identities[i].AsString():""));
        }
        return groups;
    }
}
