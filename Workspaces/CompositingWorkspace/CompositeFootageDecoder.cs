using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

internal static class CompositeFootageDecoder
{
    internal enum Transfer { Srgb, Rec709, Pq, Hlg, Linear }
    internal enum Fields { Original, Auto, TopFirst, BottomFirst }
    internal readonly record struct ColorProfile(Transfer Transfer, bool WideGamut, bool DisplayP3 = false,
        bool? WideMatrix = null, CompositeInputColor.Profile Interpretation = CompositeInputColor.Profile.Auto)
    {
        internal bool LinearDecode => Interpretation switch
        {
            CompositeInputColor.Profile.Auto => Transfer != Transfer.Srgb || WideGamut || DisplayP3,
            CompositeInputColor.Profile.Srgb => false,
            _ => true
        };
        internal bool Uses2020Matrix => WideMatrix ?? WideGamut;

        internal string Describe()
        {
            if (Interpretation == CompositeInputColor.Profile.RawData) return "Input · Raw RGB data";
            if (Interpretation != CompositeInputColor.Profile.Auto)
                return "Input · " + CompositeInputColor.Labels[(int)Interpretation] + " → scene-linear sRGB";
            string transfer = Transfer switch
            {
                Transfer.Pq => "PQ",
                Transfer.Hlg => "HLG",
                Transfer.Rec709 => "Rec.709",
                Transfer.Linear => "linear",
                _ => "sRGB"
            };
            string gamut = WideGamut ? "Rec.2020" : DisplayP3 ? "Display P3" : "Rec.709";
            return $"Input · Auto ({gamut} primaries, {transfer} transfer) → scene-linear sRGB";
        }
    }

    internal sealed record Index(double[] Times, ColorProfile Color = default)
    {
        private int Slot(double time)
        {
            int slot = Array.BinarySearch(Times, time + .0000005);
            if (slot < 0) slot = ~slot - 1;
            return Math.Clamp(slot, 0, Times.Length - 1);
        }

        internal double At(double time) => Times[Slot(time)];
        internal int Ordinal(double timestamp)
        {
            int slot = Slot(timestamp);
            return Math.Abs(Times[slot] - timestamp) < .0000005 ? slot : -1;
        }
        internal double Offset(double time, int offset)
        {
            int index = Slot(time) + offset;
            return index >= 0 && index < Times.Length ? Times[index] : double.NaN;
        }
    }

