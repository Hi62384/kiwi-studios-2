using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioAnalysis : RefCounted
{
    public const double MAX_FILE_SOURCE_SECONDS = 86400.0;
    public const double MAX_FILE_ANALYSIS_SECONDS = 7200.0;
    public const long MAX_FILE_ANALYSIS_BINS = 720000;
    public const long MAX_SILENCE_REGIONS = 2048;
    public const long MAX_FILE_TRANSIENTS = 65536;
    public const double FILE_TEMPO_SECONDS = 60.0;
    public static Settings analyze_source(Variant value, double threshold_db = -42, double minimum_silence = .25, RefCounted? job = null, double start = 0, double duration = -1)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.analyze_source(value, threshold_db, minimum_silence, job, start, duration);
    }

    public static Settings _analysis_file_signature(string path)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.analysis_file_signature(path);
    }

    public static bool _pcm_file_current(string path, Settings info, Godot.FileAccess? file = null, bool inspect_header = false)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.pcm_file_current(path, info, file, inspect_header);
    }

    public static Settings _analyze_pcm_file(string path, Settings info, double threshold_db, double minimum_silence, RefCounted? job, double start, double duration)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.analyze_pcm_file(path, info, threshold_db, minimum_silence, job, start, duration);
    }

    public static Settings _finish_pcm_analysis(float[] energies, long first, long total, long rate, double source_duration, double peak, double sum_squared, double threshold_db, double minimum_silence, RefCounted? job)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.finish_pcm_analysis(energies, first, total, (int)rate, source_duration, peak, sum_squared, threshold_db, minimum_silence, job);
    }

    public static Settings analyze(AudioStream stream, double threshold_db = -42, double minimum_silence = .25, RefCounted? job = null)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.analyze(stream, threshold_db, minimum_silence, job);
    }

    public static long nearest_zero(Vector2[] samples, long at, long radius = 256, long channel = -1)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.nearest_zero(samples, (int)at, (int)radius, (int)channel);
    }

    public static Vector2[] edit(Vector2[] samples, string operation, long first, long last, double amount = 1, long channel = -1, Vector2[]? clipboard = null)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.edit(samples, operation, (int)first, (int)last, amount, (int)channel, clipboard ?? System.Array.Empty<Vector2>());
    }

    public static Settings alignment(Vector2[] reference, Vector2[] candidate, long rate, double max_offset = 2)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.alignment(reference, candidate, (int)rate, max_offset);
    }

    public static float[] spectrum(Vector2[] samples, long first = 0, long size = 1024)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.spectrum(samples, (int)first, (int)size);
    }

    public static Settings spectrogram(AudioStream stream, double start, double duration, long columns = 256, long rows = 128, RefCounted? job = null)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.spectrogram(stream, start, duration, (int)columns, (int)rows, job);
    }

    public static double remap_edit_boundary(double position, double first, double last, double inserted)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.remap_edit_boundary(position, first, last, inserted);
    }

    public static Settings loudness(Variant source, RefCounted? job = null)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.loudness(source, job);
    }

    public static Settings transform_selection(Vector2[] samples, string operation, long first, long last, double amount, long channel, long rate, RefCounted? job = null)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.transform_selection(samples, operation, (int)first, (int)last, amount, (int)channel, (int)rate, job);
    }

    public static Settings noise_profile(AudioStream stream, double start, double seconds, RefCounted? job = null)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.noise_profile(stream, start, seconds, job);
    }

    public static Settings silence_boundary_audio(Variant value, Settings boundary, RefCounted? job = null)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.silence_boundary_audio(value, boundary, job);
    }

    public static Settings _silence_audition_windows(Settings boundary, double speed)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.silence_audition_windows(boundary, speed);
    }

    public static Settings _pcm_silence_boundary(string path, Settings info, GArray windows, double speed, string curve, RefCounted? job)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.pcm_silence_boundary(path, info, windows, speed, curve, job);
    }

    public static string silence_source_error(Variant value)
    {
        using var operations = new AudioAnalysisOperations();
        return operations.silence_source_error(value);
    }
}
