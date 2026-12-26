using L12.Core;
using SDL2;

namespace L12.App;

/// <summary>
/// Plays a PCM WAV through the SDL2 audio queue. SDL is zlib-licensed and ships for Windows,
/// macOS and Linux, so one implementation covers every target, and the WAV parsing is the same
/// <see cref="WavInfo"/> the rest of the app uses.
///
/// Queue mode (SDL_QueueAudio) rather than a callback: no native thread calls back into managed
/// code, and seeking is just "clear the queue and read from somewhere else".
/// </summary>
public sealed class SdlAudioPreview : IAudioPreview
{
    // Keep roughly this much audio queued; refill when it drops below half.
    private const double BufferSeconds = 0.4;

    // How often the position is reported while playing (matches the old DispatcherTimer).
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    private static bool _sdlReady;

    /// <summary>
    /// The device is opened through SDL_OpenAudio, which owns the one default output, so two
    /// previews cannot play at once. The L-12 and R24 views each keep their own instance and both
    /// stay alive once visited, so starting a preview in one has to shut the other down.
    /// </summary>
    private static SdlAudioPreview? _deviceOwner;
    private static readonly object _ownerLock = new();

    private readonly object _lock = new();
    private readonly SynchronizationContext? _ctx = SynchronizationContext.Current;

    private uint _dev;
    private FileStream? _fs;
    private WavInfo? _info;
    private int _srcBytesPerFrame;
    private int _outBytesPerFrame;
    private long _totalFrames;

    // Position is derived: where the last seek landed, plus what we have fed, minus what the
    // device has not consumed yet. Counted in frames, because 24-bit input is widened to 32.
    private long _seekBaseFrame;
    private long _framesFed;

    private Thread? _pump;
    private volatile bool _running;
    private volatile bool _playing;
    private volatile bool _endRaised;
    private bool _endUntold; // the end is reached, but the event for it has not run yet
    private int _seeks; // tells an end reached before a seek from one after it
    private DateTime _lastPoll = DateTime.MinValue;

    public event Action<double>? PositionChanged;
    public event Action? Ended;
    public event Action<string>? Failed;

    public double Duration => _info == null || _info.SampleRate == 0 ? 0 : (double)_totalFrames / _info.SampleRate;
    public bool IsPlaying => _playing;

    public double Position
    {
        get
        {
            lock (_lock)
            {
                if (_info == null || _info.SampleRate == 0) return 0;
                long queued = _dev == 0 || _outBytesPerFrame == 0
                    ? 0
                    : SDL.SDL_GetQueuedAudioSize(_dev) / _outBytesPerFrame;
                long f = Math.Clamp(_seekBaseFrame + _framesFed - queued, 0, _totalFrames);
                return (double)f / _info.SampleRate;
            }
        }
        set => Seek(value);
    }

