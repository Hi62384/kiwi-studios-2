using Godot;
using System;
using System.Runtime.InteropServices;
using System.Threading;

internal static class ClipboardText
{
    private const uint UnicodeText = 13;
    private const uint Moveable = 2;

    internal static bool TryCopy(string text)
    {
        if (DisplayServer.GetName() == "headless") return false;
        if (!OperatingSystem.IsWindows())
        {
            DisplayServer.ClipboardSet(text);
            return true;
        }

        var window = (nint)DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle);
        if (window == 0) return false;
        var characters = (text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\n", "\r\n", StringComparison.Ordinal) + '\0').ToCharArray();
        nint memory = GlobalAlloc(Moveable, (nuint)characters.Length * sizeof(char));
        if (memory == 0) return false;
        try
        {
            nint data = GlobalLock(memory);
            if (data == 0) return false;
            try { Marshal.Copy(characters, 0, data, characters.Length); }
            finally { GlobalUnlock(memory); }

            for (int attempt = 0; attempt < 6; attempt++)
            {
                if (OpenClipboard(window))
                {
                    try
                    {
                        if (!EmptyClipboard() || SetClipboardData(UnicodeText, memory) == 0) return false;
                        memory = 0; // Windows now owns the allocation.
                        return true;
                    }
                    finally { CloseClipboard(); }
                }
                if (attempt < 5) Thread.Sleep(12);
            }
            return false;
        }
        finally { if (memory != 0) GlobalFree(memory); }
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint window);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
}
