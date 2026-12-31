using ILGPU;
using ILGPU.Algorithms;

namespace DngSharp.Dng.Sdk.Gpu;

/// <summary>Per-launch parameters for <see cref="GpuKernels.Linearize"/>.</summary>
public struct LinearizeParams
{
    public int Width;
    public int Height;
    public int Planes;
    public int RepeatRows;
    public int RepeatCols;
    /// <summary>1 when <see cref="RepeatRows"/>/<see cref="RepeatCols"/> tile a black-level pattern; 0 → per-plane black.</summary>
    public int HasRepeat;
    /// <summary>1 when the <c>ushort</c> source holds IEEE binary16 bit patterns (<c>PixelType.Float16</c>); 0 → integer samples.</summary>
    public int IsHalf;
}

/// <summary>Per-launch parameters for <see cref="GpuKernels.Demosaic"/>.</summary>
public struct DemosaicParams
{
    public int Width;
    public int Height;
    /// <summary>CFA colour (0=R, 1=G, 2=B) at pattern cell (row&amp;1, col&amp;1).</summary>
    public int P00, P01, P10, P11;
}

/// <summary>Per-launch parameters for <see cref="GpuKernels.Render"/>.</summary>
public struct RenderParams
{
    public int SrcWidth;
    public int SrcHeight;
    public int CropLeft;
    public int CropTop;
    public int CropWidth;
    public int CropHeight;

    /// <summary>Camera → reference (ProPhoto when a HueSatMap is present; otherwise the full camera → output matrix).</summary>
    public float A00, A01, A02, A10, A11, A12, A20, A21, A22;
    /// <summary>Reference → output (only applied when <see cref="HasHueSatMap"/> is 1).</summary>
    public float B00, B01, B02, B10, B11, B12, B20, B21, B22;

    public float ExposureScale;

    /// <summary>Camera white per channel: camera values are clipped to it before the matrix (native).</summary>
    public float ClipR, ClipG, ClipB;

    /// <summary>Highlight recovery (render option, not native; CPU HighlightRecovery): 1 rebuilds saturated channels
    /// instead of the camera-white clip, pins ProPhoto only below, and adds the soft shoulder after exposure.</summary>
    public int Recover;

    /// <summary>HDR profile (CPU overrange): 1 keeps values above 1 and wraps the value-axis tables, the tone curve
    /// and the RGB tables in the overrange encoding (CPU HdrEncoding). <see cref="Recover"/> is 0 then.</summary>
    public int Overrange;

    public int HasHueSatMap;
    public int NativeTone;
    public int HasRamp;
    public float RampBlack;
    public float RampRadius;
    public float RampQScale;
    public float RampSlope;
    public int RampOverrange;
    public int ToneNop;
    public float ToneSlope;
    public float ToneA;
    public float ToneB;
    public float ToneC;
    public int HueDivisions;
    public int SatDivisions;
    public int ValDivisions;

    /// <summary>Look table (ProfileLookTable): after exposure, before the tone curve (native order). 1 when present.</summary>
    public int HasLook;
    public int LookHueDivisions;
    public int LookSatDivisions;
    public int LookValDivisions;

    /// <summary>Creative look table (render option, not native), right after the look table. 1 when present.
    /// Its entries follow the look table's in the same buffer, from <see cref="CreativeOffset"/> floats.</summary>
    public int HasCreative;
    public int CreativeHueDivisions;
    public int CreativeSatDivisions;
    public int CreativeValDivisions;
    public int CreativeOffset;

    /// <summary>Gain table map (ProfileGainTableMap), applied after the HueSatMap and before exposure (native order).</summary>
    public int HasGain;
    public int GainPointsV;
    public int GainPointsH;
    public int GainTables;
    public float GainSpacingV;
    public float GainSpacingH;
    public float GainOriginV;
    public float GainOriginH;
    public float GainGamma;
    public float GainW0, GainW1, GainW2, GainW3, GainW4;
    /// <summary>The map's frame: the uncropped Stage 3 bounds, in absolute coordinates.</summary>
    public float GainFrameTop;
    public float GainFrameLeft;
    public float GainFrameHeight;
    public float GainFrameWidth;
    /// <summary>Absolute position of the render window's (0,0) pixel in the uncropped frame.</summary>
    public int GainOffsetX;
    public int GainOffsetY;

    /// <summary>Masked RGB tables (after the tone curve, before the output matrix): 1 when present.</summary>
    public int HasRgb;
    public int RgbSequential;
    /// <summary>Number of table entries in the metadata array.</summary>
    public int RgbCount;
    /// <summary>Mask grid origin (top, left) and width, in absolute uncropped coordinates; each mask plane is width x height.</summary>
    public int RgbFrameTop;
    public int RgbFrameLeft;
    public int RgbWidth;
    public int RgbHeight;
}

/// <summary>Per-launch parameters for <see cref="GpuKernels.ToneMap"/> and <see cref="GpuKernels.GammaQuantize"/>.</summary>
public struct PlanarParams
{
    /// <summary>Pixels per plane.</summary>
    public int PixelCount;
}

/// <summary>
/// ILGPU kernel bodies. Each is a straight float32 transliteration of the
/// corresponding CPU kernel (<c>Stage2Builder</c>, <c>DemosaicBilinear</c>,
/// <c>Stage3Renderer</c>, <c>HueSatMap</c>, <c>HdrToneMapper</c>) so results
/// agree to within float rounding; see <c>docs/perf/phase10-gpu.md</c> for
/// the measured tolerance. All buffers are planar (SoA) — the same layout
/// <c>SimpleImage</c> uses on the host, so uploads/downloads are memcpys.
/// </summary>
public static class GpuKernels
{
    // ── Stage 1 → Stage 2 ─────────────────────────────────────────────────────

