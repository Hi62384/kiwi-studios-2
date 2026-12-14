using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

internal sealed partial class ParticleEmitterStack
{
    private const int MaximumBurstInstances = 5;
    private const int MaximumExtraBurstNodes = 12;
    private const int MaximumGpuParticles = 16384;
    private readonly record struct BurstKey(int Route, double Start, string Event);
    private sealed class BurstPool
    {
        internal long Signature;
        internal readonly Dictionary<BurstKey, Emitter> Instances = new();
    }
    private readonly Dictionary<string, BurstPool> _burstPools = new(StringComparer.Ordinal);
    private readonly List<ParticleCueGraph.WaveWindow> _burstWindows = new();
    private int _gpuBaseParticles, _extraBurstParticles, _extraBurstNodes;

    private static void RestoreBurstSeed(Emitter emitter)
    {
        if (!emitter.OverlapActive) return;
        emitter.OverlapActive = false;
        emitter.BurstReplay = false;
        emitter.BurstIdentity = 0;
        emitter.Node.Set("seed", emitter.AuthoredSeed);
        emitter.LastSeek = double.NaN;
    }

    private void RemoveBurst(Emitter instance)
    {
        _extraBurstParticles -= instance.Node.Get("amount").AsInt32();
        _extraBurstNodes--;
        SetEnabled(instance, false);
        instance.Node.GetParent()?.RemoveChild(instance.Node);
        instance.Node.QueueFree();
    }

    private void ClearOverlap(string id)
    {
        if (!_burstPools.Remove(id, out var pool)) return;
        foreach (var instance in pool.Instances.Values) RemoveBurst(instance);
    }

    private void PrepareOverlapBudget(int baseCount)
    {
        _gpuBaseParticles = baseCount;
        foreach (string id in new List<string>(_burstPools.Keys))
        {
            if (!_emitters.TryGetValue(id, out var emitter) || !emitter.OverlapBursts && !_cpuGpuTargets.Contains(id) || emitter.IsSecondary ||
                emitter.Secondary != null || emitter.Route != null || !emitter.AuthoredEnabled ||
                emitter.Signature != _burstPools[id].Signature || _gpuBaseParticles + _extraBurstParticles > MaximumGpuParticles)
                ClearOverlap(id);
        }
    }

    private Emitter? CreateBurst(Emitter authored, string id)
    {
        int capacity = authored.Node.Get("amount").AsInt32();
        if (capacity < 1 || _extraBurstNodes >= MaximumExtraBurstNodes ||
            _gpuBaseParticles + _extraBurstParticles + capacity > MaximumGpuParticles) return null;
        Node node = authored.Node.Duplicate(0);
        if (node == null) return null;
        var material = authored.Material.Duplicate(false) as ParticleProcessMaterial;
        if (material == null) { node.Free(); return null; }
        node.Set("process_material", material);
        node.Set("visible", false);
        node.Set("emitting", false);
        node.Set("sub_emitter", new NodePath());
        node.RemoveMeta("kiwi_particle_emitter_id");
        node.SetMeta("kiwi_particle_burst_instance", id);
        authored.Node.GetParent().AddChild(node);
        _extraBurstParticles += capacity;
        _extraBurstNodes++;
        return new Emitter(node, material, authored.Seed)
        {
            AuthoredSeed = authored.AuthoredSeed, AuthoredEnabled = authored.AuthoredEnabled,
            AuthoredLocal = authored.AuthoredLocal, AuthoredColor = authored.AuthoredColor,
            AuthoredOffset = authored.AuthoredOffset, AuthoredDirection = authored.AuthoredDirection,
            AuthoredSpeedMin = authored.AuthoredSpeedMin, AuthoredSpeedMax = authored.AuthoredSpeedMax,
            AuthoredAcceleration = authored.AuthoredAcceleration, WindInfluence = authored.WindInfluence,
            Start = authored.Start, End = authored.End, RateRatio = authored.RateRatio,
            AmountRatio = node.Get("amount_ratio").AsSingle(), OverlapActive = true, BurstReplay = true
        };
    }

