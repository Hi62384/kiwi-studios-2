using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class FogSceneTest
{
    private async Task MixedAtmosphere(ActorTimelineEditor editor, SubViewport view)
    {
        RenderingServer.EnvironmentSetVolumetricFogVolumeSize(64, 32);
        view.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
        var sourceEnvironment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(.12f, .22f, .4f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White,
            AmbientLightEnergy = .5f, VolumetricFogDensity = 0, VolumetricFogLength = 40,
            VolumetricFogTemporalReprojectionEnabled = false, VolumetricFogSkyAffect = 1
        };
        view.FindWorld3D().Environment = sourceEnvironment;
        var camera = new Camera3D { Current = true, Position = new Vector3(0, 2, 3) };
        view.AddChild(camera);
        camera.LookAt(new Vector3(0, 3, -9));
        var sun = new DirectionalLight3D { RotationDegrees = new Vector3(-55, -20, 0),
            LightEnergy = 2, LightVolumetricFogEnergy = 1, ShadowEnabled = true };
        view.AddChild(sun);
        var floor = new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(25, .2f, 30) },
            Position = new Vector3(0, -.1f, -10) };
        view.AddChild(floor);
        var toon = new ShaderMaterial { Shader = GD.Load<Shader>("res://Workspaces/ShaderWorkspace/library/samples/spatial_toon_shading.gdshader") };
        var character = new MeshInstance3D { Mesh = new CapsuleMesh { Radius = .5f, Height = 2 },
            Position = new Vector3(0, 1, -7), MaterialOverride = toon };
        view.AddChild(character);
        var head = new MeshInstance3D { Mesh = new SphereMesh { Radius = .43f, Height = .86f },
            Position = new Vector3(0, 2.2f, -7), MaterialOverride = toon };
        view.AddChild(head);
        using var clear = await CaptureFog(view);
        ActorClip Place(string type, Settings values)
        {
            var clip = Create(editor, type, values);
            clip.start_time = 0; clip.duration = 2; clip.layer = editor.model.clips.Count - 1;
            return clip;
        }
        ActorClip Cloud(int presetIndex, Vector3 position, Vector3 size, bool simulated = false)
        {
            using var preset = FogCloudPresets.configuration(presetIndex);
            var field = ActorAnimation.resolve_reference(preset["field"].As<ActorObjectReference>())!;
            field.set_value("resolution", 0);
            var appearance = ActorAnimation.resolve_reference(preset["appearance"].As<ActorObjectReference>())!;
            if (simulated)
            {
                appearance.set_value("projected_shadow", true);
                appearance.set_value("shadow_resolution", 0);
            }
            preset["position"] = position; preset["shape"] = 3; preset["volume_size"] = size;
            preset["fog_motion_mode"] = simulated ? 2 : 0;
            if (simulated)
            {
                preset["fog_initial"] = 0; preset["fog_wind"] = Vector3.Right * 4;
                preset["fog_velocity_damping"] = 0.0;
                preset["fog_quality"] = 1; preset["fog_obstacles"] = false;
                preset["fog_pressure_iterations"] = 0; preset["fog_boundaries"] = 1;
            }
            return Place("fog_volume", preset);
        }
        Place("global_fog", new Settings { ["haze_enabled"] = true, ["haze_visibility_distance"] = 40.0,
            ["haze_sky_influence"] = 0.0, ["density"] = .015 });
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await Seek(editor, 0);
        await Frames(6);
        Check(Mathf.IsZeroApprox(view.FindWorld3D().Environment.VolumetricFogSkyAffect) &&
            Mathf.IsEqualApprox(sourceEnvironment.VolumetricFogSkyAffect, 1),
            "Haze-only sky blending uses an overlay without mutating the authored environment");
        var moving = Cloud(1, new Vector3(-1.5f, 3.5f, -7), new Vector3(7, 4, 5), true);
        Cloud(2, new Vector3(3, 5, -12), new Vector3(8, 2, 6));
        Cloud(13, new Vector3(0, .8f, -7), new Vector3(10, 2, 10));
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        var physics = (KiwiTimelinePhysics)editor.physics;
        physics.mark_dirty();
        await Seek(editor, 0);
        var stopwatch = Stopwatch.StartNew();
        using var start = await CaptureFog(view);
        GD.Print($"FOG_MIXED quality=64x32 six_frame_ms={stopwatch.Elapsed.TotalMilliseconds:F1} managed_mib={GC.GetTotalMemory(false)/1048576.0:F1}");
        Check(Mathf.IsEqualApprox(view.FindWorld3D().Environment.VolumetricFogSkyAffect, 1) &&
            Mathf.IsEqualApprox(sourceEnvironment.VolumetricFogSkyAffect, 1),
            "Adding local clouds restores authored sky blending even when haze sky influence is zero");
        Check(PixelDifference(clear, start) > 10, "Global haze, simulated cloud, stratus and local mist render together with toon-shaded scene geometry");
        float[] Density() => physics.display_states[moving.actor_id].AsGodotDictionary()["fog_density"].AsFloat32Array();
        var initial = Density();
        var volume = Runtime(editor, moving).Get("content").As<FogVolume>();
        var decal = volume.GetNodeOrNull<Decal>("KiwiCloudShadow");
        Check(decal?.TextureAlbedo != null && decal.Visible && initial.Any(v => v > 0),
            "Transported cloud has populated concentration and a real projected shadow");
        await Seek(editor, .8);
        using var later = await CaptureFog(view);
        var after = Density();
        double change = PixelDifference(start, later);
        Check(!after.SequenceEqual(initial) && change > 1,
            $"Cloud transport changes both the physical grid and mixed-scene pixels (changed cells={after.Zip(initial, (a,b) => a != b).Count(v => v)}, pixel difference={change:F3})");
        await Seek(editor, 0);
        using var replay = await CaptureFog(view);
        Check(Density().SequenceEqual(initial) && PixelDifference(start, replay) < 10,
            "Mixed atmosphere rewinds to its original concentration and stable rendered image");
        RenderingServer.EnvironmentSetVolumetricFogVolumeSize(128, 64);
        stopwatch.Restart();
        using var higher = await CaptureFog(view);
        GD.Print($"FOG_MIXED quality=128x64 six_frame_ms={stopwatch.Elapsed.TotalMilliseconds:F1} managed_mib={GC.GetTotalMemory(false)/1048576.0:F1}");
        Check(Density().SequenceEqual(initial), "Changing mixed-scene froxel quality preserves transported density");
        camera.Position = new Vector3(-1.5f, 3.5f, -7);
        camera.Rotation = Vector3.Zero;
        using var inside = await CaptureFog(view);
        Check(PixelDifference(higher, inside) > 10, "Camera can move from a mixed scene into its dense transported cloud");
        var cameraSource = (Godot.Environment)sourceEnvironment.Duplicate();
        cameraSource.VolumetricFogSkyAffect = .65f;
        camera.Environment = cameraSource;
        await Frames(6);
        Check(camera.Environment != cameraSource &&
            Mathf.IsEqualApprox(camera.Environment.VolumetricFogSkyAffect, .65f) &&
            Mathf.IsEqualApprox(cameraSource.VolumetricFogSkyAffect, .65f),
            "Camera environment overlays preserve their own authored sky blend in mixed atmosphere");
    }
}
