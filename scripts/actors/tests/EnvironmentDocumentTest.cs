using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class EnvironmentDocumentTest : Node
{
    [Export(PropertyHint.Enum, "Terrain Document,Materials,Climate")] public int Suite { get; set; }
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async void Run()
    {
        try
        {
            if (Suite == 0) Document();
            else if (Suite == 1) await Materials();
            else if (Suite == 2) await Climate();
            else throw new InvalidOperationException("Unknown environment fixture.");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        for (int frame = 0; frame < 3; frame++)
        {
            await Frames(1);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"ENVIRONMENT_DOCUMENT suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task Frames(int count)
    {
        for (int frame = 0; frame < count; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private static KiwiEnvironmentTerrain Terrain(KiwiEnvironmentDocument document, string id) =>
        (KiwiEnvironmentTerrain)document.terrain(id)!;

    private void Document()
    {
        using (var duplicateSession = new KiwiEnvironmentSession())
        {
            duplicateSession.add_group("Group");
            int count = duplicateSession.document.components.Count;
            duplicateSession.duplicate_selected(true);
            Check(duplicateSession._gesture.GetValueOrDefault("duplicate_preview", false).AsBool() &&
                duplicateSession.document.components.Count == count + 1,
                "Environment duplicate previews remain compatible with the shared move tool");
            duplicateSession.cancel();
            Check(duplicateSession.document.components.Count == count,
                "Cancel removes the previewed environment duplicate");
        }
        using var session = new KiwiEnvironmentSession();
        var item = session.add_terrain()!;
        string id = item.id;
        KiwiEnvironmentDocument Scene() => session.environment()!;
        KiwiEnvironmentTerrain TerrainNow() => Terrain(Scene(), id);
        Check(Scene().validate().Length == 0 && item.mesh!.vertices.Length == 65 * 65,
            "New terrain starts with valid native geometry");
        TerrainNow().prepare();
        var flat = TerrainNow().sample(Vector2.Zero);
        Check(Math.Abs(flat["height"].AsDouble()) < .00001 && flat["normal"].AsVector3().Y > .99,
            "Flat terrain has upward normals and correct heights");
        session.regenerate_terrain(id, new Settings { ["seed"] = 31, ["amplitude"] = 4.0 });
        var generated = TerrainNow().editable_mesh()!.vertices;
        session.regenerate_terrain(id, new Settings { ["seed"] = 32 });
        var other = TerrainNow().editable_mesh()!.vertices;
        session.regenerate_terrain(id, new Settings { ["seed"] = 31 });
        Check(!generated.SequenceEqual(other) && generated.SequenceEqual(TerrainNow().editable_mesh()!.vertices),
            "Seeds produce deterministic height geometry");
        double Height() => TerrainNow().sample(Vector2.Zero)["height"].AsDouble();
        double old = Height();
        session.begin_terrain(id);
        session.sculpt(Vector2.Zero, 3, 2, 1, 0);
        session.sculpt(Vector2.Zero, 3, 1, 1, 0);
        session.finish_terrain();
        double raised = Height();
        Check(raised > old + 2.9, "Brush changes actual terrain samples");
        session.undo();
        Check(Math.Abs(Height() - old) < .00001, "A multi-dab stroke undoes as one sparse edit");
        session.redo();
        Check(Math.Abs(Height() - raised) < .00001, "Redo restores exact heights");
        session.begin_terrain(id);
        session.sculpt(Vector2.Zero, 2, 1, 1, 1);
        session.finish_terrain(true);
        Check(Math.Abs(Height() - raised) < .00001, "Cancel restores original terrain samples");
        var terrain = TerrainNow();
        using var a = terrain.chunk_mesh(Vector2I.Zero);
        using var b = terrain.chunk_mesh(new Vector2I(1, 0));
        var left = a.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var right = b.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        Check(Enumerable.Range(0, 33).All(z => left[32 + z * 33] == right[z * 33]), "Adjacent native chunks share exact boundaries");
        terrain.dirty_chunks.Clear();
        session.begin_terrain(id);
        session.sculpt(new Vector2(-10, -10), 1, .1, 1, 0);
        session.finish_terrain();
        Check(terrain.dirty_chunks.Count < 4, "A local sculpt dirties only intersecting chunks");
        var edits = terrain.edits.ToArray();
        session.regenerate_terrain(id, new Settings { ["amplitude"] = 6.0 });
        Check(TerrainNow().edits.SequenceEqual(edits), "Regeneration preserves authored sculpt edits");
        var group = session.add_group("Forest")!;
        session.reparent_components(new() { id }, group.id);
        Check(Scene().component(id)?.parent_id == group.id, "Environment components support ordinary parenting");
        const string path = "user://environment-document.tres";
        try
        {
            Check(ResourceSaver.Save(Scene(), path) == Error.Ok, "Environment saves as an editable project resource");
            using var loaded = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded != null && loaded.environment_id == Scene().environment_id && Terrain(loaded, id).edits.SequenceEqual(edits) &&
                loaded.component(id)?.parent_id == group.id, "Save and reopen preserve identity, samples and hierarchy");
            using var snapshot = (KiwiEnvironmentDocument)Scene().snapshot();
            var copy = Terrain(snapshot, id);
            var changed = copy.edits;
            changed[0] = 123;
            copy.edits = changed;
            Check(copy.edits[0] == 123 && TerrainNow().edits[0] != 123, "Undo snapshots isolate sample arrays");
            session.regenerate_terrain(id, new Settings(), true);
            terrain = TerrainNow();
            Check(terrain.edits.Length == terrain.resolution * terrain.resolution && terrain.edits.Max() == 0,
                "Reset regenerates valid zeroed sculpt data");
            session.undo();
            Check(TerrainNow().edits.SequenceEqual(edits), "Undo restores authored samples after reset");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            session._undo.Clear();
            session._redo.Clear();
        }
    }

    private async Task Materials()
    {
        using var session = new KiwiEnvironmentSession();
        string id = session.add_terrain()!.id;
        var document = session.environment()!;
        var terrain = Terrain(document, id);
        var originalHeights = terrain.edits.ToArray();
        var ground = new StandardMaterial3D { AlbedoColor = Colors.Green };
        var paint = new StandardMaterial3D { AlbedoColor = Colors.SaddleBrown };
        var materialSettings = document.component_settings[id].AsGodotDictionary();
        materialSettings["material"] = ground;
        materialSettings["paint_material"] = paint;
        session.begin_terrain(id, true);
        session.sculpt(new Vector2(-10, -10), 3, 1, .1, 0);
        session.finish_terrain();
        Check(terrain.material_mask.Max() > .9f && terrain.edits.SequenceEqual(originalHeights), "Material brush writes a separate mask");
        var mask = terrain.material_mask.ToArray();
        using var mesh = terrain.chunk_mesh(Vector2I.Zero);
        Check(mesh.GetSurfaceCount() == 2 && mesh.GetMeta("environment_material_slots").AsInt32Array().SequenceEqual(new[] { 0, 1 }),
            "Native buckets preserve independent material surfaces");
        session.undo();
        Check(terrain.material_mask.Max() == 0, "Sparse material painting undoes in one transaction");
        session.redo();
        Check(terrain.material_mask.SequenceEqual(mask), "Redo restores the exact paint mask");
        const string path = "user://environment-material.tres";
        const string imagePath = "user://environment-ground.png";
        var runtime = new KiwiEnvironmentRuntime();
        AddChild(runtime);
        try
        {
            runtime.configure(document);
            var chunk = runtime.nodes[id].As<Node3D>().GetNode<MeshInstance3D>("Chunk_0_0");
            var material = chunk.GetSurfaceOverrideMaterial(0) as ShaderMaterial;
            Check(material != null && chunk.Mesh.GetSurfaceCount() == 1 && material.GetShaderParameter("ground_color").AsColor() == Colors.Green &&
                material.GetShaderParameter("paint_color").AsColor() == Colors.SaddleBrown && ground.AlbedoColor == Colors.Green &&
                paint.AlbedoColor == Colors.SaddleBrown, "Terrain blends native materials while preserving authored materials");
            var shape = (ConcavePolygonShape3D)chunk.GetNode<CollisionShape3D>("Collision/Shape").Shape;
            Check(shape.GetFaces().Length == 32 * 32 * 6, "Material painting keeps the full collision geometry");
            var saved = ResourceSaver.Save(document, path);
            using var loaded = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && Terrain(loaded, id).material_mask.SequenceEqual(mask) &&
                loaded.component_settings[id].AsGodotDictionary()["paint_material"].AsGodotObject() is StandardMaterial3D,
                "Paint mask and materials survive save and reopen");
            using var image = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
            image.Fill(Colors.Coral);
            image.SavePng(imagePath);
            var fromImage = KiwiEnvironmentAssets.material(imagePath) as StandardMaterial3D;
            Check(fromImage?.AlbedoTexture != null, "Raw images become usable triplanar ground materials");
            const string code = "shader_type spatial; uniform float gain=0.5; void fragment(){ALBEDO=vec3(gain+sin(TIME)*0.1);}";
            var shader = new ShaderMaterial { Shader = new Shader { Code = code } };
            shader.SetShaderParameter("gain", .3);
            var wrapped = (ShaderMaterial)KiwiEnvironmentAssets.material(shader)!;
            Check(wrapped != shader && wrapped.Shader.Code.Contains("uniform float kiwi_timeline_time", StringComparison.Ordinal) &&
                shader.Shader.Code == code && Mathf.IsEqualApprox(wrapped.GetShaderParameter("gain").AsSingle(), .3f),
                "Terrain shader TIME is deterministic and authored code remains intact");
            Check(KiwiEnvironmentAssets.material(shader) == wrapped, "Unchanged shader content reuses the runtime wrapper");
            shader.SetShaderParameter("gain", .7);
            var refreshed = (ShaderMaterial)KiwiEnvironmentAssets.material(shader)!;
            Check(refreshed != wrapped && Mathf.IsEqualApprox(refreshed.GetShaderParameter("gain").AsSingle(), .7f),
                "A shared parameter invalidates the terrain material cache");
            var noise = new FastNoiseLite();
            var texture = new NoiseTexture2D { Width = 16, Height = 16, Noise = noise };
            var before = KiwiEnvironmentAssets.content_stamp(texture);
            noise.Seed = 123;
            Check(before != KiwiEnvironmentAssets.content_stamp(texture), "Nested noise edits change the material content signature");
        }
        finally
        {
            runtime.QueueFree();
            await Frames(2);
            session._undo.Clear();
            session._redo.Clear();
            DirAccess.RemoveAbsolute(path);
            DirAccess.RemoveAbsolute(imagePath);
        }
    }

    private async Task Climate()
    {
        using var climate = new EnvironmentClimate { time_mode = 1, start_time = 6, day_length_seconds = 120, latitude = 45, date_day = 172 };
        Settings Evaluate(double time) => climate.evaluate(Vector3.Zero, time);
        var dawn = Evaluate(0);
        var sunset = Evaluate(60);
        Check(Mathf.IsEqualApprox(dawn["time_of_day"].AsDouble(), 6) && Mathf.IsEqualApprox(sunset["time_of_day"].AsDouble(), 18) &&
            dawn["sun_direction"].AsVector3() != sunset["sun_direction"].AsVector3(), "Timeline drives the day clock and season-aware sun direction");
        climate.time_mode = 0;
        climate.time_of_day = 12;
        climate.weather = 0;
        climate.weather_intensity = 0;
        climate.regions.Add(new Settings
        {
            ["id"] = "rain-sphere", ["name"] = "Mountain storm", ["enabled"] = true, ["shape"] = "Sphere", ["center"] = Vector3.Zero,
            ["size"] = Vector3.One * 20, ["blend_distance"] = 4.0, ["priority"] = 1,
            ["overrides"] = new Settings { ["weather"] = "Rain", ["weather_intensity"] = .8, ["temperature"] = -2.0, ["humidity"] = .95 }
        });
        var inside = Evaluate(5);
        var outside = climate.evaluate(new Vector3(100, 0, 0), 5);
        var edge = climate.evaluate(new Vector3(9, 0, 0), 5);
        Check(inside["weather"].AsString() == "Rain" && inside["rain"].AsDouble() > .79 &&
            inside["temperature"].AsDouble() < outside["temperature"].AsDouble() && outside["weather"].AsString() == "Clear" &&
            edge["rain"].AsDouble() < inside["rain"].AsDouble(), "Local volumes blend rain and temperature by distance");
        climate.regions.Clear();
        var directed = climate.evaluate(Vector3.Zero, 5, double.NaN, new Settings
        {
            ["climate_time"] = 18.0, ["climate_weather"] = 3, ["climate_intensity"] = .5, ["climate_clouds"] = .2,
            ["climate_temperature_offset"] = 4.0, ["climate_wind_add"] = new Vector3(2, 0, 0), ["climate_season"] = 4
        });
        Check(Mathf.IsEqualApprox(directed["time_of_day"].AsDouble(), 18) && directed["weather"].AsString() == "Rain" &&
            Mathf.IsEqualApprox(directed["rain"].AsDouble(), .5) && Mathf.IsEqualApprox(directed["cloud_coverage"].AsDouble(), .2) &&
            directed["wind_velocity"].AsVector3().X > climate.wind_speed, "Scene overrides direct ambient weather, clouds and shared wind");
        Check(directed["season"].AsString() == "Winter" && Mathf.IsEqualApprox(directed["temperature"].AsDouble(), climate.temperature - 8),
            "A scene's season override affects the shared environment temperature");
        using var calendar = new EnvironmentClimate { seasons_follow_calendar = true, latitude = 40, temperature = 10 };
        using var summer = calendar.evaluate(Vector3.Zero, 0, 0, new Settings { ["climate_date"] = 80 + 365.25 / 4 });
        using var transition = calendar.evaluate(Vector3.Zero, 0, 0, new Settings { ["climate_date"] = 80 + 365.25 * 1.5 / 4 });
        Check(Mathf.IsEqualApprox(transition["season_phase"].AsDouble(), 1.5) &&
            Mathf.IsEqualApprox(transition["temperature"].AsDouble(), 14.5) &&
            summer["sun_direction"].AsVector3() != transition["sun_direction"].AsVector3(),
            "Calendar dates interpolate both the season's temperature and solar position");
        calendar.latitude = -40;
        using var southern = calendar.evaluate(Vector3.Zero, 0, 0, new Settings { ["climate_date"] = 80 + 365.25 / 4 });
        Check(southern["season"].AsString() == "Winter" && Mathf.IsEqualApprox(southern["temperature"].AsDouble(), -2),
            "Southern latitudes use the opposite calendar season");
        climate.gust_strength = .8;
        Check(!Evaluate(1)["wind_velocity"].AsVector3().IsEqualApprox(Evaluate(3)["wind_velocity"].AsVector3()), "Timeline evaluates distinct deterministic gusts");
        climate.procedural_weather = true;
        climate.weather_seed = 8241;
        climate.weather_interval = 100;
        climate.weather_transition = 20;
        climate.storm_probability = .2;
        climate.rain_probability = .3;
        climate.snow_probability = .2;
        Check(Evaluate(57).RecursiveEqual(Evaluate(57)) && Evaluate(23).RecursiveEqual(Evaluate(23)) &&
            Evaluate(99.999)["weather"].AsString() == Evaluate(100)["weather"].AsString(), "Weather schedules are repeatable and continuous at boundaries");
        using var environment = climate.make_environment(20);
        var applied = climate.apply_environment(environment, 20);
        Check(environment.BackgroundMode == Godot.Environment.BGMode.Sky && environment.Sky.SkyMaterial is ProceduralSkyMaterial &&
            applied.ContainsKey("wind_velocity"), "Climate builds a native sky and shared wind conditions");
        await Lightning(climate);
        using var mountain = new EnvironmentClimate
        {
            weather = 2, weather_intensity = .8, temperature = -5,
            season = 1, temperature_precipitation = true, snow_line_temperature = 1, sleet_range = 2
        };
        using var valley = mountain.evaluate(Vector3.Zero, 1);
        using var crest = mountain.evaluate(Vector3.Up * 1400, 1);
        using var slope = mountain.evaluate(Vector3.Zero, 1, 4 / mountain.altitude_temperature_lapse);
        Check(valley["rain"].AsDouble() > .79 && crest["snow"].AsDouble() > .79 &&
            Mathf.IsEqualApprox(slope["rain"].AsDouble(), .4) && Mathf.IsEqualApprox(slope["snow"].AsDouble(), .4) &&
            slope["weather"].AsString() == "Sleet", "Local altitude shifts unchanged precipitation from valley rain through sleet to summit snow");

        var runtime = new KiwiEnvironmentRuntime();
        var camera = new Camera3D();
        AddChild(runtime);
        AddChild(camera);
        try
        {
            climate.procedural_weather = false;
            climate.schedule.Clear();
            climate.weather = 2;
            climate.weather_intensity = .65;
            applied = Evaluate(20);
            runtime.update_weather_particles(applied, camera);
            var rain = runtime.GetNodeOrNull<MultiMeshInstance3D>("Climate Rain");
            await Frames(2);
            runtime.update_weather_particles(applied, camera);
            Check(rain != null && rain.Visible && rain.Multimesh != null &&
                Mathf.IsEqualApprox((float)rain.Multimesh.VisibleInstanceCount / rain.Multimesh.InstanceCount, .65f) &&
                rain.GlobalPosition.IsEqualApprox(camera.GlobalPosition), "Rain adapts emitter intensity and follows the camera");
            climate.weather = 4;
            runtime.update_weather_particles(Evaluate(20), camera);
            var snow = runtime.GetNodeOrNull<MultiMeshInstance3D>("Climate Snow");
            await Frames(2);
            Check(snow != null && snow.Visible && rain?.Visible == false, "Snow and rain use independent emitters");
            runtime.update_weather_particles(new Settings(), null);
            Check(snow != null && !snow.Visible, "Emitters stop when the climate camera disappears");
        }
        finally
        {
            runtime.QueueFree();
            camera.QueueFree();
            await Frames(3);
        }
        using var document = new KiwiEnvironmentDocument { climate = climate.copy_climate() };
        string path = $"user://environment_climate_{ActorData.new_id()}.tres";
        try
        {
            var saved = ResourceSaver.Save(document, path);
            using var reopened = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && reopened != null && reopened.validate().Length == 0 &&
                reopened.climate.signature() == document.climate.signature(), "Climate rules survive save, reopen and validation");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
        using var session = new KiwiEnvironmentSession();
        long signature = session.environment()!.climate.signature();
        session.action("Edit climate", Callable.From(() => session.environment()!.climate.weather = 2));
        session.undo();
        bool undone = session.environment()!.climate.signature() == signature;
        session.redo();
        Check(undone && session.environment()!.climate.weather == 2, "Climate edits are undoable");
    }
    private async Task Lightning(EnvironmentClimate climate)
    {
        climate.procedural_weather = false;
        climate.weather = 0;
        climate.lightning_interval = 2;
        climate.lightning_duration = .4;
        climate.lightning_intensity = 5;
        climate.lightning_color = new Color(.72f, .84f, 1);
        climate.lightning_bolt = true;
        climate.lightning_height = 5;
        climate.lightning_spread = 0;
        climate.regions.Add(new Settings
        {
            ["id"] = "lightning-storm", ["shape"] = "Sphere", ["center"] = Vector3.Zero, ["size"] = Vector3.One * 12,
            ["overrides"] = new Settings { ["weather"] = "Storm", ["weather_intensity"] = .85 }
        });
        double flashTime = -1;
        for (int i = 0; i < 400; i++)
        {
            double time = i / 100.0;
            using var sample = climate.evaluate(Vector3.Zero, time);
            if (!sample.TryGetValue("lightning_energy", out var intensity) || intensity.AsDouble() < 1.4) continue;
            flashTime = time;
            break;
        }
        Check(flashTime > 0, "A storm schedules a short deterministic lightning flash");
        if (flashTime <= 0) return;
        using var flash = climate.evaluate(Vector3.Zero, flashTime);
        using var clear = climate.evaluate(Vector3.Zero, 0);
        using var outside = climate.evaluate(Vector3.Right * 20, flashTime);
        using var rewind = climate.evaluate(Vector3.Zero, flashTime);
        Check(flash.RecursiveEqual(rewind) && !clear.ContainsKey("lightning_energy") && !outside.ContainsKey("lightning_energy"),
            "The same timeline sample reproduces the flash only inside the storm region");
        using var saved = climate.copy_climate();
        Check(saved.signature() == climate.signature() && saved.lightning_duration == .4 &&
            saved.lightning_color.IsEqualApprox(climate.lightning_color), "Storm color and timing participate in the climate resource snapshot");
        climate.regions.Clear();
        if (DisplayServer.GetName() == "headless") return;
        var viewport = new SubViewport { OwnWorld3D = true, Size = new Vector2I(80, 64), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(viewport);
        try
        {
            var camera = new Camera3D { Position = new Vector3(0, 3, 2), Environment = new Godot.Environment
            {
                AmbientLightSource = Godot.Environment.AmbientSource.Disabled
            } };
            viewport.AddChild(camera);
            camera.LookAt(Vector3.Zero);
            camera.MakeCurrent();
            var visible = new MeshInstance3D { Mesh = new PlaneMesh { Size = Vector2.One * 5, Material = new StandardMaterial3D { Roughness = 1 } } };
            viewport.AddChild(visible);
            var runtime = new KiwiEnvironmentRuntime();
            viewport.AddChild(runtime);
            async Task<float> LightAt(Settings state)
            {
                runtime.update_weather_particles(state, camera);
                for (int frame = 0; frame < 5; frame++)
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var image = viewport.GetTexture().GetImage();
                return image.GetPixel(40, 32).Luminance;
            }
            flash["rain"] = 0;
            clear["rain"] = 0;
            using var lightOnly = flash.Duplicate();
            lightOnly.Remove("lightning_bolt_height");
            float dark = await LightAt(clear), bright = await LightAt(lightOnly), returned = await LightAt(clear), repeated = await LightAt(lightOnly);
            Check(bright > dark + .15f && Mathf.Abs(bright - repeated) < .01f && Mathf.Abs(dark - returned) < .01f &&
                runtime.GetNodeOrNull<DirectionalLight3D>("Climate Lightning") is { Visible: true },
                $"The native lightning light illuminates scene geometry and repeats on rewind ({dark:F2}/{bright:F2}/{returned:F2}/{repeated:F2})");
            runtime.update_weather_particles(flash, camera);
            var bolt = runtime.GetNodeOrNull<MultiMeshInstance3D>("Climate Bolt");
            if (bolt?.Multimesh is not { } mesh)
            {
                Check(false, "The storm creates a branching mesh bolt");
                return;
            }
            Vector3 strike = bolt.GlobalPosition;
            var geometry = mesh.Buffer;
            bool hasBranches = bolt.Visible && mesh.InstanceCount > 30;
            runtime.update_weather_particles(clear, camera);
            bool hidden = !bolt.Visible;
            camera.Position += Vector3.Right;
            runtime.update_weather_particles(flash, camera);
            Check(hasBranches && hidden && bolt.Visible && bolt.GlobalPosition.IsEqualApprox(strike) && mesh.Buffer.SequenceEqual(geometry),
                "The branching storm bolt stays anchored in the scene and reproduces its geometry when rewound");
        }
        finally { viewport.QueueFree(); }
    }
}
