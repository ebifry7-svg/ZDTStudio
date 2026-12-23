using System.Collections.ObjectModel;
using System.IO;
using L12.Core;

namespace L12.App;

public sealed class MainViewModel : ObservableObject
{
    private L12Project? _project;

    public ObservableCollection<TrackRow> Tracks { get; } = new();
    public ObservableCollection<ChannelRow> Channels { get; } = new();
    public ObservableCollection<MixOption> Mixes { get; } = new();

    private ZdtFile.FaderMode _selectedMix = ZdtFile.FaderMode.Master;
    private ZdtFile? Zdt => _project?.Zdt;

    private ChannelRow? _selectedChannel;
    /// <summary>The channel whose EQ/pan/FX is shown in the detail strip; also highlights the matching track.</summary>
    public ChannelRow? SelectedChannel
    {
        get => _selectedChannel;
        set
        {
            if (!Set(ref _selectedChannel, value)) return;
            int slot = value == null ? -1 : Channels.IndexOf(value);
            foreach (var t in Tracks) t.IsSelected = t.Slot == slot;
        }
    }

    /// <summary>Select the channel/track for a given slot (used when a track row is clicked).</summary>
    public void SelectSlot(int slot)
    {
        if (slot >= 0 && slot < Channels.Count) SelectedChannel = Channels[slot];
    }

    private string _folderPath = "(プロジェクト未選択)";
    public string FolderPath
    {
        get => _folderPath;
        set { if (Set(ref _folderPath, value)) OnPropertyChanged(nameof(ProjectName)); }
    }

