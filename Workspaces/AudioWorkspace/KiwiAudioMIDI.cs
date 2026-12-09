using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioMIDI : RefCounted
{
    public const long PPQ = 480;
    public const long MAX_BYTES = 32 * 1024 * 1024;
    public const long MAX_EVENTS = 1000000;
    public const double MAX_EXPORT_BEAT = (double)0x0ffffffe / PPQ;
    public static Settings read(string path)
    {
        using var operations = new AudioMidiOperations();
        return operations.read(path);
    }

    public static Settings _failure(string message) => new() { ["error"]=message, ["parts"]=new GArray(), ["tempos"]=new GArray(), ["time_signatures"]=new GArray(), ["warnings"]=new GArray() };

    public static Settings read_bytes(byte[] bytes)
    {
        using var operations = new AudioMidiOperations();
        return operations.read_bytes(bytes);
    }

    public static GArray sustain_copy(GArray notes, GArray events, double pattern_beats, RefCounted? job = null)
    {
        using var operations = new AudioMidiOperations();
        return operations.sustain_copy(notes, events, pattern_beats, job);
    }

    public static void _finish_note(Settings active, string key, Settings part, double beat)
    {
        if (!active.TryGetValue(key, out var raw)) return;
        var notes = raw.AsGodotArray();
        if (notes.Count == 0) return;
        var note = notes[0].AsGodotDictionary();
        notes.RemoveAt(0);
        note["duration"] = System.Math.Max(0, beat - note["start"].AsDouble());
        part["notes"].AsGodotArray().Add(note);
    }

    public static string _program_instrument(long program)
    {
        using var operations = new AudioMidiOperations();
        return operations.program_instrument((int)program);
    }

    public static Error write(string path, GArray parts, Variant tempo = default, Variant time_signature = default)
    {
        using var operations = new AudioMidiOperations();
        return operations.write(path, parts, tempo.VariantType == Variant.Type.Nil ? Variant.From(120.0) : tempo, time_signature.VariantType == Variant.Type.Nil ? Variant.From(new GArray {4, 4}) : time_signature);
    }

    public static byte[] write_bytes(GArray parts, Variant tempo = default, Variant time_signature = default)
    {
        using var operations = new AudioMidiOperations();
        return operations.write_bytes(parts, tempo.VariantType == Variant.Type.Nil ? Variant.From(120.0) : tempo, time_signature.VariantType == Variant.Type.Nil ? Variant.From(new GArray {4, 4}) : time_signature);
    }

    public static long _instrument_program(string id)
    {
        using var operations = new AudioMidiOperations();
        return operations.instrument_program(id);
    }

    public static long _ticks(Variant beat)
    {
        using var operations = new AudioMidiOperations();
        return operations.ticks(beat);
    }

    public static byte[] _encode_track(Godot.Collections.Array<Settings> events, long end_tick = 0)
    {
        using var operations = new AudioMidiOperations();
        using var eventsValue = Variant.From(events);
        return operations.encode_track(eventsValue.AsGodotArray(), end_tick);
    }

    public static byte[] _vlq(long value)
    {
        using var operations = new AudioMidiOperations();
        return operations.vlq(value);
    }

    public static void _be16(Variant bytes, long value) => AppendBigEndian(bytes, value, 16);

    public static void _be32(Variant bytes, long value) => AppendBigEndian(bytes, value, 32);

    public static double beat_to_seconds(double beat, GArray tempos)
    {
        using var operations = new AudioMidiOperations();
        return operations.beat_to_seconds(beat, tempos);
    }

    public static double seconds_to_beat(double seconds, GArray tempos)
    {
        using var operations = new AudioMidiOperations();
        return operations.seconds_to_beat(seconds, tempos);
    }

    private static void AppendBigEndian(Variant bytes, long value, int bits)
    {
        using var arguments = new GArray { 0 };
        for (int shift = bits - 8; shift >= 0; shift -= 8)
        {
            arguments[0] = (value >> shift) & 255;
            EngineVariantDispatch.BuiltinCall(bytes, "append", arguments);
        }
    }
}
