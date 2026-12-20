using System.Runtime.InteropServices;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;

namespace DngSharp.Dng.Sdk.Pipeline;

/// <summary>
/// Resamples semantic masks to the Stage 3 grid, as native <c>dng_negative::ResizeSemanticMasksToMatchStage3</c>
/// (dng_negative.cpp) does with <c>dng_host::ResampleImage</c>: a separable bicubic resample (dng_resample.cpp,
/// <c>dng_resample_bicubic</c>) in the mask's own sample type. 8- and 16-bit masks take the fixed-point path
/// (<c>RefResampleDown16</c> / <c>RefResampleAcross16</c>, dng_reference.cpp), Float32 masks the float path
/// (<c>RefResampleDown32</c> / <c>RefResampleAcross32</c>). Source pixels outside the mask repeat its edge
/// (<c>dng_filter_task</c> reads the source with <c>edge_repeat</c>).
/// </summary>
public static class SemanticMaskResampler
{
    private const int SubsampleBits = 7;                    // kResampleSubsampleBits
    private const int SubsampleCount = 1 << SubsampleBits;  // kResampleSubsampleCount
    private const int SubsampleMask = SubsampleCount - 1;   // kResampleSubsampleMask

    /// <summary>
    /// The masks with every mask whose bounds differ from <paramref name="stage3Bounds"/> resampled to those bounds.
    /// A mask already on the grid is returned as the same object.
    /// </summary>
    public static IReadOnlyList<SemanticMask> ResizeToStage3(IReadOnlyList<SemanticMask> masks, DngRect stage3Bounds)
    {
        ArgumentNullException.ThrowIfNull(masks);
        var result = new List<SemanticMask>(masks.Count);
        foreach (var m in masks)
        {
            if (m.Image.Bounds.Equals(stage3Bounds) || stage3Bounds.IsEmpty || m.Image.Bounds.IsEmpty)
            {
                result.Add(m);
                continue;
            }
            result.Add(new SemanticMask
            {
                Name = m.Name,
                InstanceId = m.InstanceId,
                Image = Resample(m.Image, stage3Bounds),
                Origin = m.Origin,
                WholeImageArea = m.WholeImageArea,
            });
        }
        return result;
    }

    /// <summary>Native <c>ResampleImage</c> with the bicubic kernel, from the source's bounds to <paramref name="dstBounds"/>.</summary>
    private static SimpleImage Resample(SimpleImage src, DngRect dstBounds)
    {
        var sb = src.Bounds;
        int srcW = (int)sb.W, srcH = (int)sb.H, dstW = (int)dstBounds.W, dstH = (int)dstBounds.H;

        // dng_resample_task: fRowScale = dstH / srcH, fColScale = dstW / srcW.
        var rowCoords = Coords(sb.T, srcH, dstH);
        var colCoords = Coords(sb.L, srcW, dstW);
        var weightsV = new Weights(dstH / (double)srcH);
        var weightsH = new Weights(dstW / (double)srcW);

        var dst = new SimpleImage(dstBounds, 1, src.PixelType);
        if (src.PixelType == PixelType.Float32)
            ResampleFloat(src, dst, rowCoords, colCoords, weightsV, weightsH);
        else if (src.PixelType is PixelType.UInt8 or PixelType.UInt16)
            ResampleInteger(src, dst, rowCoords, colCoords, weightsV, weightsH, src.PixelType == PixelType.UInt8 ? 255 : 65535);
        else
            throw new NotSupportedException($"Semantic mask pixel type {src.PixelType} is not supported.");
        return dst;
    }

    /// <summary>Native <c>Round_int32</c> (dng_utils.h): add or subtract 0.5, then truncate.</summary>
    private static int RoundInt32(double x) => (int)(x > 0.0 ? x + 0.5 : x - 0.5);

    /// <summary>
    /// Native <c>dng_resample_coords::Initialize</c>: for each destination index j, the source position of its centre
    /// in 1/128 pixel units, <c>Round_int32 (((j + 0.5) * srcCount / dstCount - 0.5 + srcOrigin) * 128)</c>.
    /// </summary>
    private static int[] Coords(int srcOrigin, int srcCount, int dstCount)
    {
        double invScale = srcCount / (double)dstCount;
        var coords = new int[dstCount];
        for (int j = 0; j < dstCount; j++)
        {
            double x = j + 0.5;
            double y = x * invScale - 0.5 + srcOrigin;
            coords[j] = RoundInt32(y * SubsampleCount);
        }
        return coords;
    }

