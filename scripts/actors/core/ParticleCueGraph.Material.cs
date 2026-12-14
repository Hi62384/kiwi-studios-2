using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

internal sealed partial class ParticleCueGraph
{
    internal static readonly string[] MaterialFamilies =
        { "Any recorded material", "Glass / ceramic", "Metal", "Wood", "Stone / concrete / dirt" };

    // Store the material resolved at the original event, rather than sampling
    // the actor's current material during rewind or after a material edit.
    // A legacy record may have only an ID or surface, and an unsupported
    // provider may have no material metadata at all.
    internal readonly record struct SceneMaterial(string Id, string Name, int Family, int Surface)
    {
        internal bool Known => Id.Length > 0 || Name.Length > 0 || Family > 0 || Surface >= 0;

        internal static SceneMaterial? FromRecord(Settings record)
        {
            static string Text(Settings row, string key)
            {
                var raw = row.GetValueOrDefault(key, "");
                return raw.VariantType is Variant.Type.String or Variant.Type.StringName ? raw.AsString() : "";
            }
            static int Integer(Settings row, string key, int fallback)
            {
                var raw = row.GetValueOrDefault(key, fallback);
                if (raw.VariantType != Variant.Type.Int) return fallback;
                long value = raw.AsInt64();
                return value >= int.MinValue && value <= int.MaxValue ? (int)value : fallback;
            }
            int family = Integer(record, "material_family", 0);
            var info = new SceneMaterial(Text(record, "material_id"), Text(record, "material_name"),
                family is >= 1 and <= 4 ? family : 0,
                Math.Max(-1, Integer(record, "material_surface", -1)));
            return info.Known ? info : null;
        }

        internal double Read(int metric) => metric switch
        {
            0 when Family > 0 => Family,
            1 when Surface >= 0 => Surface,
            _ => double.NaN
        };
    }

    internal readonly record struct MaterialFilter(string Id, string Name, int Family, int Surface)
    {
        internal bool Valid => Id.Length <= 256 && Name.Length <= 256 && Family is >= 0 and <= 4 && Surface >= -1;

        internal bool Accepts(SceneMaterial? material) =>
            material is { } value && value.Known &&
            (Id.Length == 0 || value.Id.Equals(Id, StringComparison.Ordinal)) &&
            (Name.Length == 0 || value.Name.Equals(Name, StringComparison.OrdinalIgnoreCase)) &&
            (Family == 0 || value.Family == Family) &&
            (Surface < 0 || value.Surface == Surface);

        internal MaterialFilter? Intersect(MaterialFilter other)
        {
            if (!Valid || !other.Valid ||
                Id.Length > 0 && other.Id.Length > 0 && Id != other.Id ||
                Name.Length > 0 && other.Name.Length > 0 && !Name.Equals(other.Name, StringComparison.OrdinalIgnoreCase) ||
                Family > 0 && other.Family > 0 && Family != other.Family ||
                Surface >= 0 && other.Surface >= 0 && Surface != other.Surface) return null;
            return new MaterialFilter(Id.Length > 0 ? Id : other.Id, Name.Length > 0 ? Name : other.Name,
                Family > 0 ? Family : other.Family, Surface >= 0 ? Surface : other.Surface);
        }

        internal static MaterialFilter FromNode(Settings node) => new(
            node.GetValueOrDefault("material_id", "").AsString().Trim(),
            node.GetValueOrDefault("material_name", "").AsString().Trim(),
            node.GetValueOrDefault("material_family", 0).AsInt32(),
            node.GetValueOrDefault("material_surface", -1).AsInt32());
    }
}
