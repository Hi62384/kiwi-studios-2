using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class EnvironmentWeatherRuntime : RefCounted
{
    private static readonly (string Key, EnvironmentPrecipitationKind Kind)[] PrecipitationKinds =
    {
        ("rain", EnvironmentPrecipitationKind.Rain), ("snow", EnvironmentPrecipitationKind.Snow),
        ("hail", EnvironmentPrecipitationKind.Hail), ("dust",EnvironmentPrecipitationKind.Dust)
    };

    public void update(Node3D runtime, Settings state, Camera3D? camera)
    {
        if (runtime is not KiwiEnvironmentRuntime environment || !GodotObject.IsInstanceValid(environment)) return;
        var batches = environment.WeatherBatches;
        ulong started=Time.GetTicksUsec();
        environment.WeatherMetrics=default;
        // A linked environment may remain referenced while its Scene tab is detached.
        // Neither it nor a detached camera has a valid global transform.
        bool attached = environment.IsInsideTree() && GodotObject.IsInstanceValid(camera) && camera!.IsInsideTree();
        var pose = attached ? environment.GlobalTransform : Transform3D.Identity;
        if (!attached || !pose.IsFinite() || Math.Abs(pose.Basis.Determinant()) < 1e-10f)
        {
            foreach (var batch in batches.Values) batch.Node.Hide();
            environment.WeatherFlash?.Hide();
            environment.WeatherBolt?.Node.Hide();
            environment.RainSplashes?.Hide();
            environment.HailImpacts?.Hide();
            environment.MoonLight?.Hide();
            environment.Thunder?.Stop();
            environment.Foliage.Reset();
            environment.WaterWeather.Reset();
            environment.GroundWetness.Reset();
            environment.AccumulationHistory.Reset();
            environment.RainPuddles.Hide();
            environment.PrecipitationSurfaces.Detach();
            return;
        }
        UpdateLightning(environment, state);
        UpdateMoonlight(environment, state);

        double time = state.GetValueOrDefault("precipitation_time", 0.0).AsDouble();
        if (!double.IsFinite(time)) time = 0;
        var wind = state.GetValueOrDefault("wind_velocity", Vector3.Zero).AsVector3();
        if (!wind.IsFinite()) wind = Vector3.Zero;
        var travel = state.GetValueOrDefault("precipitation_wind_travel", wind * (float)time).AsVector3();
        if (!travel.IsFinite()) travel = Vector3.Zero;
        int seed = state.GetValueOrDefault("precipitation_seed", 1).AsInt32();
        var localToWorld = pose;
        var worldToLocal = localToWorld.AffineInverse();
        ulong fieldStarted=Time.GetTicksUsec();
        var wakeDirection = wind;
        wind = environment.TerrainWind.Sample(environment, camera.GlobalPosition, wind, wakeDirection);
        travel = environment.TerrainWind.Sample(environment, camera.GlobalPosition, travel, wakeDirection);

        using var regions = state.GetValueOrDefault("precipitation_regions", new Godot.Collections.Array()).AsGodotArray();
        var weatherBounds = new Aabb(camera.GlobalPosition - EnvironmentWeatherBatch.Extent / 2, EnvironmentWeatherBatch.Extent);
        var localBounds = worldToLocal * weatherBounds;
        var shelters = environment.PrecipitationShelters.Near(regions, localBounds, time);
        EnvironmentPrecipitationField? field = null;
        if (environment.document?.climate is { } climate && state.TryGetValue("precipitation_base", out var global))
        {
            var candidate = environment.PrecipitationField;
            var amounts = global.VariantType == Variant.Type.Vector4 ? global.AsVector4()
                : new Vector4(global.AsVector3().X, global.AsVector3().Y, 0, global.AsVector3().Z);
            candidate.Prepare(regions, localBounds, amounts, climate,time,state.GetValueOrDefault("precipitation_global_dust",0f).AsSingle());
            if (candidate.Spatial) field = candidate;
        }
        var weatherBasis = localToWorld.Basis.Orthonormalized();
        EnvironmentPrecipitationWind? windField = null;
        bool precipitation = false;
        foreach (var (key, kind) in PrecipitationKinds)
            precipitation |= (field?.Maximum(kind) ?? state.GetValueOrDefault(key, 0.0).AsDouble()) > .015;
        if (precipitation && environment.document?.climate is { } windClimate &&
            state.TryGetValue("precipitation_global_wind", out var globalWind) && globalWind.AsVector3().IsFinite() &&
            state.TryGetValue("precipitation_global_travel", out var globalTravel) && globalTravel.AsVector3().IsFinite() &&
            environment.PrecipitationWind.Prepare(environment, windClimate, camera.GlobalPosition, globalWind.AsVector3(), worldToLocal, time))
        {
            windField = environment.PrecipitationWind;
            // Anchor the analytic particle trajectories to the global field;
            // local wakes then bend the falling paths over their flight age.
            wind = globalWind.AsVector3();
            travel = globalTravel.AsVector3();
        }
        var profile=EnvironmentPrecipitationProfile.From(environment.document?.climate);
        double fieldMs=(Time.GetTicksUsec()-fieldStarted)/1000.0;
        ulong surfaceStarted=Time.GetTicksUsec();
        environment.Foliage.Update(environment,state,worldToLocal);
        environment.WaterWeather.Update(environment,state,worldToLocal);
        bool occlude = state.GetValueOrDefault("precipitation_geometry_occlusion", false).AsBool();
        float splashStrength = Math.Clamp(state.GetValueOrDefault("rain_splash_strength", 0f).AsSingle(), 0, 1);
        float hailStrength=(float)Math.Clamp(environment.document?.climate?.hail_impact_strength??0,0,1);
        double Amount(string key,EnvironmentPrecipitationKind kind)=>Math.Clamp(field?.Maximum(kind)??state.GetValueOrDefault(key,0.0).AsDouble(),0,1);
        bool rainImpacts=splashStrength>.001f&&Amount("rain",EnvironmentPrecipitationKind.Rain)>.015;
        bool hailImpacts=hailStrength>.001f&&Amount("hail",EnvironmentPrecipitationKind.Hail)>.015;
        var surfaces = occlude || profile.Water || rainImpacts || hailImpacts ? environment.PrecipitationSurfaces : null;
        uint collisionMask = occlude || rainImpacts || hailImpacts ? EnvironmentPrecipitationSurfaces.CollisionMask : 0u;
        if (surfaces != null) surfaces.Prepare(environment, localToWorld, camera.GlobalPosition, profile.Water, collisionMask);
        else environment.PrecipitationSurfaces.Detach();
        var space = surfaces == null ? null : environment.GetWorld3D()?.DirectSpaceState;
        using var query = space != null ? new PhysicsRayQueryParameters3D
        {
            CollisionMask = collisionMask, CollideWithAreas = false
        } : null;
        EnvironmentAnimatedOcclusion? animatedOcclusion = null;
        if (environment.document?.climate is { } accumulation &&
            (accumulation.ground_wetness_enabled || accumulation.ground_snow_enabled || accumulation.puddles_enabled))
        {
            using var authored = state.TryGetValue("climate_overrides", out var raw) ? raw.AsGodotDictionary() : new Settings();
            var actor = environment.GetParent() as EnvironmentActorRuntime;
            if (occlude && surfaces != null) animatedOcclusion = surfaces.CaptureAnimated(environment);
            environment.AccumulationHistory.Prepare(accumulation, time, authored, actor?.actor,
                actor?.ClimateHistoryClip, actor?.ClimateHistoryOverrides, animatedOcclusion);
        }
        else environment.AccumulationHistory.Reset();
        surfaces?.SetHistoricalMode(animatedOcclusion?.Signature ?? 0);
        var excluded = animatedOcclusion != null ? new Godot.Collections.Array<Rid>(animatedOcclusion.Exclusions) : null;
        using var historyQuery = excluded != null ? new PhysicsRayQueryParameters3D
        {
            CollisionMask = EnvironmentPrecipitationSurfaces.CollisionMask, CollideWithAreas = false, Exclude = excluded
        } : null;
        var accumulationQuery = historyQuery ?? query;
        environment.GroundWetness.Update(environment, state, worldToLocal, environment.PrecipitationShelters.All,
            occlude ? surfaces : null, occlude ? space : null, occlude ? accumulationQuery : null);
        environment.RainPuddles.Update(environment, state, worldToLocal, environment.PrecipitationShelters.All,
            occlude ? surfaces : null, occlude ? space : null, occlude ? accumulationQuery : null, camera.GlobalPosition);
        double surfaceMs=(Time.GetTicksUsec()-surfaceStarted)/1000.0;
        ulong particlesStarted=Time.GetTicksUsec();
        int visible=0,capacity=0;
        foreach (var (key, kind) in PrecipitationKinds)
        {
            bool rain = kind == EnvironmentPrecipitationKind.Rain;
            bool hail = kind == EnvironmentPrecipitationKind.Hail;
            bool dust = kind == EnvironmentPrecipitationKind.Dust;
            double amount = Amount(key,kind);
            batches.TryGetValue(key, out var batch);
            if (amount <= .015 || dust && profile.DustDensity<=.001f)
            {
                batch?.Node.Hide();
                if (rain) environment.RainSplashes?.Hide();
                if(hail)environment.HailImpacts?.Hide();
                continue;
            }
            if (batch == null)
            {
                batch = new EnvironmentWeatherBatch(kind);
                batches.Add(key, batch);
                environment.AddChild(batch.Node);
            }
            EnvironmentRainSplashes? splashes = null;
            if (rain && rainImpacts && space != null)
            {
                if (environment.RainSplashes == null)
                {
                    environment.RainSplashes = new EnvironmentRainSplashes();
                    environment.AddChild(environment.RainSplashes.Node);
                }
                splashes = environment.RainSplashes;
            }
            else if (rain) environment.RainSplashes?.Hide();
            if(hail&&hailImpacts&&space!=null)
            {
                if(environment.HailImpacts==null)
                {
                    environment.HailImpacts=new EnvironmentRainSplashes(true);
                    environment.AddChild(environment.HailImpacts.Node);
                }
                splashes=environment.HailImpacts;
            }
            else if(hail)environment.HailImpacts?.Hide();
            // Airborne dust uses authored shelters, not the falling-particle
            // heightfield, so dust can move horizontally beside structures.
            bool traceSurface = !dust && (occlude || profile.Water || splashes != null);
            // Impact-only settings must not enable solid collision for other
            // particle types when they are tracing water only.
            if(query!=null) query.CollisionMask = occlude || splashes!=null ? EnvironmentPrecipitationSurfaces.CollisionMask : 0u;
            batch.SetAppearance(EnvironmentPrecipitationAppearance.From(environment.document?.climate,kind));
            batch.Update(time, camera.GlobalPosition, weatherBasis * wind, weatherBasis * travel, amount, seed,
                worldToLocal, shelters, environment.PrecipitationShelters.Revision, field?.SpatialFor(kind)==true ? field : null,
                traceSurface ? surfaces : null, traceSurface ? space : null, traceSurface ? query : null, splashes, hail?hailStrength:splashStrength, windField,profile);
            visible+=batch.VisibleCount;capacity+=batch.Capacity;
        }
        environment.WeatherMetrics=new EnvironmentWeatherMetrics(fieldMs,surfaceMs,(Time.GetTicksUsec()-particlesStarted)/1000.0,
            (Time.GetTicksUsec()-started)/1000.0,visible,capacity,regions.Count);
    }

    private static void UpdateLightning(KiwiEnvironmentRuntime environment, Settings state)
    {
        float energy = state.GetValueOrDefault("lightning_energy", 0f).AsSingle();
        if (!(energy > .002f) || !float.IsFinite(energy))
        {
            environment.WeatherFlash?.Hide();
            environment.WeatherBolt?.Node.Hide();
            return;
        }
        if (environment.WeatherFlash == null)
        {
            environment.WeatherFlash = new DirectionalLight3D
            {
                Name = "Climate Lightning", TopLevel = true, ShadowEnabled = true, SkyMode = DirectionalLight3D.SkyModeEnum.LightOnly
            };
            environment.AddChild(environment.WeatherFlash);
        }
        var flash = environment.WeatherFlash;
        var direction = state.GetValueOrDefault("lightning_direction", new Vector3(.5f, -1, .5f)).AsVector3();
        if (!direction.IsFinite() || direction.IsZeroApprox()) direction = new Vector3(.5f, -1, .5f);
        direction = environment.GlobalBasis.Orthonormalized() * direction;
        var up = Mathf.Abs(direction.Normalized().Dot(Vector3.Up)) > .99f ? Vector3.Right : Vector3.Up;
        flash.Basis = Basis.LookingAt(direction, up);
        flash.LightEnergy = energy;
        flash.LightColor = state.GetValueOrDefault("lightning_color", Colors.White).AsColor();
        flash.Show();
        if (state.TryGetValue("lightning_bolt_height", out var height))
        {
            if (environment.WeatherBolt == null)
            {
                environment.WeatherBolt = new EnvironmentLightningBolt();
                environment.AddChild(environment.WeatherBolt.Node);
            }
            var strike = state.GetValueOrDefault("lightning_bolt_origin", Vector3.Zero).AsVector3();
            var pose = new Transform3D(environment.GlobalBasis.Orthonormalized(), environment.GlobalTransform * strike);
            environment.WeatherBolt.Show(state.GetValueOrDefault("lightning_bolt_seed", 1L).AsInt64(), height.AsSingle(), pose, flash.LightColor, energy);
        }
        else environment.WeatherBolt?.Node.Hide();
    }

    private static void UpdateMoonlight(KiwiEnvironmentRuntime environment, Settings state)
    {
        float energy = state.GetValueOrDefault("moon_energy", 0f).AsSingle();
        if (environment.GetParent() is EnvironmentActorRuntime && !environment.Get("include_lighting").AsBool() ||
            !(energy > .0001f) || !float.IsFinite(energy))
        {
            environment.MoonLight?.Hide();
            return;
        }
        if (environment.MoonLight == null)
        {
            environment.MoonLight = new DirectionalLight3D
            {
                Name = "Climate Moonlight", TopLevel = true, ShadowEnabled = true,
                SkyMode = DirectionalLight3D.SkyModeEnum.LightOnly, LightColor = new Color(.71f, .8f, 1)
            };
            environment.AddChild(environment.MoonLight);
        }
        var direction = state["moon_direction"].AsVector3();
        if (!direction.IsFinite() || direction.IsZeroApprox())
        {
            environment.MoonLight.Hide();
            return;
        }
        direction = (environment.GlobalBasis.Orthonormalized() * direction).Normalized();
        var up = Math.Abs(direction.Dot(Vector3.Up)) > .99f ? Vector3.Right : Vector3.Up;
        environment.MoonLight.Basis = Basis.LookingAt(-direction, up);
        environment.MoonLight.LightEnergy = energy;
        environment.MoonLight.LightColor = state.GetValueOrDefault("moonlight_color",new Color(.71f,.8f,1)).AsColor();
        environment.MoonLight.Show();
    }

    public void release(Node3D runtime)
    {
        if (runtime is not KiwiEnvironmentRuntime environment) return;
        environment.GroundWetness.Reset();
        environment.AccumulationHistory.Reset();
        environment.WeatherFlash?.QueueFree();
        environment.WeatherFlash = null;
        environment.WeatherBolt?.Node.QueueFree();
        environment.WeatherBolt = null;
        environment.RainSplashes?.Node.QueueFree();
        environment.RainSplashes = null;
        environment.HailImpacts?.Node.QueueFree();
        environment.HailImpacts=null;
        environment.WeatherMetrics=default;
        environment.MoonLight?.QueueFree();
        environment.MoonLight = null;
        environment.Thunder?.Release();
        environment.Thunder = null;
        environment.Foliage.Reset();
        environment.WaterWeather.Reset();
        foreach (var batch in environment.WeatherBatches.Values)
        {
            batch.Node.Hide();
            batch.Node.Multimesh = null;
            batch.Node.QueueFree();
        }
        environment.WeatherBatches.Clear();
    }
}