    private static Process Start(string executable, params string[] arguments)
    {
        if (string.IsNullOrEmpty(executable)) throw new InvalidOperationException("FFmpeg and FFprobe are required to decode footage.");
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new IOException("Could not start the footage decoder.");
    }

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    internal static async Task<Index> ReadIndex(string ffprobe, string path, CancellationToken cancellation)
    {
        using var process = Start(ffprobe, "-v", "error", "-select_streams", "v:0", "-show_packets", "-show_format", "-show_streams",
            "-show_entries", "packet=pts_time:format=start_time:stream=color_transfer,color_primaries,color_space", "-of", "compact=p=1:nk=0", path);
        using var stop = cancellation.Register(() => Stop(process));
        try
        {
            var error = process.StandardError.ReadToEndAsync(cancellation);
            var stamps = new List<double>();
            double start = 0;
            ColorProfile color = default;
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync(cancellation).ConfigureAwait(false)) != null)
            {
                int delimiter = line.IndexOf('|');
                if (delimiter < 0) continue;
                if (line.StartsWith("stream|", StringComparison.Ordinal))
                {
                    string transfer = Field(line, "color_transfer");
                    string primaries = Field(line, "color_primaries");
                    string matrix = Field(line, "color_space");
                    var mode = transfer switch
                    {
                        "bt709" => Transfer.Rec709, "smpte2084" => Transfer.Pq, "arib-std-b67" => Transfer.Hlg,
                        "linear" => Transfer.Linear, _ => Transfer.Srgb
                    };
                    bool use2020Matrix = matrix is "bt2020nc" or "bt2020c";
                    bool hasMatrix = matrix is not ("" or "unknown" or "unspecified");
                    bool unknownPrimaries = primaries is "" or "unknown" or "unspecified";
                    bool wide = primaries == "bt2020" || unknownPrimaries &&
                        (use2020Matrix || mode is Transfer.Pq or Transfer.Hlg);
                    color = new ColorProfile(mode, wide, primaries == "smpte432", hasMatrix ? use2020Matrix : null);
                    continue;
                }
                bool packet = line.StartsWith("packet|", StringComparison.Ordinal);
                string field = Field(line, packet ? "pts_time" : "start_time");
                if (!double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value)) continue;
                if (!packet)
                {
                    if (line.StartsWith("format|", StringComparison.Ordinal)) start = value;
                    continue;
                }
                if (stamps.Count == 2_000_000) throw new IOException("This clip exceeds the footage timestamp index limit.");
                stamps.Add(value);
            }
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
            string diagnostic = await error.ConfigureAwait(false);
            if (process.ExitCode != 0 || stamps.Count == 0)
                throw new IOException(diagnostic.Length > 0 ? diagnostic.Trim() : "No presentation timestamps were found for the video.");
            stamps.Sort();
            int written = 0;
            for (int i = 0; i < stamps.Count; i++)
            {
                double relative = Math.Max(0, stamps[i] - start);
                if (written == 0 || relative > stamps[written - 1] + .0000001)
                    stamps[written++] = relative;
            }
            var timeline = new double[written];
            stamps.CopyTo(0, timeline, 0, written);
            return new Index(timeline, color);
        }
        finally { Stop(process); }
    }

    private static string Field(string line, string key)
    {
        int found = line.IndexOf("|" + key + "=", StringComparison.Ordinal);
        if (found < 0) return "";
        int start = found + key.Length + 2;
        int end = line.IndexOf('|', start);
        return end < 0 ? line[start..] : line[start..end];
    }

    internal static async Task<byte[]> Decode(string ffmpeg, string path, double time,
        int width, int height, CancellationToken cancellation, ColorProfile color = default, Fields fields = Fields.Original)
    {
        string stamp = Math.Max(0, time - .00001).ToString("0.#########", CultureInfo.InvariantCulture);
        string filter = $"scale={width}:{height}:flags=area" + (color.Uses2020Matrix ? ":in_color_matrix=bt2020:out_range=pc" : "");
        string deinterlace = fields switch
        {
            Fields.Auto => "bwdif=mode=send_frame:parity=auto:deint=interlaced",
            Fields.TopFirst => "bwdif=mode=send_frame:parity=tff:deint=all",
            Fields.BottomFirst => "bwdif=mode=send_frame:parity=bff:deint=all",
            _ => ""
        };
        if (deinterlace.Length > 0) filter = deinterlace + "," + filter;
        using var process = Start(ffmpeg, "-nostdin", "-v", "error", "-threads", "1", "-filter_threads", "1",
            "-ss", stamp, "-i", path, "-map", "0:v:0",
            "-an", "-dn", "-sn", "-vf", filter, "-frames:v", "1", "-pix_fmt", color.LinearDecode ? "rgba64le" : "rgba",
            "-threads:v", "1", "-f", "rawvideo", "pipe:1");
        using var stop = cancellation.Register(() => Stop(process));
        try
        {
            var error = process.StandardError.ReadToEndAsync(cancellation);
            var bytes = new byte[checked(width * height * (color.LinearDecode ? 8 : 4))];
            try { await process.StandardOutput.BaseStream.ReadExactlyAsync(bytes.AsMemory(), cancellation).ConfigureAwait(false); }
            catch (EndOfStreamException)
            {
                await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
                string reason = await error.ConfigureAwait(false);
                throw new IOException("The source frame was incomplete. " + reason.Trim());
            }
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
            string diagnostic = await error.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException(diagnostic.Trim());
            if (color.LinearDecode) ConvertToWorkingColor(bytes, color);
            return bytes;
        }
        finally { Stop(process); }
    }

    private static void ConvertToWorkingColor(byte[] bytes, ColorProfile profile)
    {
        var output = MemoryMarshal.Cast<byte, Half>(bytes);
        double Decode(double code) => profile.Transfer switch
        {
            Transfer.Pq => PqToLinear(code),
            Transfer.Hlg => code <= .5 ? code * code / 3 : (Math.Exp((code - .55991073) / .17883277) + .28466892) / 12,
            Transfer.Rec709 => code < .081 ? code / 4.5 : Math.Pow((code + .099) / 1.099, 1 / .45),
            Transfer.Linear => code,
            _ => code <= .04045 ? code / 12.92 : Math.Pow((code + .055) / 1.055, 2.4)
        };
        for (int i = 0; i < output.Length; i += 4)
        {
            float r = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 2, 2)) / 65535f;
            float g = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 2 + 2, 2)) / 65535f;
            float b = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 2 + 4, 2)) / 65535f;
            float alpha = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 2 + 6, 2)) / 65535f;
            var rgb = new Godot.Vector3(r, g, b);
            if (profile.Interpretation != CompositeInputColor.Profile.Auto)
                rgb = CompositeInputColor.ToLinear(rgb, profile.Interpretation);
            else
            {
                rgb = new Godot.Vector3((float)Decode(r), (float)Decode(g), (float)Decode(b));
                if (profile.Transfer == Transfer.Hlg)
                {
                    var weights = profile.WideGamut ? new Godot.Vector3(.2627f, .678f, .0593f) :
                        profile.DisplayP3 ? new Godot.Vector3(.22897f, .69174f, .07929f) :
                        new Godot.Vector3(.2126f, .7152f, .0722f);
                    rgb *= 1000f / 203 * MathF.Pow(Math.Max(0, rgb.Dot(weights)), .2f);
                }
                if (profile.WideGamut) rgb = CompositeInputColor.FromRec2020(rgb);
                else if (profile.DisplayP3) rgb = CompositeInputColor.FromDisplayP3(rgb);
            }
            output[i] = ToHalf(rgb.X);
            output[i + 1] = ToHalf(rgb.Y);
            output[i + 2] = ToHalf(rgb.Z);
            output[i + 3] = (Half)alpha;
        }
    }

    private static Half ToHalf(float value) => (Half)(float.IsFinite(value) ? Math.Clamp(value, -65504, 65504) : 0);

    private static double PqToLinear(double code)
    {
        double power = Math.Pow(code, 1 / 78.84375);
        double light = Math.Max(0, power - .8359375) / (18.8515625 - 18.6875 * power);
        return 10000.0 / 203 * Math.Pow(light, 1 / .1593017578125);
    }
}
