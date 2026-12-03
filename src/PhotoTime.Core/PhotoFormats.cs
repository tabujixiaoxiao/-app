namespace PhotoTime.Core;

public static class PhotoFormats
{
    public static bool IsSupportedJpeg(string name) =>
        name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);
}
