using System.Reflection;
using System.Text;

namespace L12.Core;

/// <summary>
/// Reader/writer for a ZOOM LiveTrak L-12 <c>PRJDATA.ZDT</c> project-management file.
///
/// The file is a 4824-byte fixed-layout binary with no checksum. Every scalar field is a
/// 32-bit little-endian integer that only uses its low byte (0-255). We keep the raw bytes
/// intact and read/write typed views over them, so any undocumented bytes are preserved.
///
/// Field offsets: see docs/ZDT_L12_FORMAT.md and spec/zdt_l12_spec.json.
/// </summary>
public sealed class ZdtFile
{
    public const int FileSize = 4824;
    public const string HeaderText = "ZOOM L-12    PROJECT DATA VER0002";
    private const string TemplateResourceName = "L12.Core.Resources.PRJDATA.empty-template.ZDT";

    /// <summary>Number of L-12 tracks: mono ch1-8, stereo 9/10, stereo 11/12.</summary>
    public const int TrackCount = 10;

    public static readonly string[] TrackLabels =
        { "1", "2", "3", "4", "5", "6", "7", "8", "9/10", "11/12" };

    private readonly byte[] _data;

    private ZdtFile(byte[] data)
    {
        if (data.Length != FileSize)
            throw new InvalidDataException($"Expected {FileSize} bytes, got {data.Length}.");
        _data = data;
        ValidateHeader();
    }

    // ---- Construction ------------------------------------------------------

    public static ZdtFile Load(string path) => new(File.ReadAllBytes(path));

    public static ZdtFile FromBytes(byte[] data) => new((byte[])data.Clone());

