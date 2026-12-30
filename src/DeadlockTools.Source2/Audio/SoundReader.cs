using DeadlockTools.Core.Audio;
using DeadlockTools.Core.Diagnostics;
using DeadlockTools.Source2.Vpk;
using NLayer;
using ValveResourceFormat;
using ValveResourceFormat.ResourceTypes;

namespace DeadlockTools.Source2.Audio;

/// <summary>A sound as the game stores it.</summary>
/// <param name="Extension">With the dot: <c>.mp3</c>, or <c>.wav</c>.</param>
public sealed record StoredSound(byte[] Bytes, string Extension, double Seconds);

/// <summary>Reads sound files (<c>.vsnd</c>). All of a hero's are MP3 inside, ready to save as they are.</summary>
public static class SoundReader
{
    /// <summary>How long a sound is, without decoding it. 0 for the few files that only point to other sounds.</summary>
    public static double ReadSeconds(GameSession session, string path)
    {
        using var resource = session.LoadCompiled(path);
        return SoundOf(resource, path) is { SoundType: not Sound.AudioFileType.None } sound ? sound.Duration : 0;
    }

    public static StoredSound Read(GameSession session, string path)
    {
        using var resource = session.LoadCompiled(path);
        var sound = SoundOf(resource, path);
        var extension = sound.SoundType switch
        {
            Sound.AudioFileType.MP3 => ".mp3",
            Sound.AudioFileType.WAV => ".wav",
            Sound.AudioFileType.None => throw new AssetFailureException(FailureKind.MissingDependency, path, $"{path} holds no sound of its own: it only points to others."),
            var other => throw new AssetFailureException(FailureKind.UnsupportedFormat, path, $"{path} is stored as {other}, which this version does not read."),
        };

        try
        {
            return new StoredSound(sound.GetSound(), extension, sound.Duration);
        }
        catch (Exception e)
        {
            throw Resources.Classify(e, path, "Could not read the sound in");
        }
    }

    /// <summary>Decodes a sound to play it or to save it as WAV.</summary>
    public static PcmSound Decode(StoredSound sound, string path)
    {
        if (sound.Extension != ".mp3")
        {
            throw new AssetFailureException(FailureKind.UnsupportedFormat, path, $"{path} is not stored as MP3, which is all this version decodes. Exporting it as the game stores it works.");
        }

        try
        {
            using var mp3 = new MpegFile(new MemoryStream(sound.Bytes));
            var samples = new List<short>((int)(sound.Seconds * mp3.SampleRate * mp3.Channels) + 4096);
            var buffer = new float[8192];
            for (int read; (read = mp3.ReadSamples(buffer, 0, buffer.Length)) > 0;)
            {
                for (var i = 0; i < read; i++)
                {
                    samples.Add(PcmSound.ToSample(buffer[i]));
                }
            }

            return samples.Count > 0
                ? new PcmSound(mp3.SampleRate, mp3.Channels, [.. samples])
                : throw new AssetFailureException(FailureKind.CorruptedResource, path, $"{path} decodes to nothing.");
        }
        catch (Exception e)
        {
            throw Resources.Classify(e, path, "Could not decode the sound in");
        }
    }

    private static Sound SoundOf(Resource resource, string path) => resource.DataBlock as Sound
        ?? throw new AssetFailureException(FailureKind.UnsupportedFormat, path, $"{path} is not a sound file any more.");
}
