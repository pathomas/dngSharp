namespace DngSharp.Dng.Sdk.Imaging.Profile;

/// <summary>
/// Profile dynamic-range hint. Mirrors <c>ProfileDynamicRange</c> (tag
/// 52551, DNG 1.7). Triggers HDR encode/decode around table lookups in the
/// render pipeline (spec ch. 6, HDR).
/// </summary>
public enum ProfileDynamicRange : uint
{
    StandardDynamicRange = 0,
    HighDynamicRange = 1,
}

/// <summary>
/// Source of a <c>ProfileGainTableMap2</c>. Used to enforce the precedence
/// rule in spec ch. 5: Camera Profile IFD &gt; IFD 0 &gt; Raw IFD
/// <c>ProfileGainTableMap</c> (legacy).
/// </summary>
public enum GainTableSource
{
    None,
    /// <summary>Legacy <c>ProfileGainTableMap</c> (0xCD2D, added in DNG 1.6) in the Raw IFD.</summary>
    RawIfdLegacy,
    /// <summary><c>ProfileGainTableMap2</c> in IFD 0 (DNG 1.7).</summary>
    Ifd0,
    /// <summary><c>ProfileGainTableMap2</c> in the Camera Profile IFD (DNG 1.7). Highest precedence.</summary>
    CameraProfileIfd,
}

/// <summary>
/// DefaultBlackRender (DNG 1.7, tag 0xC7A6). <see cref="Auto"/> keeps native's
/// default shadow ramp; <see cref="None"/> turns it off.
/// </summary>
public enum DefaultBlackRender : uint
{
    Auto = 0,
    None = 1,
}

/// <summary>
/// Value-axis encoding of ProfileHueSatMap and ProfileLookTable tables (DNG 1.6,
/// tags 0xC7A3 and 0xC7A4). <see cref="Srgb"/> means the V axis is stored
/// sRGB-encoded (native encoding_sRGB).
/// </summary>
public enum ProfileTableEncoding : uint
{
    Linear = 0,
    Srgb = 1,
}
