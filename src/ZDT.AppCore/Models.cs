using L12.Core;

namespace L12.App;

/// <summary>Row in the track list; a view over one <see cref="L12Track"/> slot.</summary>
public sealed class TrackRow : ObservableObject
{
    private readonly L12Track _track;

    public TrackRow(L12Track track) => _track = track;

    /// <summary>The matching mixer channel (same instance the mixer uses), so mute stays in sync both ways.</summary>
    public ChannelRow? Channel { get; set; }

    private bool _isSelected;
    /// <summary>Highlighted when this track's channel is the selected one (synced with the mixer).</summary>
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private bool _isPreviewing;
    /// <summary>True while this track is the one being previewed (shows the seek controls).</summary>
    public bool IsPreviewing { get => _isPreviewing; set => Set(ref _isPreviewing, value); }

    private string _transportGlyph = "▶";
    /// <summary>Play/pause glyph for this row's transport button (▶ normally, ⏸ when this track is playing).</summary>
    public string TransportGlyph { get => _transportGlyph; set => Set(ref _transportGlyph, value); }

    /// <summary>Local WAV to preview: what the track will hold, so a queued import wins over the current file.</summary>
    public string? PreviewPath => _track.ImportSource ?? _track.ExistingPath;
    public bool CanPreview => PreviewPath != null;

    /// <summary>Track length from the WAV header (0 if unknown). Lets the seek bar get its range immediately.</summary>
    public double DurationSec => _track.Info?.Seconds ?? 0;

    public int Slot => _track.Slot;
    public string Label => $"Track {_track.Label}";
    public string Kind => _track.Stereo ? "Stereo" : "Mono";
    public bool IsPresent => _track.Present;
    public bool IsEmpty => !_track.Present;

    public string StatusGlyph => _track.Present ? "●" : "○"; // ● / ○
    public string StatusText => _track.ImportSource != null ? "取り込み予定"
                              : _track.Present ? "あり" : "なし";

    public string FileName => _track.FileName;

    public string FormatText
    {
        get
        {
            var i = _track.Info;
            if (i == null) return _track.Present ? "(不明な形式)" : "—";
            return $"{i.SampleRate/1000.0:0.0}kHz / {i.BitsPerSample}bit / {i.Channels}ch";
        }
    }

    public string LengthText
    {
        get
        {
            var i = _track.Info;
            if (i == null) return "";
            var t = TimeSpan.FromSeconds(i.Seconds);
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        }
    }

    public string? PendingSource => _track.ImportSource == null ? null : System.IO.Path.GetFileName(_track.ImportSource);

    /// <summary>Re-raise all bindings after the underlying track changed.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(IsPresent));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(StatusGlyph));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(FormatText));
        OnPropertyChanged(nameof(LengthText));
        OnPropertyChanged(nameof(PendingSource));
        OnPropertyChanged(nameof(PreviewPath));
        OnPropertyChanged(nameof(CanPreview));
    }
}

/// <summary>An entry in the mix selector (Master / Mon A-E).</summary>
public sealed class MixOption : ObservableObject
{
    public required string Name { get; init; }
    public required ZdtFile.FaderMode Mode { get; init; }

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
}

/// <summary>Row in the mixer; a view over one channel's ZDT settings + its fader for the selected mix.</summary>
public sealed class ChannelRow : ObservableObject
{
    private readonly ZdtFile _zdt;
    private readonly ChannelView _ch;
    private readonly int _slot;
    private readonly Func<ZdtFile.FaderMode> _currentMix;
    private readonly Func<bool> _eqFx;

    public ChannelRow(ZdtFile zdt, int slot, Func<ZdtFile.FaderMode> currentMix, Func<bool> eqFx)
    {
        _zdt = zdt;
        _eqFx = eqFx;
        _slot = slot;
        _ch = zdt.Channel(slot);
        _currentMix = currentMix;
        Label = ZdtFile.TrackLabels[slot];
    }

    public string Label { get; }

    public bool Mute
    {
        get => _ch.Mute != 0;
        set { _ch.Mute = value ? 1 : 0; OnPropertyChanged(); }
    }

    /// <summary>EQ &amp; FX are unavailable at 96 kHz (only pan works) — used to grey out controls.</summary>
    public bool EqFxAvailable => _eqFx();

    /// <summary>Slots 8 (9/10) and 9 (11/12) are the stereo pairs that have a USB interface toggle.</summary>
    public bool IsStereo => _slot >= 8;

    /// <summary>USB audio-interface on/off for the stereo pair (channel +0x2C).</summary>
    public bool UsbEnabled { get => _ch.Usb != 0; set { _ch.Usb = value ? 1 : 0; OnPropertyChanged(); } }

