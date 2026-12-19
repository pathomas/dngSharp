// One open file for the Electron shell: the prepared negative, the edits, the loaded .dcp (if any), the
// reference, and the cached renders. The same logic as the server tool's session (tools/ProfileCompare),
// without SkiaSharp: the reference arrives as RGB8 already at the render's size.
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;

namespace DngSharp.ProfileCompareNative;

internal sealed class Session
{
    private readonly object _gate = new();
    private readonly Dictionary<int, PreparedNegative> _negatives = new();
    private readonly Dictionary<string, byte[]> _renders = new();

    /// <summary>The scale the fits run at: the 1/8 preview.</summary>
    private const int FitScale = 8;

    private DngCameraProfile? _baseProfile;
    private byte[]? _reference;

    public Session(PreparedNegative prepared, string sourcePath)
    {
        Prepared = prepared;
        SourcePath = sourcePath;
        Width = (int)prepared.Stage3.Bounds.W;
        Height = (int)prepared.Stage3.Bounds.H;
    }

    public PreparedNegative Prepared { get; }
    public string SourcePath { get; }
    public int Width { get; }
    public int Height { get; }
    public ProfileEdits Edits { get; private set; } = new();

    public bool HasReference => _reference is not null;
    public bool HasBaseProfile => _baseProfile is not null;

    /// <summary>The profile the edits start from: the loaded .dcp, else the file's own profile.</summary>
    public DngCameraProfile? BaseProfile => _baseProfile ?? Prepared.Profile;

    public void SetEdits(ProfileEdits edits)
    {
        lock (_gate) Edits = edits;
    }

    public void LoadBase(DngCameraProfile? profile)
    {
        lock (_gate)
        {
            _baseProfile = profile;
            _renders.Clear();
        }
    }

    /// <summary>Takes RGB8 at the render's full size, in row order.</summary>
    public void SetReference(byte[] rgb)
    {
        lock (_gate) _reference = rgb;
    }

    /// <summary>The render of "original" (kind 0) or "modified" (kind 1) at 1/k, as RGB8. Cached per state.</summary>
    public (byte[] Rgb, int W, int H) Render(int kind, int k)
    {
        lock (_gate)
        {
            bool modified = kind == 1;
            string state = $"{Edits.ExposureOffset:R}/{Edits.RedGain:R}/{Edits.BlueGain:R}";
            string key = modified ? $"modified/{k}/{state}" : $"original/{k}";
            if (modified)
                foreach (var stale in _renders.Keys.Where(x => x.StartsWith("modified/") && !x.EndsWith($"/{state}")).ToList())
                    _renders.Remove(stale);
            if (!_renders.TryGetValue(key, out var rgb))
            {
                var profile = modified && BaseProfile is { } p ? Edits.Apply(p) : null;
                var negative = modified ? Edits.ApplyGains(Negative(k)) : Negative(k);
                rgb = DngRenderer.RenderRgb8(negative, new RenderSettings(ProfileOverride: profile));
                _renders[key] = rgb;
            }
            return (rgb, (Width + k - 1) / k, (Height + k - 1) / k);
        }
    }

    /// <summary>The source profile's render and the modified render at one full-resolution pixel.</summary>
    public (byte[] Original, byte[] Modified) Probe(int x, int y)
    {
        var o = Render(0, 1).Rgb;
        var m = Render(1, 1).Rgb;
        int i = (y * Width + x) * 3;
        return (new[] { o[i], o[i + 1], o[i + 2] }, new[] { m[i], m[i + 1], m[i + 2] });
    }

    /// <summary>Fits the exposure offset on the preview grid and keeps it as the edit. Null when no fit is possible.</summary>
    public (double Offset, double MeanDeltaE)? FitExposure()
    {
        lock (_gate)
        {
            if (_reference is null || Prepared.Profile is null || _baseProfile is not null) return null;
            var negative = Edits.ApplyGains(Negative(FitScale));
            var reference = ReferenceGrid(FitScale);
            double offset = ProfileFit.FitExposureOffset(negative, reference);
            Edits = Edits with { ExposureOffset = offset };
            var rgb = DngRenderer.RenderRgb8(negative, new RenderSettings(ProfileOverride: Edits.Apply(Prepared.Profile)));
            return (offset, ProfileFit.MeanDeltaE(rgb, reference));
        }
    }

    /// <summary>Fits the red and blue gains, keeping the exposure. Null when no fit is possible.</summary>
    public (double Red, double Blue, double MeanDeltaE)? FitWhiteBalance()
    {
        lock (_gate)
        {
            if (_reference is null || Prepared.Profile is null || _baseProfile is not null) return null;
            var reference = ReferenceGrid(FitScale);
            var (red, blue) = ProfileFit.FitWhiteBalance(Negative(FitScale), reference, Edits.ExposureOffset);
            Edits = Edits with { RedGain = red, BlueGain = blue };
            var edited = Edits.ApplyGains(Negative(FitScale));
            var rgb = DngRenderer.RenderRgb8(edited, new RenderSettings(ProfileOverride: Edits.Apply(Prepared.Profile)));
            return (red, blue, ProfileFit.MeanDeltaE(rgb, reference));
        }
    }

    /// <summary>The tuned profile (base with the edits), or null when there is no profile.</summary>
    public DngCameraProfile? TunedProfile()
    {
        lock (_gate) return BaseProfile is { } b ? Edits.Apply(b) : null;
    }

    /// <summary>The reference sampled on the preview grid of scale k, the same pixels the preview takes.</summary>
    private byte[] ReferenceGrid(int k)
    {
        var full = _reference ?? throw new InvalidOperationException("no reference loaded");
        int w = (Width + k - 1) / k, h = (Height + k - 1) / k;
        var rgb = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int sx = Math.Min(x * k, Width - 1), sy = Math.Min(y * k, Height - 1);
                int s = (sy * Width + sx) * 3, d = (y * w + x) * 3;
                rgb[d] = full[s];
                rgb[d + 1] = full[s + 1];
                rgb[d + 2] = full[s + 2];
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
