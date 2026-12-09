using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class GrowthGpuTest : Node
{
    [Export] public bool Benchmark { get; set; }
    [Export] public bool Showcase { get; set; }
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
        SubViewport? view = null;
        try
        {
            if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("A native renderer is required.");
            view = new SubViewport
            {
                Size = Showcase ? new Vector2I(1440, 900) : new Vector2I(640, 480),
                OwnWorld3D = true,
                RenderTargetUpdateMode = SubViewport.UpdateMode.Always
            };
            AddChild(view);
            var camera = new Camera3D { Position = new Vector3(0, 1, Benchmark ? 3 : 2.5f) };
            view.AddChild(camera);
            camera.LookAt(Vector3.Up * (Benchmark ? 0 : 0.3f));
            camera.MakeCurrent();
            if (Showcase) await RenderShowcase(view, camera);
            else if (Benchmark) await Measure(view);
            else await Compare(view, camera);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            _failures++;
        }
        view?.QueueFree();
        for (int frame = 0; frame < 3; frame++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"GROWTH_GPU benchmark={Benchmark} showcase={Showcase} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private static KiwiSurfaceGrowthInstance Instance(SubViewport view, KiwiModelComponent component, int threshold)
    {
        var result = new KiwiSurfaceGrowthInstance();
        view.AddChild(result);
        result.configure(component, true);
        result.data!.rendering["gpu_threshold"] = threshold;
        return result;
    }

    private async Task<Image> Capture(SubViewport view)
    {
        for (int frame = 0; frame < 4; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        return view.GetTexture().GetImage();
    }

    private static Vector3 Centroid(Image image)
    {
        Vector2 sum = Vector2.Zero;
        int count = 0;
        for (int y = 0; y < image.GetHeight(); y += 2)
        for (int x = 0; x < image.GetWidth(); x += 2)
        {
            Color pixel = image.GetPixel(x, y);
            if (pixel.G <= pixel.R + 0.08f || pixel.G <= pixel.B + 0.08f) continue;
            sum += new Vector2(x, y);
            count++;
        }
        return new Vector3(sum.X / Math.Max(1, count), sum.Y / Math.Max(1, count), count);
    }

    private static void GreenEmission(KiwiSurfaceGrowthData data, double thickness)
    {
        data.settings["thickness"] = thickness;
        data.rendering["automatic_lod"] = false;
        data.appearance!.root_color = Colors.Black;
        data.appearance!.tip_color = Colors.Black;
        data.appearance!.emission = Colors.Green;
        data.appearance!.specular = 0.0;
    }

    private static Settings Guide(Vector3[] points, Vector3[] deltas) => new() { ["points"] = points, ["delta_points"] = deltas };

    private async Task RenderShowcase(SubViewport view, Camera3D camera)
    {
        view.Msaa3D = Viewport.Msaa.Msaa4X;
        camera.Position = new Vector3(0, 2.2f, 9);
        camera.LookAt(Vector3.Up * 0.2f);
        camera.Projection = Camera3D.ProjectionType.Orthogonal;
        camera.Size = 7.2f;
        view.AddChild(new WorldEnvironment { Environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0.045f, 0.06f, 0.085f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.65f, 0.75f, 1),
            AmbientLightEnergy = 0.45f
        } });
        view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-35, -35, 0), LightEnergy = 1.3f,
            LightColor = new Color(1, 0.88f, 0.7f), ShadowEnabled = true });
        view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-35, 125, 0), LightEnergy = 0.8f,
            LightColor = new Color(0.55f, 0.75f, 1), ShadowEnabled = true });

        Settings SphereOptions() => new() { ["radius"] = 0.55, ["segments"] = 20, ["rings"] = 12 };
        using var hairModel = new KiwiModelSession();
        var scalp = hairModel.add("Sphere", SphereOptions())!.mesh!;
        hairModel.mode = "Face";
        hairModel.elements = Enumerable.Range(0, scalp.faces.Count)
            .Where(face => scalp.faces[face].Average(i => scalp.vertices[i].Y) > 0.05f).ToArray();
        KiwiSurfaceGrowth.add(hairModel, 0);
        var hair = hairModel.primary()!;
        var hairData = hair.growth!;
        hairData.settings.Merge(new Settings { ["density"] = 1400.0, ["length"] = 0.8,
            ["thickness"] = 0.005, ["curvature"] = 0.05, ["variation"] = 0.12, ["orientation_variation"] = 0.02 }, true);
        hairModel.document.prepare_growth();
        hairData.appearance!.root_color = new Color(0.012f, 0.009f, 0.008f);
        hairData.appearance!.tip_color = new Color(0.055f, 0.027f, 0.018f);
        hairData.appearance!.roughness = 0.36;
        hairData.appearance!.specular = 0.7;
        foreach (var root in hairData.roots)
        {
            var frame = KiwiSurfaceGrowth.point_frame(hairData, root, hairData.source_points);
            var position = root["position"].AsVector3();
            var radial = new Vector3(position.X, 0, position.Z).Normalized();
            hairData.groom[root["id"].AsString()] = new Settings
            {
                ["direction"] = frame.Basis.Inverse() * (radial * 0.8f + Vector3.Down * 0.6f),
                ["offset"] = Vector3.Up * 0.4f
            };
        }
        hairData.revision++;

        using var furModel = new KiwiModelSession();
        furModel.add("Sphere", SphereOptions());
        string result = KiwiSurfaceGrowth.add_layered_fur(furModel);
        var coat = furModel.document.components.Where(component => component.growth != null).ToArray();
        Check(result.Length == 0 && coat.Length == 2 && coat[0].growth != coat[1].growth, "Layered fur has independent undercoat and guard hair");
        foreach (var component in coat)
        {
            var data = component.growth!;
            bool undercoat = component.title == "Undercoat";
            data.settings["density"] = undercoat ? 1100.0 : 180.0;
            data.settings["thickness"] = undercoat ? 0.004 : 0.005;
            data.appearance!.pattern = 1;
            data.appearance!.pattern_scale = 3;
            data.appearance!.pattern_mix = 0.4;
            data.appearance!.pattern_color = new Color(0.04f, 0.035f, 0.03f);
        }
        furModel.document.prepare_growth();

        using var wingModel = new KiwiModelSession();
        wingModel.add("Plane", new Settings { ["size"] = new Vector3(1.15f, 1, 0.8f) });
        KiwiSurfaceGrowth.add(wingModel, 2);
        var wing = wingModel.primary()!;
        var featherData = wing.growth!;
        featherData.settings.Merge(new Settings { ["density"] = 30.0, ["arrangement"] = 1, ["rows"] = 4,
            ["length"] = 0.65, ["width"] = 0.16, ["variation"] = 0.07, ["orientation_variation"] = 0.0, ["feather_asymmetry"] = 0.25 }, true);
        wingModel.document.prepare_growth();
        featherData.appearance!.root_color = new Color(0.5f, 0.27f, 0.1f);
        featherData.appearance!.tip_color = new Color(0.16f, 0.08f, 0.035f);
        featherData.appearance!.feather_pattern = 1;
        featherData.appearance!.feather_pattern_color = new Color(0.045f, 0.025f, 0.015f);
        featherData.appearance!.feather_pattern_width = 0.15;
        foreach (var root in featherData.roots)
            featherData.groom[root["id"].AsString()] = new Settings { ["direction"] =
                KiwiSurfaceGrowth.point_frame(featherData, root, featherData.source_points).Basis.Inverse() * new Vector3(0, 0.8f, -0.6f) };
        featherData.revision++;

        for (int style = 0; style < 2; style++)
        {
            float y = style == 0 ? 1.25f : -1.05f;
            var sphere = new SphereMesh { Radius = 0.55f, Height = 1.1f };
            Vector3 hairPosition = new(-2.25f, y, 0), coatPosition = new(0, y, 0);
            void Body(Vector3 position, Color color) => view.AddChild(new MeshInstance3D
            {
                Mesh = sphere, Position = position, MaterialOverride = new StandardMaterial3D { AlbedoColor = color, Roughness = 0.85f }
            });
            void Growth(KiwiModelComponent component, Vector3 position)
            {
                var visual = Instance(view, component, 100000);
                visual.data!.rendering["automatic_lod"] = false;
                visual.data.appearance!.mode = style;
                visual.Position = position;
                visual.update_growth();
            }
            Body(hairPosition, new Color(0.24f, 0.2f, 0.17f));
            Growth(hair, hairPosition);
            Body(coatPosition, new Color(0.28f, 0.25f, 0.21f));
            foreach (var component in coat) Growth(component, coatPosition);
            Growth(wing, new Vector3(2.25f, y - 0.25f, 0));
        }
        var labels = new CanvasLayer();
        view.AddChild(labels);
        string[] titles = { "Groomed hair", "Layered fur", "Marked feathers" };
        for (int i = 0; i < titles.Length; i++)
        {
            var label = new Label { Text = titles[i], Position = new Vector2(85 + i * 455, 20) };
            label.AddThemeFontSizeOverride("font_size", 22);
            labels.AddChild(label);
        }
        using var image = await Capture(view);
        Check(image.SavePng("user://growth_showcase.png") == Error.Ok && !image.IsEmpty(),
            "Identical grooms render with realistic and stylized shading in the native viewport");
    }

    private static void BindGuide(KiwiSurfaceGrowthData data, Vector3[] points, Vector3[] deltas, long binding)
    {
        data.motion_guides = new Settings { ["g"] = Guide(points, deltas) };
        data.motion_binding = binding;
        foreach (var root in data.roots)
            data.motion_weights[root["id"].AsString()] = new Settings { ["g"] = 1.0 };
    }

    private async Task Compare(SubViewport view, Camera3D camera)
    {
        using var model = new KiwiModelSession();
        model.add("Plane", new Settings { ["size"] = Vector3.One });
        KiwiSurfaceGrowth.add(model, 0);
        var component = model.primary()!;
        var source = component.growth!;
        GreenEmission(source, 0.018);
        source.settings["length"] = 0.6;
        source.settings["variation"] = 0.0;
        source.settings["curvature"] = 0.0;
        source.settings["orientation_variation"] = 0.0;
        var cpu = Instance(view, component, 100000);
        var gpu = Instance(view, component, 1);
        var points = new Vector3[9];
        var deltas = new Vector3[9];
        for (int i = 0; i < points.Length; i++)
        {
            float t = i / 8f;
            points[i] = new Vector3(t * t * 0.35f, t * 0.6f, 0);
            deltas[i] = Vector3.Right * points[i].X;
        }
        foreach (var instance in new[] { cpu, gpu })
        {
            BindGuide(instance.data!, points, deltas, 123);
            instance.update_growth();
        }
        gpu.Hide();
        using var reference = await Capture(view);
        cpu.Hide();
        gpu.Show();
        using var actual = await Capture(view);
        Vector3 a = Centroid(reference), b = Centroid(actual);
        Check(a.Z > 50 && b.Z > 50, "Both CPU and GPU guides render visible strands");
        Check(new Vector2(a.X, a.Y).DistanceTo(new Vector2(b.X, b.Y)) < 2, "GPU guide deformation matches CPU reference within two pixels");
        var data = gpu.data!;
        var shader = (ShaderMaterial)gpu.MaterialOverride;
        Check(data.gpu_motion && shader.GetShaderParameter("growth_guide_motion").AsBool(), "Dense attachment uses the guide deformation shader");
        var cached = gpu.Mesh;
        long builds = data.chunk_builds, uploads = gpu.gpu.uploads;
        deltas[^1] += Vector3.Right * 0.15f;
        data.motion_guides["g"].AsGodotDictionary()["delta_points"] = deltas;
        gpu.update_growth();
        using var changed = await Capture(view);
        Check(gpu.Mesh == cached && data.chunk_builds == builds && gpu.gpu.uploads > uploads, "Guide motion uploads a texture without rebuilding strands");
        Check(!changed.GetData().SequenceEqual(actual.GetData()), "Guide texture updates change rendered pixels");
        Check(cpu.MaterialOverride != gpu.MaterialOverride && !cpu.data!.gpu_motion, "Instances keep independent deformation materials");
        gpu.Hide();

        using var rigModel = new KiwiModelSession();
        var body = rigModel.add("Cylinder", new Settings { ["height"] = 2.0, ["radius"] = 0.3, ["segments"] = 8 })!;
        string bodyId = body.id;
        var editor = KiwiRigEditor.for_session(rigModel);
        var rig = editor.create("Tentacle", 3)!;
        editor.bind("Smooth");
        rigModel.select(bodyId);
        KiwiSurfaceGrowth.add(rigModel, 1);
        var skinned = rigModel.primary()!;
        GreenEmission(skinned.growth!, 0.015);
        var skeleton = ActorSkeletonRigRuntime.create_skeleton((Godot.Collections.Array)rig.bones);
        view.AddChild(skeleton);
        skeleton.SetBonePoseRotation(1, new Quaternion(Vector3.Forward, 0.6f));
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        var cpuSkin = Instance(view, skinned, 100000);
        var gpuSkin = Instance(view, skinned, 1);
        foreach (var instance in new[] { cpuSkin, gpuSkin })
        {
            instance.growth_skeleton = skeleton;
            instance.update_growth();
        }
        camera.Position = new Vector3(0, 0.2f, 3);
        camera.LookAt(Vector3.Zero);
        gpuSkin.Hide();
        using var cpuPose = await Capture(view);
        cpuSkin.Hide();
        gpuSkin.Show();
        using var gpuPose = await Capture(view);
        a = Centroid(cpuPose);
        b = Centroid(gpuPose);
        Check(a.Z > 50 && b.Z > 50 && new Vector2(a.X, a.Y).DistanceTo(new Vector2(b.X, b.Y)) < 2,
            "GPU barycentric skin attachment matches the multi-bone CPU result");
        Check(gpuSkin.data!.gpu_motion && ((ShaderMaterial)gpuSkin.MaterialOverride).GetShaderParameter("growth_skin_attachment").AsBool(),
            "Skinned growth uses the source-vertex texture");
        cached = gpuSkin.Mesh;
        uploads = gpuSkin.gpu.uploads;
        skeleton.SetBonePoseRotation(1, new Quaternion(Vector3.Forward, -0.6f));
        gpuSkin.update_growth();
        using var nextPose = await Capture(view);
        Check(gpuSkin.Mesh == cached && gpuSkin.gpu.uploads > uploads && !nextPose.GetData().SequenceEqual(gpuPose.GetData()),
            "Skeletal motion changes rendered growth while retaining strand geometry");
    }

    private async Task Measure(SubViewport view)
    {
        using var model = new KiwiModelSession();
        model.add("Plane", new Settings { ["size"] = new Vector3(2, 1, 2) });
        KiwiSurfaceGrowth.add(model, 1);
        var component = model.primary()!;
        component.growth!.settings["density"] = 1000.0;
        component.growth.settings["quality"] = 1;
        component.growth.rendering["automatic_lod"] = false;
        model.document.prepare_growth();
        var instance = Instance(view, component, 1);
        var data = instance.data!;
        var points = Enumerable.Range(0, 9).Select(i => Vector3.Up * (i * 0.015f)).ToArray();
        var deltas = new Vector3[9];
        BindGuide(data, points, deltas, 3);
        ulong before = Time.GetTicksUsec();
        instance.update_growth();
        double prepareMs = (Time.GetTicksUsec() - before) / 1000.0;
        var mesh = instance.Mesh;
        long builds = data.chunk_builds, bytes = instance.gpu.uploaded_bytes;
        var costs = new double[12];
        for (int frame = 0; frame < costs.Length; frame++)
        {
            deltas[^1] = Vector3.Right * (frame * 0.001f);
            data.motion_guides["g"].AsGodotDictionary()["delta_points"] = deltas;
            before = Time.GetTicksUsec();
            instance.update_growth();
            costs[frame] = (Time.GetTicksUsec() - before) / 1000.0;
        }
        Check(data.roots.Count == 8000 && data.gpu_motion && instance.Mesh == mesh && data.chunk_builds == builds, "Dense guide playback retains 8,000 static strands");
        Check(instance.gpu.uploaded_bytes - bytes is > 0 and <= 12 * 144, "Steady motion uploads a bounded guide table");
        using var initial = await Capture(view);
        GD.Print($"DENSE_GPU roots={data.roots.Count} prepare_ms={prepareMs:F3} average_update_ms={costs.Average():F3} guide_bytes={instance.gpu.uploaded_bytes - bytes} chunks={data.chunks.Count}");
        data.motion_guides = new Settings();
        data.motion_weights = new Settings();
        data.motion_binding = 4;
        const int guides = 32;
        for (int guide = 0; guide < guides; guide++)
            data.motion_guides[guide.ToString()] = Guide(points, deltas.ToArray());
        for (int i = 0; i < data.roots.Count; i++)
            data.motion_weights[data.roots[i]["id"].AsString()] = new Settings { [(i * guides / data.roots.Count).ToString()] = 1.0 };
        instance.update_growth();
        mesh = instance.Mesh;
        var elapsed = new double[30];
        var update = new double[elapsed.Length];
        var rid = view.GetViewportRid();
        RenderingServer.ViewportSetMeasureRenderTime(rid, true);
        ulong previous = Time.GetTicksUsec();
        for (int frame = 0; frame < elapsed.Length; frame++)
        {
            for (int guide = 0; guide < guides; guide++)
            {
                var entry = data.motion_guides[guide.ToString()].AsGodotDictionary();
                var values = entry["delta_points"].AsVector3Array();
                values[^1] = Vector3.Right * (MathF.Sin(frame * 0.1f + guide) * 0.01f);
                entry["delta_points"] = values;
            }
            before = Time.GetTicksUsec();
            instance.update_growth();
            update[frame] = (Time.GetTicksUsec() - before) / 1000.0;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            ulong now = Time.GetTicksUsec();
            elapsed[frame] = (now - previous) / 1000.0;
            previous = now;
        }
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        Check(instance.Mesh == mesh, "Many-guide animation retains static strand buffers");
        GD.Print($"DENSE_GPU_MULTI guides={guides} average_update_ms={update.Average():F3} average_frame_ms={elapsed.Average():F3} render_cpu_ms={RenderingServer.ViewportGetMeasuredRenderTimeCpu(rid):F3} render_gpu_ms={RenderingServer.ViewportGetMeasuredRenderTimeGpu(rid):F3}");
    }
}
