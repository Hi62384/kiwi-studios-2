using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class AudioRestoration : RefCounted
{
    public const int MAX_BYTES=64*1024*1024,BLOCK=256; public static readonly double[] CROSSOVERS={200,500,1200,3000,7000};
    public static Settings process_f32(string input_path, string output_path, Settings effect, long rate, RefCounted? job = null)
    {
        using var operations = new AudioRestorationOperations();
        return operations.process_f32(input_path, output_path, effect, (int)rate, job);
    }

    public static Settings breath_candidates(Variant source, double start, double duration, RefCounted? job = null)
    {
        using var operations = new AudioRestorationOperations();
        return operations.breath_candidates(source, start, duration, job);
    }
}
