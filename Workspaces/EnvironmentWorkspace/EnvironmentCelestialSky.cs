using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal static class EnvironmentCelestialSky
{
    private const string OriginalSky = "_kiwi_night_sky_original";
    private const string CelestialMaterial = "_kiwi_night_sky";
    private const string ParameterState = "_kiwi_night_sky_parameters";

    internal static void OrientSceneLights(Godot.Environment environment, Settings state, Basis environmentBasis)
    {
        EnvironmentSkyModes.OrientCustom(environment,state,environmentBasis);
        if (environment.Sky?.SkyMaterial is not ShaderMaterial program || !program.HasMeta(CelestialMaterial)) return;
        if (!environmentBasis.IsFinite() || Math.Abs(environmentBasis.Determinant()) < 1e-8f) return;
        var basis = environmentBasis.Orthonormalized();
        // Sky shader directions are evaluated in the sky's rotated frame.
        // Keep the authored sky rotation while mapping climate directions
        // through the environment actor's world orientation.
        var toSky = Basis.FromEuler(environment.SkyRotation).Inverse() * basis;
        foreach (string key in new[] { "sun_direction", "moon_direction" })
        {
            if (!state.TryGetValue(key, out var value) || value.VariantType != Variant.Type.Vector3) continue;
            var direction = toSky * value.AsVector3();
            if (direction.IsFinite() && !direction.IsZeroApprox()) program.SetShaderParameter(key, direction.Normalized());
        }
    }
    private const string Code = """
        shader_type sky;
        uniform vec4 zenith : source_color;
        uniform vec4 horizon : source_color;
        uniform vec4 ground : source_color;
        uniform vec4 ground_horizon : source_color;
        uniform vec3 sun_direction = vec3(.4, .8, .4);
        uniform vec3 moon_direction = vec3(0.0, .4, -.9);
        uniform float night;
        uniform float star_density;
        uniform float star_brightness;
        uniform int star_seed;
        uniform float star_color_variation = 1.0;
        uniform float star_twinkle;
        uniform float twinkle_phase;
        uniform bool show_stars = true;
        uniform bool show_moon = true;
        uniform vec4 moon_color : source_color = vec4(.77,.85,1.0,1.0);
        uniform float moon_brightness = 1.0;
        uniform vec4 sun_disk_color : source_color = vec4(1.0,.89,.7,1.0);
        uniform float sun_disk_brightness = 1.0;
        uniform float sun_disk_radius;
        uniform float moon_phase;
        uniform float moon_radius;
        uniform float cloud_attenuation;
        uniform bool show_celestial;
        uniform float cloud_cover;
        uniform float cloud_scale = 1.0;
        uniform vec2 cloud_offset;
        float hash_cell(ivec2 cell) {
            uint bits = uint(cell.x) * uint(374761393) + uint(cell.y) * uint(668265263);
            bits = (bits ^ (bits >> uint(13))) * uint(1274126177);
            return float((bits ^ (bits >> uint(16))) & uint(16777215)) / 16777215.0;
        }
        float cloud_noise(vec2 point) {
            ivec2 base = ivec2(floor(point));
            vec2 blend = fract(point);
            blend = blend * blend * (3.0 - 2.0 * blend);
            return mix(mix(hash_cell(base), hash_cell(base + ivec2(1, 0)), blend.x),
                mix(hash_cell(base + ivec2(0, 1)), hash_cell(base + ivec2(1, 1)), blend.x), blend.y);
        }
        float cloud_density(vec2 point) {
            float value = 0.0;
            float weight = 0.54;
            for (int octave = 0; octave < 4; octave++) {
                value += cloud_noise(point) * weight;
                point = mat2(vec2(1.8, 1.0), vec2(-1.0, 1.8)) * point + vec2(7.3, 11.9);
                weight *= 0.47;
            }
            return value;
        }
        void sky() {
            vec3 direction = normalize(EYEDIR);
            float elevation = direction.y;
            float h = pow(clamp(abs(elevation), 0.0, 1.0), .42);
            vec3 color = elevation >= 0.0 ? mix(horizon.rgb, zenith.rgb, h) : mix(ground_horizon.rgb, ground.rgb, h);
            float sun = max(0.0, dot(direction, sun_direction));
            float sun_disk = sun_disk_radius > 0.0 ?
                smoothstep(cos(sun_disk_radius * 1.1), cos(sun_disk_radius * .9), sun) : pow(sun, 700.0);
            color += sun_disk_color.rgb * (sun_disk * 1.5 + pow(sun, 28.0) * .25) *
                sun_disk_brightness * (1.0 - night) * cloud_attenuation;
            if (show_celestial && night > 0.0) {
                vec2 grid = SKY_COORDS * vec2(240.0, 120.0);
                ivec2 cell = ivec2(floor(grid));
                cell += ivec2(star_seed % 32749, (star_seed / 32749) % 32719);
                float chance = hash_cell(cell);
                vec2 center = vec2(hash_cell(cell + ivec2(27, 17)), hash_cell(cell + ivec2(8, 51))) * .68 + .16;
                float sparkle = (1.0 - smoothstep(.035, .13, length(fract(grid) - center)))
                    * step(1.0 - star_density * .45, chance) * smoothstep(.0, .22, elevation);
                vec3 starlight = mix(vec3(1.0), mix(vec3(.55, .72, 1.0), vec3(1.0, .84, .64),
                    hash_cell(cell + ivec2(3, 81))), star_color_variation);
                float twinkle = mix(1.0, .65 + .35 * sin(twinkle_phase + hash_cell(cell + ivec2(13, 9)) * 6.2831853), star_twinkle);
                float alignment = dot(direction, moon_direction);
                float disk = smoothstep(cos(moon_radius), cos(moon_radius * .92), alignment);
                vec3 moon_reference = abs(moon_direction.y) > .99 ? vec3(1, 0, 0) : vec3(0, 1, 0);
                vec3 right = normalize(cross(moon_direction, moon_reference));
                vec3 up = cross(right, moon_direction);
                vec2 uv = vec2(dot(direction, right), dot(direction, up)) / max(.001, sin(moon_radius));
                float phase = acos(clamp(moon_phase * 2.0 - 1.0, -1.0, 1.0));
                vec3 normal = vec3(uv, sqrt(max(0.0, 1.0 - dot(uv, uv))));
                float illuminated = smoothstep(-.025, .025, dot(normal, vec3(sin(phase), 0.0, cos(phase))));
                float surface = .82 + .1 * cos(uv.x * 17.0 + uv.y * 5.0) * sin(uv.y * 19.0) +
                    .08 * cos(uv.x * 41.0 - uv.y * 31.0);
                float halo = pow(max(0.0, alignment), 90.0) * .1 * moon_phase;
                float moon_horizon = smoothstep(-.02, .1, elevation);
                float moon_mask = show_moon ? disk : 0.0;
                vec3 stars = show_stars ? starlight * sparkle * star_brightness * twinkle * (1.0 - moon_mask) : vec3(0.0);
                vec3 moon = show_moon ? moon_color.rgb * moon_brightness * (disk * illuminated * surface * 1.5 + halo) * moon_horizon : vec3(0.0);
                color += (stars + moon) * night * cloud_attenuation;
            }
            if (cloud_cover > 0.0 && elevation > 0.0) {
                vec2 cloud_plane = direction.xz * (3.5 / cloud_scale / max(0.095, elevation)) + cloud_offset;
                float density = cloud_density(cloud_plane);
                float lower = mix(.76, .20, cloud_cover);
                float coverage = smoothstep(lower, lower + .14, density) * smoothstep(.025, .18, elevation);
                vec2 light_shift = sun_direction.xz * .25;
                float edge = clamp((density - cloud_density(cloud_plane - light_shift)) * 3.2 + .38, 0.0, 1.0);
                float overcast = smoothstep(.64, 1.0, cloud_cover);
                vec3 shade = mix(vec3(.54, .61, .68), vec3(.27, .33, .42), overcast);
                vec3 lit = mix(vec3(.95, .96, 1.0), vec3(.67, .70, .74), overcast);
                vec3 cloud = mix(shade, lit, clamp(edge + sun * .25, 0.0, 1.0));
                cloud = mix(cloud, vec3(.026, .034, .057) * (1.0 + .55 * edge), night);
                color = mix(color, cloud, coverage);
            }
            COLOR = color;
        }
        """;

    internal static void Evaluate(EnvironmentClimate source, Settings state)
    {
        bool customSun = source.sun_disk_diameter > 0 || source.sun_disk_brightness != 1 ||
            source.sun_disk_color != new Color(1f,.89f,.7f);
        if (!source.night_sky_enabled && !source.cloud_sky_enabled && !customSun && source.sky_control_mode!=3) return;
        double dusk = state["sun_elevation"].AsDouble();
        float night = 1 - Mathf.SmoothStep(-.22f, -.04f, (float)dusk);
        float clouds = state.GetValueOrDefault("cloud_coverage", 0f).AsSingle();
        float transmission = 1 - Math.Clamp(clouds, 0, 1) * .92f;
        float phase = Math.Clamp((float)source.moon_phase, 0, 1);
        float azimuth = Mathf.DegToRad((float)source.moon_azimuth);
        float altitude = Mathf.DegToRad((float)source.moon_elevation);
        float alongHorizon = MathF.Cos(altitude);
        var direction = new Vector3(MathF.Sin(azimuth) * alongHorizon, MathF.Sin(altitude), -MathF.Cos(azimuth) * alongHorizon);
        state["celestial_night"] = night;
        state["celestial_transmission"] = transmission;
        state["moon_direction"] = direction;
        state["moonlight_color"] = source.moonlight_color;
        state["star_twinkle_phase"] = source.night_sky_enabled && source.stars_enabled && source.star_twinkle > 0
            ? (float)(state.GetValueOrDefault("precipitation_time",0.0).AsDouble() * .8 % Math.Tau) : 0f;
        if (source.night_sky_enabled && source.moon_enabled)
            state["moon_energy"] = (float)source.moonlight_energy * night * phase * transmission * state.GetValueOrDefault("climate_moon_energy",1f).AsSingle() *
                Mathf.SmoothStep(0, .15f, direction.Y);
    }

    internal static ProceduralSkyMaterial? Procedural(Godot.Environment environment)
    {
        if (environment.Sky?.SkyMaterial is ProceduralSkyMaterial procedural) return procedural;
        if (environment.Sky?.SkyMaterial is ShaderMaterial current && current.HasMeta(CelestialMaterial) && environment.HasMeta(OriginalSky))
            return environment.GetMeta(OriginalSky).As<Sky>()?.SkyMaterial as ProceduralSkyMaterial;
        return null;
    }

    internal static void Restore(Godot.Environment environment)
    {
        if (!environment.HasMeta(OriginalSky)) return;
        if (environment.Sky?.SkyMaterial is ShaderMaterial current && current.HasMeta(CelestialMaterial))
            environment.Sky = environment.GetMeta(OriginalSky).As<Sky>();
        environment.RemoveMeta(OriginalSky);
    }

    internal static void Apply(EnvironmentClimate source, Godot.Environment environment, ProceduralSkyMaterial? colors, Settings state)
    {
        if (colors == null || !state.ContainsKey("celestial_night") || environment.BackgroundMode != Godot.Environment.BGMode.Sky)
        {
            Restore(environment);
            return;
        }
        var program = environment.Sky?.SkyMaterial as ShaderMaterial;
        if (program == null || !program.HasMeta(CelestialMaterial))
        {
            if (environment.Sky is not { } original) return;
            environment.SetMeta(OriginalSky, original);
            using var shader = new Shader { Code = Code };
            program = new ShaderMaterial { Shader = shader };
            program.SetMeta(CelestialMaterial, true);
            using var sky = new Sky { SkyMaterial = program };
            environment.Sky = sky;
        }
        float clouds = source.cloud_sky_enabled ? state.GetValueOrDefault("cloud_coverage", 0f).AsSingle() : 0;
        float scale = double.IsFinite(source.cloud_sky_scale) ? (float)Math.Clamp(source.cloud_sky_scale, .1, 8) : 1;
        float drift = double.IsFinite(source.cloud_sky_drift) ? (float)Math.Clamp(source.cloud_sky_drift, 0, 8) : 1;
        var travel = state.GetValueOrDefault("precipitation_wind_travel", Vector3.Zero).AsVector3();
        var offset = clouds > 0 && travel.IsFinite()
            ? new Vector2(-travel.X, -travel.Z) * (.014f * drift / scale) : Vector2.Zero;
        using var parameters = new Godot.Collections.Array
        {
            colors.SkyTopColor, colors.SkyHorizonColor, colors.GroundBottomColor, colors.GroundHorizonColor,
            state["sun_direction"], state["moon_direction"], state["celestial_night"], state["celestial_transmission"],
            source.moon_phase, source.moon_size, source.star_brightness, source.star_density, source.night_sky_enabled,
            source.stars_enabled, source.moon_enabled, source.star_seed, source.star_color_variation,
            source.star_twinkle, state["star_twinkle_phase"], source.moon_color, source.moon_brightness,
            source.sun_disk_diameter, source.sun_disk_brightness, source.sun_disk_color, clouds, scale, offset
        };
        long stamp = GD.Hash(parameters);
        if (program.GetMeta(ParameterState, -1L).AsInt64() == stamp) return;
        program.SetMeta(ParameterState, stamp);
        program.SetShaderParameter("zenith", colors.SkyTopColor);
        program.SetShaderParameter("horizon", colors.SkyHorizonColor);
        program.SetShaderParameter("ground", colors.GroundBottomColor);
        program.SetShaderParameter("ground_horizon", colors.GroundHorizonColor);
        program.SetShaderParameter("sun_direction", state["sun_direction"]);
        program.SetShaderParameter("moon_direction", state["moon_direction"]);
        program.SetShaderParameter("night", state["celestial_night"]);
        program.SetShaderParameter("cloud_attenuation", state["celestial_transmission"]);
        program.SetShaderParameter("moon_phase", source.moon_phase);
        program.SetShaderParameter("moon_radius", Mathf.DegToRad((float)source.moon_size * .5f));
        program.SetShaderParameter("star_brightness", source.star_brightness);
        program.SetShaderParameter("star_density", source.star_density);
        program.SetShaderParameter("show_celestial", source.night_sky_enabled);
        program.SetShaderParameter("show_stars",source.stars_enabled);
        program.SetShaderParameter("show_moon",source.moon_enabled);
        program.SetShaderParameter("star_seed",source.star_seed);
        program.SetShaderParameter("star_color_variation",source.star_color_variation);
        program.SetShaderParameter("star_twinkle",source.star_twinkle);
        program.SetShaderParameter("twinkle_phase",state["star_twinkle_phase"]);
        program.SetShaderParameter("moon_color",source.moon_color);
        program.SetShaderParameter("moon_brightness",source.moon_brightness);
        program.SetShaderParameter("sun_disk_color",source.sun_disk_color);
        program.SetShaderParameter("sun_disk_brightness",source.sun_disk_brightness);
        program.SetShaderParameter("sun_disk_radius",Mathf.DegToRad((float)source.sun_disk_diameter*.5f));
        program.SetShaderParameter("cloud_cover", Math.Clamp(clouds, 0, 1));
        program.SetShaderParameter("cloud_scale", scale);
        program.SetShaderParameter("cloud_offset", offset);
    }
}
