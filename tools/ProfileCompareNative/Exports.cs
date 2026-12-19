// C interface for the Electron shell (Option 1: NativeAOT shared library, called in-process).
//
// Every export takes and returns plain C types. Buffers from pc_preview_rgb8 are allocated here and must be
// released with pc_free. Strings are UTF-8. Errors: an export returns 0 (or a non-zero status for buffers),
// and pc_last_error gives the message for the calling thread's last failure.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Codecs.LosslessJpeg;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;

namespace DngSharp.ProfileCompareNative;

public static unsafe class Exports
{
    private static readonly object Gate = new();
    private static readonly Dictionary<int, PreparedNegative> Files = new();
    private static int _nextHandle = 1;
    private static string _lastError = string.Empty;

    /// <summary>Opens a DNG and prepares its Stage 3 image. Returns a handle (&gt; 0), or 0 on failure.</summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_open", CallConvs = [typeof(CallConvCdecl)])]
    public static int Open(byte* utf8Path, int* outWidth, int* outHeight)
    {
        try
        {
            string path = Marshal.PtrToStringUTF8((IntPtr)utf8Path) ?? string.Empty;
            if (!File.Exists(path)) return Fail("file not found: " + path);

            using var stream = DngFileStream.OpenRead(path);
            var container = DngContainer.Parse(stream);
            var registry = new CodecRegistry();
            registry.Register(new UncompressedDecoder());
            registry.Register(new DeflateDecoder());
            registry.Register(new LosslessJpegDecoder());
            var prepared = DngRenderer.Prepare(stream, container, registry);

            lock (Gate)
            {
                int handle = _nextHandle++;
                Files[handle] = prepared;
                *outWidth = (int)prepared.Stage3.Bounds.W;
                *outHeight = (int)prepared.Stage3.Bounds.H;
                return handle;
            }
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    /// <summary>
    /// Renders the preview of an open file at 1/scale (every scale-th Stage 3 pixel), as RGB8 sRGB.
    /// On success returns 1 and sets *outBuf (free with pc_free), *outLen (bytes) and the preview size.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_preview_rgb8", CallConvs = [typeof(CallConvCdecl)])]
    public static int PreviewRgb8(int handle, int scale, byte** outBuf, int* outLen, int* outW, int* outH)
    {
        try
        {
            if (scale < 1 || scale > 64) { Fail("scale must be from 1 to 64"); return 0; }
            PreparedNegative prepared;
            lock (Gate)
            {
                if (!Files.TryGetValue(handle, out prepared!)) { Fail("no open file with that handle"); return 0; }
            }

            var negative = scale == 1 ? prepared : PreviewSubsample.Subsample(prepared, scale);
            byte[] rgb = DngRenderer.RenderRgb8(negative, new RenderSettings());
            int w = (int)negative.Stage3.Bounds.W, h = (int)negative.Stage3.Bounds.H;

            byte* copy = (byte*)NativeMemory.Alloc((nuint)rgb.Length);
            rgb.AsSpan().CopyTo(new Span<byte>(copy, rgb.Length));
            *outBuf = copy;
            *outLen = rgb.Length;
            *outW = w;
            *outH = h;
            return 1;
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
            return 0;
        }
    }

    /// <summary>Releases a buffer returned by pc_preview_rgb8.</summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_free", CallConvs = [typeof(CallConvCdecl)])]
    public static void Free(byte* buffer) => NativeMemory.Free(buffer);

    /// <summary>Forgets an open file. Returns 1 if the handle was open.</summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_close", CallConvs = [typeof(CallConvCdecl)])]
    public static int Close(int handle)
    {
        lock (Gate) return Files.Remove(handle) ? 1 : 0;
    }

    /// <summary>Copies the last error message (UTF-8, no terminator) into buf. Returns the byte count needed.</summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_last_error", CallConvs = [typeof(CallConvCdecl)])]
    public static int LastError(byte* buf, int capacity)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(_lastError);
        if (buf != null && capacity > 0)
        {
            int n = Math.Min(bytes.Length, capacity - 1);
            bytes.AsSpan(0, n).CopyTo(new Span<byte>(buf, n));
            buf[n] = 0;
        }
        return bytes.Length;
    }

    private static int Fail(string message)
    {
        _lastError = message;
        return 0;
    }
}
