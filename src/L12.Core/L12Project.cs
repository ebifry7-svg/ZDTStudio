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
    /// <see cref="ImportSource"/> is the copy a failed save staged in the project folder. It may be the
    /// only one left of that audio, so the retry works on it in place instead of staging another.
    /// </summary>
    internal bool ImportIsStage { get; set; }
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

        var proj = new L12Project(folderPath, ZdtFile.Load(zdtPath));
        foreach (var tr in proj._tracks)
        {
            string p = Path.Combine(folderPath, tr.FileName);
            if (File.Exists(p))
            {
                tr.ExistingPath = p;
                try { tr.Info = L12Wav.ReadInfo(p); } catch { /* leave Info null on parse issue */ }
            }
        }
        return proj;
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
        var info = L12Wav.ReadInfo(wavPath);
        if (CheckFormat(tr, wavPath, info) is { } formatError) throw new InvalidOperationException(formatError);

        // The slot's own file, still on disk (e.g. after 削除 was queued): take it back as it is.
        if (PathEquals(wavPath, Path.Combine(FolderPath, tr.FileName)))
        {
            tr.ImportSource = null;
            tr.ImportIsStage = false;
            tr.ExistingPath = wavPath;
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

        tr.ImportSource = wavPath;
        tr.ImportIsStage = false;
        tr.Info = info;
        HasPendingFileChanges = true;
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
        int projectRate = Zdt.SampleRateHz;
        if (info.SampleRate != projectRate)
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
            try { info = L12Wav.ReadInfo(tr.ImportSource); }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"トラック {tr.Label} に取り込む WAV を読めません。何も保存していません。\n{tr.ImportSource}\n\n{ex.Message}", ex);
            }
            if (info == tr.Info) continue;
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
            if (tr.ImportSource != null || tr.ExistingPath == null || tr.Info is not { } old) continue;
            WavInfo info;
            try { info = L12Wav.ReadInfo(tr.ExistingPath); }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                tr.Info = null; // no longer a WAV we can parse: carried as it is, like one that never was
                continue;
            }
            catch { continue; } // gone or in use: a save that has to read it fails on that

            if (info == old) continue;
            if ((info.Channels, info.SampleRate, info.BitsPerSample) != (old.Channels, old.SampleRate, old.BitsPerSample) &&
                CheckFormat(tr, tr.ExistingPath, info) is { } error)
                throw new InvalidOperationException(
                    $"トラック {tr.Label} の {tr.FileName} が、プロジェクトを開いたあとで変わっています。何も保存していません。\n\n{error}");
            tr.Info = info;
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
        MoveAll(moves);

        if (stashA != null && ta.DeleteOnSave) _stashes.Add(stashA);
        if (stashB != null && tb.DeleteOnSave) _stashes.Add(stashB);
        ta.DeleteOnSave = tb.DeleteOnSave = false; // the removed file is no longer under the slot's name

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
    /// session whose changes were discarded holds audio whose removal was never confirmed.
    /// </summary>
    private readonly List<string> _stashes = new();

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
    /// import staged by a save that failed, or what an interrupted swap left (versions up to 1.1.2).
    /// File names only.
    /// </summary>
    public static IReadOnlyList<string> LeftoverAudio(string folderPath) =>
        Directory.EnumerateFiles(folderPath, "TRACK*")
            .Select(p => Path.GetFileName(p)!)
            .Where(n => System.Text.RegularExpressions.Regex.IsMatch(n, @"\.WAV\.(removed|import|swap|BAK)\d*$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static void RefreshFromDisk(L12Track tr, string path)
    {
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
        if (tr.ExistingPath != null) tr.DeleteOnSave = true;
        tr.ImportSource = null;
        tr.ImportIsStage = false;
        tr.ExistingPath = null;
        tr.Info = null;
        HasPendingFileChanges = true;
    }

    // ---- Save --------------------------------------------------------------

    /// <summary>
    /// Materialise the project into <see cref="FolderPath"/>: write track WAVs (importing/padding as needed),
    /// remove deleted tracks, then write PRJDATA.ZDT with play-states and sample rate in sync.
    /// </summary>
    public SaveReport Save(IProgress<SaveProgress>? progress = null)
    {
        RefreshImportSources();
        RefreshExistingTracks();

        // Settle the sample-rate flag BEFORE anything is written, so a rate we cannot express fails
        // with the folder untouched (it used to throw after the track files had been written/deleted).
        // The flag is only rewritten when it disagrees with the audio; a project whose flag already
        // matches is left alone, whatever the rate.
        int? rateFlag = null;
        if (_tracks.FirstOrDefault(t => t.Present && t.Info != null)?.Info is { } first &&
            first.SampleRate != Zdt.SampleRateHz)
            rateFlag = SampleRateToFlag(first.SampleRate);

        // Determine the common length: all tracks padded to the longest present track.
        long targetFrames = _tracks.Where(t => t.Present && t.Info != null).Select(t => t.Info!.FrameCount)
            .DefaultIfEmpty(0).Max();

        // Same reason as the rate above: a track that cannot reach that length must fail here, not
        // after the others have already been padded.
        foreach (var t in _tracks)
            if (t.Present && t.Info != null && (t.ImportSource != null || t.Info.FrameCount < targetFrames) &&
                !L12Wav.Fits(targetFrames * t.Info.BytesPerFrame))
                throw new InvalidOperationException(
                    $"トラック {t.Label} が長すぎて保存できません（WAV は1ファイル4GBまでです）。");

        Directory.CreateDirectory(FolderPath);
        var report = new SaveReport();

        // Total bytes to be written, for progress weighting (only tracks that get (re)written count).
        long grandTotal = 0;
        foreach (var t in _tracks)
        {
            if (!t.Present || t.Info == null) continue;
            string d = Path.Combine(FolderPath, t.FileName);
            bool existingElsewhere = t.ExistingPath != null && !PathEquals(t.ExistingPath, d); // Save As / moved folder
            bool willWrite = t.ImportSource != null || existingElsewhere || (t.ExistingPath != null && t.Info.FrameCount < targetFrames);
            if (willWrite) grandTotal += Math.Max(t.Info.FrameCount, targetFrames) * t.Info.BytesPerFrame;
        }
        long written = 0;
        void Report(string stage) => progress?.Report(new SaveProgress(stage, grandTotal == 0 ? 1.0 : (double)written / grandTotal));
        Report("準備中…");

        void WriteImport(L12Track tr, string to)
        {
            // import (with tail silence padding to the common length)
            Report($"書き込み中: {tr.FileName}");
            L12Wav.WriteTrack(tr.ImportSource!, to, tr.Info!, targetFrames,
                n => { written += n; Report($"書き込み中: {tr.FileName}"); });
        }
        void FinishImport(L12Track tr, string dest)
        {
            report.Imported.Add(tr.FileName);
            tr.ImportSource = null;
            tr.ImportIsStage = false;
            tr.ExistingPath = dest;
            tr.Info = L12Wav.ReadInfo(dest);
            // Newly imported audio -> PLAY (not record-armed).
            Zdt.SetPlayState(tr.Slot, ZdtFile.StatusPlay);
        }

        // An import whose source is a file of this very project has to be read before any track file
        // is replaced, or it would pick up the new audio of the slot it reads from.
        var staged = new List<(L12Track Track, string Stage, string Dest)>();
        try
        {
            foreach (var tr in _tracks)
            {
                if (tr.ImportSource == null || !IsInFolder(tr.ImportSource, FolderPath)) continue;
                string dest = Path.Combine(FolderPath, tr.FileName);
                // A free name: an earlier session may have left audio under ".import" (see LeftoverAudio).
                string stage = tr.ImportIsStage ? tr.ImportSource : FreeName(dest + ".import");
                staged.Add((tr, stage, dest));
                WriteImport(tr, stage);
            }
        }
        catch
        {
            foreach (var s in staged)
                if (!s.Track.ImportIsStage)
                    try { File.Delete(s.Stage); } catch { /* best effort */ }
            throw;
        }
        // From here the staged copy is the import: if a rename fails, a retry must not go back to a
        // source that another rename has already replaced.
        foreach (var s in staged) (s.Track.ImportSource, s.Track.ImportIsStage) = (s.Stage, true);

        // A file under the slot's name that was not there when the project was opened: keep it aside
        // rather than write over it (the next open reports it, see LeftoverAudio).
        foreach (var tr in _tracks)
        {
            string dest = Path.Combine(FolderPath, tr.FileName);
            if (tr.ImportSource != null && tr.ExistingPath == null && !tr.DeleteOnSave && File.Exists(dest))
                File.Move(dest, FreeStashName(dest));
        }

        foreach (var s in staged)
        {
            File.Move(s.Stage, s.Dest, overwrite: true);
            FinishImport(s.Track, s.Dest);
        }

        foreach (var tr in _tracks)
        {
            string dest = Path.Combine(FolderPath, tr.FileName);

            if (!tr.Present)
            {
                // 0 = off (no track); its file goes last. A file we were not told to delete stays, state and all.
                if (tr.DeleteOnSave || !File.Exists(dest)) Zdt.SetPlayState(tr.Slot, ZdtFile.StatusOff);
                continue;
            }

            if (tr.Info == null)
            {
                // An existing WAV we could not parse (zero-byte, corrupt, locked while loading). It is
                // not ours to rewrite or drop: carry the file as it is and leave its play-state alone.
                if (tr.ExistingPath != null && !PathEquals(tr.ExistingPath, dest))
                {
                    Report($"コピー中: {tr.FileName}");
                    L12Wav.CopyFile(tr.ExistingPath, dest, _ => { });
                    report.Copied.Add(tr.FileName);
                }
                tr.ExistingPath = dest;
                continue;
            }

            var info = tr.Info;

            bool isNewImport = tr.ImportSource != null;
            bool atDest = tr.ExistingPath != null && PathEquals(tr.ExistingPath, dest);

            if (isNewImport)
            {
                WriteImport(tr, dest);
                FinishImport(tr, dest);
            }
            else if (tr.ExistingPath != null && info.FrameCount < targetFrames)
            {
                // existing track shorter than the new common length -> re-pad into dest
                Report($"調整中: {tr.FileName}");
                L12Wav.WriteTrack(tr.ExistingPath, dest, info, targetFrames,
                    n => { written += n; Report($"調整中: {tr.FileName}"); });
                report.Repadded.Add(tr.FileName);
                tr.Info = L12Wav.ReadInfo(dest);
            }
            else if (tr.ExistingPath != null && !atDest)
            {
                // existing track, correct length, but in a different folder (Save As) -> copy
                Report($"コピー中: {tr.FileName}");
                L12Wav.CopyFile(tr.ExistingPath, dest,
                    n => { written += n; Report($"コピー中: {tr.FileName}"); });
                report.Copied.Add(tr.FileName);
            }
            // else: existing track already correct and at dest -> nothing to do.

            // Existing tracks keep their PLAY/OFF/REC status; the file now lives at dest.
            tr.ExistingPath = dest;
        }

        if (rateFlag.HasValue)
            Zdt.SampleRate = rateFlag.Value;

        Report("PRJDATA.ZDT を書き込み中…");
        Zdt.Save(Path.Combine(FolderPath, ZdtName));
        report.Zdt = true;

        // Deletions come last: until here a removed track's file may still have been the source of an
        // import, and nothing is lost if any step above fails.
        foreach (var tr in _tracks)
        {
            string dest = Path.Combine(FolderPath, tr.FileName);
            if (!tr.Present && tr.DeleteOnSave && File.Exists(dest))
            {
                File.Delete(dest);
                report.Removed.Add(tr.FileName);
            }
            tr.DeleteOnSave = false;
        }
        foreach (var stash in _stashes.Where(s => IsInFolder(s, FolderPath)).ToList())
            try { File.Delete(stash); _stashes.Remove(stash); } catch { /* best effort */ }

        HasPendingFileChanges = false;
        progress?.Report(new SaveProgress("完了", 1.0));
        return report;
    }

    /// <summary>
    /// After the caller has renamed/moved the project folder on disk, re-point the project and every
    /// path inside it at the new location, so a later Save doesn't try to read from the now-gone old
    /// one. That includes a queued import whose source is a file of this project.
    /// </summary>
    public void RenameFolderTo(string newFolder)
    {
        string old = FolderPath;
        string? Moved(string? path) =>
            path != null && IsInFolder(path, old) ? Path.Combine(newFolder, Path.GetFileName(path)) : path;

        FolderPath = newFolder;
        foreach (var t in _tracks)
        {
            t.ExistingPath = Moved(t.ExistingPath);
            t.ImportSource = Moved(t.ImportSource);
        }
        for (int i = 0; i < _stashes.Count; i++) _stashes[i] = Moved(_stashes[i])!;
    }

    /// <summary>
    /// Save the project to a NEW folder (rename / "save as"): writes the ZDT there and copies every
    /// present track WAV into it (existing tracks are copied; imports/repads are materialised).
    /// </summary>
    public SaveReport SaveAs(string newFolder, IProgress<SaveProgress>? progress = null)
    {
        // Save re-points every track at the new folder as it goes. If it fails partway, put the
        // project back where it was — otherwise the next plain Save would write into the half-made
        // folder while the UI still shows the old one.
        string oldFolder = FolderPath;
        var before = _tracks.Select(t => (t.ExistingPath, t.ImportSource, t.ImportIsStage, t.Info, t.DeleteOnSave)).ToArray();
        bool pending = HasPendingFileChanges;
        bool created = !Directory.Exists(newFolder);

        FolderPath = newFolder;
        try
        {
            var report = Save(progress);
            _stashes.Clear(); // they stay in the old folder, which this save must not touch
            return report;
        }
        catch
        {
            FolderPath = oldFolder;
            for (int i = 0; i < _tracks.Length; i++)
                (_tracks[i].ExistingPath, _tracks[i].ImportSource, _tracks[i].ImportIsStage, _tracks[i].Info,
                    _tracks[i].DeleteOnSave) = before[i];
            HasPendingFileChanges = pending;
            // The folder holds nothing but our own partial copies, and only when we made it ourselves.
            // Removing it lets the user retry under the same name.
            if (created)
                try { Directory.Delete(newFolder, recursive: true); } catch { /* best effort */ }
            throw;
        }
    }

    // ---- helpers -----------------------------------------------------------

    private static bool IsInFolder(string path, string folder) =>
        Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir &&
        PathEquals(dir, Path.TrimEndingDirectorySeparator(folder));

    private static bool PathEquals(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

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

    public override string ToString()
    {
        var parts = new List<string>();
        if (Imported.Count > 0) parts.Add($"取込: {Imported.Count}");
        if (Copied.Count > 0) parts.Add($"複製: {Copied.Count}");
        if (Repadded.Count > 0) parts.Add($"調整: {Repadded.Count}");
        if (Removed.Count > 0) parts.Add($"削除: {Removed.Count}");
        if (Zdt) parts.Add("ZDT書込");
        return parts.Count == 0 ? "変更なし" : string.Join(" / ", parts);
    }
}
