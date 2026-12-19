// C interface for the Electron shell: a NativeAOT shared library, called in-process.
//
// Every export takes and returns plain C types. Buffers from pc_render are allocated here and must be released
// with pc_free. Paths are UTF-8. Every status-returning export gives 1 on success and 0 on failure; then
// pc_last_error gives the message (the last failure on any thread).
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Codecs.LosslessJpeg;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.ProfileCompareNative;

public static unsafe class Exports
{
    private static readonly object Gate = new();
    private static readonly Dictionary<int, Session> Sessions = new();
    private static int _nextHandle = 1;
    private static string _lastError = string.Empty;

    /// <summary>Opens a DNG and prepares it. Returns a handle (&gt; 0), or 0 on failure.</summary>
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
            var session = new Session(prepared, path);

            lock (Gate)
            {
                int handle = _nextHandle++;
                Sessions[handle] = session;
                *outWidth = session.Width;
                *outHeight = session.Height;
                return handle;
            }
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    /// <summary>Forgets an open file. Returns 1 if the handle was open.</summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_close", CallConvs = [typeof(CallConvCdecl)])]
    public static int Close(int handle)
    {
        lock (Gate) return Sessions.Remove(handle) ? 1 : 0;
    }

    /// <summary>Sets the edits: exposure offset in stops, and red and blue white-balance gains.</summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_set_edits", CallConvs = [typeof(CallConvCdecl)])]
    public static int SetEdits(int handle, double exposureOffset, double redGain, double blueGain)
    {
        if (!TryGet(handle, out var s)) return 0;
        if (!double.IsFinite(exposureOffset) || !double.IsFinite(redGain) || !double.IsFinite(blueGain))
            return Fail("edits must be finite numbers");
        s.SetEdits(new ProfileEdits(exposureOffset, redGain, blueGain));
        return 1;
    }

    /// <summary>Reads the edits into out[0] (exposure), out[1] (red gain), out[2] (blue gain).</summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_get_edits", CallConvs = [typeof(CallConvCdecl)])]
    public static int GetEdits(int handle, double* outThree)
    {
        if (!TryGet(handle, out var s)) return 0;
        var e = s.Edits;
        outThree[0] = e.ExposureOffset;
        outThree[1] = e.RedGain;
        outThree[2] = e.BlueGain;
        return 1;
    }

