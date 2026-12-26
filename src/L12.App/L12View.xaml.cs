using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace L12.App;

public partial class L12View : UserControl, IDeviceView
{
    private readonly MainViewModel _vm = new(WpfPlatform.Instance);

    public L12View()
    {
        InitializeComponent();
        DataContext = _vm;
    }

    /// <summary>Give the L-12 VM a handle to the shell for cross-device routing and recents.</summary>
    public void AttachShell(IShellHost host) => _vm.Shell = host;

    // ---- IDeviceView ----
    public string DeviceLabel => "L-12";
    public bool IsBusy => _vm.IsBusy;
    public bool HasUnsavedChanges() => _vm.HasUnsavedChanges();
    public System.Threading.Tasks.Task<bool> SaveAsync() => _vm.SaveAsync();
    public void OpenProjectPath(string folder) => _vm.OpenPath(folder);
    public void CloseProject() => _vm.CloseProject();
    public void LetGoOfFolder() => _vm.LetGoOfFolder();
    public void TakeFolderBack() => _vm.TakeFolderBack();
    public void StopPreview() => _vm.StopPreview();

    private void ProjectName_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) _vm.RenameProject();
    }

    private void TrackRow_Select(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is TrackRow row)
            _vm.SelectSlot(row.Slot);
        // don't set e.Handled: inner controls (mute, buttons) still work
    }

    private void Seek_DragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e) => _vm.BeginSeek();
    private void Seek_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) => _vm.EndSeek();

    // Of this window only: a track number dragged here from another one is of another project.
    private static readonly string TrackDragFormat = $"L12Track {Environment.ProcessId}";

    /// <summary>Start a track-swap drag when the user drags a track's name onto another track.</summary>
    private void Grip_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (sender is FrameworkElement fe && fe.DataContext is TrackRow row)
            DragDrop.DoDragDrop(fe, new DataObject(TrackDragFormat, row.Slot), DragDropEffects.Move);
    }

    private void TrackRow_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(TrackDragFormat)) e.Effects = DragDropEffects.Move;
        else if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effects = DragDropEffects.Copy;
        else e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void TrackRow_Drop(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not TrackRow row) return;

        if (e.Data.GetDataPresent(TrackDragFormat) && e.Data.GetData(TrackDragFormat) is int srcSlot)
        {
            _vm.RequestSwap(srcSlot, row.Slot);
            return;
        }
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
            _vm.DropFilesOnTrack(row.Slot, files);
    }
}
