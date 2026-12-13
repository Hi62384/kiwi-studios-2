using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
public partial class FogMotionBridgeOperations
{
    public void emit_sources(KiwiTimelinePhysics controller, string id, Settings state, Settings values, double time, double dt)
    {
        int n = state["fog_n"].AsInt32();
        if (n is < 1 or > 32 || !double.IsFinite(time) || !double.IsFinite(dt) || dt < 0)
        { state["fog_transport_error"]="Fog source grid or timestep is invalid."; return; }
        var points = FogTransportOperations.Topology(n).Positions;
        var domain = state["fog_pose"].AsTransform3D();
        var dimensions = state["fog_size"].AsVector3();
        if (!FogUsableTransform(domain) || !dimensions.IsFinite() ||
            dimensions.X <= 0 || dimensions.Y <= 0 || dimensions.Z <= 0)
        { state["fog_transport_error"]="Fog source domain transform or dimensions are invalid."; return; }
        var inverse = domain.AffineInverse();
        var previousDomain = state.GetValueOrDefault("fog_source_domain", domain).AsTransform3D();
        var previousInverse = !state.GetValueOrDefault("fog_world_window", false).AsBool() && FogUsableTransform(previousDomain)
            ? previousDomain.AffineInverse() : inverse;
        state["fog_source_domain"] = domain;
        double local = Local(controller, id, time);
        // dt is already expressed in this actor's clip-local simulation time.
        // Sampling the timeline at time - dt applies playback speed twice.
        double previousLocal = dt > 0 ? local - dt : local;
        float padding = dimensions.Length() / n * .5f;
        using var previousSources = state["fog_source_previous"].AsGodotDictionary();
        using var bursts = state["fog_bursts"].AsGodotDictionary();
        var cells = new List<int>();
        var weights = new List<float>();
        FogTransportOperations.InjectionBuffer? injection = null;

        for (int slot = 0; slot < FogMotionDefinition.SourceSlots.Length; slot++)
        {
            string key = FogMotionDefinition.SourceSlots[slot];
            if (Resolve(values.GetValueOrDefault(key, default(Variant))) is not { } resource)
            {
                previousSources.Remove(slot);
                continue;
            }
            using var source = resource.Get("values").AsGodotDictionary();
            if (!source.GetValueOrDefault("enabled", true).AsBool())
            {
                previousSources.Remove(slot);
                continue;
            }
            var pose = source_pose(controller, id, source, time);
            if (!FogUsableTransform(pose))
            { previousSources.Remove(slot); continue; }
            bool hadPrevious = previousSources.ContainsKey(slot);
            var previous = previousSources.GetValueOrDefault(slot, pose).AsTransform3D();
            previousSources[slot] = pose;
            double start = N(source, "start"), end = N(source, "end", -1), mass = 0;
            if (!double.IsFinite(local) || !double.IsFinite(previousLocal) || !double.IsFinite(start) || !double.IsFinite(end)) continue;
            if ((int)N(source, "mode") == 1)
            {
                if (local >= start && !bursts.ContainsKey(slot))
                {
                    bursts[slot] = true;
                    if (dt > 0 && previousLocal < start + .000001 || Mathf.IsEqualApprox(local, start))
                        mass = N(source, "burst", 1);
                }
            }
            else mass = N(source, "rate", .2) * Math.Max(0, Math.Min(local, end >= 0 ? end : local) - Math.Max(previousLocal, start));
            mass *= Math.Clamp(N(source, "density_scale", 1), 0, 100);
            if (mass <= 0 || !double.IsFinite(mass)) continue;

            cells.Clear();
            weights.Clear();
            int kind = (int)N(source, "shape", 1);
            if (kind == 0)
            {
                var unit = (inverse * pose.Origin) / dimensions + Vector3.One * .5f;
                if (!unit.IsFinite() || unit.X<0 || unit.Y<0 || unit.Z<0 || unit.X>1 || unit.Y>1 || unit.Z>1) continue;
                var p = unit * n;
                int x = Math.Clamp((int)p.X, 0, n - 1), y = Math.Clamp((int)p.Y, 0, n - 1), z = Math.Clamp((int)p.Z, 0, n - 1);
                cells.Add(x + n * (y + n * z));
                weights.Add(1);
            }
            else
            {
                var size = V(source, "size", Vector3.One * .5f).Abs().Max(Vector3.One * .001f);
                if (!size.IsFinite()) continue;
                var shapePose = pose;
                if (kind is 3 or 4)
                {
                    var direction = V(source, "direction", Vector3.Up);
                    if (direction.IsFinite() && !direction.IsZeroApprox())
                        shapePose *= new Transform3D(new Basis(new Quaternion(Vector3.Up, direction.Normalized())), Vector3.Zero);
                    if (kind == 3) size.Y = Math.Min(size.Y, padding * .5f);
                }

                var (first, last) = EmissionGridBounds(inverse * shapePose, dimensions, size, kind, padding, n);
                if (first.X > last.X || first.Y > last.Y || first.Z > last.Z) continue;
                var mesh = new Godot.Collections.Array<Image>();
                if (kind == 5)
                {
                    using var volume = _mesh.prepare(source.GetValueOrDefault("mesh", "").AsString());
                    using var slices = volume.GetValueOrDefault("slices", new GArray()).AsGodotArray();
                    foreach (var image in slices) mesh.Add(image.As<Image>());
                    string error = volume.GetValueOrDefault("error", "").AsString();
                    if (error.Length > 0) controller._warn("Fog source: " + error);
                    if (mesh.Count == 0) continue;
                }

                var sourceInverse = shapePose.AffineInverse();
                int fieldShape = kind switch { 1 => 2, 3 => 3, 4 => 4, _ => 0 };
                for (int z = first.Z; z <= last.Z; z++)
                for (int y = first.Y; y <= last.Y; y++)
                for (int x = first.X; x <= last.X; x++)
                {
                    int index = x + n * (y + n * z);
                    var point = sourceInverse * (domain * (points[index] * dimensions));
                    double distance = 0;
                    if (kind == 5)
                    {
                        var unit = point / size + Vector3.One * .5f;
                        if (!new Aabb(Vector3.Zero, Vector3.One).HasPoint(unit) || _field.sample_volume(mesh, unit, false) < .5) continue;
                    }
                    else
                    {
                        distance = _field.shape_distance(point, size, fieldShape);
                        if (distance > padding) continue;
                    }
                    cells.Add(index);
                    weights.Add((float)Math.Clamp(.5 - (padding > 0 ? distance / padding : 0), .01, 1));
                }
            }

            if (cells.Count == 0) continue;
            injection ??= new FogTransportOperations.InjectionBuffer(state);
            var velocity = pose.Basis.Orthonormalized() * V(source, "velocity", Vector3.Up);
            if (!velocity.IsFinite()) velocity = Vector3.Zero;
            if (source.GetValueOrDefault("inherit_velocity", true).AsBool() && dt > 0 &&
                float.IsFinite((float)dt) && (float)dt > 0 && hadPrevious && previous.IsFinite())
            {
                // Compute source movement in the moving grid's coordinates,
                // then convert back to world space for the shared spread path.
                var localMotion = (inverse * pose.Origin - previousInverse * previous.Origin) / (float)dt;
                if (localMotion.IsFinite()) velocity += domain.Basis * localMotion;
            }
            double authoredSpread = N(source, "spread");
            double spread = (double.IsFinite(authoredSpread) ? Math.Clamp(authoredSpread, 0, 180) : 0) * Math.PI / 180;
            var toDomain = inverse.Basis;
            if (spread <= 0 || velocity.IsZeroApprox())
            {
                injection.Add(cells, weights, mass, toDomain * velocity);
                continue;
            }
            using var seed = new GArray { (int)N(source, "seed", 1), slot, state["fog_step"] };
            using var rng = new RandomNumberGenerator { Seed = unchecked((ulong)(uint)GD.Hash(seed)) };
            var varied = new Vector3[cells.Count];
            var heading = velocity.Normalized();
            var axis = heading.Cross(Math.Abs(heading.Y) < .9 ? Vector3.Up : Vector3.Right).Normalized();
            float speed = velocity.Length();
            double cone = Math.Cos(spread);
            for (int i = 0; i < cells.Count; i++)
            {
                if (!injection.IsOpen(cells[i])) continue;
                var tilted = heading.Rotated(axis, (float)Math.Acos(Mathf.Lerp(cone, 1, rng.Randf())))
                    .Rotated(heading, rng.Randf() * Mathf.Tau);
                varied[i] = toDomain * tilted * speed;
            }
            injection.Add(cells, weights, mass, Vector3.Zero, varied);
        }
        injection?.Commit();
    }

