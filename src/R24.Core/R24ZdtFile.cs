using System.Reflection;
using System.Text;

namespace R24.Core;

/// <summary>
/// Reader/writer for a ZOOM R24 <c>PRJDATA.ZDT</c> project-management file.
///
/// The file is a 15644-byte fixed-layout binary (no checksum found). Track assignment is the
/// core feature: each of the 24 tracks owns a 256-byte record at <c>0x6C0 + (n-1)*0x100</c>, and
/// the assigned WAV's filename is stored null-terminated (Shift-JIS) at record <c>+0x08</c>. A
/// non-empty filename means the track is assigned. We keep the raw bytes intact and read/write
/// typed views, so any undocumented bytes are preserved (same non-destructive approach as L-12).
///
/// Field offsets: see docs/ZDT_R24_FORMAT.md.
/// </summary>
public sealed class R24ZdtFile
{
    public const int FileSize = 15644;
    public const string HeaderText = "ZOOM R24   PROJECT DATA VER0001";
    private const string TemplateResourceName = "R24.Core.Resources.PRJDATA.empty-template.ZDT";

    /// <summary>R24 has 24 tracks.</summary>
    public const int TrackCount = 24;

    private const int TrackRecordBase = 0x6C0;
    private const int TrackRecordStride = 0x100;
    private const int FileNameOffset = 0x08;
    private const int MaxFileNameBytes = TrackRecordStride - FileNameOffset; // room within one record

    // Per-track scalar tables (24 × u32-LE). Defaults from the empty template.
    private const int FaderBase = 0x60; // default 100
    private const int PanBase = 0xC0;   // default 50 (center)

    /// <summary>Shift-JIS (code page 932) — R24 stores WAV filenames in this encoding.</summary>
    private static readonly Encoding Sjis;

