using System.Security.Cryptography;
using System.Text;

namespace ZDT.Shared;

/// <summary>
/// Held on a project's folder for as long as the project is open, so that no second window (nor a command
/// that edits it) can work on the same one: each would undo or delete what the other has done. A named
/// object of Windows, not a file: nothing on the card, and gone with the process, however that ends.
/// It covers one PC; <see cref="FolderLock"/> covers the moments of writing wherever they come from.
/// </summary>
internal sealed class OpenFolder : IDisposable
{
    private readonly string _key;
    private readonly EventWaitHandle? _held;

    private OpenFolder(string key, EventWaitHandle? held) => (_key, _held) = (key, held);

    public void Dispose() => _held?.Dispose();

    public bool Covers(string folder) => _key == KeyOf(folder);

    /// <summary>Throws when the folder is open already, in this process too. The folder need not exist yet.</summary>
    public static OpenFolder Take(string folder)
    {
        string key = KeyOf(folder);
        EventWaitHandle held;
        bool made;
        try
        {
            string name = @"Local\ZDTStudio.Project." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            held = new EventWaitHandle(false, EventResetMode.ManualReset, name, out made);
        }
        catch (PlatformNotSupportedException) { return new(key, null); } // no named objects but on Windows
        catch (UnauthorizedAccessException) { throw Held(folder); } // by one running as administrator
        if (made) return new(key, held);
        held.Dispose();
        throw Held(folder);
    }

    private static InvalidOperationException Held(string folder) =>
        new($"このプロジェクトは、別の ZDT Studio で開いています。\n{folder}\n\nそちらで閉じてから、もう一度お試しください。");

    private static string KeyOf(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).ToUpperInvariant();
}
