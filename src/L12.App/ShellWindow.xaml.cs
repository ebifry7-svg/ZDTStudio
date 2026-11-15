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
        if (!ConfirmLeaveCurrent()) return;
        _current = null;
        _home.Configure(this, _settings.Recent);
        Host.Content = _home;
        HomeBar.Visibility = Visibility.Collapsed;
        Title = "ZDT Studio";
    }

    public void ShowDevice(DeviceKind kind) => TryShowDevice(kind);

    /// <summary>Switch to a device view. False when the user cancelled leaving the current one.</summary>
    private bool TryShowDevice(DeviceKind kind)
    {
        if (!ConfirmLeaveCurrent()) return false;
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
    }

    public void RememberRecent(string folder, DeviceKind device) => _settings.AddRecent(folder, device);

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
        return ok;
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
        if (r == MessageBoxResult.No) return;

        e.Cancel = true;
        _ = SaveThenCloseAsync(_current);
    }

    private async System.Threading.Tasks.Task SaveThenCloseAsync(IDeviceView view)
    {
        if (await view.SaveAsync()) { _forceClose = true; Close(); }
    }
}
