using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace DngSharp.Dng.Sdk.Imaging.Profile;

/// <summary>
/// Lightroom's creative look (<c>crs:Look</c>) from a DNG's XMP: its name, amount, the digest of its look table and its
/// point tone curve (<c>ToneCurvePV2012</c>, 0-255 pairs). Native's DNG SDK does not read looks; this follows the
/// structure Camera Raw writes (a <c>crs:Look</c> struct whose <c>crs:Parameters</c> hold the settings). Only the look
/// table and the master tone curve are read; other look parameters are ignored.
/// </summary>
public sealed record XmpLook(string? Name, double Amount, string? LookTableDigest, (double Input, double Output)[]? ToneCurve)
{
    private const string Crs = "http://ns.adobe.com/camera-raw-settings/1.0/";
    private const string Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private const int MaxXmpBytes = 128 * 1024 * 1024;

    private static readonly XNamespace CrsNs = Crs;
    private static readonly XNamespace RdfNs = Rdf;

    /// <summary>Camera Raw's settings folders (shared, then per user), where its profile and look files are installed.</summary>
    public static IReadOnlyList<string> DefaultSearchDirectories { get; } =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Adobe", "CameraRaw", "Settings"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Adobe", "CameraRaw", "Settings"),
    ];

    /// <summary>The look of a top-level <c>rdf:Description</c>, or null when there is none or the packet does not parse.</summary>
    public static XmpLook? Read(ReadOnlySpan<byte> packet)
    {
        var doc = Load(packet);
        if (doc is null) return null;
        foreach (var description in TopLevelDescriptions(doc))
        {
            if (description.Element(CrsNs + "Look") is not { } lookElement) continue;
            var look = StructBody(lookElement);
            string? name = Property(look, "Name");
            double amount = double.TryParse(Property(look, "Amount"), NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
                && double.IsFinite(a) ? a : 1.0;

            string? digest = null;
            (double, double)[]? curve = null;
            if (look.Element(CrsNs + "Parameters") is { } parametersElement)
            {
                var parameters = StructBody(parametersElement);
                digest = Property(parameters, "LookTable") is { } d && IsDigest(d) ? d.ToUpperInvariant() : null;
                curve = Curve(parameters.Element(CrsNs + "ToneCurvePV2012"));
            }
            return new XmpLook(name, amount, digest, curve);
        }
        return null;
    }

    /// <summary>
    /// The look table named by <paramref name="digest"/>: from <c>crs:Table_&lt;digest&gt;</c> in the packet, else from the
    /// first <c>.xmp</c> file under <paramref name="searchDirectories"/> that holds it. A table is used only when it
    /// decodes and its digest matches (native checks the fingerprint the same way). Null when none is found.
    /// </summary>
    public static XmpLookTable? FindTable(string digest, ReadOnlySpan<byte> packet, IEnumerable<string> searchDirectories)
    {
        if (!IsDigest(digest)) return null;
        string name = "Table_" + digest.ToUpperInvariant();
        if (Load(packet) is { } doc && FromDocument(doc, name, digest) is { } inPacket)
            return inPacket;

        foreach (var dir in searchDirectories)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*.xmp", SearchOption.AllDirectories))
            {
                string text;
                try { text = File.ReadAllText(file); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                if (!text.Contains(name, StringComparison.Ordinal)) continue;
                if (Load(System.Text.Encoding.UTF8.GetBytes(text)) is { } fileDoc && FromDocument(fileDoc, name, digest) is { } found)
                    return found;
            }
        }
        return null;
    }

    private static XmpLookTable? FromDocument(XDocument doc, string name, string digest)
    {
        foreach (var element in doc.Descendants())
        {
            string? text = element.Attribute(CrsNs + name)?.Value ?? element.Element(CrsNs + name)?.Value;
            if (text is null) continue;
            if (XmpBigTable.DecodeLookTable(text) is { } table
                && string.Equals(XmpBigTable.Digest(table), digest, StringComparison.OrdinalIgnoreCase))
                return table;
        }
        return null;
    }

    private static XDocument? Load(ReadOnlySpan<byte> packet)
    {
        if (packet.IsEmpty || packet.Length > MaxXmpBytes) return null;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
            };
            using var stream = new MemoryStream(packet.ToArray());
            using var reader = XmlReader.Create(stream, settings);
            return XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static IEnumerable<XElement> TopLevelDescriptions(XDocument doc) =>
        doc.Descendants(RdfNs + "RDF").Elements(RdfNs + "Description");

    /// <summary>A struct's fields live on its <c>rdf:Description</c> child, or on the element itself (rdf:parseType="Resource").</summary>
    private static XElement StructBody(XElement element) => element.Element(RdfNs + "Description") ?? element;

    private static string? Property(XElement body, string name) =>
        body.Attribute(CrsNs + name)?.Value ?? body.Element(CrsNs + name)?.Value;

    private static bool IsDigest(string s) => s.Length == 32 && s.All(Uri.IsHexDigit);

    /// <summary>
    /// A point curve of "x, y" pairs in 0-255 with x strictly increasing, or null when it does not read that way or is
    /// the identity (0,0)-(255,255).
    /// </summary>
    private static (double, double)[]? Curve(XElement? element)
    {
        if (element?.Element(RdfNs + "Seq") is not { } seq) return null;
        var points = new List<(double, double)>();
        foreach (var li in seq.Elements(RdfNs + "li"))
        {
            var parts = li.Value.Split(',');
            if (parts.Length != 2
                || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                || x < 0 || x > 255 || y < 0 || y > 255
                || (points.Count > 0 && x <= points[^1].Item1))
                return null;
            points.Add((x, y));
        }
        if (points.Count < 2) return null;
        if (points.Count == 2 && points[0] == (0, 0) && points[1] == (255, 255)) return null;
        return [.. points];
    }
}
