using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tests.TestImages;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Writer;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// TODO <c>orientation-xmp-fallback</c>: native takes the orientation from IFD 0 when it holds 1-8, else from the
/// embedded XMP <c>tiff:Orientation</c> when that holds 1-8 (<c>dng_xmp::SyncOrientation</c> with xmpIsMaster false,
/// via <c>SynchronizeMetadata</c> in dng_validate.cpp; <c>dng_xmp::HasOrientation</c>), else normal.
/// </summary>
public class OrientationXmpTests
{
    private static string AttributeXmp(string value) =>
        "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
        $"<rdf:Description rdf:about=\"\" xmlns:tiff=\"http://ns.adobe.com/tiff/1.0/\" tiff:Orientation=\"{value}\"/>" +
        "</rdf:RDF></x:xmpmeta>";

    private static string ElementXmp(string value) =>
        "<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\">" +
        "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
        $"<rdf:Description rdf:about=\"\" xmlns:t=\"http://ns.adobe.com/tiff/1.0/\"><t:Orientation>{value}</t:Orientation></rdf:Description>" +
        "</rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>";

    private static uint OrientationOf(ushort? tiffTag, string? xmp)
    {
        var dng = SyntheticDngBuilder.BuildLinearRawDng(new ushort[8 * 8 * 3], 8, 8, 3, configureIfd: (ifd, be) =>
        {
            if (tiffTag is { } t) ifd.Entries.Add(TagBuilder.UInt16(DngTagCode.Orientation, t, be));
            if (xmp is not null) ifd.Entries.Add(TagBuilder.Undefined(DngTagCode.XMP, System.Text.Encoding.UTF8.GetBytes(xmp)));
        });
        using var stream = DngMemoryStream.Wrap(dng);
        var container = DngContainer.Parse(stream);
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        return DngRenderer.Prepare(stream, container, registry).Orientation;
    }

    [Fact]
    public void Xmp_orientation_is_used_when_ifd0_has_none() => Assert.Equal(6u, OrientationOf(null, AttributeXmp("6")));

    [Fact]
    public void Xmp_orientation_in_element_form_with_any_prefix() => Assert.Equal(8u, OrientationOf(null, ElementXmp("8")));

    [Fact]
    public void Ifd0_orientation_wins_over_xmp() => Assert.Equal(3u, OrientationOf(3, AttributeXmp("6")));

    [Fact]
    public void Ifd0_unknown_orientation_falls_back_to_xmp() => Assert.Equal(6u, OrientationOf(9, AttributeXmp("6")));

    [Theory]
    [InlineData("9")]
    [InlineData("0")]
    [InlineData("six")]
    public void Xmp_values_outside_1_to_8_are_ignored(string value) => Assert.Equal(1u, OrientationOf(null, AttributeXmp(value)));

    [Fact]
    public void Malformed_xmp_is_ignored() => Assert.Equal(1u, OrientationOf(null, "<x:xmpmeta><rdf:RDF"));

    [Fact]
    public void A_packet_broken_after_the_orientation_is_ignored()
    {
        // Native parses the whole packet first and drops it when parsing fails (dng_metadata::SetXMP).
        var broken = AttributeXmp("6").Replace("</x:xmpmeta>", "");
        Assert.Equal(1u, OrientationOf(null, broken));
    }

    [Theory]
    [InlineData(" 6", 6u)]
    [InlineData("+6", 6u)]
    [InlineData("6.0", 6u)]
    [InlineData("6 (Rotate 90 CW)", 6u)]
    [InlineData("-6", 1u)]
    public void Values_are_read_like_sscanf_u(string value, uint expected)
    {
        // Native dng_xmp::Get_uint32 uses sscanf ("%u"): leading space and a sign, then digits up to the first non-digit.
        Assert.Equal(expected, OrientationOf(null, AttributeXmp(value)));
    }

    [Fact]
    public void Only_top_level_properties_count()
    {
        // An Orientation nested in a struct is not the tiff:Orientation property; the top-level one is.
        var xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
                  "<rdf:Description rdf:about=\"\" xmlns:tiff=\"http://ns.adobe.com/tiff/1.0/\" xmlns:o=\"http://example.com/o/\">" +
                  "<o:Thing rdf:parseType=\"Resource\"><tiff:Orientation>9</tiff:Orientation></o:Thing>" +
                  "<tiff:Orientation>8</tiff:Orientation></rdf:Description></rdf:RDF></x:xmpmeta>";
        Assert.Equal(8u, OrientationOf(null, xmp));
    }

    [Fact]
    public void A_qualified_value_is_read_from_rdf_value()
    {
        var xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
                  "<rdf:Description rdf:about=\"\" xmlns:tiff=\"http://ns.adobe.com/tiff/1.0/\">" +
                  "<tiff:Orientation rdf:parseType=\"Resource\"><rdf:value>6</rdf:value></tiff:Orientation>" +
                  "</rdf:Description></rdf:RDF></x:xmpmeta>";
        Assert.Equal(6u, OrientationOf(null, xmp));
    }

    [Fact]
    public void Orientation_in_another_namespace_is_ignored() =>
        Assert.Equal(1u, OrientationOf(null, AttributeXmp("6").Replace("http://ns.adobe.com/tiff/1.0/", "http://example.com/other/")));
}
