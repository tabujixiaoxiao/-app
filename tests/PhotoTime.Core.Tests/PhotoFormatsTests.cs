using PhotoTime.Core;

namespace PhotoTime.Core.Tests;

public class PhotoFormatsTests
{
    [Theory]
    [InlineData("photo.jpg", true)]
    [InlineData("photo.JPEG", true)]
    [InlineData("photo.png", false)]
    [InlineData("photo.jpg.tmp", false)]
    [InlineData("photojpeg", false)]
    public void FiltersSupportedExtensions(string name, bool expected) =>
        Assert.Equal(expected, PhotoFormats.IsSupportedJpeg(name));
}
