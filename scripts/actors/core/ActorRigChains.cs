using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using Bones = Godot.Collections.Array;

internal static class ActorRigChains
{
    internal const string Property = "rig_ik_chains";
    internal static readonly Vector2 InheritFlexion = new(-1, -1);
    internal static string JointFlexionField(int bone) => "joint_flexion_" + bone.ToString(System.Globalization.CultureInfo.InvariantCulture);
    private static readonly string[] ActorLinks = { "target_actor", "pole_actor" };
    internal static string[] Path(string id, string field) => new[] { Property, "rows", id, field };
    internal static Settings Read(ActorData actor)
    {
        Variant value = actor.get_value(Property);
        return value.VariantType == Variant.Type.Dictionary ? value.AsGodotDictionary() : new Settings();
    }
    internal static string[] Order(Settings state) => state.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray();
    internal static Settings Rows(Settings state) => state.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();

    internal static bool HasActorLinks(ActorData actor) => LinkedActors(actor).Any();

    internal static IEnumerable<string> LinkedActors(ActorData actor)
    {
        using var state = Read(actor);
        using var rows = Rows(state);
        foreach (var value in rows.Values)
        {
            if (value.VariantType != Variant.Type.Dictionary) continue;
            using var row = value.AsGodotDictionary();
            foreach (string field in ActorLinks)
            {
                string id = row.GetValueOrDefault(field, "").AsString();
                if (id.Length > 0) yield return id;
            }
        }
    }

    internal static void RemapActorLinks(ActorData actor, Settings ids, bool clearExternal)
    {
        if (!HasActorLinks(actor)) return;
        using var original = Read(actor);
        using var changed = original.Duplicate(true);
        using var rows = Rows(changed);
        foreach (var value in rows.Values)
        {
            if (value.VariantType != Variant.Type.Dictionary) continue;
            using var row = value.AsGodotDictionary();
            foreach (string link in ActorLinks)
            {
                string source = row.GetValueOrDefault(link, "").AsString();
                if (source.Length > 0)
                    row[link] = ids.GetValueOrDefault(source, clearExternal ? "" : source);
            }
        }
        actor.values[new StringName(Property)] = changed;
    }

    internal static void Solve(Skeleton3D skeleton, Bones bones, Settings values, Func<string, Vector3?>? actorPosition = null)
    {
        Solve(bones, values, index => skeleton.GetBoneGlobalPose(index).Origin,
            (tip, length, target, bend, weight, flexion, jointFlexion) =>
            {
                if (length == 2)
                {
                    RigTwoBoneReach.ApplyToSkeleton(skeleton, bones, tip, target, bend, weight, jointFlexion(tip));
                    return;
                }
                if (skeleton.GetBoneCount() < bones.Count || !float.IsFinite(weight) || weight <= 0 ||
                    !RigChainReach.Solve(bones, tip, length, target, bend, skeleton.GetBoneParent,
                        skeleton.GetBoneGlobalPose, skeleton.GetBonePoseScale, out var chain, out var rotations, flexion, jointFlexion)) return;
                var results=new Quaternion[chain.Length];
                for (int i = 0; i < chain.Length; i++)
                {
                    int index = chain[i];
                    using var bone = bones[index].AsGodotDictionary();
                    var blended = skeleton.GetBonePoseRotation(index).Slerp(rotations[i], Math.Min(1, weight));
                    results[i]=RigJointLimits.Clamp(bone, blended);
                    if(!results[i].IsFinite())return;
                }
                for(int i=0;i<chain.Length;i++)skeleton.SetBonePoseRotation(chain[i],results[i]);
            },
            actorPosition);
    }

    internal static void Solve(Bones bones, Settings values, Func<int, Vector3> rootPosition,
        Action<int, int, Vector3, Vector3, float, Vector2, Func<int, Vector2>> apply, Func<string, Vector3?>? actorPosition)
    {
        if (!values.TryGetValue(Property, out var payload) || payload.VariantType != Variant.Type.Dictionary) return;
        using var state = payload.AsGodotDictionary();
        using var rows = Rows(state);
        foreach (string id in Order(state))
        {
            if (!rows.TryGetValue(id, out var entry) || entry.VariantType != Variant.Type.Dictionary) continue;
            using var row = entry.AsGodotDictionary();
            if (!row.GetValueOrDefault("enabled", true).AsBool()) continue;
            int tip = row.GetValueOrDefault("tip", -1).AsInt32();
            int length = Math.Clamp(row.GetValueOrDefault("segments", 2).AsInt32(), 2, RigChainReach.MaximumLength);
            if (!RigTwoBoneReach.CanReach(bones, tip)) continue;
            if (length > 2) length = Math.Min(length, RigChainReach.Available(bones, tip));
            using var end = bones[tip].AsGodotDictionary();
            var target = row.GetValueOrDefault("target", Vector3.Zero).AsVector3();
            var bend = row.GetValueOrDefault("bend", Vector3.Forward).AsVector3();
            string targetActor = row.GetValueOrDefault("target_actor", "").AsString();
            string poleActor = row.GetValueOrDefault("pole_actor", "").AsString();
            if (targetActor.Length > 0 && actorPosition?.Invoke(targetActor) is { } goal) target = goal;
            int parent = length == 2 ? end["parent"].AsInt32() : RigChainReach.Root(bones, tip, length);
            if (parent >= 0 && poleActor.Length > 0 && actorPosition?.Invoke(poleActor) is { } pole)
            {
                Vector3 direction = pole - rootPosition(parent);
                if (!direction.IsZeroApprox()) bend = direction;
            }
            var flexion = row.GetValueOrDefault("flexion", RigTwoBoneReach.FullFlexion).AsVector2();
            Vector2 JointFlexion(int bone)
            {
                var overrideRange = row.GetValueOrDefault(JointFlexionField(bone), InheritFlexion).AsVector2();
                return overrideRange.IsFinite() && overrideRange.X >= 0 && overrideRange.Y >= 0 ? overrideRange : flexion;
            }
            apply(tip, length, target, bend, row.GetValueOrDefault("weight", 1f).AsSingle(), flexion, JointFlexion);
        }
    }

