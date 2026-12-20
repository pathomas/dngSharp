using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Math;
namespace DngSharp.Dng.Sdk.Render;

/// <summary>
/// Everything a backend needs to render one negative with one set of settings,
/// except the pixels. Built by <see cref="DngRenderer.BuildInputs"/> so the CPU and
/// GPU backends follow the same rules.
/// </summary>
public sealed record RenderInputs(
    DngSharp.Dng.Sdk.Math.DngMatrix CameraToXyzD50,
    double BaselineExposure,
    HueSatMap? HueSatMap,
    ExposureRamp Ramp,
    ExposureTone ExposureTone,
    (double Input, double Output)[] CurvePoints,
    Func<double, double> ToneCurve,
    HueSatMap? LookTable,
    bool Overrange,
    bool OutputReferred,
    GainTableMap? GainMap,
    DngSharp.Dng.Sdk.Primitives.DngRect GainArea,
    int GainOffsetX,
    int GainOffsetY,
    MaskedRgbTablesApplier? RgbTables,
    DngVector? CameraWhite = null,
    HueSatMap? CreativeLookTable = null,
    bool RecoverHighlights = false);
