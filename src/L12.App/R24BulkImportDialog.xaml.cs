using System.IO;
using System.Windows;
using R24.Core;

namespace L12.App;

/// <summary>
/// Shows where a bulk drop would land before anything is queued. The click checkbox is the explicit
/// consent for the one part that writes a device setting, and the dropdown next to it chooses which
/// track the click WAV goes to — which is also the track 0x26FC will point at. Those two must stay
/// together: the selector names a SLOT, so one pointing somewhere the click audio isn't just plays
/// the internal metronome instead.
/// </summary>
public partial class R24BulkImportDialog : Window
{
    private readonly Func<int?, R24BulkImportPlan> _replan;
    private readonly List<int> _clickSlots = new();
    private readonly bool _ready;

    /// <summary>The plan as it now stands — rebuilt whenever the click destination changes.</summary>
    public R24BulkImportPlan Plan { get; private set; }

    /// <summary>Whether the user wants the detected click file registered as the click track.</summary>
    public bool EnableClick => ClickSection.Visibility == Visibility.Visible && ClickBox.IsChecked == true;

    private sealed record Line(string Track, string Name, string? Tag, string? Detail);

    /// <param name="replan">Builds a fresh plan with the click WAV pinned to the given slot.</param>
    /// <param name="clickSlots">Slots the click WAV may go to, in track order.</param>
    /// <param name="initialSlot">Slot to start on; see <see cref="R24Project.SuggestedClickSlot"/>.</param>
    /// <param name="existingClickTrack">
    /// 1-based track the project's click is already on, if any. Its presence flips the checkbox off:
    /// a drop should not quietly move a click the user has already placed.
    /// </param>
    public R24BulkImportDialog(R24BulkImportPlan plan, Func<int?, R24BulkImportPlan> replan,
        IReadOnlyList<int> clickSlots, int? initialSlot, int? existingClickTrack)
    {
        InitializeComponent();
        Plan = plan;
        _replan = replan;

        ShowPlan(plan);

        if (plan.Click is { } click)
        {
            ClickSection.Visibility = Visibility.Visible;
            ClickBox.IsChecked = existingClickTrack == null;
            ClickBox.Content = $"'{click.TargetName.Replace("_", "__")}' をクリックとして有効にする";

            if (existingClickTrack is int t)
            {
                ClickNote.Visibility = Visibility.Visible;
                ClickNote.Text = $"※ このプロジェクトのクリックは現在 TRACK {t:D2} に設定されています。" +
                                 "チェックを入れると、ここで指定したトラックへ移ります。";
            }

            foreach (int i in clickSlots)
            {
                _clickSlots.Add(i);
                ClickSlotBox.Items.Add(click.IsStereo ? $"TRACK {i + 1:D2}/{i + 2:D2}" : $"TRACK {i + 1:D2}");
            }
            int sel = initialSlot is int s ? _clickSlots.IndexOf(s) : -1;
            ClickSlotBox.SelectedIndex = sel >= 0 ? sel : Math.Max(0, _clickSlots.Count - 1);
        }

        if (plan.Skipped.Count > 0)
        {
            SkippedText.Visibility = Visibility.Visible;
            SkippedText.Text = "※ 次は取り込みません: " + string.Join(", ", plan.Skipped);
        }
        _ready = true;
    }

    private void ShowPlan(R24BulkImportPlan plan)
    {
        int stereo = plan.Items.Count(i => i.IsStereo);
        int mono = plan.Items.Count - stereo;
        HeadText.Text = $"{plan.Items.Count} 個のWAVを一括で取り込みます" +
                        $"（ステレオ {stereo} / モノ {mono}）。";

        PlanList.ItemsSource = plan.Items.Select(i => new Line(
            $"TRACK {i.TrackLabel}",
            i.TargetName,
            i.IsClick ? "♪ CLICK" : i.Renamed ? "改名" : null,
            i.Renamed
                ? $"取り込み元: {i.SourcePath}\n'{i.TargetName}' として保存します" +
                  "（同名のファイルがある、またはR24が扱えない文字を含むため）。"
                : $"取り込み元: {i.SourcePath}")).ToList();
    }

    /// <summary>
    /// Moving the click changes where everything else lands too, so the whole plan is rebuilt rather
    /// than patched.
    /// </summary>
    private void ClickSlot_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        int i = ClickSlotBox.SelectedIndex;
        if (i < 0 || i >= _clickSlots.Count) return;
        Plan = _replan(_clickSlots[i]);
        ShowPlan(Plan);
        if (OkBtn != null) OkBtn.IsEnabled = Plan.CanApply;
        if (Plan.Errors.Count > 0)
        {
            HeadText.Text = "取り込めません。\n" + string.Join("\n", Plan.Errors);
            PlanList.ItemsSource = null;
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
