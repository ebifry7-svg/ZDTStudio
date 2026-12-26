using System.IO;
using R24.Core;
using ZDT.Shared;

namespace L12.App;

/// <summary>Row in an R24 track tab; a view over one <see cref="R24Track"/> slot.</summary>
public sealed class R24TrackRow : ObservableObject
{
    private readonly R24Track _t;
    public R24TrackRow(R24Track t) => _t = t;

    public int Index => _t.Index;
    public int Number => _t.Number;

    /// <summary>"1/2" for a stereo pair, "3" for mono — reflects current assignment.</summary>
    public string Label => $"TRACK {_t.Label}";

    public bool IsStereo => _t.IsStereo;
    public bool IsStereoRightHalf => _t.IsStereoRightHalf;

    /// <summary>Designated a LOOP track on the R24 itself — playable and movable, but not re-fillable.</summary>
    public bool IsLoop => _t.IsLoop;

    /// <summary>Shown dimmed: a stereo right half, or a LOOP track whose content we won't touch.</summary>
    public bool IsDisabled => _t.IsStereoRightHalf || _t.IsLoop;

    /// <summary>
    /// Whether this row takes part in track moves. A LOOP track MAY be moved — the device does it and
    /// carries the loop flag with the audio — so this is wider than <see cref="IsDisabled"/>.
    /// </summary>
    public bool CanMove => !_t.IsStereoRightHalf;

    private bool _isSelected;
    /// <summary>Highlighted when this track is the selected one (synced with the mixer strip).</summary>
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private bool _isClick;
    /// <summary>True when the click is currently routed to this track (or its stereo pair's odd side).</summary>
    public bool IsClick
    {
        get => _isClick;
        set { if (Set(ref _isClick, value)) OnPropertyChanged(nameof(ClickToolTip)); }
    }

    /// <summary>Click can be routed to any WAV-assigned track (odd side for a pair) — never a right half.</summary>
    public bool CanAssignClick => _t.Present && !IsDisabled;

    /// <summary>The click indicator/control appears on every WAV-assigned track.</summary>
    public bool ClickVisible => CanAssignClick;

    public string ClickToolTip => IsClick
        ? "このトラックがクリックに割り当てられています"
        : "このトラックをクリックに割り当て";

    public bool IsPresent => _t.Present;
    public bool CanImport => !IsDisabled;
    public bool CanRemove => _t.IsAssigned && !IsDisabled;

    /// <summary>A WAV is assigned but AUDIO\ does not hold it. Saving keeps the assignment.</summary>
    public bool IsMissing => _t.IsMissing;

    public string StatusGlyph => _t.IsLoop ? "∞" : _t.IsStereoRightHalf ? "↳" : _t.Present ? "●" : _t.IsMissing ? "!" : "○";

    /// <summary>Explains a locked row; null when the row's content is editable.</summary>
    public string? LockedReason => _t.IsLoop
        ? "R24本体で「LOOPトラック」に指定されています。内容の変更はできません（入れ替えは可能／指定の解除は実機で）。"
        : null;

    /// <summary>Tooltip on the filename area — the lock reason wins over the take hint.</summary>
    public string NameToolTip => LockedReason ?? "右クリックでテイク選択";


    public string Kind
    {
        get
        {
            if (_t.IsStereoRightHalf) return $"Stereo {_t.Number - 1}/{_t.Number} (R)";
            string kind = _t.Present ? (_t.Info == null ? "Unknown" : _t.IsStereo ? "Stereo" : "Mono")
                                     : _t.IsMissing ? "Missing"
                                     : _t.IsOddNumber ? "Empty (Mono/Stereo)" : "Empty (Mono)";
            return _t.IsLoop ? $"{kind} · LOOP" : kind;
        }
    }

    public string FormatText
    {
        get
        {
            var i = _t.Info;
            if (_t.IsStereoRightHalf) return "";
            if (i == null) return _t.Present ? "(不明な形式)" : _t.IsMissing ? "WAVが見つかりません（割り当ては残ります）" : "—";
            return $"{i.SampleRate / 1000.0:0.0}kHz / {i.BitsPerSample}bit / {i.Channels}ch";
        }
    }

    public string LengthText
    {
        get
        {
            var i = _t.Info;
            if (i == null) return "";
            var ts = TimeSpan.FromSeconds(i.Seconds);
            return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
        }
    }

    /// <summary>True while an import is queued for this slot (committed on the next save).</summary>
    public bool IsPendingImport => _t.ImportSource != null;

    /// <summary>
    /// The WAV this slot will hold: a queued import first (under the name it will be saved as), then
    /// the live assignment, and only then the name last written to PRJDATA. Showing the live state
    /// means an import or a take switch appears on the filename line straight away.
    /// </summary>
    public string RecordedName =>
        _t.ImportSource != null ? (_t.ImportTargetName ?? Path.GetFileName(_t.ImportSource))
        : _t.ExistingPath != null ? Path.GetFileName(_t.ExistingPath)
        : _t.RecordedName;

    /// <summary>Note shown while an import is pending — flags an auto-rename without eating the row.</summary>
    public string? PendingSource
    {
        get
        {
            if (_t.ImportSource == null) return null;
            return IsPendingRenamed ? "取り込み予定（改名）" : "取り込み予定";
        }
    }

    /// <summary>True when the incoming file had to be saved under a different name (name already in AUDIO).</summary>
    private bool IsPendingRenamed =>
        _t.ImportSource != null && _t.ImportTargetName != null &&
        !string.Equals(Path.GetFileName(_t.ImportSource), _t.ImportTargetName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Full story behind the pending import (tooltip): the source path, and any rename.</summary>
    public string? PendingDetail =>
        _t.ImportSource == null ? null
        : IsPendingRenamed
            ? $"取り込み元: {_t.ImportSource}\n同じ名前のファイルがプロジェクト内にあるため、" +
              $"'{_t.ImportTargetName}' として保存します（既存のファイルは変更しません）。"
            : $"取り込み元: {_t.ImportSource}";

    // ---- preview ----
    /// <summary>Local WAV to preview: what the slot will hold, so a queued import wins over the current file.</summary>
    public string? PreviewPath => _t.ImportSource ?? _t.ExistingPath;
    public bool CanPreview => !_t.IsStereoRightHalf && PreviewPath != null;

    /// <summary>Track length from the WAV header (0 if unknown). Lets the seek bar get its range immediately.</summary>
    public double DurationSec => _t.Info?.Seconds ?? 0;

    private bool _isPreviewing;
    public bool IsPreviewing { get => _isPreviewing; set => Set(ref _isPreviewing, value); }

    private string _transportGlyph = "▶";
    public string TransportGlyph { get => _transportGlyph; set => Set(ref _transportGlyph, value); }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(IsStereo));
        OnPropertyChanged(nameof(IsStereoRightHalf));
        OnPropertyChanged(nameof(IsLoop));
        OnPropertyChanged(nameof(IsDisabled));
        OnPropertyChanged(nameof(CanMove));
        OnPropertyChanged(nameof(LockedReason));
        OnPropertyChanged(nameof(NameToolTip));
        OnPropertyChanged(nameof(IsPresent));
        OnPropertyChanged(nameof(IsMissing));
        OnPropertyChanged(nameof(CanImport));
        OnPropertyChanged(nameof(CanRemove));
        OnPropertyChanged(nameof(StatusGlyph));
        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(FormatText));
        OnPropertyChanged(nameof(LengthText));
        OnPropertyChanged(nameof(RecordedName));
        OnPropertyChanged(nameof(IsPendingImport));
        OnPropertyChanged(nameof(PendingSource));
        OnPropertyChanged(nameof(PendingDetail));
        OnPropertyChanged(nameof(PreviewPath));
        OnPropertyChanged(nameof(CanPreview));
        OnPropertyChanged(nameof(CanAssignClick));
        OnPropertyChanged(nameof(ClickVisible));
    }
}

