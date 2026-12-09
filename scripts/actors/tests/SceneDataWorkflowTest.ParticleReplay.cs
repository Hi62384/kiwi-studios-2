using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class SceneDataWorkflowTest
{
    private async Task VerifyLoopingParticleReplay()
    {
        if (RenderingServer.GetCurrentRenderingMethod() != "forward_plus" || DisplayServer.GetName() == "headless") return;
        const string code = """
            shader_type particles;
            uniform float offset = 0.0;
            uniform sampler2D noise_mask : hint_default_black;
            void start() {
                TRANSFORM = EMISSION_TRANSFORM;
                TRANSFORM[3].x += float(NUMBER) * 0.25 + offset + texture(noise_mask, vec2(.5)).r;
                COLOR = vec4(1.0);
            }
            """;
        using var shader = new Shader { Code = code };
        using var material = new ActorObjectData { type_id = "particle_process_shader" };
        material.set_value("shader_path", shader);
        var clip = Model.create_actor(ActorType("particles_3d"), 8, new Settings
        {
            [new StringName("amount")] = 1, [new StringName("lifetime")] = .2,
            [new StringName("explosiveness")] = 1.0, [new StringName("process_shader")] = ActorObjectReference.from_object(material)
        })!;
        async Task<float> Seek(double local)
        {
            _editor.canvas!.playhead = clip.start_time + local;
            _editor._evaluate_runtimes();
            for (int frame = 0; frame < 5; frame++)
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            var runtime = (BasicActorRuntime)_editor._runtime_for_clip(clip.id)!;
            return ((GpuParticles3D)runtime.content!).CaptureAabb().GetCenter().X;
        }
        float early = await Seek(.13), late = await Seek(.93), rewind = await Seek(.13), repeat = await Seek(.93);
        Check(late > early + .5f, $"A paused seek replays the native looping emission sequence past two lifetimes ({early:F2}/{late:F2})");
        Check(Math.Abs(rewind - early) < .001f && Math.Abs(repeat - late) < .001f, "Replaying the same particle times reproduces the same emitted positions");
        var authored = Model.actor_for_id(clip.actor_id)!.get_value("process_shader").As<ActorObjectReference>().embedded!;
        using var uniforms = new Settings { [new StringName("offset")] = 2.0f };
        authored.set_value("uniforms", uniforms);
        float edited = await Seek(.93);
        authored.set_value("uniforms", new Settings());
        float restored = await Seek(.93);
        Check(Math.Abs(edited - late - 2f) < .001f && Math.Abs(restored - late) < .001f,
            $"Editing then clearing a process shader parameter updates already visible paused particles ({late:F2}/{edited:F2}/{restored:F2})");
        using var noise = new ActorObjectData { type_id = "noise_image" };
        noise.set_value("resolution", 0);
        noise.set_value("low_color", Colors.Black);
        noise.set_value("high_color", Colors.Black);
        using var reference = ActorObjectReference.from_object(noise);
        using var mask = new Settings { [new StringName("noise_mask")] = reference };
        authored.set_value("uniforms", mask);
        float masked = await Seek(.93);
        noise.set_value("low_color", Colors.Red);
        noise.set_value("high_color", Colors.Red);
        float regenerated = await Seek(.93);
        Check(Math.Abs(masked - restored) < .001f && Math.Abs(regenerated - masked - 1f) < .001f,
            $"Editing a nested noise sampler updates already visible paused particles ({masked:F2}/{regenerated:F2})");
    }
}
