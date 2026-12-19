using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Opcodes;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Tiff;
using Xunit;

namespace DngSharp.Dng.Sdk.Tests.Imaging.Opcodes;

/// <summary>
/// Native <c>dng_filter_warp::ProcessArea</c> clamps each source column to the tile's own source
/// window (<c>srcArea</c>), not to the whole image. The last column of an area-task tile therefore
/// takes its left neighbour. Values come from a traced native <c>dng_validate -3</c> run on
/// sample 03 (tile l=4807 r=5060, srcArea r=5062, hMax=5057 at dst column 5059).
/// </summary>
public class LensWarpTileEdgeTests
{
    // Sample 03's WarpRectilinear coefficients: red and blue distort, green is identity.
    private const double RedKr0 = 0.9997853577293396;
    private const double BlueKr0 = 0.9998827987908376;

    [Theory]
    [InlineData(9600, 253)]
    [InlineData(6376, 256)]
    [InlineData(256, 256)]
    [InlineData(257, 129)]
    public void Tile_extent_matches_native_area_task(int extent, int expected)
        => Assert.Equal(expected, LensWarpFilter.TileExtent(extent));

    [Fact]
    public void Last_column_of_each_tile_takes_its_left_neighbour()
    {
        const int width = 9600, height = 8;
        var img = new SimpleImage(new DngRect(0, 0, height, width), 3, PixelType.Float32);

        // Green (plane 1) holds its column index, so a sample's source column is its value.
        var inFloats = MemoryMarshal.Cast<byte, float>(img.Buffer.AsByteSpan());
        for (int r = 0; r < height; r++)
            for (int c = 0; c < width; c++)
                inFloats[(int)(img.Buffer.OffsetBytes(r, c, 1) / sizeof(float))] = c;

        var warp = WarpRectilinearParams.Decode(BuildBody());
        var result = LensWarpFilter.Apply(img, warp);
        var outFloats = MemoryMarshal.Cast<byte, float>(result.Buffer.AsByteSpan()).ToArray();

        float Green(int r, int c) => outFloats[(int)(result.Buffer.OffsetBytes(r, c, 1) / sizeof(float))];

        // Tile 19 spans columns 4807..5059; its last column copies column 5058.
        Assert.Equal(5058f, Green(2, 5059));
        // Column 5058 is inside the tile and keeps its own value.
        Assert.Equal(5058f, Green(2, 5058));
        // Tile 18 ends at column 4806, which copies 4805.
        Assert.Equal(4805f, Green(2, 4806));
        // A column in the middle of a tile is unchanged.
        Assert.Equal(5000f, Green(2, 5000));
    }

    private static byte[] BuildBody()
    {
        using var ms = new MemoryStream();
        Span<byte> b4 = stackalloc byte[4];
        Span<byte> b8 = stackalloc byte[8];

        BinaryPrimitives.WriteUInt32BigEndian(b4, 3);
        ms.Write(b4);

        double[][] radial = [[RedKr0, 0, 0, 0], [1, 0, 0, 0], [BlueKr0, 0, 0, 0]];
        for (int p = 0; p < 3; p++)
        {
            foreach (double v in new[] { radial[p][0], radial[p][1], radial[p][2], radial[p][3], 0.0, 0.0 })
            {
                BinaryPrimitives.WriteDoubleBigEndian(b8, v);
                ms.Write(b8);
            }
        }

        BinaryPrimitives.WriteDoubleBigEndian(b8, 0.5);
        ms.Write(b8);
        BinaryPrimitives.WriteDoubleBigEndian(b8, 0.5);
        ms.Write(b8);
        return ms.ToArray();
    }
}
