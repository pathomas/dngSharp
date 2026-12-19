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

    var session = new Session(prepared);
    sessions[session.Id] = session;
    return Results.Ok(new { id = session.Id, width = session.Width, height = session.Height });
});

app.MapGet("/render/{id}/{kind}", (string id, string kind, int scale = 1) =>
{
    if (!sessions.TryGetValue(id, out var session)) return Results.NotFound();
    if (scale < 1) return Results.BadRequest(new { error = "scale must be 1 or more" });

    if (kind is not ("original" or "modified")) return Results.NotFound();

    // Scaled renders come from a preview negative (every scale-th Stage 3 pixel), so they cost about 1/scale².
    var (rgb, w, h) = session.Render(kind, scale);
    return Results.File(PngEncoder.Encode(rgb, w, h), "image/png");
});

app.MapGet("/edits/{id}", (string id) =>
    sessions.TryGetValue(id, out var s)
        ? Results.Ok(new { exposureOffset = s.Edits.ExposureOffset })
        : Results.NotFound());

app.MapPut("/edits/{id}", (string id, EditsRequest req) =>
{
    if (!sessions.TryGetValue(id, out var session)) return Results.NotFound();
    session.SetEdits(new ProfileEdits(req.ExposureOffset));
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

app.Run();

sealed record OpenRequest(string Path);

sealed record EditsRequest(double ExposureOffset);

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
            string key = kind == "modified" ? $"modified/{k}/{Edits.ExposureOffset:R}" : $"original/{k}";
            if (!_renders.TryGetValue(key, out var rgb))
            {
                var profile = kind == "modified" && Prepared.Profile is { } p ? Edits.Apply(p) : null;
                rgb = DngRenderer.RenderRgb8(Negative(k), new RenderSettings(ProfileOverride: profile));
                _renders[key] = rgb;
            }
            return (rgb, (Width + k - 1) / k, (Height + k - 1) / k);
        }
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