    /// <summary>Native <c>dng_resample_bicubic::Evaluate</c> (A = -0.75, extent 2).</summary>
    private static double Bicubic(double x)
    {
        const double A = -0.75;
        x = System.Math.Abs(x);
        if (x >= 2.0) return 0.0;
        if (x >= 1.0) return ((A * x - 5.0 * A) * x + 8.0 * A) * x - 4.0 * A;
        return ((A + 2.0) * x - (A + 3.0)) * x * x + 1.0;
    }

    /// <summary>Native <c>dng_resample_weights</c>: one set of weights per 1/128 phase, as real32 and as 2.14 fixed point.</summary>
    private sealed class Weights
    {
        public readonly int Radius;
        public readonly float[][] W32;
        public readonly short[][] W16;
        public int Width => 2 * Radius;
        public int Offset => 1 - Radius;

        public Weights(double scale)
        {
            if (!double.IsFinite(scale) || scale <= 0.0)
                throw new ArgumentOutOfRangeException(nameof(scale), "Resample scale must be finite and positive.");
            scale = System.Math.Min(scale, 1.0); // only shrinking widens the kernel
            Radius = (int)System.Math.Ceiling(2.0 / scale);
            int width = Width;
            W32 = new float[SubsampleCount][];
            W16 = new short[SubsampleCount][];
            for (int sample = 0; sample < SubsampleCount; sample++)
            {
                double fract = sample * (1.0 / SubsampleCount);
                var w32 = new float[width];
                double t32 = 0.0;
                for (int j = 0; j < width; j++)
                {
                    int k = j - Radius + 1;
                    w32[j] = (float)Bicubic((k - fract) * scale);
                    t32 += w32[j];
                }
                if (!(t32 > 0.0))
                    throw new InvalidOperationException("dng_resample: zero or non-finite 1D kernel weight sum");
                float s32 = (float)(1.0 / t32);
                for (int j = 0; j < width; j++) w32[j] *= s32;

                var w16 = new short[width];
                int t16 = 0;
                for (int j = 0; j < width; j++)
                {
                    w16[j] = (short)RoundInt32(w32[j] * 16384.0);
                    t16 += w16[j];
                }
                // Adjust the centre entry so the total is exactly 16384.
                w16[Radius - (fract >= 0.5 ? 0 : 1)] += (short)(16384 - t16);

                W32[sample] = w32;
                W16[sample] = w16;
            }
        }
    }

    /// <summary>The 8- and 16-bit path: <c>RefResampleDown16</c> then <c>RefResampleAcross16</c>, pinned to the pixel range.</summary>
    private static void ResampleInteger(SimpleImage src, SimpleImage dst, int[] rowCoords, int[] colCoords,
        Weights weightsV, Weights weightsH, int pixelRange)
    {
        var sb = src.Bounds;
        var srcBytes = src.Buffer.AsByteSpan();
        bool eight = src.PixelType == PixelType.UInt8;

        int widthV = weightsV.Width, widthH = weightsH.Width;
        int offsetV = weightsV.Offset, offsetH = weightsH.Offset;
        // Columns the horizontal pass reads (native SrcArea): from the first destination column's source pixel to the
        // last one's plus the kernel width.
        int colFirst = (colCoords[0] >> SubsampleBits) + offsetH;
        int colLast = (colCoords[^1] >> SubsampleBits) + offsetH + widthH - 1;
        var temp = new int[colLast - colFirst + 1];

        var db = dst.Bounds;
        var dstBytes = dst.Buffer.AsByteSpan();
        for (int j = 0; j < rowCoords.Length; j++)
        {
            int rowCoord = rowCoords[j];
            var wV = weightsV.W16[rowCoord & SubsampleMask];
            int srcRow = (rowCoord >> SubsampleBits) + offsetV;

            // RefResampleDown16: total starts at 8192 (rounding), then >> 14, pinned to the pixel range.
            for (int c = colFirst; c <= colLast; c++)
            {
                int total = 8192;
                for (int k = 0; k < widthV; k++) total += wV[k] * IntegerAt(src, srcBytes, eight, srcRow + k, c);
                temp[c - colFirst] = System.Math.Clamp(total >> 14, 0, pixelRange);
            }

            // RefResampleAcross16: (total + 8192) >> 14, pinned to the pixel range.
            for (int i = 0; i < colCoords.Length; i++)
            {
                int sCoord = colCoords[i];
                var w = weightsH.W16[sCoord & SubsampleMask];
                int s = (sCoord >> SubsampleBits) + offsetH - colFirst;
                int total = w[0] * temp[s];
                for (int k = 1; k < widthH; k++) total += w[k] * temp[s + k];
                int value = System.Math.Clamp((total + 8192) >> 14, 0, pixelRange);
                int o = (int)dst.Buffer.OffsetBytes(db.T + j, db.L + i, 0);
                if (eight) dstBytes[o] = (byte)value;
                else MemoryMarshal.Write(dstBytes[o..], (ushort)value);
            }
        }
    }

