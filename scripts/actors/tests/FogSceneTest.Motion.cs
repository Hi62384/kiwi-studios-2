using System;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class FogSceneTest
{
    private static Vector2 Darkness(Image image)
    {
        float total = 0;
        float center = 0;
        for (int y = 20; y < image.GetHeight() - 20; y += 2)
        for (int x = 10; x < image.GetWidth() - 10; x += 2)
        {
            float weight = 1 - image.GetPixel(x, y).R;
            total += weight;
            center += weight * x;
        }
        return new Vector2(center / Math.Max(.00001f, total), total);
    }

    private async Task Motion(ActorTimelineEditor editor, SubViewport view)
    {
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("Volumetric motion needs Forward+ rendering.");
        view.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
        view.FindWorld3D().Environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.White, VolumetricFogDensity = 0,
            VolumetricFogTemporalReprojectionEnabled = false, VolumetricFogLength = 15
        };
        view.AddChild(new Camera3D { Current = true });
        var source = editor.registry.get_object_definition("fog_emitter")!.create_object();
        source.values.Merge(new Settings
        {
            [new StringName("shape")] = 1, [new StringName("position")] = new Vector3(-1.2f, 0, 0),
            [new StringName("size")] = Vector3.One * 1.5f, [new StringName("mode")] = 1,
            [new StringName("burst")] = 3.0, [new StringName("velocity")] = Vector3.Right * 2
        }, true);
        var appearance = editor.registry.get_object_definition("fog_appearance")!.create_object();
        appearance.values[new StringName("scattering")] = 0.0;
        var fog = Create(editor, "fog_volume", new Settings
        {
            [new StringName("position")] = new Vector3(0, 0, -5), [new StringName("shape")] = 3,
            [new StringName("volume_size")] = new Vector3(8, 4, 4), [new StringName("density")] = .6,
            [new StringName("appearance")] = ActorObjectReference.from_object(appearance),
            [new StringName("fog_motion_mode")] = 2, [new StringName("fog_initial")] = 1,
            [new StringName("fog_wind")] = Vector3.Right * 2, [new StringName("fog_obstacles")] = false,
            [new StringName("fog_velocity_damping")] = 0.0, [new StringName("fog_source_0")] = ActorObjectReference.from_object(source)
        });
        fog.start_time = 0;
        fog.duration = 5;
        fog.layer = editor.model.clips.Count - 1;
        async Task<Image> FrameAt(double time)
        {
            await Seek(editor, time);
            await Frames(5);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            return view.GetTexture().GetImage();
        }
        using var start = await FrameAt(0);
        var initial = Darkness(start);
        using var moved = await FrameAt(.8);
        var changed = Darkness(moved);
        Check(initial.Y > 20 && changed.X > initial.X + 8,
            $"Transport moves the actual rendered silhouette (initial={initial}, timed={changed})");
        using var replay = await FrameAt(0);
        var restored = Darkness(replay);
        Check(Math.Abs(restored.X - initial.X) < 1 && Math.Abs(restored.Y - initial.Y) < 1,
            "Rewinding restores the original volumetric silhouette without trails");
        start.SavePng("user://fog_motion_before.png");
        moved.SavePng("user://fog_motion_after.png");
    }
}
