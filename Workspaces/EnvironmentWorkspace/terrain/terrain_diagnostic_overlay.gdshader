shader_type spatial;
render_mode unshaded,depth_draw_never;
uniform sampler2D fields:source_color,filter_linear,repeat_disable;
uniform vec2 terrain_size=vec2(32.0);
varying vec2 map_uv;
void vertex(){map_uv=VERTEX.xz/terrain_size+vec2(0.5);}
void fragment(){ALBEDO=texture(fields,map_uv).rgb;ALPHA=0.85;}
