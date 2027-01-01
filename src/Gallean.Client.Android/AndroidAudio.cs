using Android.Media;
using NAudio.Wave;
using Encoding = Android.Media.Encoding;

namespace Gallean.Client.Android;

internal sealed class AndroidAudioTrackPlayer : IWavePlayer
{
    private const int FramesPerBuffer = 2048;

    private readonly Lock gate = new();
    private AudioTrack? track;
    private IWaveProvider? source;
    private Thread? thread;
    private PlaybackState state = PlaybackState.Stopped;
    private float volume = 1f;
    private bool stopRequested;
    private bool raisedStopped;
    private WaveFormat outputFormat = WaveFormat.CreateIeeeFloatWaveFormat(SoundDecoder.MixerSampleRate, SoundDecoder.MixerChannels);

    public float Volume
    {
        get => volume;
        set
        {
            if (value is < 0f or > 1f)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            volume = value;
            track?.SetVolume(value);
        }
    }

    public PlaybackState PlaybackState => state;

    public WaveFormat OutputWaveFormat => outputFormat;

    public event EventHandler<StoppedEventArgs>? PlaybackStopped;

    public void Init(IWaveProvider waveProvider)
    {
        if (state != PlaybackState.Stopped)
        {
            throw new InvalidOperationException("Audio is already playing.");
        }

        WaveFormat format = waveProvider.WaveFormat;

        if (format.Encoding != WaveFormatEncoding.IeeeFloat || format.Channels != SoundDecoder.MixerChannels)
        {
            throw new ArgumentException("Expected stereo float PCM.", nameof(waveProvider));
        }

        int sampleRate = format.SampleRate;
        int minBuffer = AudioTrack.GetMinBufferSize(sampleRate, ChannelOut.Stereo, Encoding.PcmFloat);

        if (minBuffer <= 0)
        {
            throw new NotSupportedException($"AudioTrack rejected float stereo at {sampleRate} Hz ({minBuffer}).");
        }

        int bufferBytes = Math.Max(minBuffer, sampleRate * format.Channels * sizeof(float) / 5);
        AudioFormat audioFormat = new AudioFormat.Builder()
            .SetEncoding(Encoding.PcmFloat)!
            .SetSampleRate(sampleRate)!
            .SetChannelMask(ChannelOut.Stereo)!
            .Build()!;
        AudioAttributes attributes = new AudioAttributes.Builder()
            .SetUsage(AudioUsageKind.Game)!
            .SetContentType(AudioContentType.Music)!
            .Build()!;
        AudioTrack built = new AudioTrack.Builder()
            .SetAudioAttributes(attributes)!
            .SetAudioFormat(audioFormat)!
            .SetBufferSizeInBytes(bufferBytes)!
            .SetTransferMode(AudioTrackMode.Stream)!
            .Build()!;

        if (built.State != AudioTrackState.Initialized)
        {
            built.Release();
            throw new NotSupportedException("AudioTrack failed to initialize.");
        }

        built.SetVolume(volume);
        track = built;
        source = waveProvider;
        outputFormat = format;
        stopRequested = false;
        raisedStopped = false;
    }

    public void Play()
    {
        if (track is null || source is null)
        {
            throw new InvalidOperationException("Audio is not initialized.");
        }

        lock (gate)
        {
            state = PlaybackState.Playing;
            track.Play();
            thread ??= new Thread(Pump)
            {
                IsBackground = true,
                Name = "GalleanAudio"
            };

            if (!thread.IsAlive)
            {
                thread.Start();
            }
        }
    }

    public void Pause()
    {
        state = PlaybackState.Paused;
        track?.Pause();
    }

    public void Stop()
    {
        Thread? pump;

        lock (gate)
        {
            stopRequested = true;
            state = PlaybackState.Stopped;
            pump = thread;
            track?.Pause();
        }

        if (pump is not null && pump.IsAlive && Thread.CurrentThread != pump)
        {
            pump.Join(1000);
        }

        track?.Stop();
        track?.Flush();
    }

    public void Dispose()
    {
        Stop();
        track?.Release();
        track?.Dispose();
        track = null;
        source = null;
    }

    private void Pump()
    {
        Exception? error = null;

        try
        {
            byte[] buffer = new byte[FramesPerBuffer * SoundDecoder.MixerChannels * sizeof(float)];

            while (!stopRequested)
            {
                if (state != PlaybackState.Playing)
                {
                    Thread.Sleep(10);
                    continue;
                }

                AudioTrack? current = track;
                IWaveProvider? provider = source;

                if (current is null || provider is null)
                {
                    break;
                }

                int read = provider.Read(buffer);

                if (read <= 0)
                {
                    Thread.Sleep(5);
                    continue;
                }

                int offset = 0;

                while (offset < read && state == PlaybackState.Playing && !stopRequested)
                {
                    int wrote = current.Write(buffer, offset, read - offset, WriteMode.NonBlocking);

                    if (wrote == 0)
                    {
                        Thread.Sleep(4);
                        continue;
                    }

                    if (wrote < 0)
                    {
                        if (stopRequested || state != PlaybackState.Playing)
                        {
                            break;
                        }

                        throw new InvalidOperationException($"AudioTrack.Write returned {wrote}.");
                    }

                    offset += wrote;
                }
            }
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            if (state != PlaybackState.Paused)
            {
                state = PlaybackState.Stopped;
            }

            RaiseStopped(error);
        }
    }

    private void RaiseStopped(Exception? error)
    {
        if (raisedStopped)
        {
            return;
        }

        raisedStopped = true;
        PlaybackStopped?.Invoke(this, new StoppedEventArgs(error));
    }
}