/// <summary>
/// One vertical fader strip in the R24 mixer; a view over one track's fader in PRJDATA.
/// A stereo pair is edited from its ODD strip (writes both halves); the even (right-half)
/// strip is shown greyed with its raw value.
/// </summary>
public sealed class R24MixerStrip : ObservableObject
{
    private readonly R24Project _project;
    private readonly R24Track _t;

    public R24MixerStrip(R24Project project, R24Track track)
    {
        _project = project;
        _t = track;
    }

    public int Index => _t.Index;

    /// <summary>
    /// The strip for the next slot, wired up by the view model. A stereo pair's two halves always hold
    /// the same fader value, so moving the odd strip has to make the right half follow on screen too.
    /// </summary>
    public R24MixerStrip? NextStrip { get; set; }

    /// <summary>Strip header: "3/4" for a stereo pair's odd strip, "↳" for its right half, else the number.</summary>
    public string StripLabel =>
        _t.IsStereoRightHalf ? "↳" : _t.IsStereo ? $"{_t.Number}/{_t.Number + 1}" : _t.Number.ToString();

    public bool IsRightHalf => _t.IsStereoRightHalf;

    /// <summary>A LOOP track's strip is read-only too — the whole slot belongs to the device.</summary>
    public bool IsEditable => !_t.IsStereoRightHalf && !_t.IsLoop;

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    /// <summary>Raw fader 0..127 (device default/unity = 100). A stereo pair writes both halves.</summary>
    public int Fader
    {
        get => _project.Zdt.GetFader(_t.Index);
        set
        {
            if (!IsEditable) return;
            int v = Math.Clamp(value, 0, 127);
            if (_project.Zdt.GetFader(_t.Index) == v) return;
            _project.Zdt.SetFader(_t.Index, v);
            if (_t.IsStereo && _t.Index + 1 < R24ZdtFile.TrackCount)
            {
                _project.Zdt.SetFader(_t.Index + 1, v); // keep the linked pair moving together
                NextStrip?.Refresh();                   // ...on screen as well as in the data
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(FaderDbShort));
        }
    }

    /// <summary>Provisional dB text (anchors: 100 = 0 dB, 127 = +12 dB — hardware-confirmed).</summary>
    public string FaderDbShort => R24FaderScale.ToTextShort(Fader);

    public void Refresh()
    {
        OnPropertyChanged(nameof(StripLabel));
        OnPropertyChanged(nameof(IsRightHalf));
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(Fader));
        OnPropertyChanged(nameof(FaderDbShort));
    }
}

/// <summary>ViewModel for the R24 project window: 24 tracks shown as 8×3 tabs, no mixer.</summary>
public sealed class R24MainViewModel : ObservableObject
{
    private R24Project? _project;
    private bool _isNewProject; // when true, Save also (re)points SYS\ZOOM.ZDT at this project

    public System.Collections.ObjectModel.ObservableCollection<R24TrackRow> Tab1 { get; } = new();
    public System.Collections.ObjectModel.ObservableCollection<R24TrackRow> Tab2 { get; } = new();
    public System.Collections.ObjectModel.ObservableCollection<R24TrackRow> Tab3 { get; } = new();

    // Mixer fader strips, tabbed 8-per-tab to mirror the track tabs.
    public System.Collections.ObjectModel.ObservableCollection<R24MixerStrip> StripTab1 { get; } = new();
    public System.Collections.ObjectModel.ObservableCollection<R24MixerStrip> StripTab2 { get; } = new();
    public System.Collections.ObjectModel.ObservableCollection<R24MixerStrip> StripTab3 { get; } = new();

    /// <summary>Shared tab index — the track section and the mixer section always show the same 8 tracks.</summary>
    private int _selectedTabIndex;
    public int SelectedTabIndex { get => _selectedTabIndex; set => Set(ref _selectedTabIndex, value); }

    private readonly List<R24TrackRow> _rows = new();
    private readonly List<R24MixerStrip> _strips = new();

    public RelayCommand NewCommand { get; }
    public RelayCommand OpenCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand SaveAsCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand PreviewCommand { get; }
    public RelayCommand PreviewStopCommand { get; }
    public RelayCommand ClickAssignCommand { get; }

    private readonly IPlatform _platform;
    private readonly IDialogService _dlg;

    public R24MainViewModel(IPlatform platform)
    {
        _platform = platform;
        _dlg = platform.Dialogs;
        _player = platform.CreateAudioPreview();

        NewCommand = new RelayCommand(_ => NewProject(), _ => !IsBusy);
        OpenCommand = new RelayCommand(_ => OpenProject(), _ => !IsBusy);
        SaveCommand = new RelayCommand(async _ => await SaveAsync(), _ => HasProject && !IsBusy);
        SaveAsCommand = new RelayCommand(async _ => await SaveAsAsync(), _ => HasProject && !IsBusy);
        ImportCommand = new RelayCommand(p => ImportTrack(p as R24TrackRow), _ => !IsBusy); // the busy overlay does not stop the keyboard
        RemoveCommand = new RelayCommand(p => RemoveTrack(p as R24TrackRow), _ => !IsBusy);
        PreviewCommand = new RelayCommand(p =>
        {
            if (p is not R24TrackRow r || !r.CanPreview) return;
            if (r.Index == PreviewSlot) TogglePreview(); else StartPreview(r);
        }, _ => !IsBusy);
        PreviewStopCommand = new RelayCommand(_ => StopPreview());
        ClickAssignCommand = new RelayCommand(p => AssignClick(p as R24TrackRow));
        InitPreview();
    }

    // ---- click assignment (PRJDATA 0x26FC selector; 0x26F0 = mode) ----------

    /// <summary>
    /// Route the click to this track. Click is always on exactly one track (0x26FC); there is no
    /// clean "off" until OFF-mode is hardware-confirmed, so this MOVES the click. We write only the
    /// selector (0x26FC); the MODE (0x26F0) is preserved when the project already has an active click
    /// and set to the default (PLAY) when it doesn't — so an edited project keeps its REC/PLAY mode.
    /// </summary>
    /// <summary>
    /// The click mode the project was loaded with, when it was an active one (1 or 3). Turning the
    /// click off writes 0, and re-assigning restores THIS value rather than the generic default — so
    /// a project the device set to PLAY&amp;REC doesn't silently come back as PLAY (user spec).
    /// </summary>
    private int? _loadedClickMode;

