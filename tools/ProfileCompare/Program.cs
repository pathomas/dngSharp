// Profile compare tool, viewer (plan T1). A local ASP.NET Core server that opens a DNG, renders it
// with the C# port, and shows the original and an edited render side by side. The page is in wwwroot.
//
// Endpoints:
//   POST /session                 {"path": "file.dng"}        -> {id, width, height}
//   GET  /render/{id}/{kind}      kind = original | modified; ?scale=N (nearest sample, 1 = full)  -> PNG
//   GET  /edits/{id}              -> {exposureOffset}
//   PUT  /edits/{id}              {exposureOffset}            -> 204
//   GET  /probe/{id}?x=&y=        full-resolution RGB8 of both renders at (x, y)
//
// Renders are cached: the full-resolution original once per session, the full-resolution modified
// per edit state. A scaled render is a sample of the cached full render.

using System.Collections.Concurrent;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Codecs.LosslessJpeg;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Writer;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Jxl;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Preview;
using DngSharp.Dng.Sdk.Render;

var app = WebApplication.CreateBuilder(args).Build();
app.UseDefaultFiles();
app.UseStaticFiles();

var sessions = new ConcurrentDictionary<string, Session>();

app.MapPost("/session", (OpenRequest req) =>
{
    if (string.IsNullOrWhiteSpace(req.Path) || !File.Exists(req.Path))
        return Results.BadRequest(new { error = "file not found" });

    using var stream = DngFileStream.OpenRead(req.Path);
    var container = DngContainer.Parse(stream);
    var registry = new CodecRegistry();
    registry.Register(new UncompressedDecoder());
    registry.Register(new DeflateDecoder());
    registry.Register(new LosslessJpegDecoder());
    if (JxlDecoder.IsAvailable) registry.Register(new JxlDecoder());
    var prepared = DngRenderer.Prepare(stream, container, registry);

    var session = new Session(prepared) { SourcePath = req.Path };
    sessions[session.Id] = session;
    return Results.Ok(new { id = session.Id, width = session.Width, height = session.Height });
});

app.MapGet("/render/{id}/{kind}", (string id, string kind, int scale = 1) =>
{
    if (!sessions.TryGetValue(id, out var session)) return Results.NotFound();
    if (scale < 1 || scale > 64) return Results.BadRequest(new { error = "scale must be from 1 to 64" });

    if (kind is not ("original" or "modified")) return Results.NotFound();

    // Scaled renders come from a preview negative (every scale-th Stage 3 pixel), so they cost about 1/scale².
    var (rgb, w, h) = session.Render(kind, scale);
    return Results.File(PngEncoder.Encode(rgb, w, h), "image/png");
});

app.MapGet("/edits/{id}", (string id) =>
    sessions.TryGetValue(id, out var s)
        ? Results.Ok(new { exposureOffset = s.Edits.ExposureOffset, redGain = s.Edits.RedGain, blueGain = s.Edits.BlueGain })
        : Results.NotFound());

app.MapPut("/edits/{id}", (string id, EditsRequest req) =>
{
    if (!sessions.TryGetValue(id, out var session)) return Results.NotFound();
    session.SetEdits(new ProfileEdits(req.ExposureOffset, req.RedGain, req.BlueGain));
    return Results.NoContent();
});

app.MapGet("/probe/{id}", (string id, int x, int y) =>
{
    if (!sessions.TryGetValue(id, out var session)) return Results.NotFound();
    if (x < 0 || y < 0 || x >= session.Width || y >= session.Height)
        return Results.BadRequest(new { error = "outside the image" });

    var o = session.Original();
    var m = session.Modified();
    int i = (y * session.Width + x) * 3;
    return Results.Ok(new
    {
        original = new[] { (int)o[i], o[i + 1], o[i + 2] },
        modified = new[] { (int)m[i], m[i + 1], m[i + 2] },
    });
});

