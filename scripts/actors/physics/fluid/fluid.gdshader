shader_type spatial;
render_mode cull_disabled, depth_prepass_alpha;
uniform vec4 liquid_color : source_color = vec4(0.12,0.46,0.8,1.0);
uniform vec4 foam_color : source_color = vec4(0.94,0.98,1.0,1.0);
uniform float opacity = 0.96;
uniform float roughness = 0.16;
uniform float metallic = 0.0;
uniform float specular = 0.7;
uniform float glow = 0.0;
uniform float foam_amount = 0.45;
uniform float foam_size = 0.0;
uniform float bubble_amount = 0.0;
uniform bool has_texture = false;
uniform bool has_normal = false;
uniform bool has_opacity_texture = false;
uniform int opacity_channel = 0;
uniform bool opacity_invert = false;
uniform float opacity_blend = 1.0;
uniform sampler2D detail_texture : source_color, filter_linear_mipmap, repeat_enable;
uniform sampler2D normal_texture : hint_normal, filter_linear_mipmap, repeat_enable;
uniform sampler2D opacity_texture : filter_linear_mipmap, repeat_enable;
uniform int texture_coordinates = 0;
uniform mat4 texture_world_to_actor = mat4(1.0);
uniform mat4 texture_actor_to_world = mat4(1.0);
uniform float texture_scale = 1.0;
uniform vec3 texture_offset = vec3(0.0);
uniform float texture_rotation = 0.0;
uniform vec3 texture_flow = vec3(0.03,-0.05,0.02);
uniform float texture_blend = 1.0;
uniform float normal_strength = 0.25;
uniform float liquid_time = 0.0;
uniform bool terrain_surface = false;
instance uniform vec4 kiwi_water_weather = vec4(0.0);
uniform float wave_strength = 0.03;
uniform float wave_scale = 1.0;
uniform vec2 wave_direction = vec2(0.8,0.3);
uniform float flow_speed = 1.0;
varying vec3 world_position;
varying vec3 world_normal;
float bubble_pattern(vec2 position, float time) {
 vec2 cell = floor(position);
 float variation = fract(sin(dot(cell,vec2(67.29,113.52)))*43758.53);
 vec2 center = vec2(0.5) + vec2(variation-0.5, fract(variation*5.37)-0.5)*0.24;
 float phase = fract(time*0.85+variation);
 float radius = mix(0.09,0.33,phase);
 float rim = abs(length(fract(position)-center)-radius);
 return (1.0-smoothstep(0.017,0.05,rim))*smoothstep(0.0,0.2,phase)*(1.0-smoothstep(0.73,1.0,phase));
}
void vertex() {
 if (terrain_surface) {
  vec2 direction = COLOR.b > 0.5 ? UV2 : wave_direction;
  float wind_strength = length(kiwi_water_weather.xy);
  direction = normalize(direction + kiwi_water_weather.xy * 0.05 + vec2(0.00001));
  float phase = dot(VERTEX.xz,direction) * wave_scale - liquid_time * flow_speed;
  float amplitude = (wave_strength + wind_strength * 0.004) * smoothstep(0.0,0.3,COLOR.g * 20.0) * (1.0-kiwi_water_weather.w);
  VERTEX.y += sin(phase) * amplitude;
  NORMAL = normalize(NORMAL-vec3(direction.x*cos(phase)*amplitude*wave_scale,0.0,direction.y*cos(phase)*amplitude*wave_scale));
 }
 world_position = (MODEL_MATRIX * vec4(VERTEX,1.0)).xyz;
 world_normal = normalize(MODEL_NORMAL_MATRIX * NORMAL);
}
void fragment() {
 bool actor_mapping = texture_coordinates == 1 || texture_coordinates == 3;
 vec3 coordinates = texture_coordinates == 4 ? vec3(UV.x,UV.y,UV2.x) : (actor_mapping ? (texture_world_to_actor * vec4(world_position,1.0)).xyz : world_position);
 vec3 mapping_normal = actor_mapping ? normalize(transpose(mat3(texture_actor_to_world)) * world_normal) : world_normal;
 vec3 p = coordinates * texture_scale + texture_offset + texture_flow * liquid_time;
 float c = cos(texture_rotation); float s = sin(texture_rotation);
 p.xz = mat2(vec2(c,-s),vec2(s,c)) * p.xz;
 vec3 weights = pow(abs(mapping_normal),vec3(4.0)); weights /= max(dot(weights,vec3(1.0)),0.0001);
 if (texture_coordinates == 2 || texture_coordinates == 3) { weights = vec3(0.0,1.0,0.0); }
 vec3 detail = texture(detail_texture,p.yz).rgb*weights.x + texture(detail_texture,p.xz).rgb*weights.y + texture(detail_texture,p.xy).rgb*weights.z;
 vec3 base = liquid_color.rgb;
 if (has_texture) { base *= mix(vec3(1.0),detail,texture_blend); }
 float foam = clamp(COLOR.r*foam_amount,0.0,1.0);
 if (foam_size > 0.0) {
  vec3 f = world_position/max(foam_size,0.005);
  float detail_mask = 0.75 + 0.25 * sin(f.x*4.7 + sin(f.y*3.1)) * sin(f.z*5.1 + sin(f.x*2.8));
  foam *= detail_mask;
 }
 float bubbles = 0.0;
 if (bubble_amount > 0.0) {
  vec3 b = world_position/(foam_size > 0.0 ? max(foam_size,0.005) : 0.065);
  vec3 bubble_weights = pow(abs(world_normal),vec3(4.0)); bubble_weights /= max(dot(bubble_weights,vec3(1.0)),0.0001);
  bubbles = (bubble_pattern(b.yz,liquid_time)*bubble_weights.x + bubble_pattern(b.xz,liquid_time)*bubble_weights.y +
     bubble_pattern(b.xy,liquid_time)*bubble_weights.z) * bubble_amount * smoothstep(0.008,0.42,COLOR.r);
 }
 ALBEDO = mix(base,foam_color.rgb,max(foam,bubbles));
 ROUGHNESS = mix(roughness,0.85,foam); METALLIC = metallic; SPECULAR = specular;
 EMISSION = base * glow; ALPHA = liquid_color.a * opacity;
 if (has_opacity_texture) {
  vec4 mx = texture(opacity_texture,p.yz);
  vec4 my = texture(opacity_texture,p.xz);
  vec4 mz = texture(opacity_texture,p.xy);
  vec3 luma = vec3(0.2126,0.7152,0.0722);
  vec3 coverage_channels = opacity_channel == 1 ? vec3(mx.a,my.a,mz.a) :
   vec3(dot(mx.rgb,luma)*mx.a,dot(my.rgb,luma)*my.a,dot(mz.rgb,luma)*mz.a);
  float coverage = dot(coverage_channels,weights);
  coverage = clamp(coverage,0.0,1.0);
  if (opacity_invert) { coverage = 1.0 - coverage; }
  ALPHA *= mix(1.0,coverage,clamp(opacity_blend,0.0,1.0));
 }
 if (terrain_surface) {
  float ice=clamp(kiwi_water_weather.w,0.0,1.0);
  float rainfall=clamp(kiwi_water_weather.z,0.0,1.0);
  float pattern=sin(world_position.x*23.0+liquid_time*13.0)*sin(world_position.z*19.0-liquid_time*11.0);
  ROUGHNESS=mix(ROUGHNESS,0.35+0.12*pattern,rainfall*(1.0-ice)*0.55);
  ALBEDO=mix(ALBEDO,vec3(.55,.75,.84)*(0.94+0.06*pattern),ice*0.88);
  ROUGHNESS=mix(ROUGHNESS,.29,ice);
  ALPHA=mix(ALPHA,1.0,ice)*smoothstep(0.0,0.08,COLOR.g*20.0);
 }
 if (has_normal) { NORMAL_MAP = texture(normal_texture,p.xz).rgb; NORMAL_MAP_DEPTH = normal_strength; }
}
