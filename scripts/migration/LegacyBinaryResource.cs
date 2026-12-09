using Godot;
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using FileAccess = Godot.FileAccess;

internal static class LegacyBinaryResource
{
    private const int HeaderReservedWords = 11;
    private const int DependencyUidFlag = 2;
    private const int ScriptClassFlag = 8;

    public static bool NeedsMigration(string path) =>
        ResourceLoader.GetDependencies(path).Any(dependency =>
            dependency.Split("::", StringSplitOptions.RemoveEmptyEntries)
                .Any(candidate => LegacyResourceLoader.NativeScriptPath(AbsoluteDependency(candidate, path)) != AbsoluteDependency(candidate, path)));

    // Rewrite the external path table while preserving the serialized payload.
    // Layout is defined by Godot 4's resource_format_binary.cpp and its header.
    public static Resource? Load(string path, string destination, string directory)
    {
        try
        {
            byte[] source = ReadUncompressed(path, directory, out int headerAdjustment);
            byte[] rewritten = RemapDependencies(source, path, headerAdjustment);
            string temporary = directory.PathJoin(Guid.NewGuid().ToString("N") + ".res");
            try
            {
                using (var output = FileAccess.Open(temporary, FileAccess.ModeFlags.Write))
                {
                    if (output == null) return null;
                    output.StoreBuffer(rewritten);
                }

                var resource = ResourceLoader.Load(temporary, "", ResourceLoader.CacheMode.Ignore);
                resource?.TakeOverPath(destination);
                return resource;
            }
            finally
            {
                DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(temporary));
            }
        }
        catch (Exception error) when (error is IOException or OverflowException or ArgumentException)
        {
            GD.PushWarning($"Could not update binary resource dependencies in {path}: {error.Message}");
            return null;
        }
    }

    private static byte[] ReadUncompressed(string path, string directory, out int headerAdjustment)
    {
        headerAdjustment = 0;
        byte[] source = FileAccess.GetFileAsBytes(path);
        if (source.AsSpan().StartsWith("RSRC"u8))
            return source;
        if (!source.AsSpan().StartsWith("RSCC"u8))
            throw new InvalidDataException("Unknown Godot binary resource format.");

        // FileAccess uses the same compressed block layout with its own magic.
        "GCPF"u8.CopyTo(source);
        "GCPF"u8.CopyTo(source.AsSpan(source.Length - 4));
        string temporary = directory.PathJoin(Guid.NewGuid().ToString("N") + ".packed");
        try
        {
            using (var output = FileAccess.Open(temporary, FileAccess.ModeFlags.Write))
            {
                if (output == null) throw new IOException("Cannot create compressed resource staging file.");
                output.StoreBuffer(source);
            }
            using var packed = FileAccess.OpenCompressed(temporary, FileAccess.ModeFlags.Read);
            if (packed == null) throw new InvalidDataException("Cannot decompress the saved resource.");
            byte[] payload = packed.GetBuffer((long)packed.GetLength());
            byte[] data = new byte[checked(payload.Length + 4)];
            "RSRC"u8.CopyTo(data);
            payload.CopyTo(data, 4);
            headerAdjustment = 4;
            return data;
        }
        finally
        {
            DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(temporary));
        }
    }

    private static byte[] RemapDependencies(byte[] source, string path, int headerAdjustment)
    {
        using var input = new MemoryStream(source, writable: false);
        using var output = new MemoryStream();
        input.Position = 4;
        bool bigEndian = ReadUInt32(input, false) != 0;
        input.Position = 12;
        uint engine = ReadUInt32(input, bigEndian);
        _ = ReadUInt32(input, bigEndian);
        uint version = ReadUInt32(input, bigEndian);
        if (engine != 4 || version is < 4 or > 6)
            throw new InvalidDataException($"Unsupported binary resource version {engine}/{version}.");

        _ = ReadText(input, bigEndian);
        long metadataPosition = input.Position;
        ulong metadataOffset = ReadUInt64(input, bigEndian);
        uint flags = ReadUInt32(input, bigEndian);
        bool hasDependencyUids = (flags & DependencyUidFlag) != 0;
        _ = ReadUInt64(input, bigEndian);
        if ((flags & ScriptClassFlag) != 0) _ = ReadText(input, bigEndian);
        input.Seek(HeaderReservedWords * sizeof(uint), SeekOrigin.Current);
        uint stringCount = ReadUInt32(input, bigEndian);
        for (uint i = 0; i < stringCount; i++) _ = ReadText(input, bigEndian);

        uint dependencyCount = ReadUInt32(input, bigEndian);
        output.Write(source.AsSpan(0, checked((int)input.Position)));
        for (uint i = 0; i < dependencyCount; i++)
        {
            string type = ReadText(input, bigEndian);
            string original = ReadText(input, bigEndian);
            string localized = AbsoluteDependency(original, path);
            string replacement = LegacyResourceLoader.NativeScriptPath(localized);
            WriteText(output, type, bigEndian);
            WriteText(output, replacement, bigEndian);
            if (hasDependencyUids)
            {
                ulong uid = ReadUInt64(input, bigEndian);
                WriteUInt64(output, replacement == localized ? uid : ulong.MaxValue, bigEndian);
            }
        }

        long change = output.Position - input.Position + headerAdjustment;
        uint resourceCount = ReadUInt32(input, bigEndian);
        WriteUInt32(output, resourceCount, bigEndian);
        for (uint i = 0; i < resourceCount; i++)
        {
            WriteText(output, ReadText(input, bigEndian), bigEndian);
            ulong offset = ReadUInt64(input, bigEndian);
            WriteUInt64(output, checked((ulong)((long)offset + change)), bigEndian);
        }
        input.CopyTo(output);
        if (metadataOffset != 0)
        {
            output.Position = metadataPosition;
            WriteUInt64(output, checked((ulong)((long)metadataOffset + change)), bigEndian);
        }
        return output.ToArray();
    }

    private static string AbsoluteDependency(string dependency, string owner)
    {
        if (dependency.Contains("://", StringComparison.Ordinal) || Path.IsPathRooted(dependency))
            return ProjectSettings.LocalizePath(dependency);
        string folder = ProjectSettings.GlobalizePath(owner.GetBaseDir());
        return ProjectSettings.LocalizePath(Path.GetFullPath(Path.Combine(folder, dependency)).Replace('\\', '/'));
    }

    private static string ReadText(Stream stream, bool bigEndian)
    {
        int size = checked((int)ReadUInt32(stream, bigEndian));
        if (size == 0) return "";
        if (size > stream.Length - stream.Position) throw new EndOfStreamException();
        byte[] data = new byte[size];
        stream.ReadExactly(data);
        return Encoding.UTF8.GetString(data, 0, data[^1] == 0 ? size - 1 : size);
    }

    private static void WriteText(Stream stream, string value, bool bigEndian)
    {
        byte[] data = Encoding.UTF8.GetBytes(value);
        WriteUInt32(stream, checked((uint)data.Length + 1), bigEndian);
        stream.Write(data);
        stream.WriteByte(0);
    }

    private static uint ReadUInt32(Stream stream, bool bigEndian)
    {
        Span<byte> bytes = stackalloc byte[4];
        stream.ReadExactly(bytes);
        return bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    }

    private static ulong ReadUInt64(Stream stream, bool bigEndian)
    {
        Span<byte> bytes = stackalloc byte[8];
        stream.ReadExactly(bytes);
        return bigEndian ? BinaryPrimitives.ReadUInt64BigEndian(bytes) : BinaryPrimitives.ReadUInt64LittleEndian(bytes);
    }

    private static void WriteUInt32(Stream stream, uint value, bool bigEndian)
    {
        Span<byte> bytes = stackalloc byte[4];
        if (bigEndian) BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        else BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteUInt64(Stream stream, ulong value, bool bigEndian)
    {
        Span<byte> bytes = stackalloc byte[8];
        if (bigEndian) BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        else BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        stream.Write(bytes);
    }
}

