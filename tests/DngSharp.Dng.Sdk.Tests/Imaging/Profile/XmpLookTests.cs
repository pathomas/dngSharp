using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Tests.Imaging.Profile;

/// <summary>
/// Lightroom's crs:Look in a DNG's XMP (the shape the test DNGs carry: Name, Amount, Parameters with a LookTable digest
/// and a ToneCurvePV2012), and finding the crs:Table_&lt;digest&gt; data in the packet or in Camera Raw profile files.
/// </summary>
public class XmpLookTests
{
    private const string Digest = "E1095149FDB39D7A057BAB208837E2E1";

    private static string Packet(string lookAttributes = "crs:Name=\"Adobe Color\" crs:Amount=\"1\"",
        string parameters = "crs:LookTable=\"" + Digest + "\"",
        string curve = "<rdf:li>0, 0</rdf:li><rdf:li>22, 16</rdf:li><rdf:li>127, 127</rdf:li><rdf:li>255, 255</rdf:li>",
        string extraTop = "") =>
        "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
        "<rdf:Description rdf:about=\"\" xmlns:crs=\"http://ns.adobe.com/camera-raw-settings/1.0/\" crs:Exposure2012=\"+0.58\" " + extraTop + ">" +
        "<crs:ToneCurvePV2012><rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>255, 255</rdf:li></rdf:Seq></crs:ToneCurvePV2012>" +
        $"<crs:Look><rdf:Description {lookAttributes}><crs:Group><rdf:Alt><rdf:li xml:lang=\"x-default\">Profiles</rdf:li></rdf:Alt></crs:Group>" +
        $"<crs:Parameters><rdf:Description crs:Version=\"19.1\" {parameters}>" +
        $"<crs:ToneCurvePV2012><rdf:Seq>{curve}</rdf:Seq></crs:ToneCurvePV2012>" +
        "</rdf:Description></crs:Parameters></rdf:Description></crs:Look>" +
        "</rdf:Description></rdf:RDF></x:xmpmeta>";

    private static byte[] Bytes(string s) => System.Text.Encoding.UTF8.GetBytes(s);

    [Fact]
    public void Reads_the_look_name_amount_table_digest_and_tone_curve()
    {
        var look = XmpLook.Read(Bytes(Packet()));
        Assert.NotNull(look);
        Assert.Equal("Adobe Color", look!.Name);
        Assert.Equal(1.0, look.Amount);
        Assert.Equal(Digest, look.LookTableDigest);
        // The look's curve, not the top-level ToneCurvePV2012 (which is linear here).
        Assert.Equal(new (double, double)[] { (0, 0), (22, 16), (127, 127), (255, 255) }, look.ToneCurve);
    }

    [Fact]
    public void Properties_may_be_elements()
    {
        var packet = Packet(lookAttributes: "", parameters: "")
            .Replace("<crs:Group>", "<crs:Name>Adobe Color</crs:Name><crs:Amount>0.5</crs:Amount><crs:Group>")
            .Replace("<crs:ToneCurvePV2012><rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>22", $"<crs:LookTable>{Digest}</crs:LookTable><crs:ToneCurvePV2012><rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>22");
        var look = XmpLook.Read(Bytes(packet))!;
        Assert.Equal("Adobe Color", look.Name);
        Assert.Equal(0.5, look.Amount);
        Assert.Equal(Digest, look.LookTableDigest);
    }

    [Fact]
    public void A_missing_amount_is_1_and_a_linear_or_missing_curve_is_null()
    {
        var look = XmpLook.Read(Bytes(Packet(lookAttributes: "crs:Name=\"X\"", curve: "<rdf:li>0, 0</rdf:li><rdf:li>255, 255</rdf:li>")))!;
        Assert.Equal(1.0, look.Amount);
        Assert.Null(look.ToneCurve);
    }

