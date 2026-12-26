using ZDT.Shared;

namespace L12.Core;

/// <summary>One of the 10 L-12 track slots (mono 1-8, stereo 9/10, stereo 11/12).</summary>
public sealed class L12Track
{
    public required int Slot { get; init; }          // 0..9
    public required string Label { get; init; }      // "1".."8","9/10","11/12"
    public required string FileName { get; init; }   // TRACK01.WAV ...
    public required bool Stereo { get; init; }
    public int Channels => Stereo ? 2 : 1;

    /// <summary>Full path to the track file that already exists in the project folder, if any.</summary>
    public string? ExistingPath { get; set; }

    /// <summary>External WAV queued to be imported into this slot on the next Save.</summary>
    public string? ImportSource { get; set; }

    /// <summary>Format of whichever source applies (existing or pending import).</summary>
    public WavInfo? Info { get; set; }

    public bool Present => ImportSource != null || ExistingPath != null;

    /// <summary>
    /// The user removed the file this slot held; Save deletes it if the slot is still empty then. An empty
    /// slot without this may still have a file on disk, one put there after the project was opened, and
    /// that one is not ours to delete.
    /// </summary>
    internal bool DeleteOnSave { get; set; }

    /// <summary>
    /// The slot's own file and play state from before the user removed it or queued another file, so that
    /// dropping the file back undoes that. Null when there is nothing to go back to.
    /// </summary>
    internal (WavInfo? Info, int State)? Before { get; set; }

    /// <summary>Set when the queued import is the file found under the slot's own name, which it will replace.</summary>
    internal bool OwnFile { get; set; }

    /// <summary>
    /// The slot's own file as it was when the user removed it or queued another over it. Save deletes that
    /// file and no other: one written anew under the same name since then is kept.
    /// </summary>
    internal FileMark? Doomed { get; set; }

    /// <summary>
    /// <see cref="ExistingPath"/> as it was when the user was last shown it (length and time only, unless we wrote
    /// it ourselves). The same is also what tells this project from another one.
    /// </summary>
    internal FileMark? Seen { get; set; }

    /// <summary>
    /// The track's file as a save wrote it that could not do all its deletions: a deleted track's audio can live
    /// on in it, so the next save looks at it before it deletes that one. Null when nothing is left to delete.
    /// </summary>
    internal FileMark? Written { get; set; }
}

/// <summary>
/// A ZOOM L-12 project folder = one <c>PRJDATA.ZDT</c> plus the TRACKnn.WAV files that are present.
/// Track presence is mirrored into the ZDT play-state field (0xA7C+slot*4 = 2 present / 0 absent).
/// </summary>
public sealed class L12Project
{
    public const string ZdtName = "PRJDATA.ZDT";

    public string FolderPath { get; private set; }
    public ZdtFile Zdt { get; }
    public IReadOnlyList<L12Track> Tracks => _tracks;

    private readonly L12Track[] _tracks;

    private L12Project(string folderPath, ZdtFile zdt)
    {
        FolderPath = folderPath;
        Zdt = zdt;
        _tracks = BuildSlots();
    }

    private static L12Track[] BuildSlots()
    {
        var t = new L12Track[ZdtFile.TrackCount];
        for (int i = 0; i < 8; i++)
            t[i] = new L12Track { Slot = i, Label = (i + 1).ToString(), FileName = $"TRACK0{i + 1}.WAV", Stereo = false };
        t[8] = new L12Track { Slot = 8, Label = "9/10", FileName = "TRACK09_10.WAV", Stereo = true };
        t[9] = new L12Track { Slot = 9, Label = "11/12", FileName = "TRACK11_12.WAV", Stereo = true };
        return t;
    }

    // ---- Load / create -----------------------------------------------------

    public static L12Project Load(string folderPath)
    {
        string zdtPath = Path.Combine(folderPath, ZdtName);
        if (!File.Exists(zdtPath))
            throw new FileNotFoundException($"{ZdtName} not found in project folder.", zdtPath);

        FolderLock.Check(folderPath); // half written until that save is through
        var proj = LoadUnlocked(folderPath);
        FolderLock.Check(folderPath); // one that began meanwhile
        return proj;
    }

    private static L12Project LoadUnlocked(string folderPath)
    {
        var proj = new L12Project(folderPath, ZdtFile.Load(Path.Combine(folderPath, ZdtName)));
        proj._zdtOnDisk = proj.Zdt.ToBytes();
        proj._born = Born(folderPath);
        foreach (var tr in proj._tracks)
        {
            string p = Path.Combine(folderPath, tr.FileName);
            if (File.Exists(p))
            {
                tr.ExistingPath = p;
                tr.Seen = FileMark.Stamp(p);
                try { tr.Info = L12Wav.ReadInfo(p); } catch { /* leave Info null on parse issue */ }
            }
        }
        return proj;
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

    private sealed class Unlocker(L12Project project) : IDisposable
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
        bool takesFromFolder = _tracks.Any(t => t.ExistingPath != null || (t.ImportSource != null && IsUnder(t.ImportSource, FolderPath)));
        if (same == null && (forRename || (forSaveAs && takesFromFolder)))
            throw new InvalidOperationException(
                $"{ZdtName} が書き換えられていて、開いたときと同じプロジェクトかどうかを確かめられません。何も変更していません。\n{FolderPath}\n\n" +
                "プロジェクトを開き直してください。");
        if (same == false && !(forSaveAs && !takesFromFolder)) // a save-as that takes nothing from there is a way out
            throw new InvalidOperationException(
                $"同じ場所に、別のプロジェクトがあるようです。何も変更していません。\n{FolderPath}\n\n" +
                "SDカードを差し替えた場合は、元のカードを挿してからもう一度お試しください。\n" +
                "いま挿しているカードのプロジェクトを使うとき（本体で全トラックを録音し直したときも）は、開き直してください。");
        try { FinishRollBack(); }
        catch when (forSaveAs) { } // it is the way out when this folder cannot be put right
    }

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
        var known = _tracks.Where(t => (t.ExistingPath != null || t.DeleteOnSave) && t.Seen != null).ToList();
        bool sameFolder = IsSameFolder;
        if (!sameFolder && ChangedOnDisk(FolderPath, _zdtOnDisk)) return false;
        // Removed tracks a swap has moved out of the way.
        var same = known.Select(IsOurs).Concat(_stashes.Where(s => s.Mark != null).Select(s => FileMark.Still(s.Path, s.Mark))).ToList();
        if (same.Count > 0) return sameFolder ? same.Contains(true) : !same.Contains(false);
        // We know of no audio: one that has some is another one.
        return !sameFolder && _tracks.Any(t => File.Exists(Path.Combine(FolderPath, t.FileName))) ? false : null;

        bool IsOurs(L12Track t) =>
            // A failed save may have padded it.
            _rollback.Any(s => s.Padded != null && PathEquals(s.From, PathOf(t)) && FileMark.Ours(FileMark.TryOf(s.From), s.Made)) ||
            FileMark.Still(WhereIsNow(PathOf(t)), t.Seen);