    /// <summary>Create a fresh project file from the embedded known-good empty template.</summary>
    public static ZdtFile CreateNew()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(TemplateResourceName)
            ?? throw new InvalidOperationException($"Embedded template '{TemplateResourceName}' not found.");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return new ZdtFile(ms.ToArray());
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
            throw new InvalidDataException($"Not an L-12 PRJDATA.ZDT (header='{header}').");
    }

    // ---- Low-level accessors ----------------------------------------------

    /// <summary>Read the low byte of the u32 field at <paramref name="offset"/>.</summary>
    public int GetU32(int offset) => BitConverter.ToInt32(_data, offset);

    /// <summary>Write a value as a u32-LE (device only reads the low byte, but we keep it clean).</summary>
    public void SetU32(int offset, int value)
    {
        BitConverter.GetBytes(value).CopyTo(_data, offset);
    }

    public ulong GetU64(int offset) => BitConverter.ToUInt64(_data, offset);
    public void SetU64(int offset, ulong value) => BitConverter.GetBytes(value).CopyTo(_data, offset);

    // ---- Channels ----------------------------------------------------------

    private const int ChannelBase = 0x30;
    private const int ChannelStride = 0x30;

    public int ChannelOffset(int index)
    {
        if (index is < 0 or >= TrackCount) throw new ArgumentOutOfRangeException(nameof(index));
        return ChannelBase + index * ChannelStride;
    }

    public ChannelView Channel(int index) => new(this, ChannelOffset(index), TrackLabels[index]);

    public IEnumerable<ChannelView> Channels()
    {
        for (int i = 0; i < TrackCount; i++) yield return Channel(i);
    }

    // ---- Fader modes -------------------------------------------------------

    public enum FaderMode { Master = 0x210, MonA = 0x240, MonB = 0x270, MonC = 0x2A0, MonD = 0x2D0, MonE = 0x300 }

    private static int FaderSlotRel(int track) => track switch
    {
        >= 0 and < 8 => track * 4, // ch1-8
        8 => 0x20,                 // stereo 9/10
        9 => 0x24,                 // stereo 11/12
        _ => throw new ArgumentOutOfRangeException(nameof(track))
    };

    public int GetFader(FaderMode mode, int track) => GetU32((int)mode + FaderSlotRel(track));
    public void SetFader(FaderMode mode, int track, int value) => SetU32((int)mode + FaderSlotRel(track), value);

    // ---- Master / effect ---------------------------------------------------

    public int MasterLevel { get => GetU32(0x330); set => SetU32(0x330, value); }
    public int MasterMute  { get => GetU32(0x334); set => SetU32(0x334, value); }
    public int EffectType  { get => GetU32(0x338); set => SetU32(0x338, value); }

    /// <summary>The 6 mixes share this order (Master, Mon A-E) for both faders and effect returns.</summary>
    public static readonly FaderMode[] Mixes =
        { FaderMode.Master, FaderMode.MonA, FaderMode.MonB, FaderMode.MonC, FaderMode.MonD, FaderMode.MonE };

    public static int MixIndex(FaderMode mix) => Array.IndexOf(Mixes, mix);

    /// <summary>Effect return mute (global, applies to all mixes).</summary>
    public int EffectReturnMute { get => GetU32(0x3BC); set => SetU32(0x3BC, value); }

    /// <summary>Per-mix effect return level (0x3C0 = Master, then Mon A-E).</summary>
    public int GetEffectReturn(FaderMode mix) => GetU32(0x3C0 + MixIndex(mix) * 4);
    public void SetEffectReturn(FaderMode mix, int value) => SetU32(0x3C0 + MixIndex(mix) * 4, value);

    // ---- Project globals ---------------------------------------------------

    /// <summary>Project protect flag (0x5C8): true = protected against overwrite/erase on the L-12.</summary>
    public bool Protected { get => GetU32(0x5C8) != 0; set => SetU32(0x5C8, value ? 1 : 0); }

    public int MarkerCount { get => GetU32(0xA74); set => SetU32(0xA74, value); }

    /// <summary>
    /// Sample-rate flag: 0 = 44.1, 1 = 48, 3 = 96 kHz, all confirmed on the device. The L-12 has no
    /// 88.2 kHz mode, so 2 is a value it never writes (we once filled the gap with 88.2 by guesswork).
    /// </summary>
    public int SampleRate { get => GetU32(0xA78); set => SetU32(0xA78, value); }

    public int SampleRateHz => SampleRate switch { 1 => 48000, 3 => 96000, _ => 44100 };

    /// <summary>Map a sample rate in Hz to its ZDT flag value.</summary>
    public static int SampleRateFlag(int hz) => hz switch { 48000 => 1, 96000 => 3, _ => 0 };

    /// <summary>The L-12 disables EQ and FX at 96 kHz (only pan remains usable).</summary>
    public bool EqFxAvailable => SampleRate != 3;

    private const int PlayStateBase = 0xA7C;

    /// <summary>Per-channel MTR status: 0 = off (disabled), 1 = play, 2 = record-armed.</summary>
    public const int StatusOff = 0, StatusPlay = 1, StatusRecord = 2;

    public int GetPlayState(int track) => GetU32(PlayStateBase + track * 4);
    public void SetPlayState(int track, int value) => SetU32(PlayStateBase + track * 4, value);

    /// <summary>
    /// Swap two channels wholesale: their 48-byte channel block (mute/EQ/pan/…), their fader
    /// value in every mix, and their play-state. Used so a track swap carries the mixer settings.
    /// </summary>
    public void SwapChannels(int a, int b)
    {
        if (a == b) return;
        int oa = ChannelOffset(a), ob = ChannelOffset(b);
        var tmp = new byte[ChannelStride];
        Array.Copy(_data, oa, tmp, 0, ChannelStride);
        Array.Copy(_data, ob, _data, oa, ChannelStride);
        Array.Copy(tmp, 0, _data, ob, ChannelStride);

        foreach (var m in Mixes) { int va = GetFader(m, a), vb = GetFader(m, b); SetFader(m, a, vb); SetFader(m, b, va); }
        int pa = GetPlayState(a), pb = GetPlayState(b); SetPlayState(a, pb); SetPlayState(b, pa);
    }

    // ---- Markers -----------------------------------------------------------

    private const int MarkerBase = 0x5D0;
    public const int MaxMarkers = 99;

    public ulong GetMarker(int i)
    {
        if (i is < 0 or >= MaxMarkers) throw new ArgumentOutOfRangeException(nameof(i));
        return GetU64(MarkerBase + i * 8);
    }

    public void SetMarker(int i, ulong sampleOffset)
    {
        if (i is < 0 or >= MaxMarkers) throw new ArgumentOutOfRangeException(nameof(i));
        SetU64(MarkerBase + i * 8, sampleOffset);
    }

    /// <summary>All active markers (sample offsets), sorted, up to MarkerCount.</summary>
    public IReadOnlyList<ulong> Markers()
    {
        var list = new List<ulong>();
        int n = Math.Clamp(MarkerCount, 0, MaxMarkers);
        for (int i = 0; i < n; i++) list.Add(GetMarker(i));
        return list;
    }
}

