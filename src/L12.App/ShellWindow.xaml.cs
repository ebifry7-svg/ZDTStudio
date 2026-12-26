using System.ComponentModel;
using System.Windows;

namespace L12.App;

public partial class ShellWindow : Window, IShellHost
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly HomeView _home = new();
    private L12View? _l12;
    private R24View? _r24;

    private IDeviceView? _current;
    private bool _forceClose;

    public ShellWindow()
    {
        InitializeComponent();
        Width = _settings.WindowWidth;
        Height = _settings.WindowHeight;
        ShowHome();
    }

    // ---- IShellHost --------------------------------------------------------

    public void ShowHome()
    {
        if (!LeaveCurrent()) return;
        _current = null;
        _home.Configure(this, _settings.Recent);
        Host.Content = _home;
        HomeBar.Visibility = Visibility.Collapsed;
        Title = "ZDT Studio";
    }

    public void ShowDevice(DeviceKind kind)
    {
        if (TryShowDevice(kind)) _current?.TakeFolderBack();
    }

    /// <summary>Switch to a device view. False when the user cancelled leaving the current one.</summary>
    private bool TryShowDevice(DeviceKind kind)
    {
        if (!LeaveCurrent()) return false;
        _current = kind == DeviceKind.R24 ? EnsureR24() : EnsureL12();
        Host.Content = _current;
        HomeBar.Visibility = Visibility.Visible;
        Title = $"ZDT Studio — {_current.DeviceLabel}";
        return true;
    }

    public void OpenProject(string folder)
    {
        var kind = DeviceDetect.FromFolder(folder);
        if (kind == DeviceKind.Unknown)
        {
            // A recent project that is not there right now: usually a card that isn't inserted, so the
            // entry stays unless the user says otherwise.
            if (_settings.IsRecent(folder) && !System.IO.Directory.Exists(folder))
            {
                if (MessageBox.Show(
                        $"このフォルダが見つかりません。\n{folder}\n\n" +
                        "SDカードを挿していない場合は、挿してからもう一度開いてください。\n\n" +
                        "「最近のプロジェクト」から外しますか？",
                        "フォルダが見つかりません", MessageBoxButton.YesNo, MessageBoxImage.Question,
                        MessageBoxResult.No) == MessageBoxResult.Yes)
                {
                    _settings.RemoveRecent(folder);
                    if (_current == null) _home.Configure(this, _settings.Recent);
                }
                return;
            }
            MessageBox.Show(
                "このフォルダには、プロジェクトのデータ（PRJDATA.ZDT）が見当たりませんでした。\n\n" +
                "プロジェクトのフォルダ（PRJDATA.ZDT が入っているフォルダ）を選んで、もう一度お試しください。",
                "フォルダを確認してください", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        // Cancelled: stay put. Handing the folder to the view we failed to leave would only bounce it
        // straight back here (it belongs to the other device) and ask the same question again.
        if (!TryShowDevice(kind)) return;
        _current?.OpenProjectPath(folder);
        _current?.TakeFolderBack(); // not opened: the view goes on with the one it had
    }

    public void RememberRecent(string folder, DeviceKind device, string? replaces = null) =>
        _settings.AddRecent(folder, device, replaces);

    // ---- view instances (reused) -------------------------------------------

    private L12View EnsureL12()
    {
        if (_l12 == null) { _l12 = new L12View(); _l12.AttachShell(this); }
        return _l12;
    }

    private R24View EnsureR24()
    {
        if (_r24 == null) { _r24 = new R24View(); _r24.AttachShell(this); }
        return _r24;
    }

    private void Home_Click(object sender, RoutedEventArgs e) => ShowHome();

    // ---- unsaved-changes handling ------------------------------------------

    /// <summary>
    /// Leave the current view, asking about unsaved changes first. The views are reused, so changes the
    /// user chose to discard have to be dropped here or they would still be queued on return.
    /// </summary>
    private bool LeaveCurrent()
    {
        if (!ConfirmLeaveCurrent()) return false;
        _current?.StopPreview();
        if (_current != null && _current.HasUnsavedChanges()) _current.CloseProject(); // still unsaved = discarded
        _current?.LetGoOfFolder();
        return true;
    }

    /// <summary>Prompt if the current view has unsaved changes before leaving it. Returns false to cancel.</summary>
    public bool ConfirmLeaveCurrent()
    {
        if (_current == null) return true;
        if (_current.IsBusy) return false; // don't switch mid-save
        if (!_current.HasUnsavedChanges()) return true;

        var r = MessageBox.Show(
            "保存されていない変更があります。保存しますか？\n\n" +
            "「はい」= 保存 / 「いいえ」= 破棄 / 「キャンセル」= 操作をやめる",
            "確認", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (r == MessageBoxResult.Cancel) return false;
        if (r == MessageBoxResult.No) return true;

        // Save synchronously enough for navigation: fire-and-forget would race the view swap, so we
        // block on the save task via a nested dispatcher pump.
        var view = _current;
        bool ok = false;
        var frame = new System.Windows.Threading.DispatcherFrame();
        _ = view.SaveAsync().ContinueWith(t =>
        {
            ok = t.Status == System.Threading.Tasks.TaskStatus.RanToCompletion && t.Result;
            frame.Continue = false;
        }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        // The keyboard still reaches the mixer during a save: an edit that came too late for it is asked about.
        return ok && ConfirmLeaveCurrent();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        _settings.WindowWidth = Width;
        _settings.WindowHeight = Height;
        _settings.Save();

        if (_forceClose) return;
        if (_current == null) return;
        if (_current.IsBusy) { e.Cancel = true; return; }
        if (!_current.HasUnsavedChanges()) return;

        var r = MessageBox.Show(
            "保存されていない変更があります。保存しますか？\n\n" +
            "「はい」= 保存して終了 / 「いいえ」= 破棄して終了 / 「キャンセル」= 終了しない",
            "終了確認", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (r == MessageBoxResult.Cancel) { e.Cancel = true; return; }
        if (r == MessageBoxResult.No) { _current.CloseProject(); return; }

        e.Cancel = true;
        _ = SaveThenCloseAsync(_current);
    }

    private async System.Threading.Tasks.Task SaveThenCloseAsync(IDeviceView view)
    {
        if (!await view.SaveAsync()) return;
        _forceClose = !view.HasUnsavedChanges(); // edited while it was being saved: closing asks again
        Close();
    }
}