// Reference image (T2): decoded with SkiaSharp. It is compared at the preview grid when fitting.
app.MapPost("/reference/{id}", (string id, ReferenceRequest req) =>
{
    if (!sessions.TryGetValue(id, out var session)) return Results.NotFound();
    if (string.IsNullOrWhiteSpace(req.Path) || !File.Exists(req.Path))
        return Results.BadRequest(new { error = "reference file not found" });
    var decoded = SkiaSharp.SKBitmap.Decode(req.Path);
    if (decoded is null) return Results.BadRequest(new { error = "reference could not be decoded" });
    // The DNG's orientation is metadata the port does not apply, so a reference may need turning to match.
    var bitmap = req.Degrees switch
    {
        90 => BitmapRotation.Rotate(decoded, clockwise: true),
        270 => BitmapRotation.Rotate(decoded, clockwise: false),
        _ => decoded,
    };
    if (!ReferenceEquals(bitmap, decoded)) decoded.Dispose();
    if (bitmap is null) return Results.BadRequest(new { error = "reference could not be decoded" });
    session.SetReference(bitmap);
    return Results.Ok(new { width = bitmap.Width, height = bitmap.Height });
});

// Auto-fit (T2, first step): the exposure offset that brings the preview render closest to the reference.
app.MapPost("/fit/{id}", (string id) =>
{
    if (!sessions.TryGetValue(id, out var session)) return Results.NotFound();
    var result = session.FitExposure();
    if (result is null) return Results.BadRequest(new { error = "load a reference first; the fit needs the file's own profile, not a loaded .dcp" });
    return Results.Ok(new { exposureOffset = result.Value.Offset, meanDeltaE = result.Value.MeanDeltaE });
});

app.MapPost("/fit-wb/{id}", (string id) =>
{
    if (!sessions.TryGetValue(id, out var session)) return Results.NotFound();
    var result = session.FitWhiteBalance();
    if (result is null) return Results.BadRequest(new { error = "load a reference first; the fit needs the file's own profile, not a loaded .dcp" });
    return Results.Ok(new { redGain = result.Value.Red, blueGain = result.Value.Blue, meanDeltaE = result.Value.MeanDeltaE });
});

// Profile in and out (T4). A .dcp is loaded as the profile to tune; the tuned profile is saved as .dcp,
// the edits as JSON, or a copy of the source DNG with the tuned profile embedded.
app.MapPost("/profile/{id}/load", (string id, OpenRequest req) =>
{
    if (!sessions.TryGetValue(id, out var session)) return Results.NotFound();
    // An empty path clears the loaded .dcp: the edits then start from the file's own profile again.
    if (string.IsNullOrWhiteSpace(req.Path))
    {
        session.LoadBase(null);
        return Results.Ok(new { name = (string?)null });
    }
    if (!File.Exists(req.Path))
        return Results.BadRequest(new { error = ".dcp file not found" });
    try
    {
        using var stream = DngFileStream.OpenRead(req.Path);
        var profile = DcpProfileReader.Read(stream);
        session.LoadBase(profile);
        return Results.Ok(new { name = profile.Name });
    }
    catch (Exception ex) when (ex is IOException or InvalidDataException or DngSharp.Dng.Sdk.Errors.DngException)
    {
        return Results.BadRequest(new { error = "not a readable .dcp: " + ex.Message });
    }
});

app.MapPost("/export/{id}", (string id, ExportRequest req) =>
{
    if (!sessions.TryGetValue(id, out var session)) return Results.NotFound();
    if (string.IsNullOrWhiteSpace(req.Path)) return Results.BadRequest(new { error = "path is required" });
    string full;
    try { full = Path.GetFullPath(req.Path); }
    catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
    {
        return Results.BadRequest(new { error = "invalid path" });
    }
    var dir = Path.GetDirectoryName(full);
    if (dir is null || !Directory.Exists(dir)) return Results.BadRequest(new { error = "folder does not exist" });
    if (Directory.Exists(full)) return Results.BadRequest(new { error = "path is a folder" });
    if (!string.IsNullOrEmpty(session.SourcePath) &&
        string.Equals(full, Path.GetFullPath(session.SourcePath), StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new { error = "refusing to overwrite the source file" });
    try
    {
        return WriteExport(session, req.Kind, full);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        return Results.BadRequest(new { error = "could not write the file: " + ex.Message });
    }
});

static IResult WriteExport(Session session, string kind, string path)
{
    switch (kind)
    {
        case "dcp":
        {
            var tuned = session.TunedProfile();
            if (tuned is null) return Results.BadRequest(new { error = "no profile to save" });
            using var ds = new DngStream(File.Create(path), bigEndian: false);
            DcpProfileWriter.Write(ds, tuned, bigEndian: false);
            return Results.Ok(new { saved = path });
        }
        case "json":
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new { exposureOffset = session.Edits.ExposureOffset }));
            return Results.Ok(new { saved = path });
        case "dng":
        {
            var tuned = session.TunedProfile();
            if (tuned is null || string.IsNullOrEmpty(session.SourcePath)) return Results.BadRequest(new { error = "no DNG to copy" });
            using var src = DngFileStream.OpenRead(session.SourcePath);
            var container = DngContainer.Parse(src);
            using var dest = new DngStream(File.Create(path), container.Header.BigEndian);
            DngCopier.Copy(src, container, dest, tuned);
            return Results.Ok(new { saved = path });
        }
        default:
            return Results.BadRequest(new { error = "kind must be dcp, json or dng" });
    }
}