    static R24ZdtFile()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Sjis = Encoding.GetEncoding(932);
    }

    private readonly byte[] _data;

    private R24ZdtFile(byte[] data)
    {
        if (data.Length != FileSize)
            throw new InvalidDataException($"Expected {FileSize} bytes, got {data.Length}.");
        _data = data;
        ValidateHeader();
    }

    // ---- Construction ------------------------------------------------------

    public static R24ZdtFile Load(string path) => new(File.ReadAllBytes(path));

    public static R24ZdtFile FromBytes(byte[] data) => new((byte[])data.Clone());

    /// <summary>Create a fresh project file from the embedded known-good empty template.</summary>
    public static R24ZdtFile CreateNew()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(TemplateResourceName)
            ?? throw new InvalidOperationException($"Embedded template '{TemplateResourceName}' not found.");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return new R24ZdtFile(ms.ToArray());
    }

    /// <summary>
    /// Write through "path.tmp" and rename, so a write that stops halfway (the card is pulled) leaves the
    /// previous file whole: without a readable PRJDATA.ZDT the device cannot open the project at all.
    /// </summary>
    /// <returns>The bytes written: an edit made meanwhile is not among them.</returns>
    public byte[] Save(string path)
    {
        byte[] data = ToBytes();
        string tmp = path + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(data);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
            return data;
        }
        catch
        {
            try { File.Delete(tmp); } catch { /* best effort */ }
            throw;
        }
    }

    public byte[] ToBytes() => (byte[])_data.Clone();

    private void ValidateHeader()
    {
        var header = Encoding.ASCII.GetString(_data, 0, HeaderText.Length);
        if (header != HeaderText)
            throw new InvalidDataException($"Not an R24 PRJDATA.ZDT (header='{header}').");
    }

    // ---- Low-level accessors ----------------------------------------------

    public int GetU32(int offset) => BitConverter.ToInt32(_data, offset);

    public void SetU32(int offset, int value) =>
        BitConverter.GetBytes(value).CopyTo(_data, offset);

    private static int RecordOffset(int track)
    {
        if ((uint)track >= TrackCount)
            throw new ArgumentOutOfRangeException(nameof(track), track, $"track must be 0..{TrackCount - 1}");
        return TrackRecordBase + track * TrackRecordStride;
    }

    // ---- Track filename (the authoritative assignment) ---------------------

    /// <summary>
    /// The WAV filename assigned to <paramref name="track"/> (0-based), or "" if unassigned.
    /// Read is truncated at the null terminator (R24 doesn't wipe trailing bytes on unassign).
    /// </summary>
    public string GetTrackFileName(int track)
    {
        int start = RecordOffset(track) + FileNameOffset;
        int end = start;
        int limit = start + MaxFileNameBytes;
        while (end < limit && _data[end] != 0) end++;
        return end == start ? "" : Sjis.GetString(_data, start, end - start);
    }

    /// <summary>Assign a WAV filename to a track (Shift-JIS, null-terminated). Empty string clears it.</summary>
    public void SetTrackFileName(int track, string fileName)
    {
        // Unchanged name -> touch nothing. The device leaves the tail of a previous, longer filename
        // sitting after the null terminator, and zero-filling it on every save is a gratuitous edit to
        // bytes we were not asked to change. Skipping the write keeps a plain save (and a save-as of
        // an unedited project) byte-identical to what the R24 wrote.
        if (GetTrackFileName(track) == (fileName ?? "")) return;

        int start = RecordOffset(track) + FileNameOffset;
        // Clear the whole filename field first (safe: R24 tolerates zero-fill on unassign).
        Array.Clear(_data, start, MaxFileNameBytes);
        if (string.IsNullOrEmpty(fileName)) return;

        byte[] enc = Sjis.GetBytes(fileName);
        if (enc.Length >= MaxFileNameBytes)
            throw new InvalidOperationException(
                $"Filename too long for a track record ({enc.Length} bytes, max {MaxFileNameBytes - 1}).");
        enc.CopyTo(_data, start);
        // remaining bytes stay 0 -> null terminator
    }

    public bool IsAssigned(int track) => GetTrackFileName(track).Length > 0;

    // ---- protect -----------------------------------------------------------

    /// <summary>u32 at 0x30: 1 = protected, 0 = normal.</summary>
    private const int ProtectOffset = 0x30;

    /// <summary>
    /// Whether the project is protected against overwrite/erase on the device. Stored as a u32 at
    /// 0x30 (1 = protected, 0 = normal), located 2026-07-22 by diffing a protected sample
    /// ("protect ultla", 0x30 = 1) against all 13 unprotected card projects (0x30 = 0). The empty
    /// template is 0, so new projects start unprotected. L-12's equivalent flag is at 0x5C8.
    /// </summary>
    public bool Protected
    {
        get => GetU32(ProtectOffset) != 0;
        set => SetU32(ProtectOffset, value ? 1 : 0);
    }

    // ---- sample rate (flag offset not yet located) -------------------------

    /// <summary>u32 at 0x2710: 0 = 44.1 kHz, 1 = 48 kHz (the R24's two rates — no 96k).</summary>
    private const int SampleRateOffset = 0x2710;

    /// <summary>
    /// Sample-rate flag. Located 2026-07-31: a project the user recorded at 48 kHz differed from the
    /// factory-reset baseline in exactly one byte, 0x2710 (0 → 1). Until then this was a documented
    /// stub because every sample we had was 44.1 kHz. Project sample-rate consistency is additionally
    /// enforced app-side in <see cref="R24Project"/> from the tracks' WAV headers.
    /// </summary>
    public int SampleRate
    {
        get => GetU32(SampleRateOffset);
        set => SetU32(SampleRateOffset, value);
    }

    /// <summary>The sample rate in Hz corresponding to <see cref="SampleRate"/>.</summary>
    public int SampleRateHz => SampleRate == 1 ? 48000 : 44100;

    /// <summary>Map a sample rate in Hz to its R24 flag value (44.1k = 0, 48k = 1).</summary>
    public static int SampleRateFlag(int hz) => hz == 48000 ? 1 : 0;

    // ---- click (metronome block, decoded 2026-07-22, corrected 2026-07-24) -----

    // 0x26F0 = click MODE/timing: 0 = OFF, 1 = PLAY&REC, 2 = REC only, 3 = PLAY — all confirmed on
    //   hardware (2 by PRJ012, 2026-08-01). The mode says WHEN the click sounds, not whether a source
    //   exists.
    // 0x26FC = which track is the click source. 0 = NO track designated (factory reset value); mono
    //   track N = N+4, stereo pair on odd track N = 28+(N+1)/2 — both formulas confirmed against
    //   device-written samples. The click SOURCE is the WAV on the designated track if present, else
    //   the internal metronome. There is no separate on/off flag (verified by full byte-diff).
    private const int ClickModeOffset = 0x26F0;
    private const int ClickTrackOffset = 0x26FC;

    /// <summary>Mode written when a project that never had a click gets one (user spec 2026-07-25).</summary>
    public const int ClickModeDefault = 1; // PLAY&REC

    /// <summary>Mode written to turn the click off — confirmed by a factory-reset project (2026-07-31).</summary>
    public const int ClickModeOff = 0;

    /// <summary>
    /// Selector value meaning "no track is designated as the click", i.e. the internal metronome only.
    /// A factory-reset project holds 0 here, which is what finally made a real click RELEASE possible:
    /// before that we could only move the designation, never clear it, and the designated track stayed
    /// occupied (see the occupation model in docs/ZDT_R24_FORMAT.md).
    /// </summary>
    public const int ClickTrackNone = 0;

    /// <summary>Modes in which the click sounds: PLAY&amp;REC, REC only, PLAY.</summary>
    public bool ClickModeIsActive => GetU32(ClickModeOffset) is 1 or 2 or 3;

    /// <summary>Raw click mode (0x26F0). Preserve an existing project's value; write <see cref="ClickModeDefault"/> for a fresh assign.</summary>
    public int ClickMode { get => GetU32(ClickModeOffset); set => SetU32(ClickModeOffset, value); }

    /// <summary>Raw click track selector value (0x26FC). See ClickValueFor* / TryDecodeClickValue.</summary>
    public int ClickTrackValue { get => GetU32(ClickTrackOffset); set => SetU32(ClickTrackOffset, value); }

    /// <summary>Selector value for a MONO track (1-based): observed anchor track24→28; linear N+4.</summary>
    public static int ClickValueForMono(int trackNumber) => trackNumber + 4;

    /// <summary>Selector value for a STEREO pair given its odd track (1-based): pair k = 28+k; anchor 23/24→40, 5/6→31 (hw-confirmed).</summary>
    public static int ClickValueForPair(int oddTrackNumber) => 28 + (oddTrackNumber + 1) / 2;

    /// <summary>
    /// Decode a selector value to a 0-based track index (odd side for a pair), or -1 if out of the
    /// known mono (5..28) / pair (29..40) ranges. Mode is NOT considered here — callers gate on
    /// <see cref="ClickModeIsActive"/> and on the target track actually holding a WAV.
    /// </summary>
    public int ClickTrackIndex => TryDecodeClickValue(ClickTrackValue) is { } d ? d.TrackNumber - 1 : -1;

    /// <summary>Decode a selector value to (isPair, 1-based track number — odd track for a pair), or null if unknown.</summary>
    public static (bool IsPair, int TrackNumber)? TryDecodeClickValue(int value)
    {
        if (value is >= 5 and <= 28) return (false, value - 4);
        if (value is >= 29 and <= 40) return (true, (value - 28) * 2 - 1);
        return null;
    }

    // 0x2704 = click volume. The true factory default is 50 (both expert samples read 50). Our embedded
    //   empty template was normalized 80 -> 50 on 2026-07-24 after establishing that 80 was a value the
    //   friend's device carried over via the "continue" new-project option, NOT a default. So a NEW
    //   project (template clone) starts at 50. We never auto-write 0x2704 on load/save/click-assign, so
    //   an EXISTING project's own click volume is always preserved as-is (per user spec 2026-07-24).
    private const int ClickVolumeOffset = 0x2704;

    /// <summary>Factory default click volume (used by the normalized empty template; new projects start here).</summary>
    public const int ClickVolumeDefault = 50;

    /// <summary>Raw click volume (0x2704). Existing projects keep their own value — we never force the default onto them.</summary>
    public int ClickVolume { get => GetU32(ClickVolumeOffset); set => SetU32(ClickVolumeOffset, value); }

    // ---- Per-track bit mask at 0x54 ---------------------------------------

    /// <summary>
    /// u32 at 0x54 holding one bit per track (bit 0 = track 1 … bit 23 = track 24). Every device
    /// project starts with all 24 bits set — the friend's projects, his 0-track empties and our empty
    /// template are all 0x00FFFFFF — and the expert's projects have bits cleared here and there.
    ///
    /// Leading interpretation (user, 2026-07-27): <b>bit clear = that track is MUTED</b>. It explains
    /// every sample: the friend never mutes (and verified playback on hardware), the expert mutes
    /// while working, a lone bit sits on a MONO track in ULTRA, and 07EASYCOME's click track — which
    /// you would keep out of the main mix — is clear. A stereo-link flag was the other candidate but
    /// fits worse: it would only need 12 bits, and stereo WAVs sit on cleared pairs in ULTRA_P and the
    /// older 06ALONE. Not hardware-confirmed either way (one mute/unmute export would settle it).
    ///
    /// Whichever it is, SETTING the bits of a track we just assigned is the right move — "audible"
    /// under the mute reading, "linked" under the stereo reading — so that's all we ever do here. We
    /// never clear a bit: that would silently undo a mute the user set on the device.
    /// </summary>
    private const int TrackFlagsOffset = 0x54;

    /// <summary>Raw 0x54 mask (bit n = track n+1). Exposed mainly for diffing/diagnostics.</summary>
    public int TrackFlags { get => GetU32(TrackFlagsOffset); set => SetU32(TrackFlagsOffset, value); }

    /// <summary>Whether the track's 0x54 bit is set (believed to mean "not muted").</summary>
    public bool GetTrackAudible(int track) => ((GetU32(TrackFlagsOffset) >> Index(track)) & 1) != 0;

    /// <summary>
    /// Set a track's 0x54 bit. Called with true when a slot is filled (see the field's remarks); the
    /// false case exists only for <see cref="SwapTrackAudible"/>, where the bit is not being cleared
    /// but carried to another slot.
    /// </summary>
    public void SetTrackAudible(int track, bool audible)
    {
        int mask = GetU32(TrackFlagsOffset);
        int bit = 1 << Index(track);
        SetU32(TrackFlagsOffset, audible ? mask | bit : mask & ~bit);
    }

    /// <summary>
    /// Exchange two tracks' mute bits. Hardware-confirmed (06ALONEY -> 06ALONEZ, where a track muted
    /// on the device and then moved arrived muted at its new slot): mute belongs to the AUDIO, so a
    /// swap carries it rather than forcing both slots audible.
    /// </summary>
    public void SwapTrackAudible(int a, int b)
    {
        if (a == b) return;
        (bool va, bool vb) = (GetTrackAudible(a), GetTrackAudible(b));
        SetTrackAudible(a, vb);
        SetTrackAudible(b, va);
    }

    // ---- Stereo link (0x6C0) ----------------------------------------------

    /// <summary>
    /// u32 at 0x6C0 holding the stereo-link flags: **12 bits, one per adjacent pair** (bit 0 = tracks
    /// 1/2 … bit 11 = 23/24). Located 2026-07-31 from a project where every pair was linked on the
    /// device (`0x00000FFF`); a factory reset holds 0.
    ///
    /// Across every sample the rule is exact, 35 assigned tracks with no exception: **a stereo WAV
    /// always sits on a LINKED pair and a mono WAV on an UNLINKED one.** So unlike the mute mask this
    /// is not a user preference but structure that follows the assignment — the tool sets it for a
    /// stereo assignment and clears it for a mono one. (The device leaves links on pairs whose audio
    /// was removed, so we don't clear on unassign either; the next mono assignment does it.)
    ///
    /// Note this sits inside what looks like track 1's record but is global — as is the master fader
    /// at 0x6C4. Only 0x6C0+n*0x100+0x08 onward is genuinely per-track.
    /// </summary>
    private const int StereoLinkOffset = 0x6C0;

    /// <summary>Raw 12-bit stereo-link mask (bit 0 = pair 1/2). Exposed for diagnostics.</summary>
    public int StereoLinkMask { get => GetU32(StereoLinkOffset); set => SetU32(StereoLinkOffset, value); }

    /// <summary>Whether the pair containing this track is stereo-linked.</summary>
    public bool GetStereoLinkForTrack(int track) =>
        ((GetU32(StereoLinkOffset) >> (Index(track) / 2)) & 1) != 0;

    /// <summary>Link or unlink the pair containing this track.</summary>
    public void SetStereoLinkForTrack(int track, bool linked)
    {
        int mask = GetU32(StereoLinkOffset);
        int bit = 1 << (Index(track) / 2);
        SetU32(StereoLinkOffset, linked ? mask | bit : mask & ~bit);
    }

    // ---- Per-track channel block (0x240, stride 0x30) ----------------------

    /// <summary>
    /// 24 blocks of 48 bytes (twelve u32s) running 0x240..0x6BF — one per track, filling the gap
    /// exactly up to the assignment records at 0x6C0. Factory default for every track is
    /// <c>1,12,0,12, 1,14,4,12, 1,5,0,12</c>, which reads like three parameter groups (the R24's
    /// per-channel EQ / send section). We have not pinned down the individual fields and do not edit
    /// them — but a hardware swap moves the whole block with the audio (06ALONE0 -> 06ALONEY: the two
    /// values the user had altered travelled to the destination track), so a swap here does the same.
    /// </summary>
    private const int ChannelBlockBase = 0x240;
    private const int ChannelBlockStride = 0x30;

    /// <summary>Exchange the whole per-track channel block of two slots, bytes as-is.</summary>
    public void SwapChannelBlocks(int a, int b)
    {
        if (a == b) return;
        int oa = ChannelBlockBase + Index(a) * ChannelBlockStride;
        int ob = ChannelBlockBase + Index(b) * ChannelBlockStride;
        for (int i = 0; i < ChannelBlockStride; i++)
            (_data[oa + i], _data[ob + i]) = (_data[ob + i], _data[oa + i]);
    }

    // ---- Per-track phrase record (0x28E0, stride 0xD8) ---------------------

    /// <summary>
    /// A second per-track array, 24 records of 216 bytes starting at 0x28E0, holding the track's
    /// *musical* properties (as opposed to the mixer/assignment record at 0x6C0). Only five u32s
    /// are ever non-zero; the rest of every record is zero in all 30 samples.
    ///
    /// <code>
    /// +0x00  recorded length in ticks at 48 PPQN (written by the device when it records;
    ///        stays 0 for tracks whose WAV was placed from a PC — playback is fine either way)
    /// +0x04  always 1
    /// +0x08  always 1
    /// +0x0C  LOOP-track flag (0/1)                       ← PRJ011, tracks 1-8
    /// +0x10  per-track tempo, BPM x10, default 1200 = time-stretch reference
    /// </code>
    ///
    /// Note the last record runs 4 bytes past EOF (0x28E0 + 24*0xD8 = 0x3D20 &gt; 15644); only its
    /// trailing zeros are cut off, so every field above is addressable for all 24 tracks.
    /// </summary>
    private const int PhraseBase = 0x28E0;
    private const int PhraseStride = 0xD8;
    private const int PhraseLengthTicks = 0x00;
    private const int PhraseLoop = 0x0C;
    private const int PhraseTempo = 0x10;

    /// <summary>Default per-track tempo (120.0 BPM) — what a factory-reset project holds.</summary>
    public const int PhraseTempoDefault = 1200;

    private static int Phrase(int track, int field) => PhraseBase + Index(track) * PhraseStride + field;

    /// <summary>
    /// Whether the track is designated a LOOP track on the device. Such a track's length is musical
    /// (it loops to the project tempo), so the tool must treat it as read-only rather than let an
    /// arbitrary WAV be dropped onto it.
    /// </summary>
    public bool GetTrackLoop(int track) => GetU32(Phrase(track, PhraseLoop)) != 0;
    public void SetTrackLoop(int track, bool loop) => SetU32(Phrase(track, PhraseLoop), loop ? 1 : 0);

    /// <summary>Recorded length in ticks (48 per quarter note); 0 for PC-placed WAVs.</summary>
    public int GetTrackLengthTicks(int track) => GetU32(Phrase(track, PhraseLengthTicks));
    public void SetTrackLengthTicks(int track, int ticks) => SetU32(Phrase(track, PhraseLengthTicks), ticks);

    /// <summary>Per-track tempo (BPM x10) used as the time-stretch reference. Default 1200.</summary>
    public int GetTrackTempo(int track) => GetU32(Phrase(track, PhraseTempo));
    public void SetTrackTempo(int track, int tempoX10) => SetU32(Phrase(track, PhraseTempo), tempoX10);

    /// <summary>
    /// Exchange the phrase records of two slots. These describe the AUDIO (its musical length and
    /// stretch tempo), so they have to travel with it when a track's WAV moves to another slot.
    /// Only the known fields move; +0x04/+0x08 are 1 everywhere and the rest is zero.
    /// </summary>
    public void SwapPhraseRecords(int a, int b)
    {
        if (a == b) return;
        foreach (int field in new[] { PhraseLengthTicks, PhraseLoop, PhraseTempo })
        {
            int oa = Phrase(a, field), ob = Phrase(b, field);
            (int va, int vb) = (GetU32(oa), GetU32(ob));
            SetU32(oa, vb);
            SetU32(ob, va);
        }
    }

    // ---- Fader / pan (known, optional to edit) -----------------------------

    public int GetFader(int track) => GetU32(FaderBase + Index(track) * 4);
    public void SetFader(int track, int value) => SetU32(FaderBase + Index(track) * 4, value);

    public int GetPan(int track) => GetU32(PanBase + Index(track) * 4);
    public void SetPan(int track, int value) => SetU32(PanBase + Index(track) * 4, value);

    /// <summary>Exchange the mixer settings (fader + pan) of two slots.</summary>
    public void SwapMixerSettings(int a, int b)
    {
        if (a == b) return;
        (int fa, int fb) = (GetFader(a), GetFader(b));
        SetFader(a, fb);
        SetFader(b, fa);
        (int pa, int pb) = (GetPan(a), GetPan(b));
        SetPan(a, pb);
        SetPan(b, pa);
    }

    private static int Index(int track)
    {
        if ((uint)track >= TrackCount)
            throw new ArgumentOutOfRangeException(nameof(track), track, $"track must be 0..{TrackCount - 1}");
        return track;
    }
}