internal readonly record struct EnvironmentWeatherMetrics(double FieldMs,double SurfaceMs,double ParticleMs,double TotalMs,int Visible,int Capacity,int Regions);

internal sealed class EnvironmentWeatherBatch
{
    internal static readonly Vector3 Extent = new(48, 28, 48);
    private readonly EnvironmentPrecipitationKind _kind;
    private readonly MultiMesh _mesh;
    private readonly StandardMaterial3D _material;
    private EnvironmentPrecipitationAppearance _appearance;
    private readonly float[] _buffer;
    private readonly Vector4[] _seeds;
    private (double Time, Vector3 Center, Vector3 Wind, Vector3 Travel, int Count, int Seed, Transform3D WorldToLocal, int Shelters, int Field, int Surfaces, uint CollisionMask, float Splash, int WindField, EnvironmentPrecipitationProfile Profile)? _previous;
    private int? _previousSeed;

    public MultiMeshInstance3D Node { get; }
    internal int Capacity=>_seeds.Length;
    internal int VisibleCount=>Node.Visible?_mesh.VisibleInstanceCount:0;

    public EnvironmentWeatherBatch(EnvironmentPrecipitationKind kind)
    {
        _kind = kind;
        bool rain = kind == EnvironmentPrecipitationKind.Rain;
        bool hail = kind == EnvironmentPrecipitationKind.Hail;
        bool dust=kind==EnvironmentPrecipitationKind.Dust;
        _appearance=EnvironmentPrecipitationAppearance.From(null,kind);
        _material = new StandardMaterial3D
        {
            AlbedoColor = _appearance.Color,
            Transparency = hail ? BaseMaterial3D.TransparencyEnum.Disabled : BaseMaterial3D.TransparencyEnum.Alpha,
            Roughness = rain ? .2f : hail ? .37f : .9f
        };
        Mesh mesh = rain
            ? new CapsuleMesh { Radius = .012f, Height = .18f, RadialSegments = 6, Rings = 2, Material = _material }
            : new SphereMesh { Radius = hail ? .044f : dust?.028f:.035f, Height = hail ? .088f : dust?.056f:.07f,
                RadialSegments = 6, Rings = 3, Material = _material };
        int count = rain ? 1800 : hail ? 750 : dust?800:900;
        _mesh = new MultiMesh
        {
            Mesh = mesh,
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            InstanceCount = count,
            VisibleInstanceCount = 0,
            CustomAabb = new Aabb(-Extent / 2, Extent).Grow(.5f)
        };
        _buffer = new float[count * 12];
        _seeds = new Vector4[count];
        Node = new MultiMeshInstance3D
        {
            Name = "Climate " + kind,
            Multimesh = _mesh,
            TopLevel = true,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
    }

    internal void SetAppearance(EnvironmentPrecipitationAppearance appearance)
    {
        if (_appearance == appearance) return;
        _appearance=appearance;
        _material.AlbedoColor=appearance.Color;
        _material.Transparency=_kind==EnvironmentPrecipitationKind.Hail && appearance.Color.A>=.999f
            ? BaseMaterial3D.TransparencyEnum.Disabled : BaseMaterial3D.TransparencyEnum.Alpha;
        _material.ShadingMode=appearance.Unshaded ? BaseMaterial3D.ShadingModeEnum.Unshaded : BaseMaterial3D.ShadingModeEnum.PerPixel;
    }

    public void Update(double time, Vector3 camera, Vector3 wind, Vector3 travel, double amount, int seed,
        Transform3D worldToLocal, IReadOnlyList<EnvironmentPrecipitationShelters.Shelter> shelters, int shelterRevision,
        EnvironmentPrecipitationField? field, EnvironmentPrecipitationSurfaces? surfaces,
        PhysicsDirectSpaceState3D? space, PhysicsRayQueryParameters3D? query, EnvironmentRainSplashes? splashes, float splashStrength, EnvironmentPrecipitationWind? windField = null,EnvironmentPrecipitationProfile? configured=null)
    {
        Node.Show();
        var profile=configured??EnvironmentPrecipitationProfile.From(null);
        bool dust=_kind==EnvironmentPrecipitationKind.Dust;
        int count = Mathf.Clamp((int)Math.Round(_seeds.Length * amount * profile.Density*(dust?profile.DustDensity:1)), 0, _seeds.Length);
        var input = (time, camera, wind, travel, count, seed, worldToLocal, shelterRevision,
            field?.Revision ?? -1, space != null ? surfaces!.HeightRevision : -1, query?.CollisionMask ?? 0u, splashes != null ? splashStrength : 0, windField?.Revision ?? -1,profile);
        if (_previous == input)
        {
            splashes?.Finish();
            return;
        }
        _previous = input;
        bool rain = _kind == EnvironmentPrecipitationKind.Rain;
        bool hail = _kind == EnvironmentPrecipitationKind.Hail;
        if (_previousSeed != seed)
        {
            using var random = new RandomNumberGenerator { Seed = unchecked((uint)seed) ^ (rain ? 43631U : hail ? 31249U : dust?56783U:19333U) };
            for (int i = 0; i < _seeds.Length; i++)
                _seeds[i] = new Vector4(random.Randf(), random.Randf(), random.Randf(), random.Randf());
            _previousSeed = seed;
        }

        // The field is sampled from authored time and camera position. It can be
        // drawn immediately after a seek without advancing any GPU particle state.
        Node.GlobalPosition = camera;
        float windFactor = profile.Wind(_kind);
        float speedFactor = profile.Speed(_kind), sizeFactor = profile.Size(_kind);
        bool trace = space != null && query != null;
        bool localWind=windField != null && windFactor!=0;
        var drift = wind * windFactor;
        var displacement = travel * windFactor;
        splashes?.Begin(camera);
        Func<Vector3, Vector3>? sampleWind = windField == null ? null : windField.Sample;
        Func<Vector3, float>? sampleHeight = space != null && query != null && profile.PathSamples > 1
            ? point => surfaces!.HeightAt(point, space, query) : null;
        int visibleCount = 0;
        for (int i = 0; i < count; i++)
        {
            var sample = _seeds[i];
            float speed = (rain ? Mathf.Lerp(18, 27, sample.W) : hail ? Mathf.Lerp(12, 22, sample.W) : dust?Mathf.Lerp(.18f,.6f,sample.W):Mathf.Lerp(.5f, 2.2f, sample.W))*speedFactor;
            double flutter = rain || hail ? 0 : Math.Sin(time * (1 + sample.W) + sample.X * Math.Tau) * (dust?1.4:.8*profile.SnowFlutter);
            double lift=dust?Math.Sin(time*(.7+sample.W)+sample.Z*Math.Tau)*1.3:0;
            var position = new Vector3(
                Wrap((sample.X - .5) * Extent.X + displacement.X + flutter - camera.X, Extent.X),
                Wrap((sample.Y - .5) * Extent.Y + displacement.Y - speed * time + lift - camera.Y, Extent.Y),
                Wrap((sample.Z - .5) * Extent.Z + displacement.Z - flutter - camera.Z, Extent.Z));
            var localDrift = drift;
            if (localWind)
            {
                float age = Math.Clamp((Extent.Y * .5f - position.Y) / speed, 0, 4);
                var offset = profile.PathSamples>1?EnvironmentPrecipitationTransport.Deflect(camera+position,drift,speed,age,windFactor,profile.PathSamples,sampleWind!):
                    (windField!.Sample(camera+position)*windFactor-drift)*age;
                // This is a bounded visual deflection, not a fluid solver.
                if (profile.PathSamples==1 && offset.LengthSquared() > 64) offset = offset.Normalized() * 8;
                position = new Vector3(Wrap(position.X + offset.X, Extent.X),
                    Wrap(position.Y + offset.Y, Extent.Y), Wrap(position.Z + offset.Z, Extent.Z));
                if (rain || trace) localDrift = windField!.Sample(camera + position) * windFactor;
            }
            var world = camera + position;
            var local = field!=null || shelters.Count>0 ? worldToLocal * world : Vector3.Zero;
            if (field != null)
            {
                float weatherThreshold = ((sample.W * 3.1731f + sample.Z * 1.319f) % 1) * (float)amount;
                if(field.Amount(local, _kind) <= weatherThreshold) continue;
            }
            if (shelters.Count > 0)
            {
                float threshold = (sample.X + sample.Y + sample.Z) % 1;
                bool blocked = false;
                foreach (var shelter in shelters)
                {
                    if (shelter.Weight(local) <= threshold) continue;
                    blocked = true;
                    break;
                }
                if (blocked) continue;
            }
            if (space != null && query != null)
            {
                var velocity=localDrift-Vector3.Up*speed;
                if(profile.PathSamples>1 && velocity.Y<-.01f)
                {
                    float age=Math.Clamp((Extent.Y*.5f-position.Y)/Math.Max(.1f,-velocity.Y),0,4);
                    if(EnvironmentPrecipitationTransport.Impact(world,velocity,age,profile.PathSamples,
                        sampleHeight!,out var impact,out float sinceImpact))
                    {splashes?.Add(impact,sinceImpact,sample.W,splashStrength);continue;}
                    // Impact already sampled the current position as its last
                    // step. Avoid a redundant height lookup for every clear drop.
                }
                else
                {
                    float height = surfaces!.HeightAt(world, space, query);
                    if (world.Y < height)
                    {
                        float age = (height - world.Y) / Math.Max(1, speed - localDrift.Y);
                        splashes?.Add(new Vector3(world.X, height, world.Z), age, sample.W, splashStrength);
                        continue;
                    }
                }
            }
            var basis = Basis.Identity;
            if (rain)
            {
                var velocity = localDrift - Vector3.Up * speed;
                if (velocity.LengthSquared() > .000001f)
                    basis = new Basis(new Quaternion(Vector3.Down, velocity.Normalized()));
            }
            else if (hail || dust) basis = basis.Scaled(Vector3.One * Mathf.Lerp(.65f, 1.45f, sample.W));
            if(sizeFactor!=1)basis=basis.Scaled(Vector3.One*sizeFactor);
            WriteTransform(_buffer, visibleCount++ * 12, basis, position);
        }
        Array.Clear(_buffer, visibleCount * 12, _buffer.Length - visibleCount * 12);
        _mesh.Buffer = _buffer;
        _mesh.VisibleInstanceCount = visibleCount;
        splashes?.Finish();
    }

    private static float Wrap(double value, float size) =>
        (float)(value - Math.Floor((value + size / 2) / size) * size);

    internal static void WriteTransform(float[] buffer, int index, Basis basis, Vector3 position)
    {
        buffer[index] = basis.X.X;
        buffer[index + 1] = basis.Y.X;
        buffer[index + 2] = basis.Z.X;
        buffer[index + 3] = position.X;
        buffer[index + 4] = basis.X.Y;
        buffer[index + 5] = basis.Y.Y;
        buffer[index + 6] = basis.Z.Y;
        buffer[index + 7] = position.Y;
        buffer[index + 8] = basis.X.Z;
        buffer[index + 9] = basis.Y.Z;
        buffer[index + 10] = basis.Z.Z;
        buffer[index + 11] = position.Z;
    }
}