/// <summary>Typed view over one channel's 48-byte block.</summary>
public sealed class ChannelView
{
    private readonly ZdtFile _f;
    private readonly int _o;

    internal ChannelView(ZdtFile f, int offset, string label) { _f = f; _o = offset; Label = label; }

    public string Label { get; }

    public int Mute { get => _f.GetU32(_o + 0x00); set => _f.SetU32(_o + 0x00, value); }
    public int Usb  { get => _f.GetU32(_o + 0x2C); set => _f.SetU32(_o + 0x2C, value); }

    // ---- Raw fields (low byte meaningful) ----------------------------------
    public int RawEqSwitch { get => _f.GetU32(_o + 0x04); set => _f.SetU32(_o + 0x04, value); } // 1 = EQ OFF
    public int RawHi       { get => _f.GetU32(_o + 0x08); set => _f.SetU32(_o + 0x08, value); }
    public int RawMid      { get => _f.GetU32(_o + 0x10); set => _f.SetU32(_o + 0x10, value); }
    public int RawMidFreq  { get => _f.GetU32(_o + 0x14); set => _f.SetU32(_o + 0x14, value); }
    public int RawLow      { get => _f.GetU32(_o + 0x18); set => _f.SetU32(_o + 0x18, value); }
    public int RawLowCut   { get => _f.GetU32(_o + 0x28); set => _f.SetU32(_o + 0x28, value); }
    public int RawPan      { get => _f.GetU32(_o + 0x20); set => _f.SetU32(_o + 0x20, value); }
    public int RawFxSend   { get => _f.GetU32(_o + 0x24); set => _f.SetU32(_o + 0x24, value); }

    // ---- User-facing values ------------------------------------------------

    /// <summary>The channel EQ switch. Stored inverted: raw 1 = EQ off/bypassed.</summary>
    public bool EqEnabled { get => RawEqSwitch == 0; set => RawEqSwitch = value ? 0 : 1; }

    // Band gains: user -15..+15 dB stored as raw 0..60 (center 30, step 2).
    private static int DbToRaw(int db) => Math.Clamp(db, -15, 15) * 2 + 30;
    private static int RawToDb(int raw) => (raw - 30) / 2;

    public int HiGainDb  { get => RawToDb(RawHi);  set => RawHi  = DbToRaw(value); }
    public int MidGainDb { get => RawToDb(RawMid); set => RawMid = DbToRaw(value); }
    public int LowGainDb { get => RawToDb(RawLow); set => RawLow = DbToRaw(value); }

    /// <summary>Selectable Mid-band centre frequencies (Hz), indexed by <see cref="MidFreqIndex"/>.</summary>
    public static readonly int[] MidFreqTable =
        { 100, 140, 200, 250, 315, 500, 800, 1000, 1300, 2000, 3000, 5000, 8000 };

    public int MidFreqIndex { get => Math.Clamp(RawMidFreq, 0, MidFreqTable.Length - 1); set => RawMidFreq = Math.Clamp(value, 0, MidFreqTable.Length - 1); }
    public int MidFreqHz => MidFreqTable[MidFreqIndex];

    public bool LowCut { get => RawLowCut != 0; set => RawLowCut = value ? 1 : 0; }

    /// <summary>Effect send, 0..60 (raw value; 30 = centre). Verified: min+1=1, max-1=59, max=60.</summary>
    public const int FxSendMax = 60;
    public int FxSend { get => RawFxSend; set => RawFxSend = Math.Clamp(value, 0, FxSendMax); }

    /// <summary>Pan: 0 = full left, 48 = centre, 96 = full right.</summary>
    public int Pan { get => RawPan; set => RawPan = Math.Clamp(value, 0, 96); }
}