    private void AssignClick(R24TrackRow? row)
    {
        if (_project == null || row == null || !row.CanAssignClick) return;
        var zdt = _project.Zdt;

        // Clicking the track that already holds the click releases it (mode -> OFF).
        if (row.IsClick)
        {
            if (!_dlg.Ask($"TRACK {TrackLabel(row)} のクリック割り当てを解除しますか？\n" +
                    "クリックはオフになり、このトラックはクリック用の占有から外れます\n" +
                    "（トラックとWAVはそのまま残ります）。", "クリックの解除", DialogKind.Question))
                return;
            // Clears mode AND designation — see R24Project.ReleaseClick.
            _project.ReleaseClick();
            Status = $"TRACK {TrackLabel(row)} のクリックを解除しました（保存で確定）。";
            RefreshClickMarks();
            return;
        }

        // Confirm only when moving the click off a track that has a WAV assigned (a real, active
        // assignment). A default/empty designation (e.g. fresh project pointing at empty 23/24) just moves.
        int curIdx = ClickTrackIndexIfActive();
        if (curIdx >= 0 && Row(curIdx) is { } cur && (cur.IsPresent || cur.IsMissing))
        {
            if (!_dlg.Ask($"クリックは現在 TRACK {TrackLabel(cur)} に割り当てられています。\nTRACK {TrackLabel(row)} に変更しますか？", "クリックの変更", DialogKind.Question))
                return;
        }

        _project.PointClickAt(row.Index);
        RefreshAllRows(); // that may have read a header anew
        row = Row(zdt.ClickTrackIndex) ?? row; // and found the track to be the right side of a pair
        // Keep an already-active project mode; otherwise restore the loaded one, else the default.
        if (!zdt.ClickModeIsActive)
            zdt.ClickMode = _loadedClickMode ?? R24ZdtFile.ClickModeDefault;

        // The device multiplies the click volume by this track's fader, so a pulled-down track makes
        // the click inaudible. Offer to fix it rather than doing it behind the user's back — they may
        // have set that fader deliberately.
        bool raised = false;
        if (_project.IsFaderBelowUnity(row.Index))
        {
            int faderNow = _project.FaderOf(row.Index);
            if (_dlg.Ask($"TRACK {TrackLabel(row)} のフェーダーが {R24FaderScale.ToText(faderNow)} です。\n" +
                    "クリックの音量はトラックのフェーダーと掛け合わされるため、このままでは\n" +
                    "クリックが小さい／聞こえない場合があります。\n\nフェーダーを 0.0 dB（100）に上げますか？", "クリックの音量", DialogKind.Information))
            {
                _project.RaiseFaderToUnity(row.Index);
                foreach (var s in _strips) s.Refresh();
                raised = true;
            }
        }

        // Same trap one level up: the click's own volume can be 0, and we show it nowhere. Ask before
        // touching it, exactly as with the fader — but only for 0, which cannot be a deliberate setting.
        bool volumeRestored = false;
        if (_project.IsClickVolumeSilent)
        {
            if (_dlg.Ask("このプロジェクトのクリック音量が 0 になっています。\n" +
                    "このままではフェーダーを上げてもクリックは鳴りません。\n\n" +
                    $"クリック音量を既定の {R24ZdtFile.ClickVolumeDefault} に戻しますか？", "クリックの音量", DialogKind.Information))
            {
                _project.RestoreClickVolumeToDefault();
                volumeRestored = true;
            }
        }

        Status = $"TRACK {TrackLabel(row)} をクリックに割り当てました" +
                 (raised ? "（フェーダーを 0.0 dB に設定）" : "") +
                 (volumeRestored ? $"（クリック音量を {R24ZdtFile.ClickVolumeDefault} に設定）" : "") +
                 "（保存で確定）。";
        RefreshClickMarks();
    }

    /// <summary>
    /// A WAV has just landed on the empty track the click points at, so the R24 would play it as the
    /// metronome. Offer to release the click; keeping it makes the WAV the click on purpose. A file
    /// named like a click is taken to be meant for it.
    /// </summary>
    /// <param name="wasEmpty"><see cref="R24Project.HasEmptyClickSlot"/> from before the slot was filled.</param>
    private void AskAboutClickSlot(int index, bool wasEmpty, bool byName = true)
    {
        if (!wasEmpty || !_project!.IsOnClickSlot(index) || Row(index) is not { } row) return;
        if (!(byName && R24Project.LooksLikeClick(row.RecordedName)) &&
            _dlg.Ask($"TRACK {TrackLabel(row)} は、このプロジェクトでクリック用に指定されているトラックです。\n" +
                $"このままでは '{row.RecordedName}' がクリックの音として鳴ります。\n\n" +
                "クリックの指定を解除しますか？\n（「いいえ」= このWAVをクリックとして使う）", "クリック用のトラック", DialogKind.Question))
            _project.ReleaseClick();
        else
            _project.PointClickAt(index);
        RefreshClickMarks();
    }

    private static string TrackLabel(R24TrackRow r) => r.IsStereo ? $"{r.Number}/{r.Number + 1}" : r.Number.ToString();

    /// <summary>
    /// 0-based index the click is currently (actively) routed to, or -1 (mode inactive / decode fails). For one on
    /// the right side of a pair, the pair: that has the mark and the button.
    /// </summary>
    private int ClickTrackIndexIfActive()
    {
        if (_project == null || !_project.Zdt.ClickModeIsActive) return -1;
        int i = _project.Zdt.ClickTrackIndex;
        return i > 0 && _project.TrackAt(i).IsStereoRightHalf ? i - 1 : i;
    }

    /// <summary>
    /// Mark the click row: active mode (0x26F0 ∈ {1,2,3}) AND the 0x26FC-designated track actually holds
    /// a WAV. This finally recognises PLAY&amp;REC (mode 1) projects, and won't badge an empty default slot.
    /// </summary>
    private void RefreshClickMarks()
    {
        int clickIndex = ClickTrackIndexIfActive();
        if (clickIndex >= 0 && Row(clickIndex) is not { IsPresent: true }) clickIndex = -1; // designated track has no WAV
        foreach (var r in _rows) r.IsClick = r.Index == clickIndex;
    }

    // ---- track/mixer selection sync ----------------------------------------

    /// <summary>Select a track by index: highlights its row AND its mixer strip, and fronts their shared tab.</summary>
    public void SelectIndex(int index)
    {
        if ((uint)index >= R24ZdtFile.TrackCount) return;
        SelectedTabIndex = index / 8;
        foreach (var r in _rows) r.IsSelected = r.Index == index;
        foreach (var s in _strips) s.IsSelected = s.Index == index;
    }

    /// <summary>Set by the shell so cross-device Open and recents route through it.</summary>
    public IShellHost? Shell { get; set; }

    /// <summary>PRJDATA bytes as of the last load/save, to detect unsaved ZDT edits (e.g. protect).</summary>
    private byte[]? _savedZdt;

    /// <summary>Unsaved = queued imports/removals/swaps, or a ZDT edit (protect) not yet written.</summary>
    public bool HasUnsavedChanges()
    {
        if (_project == null) return false;
        if (_project.HasPendingFileChanges || _pointerPending) return true;
        if (_savedZdt == null) return true; // brand-new project not yet saved
        return !_project.Zdt.ToBytes().AsSpan().SequenceEqual(_savedZdt);
    }