    private static (Vector3I First, Vector3I Last) EmissionGridBounds(Transform3D inDomain, Vector3 dimensions,
        Vector3 size, int kind, float padding, int n)
    {
        var half = size.Abs().Max(Vector3.One * .001f) * .5f;
        float minimum = Math.Min(half.X, Math.Min(half.Y, half.Z));
        // The cone expands radially at the padded lower cap. Its broad phase covers that additional width.
        if (kind is 1 or 3 or 4) half *= 1 + padding / minimum * (kind == 4 ? 1.5f : 1);
        else if (kind != 5) half += Vector3.One * padding;
        var basis = inDomain.Basis;
        var reach = basis.X.Abs() * half.X + basis.Y.Abs() * half.Y + basis.Z.Abs() * half.Z;
        var lower = ((inDomain.Origin - reach) / dimensions + Vector3.One * .5f) * n - Vector3.One * 1.5f;
        var upper = ((inDomain.Origin + reach) / dimensions + Vector3.One * .5f) * n + Vector3.One * .5f;
        var limit = Vector3.One * (n - 1);
        if (!lower.IsFinite() || !upper.IsFinite()) return (Vector3I.Zero, new Vector3I(n - 1, n - 1, n - 1));
        if (lower.X > limit.X || lower.Y > limit.Y || lower.Z > limit.Z || upper.X < 0 || upper.Y < 0 || upper.Z < 0)
            return (Vector3I.One, Vector3I.Zero);
        var first = lower.Floor().Clamp(Vector3.Zero, limit);
        var last = upper.Ceil().Clamp(Vector3.Zero, limit);
        return (new Vector3I((int)first.X, (int)first.Y, (int)first.Z), new Vector3I((int)last.X, (int)last.Y, (int)last.Z));
    }

