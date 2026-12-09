using Godot;
using System;
using Settings=Godot.Collections.Dictionary;
public partial class ImageTextureMaterialRendererOperations:RefCounted
{
    private readonly NaturalMaterialShaderSourceOperations _source=new();
    private readonly NaturalMaterialDefinitionOperations _definitions=new();
    private readonly ImageMaterialResourceOperations _resources=new();
    private static Variant Get(Settings d,string key,Variant fallback=default)=>d.TryGetValue(key,out var value)?value:fallback;
    private static readonly Settings ShaderCache = new();
    private static readonly Settings NoiseCache = new();

    private const string ShaderHeader = """
shader_type canvas_item;
render_mode unshaded;
uniform sampler2D noise_map : repeat_enable, filter_linear;
uniform sampler2D coverage_map : hint_default_white, repeat_disable, filter_linear;
uniform sampler2D coordinate_map : repeat_disable, filter_linear;
uniform bool has_coordinate_map=false;
uniform vec4 coordinate_rect=vec4(0.,0.,1.,1.);
uniform sampler2D image_map : repeat_enable, filter_linear_mipmap;
uniform sampler2D base_map : hint_default_white, repeat_disable;
uniform sampler2D mix_mask : hint_default_white;
uniform bool imported=false;
uniform vec2 image_aspect=vec2(1.);
uniform float tint_strength=0.; uniform int tiling=0;
uniform bool masked=false;
uniform float coverage_opacity=1.;
uniform bool seamless=true;
uniform int output_mode=0;
uniform float metallic_override=-1.;
uniform int family=1;
uniform int variant=0;
uniform vec4 primary : source_color=vec4(.2,.1,.05,1.);
uniform vec4 secondary : source_color=vec4(.7,.4,.2,1.);
uniform float density=1.; uniform float thickness=.15;
uniform float roughness=.45; uniform float distortion=.35; uniform float detail=.6; uniform float knots=.35;
uniform float contrast=1.; uniform float brightness=0.; uniform float seed=0.;
uniform vec2 extent=vec2(256.); uniform float texture_size=64.; uniform float angle=0.;
uniform vec2 origin=vec2(0.); uniform vec2 axis_x=vec2(1.,0.); uniform vec2 axis_y=vec2(0.,1.);
uniform int blend_mode=0; uniform float relief=0.; uniform float light_angle=.7;
uniform float highlight=1.; uniform float shadow=1.;
uniform float relief_softness=.3;
uniform bool mixer_enabled=false;
uniform float mix_amount=0.; uniform int mix_distribution=0;
uniform float secondary_texture_size=64.; uniform float secondary_angle=0.;
uniform vec4 secondary_primary:source_color=vec4(0.); uniform vec4 secondary_secondary:source_color=vec4(1.);
uniform sampler2D secondary_noise_map:repeat_enable,filter_linear;
uniform sampler2D secondary_image_map:repeat_enable,filter_linear_mipmap;
uniform bool secondary_imported=false;
uniform bool secondary_seamless=true;
uniform vec2 secondary_image_aspect=vec2(1.);
uniform int secondary_family=0; uniform int secondary_variant=0;
uniform float secondary_density=1.; uniform float secondary_thickness=.15;
uniform float secondary_roughness=.45; uniform float secondary_distortion=.35; uniform float secondary_detail=.6; uniform float secondary_knots=.35;
uniform float secondary_contrast=1.; uniform float secondary_brightness=0.; uniform float secondary_seed=0.;

""";

