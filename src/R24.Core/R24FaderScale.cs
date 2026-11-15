namespace R24.Core;

/// <summary>
/// Converts a raw R24 fader value (0..127, as stored in PRJDATA) to a dB value for display.
///
/// MEASURED on the real R24 (2026-07-31): PRJ005 sets tracks to known dB positions and PRJ003/PRJ004
/// pin the ends, giving 0→-∞, 9→-60, 19→-40, 39→-20, 64→-10, 82→-5, 100→0 (the device default),
/// 118→+6, 127→+12 dB, interpolated linearly between points. Track 24 was also set to -20 dB and
/// came back as 40 vs track 4's 39 — a physical fader lands within about a unit, so treat single-digit
/// disagreements as positioning noise rather than a second curve.
///
/// This replaced a provisional curve borrowed from the L-12 taper, which was well off below unity
/// (it put -40 dB at raw 11 where the R24 actually uses 19).
/// </summary>
public static class R24FaderScale
{
    private static readonly (int Raw, double Db)[] Points =
        { (9, -60), (19, -40), (39, -20), (64, -10), (82, -5), (100, 0), (118, 6), (127, 12) };

    public static double ToDb(int raw)
    {
        if (raw <= 0) return double.NegativeInfinity;
        if (raw >= 127) return 12;
        for (int i = 0; i < Points.Length - 1; i++)
        {
            var a = Points[i];
            var b = Points[i + 1];
            if (raw <= b.Raw)
            {
                double t = (raw - a.Raw) / (double)(b.Raw - a.Raw);
                return a.Db + t * (b.Db - a.Db);
            }
        }
        return 12;
    }

    /// <summary>Display text such as "0.0 dB", "-10.5 dB", or "-∞ dB".</summary>
    public static string ToText(int raw)
    {
        if (raw <= 0) return "-∞ dB";
        return $"{ToDb(raw):+0.0;-0.0;0.0} dB";
    }

    /// <summary>Compact text without unit ("0.0", "-10", "-∞") for narrow vertical strips.</summary>
    public static string ToTextShort(int raw)
    {
        if (raw <= 0) return "-∞";
        return $"{ToDb(raw):+0.0;-0.0;0.0}";
    }
}