    private void ConfigureDissipation(KiwiTimelinePhysics controller, Settings options, Settings values, Settings state, Transform3D domain)
    {
        if (!values.GetValueOrDefault("fog_dissipation_enabled", true).AsBool())
        {
            options["dissipation"] = 0.0;
            return;
        }
        if (N(options, "dissipation") <= 0) return;
        var resource = Resolve(values.GetValueOrDefault("fog_dissipation_mask", default(Variant)));
        if (resource != null && !resource.Get("values").AsGodotDictionary().GetValueOrDefault("enabled", true).AsBool())
            resource = null;
        double variation = Math.Clamp(N(values, "fog_dissipation_variation"), 0, 1);
        if (resource == null && variation <= 0) return;
        using var prepared = resource != null
            ? _field.prepare_cpu(resource.Get("values").AsGodotDictionary(), 0)
            : new Settings();
        string fieldError = prepared.GetValueOrDefault("error", "").AsString();
        if (fieldError.Length > 0)
        {
            controller._warn("Fog dissipation mask: " + fieldError);
            // The missing mask cannot define where to dissipate. Avoid
            // evaluating it for every cell and preserve the fog until it is available.
            options["dissipation"] = 0.0;
            return;
        }
        var points = FogTransportOperations.Topology(state["fog_n"].AsInt32()).Positions;
        var size = state["fog_size"].AsVector3();
        if (resource != null)
        {
            using var fieldValues = resource.Get("values").AsGodotDictionary();
            if (fieldValues.GetValueOrDefault("cloud_follow_ground", false).AsBool())
            {
                using var ground = _ground.prepare(controller, domain, size, fieldValues);
                if (ground.TryGetValue("image", out var image) && image.VariantType == Variant.Type.Object && image.AsGodotObject() is Image)
                    prepared["ground"] = image;
                string error = ground.GetValueOrDefault("error", "").AsString();
                if (error.Length > 0) controller._warn("Fog dissipation mask: " + error);
            }
        }
        var weights = new float[points.Length];
        double phase = N(state, "fog_time") * N(values, "fog_turbulence_frequency", 1);
        double seed = N(values, "fog_seed", 1);
        for (int i = 0; i < points.Length; i++)
        {
            var unit = points[i] + Vector3.One * .5f;
            var world = domain * (points[i] * size);
            double weight = resource == null ? 1 : mask_value(prepared, unit, world);
            // Variation is smooth in space and time and deterministic on seek.
            double noise = .5 + .5 * Math.Sin(world.X * 1.7 + world.Y * 2.3 + world.Z * 1.3 + phase + seed);
            double factor = weight * (1 - variation + variation * noise * 2);
            weights[i] = double.IsFinite(factor) ? (float)Math.Clamp(factor, 0, 2) : 0;
        }
        options["sink_mask"] = weights;
    }