app.Run();

sealed record OpenRequest(string Path);

sealed record ReferenceRequest(string Path, int Degrees);

sealed record EditsRequest(double ExposureOffset, double RedGain = 1.0, double BlueGain = 1.0);

sealed record ExportRequest(string Kind, string Path);

// One open image: the prepared negative, the current edits, and the cached full-resolution renders.
sealed class Session
{
    private readonly object _gate = new();

    public Session(PreparedNegative prepared)
    {
        Prepared = prepared;
        Width = (int)prepared.Stage3.Bounds.W;
        Height = (int)prepared.Stage3.Bounds.H;
    }

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public PreparedNegative Prepared { get; }
    public int Width { get; }
    public int Height { get; }
    public ProfileEdits Edits { get; private set; } = new();

    public void SetEdits(ProfileEdits edits)
    {
        lock (_gate) Edits = edits;
    }

    /// <summary>The full-resolution original render (the source profile), rendered once.</summary>
    public byte[] Original() => Render("original", 1).Rgb;

    /// <summary>The full-resolution render with the current edits. Re-rendered only when the edits change.</summary>
    public byte[] Modified() => Render("modified", 1).Rgb;

    private readonly Dictionary<int, PreparedNegative> _negatives = new();
    private readonly Dictionary<string, byte[]> _renders = new();

    /// <summary>
    /// The render of <paramref name="kind"/> ("original" or "modified") at 1/<paramref name="k"/> scale, from
    /// the preview negative for k (the full negative for k = 1). Cached per kind, scale and edit state.
    /// </summary>
    public (byte[] Rgb, int W, int H) Render(string kind, int k)
    {
        lock (_gate)
        {
            string state = $"{Edits.ExposureOffset:R}/{Edits.RedGain:R}/{Edits.BlueGain:R}";
            string key = kind == "modified" ? $"modified/{k}/{state}" : $"original/{k}";
            // Keep only the renders of the current edit state: a full render is large, and old states are never reused.
            if (kind == "modified")
                foreach (var stale in _renders.Keys.Where(x => x.StartsWith("modified/") && !x.EndsWith($"/{state}")).ToList())
                    _renders.Remove(stale);
            if (!_renders.TryGetValue(key, out var rgb))
            {
                var profile = kind == "modified" && BaseProfile is { } p ? Edits.Apply(p) : null;
                var negative = kind == "modified" ? Edits.ApplyGains(Negative(k)) : Negative(k);
                rgb = DngRenderer.RenderRgb8(negative, new RenderSettings(ProfileOverride: profile));
                _renders[key] = rgb;
            }
            return (rgb, (Width + k - 1) / k, (Height + k - 1) / k);
        }
    }

    public string SourcePath { get; init; } = string.Empty;

    /// The profile a loaded .dcp provides in place of the file's own (null: the file's profile).
    private DngCameraProfile? _baseProfile;

    public void LoadBase(DngCameraProfile? profile)
    {
        lock (_gate)
        {
            _baseProfile = profile;
            _renders.Clear();
        }
    }

    /// The profile edits start from: the loaded .dcp, else the file's own profile.
    public DngCameraProfile? BaseProfile => _baseProfile ?? Prepared.Profile;

    /// The tuned profile: the base with the edits applied. Null when there is no profile.
    public DngCameraProfile? TunedProfile()
    {
        lock (_gate) return BaseProfile is { } b ? Edits.Apply(b) : null;
    }

    private SkiaSharp.SKBitmap? _reference;

    /// <summary>The scale the fit runs at: the 1/8 preview (about 1/64 of the pixels of a full render).</summary>
    private const int FitScale = 8;

    public void SetReference(SkiaSharp.SKBitmap bitmap)
    {
        lock (_gate)
        {
            _reference?.Dispose();
            _reference = bitmap;
        }
    }

