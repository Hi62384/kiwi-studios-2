using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiTransformationRenderer : Node
{
    public const string CODE = """
shader_type canvas_item;
render_mode unshaded;
uniform sampler2D image_a : filter_linear, repeat_disable;
uniform sampler2D image_b : filter_linear, repeat_disable;
uniform bool has_image_a = true;
uniform bool has_image_b = true;
uniform float progress=0.0;
uniform float morph=0.0;
uniform vec2 morph_delta_scale=vec2(0.0);
uniform vec2 dimensions=vec2(1280.0,720.0);
uniform vec2 yaw=vec2(0.0);
uniform float opacity=1.0;
uniform int growth=0;
uniform bool reveal_replace=false;
uniform vec2 origin=vec2(.5);
uniform int path_count=0;
uniform vec2 path_points[64];
uniform float path_distances[64];
uniform float path_length=0.0;
uniform float path_width=.3;
uniform sampler2D field_a : filter_linear, repeat_disable;
uniform sampler2D field_b : filter_linear, repeat_disable;
uniform bool has_fields=false;
uniform bool implicit_shape=false;
uniform bool feature_appearance=true;
uniform float topology_bias=0.0;
uniform int reveal_kind=0;
uniform vec2 direction=vec2(0.0,1.0);
uniform float growth_radius=.8;
uniform int mask_count=0;
uniform sampler2D transfer_mask0 : filter_linear, repeat_disable;
uniform sampler2D transfer_mask1 : filter_linear, repeat_disable;
uniform sampler2D transfer_mask2 : filter_linear, repeat_disable;
uniform sampler2D transfer_mask3 : filter_linear, repeat_disable;
uniform sampler2DArray transfer_mask_array : filter_linear, repeat_disable;
uniform bool packed_transfer_masks=false;
varying vec2 target_uv;
varying float perspective_weight;
vec4 premul_fetch(sampler2D source,ivec2 p){ivec2 n=textureSize(source,0);vec4 c=texelFetch(source,clamp(p,ivec2(0),n-1),0);return vec4(c.rgb*c.a,c.a);}
vec4 sample_pm(sampler2D source,vec2 uv){
 if(any(lessThan(uv,vec2(0.0)))||any(greaterThan(uv,vec2(1.0))))return vec4(0.0);
 vec2 p=uv*vec2(textureSize(source,0))-.5;ivec2 cell=ivec2(floor(p));vec2 f=fract(p);
 return mix(mix(premul_fetch(source,cell),premul_fetch(source,cell+ivec2(1,0)),f.x),mix(premul_fetch(source,cell+ivec2(0,1)),premul_fetch(source,cell+ivec2(1,1)),f.x),f.y);
}
// Signed distance is continuous; nearest-ink coordinates are not. Never
// interpolate seed UVs across a Voronoi boundary (the midpoint may be empty).
vec2 nearest_ink(sampler2D field,vec2 uv){
 ivec2 n=textureSize(field,0);
 return texelFetch(field,clamp(ivec2(floor(uv*vec2(n))),ivec2(0),n-1),0).gb;
}
void vertex(){
 vec2 packed=floor(COLOR.rg*255.0+0.5)*256.0+floor(COLOR.ba*255.0+0.5);
 target_uv=clamp(UV+(packed-vec2(32768.0))*(morph_delta_scale/32767.0),vec2(0.0),vec2(1.0));
 vec2 point=mix(UV,target_uv,morph)-vec2(.5);
 float cy=cos(yaw.y),sy=sin(yaw.y),cx=cos(yaw.x),sx=sin(yaw.x);
 vec2 depth=vec2(-sy,cy*sx)*.5;
 float w=1.0+dot(depth,point);
 float fit=1.0+dot(abs(depth),vec2(.5));
 VERTEX=(vec2(cy*point.x+sy*sx*point.y,cx*point.y)/w/fit+vec2(.5))*dimensions;
 perspective_weight=1.0/w;
 UV*=perspective_weight;target_uv*=perspective_weight;
}
void fragment(){
 vec2 source_uv=UV/perspective_weight;vec2 destination_uv=target_uv/perspective_weight;
 vec4 a=has_image_a?sample_pm(image_a,source_uv):vec4(0.0);
 vec4 b=has_image_b?sample_pm(image_b,destination_uv):vec4(0.0);
 vec4 fa=has_fields?texture(field_a,source_uv):vec4(0.0);vec4 fb=has_fields?texture(field_b,destination_uv):vec4(0.0);
 float appearance=progress;
 if(feature_appearance && has_fields && growth==0){
  float novel_b=smoothstep(.08+distance(destination_uv,origin)*.2,.45+distance(destination_uv,origin)*.2,progress);
  float novel_a=1.0-smoothstep(.15,.75,1.0-progress);
  appearance=mix(appearance,novel_b,fb.a);appearance=mix(appearance,novel_a,fa.a*(1.0-fb.a));
 }
 vec4 c=mix(a,b,appearance);
 if(implicit_shape && has_fields){
  float d=mix(fa.r,fb.r,progress)+topology_bias*sin(progress*3.14159265);
  float edge=max(.0008,fwidth(d));float coverage=smoothstep(-edge,edge,d);
  // Keep actual interior texture samples, including fine painted detail.
  // Extend color from a discrete nearest occupied seed only where needed.
  vec4 near_a=has_image_a?(fa.r>=0.0&&a.a>0.00001?a:sample_pm(image_a,nearest_ink(field_a,source_uv))):vec4(0.0);
  vec4 near_b=has_image_b?(fb.r>=0.0&&b.a>0.00001?b:sample_pm(image_b,nearest_ink(field_b,destination_uv))):vec4(0.0);
  // Blend premultiplied samples before recovering color. A transparent
  // source has no meaningful RGB and must not darken the visible source.
  vec4 near_mix=mix(near_a,near_b,appearance);
  vec3 color=near_mix.rgb/max(.00001,near_mix.a);
  float alpha=coverage*mix(near_a.a,near_b.a,progress);
  vec4 shaped=vec4(color*alpha,alpha);float interior=smoothstep(0.0,.025,progress)*smoothstep(0.0,.025,1.0-progress);
  c=mix(c,shaped,interior);
 }
 if(growth!=0){
  float g=growth==1?progress:1.0-progress;
  vec2 uv=growth==1?destination_uv:source_uv;
  vec4 source=growth==1?b:a;
  float reach=growth_radius;
  float radius=mix(-.012,reach+.012,g);
  float coverage=1.0-smoothstep(radius-.012,radius+.012,distance(uv,origin));
  if(reveal_kind==1 && path_count>1){
   float nearest=1000.0; float along=0.0;
   for(int i=1;i<64;i++){if(i>=path_count)break;vec2 p=path_points[i-1];vec2 d=path_points[i]-p;float t=clamp(dot(uv-p,d)/max(.000001,dot(d,d)),0.0,1.0);float dist=distance(uv,p+d*t);if(dist<nearest){nearest=dist;along=mix(path_distances[i-1],path_distances[i],t)/max(.000001,path_length);}}
   // A bounded radial profile lets every pixel appear before the endpoint
   // without making all pixels outside the chosen width reveal at once.
   // Both UVs and path points are in the unit square, whose diagonal bounds
   // the greatest possible distance from a valid path.
   float width=max(.01,path_width);
   float radial=clamp((nearest/(width+nearest))*((width+1.414214)/1.414214),0.0,1.0);
   float travel=along*.82+radial*.18;
   float feathered_progress=mix(-.012,1.012,g);
   coverage=1.0-smoothstep(feathered_progress-.012,feathered_progress+.012,travel);
  }
  if(reveal_kind==2){float low=min(0.0,direction.x)+min(0.0,direction.y);float span=abs(direction.x)+abs(direction.y);float travel=(dot(uv,direction)-low)/max(.0001,span);float feathered_progress=mix(-.01,1.01,g);coverage=1.0-smoothstep(feathered_progress-.01,feathered_progress+.01,travel);}
  if(reveal_kind==3){
   vec2 q=origin+(uv-origin)/max(.00001,g);
   source=growth==1?sample_pm(image_b,q):sample_pm(image_a,q);
   // Replace the previous state only inside the growing image's footprint.
   // Using full coverage here made nonempty-to-nonempty transitions jump
   // immediately to the unscaled target instead of expanding it.
   float edge=min(min(q.x,q.y),min(1.0-q.x,1.0-q.y));
   float feather=max(fwidth(edge),.00001);
   coverage=g>0.0?smoothstep(-feather,feather,edge):0.0;
  }
  coverage=g<=0.0?0.0:(g>=1.0?1.0:coverage);
  c=reveal_replace?mix(a,reveal_kind==3?source:b,coverage):source*coverage;
 }
 if(progress<=0.0)c=a;if(progress>=1.0)c=b;
 float alpha=c.a*opacity;float removed=0.0;
 if(packed_transfer_masks){
  for(int i=0;i<256;i++){
   if(i>=mask_count)break;
   removed=max(removed,mix(texture(transfer_mask_array,vec3(source_uv,float(i))).r,texture(transfer_mask_array,vec3(destination_uv,float(i))).r,progress));
  }
 }
 else {
 if(mask_count>0)removed=max(removed,mix(texture(transfer_mask0,source_uv).a,texture(transfer_mask0,destination_uv).a,progress));
 if(mask_count>1)removed=max(removed,mix(texture(transfer_mask1,source_uv).a,texture(transfer_mask1,destination_uv).a,progress));
 if(mask_count>2)removed=max(removed,mix(texture(transfer_mask2,source_uv).a,texture(transfer_mask2,destination_uv).a,progress));
 if(mask_count>3)removed=max(removed,mix(texture(transfer_mask3,source_uv).a,texture(transfer_mask3,destination_uv).a,progress));
 }
 alpha=alpha*(1.0-removed)/max(.00001,1.0-alpha*removed);
 COLOR=vec4(c.rgb/max(c.a,.00001),alpha);
}
""";

    public SubViewport viewport { get; set; } = new();
    public KiwiTransformationMorphCache cache { get; set; } = new();
    public Shader shader { get; set; } = new();
    public Settings views { get; set; } = new();
    public string status { get; set; } = "";
    public string preview_metrics { get; set; } = "";

    private readonly TransformationRendererOperations _operations = new();

    public override void _Ready() => _operations.ready(this, CODE);

    public Texture2D texture() => viewport.GetTexture();
    public void clear_views() { ClearLiveArtwork(); _operations.clear_views(this); }

    public static Settings transform_at(KiwiTransformationState a, KiwiTransformationState b, double time, int turns)
    {
        using var renderer = new TransformationRendererOperations();
        return renderer.transform_at(a, b, time, turns);
    }

    public static Settings transform_at(KiwiTransformationState a, KiwiTransformationState b, double time) =>
        transform_at(a, b, time, 0);

    public ArrayMesh mesh_for(Settings mapping, Vector2 extent) => _operations.mesh_for(mapping, extent);

    public void sync(KiwiTransformationSession session, double time) => sync(session, time, new Settings());
    public void sync(KiwiTransformationSession session, double time, Settings samples) => _operations.sync(this, session, time, samples);

    public Variant flattened()
    {
        var job = _operations.flatten(this);
        return job.finished ? Variant.From(job.result) : Variant.From(new Signal(job, TransformationFlattenJob.SignalName.frame_ready));
    }
}
