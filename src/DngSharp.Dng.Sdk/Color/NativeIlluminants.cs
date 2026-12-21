using DngSharp.Dng.Sdk.Color.Cct;

namespace DngSharp.Dng.Sdk.Color;

/// <summary>
/// The EXIF LightSource codes a calibration illuminant can carry, with the two values native
/// uses for them: the temperature (<c>dng_camera_profile::IlluminantToTemperature</c>) and the
/// standard chromaticity (<c>dng_illuminant_data(light)</c>, dng_xy_coord.cpp).
/// </summary>
public static class NativeIlluminants
{
    /// <summary>
    /// Looks up an illuminant code. Returns false for unknown (0), other (255) and unlisted codes;
    /// those have no temperature (0 K), and the single-illuminant model applies, as native does.
    /// </summary>
    public static bool TryGet(uint code, out double kelvin, out XyCoord xy)
    {
        kelvin = 0.0;
        xy = XyCoord.D50;
        switch (code)
        {
            case 1:  // Daylight
            case 4:  // Flash
            case 9:  // Fine weather
            case 20: // D55
                kelvin = 5500.0; xy = XyCoord.D55; return true;
            case 2:  // Fluorescent (F2)
                kelvin = 4150.0; xy = new XyCoord(0.37208, 0.37529); return true;
            case 3:  // Tungsten
            case 17: // Standard light A
                kelvin = 2850.0; xy = XyCoord.StdA; return true;
            case 10: // Cloudy weather
            case 21: // D65
                kelvin = 6500.0; xy = XyCoord.D65; return true;
            case 11: // Shade
            case 22: // D75
                kelvin = 7500.0; xy = XyCoord.D75; return true;
            case 12: // Daylight fluorescent (F1)
                kelvin = 6400.0; xy = new XyCoord(0.31310, 0.33727); return true;
            case 13: // Day white fluorescent (F8)
                kelvin = 5050.0; xy = new XyCoord(0.34588, 0.35875); return true;
            case 14: // Cool white fluorescent (F9)
                kelvin = 4150.0; xy = new XyCoord(0.37417, 0.37281); return true;
            case 15: // White fluorescent (F3)
                kelvin = 3525.0; xy = new XyCoord(0.40910, 0.39430); return true;
            case 16: // Warm white fluorescent (F4)
                kelvin = 2925.0; xy = new XyCoord(0.44018, 0.40329); return true;
            case 18: // Standard light B
                kelvin = 5500.0; xy = new XyCoord(0.348483, 0.351747); return true;
            case 19: // Standard light C
                kelvin = 6500.0; xy = new XyCoord(0.310061, 0.316150); return true;
            case 23: // D50
                kelvin = 5000.0; xy = XyCoord.D50; return true;
            case 24: // ISO studio tungsten
                kelvin = 3200.0; xy = CctRobertson.TemperatureTintToXy(3200.0, 0.0); return true;
            default:
                return false;
        }
    }
}
