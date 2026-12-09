using Godot;
using System;

public partial class RigArmatureEditsTest : Node
{
    public override void _Ready()
    {
        try
        {
            using(var mirroredSkeleton=new Skeleton3D())
            using(var mirroredBones=new Godot.Collections.Array{new Godot.Collections.Dictionary(),
                new Godot.Collections.Dictionary{["driver_enabled"]=true,["driver_source"]=0}})
            {
                mirroredSkeleton.AddBone("source");mirroredSkeleton.AddBone("target");
                var sourceRotation=Quaternion.FromEuler(new Vector3(Mathf.Pi/4,0,0));
                mirroredSkeleton.SetBonePoseRotation(0,sourceRotation);
                mirroredSkeleton.SetBonePoseScale(0,new Vector3(-1,1,1));
                mirroredSkeleton.SetBonePoseScale(1,new Vector3(-1,1,1));
                RigSkeletonRuntime.EvaluateDrivers(mirroredSkeleton,mirroredBones);
                var expected=Quaternion.FromEuler(new Vector3(Mathf.DegToRad(67.5f),0,0));
                if(Math.Abs(sourceRotation.Dot(mirroredSkeleton.GetBonePoseRotation(0)))<.9999||
                    Math.Abs(expected.Dot(mirroredSkeleton.GetBonePoseRotation(1)))<.9999||
                    mirroredSkeleton.GetBonePoseScale(1)!=new Vector3(-1,1,1))
                    throw new Exception("Drivers must preserve undriven rotations and evaluate mirrored bones using their authored scales.");
            }
            using(var authoredPose=new Godot.Collections.Dictionary{["position"]=new Vector3(1,2,3)})
            using(var sparsePose=new Godot.Collections.Dictionary{["rotation"]=Vector3.One})
                if(RigSkeletonRuntime.PoseChannel(sparsePose,authoredPose,"position",Vector3.Zero)!=new Vector3(1,2,3))
                    throw new Exception("Sparse animation must retain the authored bone position in rendering and physics.");
            using(var drivenRig=new KiwiModelComponent())
            using(var math=new RigMath())
            {
                math.add_bone(drivenRig,Vector3.Zero,Vector3.Up,-1,"source");
                math.add_bone(drivenRig,Vector3.Right,Vector3.Right+Vector3.Up,-1,"target");
                drivenRig.bones[0]["rotation"]=new Vector3(45,0,0);
                drivenRig.bones[0]["scale"]=new Vector3(-1,1,1);
                drivenRig.bones[1]["scale"]=new Vector3(-1,1,1);
                drivenRig.bones[1]["driver_enabled"]=true;drivenRig.bones[1]["driver_source"]=0;
                using var drivenBones=(Godot.Collections.Array)drivenRig.bones;
                using var rigRuntime=new RigSkeletonRuntime();
                using var sceneSkeleton=rigRuntime.create_skeleton(drivenBones);
                var editorPose=math.globals(drivenBones,true)[1];
                var sceneBasis=new Basis(sceneSkeleton.GetBonePoseRotation(1))*Basis.FromScale(sceneSkeleton.GetBonePoseScale(1));
                if(!editorPose.Basis.IsEqualApprox(sceneBasis))
                    throw new Exception("Rig editor and scene playback must agree on mirrored bone drivers.");
            }
            var tinyTransform=new Transform3D(Basis.FromScale(Vector3.One*.001f),Vector3.Zero);
            var singularTransform=new Transform3D(Basis.FromScale(new Vector3(.001f,0,.001f)),Vector3.Zero);
            if(!RigBindingGeometry.ValidTransform(tinyTransform)||RigBindingGeometry.ValidTransform(singularTransform))
                throw new Exception("Rig transform validation must accept uniform small scales and reject singular transforms.");
            if(!RigMath.OnMirrorPlane(Vector3.Zero,new Vector3(0,1e-20f,0),0,0)||
                RigMath.OnMirrorPlane(new Vector3(1e-20f,0,0),new Vector3(1e-20f,1e-20f,0),0,0)||
                RigMath.OnMirrorPlane(Vector3.Zero,Vector3.Up,3,0))
                throw new Exception("Mirror-plane detection must distinguish centered and off-center bones at small scales.");
            using (var rigMath = new RigMath())
            {
                if (rigMath.frame(Vector3.Zero, Vector3.Right * 1e-25f, 0).Basis.Y.Dot(Vector3.Right) < .999f)
                    throw new Exception("Very short bone directions must not underflow to the default axis.");
                using (var miniatureRig = new KiwiModelComponent())
                {
                    int created = rigMath.add_bone(miniatureRig, Vector3.Zero, Vector3.Right * 1e-25f, -1, "Tiny");
                    if (created != 0 || Math.Abs(miniatureRig.bones[0]["length"].AsDouble() / 1e-25 - 1) > .001)
                        throw new Exception("Creating a short bone must preserve its intended length.");
                }
                var smallBones = new Godot.Collections.Array { new Godot.Collections.Dictionary
                    { ["id"] = "small", ["name"] = "Small", ["parent"] = -1, ["rest"] = tinyTransform,
                      ["position"] = Vector3.Zero, ["rotation"] = Vector3.Zero, ["scale"] = Vector3.One } };
                if (Array.Exists(rigMath.validate(smallBones), error => error.Contains("rest transform", StringComparison.Ordinal)))
                    throw new Exception("Rig validation must accept a small but invertible bone rest transform.");
                using var hierarchy = new KiwiModelComponent();
                hierarchy.bones.Add(new Godot.Collections.Dictionary { ["parent"] = 3 });
                hierarchy.bones.Add(new Godot.Collections.Dictionary { ["parent"] = 0 });
                hierarchy.bones.Add(new Godot.Collections.Dictionary { ["parent"] = 0 });
                hierarchy.bones.Add(new Godot.Collections.Dictionary { ["parent"] = 1 });
                if (!System.Linq.Enumerable.SequenceEqual(rigMath.descendants(hierarchy, 0), new[] { 0, 1, 2, 3 }))
                    throw new Exception("Rig descendants must preserve breadth-first order and terminate on cyclic data.");
            }
            var driven = new Godot.Collections.Dictionary { ["driver_enabled"] = true, ["driver_source"] = 7 };
            var driverBones = new Godot.Collections.Array { new Godot.Collections.Dictionary(), driven };
            var driverPoses = new[] { new Transform3D(Basis.FromEuler(new Vector3(Mathf.Pi / 2, 0, 0)), Vector3.Zero), Transform3D.Identity };
            RigJointLimits.EvaluateDrivers(driverBones, driverPoses);
            if (!driverPoses[1].IsEqualApprox(Transform3D.Identity))
                throw new Exception("An invalid explicit driver must not animate an unrelated bone.");
            using (var tinySession=new KiwiModelSession())
            using (var tinyEditor=KiwiRigEditor.for_session(tinySession))
            {
                var tinyRig=tinyEditor.empty_rig()!;
                tinyEditor.symmetry=true;tinyEditor.symmetry_axis=0;
                tinyEditor.add(new Vector3(.00001f,0,0),new Vector3(.00001f,.00002f,0),-1);
                if(tinyRig.bones.Count!=2)
                    throw new Exception("Symmetric drawing must mirror off-center bones on small rigs.");
            }
            driven["driver_source"] = -2;
            RigJointLimits.EvaluateDrivers(driverBones, driverPoses);
            if (!driverPoses[1].IsEqualApprox(Transform3D.Identity))
                throw new Exception("Only -1 may select an automatic driver source.");
            driven["driver_source"] = -1;
            RigJointLimits.EvaluateDrivers(driverBones, driverPoses);
            if (driverPoses[1].IsEqualApprox(Transform3D.Identity))
                throw new Exception("An automatic driver must still resolve a valid other bone.");
            var chain = new Godot.Collections.Array();
            for (int i = 0; i < 3; i++) chain.Add(new Godot.Collections.Dictionary { ["driver_enabled"] = true, ["driver_source"] = i + 1 });
            chain.Add(new Godot.Collections.Dictionary());
            var chainPoses = new[] { Transform3D.Identity, Transform3D.Identity, Transform3D.Identity,
                new Transform3D(Basis.FromEuler(new Vector3(Mathf.Pi / 2, 0, 0)), Vector3.Zero) };
            RigJointLimits.EvaluateDrivers(chain, chainPoses);
            if (chainPoses[0].IsEqualApprox(Transform3D.Identity) || chainPoses[1].IsEqualApprox(Transform3D.Identity) ||
                chainPoses[2].IsEqualApprox(Transform3D.Identity))
                throw new Exception("Reverse-ordered drivers must evaluate their source dependencies first.");
            chain[1].AsGodotDictionary()["driver_source"] = 0;
            chainPoses = new[] { Transform3D.Identity, Transform3D.Identity, Transform3D.Identity, Transform3D.Identity };
            RigJointLimits.EvaluateDrivers(chain, chainPoses);
            if (!chainPoses[0].IsEqualApprox(Transform3D.Identity) || !chainPoses[1].IsEqualApprox(Transform3D.Identity))
                throw new Exception("Cyclic mechanical drivers must leave their authored poses unchanged.");
            using var session = new KiwiModelSession();
            var component = session.Call("add", "Cylinder", new Godot.Collections.Dictionary { ["height"] = 4.0, ["radius"] = .3 }).As<Resource>();
            using var editor = KiwiRigEditor.for_session(session);
            var rig = editor.Call("create", "Tentacle", 4).As<Resource>(); string rigId = rig.Get("id").AsString(), componentId = component.Get("id").AsString();
            using (var copy = rig.Call("copy_component", false).As<Resource>())
            using (var math = new RigMath())
            {
                using var bones = copy.Get("bones").AsGodotArray();
                using var root = bones[0].AsGodotDictionary();
                using var tip = bones[3].AsGodotDictionary();
                root["rotation"] = new Vector3(12.34567f, -23.45678f, 34.56789f);
                var originalRotation = root["rotation"].AsVector3();
                var originalRest = root["rest"].AsTransform3D();
                var world = math.globals(bones, false);
                math.move_joint(copy, 3, true, math.tail(tip, world[3]) + Vector3.Right * .1f, false);
                if (root["rotation"].AsVector3() != originalRotation || root["rest"].AsTransform3D() != originalRest)
                    throw new Exception("Editing a distant joint must not rewrite an unrelated bone's rest or pose.");
                var invalidRest = new Transform3D(Basis.FromScale(new Vector3(0, 1, 1)), Vector3.Zero);
                tip["rest"] = invalidRest; tip["connected"] = true;
                var beforeRoll = tip["roll"].AsDouble();
                math.move_joint(copy, 3, false, Vector3.Right, false);
                if (!tip["connected"].AsBool() || tip["rest"].AsTransform3D() != invalidRest || tip["roll"].AsDouble() != beforeRoll)
                    throw new Exception("A joint edit on an invalid rest transform must not partially alter the rig.");
            }
            if (editor.Call("bind", "Smooth", 4).AsString().Length > 0) throw new Exception("Rig fixture could not bind.");
            Resource Find(string id) => session.Get("document").As<Resource>().Call("component", id).As<Resource>();
            Vector3[] Points() => Find(componentId).Get("binding").As<Resource>().Call("deformed_points", Find(rigId), 0).AsVector3Array();
            Vector3[] before = Points(); editor.Set("selected_bone", 0); editor.Call("insert_joint");
            var insertedRig = Find(rigId); var binding = Find(componentId).Get("binding").As<Resource>(); var after = Points();
            if (insertedRig.Get("bones").AsGodotArray().Count != 5 || binding.Call("validate", insertedRig).AsStringArray().Length != 0 || before.Length != after.Length) throw new Exception("Joint insertion lost the rig or valid mesh binding.");
            for (int i = 0; i < before.Length; i++) if (before[i].DistanceTo(after[i]) > .0001) throw new Exception("Joint insertion changed the neutral mesh shape.");
            session.Call("undo"); if (Find(rigId).Get("bones").AsGodotArray().Count != 4) throw new Exception("Joint insertion did not undo as one action.");
            session.Call("redo"); if (Find(rigId).Get("bones").AsGodotArray().Count != 5) throw new Exception("Joint insertion did not redo.");
            editor.Set("selected_bone", 4); editor.Call("delete_bone");
            if (Find(rigId).Get("bones").AsGodotArray().Count != 4 || Find(componentId).Get("binding").As<Resource>().Call("validate", Find(rigId)).AsStringArray().Length != 0) throw new Exception("Deleting the inserted joint left invalid bone mappings.");
            GD.Print("PASS native joint insertion preserves neutral geometry and bindings, undo/redo is atomic, and deleting the joint restores valid mappings");
            var region = new Godot.Collections.Dictionary { ["vertex"] = new Godot.Collections.Dictionary { ["id"] = componentId,["surface"] = 0,["vertex"] = 0 } };
            editor.Set("selected_bone",2); var nativeEditor=editor.Get("_native").As<RigEditor>();
            long beforeRegion=Find(componentId).Get("binding").As<Resource>().Call("signature").AsInt64(); nativeEditor.fill_region(region,.37);
            long afterRegion=Find(componentId).Get("binding").As<Resource>().Call("signature").AsInt64();
            if(beforeRegion==afterRegion) throw new Exception("Region assignment did not alter weights.");
            session.Call("undo"); if(Find(componentId).Get("binding").As<Resource>().Call("signature").AsInt64()!=beforeRegion) throw new Exception("Region assignment did not undo exactly.");
            session.Call("redo"); if(Find(componentId).Get("binding").As<Resource>().Call("signature").AsInt64()!=afterRegion) throw new Exception("Region assignment did not redo exactly.");
            GD.Print("PASS native selected-region weight assignment changes weights and supports exact undo/redo");
            long beforeCleanup = Find(componentId).Get("binding").As<Resource>().Call("signature").AsInt64(); editor.Set("selected_bone", 0);
            if (editor.Call("cleanup", "Clear influence").AsString().Length > 0) throw new Exception("Cleanup fixture did not change weights.");
            long afterCleanup = Find(componentId).Get("binding").As<Resource>().Call("signature").AsInt64();
            if (beforeCleanup == afterCleanup) throw new Exception("Cleanup did not alter the weight data.");
            editor.Dispose(); session.Call("undo");
            if (Find(componentId).Get("binding").As<Resource>().Call("signature").AsInt64() != beforeCleanup) throw new Exception("Native cleanup callback failed undo after the editor closed.");
            session.Call("redo");
            if (Find(componentId).Get("binding").As<Resource>().Call("signature").AsInt64() != afterCleanup) throw new Exception("Native cleanup callback failed redo after the editor closed.");
            GD.Print("PASS native cleanup history restores exact weights after the editor closes");
            using var reopenedEditor = KiwiRigEditor.for_session(session);
            using var oversized = new ArrayMesh(); var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max); arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[RigWeighting.MaxVertices + 2];
            oversized.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays); var target = Find(componentId); target.Set("binding", default(Variant)); target.Set("skin_mesh", oversized);
            long revision = session.Get("revision").AsInt64(); string refused = reopenedEditor.Call("bind", "Smooth", 4).AsString();
            if (!refused.StartsWith("Weighting limit:", StringComparison.Ordinal) || session.Get("revision").AsInt64() != revision || target.Get("binding").As<Resource>() != null || target.Get("skin_mesh").As<Mesh>().GetInstanceId() != oversized.GetInstanceId()) throw new Exception("Weighting budget refusal changed the source or history.");
            GD.Print("PASS native weighting budget refusal preserves the source mesh and undo history"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
