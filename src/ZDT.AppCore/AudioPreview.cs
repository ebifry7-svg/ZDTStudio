namespace L12.App;

/// <summary>
/// The seam that replaced WPF's MediaPlayer. Shaped after the members the view models actually
/// used, plus <see cref="PositionChanged"/> so the seek bar no longer needs a UI-thread timer of
/// its own. Events are raised on the thread that constructed the instance.
/// </summary>
public interface IAudioPreview : IDisposable
{
    /// <summary>Load a PCM WAV. Any file already loaded is stopped first.</summary>
    void Open(string path);

    void Play();
    void Pause();

    /// <summary>Stop and release the audio device.</summary>
    void Stop();

    /// <summary>Playback position in seconds; assigning seeks.</summary>
    double Position { get; set; }

    /// <summary>Length in seconds, 0 when nothing is loaded.</summary>
    double Duration { get; }

    bool IsPlaying { get; }

    /// <summary>Position advanced while playing. Also raised when another preview takes over.</summary>
    event Action<double>? PositionChanged;

    /// <summary>Playback reached the end of the file, or was cut short by another preview.</summary>
    event Action? Ended;

    /// <summary>The file could not be opened or played; carries a message to show the user.</summary>
    event Action<string>? Failed;
}
