using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Tiff;

namespace DngSharp.Dng.Sdk.Pipeline;

/// <summary>
/// Reads the semantic masks of a DNG: every SubIFD with NewSubFileType <c>SemanticMask</c>
/// (native <c>dng_negative</c> semantic-mask parsing, <c>dng_ifd.cpp</c> tags 0xCD2E, 0xCD30,
/// 0xCD38).
/// <para>Deviation from native: native keeps a mask with an empty name, and such a mask never
/// matches a named table. This reader drops it, so its pixels are not read at all.</para>
/// <para>A <c>MaskSubArea</c> that is not LONG x4 is an error. One that does not place the mask
/// inside the whole image is ignored (origin and whole-image area stay empty), as native's
/// <c>IsMaskSubAreaValid</c> does.</para>
/// </summary>
public static class SemanticMaskReader
{
    /// <summary>Reads all semantic masks, in file order. Empty when the file has none.</summary>
    /// <exception cref="DngException">More masks than <see cref="DngLimits.MaxSemanticMasks"/>.</exception>
    public static IReadOnlyList<SemanticMask> ReadAll(
        DngStream stream,
        DngContainer container,
        CodecRegistry registry,
        DngHost? host = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(registry);

        var indices = container.SemanticMaskIndices;
        if (indices.Count > DngLimits.MaxSemanticMasks)
            DngThrow.BadFormat($"More than {DngLimits.MaxSemanticMasks} semantic masks ({indices.Count}).");

        bool be = container.Header.BigEndian;
        var masks = new List<SemanticMask>(indices.Count);

        foreach (int index in indices)
        {
            var ifd = container.AllIfds[index];

            string? name = CameraProfileReader.ReadAsciiTag(stream, ifd, DngTagCode.SemanticName);
            if (string.IsNullOrEmpty(name)) continue;

            string instanceId = CameraProfileReader.ReadAsciiTag(stream, ifd, DngTagCode.SemanticInstanceID) ?? string.Empty;

            var pixels = StripReader.ReadIfdPixels(stream, ifd, be, registry, host);

            DngPoint origin = default;
            DngRect? whole = null;
            if (ifd.Find(DngTagCode.MaskSubArea) is { } area)
            {
                if (area.Type != TiffDataType.Long)
                    DngThrow.BadFormat($"MaskSubArea of mask '{name}' must be LONG, not {area.Type}.");
                var v = ReadUInt32Array(stream, area, 4, be);

                // Native order: [0] top, [1] left, [2] whole-image width, [3] whole-image height.
                var wholeArea = new DngRect(0, 0, (int)v[3], (int)v[2]);
                var placed = new DngRect((int)v[0], (int)v[1],
                    (int)v[0] + (int)pixels.Bounds.H, (int)v[1] + (int)pixels.Bounds.W);
                if (Inside(placed, wholeArea))
                {
                    origin = new DngPoint((int)v[0], (int)v[1]);
                    whole = wholeArea;
                }
            }

            masks.Add(new SemanticMask
            {
                Name = name,
                InstanceId = instanceId,
                Image = ToFloat32(pixels),
                Origin = origin,
                WholeImageArea = whole,
            });
        }

        return masks;
    }

    /// <summary>Converts a one-plane mask to Float32 in 0..1: integer types scale by their maximum.</summary>
    private static SimpleImage ToFloat32(SimpleImage src)
    {
        if (src.Planes != 1)
            DngThrow.BadFormat($"Semantic mask must have one plane, found {src.Planes}.");

        var dst = new SimpleImage(src.Bounds, 1, PixelType.Float32);
        var srcBytes = src.Buffer.AsByteSpan();
        var dstFloats = MemoryMarshal.Cast<byte, float>(dst.Buffer.AsByteSpan());
        var b = src.Bounds;

        for (int r = b.T; r < b.B; r++)
            for (int c = b.L; c < b.R; c++)
            {
                long so = src.Buffer.OffsetBytes(r, c, 0);
                long dOff = dst.Buffer.OffsetBytes(r, c, 0) / sizeof(float);
                dstFloats[(int)dOff] = float.Clamp(src.PixelType switch
                {
                    PixelType.UInt8 => srcBytes[(int)so] / 255f,
                    PixelType.UInt16 => MemoryMarshal.Read<ushort>(srcBytes.Slice((int)so)) / 65535f,
                    PixelType.Float32 => MemoryMarshal.Read<float>(srcBytes.Slice((int)so)),
                    _ => DngThrowUnsupported(src.PixelType),
                }, 0f, 1f);
            }

        return dst;
    }

    private static float DngThrowUnsupported(PixelType type)
    {
        DngThrow.BadFormat($"Semantic mask pixel type {type} is not supported.");
        return 0f;
    }

    /// <summary>True when rectangle <paramref name="a"/> lies entirely inside <paramref name="b"/>.</summary>
    private static bool Inside(DngRect a, DngRect b) =>
        a.T >= b.T && a.L >= b.L && a.B <= b.B && a.R <= b.R;

    /// <summary>Reads <paramref name="count"/> UInt32 values of a LONG tag. Four LONGs never fit inline.</summary>
    private static uint[] ReadUInt32Array(DngStream stream, TiffIfdEntry entry, int count, bool be)
    {
        if (entry.Count != (ulong)count)
            DngThrow.BadFormat($"MaskSubArea has {entry.Count} values, expected {count}.");
        if (entry.IsInline)
            DngThrow.BadFormat("MaskSubArea must not be stored inline.");

        var result = new uint[count];

        long saved = stream.Position;
        try
        {
            stream.Position = entry.ValueOffset;
            var buf = new byte[4];
            for (int i = 0; i < count; i++)
            {
                stream.ReadExactly(buf);
                result[i] = be ? BinaryPrimitives.ReadUInt32BigEndian(buf) : BinaryPrimitives.ReadUInt32LittleEndian(buf);
            }
        }
        finally
        {
            stream.Position = saved;
        }
        return result;
    }
}