        // A removed track's file is there until the save.
        string PathOf(L12Track t) => t.ExistingPath ?? Path.Combine(FolderPath, t.FileName);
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
                _tracks.Any(t => t.ExistingPath != null ? !IsAsSeen(t) : File.Exists(Path.Combine(FolderPath, t.FileName))));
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
                "この画面の内容を残すには、「名前を付けて保存」で別のプロジェクトにしてください。" +
                (_unsavedMoves.Count == 0 ? "" :
                    "\n\n未保存のトラックの入れ替えで、音声ファイルの名前はもう変わっています。\n" +
                    "元の名前への戻し方は、開き直すときか、「名前を付けて保存」のあとでお知らせします。"));
    }

    private int[] PresentBitDepths =>
        _tracks.Where(t => t.Present && t.Info != null).Select(t => t.Info!.BitsPerSample).Distinct().ToArray();

    /// <summary>True when the project's tracks are not all the same bit depth (which is allowed).</summary>
    public bool HasMixedBitDepth => PresentBitDepths.Length > 1;

    /// <summary>
    /// The project's bit depth, or null when it has no audio yet OR its tracks disagree (16/24 may be
    /// mixed — see ImportTrack). Display code should handle null via <see cref="HasMixedBitDepth"/>.
    /// </summary>
    public int? BitDepth => PresentBitDepths.Length == 1 ? PresentBitDepths[0] : null;

    /// <summary>True when a track import/removal is queued but not yet written to disk.</summary>
    public bool HasPendingFileChanges { get; private set; }

    /// <summary>Create an in-memory project (not yet written) from the embedded empty template.</summary>
    public static L12Project CreateNew(string folderPath, int sampleRateHz = 44100)
    {
        // The template is a new project made on a factory-reset L-12, so its values are the device defaults.
        _ = SampleRateToFlag(sampleRateHz); // throws for one the L-12 does not have
        var zdt = ZdtFile.CreateNew();
        zdt.SampleRate = ZdtFile.SampleRateFlag(sampleRateHz);
        return new L12Project(folderPath, zdt);
    }

    /// <summary>True if this folder sits directly inside an L-12 bank folder (FOLDER01..FOLDER10).</summary>
    public static bool IsUnderFolderBank(string folderPath)
    {
        var parent = Directory.GetParent(Path.GetFullPath(folderPath))?.Name;
        return parent != null && System.Text.RegularExpressions.Regex.IsMatch(parent, @"^FOLDER(0[1-9]|10)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    /// <summary>A default timestamp-style folder name (YYMMDD_HHMMSS), matching L-12 convention.</summary>
    public static string SuggestFolderName(DateTime when) => when.ToString("yyMMdd_HHmmss");

    /// <summary>Characters the L-12 accepts in project folder / channel names (plus leading space).</summary>
    public const string ValidNameChars =
        " !#$%&'()+,-0123456789;=@ABCDEFGHIJKLMNOPQRSTUVWXYZ[]^_`abcdefghijklmnopqrstuvwxyz{~}";

    public const int MaxFolderNameLength = 13;

    /// <summary>Validate a project folder name against L-12 rules. Returns null if OK, else an error message.</summary>
    public static string? ValidateFolderName(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return "フォルダ名を入力してください。";
        if (name.Length > MaxFolderNameLength)
            return $"{MaxFolderNameLength}文字以内にしてください（現在 {name.Length} 文字）。";
        // Windows drops a trailing space from a folder name without saying so, so the folder we create
        // ("Jumpin' Jack") stops matching the path we then write tracks into ("Jumpin' Jack \TRACK01.WAV")
        // and the save dies on "Could not find a part of the path". A leading space is kept by Windows
        // and the L-12 accepts one, so only the trailing side is refused here.
        if (name.Length != name.TrimEnd().Length)
            return "末尾にスペースは使えません（Windowsがフォルダ名から削除してしまうため）。";
        foreach (char c in name)
            if (ValidNameChars.IndexOf(c) < 0)
                return $"使用できない文字が含まれています: '{c}'";
        return null;
    }

    // ---- Editing -----------------------------------------------------------

    public L12Track TrackAt(int slot) => _tracks[slot];

    /// <summary>Queue an external WAV to be imported into the given slot. Validates channel count and format.</summary>
    public void ImportTrack(int slot, string wavPath)
    {
        var tr = _tracks[slot];
        if (_rollback.Count > 0 && IsInFolder(wavPath, FolderPath))
        {
            // What is under that name may be the work of a failed save, to be taken back by the next one.
            var chosen = FileMark.TryOf(wavPath);
            FinishRollBack();
            if (!FileMark.Alike(FileMark.TryOf(wavPath), chosen))
                throw new InvalidOperationException(
                    $"途中で失敗した保存を元に戻したため、選んだファイルの中身が変わりました。\n{wavPath}\n\nもう一度、取り込む WAV を選んでください。");
        }
        var seen = FileMark.Stamp(wavPath); // before it is read: one written anew in between is not the one shown
        var info = L12Wav.ReadInfo(wavPath);
        if (CheckFormat(tr, wavPath, info) is { } formatError) throw new InvalidOperationException(formatError);

        // The slot's own file, still on disk after 削除 or another import was queued: take the track back
        // as it was, play state and all. Unless the file was written anew in the meantime.
        bool ownFile = PathEquals(wavPath, Path.Combine(FolderPath, tr.FileName));
        bool takeBack = ownFile && (tr.DeleteOnSave || (tr.ExistingPath != null && tr.ImportSource != null)) &&
            tr.Before is { } b && b.Info == info;
        // The track the slot already shows, dropped on it: nothing to import if the device wrote it. Anything
        // else put there under the slot's name (a DAW export copied in) is an import like any other.
        bool alreadyThere = ownFile && tr.ExistingPath != null && tr.ImportSource == null &&
            info.DataOffset == L12Wav.ZoomDataOffset;
        if (takeBack || alreadyThere)
        {
            if (takeBack) Zdt.SetPlayState(slot, tr.Before!.Value.State); // a failed save may have changed it
            else if (Zdt.GetPlayState(slot) == ZdtFile.StatusOff) Zdt.SetPlayState(slot, ZdtFile.StatusPlay);
            tr.ImportSource = null;
            tr.OwnFile = false;
            tr.Doomed = null;
            tr.ExistingPath = wavPath;
            tr.Seen = seen;
            tr.Info = info;
            tr.DeleteOnSave = false;
            HasPendingFileChanges = true;
            return;
        }

        // Bit depth is deliberately NOT required to match the rest of the project. 16 and 24 bit may
        // sit side by side: the depth lives in each WAV's own fmt chunk, nothing in the ZDT records a
        // project-wide value, and R24 cards written by the device do carry mixed-depth projects
        // (docs/ZDT_R24_FORMAT.md). Rejecting a mismatch was our own invention, not the device's rule.
        // Sample rate is different — that one really must match, and is enforced above.

        if (ownFile) (tr.Before, tr.Doomed) = (null, DoomedBy(wavPath, info, seen));
        else
        {
            // Chosen before, but never the slot's track: another file on the slot is no order to delete it.
            if (tr.ExistingPath == null && !tr.DeleteOnSave) tr.Doomed = null;
            RememberBefore(tr);
        }
        tr.ImportSource = wavPath;
        tr.OwnFile = ownFile;
        tr.Info = info;
        HasPendingFileChanges = true;
    }

    /// <summary>Note what the slot holds, if that is a file of its own, before it is removed or replaced.</summary>
    private void RememberBefore(L12Track tr)
    {
        if (tr.ExistingPath == null || tr.ImportSource != null) return;
        tr.Before = (tr.Info, Zdt.GetPlayState(tr.Slot));
        // Not one written anew since we read it: the user has not seen that, so it is not given up.
        var mark = FileMark.TryOf(tr.ExistingPath); // before it is compared
        tr.Doomed = IsAsSeen(tr) ? mark : null;
    }

    /// <summary>The mark to delete a slot's own file by once it is imported: none if it may hold more than what is taken over.</summary>
    /// <param name="seen">Taken before <paramref name="info"/> was read.</param>
    private static FileMark? DoomedBy(string path, WavInfo info, FileMark? seen)
    {
        var mark = info.Uncounted ? null : FileMark.TryOf(path);
        return FileMark.Still(path, seen) ? mark : null;
    }

    private static bool IsAsSeen(L12Track tr) => tr.Seen == null || FileMark.Still(tr.ExistingPath!, tr.Seen);

    /// <summary>
    /// Take over what the slot's file is now, unless it does not fit the slot: that has to be found again by
    /// every save until it is put right, so it must not become what the next one compares with.
    /// </summary>
    /// <param name="shown">Given if the user gets to see it: only then may a later delete mean this file. Taken before
    /// <paramref name="info"/> was read.</param>
    /// <returns>Why it does not fit, or null.</returns>
    private string? Adopt(L12Track tr, WavInfo info, FileMark? shown = null)
    {
        if (info.Cut && tr.Info?.Cut == false && Usable(tr) != null)
            return $"{tr.ExistingPath}\n\nファイルが途中で切れています。書き出しの途中か、壊れている可能性があります。確かめてから、もう一度やり直してください。" +
                "このまま使う場合は、このファイルを同じトラックに取り込み直してください。";
        if (((info.Channels, info.SampleRate, info.BitsPerSample) != (tr.Info?.Channels, tr.Info?.SampleRate, tr.Info?.BitsPerSample) ||
                (info.FrameCount == 0 && tr.Info?.FrameCount > 0)) &&
            CheckFormat(tr, tr.ExistingPath!, info) is { } error) return error;
        tr.Info = info;
        if (shown != null) tr.Seen = shown;
        return null;
    }

    /// <summary>Whether this is the very file the user removed from the slot, or replaced.</summary>
    private static bool IsDoomed(L12Track tr, string path) => FileMark.Surely(FileMark.TryOf(path), tr.Doomed);

    /// <summary>The project's rate: that of its flag, or the one the next save sets it to by the tracks.</summary>
    public int SampleRateHz => RateExcluding(null);

    /// <summary>The L-12 disables EQ and FX at 96 kHz (only pan remains usable).</summary>
    public bool EqFxAvailable => SampleRateHz != 96000;

    /// <summary>
    /// The rate a WAV for this slot must have: the project's, unless the other tracks all say otherwise. The save
    /// sets the project's by them then.
    /// </summary>
    private int RateExcluding(L12Track? tr)
    {
        var rates = _tracks.Where(t => t != tr && t.Present).Select(Usable).OfType<WavInfo>().Select(i => i.SampleRate).ToList();
        return rates.Count == 0 || rates.Contains(Zdt.SampleRateHz) ? Zdt.SampleRateHz : rates[0];
    }

    /// <summary>Why this WAV cannot go on the slot, or null if it can.</summary>
    private string? CheckFormat(L12Track tr, string wavPath, WavInfo info)
    {
        if (info.Channels != tr.Channels)
            return $"トラック {tr.Label} は {tr.Channels}ch ですが、'{Path.GetFileName(wavPath)}' は {info.Channels}ch です。" +
                   (tr.Stereo ? "\n（9/10・11/12 はステレオ=2ch のWAVが必要です）" : "\n（1〜8 はモノ=1ch のWAVが必要です）");

        if (info.BitsPerSample is not (16 or 24))
            return $"対応していないビット長です（{info.BitsPerSample}bit）。16 または 24 bit が必要です。";

        // Sample rate must match the project's rate — we do not resample.
        int projectRate = RateExcluding(tr);
        // The only track: by the rate shown, too, which is its own (see SampleRateHz).
        bool alone = !_tracks.Any(t => t != tr && t.Present && Usable(t) != null);
        if (info.SampleRate != projectRate && !(alone && info.SampleRate == SampleRateHz))
            return $"サンプルレートが一致しません。\nプロジェクト = {Khz(projectRate)}、取り込むファイル = {Khz(info.SampleRate)}。\n" +
                   "サンプルレート変換は未対応です。プロジェクトの設定に合わせたWAVをご用意ください。";

        if (info.FrameCount == 0) return $"'{Path.GetFileName(wavPath)}' には音声データがありません。";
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
            var seen = FileMark.Stamp(tr.ImportSource);
            try { info = L12Wav.ReadInfo(tr.ImportSource); }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"トラック {tr.Label} に取り込む WAV を読めません。何も保存していません。\n{tr.ImportSource}\n\n{ex.Message}", ex);
            }
            if (tr.OwnFile) tr.Doomed = DoomedBy(tr.ImportSource, info, seen); // exported again since: imported as it is now
            if (info == tr.Info) continue;
            if (info.Uncounted || info.Cut) // as shown when it was queued, that was the user's choice; not any more
                throw new InvalidOperationException(
                    $"トラック {tr.Label} に取り込む WAV が、取り込み予定にしたあとで変わり、ヘッダの長さと中身が合っていません。何も保存していません。\n{tr.ImportSource}\n\n" +
                    "書き出しの途中か、ファイルが壊れている可能性があります。確かめてから、もう一度取り込んでください。");
            if (CheckFormat(tr, tr.ImportSource, info) is { } error)
                throw new InvalidOperationException(
                    $"トラック {tr.Label} に取り込む WAV が、取り込み予定にしたあとで変わっています。何も保存していません。\n{tr.ImportSource}\n\n{error}");
            tr.Info = info;
        }
    }

    /// <summary>
    /// The same for the tracks already in the folder: one rewritten since the project was opened (edited in
    /// a DAW) would otherwise be padded by its old length, which cuts off what was added to it.
    /// </summary>
    private void RefreshExistingTracks()
    {
        foreach (var tr in _tracks)
        {
            if (tr.ImportSource != null || tr.ExistingPath == null) continue;
            if (!File.Exists(tr.ExistingPath))
                throw new InvalidOperationException(
                    $"トラック {tr.Label} の {tr.FileName} が、移動または削除されています。何も保存していません。\n{tr.ExistingPath}\n\n" +
                    "WAV を元に戻すか、このトラックを削除してから、もう一度保存してください。");
            WavInfo info;
            var seen = FileMark.Stamp(tr.ExistingPath);
            try { info = L12Wav.ReadInfo(tr.ExistingPath); }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                tr.Info = null; // no longer a WAV we can parse: carried as it is, like one that never was
                continue;
            }
            catch when (IsAsSeen(tr)) { continue; } // in use: a save that has to read it fails on that
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"トラック {tr.Label} の {tr.FileName} が、プロジェクトを開いたあとで書き換えられていて、いまは読めません。何も保存していません。\n{tr.ExistingPath}\n\n" +
                    $"ほかのソフトが開いている場合は、閉じてから保存してください。\n\n{ex.Message}", ex);
            }

            if (info == tr.Info) continue;
            if (tr.Info == null && IsAsSeen(tr)) // was in use when the project was opened
            {
                // One that never went with the project is carried as it is, but nothing may be added to such a mix.
                if (_tracks.Any(t => t.ImportSource != null) && info.SampleRate != RateExcluding(tr) && CheckFormat(tr, tr.ExistingPath, info) is { } misfit)
                    throw new InvalidOperationException(
                        $"トラック {tr.Label} の {tr.FileName} は、前に読めなかったため確かめていませんでしたが、取り込む WAV と合いません。何も保存していません。\n\n{misfit}");
                tr.Info = info;
                continue;
            }
            if (Adopt(tr, info, seen) is { } error)
                throw new InvalidOperationException(
                    $"トラック {tr.Label} の {tr.FileName} が、プロジェクトを開いたあとで変わっています。何も保存していません。\n\n{error}");
        }
    }

    /// <summary>
    /// A track's file that another track imports, though its header does not tell of all that is in it: only a part
    /// arrives there, so the file itself is kept, even if its own track was removed or got another one.
    /// </summary>
    private void KeepPartlyImported()
    {
        foreach (var source in _tracks.Where(t => t.ImportSource != null && t.Info?.Uncounted == true).Select(t => t.ImportSource!))
        {
            foreach (var t in _tracks)
                if (PathEquals(source, Path.Combine(FolderPath, t.FileName))) t.Doomed = null;
            if (!IsInFolder(source, FolderPath) || _stashes.RemoveAll(s => PathEquals(s.Path, source)) == 0) continue;
            _putAside.Add((source, source));
        }
    }

    private static string Khz(int hz) => $"{hz / 1000.0:0.#}kHz";

    /// <summary>
    /// Swap two tracks (same type only): swaps the WAV files on disk (fixed slot filenames, so a
    /// temp-rename dance) AND the ZDT channel settings, so the mix follows the audio. Applies the
    /// file moves immediately; the ZDT change is persisted on the next Save.
    /// </summary>
    public void SwapTracks(int a, int b)
    {
        if (a == b) return;
        var ta = _tracks[a];
        var tb = _tracks[b];
        if (ta.Stereo != tb.Stereo)
            throw new InvalidOperationException("モノとステレオのトラックは入れ替えできません（同じ種類同士のみ）。");
        if (ta.ImportSource != null || tb.ImportSource != null)
            throw new InvalidOperationException("取り込み予定のトラックがあります。先に保存してから入れ替えてください。");
        RequireUnchangedOnDisk(); // the files move now, and the settings that go with them could not be saved
        using var _ = Directory.Exists(FolderPath) ? LockFolder() : null; // a new project has no folder yet
        RequireZdtUnchanged(); // by another window, before we had the lock
        foreach (var t in new[] { ta, tb })
        {
            if (t.ExistingPath == null) continue;
            string? error = null;
            if (!File.Exists(t.ExistingPath)) error = "移動または削除されています。WAV を元に戻すか、このトラックを削除してください。";
            else
                try { if (t.Info != null && L12Wav.ReadInfo(t.ExistingPath) is var now && now != t.Info) error = Adopt(t, now); } // it is, once swapped
                catch { /* carried as it is, like any WAV we cannot read */ }
            if (error != null)
                throw new InvalidOperationException(
                    $"トラック {t.Label} の {t.FileName} が、プロジェクトを開いたあとで変わっています。入れ替えていません。\n\n{error}");
        }

        string pa = Path.Combine(FolderPath, ta.FileName);
        string pb = Path.Combine(FolderPath, tb.FileName);

        // A slot that is logically empty (e.g. a pending removal) may still have its WAV on disk,
        // because deletions are deferred to Save. Move that stale file aside so a swap/move onto the
        // freed slot doesn't "revive" the removed track — yet no audio is actually destroyed until
        // Save, which deletes the stashes made in this session (and only those). A file the user did not
        // remove (it appeared after the project was opened) is moved aside too, but never deleted.
        string? stashA = !ta.Present && File.Exists(pa) ? FreeStashName(pa) : null;
        string? stashB = !tb.Present && File.Exists(pb) ? FreeStashName(pb) : null;
        bool ea = stashA == null && File.Exists(pa), eb = stashB == null && File.Exists(pb);

        var moves = new List<(string From, string To)>();
        if (stashA != null) moves.Add((pa, stashA));
        if (stashB != null) moves.Add((pb, stashB));
        if (ea && eb)
        {
            string tmp = FreeName(pa + ".swap");
            moves.AddRange(new[] { (pa, tmp), (pb, pa), (tmp, pb) });
        }
        else if (ea) moves.Add((pa, pb));
        else if (eb) moves.Add((pb, pa));
        var moved = new Dictionary<string, FileMark?>(_moved, StringComparer.OrdinalIgnoreCase);
        foreach (var (from, to) in moves) moved[to] = moved.Remove(from, out var known) ? known : FileMark.TryOf(from);
        MoveAll(moves);
        _unsavedMoves.AddRange(moves);
        _moved = moved;

        if (stashA != null && ta.DeleteOnSave && IsDoomed(ta, stashA)) _stashes.Add((stashA, ta.Doomed));
        if (stashB != null && tb.DeleteOnSave && IsDoomed(tb, stashB)) _stashes.Add((stashB, tb.Doomed));
        if (stashA != null && !_stashes.Any(s => s.Path == stashA)) _putAside.Add((stashA, pa));
        if (stashB != null && !_stashes.Any(s => s.Path == stashB)) _putAside.Add((stashB, pb));
        ta.DeleteOnSave = tb.DeleteOnSave = false; // the removed file is no longer under the slot's name
        ta.Doomed = tb.Doomed = null;
        (ta.Written, tb.Written) = (tb.Written, ta.Written);

        // An import queued on a third track may read from one of the files that just moved.
        foreach (var t in _tracks)
        {
            if (t.ImportSource == null) continue;
            if (PathEquals(t.ImportSource, pa)) t.ImportSource = stashA ?? pb;
            else if (PathEquals(t.ImportSource, pb)) t.ImportSource = stashB ?? pa;
        }

        Zdt.SwapChannels(a, b);

        RefreshFromDisk(ta, pa);
        RefreshFromDisk(tb, pb);
        HasPendingFileChanges = true;
    }

    /// <summary>
    /// Suffix for a removed track's file stashed aside by a swap. Not ".BAK" (used up to 1.1.2): the
    /// 1.1.1 CLI used ".bak" for its pre-edit originals, and Windows cannot tell the two apart.
    /// </summary>
    public const string StashSuffix = ".removed";

    /// <summary>
    /// Stashes made since this project was opened. Only these are deleted by Save: one left behind by a
    /// session whose changes were discarded holds audio whose removal was never confirmed. Each with the file
    /// it was, as one written anew under that name since is not what the user removed.
    /// </summary>
    private readonly List<(string Path, FileMark? Mark)> _stashes = new();

    /// <summary>
    /// Files a swap has moved out of the way that the user did not know about (put there after the project was
    /// opened), and where they were. Reported by the save.
    /// </summary>
    private readonly List<(string Path, string Was)> _putAside = new();

    /// <summary>
    /// Renames done by swaps whose mixer settings are not in PRJDATA.ZDT yet, in order. A save-as undoes
    /// them, because it leaves the original's PRJDATA as it was, and so does closing without saving.
    /// </summary>
    private readonly List<(string From, string To)> _unsavedMoves = new();

    /// <summary>The files those renames have moved, by the names they have now: one written anew since is not to be moved back.</summary>
    private Dictionary<string, FileMark?> _moved = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The renames that take the folder back to before the unsaved swaps.</summary>
    private List<(string From, string To)> UndoSwaps() =>
        _unsavedMoves.AsEnumerable().Reverse().Select(m => (m.To, m.From)).ToList();

    /// <summary>
    /// Undo the unsaved swaps in the project's folder. Returns what the user has to know when that is not
    /// possible, starting with <paramref name="lead"/>; null when all is well.
    /// </summary>
    private static string? UndoSwapsIn(string folder, byte[]? zdtOnDisk, List<(string From, string To)> undo,
        Dictionary<string, FileMark?> moved, string lead)
    {
        if (undo.Count == 0) return null;
        try
        {
            // A take recorded on the device since then is in the file names as they are now.
            if (ChangedOnDisk(folder, zdtOnDisk))
                throw new InvalidOperationException("入れ替えのあとで、本体などによって書き換えられています。" +
                    "そのあとで録音したトラックがあれば、名前を変える前に中身を確かめてください。");
            var changed = moved.Where(m => !FileMark.Alike(FileMark.TryOf(m.Key), m.Value)).Select(m => Path.GetFileName(m.Key)).ToList();
            if (changed.Count > 0)
                throw new InvalidOperationException($"入れ替えのあとで、ほかのソフトなどが {string.Join("、", changed)} を書き換えたか、消しています。" +
                    "名前を変える前に中身を確かめてください。");
            MoveAll(undo);
            return null;
        }
        catch (Exception ex)
        {
            return $"{lead}音声とミキサー設定が食い違っています。\n{folder}\n\n" +
                "エクスプローラーで次の順にファイル名を変えると、元に戻ります。\n" +
                Steps(undo) +
                $"\n\n{ex.Message}";
        }
    }

    /// <summary>
    /// Call before letting go of a project without saving it: undoes the swaps made since the last save,
    /// which have already moved the files. Returns a message for the user when it cannot, else null. The
    /// project must not be used afterwards.
    /// </summary>
    public string? Discard()
    {
        string? files = DiscardFiles(), stranded = TellStranded();
        return files != null && stranded != null ? files + "\n\n" + stranded : files ?? stranded;
    }

    private string? DiscardFiles()
    {
        var undo = UndoSwaps();
        if (undo.Count == 0 && _rollback.Count == 0) return null;

        const string failed = "変更を破棄しましたが、音声ファイルを元の名前に戻せませんでした。\n";
        try
        {
            if (IsAnotherProject())
                return failed + $"同じ場所に、別のプロジェクトがあるようです。\n{FolderPath}\n\n" +
                    "いまあるプロジェクトは、そのままで問題ありません。SDカードを差し替えた場合は、元のカードを挿してから、" +
                    "エクスプローラーで次の順に操作すると元に戻ります。\n" + string.Join("\n", RollBackSteps().Append(Steps(undo)));
            using var _ = LockFolder();
            FinishRollBack();
            return UndoSwapsIn(FolderPath, _zdtOnDisk, undo, _moved,
                "変更を破棄しましたが、保存していないトラックの入れ替えを元に戻せませんでした。\nこのプロジェクトは、");
        }
        catch (InvalidOperationException ex) // written by the device since: only it knows whose the files are
        {
            return ex.Message + (undo.Count == 0 ? "" :
                "\n\n保存していないトラックの入れ替えも残っています。中身を確かめてから、次の順にファイル名を変えると元に戻ります。\n" + Steps(undo));
        }
        catch (Exception ex)
        {
            return failed + $"{FolderPath}\n\nエクスプローラーで次の順に操作すると、元に戻ります。\n" +
                string.Join("\n", RollBackSteps().Append(Steps(undo))) + $"\n\n{(ex.InnerException ?? ex).Message}";
        }
    }

    /// <summary>
    /// How to take back one thing a save has done to the audio files: move From back to To, delete it (To is
    /// null: the save made it), or take the silence off its end (Padded). Made is the save's own version of
    /// From, to tell it from one something else has put there since.
    /// </summary>
    private sealed record Step(string From, string? To, FileMark Made, (byte[] Header, long Length, DateTime Written)? Padded = null)
    {
        public string Text => Padded != null ? $"{Path.GetFileName(From)} は、末尾に無音が付いているだけなので、そのままで問題ありません"
            // Not to be deleted unseen: when we could not look at it, it may be a recording of something else by now.
            : To == null && !From.EndsWith(".WAV", StringComparison.OrdinalIgnoreCase) ? $"{Path.GetFileName(From)} があっても、そのまま残す"
            : To == null ? $"{Path.GetFileName(From)} があれば、{Path.GetFileName(FreeName(From + ".import"))} に名前を変える（保存しようとしていた音声ですが、" +
                "ほかのソフトが書き換えている可能性があります。中身を確かめるまで削除しないでください）"
            : $"{Path.GetFileName(From)} → {Path.GetFileName(To)}";
    }

    /// <summary>In the order done. Empty again once PRJDATA.ZDT is written, or everything has been taken back.</summary>
    private readonly List<Step> _rollback = new();

    /// <summary>
    /// Where a file of the project is while a failed save has not been taken back: that may have moved it
    /// aside, and put another one in its place.
    /// </summary>
    private string WhereIsNow(string path)
    {
        foreach (var s in _rollback)
            if (s.To != null && PathEquals(s.To, path) && FileMark.Alike(FileMark.TryOf(s.From), s.Made)) return s.From;
        return path;
    }

    private IEnumerable<string> RollBackSteps() => RollBackSteps(_rollback);

    private static IEnumerable<string> RollBackSteps(List<Step> open) => open.AsEnumerable().Reverse().Select(s => s.Text);

    /// <summary>
    /// Do what a failed save could not take back itself (card taken out), before anything else is done with
    /// the folder. Not when the device has written to it since: its recordings may have our file names.
    /// </summary>
    private void FinishRollBack()
    {
        if (_rollback.Count == 0) return;
        if (_zdtOnDisk == null) RequireZdtUnchanged(); // a project of someone else's there: leave it alone
        if (ChangedOnDisk(FolderPath, _zdtOnDisk))
            throw new InvalidOperationException(
                $"保存が途中で失敗したあとで、本体などによって {ZdtName} が書き換えられています。\n{FolderPath}\n\n" +
                "プロジェクトを開き直してください。保存で置き換えようとしたトラックの元の音声は、" +
                $"「TRACK01.WAV{StashSuffix}」のような名前で残っています。");
        using var _ = Directory.Exists(FolderPath) ? LockFolder() : null;
        RollBack();
    }

    /// <summary>
    /// Take back what a failed save did. What it cannot do now stays queued for the next attempt. A file that
    /// something else has written in the meantime is left alone, and then the one we had moved out of its way
    /// stays aside too (the next open reports it).
    /// </summary>
    /// <returns>
    /// Files of ours left in the folder under another name, instead of deleted: something else has written
    /// PRJDATA.ZDT during the save, and may count on them.
    /// </returns>
    private List<string> RollBack()
    {
        var left = new List<string>();
        try
        {
            if (_rollback.Count == 0) return left;
            if (!Directory.Exists(FolderPath)) throw new DirectoryNotFoundException($"フォルダが見つかりません: {FolderPath}");
            bool foreign = _zdtOnDisk == null ? File.Exists(Path.Combine(FolderPath, ZdtName)) : ChangedOnDisk(FolderPath, _zdtOnDisk);
            while (_rollback.Count > 0)
            {
                var s = _rollback[^1];
                if (!left.Contains(s.From) && FileMark.Ours(FileMark.Of(s.From), s.Made))
                {
                    if (s.Padded is { } p) L12Wav.TakeOffPadding(s.From, p.Header, p.Length, p.Written);
                    else if (s.To != null)
                    {
                        if (!File.Exists(s.To)) File.Move(s.From, s.To);
                        else _stranded.Add(s.From);
                    }
                    else if (foreign && _tracks.Any(t => PathEquals(Path.Combine(FolderPath, t.FileName), s.From)))
                    {
                        string aside = FreeName(s.From + ".import");
                        File.Move(s.From, aside);
                        left.Add(aside);
                    }
                    else File.Delete(s.From);
                }
                else if (s.To != null && File.Exists(s.From)) _stranded.Add(s.From);
                _rollback.RemoveAt(_rollback.Count - 1);
            }
            return left;
        }
        catch (Exception ex)
        {
            throw new IOException("途中で失敗した保存を、元に戻せていません。\n" + FolderPath + "\n\n" +
                "SDカードを抜いた場合は、挿し直してからもう一度保存してください。元に戻してから保存します。\n" +
                "手作業で戻す場合は、エクスプローラーで次の順に操作してください。\n" +
                string.Join("\n", RollBackSteps()) + $"\n\n{ex.Message}", ex);
        }
    }

    /// <summary>
    /// Original recordings a failed save has moved aside and could not put back, because something else has
    /// written a file under their name since. Until the user has been told.
    /// </summary>
    private readonly List<string> _stranded = new();

    private string? TellStranded()
    {
        if (_stranded.Count == 0) return null;
        string text = "保存中に、ほかのソフトなどが同じ名前のファイルを書き込んだため、元の音声を元の名前に戻せませんでした。" +
            "元の音声は、次の名前で残っています。\n" + string.Join("\n", _stranded.Select(Path.GetFileName));
        _stranded.Clear();
        return text;
    }

    /// <summary>Renames as the user would do them, one per line.</summary>
    private static string Steps(IEnumerable<(string From, string To)> moves) =>
        string.Join("\n", moves.Select(m => $"{Path.GetFileName(m.From)} → {Path.GetFileName(m.To)}"));

    private static string FreeStashName(string path) => FreeName(path + StashSuffix);

    private static string FreeName(string path)
    {
        string name = path;
        for (int n = 2; File.Exists(name); n++) name = path + n;
        return name;
    }

    /// <summary>Do every rename, or none: when one fails, the ones already done are undone.</summary>
    private static void MoveAll(IReadOnlyList<(string From, string To)> moves)
    {
        int done = 0;
        try
        {
            for (; done < moves.Count; done++) File.Move(moves[done].From, moves[done].To);
        }
        catch (Exception ex)
        {
            for (int i = done - 1; i >= 0; i--)
                try { File.Move(moves[i].To, moves[i].From); }
                catch
                {
                    throw new IOException("入れ替えに失敗し、元に戻すこともできませんでした。\n" +
                        $"音声は次の名前で残っています: {Path.GetFileName(moves[i].To)}", ex);
                }
            throw;
        }
    }

    /// <summary>
    /// Track audio in a project folder that no track shows: a stash whose session was never saved, an
    /// import staged by a save that failed, one still being written (.tmp) when the power went, or what an interrupted swap left (versions up to 1.1.2).
    /// File names only.
    /// </summary>
    public static IReadOnlyList<string> LeftoverAudio(string folderPath) =>
        Directory.EnumerateFiles(folderPath, "TRACK*")
            .Select(p => Path.GetFileName(p)!)
            .Where(n => System.Text.RegularExpressions.Regex.IsMatch(n, @"\.WAV\.((removed|import|swap|BAK)\d*(\.tmp\d*)?|tmp\d*)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static void RefreshFromDisk(L12Track tr, string path)
    {
        tr.Seen = FileMark.Stamp(path);
        if (File.Exists(path))
        {
            tr.ExistingPath = path;
            try { tr.Info = L12Wav.ReadInfo(path); } catch { tr.Info = null; }
        }
        else { tr.ExistingPath = null; tr.Info = null; }
    }

    public void RemoveTrack(int slot)
    {
        var tr = _tracks[slot];
        // (A save still to be taken back may have changed the file itself.)
        if (tr.ImportSource == null && tr.ExistingPath != null && File.Exists(tr.ExistingPath) && _rollback.Count == 0 && !IsAsSeen(tr))
        {
            tr.Seen = FileMark.Stamp(tr.ExistingPath);
            try { Adopt(tr, L12Wav.ReadInfo(tr.ExistingPath), tr.Seen); } catch { /* shown as before */ }
            throw new InvalidOperationException(
                $"トラック {tr.Label} の {tr.FileName} は、プロジェクトを開いたあとで、ほかのソフトなどによって書き換えられています。まだ削除していません。\n\n" +
                "中身を確かめて、いまのファイルを消してよければ、もう一度削除してください。");
        }
        RememberBefore(tr);
        if (tr.ExistingPath != null || tr.OwnFile) tr.DeleteOnSave = true;
        tr.ImportSource = null;
        tr.OwnFile = false;
        tr.ExistingPath = null;
        tr.Info = null;
        HasPendingFileChanges = true;
    }

    // ---- Save --------------------------------------------------------------

    /// <summary>
    /// Materialise the project into <see cref="FolderPath"/>: write track WAVs (importing/padding as needed),
    /// write PRJDATA.ZDT with play-states and sample rate in sync, then remove deleted tracks. When anything
    /// up to PRJDATA.ZDT fails, the folder and the queued changes go back to how they were.
    /// </summary>
    public SaveReport Save(IProgress<SaveProgress>? progress = null)
    {
        RequireUnchangedOnDisk();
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

    private SaveReport SaveUnlocked(IProgress<SaveProgress>? progress)
    {
        RequireUnchangedOnDisk();
        var restore = RememberTracks();
        SaveReport report;
        try { report = Write(progress); }
        catch (Exception ex)
        {
            restore();
            var left = RollBack();
            foreach (var t in _tracks) // one rewritten by a DAW is still to be known as it is now
                if (t.ImportSource == null && t.ExistingPath != null && t.Info != null)
                    try { Adopt(t, L12Wav.ReadInfo(t.ExistingPath)); } catch { /* the next save sees to it */ }
            string more = left.Count == 0 ? "" : "\n\n保存しようとしていた音声は、次の名前で残しました。不要なら、エクスプローラーで削除してください。\n" +
                string.Join("\n", left.Select(Path.GetFileName));
            more += TellStranded() is { } stranded ? "\n\n" + stranded : "";
            if (more != "") throw new InvalidOperationException(ex.Message + more, ex);
            throw;
        }
        Finish(report, progress);
        return report;
    }

    /// <summary>Everything a save changes in the tracks before PRJDATA.ZDT is written, as an action that puts it back.</summary>
    private Action RememberTracks()
    {
        var before = _tracks.Select(t => (t.ExistingPath, t.ImportSource, t.OwnFile, t.Info, t.DeleteOnSave, t.Doomed, t.Seen,
            State: Zdt.GetPlayState(t.Slot))).ToArray();
        int rate = Zdt.SampleRate;
        return () =>
        {
            for (int i = 0; i < _tracks.Length; i++)
            {
                var t = _tracks[i];
                (t.ExistingPath, t.ImportSource, t.OwnFile, t.Info, t.DeleteOnSave, t.Doomed, t.Seen, int state) = before[i];
                Zdt.SetPlayState(i, state);
            }
            Zdt.SampleRate = rate;
        };
    }

    /// <summary>
    /// What we may work with on a track: null for a WAV we could not parse, and for one that does not fit (put
    /// under the slot's name before the project was opened) or may hold more audio than its header tells of
    /// (<see cref="WavInfo.Uncounted"/>). Such a file is carried as it is, never rewritten,
    /// and the others do not follow its length or rate.
    /// </summary>
    private WavInfo? Usable(L12Track t)
    {
        if (t.Info is not { } i || t.ImportSource != null) return t.Info;
        if (i.Uncounted || i.Channels != t.Channels || i.BitsPerSample is not (16 or 24) || !IsRate(i.SampleRate)) return null;
        bool mixed = _tracks.Any(o => o.Present && o.Info != null && o.Channels == o.Info.Channels && IsRate(o.Info.SampleRate) && o.Info.SampleRate != i.SampleRate);
        return mixed && i.SampleRate != Zdt.SampleRateHz ? null : i;
    }

    /// <summary>The part of a save that can be taken back: the track files, then PRJDATA.ZDT.</summary>
    private SaveReport Write(IProgress<SaveProgress>? progress)
    {
        RefreshImportSources();
        RefreshExistingTracks();
        KeepPartlyImported();

        // Settle the sample-rate flag BEFORE anything is written, so a rate we cannot express fails
        // with the folder untouched (it used to throw after the track files had been written/deleted).
        // The flag is only rewritten when it disagrees with the audio; a project whose flag already
        // matches is left alone, whatever the rate.
        int? rateFlag = null;
        if (_tracks.Where(t => t.Present).Select(Usable).FirstOrDefault(i => i != null) is { } first &&
            first.SampleRate != Zdt.SampleRateHz)
            rateFlag = SampleRateToFlag(first.SampleRate);

        // Determine the common length: all tracks padded to the longest present track.
        long targetFrames = _tracks.Where(t => t.Present).Select(Usable).OfType<WavInfo>().Select(i => i.FrameCount)
            .DefaultIfEmpty(0).Max();

        // Same reason as the rate above: a track that cannot reach that length must fail here, not
        // after the others have already been padded.
        foreach (var t in _tracks)
            if (t.Present && t.Info != null && Usable(t) != null && (t.ImportSource != null || t.Info.FrameCount < targetFrames) &&
                !L12Wav.Fits(targetFrames * t.Info.BytesPerFrame))
                throw new InvalidOperationException(
                    $"トラック {t.Label} が長すぎて保存できません（WAV は1ファイル4GBまでです）。");

        var report = new SaveReport();

        // Total bytes to be written, for progress weighting (only tracks that get (re)written count).
        long grandTotal = 0;
        foreach (var t in _tracks)
        {
            if (!t.Present || t.Info == null || Usable(t) == null) continue;
            string d = Path.Combine(FolderPath, t.FileName);
            bool existingElsewhere = t.ExistingPath != null && !PathEquals(t.ExistingPath, d); // Save As / moved folder
            bool willWrite = t.ImportSource != null || existingElsewhere || (t.ExistingPath != null && t.Info.FrameCount < targetFrames);
            if (!willWrite) continue;
            bool copy = t.ImportSource == null && t.Info.FrameCount >= targetFrames;
            grandTotal += copy ? new FileInfo(t.ExistingPath!).Length : targetFrames * t.Info.BytesPerFrame;
        }
        RequireSpace(targetFrames);
        long written = 0;
        void Report(string stage) => progress?.Report(new SaveProgress(stage, grandTotal == 0 ? 1.0 : Math.Min(1.0, (double)written / grandTotal)));
        Report("準備中…");

        // Every file the save makes is noted before it takes its real name.
        void Making(string dest, string tmp) =>
            _rollback.Add(new(dest, null, FileMark.Of(tmp) ?? throw new FileNotFoundException($"ファイルが見つかりません: {tmp}")));
        string MoveAside(string path, List<string>? note = null)
        {
            string aside = FreeStashName(path);
            // Noted before the move, which it survives: afterwards the card may be gone.
            _rollback.Add(new(aside, path, FileMark.Of(path) ?? throw new FileNotFoundException($"ファイルが見つかりません: {path}")));
            File.Move(path, aside);
            note?.Add(aside);
            return aside;
        }

        string Stage(L12Track tr)
        {
            // import (with tail silence padding to the common length)
            Report($"書き込み中: {tr.FileName}");
            // A free name: an earlier session may have left audio under ".import" (see LeftoverAudio).
            string stage = FreeName(Path.Combine(FolderPath, tr.FileName) + ".import");
            L12Wav.WriteTrack(tr.ImportSource!, stage, tr.Info!, targetFrames,
                n => { written += n; Report($"書き込み中: {tr.FileName}"); }, beforeMove: tmp => Making(stage, tmp));
            return stage;
        }
        void PutInPlace(L12Track tr, string stage)
        {
            string dest = Path.Combine(FolderPath, tr.FileName);
            if (File.Exists(dest))
            {
                // The replaced file goes only once PRJDATA.ZDT is written. One the user did not know about
                // (put there after the project was opened, or written anew) stays: the next open reports it.
                string aside = MoveAside(dest);
                if (IsDoomed(tr, aside)) report.Replaced.Add((aside, tr.Doomed)); else report.Kept.Add(aside);
            }
            Making(dest, stage);
            File.Move(stage, dest);

            report.Imported.Add(tr.FileName);
            tr.ImportSource = null;
            tr.OwnFile = false;
            tr.DeleteOnSave = false;
            tr.ExistingPath = dest;
            tr.Seen = FileMark.TryOf(dest);
            tr.Info = L12Wav.ReadInfo(dest);
            // Newly imported audio -> PLAY (not record-armed).
            Zdt.SetPlayState(tr.Slot, ZdtFile.StatusPlay);
        }

        // An import whose source is a file of this very project has to be read before any track file
        // is replaced, or it would pick up the new audio of the slot it reads from.
        var staged = _tracks.Where(t => t.ImportSource != null && IsInFolder(t.ImportSource, FolderPath))
            .Select(t => (Track: t, Stage: Stage(t))).ToList();
        foreach (var s in staged) PutInPlace(s.Track, s.Stage);

        // A removed track whose file has been written anew since: that is not what the user removed. It goes
        // under a name of its own, as under the slot's it would be a track again when the project is opened.
        foreach (var tr in _tracks)
        {
            string dest = Path.Combine(FolderPath, tr.FileName);
            if (tr.Present || !tr.DeleteOnSave || !File.Exists(dest) || IsDoomed(tr, dest)) continue;
            MoveAside(dest, report.Kept);
            tr.DeleteOnSave = false;
        }

        foreach (var tr in _tracks)
        {
            string dest = Path.Combine(FolderPath, tr.FileName);

            if (!tr.Present)
            {
                // 0 = off (no track); its file goes last. A file we were not told to delete stays, state and all.
                if (tr.DeleteOnSave || !File.Exists(dest)) Zdt.SetPlayState(tr.Slot, ZdtFile.StatusOff);
                else if (!_toldAppeared.Contains(dest)) report.Appeared.Add(tr.FileName);
                continue;
            }

            if (Usable(tr) is not { } info)
            {
                // An existing WAV we could not parse (zero-byte, corrupt, locked while loading) or cannot use. It is
                // not ours to rewrite or drop: carry the file as it is and leave its play-state alone.
                if (tr.ExistingPath != null && !PathEquals(tr.ExistingPath, dest))
                {
                    Report($"コピー中: {tr.FileName}");
                    L12Wav.CopyFile(tr.ExistingPath, dest, beforeMove: tmp => Making(dest, tmp));
                    report.Copied.Add(tr.FileName);
                    tr.Seen = FileMark.TryOf(dest);
                }
                tr.ExistingPath = dest;
                continue;
            }

            bool isNewImport = tr.ImportSource != null;
            bool atDest = tr.ExistingPath != null && PathEquals(tr.ExistingPath, dest);

            if (isNewImport)
            {
                PutInPlace(tr, Stage(tr));
            }
            else if (tr.ExistingPath != null && info.FrameCount < targetFrames)
            {
                // existing track shorter than the new common length -> re-pad into dest
                Report($"調整中: {tr.FileName}");
                var old = atDest ? FileMark.Of(dest) : null;
                // Padding would make it look as we left it (see Finish).
                if (tr.Written != null && atDest && !FileMark.Ours(old, tr.Written)) report.Altered.Add(tr);
                L12Wav.WriteTrack(tr.ExistingPath, dest, info, targetFrames,
                    n => { written += n; Report($"調整中: {tr.FileName}"); }, overwrite: atDest, beforeMove: tmp =>
                    {
                        if (!atDest) { Making(dest, tmp); return; }
                        if (FileMark.Of(dest) != old) throw L12Wav.ChangedWhileSaving(dest);
                        // To be taken back without a copy of the whole file, for which there may be no room.
                        if (L12Wav.PlainHeader(dest, info) is { } header)
                            _rollback.Add(new(dest, null, FileMark.Of(tmp)!, (header, old!.Length, old.Written)));
                        else
                        {
                            report.Replaced.Add((MoveAside(dest), old));
                            Making(dest, tmp);
                        }
                    });
                report.Repadded.Add(tr.FileName);
                tr.Seen = FileMark.TryOf(dest);
                tr.Info = L12Wav.ReadInfo(dest);
            }
            else if (tr.ExistingPath != null && !atDest)
            {
                // existing track, correct length, but in a different folder (Save As) -> copy
                Report($"コピー中: {tr.FileName}");
                L12Wav.CopyFile(tr.ExistingPath, dest,
                    n => { written += n; Report($"コピー中: {tr.FileName}"); }, tmp => Making(dest, tmp));
                report.Copied.Add(tr.FileName);
                tr.Seen = FileMark.TryOf(dest);
            }
            // else: existing track already correct and at dest -> nothing to do.

            // Existing tracks keep their PLAY/OFF/REC status; the file now lives at dest.
            tr.ExistingPath = dest;
        }

        if (rateFlag.HasValue)
            Zdt.SampleRate = rateFlag.Value;

        Report("PRJDATA.ZDT を書き込み中…");
        RequireZdtUnchanged(); // once more: writing the tracks can take minutes
        foreach (var t in _tracks)
        {
            if (t.ExistingPath == null) continue;
            if (!File.Exists(t.ExistingPath))
                throw new IOException($"保存している間に、トラック {t.Label} の {t.FileName} が移動または削除されました。\n{t.ExistingPath}");
            // Not the file we have put there: what it was made from may be about to be deleted.
            if (IsWritten(report, t) && !IsAsSeen(t)) throw L12Wav.ChangedWhileSaving(t.ExistingPath);
            if (t.Info == null) continue;
            WavInfo now;
            try { now = L12Wav.ReadInfo(t.ExistingPath); }
            catch when (IsAsSeen(t)) { continue; }
            if (now != t.Info) throw L12Wav.ChangedWhileSaving(t.ExistingPath);
        }
        _zdtOnDisk = Zdt.Save(Path.Combine(FolderPath, ZdtName), overwrite: IsSaved);
        _born = Born(FolderPath);
        _rollback.Clear();
        _unsavedMoves.Clear();
        _moved = new(StringComparer.OrdinalIgnoreCase);
        report.Zdt = true;
        _toldAppeared.UnionWith(report.Appeared.Select(f => Path.Combine(FolderPath, f)));
        return report;
    }

    private static bool IsWritten(SaveReport report, L12Track t) =>
        report.Imported.Contains(t.FileName) || report.Repadded.Contains(t.FileName) || report.Copied.Contains(t.FileName);

    /// <summary>Files on empty slots the user has been told of. Not again at every save.</summary>
    private readonly HashSet<string> _toldAppeared = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Free bytes for a folder, or null when that cannot be told (a network path). Replaced in tests.</summary>
    private static Func<string, long?> _freeSpace = folder =>
    {
        try { return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace; } catch { return null; }
    };

    /// <summary>
    /// Throws when the drive has no room for the track files, instead of after minutes of writing. A replaced
    /// WAV stays until PRJDATA.ZDT is written, so an import needs its full size; padding needs it for a moment,
    /// unless the file has more in it than the device's own ones.
    /// Same order as in <see cref="Write"/>.
    /// </summary>
    private void RequireSpace(long targetFrames)
    {
        long used = 0, peak = 0;
        foreach (var t in _tracks.OrderBy(t => t.ImportSource != null && IsInFolder(t.ImportSource, FolderPath) ? 0 : 1))
        {
            if (!t.Present || t.Info == null || Usable(t) == null) continue;
            string dest = Path.Combine(FolderPath, t.FileName);
            bool atDest = t.ImportSource == null && PathEquals(t.ExistingPath!, dest);
            if (atDest && t.Info.FrameCount >= targetFrames) continue;
            long size = L12Wav.ZoomDataOffset + Math.Max(t.Info.FrameCount, targetFrames) * t.Info.BytesPerFrame;
            peak = Math.Max(peak, used + size);
            used += atDest && L12Wav.PlainHeader(dest, t.Info) != null ? size - new FileInfo(dest).Length : size;
        }
        if (peak == 0 || _freeSpace(FolderPath) is not { } free || free >= peak) return;
        static string Mb(long bytes) => $"{Math.Ceiling(bytes / 1048576.0):N0} MB";
        throw new IOException($"保存先の空き容量が足りません。何も保存していません。\n{FolderPath}\n\n" +
            $"必要な空き: {Mb(peak)}（あと {Mb(peak - free)}）\n\n" +
            "置き換えるトラックの元の音声は、保存が終わるまで残すため、その分の空きも要ります。" +
            "空きを増やすか、何トラックかずつ取り込んで保存してください。");
    }

    /// <summary>
    /// The deletions. They come last: until PRJDATA.ZDT is written a removed track's file may still be the
    /// source of an import, and nothing is lost if any step before fails.
    /// </summary>
    /// <remarks>PRJDATA.ZDT is written: a failure here is no failed save, but something left for the next one.</remarks>
    private void Finish(SaveReport report, IProgress<SaveProgress>? progress)
    {
        void Left(string file, Exception ex) => report.Unfinished.Add($"{file} の削除（{ex.Message}）");

        _stashes.AddRange(report.Replaced);
        var removed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tr in _tracks)
        {
            string dest = Path.Combine(FolderPath, tr.FileName);
            if (!tr.Present && tr.DeleteOnSave && File.Exists(dest))
            {
                try
                {
                    // Out of the slot first, and only then looked at (below): under a name nobody else writes
                    // to, what is checked is what is deleted.
                    string aside = FreeStashName(dest);
                    File.Move(dest, aside);
                    _stashes.Add((aside, tr.Doomed));
                    removed[aside] = tr.FileName;
                }
                catch (Exception ex)
                {
                    Left(tr.FileName, ex);
                    continue; // still to be deleted
                }
            }
            tr.DeleteOnSave = false;
            tr.Doomed = null;
        }
        // A deleted track's audio can live on in one this save has written (or the one before, if it could not
        // delete everything), so that has to be there still.
        foreach (var t in _tracks) if (IsWritten(report, t) && !report.Altered.Contains(t)) t.Written = t.Seen;
        bool IsWrittenStill() => _tracks.Where(t => t.Present && t.Written != null).All(t => FileMark.Still(t.ExistingPath!, t.Written));
        foreach (var stash in _stashes.Where(s => IsInFolder(s.Path, FolderPath)).ToList())
            try
            {
                if (File.Exists(stash.Path))
                {
                    if (IsWrittenStill() && FileMark.Surely(FileMark.Of(stash.Path), stash.Mark)) // anew for each: it takes time
                    {
                        File.Delete(stash.Path);
                        if (removed.TryGetValue(stash.Path, out var track)) report.Removed.Add(track);
                    }
                    else report.Kept.Add(stash.Path);
                }
                _stashes.Remove(stash);
            }
            catch (Exception ex) { Left(Path.GetFileName(stash.Path), ex); }
        report.Kept.AddRange(_putAside.Select(p => p.Path).Where(File.Exists));
        _putAside.Clear();
        report.Kept.AddRange(_stranded);
        _stranded.Clear();

        HasPendingFileChanges = report.Unfinished.Count > 0;
        if (!HasPendingFileChanges) foreach (var t in _tracks) t.Written = null;
        progress?.Report(new SaveProgress("完了", 1.0));
    }

    /// <summary>
    /// After the caller has renamed/moved the project folder on disk, re-point the project and every
    /// path inside it at the new location, so a later Save doesn't try to read from the now-gone old
    /// one. That includes a queued import whose source is a file of this project.
    /// </summary>
    public void RenameFolderTo(string newFolder)
    {
        string old = FolderPath;
        if (!IsSaved) // nothing of it was in the old folder, so no file has moved
        {
            FolderPath = newFolder;
            return;
        }
        string? Moved(string? path) =>
            path != null && IsUnder(path, old) ? Path.Combine(newFolder, Path.GetRelativePath(old, path)) : path;

        FolderPath = newFolder;
        foreach (var t in _tracks)
        {
            t.ExistingPath = Moved(t.ExistingPath);
            t.ImportSource = Moved(t.ImportSource);
        }
        for (int i = 0; i < _stashes.Count; i++) _stashes[i] = (Moved(_stashes[i].Path)!, _stashes[i].Mark);
        for (int i = 0; i < _putAside.Count; i++) _putAside[i] = (Moved(_putAside[i].Path)!, Moved(_putAside[i].Was)!);
        for (int i = 0; i < _unsavedMoves.Count; i++)
            _unsavedMoves[i] = (Moved(_unsavedMoves[i].From)!, Moved(_unsavedMoves[i].To)!);
        for (int i = 0; i < _stranded.Count; i++) _stranded[i] = Moved(_stranded[i])!;
        _toldAppeared.Clear();
        _moved = _moved.ToDictionary(m => Moved(m.Key)!, m => m.Value, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Save the project to a NEW folder (rename / "save as"): writes the ZDT there and copies every
    /// present track WAV into it (existing tracks are copied; imports/repads are materialised). The
    /// original goes back to how it was last saved: swaps made since then are undone there.
    /// </summary>
    public SaveReport SaveAs(string newFolder, IProgress<SaveProgress>? progress = null)
    {
        RequireOnDisk(forSaveAs: true); // a PRJDATA changed by the device is fine here: it is not written to
        IDisposable? held = null;
        if (IsSaved && Directory.Exists(FolderPath))
            try { held = LockFolder(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // write-protected: it can still be copied
        using var _ = held;
        // Writing re-points every track at the new folder as it goes. If it fails partway, put the
        // project back where it was — otherwise the next plain Save would write into the half-made
        // folder while the UI still shows the old one.
        string oldFolder = FolderPath;
        byte[]? zdtOnDisk = _zdtOnDisk;
        var (undo, moved) = (UndoSwaps(), _moved);
        var restore = RememberTracks();
        bool existed = Directory.Exists(newFolder);
        var open = _rollback.ToList(); // see RequireOnDisk
        // A WAV put on an empty slot since the project was opened is on no track, so it does not come along.
        var appeared = !IsSaved ? [] : _tracks.Where(t => !t.Present && !t.DeleteOnSave && File.Exists(Path.Combine(oldFolder, t.FileName)) &&
            !open.Any(s => PathEquals(s.From, Path.Combine(oldFolder, t.FileName)))).Select(t => t.FileName).ToList();
        using var claim = ClaimNewFolder(newFolder);
        foreach (var t in _tracks)
        {
            if (t.ExistingPath != null) t.ExistingPath = WhereIsNow(t.ExistingPath);
            if (t.ImportSource != null) t.ImportSource = WhereIsNow(t.ImportSource);
        }
        _rollback.Clear();

        FolderPath = newFolder;
        _zdtOnDisk = null; // nothing of ours in the new folder yet
        SaveReport report;
        try { report = Write(progress); }
        catch
        {
            restore();
            // Only what we made, and nothing at all if something else has saved a project there meanwhile.
            if (!File.Exists(Path.Combine(newFolder, ZdtName)))
                try { RollBack(); } catch { /* best effort: they are copies */ }
            FolderPath = oldFolder;
            _zdtOnDisk = zdtOnDisk;
            _rollback.Clear();
            _rollback.AddRange(open);
            _stranded.RemoveAll(s => IsUnder(s, newFolder));
            claim.Dispose();
            if (!existed) DropFolder(newFolder);
            throw;
        }
        // (Those moved aside get their names back over there, see below.)
        report.Appeared.AddRange(appeared.Concat(_putAside.Select(p => Path.GetFileName(p.Was))).Distinct(StringComparer.OrdinalIgnoreCase));
        _putAside.Clear();
        Finish(report, progress);

        _stashes.Clear(); // they belong to the old folder; the undo below puts them back as tracks
        // The copy is complete, so a failure here is not a failed save. But the original's audio no
        // longer matches its settings, and only the user can put that right now.
        if (open.Count > 0 && zdtOnDisk != null)
            report.OriginalWarning = "名前を付けて保存は完了しましたが、元のプロジェクトは、途中で失敗した保存を元に戻せていません。\n" + oldFolder + "\n\n" +
                "エクスプローラーで次の順に操作すると、元に戻ります。そのあとに本体で録音したトラックがあれば、先に中身を確かめてください。\n" +
                string.Join("\n", RollBackSteps(open).Append(Steps(undo)));
        else report.OriginalWarning = UndoSwapsIn(oldFolder, zdtOnDisk, undo, moved,
            "名前を付けて保存は完了しましたが、元のプロジェクトで行ったトラックの入れ替えを元に戻せませんでした。\n元のプロジェクトは、");
        return report;
    }

    /// <summary>
    /// Take a save-as folder for ourselves: it must be new or empty, and while the returned lock is held no
    /// other window finds it so.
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

    // ---- helpers -----------------------------------------------------------

    private static bool IsInFolder(string path, string folder) =>
        Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir &&
        PathEquals(dir, Path.TrimEndingDirectorySeparator(folder));

    /// <summary>In the folder or anywhere below it.</summary>
    private static bool IsUnder(string path, string folder) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static bool PathEquals(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsRate(int sampleRate) => sampleRate is 44100 or 48000 or 96000;

    internal static int SampleRateToFlag(int sampleRate) => sampleRate switch
    {
        44100 => 0,
        48000 => 1,
        96000 => 3,
        // The L-12 has no other modes (no 88.2 kHz); see ZdtFile.SampleRate.
        _ => throw new InvalidOperationException(
            $"サンプルレート {sampleRate} Hz のトラックは保存できません（44.1 / 48 / 96 kHz に対応しています）。")
    };
}

/// <summary>Progress update during <see cref="L12Project.Save"/>. Fraction is 0..1.</summary>
public readonly record struct SaveProgress(string Stage, double Fraction);

/// <summary>Summary of what a <see cref="L12Project.Save"/> did.</summary>
public sealed class SaveReport
{
    public List<string> Imported { get; } = new();
    public List<string> Repadded { get; } = new();
    public List<string> Copied { get; } = new();
    public List<string> Removed { get; } = new();
    public bool Zdt { get; set; }

    /// <summary>
    /// Files (full paths) that were in the way or due for deletion, but not what the user had seen there:
    /// written by something else in the meantime. Left in the folder.
    /// </summary>
    public List<string> Kept { get; } = new();

    /// <summary>
    /// File names of tracks found on empty slots of the project (put there after it was opened). Left as they
    /// are; they become tracks when the project is opened again, but a save-as has not copied them.
    /// </summary>
    public List<string> Appeared { get; } = new();

    /// <summary>Replaced track files moved aside (full paths); deleted at the end of the save.</summary>
    internal List<(string Path, FileMark? Mark)> Replaced { get; } = new();

    /// <summary>Tracks whose <see cref="L12Track.Written"/> file was no longer as we wrote it before this save padded it.</summary>
    internal HashSet<L12Track> Altered { get; } = new();

    /// <summary>What could not be done after PRJDATA.ZDT was written, for the user to read. The next save tries again.</summary>
    public List<string> Unfinished { get; } = new();

    /// <summary>After a save-as: what is wrong with the project it was made from, for the user to read. Null if nothing.</summary>
    public string? OriginalWarning { get; set; }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Imported.Count > 0) parts.Add($"取込: {Imported.Count}");
        if (Copied.Count > 0) parts.Add($"複製: {Copied.Count}");
        if (Repadded.Count > 0) parts.Add($"調整: {Repadded.Count}");
        if (Removed.Count > 0) parts.Add($"削除: {Removed.Count}");
        if (Unfinished.Count > 0) parts.Add($"未完了: {Unfinished.Count}");
        if (Zdt) parts.Add("ZDT書込");
        return parts.Count == 0 ? "変更なし" : string.Join(" / ", parts);
    }
}
