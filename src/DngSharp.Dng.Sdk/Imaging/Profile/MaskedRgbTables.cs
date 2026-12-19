using System.Buffers.Binary;
using System.Text;
using DngSharp.Dng.Sdk.Errors;

namespace DngSharp.Dng.Sdk.Imaging.Profile;

/// <summary>Sample type of an RGB table in the RGBTables tag (0 = u8, 1 = u16, 2 = float32).</summary>
public enum RgbTablePixelType : byte
{
    UInt8 = 0,
    UInt16 = 1,
    Float32 = 2,
}

/// <summary>Gamma encoding of an RGB table (tag codes 0-4).</summary>
public enum RgbTableGamma : byte
{
    Linear = 0,
    Srgb = 1,
    Gamma18 = 2,
    Gamma22 = 3,
    Rec2020 = 4,
}

/// <summary>Colour primaries of an RGB table (tag codes 0-4).</summary>
public enum RgbTablePrimaries : byte
{
    Srgb = 0,
    AdobeRgb = 1,
    DisplayP3 = 2,
    Rec2020 = 3,
    ProPhoto = 4,
}

/// <summary>Gamut handling of an RGB table (tag codes 0 and 1).</summary>
public enum RgbTableGamut : byte
{
    Clip = 0,
    Extend = 1,
}

/// <summary>How several masked RGB tables are combined (RGBTables CompositeMethod).</summary>
public enum RgbTableComposite : uint
{
    WeightedSum = 0,
    Sequential = 1,
}

/// <summary>
/// One 3D RGB table of the RGBTables tag: a colour mapping on a <c>Divisions³</c> grid
/// tied to a named semantic mask (empty name = background table). Samples are stored as
/// 16-bit values, red fastest-changing last (r outer, b inner), 1.0 = 65535.
/// </summary>
public sealed class RgbTable
{
    public RgbTable(string semanticName, int divisions, RgbTablePixelType pixelType,
        RgbTableGamma gamma, RgbTablePrimaries primaries, RgbTableGamut gamut,
        ushort[] samples, byte[] rawSamples)
    {
        SemanticName = semanticName;
        Divisions = divisions;
        PixelType = pixelType;
        Gamma = gamma;
        Primaries = primaries;
        Gamut = gamut;
        Samples = samples;
        RawSamples = rawSamples;
    }

    public string SemanticName { get; }
    public int Divisions { get; }
    public RgbTablePixelType PixelType { get; }
    public RgbTableGamma Gamma { get; }
    public RgbTablePrimaries Primaries { get; }
    public RgbTableGamut Gamut { get; }

    /// <summary><c>Divisions³ × 3</c> values, red then green then blue per grid point, 1.0 = 65535.</summary>
    public ushort[] Samples { get; }

    /// <summary>The sample bytes as stored in the tag, kept so the tag can be written back exactly.</summary>
    internal byte[] RawSamples { get; }
}

/// <summary>
/// The RGBTables tag (DNG 1.6): up to 20 masked 3D RGB tables and how they combine.
/// Mirrors <c>dng_masked_rgb_tables</c> (<c>dng_big_table.cpp</c>, <c>GetStream</c>).
/// A zero table count means the tag is absent (null from <see cref="Parse"/>).
/// </summary>
public sealed class MaskedRgbTables
{
    // Native limits.
    private const int MaxTables = 20;
    private const int MinDivisions = 2;
    private const int MaxDivisions = 32;

    /// <summary>Builds a set of RGB tables in memory (for example for a profile edited in code).</summary>
    public static MaskedRgbTables Create(RgbTableComposite composite, IReadOnlyList<RgbTable> tables) =>
        new(composite, tables);

    internal MaskedRgbTables(RgbTableComposite composite, IReadOnlyList<RgbTable> tables)
    {
        CompositeMethod = composite;
        Tables = tables;
    }

    public RgbTableComposite CompositeMethod { get; }
    public IReadOnlyList<RgbTable> Tables { get; }

    /// <summary>
    /// Parses the RGBTables tag. <paramref name="isDraft"/> selects the DNG 1.6 draft layout,
    /// which has no composite-method field. Returns null for an empty tag. Throws
    /// <see cref="DngException"/> for any malformed field, as native does.
    /// </summary>
    public static MaskedRgbTables? Parse(ReadOnlySpan<byte> tag, bool isDraft, bool bigEndian)
    {
        int at = 0;
        uint numTables = U32(tag, ref at, bigEndian);
        if (numTables == 0) return null;
        if (numTables > MaxTables) throw Bad("RGBTables: too many tables.");

        var composite = RgbTableComposite.WeightedSum;
        if (!isDraft)
        {
            uint method = U32(tag, ref at, bigEndian);
            if (method is not (0 or 1)) throw Bad("RGBTables: invalid composite method.");
            composite = (RgbTableComposite)method;
        }

        var tables = new List<RgbTable>((int)numTables);
        for (int t = 0; t < numTables; t++)
            tables.Add(ParseTable(tag, ref at, bigEndian));

        return new MaskedRgbTables(composite, tables);
    }

