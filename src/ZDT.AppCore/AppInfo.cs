namespace L12.App;

/// <summary>Display version and copyright shown on the home screen.</summary>
public static class AppInfo
{
    /// <summary>User-facing version. Bump as milestones land.</summary>
    public const string Version = "1.1.2";

    public const string Copyright = "© 2026 knhr";

    public static string VersionLine => $"ZDT Studio {Version}   ·   {Copyright}";
}
