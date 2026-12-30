using System.Runtime.InteropServices;
using DeadlockTools.Core.Audio;

namespace DeadlockTools.App.Services;

/// <summary>Windows would not play a sound; the message says why, in its words.</summary>
public sealed class SoundOutputException(string message) : Exception(message);

/// <summary>
/// Plays one sound at a time on Windows' default output, through the waveOut functions every Windows has. Sound goes out
/// in short pieces, so the volume and a jump take effect at once. Members may be called from any thread.
/// </summary>
public sealed partial class SoundPlayer : IDisposable
{
    private readonly Lock opening = new();
    private volatile Output? output;
    private double volume = 1;

    /// <summary>A sound came to its end by itself; it says which. Raised on a worker thread.</summary>
    public event Action<PcmSound>? Ended;

    /// <summary>From 0 to 1.</summary>
    public double Volume
    {
        get => volume;
        set => volume = Math.Clamp(value, 0, 1);
    }

    /// <summary>Where the sound is now, in seconds. 0 when there is none, and while one is opened.</summary>
    public double Position => output?.Position ?? 0;

    /// <summary>
    /// Plays a sound from the start, in place of the one before. Windows takes about a tenth of a second to open an
    /// output, so call it from a worker thread; the other members answer at once meanwhile.
    /// </summary>
    /// <exception cref="SoundOutputException">There is no output, or something else has it to itself.</exception>
    public void Play(PcmSound sound)
    {
        lock (opening)
        {
            Stop();
            output = new Output(this, sound);
        }
    }

    public void Pause() => output?.Pause();

    public void Resume() => output?.Resume();

    public void Seek(double seconds) => output?.Seek(seconds);

    public void Stop()
    {
        lock (opening)
        {
            var last = output;
            output = null;
            last?.Close();
        }
    }

    public void Dispose() => Stop();

    /// <summary>One open output with its buffers and the thread that refills them.</summary>
    private sealed unsafe class Output
    {
        private const int BufferCount = 4;
        private const double BufferSeconds = 0.04;

        private readonly Lock gate = new();
        private readonly SoundPlayer player;
        private readonly PcmSound sound;
        private readonly AutoResetEvent signal = new(false);
        private readonly int framesPerBuffer;
        private readonly WaveHeader* headers;
        private readonly nint device;
        private int startFrame;
        private int nextFrame;
        private bool paused;
        private bool closed;
        private bool ended;

        public Output(SoundPlayer player, PcmSound sound)
        {
            this.player = player;
            this.sound = sound;
            framesPerBuffer = (int)(sound.SampleRate * BufferSeconds);
            var blockSize = sound.Channels * sizeof(short);
            var format = new WaveFormat
            {
                Tag = 1,
                Channels = (ushort)sound.Channels,
                SamplesPerSecond = (uint)sound.SampleRate,
                BytesPerSecond = (uint)(sound.SampleRate * blockSize),
                BlockAlign = (ushort)blockSize,
                BitsPerSample = 16,
            };
            Check(WaveOutOpen(out device, WaveMapper, in format, signal.SafeWaitHandle.DangerousGetHandle(), 0, CallbackEvent));

            headers = (WaveHeader*)NativeMemory.AllocZeroed(BufferCount, (nuint)sizeof(WaveHeader));
            for (var i = 0; i < BufferCount; i++)
            {
                headers[i].Data = NativeMemory.Alloc((nuint)(framesPerBuffer * blockSize));
                headers[i].BufferLength = (uint)(framesPerBuffer * blockSize);
                WaveOutPrepareHeader(device, headers + i, (uint)sizeof(WaveHeader));
            }

            try
            {
                Fill();
            }
            catch (SoundOutputException)
            {
                Free();
                signal.Dispose();
                throw;
            }

            new Thread(Run) { IsBackground = true, Name = "sound" }.Start();
        }

        public double Position
        {
            get
            {
                lock (gate)
                {
                    if (closed)
                    {
                        return 0;
                    }

                    var time = new MmTime { Type = TimeSamples };
                    WaveOutGetPosition(device, ref time, (uint)sizeof(MmTime));
                    // A driver that does not count samples answers in bytes.
                    var frames = time.Type == TimeBytes ? time.Value / (uint)(sound.Channels * sizeof(short)) : time.Value;
                    return Math.Min(startFrame + frames, sound.Frames) / (double)sound.SampleRate;
                }
            }
        }

        public void Pause()
        {
            lock (gate)
            {
                if (!closed)
                {
                    paused = true;
                    WaveOutPause(device);
                }
            }
        }

        public void Resume()
        {
            lock (gate)
            {
                if (!closed)
                {
                    paused = false;
                    WaveOutRestart(device);
                    signal.Set();
                }
            }
        }

        public void Seek(double seconds)
        {
            lock (gate)
            {
                if (closed)
                {
                    return;
                }

                // Resetting hands every buffer back, sets the output's own clock to 0 and lets the next one play.
                WaveOutReset(device);
                startFrame = nextFrame = Math.Clamp((int)(seconds * sound.SampleRate), 0, sound.Frames);
                ended = false;
                if (paused)
                {
                    WaveOutPause(device);
                }

                TryFill();
                signal.Set();
            }
        }

