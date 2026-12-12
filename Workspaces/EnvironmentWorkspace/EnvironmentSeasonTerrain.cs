using Godot;
using System;

internal static class EnvironmentSeasonTerrain
{
    private static readonly Color[] Tints={new(1.04f,1.13f,.91f),Colors.White,new(1.26f,.86f,.52f),new(.85f,.9f,1.04f)};
    internal static Vector4 Sample(EnvironmentClimate climate,float phase)
    {
        if(!climate.terrain_follows_seasons)return Vector4.Zero;
        float t=phase-4*Mathf.Floor(phase/4);
        int index=Math.Clamp((int)t,0,3);
        var color=Tints[index].Lerp(Tints[(index+1)%4],t-index);
        return new Vector4(color.R,color.G,color.B,(float)Math.Clamp(climate.terrain_season_strength,0,1));
    }
    internal static Color Apply(Color color,Vector4 tint)
    {
        float green=Mathf.SmoothStep(0,.18f,color.G-Math.Max(color.R,color.B));
        float weight=tint.W*(.12f+.88f*green);
        return new Color(color.R*Mathf.Lerp(1,tint.X,weight),color.G*Mathf.Lerp(1,tint.Y,weight),
            color.B*Mathf.Lerp(1,tint.Z,weight),color.A);
    }
}
