using System;
using Godot;

public partial class EnvironmentWorldTest : Node
{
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
        var view = new SubViewport { OwnWorld3D = true, Size = new Vector2I(128, 128), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(view);
        const string path = "user://environment-world.tres";
        const string audioPath = "user://environment-world-thunder.wav";
        ActorTimelineEditor? timeline = null;
        try
        {
            view.AddChild(new Camera3D { Current = true });
            var world = view.FindWorld3D();
            var original = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(.05f, .1f, .6f) };
            world.Environment = original;
            var authored = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(.6f, .1f, .05f) };
            if (ResourceSaver.Save(authored, path) != Error.Ok) throw new InvalidOperationException("Could not save the authored world fixture.");
            var runtime = new EnvironmentActorRuntime();
            var data = new ActorData { id = "a", type_id = "environment_asset" };
            runtime.bind(data);
            view.AddChild(runtime);
            runtime.source_document = new KiwiEnvironmentDocument { environment_source = path };
            runtime.active = true;
            var content = (KiwiEnvironmentRuntime)runtime.content!;
            var coordinator = view.GetNode<EnvironmentWorldOverride>("KiwiEnvironmentWorld");
            coordinator._Process(0);
            Check(world.Environment == original, "The instance leaves the scene world alone until atmosphere is enabled");
            content.include_atmosphere = true;
            coordinator._Process(0);
            Check(world.Environment != original && world.Environment.BackgroundColor.R > .5f, "Atmosphere opt-in replaces the actual scene world");
            if (DisplayServer.GetName() != "headless")
            {
                for (int frame = 0; frame < 6; frame++)
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var image = view.GetTexture().GetImage();
                var pixel = image.GetPixel(64, 64);
                Check(pixel.R > pixel.B + .2f, "Camera pixels show the authored environment");
            }
            runtime.active = false;
            coordinator._Process(0);
            Check(world.Environment == original, "Ending an instance restores the previous world");

            const string code = "shader_type sky; void sky(){ COLOR=vec3(0.2+sin(TIME)*0.1,0.3,0.4); }";
            var material = new ShaderMaterial { Shader = new Shader { Code = code } };
            authored.Sky = new Sky { SkyMaterial = material };
            authored.BackgroundMode = Godot.Environment.BGMode.Sky;
            if (ResourceSaver.Save(authored, path) != Error.Ok) throw new InvalidOperationException("Could not save the sky fixture.");
            KiwiEnvironmentAssets.invalidate(path);
            runtime.active = true;
            runtime.shader_time = 2.5;
            coordinator._Process(0);
            var remapped = (ShaderMaterial)coordinator.owned!.Sky.SkyMaterial;
            string uniform = remapped.GetMeta("kiwi_time_uniform", "").AsString();
            Check(uniform.Length > 0 && Mathf.IsEqualApprox(remapped.GetShaderParameter(uniform).AsSingle(), 2.5f) &&
                material.Shader.Code == code, "Sky time follows the timeline without rewriting authored code");
            runtime.shader_time = .75;
            coordinator._Process(0);
            Check(Mathf.IsEqualApprox(remapped.GetShaderParameter(uniform).AsSingle(), .75f), "Rewind updates the existing sky clock");
            using var sound = new AudioStreamWav { MixRate = 8000, Format = AudioStreamWav.FormatEnum.Format16Bits, Data = new byte[16000] };
            Check(sound.SaveToWav(audioPath) == Error.Ok, "The scene thunder fixture saves a local audio source");
            var climate = new EnvironmentClimate { weather = 3, weather_intensity = 1, thunder_audio = audioPath, lightning_interval = 2 };
            runtime.source_document!.climate = climate;
            var strike = EnvironmentClimateOperations.RecentStrike(climate, 2)!.Value;
            runtime.shader_time = strike.Time + climate.thunder_delay + .05;
            timeline = new ActorTimelineEditor();
            AddChild(timeline);
            timeline.runtime_holder = content;
            timeline.SetProcess(false);
            timeline.playing = true;
            coordinator._Process(0);
            Check(content.Thunder?.Player?.Playing == true && ((ShaderMaterial)coordinator.owned!.Sky.SkyMaterial).HasMeta("kiwi_time_uniform"),
                "Scene playback triggers thunder and preserves the authored sky shader");
            timeline.exporting = true;
            coordinator._Process(0);
            Check(content.Thunder?.Player?.Playing == false, "Rendering frames leaves the live timeline sound stopped");
            timeline.playing = false;
            var unrelated = new Godot.Environment();
            world.Environment = unrelated;
            runtime.active = false;
            coordinator._Process(0);
            Check(world.Environment == unrelated, "Releasing ownership preserves a separately assigned environment");
            world.Environment = original;
            runtime.active = true;
            coordinator._Process(0);
            runtime.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            coordinator._Process(0);
            Check(world.Environment == original, "Deleting the active instance releases its environment ownership");

            var empty = new EnvironmentActorRuntime();
            view.AddChild(empty);
            var emptyContent = (KiwiEnvironmentRuntime)empty.content!;
            emptyContent.include_lighting = true;
            empty._load_source("");
            Check(emptyContent.sun == null || !emptyContent.sun.Visible, "A missing source has no unintended default sun");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            timeline?.QueueFree();
            view.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            DirAccess.RemoveAbsolute(path);
            DirAccess.RemoveAbsolute(audioPath);
        }
        GD.Print($"ENVIRONMENT_WORLD checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }
}
