using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using DeadlockTools.Core.Maps;
using SkiaSharp;

namespace DeadlockTools.Source2.Maps;

/// <summary>Where a map's finished pictures go. Safe to call from several threads.</summary>
internal interface IMapPictures
{
    /// <param name="rgba">sRGB or plain numbers, opacity not multiplied in.</param>
    /// <returns>What the picture is called from now on.</returns>
    string Save(string name, int width, int height, byte[] rgba, bool hasAlpha);
}

/// <summary>PNG files in a package.</summary>
internal sealed class MapPictureFiles(string packageFolder) : IMapPictures
{
    public const string FolderName = "textures";

    public string Save(string name, int width, int height, byte[] rgba, bool hasAlpha)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, hasAlpha ? SKAlphaType.Unpremul : SKAlphaType.Opaque));
        Marshal.Copy(rgba, 0, bitmap.GetPixels(), rgba.Length);
        using var pixels = bitmap.PeekPixels();
        using var data = pixels.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.Sub | SKPngEncoderFilterFlags.Up, 4))
            ?? throw new InvalidDataException("the PNG encoder refused the picture.");
        using (var stream = File.Create(Path.Combine(packageFolder, FolderName, name + ".png")))
        {
            data.SaveTo(stream);
        }

        return $"{FolderName}/{name}.png";
    }
}

/// <summary>Kept in memory, for drawing with them.</summary>
internal sealed class MapPictureMemory : IMapPictures
{
    private readonly ConcurrentDictionary<string, SurfacePicture> pictures = new(StringComparer.Ordinal);

    public SurfacePicture this[string name] => pictures[name];

    public string Save(string name, int width, int height, byte[] rgba, bool hasAlpha)
    {
        pictures[name] = new SurfacePicture(width, height, rgba);
        return name;
    }
}
