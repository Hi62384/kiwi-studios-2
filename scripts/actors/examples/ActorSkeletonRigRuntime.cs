using Godot;
using System;
using System.Collections.Generic;
using GArray = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class ActorSkeletonRigRuntime : PointActorRuntime
{
    public Skeleton3D? skeleton { get; set; }
    public RigSkeletonRuntime _pose_runtime { get; set; } = new();
    private readonly ActorSkeletonRigSourceOperations _source_operations=new();
    public static Skeleton3D create_skeleton(GArray bones) => new RigSkeletonRuntime().create_skeleton(bones);
    public override void _Ready()
    {
        base._Ready();
        var values = actor!.values;
        skeleton = create_skeleton(values.GetValueOrDefault(new StringName("rig_bones"), new GArray()).AsGodotArray());
        transform_node!.AddChild(skeleton); AddToGroup("actor_skeleton_rigs");
    }
    public override void refresh_model_binding(string path)
    {
        if(actor==null||!_source_operations.refresh(this,path)||transform_node==null)return;
        var next=create_skeleton(actor.values.GetValueOrDefault(new StringName("rig_bones"),new GArray()).AsGodotArray());
        var previous=skeleton;
        if(previous!=null)
        {
            // QueueFree leaves the old node in the tree until the frame ends.
            // Free its name first so AddChild does not silently rename the new
            // skeleton and change paths used by attached mesh instances.
            next.Name=previous.Name;
            previous.Name=previous.Name+"_Retiring";
            next.Transform=previous.Transform;
            transform_node.AddChild(next);
            previous.QueueFree();
        }
        else transform_node.AddChild(next);
        skeleton=next;
        using var sampled=ActorAnimation.sampled_values(actor,actor.animation_time);
        Pose(sampled);
        foreach(Node runtime in GetTree().GetNodesInGroup("actor_shader_runtimes"))
            if(runtime.Get("actor").As<Resource>()?.Get("type_id").AsString()=="basic_mesh")runtime.Call("_bind_model_skin");
    }
    public override void evaluate_transform(Settings values)
    {
        base.evaluate_transform(values);
        Pose(values);
    }
    internal void ApplyActorGoals(Func<string, Vector3?> worldPosition)
    {
        if (actor == null || skeleton == null || !active || !ActorRigChains.HasActorLinks(actor) ||
            !RigBindingGeometry.ValidTransform(skeleton.GlobalTransform)) return;
        var inverse = skeleton.GlobalTransform.AffineInverse();
        using var values = ActorAnimation.sampled_values(actor, actor.animation_time);
        Pose(values, id => worldPosition(id) is { } world ? inverse * world : null);
    }
    private void Pose(Settings values, Func<string, Vector3?>? goal = null)
    {
        if (skeleton == null || actor == null) return;
        using var bones = actor.values.GetValueOrDefault("rig_bones", new GArray()).AsGodotArray();
        using var poses = values.GetValueOrDefault("bone_poses", new Settings()).AsGodotDictionary();
        _pose_runtime.evaluate_pose(skeleton, bones, poses);
        int tip = values.GetValueOrDefault("ik_tip_bone", -1).AsInt32();
        if (tip >= 0)
            RigTwoBoneReach.ApplyToSkeleton(skeleton, bones, tip,
                values.GetValueOrDefault("ik_target", Vector3.Zero).AsVector3(),
                values.GetValueOrDefault("ik_bend_direction", Vector3.Forward).AsVector3(),
                values.GetValueOrDefault("ik_weight", 1.0).AsSingle());
        ActorRigChains.Solve(skeleton, bones, values, goal);
    }
}