    [Theory]
    [InlineData("<rdf:li>0, 0</rdf:li><rdf:li>oops</rdf:li><rdf:li>255, 255</rdf:li>")]
    [InlineData("<rdf:li>0, 0</rdf:li><rdf:li>300, 10</rdf:li><rdf:li>255, 255</rdf:li>")]
    [InlineData("<rdf:li>0, 0</rdf:li><rdf:li>200, 10</rdf:li><rdf:li>100, 255</rdf:li>")]
    [InlineData("<rdf:li>0, 0</rdf:li>")]
    public void A_curve_that_is_not_increasing_0_to_255_points_is_dropped(string curve)
    {
        var look = XmpLook.Read(Bytes(Packet(curve: curve)))!;
        Assert.Null(look.ToneCurve);
        Assert.Equal(Digest, look.LookTableDigest);
    }

    [Fact]
    public void No_look_broken_packet_or_bad_digest_reads_as_none()
    {
        var full = Packet();
        var noLook = string.Concat(full.AsSpan(0, full.IndexOf("<crs:Look>", StringComparison.Ordinal)), "</rdf:Description></rdf:RDF></x:xmpmeta>");
        Assert.Null(XmpLook.Read(Bytes(noLook)));
        Assert.Null(XmpLook.Read(Bytes(Packet().Replace("</x:xmpmeta>", ""))));
        Assert.Null(XmpLook.Read(ReadOnlySpan<byte>.Empty));
        Assert.Null(XmpLook.Read(Bytes(Packet(parameters: "crs:LookTable=\"XYZ\"")))!.LookTableDigest);
    }

    [Fact]
    public void A_bad_amount_reads_as_1()
    {
        Assert.Equal(1.0, XmpLook.Read(Bytes(Packet(lookAttributes: "crs:Name=\"X\" crs:Amount=\"abc\"")))!.Amount);
    }

    private static XmpLookTable SmallTable()
    {
        var data = new float[4 * 3 * 1 * 3];
        for (int i = 0; i < data.Length; i += 3) { data[i] = i % 5; data[i + 1] = 1.1f; data[i + 2] = 0.95f; }
        return new XmpLookTable(new HueSatMap(4, 3, 1, data), 1.0, 1.0, 0);
    }

    [Fact]
    public void A_table_in_the_packet_is_found_by_digest()
    {
        var table = SmallTable();
        string digest = XmpBigTable.Digest(table);
        var packet = Packet(parameters: $"crs:LookTable=\"{digest}\"", extraTop: $"crs:Table_{digest}=\"{XmpBigTable.EncodeLookTable(table)}\"");
        var found = XmpLook.FindTable(digest, Bytes(packet), []);
        Assert.NotNull(found);
        Assert.Equal(digest, XmpBigTable.Digest(found!));
    }

    [Fact]
    public void A_table_in_a_profile_file_is_found_and_one_that_does_not_match_its_digest_is_not()
    {
        var table = SmallTable();
        string digest = XmpBigTable.Digest(table);
        var dir = Directory.CreateTempSubdirectory("xmplook");
        try
        {
            var sub = Directory.CreateDirectory(Path.Combine(dir.FullName, "Profiles", "Adobe Raw"));
            string Profile(string name, string text) =>
                "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
                $"<rdf:Description rdf:about=\"\" xmlns:crs=\"http://ns.adobe.com/camera-raw-settings/1.0/\" crs:{name}=\"{text}\"/>" +
                "</rdf:RDF></x:xmpmeta>";
            File.WriteAllText(Path.Combine(sub.FullName, "Look.xmp"), Profile("Table_" + digest, XmpBigTable.EncodeLookTable(table)));

            var found = XmpLook.FindTable(digest, Bytes(Packet()), [dir.FullName]);
            Assert.NotNull(found);
            Assert.Equal(digest, XmpBigTable.Digest(found!));

            // A table stored under the wrong digest is not used.
            string other = new string('A', 32);
            File.WriteAllText(Path.Combine(sub.FullName, "Wrong.xmp"), Profile("Table_" + other, XmpBigTable.EncodeLookTable(table)));
            Assert.Null(XmpLook.FindTable(other, Bytes(Packet()), [dir.FullName]));
            Assert.Null(XmpLook.FindTable(new string('B', 32), Bytes(Packet()), [dir.FullName, Path.Combine(dir.FullName, "missing")]));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