    internal static string Add(ActorTimeline model, ActorData actor, Bones bones, int tip)
    {
        if (!Valid(model, actor) || !RigTwoBoneReach.CanReach(bones, tip)) return "";
        using var original = Read(actor);
        using var changed = original.Duplicate(true);
        using var rows = Rows(changed);
        var order = Order(changed);
        using var math = new RigMath();
        var globals = math.globals(bones, true);
        using var bone = bones[tip].AsGodotDictionary();
        string id = ActorData.new_id();
        using var row = new Settings
        {
            ["name"] = bone.GetValueOrDefault("name", "Chain").AsString(), ["tip"] = tip,
            ["target"] = math.tail(bone, globals[tip]), ["bend"] = Vector3.Forward,
            ["weight"] = 1.0, ["enabled"] = true, ["flexion"] = RigTwoBoneReach.FullFlexion
        };
        rows[id] = row;
        changed["rows"] = rows;
        changed["order"] = order.Append(id).ToArray();
        var tracks = model.animation_snapshot(actor);
        model.replace_animated_dictionary(actor, Property, original, changed, tracks, tracks, "Add IK chain");
        return id;
    }

    internal static void Remove(ActorTimeline model, ActorData actor, string id)
    {
        if (!Valid(model, actor)) return;
        using var original = Read(actor);
        using var changed = original.Duplicate(true);
        using var rows = Rows(changed);
        if (!rows.Remove(id)) return;
        changed["rows"] = rows;
        changed["order"] = Order(changed).Where(entry => entry != id).ToArray();
        var before = model.animation_snapshot(actor);
        var after = new Godot.Collections.Array<ActorAnimationTrack>(before.Where(track =>
            track.path.Length < 4 || track.path[0] != Property || track.path[1] != "rows" || track.path[2] != id));
        model.replace_animated_dictionary(actor, Property, original, changed, before, after, "Remove IK chain");
    }

    internal static void Move(ActorTimeline model, ActorData actor, string id, int direction)
    {
        if (!Valid(model, actor) || direction == 0) return;
        using var original = Read(actor);
        using var changed = original.Duplicate(true);
        var order = Order(changed).ToList();
        int from = order.IndexOf(id), to = from + Math.Sign(direction);
        if (from < 0 || (uint)to >= (uint)order.Count) return;
        (order[from], order[to]) = (order[to], order[from]);
        changed["order"] = order.ToArray();
        var tracks = model.animation_snapshot(actor);
        model.replace_animated_dictionary(actor, Property, original, changed, tracks, tracks, "Reorder IK chain");
    }

    internal static Variant Value(ActorData actor, string id, string field, Variant fallback = default)
    {
        string[] path = Path(id, field);
        var authored = ActorAnimation.value_at_path(actor, path);
        return ActorAnimation.sampled_value(actor, path, double.IsFinite(actor.animation_time) ? actor.animation_time : 0,
            authored.VariantType == Variant.Type.Nil ? fallback : authored);
    }

    internal static void Set(ActorTimeline model, ActorData actor, string id, string field, Variant value)
    {
        if (!Valid(model, actor)) return;
        var path = Path(id, field);
        if (actor.animation_track(path) != null)
        {
            model.commit_animation_value(actor, path, value);
            return;
        }
        using var original = Read(actor);
        using var changed = original.Duplicate(true);
        using var rows = Rows(changed);
        if (!rows.TryGetValue(id, out var entry)) return;
        using var row = entry.AsGodotDictionary();
        if (row.TryGetValue(field, out var previous) && previous.Equals(value)) return;
        row[field] = value;
        var tracks = model.animation_snapshot(actor);
        model.replace_animated_dictionary(actor, Property, original, changed, tracks, tracks, "Edit IK chain");
    }

    private static bool Valid(ActorTimeline model, ActorData actor) =>
        actor.type_id == "skeleton_rig" && model.actor_for_id(actor.id) == actor;
}
