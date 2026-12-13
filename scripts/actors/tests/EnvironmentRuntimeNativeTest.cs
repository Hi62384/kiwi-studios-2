using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class EnvironmentRuntimeNativeTest : Node
{
    private int _checks;
    private int _failures;
    private readonly List<World3D> _worlds = new();

    private SubViewport CreateViewport(Vector2I size, SubViewport.UpdateMode update = SubViewport.UpdateMode.WhenVisible)
    {
        var world = new World3D();
        _worlds.Add(world);
        var viewport = new SubViewport { Size = size, RenderTargetUpdateMode = update, World3D = world };
        AddChild(viewport);
        return viewport;
    }

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string description)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", description);
    }

    private async void Run()
    {
        string path = $"user://environment-scatter-{Guid.NewGuid():N}.tres";
        SubViewport? viewport = null;
        try
        {
            using var source = new KiwiModelSession();
            source.add("Box", new Settings { ["size"] = Vector3.One });
            if (ResourceSaver.Save(source.document, path) != Error.Ok)
                throw new InvalidOperationException("Could not save the scatter fixture.");

            var environment = new KiwiEnvironmentDocument();
            var terrainItem = environment.add_terrain();
            var terrain = environment.terrain(terrainItem.id)
                ?? throw new InvalidOperationException("Missing terrain resource.");
            var layer = environment.add_group("Trees");
            layer.parent_id = terrainItem.id;
            var scatter = new KiwiEnvironmentScatter
            {
                terrain_id = terrainItem.id,
                palette = new GArray { new Settings { ["source"] = path, ["weight"] = 1.0 } },
                region = new Rect2(-15, -15, 30, 30),
                density = 2,
                minimum_distance = .4,
                budget = 1000
            };
            environment.component_settings[layer.id] = new Settings { ["kind"] = "scatter", ["scatter"] = scatter };

            viewport = CreateViewport(new Vector2I(400, 300));
            var runtime = new KiwiEnvironmentRuntime();
            viewport.AddChild(runtime);
            ulong started = Time.GetTicksUsec();
            runtime.configure(environment);
            double milliseconds = (Time.GetTicksUsec() - started) / 1000.0;
            var ground = runtime.nodes[terrainItem.id].As<Node3D>();
            Check(runtime.chunks_rebuilt == 4 && ground.GetChildCount() == 4,
                "Environment runtime builds bounded native terrain chunks");
            Check(runtime.instances == 1000 && runtime.FindChildren("*", "MultiMeshInstance3D", owned: false).Count == 1,
                "A thousand repeated models render through one native MultiMesh");
            Check(environment.components.Count == 2 && runtime.GetChildCount() == 2,
                "Generated objects do not become independent authored components or actors");

            var first = ground.GetNode<MeshInstance3D>("Chunk_0_0");
            var original = first.Mesh;
            terrain.Call("sculpt", new Vector2(-10, -10), 1.0, 1.0, 1.0, 0);
            runtime.sync();
            Check(runtime.chunks_rebuilt == 1 && first.Mesh != original,
                "A small sculpt rebuilds only its intersecting chunk and collision shape");
            var collider = first.GetNode<CollisionShape3D>("Collision/Shape");
            using var shape = collider.Shape as ConcavePolygonShape3D;
            Check(shape != null && shape.GetFaces().SequenceEqual(first.Mesh.GetFaces()),
                "Chunk collision uses the actual updated terrain triangles");

            var second = new KiwiEnvironmentRuntime();
            viewport.AddChild(second);
            second.configure(environment);
            var secondGround = second.nodes[terrainItem.id].As<Node3D>();
            Check(secondGround.GetNode<MeshInstance3D>("Chunk_0_0").Mesh == first.Mesh,
                "Environment instances share unchanged terrain mesh resources");

            scatter.collisions = true;
            scatter.budget = 10;
            runtime.sync();
            var scatterNode = runtime.nodes[layer.id].As<Node3D>();
            var proxy = scatterNode.GetNodeOrNull<MeshInstance3D>("ScatterCollision");
            using var proxyShape = proxy?.GetNode("Collision").GetChild<CollisionShape3D>(0).Shape as ConcavePolygonShape3D;
            Check(proxy != null && !proxy.Visible && proxyShape?.GetFaces().Length == 10 * 36,
                "Collision-enabled scatter builds a native aggregate from repeated cube triangles");
            Check(proxy != null && KiwiPhysicsGeometry.meshes(runtime, new Settings()).Contains(proxy),
                "Offline physics discovers the aggregate scatter collider");

            scatter.collisions = false;
            runtime.sync();
            Check(!scatterNode.HasNode("ScatterCollision") && KiwiPhysicsGeometry.meshes(runtime, new Settings()).Count == 4,
                "Decorative scatter removes its collider and stays excluded from offline collision capture");

            var camera = new Camera3D { Position = new Vector3(2, 3, 5) };
            viewport.AddChild(camera);
            using var climate = new EnvironmentClimate { weather = 2, weather_intensity = .5, wind_speed = 8 };
            void Sample(double time)
            {
                using var weather = climate.evaluate(camera.Position, time);
                runtime.update_weather_particles(weather, camera);
            }
            Sample(.25);
            var rain = runtime.GetNode<MultiMeshInstance3D>("Climate Rain");
            var firstRain = rain.Multimesh!.Buffer;
            Check(rain.Visible && rain.Multimesh.VisibleInstanceCount == 900, "Rain covers the camera through one bounded native batch");
            Sample(1.25);
            Check(!firstRain.SequenceEqual(rain.Multimesh.Buffer), "Authored weather time moves the rain");
            Sample(.25);
            Check(firstRain.SequenceEqual(rain.Multimesh.Buffer), "Seeking backward restores the exact rain field");

            var shelter = new Settings
            {
                ["id"] = "test-shelter", ["shape"] = "Box", ["center"] = camera.Position + Vector3.Left * 12,
                ["size"] = new Vector3(24, 56, 48), ["precipitation_shelter"] = 1.0
            };
            climate.regions.Add(shelter);
            Sample(.25);
            int exposed = rain.Multimesh.VisibleInstanceCount;
            var exposedRain = rain.Multimesh.Buffer;
            Check(exposed is > 350 and < 550 && Enumerable.Range(0, exposed).All(i => exposedRain[i * 12 + 3] >= 0),
                "A roof shelter blocks rain in its volume while nearby exposed regions stay wet");
            Sample(1.25);
            Sample(.25);
            Check(exposed == rain.Multimesh.VisibleInstanceCount && exposedRain.SequenceEqual(rain.Multimesh.Buffer),
                "Sheltered rain reproduces the same visible drops when rewinding");
            shelter["precipitation_shelter"] = .4;
            Sample(.25);
            Check(rain.Multimesh.VisibleInstanceCount > exposed && rain.Multimesh.VisibleInstanceCount < 900,
                "Weaker shelter leaves some drops underneath at the same timeline time");
            shelter["enabled"] = false;
            Sample(.25);
            Check(rain.Multimesh.VisibleInstanceCount == 900, "Disabling the shelter restores rain immediately");
            climate.weather = 4;
            Sample(.25);
            var snow = runtime.GetNode<MultiMeshInstance3D>("Climate Snow");
            Check(!rain.Visible && snow.Visible && snow.Multimesh!.VisibleInstanceCount == 450,
                "Weather changes hide old precipitation and apply the new density");
            shelter["precipitation_shelter"] = 1.0;
            shelter["enabled"] = true;
            Sample(.25);
            Check(snow.Multimesh!.VisibleInstanceCount is > 150 and < 300, "The same shelter blocks snow");
            shelter["enabled"] = false;

            var priorClimate = environment.climate;
            environment.climate = climate;
            climate.weather = 7;
            climate.temperature_precipitation = true;
            Sample(.25);
            var hail = runtime.GetNode<MultiMeshInstance3D>("Climate Hail");
            var hailMesh = hail.Multimesh!;
            var firstIce = hailMesh.Buffer;
            Check(hail.Visible && !rain.Visible && !snow.Visible && hailMesh.VisibleInstanceCount == 375 &&
                hailMesh.Mesh is SphereMesh pellets && pellets.Radius > .04f,
                "Hail uses its own native ice pellets without being converted to rain by the snow-line setting");
            Sample(1.25);
            bool movedIce = !firstIce.SequenceEqual(hailMesh.Buffer);
            Sample(.25);
            Check(movedIce && firstIce.SequenceEqual(hailMesh.Buffer), "Hail follows timeline time and rewinds deterministically");
            shelter["enabled"] = true;
            Sample(.25);
            var shelteredIce = hailMesh.Buffer;
            Check(hailMesh.VisibleInstanceCount is > 140 and < 230 && Enumerable.Range(0, hailMesh.VisibleInstanceCount)
                .All(i => shelteredIce[i * 12 + 3] >= 0), "Existing shelters block the hail batch");
            shelter["precipitation_shelter"] = 0.0;
            shelter["overrides"] = new Settings { ["weather"] = "Hail", ["weather_intensity"] = 1.0 };
            climate.weather = 0;
            Sample(.25);
            var localIce = hailMesh.Buffer;
            Check(hail.Visible && hailMesh.VisibleInstanceCount is > 325 and < 425 &&
                Enumerable.Range(0, hailMesh.VisibleInstanceCount).All(i => localIce[i * 12 + 3] <= 0),
                "A local Hail region produces ice in its own volume while the global weather remains clear");
            shelter.Remove("overrides");
            shelter["enabled"] = false;
            shelter["precipitation_shelter"] = 1.0;
            using var schedule = new Settings { ["time"] = 1.0, ["duration"] = 2.0, ["weather"] = "Hail", ["intensity"] = .8 };
            climate.schedule.Add(schedule);
            using var transition = climate.evaluate(camera.Position, 2.0);
            Check(climate.validate().Length == 0 && Math.Abs(transition["hail"].AsDouble() - .4) < 1e-6,
                "A scheduled hail transition blends intensity across timeline time");
            climate.schedule.Clear();
            using var procedural = climate.copy_climate();
            procedural.procedural_weather = true;
            procedural.storm_probability = procedural.rain_probability = procedural.snow_probability = 0;
            procedural.hail_probability = 1;
            using var sampledHail = procedural.evaluate(camera.Position, 1.5);
            Check(procedural.validate().Length == 0 && sampledHail["hail"].AsDouble() >= .6 &&
                sampledHail["rain"].AsDouble() == 0, "Procedural weather can choose Hail with its authored probability");
            climate.temperature_precipitation = false;
            environment.climate = priorClimate;

            using var roofShape = new BoxShape3D { Size = new Vector3(24, .4f, 48) };
            var roof = new StaticBody3D { Position = camera.Position + new Vector3(-12, 5, 0) };
            viewport.AddChild(roof);
            roof.AddChild(new CollisionShape3D { Shape = roofShape });
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            climate.weather = 2;
            climate.precipitation_geometry_occlusion = true;
            Sample(.25);
            int outsideRoof = rain.Multimesh.VisibleInstanceCount;
            var rainWithRoof = rain.Multimesh.Buffer;
            Check(outsideRoof is > 200 and < 750 && Enumerable.Range(0, outsideRoof).All(i =>
                rainWithRoof[i * 12 + 3] >= 0 || rainWithRoof[i * 12 + 7] >= 5),
                "A real roof collider leaves rain above and beside it while blocking the covered space");
            Sample(1.25);
            Sample(.25);
            Check(rainWithRoof.SequenceEqual(rain.Multimesh.Buffer), "Roof occlusion is repeatable when rewinding");
            climate.rain_splash_strength = 1;
            Sample(.25);
            var splashes = runtime.GetNode<MultiMeshInstance3D>("Climate Rain Splashes");
            var splashMesh = splashes.Multimesh!;
            int splashCount = splashMesh.VisibleInstanceCount;
            var splashTransforms = splashMesh.Buffer.Take(splashCount * 16).ToArray();
            Check(splashes.Visible && splashCount > 0 && Enumerable.Range(0, splashCount).Any(i =>
                splashTransforms[i * 16 + 3] < 0 && Math.Abs(splashTransforms[i * 16 + 7] - 5.225f) < .05f),
                "Rain splashes visibly land on the real roof surface");
            Sample(1.25);
            Sample(.25);
            Check(splashMesh.VisibleInstanceCount == splashCount && splashTransforms.SequenceEqual(splashMesh.Buffer.Take(splashCount * 16)),
                "Impact ripple positions and fade reproduce on rewind");
            var roofPosition = roof.Position;
            roof.Position += Vector3.Right * 24;
            roof.ForceUpdateTransform();
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            Sample(.25);
            var movedRoofRain = rain.Multimesh.Buffer;
            Check(!movedRoofRain.SequenceEqual(rainWithRoof) &&
                Enumerable.Range(0, rain.Multimesh.VisibleInstanceCount).All(i =>
                    movedRoofRain[i * 12 + 3] <= 0 || movedRoofRain[i * 12 + 7] >= 5),
                "Moving an external roof refreshes rain and collision sampling at the same timeline time");
            roof.Position = roofPosition;
            roof.ForceUpdateTransform();
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            Sample(.25);
            Check(rainWithRoof.SequenceEqual(rain.Multimesh.Buffer) && splashMesh.VisibleInstanceCount == splashCount &&
                splashTransforms.SequenceEqual(splashMesh.Buffer.Take(splashCount * 16)),
                "Restoring the roof pose restores the same drops and impacts");
            roof.CollisionLayer = 0;
            Sample(.25);
            var withoutRoof = splashMesh.Buffer;
            Check(rain.Multimesh.VisibleInstanceCount > outsideRoof &&
                Enumerable.Range(0, splashMesh.VisibleInstanceCount).All(i =>
                    Math.Abs(withoutRoof[i * 16 + 7] - 5.225f) >= .05f),
                "Disabling the roof collision layer clears its cached coverage");
            climate.rain_splash_strength = 0;
            climate.precipitation_geometry_occlusion = false;
            Sample(.25);
            Check(rain.Multimesh.VisibleInstanceCount == 900 && !splashes.Visible, "Disabling geometry and splashes restores the rain field");
            climate.weather = 4;
            Sample(.25);
            runtime.update_weather_particles(new Settings(), null);
            Check(!snow.Visible, "Leaving the weather camera hides its precipitation");

            environment.climate = climate;
            climate.weather = 2;
            climate.weather_intensity = 1;
            climate.ground_wetness_enabled = true;
            climate.ground_wetting_rate = 3;
            climate.ground_drying_rate = 1.5;
            climate.schedule.Add(new Settings { ["time"] = .75, ["weather"] = "Clear", ["duration"] = .1 });
            using var road = (KiwiModelComponent)source.document.components[0].Duplicate(true);
            road.title = "Road surface";
            road.parameters["world_road"] = "fixture-road";
            using var asphalt = new StandardMaterial3D { AlbedoColor = new Color(.22f, .24f, .28f), Roughness = .8f };
            road.surface_materials.Clear();
            road.surface_materials.Add(asphalt);
            environment.components.Add(road);
            runtime.sync();
            var roadMesh = runtime.nodes[road.id].As<Node3D>().GetChild<MeshInstance3D>(0);
            Sample(0);
            var originalGround = (BaseMaterial3D)first.GetActiveMaterial(0)!;
            var originalRoad = (BaseMaterial3D)roadMesh.GetActiveMaterial(0)!;
            float dryRoughness = originalGround.Roughness;
            Color dryColor = originalGround.AlbedoColor;
            Sample(.5);
            var wetGround = (BaseMaterial3D)first.GetActiveMaterial(0)!;
            float wetRoughness = wetGround.Roughness;
            Check(wetGround != originalGround && wetRoughness < dryRoughness - .3f && wetGround.AlbedoColor.R < dryColor.R &&
                originalGround.Roughness == dryRoughness && originalGround.AlbedoColor == dryColor,
                "Rain darkens and polishes native terrain without mutating its authored material");
            var wetRoad = (BaseMaterial3D)roadMesh.GetActiveMaterial(0)!;
            Check(wetRoad.Roughness < originalRoad.Roughness && wetRoad.AlbedoColor.R < originalRoad.AlbedoColor.R,
                "The same wetness response works on road surfaces");
            Sample(2);
            Check(((BaseMaterial3D)first.GetActiveMaterial(0)!).Roughness > wetRoughness + .25f,
                "Terrain dries after the scheduled rain stops");
            Sample(.5);
            Check(Mathf.IsEqualApprox(((BaseMaterial3D)first.GetActiveMaterial(0)!).Roughness, wetRoughness),
                "Seeking back recreates the same terrain wetness");
            climate.ground_wetness_enabled = false;
            Sample(.5);
            Check(first.GetActiveMaterial(0) == originalGround && roadMesh.GetActiveMaterial(0) == originalRoad,
                "Turning wet ground off restores the exact authored materials");
            climate.ground_wetness_enabled = true;
            climate.weather = 0;
            climate.schedule.Clear();
            var rainCenter = (first.GlobalTransform * first.GetAabb().GetCenter()).Snapped(Vector3.One * 8);
            climate.regions.Add(new Settings
            {
                ["id"] = "local-ground-rain", ["shape"] = "Sphere", ["center"] = rainCenter, ["size"] = Vector3.One * 14,
                ["overrides"] = new Settings { ["weather"] = "Rain", ["weather_intensity"] = 1.0 }
            });
            camera.Position = rainCenter + Vector3.Up * 2;
            Sample(.5);
            float localWetness = ((BaseMaterial3D)first.GetActiveMaterial(0)!).Roughness;
            camera.Position += Vector3.Right * 80;
            Sample(.5);
            Check(localWetness < dryRoughness - .3f && Mathf.IsEqualApprox(((BaseMaterial3D)first.GetActiveMaterial(0)!).Roughness, localWetness),
                "A rain region wets the ground in its location independently of the camera");
            climate.ground_wetness_enabled = false;
            Sample(.5);

            climate.regions.Clear();
            camera.Position = new Vector3(0, 10, 0);
            climate.regions.Add(new Settings
            {
                ["id"] = "rain-to-the-left", ["shape"] = "Box", ["center"] = camera.Position + Vector3.Left * 12.5f,
                ["size"] = new Vector3(23, 30, 48),
                ["overrides"] = new Settings { ["weather"] = "Rain", ["weather_intensity"] = 1.0 }
            });
            climate.regions.Add(new Settings
            {
                ["id"] = "snow-to-the-right", ["shape"] = "Box", ["center"] = camera.Position + Vector3.Right * 12.5f,
                ["size"] = new Vector3(23, 30, 48),
                ["overrides"] = new Settings { ["weather"] = "Snow", ["weather_intensity"] = 1.0 }
            });
            Sample(.5);
            var localRain = rain.Multimesh.Buffer;
            var localSnow = snow.Multimesh!.Buffer;
            Check(rain.Visible && snow.Visible && rain.Multimesh.VisibleInstanceCount > 600 && snow.Multimesh.VisibleInstanceCount > 300 &&
                Enumerable.Range(0, rain.Multimesh.VisibleInstanceCount).All(i => localRain[i * 12 + 3] <= -1) &&
                Enumerable.Range(0, snow.Multimesh.VisibleInstanceCount).All(i => localSnow[i * 12 + 3] >= 1),
                "Two local weather regions render rain and snow together while the camera remains in clear air");
            Sample(1.25);
            Sample(.5);
            Check(localRain.SequenceEqual(rain.Multimesh.Buffer) && localSnow.SequenceEqual(snow.Multimesh.Buffer),
                "Both local weather regions reproduce the same field on a backward seek");
            climate.regions.Clear();
            climate.weather = 2;
            climate.season = 0;
            climate.temperature = 1;
            climate.altitude_temperature_lapse = .5;
            climate.temperature_precipitation = true;
            climate.snow_line_temperature = 0;
            climate.sleet_range = .2;
            Sample(.5);
            var valleyRain = rain.Multimesh.Buffer;
            var summitSnow = snow.Multimesh.Buffer;
            Check(rain.Visible && snow.Visible && rain.Multimesh.VisibleInstanceCount > 650 && snow.Multimesh.VisibleInstanceCount > 325 &&
                Enumerable.Range(0, rain.Multimesh.VisibleInstanceCount).All(i => valleyRain[i * 12 + 7] < .25f) &&
                Enumerable.Range(0, snow.Multimesh.VisibleInstanceCount).All(i => summitSnow[i * 12 + 7] > -.25f),
                "The same camera sees valley rain and summit snow split by the local snow line");

            climate.temperature_precipitation = false;
            climate.altitude_temperature_lapse = 0;
            climate.weather = 4;
            climate.temperature = -10;
            climate.ground_snow_enabled = true;
            climate.ground_snowfall_rate = 4;
            climate.ground_snow_roughness = .94;
            Sample(.75);
            var snowed = (BaseMaterial3D)roadMesh.GetActiveMaterial(0)!;
            Color coldRoad = snowed.AlbedoColor;
            Check(snowed != originalRoad && coldRoad.R > .85f && snowed.Roughness > originalRoad.Roughness + .1f,
                "Snow accumulates on the actual road surface and preserves its authored material");
            climate.temperature = 5;
            climate.ground_melt_rate = 2;
            climate.schedule.Add(new Settings { ["time"] = 1.0, ["weather"] = "Clear", ["duration"] = .1 });
            Sample(2);
            Check(roadMesh.GetActiveMaterial(0) == originalRoad, "Warm conditions melt the snow after the snowfall clears");
            Sample(.75);
            Check(((BaseMaterial3D)roadMesh.GetActiveMaterial(0)!).AlbedoColor.R > originalRoad.AlbedoColor.R + .08f,
                "Rewinding restores snow that was present before the melt");
            climate.ground_snow_enabled = false;
            Sample(.75);
            Check(roadMesh.GetActiveMaterial(0) == originalRoad, "Disabling snow restores the original road material");
            climate.temperature = -10;
            climate.ground_snow_enabled = true;
            climate.weather = 0;
            climate.schedule.Clear();
            climate.schedule.Add(new Settings { ["time"] = .25, ["weather"] = "Snow", ["duration"] = .04 });
            climate.schedule.Add(new Settings { ["time"] = .35, ["weather"] = "Clear", ["duration"] = .04 });
            Sample(3600);
            Check(((BaseMaterial3D)roadMesh.GetActiveMaterial(0)!).AlbedoColor.R > originalRoad.AlbedoColor.R + .15f,
                "A brief cold snowfall survives a long timeline seek");
            await VerifyCelestialSky(runtime, camera);
            VerifyThunder(runtime);
            await VerifyFoliage();
            VerifyRainPuddles();
            await VerifyRoofSnow();
            await VerifyWeatherBudget(runtime,camera);
            GD.Print("ENVIRONMENT RUNTIME first_1000_instances_ms=", milliseconds,
                " node_count=", runtime.FindChildren("*", "Node", owned: false).Count);
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            foreach (var node in FindChildren("*", "CollisionShape3D", true, false))
                ((CollisionShape3D)node).Shape = null;
            viewport?.QueueFree();
            // Physics-server commands from shape removal can be deferred until
            // the next physics tick, particularly with Jolt and several worlds.
            for (int frame = 0; frame < 3; frame++)
                await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            // Release the fixture's worlds on the main thread after their viewports retire.
            foreach (var world in _worlds) world.Dispose();
            _worlds.Clear();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            DirAccess.RemoveAbsolute(path);
            GD.Print($"ENVIRONMENT RUNTIME: {_checks} checks, {_failures} failures");
            GetTree().Quit(_failures);
        }
    }

    private async Task VerifyRoofSnow()
    {
        if (DisplayServer.GetName() == "headless") return;
        var viewport = CreateViewport(new Vector2I(100, 100), SubViewport.UpdateMode.Always);
        try
        {
            using var light = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Black,
                AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White,
                AmbientLightEnergy = 1
            };
            var camera = new Camera3D { Current = true, Projection = Camera3D.ProjectionType.Orthogonal, Size = 5, Environment = light };
            viewport.AddChild(camera);
            camera.LookAtFromPosition(Vector3.Up * 5, Vector3.Zero, Vector3.Forward);
            using var document = new KiwiEnvironmentDocument();
            using var climate = new EnvironmentClimate
            {
                weather = 4, weather_intensity = 1, temperature = -20, ground_snow_enabled = true,
                roof_snow_enabled = true, ground_snowfall_rate = 5, season = 3
            };
            document.climate = climate;
            using var model = new KiwiModelSession();
            model.add("Box", new Settings { ["size"] = new Vector3(3, .4f, 3) });
            var roof = model.document.components[0];
            roof.parameters["architecture_type"] = "roof";
            using var finish = new StandardMaterial3D { AlbedoColor = new Color(.13f, .06f, .04f) };
            roof.surface_materials.Clear();
            roof.surface_materials.Add(finish);
            document.components.Add(roof);
            var runtime = new KiwiEnvironmentRuntime();
            viewport.AddChild(runtime);
            runtime.configure(document);
            var visual = runtime.nodes[roof.id].As<Node3D>().GetChild<MeshInstance3D>(0);

            async Task<Color> Sample(double time)
            {
                using var weather = climate.evaluate(camera.Position, time);
                runtime.update_weather_particles(weather, camera);
                runtime.GetNodeOrNull<MultiMeshInstance3D>("Climate Snow")?.Hide();
                runtime.GetNodeOrNull<MultiMeshInstance3D>("Climate Rain")?.Hide();
                for (int frame = 0; frame < 3; frame++)
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var pixels = viewport.GetTexture().GetImage();
                return pixels.GetPixel(50, 50);
            }

            var bare = await Sample(0);
            var covered = await Sample(1);
            var overlay = visual.GetChildren().OfType<MeshInstance3D>().SingleOrDefault();
            Check(covered.R > bare.R + .25f && covered.B > bare.B + .25f &&
                overlay != null && overlay.Mesh == visual.Mesh && overlay.GetMeta("kiwi_physics_excluded", false).AsBool() &&
                visual.GetActiveMaterial(0) == finish, $"Snow visibly collects atop a generated roof without modifying the authored material or colliders ({bare} to {covered})");
            camera.LookAtFromPosition(Vector3.Back * 5, Vector3.Zero, Vector3.Up);
            var wall = await Sample(1);
            var bareWall = await Sample(0);
            Check(wall.IsEqualApprox(bareWall), "Snow leaves vertical roof trim uncovered");
            camera.LookAtFromPosition(Vector3.Up * 5, Vector3.Zero, Vector3.Forward);
            var rewound = await Sample(1);
            climate.roof_snow_enabled = false;
            Check(rewound.IsEqualApprox(covered) && (await Sample(1)).IsEqualApprox(bare) &&
                !visual.GetChildren().OfType<MeshInstance3D>().Any(), "Roof accumulation replays and disabling it removes the overlay");
            using var slate = NaturalMaterialEngine.create_spatial_material(NaturalMaterialEngine.defaults("stone/slate"));
            visual.SetSurfaceOverrideMaterial(0, slate);
            // Two roofs with the same source and weather must share a single
            // variant, without mutating the authored slate or its shader.
            var peer = new MeshInstance3D { Mesh = visual.Mesh, Position = Vector3.Right * 8 };
            peer.SetSurfaceOverrideMaterial(0, slate);
            visual.GetParent().AddChild(peer);
            climate.weather = 2;
            climate.roof_wetness_enabled = true;
            climate.ground_wetness_enabled = true;
            climate.ground_wetting_rate = 5;
            climate.ground_wet_darkening = .8;
            var dry = await Sample(0);
            // Exercise the real implicit-default case: enumerating a Godot
            // ShaderMaterial's properties during Duplicate() changes an unset
            // parameter into an explicit cached default on the source.
            slate.SetShaderParameter("kiwi_wet_surface",default(Variant));
            using var authoredWetness = slate.GetShaderParameter("kiwi_wet_surface");
            using var authoredRoughness = slate.GetShaderParameter("roughness");
            var wet = await Sample(1);
            var wetSlate = visual.GetActiveMaterial(0) as ShaderMaterial;
            using var unchangedWetness = slate.GetShaderParameter("kiwi_wet_surface");
            using var wetResponse = wetSlate != null ? wetSlate.GetShaderParameter("kiwi_wet_surface") : default(Variant);
            Check(wet.R < dry.R * .7f && wet.G < dry.G * .7f,
                $"Rain visibly darkens the procedural slate ({dry} to {wet})");
            Check(wetSlate != null && wetSlate != slate && wetSlate.Shader == slate.Shader,
                "Wet slate uses a separate material sharing the exact authored shader");
            Check(wetSlate != null && peer.GetActiveMaterial(0) == wetSlate,
                "Equal weather and source share a single wet material across two roofs");
            Check(authoredWetness.VariantType == Variant.Type.Nil && unchangedWetness.VariantType == Variant.Type.Nil,
                $"Wet variant creation leaves the original unset uniform untouched ({authoredWetness.VariantType} to {unchangedWetness.VariantType})");
            Check(wetResponse.VariantType == Variant.Type.Vector3 && wetResponse.AsVector3().X > .9f &&
                Mathf.IsEqualApprox(wetResponse.AsVector3().Y,.8f) &&
                Mathf.IsEqualApprox(wetResponse.AsVector3().Z,(float)climate.ground_wet_roughness),
                $"Wet variant retains the calculated response ({wetResponse})");

            // Live parameter edits propagate without overwriting the weather
            // uniform or changing the cache identity of an equally wet roof.
            var explicitSourceResponse = new Vector3(0,.31f,.61f);
            slate.SetShaderParameter("kiwi_wet_surface",explicitSourceResponse);
            slate.SetShaderParameter("roughness",.62f);
            await Sample(1);
            using var editedSource = slate.GetShaderParameter("kiwi_wet_surface");
            using var editedVariant = wetSlate != null ? wetSlate.GetShaderParameter("kiwi_wet_surface") : default(Variant);
            Check(wetSlate != null && visual.GetActiveMaterial(0) == wetSlate && peer.GetActiveMaterial(0) == wetSlate &&
                Mathf.IsEqualApprox(wetSlate.GetShaderParameter("roughness").AsSingle(),.62f) &&
                editedSource.VariantType == Variant.Type.Vector3 && editedSource.AsVector3().IsEqualApprox(explicitSourceResponse) &&
                editedVariant.VariantType == Variant.Type.Vector3 && wetResponse.VariantType == Variant.Type.Vector3 &&
                editedVariant.AsVector3().IsEqualApprox(wetResponse.AsVector3()),
                "Shared wet material follows authored roughness edits without mutating the explicit source response");
            slate.SetShaderParameter("roughness",authoredRoughness);
            slate.SetShaderParameter("kiwi_wet_surface",default(Variant));
            climate.roof_wetness_enabled = false;
            Check((await Sample(1)).IsEqualApprox(dry) && visual.GetActiveMaterial(0) == slate &&
                peer.GetActiveMaterial(0) == slate, "Disabling rain on generated roofs restores the exact slate preview and authored materials");
        }
        finally { viewport.QueueFree(); }
    }

    private async Task VerifyFoliage()
    {
        if (DisplayServer.GetName() == "headless") return;
        var view = CreateViewport(new Vector2I(128, 96), SubViewport.UpdateMode.Always);
        using var background = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(.02f, .035f, .09f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 1
        };
        var camera = new Camera3D
        {
            Current = true, Position = Vector3.Back * 30, Environment = background,
            Projection = Camera3D.ProjectionType.Orthogonal, Size = 44
        };
        view.AddChild(camera);
        using var climate = new EnvironmentClimate
        {
            foliage_follows_seasons = true, foliage_follows_wind = true, wind_speed = 12, wind_direction = Vector3.Left,
            foliage_wind_strength = 4, gust_strength = 0, season = 1
        };
        climate.regions.Add(new Settings
        {
            ["id"] = "local-foliage-wind", ["shape"] = "Sphere", ["center"] = Vector3.Left * 12, ["size"] = Vector3.One * 10,
            ["overrides"] = new Settings { ["wind_velocity"] = Vector3.Right * 12 }
        });
        using var document = new KiwiEnvironmentDocument { climate = climate };
        var owner = new KiwiEnvironmentRuntime { document = document };
        view.AddChild(owner);
        using var quad = new QuadMesh { Size = new Vector2(12, 14) };
        var oak = new MeshInstance3D { Position = Vector3.Left * 12, Mesh = quad, MaterialOverride = KiwiNaturalGenerator.materials("Tree / Oak")[1] };
        var pine = new MeshInstance3D { Position = Vector3.Right * 12, Mesh = quad, MaterialOverride = KiwiNaturalGenerator.materials("Tree / Pine")[1] };
        owner.AddChild(oak);
        owner.AddChild(pine);
        using var overrides = new Settings();
        async Task<Image> Sample(double time)
        {
            using var state = climate.evaluate(Vector3.Zero, time, double.NaN, overrides);
            owner.update_weather_particles(state, camera);
            for (int frame = 0; frame < 4; frame++) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            return view.GetTexture().GetImage();
        }
        try
        {
            using var summer = await Sample(.2);
            var local = oak.GetInstanceShaderParameter("climate_wind").AsVector4();
            var global = pine.GetInstanceShaderParameter("climate_wind").AsVector4();
            Check(local.X > .99f && global.X < -.99f && local.Z > .8f && global.Z > .8f,
                "Foliage samples local and global wind at its own position");
            using var later = await Sample(.9);
            using var rewind = await Sample(.2);
            Check(!summer.GetData().SequenceEqual(later.GetData()) && summer.GetData().SequenceEqual(rewind.GetData()),
                "Foliage wind affects native vertex pixels and rewinds exactly");
            Color green = summer.GetPixel(38, 48);
            overrides["climate_season"] = 3;
            using var autumn = await Sample(.2);
            Color amber = autumn.GetPixel(38, 48);
            Check(green.G > green.R + .07f && amber.R > amber.G + .1f, $"Autumn changes the rendered tree foliage ({green}/{amber})");
            climate.seasons_follow_calendar = true;
            overrides["climate_season"] = 0;
            overrides["climate_date"] = 80 + 365.25 * 1.5 / 4;
            using var transition = await Sample(.2);
            var betweenSeasons = transition.GetPixel(38, 48);
            Check(betweenSeasons.R > green.R + .07f && betweenSeasons.R < amber.R - .07f,
                $"The calendar blends foliage color between summer and autumn ({betweenSeasons})");
            overrides["climate_season"] = 4;
            using var winter = await Sample(.2);
            Check(winter.GetPixel(38, 48).IsEqualApprox(winter.GetPixel(64, 48)) &&
                winter.GetPixel(90, 48).G > winter.GetPixel(64, 48).G + .12f,
                "Winter removes deciduous foliage while evergreens remain visible");
            climate.foliage_follows_seasons = false;
            climate.foliage_follows_wind = false;
            using var restored = await Sample(.2);
            Check(oak.GetInstanceShaderParameter("climate_wind").AsVector4() == Vector4.Zero &&
                restored.GetPixel(38, 48).G > restored.GetPixel(64, 48).G + .12f,
                "Disabling climate control restores the authored foliage and wind");

            oak.Hide();pine.Hide();climate.foliage_follows_wind=true;climate.foliage_follows_seasons=true;
            climate.seasons_follow_calendar=false;overrides.Clear();
            using var sourceQuad=new QuadMesh {Size=new Vector2(12,14),Material=KiwiNaturalGenerator.materials("Tree / Oak")[1]};
            var scatterMesh=owner._scatter_mesh(sourceQuad,false);
            MultiMeshInstance3D Batch(Vector3 position)
            {
                var multi=new MultiMesh {TransformFormat=MultiMesh.TransformFormatEnum.Transform3D,UseCustomData=true,Mesh=scatterMesh,InstanceCount=1};
                multi.SetInstanceTransform(0,Transform3D.Identity);multi.SetInstanceCustomData(0,new Color(0,0,0,0));
                var batch=new MultiMeshInstance3D {Position=position,Multimesh=multi};owner.AddChild(batch);return batch;
            }
            var west=Batch(Vector3.Left*12);var east=Batch(Vector3.Right*12);
            owner.Foliage.Invalidate();
            using var scatterSummer=await Sample(.2);
            var westData=west.Multimesh.GetInstanceCustomData(0);var eastData=east.Multimesh.GetInstanceCustomData(0);
            Check(scatterMesh.GetMeta(ScatterFoliageClimate.CustomTag,false).AsBool()&&westData.R>0.8f&&eastData.R<-.8f&&westData.A>0,
                "Scatter climate uses custom data with the same local wind and seasonal response as native foliage");
            using var scatterLater=await Sample(.9);
            var laterData=west.Multimesh.GetInstanceCustomData(0);
            using var scatterRewind=await Sample(.2);
            Check(Math.Abs(laterData.B-westData.B)>.1f&&west.Multimesh.GetInstanceCustomData(0).IsEqualApprox(westData),
                "Scatter climate custom data rewinds deterministically");
            climate.foliage_follows_wind=false;climate.foliage_follows_seasons=false;
            using var scatterClear=await Sample(.2);
            Check(west.Multimesh.GetInstanceCustomData(0).IsEqualApprox(new Color(0,0,0,0))&&
                east.Multimesh.GetInstanceCustomData(0).IsEqualApprox(new Color(0,0,0,0)),
                "Disabling environmental foliage clears both streamed batch responses");
        }
        finally
        {
            view.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    private void VerifyThunder(KiwiEnvironmentRuntime runtime)
    {
        string path = $"user://thunder_fixture_{ActorData.new_id()}.wav";
        using var wave = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 8000, Data = new byte[16000] };
        using var overrides = new Settings();
        using var climate = new EnvironmentClimate
        {
            weather = 3, weather_intensity = 1, lightning_interval = 2, thunder_delay = .65,
            thunder_audio = path, thunder_gain = -20
        };
        var thunder = runtime.Thunder = new EnvironmentThunderRuntime();
        try
        {
            Check(wave.SaveToWav(path) == Error.Ok, "A local sample is available for the thunder cue");
            var strike = EnvironmentClimateOperations.RecentStrike(climate, 2)!.Value;
            double when = strike.Time + climate.thunder_delay;
            void Sample(double time, bool playing) => thunder.Sync(runtime, climate, Vector3.Zero, time, climate.signature(), overrides, playing);
            Sample(when - .03, true);
            Check(thunder.Player == null, "Thunder waits for its authored delay after the strike");
            Sample(when + .1, true);
            Check(thunder.Player is { Playing: true, Stream: not null } && Mathf.IsEqualApprox(thunder.Player.VolumeDb, -20),
                "The native audio player starts the delayed thunder cue with the authored gain");
            Sample(when + .15, false);
            Check(thunder.Player?.Playing == false, "Pausing playback silences environmental audio");
            Sample(when + .1, true);
            Check(thunder.Player?.Playing == true, "Replaying the same strike restores the same thunder cue");
            climate.weather = 0;
            Sample(when + .1, true);
            Check(thunder.Player?.Playing == false, "Clear weather does not trigger thunder");
        }
        finally
        {
            thunder.Release();
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task VerifyWeatherBudget(KiwiEnvironmentRuntime runtime,Camera3D camera)
    {
        var document=runtime.document!;
        var prior=document.climate;
        using var climate=new EnvironmentClimate{custom_weather_enabled=true,weather_intensity=1,
            custom_precipitation=new Vector3(.8f,.7f,.6f),custom_dust=.8,wind_speed=15,gust_strength=.4,
            wind_turbulence=2,precipitation_geometry_occlusion=true,rain_splash_strength=.5,hail_impact_strength=.6,
            ground_wetness_enabled=true,ground_snow_enabled=true,temperature=-10,puddles_enabled=true,
            precipitation_path_samples=2,foliage_follows_wind=true,foliage_follows_seasons=true};
        for(int i=0;i<32;i++)
            climate.regions.Add(new Settings{["id"]="budget-"+i,["shape"]="Box",["center"]=new Vector3((i%8-4)*12,0,(i/8-2)*12),
                ["size"]=new Vector3(16,40,16),["blend_distance"]=3.0,["priority"]=i,
                ["overrides"]=new Settings{["wind_velocity"]=new Vector3(6+i*.1f,0,3)}});
        document.climate=climate;
        var viewport=runtime.GetViewport() as SubViewport;
        var update=viewport?.RenderTargetUpdateMode??SubViewport.UpdateMode.WhenVisible;
        bool rendered=DisplayServer.GetName()!="headless";
        async Task Frame(){if(rendered)await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
            else await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);}
        try
        {
            if(viewport!=null)viewport.RenderTargetUpdateMode=SubViewport.UpdateMode.Always;
            double field=0,surface=0,particle=0,evaluation=0,total=0;
            int maxParticles=0,maxCapacity=0;
            const int frames=8;
            // Warm shaders, buffers and geometry before collecting CPU and
            // full-frame software-renderer measurements.
            for(int i=0;i<3;i++)
            {
                using var state=climate.evaluate(runtime.ToLocal(camera.GlobalPosition),i*.1);
                runtime.update_weather_particles(state,camera);
                await Frame();
            }
            long allocatedBefore=GC.GetAllocatedBytesForCurrentThread();
            ulong start=Time.GetTicksUsec();
            for(int i=0;i<frames;i++)
            {
                ulong at=Time.GetTicksUsec();
                using var state=climate.evaluate(runtime.ToLocal(camera.GlobalPosition),1+i/24.0);
                evaluation+=(Time.GetTicksUsec()-at)/1000.0;
                runtime.update_weather_particles(state,camera);
                var m=runtime.WeatherMetrics;
                field+=m.FieldMs;surface+=m.SurfaceMs;particle+=m.ParticleMs;total+=m.TotalMs;
                maxParticles=Math.Max(maxParticles,m.Visible);maxCapacity=Math.Max(maxCapacity,m.Capacity);
                await Frame();
            }
            double elapsed=(Time.GetTicksUsec()-start)/1000.0;
            long allocated=GC.GetAllocatedBytesForCurrentThread()-allocatedBefore;
            using var process=System.Diagnostics.Process.GetCurrentProcess();
            Check(runtime.WeatherMetrics.Regions==32&&maxCapacity==4250&&maxParticles>0&&maxParticles<=maxCapacity&&
                runtime.AccumulationHistory.CachedPositionCount<=4096,
                "Mixed-weather world respects particle, region and persistent surface cache budgets");
            Check(runtime.WeatherBatches.TryGetValue("dust",out var dust)&&dust.VisibleCount>0,
                "Mixed-weather world instantiates visible dust through the shared runtime");
            Check(runtime.HailImpacts!=null,"Opt-in hail collision impacts instantiate through the shared runtime");
            var surfaceRevision=runtime.PrecipitationSurfaces.HeightRevision;
            runtime.PrecipitationSurfaces.SetHistoricalMode(int.MinValue);
            Check(runtime.PrecipitationSurfaces.HeightRevision==surfaceRevision,
                "Historical exposure changes do not invalidate the current precipitation height field");
            runtime.PrecipitationSurfaces.SetHistoricalMode(0);
            GD.Print($"WEATHER_WORLD_PROFILE regions=32 rendered={rendered} frames={frames} world_instances={runtime.instances} visible={maxParticles} capacity={maxCapacity} "+
                $"eval_ms={evaluation/frames:F3} fields_wind_ms={field/frames:F3} surface_ms={surface/frames:F3} particle_ms={particle/frames:F3} "+
                $"cpu_update_ms={total/frames:F3} frame_ms={elapsed/frames:F3} observed_fps={frames*1000/Math.Max(1,elapsed):F2} "+
                $"managed_thread_allocated_bytes={allocated} working_set_bytes={process.WorkingSet64} peak_working_set_bytes={process.PeakWorkingSet64}");
        }
        finally
        {
            document.climate=prior;
            if(viewport!=null)viewport.RenderTargetUpdateMode=update;
            using var empty=new Settings();
            runtime.update_weather_particles(empty,camera);
        }
    }

    private void VerifyRainPuddles()
    {
        using var environment = new KiwiEnvironmentDocument();
        var component = environment.add_terrain();
        var terrain = (KiwiEnvironmentTerrain)environment.terrain(component.id)!;
        terrain.resolution = 33;
        terrain.dimensions = new Vector2(16, 16);
        terrain.prepare();
        var basinCenter = new Vector2(-2, 1);
        for (int z = 0; z < terrain.resolution; z++)
        for (int x = 0; x < terrain.resolution; x++)
        {
            var point = terrain.position(x, z);
            float radius = new Vector2(point.X, point.Z).DistanceTo(basinCenter);
            terrain.edits[x + z * terrain.resolution] = -.8f * Math.Max(0, 1 - radius * radius / 16);
        }
        terrain.revision++;
        using var climate = new EnvironmentClimate
        {
            weather = 2, weather_intensity = 1, puddles_enabled = true, puddle_fill_rate = 1.0,
            puddle_drain_rate = 1.5, puddle_maximum_depth = .6,
            schedule = new Godot.Collections.Array<Settings>
            {
                new Settings { ["time"] = 3.0, ["weather"] = "Clear", ["duration"] = .1 }
            }
        };
        environment.climate = climate;
        var viewport = CreateViewport(new Vector2I(96, 64));
        try
        {
            var runtime = new KiwiEnvironmentRuntime();
            viewport.AddChild(runtime);
            runtime.configure(environment);
            var camera = new Camera3D { Position = new Vector3(0, 3, 8) };
            viewport.AddChild(camera);
            Vector3[] Sample(double time)
            {
                using var weather = climate.evaluate(camera.Position, time);
                runtime.update_weather_particles(weather, camera);
                var mesh = runtime.nodes[component.id].As<Node3D>().GetNodeOrNull<MeshInstance3D>("Rain Puddles")?.Mesh;
                if (mesh == null) return Array.Empty<Vector3>();
                using var arrays = mesh.SurfaceGetArrays(0);
                return arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            }
            var dry = Sample(0);
            var shallow = Sample(.4);
            var filled = Sample(2);
            float Radius(Vector3 point) => new Vector2(point.X, point.Z).DistanceTo(basinCenter);
            Check(dry.Length == 0 && shallow.Length > 0 && filled.Length > shallow.Length &&
                filled.Max(Radius) > shallow.Max(Radius) && filled.All(point => Radius(point) < 4 && point.Y < 0),
                "Rain puddles grow across the terrain depression while adjacent flat ground stays clear");
            Check(Sample(12).Length == 0 && Sample(2).SequenceEqual(filled),
                "Puddles drain after rain and restore their exact footprint on rewind");
            climate.puddle_maximum_depth = .25;
            var limited = Sample(2);
            Check(limited.Length > 0 && limited.Max(point => point.Y) < filled.Max(point => point.Y),
                "Changing maximum puddle depth updates the live surface at the same time");
            climate.puddles_enabled = false;
            Check(Sample(2).Length == 0, "Disabling puddles removes the generated runtime surface");
        }
        finally { viewport.QueueFree(); }
    }

    private async Task VerifyCelestialSky(KiwiEnvironmentRuntime runtime, Camera3D preview)
    {
        if (DisplayServer.GetName() == "headless") return;
        using var climate = new EnvironmentClimate
        {
            time_mode = 0, time_of_day = 0, night_sky_enabled = true, cloud_coverage = 0,
            moon_phase = 1, moon_size = 8, star_density = 1, star_brightness = 2
        };
        using var skyEnvironment = climate.make_environment(0);
        using var night = climate.evaluate(Vector3.Zero, 0);
        var direction = night["moon_direction"].AsVector3();
        runtime.update_weather_particles(night, preview);
        var moon = runtime.GetNode<DirectionalLight3D>("Climate Moonlight");
        Check(moon.Visible && moon.ShadowEnabled && moon.LightEnergy is > .05f and < .2f && moon.GlobalBasis.Z.Dot(direction) > .999f,
            "Night uses a dim native moonlight pointing from the rendered moon");
        var skyView = CreateViewport(new Vector2I(128, 96), SubViewport.UpdateMode.Always);
        var camera = new Camera3D { Basis = Basis.LookingAt(direction, Vector3.Up), Environment = skyEnvironment, Fov = 44 };
        skyView.AddChild(camera);
        camera.MakeCurrent();
        async Task<Image> SampleSky()
        {
            for (int i = 0; i < 6; i++) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            return skyView.GetTexture().GetImage();
        }
        try
        {
            using var stars = await SampleSky();
            Color center = stars.GetPixel(64, 48);
            camera.Position = new Vector3(31, 2, -76);
            using var translated = await SampleSky();
            Check(stars.GetData().SequenceEqual(translated.GetData()), "Moving the camera leaves stars and the moon fixed in the sky");
            climate.star_brightness = 0;
            using var refreshed = climate.apply_environment(skyEnvironment, 0);
            using var plain = await SampleSky();
            int changed = 0;
            for (int y = 10; y < 86; y++)
            for (int x = 10; x < 118; x++)
                if (stars.GetPixel(x, y).B > plain.GetPixel(x, y).B + .08f) changed++;
            Check(changed > 5 && center.B > .65f && center.B > plain.GetPixel(20, 40).B + .4f,
                "Rendered night pixels contain a bright moon disk and identifiable stars");
            climate.moon_phase = 0;
            using var newMoon = climate.apply_environment(skyEnvironment, 0);
            using var dark = await SampleSky();
            Check(dark.GetPixel(64, 48).B < center.B * .5f && newMoon["moon_energy"].AsSingle() == 0,
                "The new moon removes the illuminated disk and direct moonlight");
            climate.time_of_day = 12;
            climate.moon_phase = 1;
            using var noon = climate.apply_environment(skyEnvironment, 0);
            runtime.update_weather_particles(noon, preview);
            Check(noon["celestial_night"].AsSingle() == 0 && !moon.Visible, "Daylight fades the stars and turns off moonlight");
            climate.night_sky_enabled = false;
            using var disabled = climate.apply_environment(skyEnvironment, 0);
            Check(skyEnvironment.Sky?.SkyMaterial is ProceduralSkyMaterial, "Turning off the night sky restores the original sky");
            var original = skyEnvironment.Sky;
            camera.Basis = Basis.LookingAt(new Vector3(0, .66f, -.75f).Normalized(), Vector3.Up);
            climate.cloud_coverage = .6;
            climate.wind_speed = 30;
            climate.gust_strength = 0;
            using var flatWeather = climate.apply_environment(skyEnvironment, 0);
            using var flat = await SampleSky();
            climate.cloud_sky_enabled = true;
            using var visibleWeather = climate.apply_environment(skyEnvironment, 0);
            using var firstClouds = await SampleSky();
            using var movedWeather = climate.apply_environment(skyEnvironment, 25);
            using var driftedClouds = await SampleSky();
            int wisps = 0, drifting = 0;
            for (int y = 4; y < 92; y++)
            for (int x = 4; x < 124; x++)
            {
                var first = firstClouds.GetPixel(x, y);
                if (Math.Abs(first.R - flat.GetPixel(x, y).R) > .075f) wisps++;
                if (Math.Abs(first.R - driftedClouds.GetPixel(x, y).R) > .075f) drifting++;
            }
            Check(wisps > 125 && drifting > 125,
                $"Procedural daylight clouds have visible detail and drift with timeline wind ({wisps} cloud pixels, {drifting} changed)");
            using var rewoundClouds = climate.apply_environment(skyEnvironment, 0);
            using var replay = await SampleSky();
            Check(firstClouds.GetData().SequenceEqual(replay.GetData()) && !rewoundClouds.ContainsKey("moon_energy"),
                "Daytime cloud animation replays deterministically and leaves moonlight disabled");
            climate.cloud_sky_enabled = false;
            using var clearClouds = climate.apply_environment(skyEnvironment, 0);
            Check(skyEnvironment.Sky == original, "Disabling procedural clouds restores the authored sky resource");
        }
        finally
        {
            skyView.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }
}