    private const string ShaderFragment = """

void fragment(){float paint_coverage=coverage_opacity*(masked ? texture(coverage_map,UV).a : 1.);if(paint_coverage<=0.){discard;}
 vec2 local=UV*extent; vec2 p=origin+axis_x*local.x+axis_y*local.y;
 if(has_coordinate_map){p=texture(coordinate_map,(UV-coordinate_rect.xy)/max(coordinate_rect.zw,vec2(.000001))).rg;local=p;}
 p=mat2(vec2(cos(angle),sin(angle)),vec2(-sin(angle),cos(angle)))*p/max(.01,texture_size)*16.;
 vec2 image_uv=p/16./image_aspect;
 if(tiling==1){image_uv=1.-abs(mod(image_uv,2.)-1.);}if(tiling==2){image_uv=clamp(image_uv,vec2(.001),vec2(.999));}
 float height=pattern(p); vec4 c=imported ? texture(image_map,image_uv) : natural_color(p,height);
 if(imported){c.rgb=mix(c.rgb,c.rgb*primary.rgb,tint_strength);c.rgb=(c.rgb-.5)*contrast+.5+brightness;height=dot(c.rgb,vec3(.2126,.7152,.0722));}
 if(mixer_enabled){vec2 p2=mat2(vec2(cos(secondary_angle),sin(secondary_angle)),vec2(-sin(secondary_angle),cos(secondary_angle)))*local/max(.01,secondary_texture_size)*16.;
 float height2=secondary_pattern(p2);vec4 c2=secondary_imported ? texture(secondary_image_map,p2/16./secondary_image_aspect) : secondary_natural_color(p2,height2);
 if(secondary_imported){height2=dot(c2.rgb,vec3(.2126,.7152,.0722));}
 float amount=mix_amount;if(mix_distribution==1){amount*=smoothstep(.25,.75,n(p*4.))*2.;}if(mix_distribution==2){amount*=smoothstep(.25,.75,cell(p*.3).z)*2.;}if(mix_distribution==3){amount*=texture(mix_mask,UV).a;}
 c=mix(c,c2,clamp(amount,0.,1.));height=mix(height,height2,clamp(amount,0.,1.));}
 if(!imported && family==6){c.a*=smoothstep(.15,.6,height);}
 vec2 pdx=dFdx(p),pdy=dFdy(p);float determinant=pdx.x*pdy.y-pdx.y*pdy.x;vec2 slope=vec2(dFdx(height)*pdy.y-dFdy(height)*pdx.y,dFdy(height)*pdx.x-dFdx(height)*pdy.x)/max(.000001,abs(determinant))*sign(determinant);
 if(relief!=0.){float r=dot(slope,vec2(cos(light_angle),sin(light_angle)))*relief*mix(.4,.12,relief_softness);c.rgb*=1.+max(r,0.)*highlight+min(r,0.)*shadow;}
 vec4 old=texture(base_map,UV); float lum=dot(c.rgb,vec3(.2126,.7152,.0722));
 if(blend_mode==1){c.rgb=mix(2.*old.rgb*c.rgb,1.-2.*(1.-old.rgb)*(1.-c.rgb),step(vec3(.5),old.rgb));}
 if(blend_mode==2){c.rgb*=dot(old.rgb,vec3(.2126,.7152,.0722))/max(.01,lum);}
 if(blend_mode==3){c.rgb=old.rgb*(.65+height*.7);}
 if(output_mode==1){c=vec4(vec3(height),1.);}
 if(output_mode==2){c=vec4(normalize(vec3(-slope*max(.1,abs(relief))*.5,1.))*.5+.5,1.);}
 vec2 surface=natural_surface(p,height);
 if(output_mode==3){c=vec4(vec3(surface.x),1.);}
 if(output_mode==4){c=vec4(vec3(metallic_override<0.?surface.y:metallic_override),1.);}
 c.a*=paint_coverage; COLOR=vec4(clamp(c.rgb,vec3(0.),vec3(1.)),c.a);
}

""";
    public ShaderMaterial material(Resource value,Vector2 extent,Transform2D frame,bool straightOutput)
    {
        var shaders=ShaderCache;var noises=NoiseCache;
        string id=value.Get("material_id").AsString();var second=value.Get("secondary").As<Resource>();bool mixed=second!=null&&value.Get("mix_amount").AsDouble()>0;
        string key=id+"/"+(straightOutput?"true":"false")+(mixed?"/"+second!.Get("material_id").AsString():"");
        if(!shaders.ContainsKey(key))
        {
            string source = NaturalMaterialShaderSource.Source;
            string code = _source.constants(ShaderHeader + "\n" + _source.pattern_source(source, id) + "\n" + ShaderFragment, id, "");
            if(mixed){string duplicate=_source.secondary_source(source,second!.Get("material_id").AsString());code=code.Replace("void fragment()",duplicate+"\nvoid fragment()");code=_source.constants(code,second.Get("material_id").AsString(),"secondary_");}
            else{int start=code.IndexOf("if(mixer_enabled)",StringComparison.Ordinal),end=_source.block_end(code,code.IndexOf('{',start));code=code[..start]+code[(end+1)..];}
            if(straightOutput)code=code.Replace("render_mode unshaded;","render_mode unshaded, blend_disabled;");
            var compiled=new Shader{Code=code};if(shaders.Count>=32)shaders.Remove(shaders.Keys.GetEnumerator().First());shaders[key]=compiled;
        }
        var result=new ShaderMaterial{Shader=shaders[key].As<Shader>()};
        int family=_source.family_index(id),variant=_definitions.variant(id);result.SetShaderParameter("family",family);result.SetShaderParameter("variant",variant);
        var parameters=value.Get("parameters").AsGodotDictionary();using var preset=_definitions.create(id);var defaults=preset.Get("parameters").AsGodotDictionary();
        foreach(string name in new[]{"primary","secondary","density","thickness","roughness","distortion","detail","knots","contrast","brightness","seed"})result.SetShaderParameter(name,Get(parameters,name,Get(defaults,name)));
        long noiseKey=GD.Hash(new Godot.Collections.Array{family,variant,Get(parameters,"seed",0),Get(parameters,"frequency",.035),Get(parameters,"octaves",4),Get(parameters,"gain",.5),Get(parameters,"lacunarity",2)});
        if(!noises.ContainsKey(noiseKey))
        {
            if(noises.Count>=64)noises.Remove(noises.Keys.GetEnumerator().First());using var noise=new FastNoiseLite{Seed=Get(parameters,"seed",0).AsInt32(),Frequency=(float)Get(parameters,"frequency",.035).AsDouble(),FractalOctaves=Get(parameters,"octaves",4).AsInt32(),FractalGain=(float)Get(parameters,"gain",.5).AsDouble(),FractalLacunarity=(float)Get(parameters,"lacunarity",2).AsDouble()};
            if(family==9)noise.NoiseType=variant==3?FastNoiseLite.NoiseTypeEnum.Perlin:variant is 1 or 2?FastNoiseLite.NoiseTypeEnum.Value:FastNoiseLite.NoiseTypeEnum.SimplexSmooth;
            using var image=noise.GetSeamlessImage(128,128);noises[noiseKey]=ImageTexture.CreateFromImage(image);
        }
        void Set(string name,Variant data)=>result.SetShaderParameter(name,data);
        Set("noise_map",noises[noiseKey]);Set("extent",extent);Set("seamless",Get(parameters,"tileable",true));Set("metallic_override",value.Get("metallic"));Set("texture_size",value.Get("texture_size"));Set("angle",Mathf.DegToRad(value.Get("rotation").AsDouble()));
        string alignment=value.Get("alignment").AsString();Set("origin",alignment=="canvas"?frame.Origin:alignment=="stroke"?-value.Get("mapping_origin").AsVector2():Vector2.Zero);Set("axis_x",alignment=="canvas"?frame.X:Vector2.Right);Set("axis_y",alignment=="canvas"?frame.Y:Vector2.Down);
        Set("coverage_map",value.Get("coverage"));Set("masked",value.Get("coverage").AsGodotObject()!=null);Set("base_map",value.Get("source"));Set("image_map",value.Get("image"));var texture=value.Get("image").As<Texture2D>();Set("imported",texture!=null);
        if(texture!=null)Set("image_aspect",texture.GetSize()/Math.Max(1,Math.Min(texture.GetWidth(),texture.GetHeight())));
        Set("tint_strength",value.Get("tint_strength"));Set("tiling",Array.IndexOf(new[]{"repeat","mirror","clamp"},value.Get("tiling").AsString()));Set("blend_mode",Array.IndexOf(new[]{"replace","overlay","colorize","detail"},value.Get("blending").AsString()));
        Set("relief",value.Get("relief"));Set("light_angle",Mathf.DegToRad(value.Get("light_direction").AsDouble()));Set("highlight",value.Get("highlight"));Set("shadow",value.Get("shadow"));Set("relief_softness",value.Get("relief_softness"));Set("mixer_enabled",mixed);
        if(second!=null)
        {
            using var copied=_resources.copy_material(second);copied.Set("secondary",default(Variant));using var other=material(copied,extent,Transform2D.Identity,false);
            foreach(string name in new[]{"seamless","family","variant","primary","secondary","density","thickness","roughness","distortion","detail","knots","contrast","brightness","seed","noise_map","image_map","image_aspect","imported","texture_size"})Set("secondary_"+name,other.GetShaderParameter(name));
            Set("secondary_angle",Mathf.DegToRad(copied.Get("rotation").AsDouble()));Set("mix_amount",value.Get("mix_amount"));Set("mix_distribution",Array.IndexOf(new[]{"uniform","noise","patches","selection"},value.Get("mix_distribution").AsString()));Set("mix_mask",value.Get("mix_mask"));
        }
        return result;
    }
    public SubViewport prepare_preview(Node host,Resource value,Vector2I size,Vector2 extent,Transform2D frame,Texture2D? coordinates,Rect2 coordinateRect)
    {
        var viewport=new SubViewport{Disable3D=true,TransparentBg=true,Size=size,RenderTargetUpdateMode=SubViewport.UpdateMode.Always};host.AddChild(viewport);
        var rect=new ColorRect{Size=(Vector2)size,Material=material(value,extent==Vector2.Zero?(Vector2)size:extent,frame,true)};viewport.AddChild(rect);var shader=(ShaderMaterial)rect.Material;
        shader.SetShaderParameter("has_coordinate_map",coordinates!=null);shader.SetShaderParameter("coordinate_map",coordinates==null?default(Variant):Variant.From(coordinates));shader.SetShaderParameter("coordinate_rect",new Vector4(coordinateRect.Position.X,coordinateRect.Position.Y,coordinateRect.Size.X,coordinateRect.Size.Y));return viewport;
    }
    public Image complete_preview(SubViewport viewport){var image=viewport.GetTexture().GetImage();viewport.QueueFree();return image;}
}
internal static class ImageMaterialDictionaryEnumerator
{
    public static Variant First(this System.Collections.Generic.IEnumerator<Variant> iterator){using(iterator){iterator.MoveNext();return iterator.Current;}}
}
