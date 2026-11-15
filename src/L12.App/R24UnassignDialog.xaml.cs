using System.Windows;

namespace L12.App;

/// <summary>
/// Confirms unassigning a track. R24 unassign is assignment-only — the WAV stays in AUDIO\ as a
/// take — so the optional checkbox is the only path that actually deletes audio (at save time).
/// </summary>
public partial class R24UnassignDialog : Window
{
    /// <summary>True when the user asked for the WAV itself to be deleted, not just unassigned.</summary>
    public bool DeleteFile => DeleteBox.IsChecked == true;

    public R24UnassignDialog(int trackNumber, string fileName)
    {
        InitializeComponent();
        HeadText.Text = $"TRACK {trackNumber:D2} の割り当てを解除しますか？";
        FileText.Text = string.IsNullOrEmpty(fileName) ? "" : fileName;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (DeleteFile &&
            MessageBox.Show($"{FileText.Text}\n\nこのWAVファイルを完全に削除します。元に戻せません。\n続けますか？",
                "ファイルの削除", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
