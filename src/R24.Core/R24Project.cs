using System.Reflection;
using System.Text;
using ZDT.Shared;

namespace R24.Core;

/// <summary>One of the 24 R24 track slots. A stereo pair occupies the ODD track's slot only
/// (its even partner slot stays empty); mono files occupy a single slot.</summary>
public sealed class R24Track
{
    /// <summary>0-based slot index (0..23).</summary>
    public required int Index { get; init; }

    /// <summary>1-based track number (1..24).</summary>
    public int Number => Index + 1;

    /// <summary>True for odd track numbers (1,3,…,23) — the only slots that may hold a stereo pair.</summary>
    public bool IsOddNumber => Number % 2 == 1;

    /// <summary>Existing WAV path in the project's AUDIO folder, if any.</summary>
    public string? ExistingPath { get; set; }

    /// <summary>External WAV queued to be imported on the next Save.</summary>
    public string? ImportSource { get; set; }

    /// <summary>
    /// Filename the queued import will be written as inside AUDIO\. Normally the source's own name,
    /// but resolved to a free name when that would collide with a file already in AUDIO (which would
    /// otherwise overwrite another track's take). Null when there is no pending import.
    /// </summary>
    public string? ImportTargetName { get; set; }

    /// <summary>Format of whichever source applies (existing or pending import).</summary>
    public WavInfo? Info { get; set; }

    /// <summary>Filename recorded in PRJDATA for this slot (may name a file no longer present).</summary>
    public string RecordedName { get; set; } = "";

    public bool Present => ImportSource != null || ExistingPath != null;

    /// <summary>
    /// PRJDATA assigns a WAV here but AUDIO\ does not hold it (moved away, or only PRJDATA was copied).
    /// The assignment is kept through a save — putting the WAV back restores the track — until the user
    /// unassigns the slot or gives it another file.
    /// </summary>
    public bool IsMissing => !Present && RecordedName.Length > 0;

    /// <summary>The slot is taken, whether or not its WAV can be found.</summary>
    public bool IsAssigned => Present || IsMissing;

    /// <summary>Stereo = the assigned WAV is 2ch (pair). Determined by the audio itself, not a flag.</summary>
    public bool IsStereo => Info?.Channels == 2;

    /// <summary>Right-half slot occupied by the preceding odd track's stereo pair (set by the project).</summary>
    public bool IsStereoRightHalf { get; set; }

    /// <summary>
    /// The device has designated this slot a LOOP track (phrase record +0x0C). Its length is musical,
    /// so the tool refuses to change its CONTENT (import / unassign / take switch) — but moving it to
    /// another slot is fine and allowed, since the flag and tick length travel with the audio. Set
    /// from the ZDT at load; the tool never turns the flag on or off.
    /// </summary>
    public bool IsLoop { get; set; }

    /// <summary>The header could be read only after opening, so the save still has to settle the click selector by it.</summary>
    internal bool ReadLate { get; set; }

    /// <summary>...and the file is perhaps not the one of when the project was opened: the stereo link as well.</summary>
    internal bool Exchanged { get; set; }

    /// <summary>What a WAV that went missing was, to tell whether it is that one when it is back. Null if never read.</summary>
    internal WavInfo? Was { get; set; }

    /// <summary>
    /// PRJDATA names this stereo track's WAV for its right side as well. That slot counts as empty then (one
    /// file, one track); the save writes the name there again as long as this track keeps the WAV.
    /// </summary>
    internal bool NamedTwice { get; set; }

    /// <summary>The slot gets another WAV, or none.</summary>
    internal void Forget() => (ReadLate, Exchanged, Was, NamedTwice) = (false, false, null, false);

    /// <summary>Label like "1/2", "3", "23/24" based on current assignment/link state.</summary>
    public string Label => IsStereo ? $"{Number}/{Number + 1}" : Number.ToString();
}

/// <summary>
/// A ZOOM R24 project folder = <c>PRJDATA.ZDT</c> plus factory aux files
/// (EFXDATA/SMPLSEQ/RHYTHM), an <c>AUDIO\</c> subfolder holding freely-named track WAVs and a
/// human-readable <c>PRJINFO.TXT</c>, and per-slot <c>HST_*.ZDT</c> history/marker files.
///
/// See docs/ZDT_R24_FORMAT.md. Track assignment is authoritative in PRJDATA (filename at
/// record+0x08); the HST filename doubles as the mono/stereo marker (HST_S&lt;odd&gt; vs HST_&lt;nn&gt;).
/// </summary>
public sealed class R24Project
{
    public const string ZdtName = "PRJDATA.ZDT";
    public const string AudioDir = "AUDIO";
    public const string PrjInfoName = "PRJINFO.TXT";

    private static readonly (string Resource, string FileName)[] AuxTemplates =
    {
        ("R24.Core.Resources.EFXDATA.template.ZDT", "EFXDATA.ZDT"),
        ("R24.Core.Resources.SMPLSEQ.template.ZDT", "SMPLSEQ.ZDT"),
        ("R24.Core.Resources.RHYTHM.template.SEQ", "RHYTHM.SEQ"),
    };

