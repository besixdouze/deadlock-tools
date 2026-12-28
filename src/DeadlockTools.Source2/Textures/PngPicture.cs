using System.Runtime.InteropServices;
using SkiaSharp;

namespace DeadlockTools.Source2.Textures;

/// <summary>The pixels of a PNG file as they are stored: four bytes each, opacity not multiplied in.</summary>
internal sealed record PngPicture(int Width, int Height, byte[] Rgba)
{
    public static PngPicture Load(string path)
    {
        using var codec = SKCodec.Create(path) ?? throw new InvalidDataException($"{Path.GetFileName(path)} is not a picture.");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, bitmap.GetPixels());
        if (result != SKCodecResult.Success)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} could not be read ({result}).");
        }

        var rgba = new byte[info.BytesSize];
        Marshal.Copy(bitmap.GetPixels(), rgba, 0, rgba.Length);
        return new PngPicture(info.Width, info.Height, rgba);
    }

    public void Save(string path, bool hasAlpha)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Rgba8888, hasAlpha ? SKAlphaType.Unpremul : SKAlphaType.Opaque));
        Marshal.Copy(Rgba, 0, bitmap.GetPixels(), Rgba.Length);
        using var pixels = bitmap.PeekPixels();
        using var data = pixels.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.Sub | SKPngEncoderFilterFlags.Up, 4))
            ?? throw new InvalidDataException("the PNG encoder refused the picture.");
        using var stream = File.Create(path);
        data.SaveTo(stream);
    }
}
