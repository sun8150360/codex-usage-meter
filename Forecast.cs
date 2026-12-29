using System;

// Only snapshot age and reset time are independent of the selected chart range.
internal sealed class Forecast
{
    internal bool WeekStale;
    internal double ResetHours = Double.NaN;

    internal static Forecast Build(Meter m)
    {
        var f = new Forecast();
        if (m.Snapshot == DateTime.MinValue) return f;
        DateTime now = m.Now.ToUniversalTime();
        f.WeekStale = !m.Valid || now - m.Snapshot.ToUniversalTime() >= TimeSpan.FromHours(1);
        if (m.Valid)
        {
            double hours = (m.Reset.ToUniversalTime() - now).TotalHours;
            if (hours > 0) f.ResetHours = hours;
        }
        return f;
    }
}
