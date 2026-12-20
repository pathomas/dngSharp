using System.IO.Compression;
using System.Security.Cryptography;
using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Imaging.Profile;

/// <summary>
/// A look table as native <c>dng_look_table</c> holds it: a hue/sat/val map (whose <see cref="HueSatMap.ValueEncoding"/>
/// is the table's encoding), the amount range a look may be applied at, and flags.
/// </summary>
public sealed record XmpLookTable(HueSatMap Map, double MinAmount, double MaxAmount, uint Flags)
{
    /// <summary>The table's value encoding: the map's own, so the digest and the render cannot disagree.</summary>
    public ProfileTableEncoding Encoding => Map.ValueEncoding;
}

/// <summary>
/// Native <c>dng_big_table</c> text form, as Camera Raw stores tables in XMP (<c>crs:Table_&lt;digest&gt;</c>): a
/// Z85-like encoding with Adobe's own character set (<c>ASCIItoBinary</c> / <c>EncodeAsString</c>) of a 4-byte
/// little-endian uncompressed size followed by a zlib stream (<c>DecodeFromBinary</c>). The digest is the MD5 of the
/// uncompressed little-endian table stream (<c>ComputeFingerprint</c>). Only look tables are decoded here
/// (<c>dng_look_table::GetStream</c>).
/// </summary>
public static class XmpBigTable
{
    /// <summary>Native <c>kEncodeTable</c> (dng_big_table.cpp, EncodeAsString).</summary>
    private const string EncodeTable =
        "0123456789" + "abcdefghij" + "klmnopqrst" + "uvwxyzABCD" + "EFGHIJKLMN" +
        "OPQRSTUVWX" + "YZ.-:+=^!/" + "*?`'|()[]{" + "}@%$#";

    /// <summary>Native <c>kDecodeTable</c> (dng_big_table.cpp, ASCIItoBinary), for characters 32-127; 0xFF skips.</summary>
    private static readonly byte[] DecodeTable =
    [
        0xFF, 0x44, 0xFF, 0x54, 0x53, 0x52, 0xFF, 0x49, 0x4B, 0x4C, 0x46, 0x41, 0xFF, 0x3F, 0x3E, 0x45, // space ! " # $ % & ' ( ) * + , - . /
        0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09,                                     // 0-9
        0x40, 0xFF, 0xFF, 0x42, 0xFF, 0x47, 0x51,                                                       // : ; < = > ? @
        0x24, 0x25, 0x26, 0x27, 0x28, 0x29, 0x2A, 0x2B, 0x2C, 0x2D, 0x2E, 0x2F, 0x30,                   // A-M
        0x31, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3A, 0x3B, 0x3C, 0x3D,                   // N-Z
        0x4D, 0xFF, 0x4E, 0x43, 0xFF, 0x48,                                                             // [ \ ] ^ _ `
        0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16,                   // a-m
        0x17, 0x18, 0x19, 0x1A, 0x1B, 0x1C, 0x1D, 0x1E, 0x1F, 0x20, 0x21, 0x22, 0x23,                   // n-z
        0x4F, 0x4A, 0x50, 0xFF, 0xFF,                                                                   // { | } ~ del
    ];

    /// <summary>Native <c>kMaxCompressedBigTableDecodedSize</c>.</summary>
    public const int MaxDecodedSize = 128 * 1024 * 1024;

    private const uint LookTableType = 0;          // btt_LookTable
    private const uint LookTableVersion1 = 1;
    private const uint LookTableVersion2 = 2;
    private const int MaxHueSamples = 360, MaxSatSamples = 256, MaxValSamples = 256, MaxTotalSamples = 36 * 32 * 16;

