namespace L12.Core;

/// <summary>
/// Converts an FX-send raw value (0..60) to dB for display. FX send is a lower-resolution
/// "knob fader" spanning -∞..+10 dB. Anchored on measured points (raw 45 = 0 dB, raw 60 = +10 dB,
/// raw 0 = -∞); the lower half is shaped like the main fader taper (approximate — refine with real
/// FX-knob readings if needed).
/// </summary>
public static class FxSendScale
{
    private static readonly (int Raw, double Db)[] Points =
        { (5, -40), (15, -20), (25, -10), (35, -5), (45, 0), (53, 5), (60, 10) };

    public static double ToDb(int raw)
    {
        if (raw <= 0) return double.NegativeInfinity;
        if (raw >= 60) return 10;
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
        return 10;
    }

    public static string ToText(int raw)
    {
        if (raw <= 0) return "-∞ dB";
        return $"{ToDb(raw):+0.0;-0.0;0.0} dB";
    }
}
