using System.Reflection;
using System.Text;
using ZDT.Shared;

namespace R24.Core;

/// <summary>
/// Card-level helper for the R24's <c>SYS\ZOOM.ZDT</c> pointer file (144 bytes), which records
/// the CURRENTLY selected project on the card.
///
/// Layout (see docs/ZDT_R24_FORMAT.md):
///   0x00  header "ZOOM R24   CARD DATA    VER0001" (space-padded, null at 0x2F)
///   0x30  u32  = selected project's index in the ASCII-sorted list of PROJECT\ subfolders
///   0x40  selected project name (null-terminated)
///
/// A blank SD needs this generated so the R24 knows which project to open; adding a project to an
/// existing card can optionally repoint it to the new project.
/// </summary>
public static class R24Card
{
    public const string SysDir = "SYS";
    public const string ProjectDir = "PROJECT";
    public const string ZoomZdtName = "ZOOM.ZDT";

    public const int FileSize = 144;
    public const string HeaderText = "ZOOM R24   CARD DATA    VER0001";

    private const int IndexOffset = 0x30;
    private const int NameOffset = 0x40;
    private const int NameFieldLength = 32; // generous clear region (samples are all-zero past the name)

    private const string TemplateResourceName = "R24.Core.Resources.SYS.ZOOM.template.ZDT";

    private static readonly Encoding Sjis;
    static R24Card()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Sjis = Encoding.GetEncoding(932);
    }

    /// <summary>
    /// Enumerate the project folder names under <paramref name="cardRoot"/>\PROJECT, sorted the way
    /// the R24 indexes them (ASCII ordinal). Returns folder names only (not full paths).
    /// </summary>
    public static IReadOnlyList<string> ListProjects(string cardRoot)
    {
        string projectRoot = Path.Combine(cardRoot, ProjectDir);
        if (!Directory.Exists(projectRoot)) return Array.Empty<string>();
        return Directory.GetDirectories(projectRoot)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsCardPointer(byte[] data) =>
        data.Length == FileSize && data.AsSpan(0, HeaderText.Length).SequenceEqual(Encoding.ASCII.GetBytes(HeaderText));

    /// <summary>The project name the card's SYS\ZOOM.ZDT currently points at, or null if there is none or it is not one. Throws when it cannot be read.</summary>
    public static string? ReadSelectedName(string cardRoot)
    {
        string p = Path.Combine(cardRoot, SysDir, ZoomZdtName);
        if (!File.Exists(p)) return null;
        var b = File.ReadAllBytes(p);
        if (!IsCardPointer(b)) return null;
        int end = NameOffset;
        while (end < b.Length && b[end] != 0) end++;
        return Sjis.GetString(b, NameOffset, end - NameOffset);
    }

    /// <summary>The 0-based index the R24 would assign to <paramref name="projectName"/> on this card,
    /// or -1 if that project folder isn't present.</summary>
    public static int IndexOf(string cardRoot, string projectName)
    {
        var list = ListProjects(cardRoot);
        for (int i = 0; i < list.Count; i++)
            if (string.Equals(list[i], projectName, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>
    /// Bring SYS\ZOOM.ZDT up to date if the folder sits at &lt;card&gt;\PROJECT\&lt;name&gt;: select that project
    /// (<paramref name="was"/> null), or keep the selected one selected, whose number (alphabetical) shifts when
    /// a project is added or renamed.
    /// </summary>
    /// <param name="was">The name the project had before a rename; empty when it is new.</param>
    public static void UpdateFor(string projectFolder, string? was)
    {
        var folder = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectFolder)));
        if (folder.Parent is not { Parent: { } root } parent || !string.Equals(parent.Name, ProjectDir, StringComparison.OrdinalIgnoreCase)) return;
        string? select = folder.Name;
        if (was != null)
        {
            select = ReadSelectedName(root.FullName);
            if (was != "" && string.Equals(select, was, StringComparison.OrdinalIgnoreCase)) select = folder.Name;
            else if (select != null && IndexOf(root.FullName, select) < 0) select = null; // was wrong before
        }
        if (select != null) WriteCardPointer(root.FullName, select);
    }

    /// <summary>
    /// Write <c>SYS\ZOOM.ZDT</c> under <paramref name="cardRoot"/> pointing at
    /// <paramref name="selectedProjectName"/> (which must exist under PROJECT\). Non-destructive: patches
    /// only the index and name fields of the file that is there, or of the embedded template when there is
    /// none. Throws, and leaves the file alone, when that is not one we know.
    /// </summary>
    public static void WriteCardPointer(string cardRoot, string selectedProjectName)
    {
        string sysDir = Path.Combine(cardRoot, SysDir), path = Path.Combine(sysDir, ZoomZdtName);
        byte[]? current = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (current != null && !IsCardPointer(current))
            throw new InvalidDataException($"R24 のカードの情報ではないようなので、書き換えていません。\n{path}");
        var data = BuildCardPointer(cardRoot, selectedProjectName, current);
        if (current != null && data.AsSpan().SequenceEqual(current)) return;
        Directory.CreateDirectory(sysDir);
        WorkFile.WriteBytes(path, data, overwrite: true);
    }

    /// <summary>Build the 144-byte SYS\ZOOM.ZDT contents pointing at <paramref name="selectedProjectName"/>
    /// (must exist under PROJECT\), without writing to disk.</summary>
    /// <param name="current">The file to patch; null for the embedded template.</param>
    public static byte[] BuildCardPointer(string cardRoot, string selectedProjectName, byte[]? current = null)
    {
        int index = IndexOf(cardRoot, selectedProjectName);
        if (index < 0)
            throw new InvalidOperationException(
                $"プロジェクト '{selectedProjectName}' が {Path.Combine(cardRoot, ProjectDir)} に見つかりません。");

        var data = (byte[]?)current?.Clone() ?? LoadTemplate();

        // index (u32 LE)
        BitConverter.GetBytes(index).CopyTo(data, IndexOffset);

        // name (clear the field, then write SJIS + null terminator)
        Array.Clear(data, NameOffset, NameFieldLength);
        byte[] enc = Sjis.GetBytes(selectedProjectName);
        if (enc.Length >= NameFieldLength)
            throw new InvalidOperationException($"プロジェクト名が長すぎます（{enc.Length} bytes）。");
        enc.CopyTo(data, NameOffset);
        return data;
    }

    private static byte[] LoadTemplate()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(TemplateResourceName)
            ?? throw new InvalidOperationException($"Embedded template '{TemplateResourceName}' not found.");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        var data = ms.ToArray();
        if (data.Length != FileSize)
            throw new InvalidDataException($"SYS\\ZOOM.ZDT template expected {FileSize} bytes, got {data.Length}.");
        return data;
    }
}