    /// <summary>Native <c>ASCIItoBinary</c>: characters outside the set (including whitespace) are skipped.</summary>
    public static byte[] AsciiToBinary(string text)
    {
        var output = new List<byte>(text.Length / 5 * 4 + 4);
        int phase = 0;
        uint value = 0;
        foreach (char ch in text)
        {
            if (ch < 32 || ch > 127) continue;
            uint d = DecodeTable[ch - 32];
            if (d > 85) continue;
            phase++;
            switch (phase)
            {
                case 1: value = d; break;
                case 2: value += d * 85; break;
                case 3: value += d * (85 * 85); break;
                case 4: value += d * (85 * 85 * 85); break;
                default:
                    value += d * (85 * 85 * 85 * 85);
                    output.Add((byte)value);
                    output.Add((byte)(value >> 8));
                    output.Add((byte)(value >> 16));
                    output.Add((byte)(value >> 24));
                    phase = 0;
                    break;
            }
        }
        // A partial group gives one byte fewer than its characters, low bytes first (native writes them in reverse,
        // to the same positions).
        if (phase > 1) output.Add((byte)value);
        if (phase > 2) output.Add((byte)(value >> 8));
        if (phase > 3) output.Add((byte)(value >> 16));
        return [.. output];
    }

    /// <summary>Native <c>EncodeAsString</c>'s text step: 4 bytes to 5 characters, a partial group to one more character than bytes.</summary>
    public static string BinaryToAscii(ReadOnlySpan<byte> data)
    {
        var padded = new byte[data.Length + 3];
        data.CopyTo(padded);
        var sb = new System.Text.StringBuilder(data.Length / 4 * 5 + 5);
        int remaining = data.Length, p = 0;
        while (remaining > 0)
        {
            uint x0 = padded[p] | ((uint)padded[p + 1] << 8) | ((uint)padded[p + 2] << 16) | ((uint)padded[p + 3] << 24);
            p += 4;
            uint x1 = x0 / 85; sb.Append(EncodeTable[(int)(x0 - x1 * 85)]);
            uint x2 = x1 / 85; sb.Append(EncodeTable[(int)(x1 - x2 * 85)]);
            if (--remaining == 0) break;
            uint x3 = x2 / 85; sb.Append(EncodeTable[(int)(x2 - x3 * 85)]);
            if (--remaining == 0) break;
            uint x4 = x3 / 85; sb.Append(EncodeTable[(int)(x3 - x4 * 85)]);
            if (--remaining == 0) break;
            sb.Append(EncodeTable[(int)x4]);
            remaining--;
        }
        return sb.ToString();
    }

    /// <summary>Native <c>DecodeFromBinary</c>'s compressed form: the stated size, then zlib. Null when it does not decode.</summary>
    public static byte[]? Decompress(ReadOnlySpan<byte> compressed)
    {
        if (compressed.Length < 5) return null;
        uint size = (uint)(compressed[0] | (compressed[1] << 8) | (compressed[2] << 16) | (compressed[3] << 24));
        if (size > MaxDecodedSize) return null;
        try
        {
            using var input = new MemoryStream(compressed[4..].ToArray());
            using var z = new ZLibStream(input, CompressionMode.Decompress);
            var output = new byte[size];
            int read = 0;
            while (read < output.Length)
            {
                int n = z.Read(output, read, output.Length - read);
                if (n == 0) break;
                read += n;
            }
            // Native requires the zlib output to be exactly the stated size.
            if (read != output.Length || z.ReadByte() != -1) return null;
            return output;
        }
        catch (InvalidDataException)
        {
            return null;
        }
        catch (IOException)
        {
            // ZLibException (e.g. a preset-dictionary header): native's uncompress returns an error.
            return null;
        }
    }

    /// <summary>The compressed form of <paramref name="stream"/>: size, then zlib (native <c>EncodeAsBinary</c>).</summary>
    public static byte[] Compress(ReadOnlySpan<byte> stream)
    {
        using var output = new MemoryStream();
        output.Write([(byte)stream.Length, (byte)(stream.Length >> 8), (byte)(stream.Length >> 16), (byte)(stream.Length >> 24)]);
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(stream);
        return output.ToArray();
    }