    /// <summary>
    /// <c>((lut[sample]) - (black + deltaV[row] + deltaH[col])) * scale</c>,
    /// clipped above 1.0 (sub-zero preserved). One thread per sample over all planes.
    /// </summary>
    public static void Linearize(
        Index1D i,
        ArrayView<ushort> src,
        ArrayView<float> dst,
        ArrayView<float> lut,       // length 0 → none
        ArrayView<float> blacks,    // per pattern cell (HasRepeat) or per plane
        ArrayView<float> scales,    // per plane
        ArrayView<float> deltaV,    // length 0 → none
        ArrayView<float> deltaH,    // length 0 → none
        LinearizeParams p)
    {
        int planeSize = p.Width * p.Height;
        int plane = i / planeSize;
        int rem = i - plane * planeSize;
        int row = rem / p.Width;
        int col = rem - row * p.Width;

        float sample = p.IsHalf != 0 ? HalfToFloat(src[i]) : src[i];
        if (lut.Length > 0)
        {
            int idx = XMath.Clamp((int)sample, 0, (int)lut.Length - 1);
            sample = lut[idx];
        }

        float black;
        if (p.HasRepeat != 0)
        {
            int idx = (row % p.RepeatRows) * p.RepeatCols + (col % p.RepeatCols);
            black = blacks[XMath.Min(idx, (int)blacks.Length - 1)];
        }
        else
        {
            black = blacks[XMath.Min(plane, (int)blacks.Length - 1)];
        }

        if (deltaV.Length > 0 && row < deltaV.Length) black += deltaV[row];
        if (deltaH.Length > 0 && col < deltaH.Length) black += deltaH[col];

        float linear = (sample - black) * scales[plane];
        dst[i] = linear > 1f ? 1f : linear;
    }

    /// <summary>IEEE binary16 → float32 (handles subnormals, inf, NaN). ILGPU has no <c>System.Half</c> support.</summary>
    private static float HalfToFloat(ushort h)
    {
        int sign = (h >> 15) & 1;
        int exp = (h >> 10) & 0x1F;
        int mant = h & 0x3FF;
        float value;
        if (exp == 0)
            value = mant * (1f / 16777216f);                       // subnormal: mant × 2^-24
        else if (exp == 31)
            value = mant == 0 ? float.PositiveInfinity : float.NaN;
        else
            value = (1f + mant * (1f / 1024f)) * XMath.Exp2(exp - 15);
        return sign != 0 ? -value : value;
    }

    // ── Stage 2 → Stage 3 ─────────────────────────────────────────────────────

    /// <summary>
    /// Bilinear 2×2 Bayer demosaic with the phase-preserving period-2 edge
    /// wrap of <c>DemosaicBilinear</c>. One thread per output pixel; writes
    /// three planes.
    /// </summary>
    public static void Demosaic(Index1D i, ArrayView<float> src, ArrayView<float> dst, DemosaicParams p)
    {
        int row = i / p.Width;
        int col = i - row * p.Width;
        int planeSize = p.Width * p.Height;

        dst[i]                 = BilinearSample(src, row, col, 0, p);
        dst[i + planeSize]     = BilinearSample(src, row, col, 1, p);
        dst[i + 2 * planeSize] = BilinearSample(src, row, col, 2, p);
    }

    private static int PatternAt(DemosaicParams p, int r, int c) =>
        r == 0 ? (c == 0 ? p.P00 : p.P01) : (c == 0 ? p.P10 : p.P11);

    private static int WrapEdge(int v, int size)
    {
        // period = 2 (only 2×2 patterns supported)
        if (v < 0) return ((v % 2) + 2) % 2;
        if (v >= size) return (size - 2) + (((v - size) % 2 + 2) % 2);
        return v;
    }

    private static float BilinearSample(ArrayView<float> src, int row, int col, int target, DemosaicParams p)
    {
        if (PatternAt(p, row & 1, col & 1) == target)
            return src[row * p.Width + col];

        float sum = 0f, weight = 0f;
        for (int dr = -1; dr <= 1; dr++)
        {
            for (int dc = -1; dc <= 1; dc++)
            {
                if (dr == 0 && dc == 0) continue;
                int nr = row + dr, nc = col + dc;
                if (PatternAt(p, nr & 1, nc & 1) != target) continue;

                int cr = WrapEdge(nr, p.Height);
                int cc = WrapEdge(nc, p.Width);
                float w = (dr != 0 && dc != 0) ? 0.25f : 0.5f;
                sum += src[cr * p.Width + cc] * w;
                weight += w;
            }
        }
        return weight > 0f ? sum / weight : 0f;
    }

    // ── Stage 3 → linear output RGB ───────────────────────────────────────────