    /// <summary>
    /// Fits the exposure offset to the reference on the preview grid and sets it as the edit. Returns null
    /// when there is no reference or no profile. The result is the offset and the mean CIEDE2000 of the
    /// fitted preview against the reference.
    /// </summary>
    public (double Offset, double MeanDeltaE)? FitExposure()
    {
        lock (_gate)
        {
            // The fit works on the file's own profile, so it does not run while a .dcp is loaded in its place.
            if (_reference is null || Prepared.Profile is null || _baseProfile is not null) return null;

            var negative = Edits.ApplyGains(Negative(FitScale));
            var reference = ReferenceRgb8(FitScale);
            double offset = ProfileFit.FitExposureOffset(negative, reference);
            Edits = Edits with { ExposureOffset = offset };

            var rgb = DngRenderer.RenderRgb8(negative,
                new RenderSettings(ProfileOverride: Edits.Apply(Prepared.Profile)));
            return (offset, ProfileFit.MeanDeltaE(rgb, reference));
        }
    }

    /// <summary>Fits the red and blue white-balance gains to the reference, keeping the exposure. Null when no fit is possible.</summary>
    public (double Red, double Blue, double MeanDeltaE)? FitWhiteBalance()
    {
        lock (_gate)
        {
            if (_reference is null || Prepared.Profile is null || _baseProfile is not null) return null;

            var negative = Edits.ApplyGains(Negative(FitScale));
            var reference = ReferenceRgb8(FitScale);
            var (red, blue) = ProfileFit.FitWhiteBalance(Negative(FitScale), reference, Edits.ExposureOffset);
            Edits = Edits with { RedGain = red, BlueGain = blue };

            var edited = Edits.ApplyGains(Negative(FitScale));
            var rgb = DngRenderer.RenderRgb8(edited,
                new RenderSettings(ProfileOverride: Edits.Apply(Prepared.Profile)));
            return (red, blue, ProfileFit.MeanDeltaE(rgb, reference));
        }
    }

    /// <summary>
    /// The reference on the preview grid of scale <paramref name="k"/>, as RGB8. A reference of another size
    /// is first scaled to the render's size; then the same pixels are taken as the preview takes (every
    /// k-th, starting at the top-left), so the two grids line up pixel for pixel.
    /// </summary>
    private byte[] ReferenceRgb8(int k)
    {
        var full = _reference!;
        // A reference of another size is stretched to the render size (no aspect check: the user supplies the match).
        SkiaSharp.SKBitmap? scaled = null;
        if (full.Width != Width || full.Height != Height)
        {
            var info = new SkiaSharp.SKImageInfo(Width, Height, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Opaque);
            scaled = full.Resize(info, new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear));
            full = scaled ?? throw new InvalidOperationException("reference could not be resized");
        }
        try
        {
            return SampleGrid(full, k);
        }
        finally
        {
            scaled?.Dispose();
        }
    }

    private byte[] SampleGrid(SkiaSharp.SKBitmap full, int k)
    {

        int w = (Width + k - 1) / k, h = (Height + k - 1) / k;
        var rgb = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var c = full.GetPixel(Math.Min(x * k, Width - 1), Math.Min(y * k, Height - 1));
                int d = (y * w + x) * 3;
                rgb[d] = c.Red;
                rgb[d + 1] = c.Green;
                rgb[d + 2] = c.Blue;
            }
        return rgb;
    }

    private PreparedNegative Negative(int k)
    {
        if (k == 1) return Prepared;
        if (!_negatives.TryGetValue(k, out var negative))
        {
            negative = PreviewSubsample.Subsample(Prepared, k);
            _negatives[k] = negative;
        }
        return negative;
    }
}

// Turns a bitmap a quarter turn (new bitmap; the caller disposes the old one).
static class BitmapRotation
{
    public static SkiaSharp.SKBitmap Rotate(SkiaSharp.SKBitmap src, bool clockwise)
{
    var dst = new SkiaSharp.SKBitmap(src.Height, src.Width);
    using var canvas = new SkiaSharp.SKCanvas(dst);
    canvas.Clear(SkiaSharp.SKColors.Black);
    canvas.Translate(dst.Width / 2f, dst.Height / 2f);
    canvas.RotateDegrees(clockwise ? 90 : -90);
    canvas.Translate(-src.Width / 2f, -src.Height / 2f);
    canvas.DrawBitmap(src, 0, 0, new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Nearest, SkiaSharp.SKMipmapMode.None));
    return dst;
}
}