    /// <summary>A source sample with edge_repeat: positions outside the mask take its nearest edge pixel.</summary>
    private static int IntegerAt(SimpleImage src, ReadOnlySpan<byte> bytes, bool eight, int row, int col)
    {
        var sb = src.Bounds;
        row = System.Math.Clamp(row, sb.T, sb.B - 1);
        col = System.Math.Clamp(col, sb.L, sb.R - 1);
        int o = (int)src.Buffer.OffsetBytes(row, col, 0);
        return eight ? bytes[o] : MemoryMarshal.Read<ushort>(bytes[o..]);
    }

    /// <summary>A Float32 source sample with edge_repeat.</summary>
    private static float FloatAt(SimpleImage src, ReadOnlySpan<byte> bytes, int row, int col)
    {
        var sb = src.Bounds;
        row = System.Math.Clamp(row, sb.T, sb.B - 1);
        col = System.Math.Clamp(col, sb.L, sb.R - 1);
        return MemoryMarshal.Read<float>(bytes[(int)src.Buffer.OffsetBytes(row, col, 0)..]);
    }

    /// <summary>The Float32 path: <c>RefResampleDown32</c> then <c>RefResampleAcross32</c>, each pinned to 0..1.</summary>
    private static void ResampleFloat(SimpleImage src, SimpleImage dst, int[] rowCoords, int[] colCoords,
        Weights weightsV, Weights weightsH)
    {
        var sb = src.Bounds;
        var srcBytes = src.Buffer.AsByteSpan();

        int widthV = weightsV.Width, widthH = weightsH.Width;
        int offsetV = weightsV.Offset, offsetH = weightsH.Offset;
        int colFirst = (colCoords[0] >> SubsampleBits) + offsetH;
        int colLast = (colCoords[^1] >> SubsampleBits) + offsetH + widthH - 1;
        var temp = new float[colLast - colFirst + 1];

        var db = dst.Bounds;
        var dstBytes = dst.Buffer.AsByteSpan();
        for (int j = 0; j < rowCoords.Length; j++)
        {
            int rowCoord = rowCoords[j];
            var wV = weightsV.W32[rowCoord & SubsampleMask];
            int srcRow = (rowCoord >> SubsampleBits) + offsetV;

            // RefResampleDown32: first row, middle rows, then the last row pinned to 0..1.
            for (int c = colFirst; c <= colLast; c++)
            {
                float d = wV[0] * FloatAt(src, srcBytes, srcRow, c);
                for (int k = 1; k < widthV - 1; k++) d += wV[k] * FloatAt(src, srcBytes, srcRow + k, c);
                temp[c - colFirst] = float.Clamp(d + wV[widthV - 1] * FloatAt(src, srcBytes, srcRow + widthV - 1, c), 0f, 1f);
            }

            // RefResampleAcross32.
            for (int i = 0; i < colCoords.Length; i++)
            {
                int sCoord = colCoords[i];
                var w = weightsH.W32[sCoord & SubsampleMask];
                int s = (sCoord >> SubsampleBits) + offsetH - colFirst;
                float total = w[0] * temp[s];
                for (int k = 1; k < widthH; k++) total += w[k] * temp[s + k];
                int o = (int)dst.Buffer.OffsetBytes(db.T + j, db.L + i, 0);
                MemoryMarshal.Write(dstBytes[o..], float.Clamp(total, 0f, 1f));
            }
        }
    }
}
