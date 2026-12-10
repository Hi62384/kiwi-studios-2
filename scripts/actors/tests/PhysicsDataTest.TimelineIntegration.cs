using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class PhysicsDataTest
{
    private async Task TimelinePhysicsIntegration()
    {
        var editor = new ActorTimelineEditor();
        var view = new SubViewport { Size = new Vector2I(640, 480) };
        AddChild(editor);
        AddChild(view);
        var holder = new Node3D();
        editor.runtime_holder = holder;
        view.AddChild(holder);
        var model = editor.model;
        var physics = Physics(editor);
        string path = $"user://Cloth Rig {ActorData.new_id()}.tres";
        void Sync() => model.EmitSignal(ActorTimeline.SignalName.changed);
        Task Seek(double time) => PhysicsSeek(editor, time, 120000);
        ActorData Add(Vector3 position, Settings? simulation = null, string kind = "basic_shape")
        {
            var actor = AddActor(editor, kind, new Settings { [new StringName("position")] = position });
            model.clip_for_actor_id(actor.id)!.duration = 10;
            if (simulation != null)
            {
                var config = KiwiPhysicsSettings.defaults();
                config.Merge(simulation, true);
                config["enabled"] = true;
                actor.set_value("physics", config);
            }
            Sync();
            return actor;
        }
        void MoveKey(ActorData actor, double time, Vector3 pos) => TransportKey(actor, new[] { "position" }, time, pos);
        ActorClip Clip(ActorData actor) => model.clip_for_actor_id(actor.id)!;
        ActorRuntime Runtime(ActorData actor) => editor._runtime_for_clip(Clip(actor).id)!;
        Settings Data(ActorData actor) => State(editor, actor);
        Transform3D Transform(ActorData actor) => Pose(Data(actor));
        float X(ActorData actor) => Transform(actor).Origin.X;
        Vector3 Velocity(ActorData actor) => Data(actor)["v"].AsVector3();
        void Edit(ActorData actor, string key, Variant value) => KiwiPhysicsSettings.edit(model, actor, key, value);
        try
        {
            var parent = Add(Vector3.Zero, kind: "point_3d");
            MoveKey(parent, 0, Vector3.Zero);
            MoveKey(parent, 2, Vector3.Right * 4);
            var ball = Add(Vector3.Up * 4, new Settings { ["collision"] = false, ["damping"] = 0.0, ["activation"] = 1.0, ["inherit_velocity"] = true });
            ball.parent_id = parent.id;
            editor._recreate_runtimes();
            Sync();
            await Seek(0.5);
            Check(Mathf.IsEqualApprox(Runtime(ball).remote_transform().Origin.X, 1), "A child follows its animated parent before release");
            await Seek(1);
            Check(Mathf.IsEqualApprox(X(ball), 2), "Release initializes in the parent's world coordinate system");
            await Seek(1.5);
            Check(Math.Abs(X(ball) - 3) < 0.005 && Runtime(ball).remote_transform().IsEqualApprox(Transform(ball)),
                "A released child inherits parent velocity once and matches the viewport pose");
            var jiggle = Add(Vector3.Up * 2, new Settings
            {
                ["type"] = 2, ["attachment"] = parent.id, ["gravity"] = 0.0, ["collision"] = false, ["stiffness"] = 20.0, ["position_limit"] = 4.0
            });
            await Seek(0.8);
            Check(X(jiggle) is > 0.1f and < 2.5f && Math.Abs(X(jiggle) - 1.6) > 0.005, "Jiggle has secondary motion behind its moving attachment");
            var clipped = Add(new Vector3(8, 5, 0), new Settings { ["collision"] = false, ["inherit_velocity"] = false, ["damping"] = 0.0 });
            Clip(clipped).start_time = 1;
            Clip(clipped).source_offset = 1;
            Clip(clipped).playback_speed = 2;
            Sync();
            await Seek(1);
            Check(Math.Abs(Transform(clipped).Origin.Y - 0.1) < 0.03, "Source offsets and clip playback speed replay the trimmed history");

            var start = new Vector3(0, 5, 3);
            var driver = Add(start, kind: "point_3d");
            var end = Add(start + Vector3.Right * 2, kind: "point_3d");
            MoveKey(driver, 0, start);
            MoveKey(driver, 1, start + Vector3.Right);
            var rope = Add(start, new Settings
            {
                ["type"] = 5, ["rope_start"] = true, ["attachment"] = driver.id, ["rope_end"] = true, ["end_actor"] = end.id,
                ["rope_length"] = 3.0, ["rope_points"] = 16, ["collision"] = false
            }, "point_3d");
            await Seek(0.7);
            var points = Points(editor, rope);
            Check(points[0].DistanceTo(start + Vector3.Right * 0.7f) < 0.001 && points[^1].DistanceTo(start + Vector3.Right * 2) < 0.001,
                "Rope endpoints follow separate animated actors");
            Check(points[8].Y < 4.95, "Gravity bends the attached rope");
            var impulse = Add(new Vector3(12, 3, 0), new Settings
            {
                ["gravity"] = 0.0, ["damping"] = 0.0, ["collision"] = false, ["inherit_velocity"] = false,
                ["forces"] = new Godot.Collections.Array<Settings> { new() { ["time"] = 0.5, ["impulse"] = Vector3.Right * 2, ["duration"] = 0.0 } }
            });
            await Seek(0.4);
            Check(Mathf.IsZeroApprox(Velocity(impulse).X), "Impulse stays inactive before its key time");
            await Seek(0.75);
            Check(Mathf.IsEqualApprox(Velocity(impulse).X, 2), "Timed impulse changes velocity once");
            await Seek(0.2);
            await Seek(0.75);
            Check(Mathf.IsEqualApprox(Velocity(impulse).X, 2), "Replay does not apply a timed impulse twice");
            string[] enabled = { "physics", "enabled" };
            TransportKey(impulse, enabled, 0, false);
            TransportKey(impulse, enabled, 0.5, true);
            Sync();
            await Seek(0.25);
            Check(!Data(impulse)["initialized"].AsBool(), "Enabled keyframes control solver activation");
            await Seek(0.75);
            Check(Data(impulse)["initialized"].AsBool(), "Keyframed activation starts the solver");
            Node3D Content(ActorData actor) => Runtime(actor).Get("content").As<Node3D>();
            Edit(impulse, "collision_only", true);
            await Seek(0.75);
            Check(!Content(impulse).Visible, "Collision-only actors hide render geometry");
            model.undo();
            await Seek(0.75);
            Check(Content(impulse).Visible, "Undo restores render visibility");

            using var session = new KiwiModelSession();
            var body = session.add("Cylinder", new Settings { ["radius"] = 0.4, ["height"] = 3.0 });
            body.title = "Cloth garment";
            var author = KiwiRigEditor.for_session(session);
            var armature = author.create("Tentacle", 4)!;
            armature.title = "Cloth driver";
            Check(author.bind("Smooth").Length == 0 && ResourceSaver.Save(session.document, path) == Error.Ok, "Native model saves the bound cloth fixture");
            model.create_actor(editor.registry.get_definition("basic_mesh")!, 0, new Settings { [new StringName("mesh_path")] = path });
            await PhysicsFrames(4);
            var garment = model.actors.First(actor => actor.display_name == body.title);
            var rig = model.actors.First(actor => actor.display_name == armature.title);
            Clip(garment).start_time = Clip(rig).start_time = 0;
            string[] bend = { "bone_poses", "1", "rotation" };
            TransportKey(rig, bend, 0, Vector3.Zero);
            TransportKey(rig, bend, 1, Vector3.Back * 50);
            Sync();
            await Seek(1);
            await PhysicsFrames(4);
            var visual = (MeshInstance3D)Content(garment).GetChild(0);
            var skin = visual.Skin;
            var mesh = visual.Mesh;
            if (DisplayServer.GetName() != "headless")
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var baked = visual.BakeMeshFromCurrentSkeletonPose()
                ?? throw new InvalidOperationException("The skinned handoff fixture requires the rendered Godot viewport.");
            var expected = baked.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array().Select(point => visual.GlobalTransform * point).ToArray();
            var geometry = KiwiPhysicsSettings.defaults();
            geometry.Merge(new Settings { ["enabled"] = true, ["type"] = 4, ["activation"] = 1.0, ["collision"] = false, ["particles"] = 64 }, true);
            garment.set_value("physics", geometry);
            Sync();
            await Seek(1);
            var graph = physics.prototypes[garment.id].AsGodotDictionary()["graph"].AsGodotDictionary();
            var binding = graph["bindings"].AsGodotArray()[0].AsGodotDictionary();
            var mapped = binding["surfaces"].AsGodotArray()[0].AsGodotDictionary()["rest"].AsVector3Array();
            Check(expected.Length == mapped.Length && expected.Zip(mapped).Max(pair => pair.First.DistanceTo(pair.Second)) < 0.005, "Cloth starts from the actual skinned pose");
            await Seek(1.3);
            Check(visual.Mesh is ArrayMesh && visual.Skin == null, "Cloth drives the render vertices instead of the skin");
            Edit(garment, "enabled", false);
            await Seek(1.3);
            Check(visual.Mesh == mesh && visual.Skin == skin, "Disabling cloth restores mesh and skin binding");
            // A fracture at a later timeline time uses the actual posed skin,
            // not the actor's bind-pose polygon metadata.
            garment.set_value("physics",new Settings{["enabled"]=true,["gravity"]=0.0,["collision"]=false});
            garment.set_value("destruction_enabled",true);
            var posedCut=KiwiDestructionDefinition.operation(0,1);
            posedCut["direction"]=Vector3.Up;posedCut["impulse"]=0.0;
            KiwiDestructionDefinition.edit(model,garment,new Settings{["posed_cut"]=posedCut});
            await Seek(1.1);
            var posedState=Data(garment);
            Check(Detached(posedState)&&Fragments(posedState).Length>=2,
                $"Posed rig detaches actual native fracture meshes ({posedState.GetValueOrDefault("destruction_error","")})");
            await Seek(.5);
            Check(!Detached(Data(garment))&&visual.Skin==skin,"Rewind restores the original rig binding");
            garment.set_value("destruction_enabled",false);
            garment.set_value("physics",new Settings{["enabled"]=false});
            Sync();
            await Seek(0.8);
            var animatedRoot = ((ActorSkeletonRigRuntime)Runtime(rig)).skeleton!.GetBonePoseRotation(0);
            Edit(rig, "enabled", true);
            Edit(rig, "type", 3);
            string BoneName(int index) => armature.bones[index]["name"].AsString();
            Edit(rig, "bones", new Godot.Collections.Array<string> { BoneName(1), BoneName(2) });
            Edit(rig, "ragdoll", true);
            Edit(rig, "collision", false);
            await Seek(0.8);
            var skeleton = ((ActorSkeletonRigRuntime)Runtime(rig)).skeleton!;
            Settings Bones() => Data(rig)["bones"].AsGodotDictionary();
            using (var selected = Bones())
            {
                var simulatedRootRotation = skeleton.GetBonePoseRotation(0);
                Check(selected.Count == 2 && selected.ContainsKey(BoneName(1)) && selected.ContainsKey(BoneName(2)) &&
                    Math.Abs(simulatedRootRotation.Dot(animatedRoot)) > .99999f,
                    $"Partial ragdoll simulates only checked bones (count {selected.Count}, root alignment {Math.Abs(simulatedRootRotation.Dot(animatedRoot)):F6})");
            }
            var physical = skeleton.GetBonePoseRotation(1);
            Edit(rig, "influence", 0.0);
            await Seek(0.8);
            var animated = ActorAnimation.sampled_value(rig, bend, 0.8, Vector3.Zero).AsVector3();
            Check(skeleton.GetBonePoseRotation(1).IsEqualApprox(Quaternion.FromEuler(animated * Mathf.Pi / 180)) &&
                !physical.IsEqualApprox(skeleton.GetBonePoseRotation(1)), "Zero influence restores the exact animated pose");
            int generation = physics.generation;
            garment.set_value("color", Colors.Red);
            Sync();
            await Seek(0.8);
            Check(physics.generation == generation, "Appearance changes preserve cached simulation");
            Edit(rig, "influence", 1.0);
            Edit(rig, "bones", new Godot.Collections.Array<string>(Enumerable.Range(0, armature.bones.Count).Select(BoneName)));
            await Seek(0.5);
            string root = BoneName(0);
            var rootOffset = armature.bones[0]["position"].AsVector3();
            Check(Pose(Bones()[root].AsGodotDictionary()).Origin.Y < physics.animated_world(rig.id, 0).Origin.Y + rootOffset.Y - 0.5, "Full-body ragdoll can release the root bone");
            Edit(rig, "bone_settings", new Settings { [root] = new Settings { ["enabled"] = false } });
            await Seek(0.5);
            Check(skeleton.GetBonePosePosition(0).IsEqualApprox(rootOffset), "Per-bone override leaves the root under animation control");

            var hinge = Add(new Vector3(15, 3, 0), new Settings
            {
                ["type"] = 2, ["ragdoll"] = true, ["constraint"] = 1, ["axis"] = Vector3.Back, ["body_pivot"] = Vector3.Up * 0.5f,
                ["limit"] = 45.0, ["angular_velocity"] = Vector3.Back * 150, ["collision"] = false
            });
            await Seek(0.6);
            Check((Transform(hinge) * (Vector3.Up * 0.5f)).DistanceTo(new Vector3(15, 3, 0)) < 0.001 &&
                Mathf.RadToDeg(Transform(hinge).Basis.GetRotationQuaternion().GetAngle()) <= 45.01, "Hinge preserves its pivot and angular limit");
            var slider = Add(new Vector3(18, 3, 0), new Settings
            {
                ["type"] = 2, ["ragdoll"] = true, ["constraint"] = 2, ["axis"] = Vector3.Right, ["position_limit"] = 0.5,
                ["gravity"] = 0.0, ["velocity"] = new Vector3(5, 2, 3), ["collision"] = false
            });
            await Seek(0.8);
            var slide = Transform(slider).Origin;
            Check(Math.Abs(slide.Y - 3) < 0.001 && Math.Abs(slide.Z) < 0.001 && slide.X <= 18.501, "Slider confines motion to its axis and limit");
            var distance = Add(new Vector3(21, 3, 0), new Settings
            {
                ["type"] = 2, ["ragdoll"] = true, ["constraint"] = 3, ["distance"] = 1.0, ["velocity"] = Vector3.Right * 3, ["collision"] = false
            });
            await Seek(0.6);
            Check(Math.Abs(Transform(distance).Origin.DistanceTo(new Vector3(21, 3, 0)) - 1) < 0.001, "Distance joint retains its attachment distance");
            var pin = Points(editor, rope)[8];
            KiwiPhysicsSettings.pin(editor, rope, 8, pin);
            await Seek(0.7);
            Check(Points(editor, rope)[8].DistanceTo(pin + Vector3.Right * 0.1f) < 0.005, "Rope point pin follows its animated attachment");
            model.undo();
            await Seek(0.7);
            Check(KiwiPhysicsSettings.authored(rope)["pins"].AsGodotArray().Count == 0, "Point pin creation is undoable");
            // Verify actual contact-area centroids independently of the native
            // engine's choice of representative point.
            var unitBox = Transform3D.Identity;
            var upperBox = new Transform3D(Basis.Identity, Vector3.Up);
            Check(RigidBoxContactPatch.TryCenter(upperBox, Vector3.One, unitBox, Vector3.One, Vector3.Up, out var centeredPatch) &&
                centeredPatch.DistanceTo(Vector3.Up * .5f) < .0001f, "Centered box faces use their common contact centroid");
            var offsetBox = new Transform3D(Basis.Identity, Vector3.Up + Vector3.Right * .6f);
            Check(RigidBoxContactPatch.TryCenter(offsetBox, Vector3.One, unitBox, Vector3.One, Vector3.Up, out var offsetPatch) &&
                offsetPatch.DistanceTo(new Vector3(.3f, .5f, 0)) < .0001f, "Partial box-face overlap retains a genuine off-center lever arm");
            var twistedBox = new Transform3D(new Basis(Vector3.Up, Mathf.Pi / 4), Vector3.Up);
            Check(RigidBoxContactPatch.TryCenter(twistedBox, Vector3.One, unitBox, Vector3.One, Vector3.Up, out var twistedPatch) &&
                twistedPatch.DistanceTo(Vector3.Up * .5f) < .0001f, "Coplanar rotated box faces retain a centered contact patch");
            var edgeBox = new Transform3D(Basis.Identity, Vector3.Up + Vector3.Right);
            var tippedBox = new Transform3D(new Basis(Vector3.Right, .3f), Vector3.Up);
            Check(!RigidBoxContactPatch.TryCenter(edgeBox, Vector3.One, unitBox, Vector3.One, Vector3.Up, out _) &&
                !RigidBoxContactPatch.TryCenter(tippedBox, Vector3.One, unitBox, Vector3.One, Vector3.Up, out _),
                "Edge and tilted contacts retain their native contact points");

            var platform = Add(new Vector3(24, -0.5f, 0), new Settings { ["body_mode"] = 2 });
            MoveKey(platform, 0, new Vector3(24, -0.5f, 0));
            MoveKey(platform, 1, new Vector3(24, 0.5f, 0));
            var carried = Add(new Vector3(24, 1.2f, 0), new Settings { ["gravity"] = 0.0, ["damping"] = 0.0, ["collision"] = true, ["bounce"] = 0.0 });
            await Seek(0.9);
            var rid = ((KiwiPhysicsCollisionWorld)physics.world).bodies[platform.id].AsGodotDictionary()["rid"].AsRid();
            Check(PhysicsServer3D.BodyGetState(rid, PhysicsServer3D.BodyState.Transform).AsTransform3D().IsEqualApprox(Transform(platform)), "Inactive native query collider uses the current timeline transform");
            Check(Transform(carried).Origin.Y > 1.35 && Velocity(carried).Y > 0.2,
                $"Animated platform pushes the body with its surface velocity (body y={Transform(carried).Origin.Y:F4}, vy={Velocity(carried).Y:F4}, platform vy={Velocity(platform).Y:F4})");
            var carriedPose = Transform(carried);
            var carriedVelocity = Velocity(carried);
            using (var carriedState = Data(carried))
                Check(carriedState["w"].AsVector3().Length() < .05f &&
                    carriedPose.Basis.GetRotationQuaternion().AngleTo(Quaternion.Identity) < .03f,
                    "A centered moving platform does not inject artificial spin");
            await Seek(.5);
            await Seek(.9);
            Check(Transform(carried).IsEqualApprox(carriedPose) && Velocity(carried).IsEqualApprox(carriedVelocity),
                "Moving-platform contacts replay deterministically after seeking backward");
        }
        finally
        {
            ResetPhysicsScene(editor);
            editor.QueueFree();
            view.QueueFree();
            await PhysicsFrames(4);
            DirAccess.RemoveAbsolute(path);
        }
    }
}