    public void Open(string path)
    {
        Stop();
        try
        {
            // Whoever had the device loses it, and hears about it through Ended so their UI resets.
            SdlAudioPreview? previous;
            lock (_ownerLock)
            {
                previous = _deviceOwner;
                _deviceOwner = this;
            }
            if (previous != null && !ReferenceEquals(previous, this)) previous.Preempt();

            if (!_sdlReady)
            {
                if (SDL.SDL_Init(SDL.SDL_INIT_AUDIO) != 0)
                    throw new InvalidOperationException($"SDL_Init: {SDL.SDL_GetError()}");
                _sdlReady = true;
            }

            var info = L12Wav.ReadInfo(path);
            ushort fmt = info.BitsPerSample switch
            {
                8  => SDL.AUDIO_U8,
                16 => SDL.AUDIO_S16LSB,
                // SDL has no 24-bit format, so 24-bit frames are widened to 32-bit on the way in.
                24 => SDL.AUDIO_S32LSB,
                32 => SDL.AUDIO_S32LSB,
                _  => throw new NotSupportedException($"{info.BitsPerSample}bit の WAV は再生できません。")
            };

            var want = new SDL.SDL_AudioSpec
            {
                freq = info.SampleRate,
                format = fmt,
                channels = (byte)info.Channels,
                samples = 2048,
                callback = null
            };
            // SDL_OpenAudio rather than SDL_OpenAudioDevice: SDL spells "the system default output"
            // as a NULL device name, and this binding cannot pass one (it dereferences the string).
            // The legacy call always opens the default and hands back device id 1, which the queue
            // functions take. It also permits no format changes, so SDL converts for us instead of
            // handing back a rate we would have to resample.
            if (SDL.SDL_OpenAudio(ref want, IntPtr.Zero) != 0)
                throw new InvalidOperationException($"SDL_OpenAudio: {SDL.SDL_GetError()}");
            const uint dev = 1;

            lock (_lock)
            {
                _info = info;
                _dev = dev;
                _srcBytesPerFrame = info.BytesPerFrame;
                _outBytesPerFrame = info.Channels * (info.BitsPerSample == 24 ? 4 : info.BitsPerSample / 8);
                _totalFrames = info.FrameCount;
                _seekBaseFrame = 0;
                _framesFed = 0;
                _endRaised = _endUntold = false;
                _fs = File.OpenRead(path);
                _fs.Position = info.DataOffset;
            }

            _running = true;
            _pump = new Thread(Pump) { IsBackground = true, Name = "SdlAudioPump" };
            _pump.Start();
        }
        catch (Exception ex)
        {
            Stop();
            Raise(() => { if (_pump == null) Failed?.Invoke(ex.Message); }); // else the next one plays already
        }
    }

    public void Play()
    {
        if (_dev == 0) return;
        _playing = true;
        SDL.SDL_PauseAudioDevice(_dev, 0);
    }

    public void Pause()
    {
        if (_dev == 0) return;
        lock (_lock) _playing = _endUntold = false;
        SDL.SDL_PauseAudioDevice(_dev, 1);
    }

    public void Stop()
    {
        _running = false;
        if (_pump != Thread.CurrentThread) _pump?.Join(500); // the pump stops itself after a read error
        _pump = null;
        _playing = false;

        lock (_lock)
        {
            if (_dev != 0)
            {
                SDL.SDL_PauseAudioDevice(_dev, 1);
                SDL.SDL_ClearQueuedAudio(_dev);
                SDL.SDL_CloseAudio();
                _dev = 0;
            }
            _fs?.Dispose();
            _fs = null;
            _info = null;
            _seekBaseFrame = 0;
            _framesFed = 0;
        }

        lock (_ownerLock)
        {
            if (ReferenceEquals(_deviceOwner, this)) _deviceOwner = null;
        }
    }

    /// <summary>Another preview wants the device: shut down and tell our own view about it.</summary>
    private void Preempt()
    {
        bool wasLoaded = _dev != 0;
        Stop();
        if (wasLoaded) Raise(() => { if (_pump == null) Ended?.Invoke(); });
    }

    private void Seek(double seconds)
    {
        lock (_lock)
        {
            if (_info == null || _fs == null || _dev == 0) return;
            long frame = Math.Clamp((long)(seconds * _info.SampleRate), 0, _totalFrames);
            SDL.SDL_ClearQueuedAudio(_dev);
            _fs.Position = _info.DataOffset + frame * _srcBytesPerFrame;
            _seekBaseFrame = frame;
            _framesFed = 0;
            // To whoever seeks it still plays, and the event that would tell otherwise is void now.
            if (_endUntold) _playing = true;
            _endRaised = _endUntold = false;
            _seeks++;
        }
    }

