using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;

namespace L12.App;

/// <summary>The WPF answer to <see cref="IPlatform"/>. A port supplies its own and changes nothing else.</summary>
public sealed class WpfPlatform : IPlatform
{
    public static readonly WpfPlatform Instance = new();

    // Runs before any view model exists: both views build theirs from Instance.
    private WpfPlatform() => RelayCommand.Requery = Commands;

    public IFilePicker Files { get; } = new WpfFilePicker();
    public ICommandRefresh Commands { get; } = new WpfCommandRefresh();
    public IDialogService Dialogs { get; } = new WpfDialogService();

    // SDL2 rather than WPF's MediaPlayer, so the preview is the same code on every platform.
    public IAudioPreview CreateAudioPreview() => new SdlAudioPreview();
}

internal sealed class WpfFilePicker : IFilePicker
{
    public string[] PickWavFiles(string title, bool multiple)
    {
        var dlg = new OpenFileDialog
        {
            Title = title,
            Filter = "WAV files (*.wav)|*.wav|All files (*.*)|*.*",
            Multiselect = multiple
        };
        return dlg.ShowDialog() == true ? dlg.FileNames : Array.Empty<string>();
    }

    public string? PickFolder(string title, string? startIn)
    {
        // InitialDirectory, not DefaultDirectory: the latter loses to the folder Windows remembers.
        var dlg = new OpenFolderDialog { Title = title, InitialDirectory = startIn ?? "" };
        return dlg.ShowDialog() == true ? dlg.FolderName : null;
    }
}

internal sealed class WpfCommandRefresh : ICommandRefresh
{
    public void RefreshAll() => CommandManager.InvalidateRequerySuggested();
    public void Subscribe(EventHandler handler) => CommandManager.RequerySuggested += handler;
    public void Unsubscribe(EventHandler handler) => CommandManager.RequerySuggested -= handler;
}

/// <summary>
/// The WPF answer to <see cref="IDialogService"/>: MessageBox for the plain messages, the app's own
/// Window subclasses for the rest. Owners come from here now — the view models used to reach for
/// <c>Application.Current</c> themselves, which was the last thing tying them to WPF.
/// </summary>
internal sealed class WpfDialogService : IDialogService
{
    /// <summary>
    /// The window a dialog should sit on. The view models used two different forms — MainWindow in
    /// eight places, "whichever window is active" in one — and the two are the same window here:
    /// ShellWindow is the only top-level window the app ever shows, and no view model runs while a
    /// modal is up. Unified rather than carried around as a per-call option.
    /// </summary>
    private static Window? Owner =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
        ?? Application.Current?.MainWindow;

    private static MessageBoxImage Icon(DialogKind kind) => kind switch
    {
        DialogKind.Warning => MessageBoxImage.Warning,
        DialogKind.Error => MessageBoxImage.Error,
        DialogKind.Question => MessageBoxImage.Question,
        _ => MessageBoxImage.Information
    };

    public void Show(string message, string title, DialogKind kind) =>
        MessageBox.Show(message, title, MessageBoxButton.OK, Icon(kind));

    public bool Ask(string message, string title, DialogKind kind) =>
        MessageBox.Show(message, title, MessageBoxButton.YesNo, Icon(kind)) == MessageBoxResult.Yes;

    public bool AskOkCancel(string message, string title, DialogKind kind) =>
        MessageBox.Show(message, title, MessageBoxButton.OKCancel, Icon(kind)) == MessageBoxResult.OK;

    public NewProjectAnswer? AskNewProject(NewProjectRequest r)
    {
        var dlg = new NewProjectDialog(r.InitialName, r.ShowFormat, r.OkText) { Owner = Owner };
        if (r.Title != null) dlg.Title = r.Title;
        return dlg.ShowDialog() == true ? new NewProjectAnswer(dlg.ProjectName, dlg.SampleRateHz) : null;
    }

    public NewProjectAnswer? AskR24NewProject(NewProjectRequest r)
    {
        var dlg = new R24NewProjectDialog(r.InitialName, r.ShowFormat, r.OkText) { Owner = Owner };
        if (r.Title != null) dlg.Title = r.Title;
        return dlg.ShowDialog() == true ? new NewProjectAnswer(dlg.ProjectName, dlg.SampleRateHz) : null;
    }

    public string? AskWavName(WavNameRequest r)
    {
        var dlg = new R24WavNameDialog(r.SourcePath, r.Reason, r.Suggestion) { Owner = Owner };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public BulkImportAnswer? AskBulkImport(BulkImportRequest r)
    {
        var dlg = new R24BulkImportDialog(r.Plan, r.Replan, r.ClickSlots, r.InitialSlot, r.ExistingClickTrack)
            { Owner = Owner };
        return dlg.ShowDialog() == true ? new BulkImportAnswer(dlg.Plan, dlg.EnableClick) : null;
    }

    public bool? AskUnassign(UnassignRequest r)
    {
        var dlg = new R24UnassignDialog(r.TrackNumber, r.FileName, r.NoFileNote) { Owner = Owner };
        return dlg.ShowDialog() == true ? dlg.DeleteFile : null;
    }
}