    /// <summary>Project folder name (shown in the toolbar next to the device badge).</summary>
    public string ProjectName => _project == null ? "" :
        System.IO.Path.GetFileName(_project.FolderPath.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));

    private string _sampleRateText = "";
    public string SampleRateText { get => _sampleRateText; set => Set(ref _sampleRateText, value); }

    private string _status = "新規作成、またはプロジェクトフォルダを開いてください。";
    public string Status { get => _status; set => Set(ref _status, value); }

    /// <summary>Set by the shell so cross-device Open and recents route through it.</summary>
    public IShellHost? Shell { get; set; }

    private bool _hasProject;
    public bool HasProject { get => _hasProject; set => Set(ref _hasProject, value); }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        set { if (Set(ref _isBusy, value)) _platform.Commands.RefreshAll(); }
    }

    private double _progressValue;
    public double ProgressValue { get => _progressValue; set => Set(ref _progressValue, value); }

    private string _progressText = "";
    public string ProgressText { get => _progressText; set => Set(ref _progressText, value); }

    private string _progressEta = "";
    public string ProgressEta { get => _progressEta; set => Set(ref _progressEta, value); }

    /// <summary>Build a progress reporter that updates the bar, one-line log, and an ETA (marshals to UI thread).</summary>
    private IProgress<SaveProgress> MakeProgress()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        return new Progress<SaveProgress>(p =>
        {
            ProgressValue = p.Fraction * 100;
            ProgressText = p.Stage;
            if (p.Fraction >= 0.999) ProgressEta = "";
            else if (p.Fraction > 0.03)
            {
                double remain = sw.Elapsed.TotalSeconds * (1 - p.Fraction) / p.Fraction;
                ProgressEta = remain >= 60 ? $"残り 約{remain / 60:0}分{remain % 60:00}秒" : $"残り 約{remain:0}秒";
            }
            else ProgressEta = "残り 計算中…";
        });
    }

    // ---- WAV preview playback ----------------------------------------------

    private readonly IAudioPreview _player;
    private bool _posFromTimer;

    private void InitPreview()
    {
        // Ended also arrives when the other device view starts a preview and takes the audio
        // device away, so the transport is left in a clean state either way.
        _player.Ended += StopPreview;
        _player.Failed += msg =>
        {
            StopPreview();
            _dlg.Show($"再生できませんでした。\n{msg}", "プレビュー", DialogKind.Warning);
        };
        _player.PositionChanged += pos =>
        {
            if (!PreviewIsPlaying || _userSeeking) return;
            _posFromTimer = true;
            PreviewPositionSec = pos;
            _posFromTimer = false;
        };
    }

    private bool _userSeeking;
    public void BeginSeek() => _userSeeking = true;
    public void EndSeek() { _userSeeking = false; if (PreviewSlot >= 0) _player.Position = PreviewPositionSec; }

    /// <summary>Per-row transport glyph: active+playing = ⏸, otherwise ▶.</summary>
    private void UpdateTransport()
    {
        foreach (var t in Tracks)
            t.TransportGlyph = (t.Slot == PreviewSlot && PreviewIsPlaying) ? "⏸" : "▶";
    }

    private int _previewSlot = -1;
    public int PreviewSlot
    {
        get => _previewSlot;
        private set
        {
            if (!Set(ref _previewSlot, value)) return;
            foreach (var t in Tracks) t.IsPreviewing = t.Slot == value;
            UpdateTransport();
        }
    }

    private bool _previewPlaying;
    public bool PreviewIsPlaying
    {
        get => _previewPlaying;
        private set { if (Set(ref _previewPlaying, value)) UpdateTransport(); }
    }

    private double _previewDur;
    public double PreviewDurationSec { get => _previewDur; private set { if (Set(ref _previewDur, value)) OnPropertyChanged(nameof(PreviewTimeText)); } }

    private double _previewPos;
    public double PreviewPositionSec
    {
        get => _previewPos;
        set
        {
            if (!Set(ref _previewPos, value)) return;
            OnPropertyChanged(nameof(PreviewTimeText));
            // While dragging, only move the thumb/label — seeking the player on every
            // intermediate value causes a seek-storm and makes playback stutter.
            // EndSeek() performs the single real seek when the drag finishes.
            // A click-to-point (no drag) still seeks here immediately.
            if (!_posFromTimer && !_userSeeking && PreviewSlot >= 0)
                _player.Position = value; // user seek
        }
    }

    public string PreviewTimeText => $"{FmtTime(PreviewPositionSec)} / {FmtTime(PreviewDurationSec)}";
    private static string FmtTime(double s) { var t = TimeSpan.FromSeconds(Math.Max(0, s)); return $"{(int)t.TotalMinutes}:{t.Seconds:00}"; }

    private void StartPreview(TrackRow? row)
    {
        if (row?.PreviewPath is not string path || !File.Exists(path)) return;
        _player.Open(path);
        _player.Play();
        PreviewSlot = row.Slot;
        PreviewIsPlaying = true;
        _posFromTimer = true; PreviewPositionSec = 0; _posFromTimer = false;
        // The player read the WAV header on Open, so the range is known immediately; the row's
        // own figure is the fallback for a file it could not parse.
        PreviewDurationSec = _player.Duration > 0 ? _player.Duration : row.DurationSec;
    }

    private void TogglePreview()
    {
        if (PreviewSlot < 0) return;
        if (PreviewIsPlaying) { _player.Pause(); PreviewIsPlaying = false; }
        else { _player.Play(); PreviewIsPlaying = true; }
    }

    /// <summary>Stop the preview, if any, and let go of its file. The shell calls this when the view is left.</summary>
    public void StopPreview()
    {
        _player.Stop();
        PreviewIsPlaying = false;
        PreviewSlot = -1;
        _posFromTimer = true; PreviewPositionSec = 0; _posFromTimer = false;
        PreviewDurationSec = 0;
    }

    private bool _bankWarnShown;

    /// <summary>ZDT bytes as of the last load/save, to detect unsaved mixer/EQ/protect edits.</summary>
    private byte[]? _savedZdt;

    /// <summary>True if there are edits (mixer/EQ/protect) or queued track imports/removals not yet saved.</summary>
    public bool HasUnsavedChanges()
    {
        if (_project == null) return false;
        if (_project.HasPendingFileChanges) return true;
        if (_savedZdt == null) return true;
        return !_project.Zdt.ToBytes().AsSpan().SequenceEqual(_savedZdt);
    }

    /// <summary>Close the project without saving: the user chose to discard its changes.</summary>
    public void CloseProject()
    {
        _project = null;
        _savedZdt = null;
        BindProject();
        SelectedChannel = null;
        FolderPath = "(プロジェクト未選択)";
        SampleRateText = "";
        Status = "新規作成、またはプロジェクトフォルダを開いてください。";
    }

    public RelayCommand NewCommand { get; }
    public RelayCommand OpenCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand SaveAsCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand SelectMixCommand { get; }
    public RelayCommand PreviewCommand { get; }
    public RelayCommand PreviewStopCommand { get; }

    private readonly IPlatform _platform;
    private readonly IDialogService _dlg;

    public MainViewModel(IPlatform platform)
    {
        _platform = platform;
        _dlg = platform.Dialogs;
        _player = platform.CreateAudioPreview();

        PreviewCommand = new RelayCommand(p =>
        {
            if (p is not TrackRow r) return;
            if (r.Slot == PreviewSlot) TogglePreview();  // active track -> play/pause
            else StartPreview(r);                        // other track -> start
        }, _ => !IsBusy);
        PreviewStopCommand = new RelayCommand(_ => StopPreview());
        InitPreview();

        // While a save runs, the overlay stops the mouse but not the keyboard: a track changed under a
        // running save would end up half in it.
        NewCommand = new RelayCommand(NewProject, () => !IsBusy);
        OpenCommand = new RelayCommand(OpenProject, () => !IsBusy);
        SaveCommand = new RelayCommand(async _ => await SaveAsync(), _ => _project != null && !IsBusy);
        SaveAsCommand = new RelayCommand(async _ => await SaveAsAsync(), _ => _project != null && !IsBusy);
        ImportCommand = new RelayCommand(p => ImportTrack(ToSlot(p)), _ => !IsBusy);
        RemoveCommand = new RelayCommand(p => RemoveTrack(ToSlot(p)), _ => !IsBusy);
        SelectMixCommand = new RelayCommand(p => { if (p is MixOption m) SelectMix(m.Mode); });

        foreach (var mode in ZdtFile.Mixes)
            Mixes.Add(new MixOption { Mode = mode, Name = mode == ZdtFile.FaderMode.Master ? "MASTER" : mode.ToString().Replace("Mon", "") });
        Mixes[0].IsSelected = true;
    }

    // ---- mix selection -----------------------------------------------------

    public string CurrentMixLabel => _selectedMix == ZdtFile.FaderMode.Master
        ? "MASTER ミックス" : $"MONITOR {_selectedMix.ToString().Replace("Mon", "")} ミックス";

    public bool IsMasterMix => _selectedMix == ZdtFile.FaderMode.Master;

    public int MasterLevel
    {
        get => Zdt?.MasterLevel ?? 0;
        set { if (Zdt != null) { Zdt.MasterLevel = value; OnPropertyChanged(); OnPropertyChanged(nameof(MasterLevelDbText)); } }
    }

    public string MasterLevelDbText => FaderScale.ToText(MasterLevel);

    public bool MasterMute
    {
        get => Zdt?.MasterMute != 0;
        set { if (Zdt != null) { Zdt.MasterMute = value ? 1 : 0; OnPropertyChanged(); } }
    }

    public int FxReturnLevel
    {
        get => Zdt?.GetEffectReturn(_selectedMix) ?? 0;
        set { if (Zdt != null) { Zdt.SetEffectReturn(_selectedMix, value); OnPropertyChanged(); OnPropertyChanged(nameof(FxReturnDbText)); } }
    }

    /// <summary>FX return is a normal 0-127 fader, shown in dB.</summary>
    public string FxReturnDbText => FaderScale.ToText(FxReturnLevel);

    /// <summary>Project protect (0x5C8). Prevents overwrite/erase on the L-12.</summary>
    public bool IsProtected
    {
        get => Zdt?.Protected ?? false;
        set { if (Zdt != null) { Zdt.Protected = value; OnPropertyChanged(); } }
    }

    private void SelectMix(ZdtFile.FaderMode mode)
    {
        _selectedMix = mode;
        foreach (var m in Mixes) m.IsSelected = m.Mode == mode;
        foreach (var c in Channels) c.OnMixChanged();
        OnPropertyChanged(nameof(CurrentMixLabel));
        OnPropertyChanged(nameof(IsMasterMix));
        OnPropertyChanged(nameof(FxReturnLevel));
        OnPropertyChanged(nameof(FxReturnDbText));
    }

    private static int ToSlot(object? p) => p is TrackRow r ? r.Slot : Convert.ToInt32(p);

    /// <summary>Rename the project = rename its folder (L-12 projects are folder-managed). Validates the L-12 name rules.</summary>
    public void RenameProject()
    {
        if (_project == null || IsBusy) return;

        // Renaming is a modification too — don't let it slip past the protect guard.
        bool onDiskProtected = false;
        try { onDiskProtected = ZdtFile.Load(Path.Combine(_project.FolderPath, DeviceDetect.ZdtName)).Protected; } catch { }
        if (onDiskProtected &&
            !_dlg.Ask("⚠ このプロジェクトはプロテクト（保護）されています。\n名前を変更してもよろしいですか？", "プロテクト確認", DialogKind.Warning))
            return;

        string current = ProjectName;
        var answer = _dlg.AskNewProject(new NewProjectRequest(current, ShowFormat: false, OkText: "OK",
            Title: "プロジェクト名の変更"));
        if (answer == null) return;

        string newName = answer.ProjectName;
        if (string.Equals(newName, current, StringComparison.Ordinal)) return;

        var parent = Directory.GetParent(_project.FolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (parent == null) return;
        string newFolder = Path.Combine(parent.FullName, newName);
        // Only the case differs: the folder Windows finds under the new name is this project itself.
        if (Directory.Exists(newFolder) && !string.Equals(newName, current, StringComparison.OrdinalIgnoreCase))
        {
            _dlg.Show($"同名のフォルダが既に存在します:\n{newFolder}", "変更できません", DialogKind.Warning);
            return;
        }

        try
        {
            StopPreview();
            _project.RequireOnDisk();
            if (Directory.Exists(_project.FolderPath))
                Directory.Move(_project.FolderPath, newFolder);
            _project.RenameFolderTo(newFolder); // re-point the project AND each track's file path
            FolderPath = newFolder;
            OnPropertyChanged(nameof(ProjectName));
            Shell?.RememberRecent(newFolder, DeviceKind.L12, replaces: Path.Combine(parent.FullName, current));
            Status = $"プロジェクト名を変更しました: {newName}";
        }
        catch (Exception ex)
        {
            _dlg.Show(ex.Message, "名前の変更エラー", DialogKind.Error);
        }
    }

    // ---- commands ----------------------------------------------------------

    private void NewProject()
    {
        // Device is already chosen (this is the L-12 view). Create an L-12 project directly.
        if (Shell?.ConfirmLeaveCurrent() == false) return; // the new project replaces the current one
        string? parent = _platform.Files.PickFolder("新規プロジェクトの作成先（親）フォルダを選択", FolderPickStart.ParentOf(_project?.FolderPath));
        if (parent == null) return;

        var answer = _dlg.AskNewProject(new NewProjectRequest(L12Project.SuggestFolderName(DateTime.Now)));
        if (answer == null) return;

        string folder = Path.Combine(parent, answer.ProjectName);
        if (Directory.Exists(folder))
        {
            _dlg.Show($"同名のフォルダが既に存在します:\n{folder}", "作成できません", DialogKind.Warning);
            return;
        }

        _project = L12Project.CreateNew(folder, answer.SampleRateHz);
        BindProject();
        _savedZdt = null; // brand-new project is unsaved
        Status = $"新規プロジェクトを作成しました（{answer.SampleRateHz / 1000.0:0.#}kHz・未保存）: {folder}";
    }

    private void OpenProject()
    {
        string? folder = _platform.Files.PickFolder("L-12 プロジェクトフォルダを選択（PRJDATA.ZDT を含む）", FolderPickStart.ParentOf(_project?.FolderPath));
        if (folder == null) return;

        // Opening another L-12 project replaces the current one, so unsaved changes are asked about
        // first. A folder of the other device goes through the shell, which asks on its own.
        if (DeviceDetect.FromFolder(folder) == DeviceKind.L12 && Shell?.ConfirmLeaveCurrent() == false) return;

        OpenPath(folder);
    }

    /// <summary>Open a project folder directly (used by the dialog and by a command-line path).</summary>
    public void OpenPath(string folder)
    {
        var kind = DeviceDetect.FromFolder(folder);
        if (kind == DeviceKind.R24) { Shell?.OpenProject(folder); return; } // shell switches views
        if (kind == DeviceKind.Unknown)
        {
            _dlg.Show("このフォルダには、プロジェクトのデータ（PRJDATA.ZDT）が見当たりませんでした。\n\n" +
                "プロジェクトのフォルダを選んで、もう一度お試しください。", "フォルダを確認してください", DialogKind.Information);
            return;
        }

        try
        {
            _project = L12Project.Load(folder);
            BindProject();
            _savedZdt = _project.ZdtOnDisk;
            int present = Tracks.Count(t => t.IsPresent);
            Status = $"読み込みました: {present} トラック。";
            Shell?.RememberRecent(folder, DeviceKind.L12);
        }
        catch (Exception)
        {
            _dlg.Show("このフォルダを L-12 プロジェクトとして開けませんでした。\n" +
                "プロジェクトのフォルダを選んでいるか、ご確認ください。", "開けませんでした", DialogKind.Information);
            return;
        }

        // Audio no track shows is easy to lose for good, so say it is there and how to get it back.
        IReadOnlyList<string> leftover;
        try { leftover = L12Project.LeftoverAudio(folder); } catch { return; }
        if (leftover.Count > 0)
            _dlg.Show("このプロジェクトのフォルダに、どのトラックにも表示されない音声ファイルが残っています。\n" +
                "削除予定のまま保存しなかったトラックか、途中で失敗した保存や入れ替えの音声です。\n\n" +
                string.Join("\n", leftover) + "\n\n" +
                "戻すには、エクスプローラーからトラックへドラッグして取り込んでください。\n" +
                "不要なら、エクスプローラーで削除してください（このツールは削除しません）。",
                "残っている音声ファイル", DialogKind.Information);
    }

    private void ImportTrack(int slot)
    {
        if (_project == null) return;
        var files = _platform.Files.PickWavFiles($"Track {ZdtFile.TrackLabels[slot]} に取り込む WAV を選択", multiple: false);
        if (files.Length == 0) return;
        string wav = files[0];

        try
        {
            _project.ImportTrack(slot, wav);
            if (PreviewSlot == slot) StopPreview(); // it was playing the file this one replaces
            RefreshTrack(slot);
            UpdateSampleRate(); // bit depth may become known from the imported WAV
            Status = $"Track {ZdtFile.TrackLabels[slot]} に取り込み予定: {Path.GetFileName(wav)}（保存で確定）";
        }
        catch (Exception ex)
        {
            _dlg.Show(ex.Message, "取り込みエラー", DialogKind.Warning);
        }
    }

    /// <summary>Confirm and swap two tracks (audio files + mixer settings). Called by drag-and-drop.</summary>
    public void RequestSwap(int srcSlot, int destSlot)
    {
        if (_project == null || IsBusy || srcSlot == destSlot) return;
        if (srcSlot < 0 || destSlot < 0) return;

        var ta = _project.TrackAt(srcSlot);
        var tb = _project.TrackAt(destSlot);
        if (ta.Stereo != tb.Stereo)
        {
            _dlg.Show("MonoとStereoのトラックは入れ替えできません（同じ種類同士のみ）。", "トラック入れ替え", DialogKind.Warning);
            return;
        }

        if (!_dlg.Ask($"Track {ta.Label} と Track {tb.Label} を入れ替えます。\n" +
                "音声ファイルとミキサー設定（フェーダー/パン/EQ/ミュート）を入れ替えます。\n" +
                "※ファイルの入れ替えは即時に適用され、ミキサー設定は保存で確定します。\n\nよろしいですか？", "トラック入れ替えの確認", DialogKind.Question))
            return;

        try
        {
            StopPreview();
            _project.SwapTracks(srcSlot, destSlot);
            foreach (var t in Tracks) t.Refresh();
            Channels[srcSlot].RefreshAll();
            Channels[destSlot].RefreshAll();
            Status = $"Track {ta.Label} と {tb.Label} を入れ替えました（保存で確定）。";
        }
        catch (Exception ex)
        {
            _dlg.Show(ex.Message, "入れ替えエラー", DialogKind.Warning);
        }
    }

    private void RemoveTrack(int slot)
    {
        if (_project == null) return;
        var tr = _project.TrackAt(slot);
        if (!tr.Present) return;
        if (!_dlg.Ask($"Track {tr.Label} を削除しますか？（保存時にファイルも削除されます）", "確認", DialogKind.Question)) return;
        if (PreviewSlot == slot) StopPreview();
        _project.RemoveTrack(slot);
        RefreshTrack(slot);
        UpdateSampleRate(); // bit depth may revert to unknown/default when tracks change
        Status = $"Track {tr.Label} を削除予定にしました（保存で確定）。";
    }

    public async Task<bool> SaveAsync()
    {
        if (_project == null || IsBusy) return false;

        string zdtPath = Path.Combine(_project.FolderPath, L12Project.ZdtName);

        // Overwrite confirmation when a project already exists at the destination.
        if (File.Exists(zdtPath))
        {
            if (!_dlg.Ask($"既存のプロジェクトを上書きします。\n{_project.FolderPath}\n\nよろしいですか？", "上書き確認", DialogKind.Warning))
                return false;

            // Extra confirmation ONLY if the project ON DISK is protected (i.e. we'd overwrite a
            // protected project). Newly enabling protect in this session must NOT trigger it.
            bool onDiskProtected = false;
            try { onDiskProtected = ZdtFile.Load(zdtPath).Protected; } catch { }
            if (onDiskProtected &&
                !_dlg.Ask("⚠ 保存先のプロジェクトはプロテクト（保護）されています。\n" +
                    "上書きすると保護された状態が失われます。\n\n本当に上書きしますか？", "プロテクト確認", DialogKind.Warning))
                return false;
        }

        // Caution when the destination isn't directly inside an L-12 bank folder (FOLDER01..10).
        if (!_bankWarnShown && !L12Project.IsUnderFolderBank(_project.FolderPath))
        {
            _bankWarnShown = true;
            _dlg.Show("保存先が L-12 の FOLDER01〜10 の直下ではありません。\n\n" +
                "このままでは L-12 本体のプロジェクト一覧には表示されません。\n" +
                "PC 上で作成し、あとで FOLDERxx フォルダの中へ移動する場合は問題ありません。", "保存先の確認", DialogKind.Information);
        }

        StopPreview(); // the player holds the track WAV open; Save may delete or rewrite it
        IsBusy = true;
        ProgressValue = 0;
        ProgressText = "保存を開始…";
        ProgressEta = "";
        try
        {
            var report = await Task.Run(() => _project.Save(MakeProgress()));
            FolderPath = _project.FolderPath;
            foreach (var t in Tracks) t.Refresh();
            UpdateSampleRate();
            _savedZdt = _project.ZdtOnDisk;
            Status = $"保存しました → {_project.FolderPath}  [{report}]";
            Shell?.RememberRecent(_project.FolderPath, DeviceKind.L12);
            return true;
        }
        catch (Exception ex)
        {
            _dlg.Show(ex.Message, "保存エラー", DialogKind.Error);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Save As: rename/copy the loaded project into a new folder as a separate project.</summary>
    private async Task SaveAsAsync()
    {
        if (_project == null || IsBusy) return;

        string? parent = _platform.Files.PickFolder("名前を付けて保存: 作成先（親）フォルダを選択", FolderPickStart.ParentOf(_project.FolderPath));
        if (parent == null) return;

        var answer = _dlg.AskNewProject(new NewProjectRequest(
            Path.GetFileName(_project.FolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), ShowFormat: false, OkText: "保存",
            Title: "名前を付けて保存"));
        if (answer == null) return;

        string folder = Path.Combine(parent, answer.ProjectName);
        if (Directory.Exists(folder))
        {
            _dlg.Show($"同名のフォルダが既に存在します:\n{folder}", "保存できません", DialogKind.Warning);
            return;
        }

        if (!L12Project.IsUnderFolderBank(folder))
            _dlg.Show("保存先が L-12 の FOLDER01〜10 の直下ではありません。\nL-12 の一覧に出すには FOLDERxx 内へ移動してください。", "保存先の確認", DialogKind.Information);

        StopPreview();
        IsBusy = true;
        ProgressValue = 0;
        ProgressText = "名前を付けて保存を開始…";
        ProgressEta = "";
        try
        {
            var report = await Task.Run(() => _project.SaveAs(folder, MakeProgress()));
            FolderPath = _project.FolderPath;
            _bankWarnShown = true; // already handled above for this location
            foreach (var t in Tracks) t.Refresh();
            _savedZdt = _project.ZdtOnDisk;
            Status = $"名前を付けて保存しました → {_project.FolderPath}  [{report}]";
            Shell?.RememberRecent(_project.FolderPath, DeviceKind.L12);
            if (report.OriginalWarning != null)
                _dlg.Show(report.OriginalWarning, "元のプロジェクトの確認", DialogKind.Warning);
        }
        catch (Exception ex)
        {
            _dlg.Show(ex.Message, "保存エラー", DialogKind.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---- binding helpers ---------------------------------------------------

    private void BindProject()
    {
        StopPreview();
        Tracks.Clear();
        Channels.Clear();
        _bankWarnShown = false;
        if (_project == null) { HasProject = false; return; }

        for (int i = 0; i < ZdtFile.TrackCount; i++)
            Channels.Add(new ChannelRow(_project.Zdt, i, () => _selectedMix));
        foreach (var tr in _project.Tracks)
            Tracks.Add(new TrackRow(tr) { Channel = Channels[tr.Slot] });
        SelectedChannel = Channels.Count > 0 ? Channels[0] : null;

        FolderPath = _project.FolderPath;
        HasProject = true;
        UpdateSampleRate();
        OnPropertyChanged(nameof(MasterLevel));
        OnPropertyChanged(nameof(MasterLevelDbText));
        OnPropertyChanged(nameof(MasterMute));
        OnPropertyChanged(nameof(FxReturnLevel));
        OnPropertyChanged(nameof(FxReturnDbText));
        OnPropertyChanged(nameof(IsProtected));
    }

    private void RefreshTrack(int slot) => Tracks.First(t => t.Slot == slot).Refresh();

    private void UpdateSampleRate()
    {
        if (_project == null) return;
        string khz = $"{_project.Zdt.SampleRateHz / 1000.0:0.0} kHz";
        SampleRateText =
            _project.HasMixedBitDepth ? $"{khz} / 16・24 bit 混在"
            : _project.BitDepth is int bits ? $"{khz} / {bits} bit"
            : khz;
    }

    /// <summary>Drag-and-drop entry point from the view.</summary>
    public void DropFilesOnTrack(int slot, string[] files)
    {
        if (_project == null || IsBusy || files.Length == 0) return;
        try
        {
            _project.ImportTrack(slot, files[0]);
            if (PreviewSlot == slot) StopPreview();
            RefreshTrack(slot);
            UpdateSampleRate(); // bit depth may become known from the imported WAV
            Status = $"Track {ZdtFile.TrackLabels[slot]} に取り込み予定: {Path.GetFileName(files[0])}（保存で確定）";
        }
        catch (Exception ex)
        {
            _dlg.Show(ex.Message, "取り込みエラー", DialogKind.Warning);
        }
    }
}
