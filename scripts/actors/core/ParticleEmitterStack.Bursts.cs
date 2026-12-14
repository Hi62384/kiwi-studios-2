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
        for (Emitter? item = emitter; item != null; item = item.Secondary)
        {
            item.Node.Set("seed", item.AuthoredSeed);
            item.LastSeek = double.NaN;
        }
        emitter.Material.Spread = emitter.AuthoredSpread;
        emitter.Material.Direction = emitter.AuthoredDirection;
        emitter.Material.InitialVelocityMin = emitter.AuthoredSpeedMin;
        emitter.Material.InitialVelocityMax = emitter.AuthoredSpeedMax;
        emitter.GraphInheritedVelocity = null;
    }

    private void RemoveBurst(Emitter instance)
    {
        for (Emitter? item = instance; item != null; item = item.Secondary)
        {
            _extraBurstParticles -= item.Node.Get("amount").AsInt32();
            _extraBurstNodes--;
            item.Node.Set("sub_emitter", new NodePath());
            SetEnabled(item, false);
            item.Node.GetParent()?.RemoveChild(item.Node);
            item.Node.QueueFree();
        }
    }

    private static long ChainSignature(Emitter emitter)
    {
        var hash = new HashCode();
        for (Emitter? item = emitter; item != null; item = item.Secondary)
        {
            hash.Add(item.Signature); hash.Add(item.Route); hash.Add(item.Node.GetInstanceId()); hash.Add(item.CustomAppearanceRevision);
        }
        return hash.ToHashCode();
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
                !_cpuGpuTargets.Contains(id) && (emitter.Secondary != null || emitter.Route != null) || !emitter.AuthoredEnabled ||
                ChainSignature(emitter) != _burstPools[id].Signature || _gpuBaseParticles + _extraBurstParticles > MaximumGpuParticles)
                ClearOverlap(id);
        }
    }

    private Emitter? CreateBurst(Emitter authored, string id)
    {
        int nodes = 0, particles = 0;
        for (Emitter? item = authored; item != null; item = item.Secondary)
        {
            int count = item.Node.Get("amount").AsInt32();
            if (count < 1) return null;
            nodes++; particles += count;
        }
        // Reserve capacity for the whole chain before allocating any node.
        if (_extraBurstNodes + nodes > MaximumExtraBurstNodes ||
            _gpuBaseParticles + _extraBurstParticles + particles > MaximumGpuParticles) return null;
        Emitter? root = null, parent = null;
        for (Emitter? item = authored; item != null; item = item.Secondary)
        {
            string member = item == authored ? id : item.Node.GetMeta("kiwi_particle_emitter_id", "").AsString();
            var copy = DuplicateBurstMember(item, member);
            if (copy == null) { if (root != null) RemoveBurst(root); return null; }
            if (root == null) root = copy;
            if (parent != null)
            {
                parent.Secondary = copy;
                copy.IsSecondary = true;
                parent.Node.Set("sub_emitter", parent.Node.GetPathTo(copy.Node));
            }
            parent = copy;
        }
        return root;
    }

    private Emitter? DuplicateBurstMember(Emitter authored, string id)
    {
        int capacity = authored.Node.Get("amount").AsInt32();
        Node node = authored.Node.Duplicate(0);
        if (node == null) return null;
        var material = authored.Material.Duplicate(false) as ParticleProcessMaterial;
        if (material == null) { node.Free(); return null; }
        node.Set("process_material", material);
        var clock = authored.ShaderClock.IndependentCopy();
        if (clock.Active)
        {
            if (node is GpuParticles2D canvas) canvas.Material = clock.Material;
            else if (node is GpuParticles3D spatial) spatial.MaterialOverride = clock.Material;
        }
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
            AuthoredSeed = authored.AuthoredSeed, AuthoredEnabled = authored.AuthoredEnabled, ShaderClock = clock,
            AuthoredLocal = authored.AuthoredLocal, AuthoredColor = authored.AuthoredColor,
            AuthoredOffset = authored.AuthoredOffset, AuthoredDirection = authored.AuthoredDirection,
            AuthoredSpeedMin = authored.AuthoredSpeedMin, AuthoredSpeedMax = authored.AuthoredSpeedMax,
            AuthoredSpread = authored.AuthoredSpread, Route = authored.Route, IsSecondary = authored.IsSecondary,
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
        // All descendants receive independent but repeatable stream seeds.
        for (var child = emitter.Secondary; child != null; child = child.Secondary)
        {
            uint childSeed = unchecked(child.AuthoredSeed ^ (uint)identity * 2654435761u);
            if (child.Node.Get("seed").AsUInt32() == childSeed) continue;
            child.Node.Set("seed", childSeed); emitter.BurstReplay = true; emitter.LastSeek = double.NaN;
        }
        ApplyCue(emitter, localTime, window.Start, window.Amount, window.Position, window.Offset, window.Direction,
            window.ProjectionPoint, window.Tint, FormattableString.Invariant($"{window.Route}/{window.EventId}"), true, canvasWorld, window.InheritedVelocity);
    }

    private static double GpuBurstRetention(Emitter emitter)
    {
        double retention = 0;
        for (Emitter? item = emitter; item != null; item = item.Secondary)
        {
            double life = Math.Max(.05, item.Node.Get("lifetime").AsDouble());
            double trail = item.Node.Get("trail_enabled").AsBool() ? Math.Max(0, item.Node.Get("trail_lifetime").AsDouble()) : 0;
            retention += life * 2 + trail;
        }
        return retention;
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
            ClearOverlap(id); RestoreBurstSeed(emitter);
            for (Emitter? item = emitter; item != null; item = item.Secondary) SetEnabled(item, false);
            return true;
        }
        if (!_burstPools.TryGetValue(id, out var pool))
            _burstPools[id] = pool = new BurstPool { Signature = ChainSignature(emitter) };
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
                Emitter? authored = source;
                for (Emitter? item = emitter; item != null && authored != null; item = item.Secondary, authored = authored.Secondary)
                {
                    if (item.Material.Gravity.IsEqualApprox(authored.Material.Gravity)) continue;
                    item.Material.Gravity = authored.Material.Gravity;
                    emitter.BurstReplay = true;
                    emitter.LastSeek = double.NaN;
                }
            }
        }
    }
}
