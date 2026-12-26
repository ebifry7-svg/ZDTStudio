using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace L12.App;

public partial class R24View : UserControl, IDeviceView
{
    private readonly R24MainViewModel _vm = new(WpfPlatform.Instance);
    // Of this window only: a track number dragged here from another one is of another project.
    private static readonly string TrackDragFormat = $"R24Track {Environment.ProcessId}";

    public R24View()
    {
        InitializeComponent();
        DataContext = _vm;
    }

    /// <summary>Give the R24 VM a handle to the shell for cross-device routing and recents.</summary>
    public void AttachShell(IShellHost host) => _vm.Shell = host;

    /// <summary>Kick off the R24 new-project flow (used when routed here from Home).</summary>
    public void StartNewProject() => Dispatcher.BeginInvoke(() => _vm.NewCommand.Execute(null));

    // ---- IDeviceView ----
    public string DeviceLabel => "R24";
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

    private void Seek_DragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e) => _vm.BeginSeek();
    private void Seek_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) => _vm.EndSeek();

    /// <summary>The "♪ CLICK" indicator is the click-assignment control (assign / unassign with confirm).</summary>
    private void ClickBadge_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is R24TrackRow row)
        {
            _vm.ClickAssignCommand.Execute(row);
            e.Handled = true; // don't fall through to row selection while dialogs were up
        }
    }

    /// <summary>
    /// Right-click on the filename area: offer this slot's takes (other recordings of the same part
    /// that still live in AUDIO\). Selecting one re-points the slot at it; nothing is copied.
    /// </summary>
    private void TakeMenu_Opening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not R24TrackRow row ||
            fe.ContextMenu is not { } menu)
            return;
        _vm.SelectIndex(row.Index);

        // (Placement comes from the ContextMenuService.* attached properties in XAML — those are what
        // ContextMenuService honours; setting Placement on the menu itself here is ignored.)

        // Hide the row's tooltip for as long as the menu is up — otherwise it hangs around next to
        // the pointer and sits under the list.
        ToolTipService.SetIsEnabled(fe, false);
        void ReEnable(object? _, RoutedEventArgs __)
        {
            ToolTipService.SetIsEnabled(fe, true);
            menu.Closed -= ReEnable;
        }
        menu.Closed += ReEnable;

        menu.Items.Clear();
        var takes = _vm.GetTakes(row);
        if (row.LockedReason is { } locked)
        {
            menu.Items.Add(new MenuItem { Header = locked, IsEnabled = false });
        }
        else if (takes.Count == 0)
        {
            menu.Items.Add(new MenuItem
            {
                Header = "切り替えできるテイクはありません",
                IsEnabled = false
            });
        }
        else
        {
            foreach (var take in takes)
            {
                var item = new MenuItem
                {
                    Header = _vm.TakeMenuLabel(take).Replace("_", "__"), // a single one would mark an access key
                    IsCheckable = true,
                    IsChecked = take.IsCurrent,
                    Tag = take.FileName
                };
                item.Click += (_, _) => _vm.SwitchTake(row, take.FileName);
                menu.Items.Add(item);
            }
        }
    }

    // ---- track <-> mixer selection sync ----
    private void Row_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is R24TrackRow row) _vm.SelectIndex(row.Index);
    }

    private void Strip_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is R24MixerStrip strip) _vm.SelectIndex(strip.Index);
    }

    /// <summary>Start a track-swap drag when the user drags a present track's name onto another track.</summary>
    private void Grip_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        // A LOOP track may be dragged: only its content is locked, not its position.
        if (sender is FrameworkElement fe && fe.DataContext is R24TrackRow row && row.IsPresent && row.CanMove)
            DragDrop.DoDragDrop(fe, new DataObject(TrackDragFormat, row.Index), DragDropEffects.Move);
    }

    /// <summary>While dragging a track, hovering a tab header switches to that tab (enables cross-tab move).</summary>
    private void Tab_DragOver(object sender, DragEventArgs e)
    {
        if (sender is TabItem ti && e.Data.GetDataPresent(TrackDragFormat))
        {
            if (!ti.IsSelected) ti.IsSelected = true;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
    }

    private void TrackRow_DragOver(object sender, DragEventArgs e)
    {
        // A stereo right half shows "no entry" rather than accepting a drop that would only be
        // rejected afterwards. A LOOP track is a valid move target — see R24Project.CheckSwap.
        // A multi-file drop still lands: it picks its own free slots and skips the locked ones.
        bool locked = sender is FrameworkElement fe && fe.DataContext is R24TrackRow row && !row.CanMove;
        if (e.Data.GetDataPresent(TrackDragFormat)) e.Effects = locked ? DragDropEffects.None : DragDropEffects.Move;
        else if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effects = DragDropEffects.Copy;
        else e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void TrackRow_Drop(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not R24TrackRow row) return;

        if (e.Data.GetDataPresent(TrackDragFormat) && e.Data.GetData(TrackDragFormat) is int srcIndex)
        {
            if (row.CanMove) _vm.RequestSwap(srcIndex, row.Index);
            return;
        }
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            // One file lands on the track it was dropped on (that's how a take is made); several
            // files — or a folder, which stands for the WAVs inside it — are auto-assigned to free
            // tracks, so the drop target doesn't matter.
            bool bulk = files.Length > 1 || files.Any(System.IO.Directory.Exists);
            if (bulk) _vm.DropFilesBulk(files);
            else if (row.CanImport) _vm.DropFilesOnTrack(row.Index, files);
        }
    }
}