    /// <summary>Fader level 0..127 for the currently selected mix.</summary>
    public int Fader
    {
        get => _zdt.GetFader(_currentMix(), _slot);
        set { _zdt.SetFader(_currentMix(), _slot, Math.Clamp(value, 0, 127)); OnPropertyChanged(); OnPropertyChanged(nameof(FaderDbText)); OnPropertyChanged(nameof(FaderDbShort)); }
    }

    /// <summary>Fader level as dB text (e.g. "0.0 dB", "-∞ dB").</summary>
    public string FaderDbText => FaderScale.ToText(Fader);

    /// <summary>Compact fader dB (no unit) for the narrow vertical strip.</summary>
    public string FaderDbShort => FaderScale.ToTextShort(Fader);

    /// <summary>Re-read the fader after the selected mix changed.</summary>
    public void OnMixChanged()
    {
        OnPropertyChanged(nameof(Fader));
        OnPropertyChanged(nameof(FaderDbText));
        OnPropertyChanged(nameof(FaderDbShort));
    }

    /// <summary>Pan 0 (L100) .. 48 (center) .. 96 (R100).</summary>
    public int Pan
    {
        get => _ch.Pan;
        set { _ch.Pan = value; OnPropertyChanged(); OnPropertyChanged(nameof(PanText)); }
    }

    public string PanText
    {
        get
        {
            int p = _ch.Pan;
            if (p == 48) return "CENTER";
            int pct = (int)Math.Round(Math.Abs(p - 48) / 48.0 * 100);
            return p < 48 ? $"L{pct}" : $"R{pct}";
        }
    }

    // At 96 kHz the L-12 bypasses EQ (pan only), so show it unchecked regardless of the
    // stored on/off byte. The raw value is preserved (setter untouched) — the section is
    // also greyed via EqFxAvailable, so the user can't toggle it here.
    public bool EqEnabled { get => EqFxAvailable && _ch.EqEnabled; set { _ch.EqEnabled = value; OnPropertyChanged(); } }
    public bool LowCut    { get => _ch.LowCut;    set { _ch.LowCut = value;    OnPropertyChanged(); } }

    public int HiGainDb  { get => _ch.HiGainDb;  set { _ch.HiGainDb  = value; OnPropertyChanged(); } }
    public int MidGainDb { get => _ch.MidGainDb; set { _ch.MidGainDb = value; OnPropertyChanged(); } }
    public int LowGainDb { get => _ch.LowGainDb; set { _ch.LowGainDb = value; OnPropertyChanged(); } }

    public int FxSend { get => _ch.FxSend; set { _ch.FxSend = value; OnPropertyChanged(); OnPropertyChanged(nameof(FxSendDbText)); } }

    /// <summary>FX send as dB text (-∞..+10 dB knob fader).</summary>
    public string FxSendDbText => FxSendScale.ToText(_ch.FxSend);

    public int MidFreqIndex { get => _ch.MidFreqIndex; set { _ch.MidFreqIndex = value; OnPropertyChanged(); } }

    /// <summary>Mid-band frequency choices, e.g. "800Hz" / "8kHz".</summary>
    public static string[] MidFreqLabels { get; } = BuildMidFreqLabels();

    public string[] MidFreqOptions => MidFreqLabels;

    /// <summary>Re-raise every binding (after a track swap changed the underlying ZDT data).</summary>
    public void RefreshAll()
    {
        OnPropertyChanged(nameof(Mute));
        OnPropertyChanged(nameof(Fader)); OnPropertyChanged(nameof(FaderDbText)); OnPropertyChanged(nameof(FaderDbShort));
        OnPropertyChanged(nameof(Pan)); OnPropertyChanged(nameof(PanText));
        OnPropertyChanged(nameof(EqEnabled)); OnPropertyChanged(nameof(LowCut));
        OnPropertyChanged(nameof(HiGainDb)); OnPropertyChanged(nameof(MidGainDb)); OnPropertyChanged(nameof(LowGainDb));
        OnPropertyChanged(nameof(FxSend)); OnPropertyChanged(nameof(FxSendDbText)); OnPropertyChanged(nameof(MidFreqIndex));
        OnPropertyChanged(nameof(UsbEnabled)); OnPropertyChanged(nameof(EqFxAvailable));
    }

    private static string[] BuildMidFreqLabels()
    {
        var t = ChannelView.MidFreqTable;
        var a = new string[t.Length];
        for (int i = 0; i < t.Length; i++)
            a[i] = t[i] >= 1000 ? $"{t[i] / 1000.0:0.#}kHz" : $"{t[i]}Hz";
        return a;
    }
}
