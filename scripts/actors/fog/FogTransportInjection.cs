using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class FogTransportOperations
{
    internal sealed class InjectionBuffer
    {
        private readonly Settings _state;
        private readonly float[] _density;
        private float[]? _heat;
        private readonly Vector3[] _velocity;
        private readonly byte[] _solid;
        private readonly double _cellVolume;
        private double _emitted;
        private bool _changed;

        internal InjectionBuffer(Settings state)
        {
            _state = state;
            _density = state["fog_density"].AsFloat32Array();
            var heat = state.GetValueOrDefault("fog_heat", Array.Empty<float>()).AsFloat32Array();
            _heat = heat.Length == _density.Length ? heat : null;
            _velocity = state["fog_velocity"].AsVector3Array();
            _solid = state["fog_solid"].AsByteArray();
            var size = state["fog_size"].AsVector3();
            _cellVolume = (double)size.X * size.Y * size.Z / _density.Length;
            _emitted = Number(state, "fog_emitted");
        }

        internal bool IsOpen(int index) => (uint)index < (uint)_density.Length &&
            (uint)index < (uint)_solid.Length && (uint)index < (uint)_velocity.Length && _solid[index] == 0;

        internal void Add(IReadOnlyList<int> cells, IReadOnlyList<float> weights, double mass, Vector3 speed,
            Vector3[]? varied = null, float temperature = 0)
        {
            if (cells.Count != weights.Count || varied != null && varied.Length != cells.Count ||
                mass <= 0 || !double.IsFinite(mass) || !double.IsFinite(_cellVolume) || _cellVolume <= 0) return;
            double total = 0;
            for (int i = 0; i < cells.Count; i++)
                if (IsOpen(cells[i]) && float.IsFinite(weights[i])) total += Math.Max(0, weights[i]);
            if (total <= 0 || !double.IsFinite(total)) return;
            double accepted = 0;
            temperature = float.IsFinite(temperature) ? Math.Clamp(temperature, 0, 1) : 0;
            if (temperature > 0 && _heat == null) _heat = new float[_density.Length];
            for (int i = 0; i < cells.Count; i++)
            {
                int cell = cells[i];
                if (!IsOpen(cell) || !float.IsFinite(weights[i])) continue;
                double share = mass * Math.Max(0, weights[i]) / total;
                float added = (float)(share / _cellVolume);
                if (!float.IsFinite(added) || added <= 0) continue;
                float next = _density[cell] + added;
                Vector3 inflow = varied == null ? speed : varied[i];
                if (!float.IsFinite(next) || next <= 0 || !inflow.IsFinite()) continue;
                float actualAdded=next-_density[cell];
                if (actualAdded<=0) continue;
                // Interpolate by the true mass fraction, including dilute fog.
                // A fixed denominator artificially damps low-density inflow.
                _velocity[cell] = _velocity[cell].Lerp(inflow, actualAdded / next);
                _density[cell] = next;
                if (_heat != null) _heat[cell] = Math.Clamp(_heat[cell] + actualAdded * temperature, 0, next);
                accepted += actualAdded * _cellVolume;
            }
            _emitted += accepted;
            _changed |= accepted > 0;
        }

        internal void Commit()
        {
            if (!_changed) return;
            _state["fog_density"] = _density;
            if (_heat != null) _state["fog_heat"] = _heat;
            _state["fog_velocity"] = _velocity;
            _state["fog_emitted"] = _emitted;
        }
    }
}
