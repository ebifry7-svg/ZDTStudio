namespace L12.Core;

/// <summary>
/// Converts a raw fader position (0..127, as stored in the ZDT) to a dB value for display.
///
/// Calibration points were measured on the device (2026-10-11): a -30 dBFS tone on one channel,
/// the other fader at 127, and the level read off the recorded master track. Unity is 85, not the
/// 88 an earlier by-eye reading gave. Channel and master faders share this scale.
/// 0→-∞, 9→-45, 29→-21, 49→-9.72, 68→-4.5, 85→0, 105→+5.5, 127→+10 dB.
/// Values between points are linearly interpolated; below 9 the first segment is extrapolated.
/// </summary>
public static class FaderScale
{
    private static readonly (int Raw, double Db)[] Points =
        { (9, -45), (29, -21), (49, -9.72), (68, -4.5), (85, 0), (105, 5.5), (127, 10) };

    public static double ToDb(int raw)
    {
        if (raw <= 0) return double.NegativeInfinity;
        if (raw >= 127) return 10;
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
