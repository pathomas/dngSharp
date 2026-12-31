using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Math;

namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// Applies one 3D RGB table to linear ProPhoto RGB. Mirrors
/// <c>dng_rgb_to_rgb_table_data</c> and <c>RefRGBtoRGBTable3D</c> (dng_big_table.cpp,
/// dng_reference.cpp): the pixel is taken to the table's primaries, encoded with the
/// table's gamma, looked up with tetrahedral interpolation on the grid, decoded, and
/// taken back to ProPhoto. Gamut extension keeps the part of the colour outside the
/// table's gamut. A mask blends the result with the input.
/// </summary>
public sealed class RgbTableTransform
{
    private readonly RgbTable _table;
    private readonly DngMatrix? _encode;   // ProPhoto -> table primaries (null when ProPhoto)
    private readonly DngMatrix? _decode;   // table primaries -> ProPhoto
    private readonly Func<double, double>? _encodeGamma;
    private readonly Func<double, double>? _decodeGamma;
    private readonly bool _extendGamut;
    private readonly int _gammaKind;       // GammaKind codes, see RgbTableGpuPlan

    public RgbTableTransform(RgbTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        _table = table;
        _extendGamut = table.Gamut == RgbTableGamut.Extend;
        _gammaKind = table.Gamma switch
        {
            RgbTableGamma.Srgb => RgbTableGpuPlan.GammaSrgb,
            RgbTableGamma.Gamma18 => RgbTableGpuPlan.GammaPower18,
            RgbTableGamma.Gamma22 => RgbTableGpuPlan.GammaPower22,
            RgbTableGamma.Rec2020 => RgbTableGpuPlan.GammaRec709,
            _ => RgbTableGpuPlan.GammaNone,
        };

        var space = table.Primaries switch
        {
            RgbTablePrimaries.Srgb => (OutputColorSpace?)OutputColorSpace.Srgb,
            RgbTablePrimaries.AdobeRgb => OutputColorSpace.AdobeRgb,
            RgbTablePrimaries.DisplayP3 => OutputColorSpace.DisplayP3,
            RgbTablePrimaries.Rec2020 => OutputColorSpace.Rec2020,
            _ => null,   // ProPhoto: no matrix
        };
        if (space is { } cs)
        {
            _encode = Stage3Renderer.ProPhotoToOutputSpace(cs);
            _decode = DngMatrix.Invert(_encode);
        }

        switch (table.Gamma)
        {
            case RgbTableGamma.Srgb:
                _encodeGamma = SrgbEncode;
                _decodeGamma = SrgbDecode;
                break;
            case RgbTableGamma.Gamma18:
                _encodeGamma = x => Power(x, 1.0 / 1.8);
                _decodeGamma = x => Power(x, 1.8);
                break;
            case RgbTableGamma.Gamma22:
                _encodeGamma = x => Power(x, 1.0 / 2.2);
                _decodeGamma = x => Power(x, 2.2);
                break;
            case RgbTableGamma.Rec2020:
                _encodeGamma = Rec709Encode;
                _decodeGamma = Rec709Decode;
                break;
            default:   // linear
                _encodeGamma = null;
                _decodeGamma = null;
                break;
        }
    }

    /// <summary>The table this transform applies.</summary>
    public RgbTable Table => _table;

    /// <summary>
    /// The transform as plain data for the GPU kernel: the normalised samples, the two matrices and the
    /// gamma and gamut flags. The same plan serves SDR and HDR: the kernel applies the overrange rules of
    /// <see cref="Apply"/> itself.
    /// </summary>
    public RgbTableGpuPlan GpuPlan()
    {
        var samples = new float[_table.Samples.Length];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = _table.Samples[i] / 65535f;

        return new RgbTableGpuPlan(
            _table.Divisions,
            samples,
            _gammaKind,
            _encode is not null,
            _encode is null ? new double[9] : Flatten(_encode),
            _decode is not null,
            _decode is null ? new double[9] : Flatten(_decode),
            _extendGamut);
    }

    private static double[] Flatten(DngMatrix m)
    {
        var f = new double[9];
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                f[r * 3 + c] = m[r, c];
        return f;
    }

