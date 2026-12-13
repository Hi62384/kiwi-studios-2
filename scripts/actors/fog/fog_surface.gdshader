shader_type fog;
uniform float base_density=1.0;
uniform float density_multiplier=1.0;
uniform float contrast=1.0;
uniform float density_offset=0.0;
uniform float threshold=0.0;
uniform float maximum_density=64.0;
uniform float opacity=1.0;
uniform float scattering=1.0;
uniform float absorption=0.0;
uniform int render_style=0;
uniform float stylization=1.0;
uniform int shading_bands=3;
uniform vec4 shadow_tint:source_color=vec4(0.35,0.42,0.55,1.0);
uniform float highlight=1.0;
uniform bool cloud_lighting=false;
uniform float cloud_shadow_strength=1.0;
uniform float silver_lining=0.0;
uniform bool cloud_lod=false;
uniform float cloud_detail_distance=50.0;
uniform sampler3D cloud_low:filter_linear,repeat_enable;
uniform bool scene_ground=false;
uniform float scene_ground_flags[5];
uniform sampler2D scene_ground_height:filter_linear,repeat_disable;
uniform vec3 sun_direction=vec3(0.0,1.0,0.0);
uniform vec4 sun_color:source_color=vec4(0.0);
uniform vec3 viewer_position=vec3(0.0);
uniform bool haze_enabled=false;
uniform float haze_visibility_distance=1000.0;
uniform vec4 haze_color:source_color=vec4(0.72,0.79,0.86,1.0);
uniform float haze_height=0.0;
uniform float haze_height_falloff=0.01;
uniform float haze_horizon_blend=0.35;
uniform float haze_scattering=1.0;
uniform float haze_sky_influence=0.0;
uniform vec4 base_color:source_color=vec4(1.0);
uniform vec4 secondary:source_color=vec4(1.0);
uniform vec4 third_color:source_color=vec4(1.0);
uniform vec4 fourth_color:source_color=vec4(1.0);
uniform int gradient_stops=2;
uniform vec2 gradient_positions=vec2(0.33,0.66);
uniform vec4 emission_color:source_color=vec4(0.0);
uniform float emission_energy=1.0;
uniform int gradient_mode=0;
uniform vec3 gradient_direction=vec3(0.0,1.0,0.0);
uniform vec3 gradient_range=vec3(0.0,1.0,1.0);
uniform bool world_mapping=false;
uniform mat4 world_to_local;
uniform bool has_exclusion = false;
uniform mat4 exclusion_to_local;
uniform int exclusion_shape = 0;
uniform vec3 exclusion_size = vec3(1.0);
uniform vec3 exclusion_bounds_min = vec3(0.0);
uniform vec3 exclusion_bounds_size = vec3(1.0);
uniform float exclusion_softness = 0.05;
uniform float exclusion_strength = 1.0;
uniform sampler3D exclusion_mesh : filter_linear, repeat_disable;
uniform vec3 volume_dimensions=vec3(4.0,2.0,4.0);
uniform bool has_simulation=false;
uniform bool has_simulation_mask=false;
// Editor-only source preview while a density field is being painted.
uniform bool editor_paint_preview=false;
uniform bool has_source_field=false;
uniform sampler3D simulation_density:filter_linear,repeat_disable;
uniform bool has_thermal_simulation=false;
uniform sampler3D simulation_heat:filter_linear,repeat_disable;
uniform float thermal_emission=4.0;
uniform mat4 simulation_to_unit;
uniform bool procedural_motion=false;
uniform vec3 motion_unit_offset=vec3(0.0);
uniform vec3 motion_world_offset=vec3(0.0);
uniform mat3 motion_rotation;
uniform float motion_turbulence=0.0;
uniform float motion_scale=1.0;
uniform float motion_phase=0.0;
uniform float motion_seed=0.0;
uniform vec3 texture_scale=vec3(1.0);
uniform vec3 texture_offset=vec3(0.0);
uniform mat3 texture_rotation;
uniform int texture_mapping=0;
uniform float texture_strength=1.0;
uniform float texture_contrast=1.0;
uniform bool texture_tiling=true;
uniform sampler2D color_map:source_color,filter_linear_mipmap,repeat_enable;
uniform sampler2D density_map:filter_linear_mipmap,repeat_enable;
uniform sampler2D mask_map:filter_linear_mipmap,repeat_enable;
uniform sampler2D detail_map:filter_linear_mipmap,repeat_enable;
uniform sampler3D density_volume:filter_linear,repeat_enable;
uniform sampler3D color_volume:source_color,filter_linear,repeat_enable;
uniform bool has_color=false;
uniform bool has_density=false;
uniform bool has_mask=false;
uniform bool has_detail=false;
uniform bool has_density_volume=false;
uniform bool has_color_volume=false;
uniform vec4 field_mode[5]; // enabled, type, combine, target
uniform vec4 field_params[5]; // strength, start, end, exponent
uniform vec4 field_direction[5]; // xyz direction, world space
uniform vec4 field_scale[5]; // xyz scale, invert
uniform vec4 field_offset[5]; // xyz offset, contrast
uniform vec4 field_color[5];
uniform float field_threshold[5];
uniform float field_value[5];
uniform float field_has_mask[5];
uniform vec4 field_shape[5]; // size xyz, primitive type
uniform vec4 field_cloud_ground[5]; // formation type, world elevation, height falloff
uniform vec4 field_rotation[5]; // quaternion
uniform float field_edge[5];
uniform sampler3D field_0:filter_linear,repeat_enable;
uniform sampler3D field_1:filter_linear,repeat_enable;
uniform sampler3D field_2:filter_linear,repeat_enable;
uniform sampler3D field_3:filter_linear,repeat_enable;
uniform sampler3D field_4:filter_linear,repeat_enable;
uniform sampler3D mask_0:filter_linear,repeat_disable;
uniform sampler3D mask_1:filter_linear,repeat_disable;
uniform sampler3D mask_2:filter_linear,repeat_disable;
uniform sampler3D mask_3:filter_linear,repeat_disable;
uniform sampler3D mask_4:filter_linear,repeat_disable;
uniform int shape_kind=3;
uniform float edge_fade=0.1;
uniform bool global_volume=false;
uniform bool has_boundary=false;
uniform sampler3D boundary_map:filter_linear,repeat_disable;
uniform bool boundary_actor=false;
uniform mat4 boundary_world_to_unit;

