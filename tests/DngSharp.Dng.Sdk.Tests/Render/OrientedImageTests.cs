using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;

namespace DngSharp.Dng.Sdk.Tests.Render;

/// <summary>
/// <see cref="OrientedImage.Rotate"/> turns a stored image upright for display, for every TIFF Orientation value.
/// The expected layouts are written from the TIFF definition of each value (where the stored 0th row and 0th
/// column are shown), for a stored 3 x 2 image:
/// <code>
///   A B C
///   D E F
/// </code>
/// </summary>
public class OrientedImageTests
{
    private static readonly byte[] Stored = "ABCDEF"u8.ToArray();

    [Theory]
    [InlineData(1, 3, 2, "ABCDEF")]   // row 0 top, column 0 left
    [InlineData(2, 3, 2, "CBAFED")]   // row 0 top, column 0 right
    [InlineData(3, 3, 2, "FEDCBA")]   // row 0 bottom, column 0 right
    [InlineData(4, 3, 2, "DEFABC")]   // row 0 bottom, column 0 left
    [InlineData(5, 2, 3, "ADBECF")]   // row 0 left, column 0 top
    [InlineData(6, 2, 3, "DAEBFC")]   // row 0 right, column 0 top
    [InlineData(7, 2, 3, "FCEBDA")]   // row 0 right, column 0 bottom
    [InlineData(8, 2, 3, "CFBEAD")]   // row 0 left, column 0 bottom
    public void Rotate_turns_the_stored_image_upright(uint tiffOrientation, int width, int height, string expected)
    {
        var (pixels, w, h) = OrientedImage.Rotate(Stored, 3, 2, 1, DngOrientation.FromTiff(tiffOrientation));
        Assert.Equal(width, w);
        Assert.Equal(height, h);
        Assert.Equal(expected, System.Text.Encoding.ASCII.GetString(pixels));
    }

    [Fact]
    public void Rotate_keeps_the_samples_of_a_pixel_together()
    {
        // Three samples per pixel: pixel p is (10p, 10p+1, 10p+2). Orientation 6 (row 0 right, column 0 top).
        var stored = new byte[6 * 3];
        for (int p = 0; p < 6; p++)
            for (int s = 0; s < 3; s++) stored[p * 3 + s] = (byte)(10 * p + s);

        var (pixels, w, h) = OrientedImage.Rotate(stored, 3, 2, 3, DngOrientation.FromTiff(6));

        Assert.Equal((2, 3), (w, h));
        int[] order = [3, 0, 4, 1, 5, 2]; // D A / E B / F C
        for (int i = 0; i < 6; i++)
            Assert.Equal(new byte[] { (byte)(10 * order[i]), (byte)(10 * order[i] + 1), (byte)(10 * order[i] + 2) },
                pixels.AsSpan(i * 3, 3).ToArray());
    }

    [Fact]
    public void Normal_orientation_returns_a_copy_with_the_same_pixels()
    {
        var (pixels, w, h) = OrientedImage.Rotate(Stored, 3, 2, 1, DngOrientation.FromTiff(1));
        Assert.Equal((3, 2), (w, h));
        Assert.Equal(Stored, pixels);
    }

    [Fact]
    public void Rotate_rejects_a_buffer_of_the_wrong_size()
    {
        Assert.Throws<ArgumentException>(() => OrientedImage.Rotate(Stored, 4, 2, 1, DngOrientation.FromTiff(6)));
    }
}
