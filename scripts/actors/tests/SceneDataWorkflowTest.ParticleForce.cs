using Godot;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class SceneDataWorkflowTest
{
    private async Task VerifyParticleForceVolumes()
    {
        if (RenderingServer.GetCurrentRenderingMethod() != "forward_plus") return;
        var viewport = new SubViewport { OwnWorld3D = true, Size = new Vector2I(64, 64), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(viewport);
        try
        {
            var camera = new Camera3D { Position = Vector3.Back * 6 };
            viewport.AddChild(camera);
            camera.MakeCurrent();
            var definition = ActorType("particle_force");
            using var definitions = new ActorDefinitionOperations();
            using var initial = new Settings
            {
                ["position"] = Vector3.Right * 2, ["force_radius"] = 8.0, ["force_strength"] = 18.0, ["force_falloff"] = 0.0
            };
            var actor = (ActorData)definitions.create_actor(definition, initial);
            var force = (ActorRuntime)definitions.create_runtime(definition, actor)!;
            viewport.AddChild(force);
            using var clip = ActorClip.create(actor, 0, 1);
            force.evaluate_clip(clip, .1);

            async Task<Vector3> ParticlePosition(bool affected, Vector3 position = default)
            {
                var particles = new GpuParticles3D
                {
                    Position = position,
                    Amount = 1, Lifetime = 1, OneShot = true, Explosiveness = 1, UseFixedSeed = true, FixedFps = 60,
                    SpeedScale = 0, ProcessMaterial = new ParticleProcessMaterial
                    {
                        Gravity = Vector3.Zero, AttractorInteractionEnabled = affected
                    },
                    DrawPass1 = new SphereMesh { Radius = .05f, Height = .1f }
                };
                viewport.AddChild(particles);
                particles.Restart(true);
                particles.RequestParticlesProcess(.35f);
                await Frames(10);
                var center = particles.CaptureAabb().GetCenter();
                viewport.RemoveChild(particles);
                particles.QueueFree();
                return center;
            }

            float neutral = (await ParticlePosition(false)).X;
            float attracted = (await ParticlePosition(true)).X;
            var strength = new ActorAnimationTrack { path = new[] { "force_strength" } };
            strength.keys.Add(new ActorKeyframe { time = .1, value = 18.0 });
            strength.keys.Add(new ActorKeyframe { time = .8, value = -18.0 });
            actor.animation_tracks.Add(strength);
            force.evaluate_clip(clip, .8);
            float repelled = (await ParticlePosition(true)).X;
            Check(Mathf.Abs(neutral) < .05f && attracted > .2f && repelled < -.2f,
                $"Native 3D particles respond to signed attraction and per-emitter opt-out ({neutral:F2}/{attracted:F2}/{repelled:F2})");

            actor.set_value("force_shape", 3);
            actor.set_value("force_size", new Vector3(4, 6, 8));
            force.evaluate_clip(clip, .1);
            var vortex = force.FindChild("ParticleForce", true, false) as GpuParticlesAttractorVectorField3D;
            bool profile = false;
            if (vortex?.Texture is { } texture)
            {
                var slices = texture.GetData();
                using var middle = slices[slices.Count / 2];
                profile = middle.GetPixel(18, 12).B > .8f && middle.GetPixel(5, 12).B < .2f;
            }
            Check(profile && vortex?.Size == new Vector3(4, 6, 8),
                "The authored vortex uploads opposing tangential directions into a native vector-field volume");
            float positiveSpin = (await ParticlePosition(true, Vector3.Right * 3)).Z;
            actor.set_value("force_angular", -1.0);
            force.evaluate_clip(clip, .1);
            await Frames(2);
            float reversedSample = -1;
            if (vortex?.Texture is { } reversed)
            {
                var slices = reversed.GetData();
                using var middle = slices[slices.Count / 2];
                reversedSample = middle.GetPixel(18, 12).B;
            }
            float negativeSpin = (await ParticlePosition(true, Vector3.Right * 3)).Z;
            Check(positiveSpin > .2f && negativeSpin < -.2f && reversedSample is >= 0 and < .2f,
                $"The GPU follows opposite tangential directions when the vortex spin reverses ({positiveSpin:F2}/{negativeSpin:F2}, sample {reversedSample:F2})");
            force.evaluate_clip(clip, 1.1);
            Check(vortex?.IsVisibleInTree() == false, "The force volume is disabled when its timeline clip ends");
        }
        finally { viewport.QueueFree(); }
    }

    private async Task VerifyParticleCollisions2D()
    {
        if (DisplayServer.GetName() == "headless") return;
        var viewport = new SubViewport { Size = new Vector2I(256, 256), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(viewport);
        try
        {
            var definition = ActorType("basic_shape_2d");
            using var definitions = new ActorDefinitionOperations();
            using var values = new Settings { ["size"] = new Vector2(100, 12), ["particle_collider"] = true };
            var actor = (ActorData)definitions.create_actor(definition, values);
            var shape = (ActorUIRuntime)definitions.create_runtime(definition, actor)!;
            viewport.AddChild(shape);
            using var clip = ActorClip.create(actor, 0, 1);
            shape.evaluate_clip(clip, .1);
            var collider = shape.FindChild("ParticleCollider", true, false) as LightOccluder2D;
            if (!ParticleEmitterStack.SupportsCanvasCollision)
            {
                var particles = (ActorRuntime)definitions.create_runtime(ActorType("particles_2d"), ActorType("particles_2d").create_actor())!;
                viewport.AddChild(particles);
                using var row = ParticleEmitterStack.NewEmitter(true, "Collision");
                row["collision"] = 2;
                using var rows = new Settings { ["one"] = row };
                using var stack = new Settings { ["order"] = new[] { "one" }, ["rows"] = rows };
                using var settings = new Settings { [ParticleEmitterStack.Property] = stack };
                var runtime = new ParticleEmitterStack(particles);
                runtime.Update(settings, .25);
                var emitter = particles.FindChildren("*", "GPUParticles2D", true, false);
                bool fallback = false;
                foreach (Node item in emitter)
                    if (item.HasMeta(ParticleEmitterStack.ExportMarker))
                        fallback = ((GpuParticles2D)item).ProcessMaterial is ParticleProcessMaterial
                        { CollisionMode: ParticleProcessMaterial.CollisionModeEnum.Disabled };
                Check(collider == null && fallback, "Compatibility preserves the authored setting and plays the emitter with shape collision disabled");
                return;
            }
            Check(collider is { SdfCollision: true, OccluderLightMask: 0, Occluder.Polygon.Length: 4 }
                && collider.IsVisibleInTree(), "A 2D shape actor creates a native particle collider from its visible outline");
            if (collider == null) return;
            using var sprite = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
            sprite.Fill(Colors.Magenta);
            using var texture = ImageTexture.CreateFromImage(sprite);
            Node canvas = shape.anchor.GetParent();

            async Task<float> ParticlePosition(ParticleProcessMaterial.CollisionModeEnum mode)
            {
                var particles = new GpuParticles2D
                {
                    Position = collider.GlobalPosition - Vector2.Down * 20,
                    Amount = 1, Lifetime = 1, OneShot = true, Explosiveness = 1, UseFixedSeed = true, FixedFps = 60,
                    Texture = texture, ZIndex = 10, SpeedScale = 0, CollisionBaseSize = 1, ProcessMaterial = new ParticleProcessMaterial
                    {
                        ParticleFlagDisableZ = true, Direction = Vector3.Up, Spread = 0, Gravity = Vector3.Zero,
                        InitialVelocityMin = 80, InitialVelocityMax = 80, CollisionMode = mode, CollisionBounce = 0
                    }
                };
                canvas.AddChild(particles);
                // Canvas rendering attaches the viewport's distance field to each GPU emitter.
                for (int frame = 0; frame < 4; frame++)
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                particles.Restart(true);
                particles.RequestParticlesProcess(.45f);
                await Frames(8);
                using var rendered = viewport.GetTexture().GetImage();
                int count = 0;
                double sum = 0;
                for (int y = 0; y < rendered.GetHeight(); y++)
                for (int x = 0; x < rendered.GetWidth(); x++)
                {
                    Color pixel = rendered.GetPixel(x, y);
                    if (pixel.R < .8f || pixel.B < .8f || pixel.G > .2f) continue;
                    count++;
                    sum += y + .5;
                }
                float offset = count > 0 ? (float)(sum / count) - collider.GlobalPosition.Y : float.NaN;
                canvas.RemoveChild(particles);
                particles.QueueFree();
                return offset;
            }

            float free = await ParticlePosition(ParticleProcessMaterial.CollisionModeEnum.Disabled);
            float blocked = await ParticlePosition(ParticleProcessMaterial.CollisionModeEnum.Rigid);
            Check(free > 2 && blocked < -2 && blocked > -16,
                $"Native 2D particles stop on the visible shape only when SDF collision is enabled ({free:F2}/{blocked:F2})");
            float hidden = await ParticlePosition(ParticleProcessMaterial.CollisionModeEnum.HideOnContact);
            shape.evaluate_clip(clip, 1.1);
            float unblocked = await ParticlePosition(ParticleProcessMaterial.CollisionModeEnum.HideOnContact);
            Check(free > 2 && float.IsNaN(hidden) && unblocked > 2,
                $"Hide on contact only removes a particle that meets the active shape ({free:F2}/{hidden:F2}/{unblocked:F2})");
            Check(!collider.IsVisibleInTree(), "A 2D particle collider switches off outside its actor clip");
        }
        finally { viewport.QueueFree(); }
    }

    private async Task VerifyNativeSubEmitters()
    {
        if (DisplayServer.GetName() == "headless") return;
        int previousFrameLimit = Engine.MaxFps;
        var viewport = new SubViewport { OwnWorld3D = true, Size = new Vector2I(128, 128), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(viewport);
        try
        {
            var camera = new Camera3D { Position = Vector3.Back * 6 };
            viewport.AddChild(camera);
            camera.MakeCurrent();
            using var parent = ParticleEmitterStack.NewEmitter(false, "Parent");
            parent["offset"] = Vector3.Left;
            parent["amount"] = 2;
            parent["velocity"] = 0.0;
            parent["gravity"] = Vector3.Zero;
            using var child = ParticleEmitterStack.NewEmitter(false, "Child");
            child["offset"] = Vector3.Right * 2;
            child["amount"] = 32;
            child["velocity"] = 0.0;
            child["gravity"] = Vector3.Zero;
            using var grandchild = ParticleEmitterStack.NewEmitter(false, "Grandchild");
            grandchild["offset"] = Vector3.Right * 3;
            grandchild["velocity"] = 0.0;
            grandchild["gravity"] = Vector3.Zero;
            using var rows = new Settings { ["parent"] = parent, ["child"] = child, ["grandchild"] = grandchild };
            using var route = new Settings
            {
                ["kind"] = ParticleCueGraph.NativeSubEmitterKind, ["source_emitter"] = "parent",
                ["emitter"] = "child", ["trigger"] = 4, ["count"] = 2
            };
            using var next = new Settings
            {
                ["kind"] = ParticleCueGraph.NativeSubEmitterKind, ["source_emitter"] = "child",
                ["emitter"] = "grandchild", ["trigger"] = 4
            };
            using var cycle = new Settings
            {
                ["kind"] = ParticleCueGraph.NativeSubEmitterKind, ["source_emitter"] = "grandchild",
                ["emitter"] = "parent", ["trigger"] = 4
            };
            using var nodes = new Settings { ["first"] = route, ["second"] = next, ["third"] = cycle };
            using var graph = new Settings { ["nodes"] = nodes };
            using var stack = new Settings { ["order"] = new[] { "parent", "child", "grandchild" }, ["rows"] = rows, ["graph"] = graph, ["base_enabled"] = false };
            using var values = new Settings { [ParticleEmitterStack.Property] = stack };
            using var definitions = new ActorDefinitionOperations();
            var definition = ActorType("particles_3d");
            var actor = (ActorData)definitions.create_actor(definition, values);
            var runtime = (ActorRuntime)definitions.create_runtime(definition, actor)!;
            viewport.AddChild(runtime);
            using var clip = ActorClip.create(actor, 0, 4);
            runtime.evaluate_clip(clip, 0);
            var emitters = runtime.FindChildren("*", "GPUParticles3D", true, false);
            GpuParticles3D? source = null;
            GpuParticles3D? target = null;
            GpuParticles3D? final = null;
            foreach (var item in emitters)
            {
                if (item.GetMeta("kiwi_particle_emitter_id", "").AsString() == "parent") source = item as GpuParticles3D;
                if (item.GetMeta("kiwi_particle_emitter_id", "").AsString() == "child") target = item as GpuParticles3D;
                if (item.GetMeta("kiwi_particle_emitter_id", "").AsString() == "grandchild") final = item as GpuParticles3D;
            }
            if (source == null || target == null || final == null) { Check(false, "The graph's emitter nodes are available"); return; }
            if (ParticleCueGraph.SupportsSubEmitters)
            {
                Engine.MaxFps = 24;
                Check(source.GetNodeOrNull(source.SubEmitter) == target && !source.LocalCoords && !target.LocalCoords &&
                    source.ProcessMaterial is ParticleProcessMaterial { SubEmitterAmountAtStart: 2 } && !target.Emitting &&
                    target.GetNodeOrNull(target.SubEmitter) == final && !final.Emitting && final.SubEmitter.IsEmpty &&
                    source.FixedFps == 0 && target.FixedFps == 0 && final.FixedFps == 60,
                    "The native graph chains secondary emitters in world coordinates and rejects a loop");
                float offset = 0, finalOffset = 0;
                for (int attempt = 0; attempt < 18 && (offset >= -2.5f || finalOffset >= -3.5f); attempt++)
                {
                    await Frames(8);
                    offset = target.CaptureAabb().GetCenter().X;
                    finalOffset = final.CaptureAabb().GetCenter().X;
                }
                Check(offset < -2.5f && finalOffset < -3.5f && !target.Emitting && !final.Emitting,
                    $"Both secondary emitters spawn at the parent particle during low-FPS GPU playback ({offset:F2}/{finalOffset:F2})");
                runtime.ParticleEmitters!.Seek(0, false);
                await Frames(8);
                Check(!target.Emitting && !final.Emitting && !target.Visible && !final.Visible,
                    "Rewinding to the start hides secondary particles left by earlier playback");
            }
            else Check(source.SubEmitter.IsEmpty && target.SubEmitter.IsEmpty && final.SubEmitter.IsEmpty &&
                source.Emitting && target.Emitting && final.Emitting && source.LocalCoords && target.LocalCoords && final.LocalCoords,
                "Compatibility keeps independent authored emission when GPU-only secondary routing is unavailable");
            stack.Remove("graph");
            runtime.ParticleEmitters!.Update(values, .6);
            Check(source.SubEmitter.IsEmpty && source.LocalCoords && target.LocalCoords && target.Emitting && source.FixedFps == 60,
                "Removing the link restores independent emission and the authored coordinate spaces");
        }
        finally { Engine.MaxFps = previousFrameLimit; viewport.QueueFree(); }
    }
}