        public void Close()
        {
            lock (gate)
            {
                closed = true;
                Free();
            }

            signal.Set();
        }

        private void Free()
        {
            WaveOutReset(device);
            for (var i = 0; i < BufferCount; i++)
            {
                WaveOutUnprepareHeader(device, headers + i, (uint)sizeof(WaveHeader));
                NativeMemory.Free(headers[i].Data);
            }

            WaveOutClose(device);
            NativeMemory.Free(headers);
        }

        /// <summary>Sound that is already going: when the output goes away (headphones pulled out), it ends there.</summary>
        private void TryFill()
        {
            try
            {
                Fill();
            }
            catch (SoundOutputException)
            {
                nextFrame = sound.Frames;
            }
        }

        /// <summary>Sends the next pieces in every buffer Windows is done with.</summary>
        private void Fill()
        {
            for (var i = 0; i < BufferCount && nextFrame < sound.Frames; i++)
            {
                var header = headers + i;
                if ((header->Flags & HeaderInQueue) != 0)
                {
                    continue;
                }

                var samples = sound.Samples.AsSpan(nextFrame * sound.Channels, Math.Min(framesPerBuffer, sound.Frames - nextFrame) * sound.Channels);
                var target = new Span<short>(header->Data, samples.Length);
                // The ear hears loudness in steps of a factor, so the slider's middle is a quarter of the amplitude.
                var loudness = (float)(player.volume * player.volume);
                for (var s = 0; s < samples.Length; s++)
                {
                    target[s] = (short)(samples[s] * loudness);
                }

                header->BufferLength = (uint)(samples.Length * sizeof(short));
                header->Flags &= ~HeaderDone;
                Check(WaveOutWrite(device, header, (uint)sizeof(WaveHeader)));
                nextFrame += samples.Length / sound.Channels;
            }
        }

        private bool AllPlayed()
        {
            for (var i = 0; i < BufferCount; i++)
            {
                if ((headers[i].Flags & HeaderInQueue) != 0)
                {
                    return false;
                }
            }

            return nextFrame >= sound.Frames;
        }

        private void Run()
        {
            while (true)
            {
                signal.WaitOne();
                var finished = false;
                lock (gate)
                {
                    if (closed)
                    {
                        signal.Dispose();
                        return;
                    }

                    TryFill();
                    if (!ended && !paused && AllPlayed())
                    {
                        finished = ended = true;
                    }
                }

                if (finished)
                {
                    player.Ended?.Invoke(sound);
                }
            }
        }
    }

    private static unsafe void Check(uint result)
    {
        if (result == 0)
        {
            return;
        }

        const int Length = 256;
        var text = stackalloc char[Length];
        throw new SoundOutputException(result is NoDevice or NoDriver
            ? "Windows has no sound output. Connect speakers or headphones and try again."
            : WaveOutGetErrorText(result, text, Length) == 0
                ? $"Windows could not play the sound: {new string(text)}"
                : $"Windows could not play the sound (error {result}).");
    }

    private const uint WaveMapper = uint.MaxValue;
    private const uint CallbackEvent = 0x00050000;
    private const uint HeaderDone = 0x1;
    private const uint HeaderInQueue = 0x10;
    private const uint TimeSamples = 2;
    private const uint TimeBytes = 4;
    private const uint NoDevice = 2;
    private const uint NoDriver = 6;

    // WAVEFORMATEX and MMTIME are packed in the Windows headers.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormat
    {
        public ushort Tag;
        public ushort Channels;
        public uint SamplesPerSecond;
        public uint BytesPerSecond;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WaveHeader
    {
        public void* Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public nuint User;
        public uint Flags;
        public uint Loops;
        public void* Next;
        public nuint Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct MmTime
    {
        public uint Type;
        public uint Value;
        public uint Rest;
    }

    [LibraryImport("winmm.dll", EntryPoint = "waveOutOpen")]
    private static partial uint WaveOutOpen(out nint device, uint deviceId, in WaveFormat format, nint callback, nint instance, uint flags);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutPrepareHeader")]
    private static unsafe partial uint WaveOutPrepareHeader(nint device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutUnprepareHeader")]
    private static unsafe partial uint WaveOutUnprepareHeader(nint device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutWrite")]
    private static unsafe partial uint WaveOutWrite(nint device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutPause")]
    private static partial uint WaveOutPause(nint device);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutRestart")]
    private static partial uint WaveOutRestart(nint device);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutReset")]
    private static partial uint WaveOutReset(nint device);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutClose")]
    private static partial uint WaveOutClose(nint device);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutGetPosition")]
    private static partial uint WaveOutGetPosition(nint device, ref MmTime time, uint size);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutGetErrorTextW")]
    private static unsafe partial uint WaveOutGetErrorText(uint error, char* text, uint size);
}
