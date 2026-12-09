using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioPCMFile : RefCounted
{
    public const int MAX_HEADER=1024*1024,MAX_CHUNKS=128,MAX_READ_FRAMES=16384;
    public static Settings inspect(string path)
    {
        using var operations = new AudioPcmFileOperations();
        return operations.inspect(path);
    }

    public static Vector2[] read_frames(Godot.FileAccess? file, Settings info, long first, long count)
    {
        using var operations = new AudioPcmFileOperations();
        return operations.read_frames(file, info, first, (int)count);
    }

    public static double _sample(byte[] bytes, long at, long bits, long format)
    {
        using var operations = new AudioPcmFileOperations();
        return operations.sample(bytes, (int)at, (int)bits, (int)format);
    }
}
