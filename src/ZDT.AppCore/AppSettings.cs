using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace L12.App;

/// <summary>A recently-opened project, remembered on the home screen.</summary>
public sealed class RecentEntry : INotifyPropertyChanged
{
    public string Path { get; set; } = "";
    public string Device { get; set; } = "";      // "L12" / "R24"

    /// <summary>When it was last opened here. Keeps the list's order; not what the home screen shows.</summary>
    public DateTime LastOpened { get; set; }

    /// <summary>
    /// When PRJDATA.ZDT was last written — by this app or by the device itself, as of the last
    /// <see cref="RefreshLastModifiedAsync"/>; not stored. Null when the file is missing or the date
    /// can't be trusted: a device whose clock was never set counts from 2010-01-01 (every R24 sample
    /// saved on such a unit reads 2010-01-01 00:00-03:42), so anything before 2011 is treated as "unknown".
    /// </summary>
    [JsonIgnore]
    public DateTime? LastModified { get; private set; }

    private bool _modifiedRead;

    private static readonly DateTime UnsetClockLimit = new(2011, 1, 1);

    /// <summary>Home-screen text for <see cref="LastModified"/>; empty until it has been read.</summary>
    [JsonIgnore]
    public string LastModifiedText =>
        !_modifiedRead ? "" : LastModified is { } t ? t.ToString("yyyy/MM/dd HH:mm") : "—";

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Read PRJDATA's timestamp on a worker thread, then notify the binding. A recent project can sit
    /// on an offline network share, where one stat blocks for seconds; on the UI thread that froze the
    /// home screen before it drew. Awaited from the UI thread, the notification comes back on it.
    /// </summary>
    public async Task RefreshLastModifiedAsync()
    {
        string zdt = System.IO.Path.Combine(Path, DeviceDetect.ZdtName);
        LastModified = await Task.Run(() => ReadLastModified(zdt));
        _modifiedRead = true;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LastModifiedText)));
    }

    private static DateTime? ReadLastModified(string zdt)
    {
        try
        {
            var f = new FileInfo(zdt);
            if (!f.Exists) return null;
            var t = f.LastWriteTime;
            return t < UnsetClockLimit ? null : t;
        }
        catch { return null; }
    }
}

/// <summary>
/// User settings persisted to <c>%APPDATA%\ZDT Studio\settings.json</c>. Standalone (no installer):
/// the file lives out of sight in AppData and the app runs fine with defaults if it's missing or
/// corrupt, so a casual delete does no harm.
/// </summary>
public sealed class AppSettings
{
    /// <summary>Schema version, so a future build can detect & migrate/reset an old-format file.</summary>
    public int SchemaVersion { get; set; } = CurrentSchema;
    private const int CurrentSchema = 1;

    public List<RecentEntry> Recent { get; set; } = new();

    /// <summary>Optional preferred startup mode ("L12"/"R24"); empty = show the home screen.</summary>
    public string DefaultMode { get; set; } = "";

    public double WindowWidth { get; set; } = 1040;
    public double WindowHeight { get; set; } = 680;

    private const int MaxRecent = 10;

    // ---- persistence -------------------------------------------------------

    /// <summary>Where the settings are kept. Set only by tests.</summary>
    public static string Dir { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZDT Studio");
    private static string FilePath => Path.Combine(Dir, "settings.json");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return Parse(File.ReadAllText(FilePath));
        }
        catch { /* missing / corrupt / unreadable -> fall back to defaults (self-healing on next Save) */ }
        return new AppSettings();
    }

    /// <summary>Settings from their stored text. Throws when it is not valid JSON.</summary>
    public static AppSettings Parse(string json)
    {
        var s = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        // A newer/unknown schema we can't understand -> start clean rather than misread it.
        if (s.SchemaVersion is < 0 or > CurrentSchema) return new AppSettings();
        s.Sanitize();
        return s;
    }

    /// <summary>
    /// Clean up invalid state (unknown JSON fields are already ignored by the deserializer). Must not
    /// touch the disk: this runs before the window appears, where an offline network share blocks for
    /// seconds, and a recent project on a card that isn't inserted is no reason to forget it.
    /// </summary>
    private void Sanitize()
    {
        SchemaVersion = CurrentSchema;
        Recent ??= new();
        Recent.RemoveAll(r => r == null || string.IsNullOrEmpty(r.Path));
        if (Recent.Count > MaxRecent) Recent.RemoveRange(MaxRecent, Recent.Count - MaxRecent);
        if (WindowWidth is < 640 or > 6000 || double.IsNaN(WindowWidth)) WindowWidth = 1040;
        if (WindowHeight is < 480 or > 4000 || double.IsNaN(WindowHeight)) WindowHeight = 680;
    }

    /// <summary>Another window may have opened or removed projects since we read the list: go on from that.</summary>
    private void TakeStoredRecent()
    {
        try { if (File.Exists(FilePath)) Recent = Parse(File.ReadAllText(FilePath)).Recent; }
        catch { /* ours, then */ }
    }

    /// <summary>Store the settings, except the recent list: that has been stored with each change of it.</summary>
    public void Save()
    {
        TakeStoredRecent();
        Write();
    }

    private void Write()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch { /* best effort; settings are a convenience, never critical */ }
    }

    // ---- recent list -------------------------------------------------------

    public bool IsRecent(string path) =>
        Recent.Any(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));

    public void RemoveRecent(string path)
    {
        TakeStoredRecent();
        Recent.RemoveAll(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        Write();
    }

    /// <param name="replaces">Path this project had before a rename; that entry goes.</param>
    public void AddRecent(string path, DeviceKind device, string? replaces = null)
    {
        if (string.IsNullOrEmpty(path)) return;
        TakeStoredRecent();
        Recent.RemoveAll(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(r.Path, replaces, StringComparison.OrdinalIgnoreCase));
        Recent.Insert(0, new RecentEntry { Path = path, Device = device.ToString(), LastOpened = DateTime.Now });
        if (Recent.Count > MaxRecent) Recent.RemoveRange(MaxRecent, Recent.Count - MaxRecent);
        Write();
    }
}