vec4 sample_mapped_2d(sampler2D tex,vec2 p){
	if(!texture_tiling){vec2 half_texel=0.5/vec2(textureSize(tex,0));p=clamp(p,half_texel,vec2(1.0)-half_texel);}
	return textureLod(tex,p,0.0);
}
vec3 volume_coordinates(sampler3D tex,vec3 p){
	if(!texture_tiling){vec3 half_texel=0.5/vec3(textureSize(tex,0));return clamp(p,half_texel,vec3(1.0)-half_texel);}
	return p;
}
vec4 mapped_2d(sampler2D tex,vec3 p){
	if(texture_mapping==0){return sample_mapped_2d(tex,p.xy);}
	return (sample_mapped_2d(tex,p.xy)+sample_mapped_2d(tex,p.yz)+sample_mapped_2d(tex,p.zx))/3.0;
}
float ramp(float v,vec3 range){return pow(clamp((v-range.x)/max(0.0001,range.y-range.x),0.0,1.0),max(0.01,range.z));}
float shape_distance(vec3 p,vec4 shape){
	vec3 e=max(abs(shape.xyz)*0.5,vec3(0.0005));int kind=int(shape.w);float r=min(e.x,min(e.y,e.z));
	if(kind==1){return length(p)-r;}
	if(kind==2){return (length(p/e)-1.0)*r;}
	if(kind==3){return max(length(p.xz/e.xz)-1.0,abs(p.y)/e.y-1.0)*r;}
	if(kind==4){return max(length(p.xz/e.xz)-(0.5-p.y/(e.y*2.0)),abs(p.y)/e.y-1.0)*r;}
	if(kind==5){r=min(e.x,e.z);p.y-=clamp(p.y,-max(0.0,e.y-r),max(0.0,e.y-r));return length(p)-r;}
	vec3 q=abs(p)-e;return length(max(q,vec3(0.0)))+min(max(q.x,max(q.y,q.z)),0.0);
}
float combine_field(float a,float b,int mode,float strength){
	if(mode==0){return a+b*strength;}
	if(mode==1){return a*mix(1.0,b,clamp(strength,0.0,1.0));}
	if(mode==2){return mix(a,max(a,b),clamp(strength,0.0,1.0));}
	if(mode==3){return mix(a,min(a,b),clamp(strength,0.0,1.0));}
	if(mode==4){return max(0.0,a-b*strength);}
	return mix(a,b,clamp(strength,0.0,1.0));
}
float exclusion_transmission(vec3 world){
	if(!has_exclusion){return 1.0;}
	vec3 local=(exclusion_to_local*vec4(world,1.0)).xyz;
	float inside=0.0;
	if(exclusion_shape==6){
		vec3 q=(local/exclusion_size-exclusion_bounds_min)/exclusion_bounds_size;
		if(all(greaterThanEqual(q,vec3(0.0)))&&all(lessThanEqual(q,vec3(1.0)))){
			vec3 edge_distance=min(q,vec3(1.0)-q)*exclusion_bounds_size*exclusion_size;
			float border=smoothstep(0.0,exclusion_softness,min(edge_distance.x,min(edge_distance.y,edge_distance.z)));
			inside=border*textureLod(exclusion_mesh,q,0.0).r;
		}
	}else{
		inside=smoothstep(0.0,exclusion_softness,-shape_distance(local,vec4(exclusion_size,float(exclusion_shape))));
	}
	return 1.0-inside*exclusion_strength;
}
float sample_field(int i,vec3 p,vec3 unit,vec3 world){
	int mode=int(field_mode[i].y);
	float f=field_value[i];
	if(mode==1){f=p.y;}
	if(mode==2){f=1.0-length(p-vec3(0.5))*2.0;}
	if(mode==3){f=dot(p,normalize(field_direction[i].xyz+vec3(0.000001)));}
	if(mode==4||mode==5||mode==7||mode==8){
		if(i==0){f=textureLod(field_0,p,0.0).r;}
		else if(i==1){f=textureLod(field_1,p,0.0).r;}
		else if(i==2){f=textureLod(field_2,p,0.0).r;}
		else if(i==3){f=textureLod(field_3,p,0.0).r;}
		else{f=textureLod(field_4,p,0.0).r;}
		if(i==0&&mode==8&&cloud_lod){float blend=smoothstep(cloud_detail_distance,cloud_detail_distance*1.5,length(world-viewer_position));f=mix(f,textureLod(cloud_low,p,0.0).r,blend);}
		if(mode==8&&field_cloud_ground[i].x>3.5){
			float ground=field_cloud_ground[i].y;
			if(scene_ground&&scene_ground_flags[i]>0.5){vec2 ground_uv=clamp(unit.xz,vec2(0.03125),vec2(0.96875));ground_uv.x=(float(i)+ground_uv.x)/5.0;ground=textureLod(scene_ground_height,ground_uv,0.0).r;}
			float height_falloff=exp(-max(0.0,world.y-ground)/max(0.01,field_cloud_ground[i].z));
			f=field_cloud_ground[i].x>4.5?height_falloff:f*height_falloff;
		}
		f=pow(max(0.0,f-field_threshold[i]),field_offset[i].w);
		if(mode==7&&(any(lessThan(p,vec3(0.0)))||any(greaterThan(p,vec3(1.0))))){f=0.0;}
	}else if(mode==6){
		vec4 q=field_rotation[i];vec3 point=p-vec3(0.5);point+=2.0*cross(-q.xyz,cross(-q.xyz,point)+q.w*point);
		f=smoothstep(0.0,max(0.0001,field_edge[i]),-shape_distance(point,field_shape[i]));
	}else if(mode>0){f=ramp(f,vec3(field_params[i].yz,field_params[i].w));}
	if(field_scale[i].w>0.5){f=1.0-f;}
	return f;
}
float sample_field_mask(int i,vec3 unit){
	if(field_has_mask[i]<0.5){return 1.0;}
	if(i==0){return textureLod(mask_0,unit,0.0).r;}
	if(i==1){return textureLod(mask_1,unit,0.0).r;}
	if(i==2){return textureLod(mask_2,unit,0.0).r;}
	if(i==3){return textureLod(mask_3,unit,0.0).r;}
	return textureLod(mask_4,unit,0.0).r;
}
float actor_boundary_transmission(vec3 world){
	if(has_simulation&&!editor_paint_preview&&has_simulation_mask){return 1.0;}
	if(!boundary_actor){return 1.0;}
	if(!has_boundary){return 0.0;}
	vec3 point=(boundary_world_to_unit*vec4(world,1.0)).xyz;
	if(any(lessThan(point,vec3(0.0)))||any(greaterThan(point,vec3(1.0)))){return 0.0;}
	return textureLod(boundary_map,point,0.0).r;
}
float simulation_transmission(vec3 world){
	if(!has_simulation||editor_paint_preview||!has_simulation_mask){return 1.0;}
	vec3 p=(simulation_to_unit*vec4(world,1.0)).xyz;
	if(any(lessThan(p,vec3(0.0)))||any(greaterThan(p,vec3(1.0)))){return 0.0;}
	return textureLod(simulation_density,p,0.0).g;
}
int display_shape(){
	return has_simulation&&!editor_paint_preview?3:shape_kind;
}
float cloud_concentration(vec3 world,vec3 object_position){
	vec3 local=(world_to_local*vec4(world,1.0)).xyz;
	vec3 unit=local/max(volume_dimensions,vec3(0.0001))+vec3(0.5);
	if(any(lessThan(unit,vec3(0.0)))||any(greaterThan(unit,vec3(1.0)))){return 0.0;}
	float concentration=base_density;
	if(has_simulation&&!editor_paint_preview){
		vec3 sim=(simulation_to_unit*vec4(world,1.0)).xyz;
		if(any(lessThan(sim,vec3(0.0)))||any(greaterThan(sim,vec3(1.0)))){return 0.0;}
		concentration*=textureLod(simulation_density,sim,0.0).r;
	}
	vec3 moving_unit=unit;vec3 moving_world=world;
	if(procedural_motion){
		moving_unit=motion_rotation*(unit-vec3(0.5))+vec3(0.5)-motion_unit_offset;
		moving_world=motion_rotation*(world-object_position)+object_position-motion_world_offset;
		vec3 q=local/max(0.001,motion_scale);
		vec3 displacement=(sin(q.zxy+vec3(motion_phase))-sin(q.zxy+vec3(motion_seed)))*motion_turbulence;
		moving_unit+=displacement/volume_dimensions;moving_world+=displacement;
	}
	for(int i=0;i<5;i++){
		if(field_mode[i].x<0.5||field_mode[i].w>=0.5){continue;}
		if(has_simulation&&!editor_paint_preview&&has_source_field&&i==0){continue;}
		vec3 p=(field_direction[i].w>0.5?moving_world:moving_unit)*field_scale[i].xyz+field_offset[i].xyz;
		float f=sample_field(i,p,unit,world);
		float influence=field_params[i].x*sample_field_mask(i,unit);
		concentration=combine_field(concentration,f,int(field_mode[i].z),influence);
	}
	vec3 position=world_mapping?world:unit;
	vec3 uv=texture_rotation*(position*texture_scale)+texture_offset;
	if(!texture_tiling){uv=clamp(uv,vec3(0.001),vec3(0.999));}
	if(has_density){concentration*=mix(1.0,pow(max(0.0,mapped_2d(density_map,uv).r),texture_contrast),texture_strength);}
	if(has_detail){concentration*=mix(1.0,pow(max(0.0,mapped_2d(detail_map,uv).r),texture_contrast),texture_strength);}
	if(has_mask){concentration*=mapped_2d(mask_map,uv).r;}
	if(has_density_volume){concentration*=textureLod(density_volume,volume_coordinates(density_volume,uv),0.0).r;}
	float boundary=1.0;
	if(!global_volume){
		int primitive=0;
		int kind=display_shape();
		if(kind==0){primitive=2;}
		else if(kind==1){primitive=4;}
		else if(kind==2){primitive=3;}
		else if(kind==5){primitive=1;}
		else if(kind==6){primitive=5;}
		float inside=-shape_distance(local,vec4(volume_dimensions,float(primitive)));
		boundary=smoothstep(0.0,max(0.0001,edge_fade),inside);
		if(kind==7&&!boundary_actor){boundary*=has_boundary?textureLod(boundary_map,unit,0.0).r:0.0;}
	}
	return clamp(pow(max(0.0,concentration+density_offset-threshold),contrast)*density_multiplier*opacity*(1.0+absorption),0.0,maximum_density)*boundary*actor_boundary_transmission(world)*simulation_transmission(world);
}
void fog(){
	vec3 local=(world_to_local*vec4(WORLD_POSITION,1.0)).xyz;
	vec3 unit=local/max(volume_dimensions,vec3(0.0001))+vec3(0.5);
	vec3 pos=world_mapping?WORLD_POSITION:unit;
	vec3 uv=texture_rotation*(pos*texture_scale)+texture_offset;
	if(!texture_tiling){uv=clamp(uv,vec3(0.001),vec3(0.999));}
	float density=base_density;
	if(has_simulation&&!editor_paint_preview){vec3 sample_point=(simulation_to_unit*vec4(WORLD_POSITION,1.0)).xyz;density*=textureLod(simulation_density,clamp(sample_point,vec3(0.0),vec3(1.0)),0.0).r;}
	vec3 moving_unit=unit;vec3 moving_world=WORLD_POSITION;
	if(procedural_motion){
		moving_unit=motion_rotation*(unit-vec3(0.5))+vec3(0.5)-motion_unit_offset;
		moving_world=motion_rotation*(WORLD_POSITION-OBJECT_POSITION)+OBJECT_POSITION-motion_world_offset;
		vec3 q=local/max(0.001,motion_scale);vec3 displacement=(sin(q.zxy+vec3(motion_phase))-sin(q.zxy+vec3(motion_seed)))*motion_turbulence;
		moving_unit+=displacement/volume_dimensions;moving_world+=displacement;
	}
	vec3 tint=base_color.rgb;
	float g=pos.y;
	if(gradient_mode==2){g=pos.x;}
	if(gradient_mode==3){g=length(pos-vec3(0.5))*2.0;}
	if(gradient_mode==4){g=dot(pos,normalize(gradient_direction+vec3(0.000001)));}
	if(gradient_mode>0){
		float t=ramp(g,gradient_range);
		if(gradient_stops==2){tint=mix(tint,secondary.rgb,t);}
		else if(gradient_stops==3){float p=clamp(gradient_positions.x,0.001,0.999);tint=t<p?mix(tint,secondary.rgb,t/p):mix(secondary.rgb,third_color.rgb,(t-p)/(1.0-p));}
		else{float p=clamp(gradient_positions.x,0.001,0.998);float q=clamp(gradient_positions.y,p+0.001,0.999);tint=t<p?mix(tint,secondary.rgb,t/p):(t<q?mix(secondary.rgb,third_color.rgb,(t-p)/(q-p)):mix(third_color.rgb,fourth_color.rgb,(t-q)/(1.0-q)));}
	}
	vec3 emitted=emission_color.rgb*emission_energy;
	if(has_simulation&&has_thermal_simulation&&!editor_paint_preview){
		vec3 heat_uv=clamp((simulation_to_unit*vec4(WORLD_POSITION,1.0)).xyz,vec3(0.0),vec3(1.0));
		float hot_mass=max(0.0,textureLod(simulation_heat,heat_uv,0.0).r);
		float temperature=clamp(hot_mass/max(textureLod(simulation_density,heat_uv,0.0).r,0.000001),0.0,1.0);
		vec3 flame=mix(vec3(0.55,0.025,0.001),vec3(1.0,0.3,0.025),smoothstep(0.12,0.55,temperature));
		flame=mix(flame,vec3(1.0,0.85,0.48),smoothstep(0.55,1.0,temperature));
		emitted+=flame*hot_mass*smoothstep(0.08,0.35,temperature)*thermal_emission;
	}
	for(int i=0;i<5;i++){
		if(field_mode[i].x<0.5){continue;}
		if(has_simulation&&!editor_paint_preview&&has_source_field&&i==0&&field_mode[i].w<0.5){continue;}
		vec3 p=(field_direction[i].w>0.5?moving_world:moving_unit)*field_scale[i].xyz+field_offset[i].xyz;
		float f=sample_field(i,p,unit,WORLD_POSITION);
		float influence=field_params[i].x*sample_field_mask(i,unit);
		if(field_mode[i].w<0.5){density=combine_field(density,f,int(field_mode[i].z),influence);}
		else if(field_mode[i].w<1.5){tint=mix(tint,field_color[i].rgb,clamp(f*influence,0.0,1.0));}
		else{emitted+=field_color[i].rgb*f*influence;}
	}
	if(has_color){tint*=mix(vec3(1.0),mapped_2d(color_map,uv).rgb,texture_strength);}
	if(has_density){density*=mix(1.0,pow(max(0.0,mapped_2d(density_map,uv).r),texture_contrast),texture_strength);}
	if(has_detail){density*=mix(1.0,pow(max(0.0,mapped_2d(detail_map,uv).r),texture_contrast),texture_strength);}
	if(has_mask){density*=mapped_2d(mask_map,uv).r;}
	if(has_density_volume){density*=textureLod(density_volume,volume_coordinates(density_volume,uv),0.0).r;}
	if(has_color_volume){tint*=textureLod(color_volume,volume_coordinates(color_volume,uv),0.0).rgb;}
	float boundary=1.0;
	if(!global_volume){
		float distance_inside=-SDF;
		int kind=display_shape();
		// The native volume is a box while simulating. Source painting still
		// needs the authored primitive rather than the temporary simulation box.
		if(has_simulation&&editor_paint_preview&&kind<3){
			int primitive=kind==0?2:(kind==1?4:3);
			distance_inside=-shape_distance(local,vec4(volume_dimensions,float(primitive)));
		}
		if(kind==5){distance_inside=min(SIZE.x,min(SIZE.y,SIZE.z))*0.5-length(local);}
		if(kind==6){vec3 q=local;float r=min(SIZE.x,SIZE.z)*0.5;q.y-=clamp(q.y,-max(0.0,SIZE.y*0.5-r),max(0.0,SIZE.y*0.5-r));distance_inside=r-length(q);}
		boundary=smoothstep(0.0,max(0.0001,edge_fade),distance_inside);
		if(kind==7&&!boundary_actor){boundary*=has_boundary?textureLod(boundary_map,unit,0.0).r:0.0;}
	}
	density=pow(max(0.0,density+density_offset-threshold),contrast)*density_multiplier;
	if(cloud_lighting||render_style>0){
		float optical_depth=0.0;
		float distance_step=min(volume_dimensions.x,min(volume_dimensions.y,volume_dimensions.z))/6.0;
		for(int sample_index=1;sample_index<=6;sample_index++){
			vec3 sample_world=WORLD_POSITION+sun_direction*distance_step*float(sample_index);
			optical_depth+=cloud_concentration(sample_world,OBJECT_POSITION)*exclusion_transmission(sample_world)*distance_step;
		}
		float transmission=exp(-optical_depth*cloud_shadow_strength);
		float shade=transmission;
		if(render_style==1){shade=floor(transmission*float(shading_bands))/float(max(shading_bands,1));}
		if(render_style==2){shade=smoothstep(0.15,0.8,transmission);}
		if(render_style==3){shade=mix(transmission,smoothstep(0.1,0.9,transmission),0.5);}
		if(render_style>0){tint=mix(tint,tint*mix(shadow_tint.rgb,vec3(highlight),clamp(shade,0.0,1.0)),stylization);}
		else{tint*=mix(0.35,1.0,transmission);}
		vec3 view_ray=normalize(WORLD_POSITION-viewer_position+vec3(0.000001));
		float backlight=pow(max(0.0,dot(view_ray,normalize(sun_direction))),8.0);
		float edge=exp(-density*2.0)*(1.0-exp(-density*8.0));
		emitted+=sun_color.rgb*silver_lining*backlight*edge*transmission;
	}
	boundary*=exclusion_transmission(WORLD_POSITION)*actor_boundary_transmission(WORLD_POSITION)*simulation_transmission(WORLD_POSITION);
	float haze_density=0.0;
	if(haze_enabled){
		float distance_to_camera=length(WORLD_POSITION-viewer_position);
		float height_density=exp(-max(0.0,WORLD_POSITION.y-haze_height)*haze_height_falloff);
		float horizontal_view=1.0-abs(normalize(WORLD_POSITION-viewer_position+vec3(0.000001)).y);
		float horizon=smoothstep(0.45,1.0,horizontal_view)*haze_horizon_blend;
		haze_density=(2.9957323/max(1.0,haze_visibility_distance))*height_density*(1.0+horizon);
	}
	float total_density=max(0.0,density)+haze_density;
	vec3 total_scattering=total_density>0.000001?(tint*scattering*max(0.0,density)+haze_color.rgb*haze_scattering*haze_density)/total_density:vec3(0.0);
	DENSITY=clamp(total_density*opacity*(1.0+absorption),0.0,maximum_density)*boundary;
	ALBEDO=clamp(total_scattering/(1.0+absorption),vec3(0.0),vec3(1.0));
	EMISSION=emitted*opacity*boundary;
}
