using System.Buffers.Binary;

namespace DeadlockTools.Core.Audio;

/// <summary>A sound as numbers: 16 bits each, the channels taking turns.</summary>
public sealed record PcmSound(int SampleRate, int Channels, short[] Samples)
{
    public int Frames => Samples.Length / Channels;

    public double Seconds => (double)Frames / SampleRate;

    /// <summary>The same as a WAV file, which every sound editor and game engine opens.</summary>
    public byte[] ToWav()
    {
        const int HeaderSize = 44;
        var size = Samples.Length * sizeof(short);
        var wav = new byte[HeaderSize + size];
        var header = wav.AsSpan(0, HeaderSize);
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], HeaderSize - 8 + size);
        "WAVEfmt "u8.CopyTo(header[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], (short)Channels);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], SampleRate * Channels * sizeof(short));
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], (short)(Channels * sizeof(short)));
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], 16);
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], size);
        for (var i = 0; i < Samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(HeaderSize + i * sizeof(short)), Samples[i]);
        }

        return wav;
    }

    /// <summary>A decoder's number as 16 bits. Some lines are louder than full scale; like every player, this cuts the top off.</summary>
    public static short ToSample(float value) => (short)Math.Clamp(MathF.Round(value * short.MaxValue), short.MinValue, short.MaxValue);
}
