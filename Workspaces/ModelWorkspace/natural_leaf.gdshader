shader_type spatial;
render_mode cull_disabled, diffuse_burley;
uniform vec4 leaf_color:source_color=vec4(.14,.38,.055,1.);
uniform float leaf_color_variation:hint_range(0.,2.)=1.;
uniform float wind_strength:hint_range(0.,1.)=0.;
uniform float wind_speed=1.;
uniform bool deciduous=false;
instance uniform vec4 climate_wind=vec4(0.0);
instance uniform float climate_season=0.0;
varying float variation;
vec3 seasonal_foliage(vec3 base, float season){
	vec3 spring=mix(base,vec3(.16,.55,.055),.38);
	vec3 autumn=mix(base,vec3(.68,.17,.012),deciduous?.76:.35);
	vec3 winter=mix(base,vec3(.45,.54,.49),.48);
	if (season<1.0) return mix(spring,base,season);
	if (season<2.0) return mix(base,autumn,season-1.0);
	if (season<3.0) return mix(autumn,winter,season-2.0);
	return mix(winter,spring,season-3.0);
}
void vertex(){
	variation=sin(dot(VERTEX,vec3(12.9898,7.233,5.2)))*.5+.5;
	float phase=TIME*wind_speed+VERTEX.x*.7+VERTEX.z*.5;
	float weight=UV.y*UV.y;
	VERTEX.xz+=vec2(sin(phase),cos(phase*.83))*wind_strength*weight*.12;
	if (climate_wind.z>0.0) {
		vec3 breeze=inverse(mat3(MODEL_MATRIX))*vec3(climate_wind.x,0.0,climate_wind.y);
		float gust=.55+.45*sin(climate_wind.w*1.7+VERTEX.x*.8+VERTEX.z*.63);
		VERTEX+=breeze*weight*climate_wind.z*gust*.27;
	}
}
void fragment(){
	vec3 shade=leaf_color.rgb;
	if (climate_season>0.0) {
		float season=climate_season-1.0;
		if (deciduous && season>=2.95 && season<3.75) discard;
		shade=seasonal_foliage(shade,season);
	}
	ALBEDO=shade*mix(1.,mix(.83,1.13,variation),leaf_color_variation);
	ROUGHNESS=.85;
	BACKLIGHT=shade*.3;
}