    /// <summary>
    /// A look table from its XMP text (<c>DecodeFromString</c> then <c>dng_look_table::GetStream</c>), or null when it
    /// does not decode (native returns false, also for a format error inside the stream).
    /// </summary>
    public static XmpLookTable? DecodeLookTable(string text)
    {
        var stream = Decompress(AsciiToBinary(text));
        return stream is null ? null : ReadLookTableStream(stream);
    }

    /// <summary>Native <c>dng_look_table::GetStream</c> over a little-endian stream; null on a format error.</summary>
    public static XmpLookTable? ReadLookTableStream(ReadOnlySpan<byte> s)
    {
        try
        {
            int pos = 0;
            uint U32(ReadOnlySpan<byte> b)
            {
                if (pos + 4 > b.Length) throw new FormatException();
                uint v = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b[pos..]);
                pos += 4;
                return v;
            }
            float F32(ReadOnlySpan<byte> b) => BitConverter.UInt32BitsToSingle(U32(b));
            double F64(ReadOnlySpan<byte> b)
            {
                if (pos + 8 > b.Length) throw new FormatException();
                double v = System.Buffers.Binary.BinaryPrimitives.ReadDoubleLittleEndian(b[pos..]);
                pos += 8;
                return v;
            }

            if (U32(s) != LookTableType) return null;
            uint version = U32(s);
            if (version != LookTableVersion1 && version != LookTableVersion2) return null;
            uint hue = U32(s), sat = U32(s), val = U32(s);
            if (hue < 1 || hue > MaxHueSamples || sat < 1 || sat > MaxSatSamples || val < 1 || val > MaxValSamples
                || (ulong)hue * sat * val > MaxTotalSamples)
                return null;

            int count = (int)(hue * sat * val);
            var data = new float[count * 3];
            for (int i = 0; i < data.Length; i++) data[i] = F32(s);

            uint encoding = U32(s);
            if (encoding != (uint)ProfileTableEncoding.Linear && encoding != (uint)ProfileTableEncoding.Srgb) return null;

            double minAmount = 1.0, maxAmount = 1.0;
            if (version != LookTableVersion1)
            {
                minAmount = F64(s);
                maxAmount = F64(s);
                if (!double.IsFinite(minAmount) || !double.IsFinite(maxAmount)
                    || minAmount < 0.0 || minAmount > 1.0 || maxAmount < 1.0)
                    return null;
            }

            uint flags = pos + 4 <= s.Length ? U32(s) : 0u;
            var map = new HueSatMap((int)hue, (int)sat, (int)val, data) { ValueEncoding = (ProfileTableEncoding)encoding };
            return new XmpLookTable(map, minAmount, maxAmount, flags);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Native <c>dng_look_table::PutStream</c>, little-endian: the bytes the digest is taken over.</summary>
    public static byte[] LookTableStream(XmpLookTable table)
    {
        var map = table.Map;
        bool v2 = table.MinAmount != 1.0 || table.MaxAmount != 1.0;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms); // little-endian
        w.Write(LookTableType);
        w.Write(v2 ? LookTableVersion2 : LookTableVersion1);
        w.Write((uint)map.HueDivisions);
        w.Write((uint)map.SatDivisions);
        w.Write((uint)map.ValDivisions);
        var data = new float[map.EntryCount * 3];
        map.CopyTo(data);
        foreach (var f in data) w.Write(f);
        w.Write((uint)table.Encoding);
        if (v2)
        {
            w.Write(table.MinAmount);
            w.Write(table.MaxAmount);
        }
        if (table.Flags != 0) w.Write(table.Flags);
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>The table's digest as XMP writes it (native <c>ComputeFingerprint</c>, <c>EncodeFingerprint</c>): 32 hex digits.</summary>
    public static string Digest(XmpLookTable table) => Convert.ToHexString(MD5.HashData(LookTableStream(table)));

    /// <summary>The XMP text of a look table (native <c>EncodeAsString</c>).</summary>
    public static string EncodeLookTable(XmpLookTable table) => BinaryToAscii(Compress(LookTableStream(table)));
}