    /// <summary>
    /// Camera → (ProPhoto → HueSatMap →) output matrix → baseline exposure →
    /// optional profile tone curve. Reads the crop window of a full-size
    /// planar Stage-3 image and writes a crop-sized planar float image.
    /// </summary>
    public static void Render(
        Index1D i,
        ArrayView<float> src,
        ArrayView<float> dst,
        ArrayView<float> hsm,        // 3 floats per entry; length 0 → none
        ArrayView<float> curveIn,    // tone-curve control-point inputs; length 0 → none
        ArrayView<float> curveOut,
        ArrayView<float> gain,       // gain table map entries (decoded gains); length 0 → none
        ArrayView<float> rgbSamples, // RGB table samples (normalised), all tables concatenated; length 0 → none
        ArrayView<float> rgbMeta,    // RgbMetaStride floats per table entry (see RgbMeta* offsets)
        ArrayView<float> rgbMasks,   // one RgbWidth x RgbHeight plane per masked entry; length 0 → none
        ArrayView<float> look,       // look table, 3 floats per entry; length 0 → none
        RenderParams p)
    {
        int row = i / p.CropWidth;
        int col = i - row * p.CropWidth;
        int srcPlane = p.SrcWidth * p.SrcHeight;
        int s = (row + p.CropTop) * p.SrcWidth + (col + p.CropLeft);

        float r = src[s], g = src[s + srcPlane], b = src[s + 2 * srcPlane];

        // Native RefBaselineABCtoRGB: clip to camera white, convert, then pin ProPhoto to [0, 1].
        if (p.Recover != 0)
        {
            ReconstructGpu(ref r, ref g, ref b, p.ClipR, p.ClipG, p.ClipB);
        }
        else
        {
            r = XMath.Min(r, p.ClipR);
            g = XMath.Min(g, p.ClipG);
            b = XMath.Min(b, p.ClipB);
        }
        float or = p.A00 * r + p.A01 * g + p.A02 * b;
        float og = p.A10 * r + p.A11 * g + p.A12 * b;
        float ob = p.A20 * r + p.A21 * g + p.A22 * b;
        if (p.HasHueSatMap != 0)
        {
            float top = p.Recover != 0 ? float.MaxValue : 1f;
            or = XMath.Clamp(or, 0f, top);
            og = XMath.Clamp(og, 0f, top);
            ob = XMath.Clamp(ob, 0f, top);
        }

        // HasHueSatMap = the ProPhoto split is active. HSV only when a table is given.
        if (p.HasHueSatMap != 0 && hsm.Length > 0)
            ApplyHueSatMap(hsm, p.HueDivisions, p.SatDivisions, p.ValDivisions, p.Overrange, ref or, ref og, ref ob);

        // Gain table map: after the HueSatMap, before exposure (native dng_render order; CPU Stage3Renderer.Transform).
        if (p.HasGain != 0 && gain.Length > 0)
            ApplyGainGpu(gain, p, ref or, ref og, ref ob, col + p.GainOffsetX, row + p.GainOffsetY);

        if (p.NativeTone != 0)
        {
            // Native order: exposure, the hue-preserving tone on ProPhoto, then the
            // output matrix. (Ramp and exposure tone are applied per channel and inside the chain.)
            if (p.HasRamp != 0)
            {
                or = RampGpu(or, p);
                og = RampGpu(og, p);
                ob = RampGpu(ob, p);
            }
            else
            {
                or *= p.ExposureScale;
                og *= p.ExposureScale;
                ob *= p.ExposureScale;
            }

            // Recovered highlights: a soft shoulder instead of the ramp's clip at 1 (CPU HighlightRecovery.Shoulder).
            if (p.Recover != 0)
                ShoulderGpu(ref or, ref og, ref ob);

            // Look table after exposure and before the tone curve (dng_render.cpp; CPU Stage3Renderer.Transform).
            if (p.HasLook != 0 && look.Length > 0)
                ApplyHueSatMap(look, p.LookHueDivisions, p.LookSatDivisions, p.LookValDivisions, p.Overrange, ref or, ref og, ref ob);
            // A creative look's table right after (CPU Stage3Renderer, creativeLookTable).
            if (p.HasCreative != 0)
                ApplyHueSatMap(look.SubView(p.CreativeOffset, look.Length - p.CreativeOffset),
                    p.CreativeHueDivisions, p.CreativeSatDivisions, p.CreativeValDivisions, p.Overrange, ref or, ref og, ref ob);

            if (curveIn.Length > 0)
            {
                if (p.Overrange != 0)
                {
                    or = HdrEncodeGpu(XMath.Max(or, 0f));
                    og = HdrEncodeGpu(XMath.Max(og, 0f));
                    ob = HdrEncodeGpu(XMath.Max(ob, 0f));
                }
                RgbToneGpu(ref or, ref og, ref ob, curveIn, curveOut, p);
                if (p.Overrange != 0)
                {
                    or = HdrDecodeGpu(or);
                    og = HdrDecodeGpu(og);
                    ob = HdrDecodeGpu(ob);
                }
            }

            // Masked RGB tables: after the tone curve, before the output matrix (native order; CPU Stage3Renderer.Transform).
            if (p.HasRgb != 0 && rgbMeta.Length > 0)
            {
                int localRow = row + p.GainOffsetY - p.RgbFrameTop;
                int localCol = col + p.GainOffsetX - p.RgbFrameLeft;
                // Off the mask grid the CPU throws; the device leaves the pixel untouched rather than read outside the masks.
                if (localRow >= 0 && localRow < p.RgbHeight && localCol >= 0 && localCol < p.RgbWidth)
                    ApplyRgbTablesGpu(rgbSamples, rgbMeta, rgbMasks, p, ref or, ref og, ref ob, localRow * p.RgbWidth + localCol);
            }

            float pr = or, pg = og, pb = ob;
            or = p.B00 * pr + p.B01 * pg + p.B02 * pb;
            og = p.B10 * pr + p.B11 * pg + p.B12 * pb;
            ob = p.B20 * pr + p.B21 * pg + p.B22 * pb;
        }
        else
        {
            // Legacy order: output matrix, scale, then the curve per channel in output space.
            if (p.HasHueSatMap != 0)
            {
                float pr = or, pg = og, pb = ob;
                or = p.B00 * pr + p.B01 * pg + p.B02 * pb;
                og = p.B10 * pr + p.B11 * pg + p.B12 * pb;
                ob = p.B20 * pr + p.B21 * pg + p.B22 * pb;
            }

            or *= p.ExposureScale;
            og *= p.ExposureScale;
            ob *= p.ExposureScale;

            if (curveIn.Length > 0)
            {
                or = EvaluateCurve(or, curveIn, curveOut);
                og = EvaluateCurve(og, curveIn, curveOut);
                ob = EvaluateCurve(ob, curveIn, curveOut);
            }
        }
        int dstPlane = p.CropWidth * p.CropHeight;
        dst[i] = or;
        dst[i + dstPlane] = og;
        dst[i + 2 * dstPlane] = ob;
    }

    /// <summary>
    /// CPU <c>HdrEncoding.Encode</c>: x (256 + x) / (256 (1 + x)), as a product of two quotients so that a
    /// large x does not overflow a float.
    /// </summary>
    private static float HdrEncodeGpu(float x) =>
        x <= 0f ? x : x / (1f + x) * ((256f + x) / 256f);

    /// <summary>
    /// CPU <c>HdrEncoding.Decode</c>. Below y = 1 the root is taken in its reciprocal form: the direct one
    /// subtracts two nearly equal numbers, which a float cannot afford.
    /// </summary>
    private static float HdrDecodeGpu(float y)
    {
        if (y <= 0f) return y;
        float b = 256f - 256f * y;
        float root = XMath.Sqrt(b * b + 1024f * y);
        return b > 0f ? 512f * y / (b + root) : (root - b) * 0.5f;
    }

