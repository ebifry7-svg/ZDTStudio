using System.Reflection;
using System.Text;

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

    /// <summary>The project name the card's SYS\ZOOM.ZDT currently points at, or null if unreadable.</summary>
    public static string? ReadSelectedName(string cardRoot)
    {
        string p = Path.Combine(cardRoot, SysDir, ZoomZdtName);
        if (!File.Exists(p)) return null;
        try
        {
            var b = File.ReadAllBytes(p);
            if (b.Length < NameOffset + 1) return null;
            int end = NameOffset;
            while (end < b.Length && b[end] != 0) end++;
            return Sjis.GetString(b, NameOffset, end - NameOffset);
        }
        catch { return null; }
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
    /// Write <c>SYS\ZOOM.ZDT</c> under <paramref name="cardRoot"/> pointing at
    /// <paramref name="selectedProjectName"/> (which must exist under PROJECT\). Non-destructive:
    /// starts from the embedded template and patches only the index and name fields.
    /// </summary>
    public static void WriteCardPointer(string cardRoot, string selectedProjectName)
    {
        var data = BuildCardPointer(cardRoot, selectedProjectName);
        string sysDir = Path.Combine(cardRoot, SysDir);
        Directory.CreateDirectory(sysDir);
        File.WriteAllBytes(Path.Combine(sysDir, ZoomZdtName), data);
    }

    /// <summary>Build the 144-byte SYS\ZOOM.ZDT contents pointing at <paramref name="selectedProjectName"/>
    /// (must exist under PROJECT\), without writing to disk.</summary>
    public static byte[] BuildCardPointer(string cardRoot, string selectedProjectName)
    {
        int index = IndexOf(cardRoot, selectedProjectName);
        if (index < 0)
            throw new InvalidOperationException(
                $"プロジェクト '{selectedProjectName}' が {Path.Combine(cardRoot, ProjectDir)} に見つかりません。");

        var data = LoadTemplate();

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
