using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioComposer : RefCounted
{

    public static Settings SCALE_INTERVALS => scales();
    public static GArray STYLE_NAMES => styles();
    public static GArray styles()
    {
        using var operations = new AudioComposerOperations();
        return operations.styles();
    }

    public static Settings scales()
    {
        using var operations = new AudioComposerOperations();
        return operations.scales();
    }

    public static long key_pitch(Variant key)
    {
        using var operations = new AudioComposerOperations();
        return operations.key_pitch(key);
    }

    public static long scale_pitch(long degree, long root = 60, string scale_name = "major")
    {
        using var operations = new AudioComposerOperations();
        return operations.scale_pitch((int)degree, (int)root, scale_name);
    }

    public static long quantize_pitch(long pitch, Variant key = default, string scale_name = "major")
    {
        using var operations = new AudioComposerOperations();
        return operations.quantize_pitch((int)pitch, key.VariantType == Variant.Type.Nil ? Variant.From(0) : key, scale_name);
    }

    public static Godot.Collections.Array<int> chord(long root, string scale_name, long degree, long inversion = 0, bool seventh = false)
    {
        using var operations = new AudioComposerOperations();
        return operations.chord((int)root, scale_name, (int)degree, (int)inversion, seventh);
    }

    public static Godot.Collections.Array<int> voice_lead(GArray pitches, GArray previous)
    {
        using var operations = new AudioComposerOperations();
        return operations.voice_lead(pitches, previous);
    }

    public static GArray chord_suggestions(long degree, string scale_name = "major")
    {
        using var operations = new AudioComposerOperations();
        return operations.chord_suggestions((int)degree, scale_name);
    }

    public static Settings new_note(long pitch, double start, double duration, double velocity = 0.8, double pan = 0.0)
    {
        using var operations = new AudioComposerOperations();
        return operations.new_note((int)pitch, start, duration, velocity, pan);
    }

    public static Settings _note(long pitch, double start, double duration, double velocity, string role, string section_id, long index, long seed_value)
    {
        using var operations = new AudioComposerOperations();
        return operations.note((int)pitch, start, duration, velocity, role, section_id, (int)index, seed_value);
    }

    public static Settings _style(string name)
    {
        using var operations = new AudioComposerOperations();
        return operations.style(name);
    }

    public static Settings generate(Settings settings)
    {
        using var operations = new AudioComposerOperations();
        return operations.generate(settings);
    }

    public static void _append_note(Settings part, long pitch, double start, double duration, double velocity, string section_id, long seed_value)
    {
        using var operations = new AudioComposerOperations();
        operations.append_note(part, (int)pitch, start, duration, velocity, section_id, seed_value);
    }

    public static long _nearest_chord(long pitch, GArray pitches)
    {
        using var operations = new AudioComposerOperations();
        return operations.nearest_chord((int)pitch, pitches);
    }

    public static Settings _section_at(GArray sections, double beat)
    {
        using var operations = new AudioComposerOperations();
        return operations.section_at(sections, beat);
    }

    public static bool _ends_section(Settings section, double beat)
    {
        using var operations = new AudioComposerOperations();
        return operations.ends_section(section, beat);
    }

    public static Settings regenerate(Settings settings, Settings previous, string role = "", string section_id = "")
    {
        using var operations = new AudioComposerOperations();
        return operations.regenerate(settings, previous, role, section_id);
    }

    public static Godot.Collections.Array<Settings> pattern_notes(Settings pattern, long repeats = 1, long seed_value = 1)
    {
        using var operations = new AudioComposerOperations();
        return operations.pattern_notes(pattern, (int)repeats, seed_value);
    }

    public static Settings drum_pattern(string style, double energy = 0.6, double complexity = 0.5, bool fill = false, long seed_value = 1)
    {
        using var operations = new AudioComposerOperations();
        return operations.drum_pattern(style, energy, complexity, fill, seed_value);
    }

    public static GArray quantize_notes(GArray notes, double grid = 0.25, double strength = 1.0)
    {
        using var operations = new AudioComposerOperations();
        return operations.quantize_notes(notes, grid, strength);
    }

    public static GArray humanize(GArray notes, double timing = 0.02, double velocity = 0.06, long seed_value = 1)
    {
        using var operations = new AudioComposerOperations();
        return operations.humanize(notes, timing, velocity, seed_value);
    }

    public static Godot.Collections.Array<Settings> arpeggiate(GArray pitches, double start, double duration, double step = 0.25, string direction = "up")
    {
        using var operations = new AudioComposerOperations();
        return operations.arpeggiate(pitches, start, duration, step, direction);
    }

    public static GArray harmonize(GArray notes, Variant key = default, string scale_name = "major", long interval = 2)
    {
        using var operations = new AudioComposerOperations();
        return operations.harmonize(notes, key.VariantType == Variant.Type.Nil ? Variant.From("C") : key, scale_name, (int)interval);
    }
}