    /// <summary>
    /// Hue-preserving tone (mirrors <c>Stage3Renderer.RgbTone</c>): the curve is
    /// applied to the max and min channels, the middle channel is interpolated.
    /// </summary>
    private static void RgbToneGpu(ref float r, ref float g, ref float b, ArrayView<float> cin, ArrayView<float> cout, RenderParams p)
    {
        if (!(r >= 0f)) r = 0f; if (r > 1f) r = 1f;
        if (!(g >= 0f)) g = 0f; if (g > 1f) g = 1f;
        if (!(b >= 0f)) b = 0f; if (b > 1f) b = 1f;

        float mx = XMath.Max(r, XMath.Max(g, b));
        float mn = XMath.Min(r, XMath.Min(g, b));
        if (mx <= mn)
        {
            float c = ChainGpu(mx, cin, cout, p);
            r = c; g = c; b = c;
            return;
        }

        float tmx = ChainGpu(mx, cin, cout, p);
        float tmn = ChainGpu(mn, cin, cout, p);
        r = MapTone(r, mx, mn, tmx, tmn);
        g = MapTone(g, mx, mn, tmx, tmn);
        b = MapTone(b, mx, mn, tmx, tmn);
    }

    // Metadata for one RGB table entry (floats). Keep in step with GpuRenderPipeline.PackRgbTables.
    public const int RgbMetaStride = 32;
    public const int RgbMetaDivisions = 0;
    public const int RgbMetaSampleOffset = 1;
    public const int RgbMetaGamma = 2;
    public const int RgbMetaHasEncode = 3;
    public const int RgbMetaEncode = 4;        // 9 floats, row-major
    public const int RgbMetaHasDecode = 13;
    public const int RgbMetaDecode = 14;       // 9 floats, row-major
    public const int RgbMetaExtendGamut = 23;
    public const int RgbMetaBackground = 24;
    public const int RgbMetaMaskPlane = 25;    // index of the mask plane, or -1

    /// <summary>
    /// Masked RGB tables, per pixel: a port of <c>MaskedRgbTablesApplier.Apply</c>. Sequential:
    /// each table in order, blended by its mask, the background taking 1 - min(1, sum of the masks).
    /// Weighted sum: each masked table at full strength weighted by its mask, the background weighted by
    /// 1 - min(1, sum), divided by the total weight (<c>RefMaskedRGBTables32</c>).
    /// </summary>
    private static void ApplyRgbTablesGpu(ArrayView<float> samples, ArrayView<float> meta, ArrayView<float> masks,
        RenderParams p, ref float r, ref float g, ref float b, int maskIndex)
    {
        int planeSize = p.RgbWidth * p.RgbHeight;
        if (p.RgbSequential != 0)
        {
            float maskSum = 0f;
            for (int e = 0; e < p.RgbCount; e++)
            {
                int plane = (int)meta[e * RgbMetaStride + RgbMetaMaskPlane];
                if (plane >= 0) maskSum += masks[plane * planeSize + maskIndex];
            }
            float background = 1f - XMath.Min(1f, maskSum);
            for (int e = 0; e < p.RgbCount; e++)
            {
                int plane = (int)meta[e * RgbMetaStride + RgbMetaMaskPlane];
                float m = plane >= 0 ? masks[plane * planeSize + maskIndex] : background;
                ApplyRgbEntry(samples, meta, e, p.Overrange != 0, ref r, ref g, ref b, m);
            }
            return;
        }

        float mSum = 0f, sr = 0f, sg = 0f, sb = 0f;
        for (int e = 0; e < p.RgbCount; e++)
        {
            int plane = (int)meta[e * RgbMetaStride + RgbMetaMaskPlane];
            if (plane < 0) continue;
            float m = masks[plane * planeSize + maskIndex];
            mSum += m;
            if (m <= 0f) continue;
            float tr = r, tg = g, tb = b;
            ApplyRgbEntry(samples, meta, e, p.Overrange != 0, ref tr, ref tg, ref tb, 1f);
            sr += tr * m;
            sg += tg * m;
            sb += tb * m;
        }

        float bgWeight = 1f - XMath.Min(1f, mSum);
        float br = r, bgv = g, bbv = b;
        for (int e = 0; e < p.RgbCount; e++)
            if (meta[e * RgbMetaStride + RgbMetaBackground] != 0f)
                ApplyRgbEntry(samples, meta, e, p.Overrange != 0, ref br, ref bgv, ref bbv, 1f);
        sr += br * bgWeight;
        sg += bgv * bgWeight;
        sb += bbv * bgWeight;

        float norm = 1f / (mSum + bgWeight);
        r = sr * norm;
        g = sg * norm;
        b = sb * norm;
    }

    /// <summary>One RGB table: a port of <c>RgbTableTransform.Apply</c>.</summary>
    private static void ApplyRgbEntry(ArrayView<float> samples, ArrayView<float> meta, int e, bool overrange,
        ref float r, ref float g, ref float b, float m)
    {
        int mb = e * RgbMetaStride;
        int d = (int)meta[mb + RgbMetaDivisions];
        int soff = (int)meta[mb + RgbMetaSampleOffset];
        int gamma = (int)meta[mb + RgbMetaGamma];
        bool hasEncode = meta[mb + RgbMetaHasEncode] != 0f;
        bool hasDecode = meta[mb + RgbMetaHasDecode] != 0f;
        // An overrange table without a matrix uses identity, and always extends (as RgbTableTransform.Apply).
        bool hasMatrix = hasEncode || overrange;
        bool hasGamut = meta[mb + RgbMetaExtendGamut] != 0f || (!hasEncode && overrange);

        // Sanitise first, then keep the input for the mask blend (as RgbTableTransform.Apply does).
        r = RgbFinite(r);
        g = RgbFinite(g);
        b = RgbFinite(b);
        float srcR = r, srcG = g, srcB = b;

        float dR = 0f, dG = 0f, dB = 0f;
        if (hasMatrix)
        {
            float rr = r, gg = g, bb = b;
            if (hasEncode)
            {
                rr = RgbMat(meta, mb + RgbMetaEncode, 0, r, g, b);
                gg = RgbMat(meta, mb + RgbMetaEncode, 1, r, g, b);
                bb = RgbMat(meta, mb + RgbMetaEncode, 2, r, g, b);
            }
            if (overrange)
            {
                rr = HdrEncodeGpu(XMath.Max(rr, 0f));
                gg = HdrEncodeGpu(XMath.Max(gg, 0f));
                bb = HdrEncodeGpu(XMath.Max(bb, 0f));
            }
            r = RgbPin01(rr);
            g = RgbPin01(gg);
            b = RgbPin01(bb);
            if (hasGamut)
            {
                dR = rr - r;
                dG = gg - g;
                dB = bb - b;
            }
        }

        if (gamma != 0)
        {
            r = RgbGammaEncode(gamma, r);
            g = RgbGammaEncode(gamma, g);
            b = RgbGammaEncode(gamma, b);
        }

        RgbLookup(samples, soff, d, r, g, b, out float r0, out float g0, out float b0);
        r = r0;
        g = g0;
        b = b0;

        if (gamma != 0)
        {
            r = RgbGammaDecode(gamma, r);
            g = RgbGammaDecode(gamma, g);
            b = RgbGammaDecode(gamma, b);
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
                r = HdrDecodeGpu(XMath.Max(r, 0f));
                g = HdrDecodeGpu(XMath.Max(g, 0f));
                b = HdrDecodeGpu(XMath.Max(b, 0f));
            }
            if (hasDecode)
            {
                float rDst = RgbMat(meta, mb + RgbMetaDecode, 0, r, g, b);
                float gDst = RgbMat(meta, mb + RgbMetaDecode, 1, r, g, b);
                float bDst = RgbMat(meta, mb + RgbMetaDecode, 2, r, g, b);
                r = rDst;
                g = gDst;
                b = bDst;
            }
            if (!overrange)
            {
                r = RgbPin01(r);
                g = RgbPin01(g);
                b = RgbPin01(b);
            }
        }

