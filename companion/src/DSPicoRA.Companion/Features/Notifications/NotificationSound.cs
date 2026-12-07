using DSPicoRA.Companion.Shared.Rcheevos;
using Microsoft.Extensions.Logging;
using SDL;
using static SDL.SDL3;

namespace DSPicoRA.Companion.Features.Notifications;

/// <summary>
/// Short chimes for achievement unlocks and game completion, played through SDL3 (same library as the DS capture software:
/// WASAPI / Core Audio / PipeWire, PulseAudio, ALSA depending on the OS). The sounds are synthesized, so no asset
/// files are needed. The audio device is opened on the first sound and kept open; if audio fails, the app stays silent.
/// </summary>
public sealed unsafe class NotificationSound : IDisposable
{
    private const int SampleRate = 48000;

    private readonly ILogger<NotificationSound> _logger;
    private readonly object _lock = new();
    private SDL_AudioStream* _stream;
    private bool _failed;

    public NotificationSound(ILogger<NotificationSound> logger)
    {
        _logger = logger;
    }

    public void Play(RcEventType type)
    {
        var notes = type switch
        {
            // C major arpeggios, kept at G5 (784 Hz) and below so they don't sound shrill
            RcEventType.AchievementTriggered => new[] { (523.0, 0.07), (659.0, 0.07), (784.0, 0.30) },
            RcEventType.GameCompleted or RcEventType.SubsetCompleted =>
                [(392.0, 0.10), (523.0, 0.10), (659.0, 0.10), (784.0, 0.50)],
            // leaderboard events have a toast only: RA doesn't ask for sounds
            _ => null,
        };
        if (notes == null)
            return;
        var pcm = Synthesize(notes);
        lock (_lock)
        {
            if (!Open())
                return;
            fixed (short* data = pcm)
                SDL_PutAudioStreamData(_stream, (IntPtr)data, pcm.Length * sizeof(short));
        }
    }

    /// <summary>Mono S16 notes: sine plus a little second harmonic, short attack, exponential decay.</summary>
    public static short[] Synthesize(IReadOnlyList<(double Hz, double Seconds)> notes)
    {
        int total = 0;
        foreach (var n in notes)
            total += (int)(n.Seconds * SampleRate);
        var pcm = new short[total];
        int pos = 0;
        foreach (var (hz, seconds) in notes)
        {
            int len = (int)(seconds * SampleRate);
            int attack = SampleRate / 400; // 2.5 ms, avoids a click
            for (int i = 0; i < len; i++)
            {
                double t = (double)i / SampleRate;
                double env = Math.Exp(-t * 9.0 / seconds * 0.6) * Math.Min(1.0, (double)i / attack);
                // fade the last 5 ms to zero so notes join without a click
                env *= Math.Min(1.0, (len - i) / (SampleRate * 0.005));
                double s = Math.Sin(2 * Math.PI * hz * t) + 0.25 * Math.Sin(4 * Math.PI * hz * t);
                pcm[pos + i] = (short)(s * env * 0.32 * short.MaxValue);
            }
            pos += len;
        }
        return pcm;
    }

    private bool Open()
    {
        if (_stream != null)
            return true;
        if (_failed)
            return false;
        if (!SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_AUDIO))
        {
            Fail();
            return false;
        }
        var spec = new SDL_AudioSpec { format = SDL_AudioFormat.SDL_AUDIO_S16LE, channels = 1, freq = SampleRate };
        var stream = SDL_OpenAudioDeviceStream(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, &spec, null, IntPtr.Zero);
        if (stream == null)
        {
            Fail();
            SDL_QuitSubSystem(SDL_InitFlags.SDL_INIT_AUDIO);
            return false;
        }
        // device streams start paused
        SDL_ResumeAudioStreamDevice(stream);
        _stream = stream;
        return true;
    }

    private void Fail()
    {
        _failed = true;
        _logger.LogWarning("Notification sound off, audio output failed: {Error}", SDL_GetError());
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_stream == null)
                return;
            SDL_DestroyAudioStream(_stream);
            _stream = null;
            SDL_QuitSubSystem(SDL_InitFlags.SDL_INIT_AUDIO);
        }
    }
}