    /// <summary>Keeps other windows from opening the project's folder. Null without a project, and while the user is elsewhere.</summary>
    private OpenFolder? _folder;

    /// <summary>
    /// Hold a folder whose project is to replace the current one. The current one's own hold passes on when it
    /// is the same folder. Throws when another window has it.
    /// </summary>
    private OpenFolder HoldNext(string folder)
    {
        if (_folder?.Covers(folder) != true) return OpenFolder.Take(folder);
        var same = _folder;
        _folder = null; // or closing the project would let go of it
        return same;
    }

    /// <summary>What was held for nothing goes back: to the project if that is still the one open, else free.</summary>
    private void DropNext(OpenFolder? next)
    {
        if (next == null) return;
        if (_project != null && _folder == null && next.Covers(_project.FolderPath)) _folder = next;
        else next.Dispose();
    }

    /// <summary>The project has moved to the folder held in <paramref name="next"/> (null: it is the same one).</summary>
    private void MoveHold(ref OpenFolder? next)
    {
        if (next == null) return;
        _folder?.Dispose();
        (_folder, next) = (next, null);
    }

    public void LetGoOfFolder()
    {
        _folder?.Dispose();
        _folder = null;
    }

    public void TakeFolderBack()
    {
        if (_project == null || _folder != null) return;
        try { _folder = OpenFolder.Take(_project.FolderPath); }
        catch (InvalidOperationException ex)
        {
            CloseProject();
            _dlg.Show(ex.Message, "別の画面で開いています", DialogKind.Information);
            return;
        }
        // Another window may have saved there meanwhile: go on from that. (Nothing is unsaved here, see LeaveCurrent.)
        if (HasUnsavedChanges() || !_project.IsOutdated()) return;
        string folder = _project.FolderPath;
        if (DeviceDetect.FromFolder(folder) == DeviceKind.L12)
        {
            // Not OpenPath: that goes to the other view, whose own project may have been exchanged as well.
            CloseProject();
            Status = $"開いていたプロジェクトの場所が、別の機種のプロジェクトに替わっていたため、閉じました: {folder}";
            return;
        }
        OpenPath(folder);
    }

    /// <summary>Close the project without saving: the user chose to discard its changes.</summary>
    public void CloseProject()
    {
        StopPreview();
        if (_project?.Discard() is { } warning)
            _dlg.Show(warning, "破棄したプロジェクトの確認", DialogKind.Warning);
        _project = null;
        LetGoOfFolder(); // not before the files are back in place
        _pointerPending = false;
        _savedZdt = null;
        BindProject();
        FolderPath = "";
        ProjectName = "";
        OnPropertyChanged(nameof(IsProtected));
        Status = "R24プロジェクトを開く / 新規作成してください。";
    }

    /// <summary>Project protect (PRJDATA 0x30). Prevents overwrite/erase on the R24.</summary>
    public bool IsProtected
    {
        get => _project?.Zdt.Protected ?? false;
        set { if (_project != null) { _project.Zdt.Protected = value; OnPropertyChanged(); } }
    }

