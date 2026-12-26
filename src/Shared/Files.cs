using System.Security.Cryptography;

namespace ZDT.Shared;

// Compiled into both L12.Core and R24.Core (see their .csproj). File handling only: nothing in here knows
// either device's format.

/// <summary>
/// Tells one version of a file from another, whatever its name: length, time, and a digest of samples taken
/// from all over the file (of all of it, up to 1 MB). Length and time alone do not do: a DAW export of the
/// same song has the same length, and a copy keeps the time.
/// </summary>
internal sealed record FileMark(long Length, DateTime Written, string? Digest)
{
    private const int Block = 64 * 1024, Blocks = 16;

    /// <summary>Null when there is no such file. Throws when it cannot be read.</summary>
    public static FileMark? Of(string path)
    {
        if (!File.Exists(path)) return null;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        long length = fs.Length;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[Block];
        int count = (int)Math.Min(Blocks, (length + Block - 1) / Block);
        for (int i = 0; i < count; i++)
        {
            // Up to 1 MB the blocks lie end to end; beyond, evenly from the very start to the very end.
            fs.Position = length <= (long)Block * Blocks ? (long)i * Block : (length - Block) / (Blocks - 1) * i;
            if (i == Blocks - 1 && length > (long)Block * Blocks) fs.Position = length - Block;
            hash.AppendData(buf, 0, fs.ReadAtLeast(buf, Block, throwOnEndOfStream: false));
        }
        return new FileMark(length, File.GetLastWriteTimeUtc(fs.SafeFileHandle), Convert.ToHexString(hash.GetHashAndReset()));
    }

    /// <summary>The same, but a file in use gets a mark without digest: known to be there, and no more.</summary>
    public static FileMark? TryOf(string path)
    {
        try { return Of(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Stamp(path);
        }
    }

    /// <summary>Length and time only, for the cost of a directory entry. Null when there is no such file.</summary>
    public static FileMark? Stamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? new FileMark(file.Length, file.LastWriteTimeUtc, null) : null;
    }

    /// <summary>
    /// Whether this is certainly the file it was: for deleting what the user gave up. In doubt, no — an extra
    /// file left behind can be deleted later, a recording cannot be brought back.
    /// </summary>
    public static bool Surely(FileMark? a, FileMark? b) => a?.Digest != null && a == b;

    /// <summary>
    /// The same for a file we wrote ourselves. FAT keeps the time to 2 s and exFAT to 10 ms, so one read back
    /// from a card may be a rounded form of one taken right after writing.
    /// </summary>
    public static bool Ours(FileMark? a, FileMark? b) => a?.Digest != null && a.Digest == b?.Digest && Alike(a, b);

    /// <summary>
    /// Whether the file at a path is still the one noted. A mark without digest has only its length and time to
    /// go by, and those have to match exactly; one with a digest was taken of a file we wrote (see <see cref="Ours"/>).
    /// </summary>
    public static bool Still(string path, FileMark? noted) =>
        noted != null && Stamp(path) is { } now && now.Length == noted.Length &&
        (now.Written == noted.Written || (noted.Digest != null && Ours(TryOf(path), noted)));

    /// <summary>Whether nothing speaks against it: for what loses no audio either way.</summary>
    public static bool Alike(FileMark? a, FileMark? b)
    {
        if (a == null || b == null || a.Length != b.Length) return false;
        if (a.Digest != null && b.Digest != null && a.Digest != b.Digest) return false;
        if (a.Written == b.Written) return true;
        if (a.Digest == null || b.Digest == null) return false; // a recording made a second later is no rounded time
        var apart = (a.Written - b.Written).Duration();
        bool Rounded(TimeSpan to) => apart <= to && (a.Written.Ticks % to.Ticks == 0) != (b.Written.Ticks % to.Ticks == 0);
        return Rounded(TimeSpan.FromSeconds(2)) || Rounded(TimeSpan.FromMilliseconds(10));
    }
}

/// <summary>
/// Writing through a temporary file next to the real one, so that one that stops halfway never has the real
/// name. The temporary one always has a free name: whatever is there already is someone else's.
/// </summary>
internal static class WorkFile
{
    /// <summary>Write to a temporary file for <paramref name="dest"/> and return its path. Nothing is left when it fails.</summary>
    public static string Stage(string dest, Action<FileStream> write)
    {
        var fs = Create(dest + ".tmp");
        string tmp = fs.Name;
        try
        {
            using (fs) write(fs);
            return tmp;
        }
        catch
        {
            Drop(tmp);
            throw;
        }
    }

    /// <param name="overwrite">Without it, a file that has turned up under the name is an error and stays.</param>
    /// <param name="beforeMove">Gets the finished temporary file, before it takes the real name.</param>
    public static void Write(string dest, Action<FileStream> write, bool overwrite, Action<string>? beforeMove = null)
    {
        string tmp = Stage(dest, write);
        try
        {
            beforeMove?.Invoke(tmp);
            File.Move(tmp, dest, overwrite);
        }
        catch
        {
            Drop(tmp);
            throw;
        }
    }

    public static void WriteBytes(string dest, byte[] data, bool overwrite) =>
        Write(dest, fs => { fs.Write(data); fs.Flush(flushToDisk: true); }, overwrite);

    /// <summary>Delete a temporary file of ours, if that is possible.</summary>
    public static void Drop(string tmp)
    {
        try { File.Delete(tmp); } catch { /* best effort */ }
    }

    private static FileStream Create(string name)
    {
        for (int n = 1; ; n++)
        {
            string path = n == 1 ? name : name + n;
            try { return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.SequentialScan); }
            catch (IOException) when (File.Exists(path)) { /* taken */ }
            catch (UnauthorizedAccessException) when (File.Exists(path) || Directory.Exists(path)) { /* taken */ }
        }
    }
}

/// <summary>
/// Held on a project's folder while its files are being changed, so that no other window saves there or opens
/// what is half written. A file held open, not its mere presence: one left by a power cut locks nothing.
/// </summary>
internal sealed class FolderLock : IDisposable
{
    public const string FileName = "ZDTSTUDIO.lock";

    private readonly FileStream _file;
    private FolderLock(FileStream file) => _file = file;

    public void Dispose()
    {
        try { _file.Dispose(); } catch { /* card gone */ }
    }

    /// <summary>Throws when another window holds it, or when the folder cannot be written to.</summary>
    public static FolderLock Take(string folder)
    {
        string path = Path.Combine(folder, FileName);
        try
        {
            // Sharing Delete lets the folder go away under us; anyone else who opens the file is still refused.
            return new FolderLock(new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write,
                FileShare.Delete, 1, FileOptions.DeleteOnClose));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && IsHeld(folder)) { throw Busy(folder); }
    }

    /// <summary>Throws when another window holds it. Writes nothing.</summary>
    public static void Check(string folder)
    {
        if (IsHeld(folder)) throw Busy(folder);
    }

    private static bool IsHeld(string folder)
    {
        string path = Path.Combine(folder, FileName);
        if (!File.Exists(path)) return false;
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1);
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; } // just being deleted
    }

    private static InvalidOperationException Busy(string folder) =>
        new($"別の画面で、このプロジェクトを保存中です。何も変更していません。\n{folder}\n\n終わってから、もう一度お試しください。");
}