    /// <summary>
    /// Renders the file: kind 0 = original (the file's or loaded profile, no edits), 1 = modified (with the edits).
    /// scale = 1 for full resolution, or k for the 1/k preview. On success sets *buf (free with pc_free), *len
    /// (bytes, RGB8 sRGB) and the size.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_render", CallConvs = [typeof(CallConvCdecl)])]
    public static int Render(int handle, int kind, int scale, byte** buf, int* len, int* w, int* h)
    {
        if (!TryGet(handle, out var s)) return 0;
        if (kind is not (0 or 1)) return Fail("kind must be 0 (original) or 1 (modified)");
        if (scale < 1 || scale > 64) return Fail("scale must be from 1 to 64");
        try
        {
            var (rgb, rw, rh) = s.Render(kind, scale);
            byte* copy = (byte*)NativeMemory.Alloc((nuint)rgb.Length);
            rgb.AsSpan().CopyTo(new Span<byte>(copy, rgb.Length));
            *buf = copy;
            *len = rgb.Length;
            *w = rw;
            *h = rh;
            return 1;
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    /// <summary>Releases a buffer returned by pc_render.</summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_free", CallConvs = [typeof(CallConvCdecl)])]
    public static void Free(byte* buffer) => NativeMemory.Free(buffer);

    /// <summary>
    /// Sets the reference: RGB8 at the render's full size (w and h as pc_open reported), row order, len = w*h*3.
    /// The caller decodes, rotates and resizes the image; the reference is sampled like the preview.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_set_reference", CallConvs = [typeof(CallConvCdecl)])]
    public static int SetReference(int handle, byte* rgb, int len, int w, int h)
    {
        if (!TryGet(handle, out var s)) return 0;
        if (w != s.Width || h != s.Height) return Fail($"reference must be {s.Width} x {s.Height}, got {w} x {h}");
        if (len != (long)w * h * 3) return Fail("reference length must be width x height x 3");
        var copy = new byte[len];
        new ReadOnlySpan<byte>(rgb, len).CopyTo(copy);
        s.SetReference(copy);
        return 1;
    }

    /// <summary>Fits the exposure to the reference. Sets the edit; gives the offset and the mean dE (CIEDE2000).</summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_fit_exposure", CallConvs = [typeof(CallConvCdecl)])]
    public static int FitExposure(int handle, double* outOffset, double* outMeanDeltaE)
    {
        if (!TryGet(handle, out var s)) return 0;
        try
        {
            var r = s.FitExposure();
            if (r is null) return Fail("the fit needs a reference, and the file's own profile (not a loaded .dcp)");
            *outOffset = r.Value.Offset;
            *outMeanDeltaE = r.Value.MeanDeltaE;
            return 1;
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    /// <summary>Fits the red and blue gains to the reference, keeping the exposure.</summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_fit_white_balance", CallConvs = [typeof(CallConvCdecl)])]
    public static int FitWhiteBalance(int handle, double* outRed, double* outBlue, double* outMeanDeltaE)
    {
        if (!TryGet(handle, out var s)) return 0;
        try
        {
            var r = s.FitWhiteBalance();
            if (r is null) return Fail("the fit needs a reference, and the file's own profile (not a loaded .dcp)");
            *outRed = r.Value.Red;
            *outBlue = r.Value.Blue;
            *outMeanDeltaE = r.Value.MeanDeltaE;
            return 1;
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    /// <summary>The pixel at (x, y) in both renders: original[3] and modified[3], full resolution.</summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_probe", CallConvs = [typeof(CallConvCdecl)])]
    public static int Probe(int handle, int x, int y, byte* original, byte* modified)
    {
        if (!TryGet(handle, out var s)) return 0;
        if (x < 0 || y < 0 || x >= s.Width || y >= s.Height) return Fail("outside the image");
        try
        {
            var (o, m) = s.Probe(x, y);
            new ReadOnlySpan<byte>(o).CopyTo(new Span<byte>(original, 3));
            new ReadOnlySpan<byte>(m).CopyTo(new Span<byte>(modified, 3));
            return 1;
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    /// <summary>Uses a .dcp in place of the file's own profile (UTF-8 path).</summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_load_dcp", CallConvs = [typeof(CallConvCdecl)])]
    public static int LoadDcp(int handle, byte* utf8Path)
    {
        if (!TryGet(handle, out var s)) return 0;
        string path = Marshal.PtrToStringUTF8((IntPtr)utf8Path) ?? string.Empty;
        if (!File.Exists(path)) return Fail(".dcp file not found");
        try
        {
            using var stream = DngFileStream.OpenRead(path);
            s.LoadBase(DcpProfileReader.Read(stream));
            return 1;
        }
        catch (Exception ex)
        {
            return Fail("not a readable .dcp: " + ex.Message);
        }
    }

    /// <summary>Goes back to the file's own profile.</summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_clear_dcp", CallConvs = [typeof(CallConvCdecl)])]
    public static int ClearDcp(int handle)
    {
        if (!TryGet(handle, out var s)) return 0;
        s.LoadBase(null);
        return 1;
    }

    /// <summary>
    /// Status flags: bit 0 = a reference is loaded; bit 1 = a .dcp is loaded; bit 2 = the file has a profile.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_status", CallConvs = [typeof(CallConvCdecl)])]
    public static int Status(int handle, int* flags)
    {
        if (!TryGet(handle, out var s)) return 0;
        *flags = (s.HasReference ? 1 : 0) | (s.HasBaseProfile ? 2 : 0) | (s.Prepared.Profile is not null ? 4 : 0);
        return 1;
    }

    /// <summary>
    /// Saves: kind 0 = the tuned profile as .dcp, 1 = the edits as JSON, 2 = a copy of the file with the tuned
    /// profile embedded. The file must not be the source DNG.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "pc_export", CallConvs = [typeof(CallConvCdecl)])]
    public static int Export(int handle, int kind, byte* utf8Path)
    {
        if (!TryGet(handle, out var s)) return 0;
        string path = Marshal.PtrToStringUTF8((IntPtr)utf8Path) ?? string.Empty;
        try
        {
            string full = Path.GetFullPath(path);
            if (Directory.Exists(full)) return Fail("path is a folder");
            string? dir = Path.GetDirectoryName(full);
            if (dir is null || !Directory.Exists(dir)) return Fail("folder does not exist");
            if (string.Equals(full, Path.GetFullPath(s.SourcePath), StringComparison.OrdinalIgnoreCase))
                return Fail("refusing to overwrite the source file");

            switch (kind)
            {
                case 0:
                {
                    var tuned = s.TunedProfile();
                    if (tuned is null) return Fail("no profile to save");
                    using var ds = new DngStream(File.Create(full), bigEndian: false);
                    DcpProfileWriter.Write(ds, tuned, bigEndian: false);
                    return 1;
                }
                case 1:
                {
                    string json = "{\"exposureOffset\":" + s.Edits.ExposureOffset.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "}";
                    File.WriteAllText(full, json);
                    return 1;
                }
                case 2:
                {
                    var tuned = s.TunedProfile();
                    if (tuned is null) return Fail("no profile to embed");
                    using var src = DngFileStream.OpenRead(s.SourcePath);
                    var container = DngContainer.Parse(src);
                    using var dest = new DngStream(File.Create(full), container.Header.BigEndian);
                    DngCopier.Copy(src, container, dest, tuned);
                    return 1;
                }
                default:
                    return Fail("kind must be 0 (dcp), 1 (json) or 2 (dng)");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Fail("could not write the file: " + ex.Message);
        }
    }

    /// <summary>Copies the last error message (UTF-8, NUL-terminated) into buf. Returns the byte count needed.</summary>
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

    private static bool TryGet(int handle, out Session session)
    {
        lock (Gate)
        {
            if (Sessions.TryGetValue(handle, out var s)) { session = s; return true; }
        }
        session = null!;
        Fail("no open file with that handle");
        return false;
    }

    private static int Fail(string message)
    {
        _lastError = message;
        return 0;
    }
}
