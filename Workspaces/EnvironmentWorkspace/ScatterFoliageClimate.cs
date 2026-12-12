using Godot;
using System;
using System.Text.RegularExpressions;

// Only rewrite Kiwi's own known foliage contract in render copies for scatter.
// The authored shader and individually placed tree instance uniforms remain
// unchanged. One four-float custom data element replaces a geometry uniform
// allocation for every batch, even when a forest has thousands of clusters.
internal static class ScatterFoliageClimate
{
    internal const string CustomTag="kiwi_scatter_climate_custom";
    internal static bool TryRewrite(ref string code)
    {
        const string wind=@"\binstance\s+uniform\s+vec4\s+climate_wind\s*=\s*vec4\s*\(\s*0(?:\.0)?\s*\)\s*;";
        const string season=@"\binstance\s+uniform\s+float\s+climate_season\s*=\s*0(?:\.0)?\s*;";
        const string vertex=@"\bvoid\s+vertex\s*\(\s*\)\s*\{";
        const string fragment=@"\bvoid\s+fragment\s*\(\s*\)\s*\{";
        if(!Regex.IsMatch(code,wind)||!Regex.IsMatch(code,season)||!Regex.IsMatch(code,vertex)||!Regex.IsMatch(code,fragment))return false;
        code=Regex.Replace(code,wind,"varying float kiwi_scatter_season;");
        code=Regex.Replace(code,season,"");
        code=Regex.Replace(code,vertex,"void vertex(){\n"+
            "vec2 kiwi_scatter_wind=INSTANCE_CUSTOM.xy;\n"+
            "float kiwi_scatter_strength=length(kiwi_scatter_wind);\n"+
            "vec4 climate_wind=vec4(kiwi_scatter_wind/max(kiwi_scatter_strength,0.000001),kiwi_scatter_strength,INSTANCE_CUSTOM.z);\n"+
            "kiwi_scatter_season=INSTANCE_CUSTOM.w;\n");
        code=Regex.Replace(code,fragment,"void fragment(){\nfloat climate_season=kiwi_scatter_season;\n");
        return true;
    }
    internal static Color Pack(Vector4 wind,float season)
    {
        // Keeping the phase within one cycle preserves accuracy in Compatibility
        // renderer half-float instance buffers even on long timelines.
        float period=Mathf.Tau/1.7f;
        return new Color(wind.X*wind.Z,wind.Y*wind.Z,Mathf.PosMod(wind.W,period),season);
    }
}
