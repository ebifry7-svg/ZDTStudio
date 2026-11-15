namespace L12.App;

/// <summary>Ask the user to choose WAV files. WPF answers with OpenFileDialog; another toolkit
/// answers its own way. Both callers want the same filter, so it stays out of the contract.</summary>
public interface IFilePicker
{
    /// <summary>The chosen paths, or an empty array if the user cancelled.</summary>
    string[] PickWavFiles(string title, bool multiple);

    /// <summary>The chosen folder, or null if the user cancelled. <paramref name="startIn"/> is where
    /// the dialog opens; null leaves it to the toolkit (Windows: the last folder picked).</summary>
    string? PickFolder(string title, string? startIn);
}

public static class FolderPickStart
{
    /// <summary>
    /// Where a folder picker should open while a project is loaded: the folder that holds it
    /// (L-12 FOLDERnn, R24 PROJECT), walking up to the nearest one that still exists. Left to
    /// Windows, the picker returns to the last folder picked — which a rename has just removed,
    /// so it fell back to the home folder.
    /// </summary>
    public static string? ParentOf(string? projectFolder)
    {
        if (string.IsNullOrEmpty(projectFolder)) return null;
        var dir = Directory.GetParent(projectFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        while (dir != null && !dir.Exists) dir = dir.Parent;
        return dir?.FullName;
    }
}

/// <summary>Tell the UI to re-evaluate every command's CanExecute (WPF: CommandManager).</summary>
public interface ICommandRefresh
{
    void RefreshAll();

    /// <summary>Where <see cref="RelayCommand.CanExecuteChanged"/> handlers go. The toolkit raises
    /// them on RefreshAll and whenever it thinks the answer may have changed.</summary>
    void Subscribe(EventHandler handler);
    void Unsubscribe(EventHandler handler);
}

/// <summary>
/// Everything the view models need from the UI toolkit, handed to them at construction. Growing
/// this interface is how the remaining Windows-only pieces come out of the view models — the
/// constructors do not change again.
/// </summary>
public interface IPlatform
{
    IFilePicker Files { get; }
    ICommandRefresh Commands { get; }

    /// <summary>Every message and prompt the view models put in front of the user.</summary>
    IDialogService Dialogs { get; }

    /// <summary>A fresh audio preview. Called from the UI thread: the instance raises its events
    /// back on whichever thread built it.</summary>
    IAudioPreview CreateAudioPreview();
}