    /// <summary>
    /// The final (non-draft) RGBTables layout, as <see cref="Parse"/> reads it: numTables, compositeMethod,
    /// then per table the name, divisions, pixel type, gamma, primaries and gamut codes, and the samples.
    /// Counts follow <paramref name="bigEndian"/>; sample values are little-endian, as native reads them.
    /// <para>UInt16 tables round-trip exactly. UInt8 samples are written as <c>round(sample / 257)</c>, so
    /// they round-trip only when each sample is a multiple of 257, which is what <see cref="Parse"/>
    /// produces. Float32 samples are written as <c>sample / 65535</c>, rounded back by <see cref="Parse"/>;
    /// that is exact only for values that came from a file.</para>
    /// </summary>
    public byte[] ToBytes(bool bigEndian)
    {
        using var ms = new MemoryStream();
        WriteU32(ms, (uint)Tables.Count, bigEndian);
        WriteU32(ms, (uint)CompositeMethod, bigEndian);

        foreach (var table in Tables)
        {
            var name = Encoding.ASCII.GetBytes(table.SemanticName);
            WriteU16(ms, (ushort)name.Length, bigEndian);
            ms.Write(name);
            ms.WriteByte((byte)table.Divisions);
            ms.WriteByte((byte)table.PixelType);
            ms.WriteByte((byte)table.Gamma);
            ms.WriteByte((byte)table.Primaries);
            ms.WriteByte((byte)table.Gamut);

            foreach (ushort s in table.Samples)
            {
                switch (table.PixelType)
                {
                    case RgbTablePixelType.UInt8:
                        ms.WriteByte((byte)System.Math.Round(s / 257.0));
                        break;
                    case RgbTablePixelType.UInt16:
                        ms.WriteByte((byte)(s & 0xFF));
                        ms.WriteByte((byte)(s >> 8));
                        break;
                    default:
                        var f = new byte[4];
                        BinaryPrimitives.WriteSingleLittleEndian(f, s / 65535f);
                        ms.Write(f);
                        break;
                }
            }
        }
        return ms.ToArray();
    }

    private static void WriteU32(Stream s, uint v, bool bigEndian)
    {
        Span<byte> b = stackalloc byte[4];
        if (bigEndian) BinaryPrimitives.WriteUInt32BigEndian(b, v);
        else BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        s.Write(b);
    }

    private static void WriteU16(Stream s, ushort v, bool bigEndian)
    {
        Span<byte> b = stackalloc byte[2];
        if (bigEndian) BinaryPrimitives.WriteUInt16BigEndian(b, v);
        else BinaryPrimitives.WriteUInt16LittleEndian(b, v);
        s.Write(b);
    }

    private static RgbTable ParseTable(ReadOnlySpan<byte> tag, ref int at, bool bigEndian)
    {
        ushort nameLength = U16(tag, ref at, bigEndian);
        string name = Encoding.ASCII.GetString(Take(tag, ref at, nameLength)).TrimEnd('\0');

        int divisions = Take(tag, ref at, 1)[0];
        if (divisions < MinDivisions || divisions > MaxDivisions) throw Bad("RGBTables: invalid Divisions.");

        byte pixelType = Take(tag, ref at, 1)[0];
        if (pixelType > 2) throw Bad("RGBTables: invalid PixelType.");

        byte gammaCode = Take(tag, ref at, 1)[0];
        if (gammaCode > 4) throw Bad("RGBTables: unsupported GammaEncoding.");

        byte primariesCode = Take(tag, ref at, 1)[0];
        if (primariesCode > 4) throw Bad("RGBTables: unsupported ColorPrimaries.");

        byte gamutCode = Take(tag, ref at, 1)[0];
        if (gamutCode > 1) throw Bad("RGBTables: invalid GamutExtension.");

        var gamma = (RgbTableGamma)gammaCode;
        var primaries = (RgbTablePrimaries)primariesCode;
        var gamut = (RgbTableGamut)gamutCode;

        var pt = (RgbTablePixelType)pixelType;
        int pixelBytes = pt switch
        {
            RgbTablePixelType.UInt8 => 1,
            RgbTablePixelType.UInt16 => 2,
            _ => 4,
        };
        long count = (long)divisions * divisions * divisions * 3;
        long byteCount = count * pixelBytes;
        var raw = Take(tag, ref at, checked((int)byteCount)).ToArray();

        var samples = new ushort[count];
        for (long i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> at2 = raw.AsSpan((int)(i * pixelBytes), pixelBytes);
            samples[i] = pt switch
            {
                RgbTablePixelType.UInt8 => (ushort)(at2[0] * 257),
                RgbTablePixelType.UInt16 => BinaryPrimitives.ReadUInt16LittleEndian(at2),
                // Native reads the sample block as raw host-order values (dng_big_table.cpp:4120-4128),
                // so float samples are little-endian in every file. Header fields keep the file's order.
                _ => ToU16(BinaryPrimitives.ReadSingleLittleEndian(at2)),
            };
        }

        return new RgbTable(name, divisions, pt, gamma, primaries, gamut, samples, raw);
    }

    /// <summary>Native: float samples map 1.0 to 65535, rounded and clamped.</summary>
    private static ushort ToU16(float v)
    {
        if (float.IsNaN(v)) return 0;
        return (ushort)System.Math.Clamp(System.Math.Round(65535.0 * v), 0.0, 65535.0);
    }

    private static uint U32(ReadOnlySpan<byte> tag, ref int at, bool bigEndian)
    {
        var s = Take(tag, ref at, 4);
        return bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(s) : BinaryPrimitives.ReadUInt32LittleEndian(s);
    }

    private static ushort U16(ReadOnlySpan<byte> tag, ref int at, bool bigEndian)
    {
        var s = Take(tag, ref at, 2);
        return bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(s) : BinaryPrimitives.ReadUInt16LittleEndian(s);
    }

    private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> tag, ref int at, int count)
    {
        if (count < 0 || (long)at + count > tag.Length)
            throw Bad("RGBTables tag is truncated.");
        var s = tag.Slice(at, count);
        at += count;
        return s;
    }

    private static DngException Bad(string message) => new(DngError.BadFormat, message);
}