        // Mask blend against the input (native Lerp with the semantic mask).
        r = srcR + m * (r - srcR);
        g = srcG + m * (g - srcG);
        b = srcB + m * (b - srcB);
    }

    private static float RgbMat(ArrayView<float> meta, int at, int row, float r, float g, float b) =>
        meta[at + row * 3] * r + meta[at + row * 3 + 1] * g + meta[at + row * 3 + 2] * b;

    /// <summary>Native-style sanitising (<c>RgbTableTransform</c> Finite): NaN becomes 0, infinities are capped at ±1e30.</summary>
    private static float RgbFinite(float x) => float.IsNaN(x) ? 0f : XMath.Clamp(x, -1e30f, 1e30f);

    /// <summary>Pin to 0..1 (<c>RgbTableTransform</c> Pin01): NaN becomes 0, infinities clamp to the ends.</summary>
    private static float RgbPin01(float x) => float.IsNaN(x) ? 0f : XMath.Clamp(x, 0f, 1f);

    /// <summary>Encoding gamma (<c>RgbTableTransform</c>): kinds as <c>RgbTableGpuPlan.Gamma*</c>.</summary>
    private static float RgbGammaEncode(int kind, float x)
    {
        switch (kind)
        {
            case 1: // sRGB (Stage3Renderer.SrgbGamma of the pinned value)
                {
                    float v = RgbPin01(x);
                    return v <= 0.0031308f ? 12.92f * v : 1.055f * XMath.Pow(v, 1f / 2.4f) - 0.055f;
                }
            case 2: return XMath.Pow(XMath.Max(x, 0f), 1f / 1.8f);
            case 3: return XMath.Pow(XMath.Max(x, 0f), 1f / 2.2f);
            case 4:
                {
                    float v = RgbPin01(x);
                    return v < 0.018f ? 4.5f * v : 1.099f * XMath.Pow(v, 0.45f) - 0.099f;
                }
            default: return x;
        }
    }

    /// <summary>Decoding gamma (<c>RgbTableTransform</c>): the inverse of <see cref="RgbGammaEncode"/>.</summary>
    private static float RgbGammaDecode(int kind, float e)
    {
        switch (kind)
        {
            case 1:
                {
                    float v = RgbPin01(e);
                    return v <= 0.04045f ? v / 12.92f : XMath.Pow((v + 0.055f) / 1.055f, 2.4f);
                }
            case 2: return XMath.Pow(XMath.Max(e, 0f), 1.8f);
            case 3: return XMath.Pow(XMath.Max(e, 0f), 2.2f);
            case 4:
                {
                    float v = RgbPin01(e);
                    return v < 0.081f ? v / 4.5f : XMath.Pow((v + 0.099f) / 1.099f, 1f / 0.45f);
                }
            default: return e;
        }
    }

    /// <summary>
    /// Tetrahedral lookup (<c>RgbTableTransform.Lookup</c>): the fractions are sorted to pick one of six
    /// tetrahedra. <paramref name="soff"/> is the table's first sample in <paramref name="s"/>.
    /// </summary>
    private static void RgbLookup(ArrayView<float> s, int soff, int d, float r, float g, float b,
        out float r0, out float g0, out float b0)
    {
        float scale = d - 1;
        int maxIndex = d - 2;
        float rScaled = r * scale, gScaled = g * scale, bScaled = b * scale;
        int ri = XMath.Clamp((int)rScaled, 0, maxIndex);
        int gi = XMath.Clamp((int)gScaled, 0, maxIndex);
        int bi = XMath.Clamp((int)bScaled, 0, maxIndex);
        float rf = rScaled - ri, gf = gScaled - gi, bf = bScaled - bi;

        const int e001 = 1;
        int e010 = d;
        int e100 = d * d;
        int e011 = e010 + e001, e101 = e100 + e001, e110 = e100 + e010, e111 = e110 + e001;
        int off1, off2;
        float f1, f2, f3;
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

        float w0 = 1f - f1, w1 = f1 - f2, w2 = f2 - f3;
        int baseEntry = ri * e100 + gi * e010 + bi * e001;
        int i0 = soff + baseEntry * 3;
        int i1 = soff + (baseEntry + off1) * 3;
        int i2 = soff + (baseEntry + off2) * 3;
        int i3 = soff + (baseEntry + e111) * 3;
        r0 = w0 * s[i0] + w1 * s[i1] + w2 * s[i2] + f3 * s[i3];
        g0 = w0 * s[i0 + 1] + w1 * s[i1 + 1] + w2 * s[i2 + 1] + f3 * s[i3 + 1];
        b0 = w0 * s[i0 + 2] + w1 * s[i1 + 2] + w2 * s[i2 + 2] + f3 * s[i3 + 2];
    }

    /// <summary>
    /// Gain table map, per pixel (mirrors <c>GainTableMapApplier.Apply</c> on the CPU, native
    /// <c>RefBaselineProfileGainTableMap</c>): the weight from the pixel's levels picks a table entry,
    /// and the gain is a trilinear blend of the grid cell around the pixel.
    /// The result is clamped to 0..1, except for an HDR profile.
    /// </summary>
    private static void ApplyGainGpu(ArrayView<float> e, RenderParams p, ref float r, ref float g, ref float b, int x, int y)
    {
        float min = XMath.Min(r, XMath.Min(g, b));
        float max = XMath.Max(r, XMath.Max(g, b));
        float weight = p.GainW0 * r + p.GainW1 * g + p.GainW2 * b + p.GainW3 * min + p.GainW4 * max;
        weight *= p.ExposureScale;
        weight = XMath.IsFinite(weight) ? XMath.Clamp(weight, 0f, 1f) : 0f;
        if (p.GainGamma != 1f) weight = XMath.Pow(weight, p.GainGamma);

        int tableLimit = p.GainTables - 1;
        float weightScaled = weight * p.GainTables;
        int w0 = XMath.Clamp((int)weightScaled, 0, tableLimit);
        int w1 = XMath.Min(w0 + 1, tableLimit);
        float wf = weightScaled - w0;

        // Normalised position in the uncropped frame, at the pixel centre.
        float u = (x + 0.5f - p.GainFrameLeft) / p.GainFrameWidth;
        float v = (y + 0.5f - p.GainFrameTop) / p.GainFrameHeight;
        float xMap = XMath.Clamp((u - p.GainOriginH) / p.GainSpacingH, 0f, p.GainPointsH - 1f);
        float yMap = XMath.Clamp((v - p.GainOriginV) / p.GainSpacingV, 0f, p.GainPointsV - 1f);
        int x0 = (int)xMap;
        int x1 = XMath.Min(x0 + 1, p.GainPointsH - 1);
        int y0 = (int)yMap;
        int y1 = XMath.Min(y0 + 1, p.GainPointsV - 1);
        float xf = xMap - x0;
        float yf = yMap - y0;

        // Entry index: (row * PointsH + col) * NumTablePoints + table, as GainTableMap.Entry.
        int rowStride = p.GainPointsH * p.GainTables;
        int i00 = y0 * rowStride + x0 * p.GainTables;
        int i01 = y0 * rowStride + x1 * p.GainTables;
        int i10 = y1 * rowStride + x0 * p.GainTables;
        int i11 = y1 * rowStride + x1 * p.GainTables;

        float g00 = e[i00 + w0] + (e[i00 + w1] - e[i00 + w0]) * wf;
        float g01 = e[i01 + w0] + (e[i01 + w1] - e[i01 + w0]) * wf;
        float g10 = e[i10 + w0] + (e[i10 + w1] - e[i10 + w0]) * wf;
        float g11 = e[i11 + w0] + (e[i11 + w1] - e[i11 + w0]) * wf;
        float gain = (g00 + (g01 - g00) * xf) + ((g10 + (g11 - g10) * xf) - (g00 + (g01 - g00) * xf)) * yf;

        if (p.Overrange != 0)
        {
            r *= gain;
            g *= gain;
            b *= gain;
            return;
        }

        // Recovered highlights keep values above 1 (CPU: GainTableMapApplier with overrange).
        float top = p.Recover != 0 ? float.MaxValue : 1f;
        r = XMath.Clamp(r * gain, 0f, top);
        g = XMath.Clamp(g * gain, 0f, top);
        b = XMath.Clamp(b * gain, 0f, top);
    }

    /// <summary>CPU HighlightRecovery.ClipWeight.</summary>
    private static float ClipWeightGpu(float v)
    {
        if (v <= 0.90f) return 0f;
        if (v >= 0.99f) return 1f;
        float t = (v - 0.90f) / (0.99f - 0.90f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>CPU HighlightRecovery.Reconstruct.</summary>
    private static void ReconstructGpu(ref float r, ref float g, ref float b, float wr, float wg, float wb)
    {
        float tr = ClipWeightGpu(r), tg = ClipWeightGpu(g), tb = ClipWeightGpu(b);
        if (tr == 0f && tg == 0f && tb == 0f)
            return;
        float ur = r / wr, ug = g / wg, ub = b / wb;
        float qr = 1f - tr, qg = 1f - tg, qb = 1f - tb;
        float anchor = XMath.Min(tr, XMath.Min(tg, tb));
        float estimate = (qr * ur + qg * ug + qb * ub + anchor) / (qr + qg + qb + anchor);
        r = (ur + tr * (XMath.Max(XMath.Min(ur, 1f), estimate) - ur)) * wr;
        g = (ug + tg * (XMath.Max(XMath.Min(ug, 1f), estimate) - ug)) * wg;
        b = (ub + tb * (XMath.Max(XMath.Min(ub, 1f), estimate) - ub)) * wb;
    }

    /// <summary>CPU HighlightRecovery.Shoulder (knee 0.8).</summary>
    private static void ShoulderGpu(ref float r, ref float g, ref float b)
    {
        float m = XMath.Max(r, XMath.Max(g, b));
        if (!(m > 0.8f))
            return;
        float s = 0.8f + 0.2f * XMath.Tanh((m - 0.8f) / 0.2f);
        float k = s / m;
        float w = XMath.Clamp((m - 1f) / 2f, 0f, 1f);
        r = r * k + w * (s - r * k);
        g = g * k + w * (s - g * k);
        b = b * k + w * (s - b * k);
    }

    /// <summary>Native dng_render ramp (dng_function_exposure_ramp::Evaluate), per channel.</summary>
    private static float RampGpu(float x, RenderParams p)
    {
        if (x <= p.RampBlack - p.RampRadius) return 0f;
        if (x >= p.RampBlack + p.RampRadius)
        {
            float y = (x - p.RampBlack) * p.RampSlope;
            if (p.RampOverrange == 0) y = XMath.Min(y, 1f);
            return y;
        }
        float t = x - (p.RampBlack - p.RampRadius);
        return p.RampQScale * t * t;
    }

    /// <summary>Native dng_function_exposure_tone (negative exposure darkening).</summary>
    private static float ExposureToneGpu(float x, RenderParams p)
    {
        if (p.ToneNop != 0) return x;
        return x <= 0.25f ? x * p.ToneSlope : (p.ToneA * x + p.ToneB) * x + p.ToneC;
    }

    /// <summary>
    /// Tone chain: exposure tone, clamp to 0..1, then the tone curve (native dng_1d_concatenate).
    /// </summary>
    private static float ChainGpu(float x, ArrayView<float> cin, ArrayView<float> cout, RenderParams p)
    {
        float y = ExposureToneGpu(x, p);
        if (!(y >= 0f)) y = 0f;
        if (y > 1f) y = 1f;
        return EvaluateCurve(y, cin, cout);
    }

    private static float MapTone(float x, float mx, float mn, float tmx, float tmn) =>
        x == mx ? tmx : x == mn ? tmn : tmn + (tmx - tmn) * (x - mn) / (mx - mn);

    /// <summary>Piecewise-linear lookup; mirrors <c>HdrToneMapper.EvaluateCurve</c>.</summary>
    private static float EvaluateCurve(float x, ArrayView<float> cin, ArrayView<float> cout)
    {
        int n = (int)cin.Length;
        if (x <= cin[0]) return cout[0];
        if (x >= cin[n - 1]) return cout[n - 1];

        int lo = 0, hi = n - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (cin[mid] <= x) lo = mid; else hi = mid;
        }

        float t = (x - cin[lo]) / (cin[hi] - cin[lo]);
        return cout[lo] + t * (cout[hi] - cout[lo]);
    }

    /// <summary>Mirrors <c>HueSatMap.Apply</c> (2.5-D and full 3-D paths; linear value encoding). Used for the HueSatMap and the look tables.</summary>
    private static void ApplyHueSatMap(ArrayView<float> tbl, int hueDiv, int satDiv, int valDiv, int overrange, ref float r, ref float g, ref float b)
    {
        float rr = XMath.Max(r, 0f), gg = XMath.Max(g, 0f), bb = XMath.Max(b, 0f);

        // HDR profiles encode around a table with a value axis (CPU HueSatMap.Apply).
        bool encode = overrange != 0 && valDiv > 1;
        if (encode)
        {
            rr = HdrEncodeGpu(rr);
            gg = HdrEncodeGpu(gg);
            bb = HdrEncodeGpu(bb);
        }

        // RGB → HSV (hue 0..6)
        float v = XMath.Max(rr, XMath.Max(gg, bb));
        float gap = v - XMath.Min(rr, XMath.Min(gg, bb));
        float h, s;
        if (gap > 0f)
        {
            if (rr == v) { h = (gg - bb) / gap; if (h < 0f) h += 6f; }
            else if (gg == v) h = 2f + (bb - rr) / gap;
            else h = 4f + (rr - gg) / gap;
            s = gap / v;
        }
        else
        {
            h = 0f;
            s = 0f;
        }

        float hScale = hueDiv < 2 ? 0f : hueDiv * (1f / 6f);
        float sScale = satDiv - 1;
        int maxHueIndex0 = hueDiv - 1;
        int maxSatIndex0 = satDiv - 2;

        float hScaled = h * hScale;
        float sScaled = s * sScale;
        int hIndex0 = XMath.Clamp((int)hScaled, 0, maxHueIndex0);
        int sIndex0 = XMath.Clamp((int)sScaled, 0, XMath.Max(0, maxSatIndex0));
        int hIndex1 = hIndex0 + 1;
        if (hIndex0 >= maxHueIndex0) { hIndex0 = maxHueIndex0; hIndex1 = 0; }
        float hFract1 = hScaled - hIndex0;
        float sFract1 = sScaled - sIndex0;
        float hFract0 = 1f - hFract1;
        float sFract0 = 1f - sFract1;
        int sIndex1 = XMath.Min(sIndex0 + 1, satDiv - 1);

        float hueShift, satScale, valScale;

        if (valDiv < 2)
        {
            int e00 = (hIndex0 * satDiv + sIndex0) * 3;
            int e01 = (hIndex1 * satDiv + sIndex0) * 3;
            int e00b = (hIndex0 * satDiv + sIndex1) * 3;
            int e01b = (hIndex1 * satDiv + sIndex1) * 3;

            float hueShift0 = hFract0 * tbl[e00] + hFract1 * tbl[e01];
            float satScale0 = hFract0 * tbl[e00 + 1] + hFract1 * tbl[e01 + 1];
            float valScale0 = hFract0 * tbl[e00 + 2] + hFract1 * tbl[e01 + 2];
            float hueShift1 = hFract0 * tbl[e00b] + hFract1 * tbl[e01b];
            float satScale1 = hFract0 * tbl[e00b + 1] + hFract1 * tbl[e01b + 1];
            float valScale1 = hFract0 * tbl[e00b + 2] + hFract1 * tbl[e01b + 2];

            hueShift = sFract0 * hueShift0 + sFract1 * hueShift1;
            satScale = sFract0 * satScale0 + sFract1 * satScale1;
            valScale = sFract0 * valScale0 + sFract1 * valScale1;
        }
        else
        {
            float vScale = valDiv - 1;
            int maxValIndex0 = valDiv - 2;
            float vScaled = v * vScale;
            int vIndex0 = XMath.Clamp((int)vScaled, 0, XMath.Max(0, maxValIndex0));
            // No extrapolation past the last division (recovered values above 1; CPU HueSatMap.Apply).
            float vFract1 = XMath.Clamp(vScaled - vIndex0, 0f, 1f);
            float vFract0 = 1f - vFract1;
            int vIndex1 = XMath.Min(vIndex0 + 1, valDiv - 1);

            int e000 = ((vIndex0 * hueDiv + hIndex0) * satDiv + sIndex0) * 3;
            int e010 = ((vIndex0 * hueDiv + hIndex1) * satDiv + sIndex0) * 3;
            int e001 = ((vIndex0 * hueDiv + hIndex0) * satDiv + sIndex1) * 3;
            int e011 = ((vIndex0 * hueDiv + hIndex1) * satDiv + sIndex1) * 3;
            int e100 = ((vIndex1 * hueDiv + hIndex0) * satDiv + sIndex0) * 3;
            int e110 = ((vIndex1 * hueDiv + hIndex1) * satDiv + sIndex0) * 3;
            int e101 = ((vIndex1 * hueDiv + hIndex0) * satDiv + sIndex1) * 3;
            int e111 = ((vIndex1 * hueDiv + hIndex1) * satDiv + sIndex1) * 3;

            float hueShift0 = vFract0 * (hFract0 * tbl[e000] + hFract1 * tbl[e010]) + vFract1 * (hFract0 * tbl[e100] + hFract1 * tbl[e110]);
            float satScale0 = vFract0 * (hFract0 * tbl[e000 + 1] + hFract1 * tbl[e010 + 1]) + vFract1 * (hFract0 * tbl[e100 + 1] + hFract1 * tbl[e110 + 1]);
            float valScale0 = vFract0 * (hFract0 * tbl[e000 + 2] + hFract1 * tbl[e010 + 2]) + vFract1 * (hFract0 * tbl[e100 + 2] + hFract1 * tbl[e110 + 2]);
            float hueShift1 = vFract0 * (hFract0 * tbl[e001] + hFract1 * tbl[e011]) + vFract1 * (hFract0 * tbl[e101] + hFract1 * tbl[e111]);
            float satScale1 = vFract0 * (hFract0 * tbl[e001 + 1] + hFract1 * tbl[e011 + 1]) + vFract1 * (hFract0 * tbl[e101 + 1] + hFract1 * tbl[e111 + 1]);
            float valScale1 = vFract0 * (hFract0 * tbl[e001 + 2] + hFract1 * tbl[e011 + 2]) + vFract1 * (hFract0 * tbl[e101 + 2] + hFract1 * tbl[e111 + 2]);

            hueShift = sFract0 * hueShift0 + sFract1 * hueShift1;
            satScale = sFract0 * satScale0 + sFract1 * satScale1;
            valScale = sFract0 * valScale0 + sFract1 * valScale1;
        }

        h += hueShift * (6f / 360f);
        s = XMath.Min(s * satScale, 1f);
        v = XMath.Max(v * valScale, 0f);

        // HSV → RGB
        if (s > 0f)
        {
            h -= 6f * XMath.Floor(h / 6f);   // fmod into [0, 6)
            int sector = (int)h;
            float f = h - sector;
            float pp = v * (1f - s);
            float q = v * (1f - s * f);
            float t = v * (1f - s * (1f - f));
            switch (sector)
            {
                case 0: r = v; g = t; b = pp; break;
                case 1: r = q; g = v; b = pp; break;
                case 2: r = pp; g = v; b = t; break;
                case 3: r = pp; g = q; b = v; break;
                case 4: r = t; g = pp; b = v; break;
                case 5: r = v; g = pp; b = q; break;
                default: r = v; g = t; b = pp; break;
            }
        }
        else
        {
            r = v; g = v; b = v;
        }

        if (encode)
        {
            r = HdrDecodeGpu(r);
            g = HdrDecodeGpu(g);
            b = HdrDecodeGpu(b);
        }
    }

    // ── HDR → SDR tone map (in place) ─────────────────────────────────────────

    private const float ShadowLift = 0.03f;
    private const float ToeStrength = 0.08f;

    private static float SCurve(float x)
    {
        if (x <= 0f) return ShadowLift;
        float x2 = x * x;
        float t = 1f / (1f + ToeStrength / x2);
        return ShadowLift + (1f - ShadowLift) * t;
    }

    /// <summary>
    /// Mirrors <c>HdrToneMapper.Apply</c>: per-channel profile tone curve when
    /// one is supplied, else the hue-preserving luminance S-curve.
    /// </summary>
    public static void ToneMap(Index1D i, ArrayView<float> rgb, ArrayView<float> curveIn, ArrayView<float> curveOut, PlanarParams p)
    {
        int n = p.PixelCount;
        if (curveIn.Length > 0)
        {
            rgb[i] = EvaluateCurve(rgb[i], curveIn, curveOut);
            rgb[i + n] = EvaluateCurve(rgb[i + n], curveIn, curveOut);
            rgb[i + 2 * n] = EvaluateCurve(rgb[i + 2 * n], curveIn, curveOut);
            return;
        }

        float r = rgb[i], g = rgb[i + n], b = rgb[i + 2 * n];
        float y = 0.2126f * r + 0.7152f * g + 0.0722f * b;
        float mappedY = SCurve(y);
        if (y > 1e-8f)
        {
            float scale = mappedY / y;
            rgb[i] = XMath.Max(0f, r * scale);
            rgb[i + n] = XMath.Max(0f, g * scale);
            rgb[i + 2 * n] = XMath.Max(0f, b * scale);
        }
        else
        {
            rgb[i] = mappedY;
            rgb[i + n] = mappedY;
            rgb[i + 2 * n] = mappedY;
        }
    }

    // ── sRGB gamma + 8-bit quantize (planar float → interleaved RGB8) ────────

    private static float SrgbGamma(float linear) =>
        linear <= 0.0031308f ? 12.92f * linear : 1.055f * XMath.Pow(linear, 1f / 2.4f) - 0.055f;

    /// <summary>Mirrors <c>Stage3Renderer.GammaAndQuantize</c>.</summary>
    public static void GammaQuantize(Index1D i, ArrayView<float> rgb, ArrayView<byte> dst, PlanarParams p)
    {
        int n = p.PixelCount;
        int d = i * 3;
        dst[d]     = (byte)(SrgbGamma(XMath.Clamp(rgb[i], 0f, 1f)) * 255f + 0.5f);
        dst[d + 1] = (byte)(SrgbGamma(XMath.Clamp(rgb[i + n], 0f, 1f)) * 255f + 0.5f);
        dst[d + 2] = (byte)(SrgbGamma(XMath.Clamp(rgb[i + 2 * n], 0f, 1f)) * 255f + 0.5f);
    }
}
