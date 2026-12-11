shader_type spatial;
render_mode blend_mix, depth_draw_never;

uniform float thickness : hint_range(0.0,0.5) = 0.0;
uniform float cover : hint_range(0.0, 1.0) = 0.0;
uniform vec4 snow_color : source_color = vec4(0.92, 0.96, 1.0, 1.0);
uniform float snow_roughness : hint_range(0.0, 1.0) = 0.85;
varying float exposure;
varying vec3 local_position;

void vertex() {
	exposure = normalize(MODEL_NORMAL_MATRIX * NORMAL).y;
	local_position = VERTEX;
	float slope = smoothstep(0.30, 0.85, exposure);
	float world_scale = max(0.0001, length(mat3(MODEL_MATRIX) * NORMAL));
	VERTEX += NORMAL * ((0.006 + cover * thickness * slope) / world_scale);
}

void fragment() {
	float slope = smoothstep(0.30, 0.85, exposure);
	if (slope < 0.001) {
		discard;
	}
	float texture_variation = 0.97 + 0.03 * sin(dot(local_position.xz, vec2(17.3, 4.7))) *
		sin(dot(local_position.xz, vec2(6.3, -14.9)));
	ALBEDO = snow_color.rgb * texture_variation;
	ROUGHNESS = snow_roughness;
	ALPHA = cover * slope;
}
