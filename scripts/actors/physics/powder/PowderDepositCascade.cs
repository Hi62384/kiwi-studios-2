using System;
using System.Collections.Generic;
using Godot;
using GArray = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

public partial class PowderTransportOperations
{
    private static void ReleaseUnsupportedStack(KiwiTimelinePhysics controller, GArray batches)
    {
        var attached = new Dictionary<(string Actor, int Grain), (State State, int Slot, bool Moving)>();
        foreach (var item in batches)
        {
            var batch = item.AsGodotDictionary();
            var data = batch["state"].AsGodotDictionary();
            if (Get(data, "powder_deposits", new Settings()).AsGodotDictionary().Count == 0) continue;
            var state = new State(data);
            string actor = batch["id"].AsString();
            bool moving = batch["moving"].AsBool();
            for (int i = 0; i < Math.Min(state.Ids.Length, state.Phase.Length); i++)
                if (state.Phase[i] == 1) attached[(actor, state.Ids[i])] = (state, i, moving);
        }
        var children = new Dictionary<(string Actor, int Grain), List<(string Actor, int Grain)>>();
        var pending = new Queue<(string Actor, int Grain)>();
        var outside = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        foreach (var (key, value) in attached)
        {
            if (!value.Moving || !value.State.Deposits.TryGetValue(key.Grain, out var stored)) continue;
            var deposit = stored.AsGodotDictionary();
            string owner = Get(deposit, "powder_support_actor", "").AsString();
            if (owner.Length == 0) continue;
            var parent = (Actor: owner, Grain: Get(deposit, "powder_support_id", -1).AsInt32());
            if (!children.TryGetValue(parent, out var dependents)) children[parent] = dependents = new();
            dependents.Add(key);
            if (!attached.ContainsKey(parent) && !PowderSupportValid(controller, deposit, outside)) pending.Enqueue(key);
        }
        var changed = new HashSet<State>();
        while (pending.Count > 0)
        {
            var key = pending.Dequeue();
            if (!attached.Remove(key, out var value) || !value.Moving) continue;
            value.State.Release(value.Slot, value.State.Velocities[value.Slot]);
            changed.Add(value.State);
            if (children.TryGetValue(key, out var dependents))
                foreach (var child in dependents) pending.Enqueue(child);
        }
        foreach (var state in changed) state.Commit();
    }
}