    private static readonly Encoding Sjis;
    static R24Project()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Sjis = Encoding.GetEncoding(932);
    }

    public string FolderPath { get; private set; }
    public R24ZdtFile Zdt { get; }
    public IReadOnlyList<R24Track> Tracks => _tracks;
    public bool HasPendingFileChanges { get; private set; }

    private int[] PresentBitDepths =>
        _tracks.Where(t => t.Present && t.Info != null).Select(t => t.Info!.BitsPerSample).Distinct().ToArray();

    /// <summary>True when the project's tracks are not all the same bit depth (which is allowed).</summary>
    public bool HasMixedBitDepth => PresentBitDepths.Length > 1;

    /// <summary>
    /// The project's bit depth, or null when it has no audio yet OR its tracks disagree (16/24 may be
    /// mixed — see CheckFormat). Callers that display it should handle null via <see cref="HasMixedBitDepth"/>.
    /// </summary>
    public int? BitDepth => PresentBitDepths.Length == 1 ? PresentBitDepths[0] : null;

    /// <summary>Effective sample rate (Hz): the project's flag (0x2710), unless its WAVs all say otherwise.</summary>
    public int SampleRateHz => RateExcluding(-1);

    /// <summary>
    /// The rate a WAV for this slot must have: the project's, unless the other tracks all say otherwise. The save
    /// sets the project's by them then (<see cref="SettleRate"/>).
    /// </summary>
    private int RateExcluding(int index)
    {
        var rates = _tracks.Where(t => t.Index != index && t.Present && t.Info != null).Select(t => t.Info!.SampleRate).ToList();
        return rates.Count == 0 || rates.Contains(Zdt.SampleRateHz) ? Zdt.SampleRateHz : rates[0];
    }

    private readonly R24Track[] _tracks;

    private R24Project(string folderPath, R24ZdtFile zdt)
    {
        FolderPath = folderPath;
        Zdt = zdt;
        _tracks = new R24Track[R24ZdtFile.TrackCount];
        for (int i = 0; i < _tracks.Length; i++)
            _tracks[i] = new R24Track { Index = i };
    }

    // ---- Load / create -----------------------------------------------------

    /// <summary>
    /// Create an in-memory project (not yet written) from the embedded empty template. The sample
    /// rate is written to the ZDT flag (0x2710), which also validates the first import.
    /// There is no bit-depth choice: the R24 never stores one, and 16/24 bit may be mixed freely.
    /// </summary>
    public static R24Project CreateNew(string folderPath, int sampleRateHz = 44100)
    {
        if (sampleRateHz is not (44100 or 48000))
            throw new ArgumentException($"サンプルレート {sampleRateHz} Hz のプロジェクトは作れません（44.1 / 48 kHz に対応しています）。");
        var zdt = R24ZdtFile.CreateNew();
        zdt.SampleRate = R24ZdtFile.SampleRateFlag(sampleRateHz);
        // Faders are left at the template's values — all 100 (unity), which is what the device itself
        // writes: a factory reset (20260731 PRJ002) and both device-recorded samples (PRJ010, PRJ011)
        // hold 100 on all 24 tracks. We used to zero them here, but only because the old template
        // carried another project's leftover levels; the template is now a genuine factory reset, so
        // that reason is gone and zeroing was the one thing keeping our new projects from matching
        // the device byte for byte (user decision, 2026-07-31).
        return new R24Project(folderPath, zdt);
    }

    public static R24Project Load(string folderPath)
    {
        string zdtPath = Path.Combine(folderPath, ZdtName);
        if (!File.Exists(zdtPath))
            throw new FileNotFoundException($"{ZdtName} not found in project folder.", zdtPath);

        FolderLock.Check(folderPath); // half written until that save is through
        var proj = LoadUnlocked(folderPath);
        FolderLock.Check(folderPath); // one that began meanwhile
        return proj;
    }

    private static R24Project LoadUnlocked(string folderPath)
    {
        var proj = new R24Project(folderPath, R24ZdtFile.Load(Path.Combine(folderPath, ZdtName)));
        proj._zdtOnDisk = proj.Zdt.ToBytes();
        proj._born = Born(folderPath);
        string audio = Path.Combine(folderPath, AudioDir);
        foreach (var tr in proj._tracks)
        {
            tr.IsLoop = proj.Zdt.GetTrackLoop(tr.Index);
            string name = proj.Zdt.GetTrackFileName(tr.Index);
            tr.RecordedName = name;
            if (name.Length == 0) continue;
            string p = Path.Combine(audio, name);
            if (File.Exists(p))
            {
                tr.ExistingPath = p;
                proj.NoteSeen(p);
                try { tr.Info = R24Wav.ReadInfo(p); } catch { /* leave Info null on parse issue */ }
            }
        }
        for (int i = 0; i < proj._tracks.Length; i += 2)
        {
            // One we cannot read may be a mono WAV on two tracks: see ReadUnread.
            if (proj._tracks[i].IsStereo && proj.IsOnRightToo(i)) proj.TakeRightSide(i);
        }
        // A stereo WAV put where there is no room for its right side: as if it could not be read, or what is done
        // to it would be done to the other track as well.
        foreach (var tr in proj._tracks)
            if (tr.IsStereo && !(tr.IsOddNumber && (!proj._tracks[tr.Index + 1].IsAssigned || proj.Zdt.GetStereoLinkForTrack(tr.Index))))
                tr.Info = null;
        proj.RecomputeStereoHalves();
        return proj;
    }

    /// <summary>Whether the right side of the pair has the same file of AUDIO\ on record as the left one.</summary>
    private bool IsOnRightToo(int left) =>
        _tracks[left] is { IsOddNumber: true, IsAssigned: true, ImportSource: null } l && _tracks[left + 1] is { ImportSource: null } r &&
        TargetNameOf(l).Equals(TargetNameOf(r), StringComparison.OrdinalIgnoreCase);

    /// <summary>See <see cref="R24Track.NamedTwice"/>.</summary>
    private void TakeRightSide(int left)
    {
        var right = _tracks[left + 1];
        right.Forget();
        (right.RecordedName, right.ExistingPath, right.Info) = ("", null, null);
        _tracks[left].NamedTwice = true;
    }

    /// <summary>PRJDATA.ZDT as we last read or wrote it in <see cref="FolderPath"/>. Null until a new project is saved.</summary>
    public byte[]? ZdtOnDisk => _zdtOnDisk;
    private byte[]? _zdtOnDisk;

    /// <summary>False for a new project until its first save: a folder found under its path is not ours.</summary>
    public bool IsSaved => _zdtOnDisk != null;

    private FolderLock? _lock;

    /// <summary>
    /// Keep other windows out of the project's folder until disposed. Null when we have it already. Throws
    /// when another one is saving there.
    /// </summary>
    private IDisposable? LockFolder()
    {
        if (_lock != null) return null;
        _lock = FolderLock.Take(FolderPath);
        return new Unlocker(this);
    }

    private sealed class Unlocker(R24Project project) : IDisposable
    {
        public void Dispose()
        {
            project._lock?.Dispose();
            project._lock = null;
        }
    }

    /// <summary>
    /// Throws when the project is no longer in its folder (folder moved, card taken out or exchanged):
    /// saving there would make a new project without its audio, and call that a success. PRJDATA.ZDT alone
    /// missing is no reason to refuse: we hold its contents, and saving puts it back.
    /// </summary>
    /// <param name="forRename">Another project must not be renamed for ours: refuse as well when we cannot tell.</param>
    public void RequireOnDisk(bool forSaveAs = false, bool forRename = false)
    {
        if (_lock == null) FolderLock.Check(FolderPath);
        if (_zdtOnDisk != null && !File.Exists(Path.Combine(FolderPath, ZdtName)) &&
            !(Directory.Exists(FolderPath) && _tracks.All(t => t.ExistingPath == null || File.Exists(t.ExistingPath))))
            throw new InvalidOperationException(
                $"プロジェクトが元の場所に見つかりません。何も変更していません。\n{FolderPath}\n\n" +
                "SDカードを抜いた場合は、同じカードを挿してからもう一度お試しください。\n" +
                "フォルダを移動した場合は、移動先のプロジェクトを開き直してください。");
        bool? same = ChangedOnDisk(FolderPath, _zdtOnDisk) || !IsSameFolder ? IsStillThisProject() : true;
        if (same == null && (forRename || forSaveAs)) // a save-as brings along all the takes found there
            throw new InvalidOperationException(
                $"{ZdtName} が書き換えられていて、開いたときと同じプロジェクトかどうかを確かめられません。何も変更していません。\n{FolderPath}\n\n" +
                "プロジェクトを開き直してください。");
        if (same == false)
            throw new InvalidOperationException(
                $"同じ場所に、別のプロジェクトがあるようです。何も変更していません。\n{FolderPath}\n\n" +
                "SDカードを差し替えた場合は、元のカードを挿してからもう一度お試しください。\n" +
                "いま挿しているカードのプロジェクトを使うとき（本体で全トラックを録音し直したときも）は、開き直してください。");
        try { FinishRollBack(); }
        catch when (forSaveAs) { } // it is the way out when this folder cannot be put right
    }

    /// <summary>
    /// The WAVs of AUDIO\ that are or were on a track since the last save, by name, as they were when we last
    /// read their header (length and time only, unless we wrote them): what the user has been shown, and what
    /// tells this project from another one.
    /// </summary>
    private readonly Dictionary<string, FileMark?> _seen = new(StringComparer.OrdinalIgnoreCase);

    private void NoteSeen(string path, bool ours = false) => _seen[Path.GetFileName(path)] = ours ? FileMark.TryOf(path) : FileMark.Stamp(path);

    /// <summary>The same with a mark (<see cref="FileMark.Stamp"/>) taken BEFORE the header was read: one written anew in
    /// between must not pass for the one whose length is shown.</summary>
    private void NoteSeen(string path, FileMark? before) => _seen[Path.GetFileName(path)] = before;

    private bool IsAsSeen(string path) =>
        !_seen.TryGetValue(Path.GetFileName(path), out var seen) || seen == null || FileMark.Still(path, seen);

    /// <summary>When the project's folder was made: another one put in its place has another time, even with the same
    /// PRJDATA.ZDT. Null when unknown.</summary>
    private DateTime? _born;

    private static DateTime? Born(string folder) =>
        new DirectoryInfo(folder) is { Exists: true } dir ? dir.CreationTimeUtc : null;

    private bool IsSameFolder => _born == null || Born(FolderPath) is not { } now || now == _born;

    /// <summary>
    /// Whether the PRJDATA.ZDT found at our path, though not as we left it, still belongs to this project.
    /// Another card can hold another project under the same name; there, no track is the file we know. The
    /// format and length of the audio do not tell: takes of the same song have the same. Null: there is no
    /// track to go by. In a folder that is not the one we opened, a copy of ours can have some of its tracks:
    /// there everything has to be as we know it.
    /// </summary>
    private bool? IsStillThisProject()
    {
        // Also those taken off their track since the last save: they are still there.
        var known = _seen.Where(s => s.Value != null).Select(s => Path.Combine(FolderPath, AudioDir, s.Key)).ToList();
        bool sameFolder = IsSameFolder;
        if (!sameFolder && ChangedOnDisk(FolderPath, _zdtOnDisk)) return false;
        // Of an identical project without a WAV we know, one that has some is another one.
        string audio = Path.Combine(FolderPath, AudioDir);
        if (known.Count == 0 && !sameFolder && Directory.Exists(audio) && Directory.EnumerateFiles(audio, "*.wav").Any(f => !IsAppleDouble(f))) return false;
        return known.Count == 0 ? null
            : sameFolder ? known.Any(IsAsSeen) : known.All(IsAsSeen);
    }

    /// <summary>Whether what is at our path now is another project (card exchanged, or made there meanwhile).</summary>
    private bool IsAnotherProject() => _zdtOnDisk == null
        ? File.Exists(Path.Combine(FolderPath, ZdtName))
        : (ChangedOnDisk(FolderPath, _zdtOnDisk) || !IsSameFolder) && IsStillThisProject() == false;

    /// <summary>Whether a PRJDATA.ZDT holds something other than what we last read or wrote there.</summary>
    /// <summary>Whether the folder has another state of the project than the one we have, for a view that has been away.</summary>
    public bool IsOutdated()
    {
        try
        {
            return File.Exists(Path.Combine(FolderPath, ZdtName)) && (ChangedOnDisk(FolderPath, _zdtOnDisk) ||
                _tracks.Any(t => t.ExistingPath != null ? !IsAsSeen(t.ExistingPath) : t.IsMissing && File.Exists(Path.Combine(FolderPath, AudioDir, t.RecordedName))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; } // the save looks again
    }

    private static bool ChangedOnDisk(string folder, byte[]? expected)
    {
        string path = Path.Combine(folder, ZdtName);
        return expected != null && File.Exists(path) && !File.ReadAllBytes(path).AsSpan().SequenceEqual(expected);
    }

    /// <summary>
    /// Also throws when something else (usually the device) has written PRJDATA.ZDT since: we write the
    /// whole file, so its recordings and mixer changes would be lost.
    /// </summary>
    private void RequireUnchangedOnDisk()
    {
        RequireOnDisk();
        RequireZdtUnchanged();
    }

    private void RequireZdtUnchanged()
    {
        if (_zdtOnDisk == null && File.Exists(Path.Combine(FolderPath, ZdtName)))
            throw new InvalidOperationException(
                $"保存先には、すでに別のプロジェクトがあります。何も変更していません。\n{FolderPath}\n\n" +
                "「名前を付けて保存」で、別の名前にしてください。");
        if (ChangedOnDisk(FolderPath, _zdtOnDisk))
            throw new InvalidOperationException(
                $"プロジェクトを開いたあとで、本体などによって {ZdtName} が書き換えられています。何も変更していません。\n{FolderPath}\n\n" +
                "新しい内容を使うには、プロジェクトを開き直してください（この画面での未保存の変更は失われます）。\n" +
                "この画面の内容を残すには、「名前を付けて保存」で別のプロジェクトにしてください。");
    }

    // ---- Editing -----------------------------------------------------------

    public R24Track TrackAt(int index) => _tracks[index];

    /// <summary>
    /// Message explaining why a slot's CONTENT may not be changed, or null when it may.
    ///
    /// A LOOP track's length is musical — the device stores a tick length beside the flag and loops
    /// the audio to the project tempo — so dropping an arbitrary WAV in would leave the project
    /// inconsistent in a way we can't repair. Import / unassign / take switching are therefore
    /// refused. MOVING such a track is a different matter and is allowed: hardware (LOOP -> LOOP2,
    /// 2026-07-31) moves loop tracks freely, carrying the flag and the tick length along with the
    /// audio, which is exactly what SwapTracks does. See <see cref="CheckSwap"/>.
    /// </summary>
    public string? CheckEditable(int index)
    {
        var tr = _tracks[index];
        if (tr.IsLoop)
            return $"トラック{tr.Number}はR24本体で「LOOPトラック」に指定されています。" +
                   "内容の変更はできません（入れ替えは可能です／指定の解除は実機で）。";
        if (tr.IsStereoRightHalf)
            return $"トラック{tr.Number}は隣の奇数トラックのステレオリンクで占有されています。";
        return null;
    }

    private void RequireEditable(int index)
    {
        var err = CheckEditable(index);
        if (err != null) throw new InvalidOperationException(err);
    }

    /// <summary>
    /// Queue an external WAV for a slot. A 2ch (stereo) file must go on an odd track and claims its
    /// even partner; a 1ch (mono) file may go on any slot that isn't a stereo right-half.
    /// </summary>
    /// <param name="saveAsName">
    /// Filename to store it under, when the source's own name is one the R24 can't hold (see
    /// <see cref="ValidateWavFileName"/>). Null uses the source's name, and then an unusable name
    /// throws — the UI is expected to catch that and ask the user for a replacement.
    /// </param>
    public string ImportTrack(int index, string wavPath, string? saveAsName = null)
    {
        var tr = _tracks[index];
        ReadUnread();
        RequireEditable(index);

        string wantedName = saveAsName ?? Path.GetFileName(wavPath);
        if (ValidateWavFileName(wantedName) is { } nameError)
            throw new R24InvalidWavNameException(wavPath, nameError);

        var seen = FileMark.Stamp(wavPath);
        var info = R24Wav.ReadInfo(wavPath);

        if (CheckFormat(index, info) is { } formatError) throw new InvalidOperationException(formatError);

        if (info.Channels == 2)
        {
            if (!tr.IsOddNumber)
                throw new InvalidOperationException(
                    $"ステレオ(2ch)ファイルは奇数トラック(1,3,…,23)にのみ割り当てできます。トラック{tr.Number}は偶数です。");
            var partner = _tracks[index + 1];
            if (partner.IsLoop)
                throw new InvalidOperationException(
                    $"ステレオリンク相手のトラック{partner.Number}が「LOOPトラック」に指定されています。");
            if (partner.IsAssigned)
                throw new InvalidOperationException(
                    $"ステレオリンク相手のトラック{partner.Number}に既にファイルがあります。先に外してください。");
        }
        else // mono
        {
            if (tr.IsStereoRightHalf)
                throw new InvalidOperationException(
                    $"トラック{tr.Number}は隣の奇数トラックのステレオリンクで占有されています。");
        }

        // A WAV that already lives in this project's AUDIO\ is a take being re-assigned, not an
        // import: point the slot straight at it. Copying it would mean writing a file onto itself
        // (which threw at save time) and, at best, leaving a pointless duplicate. The one exception
        // is a file another slot still holds — one file per track, so that one really is copied.
        string name = Path.GetFileName(wavPath);
        if (saveAsName == null && IsInsideAudioFolder(wavPath) && TrackHoldingFile(name, index) == null)
        {
            PointAt(tr, wavPath, info, seen);
            HasPendingFileChanges = true;
            RecomputeStereoHalves();
            MarkSlotAssigned(index);
            return name;
        }

        tr.Forget();
        tr.ImportSource = wavPath;
        tr.ImportTargetName = ResolveImportName(index, wavPath, wantedName);
        tr.Info = info;
        HasPendingFileChanges = true;
        RecomputeStereoHalves();
        MarkSlotAssigned(index);
        return tr.ImportTargetName;
    }

    /// <summary>
    /// Read the headers that could not be read before (another app had the WAV open). Mono or stereo decides
    /// which slots are taken, so this comes before anything that depends on it. One that does not go with the
    /// other tracks stays unread. What the user has been shown (<see cref="_seen"/>) does not change by this.
    /// </summary>
    /// <param name="saving">Also take up WAVs that were missing and are back: the view shows them after the save.</param>
    /// <returns>Why such a one does not fit, or null.</returns>
    private string? ReadUnread(bool saving = false)
    {
        string? misfit = null;
        bool read = false;
        foreach (var tr in _tracks)
        {
            if (tr.Info != null || tr.ImportSource != null || !(tr.ExistingPath != null || (saving && tr.IsMissing))) continue;
            string path = tr.ExistingPath ?? Path.Combine(_carryOverFrom ?? FolderPath, AudioDir, tr.RecordedName);
            bool back = tr.ExistingPath == null, other = !back && !IsAsSeen(path);
            WavInfo info;
            var seen = FileMark.Stamp(path);
            try { info = R24Wav.ReadInfo(path); }
            catch (Exception ex)
            {
                // One that is as it was when the project was opened fits as well as it did then.
                if (saving && (back || other) && IsInUse(ex) && File.Exists(path))
                    misfit ??= $"トラック{tr.Number}の {Path.GetFileName(path)} が、プロジェクトを開いたあとで変わったか、元の場所に戻されていて、いまは読めません。\n" +
                        "ほかのソフトが開いている場合は、閉じてから保存してください。";
                continue;
            }
            string? error = null;
            bool twice = info.Channels == 2 && IsOnRightToo(tr.Index);
            bool rightTaken = tr.IsOddNumber && !twice && _tracks[tr.Index + 1].IsAssigned;
            bool Added(R24Track t) => t.ImportSource != null || (t.ExistingPath != null && _chosen.Contains(Path.GetFileName(t.ExistingPath)));
            // The project came like this (see LoadUnlocked): carried as it is.
            if (info.Channels == 2 && !back && !other && (!tr.IsOddNumber || (rightTaken && !Added(_tracks[tr.Index + 1])))) continue;
            if (info.Channels == 2 && (!tr.IsOddNumber || rightTaken))
                error = "ステレオなので、" + (tr.IsOddNumber ? $"トラック{tr.Number + 1}に別の WAV がある今の割り当てとは合いません。" : "偶数トラックには割り当てられません。");
            else if (info.Channels == 2 && (back || other) && _tracks[tr.Index + 1].IsLoop && !Zdt.GetStereoLinkForTrack(tr.Index))
                error = $"ステレオですが、ステレオリンク相手のトラック{tr.Number + 1}が「LOOPトラック」に指定されています。";
            // One that never went with the project is carried as it is, but nothing may be added to such a mix.
            else if (other || (back && ((info.SampleRate, info.BitsPerSample) != (tr.Was?.SampleRate, tr.Was?.BitsPerSample) || info.Channels is not (1 or 2) || info.FrameCount == 0)) ||
                     (info.SampleRate != RateExcluding(tr.Index) &&
                      _tracks.Any(t => t.ImportSource != null || (t.ExistingPath != null && _chosen.Contains(Path.GetFileName(t.ExistingPath))))))
                error = CheckFormat(tr.Index, info);
            if (error != null)
            {
                misfit ??= $"トラック{tr.Number}の {Path.GetFileName(path)} は、前に読めなかったため確かめていませんでしたが、割り当てに問題があります。\n{error}\n" +
                    (tr.IsLoop ? "LOOPトラックなので、WAV を元に戻すか、プロジェクトを開き直してください。" : "WAV を元に戻すか、どちらかの割り当てを解除してください。");
                continue;
            }
            if (back) NoteSeen(path, seen);
            tr.ExistingPath = path;
            tr.Info = info;
            tr.ReadLate = true;
            tr.Exchanged |= back || other;
            if (twice) TakeRightSide(tr.Index);
            else if (tr.NamedTwice && info.Channels == 1)
            {
                // Stereo no longer: just a WAV that two tracks have on record. (The other one is read next.)
                tr.NamedTwice = false;
                if (_tracks[tr.Index + 1] is { IsAssigned: false } right) (right.RecordedName, right.ExistingPath) = (TargetNameOf(tr), path);
            }
            read = true;
        }
        if (read) RecomputeStereoHalves();
        return misfit;
    }

    /// <summary>
    /// Why a WAV of this format cannot go on the slot, or null if it can. The same rule for every way
    /// in: import, bulk import and take selection.
    ///
    /// Sample rate must match the project (no resampling) — the device treats it as project-wide. Bit
    /// depth deliberately does NOT have to match the other tracks: it lives in each WAV's own fmt
    /// chunk, nothing in the ZDT records a project-wide value, and real device-written cards do carry
    /// mixed-depth projects.
    /// </summary>
    private string? CheckFormat(int index, WavInfo info)
    {
        if (info.BitsPerSample is not (16 or 24))
            return $"対応していないビット長です（{info.BitsPerSample}bit）。16 または 24 bit が必要です。";
        if (info.Channels is not (1 or 2))
            return $"1ch(モノ) または 2ch(ステレオ) のWAVが必要です（{info.Channels}ch）。";
        if (info.FrameCount == 0)
            return "音声データがありません。";
        if (info.SampleRate is not (44100 or 48000)) // even if a track that came with the project has it
            return $"対応していないサンプルレートです（{Khz(info.SampleRate)}）。R24 で使えるのは 44.1kHz と 48kHz です。";
        int rate = RateExcluding(index);
        // The only track: by the rate shown, too, which is its own.
        bool alone = !_tracks.Any(t => t.Index != index && t.Present && t.Info != null);
        if (info.SampleRate != rate && !(alone && info.SampleRate == SampleRateHz))
            return $"サンプルレートが一致しません。\nプロジェクト = {Khz(rate)}、取り込むファイル = {Khz(info.SampleRate)}。\n" +
                   "サンプルレート変換は未対応です。プロジェクトの設定に合わせたWAVをご用意ください。";
        return null;
    }

    /// <summary>
    /// Read the queued sources again: one exported anew since it was queued has another length or format,
    /// and writing it by the old header would cut it short or fill it up with silence. Throws when a
    /// source is gone or no longer fits its slot, so Save calls this before it writes anything.
    /// </summary>
    private void RefreshImportSources()
    {
        foreach (var tr in _tracks)
        {
            if (tr.ImportSource == null) continue;
            WavInfo info;
            try { info = R24Wav.ReadInfo(tr.ImportSource); }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"トラック{tr.Number}に取り込む WAV を読めません。何も保存していません。\n{tr.ImportSource}\n\n{ex.Message}", ex);
            }
            if (info == tr.Info) continue;
            // Mono or stereo decides which slots are taken, so that cannot change behind the user's back.
            string? error = info.Uncounted || info.Cut // as shown when it was queued, that was the user's choice; not any more
                ? "ヘッダの長さと中身が合っていません。書き出しの途中か、ファイルが壊れている可能性があります。確かめてから、もう一度取り込んでください。"
                : info.Channels != tr.Info?.Channels
                ? "モノラルとステレオが変わっています。もう一度取り込んでください。"
                : CheckFormat(tr.Index, info);
            if (error != null)
                throw new InvalidOperationException(
                    $"トラック{tr.Number}に取り込む WAV が、取り込み予定にしたあとで変わっています。何も保存していません。\n{tr.ImportSource}\n\n{error}");
            tr.Info = info;
        }
    }

    /// <summary>
    /// The same for the WAVs already in AUDIO\: mono or stereo decides the stereo link, the slots taken and
    /// the history file, all settled when the WAV was assigned. One we cannot read is carried as it is — but
    /// not one the user has just chosen, or this very save has written.
    /// </summary>
    /// <param name="written">File names the save has written already.</param>
    private void RefreshExistingTracks(IEnumerable<string>? written = null)
    {
        foreach (var tr in _tracks)
        {
            // Not the file we have put there: what it was made from may be about to be deleted. (Also one whose
            // header we have never read.)
            if (tr.ExistingPath != null && written?.Contains(Path.GetFileName(tr.ExistingPath), StringComparer.OrdinalIgnoreCase) == true && !IsAsSeen(tr.ExistingPath))
                throw new IOException($"保存している間に、WAV がほかのソフトで変更または削除されました。もう一度保存してください。\n{tr.ExistingPath}");
            if (_carryOverFrom == null && IsGone(tr) && !_chosen.Contains(Path.GetFileName(tr.ExistingPath!)) &&
                written?.Contains(Path.GetFileName(tr.ExistingPath!), StringComparer.OrdinalIgnoreCase) != true)
            {
                // From now on missing, as it is after the next opening. A copy, though, would be without it for good.
                tr.RecordedName = Path.GetFileName(tr.ExistingPath!);
                tr.ExistingPath = null;
                tr.Was = tr.Info;
                tr.Info = null;
                continue;
            }
            if (tr.ImportSource != null || tr.ExistingPath == null || tr.Info is not { } old) continue;
            WavInfo info;
            string name = Path.GetFileName(tr.ExistingPath);
            var seen = FileMark.Stamp(tr.ExistingPath);
            try { info = R24Wav.ReadInfo(tr.ExistingPath); }
            catch (Exception ex)
            {
                // In use, and not what it was when it was assigned: nobody knows whether it still fits.
                bool unknown = IsInUse(ex) && !IsAsSeen(tr.ExistingPath);
                if (!(unknown || _chosen.Contains(name) || written?.Contains(name, StringComparer.OrdinalIgnoreCase) == true))
                {
                    if (!IsInUse(ex)) tr.Info = null; // no longer a WAV we can parse, as after the next opening
                    continue;
                }
                throw new InvalidOperationException(
                    $"トラック{tr.Number}に割り当てた {name} が、移動、削除、または変更されていて、いまは読めません。何も保存していません。\n{tr.ExistingPath}\n\n" +
                    "ほかのソフトが開いている場合は閉じ、WAV を元に戻してから保存するか、別の WAV を割り当ててください。", ex);
            }
            if (info == old) continue;
            string? error = info.Channels != old.Channels ? "モノラルとステレオが変わっています。"
                : (info.Uncounted || info.Cut) && _chosen.Contains(name) ? "ヘッダの長さと中身が合っていません。書き出しの途中か、ファイルが壊れている可能性があります。"
                : info.FrameCount == 0 || (info.SampleRate, info.BitsPerSample) != (old.SampleRate, old.BitsPerSample) ? CheckFormat(tr.Index, info)
                : null;
            if (error != null)
                throw new InvalidOperationException(
                    $"トラック{tr.Number}の {name} が、割り当てたあとで変わっています。何も保存していません。\n\n{error}\n" +
                    (tr.IsLoop ? "LOOPトラックなので、割り当ての変更はできません。WAV を元に戻してから保存するか、プロジェクトを開き直してください。"
                        : "このトラックの割り当てを解除してから、もう一度割り当ててください。"));
            tr.Info = info;
            NoteSeen(tr.ExistingPath, seen);
        }
    }

    /// <summary>Whether a WAV could not be read because it is in use, and not for what is in it.</summary>
    private static bool IsInUse(Exception ex) => ex is UnauthorizedAccessException or
        (IOException and not (EndOfStreamException or FileNotFoundException or DirectoryNotFoundException));

    /// <summary>
    /// Give a queued import another name when a file has turned up in AUDIO\ under the one chosen for it
    /// since it was queued, so that the save does not write over that file. One queued as a copy of a WAV
    /// another track had, and has given up since, is that WAV itself: it is used where it is.
    /// </summary>
    private void RefreshImportNames()
    {
        foreach (var tr in _tracks)
        {
            if (tr.ImportSource == null) continue;
            tr.ImportTargetName = ResolveImportName(tr.Index, tr.ImportSource, TargetNameOf(tr));
            if (!PathEquals(tr.ImportSource, Path.Combine(FolderPath, AudioDir, tr.ImportTargetName))) continue;
            _chosen.Add(tr.ImportTargetName);
            tr.ExistingPath = tr.ImportSource;
            tr.ImportSource = tr.ImportTargetName = null;
        }
    }

    /// <summary>
    /// WAVs of AUDIO\ the user has assigned since the last save. Those have to be there when it is saved;
    /// one that went missing from an assignment on the card keeps its record.
    /// </summary>
    private readonly HashSet<string> _chosen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Point a slot at a WAV already in AUDIO\. Choosing a file also takes back its queued deletion.</summary>
    /// <param name="seen">Taken before <paramref name="info"/> was read.</param>
    private void PointAt(R24Track tr, string path, WavInfo info, FileMark? seen)
    {
        tr.Forget();
        tr.ImportSource = null;
        tr.ImportTargetName = null;
        tr.ExistingPath = path;
        tr.Info = info;
        NoteSeen(path, seen);
        string name = Path.GetFileName(path);
        _pendingDeletes.Remove(name);
        _chosen.Add(name);
        // An import that was to have this name was queued before the file was there.
        if (TrackUsingFile(name, tr.Index) is { ImportSource: { } source } other) other.ImportTargetName = ResolveImportName(other.Index, source, name);
    }

    /// <summary>
    /// AUDIO files the user asked to delete along with an unassign; the next Save does it. Kept here and
    /// not on the slot, because the slot may be refilled or swapped before that save. With each name goes
    /// the file as it was then: one written anew under that name since is not what the user saw, and stays.
    /// </summary>
    private readonly Dictionary<string, FileMark?> _pendingDeletes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The WAVs written by a save that could not delete everything, as it wrote them (see <see cref="Finish"/>).</summary>
    private readonly Dictionary<string, FileMark?> _written = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>WAVs that are deleted, but may still be in the take history.</summary>
    private readonly HashSet<string> _deletedNames = new(StringComparer.OrdinalIgnoreCase);

    private static string Khz(int hz) => $"{hz / 1000.0:0.#}kHz";

    // ---- AUDIO filenames: one file per track, never overwrite an existing take ----------------

    /// <summary>The AUDIO filename a slot will hold after the next Save ("" when unassigned).</summary>
    private static string TargetNameOf(R24Track tr) =>
        tr.ImportSource != null ? (tr.ImportTargetName ?? Path.GetFileName(tr.ImportSource))
        : tr.ExistingPath != null ? Path.GetFileName(tr.ExistingPath)
        : tr.RecordedName; // the WAV is missing but the assignment stands; "" when unassigned

    /// <summary>
    /// The track (other than <paramref name="exceptIndex"/>) that already holds this AUDIO filename,
    /// or null. R24 appears to follow one-file-per-track: the same WAV must not back two slots.
    /// </summary>
    public R24Track? TrackUsingFile(string fileName, int exceptIndex = -1) =>
        _tracks.FirstOrDefault(t => t.Index != exceptIndex && t.IsAssigned &&
                                    string.Equals(TargetNameOf(t), fileName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The track (other than <paramref name="exceptIndex"/>) that this very file of AUDIO\ is on, or null. Unlike
    /// <see cref="TrackUsingFile"/>, an import queued to be stored under that name is another file.
    /// </summary>
    public R24Track? TrackHoldingFile(string fileName, int exceptIndex = -1) =>
        TrackUsingFile(fileName, exceptIndex) is { } t && !IsOtherFile(t, fileName) ? t : null;

    private bool IsOtherFile(R24Track t, string fileName) =>
        t.ImportSource != null && !PathEquals(t.ImportSource, Path.Combine(FolderPath, AudioDir, fileName));

    /// <summary>
    /// Bring the two per-track flag fields in line with a slot we just filled.
    ///
    /// MUTE (0x54): set the slot's bit (and its partner's for a stereo pair) so the WAV is actually
    /// heard — the expert's projects have whole pairs cleared there, 1/2 among them, so without this a
    /// track could come back silent from the device. Bits are only ever SET: clearing one would undo a
    /// mute the user chose on the R24 itself.
    ///
    /// STEREO LINK (0x6C0): follow the assignment in BOTH directions — link the pair for a stereo WAV,
    /// UNLINK it for a mono one. That mirrors the device exactly (35 assigned tracks across every
    /// sample, no exception), and leaving a stale link on a pair that now holds mono audio is the case
    /// that would misbehave. Nothing is done on unassign: the device keeps links on emptied pairs, and
    /// the next mono assignment clears it anyway.
    /// </summary>
    private void MarkSlotAssigned(int index)
    {
        bool stereo = _tracks[index].IsStereo;

        Zdt.SetTrackAudible(index, true);
        if (stereo && index + 1 < R24ZdtFile.TrackCount) Zdt.SetTrackAudible(index + 1, true);
        SettleLink(index);
    }

    /// <summary>The part of <see cref="MarkSlotAssigned"/> that goes by mono or stereo: the link, and the click selector.</summary>
    private void SettleLink(int index)
    {
        bool stereo = _tracks[index].IsStereo;

        // A pair linked anew starts level. Whether the device heeds the right side's fader is not known (its own
        // pairs often differ), but with the value of whatever was there before it could be silent.
        if (stereo && !Zdt.GetStereoLinkForTrack(index)) Zdt.SetFader(index + 1, Zdt.GetFader(index));
        Zdt.SetStereoLinkForTrack(index, stereo);

        SettleClick(index);
    }

    /// <summary>Give the click selector the form that fits what is on the slot now, if it points there.</summary>
    private void SettleClick(int index)
    {
        bool stereo = _tracks[index].IsStereo;
        // The click selector has one value for a mono track and another for a pair, so a click slot
        // refilled with the other type needs it rewritten.
        // That includes a click on the even track of what is now a pair, and one on a pair of which only the
        // even track is taken, by a mono WAV.
        if (Zdt.ClickModeIsActive && (Zdt.ClickTrackIndex == index || (stereo && Zdt.ClickTrackIndex == index + 1) ||
                (!stereo && R24ZdtFile.TryDecodeClickValue(Zdt.ClickTrackValue) is { IsPair: true } c && c.TrackNumber == index && !_tracks[index - 1].IsAssigned)))
            PointClickAt(index);
    }

    // ---- click destination --------------------------------------------------

    /// <summary>Make a slot the click source, in the selector form that fits what it holds.</summary>
    public void PointClickAt(int index)
    {
        ReadUnread();
        // By now it can be the right side of a pair: the click is on the pair, then.
        var tr = _tracks[index].IsStereoRightHalf ? _tracks[index - 1] : _tracks[index];
        // (One still not read goes by the pair's link.)
        Zdt.ClickTrackValue = tr.IsStereo || (tr.IsOddNumber && _tracks[index + 1].IsStereoRightHalf)
            ? R24ZdtFile.ClickValueForPair(tr.Number)
            : R24ZdtFile.ClickValueForMono(tr.Number);
    }

    /// <summary>
    /// The click is on and points at a slot with no WAV. Whatever lands there next becomes the click
    /// sound, so callers check this before filling slots and <see cref="IsOnClickSlot"/> after.
    /// </summary>
    public bool HasEmptyClickSlot =>
        Zdt.ClickModeIsActive && Zdt.ClickTrackIndex is >= 0 and var i && !_tracks[i].Present;

    /// <summary>Whether a filled slot overlaps the track (or pair) the active click points at.</summary>
    public bool IsOnClickSlot(int index)
    {
        if (!Zdt.ClickModeIsActive || R24ZdtFile.TryDecodeClickValue(Zdt.ClickTrackValue) is not { } c) return false;
        int first = c.TrackNumber - 1, last = first + (c.IsPair ? 1 : 0);
        int end = index + (_tracks[index].IsStereo ? 1 : 0);
        return end >= first && index <= last;
    }

    /// <summary>Whether a path points straight into this project's AUDIO\ folder.</summary>
    private bool IsInsideAudioFolder(string path)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        return dir != null && PathEquals(dir, Path.Combine(FolderPath, AudioDir));
    }

    /// <summary>Whether a name is unavailable: taken by a file already in AUDIO, or by another slot.</summary>
    private bool NameTaken(string name, int exceptIndex, string? sameAsPath)
    {
        string dest = Path.Combine(FolderPath, AudioDir, name);
        if (File.Exists(dest) && !(sameAsPath != null && PathEquals(dest, sameAsPath))) return true;
        return TrackUsingFile(name, exceptIndex) != null;
    }

    /// <summary>
    /// Pick the AUDIO filename an import will be saved as. Keeps the source name when it's free;
    /// otherwise appends _2, _3 … so the import never overwrites a WAV already in AUDIO (which would
    /// destroy another track's take). <paramref name="reserved"/> lets a bulk plan keep names unique
    /// among files that aren't applied yet.
    /// </summary>
    /// <param name="wantedName">
    /// The name to aim for. Usually the source file's own, but a rename (an unusable name replaced by
    /// the user, or a bulk import sanitising one) passes the replacement instead.
    /// </param>
    private string ResolveImportName(int index, string srcPath, string? wantedName = null,
        ISet<string>? reserved = null)
    {
        bool Taken(string n) => NameTaken(n, index, srcPath) ||
                                (reserved != null && reserved.Contains(n));

        string name = wantedName ?? Path.GetFileName(srcPath);
        if (!Taken(name)) { reserved?.Add(name); return name; }
        string stem = Path.GetFileNameWithoutExtension(name);
        string ext = Path.GetExtension(name);
        for (int n = 2; ; n++)
        {
            string suffix = $"_{n}";
            string cand = stem[..Math.Min(stem.Length, MaxWavNameLength - suffix.Length)] + suffix + ext;
            if (!Taken(cand)) { reserved?.Add(cand); return cand; }
        }
    }

    // ---- Bulk import -------------------------------------------------------

    /// <summary>
    /// Slots a bulk import could put a click WAV on, in track order: free, not a stereo right half,
    /// not a LOOP track, and — for a stereo file — with a free even partner. Feeds the dropdown in
    /// the import dialog.
    /// </summary>
    public IReadOnlyList<int> FreeSlotsFor(bool stereo)
    {
        bool Used(int i) => _tracks[i].IsAssigned || _tracks[i].IsStereoRightHalf || _tracks[i].IsLoop;
        var free = new List<int>();
        for (int i = 0; i < R24ZdtFile.TrackCount; i++)
        {
            if (Used(i)) continue;
            if (stereo && (i % 2 != 0 || i + 1 >= R24ZdtFile.TrackCount || Used(i + 1))) continue;
            free.Add(i);
        }
        return free;
    }

    /// <summary>
    /// Where the click dropdown should start: the slot the project's click already uses when that is
    /// still free, else the preferred home (23/24 or 24), else the last free slot. Null if nothing fits.
    /// </summary>
    public int? SuggestedClickSlot(bool stereo)
    {
        var free = FreeSlotsFor(stereo);
        if (free.Count == 0) return null;
        int current = Zdt.ClickTrackIndex;
        if (current >= 0 && free.Contains(current)) return current;
        int preferred = stereo ? R24ZdtFile.TrackCount - 2 : R24ZdtFile.TrackCount - 1;
        return free.Contains(preferred) ? preferred : free[^1];
    }

    /// <summary>
    /// Filename fragments that mark a WAV as the click track. Matched as a case-insensitive SUBSTRING
    /// of the stem — not a wildcard pattern — so "32Click(11).wav" and "my_click_track.wav" both hit.
    ///
    /// ASCII only, deliberately. "クリック" used to be here, but a Japanese name is one the R24 cannot
    /// hold (see <see cref="ValidateWavFileName"/>): such a file is renamed on import, so matching it
    /// would tag a file whose stored name no longer contains the hint at all. Since the import dialog
    /// now has a dropdown for the click destination, a file we don't guess is one the user picks.
    /// "kurikku" is here because typing クリック in romaji is a natural way to name the file.
    /// </summary>
    private static readonly string[] ClickNameHints = { "click", "kurikku" };

    public static bool LooksLikeClick(string path) =>
        ClickNameHints.Any(h => Path.GetFileNameWithoutExtension(path)
            .Contains(h, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Work out where a set of dropped WAVs would go, without touching anything. Stereo files are
    /// placed first because they're the constrained ones (odd track + free even partner) — filling
    /// mono-first would burn the pairs they need and report a false "no room". A click-looking file
    /// claims 23/24 (stereo) or 24 (mono), or failing that the LAST free slot, so ordinary files
    /// still pack from the front. Any problem fails the whole plan: a half-applied bulk import would
    /// be worse than none.
    /// </summary>
    /// <param name="clickTrackIndex">
    /// Slot the click-looking WAV should go to (and therefore the slot 0x26FC will point at — the two
    /// must stay together, or the selector names a track that doesn't hold the click audio). Null
    /// asks for the default suggestion: 23/24 (or 24), else the last free slot.
    /// </param>
    public R24BulkImportPlan PlanBulkImport(IEnumerable<string> paths, int? clickTrackIndex = null)
    {
        var plan = new R24BulkImportPlan();
        ReadUnread();

        // A dropped folder means "the WAVs in it". Deliberately NOT recursive: dropping a parent
        // folder would otherwise hoover up every WAV in the tree, which is never what was meant.
        var expanded = new List<string>();
        foreach (var p in paths)
        {
            if (!Directory.Exists(p)) { expanded.Add(p); continue; }
            string label = Path.GetFileName(p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (label.Length == 0) label = p; // a whole drive
            string[] wavs;
            try { wavs = Directory.GetFiles(p, "*.wav", SearchOption.TopDirectoryOnly).Where(f => !IsAppleDouble(f)).ToArray(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                plan.Skipped.Add(label + "（フォルダを読めません）");
                continue;
            }
            expanded.AddRange(wavs);
            if (wavs.Length == 0) plan.Skipped.Add(label + "（直下にWAVがありません／サブフォルダ内は対象外）");
        }

        plan.Files.AddRange(expanded);

        // Drop order isn't the order shown in Explorer (it's selection order), so sort for a
        // predictable, repeatable assignment.
        static bool IsWav(string p) => string.Equals(Path.GetExtension(p), ".wav", StringComparison.OrdinalIgnoreCase) && !IsAppleDouble(p);
        var files = expanded.Where(IsWav)
                            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                            .ToList();
        // Non-WAVs don't fail the drop — people drag whole folders. They're just listed as skipped.
        foreach (var skipped in expanded.Where(p => !IsWav(p)))
            plan.Skipped.Add(Path.GetFileName(skipped));
        if (files.Count == 0)
        {
            if (plan.Errors.Count == 0) plan.Errors.Add("取り込めるWAVファイルがありません。");
            return plan;
        }

        // Read every header up front so validation is all-or-nothing.
        var infos = new List<(string Path, WavInfo Info)>();
        var seen = new Dictionary<string, FileMark?>();
        foreach (var f in files)
        {
            try
            {
                seen[f] = FileMark.Stamp(f);
                var info = R24Wav.ReadInfo(f);
                if (info.Channels is not (1 or 2))
                    plan.Errors.Add($"{Path.GetFileName(f)}: 1ch(モノ) または 2ch(ステレオ) が必要です（{info.Channels}ch）。");
                else if (info.BitsPerSample is not (16 or 24))
                    plan.Errors.Add($"{Path.GetFileName(f)}: 対応していないビット長です（{info.BitsPerSample}bit）。");
                else if (info.SampleRate is not (44100 or 48000))
                    plan.Errors.Add($"{Path.GetFileName(f)}: 対応していないサンプルレートです（{Khz(info.SampleRate)}）。");
                else if (info.FrameCount == 0)
                    plan.Errors.Add($"{Path.GetFileName(f)}: 音声データがありません。");
                else
                    infos.Add((f, info));
            }
            catch (Exception ex)
            {
                plan.Errors.Add($"{Path.GetFileName(f)}: 読み込めません（{ex.Message}）。");
            }
        }
        if (plan.Errors.Count > 0) return plan;

        // Sample rate must match the project. Bit depth is NOT compared — 16 and 24 bit may be mixed
        // within a project (see CheckFormat).
        int refRate = SampleRateHz;
        foreach (var (p, info) in infos)
        {
            if (info.SampleRate != refRate)
                plan.Errors.Add($"{Path.GetFileName(p)}: サンプルレートが一致しません（プロジェクト {Khz(refRate)} / このファイル {Khz(info.SampleRate)}）。");
        }
        if (plan.Errors.Count > 0) return plan;

        // Simulated occupancy — the real slots aren't touched while planning.
        var used = new bool[R24ZdtFile.TrackCount];
        for (int i = 0; i < R24ZdtFile.TrackCount; i++)
            used[i] = _tracks[i].IsAssigned || _tracks[i].IsStereoRightHalf || _tracks[i].IsLoop;

        // An ordinary WAV on the slot the active click points at would become the click sound, so that
        // slot is filled last — and the app asks when it does get used (see HasEmptyClickSlot).
        var clickSlot = new bool[R24ZdtFile.TrackCount];
        if (Zdt.ClickModeIsActive && R24ZdtFile.TryDecodeClickValue(Zdt.ClickTrackValue) is { } c)
        {
            clickSlot[c.TrackNumber - 1] = true;
            if (c.IsPair) clickSlot[c.TrackNumber] = true;
        }

        // NB: track number = index + 1, so an ODD track is an EVEN index.
        bool StereoFits(int i) => i % 2 == 0 && i + 1 < R24ZdtFile.TrackCount && !used[i] && !used[i + 1];
        int TakeStereo(bool fromEnd)
        {
            if (fromEnd) { for (int i = R24ZdtFile.TrackCount - 2; i >= 0; i -= 2) if (StereoFits(i)) return i; }
            else
            {
                for (int i = 0; i < R24ZdtFile.TrackCount; i += 2) if (StereoFits(i) && !clickSlot[i] && !clickSlot[i + 1]) return i;
                for (int i = 0; i < R24ZdtFile.TrackCount; i += 2) if (StereoFits(i)) return i;
            }
            return -1;
        }
        int TakeMono(bool fromEnd)
        {
            if (fromEnd) { for (int i = R24ZdtFile.TrackCount - 1; i >= 0; i--) if (!used[i]) return i; }
            else
            {
                for (int i = 0; i < R24ZdtFile.TrackCount; i++) if (!used[i] && !clickSlot[i]) return i;
                for (int i = 0; i < R24ZdtFile.TrackCount; i++) if (!used[i]) return i;
            }
            return -1;
        }
        void Occupy(int i, bool stereo) { used[i] = true; if (stereo) used[i + 1] = true; }

        // The click file (first one that looks like one) reserves its slot before everything else.
        var click = infos.FirstOrDefault(x => LooksLikeClick(x.Path));
        var ordered = new List<(string Path, WavInfo Info, bool IsClick)>();
        if (click.Path != null) ordered.Add((click.Path, click.Info, true));
        ordered.AddRange(infos.Where(x => x.Path != click.Path && x.Info.Channels == 2).Select(x => (x.Path, x.Info, false)));
        ordered.AddRange(infos.Where(x => x.Path != click.Path && x.Info.Channels == 1).Select(x => (x.Path, x.Info, false)));

        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, info, isClick) in ordered)
        {
            bool stereo = info.Channels == 2;
            int slot;
            if (isClick)
            {
                // Where the click WAV goes is the CALLER's decision (the dialog's dropdown). Only when
                // nothing is asked for do we fall back to the preferred home, 23/24 or 24, and then to
                // the last free slot. The reservation itself has to happen here regardless — the click
                // file claims its slot before the others, or one of them takes it.
                if (clickTrackIndex is int want && want >= 0 && want < R24ZdtFile.TrackCount &&
                    (stereo ? StereoFits(want) : !used[want]))
                    slot = want;
                else if (stereo) slot = StereoFits(R24ZdtFile.TrackCount - 2) ? R24ZdtFile.TrackCount - 2 : TakeStereo(fromEnd: true);
                else slot = !used[R24ZdtFile.TrackCount - 1] ? R24ZdtFile.TrackCount - 1 : TakeMono(fromEnd: true);
            }
            else slot = stereo ? TakeStereo(fromEnd: false) : TakeMono(fromEnd: false);

            if (slot < 0)
            {
                // A mono click on its usual track may have broken up the last free pair: rather put it on a
                // track whose partner is taken already.
                if (stereo && clickTrackIndex == null && click.Path != null && click.Info.Channels == 1 &&
                    FreeSlotsFor(false).Except(FreeSlotsFor(true).SelectMany(i => new[] { i, i + 1 })).ToList() is { Count: > 0 } lone)
                    return PlanBulkImport(paths, lone[^1]);
                plan.Errors.Add(stereo
                    ? $"{Path.GetFileName(path)}: 割り当て可能なステレオ枠（空きの奇数トラックと隣の偶数トラック）がありません。"
                    : $"{Path.GetFileName(path)}: 割り当て可能な空きトラックがありません。");
                return plan;
            }
            Occupy(slot, stereo);
            // A name the R24 can't hold is sanitised rather than failing the whole drop; the dialog
            // shows it under the "改名" tag so nothing is renamed behind the user's back.
            string wanted = IsValidWavFileName(Path.GetFileName(path))
                ? Path.GetFileName(path)
                : SuggestWavFileName(Path.GetFileName(path), $"TRACK{slot + 1:D2}");
            plan.Items.Add(new R24BulkImportItem(path, slot, ResolveImportName(slot, path, wanted, reserved), info, isClick) { Seen = seen[path] });
        }

        plan.Items.Sort((a, b) => a.TrackIndex.CompareTo(b.TrackIndex));
        return plan;
    }

    /// <summary>Queue every assignment in a plan (still nothing on disk until Save).</summary>
    public void ApplyBulkImport(R24BulkImportPlan plan)
    {
        foreach (var item in plan.Items)
        {
            var tr = _tracks[item.TrackIndex];
            // Already in AUDIO\ and not needing a new name: use the file where it is, as ImportTrack does.
            if (IsInsideAudioFolder(item.SourcePath) && !item.Renamed)
            {
                PointAt(tr, item.SourcePath, item.Info, item.Seen);
                continue;
            }
            tr.Forget();
            tr.ImportSource = item.SourcePath;
            tr.ImportTargetName = item.TargetName;
            tr.Info = item.Info;
        }
        HasPendingFileChanges = true;
        RecomputeStereoHalves();
        foreach (var item in plan.Items) MarkSlotAssigned(item.TrackIndex);
    }

    /// <summary>
    /// Whether unassigning this slot could delete its WAV as well: only a file that actually lives in
    /// AUDIO\ (a queued import isn't ours), and never one another slot still uses.
    /// </summary>
    public bool CanDeleteFile(int index)
    {
        ReadUnread(); // whether the right side of a pair has the WAV as well, or is another user of it
        var tr = _tracks[index];
        return tr.ImportSource == null && tr.ExistingPath != null && TrackUsingFile(TargetNameOf(tr), index) == null;
    }

    /// <summary>
    /// Unassign a slot. By default this is assignment-only: the WAV stays in AUDIO\ as a take and the
    /// slot's HST history is left intact (that's how the device behaves — takes are re-selectable).
    /// With <paramref name="deleteFile"/> the WAV is also deleted from AUDIO\ and dropped from the HST
    /// lists — but only at Save, so nothing is destroyed until the user commits.
    /// </summary>
    public void RemoveTrack(int index, bool deleteFile = false)
    {
        var tr = _tracks[index];
        ReadUnread();
        RequireEditable(index);
        if (deleteFile)
        {
            var doomed = CanDeleteFile(index) ? FileMark.TryOf(tr.ExistingPath!) : null; // before it is compared
            if (CanDeleteFile(index) && File.Exists(tr.ExistingPath) && !IsAsSeen(tr.ExistingPath!))
            {
                NoteSeen(tr.ExistingPath!);
                try
                {
                    // Mono or stereo decides the slots taken; that does not change behind the user's back.
                    var now = R24Wav.ReadInfo(tr.ExistingPath!);
                    if (now.Channels == tr.Info?.Channels && CheckFormat(index, now) == null) tr.Info = now;
                }
                catch { /* shown as before */ }
                throw new InvalidOperationException(
                    $"トラック{tr.Number}の {TargetNameOf(tr)} は、割り当てたあとで、ほかのソフトなどによって書き換えられています。まだ解除も削除もしていません。\n\n" +
                    "中身を確かめて、いまのファイルを消してよければ、もう一度削除してください。");
            }
            if (CanDeleteFile(index)) _pendingDeletes[TargetNameOf(tr)] = doomed;
        }
        if (IsPairBack(index)) TakeRightSide(index);
        tr.Forget();
        tr.ImportSource = null;
        tr.ImportTargetName = null;
        tr.ExistingPath = null;
        tr.Info = null;
        tr.RecordedName = "";
        HasPendingFileChanges = true;
        RecomputeStereoHalves();
    }

    /// <summary>Whether a missing WAV that both sides of a pair have on record is back by now, and is a stereo one.</summary>
    private bool IsPairBack(int index)
    {
        if (!_tracks[index].IsMissing || !IsOnRightToo(index)) return false;
        try { return R24Wav.ReadInfo(Path.Combine(FolderPath, AudioDir, _tracks[index].RecordedName)).Channels == 2; }
        catch { return false; } // still missing, or not to be read: each side for itself
    }

    /// <summary>
    /// Swap or MOVE track assignments between two slots. R24 stores arbitrary filenames in the
    /// PRJDATA record, so this just exchanges the in-memory assignment — no file rename needed; the
    /// next Save rewrites the records and HST files for the new slots. If one slot is empty this is a
    /// move. Two present tracks must be the same type (mono↔mono / stereo↔stereo). A stereo assignment
    /// may only land on an odd track whose even partner is free.
    /// </summary>
    /// <summary>
    /// Whether a swap/move between two slots is allowed. Returns null if OK (or a no-op), else a
    /// Japanese reason. Lets the UI check feasibility before prompting for confirmation.
    /// </summary>
    public string? CheckSwap(int a, int b)
    {
        // A LOOP track may be moved: the device does it, and the loop flag + tick length travel with
        // the audio (SwapPhraseRecords), so nothing is left describing the wrong WAV.
        if (a == b) return null;
        ReadUnread();
        var ta = _tracks[a];
        var tb = _tracks[b];
        if (ta.IsStereoRightHalf || tb.IsStereoRightHalf)
            return "ステレオの右チャンネルは操作できません（左＝奇数トラックを操作してください）。";
        if (!ta.Present && !tb.Present) return null;
        if (ta.IsMissing || tb.IsMissing)
            return $"トラック{(ta.IsMissing ? ta : tb).Number}に割り当てられた WAV が AUDIO フォルダにありません。先に解除するか、WAV を戻して開き直してください。";
        if ((IsGone(ta) ? ta : IsGone(tb) ? tb : null) is { } gone)
            return $"トラック{gone.Number}の {TargetNameOf(gone)} が、移動または削除されています。WAV を AUDIO フォルダに戻すか、先に解除してください。";
        // Mono or stereo is unknown for a WAV whose header could not be read, so neither the type
        // check below nor the stereo link that follows a move can be got right for it.
        if ((ta.Present && ta.Info == null) || (tb.Present && tb.Info == null))
            return "WAV のヘッダを読めなかったトラックは入れ替えできません（ほかのアプリで開いていないか、右側の空いていない場所にステレオの WAV が置かれていないか確かめて、プロジェクトを開き直してください）。";

        if (ta.Present && tb.Present)
        {
            if (ta.IsStereo != tb.IsStereo)
                return "モノとステレオのトラックは入れ替えできません（同じ種類同士のみ）。";
            return null;
        }

        // Move: one slot is empty. A stereo assignment needs an odd slot with a free even partner.
        var src = ta.Present ? ta : tb;
        var dst = ta.Present ? tb : ta;
        if (src.IsStereo)
        {
            if (!dst.IsOddNumber)
                return $"ステレオは奇数トラック(1,3,…,23)にのみ移動できます。トラック{dst.Number}は偶数です。";
            // An empty-but-loop-flagged partner still "belongs" to the device's loop setup — claiming
            // it for a stereo pair would drop that designation with nothing to move it to.
            if (_tracks[dst.Index + 1].IsLoop && !_tracks[dst.Index + 1].Present)
                return $"移動先のステレオリンク相手トラック{dst.Number + 1}が「LOOPトラック」に指定されています。";
            if (_tracks[dst.Index + 1].IsAssigned)
                return $"移動先のステレオリンク相手トラック{dst.Number + 1}に既にファイルがあります。先に外してください。";
        }
        return null;
    }

    /// <summary>Whether the WAV on a track has been taken away since we read it.</summary>
    private static bool IsGone(R24Track t) => t.ImportSource == null && t.ExistingPath != null && !File.Exists(t.ExistingPath);

    public void SwapTracks(int a, int b)
    {
        if (a == b) return;
        var err = CheckSwap(a, b);
        if (err != null) throw new InvalidOperationException(err);
        var ta = _tracks[a];
        var tb = _tracks[b];
        if (!ta.Present && !tb.Present) return;

        // Note the slot the click is (actively) assigned to BEFORE moving WAVs, so the click can
        // follow its track to the new slot. Only an active assignment on a PRESENT track counts
        // (matches what the UI shows as the click track).
        // Type of the audio being moved — decides which HST variant travels (HST_SNN vs HST_NN).
        // CheckSwap already guarantees two present tracks are the same type.
        bool stereoMoved = ta.Present ? ta.IsStereo : tb.IsStereo;

        int clickSlot = -1;
        if (Zdt.ClickModeIsActive)
        {
            int ci = Zdt.ClickTrackIndex;
            if (ci >= 0 && _tracks[ci].Present) clickSlot = ci;
        }

        // Every per-track setting travels WITH the audio — the operation is "swap these two tracks",
        // not "swap the files under two mixer strips". Matched against the device on 06ALONE0 ->
        // 06ALONEY -> 06ALONEZ, which moved fader, pan, the 0x240 channel block, the mute bit and the
        // HST history along with each WAV.
        // A stereo pair keeps identical values on BOTH halves (the device writes the even slot too),
        // so a stereo move carries the partner slot as well — otherwise the right half is left holding
        // the previous track's fader/pan and the pair stops matching.
        int span = stereoMoved ? 2 : 1;
        for (int k = 0; k < span; k++)
        {
            // The right side of a pair can have a WAV of its own on record: that goes along as well.
            SwapAssignments(_tracks[a + k], _tracks[b + k]);
            Zdt.SwapPhraseRecords(a + k, b + k);
            Zdt.SwapMixerSettings(a + k, b + k);
            Zdt.SwapChannelBlocks(a + k, b + k);
            Zdt.SwapTrackAudible(a + k, b + k);
            // The LOOP flag lives in the phrase record and has just moved; the model's copy (which
            // drives the content lock) has to follow it, same as Load reads it.
            _tracks[a + k].IsLoop = Zdt.GetTrackLoop(a + k);
            _tracks[b + k].IsLoop = Zdt.GetTrackLoop(b + k);
        }

        // The take history travels with the track too (hardware-confirmed) — queued, because the HST
        // files themselves must not be touched before Save.
        _pendingHstSwaps.Add((a, b, stereoMoved));

        HasPendingFileChanges = true;
        RecomputeStereoHalves();

        // Mute is NOT re-forced here: it was swapped above, so each WAV keeps the state its own audio
        // had, which is both what the device does and the safe outcome (nothing that was audible goes
        // silent). Only the stereo link still has to be derived — and only for slots that ended up
        // holding audio, since the device leaves links on pairs it emptied.
        if (ta.Present) Zdt.SetStereoLinkForTrack(a, ta.IsStereo);
        if (tb.Present) Zdt.SetStereoLinkForTrack(b, tb.IsStereo);

        // Click assignment follows the track it was on (a↔b). This (and AssignTake) is where we knowingly
        // differ from the device: hardware leaves 0x26FC pointing at the SLOT (06ALONE0 -> 06ALONEY
        // kept it on 5/6 even after the click WAV moved to 3/4), which under the occupation model
        // means whatever lands on 5/6 becomes the click source. Decided with the user 2026-07-31 to
        // keep the intent instead — the device's behaviour is an invisible way to end up with another
        // song playing as the metronome. See docs/ZDT_R24_FORMAT.md.
        if (clickSlot == a || clickSlot == b)
        {
            var moved = _tracks[clickSlot == a ? b : a];
            if (moved.Present) PointClickAt(moved.Index);
        }
        else
            foreach (var t in new[] { ta, tb })
                if (t.Present) SettleClick(t.Index); // the click was on an empty slot, filled by this
    }

    // ---- WAV filenames -----------------------------------------------------

    /// <summary>
    /// Characters the R24 accepts in a WAV filename: ASCII letters and digits, space, and a fixed set
    /// of symbols. Identical to the L-12's set — it looks like a ZOOM-wide rule.
    /// </summary>
    public const string ValidWavNameChars =
        " !#$%&'()+,-0123456789;=@ABCDEFGHIJKLMNOPQRSTUVWXYZ[]^_`abcdefghijklmnopqrstuvwxyz{~}";

    /// <summary>Longest WAV filename the R24 accepts, EXCLUDING the extension.</summary>
    public const int MaxWavNameLength = 219;

    /// <summary>
    /// Validate a WAV filename against the R24's rules. Returns null if OK, else a Japanese reason.
    ///
    /// This matters more than it looks: the device cannot represent a name outside this set and makes
    /// a mess of one rather than refusing it. In TEST2 (2026-08-01) a Japanese-named WAV assigned on
    /// the R24 itself came back with the name mangled in HST_S01 (`ハ?ッコミライア.wav` for
    /// `バッコミライア.wav`) and the PRJDATA record's filename field starting with a null byte —
    /// i.e. the track ended up UNASSIGNED with the broken name left as residue behind the terminator.
    /// So a name we cannot write is a name the project cannot hold.
    /// </summary>
    public static string? ValidateWavFileName(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return "ファイル名が空です。";
        // First of all: what looks at the name below sees only the part after the last of these.
        if (fileName.IndexOfAny(['\\', '/', ':']) is >= 0 and var at) return $"R24 で使用できない文字が含まれています: '{fileName[at]}'";
        string stem = Path.GetFileNameWithoutExtension(fileName);
        if (stem.Length == 0) return "ファイル名が空です。";
        if (stem.Length > MaxWavNameLength)
            return $"ファイル名が長すぎます（拡張子を除いて{MaxWavNameLength}文字以内・現在 {stem.Length} 文字）。";
        // Windows strips a trailing space or '.' from a filename without saying so, so what lands in
        // AUDIO\ ("foo.wav") stops matching what the PRJDATA record says ("foo.wav ") and the track
        // points at a file that does not exist. Only the very end matters — "foo .wav" is written
        // verbatim and is fine, so a space inside the stem stays legal.
        if (fileName.Length != fileName.TrimEnd(' ', '.').Length)
            return "末尾にスペースや「.」は使えません（Windowsがファイル名から削除してしまうため）。";
        // Any other could be one of the project's own files (PRJINFO.TXT), and is on no take list.
        if (!Path.GetExtension(fileName).Equals(".wav", StringComparison.OrdinalIgnoreCase))
            return "拡張子が .wav ではありません。";
        foreach (char c in stem)
            if (ValidWavNameChars.IndexOf(c) < 0)
                return $"R24 で使用できない文字が含まれています: '{c}'\n" +
                       "使えるのは半角英数字・半角スペースと ! # $ % & ' ( ) + , - ; = @ [ ] ^ _ ` { } ~ です。";
        return null;
    }

    /// <summary>Whether the R24 can hold this filename at all.</summary>
    public static bool IsValidWavFileName(string? fileName) => ValidateWavFileName(fileName) == null;

    /// <summary>
    /// macOS Finder's "._name" sidecar (AppleDouble metadata, not audio). It lands on FAT cards and
    /// folders that a Mac has touched and matches "*.wav", so every WAV listing must drop it.
    /// </summary>
    public static bool IsAppleDouble(string path) => Path.GetFileName(path).StartsWith("._", StringComparison.Ordinal);

    /// <summary>
    /// Assigned tracks whose filename the R24 cannot hold, as "TRACK05: name.wav". Normally empty —
    /// the device refuses such an assignment itself. A project that has one was almost certainly
    /// written by a tool (ours included, before this check existed) and will not play back.
    /// </summary>
    public IReadOnlyList<string> InvalidAssignedNames =>
        _tracks.Where(t => t.Present && !t.IsStereoRightHalf && !IsValidWavFileName(TargetNameOf(t)))
               .Select(t => $"TRACK{t.Number:D2}: {TargetNameOf(t)}")
               .ToList();

    /// <summary>
    /// A usable stand-in for a filename the R24 can't hold: unusable characters become '_', the stem
    /// is trimmed to length, and a name that survives as nothing falls back to <paramref name="fallback"/>.
    /// Only ever a SUGGESTION — the single-file import path lets the user edit it.
    /// </summary>
    public static string SuggestWavFileName(string fileName, string fallback = "TRACK")
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        var sb = new StringBuilder(stem.Length);
        foreach (char c in stem) sb.Append(ValidWavNameChars.IndexOf(c) < 0 ? '_' : c);
        string cleaned = sb.ToString().Trim();
        if (cleaned.Length > MaxWavNameLength) cleaned = cleaned[..MaxWavNameLength].TrimEnd();
        if (cleaned.Trim('_').Length == 0) cleaned = fallback;
        // Keep the source's own extension. Only the stem needs cleaning, and forcing ".wav" here made
        // one drop produce a mix of .WAV and .wav — renamed files lowercase, untouched ones not.
        // Trailing spaces and dots come off: Windows would drop them anyway, leaving the name we
        // recorded and the file we wrote out of step.
        string ext = Path.GetExtension(fileName).TrimEnd(' ', '.');
        return cleaned + (ext.Equals(".wav", StringComparison.OrdinalIgnoreCase) ? ext : ".wav");
    }

    /// <summary>Characters R24 accepts in a project folder name: A-Z / 0-9 / underscore (max 8).</summary>
    public const int MaxProjectNameLength = 8;

    /// <summary>Validate an R24 project name. Returns null if OK, else a Japanese error message.</summary>
    public static string? ValidateProjectName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return "プロジェクト名を入力してください。";
        if (name.Length > MaxProjectNameLength)
            return $"{MaxProjectNameLength}文字以内にしてください（現在 {name.Length} 文字）。";
        foreach (char c in name)
            if (!(c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_'))
                return $"使用できない文字です: '{c}'（A–Z・0–9・_ のみ）";
        return null;
    }

    private static void SwapAssignments(R24Track ta, R24Track tb)
    {
        (ta.ExistingPath, tb.ExistingPath) = (tb.ExistingPath, ta.ExistingPath);
        (ta.ImportSource, tb.ImportSource) = (tb.ImportSource, ta.ImportSource);
        // ImportTargetName has to travel with ImportSource: it holds the collision-resolved name the
        // file will be written as, and leaving it behind would save the import under its raw name —
        // exactly the case that used to overwrite another slot's take.
        (ta.ImportTargetName, tb.ImportTargetName) = (tb.ImportTargetName, ta.ImportTargetName);
        (ta.Info, tb.Info) = (tb.Info, ta.Info);
        (ta.RecordedName, tb.RecordedName) = (tb.RecordedName, ta.RecordedName);
        (ta.ReadLate, ta.Exchanged, ta.Was, tb.ReadLate, tb.Exchanged, tb.Was) = (tb.ReadLate, tb.Exchanged, tb.Was, ta.ReadLate, ta.Exchanged, ta.Was);
        (ta.NamedTwice, tb.NamedTwice) = (tb.NamedTwice, ta.NamedTwice);
    }

    /// <summary>Mark even slots that are the right half of a preceding odd stereo pair.</summary>
    private void RecomputeStereoHalves()
    {
        foreach (var t in _tracks) t.IsStereoRightHalf = false;
        for (int i = 0; i + 1 < _tracks.Length; i++)
        {
            if (_tracks[i].IsOddNumber && (_tracks[i].IsStereo || UnreadableLinked(i)))
                _tracks[i + 1].IsStereoRightHalf = true;
        }
    }

    /// <summary>
    /// A WAV that is missing, or whose header could not be read at load, has no channel count, so
    /// IsStereo is false even for a stereo file. The pair's link bit stands in for it (the device links
    /// every stereo assignment): without this the partner slot would look free and could be given a second file on
    /// the same channel pair. Never claims a partner that already holds a file of its own.
    /// </summary>
    private bool UnreadableLinked(int i) =>
        _tracks[i].IsAssigned && _tracks[i].Info == null && _tracks[i].ImportSource == null &&
        Zdt.GetStereoLinkForTrack(i) && !_tracks[i + 1].IsAssigned;

    // ---- Save --------------------------------------------------------------

    /// <summary>
    /// Write the project into <see cref="FolderPath"/>: WAVs and take history, then PRJDATA.ZDT, then the
    /// deletions. When anything up to PRJDATA.ZDT fails, the folder and the queued changes go back to how
    /// they were.
    /// </summary>
    public R24SaveReport Save(IProgress<R24SaveProgress>? progress = null)
    {
        RequireUnchangedOnDisk();
        if (!IsSaved && File.Exists(Path.Combine(FolderPath, AudioDir, PrjInfoName)))
            throw new InvalidOperationException(
                $"保存先に、ほかのプロジェクトの一部（{AudioDir}\\{PrjInfoName}）が残っています。何も変更していません。\n{FolderPath}\n\n" +
                "別の名前にするか、残っているフォルダを移動してください。");
        bool made = !Directory.Exists(FolderPath), done = false;
        Directory.CreateDirectory(FolderPath);
        try
        {
            using var _ = LockFolder();
            var report = SaveUnlocked(progress);
            done = true;
            return report;
        }
        finally
        {
            if (made && !done) DropFolder(FolderPath);
        }
    }

    /// <summary>Remove a folder we made, if nothing is in it.</summary>
    private static void DropFolder(string folder)
    {
        try { Directory.Delete(folder); } catch { /* not empty, or the card is gone */ }
    }

    private R24SaveReport SaveUnlocked(IProgress<R24SaveProgress>? progress)
    {
        RequireUnchangedOnDisk();
        var restore = RememberTracks();
        R24SaveReport report;
        try { report = Write(progress); }
        catch (Exception ex)
        {
            restore();
            if (RollBack() is { Count: > 0 } left)
                throw new InvalidOperationException(ex.Message + $"\n\n保存しようとしていた音声は、{AudioDir} フォルダに次の名前で残しました。どのトラックでも使わなければ、エクスプローラーで削除してください。\n" +
                    string.Join("\n", left), ex);
            throw;
        }
        Finish(report, progress);
        return report;
    }

    /// <summary>Everything a save changes in the queue before PRJDATA.ZDT is written, as an action that puts it back.</summary>
    private Action RememberTracks()
    {
        var before = _tracks.Select(t => (t.ExistingPath, t.ImportSource, t.ImportTargetName, t.Info, t.RecordedName, t.ReadLate, t.Exchanged, t.Was, t.NamedTwice)).ToArray();
        var zdt = Zdt.ToBytes();
        var swaps = _pendingHstSwaps.ToList();
        var seen = _seen.ToList();
        return () =>
        {
            _seen.Clear();
            foreach (var (name, mark) in seen) _seen[name] = mark;
            for (int i = 0; i < _tracks.Length; i++)
                (_tracks[i].ExistingPath, _tracks[i].ImportSource, _tracks[i].ImportTargetName, _tracks[i].Info,
                    _tracks[i].RecordedName, _tracks[i].ReadLate, _tracks[i].Exchanged, _tracks[i].Was, _tracks[i].NamedTwice) = before[i];
            Zdt.Restore(zdt);
            _pendingHstSwaps.Clear();
            _pendingHstSwaps.AddRange(swaps);
            RecomputeStereoHalves();
        };
    }

    /// <summary>
    /// What a running save has written into the project's folder: files it added, and the history files it
    /// changed, with their former contents (null = there was none). Each with what we made of it, to tell it
    /// from a file something else has written there since. Empty again once PRJDATA.ZDT is written, or
    /// everything has been taken back.
    /// </summary>
    private readonly Dictionary<string, FileMark> _added = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (byte[]? Before, byte[]? Made)> _hstBefore = new(StringComparer.OrdinalIgnoreCase);
    private bool _madeAudioDir;

    /// <summary>Note a file before it takes its real name.</summary>
    private void Adding(string dest, string tmp) =>
        _added[dest] = FileMark.Of(tmp) ?? throw new FileNotFoundException($"ファイルが見つかりません: {tmp}");

    /// <summary>During a save-as: what of these a failed save has left in the folder copied from.</summary>
    private List<KeyValuePair<string, FileMark>> _carryWavs = [];
    private List<KeyValuePair<string, (byte[]? Before, byte[]? Made)>> _carryHst = [];

    /// <summary>
    /// Do what a failed save could not take back itself (card taken out), before anything else is done with
    /// the folder. Not when the device has written to it since: its takes may be in those files now.
    /// </summary>
    private void FinishRollBack()
    {
        if (_added.Count == 0 && _hstBefore.Count == 0) return;
        if (_zdtOnDisk == null) RequireZdtUnchanged(); // a project of someone else's there: leave it alone
        if (ChangedOnDisk(FolderPath, _zdtOnDisk))
            throw new InvalidOperationException(
                $"保存が途中で失敗したあとで、本体などによって {ZdtName} が書き換えられています。\n{FolderPath}\n\n" +
                "プロジェクトを開き直してください。");
        using var _ = Directory.Exists(FolderPath) ? LockFolder() : null;
        RollBack();
    }

    /// <summary>
    /// Call before letting go of a project without saving it: takes back what a failed save left behind.
    /// Returns a message for the user when it cannot, else null. The project must not be used afterwards.
    /// </summary>
    public string? Discard()
    {
        if (_added.Count == 0 && _hstBefore.Count == 0) return null;
        string why;
        try
        {
            if (!IsAnotherProject())
            {
                FinishRollBack();
                return null;
            }
            why = "同じ場所に、別のプロジェクトがあるようです（SDカードの差し替えなど）。そちらは、そのままで問題ありません。";
        }
        catch (InvalidOperationException) { why = $"そのあとで、本体などによって {ZdtName} が書き換えられています。"; }
        catch (Exception ex) { why = (ex.InnerException ?? ex).Message; }

        return "変更を破棄しましたが、途中で失敗した保存を元に戻せませんでした。\n" + LeftBehind() + $"\n\n{why}";
    }

    /// <summary>What a failed save that could not be taken back has left in the folder, for the user to read.</summary>
    private string LeftBehind()
    {
        var left = _added.Keys.Where(IsInsideAudioFolder).Select(w => $"{AudioDir}\\{Path.GetFileName(w)}（保存で追加した音声。ほかのソフトが書き換えている可能性もあるので、中身を確かめて、不要なら削除できます）")
            .Concat(_hstBefore.Keys.Select(h => $"{Path.GetFileName(h)}（テイクの履歴。保存前と順番などが違うことがあります）"));
        return $"{FolderPath}\n\n" +
            "トラックの割り当てと元の音声は変わっていませんが、次のファイルが残っているか、変わったままです。\n" +
            string.Join("\n", left);
    }

    /// <summary>
    /// Take back what a failed save did. What it cannot do now stays queued for the next attempt; what
    /// something else has written in the meantime is left alone.
    /// </summary>
    /// <returns>
    /// Names of WAVs of ours left in AUDIO\ instead of deleted: something else has written PRJDATA.ZDT during
    /// the save, and may count on them.
    /// </returns>
    private List<string> RollBack()
    {
        var left = new List<string>();
        try
        {
            if (_hstBefore.Count + _added.Count == 0) return left;
            if (!Directory.Exists(FolderPath)) throw new DirectoryNotFoundException($"フォルダが見つかりません: {FolderPath}");
            string zdt = Path.Combine(FolderPath, ZdtName);
            bool foreign = _zdtOnDisk == null ? File.Exists(zdt) : ChangedOnDisk(FolderPath, _zdtOnDisk);
            R24ZdtFile? theirs = null;
            if (foreign) try { theirs = R24ZdtFile.Load(zdt); } catch (InvalidDataException) { }

            // The WAVs first: on a full card that makes the room the history needs.
            foreach (var (file, made) in _added.ToList())
            {
                // One the user has assigned to a track since is a take like any other now.
                // (With an import queued, what is on the track until then does not count: it can have had the same name.)
                bool inUse = _tracks.Any(t => (t.ImportSource ?? t.ExistingPath) is { } path && PathEquals(path, file));
                if (!inUse && FileMark.Ours(FileMark.Of(file), made))
                {
                    if (!foreign) File.Delete(file);
                    else if (IsInsideAudioFolder(file)) left.Add(Path.GetFileName(file));
                }
                _added.Remove(file);
            }
            foreach (var (path, (before, made)) in _hstBefore.ToList())
            {
                if (IsHst(path, made) && !(foreign && GoesWith(theirs, path, before, made))) WriteHst(path, before);
                _hstBefore.Remove(path);
            }
            if (_madeAudioDir) DropFolder(Path.Combine(FolderPath, AudioDir));
            _madeAudioDir = false;
            return left;
        }
        catch (Exception ex)
        {
            throw new IOException($"途中で失敗した保存を、元に戻せていません。\n{FolderPath}\n\n" +
                "SDカードを抜いた場合は、挿し直してからもう一度保存してください。元に戻してから保存します。\n\n" + ex.Message, ex);
        }
    }

    /// <summary>
    /// Whether a history file as we made it, and not as it was before, is that of the take the PRJDATA.ZDT now
    /// on disk has on the track. One we cannot read: maybe.
    /// </summary>
    private static bool GoesWith(R24ZdtFile? zdt, string hst, byte[]? before, byte[]? made)
    {
        if (zdt == null) return true;
        string digits = Path.GetFileNameWithoutExtension(hst)[^2..];
        if (!int.TryParse(digits, out int number) || number is < 1 or > R24ZdtFile.TrackCount) return true;
        static string Newest(byte[]? list) => list == null ? "" : Sjis.GetString(list).Split("\r\n")[0];
        string name = zdt.GetTrackFileName(number - 1);
        bool Is(string other) => string.Equals(name, other, StringComparison.OrdinalIgnoreCase);
        return Is(Newest(made)) && !Is(Newest(before));
    }

    /// <summary>
    /// The project's rate flag follows the WAVs when some were added to tracks that did not go with it. Nothing
    /// was added, or they do not agree: it stays as it came.
    /// </summary>
    private void SettleRate()
    {
        if (!_tracks.Any(t => t.ImportSource != null || (t.ExistingPath != null && _chosen.Contains(Path.GetFileName(t.ExistingPath))))) return;
        var rates = _tracks.Where(t => t.Present && t.Info != null).Select(t => t.Info!.SampleRate).Distinct().ToList();
        if (rates is [44100 or 48000] && rates[0] != Zdt.SampleRateHz) Zdt.SampleRate = R24ZdtFile.SampleRateFlag(rates[0]);
    }

    /// <summary>The part of a save that can be taken back: the WAVs and take history, then PRJDATA.ZDT.</summary>
    private R24SaveReport Write(IProgress<R24SaveProgress>? progress)
    {
        RefreshImportSources();
        if (ReadUnread(saving: true) is { } misfit) throw new InvalidOperationException(misfit + "何も保存していません。");
        foreach (var t in _tracks.Where(t => t.ReadLate && t.Info != null))
        {
            // As on assigning it. It does not matter when it was read: listing takes does that too.
            if (t.Exchanged) SettleLink(t.Index);
            else if (Zdt.ClickModeIsActive && (Zdt.ClickTrackIndex == t.Index || (t.IsStereo && Zdt.ClickTrackIndex == t.Index + 1))) PointClickAt(t.Index);
        }
        // Only a part of such a WAV arrives where it is imported, so it is not deleted.
        foreach (var t in _tracks.Where(t => t.ImportSource != null && t.Info?.Uncounted == true && IsInsideAudioFolder(t.ImportSource)))
            if (_pendingDeletes.ContainsKey(Path.GetFileName(t.ImportSource!))) _pendingDeletes[Path.GetFileName(t.ImportSource!)] = null;
        RefreshExistingTracks();
        RefreshImportNames();
        SettleRate();

        string audio = Path.Combine(FolderPath, AudioDir);
        _madeAudioDir |= !Directory.Exists(audio);
        Directory.CreateDirectory(audio);
        var report = new R24SaveReport();

        EnsureAuxFiles(report);

        // After a "save as" the new folder holds none of this project's take history — bring it over.
        var carry = PlanCarryOver(audio);

        // Tracks are written as-is, head-aligned, and never padded to a common length: the device tolerates
        // differing ones, and padding would rewrite the user's WAVs at every save, takes included.
        long grandTotal = carry.TakeBytes;
        foreach (var t in _tracks)
        {
            if (t.ImportSource != null) grandTotal += t.Info!.FrameCount * t.Info.BytesPerFrame;
            else if (t.ExistingPath != null && !IsInsideAudioFolder(t.ExistingPath)) grandTotal += new FileInfo(t.ExistingPath).Length;
            // else: stays as it is
        }
        long written = 0;
        void Report(string stage) =>
            progress?.Report(new R24SaveProgress(stage, grandTotal == 0 ? 1.0 : Math.Min(1.0, (double)written / grandTotal)));
        Report("準備中…");

        // Carry the old folder's take history and take WAVs across BEFORE the per-track loop, so
        // WriteHstFor merges onto the carried-over lists instead of starting a fresh one-line file.
        foreach (var (src, dest) in carry.History)
        {
            PutHst(dest, File.ReadAllBytes(src));
            report.HistoryCopied.Add(Path.GetFileName(dest));
        }
        // What a failed save has done to the history over there does not come along.
        foreach (var (path, (before, made)) in _carryHst)
            if (IsHst(path, made)) PutHst(Path.Combine(FolderPath, Path.GetFileName(path)), before);
        var takes = new List<(string Path, FileMark? Mark)>();
        foreach (var (src, dest, _) in carry.Takes)
        {
            string takeName = Path.GetFileName(dest);
            Report($"テイクをコピー中: {takeName}");
            R24Wav.CopyFile(src, dest, n => { written += n; Report($"テイクをコピー中: {takeName}"); }, tmp => Adding(dest, tmp));
            report.TakesCopied.Add(takeName);
            takes.Add((dest, FileMark.TryOf(dest)));
        }

        // Replay any queued track swaps against the HST files, so the per-track merge below lands on
        // a history that has already moved with its audio (see ApplyPendingHstSwaps). After the
        // carry-over above, so a save-as swap acts on the files that just arrived.
        ApplyPendingHstSwaps();

        foreach (var tr in _tracks)
        {
            // The WAV is gone but nobody unassigned the slot: its record stays (or comes along, if it was moved before).
            if (tr.IsMissing)
            {
                Zdt.SetTrackFileName(tr.Index, tr.RecordedName);
                continue;
            }

            if (!tr.Present)
            {
                Zdt.SetTrackFileName(tr.Index, !tr.IsOddNumber && _tracks[tr.Index - 1] is { NamedTwice: true } left ? left.RecordedName : "");
                // HST files are kept: the device never deletes a slot's take-history on unassign
                // (e.g. PRJ002 keeps HST_03..06 for tracks whose PRJDATA records are empty).
                continue;
            }

            string fileName = tr.ImportSource != null
                ? (tr.ImportTargetName ?? Path.GetFileName(tr.ImportSource))
                : Path.GetFileName(tr.ExistingPath!);
            string dest = Path.Combine(audio, fileName);
            // Null = an assigned WAV whose header we could not read at load (locked by another app,
            // a format we don't parse, truncated). The assignment is the device's, not ours to drop:
            // the record keeps its filename and the file is carried as it is. (Imports and take
            // switches always have Info.)
            var info = tr.Info;

            bool isNewImport = tr.ImportSource != null;
            bool atDest = tr.ExistingPath != null && PathEquals(tr.ExistingPath, dest);

            if (isNewImport)
            {
                Report($"書き込み中: {fileName}");
                string tmp = R24Wav.StageTrack(tr.ImportSource!, dest, info!,
                    n => { written += n; Report($"書き込み中: {fileName}"); });
                try
                {
                    while (true)
                        try
                        {
                            Adding(dest, tmp);
                            File.Move(tmp, dest);
                            break;
                        }
                        catch (IOException) when (File.Exists(tmp) && File.Exists(dest))
                        {
                            // Another file has taken the name since we chose it (see RefreshImportNames).
                            _added.Remove(dest);
                            fileName = ResolveImportName(tr.Index, tmp, fileName);
                            dest = Path.Combine(audio, fileName);
                        }
                }
                catch
                {
                    WorkFile.Drop(tmp);
                    throw;
                }
                report.Imported.Add(fileName);
                tr.ImportSource = null;
                tr.ImportTargetName = null;
                tr.ExistingPath = dest;
                tr.Info = R24Wav.ReadInfo(dest);
                NoteSeen(dest, ours: true);
            }
            else if (tr.ExistingPath != null && !atDest)
            {
                // PRJDATA can have one WAV on several tracks (we never do that ourselves): one copy does for all.
                if (!report.Copied.Contains(fileName, StringComparer.OrdinalIgnoreCase))
                {
                    Report($"コピー中: {fileName}");
                    R24Wav.CopyFile(tr.ExistingPath, dest,
                        n => { written += n; Report($"コピー中: {fileName}"); }, tmp => Adding(dest, tmp));
                    report.Copied.Add(fileName);
                    NoteSeen(dest, ours: true);
                }
                tr.ExistingPath = dest;
            }

            Zdt.SetTrackFileName(tr.Index, fileName);
            tr.RecordedName = fileName;
            // The history file is chosen by mono/stereo, which comes from the WAV. Without a readable
            // header we don't know which one is right, so leave the history as the device wrote it.
            if (info != null) WriteHstFor(tr, fileName);
        }

        Report("PRJDATA.ZDT を書き込み中…");
        RefreshExistingTracks(report.Imported.Concat(report.Copied)); // once more: writing the tracks can take minutes
        if (takes.FirstOrDefault(t => !FileMark.Still(t.Path, t.Mark)).Path is { } lost)
            throw new IOException($"保存している間に、コピーしたテイクがほかのソフトで変更または削除されました。もう一度保存してください。\n{lost}");
        RequireZdtUnchanged();
        _zdtOnDisk = Zdt.Save(Path.Combine(FolderPath, ZdtName), overwrite: IsSaved);
        _born = Born(FolderPath);
        _added.Clear();
        _hstBefore.Clear();
        _madeAudioDir = false;
        _chosen.Clear();
        foreach (var t in _tracks) (t.ReadLate, t.Exchanged) = (false, false);
        foreach (var name in _seen.Keys.Where(n => !_tracks.Any(t => t.ExistingPath != null && Path.GetFileName(t.ExistingPath).Equals(n, StringComparison.OrdinalIgnoreCase))).ToList())
            _seen.Remove(name);
        report.Zdt = true;
        report.Missing.AddRange(_tracks.Where(t => t.IsMissing).Select(t => t.RecordedName));
        RecomputeStereoHalves();
        return report;
    }

    /// <summary>
    /// What comes after PRJDATA.ZDT: PRJINFO.TXT and the deletions. The project is saved by then, so a failure
    /// here is no failed save, but something left for the next one.
    /// </summary>
    private void Finish(R24SaveReport report, IProgress<R24SaveProgress>? progress)
    {
        string audio = Path.Combine(FolderPath, AudioDir);
        try
        {
            WritePrjInfo(audio);
            report.PrjInfo = true;
        }
        catch (Exception ex) { report.Unfinished.Add($"{PrjInfoName}（トラックの一覧）の更新（{ex.Message}）"); }

        // A deleted WAV's audio can live on in one this save has written (or the one before, if it could not delete
        // everything), so that has to be there still, unless it is to be deleted as well.
        // (One noted before under the same name was gone, or we would not have written there: that one counts.)
        foreach (string name in report.Imported.Concat(report.Copied)) _written.TryAdd(name, _seen.GetValueOrDefault(name));
        var needed = _written.Where(w => !_pendingDeletes.ContainsKey(w.Key)).ToList();

        // Deletions the user asked for along with an unassign (housekeeping). They come last: until here
        // the file may still have been the source of an import, and nothing is lost if a step above fails.
        foreach (var (del, mark) in _pendingDeletes.ToList())
        {
            string victim = Path.Combine(audio, del);
            if (TrackUsingFile(del) == null)
            {
                try
                {
                    progress?.Report(new R24SaveProgress($"削除中: {del}", 1.0));
                    bool there = File.Exists(victim); // a save-as does not bring it along
                    // Looked at for each one anew: deleting the others takes time as well.
                    bool written = needed.All(w => FileMark.Still(Path.Combine(audio, w.Key), w.Value));
                    if (!DeleteIfStill(victim, written ? mark : null)) report.Kept.Add(victim);
                    else
                    {
                        if (there) report.Deleted.Add(del);
                        _deletedNames.Add(del);
                        _written.Remove(del);
                    }
                }
                catch (Exception ex)
                {
                    report.Unfinished.Add($"{del} の削除（{ex.Message}）");
                    continue; // still to be deleted
                }
            }
            _pendingDeletes.Remove(del);
        }
        if (_pendingDeletes.Count == 0) _written.Clear();
        foreach (var name in _deletedNames.ToList())
            try
            {
                if (!File.Exists(Path.Combine(audio, name))) RemoveFromHstLists(name);
                _deletedNames.Remove(name);
            }
            catch (Exception ex) { report.Unfinished.Add($"テイクの履歴から、削除済みの {name} を消すこと（{ex.Message}）"); }

        HasPendingFileChanges = report.Unfinished.Count > 0;
        progress?.Report(new R24SaveProgress("完了", 1.0));
    }

    /// <summary>
    /// Delete a WAV if it is still the one the user gave up, or gone already (a save-as does not bring it
    /// along). It gets a name of its own first: nobody else writes to that, so what is checked is what is
    /// deleted. Anything else gets its name back.
    /// </summary>
    private static bool DeleteIfStill(string path, FileMark? mark)
    {
        if (!File.Exists(path)) return true;
        string aside = path + ".removed";
        for (int n = 2; File.Exists(aside); n++) aside = path + ".removed" + n;
        File.Move(path, aside);
        try
        {
            bool still = FileMark.Surely(FileMark.Of(aside), mark);
            if (still) File.Delete(aside);
            else File.Move(aside, path);
            return still;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(aside)) File.Move(aside, path); }
            catch { throw new IOException($"{Path.GetFileName(aside)} という名前で残っています。{ex.Message}", ex); }
            throw;
        }
    }

    /// <summary>The device's default (unity) fader value.</summary>
    public const int DefaultFader = 100;

    /// <summary>
    /// The folder a running <see cref="SaveAs"/> copies from: the aux files (see
    /// <see cref="EnsureAuxFiles"/>) and the take history plus its WAVs (see <see cref="PlanCarryOver"/>).
    /// Null outside a save-as.
    /// </summary>
    private string? _carryOverFrom;

    /// <summary>
    /// After the caller renamed/moved the project folder on disk, re-point the project and every
    /// path inside it at the new location, so a later Save doesn't read from the old one. That includes a
    /// queued import whose source is a file of this project, in AUDIO\ or any other folder of it.
    /// </summary>
    /// <returns>Whether the name inside PRJINFO.TXT is right too. If not, the next save writes it.</returns>
    public bool RenameFolderTo(string newFolder)
    {
        if (!IsSaved) // nothing of it was in the old folder, so no file has moved
        {
            FolderPath = newFolder;
            return true;
        }
        string old = Path.TrimEndingDirectorySeparator(Path.GetFullPath(FolderPath)) + Path.DirectorySeparatorChar;
        string? Moved(string? path) => path != null && Path.GetFullPath(path).StartsWith(old, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(newFolder, Path.GetFullPath(path)[old.Length..]) : path;
        foreach (var t in _tracks) (t.ExistingPath, t.ImportSource) = (Moved(t.ExistingPath), Moved(t.ImportSource));
        FolderPath = newFolder;
        try
        {
            RenameInPrjInfo();
            return true;
        }
        catch
        {
            HasPendingFileChanges = true;
            return false;
        }
    }

    /// <summary>
    /// Put the folder's name into the first line of an existing PRJINFO.TXT. Only that: the track list in it
    /// is that of the last save, and unsaved assignments must not get into it.
    /// </summary>
    private void RenameInPrjInfo()
    {
        const string rest = "]PROJECT INFORMATION\r\n";
        string path = Path.Combine(FolderPath, AudioDir, PrjInfoName);
        if (!File.Exists(path)) return;
        string text = File.ReadAllText(path, Encoding.Latin1); // byte for byte
        int end = text.IndexOf(rest, StringComparison.Ordinal);
        if (text.StartsWith('[') && end > 0 && end < text.IndexOf('\r'))
            WorkFile.WriteBytes(path, Encoding.Latin1.GetBytes($"[{ProjectName}{text[end..]}"), overwrite: true);
    }

    private string ProjectName => Path.GetFileName(Path.TrimEndingDirectorySeparator(FolderPath));

    /// <summary>
    /// Save the project to a NEW folder ("save as"). The user's mental model is a copy under a
    /// different name, so the new folder ends up holding everything the old one did: the current
    /// assignments (imports/repads materialised), the aux files EFXDATA/SMPLSEQ/RHYTHM
    /// (<see cref="EnsureAuxFiles"/>), and the take history with the WAVs it names
    /// (<see cref="PlanCarryOver"/>). Only the project name in PRJINFO.TXT differs — and that is the
    /// one place a project's name appears inside any of its files.
    /// </summary>
    public R24SaveReport SaveAs(string newFolder, IProgress<R24SaveProgress>? progress = null)
    {
        RequireOnDisk(forSaveAs: true); // a PRJDATA changed by the device is fine here: it is not written to
        IDisposable? held = null;
        if (IsSaved && Directory.Exists(FolderPath))
            try { held = LockFolder(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // write-protected: it can still be copied
        using var _ = held;
        // Writing re-points every track at the new folder as it goes. If it fails partway, put the project
        // back where it was: a retry then starts from the complete original, never from a half-made copy.
        string oldFolder = FolderPath;
        byte[]? zdtOnDisk = _zdtOnDisk;
        var restore = RememberTracks();
        bool existed = Directory.Exists(newFolder);

        RefreshImportNames(); // against the old AUDIO\, whose WAVs all come along (see PlanCarryOver)
        using var claim = ClaimNewFolder(newFolder);
        // Never saved: whatever is in the old folder is not ours.
        if (zdtOnDisk != null && Directory.Exists(oldFolder)) _carryOverFrom = oldFolder;
        var (openWavs, openHst) = (_added.ToList(), _hstBefore.ToList()); // see RequireOnDisk
        string? left = openWavs.Count + openHst.Count > 0 && zdtOnDisk != null
            ? "名前を付けて保存は完了しましたが、元のプロジェクトは、途中で失敗した保存を元に戻せていません。\n" + LeftBehind() : null;
        (_carryWavs, _carryHst) = (openWavs, openHst);
        _added.Clear();
        _hstBefore.Clear();

        FolderPath = newFolder;
        _zdtOnDisk = null; // nothing of ours in the new folder yet
        R24SaveReport report;
        try { report = Write(progress); }
        catch
        {
            restore();
            // Only what we made. If something that does not know our lock has saved a project there meanwhile,
            // that includes its take history, which gets its own contents back.
            try { RollBack(); } catch { /* best effort: they are copies */ }
            FolderPath = oldFolder;
            _zdtOnDisk = zdtOnDisk;
            _added.Clear();
            _hstBefore.Clear();
            _madeAudioDir = false;
            foreach (var (wav, made) in openWavs) _added[wav] = made;
            foreach (var (path, content) in openHst) _hstBefore[path] = content;
            claim.Dispose();
            if (!existed) DropFolder(newFolder);
            throw;
        }
        finally
        {
            _carryOverFrom = null;
            (_carryWavs, _carryHst) = ([], []);
        }
        Finish(report, progress);
        report.OriginalWarning = left;
        return report;
    }

    /// <summary>
    /// Take a save-as folder for ourselves: it must be new or empty, and while the returned lock is held no
    /// other window finds it so, or saves there.
    /// </summary>
    private static FolderLock ClaimNewFolder(string folder)
    {
        Exception Taken() => new InvalidOperationException($"保存先に、すでにフォルダまたはファイルがあります。別の名前にしてください。\n{folder}");
        if (File.Exists(folder) || (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())) throw Taken();
        Directory.CreateDirectory(folder);
        var claim = FolderLock.Take(folder);
        if (Directory.EnumerateFileSystemEntries(folder).Count() == 1) return claim;
        claim.Dispose();
        throw Taken();
    }

    // ---- "Save as" carry-over (take history + the takes it names) ----------

    /// <summary>What a "save as" must bring across from the folder the project came from.</summary>
    private sealed class R24CarryOver
    {
        public List<(string Src, string Dest)> History { get; } = new();
        public List<(string Src, string Dest, long Bytes)> Takes { get; } = new();
        public long TakeBytes => Takes.Sum(t => t.Bytes);
    }

    /// <summary>
    /// Plan the carry-over for a save-as. A save only writes HST files for slots that currently hold
    /// an assignment, so on its own it would drop the take history of every empty slot and the other
    /// mono/stereo variant of an assigned one (HST_01 next to HST_S01) — data that lives nowhere but
    /// these files. Hardware 2026-07-31 (06ALONE0 -> 06ALONEY) confirmed an HST list is the TRACK's
    /// take history and that the device moves it with the audio, so losing it would silently discard
    /// the user's past takes. The WAVs those lists name come too: a history entry whose file is gone
    /// is dead weight (<see cref="GetTakes"/> drops it), which would make the copy takeless anyway.
    /// So does every other WAV in AUDIO\: the device and <see cref="GetTakes"/> offer those as takes too.
    /// </summary>
    private R24CarryOver PlanCarryOver(string audioDir)
    {
        var plan = new R24CarryOver();
        string? from = _carryOverFrom;
        if (from == null || !Directory.Exists(from) || PathEquals(from, FolderPath)) return plan;

        foreach (var src in Directory.EnumerateFiles(from, "HST_*.ZDT"))
        {
            string dest = Path.Combine(FolderPath, Path.GetFileName(src));
            if (!File.Exists(dest)) plan.History.Add((src, dest)); // never overwrite history already there
        }

        string fromAudio = Path.Combine(from, AudioDir);
        if (!Directory.Exists(fromAudio)) return plan;
        var wavs = Directory.EnumerateFiles(fromAudio, "*.wav").Where(f => !IsAppleDouble(f)).Select(f => Path.GetFileName(f));
        foreach (var name in HstEntriesIn(from).Concat(wavs).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue; // bare filenames only
            string src = Path.Combine(fromAudio, name);
            string dest = Path.Combine(audioDir, name);
            if (!File.Exists(src) || File.Exists(dest)) continue;
            if (_carryWavs.Any(w => PathEquals(w.Key, src) && FileMark.Alike(FileMark.TryOf(src), w.Value))) continue; // of a failed save
            if (TargetsFile(name)) continue;                       // the save writes this one itself
            if (_pendingDeletes.TryGetValue(name, out var doomed) && FileMark.Surely(FileMark.TryOf(src), doomed)) continue;
            plan.Takes.Add((src, dest, new FileInfo(src).Length));
        }
        return plan;
    }

    /// <summary>Whether some slot will write this AUDIO filename during the save.</summary>
    private bool TargetsFile(string fileName) =>
        _tracks.Any(t => t.Present && string.Equals(TargetNameOf(t), fileName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every filename a folder's HST_*.ZDT files name (its takes), de-duplicated.</summary>
    private static IEnumerable<string> HstEntriesIn(string folder) =>
        Directory.EnumerateFiles(folder, "HST_*.ZDT")
            .SelectMany(p => File.ReadAllText(p, Sjis).Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    // ---- HST files (per-slot filename history; filename = mono/stereo marker) ----

    /// <summary>HST base name for a slot: stereo pair -> "HST_S&lt;odd&gt;", mono -> "HST_&lt;nn&gt;".</summary>
    private static string HstFileName(R24Track tr) =>
        tr.IsStereo ? $"HST_S{tr.Number:D2}.ZDT" : $"HST_{tr.Number:D2}.ZDT";

    private static string HstFileName(int index, bool stereo) =>
        stereo ? $"HST_S{index + 1:D2}.ZDT" : $"HST_{index + 1:D2}.ZDT";

    /// <summary>
    /// Track swaps waiting to be reflected in the HST files, in the order they were made. Kept as a
    /// queue rather than applied immediately because nothing may touch the disk before Save.
    /// </summary>
    private readonly List<(int A, int B, bool Stereo)> _pendingHstSwaps = new();

    /// <summary>
    /// Move each swapped track's take history to its new slot.
    ///
    /// Confirmed on hardware 2026-07-31 (06ALONE0 -> 06ALONEY: three stereo pairs rotated and a mono
    /// track moved 7 -> 8): the R24 carries the whole HST list along with the audio, and the file for
    /// the vacated slot is gone afterwards (HST_07 disappeared, HST_08 appeared with its content). So
    /// the history is a property of the TRACK, not of the slot — which also means an earlier
    /// conclusion here ("no rename needed, the merge is enough") was wrong.
    ///
    /// Only the variant matching the moved audio's type travels: in that sample track 1 is stereo, so
    /// HST_S01 moved while the leftover mono HST_01 stayed exactly where it was.
    ///
    /// A save that fails later on puts both the files and the queue back (see <see cref="RollBack"/>), so a
    /// retry does not swap them a second time.
    /// </summary>
    private void ApplyPendingHstSwaps()
    {
        foreach (var (a, b, stereo) in _pendingHstSwaps)
        {
            string pa = Path.Combine(FolderPath, HstFileName(a, stereo));
            string pb = Path.Combine(FolderPath, HstFileName(b, stereo));
            byte[]? ca = File.Exists(pa) ? File.ReadAllBytes(pa) : null;
            byte[]? cb = File.Exists(pb) ? File.ReadAllBytes(pb) : null;
            PutHst(pa, cb);
            PutHst(pb, ca);
        }
        _pendingHstSwaps.Clear();
    }

    /// <summary>Write (or, for null, delete) a history file during a save, noting its former contents.</summary>
    private void PutHst(string path, byte[]? content)
    {
        byte[]? before = _hstBefore.TryGetValue(path, out var known) ? known.Before
            : File.Exists(path) ? File.ReadAllBytes(path) : null;
        WriteHst(path, content);
        _hstBefore[path] = (before, content);
    }

    /// <summary>Whether a history file holds just this (null: is not there).</summary>
    private static bool IsHst(string path, byte[]? content) =>
        File.Exists(path) ? content != null && File.ReadAllBytes(path).AsSpan().SequenceEqual(content) : content == null;

    /// <summary>All of the new contents or none of them; null deletes the file.</summary>
    private static void WriteHst(string path, byte[]? content)
    {
        if (content == null) { File.Delete(path); return; }
        WorkFile.WriteBytes(path, content, overwrite: true);
    }

    private void WriteHstFor(R24Track tr, string fileName)
    {
        // An HST file is the slot's TAKE HISTORY (newest first). The device only ever appends —
        // it never deletes these, and the mono (HST_NN) / stereo (HST_SNN) variants may coexist
        // (e.g. EASYCOME has both HST_01 and HST_S01 from past use). So MERGE, never overwrite:
        // put the current filename on line 1 and keep the rest of the list intact.
        string path = Path.Combine(FolderPath, HstFileName(tr));
        var lines = new List<string>();
        if (File.Exists(path))
            lines.AddRange(File.ReadAllText(path, Sjis).Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
        if (lines.FirstOrDefault() == fileName) return; // already newest — leave the file untouched
        // Picking an older take SWAPS it with the head rather than pulling it to the front: the device
        // turned [MID, HI, LO] into [LO, HI, MID] when LO was selected (T6_TAKE, hardware 2026-08-01),
        // not [LO, MID, HI]. A name that isn't in the list yet is simply prepended.
        int at = lines.FindIndex(l => string.Equals(l, fileName, StringComparison.OrdinalIgnoreCase));
        if (at >= 0) (lines[0], lines[at]) = (lines[at], lines[0]);
        else lines.Insert(0, fileName);
        PutHst(path, Sjis.GetBytes(string.Concat(lines.Select(l => l + "\r\n"))));
    }

    /// <summary>
    /// Drop a filename from every slot's take history. Only used when the user deletes the actual
    /// WAV — a dangling HST entry is harmless (the device leaves plenty) but pointless once the
    /// audio is gone, and the point of the delete option is housekeeping.
    /// </summary>
    private void RemoveFromHstLists(string fileName)
    {
        foreach (var path in Directory.EnumerateFiles(FolderPath, "HST_*.ZDT"))
        {
            var lines = File.ReadAllText(path, Sjis).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).ToList();
            if (lines.RemoveAll(l => string.Equals(l, fileName, StringComparison.OrdinalIgnoreCase)) == 0) continue;
            WriteHst(path, Sjis.GetBytes(string.Concat(lines.Select(l => l + "\r\n"))));
        }
    }

    /// <summary>
    /// The fader a slot currently sits at (the odd side's value for a stereo pair, which is what the
    /// mixer edits).
    /// </summary>
    public int FaderOf(int index) => Zdt.GetFader(index);

    /// <summary>
    /// Whether a slot's fader is below unity, i.e. quiet enough to matter for a click track. The
    /// device multiplies the click's own volume (0x2704) by the track fader (user, hardware 2026-07-31),
    /// so a click on a pulled-down track can be inaudible no matter how loud the click is set.
    /// </summary>
    public bool IsFaderBelowUnity(int index) => Zdt.GetFader(index) < DefaultFader;

    /// <summary>Raise a slot's fader to unity, both halves for a stereo pair. Never lowers it.</summary>
    public void RaiseFaderToUnity(int index)
    {
        if (Zdt.GetFader(index) < DefaultFader) Zdt.SetFader(index, DefaultFader);
        if (_tracks[index].IsStereo && index + 1 < R24ZdtFile.TrackCount &&
            Zdt.GetFader(index + 1) < DefaultFader)
            Zdt.SetFader(index + 1, DefaultFader);
    }

    /// <summary>The click's own volume (0x2704). The factory default is 50.</summary>
    public int ClickVolume => Zdt.ClickVolume;

    /// <summary>
    /// Whether the click volume is at zero, i.e. silent no matter what the track fader does. No known
    /// sample holds 0 (43 PRJDATA scanned: 50 on 30, 80 on 13), but the device lets it be set and
    /// nothing in our UI shows the value, so an assignment onto a zeroed project would fail silently.
    /// </summary>
    public bool IsClickVolumeSilent => Zdt.ClickVolume == 0;

    /// <summary>
    /// Put the click volume back to the factory default. Acts on 0 only: any other value is the user's
    /// own setting (turning a hot click WAV down to 30-40 is a legitimate thing to do), so we never
    /// touch it. Same shape as <see cref="RaiseFaderToUnity"/> — rescue, never override.
    /// </summary>
    public void RestoreClickVolumeToDefault()
    {
        if (Zdt.ClickVolume == 0) Zdt.ClickVolume = R24ZdtFile.ClickVolumeDefault;
    }

    /// <summary>
    /// Turn the click off and give the designated track back: mode 0 and selector 0, which is exactly
    /// what a factory-reset project holds. Until that sample turned up (2026-07-31) we only knew how
    /// to MOVE the designation, so a released click left the track occupied.
    /// </summary>
    public void ReleaseClick()
    {
        Zdt.ClickMode = R24ZdtFile.ClickModeOff;
        Zdt.ClickTrackValue = R24ZdtFile.ClickTrackNone;
    }

    // ---- Takes -------------------------------------------------------------

    /// <summary>
    /// The takes selectable for a slot: entries of that slot's take history (both the mono
    /// <c>HST_NN</c> and stereo <c>HST_SNN</c> variants — they can coexist) whose WAV still exists in
    /// AUDIO\, newest first. Only same-type takes are offered for an assigned slot (switching
    /// mono↔stereo changes how many slots are occupied — do that with a normal import instead); an
    /// empty slot offers both, and stereo takes only where they'd fit. Files already backing another
    /// slot are excluded (one file per track).
    /// </summary>
    public IReadOnlyList<R24Take> GetTakes(int index)
    {
        ReadUnread();
        var tr = _tracks[index];
        if (tr.IsStereoRightHalf || tr.IsLoop) return Array.Empty<R24Take>();

        string audio = Path.Combine(FolderPath, AudioDir);
        int? want = tr.Present ? (tr.IsStereo ? 2 : 1) : null;      // null = empty slot: both types
        // A LOOP-flagged partner can't be claimed for a stereo pair (AssignTake refuses it), so don't offer it.
        bool stereoFits = tr.IsOddNumber &&
            !_tracks[index + 1].IsAssigned && !_tracks[index + 1].IsLoop;
        string current = TargetNameOf(tr);

        // Read the slot's own history files; put the variant matching the current type first.
        var names = new List<string>();
        foreach (var hst in HstCandidates(tr))
        {
            string path = Path.Combine(FolderPath, hst);
            if (!File.Exists(path)) continue;
            string text;
            try { text = File.ReadAllText(path, Sjis); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; } // in use: only the order is lost
            foreach (var line in text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                if (!names.Contains(line, StringComparer.OrdinalIgnoreCase)) names.Add(line);
        }

        // ...then every other WAV in AUDIO\. The device offers those too, including ones another slot
        // currently holds: T5_COPY's HST_01 listed only BEEP1.WAV, yet the R24 still showed BEEP2.WAV
        // (track 2's) in track 1's take list (hardware 2026-08-01). History only decides the ORDER.
        if (Directory.Exists(audio))
            foreach (var f in Directory.EnumerateFiles(audio, "*.wav").Where(f => !IsAppleDouble(f)).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(f);
                if (!names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
            }

        var takes = new List<R24Take>();
        foreach (var name in names)
        {
            string path = Path.Combine(audio, name);
            if (!File.Exists(path)) continue;                        // dangling history entry
            if (!IsValidWavFileName(name)) continue;                 // the R24 can't hold this name
            WavInfo info;
            try { info = R24Wav.ReadInfo(path); } catch { continue; }
            bool isCurrent = string.Equals(name, current, StringComparison.OrdinalIgnoreCase) && !IsOtherFile(tr, name);
            if (!isCurrent && CheckFormat(index, info) != null) continue;     // AssignTake would refuse it
            if (want.HasValue && info.Channels != want.Value) continue;       // same type only
            if (info.Channels == 2 && !stereoFits && !isCurrent) continue;
            // A WAV another slot currently holds IS offered — the device lists it and hands it over,
            // clearing the old slot (T5_COPY). It is flagged so the UI can say so before doing it.
            var held = isCurrent ? null : TrackHoldingFile(name, index);
            takes.Add(new R24Take(name, path, info, isCurrent) { HeldByTrack = held?.Number });
        }
        return takes;
    }

    private static IEnumerable<string> HstCandidates(R24Track tr)
    {
        string mono = $"HST_{tr.Number:D2}.ZDT";
        string stereo = $"HST_S{tr.Number:D2}.ZDT";
        return tr.IsStereo ? new[] { stereo, mono } : new[] { mono, stereo };
    }

    /// <summary>
    /// Switch a slot to one of its takes — a WAV already sitting in AUDIO\. Nothing is copied; the
    /// assignment (and, at Save, the PRJDATA record + HST order) simply changes.
    /// </summary>
    public void AssignTake(int index, string fileName)
    {
        var tr = _tracks[index];
        ReadUnread();
        RequireEditable(index);
        if (ValidateWavFileName(fileName) is { } nameError)
            throw new InvalidOperationException(
                $"'{fileName}' はR24が扱えないファイル名です。\n{nameError}\n" +
                "取り込み直すと、使える名前を付けて保存できます。");
        string path = Path.Combine(FolderPath, AudioDir, fileName);
        if (!File.Exists(path)) throw new InvalidOperationException($"ファイルが見つかりません: {fileName}");

        // One file per track still holds — but the device resolves a clash by MOVING the file, not by
        // refusing: picking a take that another slot holds hands it over and leaves that slot empty
        // (T5_COPY, hardware 2026-08-01). The caller is expected to have confirmed with the user.
        var used = TrackHoldingFile(fileName, index);
        if (used is { IsLoop: true })
            throw new InvalidOperationException(
                $"'{fileName}' は TRACK {used.Number:D2}（LOOPトラック）で使用中のため移せません。");

        // Every check that can still refuse runs before the other slot is emptied — a refused
        // switch must leave the project exactly as it was.
        var seen = FileMark.Stamp(path);
        var info = R24Wav.ReadInfo(path);
        if (CheckFormat(index, info) is { } formatError) throw new InvalidOperationException(formatError);
        if (info.Channels == 2)
        {
            if (!tr.IsOddNumber)
                throw new InvalidOperationException($"ステレオ(2ch)は奇数トラックにのみ割り当てできます。トラック{tr.Number}は偶数です。");
            var partner = _tracks[index + 1];
            if (partner.IsLoop)
                throw new InvalidOperationException($"ステレオリンク相手のトラック{partner.Number}が「LOOPトラック」に指定されています。");
            if (partner.IsAssigned)
                throw new InvalidOperationException($"ステレオリンク相手のトラック{partner.Number}に既にファイルがあります。先に外してください。");
        }
        else if (tr.IsStereoRightHalf)
        {
            throw new InvalidOperationException($"トラック{tr.Number}は隣の奇数トラックのステレオリンクで占有されています。");
        }

        // The click goes with its WAV, as in a swap.
        bool click = used != null && IsOnClickSlot(used.Index);
        if (used != null) RemoveTrack(used.Index);

        PointAt(tr, path, info, seen);
        HasPendingFileChanges = true;
        RecomputeStereoHalves();
        MarkSlotAssigned(index);
        if (click) PointClickAt(index);
    }

    // ---- PRJINFO.TXT (device-readable track map; device also regenerates it) ----

    private void WritePrjInfo(string audioDir)
    {
        var sb = new StringBuilder();
        sb.Append('[').Append(ProjectName).Append("]PROJECT INFORMATION\r\n\r\n");
        sb.Append("TRACK INFORMATION\r\n");

        // Pair notation follows the STEREO LINK mask (0x6C0), not whether a stereo WAV is assigned:
        // the device writes "TRACK09/10" for an empty pair as long as its link bit is set. Verified
        // against three device-written files — 06ALONEZ (0x0BF7), PRJ011 (0x0008), PRJ010 (0x0000) —
        // where the pairing matches the mask bit for bit, empty slots included.
        for (int i = 0; i < _tracks.Length; i++)
        {
            var tr = _tracks[i];
            bool paired = tr.IsOddNumber && Zdt.GetStereoLinkForTrack(i);
            if (!tr.IsOddNumber && _tracks[i - 1].IsOddNumber && Zdt.GetStereoLinkForTrack(i))
                continue; // right half of a linked pair — printed on the odd line

            string label = paired ? $"TRACK{tr.Number:D2}/{tr.Number + 1:D2}" : $"TRACK{tr.Number:D2}   ";
            string name = tr.RecordedName; // "" when unassigned
            sb.Append('\t').Append(label).Append("\t:").Append(name).Append("\r\n");
        }
        sb.Append('\t').Append("MASTER    ").Append("\t:").Append("\r\n");

        WorkFile.WriteBytes(Path.Combine(audioDir, PrjInfoName), Sjis.GetBytes(sb.ToString()), overwrite: true);
    }

    // ---- aux files (EFXDATA / SMPLSEQ / RHYTHM) ----------------------------

    /// <summary>
    /// Make sure the project folder has the three aux files. Ones already there are left alone —
    /// we never parse them, so the bytes on disk are the truth.
    /// </summary>
    /// <remarks>
    /// A missing file is filled from the SOURCE project first (see <see cref="_carryOverFrom"/>),
    /// and only from the embedded factory template when there is no source — a new project. That
    /// order matters for "save as": the new folder is empty, so template-only would hand the copy
    /// factory effect / sampler / rhythm data and silently discard whatever the user had built on
    /// the device. It hasn't bitten anyone yet because all 6 sampled projects still carry the
    /// factory bytes (docs/ZDT_R24_FORMAT.md), which is exactly why it would have stayed invisible.
    /// </remarks>
    private void EnsureAuxFiles(R24SaveReport report)
    {
        var asm = Assembly.GetExecutingAssembly();
        foreach (var (resource, fileName) in AuxTemplates)
        {
            string dest = Path.Combine(FolderPath, fileName);
            if (File.Exists(dest)) continue;

            string? src = _carryOverFrom == null ? null : Path.Combine(_carryOverFrom, fileName);
            if (src != null && File.Exists(src))
            {
                WorkFile.Write(dest, fs => { using var from = File.OpenRead(src); from.CopyTo(fs); }, overwrite: false, tmp => Adding(dest, tmp));
                report.AuxCopied.Add(fileName);
                continue;
            }

            using var s = asm.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"Embedded template '{resource}' not found.");
            WorkFile.Write(dest, fs => s.CopyTo(fs), overwrite: false, tmp => Adding(dest, tmp));
            report.AuxCreated.Add(fileName);
        }
    }

    // ---- helpers -----------------------------------------------------------

    private static bool PathEquals(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Progress update during <see cref="R24Project.Save"/>. Fraction is 0..1.</summary>
public readonly record struct R24SaveProgress(string Stage, double Fraction);

/// <summary>One dropped WAV and the slot a bulk import would put it on.</summary>
public sealed record R24BulkImportItem(string SourcePath, int TrackIndex, string TargetName, WavInfo Info, bool IsClick)
{
    /// <summary>1-based track number (the odd side for a stereo pair).</summary>
    public int TrackNumber => TrackIndex + 1;
    public bool IsStereo => Info.Channels == 2;

    /// <summary>The file as it was just before <see cref="Info"/> was read: it is shown to the user for a while.</summary>
    internal FileMark? Seen { get; init; }

    /// <summary>Track label like "5" or "23/24".</summary>
    public string TrackLabel => IsStereo ? $"{TrackNumber}/{TrackNumber + 1}" : TrackNumber.ToString();

    /// <summary>True when the file had to be saved under a different name (that name was in use).</summary>
    public bool Renamed => !string.Equals(System.IO.Path.GetFileName(SourcePath), TargetName, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The outcome of <see cref="R24Project.PlanBulkImport"/>: where each dropped WAV would land, or why
/// the whole drop can't be taken. Bulk import is all-or-nothing, so any entry in
/// <see cref="Errors"/> means nothing is applied.
/// </summary>
public sealed class R24BulkImportPlan
{
    public List<R24BulkImportItem> Items { get; } = new();
    public List<string> Errors { get; } = new();

    /// <summary>The dropped files, with those of dropped folders in place of the folder: to plan again for the same ones.</summary>
    public List<string> Files { get; } = new();

    /// <summary>Dropped files that simply aren't WAVs — reported, but they don't block the import.</summary>
    public List<string> Skipped { get; } = new();

    public bool CanApply => Errors.Count == 0 && Items.Count > 0;

    /// <summary>The item that looks like a click track, if any.</summary>
    public R24BulkImportItem? Click => Items.FirstOrDefault(i => i.IsClick);
}

/// <summary>
/// A selectable take for a slot: a WAV that exists in AUDIO\ and appears in that slot's take
/// history. <paramref name="IsCurrent"/> marks the one the slot holds right now.
/// </summary>
public sealed record R24Take(string FileName, string Path, WavInfo Info, bool IsCurrent)
{
    public bool IsStereo => Info.Channels == 2;
    public double Seconds => Info.Seconds;

    /// <summary>
    /// 1-based number of the track that currently holds this WAV, when that is some OTHER slot.
    /// Null in the normal case. Choosing such a take takes the file away from that track and leaves
    /// it unassigned — which is what the device does (T5_COPY, hardware 2026-08-01) — so the UI warns
    /// before doing it.
    /// </summary>
    public int? HeldByTrack { get; init; }
}

/// <summary>
/// Thrown when a WAV's filename is one the R24 cannot hold. Carries the source path so the UI can
/// offer a replacement name instead of just reporting the failure.
/// </summary>
public sealed class R24InvalidWavNameException : InvalidOperationException
{
    public string SourcePath { get; }

    public R24InvalidWavNameException(string sourcePath, string message) : base(message) =>
        SourcePath = sourcePath;
}

/// <summary>Summary of what a <see cref="R24Project.Save"/> did.</summary>
public sealed class R24SaveReport
{
    public List<string> Imported { get; } = new();
    public List<string> Copied { get; } = new();
    public List<string> AuxCreated { get; } = new();
    /// <summary>Aux files carried over from the source project by a "save as" (not factory templates).</summary>
    public List<string> AuxCopied { get; } = new();

    /// <summary>HST_*.ZDT take-history files a save-as brought across from the old folder.</summary>
    public List<string> HistoryCopied { get; } = new();

    /// <summary>Unassigned take WAVs a save-as brought across (the assigned ones are in Copied).</summary>
    public List<string> TakesCopied { get; } = new();

    public List<string> Deleted { get; } = new();

    /// <summary>WAVs assigned to a track but not in AUDIO\. The assignment is kept.</summary>
    public List<string> Missing { get; } = new();

    /// <summary>WAVs (full paths) due for deletion but written anew by something else in the meantime. Left in AUDIO\.</summary>
    public List<string> Kept { get; } = new();

    /// <summary>What could not be done after PRJDATA.ZDT was written, for the user to read. The next save tries again.</summary>
    public List<string> Unfinished { get; } = new();

    /// <summary>After a save-as: what is wrong with the project it was made from, for the user to read. Null if nothing.</summary>
    public string? OriginalWarning { get; set; }

    public bool Zdt { get; set; }
    public bool PrjInfo { get; set; }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Imported.Count > 0) parts.Add($"取込: {Imported.Count}");
        if (Copied.Count > 0) parts.Add($"複製: {Copied.Count}");
        if (Deleted.Count > 0) parts.Add($"削除: {Deleted.Count}");
        if (TakesCopied.Count > 0) parts.Add($"テイク: {TakesCopied.Count}");
        if (HistoryCopied.Count > 0) parts.Add($"履歴: {HistoryCopied.Count}");
        if (AuxCopied.Count > 0) parts.Add($"補助引継: {AuxCopied.Count}");
        if (AuxCreated.Count > 0) parts.Add($"補助: {AuxCreated.Count}");
        if (Missing.Count > 0) parts.Add($"WAVなし: {Missing.Count}");
        if (Unfinished.Count > 0) parts.Add($"未完了: {Unfinished.Count}");
        if (Zdt) parts.Add("ZDT書込");
        if (PrjInfo) parts.Add("PRJINFO");
        return parts.Count == 0 ? "変更なし" : string.Join(" / ", parts);
    }
}