    /// <summary>
    /// Thread body. Nothing may escape it: an exception on a background thread takes the whole app
    /// down, unsaved edits included — and a read error is ordinary here (the card was pulled).
    /// </summary>
    private void Pump()
    {
        try
        {
            PumpLoop();
        }
        catch (Exception ex)
        {
            _running = false;
            string msg = ex.Message;
            RaiseHere(() => { Stop(); Failed?.Invoke(msg); });
        }
    }

    private unsafe void PumpLoop()
    {
        var src = new byte[64 * 1024];
        var dst = new byte[64 * 1024 / 3 * 4 + 16];

        while (_running)
        {
            bool ended = false;
            int seeks = 0;
            lock (_lock)
            {
                if (_fs != null && _info != null && _dev != 0)
                {
                    long targetBytes = (long)(BufferSeconds * _info.SampleRate) * _outBytesPerFrame;
                    if (SDL.SDL_GetQueuedAudioSize(_dev) < targetBytes / 2)
                    {
                        // Read whole frames only, so a chunk never splits a sample.
                        int want = (int)(targetBytes / 2) / _outBytesPerFrame * _srcBytesPerFrame;
                        want = Math.Min(want, src.Length / _srcBytesPerFrame * _srcBytesPerFrame);
                        long left = _info.DataOffset + _info.DataLength - _fs.Position;
                        want = (int)Math.Min(want, Math.Max(0, left));

                        int got = want > 0 ? _fs.Read(src, 0, want) : 0;
                        got = got / _srcBytesPerFrame * _srcBytesPerFrame;

                        if (got > 0)
                        {
                            int outLen = Widen(src, got, dst);
                            fixed (byte* p = dst)
                            {
                                if (SDL.SDL_QueueAudio(_dev, (IntPtr)p, (uint)outLen) != 0)
                                {
                                    string err = SDL.SDL_GetError();
                                    RaiseHere(() => Failed?.Invoke($"SDL_QueueAudio: {err}"));
                                }
                            }
                            _framesFed += got / _srcBytesPerFrame;
                        }
                        else if (SDL.SDL_GetQueuedAudioSize(_dev) == 0)
                        {
                            // In here, or a seek could come between this and the event.
                            ended = !_endRaised && _playing;
                            seeks = _seeks;
                            if (ended) (_endRaised, _endUntold, _playing) = (true, true, false);
                        }
                    }
                }
            }

            if (ended)
            {
                RaiseHere(() =>
                {
                    if (_seeks != seeks) return;
                    _endUntold = false;
                    Ended?.Invoke();
                });
            }
            else if (_playing && DateTime.UtcNow - _lastPoll >= PollInterval)
            {
                _lastPoll = DateTime.UtcNow;
                double pos = Position;
                RaiseHere(() => PositionChanged?.Invoke(pos));
            }

            Thread.Sleep(20);
        }
    }

    /// <summary>Copy PCM through, widening 24-bit samples to 32-bit. Returns bytes written.</summary>
    private int Widen(byte[] src, int count, byte[] dst)
    {
        if (_info!.BitsPerSample != 24)
        {
            Buffer.BlockCopy(src, 0, dst, 0, count);
            return count;
        }
        int o = 0;
        for (int i = 0; i + 2 < count; i += 3)
        {
            dst[o++] = 0;          // pad the low byte; the 24 bits become the top of an S32 sample
            dst[o++] = src[i];
            dst[o++] = src[i + 1];
            dst[o++] = src[i + 2];
        }
        return o;
    }

    /// <summary>
    /// The same from the pump thread. By the time it runs the user may have stopped or opened something else:
    /// only for the playback that thread belongs to.
    /// </summary>
    private void RaiseHere(Action a)
    {
        var me = Thread.CurrentThread;
        Raise(() => { if (ReferenceEquals(_pump, me)) a(); });
    }

    /// <summary>Run an event on the thread that created us, so view models can touch bindings.</summary>
    private void Raise(Action a)
    {
        if (_ctx != null) _ctx.Post(_ => a(), null);
        else a();
    }

    public void Dispose() => Stop();
}
