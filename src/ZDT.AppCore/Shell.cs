namespace L12.App;

/// <summary>Implemented by the shell window; lets device views/VMs request navigation and remember recents.</summary>
public interface IShellHost
{
    /// <summary>Switch to an (empty) device view for the chosen model.</summary>
    void ShowDevice(DeviceKind kind);

    /// <summary>Open a project folder, auto-switching to the matching device view.</summary>
    void OpenProject(string folder);

    /// <summary>Return to the home (launcher) screen.</summary>
    void ShowHome();

    /// <summary>
    /// Ask about unsaved changes in the current view (save / discard / cancel) before its project is
    /// replaced or left. False means "don't go ahead" — cancelled, or the save it started failed.
    /// </summary>
    bool ConfirmLeaveCurrent();

    /// <summary>Record a successfully opened/saved project in the recent list.</summary>
    /// <param name="replaces">The folder's previous path after a rename; its entry is dropped.</param>
    void RememberRecent(string folder, DeviceKind device, string? replaces = null);
}

/// <summary>Implemented by each device view (L-12 / R24) so the shell can title it and close it safely.</summary>
public interface IDeviceView
{
    /// <summary>Short label for the window title, e.g. "L-12" / "R24".</summary>
    string DeviceLabel { get; }

    bool IsBusy { get; }
    bool HasUnsavedChanges();

    /// <summary>Save; returns true if saved (or nothing to save), false if cancelled/failed.</summary>
    System.Threading.Tasks.Task<bool> SaveAsync();

    /// <summary>Load a project folder into this view.</summary>
    void OpenProjectPath(string folder);

    /// <summary>Drop the open project and its unsaved changes. The L-12 view also renames swapped track files back.</summary>
    void CloseProject();

    /// <summary>The user goes elsewhere; the project stays loaded, but another window may open it.</summary>
    void LetGoOfFolder();

    /// <summary>The user is back. Closes the project, and says so, if another window has it now.</summary>
    void TakeFolderBack();

    /// <summary>Stop the WAV preview: once the view is left, nothing on screen could.</summary>
    void StopPreview();
}
