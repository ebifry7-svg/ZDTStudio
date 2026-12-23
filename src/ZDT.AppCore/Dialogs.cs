using R24.Core;

namespace L12.App;

/// <summary>Which icon a message carries — the only part of a WPF MessageBoxImage worth keeping.</summary>
public enum DialogKind { Information, Warning, Error, Question }

/// <summary>
/// Everything the view models say to the user, or ask them. Kept deliberately close in shape to the
/// <c>MessageBox.Show</c> calls it replaces (message first, then title) so the conversion stays a
/// rename and never a rewrite of the wording.
///
/// The typed members below are the app's own dialogs. Each one is a request in and an answer out,
/// with null meaning the user cancelled, so a port supplies its own windows without the view models
/// knowing a Window type exists.
/// </summary>
public interface IDialogService
{
    /// <summary>Tell the user something. One button.</summary>
    void Show(string message, string title, DialogKind kind);

    /// <summary>Ask a yes/no question. True for yes.</summary>
    bool Ask(string message, string title, DialogKind kind);

    /// <summary>Ask an OK/cancel question — used where the action continues rather than answers.</summary>
    bool AskOkCancel(string message, string title, DialogKind kind);

    /// <summary>The L-12 project name (and optionally format) prompt.</summary>
    NewProjectAnswer? AskNewProject(NewProjectRequest request);

    /// <summary>The R24 project name (and optionally format) prompt.</summary>
    NewProjectAnswer? AskR24NewProject(NewProjectRequest request);

    /// <summary>Ask for a replacement WAV file name after the device's rules rejected one.</summary>
    string? AskWavName(WavNameRequest request);

    /// <summary>The R24 bulk-import review, which rebuilds its plan as the click destination changes.</summary>
    BulkImportAnswer? AskBulkImport(BulkImportRequest request);

    /// <summary>Ask whether unassigning a track should delete the WAV as well. Null if cancelled.</summary>
    bool? AskUnassign(UnassignRequest request);
}

/// <param name="InitialName">Pre-filled name.</param>
/// <param name="ShowFormat">Whether the sample-rate section is offered.</param>
/// <param name="OkText">Label of the confirming button — the same dialog serves create, rename and save-as.</param>
/// <param name="Title">Window title, or null for the dialog's own default.</param>
public sealed record NewProjectRequest(string InitialName, bool ShowFormat = true,
    string OkText = "作成", string? Title = null);

/// <param name="SampleRateHz">Only meaningful when the request asked for the format section.</param>
public sealed record NewProjectAnswer(string ProjectName, int SampleRateHz);

/// <param name="Reason">Why the device would not take the name, shown as-is.</param>
/// <param name="Suggestion">A name that does pass, pre-filled.</param>
public sealed record WavNameRequest(string SourcePath, string Reason, string Suggestion);

/// <param name="Replan">Builds a fresh plan with the click WAV pinned to the given slot.</param>
/// <param name="ClickSlots">Slots the click WAV may go to, in track order.</param>
/// <param name="InitialSlot">Slot to start on.</param>
/// <param name="ExistingClickTrack">1-based track the click already sits on, if any.</param>
public sealed record BulkImportRequest(R24BulkImportPlan Plan, Func<int?, R24BulkImportPlan> Replan,
    IReadOnlyList<int> ClickSlots, int? InitialSlot, int? ExistingClickTrack);

/// <param name="Plan">The plan as the user left it — not the one handed in, if they moved the click.</param>
/// <param name="EnableClick">Whether the detected click file should be registered as the click track.</param>
public sealed record BulkImportAnswer(R24BulkImportPlan Plan, bool EnableClick);

/// <param name="NoFileNote">
/// Null when the WAV can be deleted along with the assignment. Otherwise there is none to delete, so the
/// choice is not offered and this says what the unassign does instead.
/// </param>
public sealed record UnassignRequest(int TrackNumber, string FileName, string? NoFileNote = null);