    private void SetBurst(Emitter emitter, ParticleCueGraph.WaveWindow window, double localTime, bool canvasWorld = false)
    {
        int identity = unchecked((int)GD.Hash(FormattableString.Invariant($"{window.Route}/{window.Start:R}/{window.EventId}")));
        uint seed = unchecked(emitter.AuthoredSeed ^ (uint)identity * 2654435761u);
        if (!emitter.OverlapActive || emitter.BurstIdentity != identity || emitter.Node.Get("seed").AsUInt32() != seed)
        {
            emitter.Node.Set("seed", seed);
            emitter.BurstIdentity = identity;
            emitter.BurstReplay = true;
            emitter.LastSeek = double.NaN;
        }
        emitter.OverlapActive = true;
        ApplyCue(emitter, localTime, window.Start, window.Amount, window.Position, window.Offset, window.Direction,
            window.ProjectionPoint, window.Tint, FormattableString.Invariant($"{window.Route}/{window.EventId}"), true, canvasWorld);
    }

    private static double GpuBurstRetention(Emitter emitter)
    {
        double life = Math.Max(.05, emitter.Node.Get("lifetime").AsDouble());
        double trail = emitter.Node.Get("trail_enabled").AsBool() ? Math.Max(0, emitter.Node.Get("trail_lifetime").AsDouble()) : 0;
        return life * 2 + trail;
    }

    private bool ApplyOverlappingBursts(Emitter emitter, string id, double time,
        Func<ParticleCueGraph.SceneQuery, IReadOnlyList<ParticleCueGraph.SceneCue>>? source)
    {
        if (!emitter.OverlapBursts || emitter.IsSecondary || emitter.Secondary != null || emitter.Route != null ||
            _graph == null || !double.IsFinite(time)) return false;
        double retention = GpuBurstRetention(emitter);
        if (!_graph.TryWaveWindows(id, time - retention, time, emitter.Start, retention, source, _burstWindows)) return false;
        var windows = _burstWindows.Where(window => time >= window.Start && time - window.Start < retention &&
            (emitter.End < 0 || window.Start < emitter.End)).Reverse().Take(MaximumBurstInstances).ToArray();
        return ApplyBurstWindows(emitter, id, time, windows);
    }

    private bool ApplyBurstWindows(Emitter emitter, string id, double time, ParticleCueGraph.WaveWindow[] windows, bool canvasWorld = false)
    {
        if (!emitter.AuthoredEnabled || windows.Length == 0)
        {
            ClearOverlap(id); RestoreBurstSeed(emitter); SetEnabled(emitter, false); return true;
        }
        if (!_burstPools.TryGetValue(id, out var pool))
            _burstPools[id] = pool = new BurstPool { Signature = emitter.Signature };
        var wanted = new HashSet<BurstKey>();
        for (int i = 1; i < windows.Length; i++) wanted.Add(new(windows[i].Route, windows[i].Start, windows[i].EventId));
        foreach (var key in pool.Instances.Keys.ToArray())
        {
            if (wanted.Contains(key)) continue;
            RemoveBurst(pool.Instances[key]); pool.Instances.Remove(key);
        }
        SetBurst(emitter, windows[0], time, canvasWorld);
        for (int i = 1; i < windows.Length; i++)
        {
            var window = windows[i];
            var key = new BurstKey(window.Route, window.Start, window.EventId);
            if (!pool.Instances.TryGetValue(key, out var instance))
            {
                instance = CreateBurst(emitter, id);
                if (instance == null) break;
                pool.Instances[key] = instance;
            }
            SetBurst(instance, window, time, canvasWorld);
        }
        return true;
    }

    private void SyncOverlapWind()
    {
        foreach (var (id, pool) in _burstPools)
        {
            if (!_emitters.TryGetValue(id, out var source)) continue;
            foreach (var emitter in pool.Instances.Values)
            {
                if (emitter.Material.Gravity.IsEqualApprox(source.Material.Gravity)) continue;
                emitter.Material.Gravity = source.Material.Gravity;
                emitter.BurstReplay = true;
                emitter.LastSeek = double.NaN;
            }
        }
    }
}