    public void step(KiwiTimelinePhysics controller,string id,Settings state,Settings config,double time,double dt) => step_with_vfx(controller,id,state,config,time,dt,null,1);

    internal void step_with_vfx(KiwiTimelinePhysics controller,string id,Settings state,Settings config,double time,double dt,IReadOnlyList<ParticleFogInjection.Sample>? particles,float velocityScale)
    {
        ulong started=Time.GetTicksUsec();var v=values(controller,id,time);var world=controller.animated_world(id,time,true);var dimensions=V(v,"volume_size",new Vector3(4,2,4)).Abs()*world.Basis.Scale.Abs();if(!double.IsFinite(time)||!double.IsFinite(dt)||dt<0||!FogUsableTransform(world)||!dimensions.IsFinite()){controller._warn("Fog motion needs a finite, non-degenerate domain transform.");return;}if(_definition.resolution(v)!=state["fog_n"].AsInt32()||!dimensions.Max(Vector3.One*.01f).IsEqualApprox(state["fog_size"].AsVector3())){if(!_solver.Resize(state,_definition.resolution(v),dimensions)){initialize(controller,id,state,config,time);if(!state.GetValueOrDefault("initialized",false).AsBool())return;controller._warn("Invalid prior fog grid; concentration restarted.");}}int behavior=(int)N(v,"fog_domain_behavior");state["fog_world_window"]=behavior==2;var nextPose=new Transform3D(world.Basis.Orthonormalized(),world.Origin);if(behavior==1)state["fog_pose"]=nextPose;else if(behavior==2&&!_solver.Recenter(state,nextPose)){controller._warn("Fog moving window could not remap the grid.");return;}state["fog_transport_error"]="";obstacles(controller,id,state,v,dt,time);string obstacleError=state.GetValueOrDefault("fog_transport_error","").AsString();if(obstacleError.Length>0){controller._warn(obstacleError);return;}emit_sources(controller,id,state,v,time,dt);if(particles!=null&&state.GetValueOrDefault("fog_transport_error","").AsString().Length==0)ParticleFogInjection.Inject(state,particles,velocityScale);string sourceError=state.GetValueOrDefault("fog_transport_error","").AsString();if(sourceError.Length>0){controller._warn(sourceError);return;}var fields=new GArray();var domain=state["fog_pose"].AsTransform3D();if(!FogUsableTransform(domain)){controller._warn("Fog motion domain is invalid.");return;}var inverse=domain.Basis.Inverse();for(int slot=0;slot<FogMotionDefinition.VelocitySlots.Length;slot++){var resource=Resolve(v.GetValueOrDefault(FogMotionDefinition.VelocitySlots[slot],default(Variant)));if(resource==null)continue;var source=resource.Get("values").AsGodotDictionary();if(!source.GetValueOrDefault("enabled",true).AsBool())continue;var pose=source_pose(controller,id,source,time);var direction=V(source,"direction",Vector3.Up);if(!pose.IsFinite()||!direction.IsFinite())continue;var center=domain.AffineInverse()*pose.Origin;direction=inverse*pose.Basis*direction;if(!center.IsFinite()||!direction.IsFinite())continue;var f=source.Duplicate();f["center"]=center;f["direction"]=direction;fields.Add(f);}double frequency=N(v,"fog_gust_frequency",1),gust=1+N(v,"fog_gust_strength")*Math.Sin(N(state,"fog_time")*frequency);var events=controller._events(config,Local(controller,id,time),dt);var eventImpulse=events["impulse"].AsVector3();if(eventImpulse.IsFinite()&&!eventImpulse.IsZeroApprox()){var velocity=state["fog_velocity"].AsVector3Array();var solid=state["fog_solid"].AsByteArray();var impulse=inverse*eventImpulse;if(impulse.IsFinite()&&solid.Length==velocity.Length){for(int i=0;i<velocity.Length;i++)if(solid[i]==0)velocity[i]+=impulse;state["fog_velocity"]=velocity;}}var wind=V(v,"fog_wind",Vector3.Zero)*(float)(N(v,"fog_wind_influence",1)*gust)+config["wind"].AsVector3();
        double environmentInfluence = N(v, "fog_environment_wind");
        if (double.IsFinite(environmentInfluence) && environmentInfluence > 0)
        {
            var sharedWind = config.GetValueOrDefault("environment_wind", Vector3.Zero).AsVector3();
            if (sharedWind.IsFinite()) wind += sharedWind * (float)Math.Clamp(environmentInfluence, 0, 8);
        }
        if (!wind.IsFinite()) wind = Vector3.Zero;
        state["fog_debug_wind"] = wind;
        var force=events["force"].AsVector3();if(force.IsFinite()&&!force.IsZeroApprox())fields.Add(new Settings{["center"]=Vector3.Zero,["radius"]=100000.0,["direction"]=inverse*force,["strength"]=1.0,["falloff"]=0.0});var options=new Settings{["wind"]=inverse*wind,["fields"]=fields,["buoyancy_direction"]=inverse*Vector3.Up,["closed"]=(int)N(v,"fog_boundaries")==1};foreach(var pair in new[]{("damping","fog_velocity_damping"),("boundary_drag","fog_boundary_drag"),("turbulence","fog_turbulence"),("turbulence_detail","fog_turbulence_detail"),("vorticity","fog_vorticity"),("turbulence_scale","fog_turbulence_scale"),("turbulence_frequency","fog_turbulence_frequency"),("seed","fog_seed"),("buoyancy","fog_buoyancy"),("pressure_iterations","fog_pressure_iterations"),("expansion","fog_expansion"),("diffusion","fog_diffusion"),("dissipation","fog_dissipation"),("max_density","fog_max_density")})options[pair.Item1]=v.GetValueOrDefault(pair.Item2,0.0);options["thermal_cooling"] = N(v, "fog_thermal_cooling", 1);options["thermal_buoyancy"] = N(v, "fog_thermal_buoyancy", 4);options["turbulence_bias"] = inverse * V(v, "fog_turbulence_bias", Vector3.Zero);options["expansion_direction"] = inverse * V(v, "fog_expansion_direction", Vector3.Zero);ConfigureDissipation(controller, options, v, state, domain);_solver.step(state,options,dt);string transportError=state.GetValueOrDefault("fog_transport_error","").AsString();if(transportError.Length>0)controller._warn(transportError);state["fog_cpu_ms"]=(Time.GetTicksUsec()-started)/1000.0;if(state["fog_clamped"].AsBool())controller._warn("Fog speed reached this grid's stable transport limit. Increase fixed steps or lower velocity / expansion.");
    }
}
