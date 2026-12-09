using Godot;
using System;
using System.Buffers.Binary;

public partial class AudioFilePreviewTest : Node
{
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string description)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", description);
    }

    private static string Wav(string directory, string name, ushort bits, ushort format, byte[] data)
    {
        const int rate = 8000;
        var bytes = new byte[44];
        "RIFF"u8.CopyTo(bytes);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 36 + data.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), format);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), rate);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), rate * (bits / 8));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), (ushort)(bits / 8));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(34), bits);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), data.Length);
        string path = directory.PathJoin(name);
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Write)
            ?? throw new InvalidOperationException("Could not write " + path);
        file.StoreBuffer(bytes);
        file.StoreBuffer(data);
        return path;
    }

    private static Vector2[] Read(string path, int frame, int count)
    {
        var info = KiwiAudioPCMFile.inspect(path);
        if (info["error"].AsString().Length > 0)
            return Array.Empty<Vector2>();
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
        return KiwiAudioPCMFile.read_frames(file, info, frame, count);
    }

    private void Run()
    {
        string directory = $"user://pcm_reader_{ActorData.new_id()}";
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(directory);
            string path = Wav(directory, "eight.wav", 8, 1, new byte[] { 0, 128, 255 });
            var info = KiwiAudioPCMFile.inspect(path);
            Check(info["error"].AsString().Length == 0 && info["frames"].AsInt64() == 3 && info["channels"].AsInt32() == 1,
                "RIFF metadata counts frames without loading PCM");
            var samples = Read(path, 0, 3);
            Check(samples.Length == 3 && samples[0] == -Vector2.One && samples[1] == Vector2.Zero
                && Mathf.IsEqualApprox(samples[2].X, 127f / 128), "PCM8 is unsigned and duplicates mono across both channels");
            byte[] sixteen = new byte[6];
            BinaryPrimitives.WriteInt16LittleEndian(sixteen, short.MinValue);
            BinaryPrimitives.WriteInt16LittleEndian(sixteen.AsSpan(2), 16384);
            BinaryPrimitives.WriteInt16LittleEndian(sixteen.AsSpan(4), short.MaxValue);
            path = Wav(directory, "sixteen.wav", 16, 1, sixteen);
            samples = Read(path, 1, 2);
            Check(samples.Length == 2 && samples[0] == Vector2.One * .5f, "Frame seeking reads the requested PCM16 window");
            Check(Read(path, 3, 2).Length == 0, "Reading beyond the data boundary returns no frames");
            path = Wav(directory, "twentyfour.wav", 24, 1, new byte[] { 0, 0, 128, 255, 255, 127 });
            samples = Read(path, 0, 2);
            Check(samples.Length == 2 && samples[0] == -Vector2.One && samples[1].X > .999,
                "PCM24 sign extension preserves negative and positive full scale");
            byte[] floats = new byte[8];
            BinaryPrimitives.WriteSingleLittleEndian(floats, .25f);
            BinaryPrimitives.WriteSingleLittleEndian(floats.AsSpan(4), float.NaN);
            path = Wav(directory, "float.wav", 32, 3, floats);
            samples = Read(path, 0, 2);
            Check(samples.Length == 2 && samples[0] == Vector2.One * .25f && samples[1] == Vector2.Zero,
                "Float PCM sanitizes nonfinite samples");
            var envelope = KiwiAudioSourceCache.build_file_envelope(path, KiwiAudioPCMFile.inspect(path), null);
            Check(envelope["levels"].AsGodotArray().Count > 0 && envelope["bytes"].AsInt64() < 1024,
                "File-backed waveform envelopes use bounded PCM chunks");
            Check(Mathf.IsEqualApprox(ActorAudio.file_duration(path), 2.0 / 8000), "PCM duration is available without decoding samples");

            byte[] header = new byte[42];
            "fLaC"u8.CopyTo(header);
            header[4] = 128;
            header[7] = 34;
            const long frames = 88200;
            const ulong flacRate = 44100;
            ulong streamInfo = (flacRate << 44) | (1UL << 41) | (15UL << 36) | (ulong)frames;
            BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(18), streamInfo);
            path = directory.PathJoin("metadata.flac");
            using (var file = FileAccess.Open(path, FileAccess.ModeFlags.Write))
                file.StoreBuffer(header);
            Check(ActorAudio._flac_pcm_bytes(path) == frames * 4, "FLAC PCM guard reads STREAMINFO");
            Check(Mathf.IsEqualApprox(ActorAudio.file_duration(path), 2.0), "FLAC duration is available without decoding its payload");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            KiwiAudioRenderer._remove_owned(directory);
            GD.Print($"AUDIO_FILE_PREVIEW checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }
}