    /// <summary>
    /// Applies the table in place. <paramref name="mask"/> is the semantic mask weight
    /// (1 = fully inside the table, 0 = input unchanged). With <paramref name="overrange"/>
    /// the values above 1 are carried through the overrange encoding (HDR profiles).
    /// </summary>
    public void Apply(ref double r, ref double g, ref double b, double mask = 1.0, bool overrange = false)
    {
        // Non-finite input (NaN, infinity) is made finite first: NaN becomes 0, large values are capped.
        r = Finite(r);
        g = Finite(g);
        b = Finite(b);
        double srcR = r, srcG = g, srcB = b;

        // Matrix and overrange (native: an overrange table without a matrix uses identity).
        bool hasMatrix = _encode is not null || overrange;
        bool hasGamut = _extendGamut || (_encode is null && overrange);
        double dR = 0, dG = 0, dB = 0;

        if (hasMatrix)
        {
            double rr = r, gg = g, bb = b;
            if (_encode is { } em)
            {
                rr = em[0, 0] * r + em[0, 1] * g + em[0, 2] * b;
                gg = em[1, 0] * r + em[1, 1] * g + em[1, 2] * b;
                bb = em[2, 0] * r + em[2, 1] * g + em[2, 2] * b;
            }
            if (overrange)
            {
                rr = HdrEncoding.Encode(System.Math.Max(rr, 0.0));
                gg = HdrEncoding.Encode(System.Math.Max(gg, 0.0));
                bb = HdrEncoding.Encode(System.Math.Max(bb, 0.0));
            }
            r = Pin01(rr);
            g = Pin01(gg);
            b = Pin01(bb);
            if (hasGamut)
            {
                dR = rr - r;
                dG = gg - g;
                dB = bb - b;
            }
        }

        if (_encodeGamma is { } eg)
        {
            r = eg(r);
            g = eg(g);
            b = eg(b);
        }

        Lookup(r, g, b, out double r0, out double g0, out double b0);
        r = r0;
        g = g0;
        b = b0;

        if (_decodeGamma is { } dg)
        {
            r = dg(r);
            g = dg(g);
            b = dg(b);
        }

        if (hasMatrix)
        {
            if (hasGamut)
            {
                r += dR;
                g += dG;
                b += dB;
            }
            if (overrange)
            {
                r = HdrEncoding.Decode(System.Math.Max(r, 0.0));
                g = HdrEncoding.Decode(System.Math.Max(g, 0.0));
                b = HdrEncoding.Decode(System.Math.Max(b, 0.0));
            }
            double rDst = _decode is { } dm ? dm[0, 0] * r + dm[0, 1] * g + dm[0, 2] * b : r;
            double gDst = _decode is { } dm2 ? dm2[1, 0] * r + dm2[1, 1] * g + dm2[1, 2] * b : g;
            double bDst = _decode is { } dm3 ? dm3[2, 0] * r + dm3[2, 1] * g + dm3[2, 2] * b : b;
            if (!overrange)
            {
                rDst = Pin01(rDst);
                gDst = Pin01(gDst);
                bDst = Pin01(bDst);
            }
            r = rDst;
            g = gDst;
            b = bDst;
        }

        // Mask blend against the input (native Lerp with the semantic mask).
        r = srcR + mask * (r - srcR);
        g = srcG + mask * (g - srcG);
        b = srcB + mask * (b - srcB);
    }

    /// <summary>
    /// Tetrahedral lookup at (r, g, b) in 0..1 of the table's encoded domain. The fractions are
    /// sorted to pick one of six tetrahedra, as native does; the samples are 16-bit.
    /// </summary>
    private void Lookup(double r, double g, double b, out double r0, out double g0, out double b0)
    {
        int d = _table.Divisions;
        double scale = d - 1;
        int maxIndex = d - 2;
        var s = _table.Samples;

        double rScaled = r * scale, gScaled = g * scale, bScaled = b * scale;
        int ri = System.Math.Clamp((int)rScaled, 0, maxIndex);
        int gi = System.Math.Clamp((int)gScaled, 0, maxIndex);
        int bi = System.Math.Clamp((int)bScaled, 0, maxIndex);
        double rf = rScaled - ri, gf = gScaled - gi, bf = bScaled - bi;

        // Vertex offsets in grid entries: b step, g step, r step.
        const int e001 = 1;
        int e010 = d;
        int e100 = d * d;
        int e011 = e010 + e001, e101 = e100 + e001, e110 = e100 + e010, e111 = e110 + e001;

        int off1, off2;
        double f1, f2, f3;
        if (gf >= rf)
        {
            if (bf >= gf) { off1 = e001; off2 = e011; f1 = bf; f2 = gf; f3 = rf; }
            else if (bf >= rf) { off1 = e010; off2 = e011; f1 = gf; f2 = bf; f3 = rf; }
            else { off1 = e010; off2 = e110; f1 = gf; f2 = rf; f3 = bf; }
        }
        else
        {
            if (bf >= rf) { off1 = e001; off2 = e101; f1 = bf; f2 = rf; f3 = gf; }
            else if (bf >= gf) { off1 = e100; off2 = e101; f1 = rf; f2 = bf; f3 = gf; }
            else { off1 = e100; off2 = e110; f1 = rf; f2 = gf; f3 = bf; }
        }

        double w0 = 1.0 - f1, w1 = f1 - f2, w2 = f2 - f3;
        int baseEntry = ri * e100 + gi * e010 + bi * e001;

        double Channel(int c)
        {
            double v0 = s[baseEntry * 3 + c];
            double v1 = s[(baseEntry + off1) * 3 + c];
            double v2 = s[(baseEntry + off2) * 3 + c];
            double v3 = s[(baseEntry + e111) * 3 + c];
            return (w0 * v0 + w1 * v1 + w2 * v2 + f3 * v3) / 65535.0;
        }

        r0 = Channel(0);
        g0 = Channel(1);
        b0 = Channel(2);
    }

    private static double Finite(double x) => double.IsNaN(x) ? 0.0 : System.Math.Clamp(x, -1e30, 1e30);

    private static double Pin01(double x) => double.IsNaN(x) ? 0.0 : System.Math.Clamp(x, 0.0, 1.0);

    private static double Power(double x, double e) => System.Math.Pow(System.Math.Max(x, 0.0), e);

    private static double SrgbEncode(double x) => Stage3Renderer.SrgbGamma(Pin01(x));

    private static double SrgbDecode(double e)
    {
        e = Pin01(e);
        return e <= 0.04045 ? e / 12.92 : System.Math.Pow((e + 0.055) / 1.055, 2.4);
    }

    private static double Rec709Encode(double x)
    {
        x = Pin01(x);
        return x < 0.018 ? 4.5 * x : 1.099 * System.Math.Pow(x, 0.45) - 0.099;
    }

    private static double Rec709Decode(double e)
    {
        e = Pin01(e);
        return e < 0.081 ? e / 4.5 : System.Math.Pow((e + 0.099) / 1.099, 1.0 / 0.45);
    }
}
