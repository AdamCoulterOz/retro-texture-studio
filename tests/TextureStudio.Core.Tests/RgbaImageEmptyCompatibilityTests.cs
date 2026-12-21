using TextureStudio.Core.Imaging;

namespace TextureStudio.Core.Tests;

/// <summary>Small compatibility controls for existing empty crop/scale behavior.</summary>
public class RgbaImageEmptyCompatibilityTests
{
    [Theory]
    [InlineData(4, 4, 4, 0, 0, 4)]
    [InlineData(4, 4, 0, 4, 4, 0)]
    [InlineData(4, 4, 4, 4, 0, 0)]
    [InlineData(4, 4, 2, 1, 0, 3)]
    [InlineData(4, 4, 1, 2, 3, 0)]
    [InlineData(0, 3, 0, 1, 0, 2)]
    [InlineData(3, 0, 1, 0, 2, 0)]
    [InlineData(0, 0, 0, 0, 0, 0)]
    public void Crop_EmptyRectangleWithinClosedBounds_PreservesDimensionsAndSource(
        int sourceWidth, int sourceHeight, int x, int y, int width, int height)
    {
        var source = new RgbaImage(sourceWidth, sourceHeight);
        source.Fill(11, 22, 33, 44);
        var before = (byte[])source.Pixels.Clone();
        var result = source.Crop(x, y, width, height);
        Assert.Equal(width, result.Width);
        Assert.Equal(height, result.Height);
        Assert.Empty(result.Pixels);
        Assert.Equal(before, source.Pixels);
    }

    [Theory]
    [InlineData(4, 3, 0, 0, 0)]
    [InlineData(0, 3, 2, 0, 6)]
    [InlineData(3, 0, 2, 6, 0)]
    [InlineData(0, 0, int.MaxValue, 0, 0)]
    public void ScaleNearest_ZeroFactorOrEmptyImage_RetainsExistingEmptyShape(
        int width, int height, int factor, int expectedWidth, int expectedHeight)
    {
        var source = new RgbaImage(width, height);
        source.Fill(55, 66, 77, 88);
        var before = (byte[])source.Pixels.Clone();
        var result = source.ScaleNearest(factor);
        Assert.Equal(expectedWidth, result.Width);
        Assert.Equal(expectedHeight, result.Height);
        Assert.Empty(result.Pixels);
        Assert.Equal(before, source.Pixels);
    }
}