    private bool _hasProject;
    public bool HasProject { get => _hasProject; private set => Set(ref _hasProject, value); }

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) _platform.Commands.RefreshAll(); } }

    private string _status = "R24プロジェクトを開く / 新規作成してください。";
    public string Status { get => _status; set => Set(ref _status, value); }

    private string _folderPath = "";
    public string FolderPath { get => _folderPath; private set => Set(ref _folderPath, value); }

    private string _projectName = "";
    public string ProjectName { get => _projectName; private set => Set(ref _projectName, value); }

    // ---- progress overlay --------------------------------------------------

    private double _progressValue;
    public double ProgressValue { get => _progressValue; set => Set(ref _progressValue, value); }
    private string _progressText = "";
    public string ProgressText { get => _progressText; set => Set(ref _progressText, value); }
    private string _progressEta = "";
    public string ProgressEta { get => _progressEta; set => Set(ref _progressEta, value); }

    private IProgress<R24SaveProgress> MakeProgress()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        return new Progress<R24SaveProgress>(p =>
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

    // ---- new / open --------------------------------------------------------

    private void NewProject()
    {
        if (Shell?.ConfirmLeaveCurrent() == false) return; // the new project replaces the current one
        string? parent = _platform.Files.PickFolder("新規R24プロジェクトの作成先（PROJECT）フォルダを選択", FolderPickStart.ParentOf(_project?.FolderPath));
        if (parent == null) return;

        var answer = _dlg.AskR24NewProject(new NewProjectRequest("", ShowFormat: true));
        if (answer == null) return;

        string folder = Path.Combine(parent, answer.ProjectName);
        if (Directory.Exists(folder))
        {
            _dlg.Show($"同名のフォルダが既に存在します:\n{folder}", "作成できません", DialogKind.Warning);
            return;
        }

        if (!string.Equals(Path.GetFileName(parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                R24Card.ProjectDir, StringComparison.OrdinalIgnoreCase))
        {
            _dlg.Show("作成先が R24 の PROJECT フォルダ直下ではありません。\n\n" +
                "このままでは R24 本体のプロジェクト一覧に表示されない場合があります。\n" +
                "PC 上で作成し、あとで PROJECT フォルダの中へ移動する場合は問題ありません。", "作成先の確認", DialogKind.Information);
        }

        OpenFolder next;
        try { next = HoldNext(folder); }
        catch (InvalidOperationException ex)
        {
            _dlg.Show(ex.Message, "別の画面で開いています", DialogKind.Warning);
            return;
        }
        CloseProject();
        _folder = next;
        _project = R24Project.CreateNew(folder, answer.SampleRateHz);
        _isNewProject = true;
        BindProject();
        _savedZdt = null; // brand-new project is unsaved
        Status = $"新規R24プロジェクトを作成しました（{answer.SampleRateHz / 1000.0:0.#}kHz・未保存）: {folder}";
    }

    private void OpenProject()
    {
        string? folder = _platform.Files.PickFolder("R24 プロジェクトフォルダを選択（PRJDATA.ZDT を含む）", FolderPickStart.ParentOf(_project?.FolderPath));
        if (folder == null) return;
        // Opening another R24 project replaces the current one, so unsaved changes are asked about
        // first. A folder of the other device goes through the shell, which asks on its own.
        if (DeviceDetect.FromFolder(folder) == DeviceKind.R24 && Shell?.ConfirmLeaveCurrent() == false) return;
        OpenPath(folder);
    }

    /// <summary>Rename the project = rename its folder (R24 projects are folder-managed). Validates R24 name rules
    /// and keeps SYS\ZOOM.ZDT consistent (folder renames shift the alphabetical index it stores).</summary>
    public void RenameProject()
    {
        if (_project == null || IsBusy) return;

        // Renaming is a modification too — don't let it slip past the protect guard.
        bool onDiskProtected = false;
        if (_project.IsSaved) // else what is there is not ours
            try { onDiskProtected = R24ZdtFile.Load(Path.Combine(_project.FolderPath, R24Project.ZdtName)).Protected; } catch { }
        if (onDiskProtected &&
            !_dlg.Ask("⚠ このプロジェクトはプロテクト（保護）されています。\n名前を変更してもよろしいですか？", "プロテクトの確認", DialogKind.Warning))
            return;

        string current = ProjectName;
        var answer = _dlg.AskR24NewProject(new NewProjectRequest(current, ShowFormat: false, OkText: "OK",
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

        OpenFolder? next = null;
        try
        {
            StopPreview();
            _project.RequireOnDisk(forRename: true);
            if (_folder?.Covers(newFolder) != true) next = OpenFolder.Take(newFolder);
            bool saved = _project.IsSaved; // before that, a folder found there is someone else's
            if (saved && Directory.Exists(_project.FolderPath))
                Directory.Move(_project.FolderPath, newFolder);
            bool infoToo = _project.RenameFolderTo(newFolder); // re-point the project AND each track's AUDIO path
            MoveHold(ref next);
            FolderPath = newFolder;
            ProjectName = newName;
            if (saved)
            {
                if (!_pointerPending) (_pointerPending, _pointerWas) = (true, current);
                UpdateCardPointer();
                Shell?.RememberRecent(newFolder, DeviceKind.R24, replaces: Path.Combine(parent.FullName, current));
            }
            Status = $"プロジェクト名を変更しました: {newName}";
            if (!infoToo)
                _dlg.Show("プロジェクト名は変更しましたが、AUDIO\\PRJINFO.TXT（トラックの一覧）の中の名前を書き換えられませんでした。\n\n" +
                    "ほかのソフトがこのファイルを開いている場合や、ファイルが読み取り専用の場合は、それを直してから保存してください。保存のときに書き換えます。",
                    "名前の変更の後始末", DialogKind.Warning);
        }
        catch (Exception ex)
        {
            _dlg.Show(ex.Message, "名前の変更エラー", DialogKind.Error);
        }
        finally { next?.Dispose(); }
    }

    public void OpenPath(string folder)
    {
        var kind = DeviceDetect.FromFolder(folder);
        if (kind == DeviceKind.L12) { Shell?.OpenProject(folder); return; } // shell switches views
        if (kind == DeviceKind.Unknown)
        {
            _dlg.Show("このフォルダには、プロジェクトのデータ（PRJDATA.ZDT）が見当たりませんでした。\n\n" +
                "プロジェクトのフォルダを選んで、もう一度お試しください。", "フォルダを確認してください", DialogKind.Information);
            return;
        }

        OpenFolder? next = null;
        try
        {
            next = HoldNext(folder);
            R24Project.Load(folder);            // one that cannot be opened leaves the current one alone
            CloseProject();
            _project = R24Project.Load(folder);
            (_folder, next) = (next, null);
            _isNewProject = false;
            BindProject();
            _savedZdt = _project.ZdtOnDisk;
            int present = _rows.Count(r => r.IsPresent && !r.IsStereoRightHalf);
            var missing = _rows.Where(r => r.IsMissing).Select(r => r.Number).ToList();
            Status = $"読み込みました: {present} トラックに割り当てあり。" +
                     (missing.Count > 0 ? $"（WAVが見つからないトラック: {string.Join(", ", missing)}）" : "");
            Shell?.RememberRecent(folder, DeviceKind.R24);
        }
        catch (Exception ex)
        {
            // InvalidOperationException: another window has it open, or is saving it.
            _dlg.Show(ex is InvalidOperationException ? ex.Message : "このフォルダを R24 プロジェクトとして開けませんでした。\n" +
                "プロジェクトのフォルダを選んでいるか、ご確認ください。", "開けませんでした", DialogKind.Information);
        }
        finally { DropNext(next); }
    }

    private void BindProject()
    {
        _rows.Clear();
        _strips.Clear();
        Tab1.Clear(); Tab2.Clear(); Tab3.Clear();
        StripTab1.Clear(); StripTab2.Clear(); StripTab3.Clear();
        if (_project == null) { HasProject = false; return; }

        // Remember an active click mode so releasing (-> 0) and re-assigning restores the project's
        // own timing rather than forcing the generic default.
        _loadedClickMode = _project.Zdt.ClickModeIsActive ? _project.Zdt.ClickMode : null;

        foreach (var t in _project.Tracks)
        {
            var row = new R24TrackRow(t);
            _rows.Add(row);
            var strip = new R24MixerStrip(_project, t);
            _strips.Add(strip);
            if (t.Index < 8) { Tab1.Add(row); StripTab1.Add(strip); }
            else if (t.Index < 16) { Tab2.Add(row); StripTab2.Add(strip); }
            else { Tab3.Add(row); StripTab3.Add(strip); }
        }
        // Let each strip reach the one to its right, so a stereo pair's halves move together on screen.
        for (int i = 0; i + 1 < _strips.Count; i++) _strips[i].NextStrip = _strips[i + 1];

        FolderPath = _project.FolderPath;
        ProjectName = Path.GetFileName(_project.FolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        HasProject = true;
        SelectedTabIndex = 0;
        OnPropertyChanged(nameof(IsProtected));
        RefreshClickMarks();

        // A name the R24 can't hold means that track won't play on the device. It can only have got
        // there from a tool (ours, before the check existed) — say so rather than let it look fine.
        if (_project.InvalidAssignedNames is { Count: > 0 } bad)
            _dlg.Show("次のトラックには、R24が扱えない文字を含むファイル名が割り当てられています。\n" +
                "このままでは実機で再生できません。取り込み直して、使える名前を付けてください。\n\n" +
                string.Join("\n", bad), "R24で使えないファイル名", DialogKind.Warning);
    }

    private void RefreshAllRows()
    {
        foreach (var r in _rows) r.Refresh();
        foreach (var s in _strips) s.Refresh(); // stereo state / labels follow track changes
        RefreshClickMarks();
    }
    private R24TrackRow? Row(int index) => _rows.FirstOrDefault(r => r.Index == index);

    // ---- import / remove ---------------------------------------------------

    private void ImportTrack(R24TrackRow? row)
    {
        if (_project == null || row == null || !row.CanImport) return;
        var files = _platform.Files.PickWavFiles($"TRACK {row.Number:D2} に取り込む WAV を選択（複数選択で一括取り込み）", multiple: true);
        if (files.Length == 0) return;
        // Same rule as drag & drop: several files are auto-assigned to free tracks.
        if (files.Length > 1) { DropFilesBulk(files); return; }
        TryImport(row.Index, files[0]);
    }

    private void TryImport(int index, string wavPath)
    {
        bool clickSlotEmpty = _project!.HasEmptyClickSlot;
        try
        {
            string saved = _project!.ImportTrack(index, wavPath);
            AfterImport(index, clickSlotEmpty);
            Status = $"TRACK {index + 1:D2} に取り込み予定: {saved}（保存で確定）";
        }
        catch (R24InvalidWavNameException ex)
        {
            RefreshAllRows(); // that may have read a header anew
            // The name is unusable on the device, but the audio is fine — offer a name we can write
            // rather than turning the user away. See R24Project.ValidateWavFileName.
            string? chosen = _dlg.AskWavName(new WavNameRequest(ex.SourcePath, ex.Message,
                R24Project.SuggestWavFileName(Path.GetFileName(wavPath), $"TRACK{index + 1:D2}")));
            if (chosen == null) return;
            try
            {
                string saved = _project!.ImportTrack(index, wavPath, chosen);
                AfterImport(index, clickSlotEmpty);
                Status = $"TRACK {index + 1:D2} に取り込み予定: {saved}（改名・保存で確定）";
            }
            catch (Exception inner)
            {
                RefreshAllRows(); // that may have read a header anew
                _dlg.Show(inner.Message, "取り込みエラー", DialogKind.Warning);
            }
        }
        catch (Exception ex)
        {
            RefreshAllRows(); // that may have read a header anew
            _dlg.Show(ex.Message, "取り込みエラー", DialogKind.Warning);
        }
    }

    private void AfterImport(int index, bool clickSlotWasEmpty)
    {
        if (PreviewSlot == index) StopPreview(); // it was playing the file this one replaces
        RefreshAllRows();                        // a stereo import flips the partner row's state too
        AskAboutClickSlot(index, clickSlotWasEmpty);
    }

    public void DropFilesOnTrack(int index, string[] files)
    {
        if (_project == null || IsBusy || files.Length == 0) return;
        var row = Row(index);
        if (row == null || !row.CanImport) return;
        TryImport(index, files[0]);
    }

    /// <summary>
    /// Drop of two or more files: the drop target is ignored and everything is auto-assigned to free
    /// tracks (a single file still goes to the track it was dropped on, which is how you make a take).
    /// </summary>
    public void DropFilesBulk(string[] files)
    {
        if (_project == null || IsBusy || files.Length == 0) return;

        var plan = _project.PlanBulkImport(files);
        RefreshAllRows(); // that may have read a header anew
        if (!plan.CanApply)
        {
            string why = plan.Errors.Count > 0
                ? string.Join("\n", plan.Errors.Take(8)) + (plan.Errors.Count > 8 ? $"\n… 他 {plan.Errors.Count - 8} 件" : "")
                : "取り込めるWAVファイルがありません。";
            if (plan.Skipped.Count > 0)
                why += "\n\n対象外:\n" + string.Join("\n", plan.Skipped.Take(8)) +
                       (plan.Skipped.Count > 8 ? $"\n… 他 {plan.Skipped.Count - 8} 件" : "");
            _dlg.Show($"一括取り込みを中止しました。\n\n{why}", "一括取り込み", DialogKind.Information);
            return;
        }

        // The click's destination is the user's to choose (it decides both where the WAV lands and
        // where 0x26FC points). Start on the project's existing click track when it's still free,
        // else 23/24 — and leave the checkbox off when a click is already set, so a drop can't move
        // one the user placed. Changing the dropdown re-plans, so read the plan back from the dialog.
        bool clickIsStereo = plan.Click?.IsStereo ?? false;
        // Build the plan the dialog opens with for that same slot, so what it lists is what its
        // dropdown says. (If the other files don't fit that way, the first plan stands.)
        // From here on for the files found now: one put into the folder meanwhile could be another click.
        var found = plan.Files;
        var skipped = plan.Skipped;
        R24BulkImportPlan Again(int? slot)
        {
            var again = _project.PlanBulkImport(found, slot);
            if (again.Errors.Count == 0 && again.Click?.IsStereo != clickIsStereo) // the slots offered are for the other kind
                again.Errors.Add("クリックの WAV が、確認している間に変わりました。キャンセルして、もう一度取り込んでください。");
            return again;
        }
        if (plan.Click != null && Again(_project.SuggestedClickSlot(clickIsStereo)) is { CanApply: true } suggested)
        {
            plan = suggested;
            plan.Skipped.Clear();
            plan.Skipped.AddRange(skipped);
        }
        int? existingClickTrack = _project.Zdt.ClickTrackIndex >= 0 && _project.Zdt.ClickModeIsActive
            ? _project.Zdt.ClickTrackIndex + 1
            : null;
        var answer = _dlg.AskBulkImport(new BulkImportRequest(plan,
            Again,
            _project.FreeSlotsFor(clickIsStereo),
            plan.Click?.TrackIndex,
            existingClickTrack));
        if (answer == null) return;

        plan = answer.Plan;
        if (!plan.CanApply) return;

        StopPreview();
        bool clickSlotEmpty = _project.HasEmptyClickSlot;
        _project.ApplyBulkImport(plan);

        bool clickFaderRaised = false;
        bool clickVolumeRestored = false;
        if (answer.EnableClick && plan.Click is { } click)
        {
            var zdt = _project.Zdt;
            _project.PointClickAt(click.TrackIndex);
            if (!zdt.ClickModeIsActive) zdt.ClickMode = _loadedClickMode ?? R24ZdtFile.ClickModeDefault;

            // The click's volume is multiplied by the track fader, so a slot left below unity would
            // make the click quiet or silent for a reason that isn't visible from the import dialog.
            if (_project.IsFaderBelowUnity(click.TrackIndex))
            {
                _project.RaiseFaderToUnity(click.TrackIndex);
                clickFaderRaised = true;
            }

            // No extra prompt here: the import dialog was the confirmation, and the fader above is
            // fixed the same way. A zero click volume is silence, never a setting worth keeping.
            if (_project.IsClickVolumeSilent)
            {
                _project.RestoreClickVolumeToDefault();
                clickVolumeRestored = true;
            }
        }

        RefreshAllRows();
        if (plan.Items.FirstOrDefault(i => !(i.IsClick && answer.EnableClick) && _project.IsOnClickSlot(i.TrackIndex)) is { } onClick)
            AskAboutClickSlot(onClick.TrackIndex, clickSlotEmpty, byName: false); // the dialog had a box for the click
        int renamed = plan.Items.Count(i => i.Renamed);
        Status = $"{plan.Items.Count} 個のWAVを取り込み予定にしました" +
                 (renamed > 0 ? $"（うち {renamed} 個は同名回避で改名）" : "") +
                 (clickFaderRaised ? "（クリックのフェーダーを 0.0 dB に設定）" : "") +
                 (clickVolumeRestored ? $"（クリック音量を {R24ZdtFile.ClickVolumeDefault} に設定）" : "") +
                 "（保存で確定）。";
    }

    private void RemoveTrack(R24TrackRow? row)
    {
        if (_project == null || row == null || !row.CanRemove) return;

        // Unassign keeps the WAV in AUDIO\ as a take (that's how the R24 works). The checkbox is the
        // opt-in escape hatch for actually tidying the folder up.
        bool pendingImport = row.IsPendingImport, canDelete = _project.CanDeleteFile(row.Index);
        RefreshAllRows(); // that may have read a header anew
        if (!row.CanRemove)
        {
            Status = _project.CheckEditable(row.Index) ?? "";
            return;
        }
        string? note = canDelete ? null
            : pendingImport ? "取り込みはまだ保存していないので、予定を取り消して未割り当てにします（取り込み元のファイルはそのままです）。"
            : row.IsMissing ? "割り当てられたWAVは AUDIO フォルダに見つかりません。割り当ての記録だけを消します。"
            : "このWAVはほかのトラックでも使われているため、割り当てだけを解除します。";
        bool? answer = _dlg.AskUnassign(new UnassignRequest(row.Number, row.RecordedName, note));
        if (answer == null) return;
        bool deleteFile = answer.Value && canDelete;

        if (PreviewSlot == row.Index) StopPreview();
        try { _project.RemoveTrack(row.Index, deleteFile); }
        catch (InvalidOperationException ex) // the file is no longer the one shown
        {
            RefreshAllRows();
            _dlg.Show(ex.Message, "削除の確認", DialogKind.Warning);
            return;
        }
        RefreshAllRows();
        Status = pendingImport ? $"TRACK {row.Number:D2} の取り込み予定を取り消し、未割り当てにしました（保存で確定）。"
            : !canDelete ? $"TRACK {row.Number:D2} を解除予定にしました（保存で確定）。"
            : deleteFile
            ? $"TRACK {row.Number:D2} を解除し、ファイルも削除予定にしました（保存で確定）。"
            : $"TRACK {row.Number:D2} を解除予定にしました（WAVはテイクとして残ります／保存で確定）。";
    }

    // ---- takes -------------------------------------------------------------

    /// <summary>Takes selectable for a row (same-type, existing files, not used by another track).</summary>
    public IReadOnlyList<R24Take> GetTakes(R24TrackRow row)
    {
        if (_project == null) return Array.Empty<R24Take>();
        var takes = _project.GetTakes(row.Index);
        RefreshAllRows(); // that may have read a header anew
        return takes;
    }

    /// <summary>Context-menu label for a take: name + format/length, so takes are told apart at a glance.</summary>
    public string TakeMenuLabel(R24Take take)
    {
        string kind = take.IsStereo ? "Stereo" : "Mono";
        var ts = TimeSpan.FromSeconds(take.Seconds);
        string held = take.HeldByTrack is int n ? $"  ← TRACK {n:D2} で使用中" : "";
        string length = ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"mm\:ss");
        return $"{take.FileName}   ({kind}, {length}){held}";
    }

    /// <summary>Point a slot at one of its takes (pending until save).</summary>
    public void SwitchTake(R24TrackRow row, string fileName)
    {
        if (_project == null || IsBusy) return;
        if (row.IsPresent && !row.IsPendingImport && string.Equals(row.RecordedName, fileName, StringComparison.OrdinalIgnoreCase)) return; // already current
        try
        {
            // Taking a WAV that another slot holds empties that slot — the device does this silently,
            // we ask first. One file per track, so there is no way to keep both.
            var held = _project.TrackHoldingFile(fileName, row.Index);
            if (held != null)
            {
                bool goAhead = _dlg.AskOkCancel($"'{fileName}' は TRACK {held.Number:D2} に割り当てられています。\n\n" +
                    $"TRACK {row.Number:D2} へ移すと、TRACK {held.Number:D2} は未割り当てになります。\n" +
                    "（WAVファイル自体は削除されません。保存するまでディスクは変更されません。）\n\n続けますか？", "他のトラックから移動します", DialogKind.Warning);
                if (!goAhead) return;
            }

            if (PreviewSlot == row.Index || PreviewSlot == held?.Index) StopPreview();
            bool clickSlotEmpty = _project.HasEmptyClickSlot;
            int click = ClickTrackIndexIfActive();
            _project.AssignTake(row.Index, fileName);
            bool clickMoved = click != ClickTrackIndexIfActive();
            RefreshAllRows();
            AskAboutClickSlot(row.Index, clickSlotEmpty);
            Status = $"TRACK {row.Number:D2} のテイクを '{fileName}' に切り替えました{(clickMoved ? "（クリックの割り当ても移しました）" : "")}（保存で確定）。";
        }
        catch (Exception ex)
        {
            _dlg.Show(ex.Message, "テイクを切り替えできません", DialogKind.Information);
        }
    }

    // ---- swap --------------------------------------------------------------

    public void RequestSwap(int srcIndex, int destIndex)
    {
        if (_project == null || IsBusy || srcIndex == destIndex) return;
        var a = Row(srcIndex); var b = Row(destIndex);
        if (a == null || b == null) return;

        // Check feasibility BEFORE prompting, so an impossible move doesn't pop a pointless dialog.
        var reason = _project.CheckSwap(srcIndex, destIndex);
        RefreshAllRows(); // that may have read a header anew
        if (reason != null) { Status = reason; return; }

        bool move = !(a.IsPresent && b.IsPresent); // one side empty => a move rather than a swap
        string msg = move
            ? $"TRACK {a.Number:D2} を TRACK {b.Number:D2} へ移動しますか？"
            : $"TRACK {a.Number:D2} と TRACK {b.Number:D2} を入れ替えますか？";
        if (!_dlg.Ask(msg, "トラック操作", DialogKind.Question)) return;
        try
        {
            StopPreview();
            bool clickSlotEmpty = _project.HasEmptyClickSlot;
            _project.SwapTracks(srcIndex, destIndex);
            RefreshAllRows();
            AskAboutClickSlot(a.IsPresent ? srcIndex : destIndex, clickSlotEmpty && move);
            Status = move
                ? $"TRACK {a.Number:D2} を TRACK {b.Number:D2} へ移動しました（保存で確定）。"
                : $"TRACK {a.Number:D2} と TRACK {b.Number:D2} を入れ替えました（保存で確定）。";
        }
        catch (Exception ex)
        {
            _dlg.Show(ex.Message, "入れ替えエラー", DialogKind.Warning);
        }
    }

    // ---- save --------------------------------------------------------------

    private bool _locationWarnShown;

    public async System.Threading.Tasks.Task<bool> SaveAsync()
    {
        if (_project == null || IsBusy) return false;
        if (!ConfirmSaveTo(_project.FolderPath)) return false;
        StopPreview(); // the player holds the WAV open; Save may have to delete it
        return await RunSaveAsync(saveAsFolder: null);
    }

    /// <summary>Save As (= 名前を付けて保存): write the project into a NEW folder + point the card at it.</summary>
    private async System.Threading.Tasks.Task SaveAsAsync()
    {
        if (_project == null || IsBusy) return;

        string? parent = _platform.Files.PickFolder("名前を付けて保存: 作成先（PROJECT）フォルダを選択", FolderPickStart.ParentOf(_project.FolderPath));
        if (parent == null) return;

        var answer = _dlg.AskR24NewProject(new NewProjectRequest(ProjectName, ShowFormat: false, OkText: "保存",
            Title: "名前を付けて保存"));
        if (answer == null) return;

        string folder = Path.Combine(parent, answer.ProjectName);
        if (Directory.Exists(folder))
        {
            _dlg.Show($"同名のフォルダが既に存在します:\n{folder}", "保存できません", DialogKind.Warning);
            return;
        }
        if (!ConfirmSaveTo(folder)) return;

        StopPreview();
        await RunSaveAsync(saveAsFolder: folder);
    }

    /// <summary>Shared confirm prompts (overwrite / protect / default-location) before a save.</summary>
    private bool ConfirmSaveTo(string folder)
    {
        string zdtPath = Path.Combine(folder, R24Project.ZdtName);
        if (File.Exists(zdtPath))
        {
            if (!_dlg.Ask($"既存のプロジェクトを上書きします。\n{folder}\n\nよろしいですか？", "上書きの確認", DialogKind.Question))
                return false;

            // Extra confirm only if the on-disk project is protected. (R24 protect flag not yet
            // located, so R24ZdtFile.Protected is false for now — the plumbing is ready.)
            bool onDiskProtected = false;
            try { onDiskProtected = R24ZdtFile.Load(zdtPath).Protected; } catch { }
            if (onDiskProtected &&
                !_dlg.Ask("⚠ 保存先のプロジェクトはプロテクト（保護）されています。\n" +
                    (_project!.Zdt.Protected ? "保護されたまま、中身だけが上書きされます。" : "上書きすると保護された状態が失われます。") + "\n\n本当に上書きしますか？", "プロテクトの確認", DialogKind.Warning))
                return false;
        }

        // Gentle note when the folder isn't directly inside a PROJECT folder (R24's default location).
        var parent = Directory.GetParent(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (!_locationWarnShown && (parent == null ||
            !string.Equals(parent.Name, R24Card.ProjectDir, StringComparison.OrdinalIgnoreCase)))
        {
            _locationWarnShown = true;
            _dlg.Show("保存先が R24 の PROJECT フォルダの直下ではありません。\n\n" +
                "このままでは R24 本体のプロジェクト一覧に表示されない場合があります。\n" +
                "PC 上で作成し、あとで PROJECT フォルダの中へ移動する場合は問題ありません。", "保存先について", DialogKind.Information);
        }
        return true;
    }

    /// <param name="saveAsFolder">
    /// New folder for a save-as, or null to save in place. The view moves to it only once the save went
    /// through: a save-as that fails leaves the project where it was.
    /// </param>
    private async System.Threading.Tasks.Task<bool> RunSaveAsync(string? saveAsFolder)
    {
        IsBusy = true;
        ProgressValue = 0; ProgressText = saveAsFolder != null ? "名前を付けて保存を開始…" : "保存を開始…"; ProgressEta = "";
        OpenFolder? next = null;
        try
        {
            if (saveAsFolder != null && _folder?.Covers(saveAsFolder) != true) next = OpenFolder.Take(saveAsFolder);
            var progress = MakeProgress();
            var report = await System.Threading.Tasks.Task.Run(() =>
                saveAsFolder != null ? _project!.SaveAs(saveAsFolder, progress) : _project!.Save(progress));
            if (saveAsFolder != null) MoveHold(ref next);

            FolderPath = _project!.FolderPath;
            ProjectName = Path.GetFileName(FolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            // A new project (incl. save-as) becomes the card's current project; existing edits don't touch SYS.
            if (_isNewProject || saveAsFolder != null) (_pointerPending, _pointerWas) = (true, null);
            UpdateCardPointer(); // or one that failed before

            _isNewProject = false;
            RefreshAllRows();
            _savedZdt = _project!.ZdtOnDisk;
            Status = $"保存しました → {_project!.FolderPath}  [{report}]";
            Shell?.RememberRecent(_project.FolderPath, DeviceKind.R24);
            if (report.Kept.Count > 0)
                _dlg.Show("次の WAV は、削除する予定にしたあとでほかのソフトなどが書き換えたか、ヘッダの長さより多くのデータが入っているため、削除せずに AUDIO フォルダに残しました。\n\n" +
                    string.Join("\n", report.Kept.Select(Path.GetFileName)) + "\n\n" +
                    "不要なら、エクスプローラーで削除してください。", "残した音声ファイル", DialogKind.Information);
            if (report.Unfinished.Count > 0)
                _dlg.Show("保存は完了しましたが、次の後始末ができませんでした。\n\n" + string.Join("\n", report.Unfinished) + "\n\n" +
                    "ほかのソフトがファイルを開いている場合や、ファイルが読み取り専用の場合は、それを直してから、もう一度保存してください。残った分だけをやり直します。",
                    "保存の後始末", DialogKind.Warning);
            if (report.OriginalWarning != null)
                _dlg.Show(report.OriginalWarning, "元のプロジェクトの確認", DialogKind.Warning);
            return true;
        }
        catch (Exception ex)
        {
            RefreshAllRows(); // what it has found out about the WAVs
            _dlg.Show(ex.Message, "保存エラー", DialogKind.Error);
            return false;
        }
        finally
        {
            next?.Dispose();
            IsBusy = false;
        }
    }

    /// <summary>
    /// SYS\ZOOM.ZDT is still to be brought up to date: after a rename for the name the project had then
    /// (<see cref="_pointerWas"/>), or to select a new project (null). Counts as unsaved, so that the next
    /// save tries again.
    /// </summary>
    private bool _pointerPending;
    private string? _pointerWas;

    private void UpdateCardPointer()
    {
        if (!_pointerPending) return;
        try
        {
            R24Card.UpdateFor(_project!.FolderPath, _pointerWas);
            _pointerPending = false;
        }
        catch (Exception ex)
        {
            // Not a file of the R24: trying again will not change that.
            if (ex is InvalidDataException) _pointerPending = false;
            _dlg.Show("プロジェクトは問題ありませんが、カードの「選択中のプロジェクト」の情報（SYS\\ZOOM.ZDT）を更新できませんでした。\n\n" + ex.Message + "\n\n" +
                (_pointerPending ? "ほかのソフトがこのファイルを開いている場合や、書き込み禁止の場合は、それを直してから保存してください。保存のときに更新します。"
                    : "R24 本体で、プロジェクトを選び直してください。"),
                "カードの情報の更新", DialogKind.Warning);
        }
    }

    // ---- preview playback --------------------------------------------------

    private readonly IAudioPreview _player;
    private bool _posFromTimer;
    private bool _userSeeking;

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

    public void BeginSeek() => _userSeeking = true;
    public void EndSeek() { _userSeeking = false; if (PreviewSlot >= 0) _player.Position = PreviewPositionSec; }

    private void UpdateTransport()
    {
        foreach (var r in _rows)
            r.TransportGlyph = (r.Index == PreviewSlot && PreviewIsPlaying) ? "⏸" : "▶";
    }

    private int _previewSlot = -1;
    public int PreviewSlot
    {
        get => _previewSlot;
        private set
        {
            if (!Set(ref _previewSlot, value)) return;
            foreach (var r in _rows) r.IsPreviewing = r.Index == value;
            UpdateTransport();
        }
    }

    private bool _previewPlaying;
    public bool PreviewIsPlaying { get => _previewPlaying; private set { if (Set(ref _previewPlaying, value)) UpdateTransport(); } }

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
            if (!_posFromTimer && !_userSeeking && PreviewSlot >= 0)
                _player.Position = value; // click-to-point seek
        }
    }

    public string PreviewTimeText => $"{FmtTime(PreviewPositionSec)} / {FmtTime(PreviewDurationSec)}";
    private static string FmtTime(double s) { var t = TimeSpan.FromSeconds(Math.Max(0, s)); return $"{(int)t.TotalMinutes}:{t.Seconds:00}"; }

    private void StartPreview(R24TrackRow row)
    {
        if (row.PreviewPath is not string path || !File.Exists(path)) return;
        _player.Open(path);
        _player.Play();
        PreviewSlot = row.Index;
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
}
